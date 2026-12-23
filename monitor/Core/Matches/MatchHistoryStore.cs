using System.Security.Cryptography;
using System.Text.Json;
using Wc3.SimpleApi;

namespace LobbyWatch;

public sealed record MonitoringPause(
    string SessionId,
    string MapSha1,
    DateTimeOffset AtUtc,
    IReadOnlyList<string> Players
);

public sealed record MatchHistoryDocument(
    int SchemaVersion,
    IReadOnlyList<RecordedMatch> Matches,
    IReadOnlyList<MatchDecision> Decisions,
    IReadOnlyList<PlayerSighting> Sightings,
    ReplayHistorySettings Preferences
)
{
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    )]
    public IReadOnlyList<MonitoringPause>? MonitoringPauses { get; init; }
    public IReadOnlyList<PostGameSession> ObservedGames { get; init; } = [];
    public IReadOnlyList<LegionLiveReceipt> LiveCaptures { get; init; } = [];

    /// <summary>The user's decisions about map files, one per advertised SHA-1.</summary>
    public IReadOnlyList<MapReview> MapReviews { get; init; } = [];
}

/// <summary>Local source ledger; derived ratings are rebuilt, never incrementally trusted from disk.</summary>
public sealed partial class MatchHistoryStore
{
    const int MaxBytes = 64 * 1024 * 1024,
        MaxMatches = 10000,
        MaxPlayers = 50000;
    readonly string path;

    // Only writers wait for disk I/O and ledger construction. Readers see the last published snapshot.
    readonly object writers = new();
    readonly object gate = new();
    long revision;
    MatchHistoryDocument document = new(2, [], [], [], new());
    MatchLedger ledger = new([], [], []);

    // Digest of the validated file behind the current document. A writer can replace
    // the file with another of the same size and timestamp, including between imports.
    byte[]? fileDigest;

    // What the map catalog says about each advertised SHA-1 in the history. It
    // is supplied by the application (the catalog belongs to its thread) and is
    // not stored here: the catalog and the publisher list are the source.
    IReadOnlyDictionary<string, MapFacts> mapFacts = new Dictionary<string, MapFacts>();
    public long Revision
    {
        get
        {
            lock (gate)
                return revision;
        }
    }
    public IReadOnlyList<MapReview> MapReviews
    {
        get
        {
            lock (gate)
                return document.MapReviews;
        }
    }

    public MapVerdict Standing(PostGameSession session)
    {
        lock (gate)
            return MatchLedger.Standing(
                session.MapSha1,
                session.Scoreboard != null || Replays.LegionReplayMaps.Find(session.MapSha1) != null,
                mapFacts.GetValueOrDefault(session.MapSha1),
                document.MapReviews.FirstOrDefault(r => r.Sha1 == session.MapSha1),
                observed: true
            );
    }

    IEnumerable<string> HistoryMapHashes() =>
        document.Matches.Select(m => m.MapSha1).Concat(document.ObservedGames.Select(g => g.MapSha1));

    public IReadOnlyList<string> MapHashes
    {
        get
        {
            lock (writers)
                return HistoryMapHashes().Where(h => h.Length == 40).Distinct(StringComparer.Ordinal).ToArray();
        }
    }

    /// <summary>
    /// Brings the ledger up to date with the map catalog. Cheap to call often:
    /// nothing is rebuilt, and the revision does not move, unless a fact about
    /// a map in this history actually changed.
    /// </summary>
    public bool SetMapFacts(IReadOnlyDictionary<string, MapFacts> facts)
    {
        lock (writers)
            return ApplyFacts(facts);
    }

    public bool TrySetMapFacts(long expected, IReadOnlyDictionary<string, MapFacts> facts, out long published)
    {
        lock (writers)
        {
            published = Revision;
            if (expected != published)
                return false;
            ApplyFacts(facts);
            published = Revision;
            return true;
        }
    }

    bool ApplyFacts(IReadOnlyDictionary<string, MapFacts> facts)
    {
        var relevant = HistoryMapHashes()
            .Where(facts.ContainsKey)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(h => h, h => facts[h], StringComparer.Ordinal);
        if (
            relevant.Count == mapFacts.Count
            && relevant.All(pair => mapFacts.TryGetValue(pair.Key, out var old) && old == pair.Value)
        )
            return false;
        var computed = Build(document, relevant);
        lock (gate)
        {
            mapFacts = relevant;
            ledger = computed;
            revision++;
        }
        return true;
    }

    MatchLedger Build(MatchHistoryDocument d, IReadOnlyDictionary<string, MapFacts>? facts = null) =>
        new(
            d.Matches,
            d.Decisions,
            d.Sightings,
            d.Preferences.OwnBattleTag,
            d.LiveCaptures,
            facts ?? mapFacts,
            d.MapReviews,
            d.ObservedGames,
            d.MonitoringPauses
        );

    /// <summary>Records, replaces or (with <c>null</c>) removes the user's decision about one map file. It applies to every game on that file.</summary>
    public void ReviewMap(string sha1, bool? cheat)
    {
        sha1 = sha1.ToLowerInvariant();
        Mutate(latest =>
        {
            if (!latest.Matches.Any(m => m.MapSha1 == sha1) && !latest.ObservedGames.Any(g => g.MapSha1 == sha1))
                throw new InvalidDataException("No recorded match was played on this map file.");
            var reviews = latest.MapReviews.Where(r => r.Sha1 != sha1).ToList();
            if (cheat != null)
                reviews.Add(new(sha1, cheat.Value, DateTimeOffset.UtcNow));
            return latest with { MapReviews = reviews.ToArray() };
        });
    }

