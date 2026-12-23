using LobbyWatch;

internal sealed partial class LocalMapsForm
{
    FileSystemWatcher? folderWatcher;
    readonly HashSet<string> changedPaths = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Windows.Forms.Timer changeTimer = new() { Interval = 180 };
    bool recheckAll;

    void WatchFolder(string root, bool includeSubfolders)
    {
        if (
            folderWatcher is { } existing
            && existing.Path.Equals(root, StringComparison.OrdinalIgnoreCase)
            && existing.IncludeSubdirectories == includeSubfolders
        )
            return;
        folderWatcher?.Dispose();
        folderWatcher = null;
        changedPaths.Clear();
        recheckAll = false;
        var ui = SynchronizationContext.Current!;
        try
        {
            var watcher = folderWatcher = new(root)
            {
                IncludeSubdirectories = includeSubfolders,
                NotifyFilter =
                    NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            void Queue(string? path, bool mayBeDirectory = false) =>
                ui.Post(
                    _ =>
                    {
                        if (IsDisposed || Disposing || !ReferenceEquals(folderWatcher, watcher))
                            return;
                        if (path == null)
                            recheckAll = true;
                        else if (inventory.ContainsKey(path))
                            changedPaths.Add(path);
                        else if (mayBeDirectory && includeSubfolders)
                        {
                            string prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
                            foreach (string listed in listedPaths)
                                if (listed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                    changedPaths.Add(listed);
                        }
                        if (Visible && (recheckAll || changedPaths.Count != 0))
                            changeTimer.Start();
                    },
                    null
                );
            watcher.Changed += (_, e) => Queue(e.FullPath);
            watcher.Created += (_, e) => Queue(e.FullPath);
            watcher.Deleted += (_, e) => Queue(e.FullPath, true);
            watcher.Renamed += (_, e) =>
            {
                Queue(e.OldFullPath, true);
                Queue(e.FullPath, true);
            };
            watcher.Error += (_, _) => Queue(null);
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            folderWatcher?.Dispose();
            folderWatcher = null; // Focus and the report action also validate the file independently.
        }
    }

    internal Task RecheckOnReturn()
    {
        if (folderWatcher == null)
            recheckAll = true;
        else if (detailedItem != null)
            changedPaths.Add(detailedItem.Path);
        return RefreshSavedEvidence();
    }

    async Task<MapItem> ReadChangedItem(MapItem row, string root, LocalMapBatch batch, CancellationToken token)
    {
        try
        {
            var metadata = batch.Read(row.Path, root, token);
            var fp = await LocalMapInventory.VerifyAsync(catalog, metadata, root, token);
            return Assess(new(row.Path, row.RelativePath, metadata), fp);
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            if (Directory.Exists(root))
            {
                if (row.File != null)
                    catalog.ForgetLocation(row.File);
                if (row.Metadata != null)
                    catalog.ForgetInventory(row.Metadata);
            }
            return new(row.Path, row.RelativePath, Error: "The file is no longer at this path.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(row.Path, row.RelativePath, Error: e.Message);
        }
    }
}
