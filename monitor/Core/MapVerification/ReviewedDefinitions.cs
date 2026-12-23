using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LobbyWatch;

public sealed record CatalogLink(string Kind, string Role, string Url);

/// <summary>Root-signed descriptions and public links. These never configure a downloader or a signing rule.</summary>
public sealed record CatalogSeries(
    string Family,
    string Channel,
    string UpdateMode,
    string[] Editions,
    string UpdateNote,
    string Coverage,
    string? Publisher = null,
    string? Homepage = null,
    string? ReleasePage = null,
    string? Discord = null,
    string? ClientCheck = null,
    string? ClientNote = null,
    string? SeriesId = null,
    CatalogLink[]? Sources = null
)
{
    [JsonIgnore]
    public CatalogLink? Primary => Sources?.SingleOrDefault(s => s.Role == "primary");

    [JsonIgnore]
    public string Page => ReleasePage ?? Homepage ?? Discord ?? "";

    [JsonIgnore]
    public string Contact => Primary?.Url ?? ReleasePage ?? Discord ?? Homepage ?? "";

    [JsonIgnore]
    public string UpdateLabel =>
        UpdateMode switch
        {
            "automatic" => "Auto-eligible",
            "manual" => "Manual approval",
            _ => "No releases",
        };
}

internal sealed record ReviewedMap(
    string Family,
    string Publisher,
    string Name,
    string Version,
    string Sha1,
    string Sha256,
    string Classification,
    string Source = "",
    string Notes = "",
    string? DownloadUrl = null,
    DateTime? LatestCheckedUtc = null,
    string? SeriesId = null,
    string? Edition = null,
    string? Tileset = null,
    DateOnly? ReleasedOn = null
)
{
    internal DateTime? PublishedUtc => ReleasedOn?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
    internal string Attribution => Source.Length == 0 ? Publisher : Source;
}

/// <summary>One signed, complete snapshot. Keep its indexes outside the user's editable catalog.</summary>
internal sealed class ReviewedDefinitions
{
    sealed record Envelope(int SchemaVersion, byte[] Payload, byte[] Signature);

    sealed record Payload(int SchemaVersion, int Revision, List<ReviewedMap> Entries, CatalogSeries[]? Series = null);

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    internal const int MaxBytes = 4_000_000;
    internal static readonly Lazy<byte[]> PublicKey = new(() => Resource("public-key.der"));
    internal static readonly Lazy<ReviewedDefinitions> Bundled = new(() =>
        Read(Resource("bundled.json"), PublicKey.Value)
    );
    readonly Dictionary<string, ReviewedMap> byHash = new(StringComparer.OrdinalIgnoreCase);
    readonly ILookup<string, ReviewedMap> bySha1;
    public readonly List<OfficialRelease> Releases = [];
    internal readonly List<PublisherVersionCheck> VersionChecks = [];
    public readonly long Revision;
    readonly string digest;
    readonly ReviewedDefinitions? anchor;
    readonly ReviewedMap[] appended = [];
    readonly Dictionary<string, CatalogSeries> series = new(StringComparer.Ordinal);
    readonly Dictionary<string, CatalogSeries> byId = new(StringComparer.Ordinal);

    internal CatalogSeries? SeriesFor(ReviewedMap entry) =>
        entry.SeriesId == null ? SeriesFor(entry.Family) : byId.GetValueOrDefault(entry.SeriesId);

    internal CatalogSeries? SeriesFor(string family) => series.GetValueOrDefault(family);

    internal CatalogSeries? ClientSeries(string check) => series.Values.FirstOrDefault(row => row.ClientCheck == check);

    internal long RootRevision => anchor?.Revision ?? Revision;

