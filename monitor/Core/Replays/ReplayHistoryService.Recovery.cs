using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

// A preview holds only local references and immutable participant IDs. Reopen
// the file and verify its identity and roster again after the user confirms.
internal sealed record RecoveryFile(string Path, string MatchId, IReadOnlySet<int> Players);

public sealed class RecoveryPreview
{
    internal ReplayHistoryService Owner { get; }
    internal IReadOnlyList<RecoveryFile> Files { get; }
    internal int Submitted;
    public IReadOnlyList<ReplayImportProblem> Problems { get; }
    public int Games => Files.Count;
    public int Players => Files.Sum(f => f.Players.Count);
    public string Host => Owner.DecoderHost;

    internal IEnumerable<RecoveryFile[]> Batches()
    {
        List<RecoveryFile> batch = [];
        int rows = 0;
        foreach (var file in Files)
        {
            if (batch.Count > 0 && rows + file.Players.Count > LegionReplayRecovery.MaxRows)
            {
                yield return batch.ToArray();
                batch.Clear();
                rows = 0;
            }
            batch.Add(file);
            rows += file.Players.Count;
        }
        if (batch.Count > 0)
            yield return batch.ToArray();
    }

    public const string PrivacyNotice =
        "The service receives sync codes, game counts and information derived from players’ usernames (BattleTags). "
        + "This can identify players. The service also sees your IP address. "
        + "Full BattleTags, replay files, chat and notes stay on this PC.";
    public string Disclosure =>
        $"Send {Players} player {(Players == 1 ? "record" : "records")} from {Games} {(Games == 1 ? "game" : "games")}?\n"
        + (
            Games > 1
                ? $"Up to {Batches().Count()} requests with up to {LegionReplayRecovery.MaxRows} players each.\n"
                : ""
        )
        + $"Destination   https://{Host}/v2/legion/startup\n\n{PrivacyNotice}";

    internal RecoveryPreview(
        ReplayHistoryService owner,
        List<RecoveryFile> files,
        List<ReplayImportProblem> problems
    ) => (Owner, Files, Problems) = (owner, files.AsReadOnly(), problems.AsReadOnly());
}

public sealed partial class ReplayHistoryService
{
    readonly LegionReplayRecovery? decoder;
    readonly object cancelGate = new();
    CancellationTokenSource? current;
    DateTimeOffset nextRequest;
    public string DecoderHost { get; } = "";

    internal ReplayHistoryService(MatchHistoryStore store, LegionReplayRecovery decoder, string host) =>
        (this.store, this.decoder, DecoderHost) = (store, decoder, host);

    public void Cancel()
    {
        lock (cancelGate)
            current?.Cancel();
    }

    internal static bool IsCandidate(RecordedMatch match) =>
        match.ReplaySha256.Length > 0
        && (
            LegionReplayMaps.IsLegion(match)
            || LegionReplayMaps.Find(match.MapSha1) != null
            || LegionReplayMaps.VersionFromFileName(match.MapFile) != null
        );

    public bool HasLocalReplay(string id) => locations.TryGetValue(id, out var path) && File.Exists(path);

    // Only paths selected or scanned this session and names in the configured
    // folder are candidates. Never trust an absolute path from saved history.
    public Task<RecoveryPreview> PrepareRecoveryAsync(
        string id,
        BattleTag? player,
        CancellationToken token = default
    ) =>
        Task.Run(
            () =>
            {
                string folder = store.Preferences.Folder;
                var files =
                    id.Length > 0 && HasLocalReplay(id) || !Directory.Exists(folder)
                        ? new Dictionary<string, FileInfo>()
                        : SavedFiles(folder, token).ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
                string? Locate(RecordedMatch match)
                {
                    if (
                        locations.TryGetValue(match.Id, out var path)
                        && File.Exists(path)
                        && (
                            id.Length > 0
                            || files.TryGetValue(Path.GetFileName(path), out var found)
                                && string.Equals(found.FullName, path, StringComparison.OrdinalIgnoreCase)
                        )
                    )
                        return path;
                    return files.GetValueOrDefault(match.FileName)?.FullName;
                }
                return Preview(
                    store
                        .Snapshot.Matches.Reverse()
                        .Select(g => g.Match)
                        .Where(m => IsCandidate(m) && (id.Length == 0 || id == m.Id))
                        .Select(m => (m, Locate(m))),
                    player,
                    token
                );
            },
            token
        );

