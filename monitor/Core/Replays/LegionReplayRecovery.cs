using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

namespace LobbyWatch;

internal sealed record LegionRecoveryResult(
    int Verified,
    int Eligible,
    bool Requested,
    string Message,
    bool Failed = false,
    bool StopBatch = false,
    TimeSpan? RetryAfter = null
);

/// <summary>One saved replay per request. The caller controls consent and scheduling.</summary>
internal sealed class LegionReplayRecovery
{
    const int MaxBytes = 8192;

    // Increment this when the decoder can recover more evidence from the same replay.
    // The MW2 wire format and replay ending evidence have separate versions.
    internal const int Version = 1;
    readonly MatchHistoryStore history;
    readonly Func<byte[], CancellationToken, Task<byte[]>> exchange;
    readonly SemaphoreSlim worker = new(1, 1);
    DateTimeOffset retryAt;

    // Keep GUI consent bound to the exact destination shown, even if the config file changes.
    internal LegionReplayRecovery(MatchHistoryStore history, Uri endpoint)
        : this(history, (body, token) => ExchangeAsync(Client, endpoint, body, token)) { }

    internal LegionReplayRecovery(MatchHistoryStore history, Func<byte[], CancellationToken, Task<byte[]>> exchange)
    {
        this.history = history;
        this.exchange = exchange;
    }

    internal static Uri DecoderEndpoint(string directory)
    {
        var path = Path.Combine(directory, "decoder-host.txt");
        if (!File.Exists(path))
            throw new IOException("This build has no public replay decoder configured.");
        using var file = File.OpenRead(path);
        if (file.Length is < 1 or > 255)
            throw new InvalidDataException("Invalid public decoder hostname.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        string host = Encoding.ASCII.GetString(bytes).TrimEnd('\r', '\n');
        var labels = host.Split('.');
        if (
            host.Length > 253
            || labels.Length < 2
            || !char.IsAsciiLetter(labels[^1].FirstOrDefault())
            || labels.Any(l =>
                l.Length is < 1 or > 63
                || l[0] == '-'
                || l[^1] == '-'
                || l.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
            )
        )
            throw new InvalidDataException("Invalid public decoder hostname.");
        return new Uri($"https://{host}/v2/legion/startup");
    }

    static readonly HttpClient Client = new(
        new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(6),
            AutomaticDecompression = DecompressionMethods.None,
            MaxResponseHeadersLength = 8,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        }
    );

    internal async Task<string> RecoverAsync(string path, CancellationToken token)
    {
        var result = await RecoverFileAsync(path, null, true, token);
        if (result.Failed)
            throw new InvalidDataException(result.Message);
        return result.Message;
    }

    internal async Task<LegionRecoveryResult> RecoverFileAsync(
        string path,
        string? expectedMatchId,
        bool retryPartial,
        CancellationToken token,
        IReadOnlySet<int>? selected = null
    )
    {
        await worker.WaitAsync(token);
        try
        {
            return await Recover(path, expectedMatchId, retryPartial, token, selected);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(0, 0, false, error.Message, Failed: true);
        }
        finally
        {
            worker.Release();
        }
    }

    internal sealed record Input(
        ReplayInspection Replay,
        RecordedMatch Local,
        LegionStartupPairs Pairs,
        RecordedMatch? Stored,
        StartupPair[] Eligible
    );

