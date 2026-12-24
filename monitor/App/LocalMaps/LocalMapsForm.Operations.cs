using System.Diagnostics;
using LobbyWatch;

internal sealed partial class LocalMapsForm
{
    void UpdateReaderReport()
    {
        readerReport.Text =
            folderReport
            + "\n"
            + selectionReport
            + "\nEstimated overhead includes startup, scheduling and data transfer. Hashing is separate.";
    }

    static string Timing(MapReaderStats stats) =>
        $"{stats.Elapsed.TotalMilliseconds:N1} ms total   ·   {stats.Parsing.TotalMilliseconds:N1} ms reading   ·   ~{stats.Overhead.TotalMilliseconds:N1} ms overhead";

    async Task RunWork(Func<CancellationToken, Task> work)
    {
        if (active != null)
            return;
        evidenceRead?.Cancel();
        using var cancellation = new CancellationTokenSource();
        active = cancellation;
        progress.Value = 0;
        UpdateControls();
        try
        {
            await work(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
                status.Text = "Cancelled. Completed results are kept.";
        }
        catch (Exception e)
        {
            if (!IsDisposed)
                status.Text = "Could not finish. " + e.Message;
        }
        finally
        {
            active = null;
            if (!IsDisposed)
            {
                progress.Style = ProgressBarStyle.Blocks;
                UpdateControls();
                if (pendingDefaultFolder is { } next)
                {
                    pendingDefaultFolder = null;
                    ChangeDefaultFolder(folder, next);
                }
                else if (Visible)
                    _ = RefreshSavedEvidence();
            }
        }
    }

    internal const long LargeFolderBytes = 10_000_000_000;

    async Task ConfirmSize(MapFolderListing listing, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (pendingDefaultFolder != null)
            throw new OperationCanceledException();
        var scope = new MapFolderScope(listing.Root, listing.IncludeSubfolders);
        if (listing.Bytes <= LargeFolderBytes || IsConfirmed(scope))
            return;

        // Keep the question on this page, including if the user switched away
        // while we counted files. Cancel and closing the workspace both stop it.
        status.Text = "Confirm the folder and subfolder choice, or choose Cancel.";
        progress.Style = ProgressBarStyle.Blocks;
        string scopeText = listing.IncludeSubfolders ? "Including subfolders" : "This folder only";
        question.Text =
            $"Check {listing.Paths.Count:N0} map files ({listing.Bytes / 1_000_000_000d:N1} GB)?   ·   {scopeText}\n{listing.Root}";
        remember.Checked = false;
        var reply = confirmationReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        confirmation.SetVisible(true);
        try
        {
            bool save = await reply.Task.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (save)
                RememberFolder(scope);
        }
        finally
        {
            confirmationReply = null;
            if (!IsDisposed)
                confirmation.SetVisible(false);
        }
    }

    internal Task ReadFolder(string path, bool alreadyConfirmed = false, bool rereadTitles = false) =>
        RunWork(async token =>
        {
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            ShowFolder();
            evidenceRevision = catalog.Revision;
            evidenceSource = official.Snapshot;
            versionEpoch = evidenceSource.VersionCheckEpoch(DateTime.UtcNow);
            bool includeSubfolders = recursive.Checked;
            if (!string.Equals(displayedFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                folderWatcher?.Dispose();
                folderWatcher = null;
                changedPaths.Clear();
                recheckAll = false;
                changeTimer.Stop();
                inventory.Clear();
                listedPaths.Clear();
                ApplyFilter();
                displayedFolder = folder;
                listedSubfolders = false;
            }
            status.Text = "Finding map files…";
            folderReport = "Waiting for folder results…";
            UpdateReaderReport();
            try
            {
                await MeasureFolder(alreadyConfirmed, includeSubfolders, rereadTitles, token);
            }
            catch
            {
                if (!IsDisposed)
                {
                    folderReport = "Folder check incomplete. Refresh for timings.";
                    UpdateReaderReport();
                }
                throw;
            }
        });

    async Task MeasureFolder(bool alreadyConfirmed, bool includeSubfolders, bool rereadTitles, CancellationToken token)
    {
        progress.Style = ProgressBarStyle.Marquee;
        var listing = await Task.Run(
            () => MapFolderReview.ListFiles(folder, includeSubfolders, token, skipUnreadableFolders: true),
            token
        );
        if (!alreadyConfirmed)
            await ConfirmSize(listing, token);
        token.ThrowIfCancellationRequested();
        DisplayProgress(0, listing.Paths.Count, $"Checking {listing.Paths.Count:N0} map files");
        var ui = TaskScheduler.FromCurrentSynchronizationContext();
        await Task.Run(() => ReadFolderCore(listing, ui, rereadTitles, token), token);
    }

    long evidenceRevision = -1;
    OfficialSnapshot? evidenceSource;
    long versionEpoch;
    CancellationTokenSource? evidenceRead;
    bool listedSubfolders;
    Task? refreshing;

    // A scan, catalog import or publisher refresh can finish while this page is open.
    // Only revisit saved fingerprints of listed files. Typing in the filter never does I/O.
    internal Task RefreshSavedEvidence() =>
        refreshing is { IsCompleted: false } ? refreshing : refreshing = RefreshEvidence();

    async Task RefreshEvidence()
    {
        while (!IsDisposed && !Disposing && active == null && inventory.Count > 0)
        {
            long revision = catalog.Revision;
            var source = official.Snapshot;
            long epoch = source.VersionCheckEpoch(DateTime.UtcNow);
            bool catalogChanged =
                epoch != versionEpoch || revision != evidenceRevision || !ReferenceEquals(source, evidenceSource);
            if (!catalogChanged && !recheckAll && changedPaths.Count == 0)
                return;
            if (!await RefreshEvidenceBatch(revision, source, epoch, catalogChanged) || !Visible)
                return;
        }
    }

    async Task<bool> RefreshEvidenceBatch(long revision, OfficialSnapshot source, long epoch, bool catalogChanged)
    {
        using var read = evidenceRead = new CancellationTokenSource();
        var dirty = new HashSet<string>(changedPaths, changedPaths.Comparer);
        bool checkAll = recheckAll;
        var listed =
            catalogChanged || checkAll
                ? inventory.Values.ToArray()
                : dirty.Select(path => inventory.GetValueOrDefault(path)).OfType<MapItem>().ToArray();
        changedPaths.Clear();
        recheckAll = false;
        string root = folder;
        bool includeSubfolders = listedSubfolders;
        bool completed = false;
        try
        {
            var changed = await Task.Run(
                async () =>
                {
                    var saved = catalogChanged
                        ? catalog
                            .FolderFingerprints(root, includeSubfolders)
                            .ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase)
                        : null;
                    List<MapItem> updates = [];
                    using var batch = new LocalMapBatch(catalog);
                    foreach (var row in listed)
                    {
                        read.Token.ThrowIfCancellationRequested();
                        var file = saved == null ? row.File : saved.GetValueOrDefault(row.Path);
                        MapItem next;
                        if (
                            file != null
                            && row.Metadata != null
                            && Fingerprints.Matches(file, row.Metadata.Stamp)
                            && Fingerprints.IsCurrent(file, root)
                        )
                            next = catalogChanged ? Assess(row, file) with { Error = row.Error } : row;
                        else if (
                            row.File != null
                            || file != null
                            || (checkAll || dirty.Contains(row.Path))
                                && (row.Metadata == null || !LocalMapInventory.IsCurrent(row.Metadata, root))
                        )
                            next = await ReadChangedItem(row, root, batch, read.Token);
                        else
                            continue;
                        if (next != row)
                            updates.Add(next);
                    }
                    batch.Flush();
                    return updates;
                },
                read.Token
            );
            if (!read.IsCancellationRequested && !IsDisposed)
            {
                if (changed.Count > 0)
                    ApplyBatch(changed);
                evidenceRevision = revision;
                evidenceSource = source;
                versionEpoch = epoch;
                completed = true;
            }
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (read.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!read.IsCancellationRequested && !IsDisposed)
                status.Text = "Could not refresh map results. " + e.Message;
        }
        finally
        {
            evidenceRead = null;
            if (!completed && folder.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                changedPaths.UnionWith(dirty);
                recheckAll |= checkAll;
            }
        }
        return completed || read.IsCancellationRequested;
    }

    async Task ReadFolderCore(MapFolderListing listing, TaskScheduler ui, bool rereadTitles, CancellationToken token)
    {
        var (root, includeSubfolders, paths, _) = listing;
        // Detaching or docking the workspace can recreate its window handle. Schedule on
        // the UI thread itself so an in-flight folder read survives moving the workspace.
        Task OnUi(Action action) => Task.Factory.StartNew(action, token, TaskCreationOptions.DenyChildAttach, ui);
        using var mapBatch = new LocalMapBatch(catalog, rereadTitles);
        MapFolderReview.ValidateRoot(root);
        await OnUi(() => WatchFolder(root, includeSubfolders));
        var batch = new List<MapItem>(64);
        var clock = Stopwatch.StartNew();
        var pass = Stopwatch.StartNew();
        int readCount = 0,
            unavailable = 0,
            errors = 0;
        async Task Publish()
        {
            if (batch.Count == 0)
                return;
            mapBatch.Flush();
            await OnUi(() =>
            {
                token.ThrowIfCancellationRequested();
                ApplyBatch(batch);
                DisplayProgress(readCount, paths.Count, $"Checked {readCount:N0} of {paths.Count:N0} map files");
            });
            batch.Clear();
            clock.Restart();
        }
        var found = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Only a completely enumerated folder may retire a missing row. An inaccessible
        // folder, interrupted enumeration or unplugged drive leaves previous evidence intact.
        foreach (var item in catalog.InventoryPages(root, includeSubfolders, token))
        {
            token.ThrowIfCancellationRequested();
            if (found.Contains(item.Path))
                continue;
            var cachedFile = catalog.Location(item.Path);
            try
            {
                File.GetAttributes(item.Path);
            }
            catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
            {
                catalog.ForgetInventory(item);
                if (cachedFile != null)
                    catalog.ForgetLocation(cachedFile);
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException) { }
        }
        await OnUi(() =>
        {
            token.ThrowIfCancellationRequested();
            RemoveMissing(found);
            listedSubfolders = includeSubfolders;
        });
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            LocalMapMetadata? item = null;
            try
            {
                item = mapBatch.Read(path, root, token);
                var file = await LocalMapInventory.VerifyAsync(catalog, item, root, token);
                batch.Add(Assess(new(path, Path.GetRelativePath(root, path), item), file));
                if (item.Title.Length == 0)
                    unavailable++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors++;
                batch.Add(new(path, Path.GetRelativePath(root, path), item, Error: error.Message));
            }
            readCount++;
            if (readCount == 1 || batch.Count >= 64 || clock.ElapsedMilliseconds >= 100)
                await Publish();
        }
        await Publish();
        await OnUi(() =>
        {
            token.ThrowIfCancellationRequested();
            progress.Style = ProgressBarStyle.Blocks;
            progress.Value = 100;
            var stats = mapBatch.Stats;
            string workers = stats.Workers == 1 ? "1 worker" : $"{stats.Workers:N0} workers";
            folderReport =
                $"Folder check   {pass.Elapsed.TotalSeconds:N2} s   ·   {stats.Cached:N0} cached titles   ·   {workers}   ·   {stats.Failed:N0} failed requests"
                + (stats.Failed > 0 ? $" ({stats.FailedTime.TotalMilliseconds:N0} ms)" : "")
                + (
                    stats.Reads > 0 ? $"\nAppContainer   {stats.Reads:N0} title reads   ·   {Timing(stats)}"
                    : stats.Failed > 0 ? "\nNo successful sandbox reads."
                    : "\nNo sandbox needed for titles."
                );
            UpdateReaderReport();
            if (paths.Count == 0)
                status.Text = "No map files found in this folder.";
            else
            {
                var results = new List<string>();
                if (errors > 0)
                    results.Add($"{errors:N0} could not be checked");
                if (unavailable > 0)
                    results.Add($"{unavailable:N0} with no readable name");
                status.Text = results.Count == 0 ? "Folder checked" : string.Join(" · ", results);
            }
        });
    }

