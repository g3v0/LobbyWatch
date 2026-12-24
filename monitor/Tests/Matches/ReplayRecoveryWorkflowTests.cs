using System.IO.Compression;
using System.Text.Json.Nodes;
using LobbyWatch;
using Wc3.SimpleApi;

internal static class ReplayRecoveryWorkflowTests
{
    public static async Task Run(Action<bool, string> check, string root)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "workflow")).FullName;
        string history = Path.Combine(folder, "history.json");
        var store = new MatchHistoryStore(history);
        const string host = "decoder.example.org";
        List<string[]> packets = [];
        bool partialReply = false;
        bool malformedBatch = false;
        int sent = 0;
        bool slow = false;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<byte[]> Exchange(byte[] data, CancellationToken token)
        {
            sent++;
            using var reader = new StreamReader(new ZLibStream(new MemoryStream(data), CompressionMode.Decompress));
            var rows = (await reader.ReadToEndAsync(token))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1)
                .ToArray();
            packets.Add(rows);
            if (slow)
            {
                pending.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            if (rows.Length == 1)
                return rows[0].EndsWith(" one")
                    ? "MW2\n0 12 7 1 1531\n"u8.ToArray()
                    : "MW2\n0 21 8 2 1435\n"u8.ToArray();
            if (partialReply)
                return "MW2\n0 12 7 1 1531\n1 ?\n"u8.ToArray();
            if (rows.Length > 2)
            {
                var lines = rows.Select(
                    (row, i) =>
                        malformedBatch && i == rows.Length - 1 ? "0 ?\n"
                        : row.EndsWith(" one") ? $"{i} 12 7 1 {1500 + i}\n"
                        : $"{i} 21 8 2 {1400 + i}\n"
                );
                return System.Text.Encoding.ASCII.GetBytes("MW2\n" + string.Concat(lines));
            }
            return "MW2\n0 12 7 1 1531\n1 21 8 2 1435\n"u8.ToArray();
        }
        var service = new ReplayHistoryService(store, new LegionReplayRecovery(store, Exchange), host);
        string Save(string name, int hours)
        {
            var file = Path.Combine(folder, name + ".w3g");
            File.WriteAllBytes(file, ReplayTests.DecoderFile(name));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(hours));
            return file;
        }
        string old = Save("Before", -10);
        var options = new ReplayHistorySettings
        {
            Folder = folder,
            AutoImport = true,
            RecentCount = 1,
        };
        store.SavePreferences(options);
        check(
            (await service.ScanAsync(options))?.Added == 1 && sent == 0,
            "existing automatic imports stay offline and create a match without an observed game"
        );
        string id = store.Snapshot.Matches.Single().Match.Id;
        var json = JsonNode.Parse(File.ReadAllText(history))!;
        json["Preferences"]!["DecoderHost"] = host;
        json["Preferences"]!["AutoRecoverSince"] = DateTimeOffset.UtcNow.AddDays(-1);
        File.WriteAllText(history, json.ToJsonString());
        store = new MatchHistoryStore(history);
        service = new ReplayHistoryService(store, new LegionReplayRecovery(store, Exchange), host);
        var recent = Save("NewGame", 0);
        await service.ScanAsync(store.Preferences, writtenSince: DateTimeOffset.UtcNow.AddHours(-1));
        await service.ImportFileAsync(recent);
        BattleTag.TryParse("Beta#1002", out var beta);
        var renamed = Path.Combine(folder, "renamed.w3g");
        File.Move(old, renamed);
        await service.ImportFileAsync(renamed);
        check(
            (await service.PrepareRecoveryAsync("", null)).Games == 2
                && store.Snapshot.Matches.Count == 2
                && store.Snapshot.Matches.Single(g => g.Match.Id == id).Match.FileName == "Before.w3g",
            "history recovery recognizes a renamed import without changing the saved game identity"
        );
        var preview = await service.PrepareRecoveryAsync(id, beta, default);
        check(
            sent == 0 && preview is { Games: 1, Players: 1 } && preview.Disclosure.Contains(host),
            "old consent, scans, post-game import, file import, restart and preview never send"
        );
        check(
            preview.Disclosure.Contains("1 player record from 1 game")
                && preview.Disclosure.Contains($"https://{host}/v2/legion/startup")
                && new[]
                {
                    "sync codes",
                    "game counts",
                    "usernames",
                    "identify players",
                    "IP address",
                    "Full BattleTags",
                    "stay on this PC",
                }.All(text => preview.Disclosure.Contains(text, StringComparison.Ordinal))
                && !preview.Disclosure.Contains("Beta#1002"),
            "the shared confirmation names the scope, destination and privacy implications without inserting the full tag"
        );
        await service.ConfirmRecoveryAsync(preview);
        check(
            sent == 1
                && packets.Single() is [var selected]
                && selected.EndsWith(" 21 two")
                && store
                    .Snapshot.Matches.Single(g => g.Match.Id == id)
                    .Match.Players.Count(p => p.RemoteStartupVerified) == 1,
            "a selected participant request omits the other player and the observer"
        );
        try
        {
            await service.ConfirmRecoveryAsync(preview);
            throw new Exception("Preview reused");
        }
        catch (InvalidOperationException) { }
        await service.ConfirmRecoveryAsync(await service.PrepareRecoveryAsync(id, null));
        check(
            sent == 2 && packets.Last() is [var retry] && retry.EndsWith(" 12 one"),
            "game recovery retries only missing players"
        );
        partialReply = true;
        await service.ConfirmRecoveryAsync(await service.PrepareRecoveryAsync("", null));
        var missing = await service.PrepareFilesAsync([recent], null, default);
        check(
            sent == 3
                && missing is { Players: 1 }
                && store.Snapshot.Matches.Last().Match.Players[1].Recovery == RecoveryStatus.Rejected,
            "partial response persists the individual rejection"
        );
        partialReply = false;
        await service.ConfirmRecoveryAsync(missing);
        check(
            sent == 4
                && packets.Last().Length == 1
                && packets.Last()[0].EndsWith(" 21 two")
                && (await service.PrepareRecoveryAsync("", null)).Players == 0,
            "CLI and history recovery share partial retries and preserve earlier successes"
        );
        var swap = Save("Swapped", -1);
        var approved = await service.PrepareFilesAsync([swap], null, default);
        File.WriteAllBytes(swap, ReplayTests.DecoderFile("Replacement"));
        check(
            (await service.ConfirmRecoveryAsync(approved))?.Problems.Count == 1 && sent == 4,
            "changed files cannot reuse the previous approval"
        );
        slow = true;
        var cancel = Save("Cancel", 0);
        var running = service.ConfirmRecoveryAsync(await service.PrepareFilesAsync([cancel], null, default));
        await pending.Task.WaitAsync(TimeSpan.FromSeconds(8));
        check(
            await service.ScanAsync(options) == null && service.Busy,
            "automatic poll cannot overlap a manual import"
        );
        service.Cancel();
        try
        {
            await running;
            throw new Exception("Cancellation ignored");
        }
        catch (OperationCanceledException) { }
        check(
            !service.Busy && store.Snapshot.Matches.Any(g => g.Match.FileName == "Cancel.w3g"),
            "cancelling online recovery leaves the ordinary import intact"
        );
        slow = false;
        var retryCancelled = await service.PrepareFilesAsync([cancel], null, default);
        check(retryCancelled.Players == 2 && sent == 5, "cancelled rows remain retryable without resubmission");
        var noPair = Path.Combine(folder, "Missing.w3g");
        File.WriteAllBytes(noPair, ReplayTests.DecoderFile("Missing", includePairs: false));
        var noWork = await service.PrepareFilesAsync([noPair], null, default);
        check(
            noWork.Games == 0
                && sent == 5
                && new MatchHistoryStore(history)
                    .Snapshot.Matches.Single(g => g.Match.FileName == "Missing.w3g")
                    .Match.Players.All(p => p.Recovery == RecoveryStatus.NoPair),
            "no starting pair is attributable across restart without any request"
        );
        var files = Enumerable.Range(0, 13).Select(i => Save($"Batch{i}", -i)).ToArray();
        var bulk = await service.PrepareFilesAsync(files, null, default);
        check(
            bulk is { Games: 13, Players: 26 }
                && bulk.Batches().Select(b => b.Length).SequenceEqual([12, 1])
                && sent == 5,
            "batch preview keeps games together without sending anything"
        );
        malformedBatch = true;
        await service.ConfirmRecoveryAsync(bulk);
        var retryBulk = await service.PrepareFilesAsync(files, null, default);
        check(
            sent == 6 && retryBulk.Players == 26,
            "a bad final index rejects the entire reply and stops later requests"
        );
        malformedBatch = false;
        await service.ConfirmRecoveryAsync(retryBulk);
        check(
            sent == 8
                && packets.TakeLast(2).Select(p => p.Length).SequenceEqual([24, 2])
                && retryBulk
                    .Files.Select(
                        (f, i) =>
                        {
                            var game = store.Snapshot.Matches.Single(g => g.Match.Id == f.MatchId).Match;
                            return game.Players.All(p => p.RemoteStartupVerified)
                                && game.Players[0].ReportedElo == (i == 12 ? 1531 : 1500 + i * 2)
                                && game.Players[1].ReportedElo == (i == 12 ? 1435 : 1401 + i * 2);
                        }
                    )
                    .All(valid => valid),
            "the same players and slots in different games receive their own counters across batch boundaries"
        );
    }
}
