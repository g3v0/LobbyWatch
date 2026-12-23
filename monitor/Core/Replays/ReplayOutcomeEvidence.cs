using LobbyWatch.Replays;

namespace LobbyWatch;

public sealed record ReplayOutcomeEvidence(int? WinnerTeam, bool Draw, string Detail)
{
    internal const string NativeDrawDetail = "The native replay result records a draw for the match.";
    public bool Conflicting { get; init; }

    // A native result attached to an exit can be recorded well after play ends.
    // Only the pinned map's closing vote and draw routine establish this cutoff.
    internal long? DrawCutoffMilliseconds { get; init; }

    /// <summary>Interpret native result records by their connection reason. Local
    /// records describe the replay saver, not the player named on each record.</summary>
    public static ReplayOutcomeEvidence Read(
        ReplayInspection replay,
        IReadOnlyList<MatchPlayer> players,
        bool teamsReliable
    )
    {
        var last = replay.Leaves.LastOrDefault();
        int? saver = last?.Reason == 12 ? last.PlayerId : null;
        HashSet<int> winners = [];
        bool draw = false;
        foreach (var leave in replay.Leaves)
        {
            int? subject = leave.Reason switch
            {
                1 => leave.PlayerId,
                12 => saver,
                _ => null,
            };
            var player = players.SingleOrDefault(p => p.PlayerId == subject);
            if (player == null)
                continue;
            if (leave.Result == 10)
                draw = true;
            if (teamsReliable && leave.Result == 9)
                winners.Add(player.Team);
        }
        if (draw)
            return new(null, true, NativeDrawDetail)
            {
                DrawCutoffMilliseconds = teamsReliable ? replay.LegionEnding?.DrawCutoffMilliseconds : null,
            };
        if (winners.Count == 1)
            return new(
                winners.Single(),
                false,
                "Explicit native victory result (9), associated using the leave reason and replay saver."
            );
        if (winners.Count > 1)
            return new(null, false, "Conflicting explicit native victory records; no winning team established.")
            {
                Conflicting = true,
            };
        if (teamsReliable && replay.LegionEnding is { } ending)
            return ending;
        int endingLeaves = replay.Leaves.Count(l => l.Milliseconds >= replay.DurationMilliseconds - 30000);
        string codes = string.Join(
            ", ",
            replay
                .Leaves.Where(l => l.Milliseconds >= replay.DurationMilliseconds - 30000)
                .Select(l => $"{l.Reason}/{l.Result}")
                .Distinct()
                .Order()
        );
        string detail =
            $"Final 30 seconds checked: {endingLeaves} departure records"
            + (codes.Length == 0 ? ". " : $" (reason/result {codes}). ")
            + "No native winner marker. Generic exits and departure order do not identify the winning team.";
        if (LegionReplayMaps.Find(replay.AdvertisedMapDigest) != null)
            detail += players.Any(p => p.ReportedGames != null)
                ? " Legion may end without a native victory; later saved counters or a reviewed result are needed."
                : " A reviewed result is needed.";
        return new(null, false, detail);
    }
}