    public async Task<RecoveryPreview> PrepareFilesAsync(
        IEnumerable<string> paths,
        BattleTag? player,
        CancellationToken token
    )
    {
        var selected = paths.Take(65).ToArray();
        if (selected.Length is < 1 or > 64)
            throw new ArgumentException("Select between 1 and 64 replay files.");
        var targets = new Dictionary<string, (RecordedMatch, string?)>();
        List<ReplayImportProblem> problems = [];
        foreach (var path in selected)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var full = Path.GetFullPath(path);
                var match = await Task.Run(
                    () =>
                    {
                        var target = SelectedFile(full);
                        var local = new ReplayMatchImporter().Prepare(target.File.FullName, token);
                        if (!IsCandidate(local))
                            throw new InvalidDataException("This file is not a supported Legion replay.");
                        store.Import([local]);
                        return local;
                    },
                    token
                );
                targets.TryAdd(match.Id, (match, full));
            }
            catch (Exception error)
                when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                problems.Add(new(Path.GetFileName(path), error.Message));
            }
        }
        return await Task.Run(() => Preview(targets.Values, player, token, problems), token);
    }

    RecoveryPreview Preview(
        IEnumerable<(RecordedMatch Match, string? Path)> targets,
        BattleTag? player,
        CancellationToken token,
        List<ReplayImportProblem>? initial = null
    )
    {
        if (decoder == null)
            throw new InvalidOperationException("No online recovery service is configured.");
        List<RecoveryFile> work = [];
        List<ReplayImportProblem> problems = initial ?? [];
        var issues = new Dictionary<(string, int), (RecoveryStatus, string)>();
        foreach (var (match, path) in targets)
        {
            token.ThrowIfCancellationRequested();
            var wanted = match
                .Players.Where(p =>
                    (player == null || MatchLedger.Key(p.BattleTag) == player.Key)
                    && !(p.MigratedStartup && p.ReportedGames != null)
                    && !(p.RemoteStartupVerified && match.RemoteStartupVersion == LegionReplayRecovery.Version)
                )
                .ToArray();
            if (wanted.Length == 0)
            {
                if (player != null && !match.Players.Any(p => MatchLedger.Key(p.BattleTag) == player.Key))
                    problems.Add(new(match.FileName, "The selected BattleTag is not a participant."));
                continue;
            }
            void Problem(MatchPlayer p, RecoveryStatus status, string message)
            {
                issues[(match.Id, p.PlayerId)] = (status, message);
                problems.Add(new(match.FileName, $"{p.BattleTag} · {message}"));
            }
            if (path == null)
            {
                foreach (var p in wanted)
                    Problem(
                        p,
                        RecoveryStatus.MissingFile,
                        "The replay is missing from the chosen folder. Locate the saved file to retry."
                    );
                continue;
            }
            try
            {
                var input = decoder.Inspect(path, match.Id, token);
                var ids = new HashSet<int>();
                foreach (var p in wanted)
                {
                    if (
                        input.Stored?.Players.Any(s =>
                            s.PlayerId == p.PlayerId
                            && (
                                s.MigratedStartup && s.ReportedGames != null
                                || s.RemoteStartupVerified
                                    && input.Stored.RemoteStartupVersion == LegionReplayRecovery.Version
                            )
                        ) == true
                    )
                        continue;
                    if (
                        input.Eligible.Any(pair =>
                            pair.PlayerId == p.PlayerId && pair.Player.Key == MatchLedger.Key(p.BattleTag)
                        )
                    )
                    {
                        ids.Add(p.PlayerId);
                        continue;
                    }
                    var issue = input.Pairs.Issues.FirstOrDefault(i => i.PlayerId == p.PlayerId);
                    string reason = issue?.Reason ?? input.Pairs.UnavailableReason;
                    Problem(
                        p,
                        issue == null ? RecoveryStatus.Unsupported
                            : reason is LegionStartupPairs.MissingSave or LegionStartupPairs.EmptyPair
                                ? RecoveryStatus.NoPair
                            : RecoveryStatus.InvalidPair,
                        reason.Length > 0 ? reason : "No eligible startup pair for this participant."
                    );
                }
                if (ids.Count > 0)
                    work.Add(new(path, match.Id, ids));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                foreach (var p in wanted)
                    Problem(
                        p,
                        RecoveryStatus.DifferentFile,
                        e is InvalidDataException ? e.Message : "The selected replay could not be opened."
                    );
            }
        }
        token.ThrowIfCancellationRequested();
        store.RecordRecoveryIssues(issues);
        return new(this, work, problems);
    }

    public Task<ReplayImportSummary?> ConfirmRecoveryAsync(RecoveryPreview preview, CancellationToken token = default)
    {
        if (preview.Owner != this || Interlocked.Exchange(ref preview.Submitted, 1) != 0)
            throw new InvalidOperationException("Prepare a new recovery preview.");
        return RunAsync(store.Preferences, null, token, null, null, preview);
    }

    async Task<ReplayImportSummary> Decode(RecoveryPreview preview, CancellationToken token)
    {
        var problems = preview.Problems.ToList();
        int games = 0,
            players = 0;
        var issues = new Dictionary<(string, int), (RecoveryStatus, string)>();
        RecoveryFile[] currentBatch = [];
        try
        {
            foreach (var batch in preview.Batches())
            {
                currentBatch = batch;
                token.ThrowIfCancellationRequested();
                Status =
                    batch.Length == 1
                        ? $"Recovering game {games + 1} of {preview.Games}"
                        : $"Recovering games {games + 1}–{games + batch.Length} of {preview.Games}";
                var wait = nextRequest - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.FromSeconds(1))
                {
                    problems.Add(
                        new(Path.GetFileName(batch[0].Path), $"Retry in {Math.Ceiling(wait.TotalSeconds)} seconds.")
                    );
                    break;
                }
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, token);
                var targets = batch
                    .Select(f => new LegionReplayRecovery.Target(f.Path, f.MatchId, f.Players))
                    .ToArray();
                var results = await decoder!.RecoverBatchAsync(targets, token);
                games += batch.Length;
                if (results.FirstOrDefault(r => r.Requested) is { } sent)
                    nextRequest = DateTimeOffset.UtcNow + (sent.RetryAfter ?? TimeSpan.FromSeconds(1));
                foreach (var (file, result) in batch.Zip(results))
                {
                    players += result.Verified;
                    if (!result.Failed && result.Verified == file.Players.Count)
                        continue;
                    problems.Add(new(Path.GetFileName(file.Path), result.Message));
                    var status =
                        result.Message.Contains("conflict", StringComparison.OrdinalIgnoreCase)
                            ? RecoveryStatus.Conflict
                        : result.StopBatch ? RecoveryStatus.Unavailable
                        : !result.Requested ? RecoveryStatus.DifferentFile
                        : RecoveryStatus.Rejected;
                    string reason = result.Failed
                        ? result.Message
                        : "The decoder could not verify this player's startup save.";
                    foreach (int id in file.Players)
                        issues[(file.MatchId, id)] = (status, reason);
                }
                if (results.Any(r => r.StopBatch))
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var file in currentBatch)
            foreach (int id in file.Players)
                issues.TryAdd(
                    (file.MatchId, id),
                    (RecoveryStatus.Cancelled, "Manual recovery was cancelled. You can retry.")
                );
            throw;
        }
        finally
        {
            store.RecordRecoveryIssues(issues);
        }
        return new(preview.Games, 0, 0, problems.AsReadOnly())
        {
            Recovery = $"Verified {players} of {preview.Players} requested readings. {problems.Count} issue(s).",
        };
    }
}
