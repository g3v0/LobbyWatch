namespace LobbyWatch.Replays;

public sealed record StoredPlayerRating(string BattleTag, int PlayerId, int Elo, int GamesPlayed);

public sealed record ImportedRatingReplay(
    string ReplaySha256,
    string Provider,
    string MapFamily,
    string MapVersion,
    string MapSha256,
    string Schema,
    string Mode,
    string Season,
    string Provenance,
    DateTimeOffset ReplaySavedUtc,
    DateTimeOffset ImportedUtc,
    IReadOnlyList<StoredPlayerRating> Players,
    IReadOnlyList<RatingImportIssue> Issues
);

/// <summary>Explicit file import only. No watchers, game access, downloads or sockets.</summary>
public sealed class ReplayRatingImporter
{
    readonly IReadOnlyList<IReplayRatingAdapter> adapters;

    public ReplayRatingImporter()
        : this([new LegionTdReplayRatingAdapter()]) { }

    public ReplayRatingImporter(IReadOnlyList<IReplayRatingAdapter> adapters)
    {
        this.adapters = adapters;
    }

    public ImportedRatingReplay Prepare(string path, CancellationToken token = default)
    {
        if (!ReplayInspector.IsSavedReplayName(path))
            throw new InvalidDataException("Choose a saved, completed .w3g replay, not TempReplay.");
        var replay = ReplayInspector.Read(path, out var savedUtc, token);
        return Prepare(replay, savedUtc, token);
    }

    public ImportedRatingReplay Prepare(
        ReplayInspection replay,
        DateTimeOffset savedUtc,
        CancellationToken token = default
    )
    {
        token.ThrowIfCancellationRequested();
        if (replay.Players.Select(p => p.PlayerId).Distinct().Count() != replay.Players.Count)
            throw new InvalidDataException("Duplicate replay player IDs.");
        var identities = replay.Players.ToDictionary(p => p.PlayerId, p => p.Identity);
        var context = new RatingReplayContext(replay, null, identities, savedUtc);
        var results = adapters.Select(a => a.Read(context)).ToArray();
        var accepted = results.Where(r => r.Observations.Count > 0).ToArray();
        if (accepted.Length > 1)
            throw new InvalidDataException("Multiple rating adapters matched this replay.");
        if (accepted.Length == 0)
        {
            var details = results.Select(r =>
                r.Detail
                + (
                    r.Issues.Count == 0
                        ? ""
                        : Environment.NewLine
                            + string.Join(Environment.NewLine, r.Issues.Select(i => i.BattleTag + ": " + i.Reason))
                )
            );
            throw new InvalidDataException(string.Join(Environment.NewLine, details.Distinct()));
        }
        var result = accepted[0];
        var first = result.Observations[0];
        if (
            result.Observations.Any(r =>
                r.Provider != first.Provider
                || r.MapSha256 != first.MapSha256
                || r.MapVersion != first.MapVersion
                || r.Schema != first.Schema
                || r.Mode != first.Mode
                || r.Season != first.Season
                || r.ReplaySha256 != replay.Sha256
                || r.Provenance != first.Provenance
                || r.Value < 0
                || r.Value > int.MaxValue
                || decimal.Truncate(r.Value) != r.Value
            )
        )
            throw new InvalidDataException("Inconsistent rating adapter output.");
        token.ThrowIfCancellationRequested();
        return new(
            replay.Sha256,
            first.Provider,
            first.MapFamily,
            first.MapVersion,
            first.MapSha256,
            first.Schema,
            first.Mode,
            first.Season,
            first.Provenance,
            savedUtc,
            DateTimeOffset.UtcNow,
            Array.AsReadOnly(
                result
                    .Observations.Select(r => new StoredPlayerRating(
                        r.Player.Display,
                        r.ReplayPlayerId,
                        (int)r.Value,
                        r.GamesPlayed
                    ))
                    .ToArray()
            ),
            Array.AsReadOnly(result.Issues.ToArray())
        );
    }
}
