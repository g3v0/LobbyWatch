using LobbyWatch;

internal sealed partial class MainForm
{
    async Task PickFolderToCheck()
    {
        using var dialog = new FolderBrowserDialog
        {
            InitialDirectory = settings.MapsFolder,
            ShowNewFolderButton = false,
            UseDescriptionForTitle = true,
            Description = "Check map files in this folder only",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await CheckMapFolder(dialog.SelectedPath);
    }

    internal async Task CheckMapFolder(string folder)
    {
        if (scanning || folderScanning)
            return;
        var (token, progress) = BeginScan("Checking map folder");
        var service = new MapFolderReview(catalog, official, scanner.RulesVersion);
        MapReviewResult result;
        try
        {
            var listing = await Task.Run(() => MapFolderReview.ListFiles(folder, false, token), token);
            token.ThrowIfCancellationRequested();
            if (
                listing.Bytes > LocalMapsForm.LargeFolderBytes
                && !ConfirmedFolder(new(listing.Root, false))
                && MessageBox.Show(
                    this,
                    $"Check {listing.Paths.Count:N0} maps ({listing.Bytes / 1_000_000_000d:N1} GB) in {listing.Root}?",
                    "Check map folder",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.OK
            )
                return;
            var updates = new Progress<(int Done, int Total)>(p =>
                progress.Report($"{p.Done:N0} of {p.Total:N0} maps")
            );
            result = await Task.Run(() => service.ScanAsync(listing, token, updates), token);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            EndScan();
            if (!IsDisposed)
                operation.Text = "Ready";
        }
        if (IsDisposed || closing.IsCancellationRequested)
            return;
        using var review = new MapReviewForm(result, service, simple: true);
        review.ShowDialog(this);
        if (!IsDisposed && !servicesDisposed)
            RefreshRows();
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
            operation.Text = operationSubject;
            scanTiming.ShowFacts(operationStage, $"{(int)(DateTime.UtcNow - operationStarted).TotalSeconds}s");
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