    ReviewedDefinitions(
        Payload payload,
        byte[] bytes,
        ReviewedDefinitions? root = null,
        ReviewedMap[]? additions = null
    )
    {
        anchor = root;
        appended = additions ?? [];
        Revision = payload.Revision;
        digest = Convert.ToHexString(SHA256.HashData(bytes));
        bool allowLocalWarning = root != null || payload.SchemaVersion == 4;
        foreach (var entry in payload.Entries)
        {
            const string invalid = "Invalid or duplicate reviewed map definition";
            if (entry == null || !ValidEntry(entry, allowLocalWarning))
                throw new InvalidDataException(invalid);
            if (!byHash.TryAdd(entry.Sha256, entry))
                throw new InvalidDataException(invalid);

            if (entry.LatestCheckedUtc is { } checkedAt)
            {
                if (
                    entry.Classification != "trusted_release"
                    || !Https(entry.Source)
                    || checkedAt.Kind != DateTimeKind.Utc
                    || checkedAt == default
                    || VersionChecks.Any(c => c.Family.Equals(entry.Family, StringComparison.OrdinalIgnoreCase))
                )
                    throw new InvalidDataException("Invalid or duplicate latest publisher check");
                VersionChecks.Add(new(entry.Family, entry.Version, entry.Source, checkedAt));
            }
            if (entry.Classification == "trusted_release")
                Releases.Add(
                    new(
                        entry.Name,
                        entry.Version,
                        entry.Sha256,
                        entry.Attribution,
                        entry.DownloadUrl ?? "",
                        0,
                        default,
                        false
                    )
                    {
                        Definition = entry,
                        PublishedUtc = entry.PublishedUtc,
                    }
                );
        }
        bySha1 = byHash.Values.Where(e => e.Sha1.Length != 0).ToLookup(e => e.Sha1, StringComparer.OrdinalIgnoreCase);
        if (root != null)
        {
            series = root.series;
            byId = root.byId;
        }
        else if (payload.SchemaVersion is 2 or 3 or 4)
            ReadSeries(payload.Series, payload.SchemaVersion >= 3);
        else if (payload.Series != null)
            throw new InvalidDataException("Unexpected series metadata");
        foreach (var entry in payload.Entries)
        {
            var info = SeriesFor(entry);
            if (series.Count > 0 && (info?.Family != entry.Family || info.SeriesId != entry.SeriesId))
                throw new InvalidDataException("Missing or mismatched series for a reviewed map");
            if (byId.Count == 0 || entry.Classification != "trusted_release")
            {
                if (
                    entry.Edition != null
                    || entry.Tileset != null
                    || entry.ReleasedOn != null
                    || byId.Count == 0 && entry.SeriesId != null
                )
                    throw new InvalidDataException("Unexpected release metadata");
                continue;
            }
            bool validEdition =
                info!.Editions.Length == 0 ? entry.Edition == null : info.Editions.Contains(entry.Edition);
            bool validTileset =
                info.SeriesId == "youtd"
                    ? entry.Tileset != null && Regex.IsMatch(entry.Tileset, @"\A[A-Z][a-z]{1,31}\z")
                    : entry.Tileset == null;
            if (!validEdition || !validTileset)
                throw new InvalidDataException("Invalid edition or tileset");
        }
    }

    static bool ValidEntry(ReviewedMap entry, bool allowLocalWarning)
    {
        if (!Text(entry.Family, 128) || !Text(entry.Publisher, 128) || !Text(entry.Version, 128))
            return false;

        string name = entry.Name;
        if (!Text(name, 255) || name.Length < 5 || Path.GetFileName(name) != name)
            return false;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !PathPolicy.IsMap(name))
            return false;

