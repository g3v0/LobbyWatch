using System.Diagnostics;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record LobbyViewportSnapshot(
    LobbyViewport Viewport,
    IReadOnlyDictionary<int, ListingAssociation> Listings,
    long Connection,
    long Activation
)
{
    public long GeometryCheckedAt { get; init; } = Environment.TickCount64;

    // A final renderer frame can outlive the listing. These rows have no
    // current advertisement and must never enter Listings.
    public IReadOnlyDictionary<int, GameListing>? Departed { get; init; }
}

public sealed partial class MenuObserver
{
    public OverlayTimings? Timings { get; init; }

    SelectionReadResult MeasureRead(
        ISelectedListingReader reader,
        SelectionReadRequest request,
        CancellationToken token
    )
    {
        if (Timings == null)
            return reader.Read(request, token);
        long started = Stopwatch.GetTimestamp();
        try
        {
            var result = reader.Read(request, token);
            if (request.JoinedRoom)
                Timings.Record(
                    result.Room == null ? OverlayEvent.RoomMiss : OverlayEvent.RoomRead,
                    started,
                    result.Room?.Players.Count ?? 0
                );
            else if (request.ReadViewport && !request.CreateGame)
            {
                var view = result.Viewport;
                var kind =
                    result.ListScreenMissing ? OverlayEvent.ListAbsent
                    : view == null ? OverlayEvent.ListMiss
                    : view.ScrollAdjusted ? OverlayEvent.ListScroll
                    : OverlayEvent.ListRead;
                Timings.Record(kind, started, view?.Rows.Count ?? 0, omitted: view?.RecycledRows ?? 0);
            }
            return result;
        }
        finally
        {
            if (reader is CefSelectedListingReader cef && cef.LastDiscoveryTime > TimeSpan.Zero)
                Timings.Record(
                    request.ReadViewport ? OverlayEvent.Discovery : OverlayEvent.HighlightDiscovery,
                    duration: cef.LastDiscoveryTime
                );
        }
    }

    public readonly record struct RoomKey(int Pid, long Connection, long Stay, long RosterRevision)
    {
        public bool SameStay(RoomKey? other) =>
            other is { } room && Pid == room.Pid && Connection == room.Connection && Stay == room.Stay;
    }

    public RoomKey? CurrentRoom(int pid) => CurrentRoom(pid, out _);

    public RoomKey? CurrentRoom(int pid, out PlayerRosterSnapshot roster)
    {
        lock (gate)
        {
            roster = players.Snapshot;
            return
                observedGame is { } current
                && current.Game.Pid == pid
                && current.Generation == observationGeneration
                && connected
                && !disposed
                && lifetime != null
                && state.Snapshot is { Phase: MenuPhase.Lobby, LobbyPending: false, LobbyStay: > 0 } menu
                ? new(pid, connectionGeneration, menu.LobbyStay, roster.Revision)
                : null;
        }
    }

    RoomKey? readingRoom;

