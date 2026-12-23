internal static class MapHistoryFilter
{
    public static bool Matches(MapRow row, string query)
    {
        query = query.Trim();
        return query.Length == 0
            || row.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Status.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Observation.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.DetailsHash.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
