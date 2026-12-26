using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LobbyWatch;

// Only the portable Windows release format is supported. Stable wins over an
// RC of the same version and candidate numbers compare numerically.
public readonly record struct AppVersion(int Major, int Minor, int Patch, int Candidate) : IComparable<AppVersion>
{
    public static AppVersion Parse(string value)
    {
        var m = Regex.Match(
            value,
            @"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})(?:-rc\.([1-9][0-9]{0,5}))?\z"
        );
        if (!m.Success)
            throw new InvalidDataException("Unsupported LobbyWatch version.");
        return new(
            int.Parse(m.Groups[1].Value),
            int.Parse(m.Groups[2].Value),
            int.Parse(m.Groups[3].Value),
            m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0
        );
    }

    (int, int, int, bool, int) Order => (Major, Minor, Patch, Candidate == 0, Candidate);

    public int CompareTo(AppVersion other) => Order.CompareTo(other.Order);
}

public sealed record AppRelease(string Version, long Size, string Sha256, string ManifestSha256, string Notes)
{
    [JsonIgnore]
    public AppVersion Number => AppVersion.Parse(Version);

    [JsonIgnore]
    public string Folder => $"LobbyWatch-v{Version}";

    [JsonIgnore]
    public Uri Asset => new($"https://github.com/g3v0/LobbyWatch/releases/download/v{Version}/{Folder}-win-x64.zip");
}

public sealed record UpdateNotice(string Version = "", DateTime? RemindUtc = null)
{
    public bool Show(string version, DateTime now) => Version != version || RemindUtc <= now;
}

public sealed class AppReleases
{
    public const string Feed = "https://raw.githubusercontent.com/g3v0/LobbyWatch/main/updates/windows-x64.json";
    internal const int Limit = 96 * 1024;
    internal const long MaxZip = 512L * 1024 * 1024;
    internal static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    sealed record Envelope(byte[] Payload, byte[] Signature);

    sealed record Catalog(long Revision, List<AppRelease> Releases);

    readonly Catalog catalog;
    internal readonly byte[] Signed;
    readonly string digest;

    AppReleases(Catalog catalog, byte[] bytes, byte[] payload)
    {
        this.catalog = catalog;
        Signed = bytes;
        digest = Convert.ToHexString(SHA256.HashData(payload));
    }

    // The Windows root signs a distinct message type. A catalog signature or
    // delegated map publishing grant can never authorize executable code.
    internal static AppReleases Verify(byte[] bytes, byte[]? testKey = null)
    {
        if (bytes.Length > Limit)
            throw new InvalidDataException("App update list is too large.");
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes, Strict);
        using var verifier = ECDsa.Create();
        byte[] pin = testKey ?? ReviewedDefinitions.PublicKey.Value;
        verifier.ImportSubjectPublicKeyInfo(pin, out int read);
        if (
            read != pin.Length
            || envelope is not { Payload.Length: > 0, Signature.Length: 64 }
            || !verifier.VerifyData(
                (byte[])[.. "LobbyWatch.Windows.x64.v1\n"u8, .. envelope.Payload],
                envelope.Signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation
            )
        )
            throw new InvalidDataException("The app update signature is invalid.");
        var data = JsonSerializer.Deserialize<Catalog>(envelope.Payload, Strict);
        if (data is not { Revision: > 0, Releases.Count: > 0 and <= 2 })
            throw new InvalidDataException("Invalid app update list.");
        HashSet<bool> channels = [];
        foreach (var r in data.Releases)
        {
            if (
                r
                    is not {
                        Version.Length: > 0,
                        Size: > 0 and <= MaxZip,
                        Sha256.Length: 64,
                        ManifestSha256.Length: 64,
                        Notes.Length: > 0 and <= 12000
                    }
                || !Digests.IsLowerHex(r.Sha256, 64)
                || !Digests.IsLowerHex(r.ManifestSha256, 64)
                || r.Notes.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))
                || !channels.Add(r.Number.Candidate != 0)
            )
                throw new InvalidDataException("Invalid app release details.");
        }
        return new(data, bytes, envelope.Payload);
    }

    internal void Accept(AppReleases next)
    {
        if (
            next.catalog.Revision < catalog.Revision
            || next.catalog.Revision == catalog.Revision && next.digest != digest
        )
            throw new InvalidDataException("The app update list went backwards or changed without a new revision.");
    }

    internal AppRelease Find(string version) =>
        catalog.Releases.SingleOrDefault(r => r.Version == version)
        ?? throw new InvalidDataException("Version missing from signed release.");

    public AppRelease? Latest(bool candidates) =>
        catalog.Releases.Where(r => candidates || r.Number.Candidate == 0).MaxBy(r => r.Number);

    internal static byte[] ReadFile(string path, int limit)
    {
        using var file = File.OpenRead(path);
        if (file.Length > limit)
            throw new InvalidDataException("Update file exceeds its size limit.");
        byte[] bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    const string UserAgent = "LobbyWatch-Updater/1";

    static async Task<HttpResponseMessage> GetAsset(Uri uri, CancellationToken token, HttpClient? client)
    {
        for (int i = 0; i <= 4; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            var response = await (client ?? Client)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.OK)
                return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                    throw new HttpRequestException($"GitHub returned HTTP {(int)response.StatusCode}.");
                if (
                    response.Headers.Location == null
                    || !Uri.TryCreate(uri, response.Headers.Location, out var next)
                    || next.Scheme != "https"
                    || !next.IsDefaultPort
                    || next.UserInfo != ""
                    || next.Host
                        is not (
                            "github.com"
                            or "release-assets.githubusercontent.com"
                            or "objects.githubusercontent.com"
                        )
                )
                    throw new InvalidDataException("Unexpected app download destination.");
                uri = next;
            }
        }
        throw new InvalidDataException("Too many download redirects.");
    }

    public static Task<AppReleases> CheckAsync(CancellationToken token, HttpClient? client = null) =>
        CheckAsync(token, client, bytes => Verify(bytes));

    internal static async Task<AppReleases> CheckAsync(
        CancellationToken token,
        HttpClient? client,
        Func<byte[], AppReleases> verify
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await UpdateRequests
            .GetAsync(client ?? Client, new Uri(Feed), timeout.Token, UserAgent)
            .ConfigureAwait(false);
        if (response.StatusCode != System.Net.HttpStatusCode.OK)
            throw new HttpRequestException($"GitHub returned HTTP {(int)response.StatusCode}.");
        await response.Content.LoadIntoBufferAsync(Limit, timeout.Token).ConfigureAwait(false);
        return verify(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
    }

    internal static async Task Download(
        AppRelease release,
        FileStream file,
        IProgress<int>? progress,
        CancellationToken token,
        HttpClient? client = null
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var response = await GetAsset(release.Asset, timeout.Token, client).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("Unexpected app download size.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int last = -1;
        int count;
        while ((count = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
        {
            total += count;
            if (total > release.Size)
                throw new InvalidDataException("App download exceeded its signed size.");
            hash.AppendData(buffer, 0, count);
            await file.WriteAsync(buffer.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
            int percent = (int)(100 * total / release.Size);
            if (percent != last)
                progress?.Report(last = percent);
        }
        if (total != release.Size || Convert.ToHexStringLower(hash.GetHashAndReset()) != release.Sha256)
            throw new InvalidDataException("App download failed SHA-256 verification.");
        await file.FlushAsync(timeout.Token).ConfigureAwait(false);
    }
}