    int ComparePaths(string left, string right)
    {
        if (sortColumn == TitleColumn)
        {
            string a = ignoreSpaces.Checked ? inventory[left].CompactTitle : inventory[left].SortTitle,
                b = ignoreSpaces.Checked ? inventory[right].CompactTitle : inventory[right].SortTitle;
            // Keep unnamed files at the end in either direction.
            if ((a.Length == 0) != (b.Length == 0))
                return a.Length == 0 ? 1 : -1;
            int title = StringComparer.OrdinalIgnoreCase.Compare(a, b);
            if (title != 0)
                return descending ? -title : title;
        }
        int name = ignoreSpaces.Checked
            ? StringComparer.OrdinalIgnoreCase.Compare(
                inventory[left].CompactFileName,
                inventory[right].CompactFileName
            )
            : 0;
        if (name == 0)
            name = Path.GetFileName(left.AsSpan())
                .CompareTo(Path.GetFileName(right.AsSpan()), StringComparison.OrdinalIgnoreCase);
        if (name == 0)
            name = StringComparer.OrdinalIgnoreCase.Compare(left, right);
        return sortColumn == FileNameColumn && descending ? -name : name;
    }

    void SortBy(int column)
    {
        grid.Columns[sortColumn].HeaderCell.SortGlyphDirection = SortOrder.None;
        descending = sortColumn == column && !descending;
        sortColumn = column;
        grid.Columns[column].HeaderCell.SortGlyphDirection = descending ? SortOrder.Descending : SortOrder.Ascending;
        ReorderMaps();
    }

