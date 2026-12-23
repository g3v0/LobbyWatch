using LobbyWatch;

internal sealed partial class MainForm
{
    CancellationTokenSource? indexCancellation;
    MapDirectoryIndex? directoryIndex;

    void StopDirectoryIndex()
    {
        indexCancellation?.Cancel();
        indexCancellation = null;
        directoryIndex = null;
    }

    void StartDirectoryIndex()
    {
        StopDirectoryIndex();
        if (
            preview
            || !settings.MonitoringEnabled
            || !settings.Observation.OpenMapDetectionEnabled
            || !Directory.Exists(settings.MapsFolder)
        )
            return;
        var index = directoryIndex = new(catalog, settings.MapsFolder);
        var cancellation = indexCancellation = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        _ = MonitorIndex(index, cancellation);
    }

    async Task MonitorIndex(MapDirectoryIndex index, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Run(() => index.Run(cancellation.Token));
        }
        catch (Exception error)
            when (cancellation.IsCancellationRequested && error is OperationCanceledException or ObjectDisposedException
            ) { }
        catch (IOException error)
        {
            diagnosticError = error.Message;
        }
        finally
        {
            if (ReferenceEquals(indexCancellation, cancellation))
                indexCancellation = null;
            cancellation.Dispose();
        }
    }

    readonly MapDiscovery discovery = new();
    long displayedInventoryRevision;

    // The library streams its own rows. The history and evidence windows only
    // need to recompute title comparisons once the current folder job finishes.
    long InventoryForDisplay =>
        workspaces.GetValueOrDefault(WorkspaceId.LocalMaps) is LocalMapsForm { IsProcessing: true }
            ? displayedInventoryRevision
            : displayedInventoryRevision = catalog.InventoryRevision;

    long nextPresenceCheck;
    string lastPresencePath = "";
    bool checkingPresence;

    async Task CheckLocalPresence(MapRow row, FileFingerprint file, string root)
    {
        checkingPresence = true;
        lastPresencePath = row.Path;
        nextPresenceCheck = Environment.TickCount64 + 10000;
        try
        {
            if (
                await Task.Run(() => Fingerprints.IsCurrent(file, root), closing.Token)
                || closing.IsCancellationRequested
                || !AutomaticAllowed
                || settings.MapsFolder != root
                || !ReferenceEquals(fingerprints.GetValueOrDefault(row.Path), file)
                || !row.VerifiedForActivity(CurrentActivity.Key)
            )
                return;
            catalog.ForgetLocation(file);
            InvalidateMap(row, MapVerificationReason.FileMetadataChanged);
            RefreshRows();
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!closing.IsCancellationRequested)
                MonitoringError(error.Message);
        }
        finally
        {
            checkingPresence = false;
        }
    }

    void DiscoverLocalMaps(MapActivity activity, IEnumerable<string> changes, IEnumerable<string>? heldPaths = null)
    {
        if (!AutomaticAllowed)
            return;
        string[] known =
            activity.AdvertisedSha1.Length == 40
                ? official
                    .Snapshot.Identities(catalog.LookupSha1(activity.AdvertisedSha1), activity.AdvertisedSha1)
                    .ToArray()
                : [];
        var indexed =
            activity.AdvertisedSha1.Length == 40 ? catalog.Locations(activity.AdvertisedSha1).Select(f => f.Path) : [];
        var locations = (heldPaths ?? [])
            .Concat(indexed)
            .Concat(
                fingerprints
                    .Values.Where(f => f.Sha1 == activity.AdvertisedSha1 && f.Sha1.Length == 40)
                    .Select(f => f.Path)
            )
            .Concat(
                maps.Values.Where(r => known.Contains(r.DetailsHash, StringComparer.OrdinalIgnoreCase))
                    .Select(r => r.Path)
            );
        bool probeDue = !checkingPresence && Environment.TickCount64 >= nextPresenceCheck;
        (MapRow Row, FileFingerprint File)? first = null,
            following = null;
        foreach (
            var (candidate, force) in discovery.Plan(
                activity,
                settings.MapsFolder,
                changes,
                locations,
                known,
                DateTimeOffset.UtcNow
            )
        )
        {
            if (!force && hashScheduler.HasPending(candidate.Path))
                continue;
            if (!maps.TryGetValue(candidate.Path, out var row))
                maps[candidate.Path] = row = new() { Path = candidate.Path };
            // Events are hints. Recheck one settled path without changing its UI on a cache hit.
            if (
                !force
                && watcher?.EnableRaisingEvents == true
                && row.LocalDiscovery
                && row.VerifiedForActivity(activity.Key)
                && fingerprints.TryGetValue(row.Path, out var verified)
            )
            {
                if (probeDue)
                {
                    var order = StringComparer.OrdinalIgnoreCase;
                    if (first == null || order.Compare(row.Path, first.Value.Row.Path) < 0)
                        first = (row, verified);
                    if (
                        order.Compare(row.Path, lastPresencePath) > 0
                        && (following == null || order.Compare(row.Path, following.Value.Row.Path) < 0)
                    )
                        following = (row, verified);
                }
                continue;
            }
            bool newSelection = candidate.SelectedFile && row.ActivityKey != activity.Key;
            if (row.ActivityKey != activity.Key || !row.LocalDiscovery)
            {
                row.BeginVerification(MapVerificationReason.LocalMapDiscovered);
                row.VerifiedActivityKey = "";
                row.BoundSha1 = "";
                row.BoundSha256 = "";
                row.AdvertisementMismatch = "";
                row.Observation = MapFileObservation.WaitingForLocalMap;
            }
            if (force)
                row.BeginVerification(MapVerificationReason.DownloadChanged, true);
            row.ActivityKey = activity.Key;
            row.LocalDiscovery = true;
            QueueHash(
                candidate.Path,
                force ? MapVerificationReason.DownloadChanged : "local_map_probe",
                force || newSelection
            );
        }
        if ((following ?? first) is { } probe)
            _ = CheckLocalPresence(probe.Row, probe.File, settings.MapsFolder);
    }

    bool CanVerify(MapRow row, MapActivity activity) => discovery.CanVerify(row, activity, settings.MapsFolder);

    internal void DiagnosticDiscoveryActivity(MapActivity activity, string root)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Fixture activity is only allowed in an isolated preview");
        diagnosticActivity = activity;
        if (settings.MapsFolder != root)
        {
            settings.MapsFolder = root;
            ResetWatcher();
        }
        hashScheduler.SetPaused(!AutomaticAllowed);
        if (!AutomaticAllowed)
            hashCancellation?.Cancel();
        RefreshRows();
    }

    internal void DiagnosticDiscoveryTick(params string[] changes)
    {
        if (!preview || diagnosticActivity == null)
            throw new InvalidOperationException("No fixture activity");
        DiscoverLocalMaps(CurrentActivity, changes);
        FlushWatcherChanges();
        if (AutomaticAllowed && !hashing)
            _ = ProcessHashes();
        RefreshRows();
    }

    internal MapRow? DiagnosticDiscoveryRow(string path) => maps.GetValueOrDefault(path);

    internal void DiagnosticDiscoveryHandle(OpenMap map)
    {
        if (
            !preview
            || diagnosticActivity == null
            || !AutomaticAllowed
            || !LocalMapPaths.IsCandidate(map.Path, settings.MapsFolder)
        )
            throw new InvalidOperationException("Handle fixtures require an active isolated discovery context");
        ApplyHandleSnapshot(CurrentActivity, [map], complete: true);
        RefreshRows();
    }

    internal string DiagnosticCurrentMapText => currentMapText;
}
