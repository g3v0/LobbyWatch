using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

/// <summary>Reads saved files only. A closed replay is not proof of a completed match.</summary>
public sealed class ReplayMatchImporter
{
    // Version 7 uses the verified draw timing to identify last-minute departures.
    public const int EvidenceVersion = 7;

    internal static bool NeedsEvidenceReread(RecordedMatch match) =>
        match.ReplayEvidenceVersion < 6
        || match.ReplayEvidenceVersion == 6
            && match.ExplicitDraw
            && match.TeamsReliable
            && LegionReplayMaps.IsPinned(match)
            && match.Players.Any(p => !p.LeftEarly && p.LeftAtMilliseconds < match.DurationMilliseconds);

    public const string UnpinnedEvidence =
        "Legion version not pinned by this build: recognised by its file name and by save codes that pass their checksum. Unique human identities, fixed colors and two matching teams.";

    public RecordedMatch Prepare(string path, CancellationToken token = default)
    {
        if (!ReplayInspector.IsSavedReplayName(path))
            throw new InvalidDataException("Choose a saved .w3g replay, not TempReplay.");
        var replay = ReplayInspector.Read(path, out var savedUtc, token);
        return Prepare(replay, Path.GetFileName(path), savedUtc, token);
    }

    public RecordedMatch Prepare(
        ReplayInspection replay,
        string fileName,
        DateTimeOffset savedUtc,
        CancellationToken token = default
    ) => Prepare(replay, fileName, savedUtc, null, token);

    internal RecordedMatch Prepare(
        ReplayInspection replay,
        string fileName,
        DateTimeOffset savedUtc,
        LegionStartupReading? recovered,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        if (!replay.FrameComplete || replay.Players.Count is < 1 or > 24)
            throw new InvalidDataException("Replay has no supported, unique full BattleTag roster.");
        var map = LegionReplayMaps.Find(replay.AdvertisedMapDigest);
        var occupied = replay.Slots.Where(s => s.Occupied && !s.Computer && s.Team < 24).ToArray();
        bool unique =
            occupied.Select(s => s.PlayerId).Distinct().Count() == occupied.Length
            && replay.Players.Select(p => p.PlayerId).Distinct().Count() == replay.Players.Count
            && replay.Players.Select(p => p.Identity.Key).Distinct().Count() == replay.Players.Count;
        if (!unique)
            throw new InvalidDataException("Ambiguous replay player or slot identities.");
        bool bound = occupied.All(s => replay.Players.Any(p => p.PlayerId == s.PlayerId));
        // Recognising an unpinned release requires both a matching file name
        // and valid startup evidence from the save-code reader.
        string? unpinned = map == null ? LegionReplayMaps.VersionFromFileName(replay.MapPath) : null;
        var startup =
            map != null || unpinned != null
                ? recovered ?? LegionStartupReading.Unavailable()
                : LegionStartupReading.Unavailable();
        if (startup.Players.Count == 0)
            unpinned = null;
        bool legion = map != null || unpinned != null;
        string version = map?.Version ?? unpinned ?? "";
        // Legion's fixed-color sides come from the map layout; native team
        // numbers alone cannot establish arbitrary custom-map alliances.
        bool teams =
            legion
            && bound
            && replay.UnknownActions.Count == 0
            && occupied.Length is >= 2 and <= 8
            && occupied.Select(s => s.Color).Distinct().Count() == occupied.Length
            && occupied.All(s => s.Color is >= 0 and <= 7 && s.Team == s.Color / 4)
            && occupied.Select(s => s.Team).Distinct().Count() == 2;
        List<MatchPlayer> players = [];
        var open = ReplaySlot.OpenSeats(replay.Slots);
        foreach (var person in replay.Players)
        {
            var slots = replay
                .Slots.Index()
                .Where(s => s.Item.Occupied && !s.Item.Computer && s.Item.PlayerId == person.PlayerId)
                .ToArray();
            var slot = slots.Length == 1 ? slots[0].Item : null;
            if (slot?.Team >= 24)
                continue; // Observers do not receive competitive history.
            var stats = startup.Players.GetValueOrDefault(person.PlayerId);
            var departures = replay.Leaves.Where(l => l.PlayerId == person.PlayerId).ToArray();
            players.Add(
                new(
                    person.Identity.Display,
                    person.PlayerId,
                    slot?.Team ?? -1,
                    slot?.Color ?? -1,
                    stats?.Elo,
                    stats?.GamesPlayed,
                    stats?.Wins,
                    stats?.GamesLeftEarly,
                    false
                )
                {
                    Slot = slot != null && open.Count > 0 ? slots[0].Index : null,
                    StartupEloIssue = startup.Issues.FirstOrDefault(issue => issue.PlayerId == person.PlayerId)?.Reason
                        ?? startup.UnavailableReason,
                    LeftAtMilliseconds = departures.Length == 0 ? null : departures.Min(l => l.Milliseconds),
                    DisconnectReported = departures.Any(l => l.Result == 1),
                }
            );
        }
        if (players.Count == 0)
            throw new InvalidDataException("Replay has no identifiable participants.");
        var outcome = ReplayOutcomeEvidence.Read(replay, players, teams);
        long earlyBefore = outcome.DrawCutoffMilliseconds ?? replay.DurationMilliseconds - 60000;
        for (int i = 0; i < players.Count; i++)
            if (players[i].LeftAtMilliseconds < earlyBefore)
                players[i] = players[i] with { LeftEarly = true };
        string mapName = legion ? "Legion TD " + version : Path.GetFileName(replay.MapPath.Replace('\\', '/'));
        var match = new RecordedMatch(
            replay.ContentSha256.Length == 64 ? replay.ContentSha256 : replay.Sha256,
            replay.Sha256,
            fileName,
            savedUtc,
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(mapName) ? "Unknown map" : mapName,
            replay.AdvertisedMapDigest,
            legion ? "Legion TD · " + version : "Map " + replay.AdvertisedMapDigest,
            legion ? LegionReplayMaps.CounterProfile : "",
            replay.DurationMilliseconds,
            teams,
            TeamEvidence(),
            players.AsReadOnly(),
            outcome.WinnerTeam,
            outcome.Detail
        )
        {
            OpenSlots = open.Count > 0 || bound && occupied.Length == players.Count ? open : null,
            MapFile = CompactMapStatus.SafeText(replay.MapPath, LocalMapPaths.MaximumMetadataLength),
            LobbyName = CompactMapStatus.SafeText(replay.GameName),
            Host = CompactMapStatus.SafeText(replay.Host),
            ReplayEvidenceVersion = EvidenceVersion,
            ExplicitDraw = outcome.Draw,
            ConflictingOutcomeEvidence = outcome.Conflicting,
            InterruptionReason = InterruptionReason(),
        };
        // Reject a malformed record inside the per-file import boundary, before
        // it can invalidate the transaction containing other healthy replays.
        MatchHistoryStore.Validate(match);
        return match;

        string TeamEvidence()
        {
            if (!teams)
                return "Team mapping or map/action profile is unsupported; local ratings are unavailable.";
            return map != null
                ? "Pinned Legion map; unique human identities, fixed colors and two matching teams."
                : UnpinnedEvidence;
        }

        string InterruptionReason()
        {
            if (legion && bound && occupied.Select(s => s.Team).Distinct().Count() < 2)
                return "Only one human team is present; single-team practice games are ignored.";
            return players.Any(p => !replay.Leaves.Any(l => l.PlayerId == p.PlayerId))
                ? "The recording is missing ending records for one or more participants; completion cannot be established."
                : "";
        }
    }
}
