using LobbyWatch;

internal sealed partial class MainForm
{
    FolderCheckForm? FolderCheck => workspaces.GetValueOrDefault(WorkspaceId.FolderCheck) as FolderCheckForm;

    void ShowFolderCheck()
    {
        var page = (FolderCheckForm)OpenWorkspace(WorkspaceId.FolderCheck, () =>
            new FolderCheckForm(settings.MapsFolder, CheckMapFolder, CancelCurrentScan, RefreshRows)
        );
        page.SetBusy(scanning || folderScanning);
    }

    internal async Task CheckMapFolder(string folder)
    {
        if (scanning || folderScanning)
            return;
        var page = FolderCheck;
        var service = new MapFolderReview(catalog, official, scanner.RulesVersion);
        MapReviewResult? completed = null;
        page?.BeginCheck();
        var (token, _) = BeginScan("Checking map folder");
        try
        {
            var listing = await Task.Run(() => MapFolderReview.ListFiles(folder, false, token), token);
            token.ThrowIfCancellationRequested();
            if (
                listing.Bytes > LocalMapsForm.LargeFolderBytes
                && !ConfirmedFolder(new(listing.Root, false))
                && MessageBox.Show(
                    page is { TopLevel: true } ? page : this,
                    $"Check {listing.Paths.Count:N0} maps ({listing.Bytes / 1_000_000_000d:N1} GB) in {listing.Root}?",
                    "Check map folder",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.OK
            )
                return;

            void Report((int Done, int Total) p)
            {
                if (IsDisposed || scanCancellation?.Token != token || token.IsCancellationRequested)
                    return;
                ShowFolderProgress(p.Done, p.Total);
            }
            Report((0, listing.Paths.Count));
            var updates = new Progress<(int Done, int Total)>(Report);
            var result = await Task.Run(() => service.ScanAsync(listing, token, updates), token);
            token.ThrowIfCancellationRequested();
            completed = result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            EndScan();
            if (!IsDisposed && !closing.IsCancellationRequested)
            {
                operation.Text = "Ready";
                page?.EndCheck(completed, service);
                if (completed != null)
                    RefreshRows();
            }
        }
    }

    void ShowFolderProgress(int done, int total)
    {
        activity.Style = ProgressBarStyle.Continuous;
        activity.Maximum = Math.Max(1, total);
        activity.Value = done;
        operationStage = $"{done:N0} of {total:N0} maps";
        FolderCheck?.Report(done, total);
        RenderProgress();
    }

    void CancelCurrentScan()
    {
        scanCancellation?.Cancel();
        RenderProgress();
        cancelScan.Enabled = false;
    }

    (CancellationToken Token, IProgress<string> Progress) BeginScan(
        string subject,
        CancellationToken userCancellation = default,
        Action<string>? stageChanged = null
    )
    {
        scanning = true;
        diagnosticError = null;
        var cancellation = scanCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            closing.Token,
            userCancellation
        );
        operationStarted = DateTime.UtcNow;
        operationStage = "Starting";
        operationSubject = subject;
        operation.ForeColor = AppTheme.Ink;
        activity.Style = ProgressBarStyle.Marquee;
        activity.Visible = true;
        cancelScan.Visible = true;
        cancelScan.Enabled = true;
        UpdateActionAvailability();
        heartbeat.Start();
        RenderProgress();
        var progress = new Progress<string>(stage =>
        {
            if (ReferenceEquals(scanCancellation, cancellation) && !IsDisposed)
            {
                operationStage = stage;
                RenderProgress();
                stageChanged?.Invoke(stage);
            }
        });
        return (cancellation.Token, progress);
    }

    void EndScan()
    {
        if (!IsDisposed)
            scanTiming.ShowFacts("", "");
        scanning = false;
        if (!IsDisposed)
        {
            operation.ForeColor = AppTheme.Muted;
            heartbeat.Stop();
            activity.Visible = false;
            cancelScan.Visible = false;
            cancelScan.Enabled = false;
            UpdateActionAvailability();
        }
        scanCancellation?.Dispose();
        scanCancellation = null;
    }

