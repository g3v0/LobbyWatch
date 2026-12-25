using System.Runtime.CompilerServices;
using Wc3.SimpleApi;

[assembly: InternalsVisibleTo("Tests")]

namespace LobbyWatch;

/// <summary>One serial reader per pinned game process; cancellation is cooperative and disposal follows worker cleanup.</summary>
public interface IIdentityObservationReader : IDisposable
{
    long BytesRead { get; }
    long AttemptedBytes { get; }
    IdentityReadSnapshot Step(CancellationToken token);
    IdentityReadSnapshot Step(IReadOnlyList<GameListing> listings, CancellationToken token) => Step(token);
}

public sealed record MenuSelectionView(
    SelectedListing? Selection,
    ListingAssociation? Association,
    string Detail,
    bool HashReadingEnabled
)
{
    public bool CreateGameOpen { get; init; }
    public SelectedLocalMap? LocalMap { get; init; }
    public long LocalMapRevision { get; init; }
}

public sealed record MenuActivityView(
    MenuSnapshot Menu,
    MenuSelectionView Highlight,
    bool Connected,
    long ObservationGeneration,
    long ConnectionGeneration
)
{
    public VisitRecovery? Recovery { get; init; }
}

public sealed partial class MenuObserver : IDisposable, IAsyncDisposable
{
    readonly object gate = new();
    readonly MenuState state = new();
    readonly ListingTracker listings = new();
    readonly PlayerRoster players = new();
    readonly PostGameReviewTracker postGame = new();
    ListingAssociation[] joiningListings = [];
    string joiningHostFile = "";

    sealed record VerifiedSelection(ListingAssociation Association, DateTimeOffset SelectedUtc);

    VerifiedSelection? verifiedSelection;
    GameListing? disputedSelection;
    (ListingAssociation Association, bool CanBind)? joiningSelection;
    static readonly TimeSpan SelectionProvenanceLimit = TimeSpan.FromSeconds(30);
    static readonly TimeSpan SelectionHandoffLimit = TimeSpan.FromSeconds(5);

    sealed record DownloadSelection(
        ListingAssociation Association,
        DateTimeOffset StartedUtc,
        DateTimeOffset? ClosedUtc = null
    );

    DownloadSelection? downloadSelection;
    static readonly TimeSpan DownloadHandoffLimit = TimeSpan.FromMinutes(5);
    static readonly TimeSpan DownloadClosedGrace = TimeSpan.FromSeconds(5);
    string? scoreSessionId;
    static readonly TimeSpan BrowserReturnWindow = TimeSpan.FromSeconds(5);
    (long Stay, DateTimeOffset Cleared, DateTimeOffset? Filters)? browserReturn;
    public event Action? PostGameChanged;

    /// <summary>The highlighted listing or the lobby changed. Which lobby it is comes from the view's
    /// <see cref="MenuSnapshot.LobbyStay"/>, not from anything a message can change during a stay.</summary>
    public event Action<MenuActivityView, DateTimeOffset>? LobbyObserved;
    public event Action<ListingAssociation[], DateTimeOffset>? ListingsObserved;

    void PublishLobbyObservation(DateTimeOffset now) => LobbyObserved?.Invoke(ActivityView(true), now);

    public PostGameSession? LastGame
    {
        get
        {
            lock (gate)
                return postGame.Latest;
        }
    }
    public PostGameSession? ActiveGame
    {
        get
        {
            lock (gate)
                return postGame.Active;
        }
    }

    readonly Func<int, long, string, string, GameProcess> captureGame;
    (long Generation, GameProcess Game)? observedGame;
    IMenuTransport transport;
    readonly Func<GameProcess, IIdentityObservationReader> createReader;
    TimeSpan identityInterval;
    TaskCompletionSource? identityActivation;
    readonly Func<GameProcess, ISelectedListingReader> createSelectionReader;
    IdentityReadCancellation? selectionRead;
    TaskCompletionSource? selectionActivation;
    const int CreateGameSelectionPollMilliseconds = 500;
    int highlightPollMilliseconds = ObservationSettings.DefaultHighlightPollMilliseconds;
    readonly Func<int, CancellationToken, Task> waitForSelectionPoll;
    SelectedListing? selected;
    bool followSelectionEnabled,
        createGameOpen;
    SelectedLocalMap? localMap;
    long localMapRevision,
        localMapReadAt;

    void SetLocalMap(SelectedLocalMap? value)
    {
        if (localMap?.Folder != value?.Folder || localMap?.FileName != value?.FileName)
            localMapRevision++;
        localMap = value;
    }

    void SetCreateGameWindow(bool open)
    {
        // A second MapList may replace the folder while a read is in flight.
        if (createGameOpen || open)
        {
            identityActivationGeneration++;
            selected = null;
            SetLocalMap(null);
        }
        if (open)
            ClearSelectedEvidence();
        createGameOpen = open;
    }

    long selectionBytes,
        selectionAttemptedBytes;
    string selectionDetail = "Highlight following is off";
    readonly Func<long> milliseconds;
    long menuConfirmedUntil,
        confirmedGeneration;
    bool requireMenuConfirmation,
        terminalDiscovery,
        connectedOnce;
    (int Pid, long StartedTicks)? bootstrapGame;
    IReadOnlyList<MapEvidence> evidence = [];
    CancellationTokenSource? lifetime;
    IdentityReadCancellation? identityRead;
    Task runner = Task.CompletedTask;
    string target = "",
        gameVersion = "";
    string identityDetail = "Open Custom games to resolve advertised hashes";
    long observationGeneration,
        connectionGeneration,
        identityActivationGeneration,
        transportGeneration,
        observedTransportGeneration = -1;
    long discoveryBytes,
        discoveryAttemptedBytes,
        identityBytes,
        identityAttemptedBytes;
    bool identityEnabled,
        connected,
        disposed;

    public MenuObserver()
        : this(MenuTransports.Create(MenuTransportKind.DirectSocket)) { }

    public MenuObserver(IMenuTransport transport)
        : this(transport, game => new IdentityReaderAdapter(game)) { }

    public MenuObserver(
        IMenuTransport transport,
        Func<GameProcess, IIdentityObservationReader> createReader,
        Func<GameProcess, ISelectedListingReader>? createSelectionReader = null
    )
        : this(
            GameProcess.Capture,
            transport,
            createReader,
            TimeSpan.FromMilliseconds(ObservationSettings.DefaultListingHashPollMilliseconds),
            createSelectionReader: createSelectionReader
        ) { }

    internal MenuObserver(
        Func<int, long, string, string, GameProcess> captureGame,
        Func<GameProcess, Action<ConnectionUpdate>, Action<SocketMessage>, CancellationToken, Task> runClient,
        Func<GameProcess, IIdentityObservationReader> createReader,
        TimeSpan identityInterval
    )
        : this(captureGame, new DelegateTransport(runClient), createReader, identityInterval) { }

