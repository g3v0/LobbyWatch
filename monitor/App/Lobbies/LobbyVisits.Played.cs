using LobbyWatch;

internal sealed partial class LobbyVisits
{
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool Compatible(string a, string b) => a.Length == 0 || b.Length == 0 || Same(a, b);

    static bool CompatibleNames(string a, string b) => Compatible(GameText.Plain(a), GameText.Plain(b));

    // Imports created their own row under the session or replay ID when the visit was missed.
    // The observed visit owns the history row and its contemporaneous evidence.
    static bool ImportedRow(LobbyVisit v) => v.Id == v.SessionId || v.Id == v.ReplayId;

    static VisitMapLabels Labels(LobbyVisit v) => new(v.LobbyName, v.Host, v.MapName, v.MapFile);

    static LobbyVisit WithoutReplay(LobbyVisit v) =>
        v.BeforeReplay is { } original
            ? v with
            {
                LobbyName = original.LobbyName,
                Host = original.Host,
                MapName = original.MapName,
                MapFile = original.MapFile,
                ReplayId = "",
                ReplayMapSha1 = "",
                ReplaySavedUtc = null,
                ReplayDurationMilliseconds = 0,
                BeforeReplay = null,
            }
            : v;

    static bool PartialRoster(PostGameSession session, RecordedMatch replay)
    {
        if (
            !CompatibleNames(session.Host, replay.Host)
            || !CompatibleNames(session.LobbyName, replay.LobbyName)
            || !Compatible(session.MapSha1, replay.MapSha1)
            || replay.SavedUtc < session.StartedUtc
            || replay.SavedUtc - session.EndedUtc > TimeSpan.FromMinutes(2)
        )
            return false;
        var known = session.Players.Where(p => p.Identity != null).Select(p => p.Identity!.Key).ToHashSet();
        return (known.Count < session.Players.Count || session.Players.Count < replay.Players.Count)
            && known.IsSubsetOf(replay.Players.Select(p => MatchLedger.Key(p.BattleTag)));
    }

    static bool SessionVisit(PostGameSession s, LobbyVisit v)
    {
        if (
            v.LobbyName.Length == 0
            || s.LobbyName.Length == 0
            || v.LobbyName != s.LobbyName
            || !Compatible(v.Host, s.Host)
            || v.SeenUtc - s.StartedUtc < -TimeSpan.FromMinutes(1)
            || v.SeenUtc - s.EndedUtc > TimeSpan.FromMinutes(1)
        )
            return false;
        if (v.Sha1.Length > 0 && s.MapSha1.Length > 0)
            return Same(v.Sha1, s.MapSha1);
        return MapFileNames.SameRelease(v.MapFile, s.MapFile)
            || s.MapSha1.Length > 0 && Same(v.CheckedFileInUse?.Sha1 ?? "", s.MapSha1);
    }

    static bool ReplayVisit(RecordedMatch m, LobbyVisit v)
    {
        if (
            m.LobbyName.Length == 0
            || v.LobbyName.Length == 0
            || !CompatibleNames(v.LobbyName, m.LobbyName)
            || !CompatibleNames(v.Host, m.Host)
            || m.MapSha1.Length == 0
        )
            return false;
        var sinceSave = v.SeenUtc - m.SavedUtc;
        if (
            sinceSave > TimeSpan.FromMinutes(2)
            || sinceSave < -TimeSpan.FromMilliseconds(m.DurationMilliseconds) - TimeSpan.FromMinutes(2)
        )
            return false;
        string hash = Prefer(
            v.Sha1,
            v.Recovery?.RecordingSha1 is { Length: > 0 } recording
                ? recording
                : v.CheckedFileInUse?.Sha1 ?? v.WrongFileInUse?.Sha1 ?? ""
        );
        return Same(hash, m.MapSha1);
    }