    public MatchHistoryStore(string path)
    {
        this.path = Path.GetFullPath(path);
        Reload();
    }

    public MatchLedger Snapshot
    {
        get
        {
            lock (gate)
                return ledger;
        }
    }
    public ReplayHistorySettings Preferences
    {
        get
        {
            lock (gate)
                return document.Preferences.DeepClone();
        }
    }
    public IReadOnlyList<PostGameSession> ObservedGames
    {
        get
        {
            lock (gate)
                return document.ObservedGames;
        }
    }

    public ObservedCounterResult? ObservedCounters(PostGameSession session)
    {
        lock (gate)
        {
            return LegionSaves.AgreedCounters(
                session,
                document
                    .LiveCaptures.Where(r => Math.Abs((r.EndedUtc - session.EndedUtc).TotalSeconds) <= 30)
                    .Select(r => LegionSaves.Winner(session, r))
                    .OfType<ObservedCounterResult>()
            );
        }
    }

    // A pause is not the end of a game. Store only the evidence needed to match a
    // subsequent recording, without fabricating a result or a completed visit.
    public void RecordMonitoringPause(PostGameSession session, DateTimeOffset now)
    {
        var players = session.Players.Where(p => !p.IsObserver).ToArray();
        if (
            session.Scoreboard != null
            || session.MapSha1.Length != 40
            || players.Length < 2
            || players.Any(p => p.Identity == null)
            || now < session.StartedUtc
        )
            return;
        var pause = new MonitoringPause(
            session.Id,
            session.MapSha1,
            now,
            players.Select(p => p.Identity!.Display).ToArray()
        );
        Mutate(d =>
            d with
            {
                MonitoringPauses = (d.MonitoringPauses ?? [])
                    .Where(p => p.SessionId != session.Id)
                    .Append(pause)
                    .TakeLast(MaxMatches)
                    .ToArray(),
            }
        );
    }

    public void RecordSession(PostGameSession session) => Mutate(d => SaveSession(d, session, false));

    public void RecordScoreboard(
        PostGameSession session,
        DateTimeOffset capturedUtc,
        IReadOnlyList<LegionScoreboardRow> rows
    )
    {
        var updated = LegionScoreboard.Attach(session, capturedUtc, rows);
        if (updated.EndedUtc == default)
            updated = updated with { EndedUtc = capturedUtc };
        Mutate(d => SaveSession(d, updated, true));
    }

    static MatchHistoryDocument SaveSession(MatchHistoryDocument d, PostGameSession session, bool capture)
    {
        var old = d.ObservedGames.FirstOrDefault(g => g.Id == session.Id);
        if (
            old != null
            && (old.Scoreboard != null || session.Scoreboard != null || d.Decisions.Any(r => r.MatchId == session.Id))
        )
        {
            if (
                old.StartedUtc != session.StartedUtc
                || old.MapSha1.Length > 0 && session.MapSha1.Length > 0 && old.MapSha1 != session.MapSha1
                || !old
                    .Players.OrderBy(p => p.Slot)
                    .Select(p => (p.Slot, p.Team, p.Name))
                    .SequenceEqual(session.Players.OrderBy(p => p.Slot).Select(p => (p.Slot, p.Team, p.Name)))
            )
                throw new InvalidDataException("The stored game and new observation describe different sessions.");
            var incoming = session.Scoreboard;
            session = capture
                ? old.WithMissingColorsFrom(session.Players)
                : session with
                {
                    Scoreboard = old.Scoreboard,
                };
            if (incoming != null)
                session = LegionScoreboard.Attach(session, incoming.CapturedUtc, incoming.Rows, incoming.Table);
            if (ReferenceEquals(old, session))
                return d;
        }
        if (old != null)
            session = session.WithMissingColorsFrom(old.Players);
        var games = d.ObservedGames.Where(g => g.Id != session.Id).Append(session).OrderBy(g => g.EndedUtc).ToList();
        if (games.Count > MaxMatches)
        {
            var reviewed = d.Decisions.Select(r => r.MatchId).ToHashSet();
            int oldest = games.FindIndex(g => g.Id != session.Id && g.Scoreboard == null && !reviewed.Contains(g.Id));
            if (oldest < 0)
                throw new InvalidDataException(
                    "Observed match history is full. Existing scoreboards and reviews were preserved."
                );
            games.RemoveAt(oldest);
        }
        return d with { ObservedGames = games.ToArray() };
    }

    sealed class TagConverter : System.Text.Json.Serialization.JsonConverter<BattleTag>
    {
        public override BattleTag Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && BattleTag.TryParse(reader.GetString(), out var tag)
                ? tag!
                : throw new JsonException("Invalid observed BattleTag");

        public override void Write(Utf8JsonWriter writer, BattleTag tag, JsonSerializerOptions options) =>
            writer.WriteStringValue(tag.Display);
    }

    static readonly JsonSerializerOptions StorageJson = new() { MaxDepth = 16, Converters = { new TagConverter() } };

