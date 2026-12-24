using System.Diagnostics;
using System.Net.Http;
using LobbyWatch;

internal sealed partial class MapReviewForm
{
    // A checkmark belongs to a checked path or a release hash, never a row number.
    // Browsing another row changes the details without changing the pending action.
    readonly HashSet<string> marked = new(StringComparer.OrdinalIgnoreCase);
    readonly DataGridViewCheckBoxColumn pick = new()
    {
        Name = "ReviewPick",
        HeaderText = "Pick",
        Visible = false,
        ReadOnly = true,
        SortMode = DataGridViewColumnSortMode.NotSortable,
        AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
    };
    readonly FlowLayoutPanel selectionTools = new()
    {
        AutoSize = true,
        WrapContents = false,
        Margin = new(8, 0, 0, 0),
    };
    readonly WardButton selectAll = new()
    {
        Name = "ReviewSelectAll",
        Text = "Select all",
        AutoSize = true,
    };
    readonly WardButton clear = new()
    {
        Name = "ReviewClear",
        Text = "Clear",
        AutoSize = true,
    };
    int eligibleCount;

    internal static string EntryKey(Entry entry) => entry.Item?.Map.Path ?? entry.Offer!.Release.Sha256;

    bool CanMark(Entry entry) =>
        guiding
        && !Skipped(entry)
        && View switch
        {
            Category.Flagged => entry.Item is { CanQuarantine: true, Reputation.VerifiedPublisher: false },
            Category.Names => entry.Item?.Finding == MapReviewFinding.Rename,
            Category.Missing => entry.Offer != null,
            _ => false,
        };

    Entry[] MarkedRows() => rows.Where(e => marked.Contains(EntryKey(e)) && CanMark(e)).ToArray();

    string BatchHint() =>
        View switch
        {
            Category.Flagged => "Quarantine keeps disabled copies. Recycle moves the checked files to the Recycle Bin.",
            Category.Names => "Review the original and restored filenames before renaming.",
            _ => "Get maps verifies direct downloads. Use Check downloads for files you already saved.",
        };

    Control SelectionTools()
    {
        selectionTools.Controls.AddRange([selectAll, clear]);
        selectAll.Click += (_, _) => MarkAll(true);
        clear.Click += (_, _) => MarkAll(false);
        ControlHelp.Set(
            selectAll,
            "Select all",
            "Check every available action in this step (Ctrl+A). Skipped rows, uncertain files and blocked renames stay unchecked."
        );
        ControlHelp.Set(clear, "Clear selection", "Remove all checkmarks in this step. No files change.");
        return selectionTools;
    }

    void UpdateSelectionTools()
    {
        selectionTools.SetVisible(guiding && (eligibleCount > 1 || marked.Count > 0));
        selectAll.Enabled = !busy && marked.Count < eligibleCount;
        clear.Enabled = !busy && marked.Count != 0;
        if (pick.Visible == guiding)
            return;
        // Hiding the current column can raise CurrentCellChanged during Finish review.
        binding = true;
        try
        {
            pick.Visible = guiding;
        }
        finally
        {
            binding = false;
        }
    }

    void MarkAll(bool value)
    {
        if (!guiding || busy)
            return;
        marked.Clear();
        if (value)
            foreach (var entry in rows)
                if (CanMark(entry))
                    marked.Add(EntryKey(entry));
        grid.InvalidateColumn(pick.Index);
        ShowEntry();
    }

    void ToggleMark(int index)
    {
        if (busy || (uint)index >= rows.Count || !CanMark(rows[index]))
            return;
        string key = EntryKey(rows[index]);
        if (!marked.Add(key))
            marked.Remove(key);
        grid.InvalidateCell(pick.Index, index);
        ShowEntry();
    }

