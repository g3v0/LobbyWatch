using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LobbyWatch;

/// <summary>A publisher's latest version at the time its release source was checked.</summary>
internal sealed record PublisherVersionCheck(string Family, string Latest, string Source, DateTime CheckedUtc);

internal static class PublisherVersionClaim
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    internal static bool Recent(DateTime checkedUtc, DateTime now) =>
        checkedUtc != default && checkedUtc <= now && now - checkedUtc <= Window;

    // Compare only release numbers with an understood ordering. Independent editions,
    // unfamiliar suffixes and incomplete titles cannot establish an unpublished release.
    const string Number = @"[0-9]{1,6}(?:\.[0-9]{1,6}){0,3}";
    static readonly Regex VersionParts = new(
        @"^v?(?<number>" + Number + @")(?<letter>(?!hf)[a-z]{1,2}|)(?:-?(?<stage>beta|hf)(?<serial>[0-9]{0,4}))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    );
    static readonly Regex ClaimParts = new(
        @"^(?<family>.*?)[ _-]*v?(?<tag>" + Number + @"[a-z]{0,2}(?:-?(?:beta|hf)[0-9]{0,4})?)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase
    );

    internal static (Version Number, string Letter, int Stage, int Serial)? Order(string tag)
    {
        if (tag.EndsWith("-bnet", StringComparison.OrdinalIgnoreCase))
            tag = tag[..^5];
        var m = VersionParts.Match(tag);
        if (!m.Success)
            return null;
        int[] parts = new int[4];
        string[] fields = m.Groups["number"].Value.Split('.');
        for (int i = 0; i < fields.Length; i++)
            parts[i] = int.Parse(fields[i]);
        var stage = m.Groups["stage"].Value.ToLowerInvariant();
        return (
            new Version(parts[0], parts[1], parts[2], parts[3]),
            m.Groups["letter"].Value.ToLowerInvariant(),
            stage == "beta" ? -1
            : stage == "hf" ? 1
            : 0,
            m.Groups["serial"].Length == 0 ? 0 : int.Parse(m.Groups["serial"].Value)
        );
    }

    // Comparison only. Never use this key for paths, lobby identity, display or trust.
    // Compatibility decomposition covers full-width and mathematical forms. Fold
    // common Greek/Cyrillic lookalikes in the Latin publisher names we support.
    internal static string ComparisonText(string label)
    {
        if (label.Length is 0 or > 1024)
            return "";
        if (label.All(char.IsAscii))
            return GameText.Plain(label).Trim();
        string text;
        try
        {
            text = label.Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            return "";
        }
        var result = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (
                Rune.GetUnicodeCategory(rune)
                    is UnicodeCategory.Format
                        or UnicodeCategory.NonSpacingMark
                        or UnicodeCategory.EnclosingMark
                        or UnicodeCategory.SpacingCombiningMark
                || rune.Value is 0x115f or 0x1160 or 0x2800 or 0x3164 or 0xffa0
            )
                continue;
            if (Rune.IsWhiteSpace(rune))
                result.Append(' ');
            else if (!rune.IsBmp)
                result.Append(rune.ToString());
            else
                result.Append(
                    (char)rune.Value switch
                    {
                        'А' or 'а' or 'Α' or 'α' => 'a',
                        'В' or 'Β' => 'b',
                        'С' or 'с' or 'Ϲ' or 'ϲ' => 'c',
                        'ԁ' => 'd',
                        'Е' or 'е' or 'Ε' or 'ε' => 'e',
                        'ɡ' => 'g',
                        'Н' or 'Η' => 'h',
                        'І' or 'і' or 'Ι' or 'ι' or 'ı' => 'i',
                        'Ј' or 'ј' => 'j',
                        'Κ' or 'К' or 'к' => 'k',
                        'Ӏ' or 'ӏ' or 'ℓ' => 'l',
                        'М' or 'Μ' => 'm',
                        'Ν' => 'n',
                        'О' or 'о' or 'Ο' or 'ο' => 'o',
                        'Р' or 'р' or 'Ρ' or 'ρ' => 'p',
                        'Ѕ' or 'ѕ' => 's',
                        'Т' or 'т' or 'Τ' or 'τ' => 't',
                        'ν' or 'ѵ' => 'v',
                        'Х' or 'х' or 'Χ' or 'χ' => 'x',
                        'У' or 'у' or 'Υ' => 'y',
                        'Ζ' => 'z',
                        '‐' or '‑' or '–' or '−' => '-',
                        var c => c,
                    }
                );
        }
        return GameText.Plain(result.ToString()).Trim();
    }

    // "1.26 2x" describes a variant. Joining the words first produces "1.262x",
    // which sorts after 1.95. Compact filenames can already have that spelling.
    // Never use the base number alone as a claim to the publisher's original upload.
    static readonly Regex TowerMultiplier = new(
        @"^Tower[_-]*Survivors[_-]*(?:v\.?[_-]*)?(?:(?<base>" + Number + @")[_-]*)?\(?(?:2[x×]|[x×]2)\)?$",
        IgnoreCase
    );

    static string? TowerVariant(string text)
    {
        var match = TowerMultiplier.Match(Regex.Replace(text, @"\s+", ""));
        return match.Success ? match.Groups["base"].Value : null;
    }

    internal static string? Claimed(string family, string label)
    {
        if (label.Length is 0 or > 512)
            return null;
        static string Compact(string value) => value.Replace(" ", "").Replace("_", "").Replace("-", "");
        string text = ComparisonText(label);
        if ((family is "Tower Survivors" or "TowerSurvivors") && TowerVariant(text) != null)
            return null;
        if (family == "Legion TD")
        {
            text = Regex.Replace(text, @"\s+", "");
            text = Regex.Replace(text, @"[_-]*Team[_-]*OZE!?$", "", IgnoreCase);
            text = Regex.Replace(text, @"^Legion[_-]*TD[_-]*W3C", "LegionTD", IgnoreCase);
        }
        if (family == "Battle Tanks")
        {
            text = Regex.Replace(text, @"[ _]+Protected$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            text = Regex.Replace(
                text,
                @"[ _]+Beta[ _]+([0-9]{1,4})(?:[ _]+P)?$",
                "-beta$1",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
            );
        }
        var match = ClaimParts.Match(Regex.Replace(text, @"\s+", ""));
        if (!match.Success)
            return null;
        string stem = Compact(match.Groups["family"].Value);
        return
            stem.Equals(Compact(family), StringComparison.OrdinalIgnoreCase)
            || family == "DBZ Tribute Reforged" && stem.Equals("TributeReforged", StringComparison.OrdinalIgnoreCase)
            ? match.Groups["tag"].Value
            : null;
    }

    internal static string? TowerFileVersion(string name) =>
        PathPolicy.IsMap(name) ? Claimed("Tower Survivors", Path.GetFileNameWithoutExtension(name)) : null;

    // A series can have unlisted older versions, alternate separators, edition suffixes
    // or no version at all. A publisher's latest-version check is separate evidence.
    sealed record Series(string Family, string[] Names, OfficialRelease[] Releases, string Source);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OfficialSnapshot, Series[]> SeriesBySnapshot =
        new();

    static string Key(string label) => new(ComparisonText(label).Where(char.IsLetterOrDigit).ToArray());

    // Only positive publisher identities establish a release history. A cheat labelled
    // "2.0", a community claim or a freshly downloaded definitions file cannot advance it.
    sealed record Tag(string Version, string Track, (Version Number, string Letter, int Stage, int Serial) Rank);

    const RegexOptions IgnoreCase = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    static readonly Regex YouTd = new(
        @"^(?:YouTD[ _-]*v?)?(?<base>"
            + Number
            + @")(?:(?:[ _]+R(?<build>[0-9]{1,4}))|(?<classic>[a-z]))(?:[ _]+\(?(?:icecrown|ruins|ashenvale|dungeon)\)?(?:_f)?)?$",
        IgnoreCase
    );
    static readonly Regex Elite = new(
        @"^(?:DBZ[ _-]*Tribute[ _-]*Elite[ _-]*v?)?(?<base>" + Number + @")(?<patch>[a-z]{0,2})(?<rando>rando)?$",
        IgnoreCase
    );

    static Tag? ParseTag(string family, string label, bool claimed)
    {
        if (label.Length is 0 or > 512)
            return null;
        if (family is "YouTD" or "DBZ Tribute Elite")
        {
            if (claimed)
                label = ComparisonText(label);
            if (claimed && !Key(label).StartsWith(Key(family), StringComparison.OrdinalIgnoreCase))
                return null;
            var parts = (family == "YouTD" ? YouTd : Elite).Match(label);
            if (!parts.Success || Order(parts.Groups["base"].Value) is not { } rank)
                return null;
            string number = parts.Groups["base"].Value;
            if (family == "DBZ Tribute Elite")
            {
                string mode = parts.Groups["rando"].Success ? "rando" : "";
                rank.Letter = parts.Groups["patch"].Value.ToLowerInvariant();
                return new(number + rank.Letter + mode, mode, rank);
            }
            if (parts.Groups["build"].Success)
            {
                rank.Serial = int.Parse(parts.Groups["build"].Value);
                return new($"{number} R{rank.Serial}", "Reforged", rank);
            }
            rank.Letter = parts.Groups["classic"].Value.ToLowerInvariant();
            return new(number + rank.Letter, "Classic", rank);
        }
        if (claimed && family == "Legion TD")
        {
            // Old pre-OZE betas use a letter after the build number, e.g. 1.8 Beta 51c.
            // Keep that distinct from the publisher's ordinary numbered betas.
            var legacy = Regex.Match(
                ComparisonText(label),
                @"^Legion[\s_-]*TD[\s_-]*v?([0-9]{1,6}\.[0-9]{1,6})[\s_-]*beta[\s_-]*([0-9]{1,4})([a-z])$",
                IgnoreCase
            );
            if (legacy.Success && Order(legacy.Groups[1].Value + "-beta" + legacy.Groups[2].Value) is { } beta)
            {
                beta.Letter = legacy.Groups[3].Value.ToLowerInvariant();
                return new($"{legacy.Groups[1].Value} Beta {beta.Serial}{beta.Letter}", "", beta);
            }
        }
        string? version = claimed ? Claimed(family, label) : label.TrimStart('v', 'V');
        return version != null && Order(version) is { } order ? new(version, "", order) : null;
    }

    // A preview can lead the stable line, but cannot retire it. Once a final
    // release catches up, don't resurrect its last beta as a current version.
    sealed class Leaders
    {
        public Tag? Stable { get; private set; }
        public Tag? Overall { get; private set; }

        public void Add(Tag tag, bool beta)
        {
            if (!beta && (Stable == null || tag.Rank.CompareTo(Stable.Rank) > 0))
                Stable = tag;
            if (Overall == null || tag.Rank.CompareTo(Overall.Rank) > 0)
                Overall = tag;
        }

        public Tag? For(bool beta) => beta ? Overall : Stable;

        public bool ActiveBeta => Overall != null && (Stable == null || Overall.Rank.CompareTo(Stable.Rank) > 0);
    }

    // Summarize the complete catalog, independently of row order and search filters.
    internal static string NewestListed(IEnumerable<CatalogMap> maps, bool announcements = false)
    {
        var tracks = new Dictionary<string, Leaders>();
        foreach (
            var release in maps.Where(m =>
                m.Classification is "trusted_release" or "Official release"
                || announcements && m.Classification == "No digest"
            )
        )
        {
            if (ParseTag(release.Family, release.Version, false) is not { } tag)
                continue;
            if (!tracks.TryGetValue(tag.Track, out var leaders))
                tracks[tag.Track] = leaders = new();
            leaders.Add(tag, release.Prerelease || tag.Rank.Stage < 0);
        }
        List<string> labels = [];
        foreach (var (track, leaders) in tracks)
        {
            string prefix =
                track.Length > 0 ? track + " "
                : tracks.Count > 1 ? "Standard "
                : "";
            if (leaders.Stable is { } stable)
                labels.Add(prefix + (leaders.ActiveBeta ? "Stable " : "") + stable.Version);
            if (leaders.ActiveBeta)
                labels.Add(prefix + "Beta " + leaders.Overall!.Version);
        }
        return string.Join(" / ", labels);
    }

    sealed class History
    {
        readonly Dictionary<(string Family, string Track), Leaders> newest = [];
        readonly Dictionary<string, string> current = new(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<(string Family, string Track, Version Number, string Letter, int Stage, int Serial)> listed =
        [];
        readonly Dictionary<string, ReleaseStatus> older = new(StringComparer.OrdinalIgnoreCase);

        public History(OfficialSnapshot snapshot)
        {
            var tags = new List<(string Family, string Hash, Tag Tag, bool Beta)>();
            foreach (var release in snapshot.AllReleases)
            {
                string family = release.Family;
                if (
                    !release.SeriesRelease
                    || !Digests.IsSha256(release.Sha256)
                    || ParseTag(family, release.Version, false) is not { } tag
                )
                    continue;
                bool beta = release.Prerelease || tag.Rank.Stage < 0;
                listed.Add(Identity(family, tag));
                if (release.Superseded)
                    continue;
                tags.Add((family, release.Sha256, tag, beta));
                var key = (family, tag.Track);
                if (!newest.TryGetValue(key, out var leaders))
                    newest[key] = leaders = new();
                leaders.Add(tag, beta);
            }
            foreach (var (family, hash, tag, beta) in tags)
            {
                var leaders = newest[(family, tag.Track)];
                var last = leaders.For(beta)!;
                if (tag.Rank.CompareTo(last.Rank) < 0)
                    older[hash] = new(MapFlags.OlderRelease, tag.Version, last.Version);
                else if (!beta || leaders.ActiveBeta)
                    current[hash] =
                        beta ? "Latest beta"
                        : leaders.ActiveBeta ? "Latest stable"
                        : "Latest release";
            }
        }

        static (string, string, Version, string, int, int) Identity(string family, Tag tag) =>
            (family, tag.Track, tag.Rank.Number, tag.Rank.Letter, tag.Rank.Stage, tag.Rank.Serial);

        public ReleaseStatus? Older(string hash) => older.GetValueOrDefault(hash);

        public string? Current(string hash) => current.GetValueOrDefault(hash);

        public ReleaseStatus? Unlisted(Series series, string file, string title, PublisherVersionCheck? check)
        {
            Tag? Read(string text)
            {
                foreach (var alias in series.Names.Prepend(series.Family))
                    if (ParseTag(alias, text, true) is { } tag)
                        return tag;
                return null;
            }
            var fromFile = Read(file);
            var fromTitle = Read(title);
            if (
                fromFile != null
                && fromTitle != null
                && (fromFile.Track != fromTitle.Track || fromFile.Rank != fromTitle.Rank)
            )
                return null;
            string family = series.Family;
            if ((fromFile ?? fromTitle) is not { } claim || listed.Contains(Identity(family, claim)))
                return null;
            if (
                !newest.TryGetValue((family, claim.Track), out var leaders)
                || (leaders.For(claim.Rank.Stage < 0) ?? leaders.Overall) is not { } latest
            )
                return null;
            if (
                check != null
                && ParseTag(family, check.Latest, false) is { } reported
                && reported.Track == claim.Track
                && reported.Rank == claim.Rank
            )
                return new(MapFlags.AnnouncedVersion, claim.Version, latest.Version);
            return new(
                claim.Rank.CompareTo(latest.Rank) < 0 ? MapFlags.OlderUnsupported : MapFlags.NewerUnconfirmed,
                claim.Version,
                latest.Version
            );
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OfficialSnapshot, History> Histories = new();

    static History Versions(OfficialSnapshot snapshot) => Histories.GetValue(snapshot, static s => new(s));

    internal static ReleaseStatus? Older(OfficialSnapshot snapshot, string hash) => Versions(snapshot).Older(hash);

    internal static string? Current(OfficialSnapshot snapshot, string hash) => Versions(snapshot).Current(hash);

    // Cleanup recommends a playable stable release. A warning supplies a
    // family, never a trusted version, asset URL or digest. Use the publisher's
    // edition and tileset when available and refuse ambiguous replacements.
    internal static OfficialRelease? LatestStable(OfficialSnapshot snapshot, string family, OfficialRelease? reference)
    {
        static string? Edition(OfficialRelease release) =>
            release.Definition?.Edition
            ?? (
                release.Repository == GitHubPublisher.Legion
                    ? release.Name.Contains("_W3C_", StringComparison.OrdinalIgnoreCase)
                        ? "W3Champions"
                        : "Battle.net"
                    : null
            );
        var listed = snapshot
            .AllReleases.Where(r => r.Family == family && r.SeriesRelease && !r.Prerelease && !r.Superseded)
            .Select(r => (Release: r, Tag: ParseTag(family, r.Version, false)))
            .Where(x => x.Tag is { Rank.Stage: >= 0 })
            .Where(x =>
                reference == null
                || (
                    Edition(x.Release) == Edition(reference)
                    && x.Release.Definition?.Tileset == reference.Definition?.Tileset
                    && x.Tag!.Track == ParseTag(family, reference.Version, false)?.Track
                )
            )
            .ToArray();
        if (
            listed.Length == 0
            || listed
                .Select(x => (x.Tag!.Track, Edition(x.Release), x.Release.Definition?.Tileset))
                .Distinct()
                .Skip(1)
                .Any()
        )
            return null;
        var latest = listed.Max(x => x.Tag!.Rank);
        var candidates = listed
            .Where(x => x.Tag!.Rank == latest)
            .Select(x => x.Release)
            .OrderByDescending(r => ReviewedDefinitions.Https(r.AssetUrl))
            .DistinctBy(r => r.Sha256, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return candidates is [var only] && Digests.IsSha256(only.Sha256) ? only : null;
    }

    static Series[] SupportedSeries(OfficialSnapshot snapshot) =>
        snapshot
            .AllReleases.Concat(OfficialSources.RecordedLegion)
            .Where(r => r.SeriesRelease && Digests.IsSha256(r.Sha256))
            .GroupBy(r => r.Family, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                string family = Key(group.Key);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { family };
                // Some official file names omit a leading word, e.g. Tribute_Reforged.
                // Only learn a multiword suffix of the signed series, never an arbitrary stem.
                foreach (
                    var release in group.Where(r => r.Definition != null || r.Repository == GitHubPublisher.Reforged)
                )
                {
                    var stem = Path.GetFileNameWithoutExtension(release.Name);
                    var version = release.Version.TrimStart('v', 'V');
                    int start = stem.IndexOf(version, StringComparison.OrdinalIgnoreCase);
                    if (start <= 0)
                        continue;
                    string prefix = stem[..start].TrimEnd('v', 'V', ' ', '-', '_');
                    if (prefix.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries).Length < 2)
                        continue;
                    string alias = Key(prefix);
                    if (alias.Length >= 6 && family.EndsWith(alias, StringComparison.OrdinalIgnoreCase))
                        names.Add(alias);
                }
                // A series comparison must never point at one unrelated release tag.
                static string Source(OfficialRelease r)
                {
                    if (r.Definition == null)
                        return r.Repository?.Page ?? OfficialSources.LegionPage;
                    int tag = r.Source.IndexOf("/releases/tag/", StringComparison.Ordinal);
                    return tag > 0 && r.Source.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
                        ? r.Source[..(tag + "/releases".Length)]
                        : r.Source;
                }
                var sources = group.Select(Source).Where(s => s.Length > 0).Distinct().ToArray();
                string source =
                    sources.Length == 1
                        ? sources[0]
                        : string.Join(", ", group.Select(r => r.Publisher).Where(p => p.Length > 0).Distinct());
                if (snapshot.Definitions?.SeriesFor(group.Key) is { Contact.Length: > 0 } info)
                    source = info.Contact;
                return new Series(
                    group.Key,
                    names.Where(n => n.Length > 0).ToArray(),
                    group
                        .OrderByDescending(r => r.Definition != null)
                        .DistinctBy(r => r.Sha256, StringComparer.OrdinalIgnoreCase)
                        .ToArray(),
                    source
                );
            })
            .ToArray();

    static bool ClaimsSeries(Series series, string key)
    {
        foreach (string prefix in series.Names)
        {
            if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var suffix = key.AsSpan(prefix.Length);
            // An extra word before the version identifies a different edition, e.g.
            // Tower Survivors: Endless Ascension. Never apply a parent series by substring.
            if (
                suffix.IsEmpty
                || char.IsAsciiDigit(suffix[0])
                || suffix.Length > 1 && suffix[0] is 'v' or 'V' && char.IsAsciiDigit(suffix[1])
            )
                return true;
        }
        return false;
    }

    // A fork can put its edition after the version or leave the other label
    // as just "Legion TD". This only affects inference about an unlisted file.
    // Exact release names, signed warnings and publisher bytes are checked separately.
    static readonly Regex LegionEdition = new(
        @"^legiontd(?:v?[0-9]{1,6}(?:[a-z])?)?(?:mega|crazy|war|ozlab)(?:td)?(?:v?[0-9]|sx[0-9]|$)",
        IgnoreCase
    );

    static bool SeparateEdition(string fileKey, string titleKey)
    {
        static bool Fork(string key) => key.Length <= 512 && LegionEdition.IsMatch(key);
        if (
            fileKey.Contains("TeamOZE", StringComparison.OrdinalIgnoreCase)
            || titleKey.Contains("TeamOZE", StringComparison.OrdinalIgnoreCase)
        )
            return false;
        return Fork(fileKey) || Fork(titleKey);
    }

    sealed class Withdrawals
    {
        readonly Dictionary<string, OfficialRelease> names = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, OfficialRelease> Hashes = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<(string, (Version, string, int, int)), OfficialRelease> versions = [];

        public Withdrawals(OfficialSnapshot snapshot)
        {
            foreach (var release in snapshot.Withdrawn)
            {
                names.TryAdd(MapFileNames.Released(release.Name), release);
                Hashes.TryAdd(release.Sha256, release);
                if (Order(release.Version) is { } order)
                    versions.TryAdd((release.Family, order), release);
            }
        }

        public OfficialRelease? Find(string leaf, string title)
        {
            string name = MapFileNames.Released(leaf);
            if (names.TryGetValue(name, out var exact))
                return exact;
            foreach (var publisher in GitHubPublisher.All)
            foreach (string label in new[] { Path.GetFileNameWithoutExtension(name), title })
                if (
                    Claimed(publisher.Family, label) is { } claim
                    && Order(claim) is { } rank
                    && versions.TryGetValue((publisher.Family, rank), out var old)
                )
                    return old;
            return null;
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OfficialSnapshot, Withdrawals> Withdrawn =
        new();

    static OfficialNameCheck Uncertain(OfficialSnapshot snapshot, OfficialRelease old) =>
        new(
            OfficialNameResult.CannotCompare,
            old.Name,
            old.Version,
            "",
            "The publisher previously listed this upload. It is absent from the current list. Its status is uncertain.",
            old.Source
        )
        {
            ListReadUtc = snapshot.CheckedFor(old.Family),
            Withdrawn = true,
        };

    // An upload may disappear for several refreshes before a different file takes its place.
    // Only the original bytes can use this exception, and only for the same release.
    internal static OfficialNameCheck? PriorUpload(
        OfficialSnapshot snapshot,
        string? digest,
        OfficialRelease[] byFile,
        OfficialRelease[]? byTitle = null
    )
    {
        if (
            snapshot.Withdrawn.Count == 0
            || digest == null
            || snapshot.Definitions?.Find(digest) != null
            || !Withdrawn.GetValue(snapshot, static s => new(s)).Hashes.TryGetValue(digest, out var old)
        )
            return null;
        bool sameRelease(OfficialRelease[]? claims) =>
            claims is not { Length: > 0 }
            || claims.Any(r =>
                r.Family == old.Family
                && MapFileNames.SameRelease(r.Name, old.Name)
                && r.Version.TrimStart('v', 'V')
                    .Equals(old.Version.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase)
            );
        return sameRelease(byFile) && sameRelease(byTitle) ? Uncertain(snapshot, old) : null;
    }

    /// <summary>Compare a file that identifies a series but claims no specific recorded upload.</summary>
    internal static OfficialNameCheck? Unlisted(
        OfficialSnapshot snapshot,
        DateTime now,
        string leaf,
        string title,
        string? sha256,
        string sha1 = "",
        Catalog? catalog = null
    )
    {
        if (
            snapshot.Withdrawn.Count > 0
            && Withdrawn.GetValue(snapshot, static s => new(s)).Find(leaf, title) is { } old
        )
        {
            if (sha256 != null && snapshot.Definitions?.Find(sha256) != null)
                return null;
            return Uncertain(snapshot, old);
        }
        var series = SeriesBySnapshot.GetValue(snapshot, SupportedSeries);
        string stem = Path.GetFileNameWithoutExtension(MapFileNames.Released(leaf));
        string fileKey = Key(stem);
        string titleKey = Key(title);
        var match = series.FirstOrDefault(s => ClaimsSeries(s, titleKey))
            ?? series.FirstOrDefault(s => ClaimsSeries(s, fileKey));
        if (
            match?.Family == "Legion TD"
            && SeparateEdition(fileKey, titleKey)
            && Claimed(match.Family, stem) == null
            && Claimed(match.Family, title) == null
        )
            return null;
        if (match != null)
        {
            if (
                sha256 != null
                && snapshot.Definitions?.Find(sha256)?.Classification is "known_cheat" or "unofficial_variant"
            )
                return null;
            // The absence of an exact name is never evidence against known publisher bytes.
            if (sha256 != null)
            {
                if (match.Releases.Any(r => string.Equals(r.Sha256, sha256, StringComparison.OrdinalIgnoreCase)))
                    return null;
            }
            else
            {
                // A SHA-256 cannot rule out an advertisement. Require a comparable
                // SHA-1 for each release before rejecting a whole series by SHA-1.
                foreach (var release in match.Releases)
                {
                    var paired = release.Definition?.Sha1
                        ?? Replays
                            .LegionReplayMaps.Supported.FirstOrDefault(p =>
                                p.Sha256.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)
                            )
                            ?.Sha1;
                    if (paired != null)
                    {
                        if (paired.Equals(sha1, StringComparison.OrdinalIgnoreCase))
                            return null;
                        continue;
                    }
                    var local = catalog?.Sha1For(release.Sha256);
                    if (local is not { Count: > 0 })
                        return Missing(snapshot, now, leaf, title)
                            ?? new(
                                OfficialNameResult.CannotCompare,
                                match.Family,
                                Conclusion: "Some releases have no recorded SHA-1. Download the file to compare its SHA-256.",
                                Source: match.Source
                            )
                            {
                                ListReadUtc = snapshot.CheckedFor(match.Family),
                            };
                    if (local.Contains(sha1, StringComparer.OrdinalIgnoreCase))
                        return null;
                }
            }
        }
        if (Missing(snapshot, now, leaf, title) is { } newer)
            return newer;
        if (match == null)
            return null;
        string basis = sha256 == null ? "SHA-1" : "SHA-256";
        string by = ClaimsSeries(match, fileKey)
            ? ClaimsSeries(match, titleKey)
                ? "file name and map name"
                : "file name"
            : "map name";
        var check = snapshot
            .VersionChecks.Where(c =>
                c.Family.Equals(match.Family, StringComparison.OrdinalIgnoreCase) && Recent(c.CheckedUtc, now)
            )
            .MaxBy(c => c.CheckedUtc);
        // An explicitly marked variant can be unlisted without being a future
        // release. Exact filename/title comparisons and known hashes run first.
        var variant =
            match.Family == "Tower Survivors"
                ? TowerVariant(ComparisonText(title)) ?? TowerVariant(ComparisonText(stem))
                : null;
        var status = variant == null ? Versions(snapshot).Unlisted(match, stem, title, check) : null;
        if (status?.Flag == MapFlags.AnnouncedVersion)
            return new(
                OfficialNameResult.UnrecognizedFile,
                match.Family,
                Conclusion: status.Detail,
                Source: check!.Source
            )
            {
                By = by,
                Status = status,
                ListReadUtc = check.CheckedUtc,
            };
        string reason = $"The {basis} matches no known official release of {match.Family}.";
        if (variant != null)
        {
            string version = variant.Length == 0 ? "" : $" {variant}";
            reason = $"The name indicates a 2x variant of {match.Family}{version}. {reason}";
        }
        return new(
            OfficialNameResult.UnrecognizedFile,
            match.Family,
            Conclusion: status?.Detail ?? reason,
            Source: match.Source
        )
        {
            By = by,
            Basis = status == null ? basis : "",
            ClaimedFamily = match.Family,
            Status = status,
            ListReadUtc = match.Releases.Any(r => r.Definition == null) ? snapshot.CheckedFor(match.Family) : default,
            DefinitionsRevision = match.Releases.Any(r => r.Definition != null) ? snapshot.Definitions!.Revision : 0,
            Stale = snapshot.CheckedFor(match.Family) != default && !OfficialSources.Fresh(snapshot, now, match.Family),
        };
    }

    internal static OfficialNameCheck? Missing(OfficialSnapshot snapshot, DateTime now, string leaf, string title)
    {
        foreach (var group in snapshot.VersionChecks.GroupBy(c => c.Family, StringComparer.OrdinalIgnoreCase))
        {
            var check = group.MaxBy(c => c.CheckedUtc)!;
            if (!Recent(check.CheckedUtc, now) || Order(check.Latest) is not { } latest)
                continue;
            foreach (
                var (name, basis) in new[]
                {
                    (Path.GetFileNameWithoutExtension(MapFileNames.Released(leaf)), "file name"),
                    (title, "map name"),
                }
            )
            {
                if (
                    Claimed(check.Family, name) is not { } claim
                    || Order(claim) is not { } order
                    || order.CompareTo(latest) <= 0
                )
                    continue;
                // A trusted release can arrive through a second source before this one updates.
                if (
                    snapshot.AllReleases.Any(r =>
                        r.SeriesRelease
                        && Order(r.Version) is { } listed
                        && listed.CompareTo(order) >= 0
                        && string.Equals(r.Family, check.Family, StringComparison.OrdinalIgnoreCase)
                    )
                )
                    continue;
                return new(
                    OfficialNameResult.UnpublishedVersion,
                    name,
                    claim,
                    "",
                    $"The {basis} claims {check.Family} {claim}. The latest version on the publisher’s release source was {check.Latest} at {check.CheckedUtc:u}.",
                    check.Source
                )
                {
                    By = basis,
                    ClaimedFamily = check.Family,
                    ListReadUtc = check.CheckedUtc,
                };
            }
        }
        return null;
    }

    internal static PublisherVersionCheck? Latest(OfficialSnapshot snapshot, GitHubPublisher repo)
    {
        // Only a completed, nonempty list of playable releases can establish a latest version.
        var tags = snapshot
            .DirectFor(repo)
            .Where(r => r.SeriesRelease && !r.Superseded)
            .Select(r => r.Version)
            .Distinct()
            .ToArray();
        if (tags.Length == 0 || tags.Any(t => Order(t) == null))
            return null;
        return new(repo.Family, tags.MaxBy(Order)!, repo.Page, snapshot.CheckedFor(repo.Family));
    }
}
