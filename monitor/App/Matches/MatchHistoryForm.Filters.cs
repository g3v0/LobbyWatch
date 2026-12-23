using LobbyWatch;

internal sealed partial class MatchHistoryForm
{
    sealed record GamesFilter(string Caption, Func<MapStanding, bool> Includes)
    {
        public static readonly GamesFilter Normal = new("Hide cheat-map games", standing =>
            standing != MapStanding.Cheat
        );
        public static readonly GamesFilter All = new("All games", _ => true);

        public override string ToString() => Caption;
    }

    sealed record MapChoice(string? Pool, bool AcrossVersions = false)
    {
        public static readonly MapChoice All = new(null, false);

        public override string ToString()
        {
            const string allMaps = "All maps",
                allVersions = " · all versions";
            if (Pool == null)
                return allMaps;
            string name = GameText.Plain(Pool);
            if (AcrossVersions)
                return name + allVersions;
            return name == allMaps || name.EndsWith(allVersions, StringComparison.Ordinal) ? "Map: " + name : name;
        }
    }

    MapChoice RefreshMapChoices(MatchLedger snapshot)
    {
        var selected = pool.ChosenItem as MapChoice;
        if (pool.DroppedDown)
            return selected ?? MapChoice.All;

        var choices = new[] { MapChoice.All }
            .Concat(snapshot.Families.Select(family => new MapChoice(family, AcrossVersions: true)))
            .Concat(
                snapshot.Matches.Select(m => m.Match.Pool).Distinct().Order().Select(version => new MapChoice(version))
            )
            .ToArray();
        if (!pool.Items.Cast<MapChoice>().SequenceEqual(choices))
        {
            pool.Items.Clear();
            pool.Items.AddRange(choices);
        }
        if (pool.ChosenIndex < 0)
        {
            if (
                selected == null
                && store.ObservedGames.Count == 0
                && snapshot.Matches.LastOrDefault() is { Match: var latest }
            )
                selected = snapshot.Families.Contains(latest.Family) ? new(latest.Family, true) : new(latest.Pool);
            pool.SelectedItem = selected != null && choices.Contains(selected) ? selected : MapChoice.All;
        }
        return pool.ChosenItem as MapChoice ?? MapChoice.All;
    }
}