    void AddSelectionColumn()
    {
        pick.Width =
            TextRenderer.MeasureText(pick.HeaderText, AppTheme.Strong).Width
            + grid.ColumnHeadersDefaultCellStyle.Padding.Horizontal
            + grid.LogicalToDeviceUnits(10);
        grid.Columns.Add(pick);
        pick.DisplayIndex = 0;
        grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex != pick.Index || (uint)e.RowIndex >= rows.Count)
                return;
            e.Value = marked.Contains(EntryKey(rows[e.RowIndex]));
            e.FormattingApplied = true;
        };
        grid.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex != pick.Index || (uint)e.RowIndex >= rows.Count || CanMark(rows[e.RowIndex]))
                return;
            e.PaintBackground(e.ClipBounds, true);
            e.Handled = true;
        };
        grid.CellMouseClick += (_, e) =>
        {
            if (e.ColumnIndex == pick.Index && e.Button == MouseButtons.Left)
                ToggleMark(e.RowIndex);
        };
        grid.KeyDown += (_, e) =>
        {
            if (!guiding || busy)
                return;
            if (e.KeyData == (Keys.Control | Keys.A))
                MarkAll(true);
            else if (e.KeyData == Keys.Space)
                ToggleMark(grid.CurrentCellAddress.Y);
            else
                return;
            e.SuppressKeyPress = true;
        };
    }

    sealed record BatchChange(Entry Row, string Destination, CheckedDownload? Saved = null);

    readonly Dictionary<string, string> batchErrors = new(StringComparer.OrdinalIgnoreCase);

    IEnumerable<EvidenceBlock> BatchPreview(bool setAside, bool importing)
    {
        yield return new EvidenceField("Folder", review.Root, true);
        yield return new EvidenceText(
            View switch
            {
                Category.Flagged when setAside =>
                    "Move the listed files under Quarantine. To restore a copy, move it back and remove .disabled.",
                Category.Flagged =>
                    "Move the listed files to the Windows Recycle Bin. No replacement will be installed.",
                Category.Names => "Restore the publisher’s filenames in place. File contents stay the same.",
                _ when importing => "Copy only the verified matches below. The original downloads stay where they are.",
                _ =>
                    "Download direct files and add them here only after checking the publisher’s SHA-256. Page links open in your browser for manual download.",
            }
        );
        yield return new EvidenceText(
            "Existing files won’t be replaced. If one change fails, the others can still finish."
        );
        if (batchErrors.Count > 0)
            yield return new EvidenceField(
                "Left out",
                $"{batchErrors.Count:N0} unavailable. See the end of the list.",
                Tone: AppTheme.Warning.ToArgb()
            );
    }

    IEnumerable<EvidenceBlock> ChangeDetails(BatchChange change, bool setAside)
    {
        var row = change.Row;
        if (row.Item is { } item)
        {
            yield return new EvidenceField(
                item.Finding == MapReviewFinding.Rename ? "Current name" : row.Result,
                row.Name,
                true
            );
            if (change.Destination.Length > 0)
                yield return new EvidenceField(
                    setAside ? "Move to" : "Rename to",
                    Path.GetRelativePath(review.Root, change.Destination),
                    true
                );
            string? keep = item.Keep?.Path ?? item.Replacement?.LocalPath;
            if (!string.IsNullOrEmpty(keep) && !marked.Contains(keep))
                yield return new EvidenceField("Keep", Path.GetRelativePath(review.Root, keep), true);
        }
        else if (row.Offer is { } offer)
        {
            yield return new EvidenceTitle(row.Name, row.Title);
            if (change.Saved is { } saved)
            {
                yield return new EvidenceField("Copy from", saved.File.Path, true);
                yield return new EvidenceField("File SHA-1", saved.File.Sha1, true);
            }
            else
                yield return new EvidenceField(offer.Direct ? "Download" : "Open page", offer.Url, true);
            yield return new EvidenceField("Publisher SHA-256", offer.Release.Sha256, true);
        }
    }

    async Task<Dictionary<string, CheckedDownload>> MatchDownloads(Entry[] selected, string[] paths)
    {
        var wanted = selected.Select(row => row.Offer!.Release.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = new Dictionary<string, CheckedDownload>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < paths.Length; i++)
        {
            closing.Token.ThrowIfCancellationRequested();
            status.Text = $"Checking saved map {i + 1:N0} of {paths.Length:N0}…";
            string path = paths[i];
            var download = await Task.Run(() => service.CheckDownloadAsync(review, path, null, closing.Token));
            if (!wanted.Contains(download.File.Sha256) || !matches.TryAdd(download.File.Sha256, download))
                throw new IOException(
                    $"{Path.GetFileName(path)} is a duplicate or doesn’t match a checked release. Nothing was copied."
                );
        }
        return matches;
    }

    async Task<List<BatchChange>> PrepareBatch(bool setAside, string[]? paths)
    {
        var selected = MarkedRows();
        var plan = new List<BatchChange>();
        if (
            selected.Length == 0
            || selected.Length != marked.Count
            || setAside && View != Category.Flagged
            || paths != null && View != Category.Missing
        )
            return plan;
        var matches = paths == null ? null : await MatchDownloads(selected, paths);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        batchErrors.Clear();
        // A duplicate needs its retained file for verification. Check it before moving
        // that file if both are independently flagged and explicitly selected.
        foreach (var row in selected.OrderByDescending(row => row.Item?.Finding == MapReviewFinding.Duplicate))
        {
            closing.Token.ThrowIfCancellationRequested();
            try
            {
                string destination = "";
                CheckedDownload? saved = null;
                if (row.Item is { } file)
                {
                    if (setAside)
                        destination = MapFolderReview.QuarantinePath(review, file);
                    else if (View == Category.Names)
                        destination = file.Destination;
                }
                else if (row.Offer is { } offer)
                {
                    if (matches != null && !matches.TryGetValue(offer.Release.Sha256, out saved))
                        throw new IOException("No matching file selected.");
                    if (offer.Direct || saved != null)
                        destination = Path.Combine(review.Root, offer.Release.Name);
                    if (saved != null && saved.Destination != destination)
                        throw new IOException("The publisher filename changed.");
                }
                if (destination.Length != 0 && (Path.Exists(destination) || !destinations.Add(destination)))
                    throw new IOException("The destination name is already in use.");
                plan.Add(new(row, destination, saved));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                batchErrors[EntryKey(row)] = $"{row.Name} — {error.Message}";
            }
        }
        if (plan.Count == 0)
        {
            ReportBatch("Nothing to apply.");
            return plan;
        }
        string verb = View switch
        {
            Category.Flagged => setAside ? "Quarantine" : "Recycle",
            Category.Names => "Rename",
            _ when paths != null => "Copy to folder",
            _ when plan.All(c => !c.Row.Offer!.Direct) => "Open pages",
            _ when plan.All(c => c.Row.Offer!.Direct) => "Download and add",
            _ => "Get maps",
        };
        var changes = plan.Select(change => ChangeDetails(change, setAside)).ToList();
        foreach (var error in batchErrors.Values)
            changes.Add([new EvidenceField("Left out", error, Tone: AppTheme.Warning.ToArgb())]);
        if (
            !Confirm(
                $"Review selected maps ({plan.Count:N0})",
                $"{verb} ({plan.Count:N0})",
                BatchPreview(setAside, paths != null),
                changes: changes
            )
        )
        {
            plan.Clear();
            batchErrors.Clear();
            status.Text = "Cancelled. Your selection is unchanged.";
        }
        return plan;
    }

    async Task<int> ApplyBatch(List<BatchChange> plan, bool setAside)
    {
        var opened = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < plan.Count; i++)
        {
            closing.Token.ThrowIfCancellationRequested();
            var (row, destination, saved) = plan[i];
            status.Text = $"Applying {i + 1:N0} of {plan.Count:N0}   ·   {row.Name}";
            try
            {
                if (row.Item is { } item)
                {
                    await service.ApplyAsync(
                        review,
                        item,
                        recycle,
                        closing.Token,
                        quarantineTo: setAside ? destination : null
                    );
                    progress.FileChanged(item, archive: false, quarantine: setAside);
                }
                else if (row.Offer is { } offer)
                {
                    if (saved != null)
                    {
                        service.CheckOffer(review, offer);
                        await Task.Run(() => service.CopyDownloadAsync(review, saved, closing.Token));
                    }
                    else if (offer.Direct)
                        await Task.Run(() => service.DownloadOfficialAsync(review, offer, closing.Token));
                    else
                    {
                        service.CheckOffer(review, offer);
                        if (!opened.Contains(offer.Url))
                        {
                            Process.Start(
                                new ProcessStartInfo(new Uri(offer.Url).AbsoluteUri) { UseShellExecute = true }
                            );
                            opened.Add(offer.Url);
                        }
                        continue;
                    }
                    progress.FileImported();
                }
            }
            catch (Exception error)
                when (error
                        is IOException
                            or UnauthorizedAccessException
                            or HttpRequestException
                            or System.ComponentModel.Win32Exception
                            or System.Runtime.InteropServices.COMException
                            or InvalidOperationException
                )
            {
                batchErrors[EntryKey(row)] = $"{row.Name} — {error.Message}";
            }
        }
        return opened.Count;
    }

    void ReportBatch(string result)
    {
        if (batchErrors.Count > 0)
        {
            result += $"   ·   {batchErrors.Count:N0} left unchanged. {batchErrors.Values.First()}";
            status.ForeColor = WarningInk;
        }
        status.Text = result;
        ControlHelp.SetDetail(status, string.Join(Environment.NewLine, batchErrors.Values.Prepend(result)));
    }
}