    // Use the complete candidate graph before changing a row. Two recordings can describe
    // the same visit just as two visits can fit one recording. Neither ordering resolves a tie.
    static Dictionary<string, string> UniquePairs(
        IEnumerable<(string Left, string Right)> candidates,
        HashSet<string>? matchedRights = null
    )
    {
        var left = new Dictionary<string, string?>();
        var right = new Dictionary<string, string?>();
        foreach (var (source, target) in candidates)
        {
            if (!left.TryAdd(source, target) && left[source] != target)
                left[source] = null;
            if (!right.TryAdd(target, source) && right[target] != source)
                right[target] = null;
            matchedRights?.Add(target);
        }
        return left.Where(p => p.Value != null && right[p.Value] == p.Key).ToDictionary(p => p.Key, p => p.Value!);
    }

    // Missing evidence can be filled in from the other visit. Conflicting evidence must stay separate.
    static bool CanCombine(LobbyVisit a, LobbyVisit b)
    {
        if (!Compatible(a.SessionId, b.SessionId) || !Compatible(a.ReplayId, b.ReplayId))
            return false;
        if (a.ReplaySavedUtc != null && b.ReplaySavedUtc != null && a.ReplaySavedUtc != b.ReplaySavedUtc)
            return false;

        if (!CompatibleNames(a.Host, b.Host) || !CompatibleNames(a.LobbyName, b.LobbyName))
            return false;
        if (a.BeforeJoin != null && b.BeforeJoin != null && a.BeforeJoin != b.BeforeJoin)
            return false;

        if (!Compatible(a.Sha1, b.Sha1) || !Compatible(a.ReplayMapSha1, b.ReplayMapSha1))
            return false;
        if (!Compatible(a.GameReportedPath, b.GameReportedPath))
            return false;
        return CompatibleFileEvidence(a, b);
    }

    static bool CompatibleFileEvidence(LobbyVisit a, LobbyVisit b)
    {
        if (a.CheckedFileInUse != null && b.WrongFileInUse != null)
            return false;
        if (a.WrongFileInUse != null && b.CheckedFileInUse != null)
            return false;
        if (a.CheckedFileInUse != null && b.CheckedFileInUse != null && a.CheckedFileInUse != b.CheckedFileInUse)
            return false;
        if (a.WrongFileInUse != null && b.WrongFileInUse != null && a.WrongFileInUse != b.WrongFileInUse)
            return false;
        return true;
    }

    static LobbyVisit Combine(LobbyVisit visit, LobbyVisit? extra)
    {
        if (extra == null)
            return visit;
        return visit with
        {
            LobbyName = Prefer(visit.LobbyName, extra.LobbyName),
            Host = Prefer(visit.Host, extra.Host),
            MapName = Prefer(visit.MapName, extra.MapName),
            MapFile = Prefer(visit.MapFile, extra.MapFile),
            SessionId = Prefer(visit.SessionId, extra.SessionId),
            ReplayId = Prefer(visit.ReplayId, extra.ReplayId),
            ReplayMapSha1 = Prefer(visit.ReplayMapSha1, extra.ReplayMapSha1),
            ReplaySavedUtc = visit.ReplaySavedUtc ?? extra.ReplaySavedUtc,
            ReplayDurationMilliseconds =
                visit.ReplayDurationMilliseconds > 0
                    ? visit.ReplayDurationMilliseconds
                    : extra.ReplayDurationMilliseconds,
            ObservedStartUtc = visit.ObservedStartUtc ?? extra.ObservedStartUtc,
            ObservedEndUtc = visit.ObservedEndUtc ?? extra.ObservedEndUtc,
            GameReportedPath = Prefer(visit.GameReportedPath, extra.GameReportedPath),
            BeforeJoin = visit.BeforeJoin ?? extra.BeforeJoin,
            CheckedFileInUse = visit.CheckedFileInUse ?? extra.CheckedFileInUse,
            WrongFileInUse = visit.WrongFileInUse ?? extra.WrongFileInUse,
        };
    }

