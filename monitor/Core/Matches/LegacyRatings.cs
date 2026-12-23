using LobbyWatch.Replays;

namespace LobbyWatch;

public sealed partial class MatchHistoryStore
{
    /// <summary>Copy only missing starting observations with an exact replay, map and participant
    /// link. Repeating this after importing old recordings can resolve more of the untouched archive.</summary>
    internal int LinkLegacyRatings(ImportedRatingReplay[] imports)
    {
        if (imports.Length == 0)
            return 0;
        int linked = 0;
        Mutate(latest =>
        {
            // Match.Id usually hashes the decompressed replay. The old importer only had the file hash.
            var files = latest.Matches.ToLookup(m => m.ReplaySha256, StringComparer.Ordinal);
            var snapshot = ReferenceEquals(latest, document) ? ledger : Build(latest);
            var boards = snapshot
                .Matches.Where(g => g.Scoreboard != null)
                .ToDictionary(g => g.Match.Id, g => g.Scoreboard!);
            Dictionary<string, RecordedMatch> changes = [];
            foreach (var source in imports)
            {
                if (
                    files[source.ReplaySha256].Take(2).ToArray() is not [var match]
                    || match.CounterProfile != LegionReplayMaps.CounterProfile
                    || match.CounterProfile != "legion-oze:" + source.Schema
                    || source.MapFamily != "Legion TD Team OZE"
                    || source.Mode != "unspecified"
                    || source.Season != "unspecified"
                    || LegionReplayMaps.Find(match.MapSha1) is not { } map
                    || map.Sha256 != source.MapSha256
                    || map.Version != source.MapVersion
                )
                    continue;

                var board = boards.GetValueOrDefault(match.Id);
                MatchPlayer[]? players = null;
                for (int i = 0; i < match.Players.Count; i++)
                {
                    var player = match.Players[i];
                    if (player.ReportedElo != null || player.LegacyStartup != null)
                        continue;
                    var observation = source.Players.FirstOrDefault(r =>
                        r.PlayerId == player.PlayerId
                        && MatchLedger.Key(r.BattleTag) == MatchLedger.Key(player.BattleTag)
                    );
                    if (observation == null || board?.For(player)?.StartingElo is int start && start != observation.Elo)
                        continue;
                    players ??= match.Players.ToArray();
                    players[i] = player with
                    {
                        MigratedStartup = true,
                        LegacyStartup = new(observation.Elo, observation.GamesPlayed),
                    };
                    linked++;
                }
                if (players != null)
                    changes.Add(match.Id, match with { Players = players });
            }
            return changes.Count == 0
                ? latest
                : latest with
                {
                    Matches = latest.Matches.Select(m => changes.GetValueOrDefault(m.Id, m)).ToArray(),
                };
        });
        return linked;
    }
}
