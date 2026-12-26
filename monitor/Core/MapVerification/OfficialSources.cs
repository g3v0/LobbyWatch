using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LobbyWatch;

// A signed series can describe its contacts. Only this compiled list grants an
// API endpoint authority to supply publisher hashes. Each cache belongs to one repo.
internal sealed record GitHubPublisher(string Id, string Family, string Publisher, string Repository, string CacheName)
{
    internal static readonly GitHubPublisher Legion = new(
        MapCatalogs.Legion,
        "Legion TD",
        "Team OZE",
        "team-oze/Legion-TD",
        "official-sources.json"
    );
    internal static readonly GitHubPublisher Reforged = new(
        MapCatalogs.Reforged,
        "DBZ Tribute Reforged",
        "DBZ Tribute Reforged",
        "dbz-tribute-reforged/dbz-tribute-reforged",
        "dbz-tribute-reforged-sources.json"
    );
    internal static readonly GitHubPublisher[] All = [Legion, Reforged];
    internal string Page { get; } = $"https://github.com/{Repository}/releases";

    internal string Api(int page) => $"https://api.github.com/repos/{Repository}/releases?per_page=100&page={page}";

    internal static GitHubPublisher? ForSource(string source) =>
        All.FirstOrDefault(p => source == p.Page || source.StartsWith(p.Page + "/", StringComparison.Ordinal));

    internal string? VersionFor(string tag, string name)
    {
        if (this == Legion)
            return tag;
        var match = Regex.Match(
            tag,
            @"\A(?:version-|v)([0-9]{1,3}\.[0-9]{1,3}[a-z]{0,2})\z",
            RegexOptions.CultureInvariant
        );
        string version = match.Groups[1].Value;
        return match.Success && name == $"Tribute_Reforged_{version}.w3x" ? version : null;
    }
}

/// <summary><paramref name="Superseded"/>: an upload the publisher has since replaced under the same name and tag.</summary>
public record OfficialRelease(
    string Name,
    string Version,
    string Sha256,
    string Source,
    string AssetUrl,
    long AssetId,
    DateTime UpdatedUtc,
    bool Prerelease,
    bool Superseded = false
)
{
    [JsonIgnore]
    internal ReviewedMap? Definition { get; init; }

    [JsonIgnore]
    internal GitHubPublisher? Repository => GitHubPublisher.ForSource(Source);

    [JsonIgnore]
    internal string Family => Definition?.Family ?? Repository?.Family ?? Replays.LegionReplayMaps.Family;

    [JsonIgnore]
    internal bool Comparable =>
        Definition != null
        || Repository == GitHubPublisher.Reforged
        || Replays.LegionReplayMaps.VersionFromFileName(Name) != null;

    // A repository may include auxiliary maps. Their exact hashes and names remain
    // useful, but they cannot establish the main series' latest published version.
    [JsonIgnore]
    internal bool SeriesRelease => Repository == null || Comparable;

    [JsonIgnore]
    public string Publisher => Definition?.Publisher ?? Repository?.Publisher ?? "";
    public DateTime? PublishedUtc { get; init; }
}

public record OfficialSnapshot(DateTime CheckedUtc, List<OfficialRelease> Releases)
{
    // Historical evidence only. Never include these in offers, trust or latest-version checks.
    public List<OfficialRelease> Withdrawn { get; init; } = [];

    // Each file still stores one CheckedUtc and one repository. The in-memory
    // aggregate retains the Legion timestamp for existing callers and old caches.
    [JsonIgnore]
    internal IReadOnlyDictionary<string, DateTime> ChecksByFamily { get; init; } = new Dictionary<string, DateTime>();

    public DateTime CheckedFor(string family) =>
        family == "Legion TD" ? CheckedUtc : ChecksByFamily.GetValueOrDefault(family);

    internal IEnumerable<OfficialRelease> DirectFor(GitHubPublisher repo) => Releases.Where(r => r.Repository == repo);

    // A version-only announcement of the very same signed asset adds no second
    // possible identity. Different assets and changed hashes stay independent.
    internal bool Covered(OfficialRelease release) =>
        release.Sha256.Length == 0
        && Definitions?.Releases.Any(r =>
            r.Name == release.Name && r.AssetUrl == release.AssetUrl && r.Source == release.Source
        ) == true;

    [JsonIgnore]
    internal ReviewedDefinitions? Definitions { get; init; }

    [JsonIgnore]
    public IEnumerable<OfficialRelease> AllReleases =>
        Releases.Where(r => !Covered(r)).Concat(Definitions?.Releases ?? []);

    [JsonIgnore]
    internal PublisherVersionCheck? TowerCheck { get; init; }

    public ReleaseStatus? OlderRelease(string sha256) => PublisherVersionClaim.Older(this, sha256);

    public string? CurrentRelease(string sha256) => PublisherVersionClaim.Current(this, sha256);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        OfficialSnapshot,
        List<PublisherVersionCheck>
    > Checks = new();

    [JsonIgnore]
    internal List<PublisherVersionCheck> VersionChecks => Checks.GetValue(this, snapshot =>
        {
            var checks = snapshot.Definitions?.VersionChecks.ToList() ?? [];
            foreach (var repo in GitHubPublisher.All)
                if (PublisherVersionClaim.Latest(snapshot, repo) is { } latest)
                    checks.Add(latest);
            if (snapshot.TowerCheck != null)
                checks.Add(snapshot.TowerCheck);
            return checks;
        });

