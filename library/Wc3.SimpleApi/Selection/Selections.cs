namespace Wc3.SimpleApi;

public sealed record SelectionObservation(
    int ListingId,
    string Name,
    string MapFile,
    string Host,
    DateTimeOffset ObservedUtc
);

public sealed record SelectedLocalMap(string Folder, string FileName, int Index, int Listed);

public sealed record SelectionReadRequest(bool IsBrowsing, IReadOnlyList<GameListing> Listings)
{
    public bool CreateGame { get; init; }
    public bool ReadViewport { get; init; }
    public bool ReadHostField { get; init; }
    public bool JoinedRoom { get; init; }
}

public sealed record SelectionReadResult(SelectionObservation? Observation, string Detail)
{
    public SelectedLocalMap? LocalMap { get; init; }
    public LobbyViewport? Viewport { get; init; }

    /// <summary>The requested list component was absent on both walks of the menu.</summary>
    public bool ListScreenMissing { get; init; }

    public RoomViewport? Room { get; init; }
}

public sealed record RoomPlayerField(
    int Slot,
    string Name,
    System.Drawing.RectangleF NameField,
    float TextRight,
    float RowLeft,
    float GutterLeft = 0
);

public sealed record RoomViewport(
    System.Drawing.SizeF Size,
    string LobbyName,
    System.Drawing.RectangleF HeaderSpace,
    IReadOnlyList<RoomPlayerField> Players
)
{
    public System.Drawing.RectangleF BesideGameName { get; init; }
    public System.Drawing.RectangleF PlayerBounds { get; init; }
    public float ScrollY { get; init; }
}

public sealed record LobbyViewportRow(
    int Id,
    string? Name,
    string? MapName,
    float NameLeft,
    float PingRight,
    float CenterY
)
{
    public SelectedLocalMap? LocalFile { get; init; }
    public float IconSpace { get; init; }
}

public sealed record LobbyHostField(
    SelectionObservation Selection,
    System.Drawing.RectangleF Value,
    System.Drawing.RectangleF Options
);

public sealed record LobbyViewport(
    float Width,
    float Height,
    float RowHeight,
    int SelectedId,
    IReadOnlyList<LobbyViewportRow> Rows
)
{
    public bool CreateGame { get; init; }
    public LobbyHostField? HostField { get; init; }
    public int RecycledRows { get; init; }
    public bool ScrollAdjusted { get; init; }
}

/// <summary>Serial, cancellable, read-only selection source. No handles survive Read.</summary>
public interface ISelectedListingReader : IDisposable
{
    long BytesRead { get; }
    long AttemptedBytes { get; }
    SelectionReadResult Read(SelectionReadRequest request, CancellationToken token);
}

/// <summary>A selection bound to a specific socket connection and listing lifetime.</summary>
public sealed record SelectedListing(GameListing Listing, DateTimeOffset ObservedUtc);

public static class SelectionBinding
{
    public static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(2);

    public static bool Fresh(GameListing row, DateTimeOffset now) =>
        row.LastSeenUtc <= now
        && now - row.LastSeenUtc <= TimeSpan.FromSeconds(30)
        && row.ConnectionId.Length > 0
        && row.Generation > 0;

    static bool Same(GameListing a, GameListing b) =>
        a.Id == b.Id
        && a.ConnectionId == b.ConnectionId
        && a.Generation == b.Generation
        && a.Name == b.Name
        && a.Host == b.Host
        && PathKey(a.MapFile) == PathKey(b.MapFile);

    static string PathKey(string path) => path.Replace('\\', '/').ToUpperInvariant();

    public static SelectedListing? Bind(
        SelectionObservation? observation,
        IReadOnlyList<GameListing> before,
        IReadOnlyList<GameListing> after,
        DateTimeOffset now
    )
    {
        if (observation is not { } o || o.ListingId < 0 || o.ObservedUtc > now || now - o.ObservedUtc > MaximumAge)
            return null;
        var a = before.Where(r => r.Id == o.ListingId).ToArray();
        var b = after.Where(r => r.Id == o.ListingId).ToArray();
        if (
            a.Length != 1
            || b.Length != 1
            || !Fresh(a[0], now)
            || !Fresh(b[0], now)
            || !Same(a[0], b[0])
            || b[0].Name != o.Name
            || b[0].Host != o.Host
            || PathKey(b[0].MapFile) != PathKey(o.MapFile)
        )
            return null;
        return new(b[0], o.ObservedUtc);
    }

    public static SelectedListing? Current(
        SelectedListing? selection,
        IReadOnlyList<GameListing> rows,
        DateTimeOffset now
    )
    {
        if (selection is not { } s || s.ObservedUtc > now || now - s.ObservedUtc > MaximumAge)
            return null;
        var matches = rows.Where(r => r.Id == s.Listing.Id).ToArray();
        return matches.Length == 1 && Fresh(matches[0], now) && Same(s.Listing, matches[0])
            ? s with
            {
                Listing = matches[0],
            }
            : null;
    }

    public static ListingAssociation? Advertisement(
        SelectedListing? selection,
        IEnumerable<ListingAssociation> associations,
        DateTimeOffset now
    )
    {
        if (selection is null || now - selection.ObservedUtc > MaximumAge || selection.ObservedUtc > now)
            return null;
        var rows = associations
            .Where(a => Same(selection.Listing, a.Listing) && a.HasFreshNativeBinding(now))
            .ToArray();
        return rows.Length == 1 ? rows[0] : null;
    }
}
