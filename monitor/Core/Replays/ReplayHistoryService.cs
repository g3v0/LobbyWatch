using LobbyWatch.Replays;

namespace LobbyWatch;

public sealed record ReplayImportProgress(int Completed, int Total, string FileName);

public sealed record ReplayImportProblem(string FileName, string Reason);

public sealed record ReplayImportSummary(
    int Candidates,
    int Added,
    int AlreadyKnown,
    IReadOnlyList<ReplayImportProblem> Problems
)
{
    public string? Recovery { get; init; }
}

/// <summary>One bounded directory, newest N saved replays, no recursion and no game access.</summary>
public sealed partial class ReplayHistoryService
{
    readonly MatchHistoryStore store;

    public ReplayHistoryService(MatchHistoryStore store)
    {
        this.store = store;
        try
        {
            var endpoint = LegionReplayRecovery.DecoderEndpoint(PortableUpdates.ConfigurationFolder);
            decoder = new(store, endpoint);
            DecoderHost = endpoint.Host;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DecoderHost = "";
        }
    }

    sealed record Candidate(FileInfo File, IEnumerable<string>? ExpectedMatchIds = null, bool Selected = false);

    readonly SemaphoreSlim worker = new(1, 1);
    readonly Dictionary<string, FileStamp> accepted = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> locations = new();
    const int MaxRereads = 2000;
    public bool Busy => worker.CurrentCount == 0;
    public ReplayImportSummary? LastImport { get; private set; }
    public string Status { get; private set; } = "Ready to import";
    public IReadOnlyList<ReplayImportProblem> Problems { get; private set; } = [];

    public Task<ReplayImportSummary?> ScanAsync(
        ReplayHistorySettings options,
        IProgress<ReplayImportProgress>? progress = null,
        CancellationToken token = default,
        DateTimeOffset? writtenSince = null
    ) => RunAsync(options.DeepClone(), progress, token, writtenSince, null, null);

    public Task<ReplayImportSummary?> PollNewAsync(CancellationToken token = default) =>
        RunAsync(store.Preferences, null, token, null, null, null, automatic: true);

    public Task<ReplayImportSummary?> ImportFileAsync(string path, CancellationToken token = default) =>
        RunAsync(store.Preferences, null, token, null, path, null);

    async Task<ReplayImportSummary?> RunAsync(
        ReplayHistorySettings options,
        IProgress<ReplayImportProgress>? progress,
        CancellationToken token,
        DateTimeOffset? writtenSince,
        string? file,
        RecoveryPreview? recover,
        bool automatic = false
    )
    {
        if (!await worker.WaitAsync(0, token))
            return null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (cancelGate)
            current = stop;
        try
        {
            var result =
                recover != null
                    ? await Task.Run(() => Decode(recover, stop.Token), stop.Token)
                    : await Task.Run(
                        () => Scan(options, progress, stop.Token, writtenSince, file, automatic),
                        stop.Token
                    );
            // A routine poll of unchanged files must not erase recovery failures or retry instructions.
            if (
                file == null
                && recover == null
                && progress == null
                && result.Added == 0
                && result.Problems.Count == 0
                && result.Recovery == null
                && LastImport?.Recovery != null
            )
                return result;
            Problems = result.Problems;
            LastImport = result;
            Status = result.Recovery ?? $"{result.Added} new replays";
            return result;
        }
        catch (OperationCanceledException)
        {
            LastImport = null;
            Problems = [];
            Status = "Cancelled · saved matches kept";
            throw;
        }
        catch (Exception error)
        {
            LastImport = null;
            Status = "Replay import unavailable: " + error.Message;
            throw;
        }
        finally
        {
            lock (cancelGate)
                current = null;
            worker.Release();
        }
    }

    readonly Dictionary<string, (long Write, long Created, long Size, long Retry)> polled = new(
        StringComparer.OrdinalIgnoreCase
    );
    (string Folder, DateTimeOffset? Since) pollScope;

