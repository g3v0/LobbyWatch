using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LobbyWatch;

[JsonConverter(typeof(JsonStringEnumConverter<MapDisplayCategory>))]
public enum MapDisplayCategory
{
    KnownCheat,
    ReviewRequired,
    Trusted,
    Unknown,
}

[JsonConverter(typeof(JsonStringEnumConverter<DisplayCorner>))]
public enum DisplayCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

public sealed class ObservationSettings
{
    public const int MinListIconPollMilliseconds = 60;
    public const int MaxListIconPollMilliseconds = 300;
    public const int DefaultListIconPollMilliseconds = 120;
    public const int MinListingHashPollMilliseconds = 125;
    public const int MaxListingHashPollMilliseconds = 1000;
    public const int DefaultListingHashPollMilliseconds = 250;
    public const int MinPollMilliseconds = 250;
    public const int MaxHighlightPollMilliseconds = 1500;
    public const int MaxScoreboardPollMilliseconds = 5000;
    public const int DefaultHighlightPollMilliseconds = 500;
    public const int DefaultScoreboardPollMilliseconds = 2000;

    [JsonConverter(typeof(ObservationMenuTransportConverter))]
    public MenuTransportKind MenuTransport { get; set; } = MenuTransportKind.DirectSocket;

    // Permission for the listing view to enable reads, not always-on collection.
    public bool ListingIdentityEnabled { get; set; } = true;
    public bool FollowHighlightedLobby { get; set; } = true;
    public int ListIconPollMilliseconds { get; set; } = DefaultListIconPollMilliseconds;
    public int ListingHashPollMilliseconds { get; set; } = DefaultListingHashPollMilliseconds;
    public int HighlightPollMilliseconds { get; set; } = DefaultHighlightPollMilliseconds;
    public int ScoreboardPollMilliseconds { get; set; } = DefaultScoreboardPollMilliseconds;
    public bool OpenMapDetectionEnabled { get; set; } = true;
    public bool RequireMenuConfirmation { get; set; }

    public ObservationSettings Normalize()
    {
        if (!Enum.IsDefined(MenuTransport))
            MenuTransport = MenuTransportKind.Disabled;
        ListIconPollMilliseconds = Math.Clamp(
            ListIconPollMilliseconds,
            MinListIconPollMilliseconds,
            MaxListIconPollMilliseconds
        );
        ListingHashPollMilliseconds = Math.Clamp(
            ListingHashPollMilliseconds,
            MinListingHashPollMilliseconds,
            MaxListingHashPollMilliseconds
        );
        HighlightPollMilliseconds = Math.Clamp(
            HighlightPollMilliseconds,
            MinPollMilliseconds,
            MaxHighlightPollMilliseconds
        );
        ScoreboardPollMilliseconds = Math.Clamp(
            ScoreboardPollMilliseconds,
            MinPollMilliseconds,
            MaxScoreboardPollMilliseconds
        );
        return this;
    }

    public ObservationSettings DeepClone() =>
        new()
        {
            MenuTransport = MenuTransport,
            ListingIdentityEnabled = ListingIdentityEnabled,
            FollowHighlightedLobby = FollowHighlightedLobby,
            ListIconPollMilliseconds = ListIconPollMilliseconds,
            ListingHashPollMilliseconds = ListingHashPollMilliseconds,
            HighlightPollMilliseconds = HighlightPollMilliseconds,
            ScoreboardPollMilliseconds = ScoreboardPollMilliseconds,
            OpenMapDetectionEnabled = OpenMapDetectionEnabled,
            RequireMenuConfirmation = RequireMenuConfirmation,
        };
}

// Keep invalid configuration from throwing before Normalize and causing a
// caller's generic settings recovery to enable the default memory reader.
public sealed class ObservationMenuTransportConverter : JsonConverter<MenuTransportKind>
{
    public override MenuTransportKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString()?.Trim();
            if (string.Equals(text, "PacketCapture", StringComparison.OrdinalIgnoreCase))
                return MenuTransportKind.DirectSocket;
            if (Enum.TryParse<MenuTransportKind>(text, true, out var value))
                return FromNumber((int)value);
        }
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
            return FromNumber(number);
        reader.Skip();
        return MenuTransportKind.Disabled;
    }

    // Existing settings could also store the old transport as its enum number.
    static MenuTransportKind FromNumber(int number) =>
        number switch
        {
            (int)MenuTransportKind.DirectSocket or 1 => MenuTransportKind.DirectSocket,
            _ => MenuTransportKind.Disabled,
        };

    public override void Write(Utf8JsonWriter writer, MenuTransportKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Enum.IsDefined(value) ? value.ToString() : nameof(MenuTransportKind.Disabled));
}

