namespace LobbyWatch;

/// <summary>Local ratings rebuilt from resolved matches in chronological order.</summary>
internal sealed class LocalMatchRatings
{
    public IReadOnlyList<LocalRatingPoint> ByFamily { get; }
    public IReadOnlyList<LocalRatingPoint> ByVersion { get; }
    readonly Dictionary<(string Player, string? Pool), WinLoss> records = [];
    readonly Dictionary<string, LocalRatingPoint[]> familyPointsByPlayer,
        versionPointsByPlayer;

    public LocalMatchRatings(IEnumerable<ResolvedMatch> matches)
    {
        Dictionary<(string Pool, string Player), double> familyRatings = [],
            versionRatings = [];
        List<LocalRatingPoint> familyHistory = [],
            versionHistory = [];
        foreach (var game in matches)
        {
            if (!game.Match.TeamsReliable || game.HeldForMapReview || game.Result == MatchResultKind.Excluded)
                continue;
            // Everyone on each side contributes to its starting mean, including players
            // whose personal outcome did not qualify for a rating change.
            var teams = game
                .Match.Players.GroupBy(p => p.Team)
                .OrderBy(group => group.Key)
                .Select(group => group.Select(p => (Player: p, Result: game.RecordResultFor(p))).ToArray())
                .ToArray();
            if (teams.Length != 2 || !teams.Any(team => team.Any(p => PlayerMatchResult.IsWinOrLoss(p.Result))))
                continue;

            string family = game.Match.Family,
                version = game.Match.Pool;
            familyHistory.AddRange(RateGame(familyRatings, family, game, teams));
            var versionPoints = RateGame(versionRatings, version, game, teams);
            versionHistory.AddRange(versionPoints);

            // Each rated player has one personal result even when both tracks change.
            foreach (var point in versionPoints)
            {
                string player = MatchLedger.Key(point.BattleTag);
                bool won = point.Result == PlayerMatchResult.Win;
                Count(player, null, won);
                Count(player, version, won);
                if (family != version)
                    Count(player, family, won);
            }
        }
        ByFamily = familyHistory.AsReadOnly();
        ByVersion = versionHistory.AsReadOnly();
        familyPointsByPlayer = IndexByPlayer(familyHistory);
        versionPointsByPlayer = IndexByPlayer(versionHistory);
    }

    static Dictionary<string, LocalRatingPoint[]> IndexByPlayer(List<LocalRatingPoint> points) =>
        points
            .GroupBy(point => MatchLedger.Key(point.BattleTag))
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

    void Count(string player, string? pool, bool won)
    {
        var key = (player, pool);
        records[key] = records.GetValueOrDefault(key).Add(won);
    }

    public WinLoss Record(string player, string? pool) => records.GetValueOrDefault((player, pool));

    public double? Latest(string player, string? pool, bool family)
    {
        var index = pool == null || family ? familyPointsByPlayer : versionPointsByPlayer;
        var points = index.GetValueOrDefault(player);
        if (points == null)
            return null;
        if (pool != null)
            return points.LastOrDefault(point => point.Pool == pool)?.After;
        // An all-maps figure is meaningful only when this player has rated games in one family.
        return points.All(point => point.Pool == points[0].Pool) ? points[^1].After : null;
    }

    static List<LocalRatingPoint> RateGame(
        Dictionary<(string Pool, string Player), double> ratings,
        string pool,
        ResolvedMatch game,
        (MatchPlayer Player, string? Result)[][] teams
    )
    {
        double Rating(MatchPlayer player) => ratings.GetValueOrDefault((pool, MatchLedger.Key(player.BattleTag)), 1500);
        double firstMean = teams[0].Average(p => Rating(p.Player)),
            secondMean = teams[1].Average(p => Rating(p.Player));
        double firstExpected = 1 / (1 + Math.Pow(10, (secondMean - firstMean) / 400));
        List<LocalRatingPoint> changes = [];
        for (int side = 0; side < teams.Length; side++)
        {
            double expected = side == 0 ? firstExpected : 1 - firstExpected;
            double weight = 2.0 * teams[1 - side].Length / game.Match.Players.Count;
            foreach (var (player, result) in teams[side])
            {
                if (result is not (PlayerMatchResult.Win or PlayerMatchResult.Loss))
                    continue;
                // A leaver's personal loss counts even when their team wins.
                double before = Rating(player);
                double after = before + 32 * ((result == PlayerMatchResult.Win ? 1 : 0) - expected) * weight;
                changes.Add(new(game.Match.Id, player.BattleTag, pool, game.Match.SavedUtc, before, after, result));
            }
        }
        // Both sides use the ratings from the start of the game.
        foreach (var point in changes)
            ratings[(pool, MatchLedger.Key(point.BattleTag))] = point.After;
        return changes;
    }
}