    public void SavePreferences(ReplayHistorySettings preferences)
    {
        var copy = preferences.DeepClone();
        Mutate(latest =>
        {
            var old = latest.Preferences;
            copy.ImportSinceUtc =
                !copy.AutoImport ? null
                : old.AutoImport && old.Folder.Equals(copy.Folder, StringComparison.OrdinalIgnoreCase)
                    ? old.ImportSinceUtc ?? DateTimeOffset.UtcNow
                : DateTimeOffset.UtcNow;
            return latest with { Preferences = copy };
        });
    }

    internal void AdvanceReplayPoll(ReplayHistorySettings start, DateTimeOffset through)
    {
        Mutate(latest =>
        {
            var current = latest.Preferences;
            if (!current.AutoImport || current.Folder != start.Folder || current.ImportSinceUtc != start.ImportSinceUtc)
                return latest;
            var copy = current.DeepClone();
            copy.ImportSinceUtc = through;
            return latest with { Preferences = copy };
        });
    }

    public void Reload()
    {
        lock (writers)
        {
            var latest = Read(out var digest);
            Adopt(latest, digest);
        }
    }

    internal MatchHistoryDocument Document
    {
        get
        {
            lock (gate)
                return document;
        }
    }

    public int Import(IEnumerable<RecordedMatch> matches)
    {
        var frozen = matches.Select(Freeze).ToArray();
        int added = 0;
        Mutate(latest =>
        {
            var merged = latest.Matches.ToDictionary(m => m.Id, StringComparer.Ordinal);
            bool enriched = false;
            foreach (var fresh in frozen)
            {
                if (merged.TryAdd(fresh.Id, fresh))
                {
                    added++;
                    continue;
                }

                var updated = MergeReplayReading(merged[fresh.Id], fresh);
                if (updated == null)
                    continue;

                merged[fresh.Id] = updated;
                enriched = true;
            }
            return added == 0 && !enriched ? latest : latest with { Matches = merged.Values.ToArray() };
        });
        return added;
    }

    // Null means the original file already contains the best usable reading.
    static RecordedMatch? MergeReplayReading(RecordedMatch stored, RecordedMatch fresh)
    {
        if (!ReadsMore(stored, fresh))
        {
            if (stored.FinalSave == null && fresh.FinalSave is { } final && final.Compare(stored) != null)
                return stored with { FinalSave = final };
            return null;
        }

        if (stored.Players.Count != fresh.Players.Count)
            return null;
        var prior = stored.Players.ToDictionary(p => p.PlayerId);
        if (
            fresh.Players.Any(p =>
                !prior.TryGetValue(p.PlayerId, out var old)
                || MatchLedger.Key(p.BattleTag) != MatchLedger.Key(old.BattleTag)
            )
        )
            return null;
        if (
            fresh.RemoteStartupVersion > 0
            && fresh.Players.Any(p =>
                p.ReportedGames != null
                && prior[p.PlayerId] is { ReportedGames: not null } old
                && (
                    p.ReportedGames != old.ReportedGames
                    || p.ReportedElo != old.ReportedElo
                    || p.ReportedWins != old.ReportedWins
                    || p.ReportedLeaves != old.ReportedLeaves
                )
            )
        )
            return null;

        // At the same evidence version a startup reply adds counters. It cannot
        // revise an established team, ending, departure, or local save. A previously
        // unrecognised map may still need the full reading to establish teams.
        if (
            fresh.RemoteStartupVersion > 0
            && stored.ReplayEvidenceVersion == fresh.ReplayEvidenceVersion
            && Replays.LegionReplayMaps.IsLegion(stored)
            && (stored.TeamsReliable || !fresh.TeamsReliable)
        )
        {
            if (
                stored.MapSha1 != fresh.MapSha1
                || stored.DurationMilliseconds != fresh.DurationMilliseconds
                || fresh.Players.Any(p => (p.Team, p.Color) != (prior[p.PlayerId].Team, prior[p.PlayerId].Color))
            )
                return null;
            var readings = fresh.Players.ToDictionary(p => p.PlayerId);
            return stored with
            {
                RemoteStartupVersion = Math.Max(stored.RemoteStartupVersion, fresh.RemoteStartupVersion),
                Players = stored
                    .Players.Select(player =>
                        readings[player.PlayerId] is { RemoteStartupVerified: true } row
                            ? player with
                            {
                                ReportedElo = row.ReportedElo,
                                ReportedGames = row.ReportedGames,
                                ReportedWins = row.ReportedWins,
                                ReportedLeaves = row.ReportedLeaves,
                                RemoteStartupVerified = true,
                                StartupEloIssue = "",
                                Recovery = RecoveryStatus.None,
                            }
                            : player
                    )
                    .ToArray(),
            };
        }

        // Keep the original recording identity and its position in history.
        var reread = fresh with
        {
            Players = fresh.Players.Select(p => p with { LegacyStartup = prior[p.PlayerId].LegacyStartup }).ToArray(),
            FileName = stored.FileName,
            SavedUtc = stored.SavedUtc,
            ImportedUtc = stored.ImportedUtc,
            ReplaySha256 = stored.ReplaySha256,
            RemoteStartupVersion = Math.Max(stored.RemoteStartupVersion, fresh.RemoteStartupVersion),
            FinalSave = null,
        };
        if (!Replays.LegionReplayMaps.IsLegion(stored))
        {
            var save = fresh.FinalSave ?? stored.FinalSave;
            return save?.Compare(reread) != null ? reread with { FinalSave = save } : reread;
        }

        // A public build can carry existing save evidence forward only while
        // Legion identity, supported teams and the saved result's context hold.
        if (!Replays.LegionReplayMaps.IsLegion(reread) || stored.TeamsReliable && !reread.TeamsReliable)
            return null;
        if (
            stored.FinalSave != null
            && (
                stored.DurationMilliseconds != reread.DurationMilliseconds
                || reread.Players.Any(p => prior[p.PlayerId].Team != p.Team)
            )
        )
            return null;
        return reread with
        {
            FinalSave = stored.FinalSave,
            Players = reread
                .Players.Select(player =>
                {
                    var old = prior[player.PlayerId];
                    if (
                        player.RemoteStartupVerified
                        || (
                            reread.RemoteStartupVersion > 0 && old.ReportedGames == null && player.ReportedGames != null
                        )
                    )
                        return player;
                    return player with
                    {
                        ReportedElo = old.ReportedElo,
                        ReportedGames = old.ReportedGames,
                        ReportedWins = old.ReportedWins,
                        ReportedLeaves = old.ReportedLeaves,
                        RemoteStartupVerified = old.RemoteStartupVerified,
                        StartupEloIssue = old.StartupEloIssue,
                        Recovery = old.Recovery,
                        MigratedStartup = old.MigratedStartup,
                    };
                })
                .ToArray(),
        };
    }

