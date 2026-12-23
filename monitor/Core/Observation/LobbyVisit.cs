using System.Text.Json.Serialization;

namespace LobbyWatch;

public sealed record ObservedListing(string Connection, int Id, long Generation, Wc3.SimpleApi.ListingActivity Activity)
{
    public static ObservedListing From(Wc3.SimpleApi.GameListing row, ObservedListing? prior = null) =>
        new(
            row.ConnectionId,
            row.Id,
            row.Generation,
            prior != null && prior.Matches(row) ? row.Activity.Merge(prior.Activity) : row.Activity
        );

    public bool Matches(Wc3.SimpleApi.GameListing row) =>
        Connection == row.ConnectionId && Id == row.Id && Generation == row.Generation;
}

/// <summary>Stage values written to lobby history. Older or unrecognized values remain readable.</summary>
public static class LobbyVisitStage
{
    public const string Selected = "Selected";
    public const string Joined = "Joined";
    public const string Played = "Played";
}

/// <summary>The visit's own labels before a replay supplied missing display fields.</summary>
public sealed record VisitMapLabels(string LobbyName, string Host, string MapName, string MapFile);

public sealed record VisitRecovery(
    int Pid,
    long ProcessStartedTicks,
    string Roster,
    string RecordingKey,
    string RecordingSha1,
    string ActiveSessionId
)
{
    public DateTimeOffset? SessionStartedUtc { get; init; }
    public DateTimeOffset? LastSeenInLobbyUtc { get; init; }
    public string SelfTag { get; init; } = "";
    public bool MissedStart { get; init; }

    internal static string RosterKey(IReadOnlyList<Wc3.SimpleApi.LobbyPlayer> players)
    {
        var members = players.Where(p => !p.IsObserver).ToArray();
        if (members.Length < 2 || members.Any(p => p.Identity == null))
            return "";
        string text = string.Join(
            '\n',
            members.Select(p => $"{p.Team}/{p.Identity!.Key}").Order(StringComparer.Ordinal)
        );
        return Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))
        );
    }
}

public sealed record LobbyVisit(
    string Id,
    string LobbyName,
    string Host,
    string MapName,
    string MapFile,
    string Sha1,
    string Stage,
    DateTimeOffset SeenUtc
)
{
    public string SessionId { get; init; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservedListing? BrowserListing { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VisitRecovery? Recovery { get; init; }
    public string ReplayId { get; init; } = "";

    /// <summary>Digest from the replay setup. Sha1 retains the advertisement actually observed in the lobby.</summary>
    public string ReplayMapSha1 { get; init; } = "";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ReplaySavedUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ReplayDurationMilliseconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ObservedStartUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ObservedEndUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VisitMapLabels? BeforeReplay { get; init; }

    /// <summary>The local path reported by a later setup for this stay, even if hashing never finished.</summary>
    public string GameReportedPath { get; init; } = "";

    /// <summary>The advertised hash observed while this listing was highlighted. A visit can retain that read after joining.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SelectedListingEvidence? BeforeJoin { get; init; }

    // Evidence observed during this stay. Used only when displaying the history entry.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FileFingerprint? CheckedFileInUse { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FileFingerprint? WrongFileInUse { get; init; }

    [JsonIgnore]
    public bool WasJoined => Stage is LobbyVisitStage.Joined or LobbyVisitStage.Played;

    public string Seen => SeenUtc.ToLocalTime().ToString("MMM d HH:mm");
    public string Name => LobbyName.Length > 0 ? GameText.Plain(LobbyName) : "(Lobby name unavailable)";
}