    internal MenuObserver(
        Func<int, long, string, string, GameProcess> captureGame,
        IMenuTransport transport,
        Func<GameProcess, IIdentityObservationReader> createReader,
        TimeSpan identityInterval,
        Func<long>? milliseconds = null,
        Func<GameProcess, ISelectedListingReader>? createSelectionReader = null,
        Func<int, CancellationToken, Task>? waitForSelectionPoll = null
    )
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(createReader);
        this.captureGame = captureGame;
        this.transport = transport;
        this.createReader = createReader;
        this.identityInterval = identityInterval;
        this.createSelectionReader = createSelectionReader ?? (game => new CefSelectedListingReader(game));
        this.waitForSelectionPoll = waitForSelectionPoll ?? Task.Delay;
        this.milliseconds = milliseconds ?? (() => Environment.TickCount64);
        if (transport.Kind == MenuTransportKind.Disabled)
            state.Unavailable("Menu observation disabled");
    }

    sealed class DelegateTransport(
        Func<GameProcess, Action<ConnectionUpdate>, Action<SocketMessage>, CancellationToken, Task> run
    ) : IMenuTransport
    {
        public MenuTransportKind Kind => MenuTransportKind.DirectSocket;
        public string Label => "Direct socket";

        public Task RunAsync(
            GameProcess game,
            Action<ConnectionUpdate> status,
            Action<SocketMessage> message,
            CancellationToken token
        ) => run(game, status, message, token);
    }

    sealed class IdentityReaderAdapter(GameProcess game) : IIdentityObservationReader
    {
        readonly MapIdentityReader reader = new(game);
        public long BytesRead => reader.BytesRead;
        public long AttemptedBytes => reader.AttemptedBytes;

        public IdentityReadSnapshot Step(CancellationToken token) => reader.Step(token);

        public IdentityReadSnapshot Step(IReadOnlyList<GameListing> listings, CancellationToken token) =>
            reader.Step(listings, token);

        public void Dispose() => reader.Dispose();
    }

    // The resolver owns one reference until Step returns. An invalidating
    // caller takes another under gate, then cancels outside it. This also keeps
    // the token usable while cancellation callbacks and read cleanup overlap.
    sealed class IdentityReadCancellation(long activation, CancellationToken lifetime)
    {
        readonly CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        int references = 1;
        public long Activation { get; } = activation;
        public CancellationToken Token => source.Token;

        public void Retain() => Interlocked.Increment(ref references);

        public void Release()
        {
            if (Interlocked.Decrement(ref references) == 0)
                source.Dispose();
        }

        public void Cancel() => source.Cancel();
    }

    public string GameVersion
    {
        get
        {
            lock (gate)
                return gameVersion;
        }
    }
    public MenuTransportKind TransportKind
    {
        get
        {
            lock (gate)
                return transport.Kind;
        }
    }
    public string TransportLabel
    {
        get
        {
            lock (gate)
                return transport.Label;
        }
    }
    public bool AutomaticChecksAllowed
    {
        get
        {
            lock (gate)
                return connected
                    && state.Snapshot.Phase is MenuPhase.Browser or MenuPhase.Lobby
                    && !state.Snapshot.Countdown;
        }
    }
    public bool CanConfirmMenus
    {
        get
        {
            lock (gate)
                return !disposed
                    && !terminalDiscovery
                    && target.Length > 0
                    && !connected
                    && lifetime is not null
                    && transport.Kind == MenuTransportKind.DirectSocket;
        }
    }

    /// <summary>Sets the application policy and revokes any previous short-lived confirmation.</summary>
    public void ConfigureNativeDiscovery(bool requireConfirmation)
    {
        lock (gate)
        {
            requireMenuConfirmation = requireConfirmation;
            menuConfirmedUntil = 0;
        }
    }

    /// <summary>The caller confirms that this pinned game is currently in menus. Never persist this permission.</summary>
    public bool ConfirmMenus()
    {
        lock (gate)
        {
            if (!CanConfirmMenus)
                return false;
            menuConfirmedUntil = milliseconds() + 30_000;
            confirmedGeneration = observationGeneration;
            // An explicit current-menu confirmation supersedes a disconnected,
            // historical gameplay state. No automatic check resumes until fresh events.
            state.Unavailable("Menu connection authorized for 30 seconds; waiting for the local listener");
            return true;
        }
    }

    bool CanDiscoverSession(long generation, CancellationToken token)
    {
        lock (gate)
        {
            if (!IsCurrent(generation, token) || terminalDiscovery)
                return false;
            if (
                state.Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing or MenuPhase.Results
                || state.Snapshot.Countdown
            )
                return false;
            if (connected && state.Snapshot.Phase is MenuPhase.Browser or MenuPhase.Lobby)
                return true;
            // Initial discovery is automatic by default. After a connection has
            // succeeded, an unknown/disconnected state cannot authorize a new
            // native read. Cached socket reconnects bypass this gate entirely.
            if (!requireMenuConfirmation && !connectedOnce && !connected)
                return true;
            return !connected && confirmedGeneration == generation && menuConfirmedUntil > milliseconds();
        }
    }

    /// <summary>Stops and drains the current provider. The next Observe call starts the new provider for the pinned process.</summary>
    public Task SetTransportAsync(IMenuTransport next)
    {
        ArgumentNullException.ThrowIfNull(next);
        CancellationTokenSource? previousLifetime;
        Task previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (ReferenceEquals(transport, next))
                return Task.CompletedTask;
            previous = runner;
            previousLifetime = lifetime;
            lifetime = null;
            transport = next;
            transportGeneration++;
            observationGeneration++;
            menuConfirmedUntil = 0;
            terminalDiscovery = false;
            ResetConnectionLocked();
            state.TransportUnavailable(
                TransportDetail(
                    next.Kind == MenuTransportKind.Disabled
                        ? "Menu observation disabled"
                        : $"Switching to {next.Label}; waiting for observation"
                )
            );
            identityDetail = "Transport changed; hash reads paused";
        }
        CancelInvalidIdentityRead();
        Cancel(previousLifetime);
        return previous;
    }

    // Lifetime totals do not reset when a view closes or an observation changes.
    public long DiscoveryBytes
    {
        get
        {
            lock (gate)
                return discoveryBytes;
        }
    }
    public long DiscoveryAttemptedBytes
    {
        get
        {
            lock (gate)
                return discoveryAttemptedBytes;
        }
    }
    public long IdentityBytes
    {
        get
        {
            lock (gate)
                return identityBytes;
        }
    }
    public long IdentityAttemptedBytes
    {
        get
        {
            lock (gate)
                return identityAttemptedBytes;
        }
    }
    public bool Connected
    {
        get
        {
            lock (gate)
                return connected;
        }
    }
    public string IdentityDetail
    {
        get
        {
            lock (gate)
                return identityDetail;
        }
    }
    public MenuSnapshot Snapshot
    {
        get
        {
            lock (gate)
                return state.Snapshot;
        }
    }
    public PlayerRosterSnapshot Players
    {
        get
        {
            lock (gate)
                return players.Snapshot;
        }
    }
    public (IReadOnlyList<LobbyPlayer>? Players, DateTimeOffset? Ended) FinishedRoster
    {
        get
        {
            lock (gate)
                return (players.LastPlayed, players.FinishedUtc);
        }
    }
    public IReadOnlyList<LobbyPlayer>? LastPlayedPlayers
    {
        get
        {
            lock (gate)
                return players.LastPlayed;
        }
    }
    public Dictionary<string, long> Counts
    {
        get
        {
            lock (gate)
                return new(state.EventCounts);
        }
    }
    public IReadOnlyList<MenuMessage> Messages
    {
        get
        {
            lock (gate)
                return state.RecentMessages;
        }
    }
    public ListingAssociation[] Listings
    {
        get
        {
            lock (gate)
                return BrowserAssociations(DateTimeOffset.UtcNow);
        }
    }
    public bool IncludeFullBodies
    {
        get
        {
            lock (gate)
                return state.IncludeFullBodies;
        }
        set
        {
            lock (gate)
            {
                if (!disposed)
                    state.IncludeFullBodies = value;
            }
        }
    }
    public bool IdentityEnabled
    {
        get
        {
            lock (gate)
                return identityEnabled;
        }
        set
        {
            lock (gate)
            {
                if (disposed || identityEnabled == value)
                    return;
                identityEnabled = value;
                identityActivationGeneration++;
                evidence = [];
                ClearSelectedEvidence();
                identityDetail = value
                    ? "Waiting for fresh custom-game list activity; hash reads paused"
                    : "Advertised hash reading off";
            }
            CancelInvalidIdentityRead();
        }
    }
    public bool FollowSelectionEnabled
    {
        get
        {
            lock (gate)
                return followSelectionEnabled;
        }
        set
        {
            lock (gate)
            {
                if (disposed || followSelectionEnabled == value)
                    return;
                followSelectionEnabled = value;
                SetLocalMap(null);
                identityActivationGeneration++;
                selected = null;
                ClearSelectedEvidence();
                selectionDetail = value ? "Waiting for a fresh highlighted lobby" : "Highlight following is off";
            }
            CancelInvalidIdentityRead();
        }
    }
    public int ListingHashPollMilliseconds
    {
        get
        {
            lock (gate)
                return (int)identityInterval.TotalMilliseconds;
        }
        set
        {
            lock (gate)
                identityInterval = TimeSpan.FromMilliseconds(
                    Math.Clamp(
                        value,
                        ObservationSettings.MinListingHashPollMilliseconds,
                        ObservationSettings.MaxListingHashPollMilliseconds
                    )
                );
        }
    }
    public int HighlightPollMilliseconds
    {
        get
        {
            lock (gate)
                return highlightPollMilliseconds;
        }
        set
        {
            lock (gate)
                highlightPollMilliseconds = Math.Clamp(
                    value,
                    ObservationSettings.MinPollMilliseconds,
                    ObservationSettings.MaxHighlightPollMilliseconds
                );
        }
    }
    public SelectedListing? Selected
    {
        get
        {
            lock (gate)
                return SelectionActiveLocked()
                    ? SelectionBinding.Current(selected, listings.Listings, DateTimeOffset.UtcNow)
                    : null;
        }
    }
    public ListingAssociation? SelectedAdvertisement
    {
        get
        {
            lock (gate)
                return SelectionBinding.Advertisement(
                    Selected,
                    BrowserAssociations(DateTimeOffset.UtcNow),
                    DateTimeOffset.UtcNow
                );
        }
    }
    public MenuSelectionView SelectionView
    {
        get
        {
            lock (gate)
                return SelectionViewLocked(true);
        }
    }

    MenuSelectionView SelectionViewLocked(bool includeAdvertisement)
    {
        var now = DateTimeOffset.UtcNow;
        var current = SelectionActiveLocked() ? SelectionBinding.Current(selected, listings.Listings, now) : null;
        var association =
            current == null || !includeAdvertisement
                ? null
                : BrowserAssociations(now)
                    .SingleOrDefault(a =>
                        a.Listing.Id == current.Listing.Id
                        && a.Listing.ConnectionId == current.Listing.ConnectionId
                        && a.Listing.Generation == current.Listing.Generation
                    );
        if (localMap != null && milliseconds() - localMapReadAt > SelectionBinding.MaximumAge.TotalMilliseconds)
            SetLocalMap(null);
        return new(current, association, selectionDetail, identityEnabled)
        {
            CreateGameOpen = createGameOpen && followSelectionEnabled,
            LocalMap = localMap,
            LocalMapRevision = localMapRevision,
        };
    }

    // Keep phase, selection and observation identity coherent for the UI.
    // Work gates only need selection metadata, not advertised-hash association.
    public MenuActivityView GetActivityView(bool includeAdvertisement = false)
    {
        lock (gate)
            return ActivityView(includeAdvertisement);
    }

    MenuActivityView ActivityView(bool includeAdvertisement) =>
        new(
            state.Snapshot,
            SelectionViewLocked(includeAdvertisement),
            connected,
            observationGeneration,
            connectionGeneration
        )
        {
            Recovery =
                observedGame is { } current
                && current.Generation == observationGeneration
                && state.Snapshot.LobbyStay > 0
                && (state.Snapshot.RecordingKey.Length == 0 || players.Snapshot.ObservedUtc != null)
                    ? new(
                        current.Game.Pid,
                        current.Game.StartedTicks,
                        players.Snapshot.RosterKey,
                        state.Snapshot.RecordingKey,
                        state.Snapshot.RecordingSha1,
                        postGame.Active?.Id ?? ""
                    )
                    {
                        SessionStartedUtc = postGame.Active?.StartedUtc,
                        SelfTag = players.Snapshot.Players.FirstOrDefault(p => p.IsSelf)?.Identity?.Display ?? "",
                        MissedStart = state.Snapshot.AttachedDuringPlay && (postGame.Active?.MissedStart ?? true),
                    }
                    : null,
        };

    public string SelectionDetail
    {
        get
        {
            lock (gate)
                return selectionDetail;
        }
    }
    public long SelectionBytes
    {
        get
        {
            lock (gate)
                return selectionBytes;
        }
    }
    public long SelectionAttemptedBytes
    {
        get
        {
            lock (gate)
                return selectionAttemptedBytes;
        }
    }

    public void ClearMessages()
    {
        lock (gate)
            state.ClearMessages();
    }

    public void Observe(int pid, long startedTicks, string executable, string processName)
    {
        string next = $"{pid}:{startedTicks}:{executable}:{processName}";
        CancellationTokenSource? previousLifetime;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // The client owns transport retries. Repeated UI polls must not
            // recreate an exhausted/failed discovery source for the same process.
            if (target == next && observedTransportGeneration == transportGeneration)
                return;
            Task previous = runner;
            previousLifetime = lifetime;
            bool processChanged = target != next;
            var processIdentity = (pid, startedTicks);
            if (bootstrapGame != processIdentity)
            {
                bootstrapGame = processIdentity;
                connectedOnce = false;
            }
            IMenuTransport selectedTransport = transport;
            observedTransportGeneration = transportGeneration;
            long generation = ++observationGeneration;
            postGame.Observe(MenuPhase.Unknown, PlayerRosterSnapshot.Empty, generation, DateTimeOffset.UtcNow);
            menuConfirmedUntil = 0;
            terminalDiscovery = false;
            ResetConnectionLocked();
            if (processChanged)
            {
                gameVersion = "";
                state.Unavailable(
                    selectedTransport.Kind == MenuTransportKind.Disabled
                        ? "Menu observation disabled"
                        : $"Connecting through {selectedTransport.Label}…"
                );
            }
            else
                state.TransportUnavailable(
                    TransportDetail(
                        selectedTransport.Kind == MenuTransportKind.Disabled
                            ? "Menu observation disabled"
                            : $"Connecting through {selectedTransport.Label}…"
                    )
                );
            target = next;
            if (selectedTransport.Kind == MenuTransportKind.Disabled)
                lifetime = null;
            else
            {
                var source = new CancellationTokenSource();
                lifetime = source;
                runner = Task.Run(() =>
                    RunAfter(
                        previous,
                        generation,
                        pid,
                        startedTicks,
                        executable,
                        processName,
                        selectedTransport,
                        source
                    )
                );
            }
        }
        CancelInvalidIdentityRead();
        Cancel(previousLifetime);
    }

    async Task RunAfter(
        Task previous,
        long generation,
        int pid,
        long startedTicks,
        string executable,
        string processName,
        IMenuTransport selectedTransport,
        CancellationTokenSource source
    )
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            { /* Old cleanup failures must not block replacement. */
            }
            source.Token.ThrowIfCancellationRequested();
            await Run(generation, pid, startedTicks, executable, processName, selectedTransport, source.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            lock (gate)
                if (ReferenceEquals(lifetime, source))
                    lifetime = null;
            source.Dispose();
        }
    }

    static void Cancel(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    (Task Completion, CancellationTokenSource? Source) BeginStop(
        string detail,
        bool dispose,
        bool processExited = false
    )
    {
        lock (gate)
        {
            if (disposed)
                return (runner, null);
            // The application polls once a second and reports "no game" every
            // time. Stopping an observer that is already stopped for the same
            // reason is not an event. Resetting here would renumber the
            // connection, lobby and roster each second, and everything keyed on
            // those numbers would rebuild itself each second for no reason.
            if (
                !dispose
                && lifetime == null
                && target.Length == 0
                && !connected
                && menuConfirmedUntil == 0
                && state.Snapshot.Phase == MenuPhase.Unknown
                && state.Snapshot.Detail == detail
                && !state.Snapshot.GameExited
            )
                return (runner, null);
            var stoppedAt = DateTimeOffset.UtcNow;
            if (processExited)
                players.Finish(stoppedAt);
            if (processExited && target.Length > 0 && postGame.FinishGame(stoppedAt) != null)
                PostGameChanged?.Invoke();
            postGame.Observe(
                MenuPhase.Unknown,
                PlayerRosterSnapshot.Empty,
                observationGeneration + 1,
                DateTimeOffset.UtcNow
            );
            disposed = dispose;
            var source = lifetime;
            lifetime = null;
            observationGeneration++;
            menuConfirmedUntil = 0;
            target = "";
            gameVersion = "";
            ResetConnectionLocked();
            state.Unavailable(detail);
            identityDetail = "Observation stopped; hash reads paused";
            if (dispose)
            {
                identityEnabled = false;
                state.IncludeFullBodies = false;
                state.ClearMessages();
            }
            return (runner, source);
        }
    }

    public void ProcessExited()
    {
        var stop = BeginStop("Waiting for Warcraft III", false, processExited: true);
        CancelInvalidIdentityRead();
        Cancel(stop.Source);
    }

    public void Stop(string detail = "Menu detection disabled") => _ = StopAsync(detail);

    public Task StopAsync(string detail = "Menu detection disabled")
    {
        var stop = BeginStop(detail, false);
        CancelInvalidIdentityRead();
        Cancel(stop.Source);
        return stop.Completion;
    }

    void ResetConnectionLocked()
    {
        idleViewportReader?.Dispose();
        idleViewportReader = null;
        scoreboardSessionId = null;
        lastScoreboardRead = null;
        browserReturn = null;
        joiningListings = [];
        joiningHostFile = "";
        joiningSelection = null;
        ClearSelectedEvidence();
        scoreSessionId = null;
        SetCreateGameWindow(false);
        connected = false;
        connectionGeneration++;
        identityActivationGeneration++;
        listings.Reset();
        evidence = [];
        selected = null;
        players.Reset(connectionGeneration);
    }

    bool IsCurrent(long generation, CancellationToken token) =>
        !disposed && generation == observationGeneration && !token.IsCancellationRequested;

    void Update(long generation, CancellationToken token, Action change)
    {
        lock (gate)
            if (IsCurrent(generation, token))
                change();
        CancelInvalidIdentityRead();
    }

    void CancelInvalidIdentityRead()
    {
        List<IdentityReadCancellation>? cancelled = null;
        lock (gate)
        {
            if (identityActivation != null && IdentityActiveLocked())
            {
                identityActivation.TrySetResult();
                identityActivation = null;
            }
            if (
                identityRead is { } current
                && (current.Activation != identityActivationGeneration || !IdentityActiveLocked())
            )
            {
                current.Retain();
                (cancelled ??= []).Add(current);
                identityRead = null;
            }
            if (
                viewportRead is { } viewport
                && !retiringViewport
                && (
                    viewport.Activation != identityActivationGeneration
                    || (readingRoom is { } room ? !room.SameStay(CurrentRoom(room.Pid)) : !ViewportActiveLocked())
                )
            )
            {
                retiringViewport = true;
                viewport.Retain();
                (cancelled ??= []).Add(viewport);
            }
            bool selectionActive = SelectionActiveLocked();
            if (
                selectionRead is { } selection
                && (selection.Activation != identityActivationGeneration || !selectionActive)
            )
            {
                selection.Retain();
                (cancelled ??= []).Add(selection);
                selectionRead = null;
            }
            if (scoreboardRead is { } board && (board.Activation != connectionGeneration || !ScoreboardActiveLocked()))
            {
                board.Retain();
                (cancelled ??= []).Add(board);
                scoreboardRead = null;
            }
            if (!selectionActive)
                selected = null;
            else if (selectionActivation != null)
            {
                selectionActivation.TrySetResult();
                selectionActivation = null;
            }
        }
        if (cancelled == null)
            return;
        foreach (var item in cancelled)
            try
            {
                item.Cancel();
            }
            finally
            {
                item.Release();
            }
    }

    string TransportDetail(string detail) =>
        detail
        + (
            (transport.Kind != MenuTransportKind.Disabled && (!connected || state.Snapshot.Phase == MenuPhase.Unknown))
            || state.Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing or MenuPhase.Results
            || state.Snapshot.Countdown
                ? " · automatic checks remain paused"
                : " · ordinary polling"
        );

    void DisconnectLocked(string detail)
    {
        if (connected)
            ResetConnectionLocked();
        state.TransportUnavailable(TransportDetail(detail));
    }

    static void Accumulate(ref long total, ref long previous, long reported)
    {
        if (reported <= previous)
            return;
        total += reported - previous;
        previous = reported;
    }

    async Task Run(
        long generation,
        int pid,
        long started,
        string executable,
        string name,
        IMenuTransport selectedTransport,
        CancellationToken token
    )
    {
        long lastDiscovery = 0,
            lastDiscoveryAttempted = 0;
        try
        {
            var game = captureGame(pid, started, executable, name);
            Update(generation, token, () =>
            {
                gameVersion = game.Version;
                observedGame = (generation, game);
            });
            using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
            var identity = ResolveIdentities(generation, game, session.Token);
            var selection = ResolveSelection(generation, game, session.Token);
            try
            {
                await selectedTransport
                    .RunAsync(
                        game,
                        connection =>
                            HandleConnectionUpdate(
                                generation,
                                selectedTransport,
                                connection,
                                ref lastDiscovery,
                                ref lastDiscoveryAttempted,
                                token
                            ),
                        message => Update(generation, token, () => HandleMessageLocked(generation, message)),
                        () => CanDiscoverSession(generation, token),
                        session.Token
                    )
                    .ConfigureAwait(false);
            }
            finally
            {
                Update(generation, token, () => DisconnectLocked($"{selectedTransport.Label} observation stopped"));
                session.Cancel();
                await Task.WhenAll(identity, selection).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            Update(generation, token, () => DisconnectLocked($"{selectedTransport.Label} observation unavailable"));
        }
    }

    void HandleConnectionUpdate(
        long generation,
        IMenuTransport selectedTransport,
        ConnectionUpdate connection,
        ref long lastDiscovery,
        ref long lastDiscoveryAttempted,
        CancellationToken token
    )
    {
        lock (gate)
        {
            // Reads still happened if their last report races Stop.
            Accumulate(ref discoveryBytes, ref lastDiscovery, connection.DiscoveryBytes);
            Accumulate(ref discoveryAttemptedBytes, ref lastDiscoveryAttempted, connection.DiscoveryAttemptedBytes);
            if (!IsCurrent(generation, token))
                return;
            terminalDiscovery =
                !connection.Connected
                && connection.State == LocalApiConnectionState.Unavailable
                && !connection.Retryable;
            if (terminalDiscovery)
                menuConfirmedUntil = 0;
            if (!connection.Connected)
                DisconnectLocked(
                    connection.FailureReason == ObservationFailureReason.DiscoveryDeferred
                        ? "Open Custom Games or a lobby, then confirm in LobbyWatch"
                        : connection.Detail
                );
            else if (!connected)
            {
                connectedOnce = true;
                menuConfirmedUntil = 0;
                ResetConnectionLocked();
                connected = true;
                state.Connected(TransportDetail($"{selectedTransport.Label} connected; waiting for state events"));
            }
        }
        CancelInvalidIdentityRead();
    }

    void HandleMessageLocked(long generation, SocketMessage message)
    {
        if (!connected)
            return;
        var previousMenu = state.Snapshot;
        var oldPhase = previousMenu.Phase;
        if (!state.Apply(message.Text, message.ReceivedUtc))
            return;
        var phase = state.Snapshot.Phase;
        string kind = state.LastMessageType;
        bool validListing =
            phase is not (MenuPhase.Loading or MenuPhase.Playing) && listings.Apply(message.Text, message.ReceivedUtc);
        if (ObserveBrowserReturn(previousMenu, kind, message.ReceivedUtc, validListing))
        {
            state.ReturnToBrowserFromLobby();
            phase = state.Snapshot.Phase;
        }
        bool wasCreating = UpdateCreateGameAndJoinStateLocked(previousMenu, oldPhase, phase, kind, message.ReceivedUtc);

        var previousRoster = players.Snapshot;
        players.Apply(message.Text, state.Snapshot, connectionGeneration, message.ReceivedUtc);
        if (phase == MenuPhase.Lobby && kind == MenuMessageTypes.GameLobbySetup)
        {
            if (state.Snapshot.LobbyPending && joiningHostFile.Length == 0 && PathPolicy.IsMap(state.Snapshot.MapFile))
                joiningHostFile = state.Snapshot.MapFile;
            UpdateBeforeJoin();
        }
        // A lobby is settled by its players, named or not; only a named
        // one can be matched to a listing (JoinedListing requires it).
        if (phase == MenuPhase.Lobby && previousRoster != players.Snapshot && players.Snapshot.Players.Count > 0)
            SettleLobbyLocked();

        if (phase == MenuPhase.Lobby && Timings != null)
        {
            bool joining = oldPhase != phase || previousMenu.LobbyStay != state.Snapshot.LobbyStay;
            if (joining || previousMenu.LobbyPending && !state.Snapshot.LobbyPending)
                Timings.Record(
                    state.Snapshot.LobbyPending ? OverlayEvent.JoinPending : OverlayEvent.JoinRoster,
                    rows: players.Snapshot.Players.Count
                );
        }

        bool postGameUpdated = UpdatePostGameLocked(generation, phase, kind, message);
        if (
            ShouldPublishObservation(previousMenu, state.Snapshot, oldPhase, phase, wasCreating, createGameOpen)
            || phase == MenuPhase.Lobby && previousRoster.Revision != players.Snapshot.Revision
        )
            PublishLobbyObservation(message.ReceivedUtc);
        if (postGameUpdated)
            PostGameChanged?.Invoke();
        if (oldPhase != state.Snapshot.Phase)
            identityActivationGeneration++;
        if (
            state.Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing or MenuPhase.Results
            || state.Snapshot.Countdown
        )
            menuConfirmedUntil = 0;
        if (state.Snapshot.Phase != MenuPhase.Browser)
            evidence = [];
    }

    bool UpdateCreateGameAndJoinStateLocked(
        MenuSnapshot previousMenu,
        MenuPhase oldPhase,
        MenuPhase phase,
        string kind,
        DateTimeOffset receivedUtc
    )
    {
        bool wasCreating = createGameOpen;
        if (
            phase != MenuPhase.Browser
            || kind is MenuMessageTypes.GameListClear or MenuMessageTypes.MultiplayerGameListFilters
        )
            SetCreateGameWindow(false);
        else if (oldPhase == MenuPhase.Browser && kind == MenuMessageTypes.MapList)
            SetCreateGameWindow(true);
        if (phase == MenuPhase.Browser && !createGameOpen)
            ObserveDownload(kind, receivedUtc);
        if (phase != MenuPhase.Lobby || previousMenu.LobbyStay != state.Snapshot.LobbyStay)
            joiningHostFile = "";
        if (!wasCreating && oldPhase == MenuPhase.Browser && phase == MenuPhase.Lobby)
        {
            // Judged at the moment of joining, not at the moment the message
            // arrived: a hash read that lands between the two is newer than
            // the message and was discarded as "from the future", so about
            // one join in thirteen of the replayed sequence lost its hash.
            var joining = DateTimeOffset.UtcNow > receivedUtc ? DateTimeOffset.UtcNow : receivedUtc;
            CaptureJoinEvidence(joining);
        }
        else if (phase != MenuPhase.Lobby || previousMenu.LobbyStay != state.Snapshot.LobbyStay)
        {
            // What the list advertised belongs to the lobby joined from
            // it, for as long as that stay lasts and no longer.
            joiningListings = [];
            joiningSelection = null;
        }
        if (phase != MenuPhase.Browser)
            ClearSelectedEvidence();
        return wasCreating;
    }

    void SettleLobbyLocked()
    {
        var menu = state.Snapshot;
        var people = players.Snapshot.Players;
        string host = menu.IsHost == true ? people.FirstOrDefault(p => p.IsSelf)?.Name ?? "" : "";
        // The lobby keeps its host and advertised hash for the whole
        // stay (MenuState carries them). The game reporting another
        // local path for the map, as it does when it saves a copy
        // under a new name, is not another lobby and must not drop
        // the listing or lose either value.
        // The first setup names the host's file. Keep it for the stay
        // even if another setup or a partial roster has since arrived.
        var joined =
            menu.JoinedListing == null ? JoinedListing(menu, people, ListingsForJoin(), joiningHostFile) : null;
        state.SettleLobby(
            host.Length > 0 ? host : joined?.Listing.Host ?? menu.Host,
            joined?.Sha1 ?? menu.LobbySha1,
            joined?.Listing
        );
        UpdateBeforeJoin();
    }

    bool UpdatePostGameLocked(long generation, MenuPhase phase, string kind, SocketMessage message)
    {
        var previousGame = postGame.Latest;
        var previousActiveId = postGame.Active?.Id;
        var ended = postGame.Observe(phase, players.Snapshot, generation, message.ReceivedUtc, state.Snapshot);
        if (previousActiveId != postGame.Active?.Id)
        {
            scoreboardSessionId = postGame.Active?.Id;
            lastScoreboardRead = null;
        }
        if (ended != null)
            scoreSessionId = ended.Id;
        else if (phase is MenuPhase.Lobby or MenuPhase.Loading or MenuPhase.Playing)
            scoreSessionId = null;
        if (
            phase == MenuPhase.Results
            && scoreSessionId != null
            && scoreSessionId == postGame.Latest?.Id
            && kind == MenuMessageTypes.UpdateScoreInfo
        )
            postGame.ApplyScore(message.Text, message.ReceivedUtc);
        return !ReferenceEquals(previousGame, postGame.Latest);
    }

    static bool ShouldPublishObservation(
        MenuSnapshot previous,
        MenuSnapshot current,
        MenuPhase oldPhase,
        MenuPhase phase,
        bool wasCreating,
        bool creating
    )
    {
        if (oldPhase != phase || wasCreating != creating)
            return true;
        if (phase != MenuPhase.Lobby)
            return false;

        bool roomChanged =
            previous.LobbyStay != current.LobbyStay
            || previous.LobbyPending != current.LobbyPending
            || previous.LobbyName != current.LobbyName
            || previous.Host != current.Host;
        bool listingChanged =
            previous.JoinedListing != current.JoinedListing
            || previous.BeforeJoin != current.BeforeJoin
            || previous.BeforeJoinWithdrawn != current.BeforeJoinWithdrawn;
        bool mapChanged =
            previous.LobbySha1 != current.LobbySha1
            || previous.MapFile != current.MapFile
            || previous.GameReportedPath != current.GameReportedPath;
        return roomChanged || listingChanged || mapChanged;
    }

    static bool SameListing(GameListing a, GameListing b) =>
        a.Id == b.Id && a.ConnectionId == b.ConnectionId && a.Generation == b.Generation && a.Name == b.Name;

    static bool HostMatches(string host, string player) =>
        player.Equals(host, StringComparison.OrdinalIgnoreCase)
        || !host.Contains('#') && player.Split('#')[0].Equals(host, StringComparison.OrdinalIgnoreCase);

    bool CanKeepJoinListing(GameListing listing, DateTimeOffset now) =>
        listings.ConnectionId == listing.ConnectionId
        && !listings.Listings.Any(row =>
            !SameListing(row, listing)
            && (
                row.Id == listing.Id
                || SelectionBinding.Fresh(row, now)
                    && row.Name == listing.Name
                    && (HostMatches(row.Host, listing.Host) || HostMatches(listing.Host, row.Host))
                    && (
                        MapFileNames.SameRelease(row.MapFile, listing.MapFile)
                        || row.MapName.Length > 0 && row.MapName == listing.MapName
                    )
            )
        );

    void ClearSelectedEvidence()
    {
        verifiedSelection = null;
        disputedSelection = null;
        downloadSelection = null;
    }

    static ListingAssociation Disputed(ListingAssociation association) =>
        association with
        {
            Status = AssociationStatus.Ambiguous,
            Sha1 = null,
            NativeBinding = null,
            Detail = "Conflicting hashes were read for this listing",
        };

    ListingAssociation[] BrowserAssociations(DateTimeOffset now, IReadOnlySet<int>? visibleIds = null)
    {
        var rows =
            visibleIds == null ? listings.Associate(evidence, now) : listings.Associate(evidence, now, visibleIds);
        if (disputedSelection is { } disputed)
        {
            int index = Array.FindIndex(rows, a => SameListing(a.Listing, disputed));
            if (index >= 0)
                rows[index] = Disputed(rows[index]);
        }
        return rows;
    }

    void RememberSelectedEvidence(DateTimeOffset now)
    {
        var current = SelectionBinding.Current(selected, listings.Listings, now);
        if (
            current != null
            && (verifiedSelection?.Association.Listing ?? downloadSelection?.Association.Listing ?? disputedSelection)
                is { } prior
            && !SameListing(current.Listing, prior)
        )
            ClearSelectedEvidence();

        var previous = verifiedSelection?.Association ?? downloadSelection?.Association;
        var listing = current?.Listing ?? previous?.Listing;
        if (
            listing == null
            || disputedSelection is { } disputed && SameListing(listing, disputed)
            || !CanKeepJoinListing(listing, now)
            || state.DownloadFile.Length > 0 && !MapFileNames.SameRelease(state.DownloadFile, listing.MapFile)
        )
            return;

        var latest = listings.Associate(evidence, now).FirstOrDefault(a => SameListing(a.Listing, listing));
        if (
            latest?.Status == AssociationStatus.Ambiguous
            || latest?.NativeBindingVerified == true
                && previous != null
                && !string.Equals(latest.Sha1, previous.Sha1, StringComparison.OrdinalIgnoreCase)
        )
        {
            ClearSelectedEvidence();
            disputedSelection = listing;
            return;
        }
        if (current == null)
            return;
        if (latest?.NativeBindingVerified == true)
            verifiedSelection = new(latest, current.ObservedUtc);
        else if (verifiedSelection is { } retained)
            verifiedSelection = retained with { SelectedUtc = current.ObservedUtc };
    }

    bool CanBindSelection(VerifiedSelection selection, DateTimeOffset now) =>
        now - selection.SelectedUtc <= SelectionHandoffLimit
        && selection.Association.EvidenceUtc is { } read
        && read <= now
        && now - read <= TimeSpan.FromSeconds(15);

    void ObserveDownload(string kind, DateTimeOffset received)
    {
        var now = DateTimeOffset.UtcNow > received ? DateTimeOffset.UtcNow : received;
        if (kind == MenuMessageTypes.ShowDownloadModal)
        {
            downloadSelection = null;
            if (
                verifiedSelection is { } proven
                && PathPolicy.IsMap(state.DownloadFile)
                && MapFileNames.SameRelease(state.DownloadFile, proven.Association.Listing.MapFile)
            )
            {
                if (
                    identityEnabled
                    && CanBindSelection(proven, now)
                    && CanKeepJoinListing(proven.Association.Listing, now)
                )
                    downloadSelection = new(proven.Association, received);
            }
            else
                verifiedSelection = null;
        }
        else if (
            kind == MenuMessageTypes.HideDownloadModal
            && downloadSelection is { ClosedUtc: null } pending
            && received >= pending.StartedUtc
        )
            downloadSelection = pending with { ClosedUtc = received };
        else if (kind is MenuMessageTypes.MultiplayerGameLeave or MenuMessageTypes.ExitedGame)
            ClearSelectedEvidence();
        else if (
            kind is MenuMessageTypes.GameList or MenuMessageTypes.GameListUpdate or MenuMessageTypes.GameListRemove
            && (verifiedSelection?.Association.Listing ?? downloadSelection?.Association.Listing) is { } offer
            && !CanKeepJoinListing(offer, now)
        )
        {
            verifiedSelection = null;
            downloadSelection = null;
        }
    }

    void CaptureJoinEvidence(DateTimeOffset now)
    {
        joiningListings = BrowserAssociations(now).Where(a => SelectionBinding.Fresh(a.Listing, now)).ToArray();
        joiningSelection = null;
        if (
            downloadSelection is { } download
            && now >= download.StartedUtc
            && now - download.StartedUtc <= DownloadHandoffLimit
            && (download.ClosedUtc is not { } closed || now >= closed && now - closed <= DownloadClosedGrace)
            && CanKeepJoinListing(download.Association.Listing, now)
        )
            joiningSelection = (download.Association, true);
        else if (
            verifiedSelection is { } proof
            && now >= proof.SelectedUtc
            && now - proof.SelectedUtc <= SelectionProvenanceLimit
            && CanKeepJoinListing(proof.Association.Listing, now)
        )
            joiningSelection = (proof.Association, CanBindSelection(proof, now));
        if (joiningSelection is not { } chosen)
            return;
        int index = Array.FindIndex(joiningListings, a => SameListing(a.Listing, chosen.Association.Listing));
        if (
            index >= 0
            && (
                joiningListings[index].Status == AssociationStatus.Ambiguous
                || joiningListings[index].NativeBindingVerified
                    && !string.Equals(
                        joiningListings[index].Sha1,
                        chosen.Association.Sha1,
                        StringComparison.OrdinalIgnoreCase
                    )
            )
        )
        {
            joiningListings[index] = Disputed(joiningListings[index]);
            joiningSelection = null;
        }
    }

    void UpdateBeforeJoin()
    {
        if (joiningSelection is not { } proof)
            return;
        var menu = state.Snapshot;
        var listing = proof.Association.Listing;
        if (
            menu.IsHost == true
            || menu.LobbyName.Length > 0 && menu.LobbyName != listing.Name
            || menu.MapFile.Length > 0 && !MapFileNames.SameRelease(menu.MapFile, listing.MapFile)
            || menu.JoinedListing is { } joined && !SameListing(joined, listing)
            || menu.LobbySha1.Length > 0
                && !string.Equals(menu.LobbySha1, proof.Association.Sha1, StringComparison.OrdinalIgnoreCase)
        )
        {
            joiningSelection = null;
            state.SetBeforeJoin(null);
        }
        else if (
            menu.LobbyName.Length > 0
            && PathPolicy.IsMap(menu.MapFile)
            && proof.Association.Sha1 is { } sha
            && proof.Association.EvidenceUtc is { } read
        )
            state.SetBeforeJoin(new(listing.Name, listing.MapFile, sha, read));
    }

    ListingAssociation[] ListingsForJoin()
    {
        if (joiningSelection is not { CanBind: true } proof || state.Snapshot.BeforeJoin == null)
            return joiningListings;
        var saved = proof.Association;
        int index = Array.FindIndex(joiningListings, a => SameListing(a.Listing, saved.Listing));
        if (index < 0)
            return [.. joiningListings, saved];
        var latest = joiningListings[index];
        if (latest.Status == AssociationStatus.Ambiguous || latest.NativeBindingVerified)
            return joiningListings;
        var candidates = joiningListings.ToArray();
        candidates[index] = saved;
        return candidates;
    }

    bool ObserveBrowserReturn(MenuSnapshot prior, string kind, DateTimeOffset received, bool validListing)
    {
        var menu = state.Snapshot;
        if (
            prior.Phase != MenuPhase.Lobby
            || menu.Phase != MenuPhase.Lobby
            || menu.LobbyStay != prior.LobbyStay
            || menu.Countdown
            || kind
                is MenuMessageTypes.SetGlueScreen
                    or MenuMessageTypes.GameLobbySetup
                    or MenuMessageTypes.LobbyCountdown
        )
        {
            browserReturn = null;
            return false;
        }

        // Opening Custom Games sends clear, filters and a full listing in that order.
        // Individual refreshes and list deltas can also arrive during an active lobby.
        if (kind == MenuMessageTypes.GameListClear)
        {
            browserReturn = (menu.LobbyStay, received, null);
            return false;
        }
        if (kind is not (MenuMessageTypes.MultiplayerGameListFilters or MenuMessageTypes.GameList))
            return false;
        var pending = browserReturn;
        browserReturn = null;
        if (
            pending is not { } reset
            || reset.Stay != menu.LobbyStay
            || received < reset.Cleared
            || received - reset.Cleared > BrowserReturnWindow
        )
            return false;
        if (kind == MenuMessageTypes.MultiplayerGameListFilters)
        {
            browserReturn = (reset.Stay, reset.Cleared, received);
            return false;
        }
        return validListing && reset.Filters is { } filters && received >= filters;
    }

    internal static ListingAssociation? JoinedListing(
        MenuSnapshot menu,
        IReadOnlyList<LobbyPlayer> players,
        IEnumerable<ListingAssociation> candidates,
        string hostFile = ""
    )
    {
        string localName = MapFileNames.Leaf(menu.MapFile),
            hostName = MapFileNames.Leaf(hostFile);
        bool savedCopy = MapFileNames.SameRelease(localName, hostName);
        bool MatchesMap(GameListing listing)
        {
            string listed = MapFileNames.Leaf(listing.MapFile);
            return listing.MapName.Length > 0 && listing.MapName == menu.MapName
                || localName.Length > 0 && localName.Equals(listed, StringComparison.OrdinalIgnoreCase)
                || savedCopy && hostName.Equals(listed, StringComparison.OrdinalIgnoreCase);
        }
        var matches = candidates
            .Where(a =>
                a.Listing.Name == menu.LobbyName
                && menu.LobbyName.Length > 0
                && MatchesMap(a.Listing)
                && (
                    menu.Host.Length == 0
                    || HostMatches(a.Listing.Host, menu.Host)
                    || HostMatches(menu.Host, a.Listing.Host)
                )
                && players.Count(p => (menu.IsHost != true || p.IsSelf) && HostMatches(a.Listing.Host, p.Name)) == 1
            )
            .Take(2)
            .ToArray();
        if (matches.Length != 1)
            return null;
        var match = matches[0];
        return match.NativeBindingVerified ? match : match with { Sha1 = null };
    }

    bool IdentityActiveLocked() =>
        !createGameOpen
        && identityEnabled
        && connected
        && state.Snapshot.Phase == MenuPhase.Browser
        && !state.Snapshot.Countdown
        && listings.Listings.Any(row => DateTimeOffset.UtcNow - row.LastSeenUtc <= TimeSpan.FromSeconds(30));

    bool SelectionActiveLocked() =>
        followSelectionEnabled
        && connected
        && state.Snapshot.Phase == MenuPhase.Browser
        && !state.Snapshot.Countdown
        && (createGameOpen || listings.Listings.Any(row => SelectionBinding.Fresh(row, DateTimeOffset.UtcNow)));

    // Socket reconnects and changes of view can both invalidate a read
    // while the reader is outside the lock.
    readonly record struct ListingReadScope(long Connection, long Activation);

    ListingReadScope CurrentListingScopeLocked() => new(connectionGeneration, identityActivationGeneration);

    bool SelectionStillActiveLocked(long generation, CancellationToken token, ListingReadScope scope) =>
        IsCurrent(generation, token) && scope == CurrentListingScopeLocked() && SelectionActiveLocked();

    bool IdentityStillActiveLocked(ListingReadScope scope, string listingConnection) =>
        scope == CurrentListingScopeLocked() && listingConnection == listings.ConnectionId && IdentityActiveLocked();

    async Task ResolveSelection(long generation, GameProcess game, CancellationToken token)
    {
        ISelectedListingReader? reader = null;
        long lastRead = 0,
            lastAttempted = 0;
        void RecordUsage()
        {
            if (reader == null)
                return;
            lock (gate)
            {
                Accumulate(ref selectionBytes, ref lastRead, reader.BytesRead);
                Accumulate(ref selectionAttemptedBytes, ref lastAttempted, reader.AttemptedBytes);
            }
        }
        try
        {
            while (!token.IsCancellationRequested)
            {
                IReadOnlyList<GameListing> before;

                ListingReadScope scope;
                bool creatingGame;
                Task? resume;
                lock (gate)
                {
                    if (!IsCurrent(generation, token))
                        return;
                    creatingGame = createGameOpen;
                    resume = SelectionActiveLocked() ? null : PauseSelectionLocked();
                    before = resume == null && !creatingGame ? listings.Listings : [];
                    scope = CurrentListingScopeLocked();
                }
                if (resume != null)
                {
                    await resume.WaitAsync(token).ConfigureAwait(false);
                    continue;
                }

                var cancellation = new IdentityReadCancellation(scope.Activation, token);
                bool attached;
                lock (gate)
                {
                    attached = SelectionStillActiveLocked(generation, token, scope);
                    if (attached)
                        selectionRead = cancellation;
                }
                if (!attached)
                {
                    cancellation.Release();
                    continue;
                }

                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    reader ??= createSelectionReader(game);
                    long started = milliseconds();
                    var result = MeasureRead(
                        reader,
                        new(IsBrowsing: true, Listings: before) { CreateGame = creatingGame },
                        cancellation.Token
                    );

                    lock (gate)
                    {
                        if (
                            SelectionStillActiveLocked(generation, token, scope)
                            && !cancellation.Token.IsCancellationRequested
                        )
                        {
                            if (creatingGame)
                                ApplyLocalSelectionLocked(result, started);
                            else
                                ApplyLobbySelectionLocked(result, before);
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested) { }
                catch (Exception)
                {
                    lock (gate)
                    {
                        if (
                            IsCurrent(generation, token)
                            && scope == CurrentListingScopeLocked()
                            && !cancellation.Token.IsCancellationRequested
                        )
                            ClearFailedSelectionLocked();
                    }
                }
                finally
                {
                    RecordUsage();
                    lock (gate)
                        if (ReferenceEquals(selectionRead, cancellation))
                            selectionRead = null;
                    cancellation.Release();
                }
                await waitForSelectionPoll(
                        creatingGame ? CreateGameSelectionPollMilliseconds : HighlightPollMilliseconds,
                        token
                    )
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            RecordUsage();
            reader?.Dispose();
        }
    }

    Task PauseSelectionLocked()
    {
        selected = null;
        if (followSelectionEnabled)
            selectionDetail = "Highlight following paused outside fresh Custom Games listings";
        selectionActivation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return selectionActivation.Task;
    }

    void ClearFailedSelectionLocked()
    {
        bool hadSelection = selected != null;
        selected = null;
        SetLocalMap(null);
        selectionDetail = "Selection unavailable; no current highlight accepted";
        if (hadSelection)
            PublishLobbyObservation(DateTimeOffset.UtcNow);
    }

    void ApplyLocalSelectionLocked(SelectionReadResult result, long started)
    {
        localMapReadAt = started;
        SetLocalMap(milliseconds() - started <= SelectionBinding.MaximumAge.TotalMilliseconds ? result.LocalMap : null);
        selectionDetail = result.Detail;
    }

    void ApplyLobbySelectionLocked(SelectionReadResult result, IReadOnlyList<GameListing> before)
    {
        var priorListing = selected?.Listing;
        var now = DateTimeOffset.UtcNow;
        selected = SelectionBinding.Bind(result.Observation, before, listings.Listings, now);
        RememberSelectedEvidence(now);
        selectionDetail =
            selected == null && result.Observation != null
                ? "Highlighted lobby is no longer in the fresh listing set"
                : result.Detail;

        bool changed =
            priorListing == null ? selected != null : selected == null || !SameListing(priorListing, selected.Listing);
        if (changed)
            PublishLobbyObservation(now);
    }

    async Task ResolveIdentities(long generation, GameProcess game, CancellationToken token)
    {
        IIdentityObservationReader? reader = null;
        long lastRead = 0,
            lastAttempted = 0;
        void RecordUsage()
        {
            if (reader == null)
                return;
            lock (gate)
            {
                Accumulate(ref identityBytes, ref lastRead, reader.BytesRead);
                Accumulate(ref identityAttemptedBytes, ref lastAttempted, reader.AttemptedBytes);
            }
        }
        void CloseReader()
        {
            if (reader == null)
                return;
            try
            {
                RecordUsage();
            }
            finally
            {
                reader.Dispose();
                reader = null;
                lastRead = lastAttempted = 0;
            }
        }
        try
        {
            while (!token.IsCancellationRequested)
            {
                ListingReadScope scope;
                string listingConnection;
                IReadOnlyList<GameListing> rows;
                Task? resume;
                lock (gate)
                {
                    if (!IsCurrent(generation, token))
                        return;

                    resume = IdentityActiveLocked() ? null : PauseIdentitiesLocked();
                    scope = CurrentListingScopeLocked();
                    listingConnection = listings.ConnectionId;
                    rows = resume == null ? listings.Listings : [];
                }
                if (resume != null)
                {
                    await resume.WaitAsync(token).ConfigureAwait(false);
                    continue;
                }
                var cancellation = new IdentityReadCancellation(scope.Activation, token);
                CancellationToken readToken = cancellation.Token;
                bool attached;
                lock (gate)
                {
                    attached = IsCurrent(generation, token) && IdentityStillActiveLocked(scope, listingConnection);
                    if (attached)
                        identityRead = cancellation;
                }
                if (!attached)
                {
                    cancellation.Release();
                    continue;
                }
                bool failed = false;
                try
                {
                    readToken.ThrowIfCancellationRequested();
                    reader ??= createReader(game);
                    readToken.ThrowIfCancellationRequested();
                    IdentityReadSnapshot result;
                    try
                    {
                        result = reader.Step(rows, readToken);
                    }
                    finally
                    {
                        RecordUsage();
                    }
                    Update(generation, token, () =>
                    {
                        if (IdentityStillActiveLocked(scope, listingConnection))
                            ApplyIdentitiesLocked(result);
                    });
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                // A view/phase/connection change pauses this activation.
                // Keep its reader cache and resume without a fault backoff.
                catch (OperationCanceledException) when (readToken.IsCancellationRequested) { }
                catch (Exception)
                {
                    failed = true;
                    CloseReader();
                    Update(generation, token, () =>
                    {
                        if (scope == CurrentListingScopeLocked())
                        {
                            evidence = [];
                            identityDetail = "Read-only hash discovery unavailable; no elevation requested";
                        }
                    });
                }
                finally
                {
                    lock (gate)
                        if (ReferenceEquals(identityRead, cancellation))
                            identityRead = null;
                    cancellation.Release();
                }
                if (failed)
                    await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                // Preserve the reader's cache. Step closes its native handle before returning.
                TimeSpan delay;
                lock (gate)
                    delay = identityInterval;
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            CloseReader();
        }
    }

    Task PauseIdentitiesLocked()
    {
        evidence = [];
        if (identityEnabled)
            identityDetail = "Waiting for fresh custom-game list activity; hash reads paused";
        // Register under the same lock as socket and preference changes.
        // No periodic wakeups while out of the browser or without fresh rows.
        identityActivation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return identityActivation.Task;
    }

    void ApplyIdentitiesLocked(IdentityReadSnapshot result)
    {
        var previousDigest = verifiedSelection?.Association.Sha1;
        var previousDispute = disputedSelection;
        evidence = result.Evidence;
        var now = DateTimeOffset.UtcNow;
        RememberSelectedEvidence(now);
        ListingsObserved?.Invoke(BrowserAssociations(now), now);
        identityDetail = result.Detail + $" · {result.Evidence.Count} candidates";

        bool digestChanged = previousDigest != verifiedSelection?.Association.Sha1;
        if (selected != null && (digestChanged || previousDispute != disputedSelection))
            PublishLobbyObservation(now);
    }

    public ValueTask DisposeAsync()
    {
        var stop = BeginStop("Menu observer disposed", true);
        CancelInvalidIdentityRead();
        Cancel(stop.Source);
        return new ValueTask(stop.Completion);
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