    /// <summary>
    /// Whether a fresh replay reading is eligible to replace the stored one.
    /// A newer evidence version takes precedence. At the same version, a newly
    /// pinned map or improved decoder can still supply evidence worth keeping.
    /// </summary>
    public static bool ReadsMore(RecordedMatch stored, RecordedMatch fresh)
    {
        if (stored.ReplayEvidenceVersion != fresh.ReplayEvidenceVersion)
            return stored.ReplayEvidenceVersion < fresh.ReplayEvidenceVersion;
        // A retry can contain only the missing rows. The number of decoded
        // rows in this reply alone says nothing about what it will add.
        if (
            fresh.RemoteStartupVersion > 0
            && fresh.Players.Any(p =>
                p.RemoteStartupVerified
                && (
                    fresh.RemoteStartupVersion > stored.RemoteStartupVersion
                    || stored.Players.Any(old => old.PlayerId == p.PlayerId && !old.RemoteStartupVerified)
                )
            )
        )
            return true;

        if (stored.CounterProfile.Length == 0 && fresh.CounterProfile.Length > 0)
            return true;
        if (!stored.TeamsReliable && fresh.TeamsReliable)
            return true;
        if (stored.Players.Count(p => p.ReportedGames != null) < fresh.Players.Count(p => p.ReportedGames != null))
            return true;

        bool unresolved =
            stored.ExplicitWinnerTeam == null && !stored.ExplicitDraw && !stored.ConflictingOutcomeEvidence;
        return unresolved && (fresh.ExplicitWinnerTeam != null || fresh.ExplicitDraw);
    }

    internal void RecordRecoveryIssues(
        IReadOnlyDictionary<(string Match, int Player), (RecoveryStatus Status, string Reason)> issues
    )
    {
        if (issues.Count == 0)
            return;
        Mutate(d =>
        {
            bool changed = false;
            var updated = d
                .Matches.Select(m =>
                {
                    MatchPlayer[]? rows = null;
                    for (int i = 0; i < m.Players.Count; i++)
                    {
                        var p = m.Players[i];
                        if (
                            p.RemoteStartupVerified
                            || !issues.TryGetValue((m.Id, p.PlayerId), out var issue)
                            || p.Recovery == issue.Status && p.StartupEloIssue == issue.Reason
                        )
                            continue;
                        rows ??= m.Players.ToArray();
                        string reason = Text(issue.Reason, 400)
                            ? issue.Reason
                            : "Manual recovery failed. Check the saved replay and retry.";
                        rows[i] = p with { Recovery = issue.Status, StartupEloIssue = reason };
                        changed = true;
                    }
                    return rows == null ? m : m with { Players = rows };
                })
                .ToArray();
            return changed ? d with { Matches = updated } : d;
        });
    }

    public void Decide(string id, MatchResultKind? result, int? winner = null)
    {
        Mutate(latest =>
        {
            var snapshot = ReferenceEquals(latest, document) ? ledger : Build(latest);
            var resolved = snapshot.Matches.SingleOrDefault(m => m.Match.Id == id);
            // A post-game import may have linked a replay since the user chose the result.
            if (resolved == null && latest.ObservedGames.FirstOrDefault(g => g.Id == id) is { } session)
                resolved = snapshot.FindObservedMatch(session);
            if (resolved == null)
                throw new InvalidDataException("The match is missing or cannot be identified uniquely.");
            var match = resolved.Match;
            if (
                result == MatchResultKind.TeamWin
                && (!match.TeamsReliable || !match.Players.Any(p => p.Team == winner))
            )
                throw new InvalidDataException("Choose a recorded team from a supported match.");
            if (
                result == MatchResultKind.TeamWin
                && (MatchLedger.Interruption(match, latest.Preferences.OwnBattleTag) != null || match.ExplicitDraw)
            )
                throw new InvalidDataException("A drawn or interrupted replay cannot be assigned a team winner.");
            if (result == MatchResultKind.Draw && !match.TeamsReliable)
                throw new InvalidDataException("This map's team model is not supported.");
            string evidenceId = snapshot.SessionId(match.Id) ?? match.Id;
            var decisions = latest.Decisions.Where(d => d.MatchId != match.Id && d.MatchId != evidenceId).ToList();
            if (result != null)
                decisions.Add(
                    new(
                        evidenceId,
                        result.Value,
                        result == MatchResultKind.TeamWin ? winner : null,
                        DateTimeOffset.UtcNow
                    )
                );
            return latest with { Decisions = decisions.ToArray() };
        });
    }