    void RenderProgress()
    {
        if (scanning)
        {
            bool cancelling = scanCancellation?.IsCancellationRequested == true;
            int seconds = (int)(DateTime.UtcNow - operationStarted).TotalSeconds;
            operation.Text = cancelling ? "Cancelling…" : operationSubject;
            FolderCheck?.ShowTime(seconds, cancelling);
            scanTiming.ShowFacts(operationStage, $"{seconds}s");
            FitScanTiming();
        }
    }

    string operationSubject = "";

    /// <summary>Records a finished scan for a fixture file, as the scanner would, without running it.</summary>
    internal void DiagnosticSaveScan(string sha256, string sha1, string verdict, string coverage, string reportText)
    {
        catalog.SaveScan(
            new(
                sha256,
                ScanService.EngineVersion,
                scanner.RulesVersion,
                verdict,
                coverage,
                "{}",
                reportText,
                DateTime.UtcNow,
                sha1
            )
        );
        catalog.Decide(sha256, "analyzed");
        RefreshRows();
    }

    bool ConfirmedFolder(MapFolderScope scope) =>
        settings.ConfirmedLargeMapFolders.Any(saved =>
            saved != null
            && saved.IncludeSubfolders == scope.IncludeSubfolders
            && scope.Root.Equals(saved.Root, StringComparison.OrdinalIgnoreCase)
        );

    void ShowLocalMaps() => OpenLocalMapsPage();

    LocalMapsForm OpenLocalMapsPage() =>
        (LocalMapsForm)OpenWorkspace(WorkspaceId.LocalMaps, () =>
            new LocalMapsForm(
                preview ? Path.Combine(state, "Sample maps", "Download") : settings.MapsFolder,
                catalog,
                scanner,
                official,
                RefreshRows,
                settings.Presentation.SplitLocalMapSearch,
                settings.Presentation.MapArtwork
            )
            {
                OpenCatalog = OpenLocalCatalog,
                TrustedColor = ColorTranslator.FromHtml(settings.Presentation.Trusted.ColorRgb),
                AdvancedMode = settings.Presentation.AdvancedMode,
                IsConfirmed = ConfirmedFolder,
                RememberFolder = scope =>
                {
                    var next = settings.DeepClone();
                    next.ConfirmedLargeMapFolders.Add(scope);
                    settingsStore.Save(next);
                    settings.ConfirmedLargeMapFolders = next.ConfirmedLargeMapFolders;
                },
            }
        );

    internal bool TryBeginLibraryAnalysis()
    {
        if (scanning || folderScanning)
            return false;
        folderScanning = true;
        UpdateActionAvailability();
        return true;
    }

    internal void EndLibraryAnalysis()
    {
        folderScanning = false;
        if (!IsDisposed && !servicesDisposed)
            UpdateActionAvailability();
    }

    bool sourceRefreshing;

    async Task RefreshOfficial(bool force = false, string? source = null)
    {
        if (preview || sourceRefreshing || closing.IsCancellationRequested || !force && !catalogs.NeedsRefresh)
            return;
        sourceRefreshing = true;
        try
        {
            RefreshCatalogPages(busyOnly: true);
            var before = official.Snapshot;
            long definitions = official.DefinitionsRevision;
            await catalogs.Refresh(force, closing.Token, source);
            if (closing.IsCancellationRequested)
                return;
            // A new upload warrants another opt-in check. A timestamp refresh by itself does not.
            if (
                definitions != official.DefinitionsRevision
                || !before.Releases.SequenceEqual(official.Snapshot.Releases)
            )
            {
                ResetReleaseOffers();
            }
        }
        catch (Exception e)
        {
            if (force && !closing.IsCancellationRequested)
                ShowError(e);
        }
        finally
        {
            sourceRefreshing = false;
            if (!closing.IsCancellationRequested)
                CatalogsChanged(notify: true);
        }
    }

    void ResetReleaseOffers()
    {
        checkedMapFolder = null;
        pendingLargeFolder = null;
        startupScan?.Cancel();
        pendingUpdates = null;
        mapUpdates.SetVisible(false);
    }

    void CatalogsChanged(bool notify = false)
    {
        FolderCheck?.RefreshOffers();
        foreach (var row in maps.Values.Where(r => r.Hash.Length == 64))
        {
            UpdateStatus(row);
            if (notify)
                NotifyMap(row);
        }
        RefreshRows();
        RefreshCatalogPages();
    }
}