    void ReorderMaps()
    {
        listedOrderChanged = true;
        ChangeVisible(() => visiblePaths.Sort(listOrder), preserveTop: false);
        UpdateSelection();
    }

    void ApplyBatch(IReadOnlyList<MapItem> items)
    {
        List<string> added = [],
            removed = [],
            changed = [];
        // Look up every old position before replacing any sort keys. A title
        // change moves a row through the same merge as a newly discovered file.
        foreach (var item in items)
        {
            if (inventory.TryGetValue(item.Path, out var previous))
            {
                if (item == previous)
                    continue;
                bool moved = sortColumn == TitleColumn && previous.SortTitle != item.SortTitle;
                listedOrderChanged |= moved;
                bool wasVisible = visiblePaths.BinarySearch(item.Path, listOrder) >= 0;
                bool matches = Matches(item);
                if (matches && (!wasVisible || moved))
                    added.Add(item.Path);
                if (wasVisible && (!matches || moved))
                    removed.Add(item.Path);
                else if (wasVisible)
                    changed.Add(item.Path);
            }
            else
            {
                listedOrderChanged = true;
                listedPaths.Add(item.Path);
                if (Matches(item))
                    added.Add(item.Path);
            }
        }
        foreach (var item in items)
            inventory[item.Path] = item;
        added.Sort(listOrder);
        if (
            removed.Count > 0
            || added.Count > 0 && visiblePaths.Count > 0 && listOrder.Compare(added[0], visiblePaths[^1]) < 0
        )
        {
            ChangeVisible(() =>
            {
                if (removed.Count + added.Count == 1)
                {
                    if (added.Count == 1)
                        visiblePaths.Insert(~visiblePaths.BinarySearch(added[0], listOrder), added[0]);
                    else
                        visiblePaths.RemoveAll(path => StringComparer.OrdinalIgnoreCase.Equals(path, removed[0]));
                    return;
                }
                var omitted = removed.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var merged = new List<string>(visiblePaths.Count - removed.Count + added.Count);
                int i = 0;
                foreach (string path in visiblePaths)
                {
                    if (omitted.Contains(path))
                        continue;
                    while (i < added.Count && listOrder.Compare(added[i], path) < 0)
                        merged.Add(added[i++]);
                    merged.Add(path);
                }
                while (i < added.Count)
                    merged.Add(added[i++]);
                visiblePaths.Clear();
                visiblePaths.AddRange(merged);
            });
        }
        else if (added.Count > 0)
        {
            visiblePaths.AddRange(added);
            grid.RowCount = visiblePaths.Count;
        }
        foreach (string path in changed)
        {
            int index = visiblePaths.BinarySearch(path, listOrder);
            if (index >= 0 && grid.Rows.GetRowState(index).HasFlag(DataGridViewElementStates.Displayed))
                grid.InvalidateRow(index);
        }
        UpdateCount();
        UpdateSelection();
    }