    public void Observe(PlayerRosterSnapshot roster)
    {
        if (roster.Frozen || roster.ObservedUtc == null || roster.Players.Count == 0)
            return;
        var players = roster
            .Players.Where(p => p.Identity != null && !p.IsObserver)
            .Select(p => p.Identity!)
            .GroupBy(p => p.Key)
            .Where(g => g.Count() == 1)
            .Select(g => g.Single())
            .ToArray();
        lock (gate)
            if (
                players.All(p =>
                    document.Sightings.Any(s =>
                        MatchLedger.Key(s.BattleTag) == p.Key && s.SeenUtc >= roster.ObservedUtc
                    )
                )
            )
                return;
        Mutate(latest =>
        {
            var seen = latest.Sightings.ToDictionary(s => MatchLedger.Key(s.BattleTag), StringComparer.Ordinal);
            bool changed = false;
            foreach (var player in players)
                if (!seen.TryGetValue(player.Key, out var old) || old.SeenUtc < roster.ObservedUtc)
                {
                    seen[player.Key] = new(player.Display, roster.ObservedUtc.Value);
                    changed = true;
                }
            return changed ? latest with { Sightings = seen.Values.ToArray() } : latest;
        });
    }

    internal void InitializeCopy(MatchHistoryDocument copy) =>
        Mutate(d =>
            fileDigest == null && !File.Exists(path)
                ? copy
                : throw new IOException("Destination history already exists.")
        );

