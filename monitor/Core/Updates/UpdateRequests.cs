using System.Diagnostics;
using System.Net;

namespace LobbyWatch;

// App and catalog checks can start independently. Space GitHub metadata requests
// across both clients without holding up another check for a slow response.
internal static class UpdateRequests
{
    static readonly SemaphoreSlim Starts = new(1, 1);
    static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(100);
    static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(1500);
    static long? lastStart;

    internal static async Task<HttpResponseMessage> GetAsync(
        HttpClient client,
        Uri address,
        CancellationToken token,
        string? userAgent = null,
        Uri? contentsApi = null
    )
    {
        if (address.Host is not ("raw.githubusercontent.com" or "api.github.com" or "github.com"))
            return await client
                .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);

        var response = await Send(address, false).ConfigureAwait(false);
        bool unavailable = response.StatusCode == HttpStatusCode.ServiceUnavailable;
        if (!unavailable && (contentsApi == null || (int)response.StatusCode is not (408 or 500 or 502 or 504)))
            return response;

        // The default definitions feed already has a second route. Use that route
        // for the retry, with the same deadline and only two requests in total.
        var delay = unavailable ? RetryDelay : TimeSpan.Zero;
        var after = response.Headers.RetryAfter;
        var requested = after?.Delta ?? after?.Date - DateTimeOffset.UtcNow;
        if (requested is { } minimum && minimum > delay)
            delay = minimum;
        if (delay >= TimeSpan.FromSeconds(25))
            return response; // Beyond the check's deadline. Never retry earlier than requested.
        response.Dispose();
        await Task.Delay(delay, token).ConfigureAwait(false);
        var second = await Send(contentsApi ?? address, contentsApi != null).ConfigureAwait(false);
        if (contentsApi != null && (int)second.StatusCode is >= 300 and < 400)
        {
            second.Dispose();
            throw new InvalidDataException("Invalid map definitions redirect");
        }
        return second;

        async Task<HttpResponseMessage> Send(Uri uri, bool rawContent)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (userAgent != null)
                request.Headers.UserAgent.ParseAdd(userAgent);
            if (rawContent)
                request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
            Task<HttpResponseMessage> pending;
            await Starts.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (lastStart is { } previous)
                {
                    var remaining = Spacing - Stopwatch.GetElapsedTime(previous);
                    if (remaining > TimeSpan.Zero)
                        await Task.Delay((int)Math.Ceiling(remaining.TotalMilliseconds), token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                lastStart = Stopwatch.GetTimestamp();
                pending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            }
            finally
            {
                Starts.Release();
            }
            return await pending.ConfigureAwait(false);
        }
    }
}