        if (!ValidMapIdentity(entry, allowLocalWarning))
            return false;
        if (entry.Classification is not ("known_cheat" or "trusted_release" or "unofficial_variant"))
            return false;
        if (entry.Source != "" && !Https(entry.Source))
            return false;
        if (entry.DownloadUrl != null && !Https(entry.DownloadUrl))
            return false;
        return entry.Notes is { Length: <= 2048 };
    }

    void ReadSeries(CatalogSeries[]? rows, bool identified)
    {
        if (rows is not { Length: > 0 and <= 512 })
            throw new InvalidDataException("Missing series metadata");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var checks = new HashSet<string>();
        var families = Entries.ToLookup(e => e.Family);
        foreach (var input in rows)
        {
            if (input == null)
                throw new InvalidDataException("Invalid catalog series");
            var row = input;
            if (identified)
            {
                row = ResolveSeriesLinks(input);
                if (!byId.TryAdd(row.SeriesId!, row))
                    throw new InvalidDataException("Duplicate series ID");
            }
            else if (row.SeriesId != null || row.Sources != null)
                throw new InvalidDataException("Unexpected series identifiers");

            const string invalid = "Invalid or duplicate catalog series";
            if (!Label(row.Family, 128) || !names.Add(row.Family) || !families.Contains(row.Family))
                throw new InvalidDataException(invalid);
            if (!ValidSeriesDetails(row) || !ValidSeriesLinks(row))
                throw new InvalidDataException(invalid);
            if (!ValidClientCheck(row))
                throw new InvalidDataException(invalid);

            // Each GitHub series has its own repository. Hive and patch checks each serve one series.
            if (row.ClientCheck is "hive" or "patch" && !checks.Add(row.ClientCheck))
                throw new InvalidDataException(invalid);

            bool releases = families[row.Family].Any(e => e.Classification == "trusted_release");
            if (releases == (row.UpdateMode == "review_only") || releases && row.Publisher == null)
                throw new InvalidDataException("Series metadata conflicts with signed releases");
            series.Add(row.Family, row);
        }
    }

    static CatalogSeries ResolveSeriesLinks(CatalogSeries row)
    {
        const string invalid = "Invalid series ID or release sources";
        if (
            row.SeriesId is not { Length: > 0 and <= 80 } id
            || !Regex.IsMatch(id, @"\A[a-z][a-z0-9]*(?:-[a-z0-9]+)*\z")
        )
            throw new InvalidDataException(invalid);

        // Identified series derive the legacy display fields exclusively from their signed links.
        if (row.Homepage != null || row.ReleasePage != null || row.Discord != null)
            throw new InvalidDataException(invalid);
        if (row.Sources is not { Length: <= 3 } links)
            throw new InvalidDataException(invalid);

        string primary = row.Channel == "Discord" ? "discord" : "releases";
        foreach (var link in links)
        {
            if (link == null || !Https(link.Url))
                throw new InvalidDataException(invalid);
            string expectedRole = link.Kind switch
            {
                _ when link.Kind == primary => "primary",
                "discord" => "contact",
                "project" or "releases" => "secondary",
                _ => throw new InvalidDataException(invalid),
            };
            if (link.Role != expectedRole)
                throw new InvalidDataException(invalid);
        }

        if (links.DistinctBy(link => link.Kind).Count() != links.Length)
            throw new InvalidDataException(invalid);
        if (links.DistinctBy(link => link.Url, StringComparer.OrdinalIgnoreCase).Count() != links.Length)
            throw new InvalidDataException(invalid);
        if (row.UpdateMode == "review_only" ? links.Length != 0 : links.Count(link => link.Role == "primary") != 1)
            throw new InvalidDataException(invalid);

        string? Link(string kind) => links.SingleOrDefault(link => link.Kind == kind)?.Url;
        return row with { Homepage = Link("project"), ReleasePage = Link("releases"), Discord = Link("discord") };
    }

    static bool Label(string value, int length) => Text(value, length) && !Regex.IsMatch(value, @"\p{Cf}");

    static bool ValidSeriesDetails(CatalogSeries row)
    {
        if (!Label(row.Channel, 32) || !Label(row.UpdateNote, 512) || !Label(row.Coverage, 512))
            return false;
        if (row.UpdateMode is not ("automatic" or "manual" or "review_only"))
            return false;
        if (row.Editions is not { Length: <= 16 } || row.Editions.Any(e => !Label(e, 64)))
            return false;
        if (row.Editions.Distinct(StringComparer.OrdinalIgnoreCase).Count() != row.Editions.Length)
            return false;
        return row.Publisher == null || Label(row.Publisher, 128);
    }

    static bool ValidSeriesLinks(CatalogSeries row)
    {
        static bool PublicLink(string? url) =>
            url == null
            || Https(url)
                && !Regex.IsMatch(
                    new Uri(url).IdnHost,
                    @"(?:^|\.)(?:discord(?:app)?\.(?:com|net)|discord\.gg)$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                );

        if (!PublicLink(row.Homepage) || !PublicLink(row.ReleasePage))
            return false;
        return row.Discord == null || Regex.IsMatch(row.Discord, @"\Ahttps://discord\.gg/[A-Za-z0-9_-]{2,64}\z");
    }

    static bool ValidClientCheck(CatalogSeries row)
    {
        if (row.ClientCheck == null)
            return row.ClientNote == null;
        if (row.ClientNote == null || !Label(row.ClientNote, 512))
            return false;
        return row.ClientCheck switch
        {
            "hive" or "patch" => true,
            "github" => GitHubPublisher.All.Any(repo => repo.Family == row.Family),
            _ => false,
        };
    }

    static bool Text(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(char.IsControl);

    static bool ValidMapIdentity(ReviewedMap entry, bool allowLocalWarning)
    {
        if (!Hash(entry.Sha256, 64))
            return false;
        if (Hash(entry.Sha1, 40))
            return true;

        // Warnings that predate lobby hash measurements can only identify a local file.
        return allowLocalWarning && entry is { Classification: "known_cheat", Sha1: "", DownloadUrl: null };
    }

    static bool Hash(string? value, int size) => Digests.IsLowerHex(value, size);

    internal static bool Https(string? value) =>
        Text(value, 2048)
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Length > 0
        && uri.UserInfo.Length == 0;

    public ReviewedMap? Find(string hash) => byHash.GetValueOrDefault(hash);

    internal IEnumerable<ReviewedMap> Entries => byHash.Values;

    public IEnumerable<string> Hashes(string sha1) => bySha1[sha1].Select(entry => entry.Sha256.ToLowerInvariant());

    static byte[] Resource(string name)
    {
        using var resource = typeof(ReviewedDefinitions).Assembly.GetManifestResourceStream(
            "LobbyWatch.Definitions." + name
        ) ?? throw new InvalidDataException("Bundled definitions resource is missing");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return bytes.ToArray();
    }

    static byte[] Verify(Envelope? envelope, byte[] spki)
    {
        if (envelope is not { SchemaVersion: 1, Payload.Length: > 0, Signature.Length: 64 })
            throw new InvalidDataException("Invalid map definitions envelope");
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(spki, out int read);
        if (
            read != spki.Length
            || verifier.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7"
            || !verifier.VerifyData(
                envelope.Payload,
                envelope.Signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation
            )
        )
            throw new InvalidDataException("Map definitions signature verification failed");
        return envelope.Payload;
    }

    static ReviewedDefinitions Root(Envelope? envelope, byte[] key)
    {
        byte[] raw = Verify(envelope, key);
        // Check the signed schema before strict binding encounters a future
        // field. Keep unknown fields and unsupported versions fail-closed.
        using var doc = JsonDocument.Parse(raw);
        if (
            doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("schema_version", out var version)
            && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out int schema)
            && schema > 4
        )
            throw new InvalidDataException(
                "This signed catalog needs a newer version of LobbyWatch. "
                    + "Update the app to use it. Your current catalog is still available."
            );
        var payload = JsonSerializer.Deserialize<Payload>(raw, Options);
        if (payload is not { SchemaVersion: 1 or 2 or 3 or 4, Revision: > 0, Entries.Count: <= 20000 })
            throw new InvalidDataException("Unsupported map definitions content or revision");
        return new(payload, raw);
    }

    internal static ReviewedDefinitions Read(byte[] bytes, byte[]? key = null)
    {
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException("Map definitions exceed size limit");
        using var doc = JsonDocument.Parse(bytes);
        if (
            doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("schema_version", out var version)
            && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out int schema)
            && schema == 2
        )
            return ReadUpdate(bytes, key ?? PublicKey.Value, preview: false);
        return Root(JsonSerializer.Deserialize<Envelope>(bytes, Options), key ?? PublicKey.Value);
    }

    // A permanent grant is valid for one Windows root. A newer root revokes it.
    // Expiring preview grants can never be promoted by dropping their limits.
    sealed record UpdateFile(int SchemaVersion, Envelope Base, Envelope Grant, Envelope Update);

    sealed record Grant(
        string Purpose,
        string BaseSha256,
        byte[] PublicKey,
        long NotBefore,
        string[] Families,
        long? Expires = null,
        int? MaxAdditions = null
    );

    sealed record Proposal(string Purpose, string GrantSha256, ReviewedMap[] Additions);

    static readonly string[] Allowed =
    [
        "Battle Tanks",
        "DBZ Tribute Elite",
        "DBZ Tribute Reforged",
        "Legion TD",
        "Tower Survivors",
        "YouTD",
    ];

    // Offline verification returns no usable catalog to the app.
    internal static int VerifyPreview(byte[] bytes, byte[]? key = null) =>
        ReadUpdate(bytes, key ?? PublicKey.Value, preview: true).appended.Length;

    static ReviewedDefinitions ReadUpdate(byte[] bytes, byte[] key, bool preview)
    {
        if (bytes.Length > MaxBytes)
            throw new InvalidDataException("Map update exceeds size limit");
        var file = JsonSerializer.Deserialize<UpdateFile>(bytes, Options);
        if (file is not { SchemaVersion: 2 })
            throw new InvalidDataException("Invalid map update");
        var root = Root(file.Base, key);
        var raw = Verify(file.Grant, key);
        var grant = JsonSerializer.Deserialize<Grant>(raw, Options);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using var grantDoc = JsonDocument.Parse(raw);
        if (
            grant is not { PublicKey.Length: > 0, Families.Length: > 0 }
            || grant.BaseSha256 != root.digest.ToLowerInvariant()
            || grant.PublicKey.SequenceEqual(key)
            || grant.NotBefore <= 0
            || grant.NotBefore > now
            || grant.Families.Distinct().Count() != grant.Families.Length
            || grant.Families.Except(Allowed).Any()
        )
            throw new InvalidDataException("Invalid map publisher authorization");
        if (preview)
        {
            if (
                grant
                    is not {
                        Purpose: "lobbywatch.map-additions.preview.v1",
                        MaxAdditions: >= 1 and <= 64,
                        Expires: long end
                    }
                || end <= now
                || end - grant.NotBefore > 90 * 86400
            )
                throw new InvalidDataException("Invalid or expired preview authorization");
        }
        else if (
            grant.Purpose != "lobbywatch.map-additions.live.v2"
            || grantDoc.RootElement.EnumerateObject().Count() != 5
            || grant.Expires != null
            || grant.MaxAdditions != null
        )
            throw new InvalidDataException("Expected a permanent, root-signed map publisher authorization");
        var body = Verify(file.Update, grant.PublicKey);
        var proposal = JsonSerializer.Deserialize<Proposal>(body, Options);
        if (
            proposal is not { Purpose: "lobbywatch.map-additions.v1", Additions: not null }
            || proposal.GrantSha256 != Convert.ToHexStringLower(SHA256.HashData(raw))
            || (preview && proposal.Additions.Length > grant.MaxAdditions)
            || proposal.Additions.Length + root.byHash.Count > 20000
            || root.Revision + proposal.Additions.Length > int.MaxValue
        )
            throw new InvalidDataException("Invalid map publisher proposal");
        if (proposal.Additions.Length == 0)
            return root;
        var result = new ReviewedDefinitions(
            new(1, (int)root.Revision + proposal.Additions.Length, [.. root.Entries, .. proposal.Additions]),
            body,
            root,
            proposal.Additions
        );
        var priorByFamily = root
            .Entries.Where(e => e.Classification == "trusted_release")
            .GroupBy(e => e.Family)
            .ToDictionary(g => g.Key, g => g.ToList());
        var hashes = root.Entries.Select(e => e.Sha1).ToHashSet();
        var names = root.Entries.Select(e => (e.Family, e.Name.ToUpperInvariant())).ToHashSet();
        var versions = root.Entries.Select(e => (e.Family, e.Version.ToUpperInvariant())).ToHashSet();
        foreach (var item in proposal.Additions)
        {
            if (
                item.Classification != "trusted_release"
                || item.LatestCheckedUtc != null
                || item.Notes != ""
                || !grant.Families.Contains(item.Family)
                || !priorByFamily.TryGetValue(item.Family, out var prior)
                || prior.Any(e => e.Publisher != item.Publisher)
                || !hashes.Add(item.Sha1)
                || !names.Add((item.Family, item.Name.ToUpperInvariant()))
                || !versions.Add((item.Family, item.Version.ToUpperInvariant()))
                || !ValidRelease(item, prior)
                || !root.ValidAutomaticMetadata(item)
            )
                throw new InvalidDataException("Unauthorized release or conflicting map identity");
        }
        return result;
    }

    bool ValidAutomaticMetadata(ReviewedMap item)
    {
        if (item.SeriesId == null)
            return true;
        if (
            SeriesFor(item)?.UpdateMode != "automatic"
            || (item.ReleasedOn != null) != (item.Family is "Legion TD" or "DBZ Tribute Reforged")
        )
            return false;
        return item.Family switch
        {
            "DBZ Tribute Elite" or "Battle Tanks" => item.Edition == "Standard",
            "Legion TD" => item.Edition == "Battle.net",
            "YouTD" => item.Edition == (item.Name.Contains("_R") ? "Reforged" : "Classic")
                && item.Tileset != null
                && item.Version.EndsWith($"({item.Tileset})", StringComparison.Ordinal),
            _ => item.Edition == null,
        };
    }

    static bool ValidRelease(ReviewedMap item, List<ReviewedMap> prior)
    {
        string v = item.Version;
        bool MatchesVersion(string pattern) => Regex.IsMatch(v, @"\A" + pattern + @"\z", RegexOptions.CultureInvariant);
        if (item.Family is "Legion TD" or "DBZ Tribute Reforged")
        {
            bool legion = item.Family == "Legion TD";
            var repo = legion ? GitHubPublisher.Legion : GitHubPublisher.Reforged;
            string prefix = repo.Page + "/";
            string tag = item.Source.Split('/')[^1];
            if (
                item.Source != prefix + "tag/" + tag
                || item.DownloadUrl != prefix + "download/" + tag + "/" + item.Name
            )
                return false;
            return legion
                ? MatchesVersion(@"[0-9]{1,3}\.[0-9]{1,3}[a-z]?(?:-(?:beta|hf)[0-9]{0,3})?")
                    && (tag == "v" + v || tag == "v" + v + "-bnet")
                    && item.Name == $"Legion_TD_{v}_Team_OZE.w3x"
                : repo.VersionFor(tag, item.Name) == v;
        }
        if (item.Family == "YouTD")
        {
            static Match Parse(string name) =>
                Regex.Match(
                    name,
                    @"\AYouTD_v(?<number>[1-9][0-9]{0,2}\.(?:0|[1-9][0-9]{0,2}))(?:(?:_R(?<build>[1-9][0-9]{0,2})_(?<tile>[a-z]+))|(?<letter>[a-z])_(?<tile>[a-z]+)_f)\.w3x\z"
                );
            var map = Parse(item.Name);
            if (
                !map.Success
                || item.Source != "https://youtd.co/"
                || item.DownloadUrl != $"https://assets.youtd.co/youtd/assets/d/{item.Sha256[..16]}/{item.Name}"
            )
                return false;
            string tile = map.Groups["tile"].Value;
            bool reforged = map.Groups["build"].Success;
            string suffix = reforged ? " R" + map.Groups["build"].Value : map.Groups["letter"].Value;
            if (v != $"{map.Groups["number"].Value}{suffix} ({char.ToUpperInvariant(tile[0])}{tile[1..]})")
                return false;
            static (Version, int) Rank(Match m) =>
                (
                    Version.Parse(m.Groups["number"].Value),
                    m.Groups["build"].Success ? int.Parse(m.Groups["build"].Value) : m.Groups["letter"].Value[0]
                );
            var earlier = prior
                .Select(e => Parse(e.Name))
                .Where(m => m.Success && m.Groups["tile"].Value == tile && m.Groups["build"].Success == reforged)
                .ToList();
            return earlier.Count != 0 && earlier.All(m => Rank(m).CompareTo(Rank(map)) < 0);
        }
        if (item.DownloadUrl != null)
            return false;
        bool valid = item.Family switch
        {
            "Battle Tanks" => item.Source == ""
                && MatchesVersion(@"[1-9][0-9]{0,2}\.(?:0|[1-9][0-9]{0,2})[a-z]?")
                && item.Name == $"Battle_Tanks_{v}.w3x",
            "Tower Survivors" => item.Source == "https://www.hiveworkshop.com/threads/tower-survivors.353429/"
                && MatchesVersion(@"[0-9]{1,3}(?:\.[0-9]{1,3}){1,3}")
                && item.Name == $"TowerSurvivorsv{v}.w3x",
            "DBZ Tribute Elite" => item.Source == ""
                && MatchesVersion(@"[0-9]{1,3}\.[0-9]{1,3}[a-z]{0,2}")
                && new[] { "", "_p", "_slk" }.Any(s => item.Name == $"DBZ_Tribute_Elite_v{v}{s}.w3x"),
            _ => false,
        };
        if (!valid)
            return false;
        var priorVersions = prior
            .Select(e => e.Version)
            .Where(s => Regex.IsMatch(s, @"\A[0-9]{1,3}(?:\.[0-9]{1,3}){1,3}[a-z]{0,2}\z"))
            .ToList();
        static (Version, string) Order(string tag)
        {
            string number = tag.TrimEnd("abcdefghijklmnopqrstuvwxyz".ToCharArray());
            return (Version.Parse(number), tag[number.Length..]);
        }
        var next = Order(v);
        return priorVersions.Count != 0
            && priorVersions
                .Select(Order)
                .All(old =>
                    next.Item1 > old.Item1
                    || next.Item1 == old.Item1 && string.CompareOrdinal(next.Item2, old.Item2) > 0
                );
    }

    public ReviewedDefinitions Accept(ReviewedDefinitions next)
    {
        // A new Windows root can also revoke the previous grant. On the same
        // root every previously accepted addition must remain byte-for-byte equivalent.
        if (next.RootRevision > RootRevision)
            return next;
        if (
            next.RootRevision < RootRevision
            || (next.anchor ?? next).digest != (anchor ?? this).digest
            || !next.appended.Take(appended.Length).SequenceEqual(appended)
        )
            throw new InvalidDataException("Map definitions rollback or release replacement");
        if (next.Revision < Revision || next.Revision == Revision && next.digest != digest)
            throw new InvalidDataException("Map definitions revision went backwards or changed without a new revision");
        return next.Revision == Revision ? this : next;
    }
}