    void RemoveMissing(HashSet<string> found)
    {
        var missing = inventory.Keys.Where(path => !found.Contains(path)).ToArray();
        if (missing.Length == 0)
            return;
        foreach (string path in missing)
            inventory.Remove(path);
        listedPaths.RemoveAll(path => !found.Contains(path));
        ApplyFilter();
    }

    internal long FilterRowChecks { get; private set; }

    bool Matches(MapItem row)
    {
        FilterRowChecks++;
        foreach (string term in filterTerms)
            if (!MatchesTerm(row, term))
                return false;
        return true;
    }

    static bool MatchesTerm(MapItem row, string filterTerm)
    {
        // Match links use the exact digest only. A lookalike filename must not qualify.
        if (filterTerm.StartsWith("sha1:", StringComparison.OrdinalIgnoreCase))
            return filterTerm.Length == 45
                && row.File != null
                && filterTerm.AsSpan(5).Equals(row.File.Sha1, StringComparison.OrdinalIgnoreCase);
        bool Contains(string? value) => value?.Contains(filterTerm, StringComparison.OrdinalIgnoreCase) == true;
        return Contains(row.Title)
            || Contains(row.RelativePath)
            || Contains(row.File?.Sha256)
            || Contains(row.File?.Sha1)
            || Contains(row.Analysis?.First?.Text)
            || Contains(row.Analysis?.Second?.Text)
            || (Contains("SHA-256") || Contains("SHA-1")) && Digests(row.File).Any(digest => Contains(digest.Label));
    }