    public void ImportPlayed(IReadOnlyList<PostGameSession> observed, MatchLedger ledger, string ownBattleTag)
    {
        var sessions = observed.TakeLast(Limit).ToArray();
        var bySession = sessions.ToDictionary(s => s.Id);
        // A roster can identify a replay even when the lobby digest was unavailable.
        var rosterPairs = sessions.SelectMany(s =>
            ledger
                .ObservedMatchCandidates(s)
                .Where(r =>
                    r.Match.ReplaySha256.Length > 0
                    && CompatibleNames(s.Host, r.Match.Host)
                    && CompatibleNames(s.LobbyName, r.Match.LobbyName)
                )
                .Select(r => (Session: s.Id, Replay: r.Match.Id))
        );
        var rosterReplays = new HashSet<string>();
        var sessionReplays = UniquePairs(rosterPairs, rosterReplays);
        var replaySessions = sessionReplays.ToDictionary(p => p.Value, p => p.Key);
        string owner = MatchLedger.Key(ownBattleTag);
        var recordedReplays = ledger.Matches.Where(r => r.Match.ReplaySha256.Length > 0);
        var recentIds = recordedReplays.TakeLast(Limit).Select(r => r.Match.Id).ToHashSet();
        var savedReplayIds = visits.Values.Where(v => v.ReplayId.Length > 0).Select(v => v.ReplayId).ToHashSet();
        var replays = recordedReplays
            .Select(r => r.Match)
            .Where(m =>
                replaySessions.ContainsKey(m.Id)
                || savedReplayIds.Contains(m.Id)
                || recentIds.Contains(m.Id)
                    && (m.LobbyName.Length > 0 || m.Host.Length > 0)
                    && m.ReplayEvidenceVersion >= 4
                    && owner.Length > 0
                    && m.Players.Any(p => MatchLedger.Key(p.BattleTag) == owner)
            )
            .ToArray();

        // Only the importer's row ID proves that a stored hash came from a replay.
        // Leave advertised hashes on observed lobbies intact.
        foreach (
            var v in visits
                .Values.Where(v =>
                    v.Stage == LobbyVisitStage.Played
                    && ImportedRow(v)
                    && v.ReplayId.Length > 0
                    && v.ReplayMapSha1.Length == 0
                    && v.Sha1.Length > 0
                )
                .ToArray()
        )
        {
            if (v.SessionId.Length == 0 && v.Id == v.ReplayId)
                Save(v with { ReplayMapSha1 = v.Sha1, ReplaySavedUtc = v.SeenUtc, Sha1 = "" });
            else if (
                bySession.TryGetValue(v.SessionId, out var session)
                && ledger.Matches.Any(r => r.Match.Id == v.ReplayId && Same(r.Match.MapSha1, v.Sha1))
            )
                Save(v with { ReplayMapSha1 = v.Sha1, Sha1 = session.MapSha1 });
        }

        var live = visits
            .Values.Where(v => v.Stage == LobbyVisitStage.Played && !ImportedRow(v) && v.SessionId.Length == 0)
            .Select(WithoutReplay)
            .ToArray();
        var storedSessions = visits.Values.Where(v => v.SessionId.Length > 0).ToLookup(v => v.SessionId);
        var sessionVisits = UniquePairs(
            from s in sessions
            where !storedSessions[s.Id].Any(v => !ImportedRow(v))
            from v in live
            where (v.ReplayId.Length == 0 || v.ReplayId == sessionReplays.GetValueOrDefault(s.Id)) && SessionVisit(s, v)
            select (s.Id, v.Id)
        );
        foreach (var s in sessions.Reverse())
        {
            var stored = storedSessions[s.Id].ToArray();
            if (stored.Length > 1)
                continue;
            var old = stored.SingleOrDefault();
            var liveVisit = sessionVisits.TryGetValue(s.Id, out string? id) ? visits.GetValueOrDefault(id) : null;
            if (liveVisit != null && old != null && !CanCombine(liveVisit, old))
                continue;
            var visit = liveVisit
                ?? old
                ?? new LobbyVisit(
                    s.Id,
                    s.LobbyName,
                    s.Host,
                    s.MapName,
                    s.MapFile,
                    s.MapSha1FromRecording ? "" : s.MapSha1,
                    LobbyVisitStage.Played,
                    s.EndedUtc
                )
                {
                    ReplayMapSha1 = s.MapSha1FromRecording ? s.MapSha1 : "",
                };
            visit = Combine(visit, liveVisit == null ? null : old);
            var names = visit.BeforeReplay ?? Labels(visit);
            names = new(
                Prefer(names.LobbyName, s.LobbyName),
                Prefer(names.Host, s.Host),
                Prefer(names.MapName, s.MapName),
                Prefer(names.MapFile, s.MapFile)
            );
            Save(
                visit with
                {
                    Stage = LobbyVisitStage.Played,
                    SessionId = s.Id,
                    BeforeJoin = visit.BeforeJoin ?? s.BeforeJoin,
                    ObservedStartUtc = visit.ObservedStartUtc ?? (s.MissedStart ? null : s.StartedUtc),
                    ObservedEndUtc = visit.ObservedEndUtc
                        ?? (playingConnection != null && joinedId == visit.Id ? null : s.EndedUtc),
                    LobbyName = Prefer(names.LobbyName, visit.LobbyName),
                    Host = Prefer(names.Host, visit.Host),
                    MapName = Prefer(names.MapName, visit.MapName),
                    MapFile = Prefer(names.MapFile, visit.MapFile),
                    BeforeReplay = visit.BeforeReplay == null ? null : names,
                },
                replaces: liveVisit != null ? old?.Id : null
            );
        }

        var played = visits
            .Values.Where(v => v.Stage == LobbyVisitStage.Played && (v.Id != v.ReplayId || v.SessionId.Length > 0))
            .Select(WithoutReplay)
            .ToArray();
        var replayVisits = UniquePairs(
            from m in replays
            from v in played
            where
                (v.ReplayId.Length == 0 || v.ReplayId == m.Id)
                && (
                    replaySessions.TryGetValue(m.Id, out string? sid)
                        ? v.SessionId == sid
                            && CompatibleNames(v.Host, m.Host)
                            && CompatibleNames(v.LobbyName, m.LobbyName)
                            && Compatible(v.Sha1, m.MapSha1)
                        : !rosterReplays.Contains(m.Id)
                            && ReplayVisit(m, v)
                            && (!bySession.TryGetValue(v.SessionId, out var session) || PartialRoster(session, m))
                )
            select (m.Id, v.Id)
        );
        var eligibleReplayIds = replays.Select(m => m.Id).ToHashSet();
        foreach (
            var linked in visits
                .Values.Where(v =>
                    v.BeforeReplay != null
                    && eligibleReplayIds.Contains(v.ReplayId)
                    && replayVisits.GetValueOrDefault(v.ReplayId) != v.Id
                )
                .ToArray()
        )
            Save(WithoutReplay(linked));
        var replayRows = visits.Values.Where(v => v.ReplayId.Length > 0).ToLookup(v => v.ReplayId);
        foreach (var m in replays.Reverse())
        {
            var stored = replayRows[m.Id].ToArray();
            if (stored.Length > 1)
                continue;
            var old = stored.SingleOrDefault();
            var matched = replayVisits.TryGetValue(m.Id, out string? id) ? visits.GetValueOrDefault(id) : null;
            if (
                matched != null
                && old != null
                && matched.Id != old.Id
                && (!ImportedRow(old) || !CanCombine(matched, old))
            )
                continue;
            var visit = matched
                ?? old
                ?? new LobbyVisit(
                    m.Id,
                    m.LobbyName,
                    m.Host,
                    m.MapName,
                    m.MapFile,
                    "",
                    LobbyVisitStage.Played,
                    m.SavedUtc
                );
            var extra = matched != null && old != null && matched.Id != old.Id ? old : null;
            // Re-evaluate inferred links when a later import introduces a second plausible
            // replay. Keep the visit's original labels so the replay cannot corroborate itself.
            var before = visit.BeforeReplay
                ?? (matched != null && (extra != null || old == null) ? Labels(visit) : null);
            visit = Combine(visit, extra);
            Save(
                visit with
                {
                    ReplayId = m.Id,
                    ReplayMapSha1 = Prefer(m.MapSha1, visit.ReplayMapSha1),
                    ReplaySavedUtc = m.SavedUtc,
                    ReplayDurationMilliseconds = m.DurationMilliseconds,
                    LobbyName = Prefer(visit.LobbyName, m.LobbyName),
                    Host = Prefer(visit.Host, m.Host),
                    MapName = Prefer(visit.MapName, m.MapName),
                    MapFile = Prefer(visit.MapFile, m.MapFile),
                    BeforeReplay = before,
                },
                replaces: extra?.Id
            );
        }
    }
}
