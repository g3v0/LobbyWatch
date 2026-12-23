using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LobbyWatch;
using LobbyWatch.Replays;

// Exercise the same saved-file reader as the GUI without shipping a private save or a codec.
static partial class ReplayTests
{
    internal static byte[] DecoderFile(
        string game = "Fixture",
        bool pinned = true,
        bool includePairs = true,
        string map = "Maps/Legion_TD_11.6_Team_OZE.w3x",
        bool duplicateSlot = false
    )
    {
        byte[] stats =
        [
            .. new byte[13],
            .. Encoding.ASCII.GetBytes(map + "\0FixtureHost\0\0"),
            .. Convert.FromHexString(pinned ? LegionReplayMaps.OriginalHf9 : new string('d', 40)),
        ];
        using var data = new MemoryStream();
        using var w = new BinaryWriter(data);
        w.Write(new byte[5]);
        w.Write((byte)1);
        w.Write(Encoding.ASCII.GetBytes($"Alpha#1001\0\0{game}\0\0"));
        foreach (var group in stats.Chunk(7))
        {
            int mask = 1;
            for (int i = 0; i < group.Length; i++)
                mask |= (group[i] & 1) << (i + 1);
            w.Write((byte)mask);
            foreach (byte value in group)
                w.Write((byte)(value | 1));
        }
        w.Write(new byte[13]); // Stat string terminator and game settings.
        string[] names = ["Alpha#1001", "Beta#1002", "Watcher#1003"];
        for (byte id = 1; id <= names.Length; id++)
        {
            byte[] name = Encoding.ASCII.GetBytes(names[id - 1]);
            byte[] metadata = [10, (byte)(4 + name.Length), 8, id, 18, (byte)name.Length, .. name];
            w.Write((byte)0x38);
            w.Write((byte)3);
            w.Write(metadata.Length);
            w.Write(metadata);
        }
        w.Write((byte)0x19);
        w.Write((ushort)34);
        w.Write((byte)3);
        w.Write(new byte[] { 1, 0, 2, 0, 0, 0, 0, 0, 0 });
        w.Write(new byte[] { 2, 0, 2, 0, 1, 4, 0, 0, 0 });
        w.Write(new byte[] { duplicateSlot ? (byte)2 : (byte)3, 0, 2, 0, 24, 8, 0, 0, 0 });
        w.Write(new byte[6]);
        if (includePairs)
        {
            static byte[] Sync(string label, string value) =>
                [0x77, .. Encoding.ASCII.GetBytes(label + "\0" + value + "\0"), 0, 0, 0, 0];
            foreach (var (id, games, code) in new[] { (1, 12, "one"), (2, 21, "two"), (3, 18, "observer") })
            {
                byte[] frame = Commands([.. Sync("SyncCode", code), .. Sync("SyncCode2", games + "-" + code)]);
                frame[5] = (byte)id;
                w.Write(frame);
            }
        }
        for (int i = 0; i < 3; i++)
            w.Write(new byte[] { 0x1f, 2, 0, 0x60, 0xea }); // One minute.
        foreach (byte id in new byte[] { 1, 2 })
            w.Write(new byte[] { 0x17, 1, 0, 0, 0, id, 13, 0, 0, 0, 0, 0, 0, 0 });
        return FileBytes(data.ToArray());
    }
}

internal static class LegionDecoderTests
{
    const string Complete = "MW2\n0 12 7 1 1531\n1 21 8 2 1435\n";
    const string Partial = "MW2\n0 12 7 1 1531\n1 ?\n";