    public async Task<RoomViewport?> ReadRoomViewportAsync(RoomKey key, CancellationToken token)
    {
        ISelectedListingReader reader;
        IdentityReadCancellation attempt;
        PlayerRosterSnapshot before;
        lock (gate)
        {
            if (token.IsCancellationRequested || CurrentRoom(key.Pid, out before) != key)
                return null;
            if (viewportRead != null)
            {
                Timings?.Record(OverlayEvent.RoomBusy);
                return null;
            }
            reader = TakeViewportReader(observedGame!.Value.Game);
            readingRoom = key;
            attempt = viewportRead = new(identityActivationGeneration, lifetime!.Token);
        }
        long bytes = reader.BytesRead,
            attemptedBytes = reader.AttemptedBytes;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, attempt.Token);
        try
        {
            var result = await Task.Run(
                    () => MeasureRead(reader, new(false, []) { ReadViewport = true, JoinedRoom = true }, cancel.Token),
                    cancel.Token
                )
                .ConfigureAwait(false);
            lock (gate)
            {
                var latest = CurrentRoom(key.Pid, out var after);
                if (
                    retiringViewport
                    || cancel.IsCancellationRequested
                    || !key.SameStay(latest)
                    || result.Room is not { } view
                    || view.LobbyName != state.Snapshot.LobbyName
                )
                    return null;
                if (latest == key)
                    return view;
                // A join or move while reading only retires the affected slot.
                // Require the same identified occupant on both sides of the read.
                bool StillBound(RoomPlayerField field)
                {
                    var old = before.Players.FirstOrDefault(p => p.Slot == field.Slot);
                    return old?.Identity != null
                        && old.Name.Equals(field.Name, StringComparison.OrdinalIgnoreCase)
                        && after.Players.Any(p =>
                            p.Slot == field.Slot && p.PlayerId == old.PlayerId && p.Identity == old.Identity
                        );
                }
                return view with { Players = view.Players.Where(StillBound).ToArray() };
            }
        }
        finally
        {
            ReturnViewportReader(reader, attempt, key.Connection, bytes, attemptedBytes);
        }
    }

    ISelectedListingReader? idleViewportReader;
    IdentityReadCancellation? viewportRead;
    bool retiringViewport;

    bool ViewportActiveLocked() => createGameOpen ? SelectionActiveLocked() : IdentityActiveLocked();

    (DateTimeOffset Time, int Rows, string? Reason)? lastBrowserViewport;

    public string BrowserViewportDetail
    {
        get
        {
            lock (gate)
            {
                if (lastBrowserViewport is not { } last)
                    return "No Custom Games row check recorded this session.";
                var outcome = last.Reason
                    ?? (last.Rows == 1 ? "1 visible row measured." : $"{last.Rows} visible rows measured.");
                return $"Last Custom Games row check ({last.Time.ToLocalTime():T})  {outcome}";
            }
        }
    }

    enum ViewportPresence
    {
        Measured,
        Missing,
        OtherScreen,
    }

    ViewportPresence presence;

    bool ViewportScopeCurrentLocked(int pid, long connection, long activation) =>
        observedGame?.Game.Pid == pid
        && connection == connectionGeneration
        && activation == identityActivationGeneration
        && ViewportActiveLocked();

    public bool IsViewportCurrent(int pid, long connection, long activation)
    {
        lock (gate)
            return presence == ViewportPresence.Measured && ViewportScopeCurrentLocked(pid, connection, activation);
    }

    // Two walks 15 ms apart can both miss the list during a long-list refresh.
    // Only the already painted browser strip can use this result. It confers
    // no new row binding, hover target or extension of the last measurement.
    public bool IsBrowserRedrawPossible(int pid, long connection, long activation)
    {
        lock (gate)
            return presence == ViewportPresence.Missing
                && !createGameOpen
                && ViewportScopeCurrentLocked(pid, connection, activation);
    }

    public async Task<LobbyViewportSnapshot?> ReadLobbyViewportAsync(int pid, CancellationToken token)
    {
        ISelectedListingReader reader;
        IReadOnlyList<GameListing> before;
        IdentityReadCancellation attempt;
        long connection;
        bool create,
            readHostField;
        lock (gate)
        {
            if (
                disposed
                || viewportRead != null
                || token.IsCancellationRequested
                || observedGame is not { } current
                || current.Generation != observationGeneration
                || current.Game.Pid != pid
                || lifetime == null
            )
                return null;
            create = createGameOpen;
            if (!ViewportActiveLocked())
            {
                if (
                    !create
                    && connected
                    && identityEnabled
                    && state.Snapshot is { Phase: MenuPhase.Browser, Countdown: false }
                )
                    lastBrowserViewport = (DateTimeOffset.UtcNow, 0, "Waiting for a fresh listing broadcast.");
                return null;
            }
            before = create ? [] : listings.Listings;
            readHostField = !create && SelectionActiveLocked();
            connection = connectionGeneration;
            reader = TakeViewportReader(current.Game);
            readingRoom = null;
            attempt = viewportRead = new(identityActivationGeneration, lifetime.Token);
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, attempt.Token);
        long bytes = reader.BytesRead,
            attemptedBytes = reader.AttemptedBytes;
        try
        {
            var (result, at) = await Task.Run(
                    () =>
                    {
                        var sample = MeasureRead(
                            reader,
                            new(true, before)
                            {
                                ReadViewport = true,
                                CreateGame = create,
                                ReadHostField = readHostField,
                            },
                            cancellation.Token
                        );
                        return (sample, Environment.TickCount64);
                    },
                    cancellation.Token
                )
                .ConfigureAwait(false);
            lock (gate)
            {
                if (
                    retiringViewport
                    || cancellation.IsCancellationRequested
                    || !ViewportScopeCurrentLocked(pid, connection, attempt.Activation)
                )
                    return null;
                if (result.Viewport is not { } view || view.CreateGame != create)
                {
                    if (result.Viewport != null || result.Room != null)
                        presence = ViewportPresence.OtherScreen;
                    else if (result.ListScreenMissing && presence != ViewportPresence.OtherScreen)
                        presence = ViewportPresence.Missing;
                    if (!create)
                        lastBrowserViewport = (
                            DateTimeOffset.UtcNow,
                            0,
                            result.Viewport == null ? result.Detail : "The renderer is displaying another screen."
                        );
                    return null;
                }
                presence = ViewportPresence.Measured;
                if (create)
                    return new(
                        view with
                        {
                            HostField = null,
                        },
                        new Dictionary<int, ListingAssociation>(),
                        connection,
                        attempt.Activation
                    )
                    {
                        GeometryCheckedAt = at,
                    };
                var visibleIds = view.Rows.Select(row => row.Id).ToHashSet();
                listings.SetVisibleRows(visibleIds);
                // Listings reuses one immutable snapshot per revision. If it is
                // unchanged the current row is also the exact pre-read row.
                // Otherwise check both sides, including recycled IDs.
                var earlier = ReferenceEquals(before, listings.Listings)
                    ? null
                    : before.Where(row => visibleIds.Contains(row.Id)).ToDictionary(r => r.Id);
                var now = DateTimeOffset.UtcNow;
                var after = BrowserAssociations(now, visibleIds).ToDictionary(r => r.Listing.Id);
                var matched = new Dictionary<int, ListingAssociation>(visibleIds.Count);
                Dictionary<int, GameListing>? departed = null;
                foreach (var row in view.Rows)
                {
                    if (after.TryGetValue(row.Id, out var item))
                    {
                        var currentRow = item.Listing;
                        if (
                            earlier != null
                            && (
                                !earlier.TryGetValue(row.Id, out var old)
                                || !SameListing(old, currentRow)
                                || old.Name != currentRow.Name
                                || old.MapName != currentRow.MapName
                                || old.MapFile != currentRow.MapFile
                                || old.Host != currentRow.Host
                            )
                        )
                            continue;
                        if (
                            currentRow.Name == row.Name
                            && currentRow.MapName == row.MapName
                            && SelectionBinding.Fresh(currentRow, now)
                        )
                            matched.Add(row.Id, item);
                    }
                    else if (
                        listings.RemovedRow(row.Id) is { } closed
                        && closed.Name == row.Name
                        && closed.MapName == row.MapName
                    )
                        (departed ??= []).Add(row.Id, closed);
                }
                // The selected row may be scrolled out of the list. Its details must
                // still belong to a fresh, unchanged listing, never a departing row.
                if (
                    view.HostField is { Selection: var selection }
                    && (
                        !readHostField
                        || selection.ListingId != view.SelectedId
                        || SelectionBinding.Bind(selection, before, listings.Listings, now) == null
                        || visibleIds.Contains(view.SelectedId) && !matched.ContainsKey(view.SelectedId)
                    )
                )
                    view = view with { HostField = null };
                lastBrowserViewport = (now, view.Rows.Count, null);
                return new(view, matched, connection, attempt.Activation)
                {
                    GeometryCheckedAt = at,
                    Departed = departed,
                };
            }
        }
        finally
        {
            ReturnViewportReader(reader, attempt, connection, bytes, attemptedBytes);
        }
    }

    ISelectedListingReader TakeViewportReader(GameProcess game)
    {
        var reader = idleViewportReader ?? createSelectionReader(game);
        idleViewportReader = null;
        return reader;
    }

    void ReturnViewportReader(
        ISelectedListingReader reader,
        IdentityReadCancellation attempt,
        long connection,
        long bytes,
        long attemptedBytes
    )
    {
        lock (gate)
        {
            Accumulate(ref selectionBytes, ref bytes, reader.BytesRead);
            Accumulate(ref selectionAttemptedBytes, ref attemptedBytes, reader.AttemptedBytes);
            if (ReferenceEquals(viewportRead, attempt))
            {
                viewportRead = null;
                readingRoom = null;
                retiringViewport = false;
            }
            if (!disposed && connection == connectionGeneration && idleViewportReader == null)
                idleViewportReader = reader;
            else
                reader.Dispose();
        }
        attempt.Release();
    }
}
