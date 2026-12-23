using LobbyWatch;
using Wc3.SimpleApi;

internal sealed record SelectedLobbyDisplay(
    string Title,
    string Body,
    string Activity,
    string Color,
    bool Current,
    string Details = ""
)
{
    public string MapName { get; init; } = "";
    public string HostName { get; init; } = "";
    public HostSummary Hosting { get; init; }
    public string SavedAs { get; init; } = "";

    // Snapshot of the local file on the card, used only to show its evidence.
    public string LocalPath { get; init; } = "";
    public string LocalSha256 { get; init; } = "";
    public bool Historical { get; init; }
    public bool FileChecksPaused { get; init; }
    public bool MatchFinished { get; init; }
    public bool CreateGameFile { get; init; }
    public bool Browsing { get; init; }

    /// <summary>Identity warnings. A file mismatch replaces the displayed verdict; <see cref="Activity"/> describes the check in progress.</summary>
    public MapFlags Flags { get; init; }

    // Keep the underlying verdict for evidence. A mismatched file gets the only headline.
    internal bool WrongFile => Flags.HasFlag(MapFlags.NotTheAdvertisedFile);
    internal MapFlags SeparateFlags => Flags & ~MapFlagText.VersionInfo;
    internal string VisibleVerdict => WrongFile ? "" : Body;
    internal string WarningText =>
        WrongFile
            ? MapFlagText.Headline(MapFlags.NotTheAdvertisedFile)
            : MapFlagText.Label(MapFlagText.Primary(SeparateFlags));
    public bool Suspicious => Category != MapDisplayCategory.KnownCheat && MapFlagText.Fraud(Flags);
    public bool Unclassified { get; init; }
    public bool CustomTrustedLabel { get; init; }

    /// <summary>A classified verdict for a file hashed on this computer; shown at full strength. Faded when only the advertised hash is known.</summary>
    public bool Strong { get; init; }

    public static string Context(string map, string host) =>
        string.Join(
            " · ",
            new[]
            {
                CompactMapStatus.SafeText(map),
                host.Length > 0 ? "Host " + CompactMapStatus.SafeText(host) : "",
            }.Where(s => s.Length > 0)
        );

    public MapDisplayCategory Category { get; init; } = MapDisplayCategory.Unknown;
    public MapReputationKind? ReputationKind { get; init; }

    internal SelectedLobbyDisplay WithPlainText()
    {
        static string Name(string value) => CompactMapStatus.SafeText(value, int.MaxValue);
        return this with
        {
            Title = Name(Title.Length > 0 ? Title : MapName),
            MapName = Name(MapName),
            HostName = Name(HostName),
            SavedAs = Name(SavedAs),
            Details = GameText.Plain(Details),
        };
    }

    internal SelectedLobbyDisplay WithIdentityWarnings(MapFlags flags)
    {
        var result = this with { Flags = flags };
        if (result.Suspicious)
            return result with
            {
                Body = CompactMapStatus.SuspiciousCaption,
                Color = CompactMapStatus.FakeMapRgb,
                Category = MapDisplayCategory.ReviewRequired,
                ReputationKind = MapReputationKind.FraudulentClaim,
            };
        // Highlighted listings acquire their identity after the initial hash lookup.
        if (
            Current
            && Browsing
            && !CreateGameFile
            && !Historical
            && !CustomTrustedLabel
            && CompactMapStatus.VersionCaption(flags, Category, Unclassified) is { } version
        )
            return result with
            {
                Body =
                    Category == MapDisplayCategory.Trusted
                        ? Strong
                            ? CompactMapStatus.OlderVerified
                            : CompactMapStatus.OlderAdvertised
                        : version,
            };
        return result;
    }

    public (string Title, string Text) Notification()
    {
        static string Fact(string label, string raw) =>
            raw.Length == 0 ? "" : label + " " + CompactMapStatus.SafeText(raw);
        var warning = MapFlagText.Headline(MapFlagText.Primary(SeparateFlags));
        string verdict = CompactMapStatus.SafeText(Body);
        return (
            CompactMapStatus.SafeText(Title.Length > 0 ? Title : MapName),
            string.Join(
                "\n",
                new[]
                {
                    verdict,
                    warning,
                    CompactMapStatus.SafeText(Activity),
                    Fact("Map", MapName),
                    Fact("Host", HostName),
                    Fact("Saved as", SavedAs),
                }.Where(line => line.Length > 0)
            )
        );
    }

    public static SelectedLobbyDisplay Create(
        SelectedListing? selected,
        ListingAssociation? advertisement,
        Func<string, AdvertisedMapReputation> lookup,
        PresentationSettings settings,
        string detail,
        DateTimeOffset now,
        bool refreshing = false,
        AdvertisedVerdicts? verdicts = null
    )
    {
        if (selected == null || SelectionBinding.Current(selected, [selected.Listing], now) == null)
            return new("Custom Games", "Select a lobby", "", settings.Unknown.ColorRgb, false, detail);
        var bound = SelectionBinding.Advertisement(selected, advertisement == null ? [] : [advertisement], now);
        AdvertisedMapReputation? known = null;
        if (bound?.Sha1 is { } hash)
        {
            try
            {
                var result = lookup(hash);
                if (result.Sha1.Equals(hash, StringComparison.OrdinalIgnoreCase))
                    known = result;
            }
            catch (IOException) { }
            catch (InvalidOperationException) { }
        }
        var presentation = verdicts?.Get(known, settings) ?? PresentationPolicy.ForAdvertised(known, settings);
        var compact = CompactMapStatus.From(presentation);
        string cue = "";
        if (refreshing)
            cue = "Refreshing";
        else if (bound == null)
            cue = "Waiting for hash";
        else if (known is { Held: null })
            cue = "Not on this PC yet";
        // Every name and hash says whose it is. What is on this computer and what
        // the publisher lists follow from MapIdentityReport, where the window adds them.
        string details =
            $"Listing {selected.Listing.Id}\nAdvertised by the host\n  File name: {CompactMapStatus.SafeText(MapFileNames.Leaf(selected.Listing.MapFile))}\n"
            + (
                bound == null
                    ? "  SHA-1: not available\nAdvertised hash unavailable"
                    : "  SHA-1: " + bound.Sha1 + "\n" + presentation.EvidenceLabel + "\n" + presentation.EvidenceDetail
            );
        string caption = compact.Caption;
        string map = selected.Listing.MapName;
        if (known?.Matches.Count == 1)
        {
            var names = known
                .Matches[0]
                .CatalogEntries.Where(e => !string.IsNullOrWhiteSpace(e.Name))
                .Select(e => e.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToArray();
            if (names.Length == 1)
                map = names[0];
        }
        return new(
            CompactMapStatus.SafeText(selected.Listing.Name.Length > 0 ? selected.Listing.Name : map, int.MaxValue),
            caption,
            cue,
            compact.ColorRgb,
            true,
            details
        )
        {
            Category = presentation.Category,
            ReputationKind = presentation.ReputationKind,
            Unclassified = presentation.AdvertisedSha1 != null && CompactMapStatus.Unclassified(presentation),
            CustomTrustedLabel =
                presentation.Category == MapDisplayCategory.Trusted
                && presentation.UsesCustomLabel
                && !presentation.IsAdvertised,
            Strong = compact.Strong,
            Browsing = true,
            MapName = CompactMapStatus.SafeText(map, int.MaxValue),
            HostName = CompactMapStatus.SafeText(selected.Listing.Host, int.MaxValue),
        };
    }
}

// UI-only continuity: never feeds retained values back into verification,
// notifications or the observer. Timestamps and listing lifetimes stay intact.
internal sealed class ListingProofForDisplay(TimeSpan? refreshGrace = null)
{
    ListingAssociation? last;
    DateTimeOffset? missingSince;
    public ListingAssociation? Current => last;

    public void Clear()
    {
        last = null;
        missingSince = null;
    }

    public ListingAssociation? Update(GameListing row, ListingAssociation? observation, DateTimeOffset now)
    {
        if (observation != null && SelectionBinding.Advertisement(new(row, now), [observation], now) != null)
        {
            last = observation;
            missingSince = null;
        }
        else if (
            last is { } previous
            && observation?.Status is (null or AssociationStatus.Missing or AssociationStatus.Stale)
            && Matches(previous, row, now)
        )
        {
            // A row can outlast a five-second native retry. Never renew the
            // proof's timestamp. The selected card has a shorter grace period.
            if (refreshGrace is { } grace)
            {
                missingSince ??= now;
                if (now < missingSince || now - missingSince > grace)
                    Clear();
            }
        }
        else
            Clear();
        return last;
    }

    internal static bool Matches(ListingAssociation previous, GameListing row, DateTimeOffset now) =>
        previous.HasFreshNativeBinding(now) && SelectionBinding.Fresh(row, now) && SameIdentity(previous.Listing, row);

    internal static bool SameIdentity(GameListing previous, GameListing row) =>
        ListingDisplayRow.KeyFor(previous) == ListingDisplayRow.KeyFor(row)
        && previous.Name == row.Name
        && previous.MapName == row.MapName
        && previous.MapFile == row.MapFile
        && previous.Host == row.Host;
}

internal sealed class SelectedLobbyPresenter
{
    readonly ListingProofForDisplay proof = new(TimeSpan.FromSeconds(2));
    public ListingAssociation? DisplayedAdvertisement => proof.Current;

    public void Clear() => proof.Clear();

    public SelectedLobbyDisplay Update(
        MenuSelectionView view,
        Func<string, AdvertisedMapReputation> lookup,
        PresentationSettings settings,
        DateTimeOffset now,
        AdvertisedVerdicts? verdicts = null
    )
    {
        var selected = view.Selection;
        if (
            selected == null
            || SelectionBinding.Current(selected, [selected.Listing], now) == null
            || !view.HashReadingEnabled
        )
        {
            Clear();
            var empty = SelectedLobbyDisplay.Create(selected, null, lookup, settings, view.Detail, now);
            return !view.HashReadingEnabled && empty.Current ? empty with { Activity = "Hash lookup off" } : empty;
        }
        var association = view.Association;
        if (association != null && SelectionBinding.Current(selected, [association.Listing], now) == null)
        {
            Clear();
            return SelectedLobbyDisplay.Create(selected, null, lookup, settings, view.Detail, now);
        }
        var fresh = proof.Update(selected.Listing, association, now);
        bool refreshing = fresh != null && !ReferenceEquals(fresh, association);
        var result = SelectedLobbyDisplay.Create(
            selected,
            fresh,
            lookup,
            settings,
            view.Detail,
            now,
            refreshing,
            verdicts
        );
        return association?.Status == AssociationStatus.Ambiguous
            ? result with
            {
                Body = "Conflicting map identities",
                Color = settings.ReviewRequired.ColorRgb,
                Activity = "",
                Category = MapDisplayCategory.ReviewRequired,
                Unclassified = false,
            }
            : result;
    }
}
