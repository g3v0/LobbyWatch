using LobbyWatch;

internal sealed partial class MainForm
{
    WardButton mapUpdates = null!;
    CancellationTokenSource? startupScan;
    string? checkedMapFolder;
    MapReviewResult? pendingUpdates;
    MapFolderListing? pendingLargeFolder;
    bool gameRunning;

    // Called after the ordinary game and publisher checks. No modal startup dialog,
    // no downloads and no additional network access. One completed inventory per folder.
    void CheckStartupMaps()
    {
        if (preview)
            return;
        string folder = settings.MapsFolder;
        if (
            !settings.Presentation.OfferMapUpdates
            || !settings.MonitoringEnabled
            || !settings.Observation.OpenMapDetectionEnabled
            || checkedMapFolder != null && checkedMapFolder != folder
        )
        {
            startupScan?.Cancel();
            checkedMapFolder = null;
            pendingLargeFolder = null;
            pendingUpdates = null;
            mapUpdates.SetVisible(false);
            return;
        }
        if (
            gameRunning
            || polling
            || switchingProviders
            || folderScanning
            || scanning
            || hashing
            || workspaces.GetValueOrDefault(WorkspaceId.LocalMaps) is LocalMapsForm { IsProcessing: true }
        )
        {
            startupScan?.Cancel();
            return;
        }
        // Each offer requires a recent check of its own publisher. A failed
        // check for a different series must not suppress verified offers.
        if (
            checkedMapFolder == null
            && startupScan == null
            && notifications
            && !sourceRefreshing
            && !official.NeedsRefresh
        )
            _ = CheckInstalledReleases(folder);
    }

    async Task CheckInstalledReleases(string folder, MapFolderListing? approved = null)
    {
        using var cancellation = startupScan = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        try
        {
            var service = new MapFolderReview(catalog, official, scanner.RulesVersion);
            var listing = approved
                ?? await Task.Run(
                    () => MapFolderReview.ListFiles(folder, true, cancellation.Token),
                    cancellation.Token
                );
            if (
                cancellation.IsCancellationRequested
                || gameRunning
                || settings.MapsFolder != folder
                || !settings.Presentation.OfferMapUpdates
                || !settings.MonitoringEnabled
                || !settings.Observation.OpenMapDetectionEnabled
            )
                return;
            if (
                approved == null
                && listing.Bytes > LocalMapsForm.LargeFolderBytes
                && !ConfirmedFolder(new(listing.Root, listing.IncludeSubfolders))
            )
            {
                checkedMapFolder = folder;
                pendingLargeFolder = listing;
                mapUpdates.Text = "Review large folder…";
                mapUpdates.SetVisible(true);
                return;
            }
            var result = await Task.Run(() => service.ScanAsync(listing, cancellation.Token), cancellation.Token);
            if (
                cancellation.IsCancellationRequested
                || settings.MapsFolder != folder
                || !settings.Presentation.OfferMapUpdates
                || !settings.MonitoringEnabled
                || !settings.Observation.OpenMapDetectionEnabled
                || gameRunning
            )
                return;
            checkedMapFolder = folder;
            ShowAvailableUpdates(result);
        }
        catch (Exception e)
            when (cancellation.IsCancellationRequested && e is OperationCanceledException or ObjectDisposedException)
        { }
        catch (Exception e)
        {
            checkedMapFolder = folder;
            diagnosticError = "Map update check failed. " + e.Message;
        }
        finally
        {
            startupScan = null;
        }
    }

    internal void ShowAvailableUpdates(MapReviewResult result)
    {
        pendingLargeFolder = null;
        var offers = result.Offers.Where(o => o.Update).ToArray();
        pendingUpdates = offers.Length > 0 ? result with { Files = [], Offers = offers } : null;
        if (pendingUpdates != null)
            mapUpdates.Text = $"Map updates ({offers.Length})";
        mapUpdates.SetVisible(pendingUpdates != null);
    }

    void ShowMapUpdates()
    {
        if (pendingLargeFolder is { } listing)
        {
            if (gameRunning || startupScan != null || checkedMapFolder == null)
                return;
            string root = checkedMapFolder;
            var choice = MessageBox.Show(
                this,
                $"Check {listing.Paths.Count:N0} maps ({listing.Bytes / 1_000_000_000d:N1} GB) including subfolders?\n\n{listing.Root}",
                "Check for map updates",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2
            );
            if (pendingLargeFolder != listing || gameRunning || settings.MapsFolder != root)
                return;
            pendingLargeFolder = null;
            mapUpdates.SetVisible(false);
            if (choice == DialogResult.OK)
            {
                checkedMapFolder = null;
                _ = CheckInstalledReleases(root, listing);
            }
            return;
        }
        if (pendingUpdates == null)
            return;
        var service = new MapFolderReview(catalog, official, scanner.RulesVersion);
        using var dialog = new MapReviewForm(
            pendingUpdates,
            service,
            recursive: true,
            startupUpdates: true,
            advancedMode: advancedMode.Checked,
            simple: !advancedMode.Checked
        );
        dialog.ShowDialog(this);
        pendingUpdates = null;
        mapUpdates.SetVisible(false);
    }
}
