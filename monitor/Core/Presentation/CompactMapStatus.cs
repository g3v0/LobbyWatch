using System.Globalization;

namespace LobbyWatch;

public sealed record CompactMapStatus(string Caption, string Scope, string ColorRgb)
{
    public const string SuspiciousCaption = MapFlagText.Fraudulent;
    public const string SuspiciousRgb = "#F97316";
    public const string FakeMapRgb = "#FF615E";
    public const string OlderVerified = "Older release (Verified)";
    public const string OlderAdvertised = "Older release (Advertised)";

    public static bool Unclassified(EvidencePresentation evidence) =>
        evidence.Category == MapDisplayCategory.Unknown
        && evidence.ReputationKind is null or MapReputationKind.KnownLocalFile
        && !evidence.Ambiguous;

    // Age qualifies a publisher match. A claimed version with no catalog hash
    // is more informative than the generic unknown verdict, but never grants trust.
    public static string? VersionCaption(MapFlags flags, MapDisplayCategory category, bool unclassified) =>
        (flags & MapFlagText.VersionInfo) switch
        {
            MapFlags.OlderRelease when category == MapDisplayCategory.Trusted => "Older release",
            MapFlags.OlderUnsupported or MapFlags.NewerUnconfirmed or MapFlags.AnnouncedVersion when unclassified =>
                MapFlagText.Label(flags & MapFlagText.VersionInfo),
            _ => null,
        };

    public bool Suspicious { get; init; }

    /// <summary>A classified verdict for a file that was hashed on this computer: shown at full strength. One known only by its advertised hash is drawn faded.</summary>
    public bool Strong { get; init; }

    /// <summary>The same hue, dimmer and with no grey in it, so it still reads as that colour when drawn as text on a dark tint: for a verdict that rests on an advertised hash alone.</summary>
    public static string Faded(string rgb)
    {
        if (
            rgb.Length != 7
            || rgb[0] != '#'
            || !int.TryParse(rgb.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int value)
        )
            return rgb;
        int r = value >> 16 & 255,
            g = value >> 8 & 255,
            b = value & 255,
            floor = Math.Min(r, Math.Min(g, b));
        return $"#{r - floor:X2}{g - floor:X2}{b - floor:X2}";
    }

    /// <summary>Text from the game made fit to show: no colour markup, no control or direction characters, bounded length.</summary>
    public static string SafeText(string value, int limit = 180) =>
        new(
            GameText
                .Plain(value)
                .Where(c =>
                    !char.IsControl(c)
                    && char.GetUnicodeCategory(c)
                        is not (
                            UnicodeCategory.Format
                            or UnicodeCategory.LineSeparator
                            or UnicodeCategory.ParagraphSeparator
                        )
                )
                .Take(limit)
                .ToArray()
        );

    // Presentation only. Full evidence stays in the main details/listing view.
    public static CompactMapStatus From(
        EvidencePresentation evidence,
        bool historical = false,
        MapFlags flags = MapFlags.None
    )
    {
        bool advertised = evidence.IsAdvertised;
        bool classified =
            evidence.ReputationKind
            is MapReputationKind.OfficialRelease
                or MapReputationKind.TrustedRelease
                or MapReputationKind.PersonalTrust
                or MapReputationKind.KnownCheat
                or MapReputationKind.UnofficialVariant;
        string label = evidence.VerdictLabel ?? evidence.Label;
        string caption = evidence.ReputationKind switch
        {
            MapReputationKind.FraudulentClaim => MapFlagText.Fraudulent,
            MapReputationKind.OfficialRelease => "Official release",
            MapReputationKind.UnofficialVariant => "Unofficial variant",
            MapReputationKind.TrustedRelease => "Trusted release",
            MapReputationKind.PersonalTrust => label == MapReputationLookup.HiveLabel ? label : "Personally trusted",
            MapReputationKind.KnownCheat => label,
            MapReputationKind.NoKnownSignatureMatch => ScanVerdict.NoMatchCaption,
            MapReputationKind.ReviewRequired when !evidence.UsesCustomLabel => evidence.ScanVerdict switch
            {
                ScanVerdict.ReviewMarkers or ScanVerdict.ProbablePackVariant => "Possible cheat pack",
                ScanVerdict.SlotDamageModifier => ScanVerdict.SlotDamageCaption,
                ScanVerdict.CheatLikeCommands => "Cheat-like commands",
                _ => label,
            },
            MapReputationKind.ScanIncomplete => "Scan incomplete",
            MapReputationKind.PartlyScanned => "Partly scanned",
            _ when evidence.Ambiguous => "Conflicting map identities",
            _ when advertised && evidence.AdvertisedSha1 == null => "Map hash unavailable",
            _ when evidence.Category == MapDisplayCategory.ReviewRequired => label,
            _ => evidence.UsesCustomLabel ? label : "Unknown map",
        };
        if (!advertised && evidence.Category == MapDisplayCategory.Trusted && evidence.UsesCustomLabel)
            caption = label;
        bool suspicious =
            !evidence.Ambiguous
            && evidence.Category != MapDisplayCategory.KnownCheat
            && (evidence.ReputationKind == MapReputationKind.FraudulentClaim || MapFlagText.Fraud(flags));
        if (suspicious)
            caption = SuspiciousCaption;
        else if (
            !historical
            && (!advertised || evidence.AdvertisedSha1 != null)
            && !(evidence.UsesCustomLabel && !advertised && evidence.Category == MapDisplayCategory.Trusted)
        )
            caption = VersionCaption(flags, evidence.Category, Unclassified(evidence)) ?? caption;
        string scope;
        if (historical)
        {
            caption = "Last check: " + caption;
            scope = "Last completed file check";
        }
        else if (advertised)
        {
            if (classified && !suspicious)
                caption += " (Advertised)";
            scope = "Advertised hash";
        }
        else
        {
            if (classified && !suspicious && evidence.Sha256 is { Length: 64 })
                caption += " (Verified)";
            scope = "Local file";
        }
        string renderedCaption = SafeText(caption);
        string color;
        if (suspicious)
            color = FakeMapRgb;
        else if (advertised && evidence.Category == MapDisplayCategory.Trusted)
            color = Faded(evidence.ColorRgb);
        else
            color = evidence.ColorRgb;
        return new(renderedCaption, scope, color)
        {
            Suspicious = suspicious,
            Strong = (classified || suspicious) && !advertised && !historical && evidence.Sha256 is { Length: 64 },
        };
    }
}