public sealed class CategoryPresentationSettings
{
    public string Label { get; set; } = "Unknown / unverified";
    public string ColorRgb { get; set; } = "#5D6675";
    public bool TrayEnabled { get; set; } = true;
    public bool SoundEnabled { get; set; }

    public static CategoryPresentationSettings Default(MapDisplayCategory category) =>
        category switch
        {
            MapDisplayCategory.KnownCheat => new() { Label = "Known cheat", ColorRgb = "#C62828" },
            MapDisplayCategory.ReviewRequired => new() { Label = "Review required", ColorRgb = "#A86600" },
            MapDisplayCategory.Trusted => new()
            {
                Label = "Trusted source",
                ColorRgb = "#237A48",
                TrayEnabled = false,
            },
            _ => new(),
        };

    public CategoryPresentationSettings Normalize(MapDisplayCategory category)
    {
        var fallback = Default(category);
        string suppliedLabel = Label ?? "";
        // Validate the original text: Trim would otherwise erase leading or
        // trailing controls and incorrectly turn an invalid label into one we accept.
        bool unsafeLabel = suppliedLabel.Any(c =>
            char.IsControl(c)
            || char.GetUnicodeCategory(c)
                is UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator
        );
        Label = suppliedLabel.Trim();
        if (unsafeLabel || Label.Length is < 1 or > 48)
            Label = fallback.Label;
        ColorRgb = ColorRgb?.Trim() ?? "";
        if (ColorRgb.Length != 7 || ColorRgb[0] != '#' || !ColorRgb.AsSpan(1).ToArray().All(char.IsAsciiHexDigit))
            ColorRgb = fallback.ColorRgb;
        ColorRgb = ColorRgb.ToUpperInvariant();
        return this;
    }

    public CategoryPresentationSettings DeepClone() =>
        new()
        {
            Label = Label,
            ColorRgb = ColorRgb,
            TrayEnabled = TrayEnabled,
            SoundEnabled = SoundEnabled,
        };
}

[JsonConverter(typeof(JsonStringEnumConverter<BattleTagStyle>))]
public enum BattleTagStyle
{
    TagItalic,
    NameItalic,
    Plain,
}

[JsonConverter(typeof(JsonStringEnumConverter<PlayedTimeDisplay>))]
public enum PlayedTimeDisplay
{
    StartAndEnd,
    StartOnly,
    EndOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<MapArtworkMode>))]
public enum MapArtworkMode
{
    VerifiedOnly,
    Manual,
    All,
}

[JsonConverter(typeof(JsonStringEnumConverter<LobbyRowPlacement>))]
public enum LobbyRowPlacement
{
    BeforeGameName,
    AfterPing,
    Off,
}

// Display preferences only. Do not change the sessions recorded in host history.
public sealed record HostWarningSettings
{
    public const int MaxMinimumSessions = 1000;
    public bool Enabled { get; init; }
    public int MinimumSessions { get; init; } = HostRecord.MinimumSessions;
    public int OverallPercent { get; init; } = 50;
    public int RecentFake { get; init; } = HostRecord.RecentWindow / 2 + 1;

    public HostWarningSettings Normalize() =>
        this with
        {
            MinimumSessions = Math.Clamp(MinimumSessions, 1, MaxMinimumSessions),
            OverallPercent = Math.Clamp(OverallPercent, 0, 100),
            RecentFake = Math.Clamp(RecentFake, 0, HostRecord.RecentWindow),
        };

    public (bool Overall, bool Recent) Evaluate(HostRecord record) =>
        !Enabled || record.Sessions < MinimumSessions
            ? default
            : (
                record.FakeSessions * 100L > record.Sessions * (long)OverallPercent,
                RecentFake > 0 && record.Sessions >= HostRecord.RecentWindow && record.RecentFake >= RecentFake
            );
}

