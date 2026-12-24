using LobbyWatch;
using Wc3.SimpleApi;

[Flags]
internal enum HostWarning
{
    None = 0,
    Avoid = 1,
    Cheater = 2,
    Saved = 4,
}

internal readonly record struct HostSummary(HostRecord Record, bool Avoid)
{
    // History uses its original classification. Live surfaces use the overlay preferences.
    (bool Overall, bool Recent) Warnings { get; init; } = (Record.OverallMajority, Record.RecentMajority);
    bool Saved { get; init; }

    public static HostSummary ForOverlay(HostRecord record, PlayerNote? note, HostWarningSettings settings) =>
        new(record, note?.Avoid == true)
        {
            Warnings = settings.Evaluate(record),
            Saved = note?.PersonalRating != null || !string.IsNullOrWhiteSpace(note?.Note),
        };

    public HostWarning Warning =>
        (Warnings.Overall || Warnings.Recent ? HostWarning.Cheater : HostWarning.None)
        | (
            Avoid ? HostWarning.Avoid
            : Saved ? HostWarning.Saved
            : HostWarning.None
        );
    public string Counts =>
        $"{Record.Legit} legit · {Record.Fake} fake"
        + (Record.Uncredited > 0 ? $" · {Record.Uncredited} legit excluded from sessions" : "")
        + (
            Record.Sessions > 0 && Record.Total > Record.Sessions
                ? $" · {Record.FakeSessions} of {Record.Sessions} sessions with fakes"
                : ""
        )
        + (
            Record.Sessions >= HostRecord.RecentWindow
                ? $" · {Record.RecentFake} fake in the last {HostRecord.RecentWindow} sessions"
                : ""
        );
    public string Reason =>
        Warnings switch
        {
            (true, true) when Record.Sessions > HostRecord.RecentWindow =>
                $"Fake listings in {Record.FakeSessions} of {Record.Sessions} sessions, including {Record.RecentFake} of the last {HostRecord.RecentWindow}",
            (true, _) => $"Fake listings in {Record.FakeSessions} of {Record.Sessions} sessions",
            (false, true) => $"Fake listings in {Record.RecentFake} of the last {HostRecord.RecentWindow} sessions",
            _ => "",
        };
    public string Detail =>
        string.Join(
            "\r\n",
            new[]
            {
                Avoid ? "On your Avoid list"
                : Saved ? "You saved a note or rating for this host"
                : "",
                Reason,
                Record.Total > 0 ? "Hosted maps: " + Counts : "",
            }.Where(s => s.Length != 0)
        );
}

internal sealed record ListingDisplayKey(string ConnectionId, int Id, long Generation);

internal sealed record ListingDisplayRow(
    ListingDisplayKey Key,
    string Lobby,
    string Map,
    string Host,
    string Players,
    string Association,
    string Sha1
)
{
    public string Known { get; init; } = "";
    public int? Ping { get; init; }
    public string Verdict { get; init; } = "";
    public HostSummary Hosting { get; init; }
    public bool Suspicious { get; init; }
    public int Id => Key.Id;

    public static ListingDisplayKey KeyFor(GameListing listing) =>
        new(listing.ConnectionId, listing.Id, listing.Generation);

    internal static string ActivityText(ListingActivity activity)
    {
        int seconds = activity.ObservedSeconds;
        string duration =
            seconds == 0 ? "<1s observed"
            : seconds < 60 ? $"{seconds}s observed"
            : $"{seconds / 60}m {seconds % 60:00}s observed";
        string attendance = activity.PeakPlayers switch
        {
            0 => "Player count unknown",
            1 => "Only host seen",
            _ => $"Peak {activity.PeakPlayers} · Est. joins {activity.Joins}",
        };
        return $"{duration} · {attendance}";
    }

    internal static string DisplayText(string value) =>
        new(
            LobbyWatch
                .GameText.Plain(value)
                .Where(c =>
                    !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format
                )
                .ToArray()
        );

    // No local path resolution or existence check: advertisements describe maps
    // on other machines too. Unknown digests and missing local files remain rows.
    public static ListingDisplayRow? CreateIfMatches(ListingAssociation item, string filter)
    {
        var listing = item.Listing;
        if (
            !listing.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            && !listing.Host.Contains(filter, StringComparison.OrdinalIgnoreCase)
            && !listing.MapName.Contains(filter, StringComparison.OrdinalIgnoreCase)
        )
            return null;
        return new(
            KeyFor(listing),
            DisplayText(listing.Name),
            DisplayText(listing.MapName),
            DisplayText(listing.Host),
            $"{listing.Players}/{listing.Slots}",
            item.NativeBindingVerified
                ? "ID verified"
                : item.Status switch
                {
                    AssociationStatus.Candidate => "Unconfirmed",
                    AssociationStatus.Ambiguous => "Conflicting hashes",
                    AssociationStatus.Stale => "Expired",
                    _ => "Unavailable",
                },
            item.Sha1 ?? ""
        )
        {
            Ping = listing.Ping,
        };
    }
}