    void Mutate(Func<MatchHistoryDocument, MatchHistoryDocument> change)
    {
        lock (writers)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var writer = new FileStream(
                path + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            var latest = Read(out var latestDigest);
            var next = change(latest);
            if (ReferenceEquals(latest, next))
            {
                Adopt(latest, latestDigest);
                return;
            }
            int required = RequiredSchemaVersion(next);
            if (next.SchemaVersion < required)
                next = next with { SchemaVersion = required };
            Validate(next);
            var frozen = Freeze(next);
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
                frozen with
                {
                    ObservedGames = frozen.ObservedGames.Select(LegionScoreboard.ForStorage).ToArray(),
                },
                StorageJson
            );
            if (bytes.Length > MaxBytes)
                throw new InvalidDataException(
                    "Match history reached its 64 MiB limit. Original history is preserved."
                );
            var digest = SHA256.HashData(bytes);
            if (digest.AsSpan().SequenceEqual(latestDigest))
            {
                Adopt(latest, latestDigest);
                return;
            }
            // Derive before writing: a malformed result cannot replace a healthy file.
            var computed = Build(frozen);
            StoredFile.WriteWithBackup(path, bytes);
            Publish(frozen, computed, digest);
        }
    }

    void Adopt(MatchHistoryDocument latest, byte[]? digest)
    {
        if (Revision != 0 && ReferenceEquals(latest, document))
            return;
        var frozen = Freeze(latest);
        Publish(frozen, Build(frozen), digest);
    }

    void Publish(MatchHistoryDocument frozen, MatchLedger computed, byte[]? digest)
    {
        lock (gate)
        {
            document = frozen;
            ledger = computed;
            fileDigest = digest;
            revision++;
        }
    }

    MatchHistoryDocument Read(out byte[]? digest)
    {
        using var file = StoredFile.OpenReadIfPresent(path);
        if (file == null)
        {
            digest = null;
            return fileDigest == null ? document : new(2, [], [], [], new());
        }
        if (file.Length > MaxBytes)
            throw new InvalidDataException("Match history exceeds 64 MiB; original file preserved.");
        digest = SHA256.HashData(file);
        if (digest.AsSpan().SequenceEqual(fileDigest))
            return document;
        // The open handle still refers to the same file if another process replaces the path.
        file.Position = 0;
        byte[] bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        MatchHistoryDocument? value;
        try
        {
            value = JsonSerializer.Deserialize<MatchHistoryDocument>(bytes, StorageJson);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("Match history could not be read; original file preserved.", error);
        }
        Validate(value!);
        return value!;
    }

    static int RequiredSchemaVersion(MatchHistoryDocument history)
    {
        // Older readers only recognize session decisions if a scoreboard exists.
        if (history.SchemaVersion == 12)
            return 12;
        if (history.Decisions.Count > 0)
        {
            var reviewed = history.Decisions.Select(d => d?.MatchId).ToHashSet();
            if (history.ObservedGames.Any(s => s.Scoreboard == null && reviewed.Contains(s.Id)))
                return 12;
        }
        if (
            history.SchemaVersion == 11
            || history.MonitoringPauses != null
            || history.ObservedGames.Any(s => s.BoardStatus != BoardCaptureStatus.Unknown)
            || history.LiveCaptures.Any(r => r.Before.Historical != null || r.After.Historical != null)
            || history.Matches.Any(m =>
                m.FinalSave?.Snapshot.Historical != null
                || m.Players.Any(p => p.MigratedStartup || p.Recovery != RecoveryStatus.None)
            )
        )
            return 11;
        // Each version protects its evidence from being dropped by older writers.
        if (history.Matches.Any(m => m.Players.Any(p => p.LegacyStartup != null)))
            return 10;
        if (history.ObservedGames.Any(game => game.Players.Any(p => p.ColorIndex.HasValue)))
            return 9;
        if (
            history.ObservedGames.Any(game =>
                game.Scoreboard is { } board
                && (
                    board.Table != null
                    || board.Rows.Any(row =>
                        row.BoardName != null
                        || !row.StartingElo.HasValue
                        || row.DisplayedElo.HasValue
                        || !PlayerMatchResult.IsKnown(row.Result)
                    )
                )
            )
        )
            return 8;
        if (history.ObservedGames.Any(game => game.Scoreboard?.Rows.Any(row => row.LeftAtSeconds.HasValue) == true))
            return 7;
        if (history.ObservedGames.Any(game => game.Scoreboard != null))
            return 6;
        if (history.MapReviews.Count > 0)
            return 5;
        if (history.ObservedGames.Count > 0)
            return 4;
        return 3; // Includes support for live-save receipts.
    }

    static MatchHistoryDocument Freeze(MatchHistoryDocument d) =>
        new(
            RequiredSchemaVersion(d),
            Array.AsReadOnly(d.Matches.Select(Freeze).ToArray()),
            Array.AsReadOnly(d.Decisions.ToArray()),
            Array.AsReadOnly(d.Sightings.ToArray()),
            d.Preferences.DeepClone()
        )
        {
            ObservedGames = Array.AsReadOnly(
                d.ObservedGames.Select(g =>
                        g with
                        {
                            Players = Array.AsReadOnly(g.Players.ToArray()),
                            OpenSlots = g.OpenSlots?.ToList().AsReadOnly(),
                            Scoreboard = g.Scoreboard is { } board
                                ? board with
                                {
                                    Rows = Array.AsReadOnly(board.Rows.ToArray()),
                                }
                                : null,
                        }
                    )
                    .ToArray()
            ),
            LiveCaptures = Array.AsReadOnly(
                d.LiveCaptures.Select(r => r with { Players = Array.AsReadOnly(r.Players.ToArray()) }).ToArray()
            ),
            MonitoringPauses =
                d.MonitoringPauses == null
                    ? null
                    : Array.AsReadOnly(
                        d.MonitoringPauses.Select(p => p with { Players = Array.AsReadOnly(p.Players.ToArray()) })
                            .ToArray()
                    ),
            MapReviews = Array.AsReadOnly(d.MapReviews.ToArray()),
        };

    static RecordedMatch Freeze(RecordedMatch match)
    {
        Validate(match);
        return match with
        {
            Players = Array.AsReadOnly(match.Players.ToArray()),
            OpenSlots = match.OpenSlots?.ToList().AsReadOnly(),
        };
    }

    static bool ValidSlots(IReadOnlyList<OpenPlayerSlot>? open, IEnumerable<int?> participants)
    {
        if (open is not { Count: > 0 })
            return true;
        if (open.Count > 32)
            return false;
        HashSet<int> occupied = [];
        foreach (int? seat in participants)
            if (seat is int n && (n is < 0 or > 31 || !occupied.Add(n)))
                return false;
        return open.All(s =>
            s.Team is >= 0 and < 24
            && s.Slot is >= 0 and < 32
            && s.ColorIndex is null or (>= 0 and < 24)
            && occupied.Add(s.Slot)
        );
    }

    static bool Hash(string? value, int size = Digests.Sha256Length) => Digests.IsLowerHex(value, size);

    static bool Text(string? value, int length, bool empty = false) =>
        value != null && (empty || value.Length > 0) && value.Length <= length && !value.Any(char.IsControl);

    internal static void Validate(RecordedMatch m)
    {
        const string invalid = "Invalid recorded match.";
        if (m == null || !Hash(m.Id) || !Hash(m.ReplaySha256) || !Text(m.FileName, 260))
            throw new InvalidDataException(invalid);

        if (
            !Text(m.MapName, 500)
            || !Text(m.MapFile, LocalMapPaths.MaximumMetadataLength, empty: true)
            || (m.MapSha1 != "" && !Hash(m.MapSha1, 40))
        )
            throw new InvalidDataException(invalid);
        if (!Text(m.LobbyName, 180, empty: true) || !Text(m.Host, 180, empty: true) || !Text(m.Pool, 180))
            throw new InvalidDataException(invalid);
        if (!Text(m.CounterProfile, 120, empty: true) || !Text(m.TeamEvidence, 1000) || !Text(m.OutcomeEvidence, 1000))
            throw new InvalidDataException(invalid);

        const long maxDuration = 7 * 24 * 60 * 60 * 1000L;
        if (m.SavedUtc == default || m.ImportedUtc == default || m.DurationMilliseconds is < 0 or > maxDuration)
            throw new InvalidDataException(invalid);
        if (m.Players is not { Count: >= 1 and <= 24 })
            throw new InvalidDataException(invalid);

        if (
            m.ReplayEvidenceVersion is < 0 or > ReplayMatchImporter.EvidenceVersion
            || m.RemoteStartupVersion is < 0 or > LegionReplayRecovery.Version
            || !Text(m.InterruptionReason, 1500, empty: true)
        )
            throw new InvalidDataException("Unsupported replay ending evidence.");

        ValidatePlayers(m);
        if (!ValidSlots(m.OpenSlots, m.Players.Select(p => p.Slot)))
            throw new InvalidDataException("Invalid recorded open slots.");
        if (
            m.TeamsReliable && (m.Players.Any(p => p.Team < 0) || m.Players.Select(p => p.Team).Distinct().Count() != 2)
        )
            throw new InvalidDataException("Unsupported match team structure.");
        if (m.ExplicitWinnerTeam != null && (!m.TeamsReliable || !m.Players.Any(p => p.Team == m.ExplicitWinnerTeam)))
            throw new InvalidDataException("Invalid recorded winner.");
        if (
            m.FinalSave != null
            && (
                m.FinalSave.Snapshot?.Code == null
                || m.FinalSave.Snapshot.Historical != null && m.FinalSave.Compare(m) == null
            )
        )
            throw new InvalidDataException("Invalid final save for this recording.");
        m.FinalSave?.Snapshot.ValidateHistorical();
    }

    static void ValidatePlayers(RecordedMatch match)
    {
        const string invalid = "Invalid or ambiguous match player.";
        HashSet<string> tags = new(StringComparer.Ordinal);
        HashSet<int> ids = [];
        foreach (var player in match.Players)
        {
            if (player == null || !BattleTag.TryParse(player.BattleTag, out var tag) || !tags.Add(tag!.Key))
                throw new InvalidDataException(invalid);
            if (player.PlayerId is < 1 or > 255 || !ids.Add(player.PlayerId))
                throw new InvalidDataException(invalid);

            if (player.Team is < -1 or > 23 || player.Color is < -1 or > 23 || player.Slot is < 0 or > 31)
                throw new InvalidDataException(invalid);
            if (player.LeftAtMilliseconds < 0 || player.LeftAtMilliseconds > match.DurationMilliseconds)
                throw new InvalidDataException(invalid);

            if (!ValidStartup(match, player))
                throw new InvalidDataException(invalid);
        }
    }

    static bool ValidStartup(RecordedMatch match, MatchPlayer player)
    {
        if (!Enum.IsDefined(player.Recovery) || !Text(player.StartupEloIssue, 400, empty: true))
            return false;
        if (player.MigratedStartup && player.ReportedElo == null && player.LegacyStartup == null)
            return false;
        if (player.RemoteStartupVerified && (match.RemoteStartupVersion == 0 || player.ReportedGames == null))
            return false;

        if (player.LegacyStartup is { } legacy)
        {
            if (legacy.Elo < 0 || legacy.GamesPlayed < 0)
                return false;
            if (
                match.CounterProfile != Replays.LegionReplayMaps.CounterProfile
                || !Replays.LegionReplayMaps.IsPinned(match)
            )
                return false;
        }

        // The four reported counters are a single observation. A partial set cannot be used.
        if (player.ReportedGames is not int games)
            return player.ReportedElo == null && player.ReportedWins == null && player.ReportedLeaves == null;

        return games >= 0
            && player.ReportedElo is >= 0
            && player.ReportedWins is >= 0
            && player.ReportedWins <= games
            && player.ReportedLeaves is >= 0
            && player.ReportedLeaves <= games;
    }

    static bool ValidPause(MonitoringPause? pause)
    {
        if (pause == null || !Guid.TryParseExact(pause.SessionId, "N", out _))
            return false;
        if (!Hash(pause.MapSha1, 40) || pause.AtUtc == default)
            return false;
        if (pause.Players is not { Count: >= 2 and <= 24 })
            return false;
        if (pause.Players.Any(tag => !BattleTag.TryParse(tag, out _)))
            return false;
        return pause.Players.Select(MatchLedger.Key).Distinct().Count() == pause.Players.Count;
    }

    static void ValidateObservedGame(PostGameSession game)
    {
        const string invalid = "Invalid observed game.";
        if (game == null || !Enum.IsDefined(game.BoardStatus) || !Guid.TryParseExact(game.Id, "N", out _))
            throw new InvalidDataException(invalid);
        if (game.StartedUtc == default || game.EndedUtc < game.StartedUtc)
            throw new InvalidDataException(invalid);
        if (
            !Text(game.MapFile, LocalMapPaths.MaximumMetadataLength, empty: true)
            || !Text(game.MapName, 180, empty: true)
            || (game.MapSha1 != "" && !Hash(game.MapSha1, 40))
        )
            throw new InvalidDataException(invalid);
        if (!Text(game.LobbyName, 180, empty: true) || !Text(game.Host, 180, empty: true))
            throw new InvalidDataException(invalid);

        if (game.Players is not { Count: >= 2 and <= 32 })
            throw new InvalidDataException(invalid);
        foreach (var player in game.Players)
        {
            if (player == null || !Text(player.Name, 80, empty: true))
                throw new InvalidDataException(invalid);
            if (player.Team is < 0 or > 32 || player.ColorIndex is < 0 or > 23)
                throw new InvalidDataException(invalid);
            if (player.Identity != null && player.Identity.Display != player.Name)
                throw new InvalidDataException(invalid);
        }

        if (!ValidSlots(game.OpenSlots, game.Players.Select(p => (int?)p.Slot)))
            throw new InvalidDataException(invalid);
        if (game.Players.Select(p => p.Team).Distinct().Count() != 2)
            throw new InvalidDataException(invalid);
        if (game.ScoreWinner is int side && (game.ScoreConflict || !game.Players.Any(p => p.Team == side)))
            throw new InvalidDataException(invalid);

        if (game.Scoreboard is not { } board)
            return;
        var roster = game with { Scoreboard = null };
        var verified = LegionScoreboard.Attach(roster, board.CapturedUtc, board.Rows, board.Table);
        if (!verified.Scoreboard!.Rows.SequenceEqual(board.Rows))
            throw new InvalidDataException("Stored scoreboard names must match the observed BattleTags.");
    }

    static void Validate(MatchHistoryDocument d)
    {
        const string unsupported = "Unsupported or oversized match-history file; original preserved.";
        if (d == null || d.SchemaVersion is < 1 or > 12 || d.Preferences == null)
            throw new InvalidDataException(unsupported);
        if (
            d.MapReviews is not { Count: <= MaxMatches }
            || d.ObservedGames is not { Count: <= MaxMatches }
            || d.LiveCaptures is not { Count: <= MaxMatches }
            || d.Matches is not { Count: <= MaxMatches }
            || d.Decisions is not { Count: <= MaxMatches }
            || d.Sightings is not { Count: <= MaxPlayers }
        )
            throw new InvalidDataException(unsupported);

        var prefs = d.Preferences;
        if (
            !Text(prefs.Folder, 2000, empty: true)
            || !Text(prefs.OwnBattleTag, 80, empty: true)
            || (prefs.OwnBattleTag.Length > 0 && !BattleTag.TryParse(prefs.OwnBattleTag, out _))
            || prefs.RecentCount is < 1 or > 500
        )
            throw new InvalidDataException("Invalid replay history preferences.");
        if (d.MonitoringPauses is { } pauses && (pauses.Count > MaxMatches || !pauses.All(ValidPause)))
            throw new InvalidDataException("Invalid monitoring pause.");

        foreach (var game in d.ObservedGames)
            ValidateObservedGame(game);
        if (
            d.MapReviews.Any(r => r == null || !Hash(r.Sha1, 40) || r.ChangedUtc == default)
            || d.MapReviews.Select(r => r.Sha1).Distinct().Count() != d.MapReviews.Count
        )
            throw new InvalidDataException("Invalid map review.");
        if (d.ObservedGames.Select(g => g.Id).Distinct().Count() != d.ObservedGames.Count)
            throw new InvalidDataException("Duplicate observed game.");
        foreach (var match in d.Matches)
            Validate(match);
        foreach (var capture in d.LiveCaptures)
            LegionSaves.Validate(capture);
        int required = RequiredSchemaVersion(d);
        if (required >= 11 && d.SchemaVersion < required)
            throw new InvalidDataException($"This evidence requires match history format {required}.");
        if (d.LiveCaptures.Select(r => r.Id).Distinct().Count() != d.LiveCaptures.Count)
            throw new InvalidDataException("Duplicate live-save receipt.");
        if (d.Matches.Select(m => m.Id).Distinct().Count() != d.Matches.Count)
            throw new InvalidDataException("Duplicate match identity.");
        var byId = d.Matches.ToDictionary(m => m.Id);
        var reviewed = d.Decisions.Select(r => r?.MatchId).ToHashSet();
        foreach (var session in d.ObservedGames)
            if (reviewed.Contains(session.Id) && session.AsMatch() is { } observed)
                byId.Add(session.Id, observed);
        HashSet<string> decisions = [];
        foreach (var decision in d.Decisions)
        {
            if (
                decision == null
                || !decisions.Add(decision.MatchId)
                || !byId.TryGetValue(decision.MatchId, out var match)
            )
                throw new InvalidDataException("Invalid match review.");
            if (!Enum.IsDefined(decision.Result) || decision.ChangedUtc == default)
                throw new InvalidDataException("Invalid match review.");

            bool validWinner = decision.Result switch
            {
                MatchResultKind.TeamWin => match.TeamsReliable && match.Players.Any(p => p.Team == decision.WinnerTeam),
                MatchResultKind.Draw => match.TeamsReliable && decision.WinnerTeam == null,
                _ => decision.WinnerTeam == null,
            };
            if (!validWinner)
                throw new InvalidDataException("Invalid match review.");
        }
        HashSet<string> seen = [];
        foreach (var sighting in d.Sightings)
            if (
                sighting == null
                || !BattleTag.TryParse(sighting.BattleTag, out var tag)
                || !seen.Add(tag!.Key)
                || sighting.SeenUtc == default
            )
                throw new InvalidDataException("Invalid last-seen record.");
    }
}
