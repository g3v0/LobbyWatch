using System.Text.RegularExpressions;

namespace LobbyWatch.Replays;

public sealed record SupportedReplayMap(string Version, string Sha1, string Sha256)
{
    // A publisher digest establishes archive identity independently of the replay king-ending profile.
    public bool ReplayEndingVerified { get; init; } = true;
}

/// <summary>Pinned raw archive hashes, measured offline. Replay claims select a
/// codec profile; they do not prove the replay or its ratings are authentic.</summary>
public static partial class LegionReplayMaps
{
    /// <summary>Marks a recorded match as Team OZE Legion TD with the known save-code layout.</summary>
    public const string CounterProfile = "legion-oze:team-oze-save-29-v1";
    internal const string ObservedProfile = "legion-oze:observed-lobby";

    /// <summary>The rating that carries across Legion versions.</summary>
    public const string Family = "Legion TD";

    internal const string OriginalHf9 = "2397dd1f5e55fd8262850441baf082bb490af2ed";

    public static IReadOnlyList<SupportedReplayMap> Supported { get; } =
        Array.AsReadOnly(
            new[]
            {
                new SupportedReplayMap(
                    "11.4c-hf9",
                    OriginalHf9,
                    "8f850350aea72f7abcd3d3baff7cdd5038dbff43ca1b9faa5ae2d9c59a107ee8"
                ),
                new SupportedReplayMap(
                    "11.5-beta",
                    "4f4d173e20a425f939aeb7e3fdd3b8a8a57dd55e",
                    "2a8099b04fc006a4784cb4f5dfbe8822432be9bf1010b550c1634eedaf84c6fa"
                ),
                new SupportedReplayMap(
                    "11.5-beta2",
                    "fc478305051bd236affb5ed71a9d97e169093324",
                    "68cb80192954d18eed034849bf3637eb4f291d1e3305107f55efea599ac42c16"
                ),
                // The publisher replaced the hf9 release file on 2026-11-16 under the same name and tag.
                // Only war3map.lua differs.
                new SupportedReplayMap(
                    "11.4c-hf9",
                    "7a62ece6715aa6aa52029c2c78aebca7e4fe5f33",
                    "d62e58335975ba8fa94454f34f2c2286c035c1e8845432fda49ce75359442d39"
                ),
                new SupportedReplayMap(
                    "11.5-beta3",
                    "b34450dcfad00db14a220601b52333c3e3679603",
                    "05facbcc0fd4b74648d0bd24aba8d3433b517a3e0066ba161bd8cba2c494f702"
                )
                {
                    ReplayEndingVerified = false,
                },
                new SupportedReplayMap(
                    "11.4-hf9_pracmi_W3C",
                    "323423efe6855a18413c5a8f05fa99ec64b91bbe",
                    "a488fc054f2c2a6cca67c5959616e01fa75b84094d84abb16debad0306dfc753"
                )
                {
                    ReplayEndingVerified = false,
                },
                new SupportedReplayMap(
                    "11.4-hf9_prccxmix3_W3C",
                    "15b60c43e66fb8237c854e7a9907553df6a9661f",
                    "176e19c3c2f0ca4741c557345bf409780db678e9429320815b8fcd8eafa73cb8"
                )
                {
                    ReplayEndingVerified = false,
                },
            }
        );

    public static SupportedReplayMap? Find(string? advertisedSha1) =>
        Supported.SingleOrDefault(p => string.Equals(p.Sha1, advertisedSha1, StringComparison.OrdinalIgnoreCase));

    // A filename can select the scoreboard reader for a new release. Only a pinned
    // hash can select a replay ending decoder or establish a known file identity.
    internal static string? VersionFor(string? mapSha1, string? mapFile) =>
        Find(mapSha1)?.Version ?? VersionFromFileName(mapFile);

    /// <summary>
    /// A Legion match, pinned or not. A build that is not in <see cref="Supported"/>
    /// (a new release, or a re-upload under an old name) is still recorded as
    /// Legion when its file name says so and its players' save codes pass their
    /// checksum; see <see cref="ReplayMatchImporter"/>. Sides, saved-counter
    /// results and local ratings work for it. Only the reading of the replay's
    /// own ending needs the exact pinned file. Without save-code support, a fresh
    /// import needs a pinned digest. Existing records retain their recorded profile.
    /// </summary>
    public static bool IsLegion(RecordedMatch match) =>
        match.CounterProfile is CounterProfile or LegionScoreboard.Profile or ObservedProfile;

    public static bool IsPinned(RecordedMatch match) => IsLegion(match) && Find(match.MapSha1) != null;

    [GeneratedRegex(
        @"^Legion_TD_(?<version>[0-9][0-9A-Za-z.\-]{0,30}(?:_[0-9A-Za-z]{1,20}_W3C)?)_Team_OZE\.w3x$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex ReleaseFileName();

    /// <summary>The version in a Team OZE release file name ("Legion_TD_11.5-beta3_Team_OZE.w3x" gives "11.5-beta3").
    /// A name alone cannot verify the map or the replay’s save codes.</summary>
    public static string? VersionFromFileName(string? mapPath)
    {
        var match = ReleaseFileName().Match(MapFileNames.Released(mapPath));
        return match.Success ? match.Groups["version"].Value : null;
    }
}