    ReplayImportSummary Scan(
        ReplayHistorySettings options,
        IProgress<ReplayImportProgress>? progress,
        CancellationToken token,
        DateTimeOffset? writtenSince,
        string? single,
        bool automatic
    )
    {
        Candidate[] candidates;
        var start = DateTimeOffset.UtcNow;
        bool backlog = false;
        if (automatic)
        {
            if (!options.AutoImport || options.Folder.Length == 0)
                return new(0, 0, 0, []);
            // Profiles from before new-only polling have no safe historical cutoff.
            if (options.ImportSinceUtc is not { } since || since > start)
            {
                store.AdvanceReplayPoll(options, start);
                return new(0, 0, 0, []);
            }
            if (pollScope != (options.Folder, since))
                polled.Clear();
            pollScope = (options.Folder, since);
            var eligible = SavedFiles(options.Folder, token)
                .Where(f => f.LastWriteTimeUtc >= since.UtcDateTime)
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToArray();
            var pending = eligible
                .Where(f =>
                    !polled.TryGetValue(f.FullName, out var stamp)
                    || stamp.Write != f.LastWriteTimeUtc.Ticks
                    || stamp.Created != f.CreationTimeUtc.Ticks
                    || stamp.Size != f.Length
                    || stamp.Retry <= Environment.TickCount64
                )
                .Take(options.RecentCount + 1)
                .ToArray();
            backlog =
                pending.Length > options.RecentCount
                || eligible.Any(f =>
                    polled.TryGetValue(f.FullName, out var stamp)
                    && stamp.Retry != long.MaxValue
                    && !pending.Contains(f)
                );
            candidates = pending.Take(options.RecentCount).Select(f => new Candidate(f)).ToArray();
        }
        else
            candidates = single == null ? FindCandidates(options, writtenSince, token) : [SelectedFile(single)];
        var matches = new Dictionary<string, RecordedMatch>(StringComparer.Ordinal);
        var stamps = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        List<ReplayImportProblem> problems = [];
        var importer = new ReplayMatchImporter();
        for (int i = 0; i < candidates.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var candidate = candidates[i];
            var file = candidate.File;
            try
            {
                if (ReadCandidate(candidate, importer, token, out var stamp) is { } match)
                {
                    matches.TryAdd(match.Id, match);
                    locations[match.Id] = file.FullName;
                    stamps[file.FullName] = stamp;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                problems.Add(new(file.Name, error.Message));
            }
            progress?.Report(new(i + 1, candidates.Length, file.Name));
        }

        token.ThrowIfCancellationRequested();
        int added = matches.Count == 0 ? 0 : store.Import(matches.Values);
        // Publish stamps only after the history updates succeed, so a failed pass can be retried.
        foreach (var (path, stamp) in stamps)
            accepted[path] = stamp;
        if (accepted.Count > 2000)
        {
            var keep = candidates.Select(c => c.File.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in accepted.Keys.Where(k => !keep.Contains(k)).ToArray())
                accepted.Remove(key);
        }
        if (automatic && candidates.Length > 0)
        {
            if (polled.Count + candidates.Length > 20000)
                polled.Clear();
            foreach (var candidate in candidates)
            {
                var file = candidate.File;
                long retry = problems.Any(p => p.FileName == file.Name)
                    ? Environment.TickCount64 + 600000
                    : long.MaxValue;
                polled[file.FullName] = (file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks, file.Length, retry);
            }
            if (!backlog && problems.Count == 0)
                store.AdvanceReplayPoll(options, start);
        }
        int alreadyKnown = candidates.Length - problems.Count - added;
        return new(candidates.Length, added, alreadyKnown, problems.AsReadOnly());
    }

    static Candidate SelectedFile(string path)
    {
        var file = new FileInfo(path);
        if (!ReplayInspector.IsSavedReplayName(file.Name) || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Choose a saved .w3g replay, not a link or active recording.");
        return new(file, Selected: true);
    }

    RecordedMatch? ReadCandidate(
        Candidate candidate,
        ReplayMatchImporter importer,
        CancellationToken token,
        out FileStamp stamp
    )
    {
        var file = candidate.File;
        byte[] bytes;
        using (var stream = File.OpenRead(file.FullName))
        {
            // The stamp and bytes belong to the same open file. A replacement can keep the old write time.
            stamp = Fingerprints.Stamp(stream);
            if (
                !candidate.Selected
                && candidate.ExpectedMatchIds == null
                && stamp.ChangeTicks > 0
                && accepted.TryGetValue(file.FullName, out var prior)
                && stamp == prior
            )
                return null;
            bytes = ReplayInspector.ReadBytes(stream);
        }
        var replay = ReplayInspector.Inspect(bytes, token);
        var match = importer.Prepare(replay, file.Name, DateTime.FromFileTimeUtc(stamp.LastWriteTicks), token);
        if (candidate.ExpectedMatchIds is { } ids && !ids.Contains(match.Id, StringComparer.Ordinal))
            throw new InvalidDataException(
                "The saved replay has different content from the history entry selected for rereading."
            );
        return match;
    }

    static List<FileInfo> SavedFiles(string folder, CancellationToken token)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException("Choose an existing replay folder.");
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose the real replay folder, not a linked directory.");
        var files = new List<FileInfo>();
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", enumeration))
        {
            token.ThrowIfCancellationRequested();
            if (!ReplayInspector.IsSavedReplayName(file.Name))
                continue;
            if (files.Count >= 20000)
                throw new IOException(
                    "This folder has over 20,000 replays. Choose a smaller folder; no files were imported."
                );
            files.Add(file);
        }
        return files;
    }

    Candidate[] FindCandidates(ReplayHistorySettings options, DateTimeOffset? writtenSince, CancellationToken token)
    {
        var files = SavedFiles(options.Folder, token);
        var recent = files
            .Where(f => writtenSince == null || f.LastWriteTimeUtc >= writtenSince.Value.UtcDateTime)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(options.RecentCount)
            .Select(f => new Candidate(f))
            .ToArray();
        if (writtenSince != null)
            return recent;

        // A full history scan also upgrades games saved by older readers outside the recent window.
        var outdated = store
            .Snapshot.Matches.Where(m =>
                m.Match.ReplaySha256.Length > 0 && ReplayMatchImporter.NeedsEvidenceReread(m.Match)
            )
            .ToLookup(m => m.Match.FileName, m => m.Match.Id, StringComparer.OrdinalIgnoreCase);
        if (outdated.Count == 0)
            return recent;
        var rereads = files
            .Where(f => outdated.Contains(f.Name))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(MaxRereads)
            .Select(f => new Candidate(f, outdated[f.Name]));
        return recent.Concat(rereads).DistinctBy(c => c.File.FullName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<string> FindFolders(string? documents = null)
    {
        string root = Path.Combine(
            documents ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Warcraft III"
        );
        List<string> found = [];
        void Add(string path)
        {
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                found.Add(path);
        }
        try
        {
            Add(Path.Combine(root, "Replays", "Autosaved", "Multiplayer"));
            string accounts = Path.Combine(root, "BattleNet");
            if (Directory.Exists(accounts))
                foreach (string account in Directory.EnumerateDirectories(accounts).Take(64))
                    if ((File.GetAttributes(account) & FileAttributes.ReparsePoint) == 0)
                        Add(Path.Combine(account, "Replays", "Autosaved", "Multiplayer"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return found.AsReadOnly();
    }
}