public sealed record MatchColumnSetting(string Key, bool Visible, int Width);

public sealed class PresentationSettings
{
    public CategoryPresentationSettings KnownCheat { get; set; } =
        CategoryPresentationSettings.Default(MapDisplayCategory.KnownCheat);
    public CategoryPresentationSettings ReviewRequired { get; set; } =
        CategoryPresentationSettings.Default(MapDisplayCategory.ReviewRequired);
    public CategoryPresentationSettings Trusted { get; set; } =
        CategoryPresentationSettings.Default(MapDisplayCategory.Trusted);
    public CategoryPresentationSettings Unknown { get; set; } =
        CategoryPresentationSettings.Default(MapDisplayCategory.Unknown);
    public MatchColumnSetting[] MatchColumns { get; set; } = [];
    public Dictionary<string, int> PlayerColumnWidths { get; set; } = [];

    /// <summary>First-pane proportions by divider name. Missing entries use the page's default.</summary>
    public Dictionary<string, double> WorkspaceSplits { get; set; } = [];
    public BattleTagStyle BattleTagStyle { get; set; } = BattleTagStyle.TagItalic;
    BadgeMode? badgeMode;
    public BadgeMode BadgeMode
    {
        get => badgeMode ?? BadgeMode.Never;
        set => badgeMode = value;
    }
    public LobbyRowPlacement LobbyRows { get; set; } = LobbyRowPlacement.BeforeGameName;
    public HostWarningSettings HostWarnings { get; set; } = new();
    public bool JoinedLobbyAnnotations { get; set; } = true;

