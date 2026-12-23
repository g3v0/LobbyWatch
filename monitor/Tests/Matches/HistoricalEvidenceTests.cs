using System.Security.Cryptography;
using System.Text.Json;
using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

// Reopen synthetic records to check how historical evidence survives upgrades.
static class HistoricalEvidenceTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool pass, string detail)
        {
            if (!pass)
                throw new InvalidOperationException(detail);
            checks++;
        }
        var root = Directory.CreateTempSubdirectory("LobbyWatch-History-");
        try
        {
            var tag = BattleTag.TryParse("Fixture#1234", out var owner)
                ? owner!
                : throw new InvalidOperationException();
            var when = new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);
            var player = new MatchPlayer(tag.Display, 1, 0, 0, 1500, 10, 5, 0, false) { MigratedStartup = true };
            var other = new MatchPlayer("Other#2222", 2, 1, 4, null, null, null, null, false);
            var match = new RecordedMatch(
                new('a', 64),
                new('b', 64),
                "fixture.w3g",
                when,
                when,
                "Legion TD",
                LegionReplayMaps.OriginalHf9,
                "Legion TD",
                LegionReplayMaps.CounterProfile,
                1800000,
                true,
                "Fixture teams",
                [player, other],
                null,
                "No explicit outcome"
            )
            {
                ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
            };
            var after = new LegionSaveSnapshot("", new('c', 64), when.AddSeconds(-10))
            {
                Historical = new(11, 6, 5, 0, 1525, 1, 2, 0),
            };
            var final = new LegionFinalSave(tag.Display, after);
            var path = Path.Combine(root.FullName, "history.json");
            var store = new MatchHistoryStore(path);
            store.Import([match with { FinalSave = final }]);
            var reopened = new MatchHistoryStore(path);
            Check(
                reopened.Document.SchemaVersion == 11
                    && reopened.Snapshot.Matches.Single().WinnerTeam == 0
                    && reopened.Snapshot.GetLatestElo(tag)
                        is { Origin: EloOrigin.OwnerSave, Elo: 1525, StartingElo: 1500, Online: false },
                "historical results and opening provenance survive a restart"
            );
            Check(
                reopened.Snapshot.PlayerRecord(tag, null).Overall.Wins == 1
                    && reopened.Import([match with { FileName = "renamed.w3g" }]) == 0
                    && reopened.Snapshot.GetEloHistory(tag).Count == 1,
                "a duplicate does not lose or double count historical evidence"
            );
            var left = match with
            {
                FinalSave = final with { Snapshot = after with { Historical = new(11, 5, 6, 1, 1475, 0, 2, 0) } },
            };
            var leaver = new MatchLedger([left], [], []);
            Check(
                leaver.Matches.Single().WinnerTeam == null
                    && leaver.Matches.Single().LeftEarly(player)
                    && leaver.PlayerRecord(tag, null).Overall.Losses == 1
                    && leaver.GetLatestElo(tag).Elo == 1475,
                "an attributable historical departure counts only the owner's loss"
            );
            var before = new LegionSaveSnapshot("", new('d', 64), when.AddHours(-1))
            {
                Historical = new(10, 5, 5, 0, 1500, 0, 2, 0),
            };
            var receipt = new LegionLiveReceipt(
                Guid.NewGuid().ToString("N"),
                LegionReplayMaps.Supported[0].Sha256,
                tag.Display,
                [tag.Display, other.BattleTag],
                when.AddMinutes(-30),
                when,
                when,
                before,
                after
            );
            var migrated = new MatchHistoryStore(Path.Combine(root.FullName, "receipt.json"));
            migrated.InitializeCopy(new MatchHistoryDocument(11, [match], [], [], new()) { LiveCaptures = [receipt] });
            migrated = new MatchHistoryStore(Path.Combine(root.FullName, "receipt.json"));
            Check(
                migrated.Snapshot.GetLatestElo(tag).Elo == 1525
                    && migrated.Snapshot.PlayerRecord(tag, null).Overall.Wins == 1,
                "historical before and after evidence binds across restart"
            );
            Check(
                new MatchLedger([match, match with { Id = new('f', 64) }], [], [], liveCaptures: [receipt]).Matches.All(
                    g => g.LiveResult == null
                ),
                "ambiguous saves cannot establish a result"
            );
            Check(new MatchLedger([], [], []).GetLatestElo(tag).Gap == EloGap.NoHistory, "no player history");
        }
        finally
        {
            root.Delete(true);
        }
        Console.WriteLine($"{checks} historical evidence checks passed");
    }
}