    internal static async Task Run(Action<bool, string> check, string folder)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "decoder")).FullName;
        string file = Path.Combine(root, "old.w3g"),
            path = Path.Combine(root, "history.json");
        var store = new MatchHistoryStore(path);
        var sent = new List<string>();
        string answer = Partial;
        Task<byte[]> Exchange(byte[] body, CancellationToken token)
        {
            using var stream = new ZLibStream(new MemoryStream(body), CompressionMode.Decompress);
            using var reader = new StreamReader(stream);
            sent.Add(reader.ReadToEnd());
            return Task.FromResult(Encoding.ASCII.GetBytes(answer));
        }
        var client = new LegionReplayRecovery(store, Exchange);
        Task<LegionRecoveryResult> Read(string? id = null, bool retry = false) =>
            client.RecoverFileAsync(file, id, retry, default);
        foreach (
            byte[] unsupported in new[]
            {
                ReplayTests.DecoderFile(includePairs: false),
                ReplayTests.DecoderFile(duplicateSlot: true),
                ReplayTests.DecoderFile(pinned: false, map: "Maps/Other.w3x"),
            }
        )
        {
            File.WriteAllBytes(file, unsupported);
            check(
                !(await Read()).Requested && sent.Count == 0,
                "missing pairs, ambiguous slots and unrelated maps stay local"
            );
        }
        File.WriteAllBytes(file, ReplayTests.DecoderFile());
        string id = ReplayInspector.Read(file).ContentSha256;
        check(
            await Read(new string('a', 64)) is { Failed: true, Requested: false } && sent.Count == 0,
            "replaced replay is rejected before transmitting any data"
        );
        check(
            await Read() is { Verified: 1, Eligible: 2, Requested: true, Failed: false },
            "a partial reply can create history from an old replay without a live session"
        );
        check(
            sent.Single().Split('\n') is ["MW2", var a, var b, ""]
                && a.EndsWith(" 12 one")
                && b.EndsWith(" 21 two")
                && !sent.Single().Contains('#'),
            "only participant startup rows reach the service"
        );
        var original = File.ReadAllBytes(path);
        check(
            await Read(id) is { Verified: 1, Requested: false }
                && sent.Count == 1
                && File.ReadAllBytes(path).SequenceEqual(original),
            "ordinary scans do not repeat partial verification"
        );
        answer = "MW2\n0 12 7 1 1531\n";
        check(
            await Read(id, true) is { Failed: true, StopBatch: true }
                && File.ReadAllBytes(path).SequenceEqual(original),
            "invalid retry response cannot replace the valid row"
        );
        answer = "MW2\n0 21 8 2 1435\n";
        check(
            await Read(id, true) is { Verified: 2, Requested: true, Failed: false }
                && sent.Last().Split('\n') is ["MW2", var remaining, ""]
                && remaining.EndsWith(" 21 two"),
            "manual retry submits only missing participants and preserves earlier verification"
        );
        var saved = new MatchHistoryStore(path).Snapshot.Matches.Single().Match;
        check(
            saved.Players
                is [
                    { RemoteStartupVerified: true, ReportedElo: 1531, ReportedWins: 7 },
                    { RemoteStartupVerified: true, ReportedElo: 1435, ReportedLeaves: 2 },
                ],
            "partial recovery passes retain all verified participants"
        );
        check(
            await Read(id, true) is { Verified: 2, Requested: false } && sent.Count == 3,
            "retrying a complete match needs no exchange"
        );

        File.WriteAllBytes(file, ReplayTests.DecoderFile("Future", pinned: false));
        answer = Complete;
        check(
            (await client.RecoverAsync(file, default)).Contains("2 of 2")
                && store.Snapshot.Matches.Single(m => m.Match.Id != id)
                    is { HeldForMapReview: true, Match.TeamsReliable: true },
            "CLI and GUI share recovery for a new version while preserving map review"
        );
        await CheckFailures(file, root, check);
    }

    static async Task CheckFailures(string file, string root, Action<bool, string> check)
    {
        string path = Path.Combine(root, "failure.json");
        var store = new MatchHistoryStore(path);
        Task<LegionRecoveryResult> Attempt(
            Func<byte[], CancellationToken, Task<byte[]>> exchange,
            CancellationToken token = default
        ) => new LegionReplayRecovery(store, exchange).RecoverFileAsync(file, null, true, token);
        check(
            await Attempt((_, _) => throw new HttpRequestException()) is { Failed: true, StopBatch: true }
                && await Attempt((_, _) => throw new TaskCanceledException()) is { Failed: true, StopBatch: true },
            "unreachable and timed-out service halt bulk recovery"
        );
        using var http = new HttpClient(new BusyService());
        check(
            await Attempt(
                (body, token) =>
                    LegionReplayRecovery.ExchangeAsync(
                        http,
                        new Uri("https://decoder.example.org/v2/legion/startup"),
                        body,
                        token
                    )
            )
                is { Failed: true, StopBatch: true, RetryAfter.TotalSeconds: 75 },
            "HTTP 429 carries the service delay to the scheduler"
        );
        using var stop = new CancellationTokenSource();
        try
        {
            await Attempt(
                (_, _) =>
                {
                    stop.Cancel();
                    return Task.FromResult(Encoding.ASCII.GetBytes(Complete));
                },
                stop.Token
            );
            check(false, "cancelled response reached history");
        }
        catch (OperationCanceledException)
        {
            check(!File.Exists(path), "cancellation after a reply leaves history unchanged");
        }
        check(
            await Attempt((_, _) => Task.FromResult("MW2\n0 ?\n1 ?\n"u8.ToArray()))
                is { Failed: true, StopBatch: false }
                && !File.Exists(path),
            "unsupported codes do not fabricate a successful recovery or halt the batch"
        );
        // While the retry is outstanding, another writer fills the missing row with a different reading.
        await Attempt((_, _) => Task.FromResult(Encoding.ASCII.GetBytes(Partial)));
        var earlier = store.Snapshot.Matches.Single().Match;
        var result = await Attempt(
            (_, _) =>
            {
                var other = earlier.Players[1] with
                {
                    RemoteStartupVerified = true,
                    ReportedElo = 1510,
                    ReportedWins = 8,
                    ReportedGames = 21,
                    ReportedLeaves = 2,
                    StartupEloIssue = "",
                };
                new MatchHistoryStore(path).Import([earlier with { Players = [earlier.Players[0], other] }]);
                return Task.FromResult("MW2\n0 21 8 2 1435\n"u8.ToArray());
            }
        );
        check(
            result.Failed && new MatchHistoryStore(path).Snapshot.Matches.Single().Match.Players[1].ReportedElo == 1510,
            "a matching decoder version cannot hide conflicting counters from another writer"
        );
    }

    sealed class BusyService : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(75)) },
                }
            );
    }
}
