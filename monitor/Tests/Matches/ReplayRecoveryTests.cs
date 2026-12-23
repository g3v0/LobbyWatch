using System.IO.Compression;
using System.Text;
using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

static partial class ReplayTests
{
    static void CheckRecoveryProtocol(BattleTag tag, Action<bool, string> check, Action<Action, string> reject)
    {
        var folder = Directory.CreateTempSubdirectory("lobbywatch-endpoint-");
        try
        {
            string config = Path.Combine(folder.FullName, "decoder-host.txt");
            File.WriteAllText(config, "decoder.example.org\n");
            check(
                LegionReplayRecovery.DecoderEndpoint(folder.FullName).AbsoluteUri
                    == "https://decoder.example.org/v2/legion/startup",
                "release hostname selects only the fixed public HTTPS route"
            );
            foreach (
                string value in new[]
                {
                    "",
                    "http://example.org",
                    "example.org:8443",
                    "noreply@example.org",
                    "127.0.0.1",
                    "example.org/other",
                }
            )
            {
                File.WriteAllText(config, value);
                reject(
                    () => LegionReplayRecovery.DecoderEndpoint(folder.FullName),
                    "invalid release hostname rejected before upload"
                );
            }
        }
        finally
        {
            folder.Delete(true);
        }
        LegionStartupPairs Pair(string original, string combined)
        {
            ReplayInspection replay = new(
                new string('a', 64),
                10200,
                7003,
                "Fixture.w3x",
                "",
                true,
                1,
                1,
                0,
                [new(17, 4820, 0, "SyncCode", original), new(17, 4820, 1, "SyncCode2", combined)],
                [],
                1,
                true,
                [new(17, tag)]
            );
            return LegionStartupPairs.Read(
                new(replay, null, new Dictionary<int, BattleTag> { [17] = tag }, DateTimeOffset.UtcNow)
            );
        }
        check(
            Pair("-1", "-1") is { Pairs.Count: 0, Issues: [{ Reason: LegionStartupPairs.EmptyPair }] },
            "matching empty startup markers give no recoverable stats and no upload"
        );
        check(
            Pair("example", "-1") is { Pairs.Count: 0, Issues: [{ Reason: var mismatch }] }
                && mismatch.Contains("disagree"),
            "one empty marker alongside a code remains a disagreement"
        );

        StartupPair[] rows = [new(17, tag, "example", 12)];
        using var stream = new ZLibStream(
            new MemoryStream(LegionReplayRecovery.Request(rows)),
            CompressionMode.Decompress
        );
        using var reader = new StreamReader(stream);
        string request = reader.ReadToEnd();
        string counts = request.Split('\n')[1].Split(' ')[0];
        var histogram = Convert.FromBase64String(counts);
        check(
            request == $"MW2\n{counts} 12 example\n"
                && histogram.Length == 36
                && histogram.Sum(b => (int)b) == tag.Display.Count(char.IsAsciiLetterOrDigit)
                && !request.Contains(tag.Display, StringComparison.Ordinal),
            "remote request carries unordered character counts and opaque code"
        );
        var response = LegionReplayRecovery.ReadReply("MW2\n0 12 7 1 1531\n"u8.ToArray(), rows, []);
        check(
            response.Players[17] is { GamesPlayed: 12, Wins: 7, GamesLeftEarly: 1, Elo: 1531 },
            "reply bound to local player ID"
        );
        check(
            LegionReplayRecovery.ReadReply("MW2\n0 ?\n"u8.ToArray(), rows, []).Issues is [{ PlayerId: 17 }],
            "unsupported remote row carries no stats"
        );
        foreach (
            string row in new[]
            {
                "0 13 7 1 1531",
                "0 12 13 1 1531",
                "0 12 7 13 1531",
                "0 12 7 1 2147483648",
                "1 ?",
                "0 ?\n1 ?",
                "0 12 7 1 1531 5",
            }
        )
            reject(
                () => LegionReplayRecovery.ReadReply(Encoding.ASCII.GetBytes($"MW2\n{row}\n"), rows, []),
                "inconsistent or unbound remote response rejected"
            );
    }
}