    [JsonPropertyName("overlay_enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyOverlay
    {
        get => null;
        set
        {
            if (value.HasValue)
                badgeMode ??= value.Value ? BadgeMode.Brief : BadgeMode.Never;
        }
    }

    public bool OnlyLatestSelected { get; set; } = true;
    public bool SplitLocalMapSearch { get; set; } = true;
    public MapArtworkMode MapArtwork { get; set; } = MapArtworkMode.VerifiedOnly;
    public bool OfferMapUpdates { get; set; }
    public bool HudShortcut { get; set; } = true;
    public bool HudShowsCard { get; set; }
    public bool HudGuideDismissed { get; set; }
    public System.Drawing.Point HudOffset { get; set; }
    public bool MainAlwaysOnTop { get; set; }
    public bool ReviewAlwaysOnTop { get; set; } = true;
    public bool PostGameReview { get; set; } = true;

    /// <summary>
    /// Experimental and off by default: show the local skill estimate (a team
    /// ELO worked out from recorded results). Player tracking is for the
    /// user's own notes, flags and 1–5 ratings; none of those depend on this.
    /// </summary>
    public bool LocalSkill { get; set; }

    /// <summary>
    /// Off: a map flagged Fake map whose file is on this computer is offered for
    /// analysis and the user decides. On ("Always analyze"): it is analyzed without asking.
    /// </summary>
    public bool AutoAnalyzeSuspicious { get; set; }
    public int LobbyHistoryScope { get; set; }

    /// <summary>The share of the Map monitor's lower half given to the history list; the side panel has the rest.</summary>
    public double MonitorSplit { get; set; } = 0.6;

    /// <summary>The side panel tab last chosen on the Map monitor (0 Details, 1 Players, 2 Raw text).</summary>
    public int MonitorSideTab { get; set; }
    public bool AdvancedMode { get; set; }
    public bool CloseToTray { get; set; }
    public bool MinimizeToTray { get; set; }
    public bool ShowMapLocationCount { get; set; }
    public PlayedTimeDisplay PlayedTime { get; set; } = PlayedTimeDisplay.StartAndEnd;
    public int MonitorIndex { get; set; }
    public DisplayCorner Corner { get; set; } = DisplayCorner.TopRight;
    public double Opacity { get; set; } = 0.9;
    public int DurationSeconds { get; set; } = 8;

    public PresentationSettings Normalize()
    {
        PlayerColumnWidths = (PlayerColumnWidths ?? [])
            .Where(p => p.Key.Length is > 0 and <= 100 && p.Value is > 0 and <= 4000)
            .Take(64)
            .ToDictionary(p => p.Key, p => p.Value);
        WorkspaceSplits = (WorkspaceSplits ?? [])
            .Where(p => p.Key.Length is > 0 and <= 100 && p.Value is >= 0.1 and <= 0.9)
            .Take(32)
            .ToDictionary(p => p.Key, p => p.Value);
        MatchColumns = (MatchColumns ?? [])
            .Where(c => c != null && !string.IsNullOrEmpty(c.Key))
            .DistinctBy(c => c.Key)
            .Take(64)
            .ToArray();
        if (!Enum.IsDefined(BattleTagStyle))
            BattleTagStyle = BattleTagStyle.TagItalic;
        if (!Enum.IsDefined(LobbyRows))
            LobbyRows = LobbyRowPlacement.BeforeGameName;
        HostWarnings = HostWarnings?.Normalize() ?? new();
        if (!Enum.IsDefined(PlayedTime))
            PlayedTime = PlayedTimeDisplay.StartAndEnd;
        if (!Enum.IsDefined(MapArtwork))
            MapArtwork = MapArtworkMode.VerifiedOnly;
        if (!Enum.IsDefined(BadgeMode))
            BadgeMode = BadgeMode.Never;
        LobbyHistoryScope = Math.Clamp(LobbyHistoryScope, 0, 3);
        MonitorSplit = double.IsFinite(MonitorSplit) ? Math.Clamp(MonitorSplit, 0.3, 0.75) : 0.6;
        MonitorSideTab = Math.Clamp(MonitorSideTab, 0, 2);
        KnownCheat = (KnownCheat ?? CategoryPresentationSettings.Default(MapDisplayCategory.KnownCheat)).Normalize(
            MapDisplayCategory.KnownCheat
        );
        ReviewRequired = (
            ReviewRequired ?? CategoryPresentationSettings.Default(MapDisplayCategory.ReviewRequired)
        ).Normalize(MapDisplayCategory.ReviewRequired);
        Trusted = (Trusted ?? CategoryPresentationSettings.Default(MapDisplayCategory.Trusted)).Normalize(
            MapDisplayCategory.Trusted
        );
        Unknown = (Unknown ?? CategoryPresentationSettings.Default(MapDisplayCategory.Unknown)).Normalize(
            MapDisplayCategory.Unknown
        );
        if (MonitorIndex is < 0 or > 31)
            MonitorIndex = 0;
        if (!Enum.IsDefined(Corner))
            Corner = DisplayCorner.TopRight;
        Opacity = double.IsFinite(Opacity) ? Math.Clamp(Opacity, 0.35, 1.0) : 0.9;
        DurationSeconds = Math.Clamp(DurationSeconds, 2, 60);
        return this;
    }

    public CategoryPresentationSettings Style(MapDisplayCategory category) =>
        category switch
        {
            MapDisplayCategory.KnownCheat => KnownCheat ?? CategoryPresentationSettings.Default(category),
            MapDisplayCategory.ReviewRequired => ReviewRequired ?? CategoryPresentationSettings.Default(category),
            MapDisplayCategory.Trusted => Trusted ?? CategoryPresentationSettings.Default(category),
            _ => Unknown ?? CategoryPresentationSettings.Default(MapDisplayCategory.Unknown),
        };

    public PresentationSettings DeepClone() =>
        new()
        {
            KnownCheat = KnownCheat?.DeepClone() ?? CategoryPresentationSettings.Default(MapDisplayCategory.KnownCheat),
            ReviewRequired = ReviewRequired?.DeepClone()
                ?? CategoryPresentationSettings.Default(MapDisplayCategory.ReviewRequired),
            Trusted = Trusted?.DeepClone() ?? CategoryPresentationSettings.Default(MapDisplayCategory.Trusted),
            Unknown = Unknown?.DeepClone() ?? CategoryPresentationSettings.Default(MapDisplayCategory.Unknown),
            MatchColumns = MatchColumns?.ToArray() ?? [],
            PlayerColumnWidths = new(PlayerColumnWidths ?? []),
            WorkspaceSplits = new(WorkspaceSplits ?? []),
            BattleTagStyle = BattleTagStyle,
            BadgeMode = BadgeMode,
            LobbyRows = LobbyRows,
            HostWarnings = HostWarnings ?? new(),
            JoinedLobbyAnnotations = JoinedLobbyAnnotations,
            OnlyLatestSelected = OnlyLatestSelected,
            SplitLocalMapSearch = SplitLocalMapSearch,
            MapArtwork = MapArtwork,
            OfferMapUpdates = OfferMapUpdates,
            HudShortcut = HudShortcut,
            HudShowsCard = HudShowsCard,
            HudGuideDismissed = HudGuideDismissed,
            HudOffset = HudOffset,
            MonitorIndex = MonitorIndex,
            MainAlwaysOnTop = MainAlwaysOnTop,
            ReviewAlwaysOnTop = ReviewAlwaysOnTop,
            LobbyHistoryScope = LobbyHistoryScope,
            MonitorSplit = MonitorSplit,
            MonitorSideTab = MonitorSideTab,
            AdvancedMode = AdvancedMode,
            CloseToTray = CloseToTray,
            MinimizeToTray = MinimizeToTray,
            ShowMapLocationCount = ShowMapLocationCount,
            PlayedTime = PlayedTime,
            PostGameReview = PostGameReview,
            LocalSkill = LocalSkill,
            AutoAnalyzeSuspicious = AutoAnalyzeSuspicious,
            Corner = Corner,
            Opacity = Opacity,
            DurationSeconds = DurationSeconds,
        };
}

/// <summary>
/// Immutable presentation snapshot. Editable Label/color never replace the
/// evidence label, detail or scope. Render Scope alongside an advertised label.
/// Sha256 is populated only for the caller's explicitly verified local bytes.
/// </summary>
public sealed record EvidencePresentation(
    MapDisplayCategory Category,
    string Label,
    string ColorRgb,
    bool TrayEnabled,
    bool SoundEnabled,
    string EvidenceLabel,
    string EvidenceDetail,
    string Scope,
    string? Sha256,
    MapReputationKind? ReputationKind,
    bool IsAdvertised = false,
    string? AdvertisedSha1 = null
)
{
    public string? VerdictLabel { get; init; }
    public bool UsesCustomLabel { get; init; }
    public string? ScanVerdict { get; init; }
    public bool Ambiguous { get; init; }
}

public static class PresentationPolicy
{
    const string LocalScope = "LobbyWatch hashed this file here. A matching source or a scan can still miss a cheat.";
    const string UnknownScope = "LobbyWatch has not verified the local file.";
    const string AdvertisedScope =
        "This lookup uses the advertised hash. It does not verify the listing or the downloaded file.";

    static bool Hash(string? value, int length) =>
        value is not null && value.Length == length && value.All(char.IsAsciiHexDigit);

    static MapDisplayCategory Category(MapReputationKind kind) =>
        kind switch
        {
            MapReputationKind.KnownCheat => MapDisplayCategory.KnownCheat,
            MapReputationKind.ReviewRequired or MapReputationKind.FraudulentClaim => MapDisplayCategory.ReviewRequired,
            MapReputationKind.TrustedRelease or MapReputationKind.PersonalTrust or MapReputationKind.OfficialRelease =>
                MapDisplayCategory.Trusted,
            _ => MapDisplayCategory.Unknown,
        };

    static string Detail(KnownMapReputation known)
    {
        string detail = known.Detail;
        if (!string.IsNullOrWhiteSpace(known.ScanVerdict))
            detail += " Scan verdict: " + known.ScanVerdict + ".";
        if (!string.IsNullOrWhiteSpace(known.ScanCoverage))
            detail += " Coverage: " + known.ScanCoverage + ".";
        if (known.ScannedUtc.HasValue)
            detail += " Scanned: " + known.ScannedUtc.Value.ToUniversalTime().ToString("O") + ".";
        if (known.OfficialSource is { } source)
            detail +=
                " Publisher evidence: "
                + source.Status
                + ". "
                + source.Detail
                + (string.IsNullOrWhiteSpace(source.Source) ? "" : " Source: " + source.Source);
        return detail;
    }

    static EvidencePresentation Build(
        MapDisplayCategory category,
        string evidenceLabel,
        string evidenceDetail,
        string scope,
        string? sha256,
        MapReputationKind? kind,
        PresentationSettings? settings,
        bool advertised = false,
        string? sha1 = null
    )
    {
        var style = (settings?.Style(category) ?? CategoryPresentationSettings.Default(category))
            .DeepClone()
            .Normalize(category);
        return new(
            category,
            advertised ? "Advertised · " + style.Label : style.Label,
            style.ColorRgb,
            style.TrayEnabled,
            style.SoundEnabled,
            evidenceLabel,
            evidenceDetail,
            scope,
            sha256,
            kind,
            advertised,
            sha1
        )
        {
            VerdictLabel = advertised ? style.Label : null,
            UsesCustomLabel = style.Label != CategoryPresentationSettings.Default(category).Label,
        };
    }

    /// <summary>The caller must clear verifiedSha256 when its local-file observation is invalidated.</summary>
    public static EvidencePresentation ForLocal(
        KnownMapReputation? known,
        string? verifiedSha256,
        PresentationSettings? settings
    )
    {
        if (!Hash(verifiedSha256, 64))
            return Build(
                MapDisplayCategory.Unknown,
                "Local file not verified",
                "No accepted local SHA-256 is available.",
                UnknownScope,
                null,
                null,
                settings
            );
        string hash = verifiedSha256!.ToLowerInvariant();
        if (known is null)
            return Build(
                MapDisplayCategory.Unknown,
                "Locally hashed · unclassified",
                "These exact bytes were hashed, but no current classification is available.",
                LocalScope,
                hash,
                null,
                settings
            );
        if (!Hash(known.Sha256, 64) || !string.Equals(known.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            return Build(
                MapDisplayCategory.Unknown,
                "Classification identity mismatch",
                "The supplied classification belongs to different bytes and was not applied.",
                LocalScope,
                hash,
                null,
                settings
            );
        return Build(Category(known.Kind), known.Label, Detail(known), LocalScope, hash, known.Kind, settings) with
        {
            ScanVerdict = known.ScanVerdict,
        };
    }

    public static EvidencePresentation ForLocal(
        KnownMapReputation? known,
        FileFingerprint? fingerprint,
        PresentationSettings? settings
    ) => ForLocal(known, fingerprint is { Identity.Length: > 0, Length: >= 0 } ? fingerprint.Sha256 : null, settings);

    public static EvidencePresentation ForClaim(
        EvidencePresentation evidence,
        OfficialNameCheck claim,
        PresentationSettings? settings
    )
    {
        if (!MapFlagText.Fraud(claim.Flag) || evidence.Category == MapDisplayCategory.KnownCheat || evidence.Ambiguous)
            return evidence;
        // Alert as urgently as a known cheat while keeping hash evidence distinct from a cheat finding.
        var alerts = settings?.Style(MapDisplayCategory.KnownCheat)
            ?? CategoryPresentationSettings.Default(MapDisplayCategory.KnownCheat);
        return evidence with
        {
            Category = MapDisplayCategory.ReviewRequired,
            ReputationKind = MapReputationKind.FraudulentClaim,
            Label = MapFlagText.Fraudulent,
            VerdictLabel = MapFlagText.Fraudulent,
            UsesCustomLabel = false,
            EvidenceLabel = MapFlagText.Fraudulent,
            EvidenceDetail = claim.Conclusion,
            ColorRgb = CompactMapStatus.FakeMapRgb,
            TrayEnabled = alerts.TrayEnabled,
            SoundEnabled = alerts.SoundEnabled,
        };
    }

    public static EvidencePresentation ForUnknown(
        string evidenceLabel,
        string detail,
        PresentationSettings? settings,
        string? verifiedSha256 = null
    ) =>
        Build(
            MapDisplayCategory.Unknown,
            evidenceLabel,
            detail,
            Hash(verifiedSha256, 64) ? LocalScope : UnknownScope,
            Hash(verifiedSha256, 64) ? verifiedSha256!.ToLowerInvariant() : null,
            null,
            settings
        );

    public static EvidencePresentation ForReview(
        string evidenceLabel,
        string detail,
        PresentationSettings? settings,
        string? verifiedSha256 = null
    ) =>
        Build(
            MapDisplayCategory.ReviewRequired,
            evidenceLabel,
            detail,
            Hash(verifiedSha256, 64) ? LocalScope : UnknownScope,
            Hash(verifiedSha256, 64) ? verifiedSha256!.ToLowerInvariant() : null,
            null,
            settings
        );

    public static EvidencePresentation ForAdvertised(
        AdvertisedMapReputation? advertised,
        PresentationSettings? settings
    )
    {
        if (advertised is null || !Hash(advertised.Sha1, 40))
            return Build(
                MapDisplayCategory.Unknown,
                "Advertised identity unavailable",
                "No valid advertised digest is available.",
                AdvertisedScope,
                null,
                null,
                settings,
                true
            );
        string sha1 = advertised.Sha1.ToLowerInvariant();
        var matches = advertised.Matches ?? Array.Empty<KnownMapReputation>();
        if (matches.Count == 0)
            return Build(
                MapDisplayCategory.Unknown,
                "No prior local identity",
                "No previously hashed local file matches this advertised digest.",
                AdvertisedScope,
                null,
                null,
                settings,
                true,
                sha1
            );
        if (matches.Any(m => m is null || !Hash(m.Sha256, 64)))
            return Build(
                MapDisplayCategory.Unknown,
                "Prior identity unavailable",
                "A prior local classification has an invalid SHA-256 identity and was not applied.",
                AdvertisedScope,
                null,
                null,
                settings,
                true,
                sha1
            );
        if (matches.Count != 1)
        {
            string detail =
                $"{matches.Count} prior local SHA-256 identities share this advertised digest; none was selected. "
                + string.Join(" ", matches.Take(16).Select(m => m.Label + ": " + m.Sha256 + ". " + Detail(m)));
            var category = matches.Any(m => m.Kind is MapReputationKind.KnownCheat or MapReputationKind.ReviewRequired)
                ? MapDisplayCategory.ReviewRequired
                : MapDisplayCategory.Unknown;
            return Build(
                category,
                "Ambiguous advertised identity",
                detail,
                AdvertisedScope,
                null,
                null,
                settings,
                true,
                sha1
            ) with
            {
                Ambiguous = true,
            };
        }
        var known = matches[0];
        // The advertised hash is taken to be the hash of the map the lobby uses. Once a
        // file with that hash is on this computer, the verdict is for checked bytes.
        if (advertised.Held is { } held && string.Equals(held.Sha256, known.Sha256, StringComparison.OrdinalIgnoreCase))
            return ForLocal(known, held.Sha256, settings) with { AdvertisedSha1 = sha1 };
        string label =
            Category(known.Kind) == MapDisplayCategory.Trusted
                ? "Trusted by advertised hash · no local file checked"
                : known.Label + " · advertised only";
        return Build(
            Category(known.Kind),
            label,
            "This is the host’s hash. No matching file is on this PC. Known SHA-256: "
                + known.Sha256
                + ". "
                + Detail(known),
            AdvertisedScope,
            null,
            known.Kind,
            settings,
            true,
            sha1
        ) with
        {
            ScanVerdict = known.ScanVerdict,
        };
    }
}

/// <summary>Bounded, UI-owner-only alert deduplication; caller decides whether an alert is eligible.</summary>
public sealed class PresentationAlertGate
{
    readonly record struct Key(
        string Identity,
        string? Sha256,
        MapDisplayCategory Category,
        MapReputationKind? Kind,
        bool Advertised
    );

    readonly int capacity;
    readonly HashSet<Key> seen = [];
    readonly Queue<Key> order = [];
    public int Count => seen.Count;

    public PresentationAlertGate(int capacity = 256)
    {
        if (capacity is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    public bool TryAccept(string observationIdentity, EvidencePresentation presentation)
    {
        ArgumentNullException.ThrowIfNull(presentation);
        if (string.IsNullOrWhiteSpace(observationIdentity) || observationIdentity.Length > 512)
            return false;
        var key = new Key(
            observationIdentity.ToUpperInvariant(),
            presentation.Sha256,
            presentation.Category,
            presentation.ReputationKind,
            presentation.IsAdvertised
        );
        if (seen.Contains(key))
            return false;
        while (seen.Count >= capacity)
            seen.Remove(order.Dequeue());
        seen.Add(key);
        order.Enqueue(key);
        return true;
    }

    public void Clear()
    {
        seen.Clear();
        order.Clear();
    }
}