    internal Input Inspect(string path, string? expectedMatchId, CancellationToken token)
    {
        if (!ReplayInspector.IsSavedReplayName(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Choose a saved .w3g replay, not a link or active recording.");
        var replay = ReplayInspector.Read(path, out var savedUtc, token, recovery: true);
        string id = replay.ContentSha256.Length == 64 ? replay.ContentSha256 : replay.Sha256;
        if (expectedMatchId != null && id != expectedMatchId)
            throw new InvalidDataException("The replay contents differ from the selected match. Nothing was sent.");
        if (
            LegionReplayMaps.Find(replay.AdvertisedMapDigest) == null
            && LegionReplayMaps.VersionFromFileName(replay.MapPath) == null
        )
            throw new InvalidDataException("This map is not supported for recovery.");
        var local = new ReplayMatchImporter().Prepare(
            replay,
            Path.GetFileName(path),
            savedUtc,
            LegionStartupReading.Unavailable(),
            token
        );
        var slots = replay.Slots.Where(s => s.Occupied && !s.Computer).ToLookup(s => s.PlayerId);
        if (slots.Any(g => g.Count() != 1) || local.Players.Any(p => !slots.Contains(p.PlayerId)))
            throw new InvalidDataException("Ambiguous replay slots. Nothing was sent.");
        var stored = history.Snapshot.Matches.FirstOrDefault(m => m.Match.Id == id)?.Match;
        if (
            stored != null
            && (
                stored.Players.Count != local.Players.Count
                || local.Players.Any(p =>
                    !stored.Players.Any(s =>
                        s.PlayerId == p.PlayerId && MatchLedger.Key(s.BattleTag) == MatchLedger.Key(p.BattleTag)
                    )
                )
            )
        )
            throw new InvalidDataException("The replay roster differs from the stored match. Nothing was sent.");
        var pairs = LegionStartupPairs.Read(
            new(replay, null, replay.Players.ToDictionary(p => p.PlayerId, p => p.Identity), savedUtc)
        );
        return new(
            replay,
            local,
            pairs,
            stored,
            pairs.Pairs.Where(pair => local.Players.Any(p => p.PlayerId == pair.PlayerId)).ToArray()
        );
    }

    async Task<LegionRecoveryResult> Recover(
        string path,
        string? expectedMatchId,
        bool retryPartial,
        CancellationToken token,
        IReadOnlySet<int>? selected
    )
    {
        var (replay, local, pairs, stored, candidates) = Inspect(path, expectedMatchId, token);
        var eligible = candidates.Where(pair => selected == null || selected.Contains(pair.PlayerId)).ToArray();
        if (eligible.Length == 0)
            return new(
                0,
                0,
                false,
                pairs.UnavailableReason.Length > 0 ? pairs.UnavailableReason : "No eligible paired startup codes."
            );
        RecordedMatch? Stored() => history.Snapshot.Matches.FirstOrDefault(m => m.Match.Id == local.Id)?.Match;
        var rows = eligible;
        if (stored?.RemoteStartupVersion == Version)
        {
            rows = eligible
                .Where(pair => !stored.Players.Any(p => p.PlayerId == pair.PlayerId && p.RemoteStartupVerified))
                .ToArray();
            if (rows.Length == 0)
                return new(eligible.Length, eligible.Length, false, "Already recovered from this replay.");
            if (!retryPartial)
                return new(
                    eligible.Length - rows.Length,
                    eligible.Length,
                    false,
                    "Partially recovered. Retry to check missing players."
                );
        }
        int previous = eligible.Length - rows.Length;
        var remaining = retryAt - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero)
            return new(
                previous,
                eligible.Length,
                false,
                "The decoder is busy. Try again later.",
                true,
                true,
                remaining
            );
        byte[] request = Request(rows);
        token.ThrowIfCancellationRequested();
        LegionStartupReading startup;
        try
        {
            byte[] response = await exchange(request, token);
            token.ThrowIfCancellationRequested();
            startup = ReadReply(response, rows, pairs.Issues);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(previous, eligible.Length, true, "Decoder request timed out.", true, true);
        }
        catch (DecoderBusyException busy)
        {
            retryAt = DateTimeOffset.UtcNow + busy.Delay;
            return new(previous, eligible.Length, true, busy.Message, true, true, busy.Delay);
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            string reason = error is HttpRequestException ? "Could not reach the public HTTPS decoder." : error.Message;
            return new(previous, eligible.Length, true, reason, true, true);
        }
        if (startup.Players.Count == 0)
            return new(
                previous,
                eligible.Length,
                true,
                "The decoder could not verify the submitted starting counters.",
                true
            );

        try
        {
            var reading = new ReplayMatchImporter().Prepare(replay, local.FileName, local.SavedUtc, startup, token);
            var match = reading with
            {
                RemoteStartupVersion = Version,
                Players = reading
                    .Players.Select(p => p with { RemoteStartupVerified = startup.Players.ContainsKey(p.PlayerId) })
                    .ToArray(),
            };
            token.ThrowIfCancellationRequested();
            history.Import([match]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(previous, eligible.Length, true, error.Message, true, true);
        }

        // Another writer may have filled a missing row while this request was in flight.
        // A matching replay version alone says nothing about which counters were kept.
        var saved = Stored();
        if (
            saved?.RemoteStartupVersion != Version
            || startup.Players.Any(entry =>
            {
                var value = entry.Value;
                var pair = rows.Single(row => row.PlayerId == entry.Key);
                return !saved.Players.Any(p =>
                    p.RemoteStartupVerified
                    && p.PlayerId == entry.Key
                    && MatchLedger.Key(p.BattleTag) == pair.Player.Key
                    && p.ReportedGames == value.GamesPlayed
                    && p.ReportedWins == value.Wins
                    && p.ReportedLeaves == value.GamesLeftEarly
                    && p.ReportedElo == value.Elo
                );
            })
        )
            return new(
                previous,
                eligible.Length,
                true,
                "The recovered counters conflict with the stored match. History was preserved.",
                true
            );
        int verified = eligible.Count(pair =>
            saved.Players.Any(p => p.PlayerId == pair.PlayerId && p.RemoteStartupVerified)
        );
        return new(
            verified,
            eligible.Length,
            true,
            $"Verified starting counters for {verified} of {eligible.Length} players."
        );
    }

    internal static byte[] Request(IReadOnlyList<StartupPair> rows)
    {
        if (
            rows.Count is < 1 or > 24
            || rows.DistinctBy(r => r.PlayerId).Count() != rows.Count
            || rows.DistinctBy(r => r.Player.Key).Count() != rows.Count
        )
            throw new InvalidDataException("Invalid decoder participant list.");
        using var buffer = new MemoryStream();
        using (var stream = new ZLibStream(buffer, CompressionLevel.Fastest, true))
        {
            stream.Write("MW2\n"u8);
            foreach (var row in rows)
            {
                byte[] counts = new byte[36];
                foreach (char c in row.Player.Display)
                {
                    if (char.IsAsciiDigit(c))
                        counts[c - '0']++;
                    else if (char.IsAsciiLetter(c))
                        counts[10 + char.ToLowerInvariant(c) - 'a']++;
                }
                // Even 24 maximum-size rows (317 bytes each) fit the 8 KiB inflated limit.
                if (
                    counts.Sum(n => (int)n) > 60
                    || counts.Take(10).Sum(n => (int)n) < 2
                    || row.Games < 0
                    || row.Code.Length is < 1 or > 256
                    || row.Code.Any(c => c is < '!' or > '~')
                )
                    throw new InvalidDataException("Invalid startup code or identity counts.");
                string line = FormattableString.Invariant($"{Convert.ToBase64String(counts)} {row.Games} {row.Code}\n");
                stream.Write(Encoding.ASCII.GetBytes(line));
            }
        }
        if (buffer.Length > MaxBytes)
            throw new InvalidDataException("The decoder request exceeded its limit.");
        return buffer.ToArray();
    }

    internal static LegionStartupReading ReadReply(
        byte[] bytes,
        IReadOnlyList<StartupPair> rows,
        IReadOnlyList<RatingImportIssue> initialIssues
    )
    {
        static InvalidDataException Invalid() => new("The decoder returned an invalid batch. History was preserved.");
        if (bytes.Length > MaxBytes || bytes.Any(b => b != 10 && b is < 32 or > 126))
            throw Invalid();
        var lines = Encoding.ASCII.GetString(bytes).Split('\n');
        if (lines.Length != rows.Count + 2 || lines[0] != "MW2" || lines[^1] != "")
            throw Invalid();
        Dictionary<int, StartupCounters> stats = [];
        List<RatingImportIssue> issues = [.. initialIssues];
        for (int i = 0; i < rows.Count; i++)
        {
            var fields = lines[i + 1].Split(' ');
            var pair = rows[i];
            if (fields[0] != i.ToString(CultureInfo.InvariantCulture))
                throw Invalid();
            if (fields is [_, "?"])
            {
                issues.Add(
                    new(pair.PlayerId, pair.Player.Display, "The remote decoder could not verify this startup save.")
                );
                continue;
            }
            int[] v = new int[4];
            if (fields.Length != 5)
                throw Invalid();
            for (int j = 0; j < v.Length; j++)
                if (!LegionStartupPairs.TryDecimal(fields[j + 1], out v[j]))
                    throw Invalid();
            var s = new StartupCounters(v[0], v[1], v[2], v[3]);
            if (s.GamesPlayed != pair.Games || s.Wins > s.GamesPlayed || s.GamesLeftEarly > s.GamesPlayed)
                throw Invalid();
            stats.Add(pair.PlayerId, s);
        }
        return new(stats, issues);
    }

    sealed class DecoderBusyException(TimeSpan delay)
        : IOException($"The decoder is busy. Retry in {Math.Ceiling(delay.TotalSeconds)} seconds.")
    {
        public TimeSpan Delay { get; } = delay;
    }

    internal static async Task<byte[]> ExchangeAsync(
        HttpClient client,
        Uri endpoint,
        byte[] request,
        CancellationToken token
    )
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(request),
        };
        message.Headers.UserAgent.ParseAdd("LobbyWatch/1.0");
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var hint = response.Headers.RetryAfter;
            var delay = hint?.Delta ?? hint?.Date - DateTimeOffset.UtcNow ?? TimeSpan.Zero;
            throw new DecoderBusyException(
                delay > TimeSpan.Zero && delay <= TimeSpan.FromDays(1) ? delay : TimeSpan.FromMinutes(1)
            );
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new IOException($"Decoder unavailable (HTTP {(int)response.StatusCode}).");
        if (
            response.Content.Headers.ContentType?.MediaType != "application/octet-stream"
            || response.Content.Headers.ContentLength > MaxBytes
            || response.Content.Headers.ContentEncoding.Count != 0
        )
            throw new InvalidDataException("Unexpected decoder response.");
        using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        var buffer = new byte[MaxBytes + 1];
        int count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token);
        if (count == buffer.Length)
            throw new InvalidDataException("The decoder response exceeded its limit.");
        return buffer[..count];
    }
}
