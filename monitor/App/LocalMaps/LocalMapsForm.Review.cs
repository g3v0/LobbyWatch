using LobbyWatch;

internal sealed partial class LocalMapsForm
{
    string? pendingDefaultFolder;

    // Follow changes to the configured folder unless the user browsed elsewhere.
    internal void ChangeDefaultFolder(string before, string after)
    {
        if (
            !Path.TrimEndingDirectorySeparator(pendingDefaultFolder ?? folder)
                .Equals(Path.TrimEndingDirectorySeparator(before), StringComparison.OrdinalIgnoreCase)
        )
            return;
        if (IsProcessing)
        {
            // Settings can change while the page is waiting for a large-folder
            // decision. A decision for the previous path must not follow it.
            pendingDefaultFolder = after;
            if (confirmationReply != null)
                CancelWork();
            return;
        }
        folderWatcher?.Dispose();
        folderWatcher = null;
        evidenceRead?.Cancel();
        folder = after;
        displayedFolder = "";
        inventory.Clear();
        listedPaths.Clear();
        ApplyFilter();
        ShowFolder();
        if (Visible)
            _ = ReadFolder(folder);
        else
            status.Text = "Open Local maps to check this folder.";
    }

    internal async Task ReviewFolder()
    {
        bool finished = false,
            largeFolder = false;
        string root = folder;
        await RunWork(async token =>
        {
            status.Text = "Finding maps to review…";
            progress.Style = ProgressBarStyle.Marquee;
            bool include = recursive.Checked;
            var listing = await Task.Run(() => MapFolderReview.ListFiles(root, include, token), token);
            await ConfirmSize(listing, token);
            largeFolder = listing.Bytes > LargeFolderBytes;
            DisplayProgress(0, listing.Paths.Count, $"Checking {listing.Paths.Count:N0} map files");
            var service = new MapFolderReview(catalog, official, scanner.RulesVersion);
            var updates = new Progress<(int Done, int Total)>(p =>
            {
                if (!IsDisposed && active?.Token == token && !token.IsCancellationRequested)
                    DisplayProgress(p.Done, p.Total, $"Checking {p.Done:N0} of {p.Total:N0} maps");
            });
            var result = await Task.Run(() => service.ScanAsync(listing, token, updates), token);
            token.ThrowIfCancellationRequested();
            var failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            token.ThrowIfCancellationRequested();
            finished = true;
            DisplayProgress(result.Files.Count, result.Files.Count, "Folder checked");
            if (!Visible)
                return;
            using var dialog = new MapReviewForm(result, service, include, failed, AdvancedMode);
            dialog.ShowDialog(TopLevelControl);
        });
        if (finished && !IsDisposed && root == folder)
        {
            await ReadFolder(folder, alreadyConfirmed: largeFolder);
            if (!IsDisposed)
                evidenceChanged();
        }
    }
}