    // A time transition must invalidate a cached verdict even if no HTTP response arrived.
    public long VersionCheckEpoch(DateTime now)
    {
        long epoch = 0;
        foreach (var check in VersionChecks)
        {
            if (check.CheckedUtc <= now)
                epoch = Math.Max(epoch, check.CheckedUtc.Ticks);
            if (now > check.CheckedUtc && now - check.CheckedUtc > PublisherVersionClaim.Window)
                epoch = Math.Max(epoch, (check.CheckedUtc + PublisherVersionClaim.Window).Ticks + 1);
        }
        foreach (var read in ChecksByFamily.Values)
            if (read != default && now - read >= TimeSpan.FromHours(24))
                epoch = Math.Max(epoch, read.AddHours(24).Ticks);
        return epoch;
    }

    public List<string> Identities(List<string> local, string sha1)
    {
        var hashes = new List<string>(local);
        if (Definitions != null)
            hashes.AddRange(Definitions.Hashes(sha1));
        if (Replays.LegionReplayMaps.Find(sha1) is { Sha256.Length: 64 } pinned)
            hashes.Add(pinned.Sha256);
        return hashes.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>What a publisher comparison found. Callers decide on this, never on the status text.</summary>
public enum SourceKind
{
    None,
    Exact,
    NameDifferentHash,
    NameNoDigest,
    ManualOnly,
    Unavailable,
    ReviewedCheat,
    UnofficialVariant,
    UnpublishedVersion,
}

public record SourceMatch(string Status, string Detail, string? Source = null)
{
    public string ReleaseName { get; init; } = "";
    public string ReleaseFamily { get; init; } = "";
    public OfficialRelease? Release { get; init; }
    public SourceKind Kind { get; init; }
}

// Authority is assigned to a specific publisher/repository, never to a filename or an arbitrary mirror.
public sealed partial class OfficialSources : IDisposable
{
    public const string LegionPage = "https://github.com/team-oze/Legion-TD/releases";
    public const string TowerPage = "https://www.hiveworkshop.com/threads/tower-survivors.353429/";
    internal const string DefaultDefinitionsUrl =
        "https://raw.githubusercontent.com/g3v0/lobbywatch-definitions/main/definitions/bundled.json";
    const string DefinitionsApiUrl =
        "https://api.github.com/repos/g3v0/lobbywatch-definitions/contents/definitions/bundled.json?ref=main";

    public static string PublisherLabel(string source, string? publisher = null)
    {
        if (GitHubPublisher.ForSource(source) is { } repo)
            return repo.Publisher + " (GitHub)";
        if (!string.IsNullOrWhiteSpace(publisher))
            return publisher;
        return source.Length > 0 ? source : "Publisher";
    }

    internal sealed class Feed(GitHubPublisher repo, string directory)
    {
        internal GitHubPublisher Repo => repo;
        internal string Cache { get; } = Path.Combine(directory, repo.CacheName);
        internal OfficialSnapshot List { get; set; } = new(default, []);
        internal bool Enabled { get; set; } = true;
        internal DateTime RetryAfter { get; set; }
        internal string Error { get; set; } = "";
        internal CheckSchedule Schedule { get; set; } = CheckSchedule.GitHub;
        internal DateTime? Next => Enabled ? Schedule.Next(List.CheckedUtc, RetryAfter) : null;
        internal bool Due => DateTime.UtcNow >= Next;
    }

    readonly Feed[] feeds;
    internal IEnumerable<Feed> Publishers => feeds;
    readonly string definitionsCache;
    readonly string towerCache;
    readonly Uri? defaultEndpoint;
    Uri? definitionsEndpoint;
    readonly byte[]? verificationKey;
    readonly HttpClient client;
    readonly bool ownsClient;
    readonly SemaphoreSlim gate = new(1);
    DateTime definitionsRetry;
    internal CheckSchedule SignedSchedule { get; set; } = CheckSchedule.Signed;
    internal DateTime? NextDefinitionsCheck =>
        signedEnabled && definitionsEndpoint != null
            ? SignedSchedule.Next(DefinitionsCheckedUtc, definitionsRetry)
            : null;
    string definitionsError = "";

    // Keep the authenticated cache intact when a source is disabled. Only Snapshot
    // participates in verification, release offers and publisher freshness checks.
    internal OfficialSnapshot Available { get; private set; } = new(DateTime.MinValue, []);
    public OfficialSnapshot Snapshot { get; private set; } = null!;
    bool signedEnabled = true;
    internal DateTime DefinitionsCheckedUtc { get; private set; }
    internal string DefinitionsUrl => definitionsEndpoint?.AbsoluteUri ?? "";
    internal string DefinitionsError => definitionsError;
    public long DefinitionsRevision => Available.Definitions?.Revision ?? 0;
    public string LastError =>
        string.Join(
            " ",
            feeds
                .Where(f => f.Enabled && f.Error != "")
                .Select(f => f.Repo.Family + " · " + f.Error)
                .Append(signedEnabled ? definitionsError : "")
                .Where(s => s.Length > 0)
        );
    public bool NeedsRefresh => feeds.Any(f => f.Due) || DateTime.UtcNow >= NextDefinitionsCheck;

    internal void Configure(bool legion, bool signed, string address, IReadOnlySet<string>? disabled = null)
    {
        var endpoint = address.Length == 0 ? defaultEndpoint : new Uri(address);
        if (definitionsEndpoint != endpoint)
        {
            definitionsEndpoint = endpoint;
            definitionsRetry = DefinitionsCheckedUtc = default;
            definitionsError = "";
        }
        bool changed = signed != signedEnabled;
        foreach (var feed in feeds)
        {
            bool enabled = feed.Repo == GitHubPublisher.Legion ? legion : disabled?.Contains(feed.Repo.Id) != true;
            changed |= feed.Enabled != enabled;
            feed.Enabled = enabled;
        }
        signedEnabled = signed;
        if (changed)
            Activate(Available);
    }

    void Activate(OfficialSnapshot available)
    {
        OfficialSnapshot Combine(bool active)
        {
            var selected = feeds.Where(f => !active || f.Enabled).ToArray();
            var times = selected.ToDictionary(f => f.Repo.Family, f => f.List.CheckedUtc);
            return new(times.GetValueOrDefault("Legion TD"), selected.SelectMany(f => f.List.Releases).ToList())
            {
                ChecksByFamily = times,
                Withdrawn = selected.SelectMany(f => f.List.Withdrawn).ToList(),
                Definitions = !active || signedEnabled ? available.Definitions : null,
                TowerCheck = available.TowerCheck,
            };
        }
        Available = Combine(false);
        Snapshot = signedEnabled && feeds.All(f => f.Enabled) ? Available : Combine(true);
    }

    public OfficialSources(string state, HttpClient? client = null)
        : this(
            state,
            client,
            DefinitionsEndpoint(
                PortableUpdates.ConfigurationFolder,
                Environment.GetEnvironmentVariable("LOBBYWATCH_DEFINITIONS_URL")
            ),
            ReviewedDefinitions.Bundled.Value,
            null
        ) { }

    internal static string DefinitionsEndpoint(string folder, string? environment)
    {
        if (!string.IsNullOrWhiteSpace(environment))
            return environment.Trim();
        string path = Path.Combine(folder, "definitions-url.txt");
        try
        {
            using var file = StoredFile.OpenReadIfPresent(path);
            if (file == null)
                return DefaultDefinitionsUrl;
            if (file.Length > 4096)
                return "invalid";
            using var reader = new StreamReader(file);
            string address = reader.ReadToEnd().Trim();
            return address.Length == 0 ? DefaultDefinitionsUrl : address;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "invalid";
        }
    }

    internal OfficialSources(
        string state,
        HttpClient? client,
        string? endpoint,
        ReviewedDefinitions seed,
        byte[]? verificationKey
    )
    {
        feeds = GitHubPublisher.All.Select(repo => new Feed(repo, state)).ToArray();
        towerCache = Path.Combine(state, "tower-source-check.json");
        definitionsCache = Path.Combine(state, "reviewed-definitions.json");
        this.verificationKey = verificationKey;
        if (!string.IsNullOrEmpty(endpoint))
        {
            if (ReviewedDefinitions.Https(endpoint))
                defaultEndpoint = definitionsEndpoint = new Uri(endpoint);
            else
                definitionsError = "The map definitions address must be an HTTPS URL.";
        }
        ownsClient = client == null;
        this.client = client
            ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(25),
            };
        if (ownsClient)
            this.client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "LobbyWatch/" + typeof(OfficialSources).Assembly.GetName().Version!.ToString(3)
            );
        foreach (var feed in feeds)
        {
            try
            {
                using var file = StoredFile.OpenReadIfPresent(feed.Cache);
                if (file == null)
                    continue;
                if (file.Length > 16 * 1024 * 1024)
                    throw new InvalidDataException("Source cache exceeds size limit");
                var saved = JsonSerializer.Deserialize<OfficialSnapshot>(file, Json.Options);
                ValidateSnapshot(saved, feed.Repo);
                feed.List = saved!;
            }
            catch (Exception e)
                when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                feed.Error = "Saved source data could not be loaded. The original file was preserved.";
            }
        }
        try
        {
            using var savedTower = StoredFile.OpenReadIfPresent(towerCache);
            if (
                savedTower is { Length: > 0 and <= 4096 }
                && JsonSerializer.Deserialize<PublisherVersionCheck>(savedTower, Json.Options)
                    is { Family: "Tower Survivors", Source: TowerPage, Latest: { Length: > 0 and <= 40 } version } saved
                && saved.CheckedUtc.Kind == DateTimeKind.Utc
                && saved.CheckedUtc != default
                && saved.CheckedUtc <= DateTime.UtcNow
                && PublisherVersionClaim.TowerFileVersion("TowerSurvivorsv" + version + ".w3x") == version
            )
            {
                TowerLastSuccess = saved.CheckedUtc;
                if (PublisherVersionClaim.Recent(saved.CheckedUtc, DateTime.UtcNow))
                    Available = Available with { TowerCheck = saved };
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        { /* An unreadable Tower check supplies no latest-version evidence. */
        }
        try
        {
            if (File.Exists(definitionsCache))
            {
                var saved = ReadSavedDefinitions();
                // An app upgrade can ship a newer signed root than the verified
                // disk cache. Leave the first online check due in that case.
                if (saved.RootRevision >= seed.RootRevision)
                {
                    seed = seed.Accept(saved);
                    DateTime checkedAt = File.GetLastWriteTimeUtc(definitionsCache);
                    if (checkedAt <= DateTime.UtcNow)
                    {
                        DefinitionsCheckedUtc = checkedAt;
                    }
                }
            }
        }
        catch (Exception e) when (DefinitionReadError(e))
        {
            definitionsError = "Saved definitions could not be verified. Using the bundled definitions.";
        }
        Activate(Available with { Definitions = seed });
    }

    static bool DefinitionReadError(Exception e) =>
        e
            is IOException
                or JsonException
                or InvalidDataException
                or UnauthorizedAccessException
                or CryptographicException;

    ReviewedDefinitions ReadSavedDefinitions()
    {
        using var file = File.OpenRead(definitionsCache);
        if (file.Length > ReviewedDefinitions.MaxBytes)
            throw new InvalidDataException("Map definitions exceed size limit");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return ReviewedDefinitions.Read(bytes, verificationKey);
    }

    static void ValidateSnapshot(OfficialSnapshot? saved, GitHubPublisher repo)
    {
        if (
            saved == null
            || saved.CheckedUtc == default
            || saved.CheckedUtc > DateTime.UtcNow.AddMinutes(5)
            || saved.Releases == null
            || saved.Releases.Count > 20000
            || saved.Withdrawn is not { Count: <= 2000 }
        )
            throw new InvalidDataException("Invalid official source cache");
        foreach (var release in saved.Releases.Concat(saved.Withdrawn))
            if (
                release == null
                || string.IsNullOrWhiteSpace(release.Name)
                || release.Name.Length > 512
                || !PathPolicy.IsMap(release.Name)
                || string.IsNullOrWhiteSpace(release.Version)
                || release.Sha256 == null
                || (
                    release.Sha256.Length != 0
                    && (release.Sha256.Length != 64 || !release.Sha256.All(char.IsAsciiHexDigit))
                )
                || release.Source?.StartsWith(repo.Page + "/tag/", StringComparison.Ordinal) != true
                || release.AssetUrl?.StartsWith(repo.Page + "/download/", StringComparison.Ordinal) != true
                || !ValidAsset(repo, release)
            )
                throw new InvalidDataException("Invalid publisher identity in source cache");
    }

    static bool ValidAsset(GitHubPublisher repo, OfficialRelease release)
    {
        string tag = release.Source[(repo.Page.Length + 5)..];
        if (
            tag.Length is 0 or > 192
            || tag is "." or ".."
            || tag.IndexOfAny(['/', '\\', '?', '#']) >= 0
            || release.Name != Path.GetFileName(release.Name)
            || release.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
        )
            return false;
        // Legacy Team OZE caches can have different display versions and asset names.
        if (repo == GitHubPublisher.Legion)
            return true;
        return repo.VersionFor(tag, release.Name) == release.Version
            && release.AssetUrl == repo.Page + "/download/" + tag + "/" + release.Name;
    }

    public void Dispose()
    {
        // The semaphore may still be released by a cancelled refresh. It owns no
        // native handle; leave its managed lifetime to the GC.
        if (ownsClient)
            client.Dispose();
    }

    public static List<OfficialRelease> ParseLegion(string json) => ParsePage(GitHubPublisher.Legion, json).Releases;

    static (List<OfficialRelease> Releases, int PageCount) ParsePage(GitHubPublisher repo, string json)
    {
        using var document = JsonDocument.Parse(json);
        var releases = new List<OfficialRelease>();
        int pageCount = 0;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            pageCount++;
            if (release.GetProperty("draft").GetBoolean())
                continue;
            string page = release.GetProperty("html_url").GetString()!;
            string tag = release.GetProperty("tag_name").GetString()!;
            if (string.IsNullOrWhiteSpace(tag) || page != repo.Page + "/tag/" + tag)
                throw new InvalidDataException("Release is outside the configured publisher");
            bool prerelease = release.GetProperty("prerelease").GetBoolean();
            // Reforged's pre-1.0 development archives include _beta files, dated
            // builds and even "dont_download" assets. They aren't release tags.
            // Count them for pagination, but never use them as publisher identities.
            if (
                repo == GitHubPublisher.Reforged
                && prerelease
                && (
                    tag.StartsWith("version-0.", StringComparison.Ordinal)
                    || Regex.IsMatch(tag, @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}-[a-f0-9]+(?:-manual)?\z")
                )
            )
                continue;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString()!;
                if (!PathPolicy.IsMap(name))
                    continue;
                string url = asset.GetProperty("browser_download_url").GetString()!;
                if (!url.StartsWith(repo.Page + "/download/", StringComparison.Ordinal))
                    throw new InvalidDataException("Asset is outside the configured publisher");
                string digest = asset.TryGetProperty("digest", out var value) ? value.GetString() ?? "" : "";
                string hash = Regex.IsMatch(digest, "^sha256:[a-fA-F0-9]{64}$") ? digest[7..].ToLowerInvariant() : "";
                string version = repo.VersionFor(tag, name)
                    ?? throw new InvalidDataException($"The map filename “{name}” and release tag “{tag}” disagree.");
                releases.Add(
                    new(
                        name,
                        version,
                        hash,
                        page,
                        url,
                        asset.GetProperty("id").GetInt64(),
                        asset.GetProperty("updated_at").GetDateTime().ToUniversalTime(),
                        prerelease
                    )
                    {
                        PublishedUtc =
                            release.TryGetProperty("published_at", out var date)
                            && date.ValueKind == JsonValueKind.String
                            && date.TryGetDateTimeOffset(out var published)
                                ? published.UtcDateTime
                                : null,
                    }
                );
            }
        }
        return (releases, pageCount);
    }

    async Task<string> GetText(string url, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        token = deadline.Token;
        using var response = await client
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[65536];
        int count;
        while ((count = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > 4_000_000)
                throw new IOException("Source response exceeds size limit");
            output.Write(buffer, 0, count);
        }
        return System.Text.Encoding.UTF8.GetString(output.ToArray());
    }

    public Task Refresh(bool force, CancellationToken token) => RefreshSelected(force, token, null);

    internal async Task RefreshSelected(bool force, CancellationToken token, string? id)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Exception? firstFailure = null;
            foreach (var feed in feeds)
            {
                token.ThrowIfCancellationRequested();
                if (
                    !feed.Enabled
                    || id != null && id != MapCatalogs.PublisherLists && id != feed.Repo.Id
                    || !force && !feed.Due
                )
                    continue;
                try
                {
                    await RefreshPublisher(feed, token).ConfigureAwait(false);
                }
                catch (Exception e) when (!token.IsCancellationRequested && feed.Error.Length > 0)
                {
                    firstFailure ??= e;
                }
            }
            token.ThrowIfCancellationRequested();
            if (
                id is null or MapCatalogs.Signed
                && signedEnabled
                && definitionsEndpoint != null
                && (force || DateTime.UtcNow >= NextDefinitionsCheck)
            )
                await RefreshDefinitions(token).ConfigureAwait(false);
            if (firstFailure != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(firstFailure);
        }
        finally
        {
            gate.Release();
        }
    }

    async Task RefreshPublisher(Feed feed, CancellationToken token)
    {
        try
        {
            feed.RetryAfter = DateTime.UtcNow.AddMinutes(5);
            var releases = new List<OfficialRelease>();
            bool finished = false;
            for (int page = 1; page <= 10; page++)
            {
                string body = await GetText(feed.Repo.Api(page), token).ConfigureAwait(false);
                var (pageReleases, pageCount) = ParsePage(feed.Repo, body);
                releases.AddRange(pageReleases);
                if (pageCount < 100)
                {
                    finished = true;
                    break;
                }
            }
            if (!finished)
                throw new IOException(
                    "Official release list exceeds pagination limit; no partial catalog was accepted"
                );
            var next = UpdatedList(feed.List, releases, DateTime.UtcNow);
            ValidateSnapshot(next, feed.Repo);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json.Options);
            if (bytes.Length > 16 * 1024 * 1024)
                throw new InvalidDataException("Source cache exceeds size limit");
            await StoredFile.ReplaceAsync(feed.Cache, bytes, token).ConfigureAwait(false);
            feed.List = next;
            Activate(Available);
            feed.Error = "";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            feed.Error = "Official source request timed out";
            throw new TimeoutException(feed.Error);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            feed.Error = e.Message;
            throw;
        }
    }

    internal async Task<byte[]> DownloadCatalog(Uri address, CancellationToken token, bool signedFeed = false)
    {
        bool viaApi = false;
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (viaApi)
                request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
            using var response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            // Raw GitHub can exhaust its backend connections while the Contents API still works.
            // Only switch on the first response from the built-in feed, before reading any bytes.
            if (
                signedFeed
                && redirect == 0
                && address.AbsoluteUri == DefaultDefinitionsUrl
                && (int)response.StatusCode is 408 or 500 or 502 or 503 or 504
            )
            {
                address = new Uri(DefinitionsApiUrl);
                viaApi = true;
                continue;
            }
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (
                    !signedFeed
                    || viaApi
                    || response.Headers.Location == null
                    || !Uri.TryCreate(address, response.Headers.Location, out var next)
                    || !ReviewedDefinitions.Https(next.AbsoluteUri)
                )
                    throw new InvalidDataException("Invalid map definitions redirect");
                address = next;
                continue;
            }
            response.EnsureSuccessStatusCode();
            // Buffer up to the same bound even if Content-Length is missing or incorrect.
            await response.Content.LoadIntoBufferAsync(ReviewedDefinitions.MaxBytes, token).ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
        throw new InvalidDataException("Too many map definitions redirects");
    }

    async Task RefreshDefinitions(CancellationToken token)
    {
        definitionsRetry = DateTime.UtcNow.AddMinutes(5);
        try
        {
            // ResponseHeadersRead does not apply HttpClient.Timeout to the subsequent body read.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            byte[] bytes = await DownloadCatalog(definitionsEndpoint!, timeout.Token, signedFeed: true)
                .ConfigureAwait(false);
            var received = ReviewedDefinitions.Read(bytes, verificationKey);
            var current = Available.Definitions!;
            current.Accept(received);
            Directory.CreateDirectory(Path.GetDirectoryName(definitionsCache)!);
            using var writer = new FileStream(
                definitionsCache + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None
            );
            if (File.Exists(definitionsCache))
            {
                ReviewedDefinitions? saved = null;
                try
                {
                    saved = ReadSavedDefinitions();
                }
                catch (Exception e) when (e is InvalidDataException or JsonException or CryptographicException)
                { /* A verified download can repair a malformed cache. */
                }
                if (
                    saved != null
                    && (
                        saved.RootRevision > current.RootRevision
                        || saved.RootRevision == current.RootRevision && saved.Revision >= current.Revision
                    )
                )
                {
                    current = current.Accept(saved);
                    if (!ReferenceEquals(current, Available.Definitions))
                        Activate(Available with { Definitions = current });
                }
            }
            var next = current.Accept(received);
            await StoredFile.ReplaceAsync(definitionsCache, bytes, timeout.Token).ConfigureAwait(false);
            if (!ReferenceEquals(next, Available.Definitions))
                Activate(Available with { Definitions = next });
            DefinitionsCheckedUtc = DateTime.UtcNow;
            definitionsRetry = default;
            definitionsError = "";
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            definitionsError = "Map definitions request timed out";
            throw new TimeoutException(definitionsError);
        }
        catch (JsonException e)
        {
            definitionsError =
                $"LobbyWatch couldn't read the feed format. Keeping revision {DefinitionsRevision}. "
                + "Check for a newer version of LobbyWatch or check the signed feed address.";
            throw new InvalidDataException(definitionsError, e);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            definitionsError = "Map definitions: " + e.Message;
            throw;
        }
    }

    /// <summary>
    /// A publisher can replace a release file under the same name and tag (Legion TD
    /// 11.4c hf9 on 2026-11-16). The list then shows only the new hash, and the earlier
    /// upload would read as a file that merely borrows the name. Remember it instead.
    /// </summary>
    internal static List<OfficialRelease> KeepReplaced(IEnumerable<OfficialRelease> before, List<OfficialRelease> now)
    {
        var replaced = before
            .Where(old =>
                old.Sha256.Length == 64
                && !now.Any(r => r.Sha256.Equals(old.Sha256, StringComparison.OrdinalIgnoreCase))
                && now.Any(r => r.Version == old.Version && r.Name.Equals(old.Name, StringComparison.OrdinalIgnoreCase))
            )
            .Select(old => old with { Superseded = true });
        return [.. now, .. replaced.Take(200)];
    }

    internal static OfficialSnapshot UpdatedList(OfficialSnapshot prior, List<OfficialRelease> releases, DateTime now)
    {
        var current = KeepReplaced(prior.Releases, releases);
        var hashes = current.Select(r => r.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = prior
            .Releases.Concat(prior.Withdrawn)
            .Where(r => r.Sha256.Length == 64 && !hashes.Contains(r.Sha256))
            .DistinctBy(r => r.Sha256, StringComparer.OrdinalIgnoreCase)
            .Take(2000)
            .ToList();
        return new(now, current) { Withdrawn = removed };
    }

    public static bool Fresh(OfficialSnapshot snapshot, DateTime now, string family = "Legion TD") =>
        now >= snapshot.CheckedFor(family) && now - snapshot.CheckedFor(family) < TimeSpan.FromHours(24);

    /// <summary>The releases published under this file name, whatever "~N" Warcraft saved it with.</summary>
    internal static readonly OfficialRelease[] RecordedLegion = Replays
        .LegionReplayMaps.Supported.Select(p => new OfficialRelease(
            $"Legion_TD_{p.Version}_Team_OZE.w3x",
            "v" + p.Version,
            p.Sha256,
            LegionPage,
            "",
            0,
            default,
            false
        ))
        .ToArray();

    public static OfficialRelease[] Named(OfficialSnapshot snapshot, string name)
    {
        string stem = Path.GetFileNameWithoutExtension(MapFileNames.Released(name));
        var claims = new Dictionary<string, string?>();
        bool Claims(OfficialRelease release)
        {
            if (MapFileNames.SameRelease(release.Name, name))
                return true;
            if (!release.Comparable)
                return false;
            if (!claims.TryGetValue(release.Family, out var version))
                claims[release.Family] = version = PublisherVersionClaim.Claimed(release.Family, stem);
            return string.Equals(version, release.Version.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
        }
        var listed = snapshot.AllReleases.Where(Claims).ToArray();

        return listed.Length > 0 ? listed : RecordedLegion.Where(Claims).ToArray();
    }

    static string[] Words(string text) =>
        GameText.Plain(text).ToLowerInvariant().Split([' ', '_', '\t'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// The releases a map's own name (the name shown in the game, not its file name) claims to be.
    /// A release file is named after the map with "_" for spaces and the publisher's tag at the
    /// end, so the map name must give that name's words in order, at least through the version:
    /// "Legion TD 11.5-beta2" and "Legion TD 11.5-beta2 Team OZE" both claim
    /// Legion_TD_11.5-beta2_Team_OZE.w3x; "Legion TD" and "Legion TD 11.5-beta" do not.
    /// </summary>
    public static OfficialRelease[] NamedLike(OfficialSnapshot snapshot, string mapName)
    {
        mapName = PublisherVersionClaim.ComparisonText(mapName);
        var claimed = Words(mapName);
        if (claimed.Length == 0)
            return [];
        var claims = new Dictionary<string, string?>();
        return snapshot
            .AllReleases.Where(release =>
            {
                if (release.Comparable)
                {
                    if (!claims.TryGetValue(release.Family, out var version))
                        claims[release.Family] = version = PublisherVersionClaim.Claimed(release.Family, mapName);
                    if (string.Equals(version, release.Version.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                if (release.Definition != null || release.Repository == GitHubPublisher.Reforged)
                {
                    var family = Words(release.Family.Replace('-', ' '));
                    string reviewedVersion = release.Version.TrimStart('v', 'V');
                    return claimed.Length == family.Length + 1
                        && claimed.Take(family.Length).SequenceEqual(family)
                        && claimed[^1].TrimStart('v') == reviewedVersion.ToLowerInvariant();
                }
                var words = Words(Path.GetFileNameWithoutExtension(MapFileNames.Released(release.Name)));
                int versionIndex = Array.FindIndex(words, word => word.Any(char.IsAsciiDigit));
                return versionIndex >= 0
                    && claimed.Length > versionIndex
                    && claimed.Length <= words.Length
                    && words.Take(claimed.Length).SequenceEqual(claimed);
            })
            .ToArray();
    }

    /// <summary>
    /// What the publisher's list says about a file. A hash the publisher listed stays the
    /// publisher's however old the list is, so an exact match never depends on a refresh.
    /// A name with another hash is reported from the list as last read; a newer upload is
    /// picked up by the next publisher check.
    /// </summary>
    public static SourceMatch Match(OfficialSnapshot snapshot, string name, string hash, DateTime now)
    {
        // Check the claim before giving an official hash credit for a different release.

        var reviewed = snapshot.Definitions?.Find(hash);
        if (name.Length > 0 && Digests.IsHex(hash, 64) && reviewed?.Classification != "known_cheat")
        {
            var conflict = CheckReleaseName(snapshot, name, hash, now);
            if (conflict != null)
                return conflict;
        }
        if (reviewed != null)
            return ReviewedMatch(snapshot.Definitions!, reviewed);
        var exact = snapshot.Releases.FirstOrDefault(r =>
            r.Sha256.Length == 64 && r.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)
        );
        if (exact != null)
            return PublisherMatch(snapshot, exact);
        // Builds measured from the publisher's own files stay official when the release list no longer shows them.
        if (
            Replays.LegionReplayMaps.Supported.FirstOrDefault(p =>
                p.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)
            ) is
            { } pinned
        )
            return new(
                "Official release match",
                $"Exact SHA-256 match: Legion TD {pinned.Version}, as recorded in this version of LobbyWatch. "
                    + "The publisher's current list does not show this upload.",
                LegionPage
            )
            {
                Kind = SourceKind.Exact,
                ReleaseFamily = "Legion TD",
                ReleaseName = "Legion TD " + pinned.Version.TrimStart('v'),
            };
        if (
            name.Contains("TowerSurvivors", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Tower Survivors", StringComparison.OrdinalIgnoreCase)
        )
            return new(
                "Tower source · verification needed",
                "Compare the file with a copy from the publisher’s page. LobbyWatch has no published hash for it.",
                TowerPage
            )
            {
                Kind = SourceKind.ManualOnly,
            };
        return new("No official hash match", "The publisher list has no match for this hash.");
    }

    static SourceMatch? CheckReleaseName(OfficialSnapshot snapshot, string name, string hash, DateTime now)
    {
        var sameName = Named(snapshot, name);
        if (sameName.Length == 0)
        {
            var missing = PublisherVersionClaim.Unlisted(snapshot, now, name, "", hash);
            return missing == null ? null : UnlistedMatch(missing);
        }
        if (sameName.Any(r => r.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)))
            return null;

        var version = Replays.LegionReplayMaps.VersionFromFileName(name);
        bool olderUpload = Replays.LegionReplayMaps.Supported.Any(p =>
            p.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Version, version, StringComparison.OrdinalIgnoreCase)
        );
        if (olderUpload)
            return null;
        if (PublisherVersionClaim.PriorUpload(snapshot, hash, sameName) is { } prior)
            return new("Release unconfirmed", prior.Conclusion, prior.Source) { Kind = SourceKind.ManualOnly };
        if (sameName.Any(r => r.Sha256.Length != 64))
            return new(
                "Official hash unavailable",
                "The publisher lists this name without a SHA-256 to compare.",
                sameName[0].Source
            )
            {
                Kind = SourceKind.NameNoDigest,
            };
        return new(
            MapFlagText.Fraudulent,
            "The SHA-256 differs from every recorded upload of this release: "
                + string.Join(", ", sameName.Select(r => r.Sha256)),
            sameName[0].Source
        )
        {
            Kind = SourceKind.NameDifferentHash,
        };
    }

    static SourceMatch UnlistedMatch(OfficialNameCheck missing)
    {
        if (missing.Result == OfficialNameResult.CannotCompare)
            return new("Release unconfirmed", missing.Conclusion, missing.Source) { Kind = SourceKind.ManualOnly };
        if (missing.Status is { } status)
            return new(MapFlagText.Label(status.Flag), status.Detail, missing.Source) { Kind = SourceKind.ManualOnly };
        return new(MapFlagText.Fraudulent, missing.Conclusion, missing.Source)
        {
            Kind =
                missing.Result == OfficialNameResult.UnpublishedVersion
                    ? SourceKind.UnpublishedVersion
                    : SourceKind.NameDifferentHash,
        };
    }

    static SourceMatch ReviewedMatch(ReviewedDefinitions definitions, ReviewedMap reviewed)
    {
        if (reviewed.Classification == "unofficial_variant")
            return new(
                "Unofficial variant",
                reviewed.Notes.Length > 0
                    ? reviewed.Notes
                    : "This hash matches a reviewed unofficial variant. It does not verify a publisher release.",
                reviewed.Attribution
            )
            {
                Kind = SourceKind.UnofficialVariant,
                ReleaseName = reviewed.Name,
            };
        if (reviewed.Classification == "known_cheat")
            return new(
                "Known cheat",
                $"LobbyWatch reviewed this exact file. {reviewed.Notes}".TrimEnd(),
                reviewed.Attribution
            )
            {
                Kind = SourceKind.ReviewedCheat,
                ReleaseName = reviewed.Name,
            };
        return new(
            "Official release match",
            $"LobbyWatch matched the SHA-256 of the release from {reviewed.Publisher}.",
            reviewed.Attribution
        )
        {
            Kind = SourceKind.Exact,
            Release = definitions.Releases.First(r => r.Definition == reviewed),
            ReleaseFamily = reviewed.Family,
            ReleaseName = reviewed.Family + " " + reviewed.Version,
        };
    }

    static SourceMatch PublisherMatch(OfficialSnapshot snapshot, OfficialRelease exact)
    {
        var read = snapshot.CheckedFor(exact.Family);
        string age = read == default ? "" : $"Publisher list read {read:u}. ";
        string? version = Replays.LegionReplayMaps.VersionFromFileName(exact.Name);
        string family = exact.Comparable ? exact.Family : Path.GetFileNameWithoutExtension(exact.Name);
        return new(
            "Official release match",
            age
                + $"Exact SHA-256 match: {exact.Name} ({exact.Version})"
                + (exact.Superseded ? ", an upload the publisher has since replaced" : "")
                + ".",
            exact.Source
        )
        {
            Kind = SourceKind.Exact,
            Release = exact,
            ReleaseFamily = family,
            ReleaseName = family + " " + (version ?? exact.Version),
        };
    }

    public SourceMatch Match(string name, string hash)
    {
        var snapshot = Snapshot;
        var result = Match(snapshot, name, hash, DateTime.UtcNow);
        if (
            result.Kind == SourceKind.None
            && feeds.FirstOrDefault(f =>
                f.Enabled
                && f.List.CheckedUtc == default
                && (
                    PublisherVersionClaim.Claimed(f.Repo.Family, Path.GetFileNameWithoutExtension(name)) != null
                    || name.Contains(f.Repo.Family.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase)
                    || name.Contains(f.Repo.Family, StringComparison.OrdinalIgnoreCase)
                )
            )
                is { } missing
        )
            return new(
                "Official source unavailable",
                "No direct " + missing.Repo.Family + " release list has been retrieved. " + missing.Error,
                missing.Repo.Page
            )
            {
                Kind = SourceKind.Unavailable,
            };
        return result;
    }

    internal DateTime TowerLastSuccess { get; private set; }
    public string? TowerVersion => Snapshot.TowerCheck?.Latest;
    public DateTime? TowerCheckedUtc => Snapshot.TowerCheck?.CheckedUtc;

    public async Task<string> CheckTower(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            string html = await GetText(TowerPage, token).ConfigureAwait(false);
            // Only the resource's canonical page and its labelled file field qualify.
            // A challenge page, a forum mention or an incomplete response supplies no check.
            const RegexOptions options =
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
            var canonical = Regex.IsMatch(
                html,
                """<link\s+rel=["']canonical["']\s+href=["']""" + Regex.Escape(TowerPage) + """["']\s*/?>""",
                options
            );
            var labels = Regex.Matches(html, """<dt\b[^>]*>\s*Filename\s*:?\s*</dt>""", options);
            var files = Regex.Matches(
                html,
                """<dt\b[^>]*>\s*Filename\s*:?\s*</dt>\s*<dd\b[^>]*>\s*([^<>]{1,255})\s*</dd>""",
                options
            );
            if (
                !canonical
                || labels.Count != 1
                || files.Count != 1
                || PublisherVersionClaim.TowerFileVersion(
                    System.Net.WebUtility.HtmlDecode(files[0].Groups[1].Value).Trim()
                )
                    is not { } version
            )
                return "The publisher page did not identify a single current Tower Survivors release.";
            var check = new PublisherVersionCheck("Tower Survivors", version, TowerPage, DateTime.UtcNow);
            await StoredFile
                .ReplaceAsync(towerCache, System.Text.Encoding.UTF8.GetBytes(Json.Write(check)), token)
                .ConfigureAwait(false);
            TowerLastSuccess = check.CheckedUtc;
            Activate(Available with { TowerCheck = check });
            return $"The publisher lists Tower Survivors {version}. Checked at {check.CheckedUtc:u}.";
        }
        catch (HttpRequestException e)
        {
            return $"LobbyWatch could not read the publisher’s page ({e.StatusCode}). Open it in your browser to check the file.";
        }
        finally
        {
            gate.Release();
        }
    }
}
