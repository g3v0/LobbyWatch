using System.Security.Cryptography;

namespace LobbyWatch;

public sealed partial class OfficialSources
{
    // Use the cookie-free publisher client. No catalog mirror, community URL,
    // browser session or filename supplied by a local map can direct this request.
    internal async Task DownloadMap(OfficialRelease release, FileStream output, CancellationToken token)
    {
        var uri = new Uri(release.AssetUrl);
        bool github =
            release.Repository is { } repo
            && uri.AbsoluteUri.StartsWith(repo.Page + "/download/", StringComparison.Ordinal);
        if (
            !github && !(release.Definition?.Family == "YouTD" && uri.Host == "assets.youtd.co")
            || !ReviewedDefinitions.Https(release.AssetUrl)
            || !uri.IsDefaultPort
            || uri.Fragment.Length > 0
        )
            throw new IOException("This source needs a browser download.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            for (int hop = 0; hop <= 4; hop++)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await client
                    .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                if (response.StatusCode == System.Net.HttpStatusCode.OK)
                {
                    await WriteVerifiedMap(response.Content, release.Sha256, output, timeout).ConfigureAwait(false);
                    return;
                }
                if (
                    !github
                    || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
                    || response.Headers.Location == null
                    || !Uri.TryCreate(uri, response.Headers.Location, out var next)
                    || next.Scheme != Uri.UriSchemeHttps
                    || !next.IsDefaultPort
                    || next.UserInfo.Length != 0
                    || next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com")
                )
                    throw new IOException($"The publisher did not return a map (HTTP {(int)response.StatusCode}).");
                uri = next;
            }
            throw new IOException("Too many redirects while downloading the map.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("The publisher download timed out.");
        }
    }

    static async Task WriteVerifiedMap(
        HttpContent content,
        string expected,
        FileStream output,
        CancellationTokenSource timeout
    )
    {
        const long limit = 2_000_000_000,
            reserve = 128 * 1024 * 1024;
        var drive = new DriveInfo(output.Name);
        long? size = content.Headers.ContentLength;
        if (size is <= 0 or > limit || drive.AvailableFreeSpace < reserve + (size ?? 0))
            throw new IOException("The download size or available disk space is outside the allowed limits.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var stream = await content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        byte[] buffer = new byte[81920];
        long total = 0,
            checkAt = 0;
        while (true)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            int read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > (size ?? limit))
                throw new IOException("The download exceeded its size limit.");
            if (total >= checkAt)
            {
                checkAt = total + 4 * 1024 * 1024;
                if (drive.AvailableFreeSpace < reserve)
                    throw new IOException("Insufficient space for this map.");
            }
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
        }
        if (
            total == 0
            || size != null && total != size
            || !Convert.ToHexString(hash.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase)
        )
            throw new IOException("The downloaded file does not match the publisher’s SHA-256.");
    }
}
