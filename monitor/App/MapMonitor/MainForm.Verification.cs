using System.Diagnostics;
using LobbyWatch;

internal sealed partial class MainForm
{
    void QueueHash(string path, string reason = "requested", bool forceHash = false)
    {
        if (forceHash)
            hashScheduler.Invalidate(path, reason);
        else
            hashScheduler.Request(path, reason);
        hashScheduler.SetPaused(!AutomaticAllowed);
        if (!hashing && AutomaticAllowed)
            _ = ProcessHashes();
    }

    async Task ProcessHashes()
    {
        if (hashing || !AutomaticAllowed || hashScheduler.Snapshot.PendingPaths == 0)
            return;
        hashing = true;
        try
        {
            while (AutomaticAllowed && !closing.IsCancellationRequested)
            {
                // Let a burst of file notifications settle before claiming the next read.
                await Task.Delay(350, closing.Token);
                hashScheduler.SetPaused(!AutomaticAllowed);
                if (!AutomaticAllowed || !hashScheduler.TryStart(DateTimeOffset.UtcNow, out var work))
                    break;
                await VerifyScheduledMap(work);
            }
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { }
        finally
        {
            hashing = false;
            if (!closing.IsCancellationRequested)
                RefreshRows();
        }
    }

    async Task VerifyScheduledMap(MapHashWork work)
    {
        string path = work.Path;
        var activity = CurrentActivity;
        if (!maps.TryGetValue(path, out var row) || !CanVerify(row, activity))
        {
            hashScheduler.Forget(path, "map_context_ended");
            hashScheduler.Complete(work, MapHashOutcome.Cancelled, DateTimeOffset.UtcNow);
            return;
        }

        var candidate = row.LocalDiscovery ? discovery.Get(path, activity, settings.MapsFolder) : null;
        var lobby =
            activity.Kind == MapActivityKind.Lobby ? previewMenuView ?? menuObserver.GetActivityView(true) : null;
        if (row.Hash.Length != 64)
            row.StartVerification();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        var token = cancellation.Token;
        hashingPath = path;
        hashCancellation = cancellation;

        bool IsCurrentObservation()
        {
            if (!hashScheduler.IsTracking(work) || !ReferenceEquals(row, maps.GetValueOrDefault(path)))
                return false;
            var current = CurrentActivity;
            return current.Key == activity.Key
                && (candidate == null || ReferenceEquals(candidate, discovery.Get(path, current, settings.MapsFolder)));
        }

        void CheckObservation()
        {
            token.ThrowIfCancellationRequested();
            if (!AutomaticAllowed || !IsCurrentObservation())
                throw new OperationCanceledException();
        }

        var timings = lobby == null ? null : menuObserver.Timings;
        long started = Stopwatch.GetTimestamp();
        var outcome = OverlayEvent.FileCancelled;
        timings?.Record(OverlayEvent.FileCheck);
        try
        {
            CheckObservation();
            var fingerprint = work.ForceHash ? null : await ReadReusableFingerprint(path, candidate, token);
            bool reused = fingerprint != null;
            if (fingerprint == null)
            {
                CheckObservation();
                if (row.Hash.Length == 64)
                {
                    row.BeginVerification(MapVerificationReason.FileMetadataChanged, true);
                    row.StartVerification();
                }
                hashStarts++;
                fingerprint = await Task.Run(
                    () => Fingerprints.Hash(path, token, candidate?.Root, candidate?.SelectedFile == true),
                    token
                );
            }
            CheckObservation();
            if (
                row.Observation == MapFileObservation.HeldOpen
                && row.Identity.Length > 0
                && fingerprint.Identity != row.Identity
            )
                throw new IOException(
                    "The path now refers to different bytes than the game handle; waiting for reselection"
                );
            FlushWatcherChanges(fingerprint);
            token.ThrowIfCancellationRequested();
            if (!hashScheduler.Complete(work, MapHashOutcome.Success, DateTimeOffset.UtcNow).AcceptResult)
                return;

            if (reused)
                hashReuses++;
            StoreVerifiedMap(path, row, fingerprint, candidate, activity, lobby);
            outcome = reused ? OverlayEvent.FileReused : OverlayEvent.FileHash;
        }
        catch (OperationCanceledException)
        {
            hashScheduler.SetPaused(!AutomaticAllowed);
            bool current = IsCurrentObservation();
            if (current && !work.ForceHash && row.VerifiedForActivity(activity.Key))
                hashScheduler.Forget(path, "verified_probe_cancelled");
            hashScheduler.Complete(work, MapHashOutcome.Cancelled, DateTimeOffset.UtcNow);
            if (current && !closing.IsCancellationRequested)
                row.InterruptVerification(AutomaticAllowed);
        }
        catch (Exception error)
        {
            outcome = OverlayEvent.FileFailed;
            bool current = IsCurrentObservation();
            hashScheduler.Complete(
                work,
                current ? MapHashOutcome.Failure : MapHashOutcome.Cancelled,
                DateTimeOffset.UtcNow
            );
            if (current)
                row.FailVerification(error.Message, AutomaticAllowed);
        }
        finally
        {
            timings?.Record(outcome, started);
            hashCancellation = null;
            hashingPath = null;
        }
        if (!closing.IsCancellationRequested)
            RefreshRows();
    }

    async Task<FileFingerprint?> ReadReusableFingerprint(
        string path,
        MapDiscoveryCandidate? candidate,
        CancellationToken token
    )
    {
        var prior =
            candidate?.SelectedFile == true
                ? pickerFiles
                    .Values.FirstOrDefault(e => e.Fingerprint != null && SamePath(e.Fingerprint.Path, path))
                    ?.Fingerprint
                : null;
        prior ??= fingerprints.GetValueOrDefault(path) ?? catalog.Location(path);
        if (prior == null)
            return null;
        stampReads++;
        var stamp = await Task.Run(
            () => Fingerprints.ReadStamp(path, out _, candidate?.Root, candidate?.SelectedFile == true),
            token
        );
        return Fingerprints.Matches(prior, stamp) ? prior : null;
    }

    void StoreVerifiedMap(
        string path,
        MapRow row,
        FileFingerprint fingerprint,
        MapDiscoveryCandidate? candidate,
        MapActivity activity,
        MenuActivityView? lobby
    )
    {
        try
        {
            fingerprints[path] = fingerprint;
            row.Hash = fingerprint.Sha256;
            if (candidate != null)
            {
                // Definitions and indexed hashes may have changed while the file was being
                // read. Resolve the advertisement before recording this new local alias.
                if (candidate.Sha1.Length == 40)
                    candidate = candidate with
                    {
                        KnownSha256 = official
                            .Snapshot.Identities(catalog.LookupSha1(candidate.Sha1), candidate.Sha1)
                            .ToArray(),
                    };
                MapDiscovery.Bind(row, candidate, fingerprint, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catalog.RecordFingerprint(fingerprint);
            UpdateStatus(row);
            row.AcceptVerification(DateTimeOffset.UtcNow);
            if (lobby != null)
                visits.RecordCheckedFile(lobby, activity.AdvertisedSha1, CheckedLobbyFile(activity));
            if (!preview)
                _ = RefreshOfficial();
            catalog.SaveHistory(path, LobbyWatch.Json.Write(row));
            NotifyMap(row);
        }
        catch (Exception error)
        {
            diagnosticError = error.ToString();
            row.Status = "Result storage unavailable";
            row.AcceptVerification(DateTimeOffset.UtcNow);
        }
    }

    // A tray or sound alert names the lobby. Its checked file must identify
    // the same map as the card, including when several files share a SHA-1.
    internal bool FileMatchesLobby(string advertised, MapRow row) =>
        fingerprints.TryGetValue(row.Path, out var actual)
        && actual.Sha1.Equals(advertised, StringComparison.OrdinalIgnoreCase)
        && VisitReputation(advertised)?.Matches is [var match]
        && match.Sha256.Equals(row.Hash, StringComparison.OrdinalIgnoreCase)
        && actual.Sha256.Equals(row.Hash, StringComparison.OrdinalIgnoreCase);

    void NotifyMap(MapRow row)
    {
        if (!notifications || !AutomaticAllowed)
            return;
        var activity = CurrentActivity;
        if (
            activity.Kind is MapActivityKind.Highlight or MapActivityKind.CreateGame
            || !activity.Contains(row, settings.MapsFolder)
            || row.Observation is not (MapFileObservation.HeldOpen or MapFileObservation.LocalFile)
            || row.Hash.Length != 64
        )
            return;
        if (
            activity.Kind is (MapActivityKind.Lobby or MapActivityKind.Match)
            && !FileMatchesLobby(activity.AdvertisedSha1, row)
        )
            return;
        var display = DisplayFor(row);
        if (display.Category == MapDisplayCategory.Unknown && sourceRefreshing)
            return;
        var verdict = CompactMapStatus.From(display, flags: row.Flags);
        // An identity warning alerts like "Review required", as it did when it stood in for the verdict.
        if (
            (row.Flags & ~MapFlagText.VersionInfo) != 0
            && display.Category is not (MapDisplayCategory.KnownCheat or MapDisplayCategory.ReviewRequired)
        )
            display = PresentationPolicy.ForReview(
                MapFlagText.Joined(row.Flags),
                "A publisher lists this file name, and this file is not one it lists. This alone does not show cheat content.",
                settings.Presentation,
                row.Hash
            );
        if (!display.TrayEnabled && !display.SoundEnabled)
            return;
        string key = $"alert:{display.Category}:{row.Hash}:{ScanService.EngineVersion}:{scanner.RulesVersion}";
        if (
            catalog.WasPrompted(key)
            || (display.Category == MapDisplayCategory.Unknown && catalog.WasPrompted(row.Hash))
        )
            return;
        catalog.Decide(key, "notified");
        if (display.Category == MapDisplayCategory.Unknown)
            catalog.Decide(row.Hash, "prompted");
        if (display.TrayEnabled)
        {
            var notice = new SelectedLobbyDisplay(
                Prefer(activity.LobbyName, Prefer(activity.MapName, row.Name)),
                verdict.Caption,
                "",
                verdict.ColorRgb,
                true
            )
            {
                Flags = row.Flags,
                MapName = activity.MapName,
                HostName = activity.Host,
            }.Notification();
            notificationPath = row.Path;
            tray.ShowBalloonTip(
                settings.Presentation.DurationSeconds * 1000,
                notice.Title,
                notice.Text,
                display.Category is MapDisplayCategory.KnownCheat or MapDisplayCategory.ReviewRequired
                    ? ToolTipIcon.Warning
                    : ToolTipIcon.Info
            );
        }
        if (display.SoundEnabled)
            StatusAlertSound.TryPlay(display.Category, true);
    }

    void UpdateStatus(MapRow row)
    {
        row.Display = ResolveDisplay(row);
        row.Status = CompactMapStatus.From(row.Display, flags: row.Flags).Caption;
        row.RememberVerifiedResult();
    }
}