    MapItem? VisibleItem(int index) =>
        (uint)index < (uint)visiblePaths.Count ? inventory.GetValueOrDefault(visiblePaths[index]) : null;

    void ApplyFilter(bool narrowing = false)
    {
        // Only a wider search needs the whole folder in the current order.
        if (!narrowing && listedOrderChanged)
        {
            listedPaths.Sort(listOrder);
            listedOrderChanged = false;
        }
        var next = listedPaths;
        if (filterTerms.Length != 0)
        {
            var candidates = narrowing ? visiblePaths : listedPaths;
            next = candidates.Where(path => Matches(inventory[path])).ToList();
        }
        if (!visiblePaths.SequenceEqual(next, StringComparer.OrdinalIgnoreCase))
            ChangeVisible(() =>
            {
                visiblePaths.Clear();
                visiblePaths.AddRange(next);
            });
        UpdateCount();
        UpdateSelection();
    }

    void ChangeVisible(Action change, bool preserveTop = true)
    {
        int column = Math.Max(0, grid.CurrentCellAddress.X);
        string? current = VisibleItem(grid.CurrentCellAddress.Y)?.Path;
        string? top =
            preserveTop && grid.FirstDisplayedScrollingRowIndex > 0
                ? VisibleItem(grid.FirstDisplayedScrollingRowIndex)?.Path
                : null;
        var selectedPaths = SelectedItems().Select(item => item.Path).ToList();
        updatingGrid = true;
        try
        {
            change();
            grid.RowCount = visiblePaths.Count;
            if (visiblePaths.Count > 0)
            {
                var selected = selectedPaths.Select(Index).Where(i => i >= 0).ToList();
                int focus = Index(current);
                grid.CurrentCell = grid.Rows[focus >= 0 ? focus : selected.FirstOrDefault()].Cells[column];
                grid.ClearSelection();
                foreach (int i in selected)
                    grid.Rows[i].Selected = true;
                if (selected.Count == 0)
                    grid.CurrentRow!.Selected = true;
                int first = Index(top);
                if (first >= 0)
                    grid.FirstDisplayedScrollingRowIndex = first;
                else if (!preserveTop)
                    grid.FirstDisplayedScrollingRowIndex = 0;
            }
        }
        finally
        {
            updatingGrid = false;
        }
        grid.Invalidate();
        int Index(string? path) =>
            path != null && inventory.ContainsKey(path) ? visiblePaths.BinarySearch(path, listOrder) : -1;
    }

    void UpdateCount()
    {
        if (filterTerms.Length > 0)
            countLabel.Text = $"{visiblePaths.Count:N0} of {inventory.Count:N0}";
        else
            countLabel.Text = $"{inventory.Count:N0} {(inventory.Count == 1 ? "map" : "maps")}";
    }

    List<MapItem> SelectedItems() =>
        grid
            .SelectedRows.Cast<DataGridViewRow>()
            .OrderBy(row => row.Index)
            .Select(row => VisibleItem(row.Index))
            .OfType<MapItem>()
            .ToList();

    void DisplayProgress(int done, int total, string message)
    {
        progress.Style = ProgressBarStyle.Blocks;
        progress.Value = total == 0 ? 100 : (int)(100L * done / total);
        status.Text = $"{message} · {progress.Value}%";
    }
}
