using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    // All mutable state belongs to the UI thread. A single background read
    // checks one visible file and returns a fingerprint to that same entry.
    sealed class PickerFile(string folder, string name)
    {
        public string Folder { get; } = folder;
        public string Name { get; } = name;
        public FileFingerprint? Fingerprint;
        public long CheckedAt,
            SeenAt;
        public bool Visible;
        public bool ForceHash;
        public IdentityRevision? Revision;
        public LobbyRowMark? Mark;
    }

    readonly Dictionary<(string Folder, string Name), PickerFile> pickerFiles = [];
    string pickerRoot = "";
    PickerFile? checkingPickerFile;
    CancellationTokenSource? pickerCheck;

    internal IReadOnlyDictionary<int, LobbyRowMark> CreateGameMarks(IReadOnlyList<LobbyViewportRow> rows)
    {
        var marks = new Dictionary<int, LobbyRowMark>();
        if (pickerRoot != settings.MapsFolder)
        {
            pickerCheck?.Cancel();
            pickerFiles.Clear();
            pickerRoot = settings.MapsFolder;
        }
        var visible = new HashSet<PickerFile>();
        long now = Environment.TickCount64;
        var revision = rows.Count > 0 ? IdentityRevisionAt(DateTime.UtcNow) : default;
        foreach (var row in rows)
        {
            if (row.LocalFile is not { } file)
                continue;
            var key = (file.Folder, file.FileName);
            if (!pickerFiles.TryGetValue(key, out var entry))
                pickerFiles.Add(key, entry = new(file.Folder, file.FileName));
            visible.Add(entry);
            if (!entry.Visible)
                entry.CheckedAt = 0;
            entry.Visible = true;
            entry.SeenAt = now;
            if (entry.Fingerprint is not { } fp || entry.CheckedAt == 0 || now - entry.CheckedAt > 5000)
                continue;
            if (entry.Mark == null || entry.Revision != revision)
            {
                var verdict = PresentationPolicy.ForLocal(
                    reputation.Value.LookupSha256(fp.Sha256),
                    fp,
                    settings.Presentation
                );
                var publisher = MapIdentityReport
                    .PublisherForFile(catalog, pickerRoot, fp, official.Snapshot, DateTime.UtcNow)
                    .Publisher;
                var flags = publisher.Flag;
                var caption = CompactMapStatus.From(verdict, flags: flags).Caption;
                entry.Mark = LobbyRowMark.FromVerdict(
                    settings.Presentation,
                    verdict.Category,
                    flags,
                    verdict.ReputationKind,
                    caption,
                    true
                );
                entry.Revision = revision;
            }
            marks[row.Id] = entry.Mark;
        }
        foreach (var entry in pickerFiles.Values)
            entry.Visible = visible.Contains(entry);
        if (checkingPickerFile != null && !visible.Contains(checkingPickerFile))
            pickerCheck?.Cancel();
        if (pickerFiles.Count > 256)
            foreach (
                var entry in pickerFiles
                    .Values.Where(e => !e.Visible)
                    .OrderBy(e => e.SeenAt)
                    .Take(pickerFiles.Count - 256)
                    .ToArray()
            )
                pickerFiles.Remove((entry.Folder, entry.Name));
        StartPickerCheck();
        return marks;
    }

    void StartPickerCheck()
    {
        long now = Environment.TickCount64;
        if (
            pickerCheck == null
            && !closing.IsCancellationRequested
            && pickerFiles
                .Values.Where(e => e.Visible && (e.CheckedAt == 0 || now - e.CheckedAt >= 1000))
                .MinBy(e => e.CheckedAt)
                is { } next
        )
            _ = CheckPickerFile(next, pickerRoot);
    }

    void InvalidatePickerFile(string? path)
    {
        foreach (var entry in pickerFiles.Values)
        {
            string file = Path.Combine(entry.Folder, entry.Name);
            if (path != null && !SamePath(file, path) && !Descendant(file, path))
                continue;
            if (checkingPickerFile == entry)
                pickerCheck?.Cancel();
            entry.Mark = null;
            entry.Fingerprint = null;
            entry.CheckedAt = 0;
            entry.ForceHash = true;
        }
    }

    async Task CheckPickerFile(PickerFile entry, string root)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        var token = attempt.Token;
        pickerCheck = attempt;
        checkingPickerFile = entry;
        var prior = entry.Fingerprint;
        bool force = entry.ForceHash;
        FileFingerprint? result = null;
        try
        {
            result = await Task.Run(
                async () =>
                {
                    token.ThrowIfCancellationRequested();
                    var path = LocalMapPaths.ResolveSelectedFile(entry.Folder, entry.Name, root);
                    if (path == null)
                        return null;
                    var stamp = Fingerprints.ReadStamp(path, out _, root, requireExactPath: true);
                    var cached = force ? null : prior ?? catalog.Location(path);
                    if (cached != null && Fingerprints.Matches(cached, stamp))
                        return cached;
                    return await Fingerprints.Hash(path, token, root, requireExactPath: true);
                },
                token
            );
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
                        or System.ComponentModel.Win32Exception
            ) { }
        finally
        {
            if (!token.IsCancellationRequested && entry.Visible)
            {
                if (result != entry.Fingerprint)
                    entry.Mark = null;
                entry.Fingerprint = result;
                entry.CheckedAt = Environment.TickCount64;
                if (result != null)
                    entry.ForceHash = false;
            }
            checkingPickerFile = null;
            pickerCheck = null;
            StartPickerCheck();
        }
    }
}
