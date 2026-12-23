using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

static class LobbyPlayerTests
{
    public static string Message(params object[] rows) =>
        JsonSerializer.Serialize(new { messageType = "GameLobbySetup", payload = new { players = rows } });

    public static object Human(string name = "Fixture#1234", int slot = 0, int id = 1) =>
        new
        {
            name,
            slot,
            id,
            slotStatus = 2,
            slotType = 0,
            team = 0,
            isSelf = true,
            isObserver = false,
            playerRegion = "EU",
            gatewayId = 20,
        };

    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
        }
        BattleTag Parse(string text)
        {
            Check(BattleTag.TryParse(text, out var tag), "valid full BattleTag");
            return tag!;
        }
        var tag = Parse("Fixture#1234");
        Check(
            tag.Key == Parse("fixture#1234").Key && tag.Display == "Fixture#1234",
            "case independent key preserves spelling"
        );
        BattleTag.TryParse("fixture#1234", out var lower);
        Check(tag == lower && tag.GetHashCode() == lower!.GetHashCode(), "value equality follows the account key");
        Check(tag.Key != Parse("Fixture#12345").Key, "discriminator is part of identity");
        Check(Parse("Ｆixture#1234").Key != tag.Key, "Unicode compatibility lookalikes are not merged");
        foreach (string name in new[] { "별구름#1234", "Север#3456", "夜桜#5678", "Cafe\u0301#9090", "𠮷川#9012" })
            Check(
                LobbyPlayers.TryParse(Message(Human(name)), out var unicodeRoster)
                    && unicodeRoster.Single().Identity?.Display == name,
                "a Unicode account keeps its exact spelling, including supplementary characters"
            );
        Check(
            Parse("Север#3456") == Parse("сЕВЕР#3456") && Parse("Север#3456") != Parse("Cевер#3456"),
            "Cyrillic case folds without merging lookalike Latin letters"
        );
        Check(
            PlayerName.MatchesSearch("별구름#1234", "별구".Normalize(System.Text.NormalizationForm.FormD))
                && PlayerName.MatchesSearch("Cafe\u0301#9090", "FÉ")
                && PlayerName.MatchesSearch("Север#3456", "ЕВЕР")
                && !PlayerName.MatchesSearch("Север#3456", "Cевер")
                && !PlayerName.MatchesSearch("𠮷川#9012", "\ud800"),
            "Unicode searches accept equivalent spellings and retain distinct scripts"
        );
        Check(
            !LobbyPlayers.TryParse(Message(Human()).Replace("Fixture", "A\\ud800"), out _),
            "reject an invalid escaped surrogate safely"
        );
        foreach (string invalid in new[] { "A\ud800#1234", "B\udc00#1234", "a\ufffd#1234", "A\U000e0001#1234" })
            Check(
                !BattleTag.TryParse(invalid, out _),
                "reject malformed, replacement and hidden formatting characters"
            );
        foreach (
            string invalid in new[]
            {
                "Fixture",
                "Fixture#",
                "#1234",
                " Fixture#1234",
                "Fixture#1234 ",
                "F#12#34",
                "F#１２３４",
                "F#1",
                "F#1234567890123",
                "Fi\nxture#1234",
                "Fi\u202exture#1234",
            }
        )
            Check(!BattleTag.TryParse(invalid, out _), "invalid identity rejected");
        Check(
            LobbyPlayers.TryParse(Message(Human()), out var players)
                && players.Count == 1
                && players[0].Identity?.Key == tag.Key
                && players[0].Region == "EU"
                && players[0].Gateway == "20",
            "human identity and region parsed"
        );
        string colored = Message(Human(slot: 5)).Replace("\"team\":0", "\"team\":0,\"color\":23");
        Check(
            LobbyPlayers.TryParse(colored, out players) && players[0] is { Slot: 5, ColorIndex: 23 },
            "the saved player carries the lobby color separately from the slot"
        );
        foreach (
            string unknown in new[]
            {
                Message(Human()),
                colored.Replace("\"color\":23", "\"color\":24"),
                colored.Replace("\"color\":23", "\"color\":\"blue\""),
                colored.Replace("\"isObserver\":false", "\"isObserver\":true"),
            }
        )
            Check(
                LobbyPlayers.TryParse(unknown, out players) && players.Single().ColorIndex == null,
                "a missing, invalid or observer color leaves the player in the roster without a swatch"
            );
        var computer = new
        {
            name = "Fake#1234",
            slot = 1,
            slotStatus = 2,
            slotType = 1,
        };
        var open = new
        {
            slot = 2,
            slotStatus = 0,
            slotType = 0,
        };
        Check(
            LobbyPlayers.TryParse(Message(Human(), computer, open), out players) && players.Count == 1,
            "computers and open slots ignored even with a tag"
        );
        Check(
            LobbyPlayers.TryParse(Message(Human("Nickname")), out players) && players[0].Identity == null,
            "nickname stays session only"
        );
        Check(
            LobbyPlayers.TryParse(Message(Human()).Replace("\"gatewayId\":20", "\"gatewayId\":0"), out players)
                && players[0].Identity == null,
            "LAN or missing service context cannot bind an account"
        );
        Check(
            LobbyPlayers.TryParse(Message(Human(), Human("fixture#1234", 1, 2)), out players)
                && players.All(p => p.Identity == null),
            "duplicate account identity is ambiguous"
        );
        Check(
            LobbyPlayers.TryParse(Message(Human(), Human("Other#9999", 1)), out players)
                && players.All(p => p.Identity == null),
            "duplicate session player ID is ambiguous"
        );
        Check(
            !LobbyPlayers.TryParse(Message(Human(), Human("Other#9999")), out _),
            "duplicate slot invalidates roster"
        );
        Check(LobbyPlayers.TryParse(Message(), out players) && players.Count == 0, "empty full snapshot clears roster");
        foreach (
            string bad in new[]
            {
                "[]",
                "{",
                "null",
                Message(new { slot = "bad" }),
                Message(Human()).Replace("\"messageType\"", "\"message\""),
                Message(Human()).Replace("\"team\":0", "\"team\":{}"),
                new string(' ', 2 * 1024 * 1024 + 1),
            }
        )
            Check(!LobbyPlayers.TryParse(bad, out _), "malformed or client envelope rejected");
        Check(
            !LobbyPlayers.TryParse(
                Message(Enumerable.Range(0, 33).Select(i => Human(slot: i, id: i)).ToArray()),
                out _
            ),
            "roster bound enforced"
        );
        var roster = new PlayerRoster();
        var start = DateTimeOffset.UtcNow;
        void Phase(MenuPhase phase, int seconds, string message = "{}") =>
            roster.Apply(message, new(phase), 1, start.AddSeconds(seconds));
        var vacancy = new
        {
            slot = 3,
            slotStatus = 0,
            slotType = 0,
            team = 1,
            color = 9,
        };
        var closed = new
        {
            slot = 4,
            slotStatus = 1,
            slotType = 0,
            team = 1,
        };
        var observer = new
        {
            slot = 5,
            slotStatus = 0,
            slotType = 0,
            team = 1,
            isObserver = true,
        };
        var cpu = new
        {
            slot = 6,
            slotStatus = 2,
            slotType = 1,
            team = 1,
        };
        var first = new
        {
            slot = 1,
            slotStatus = 0,
            slotType = 0,
            team = 0,
        };
        Phase(MenuPhase.Lobby, 0, Message(Human(), vacancy, closed, observer, cpu, first, open));
        var initial = roster.Snapshot;
        Check(
            initial.OpenSlots is [{ Slot: 1, Team: 0, ColorIndex: null }, { Slot: 3, Team: 1, ColorIndex: 9 }]
                && initial.Players.Count == 1,
            "only explicit open, non-observer slots with a team join the display layout"
        );
        Phase(MenuPhase.Lobby, 0, Message(first, Human(), closed, observer, cpu, vacancy, open));
        Check(roster.Snapshot.Revision == initial.Revision, "reordering equivalent seats does not redraw the roster");
        Phase(MenuPhase.Lobby, 0, Message(first, Human(), closed, observer, cpu, vacancy with { color = 24 }, open));
        Check(
            roster.Snapshot.Revision > initial.Revision && roster.Snapshot.OpenSlots[1].ColorIndex == null,
            "a color-only change redraws the open row and an invalid color leaves its position intact"
        );
        long beforeClose = roster.Snapshot.Revision;
        Phase(MenuPhase.Lobby, 0, Message(Human(), vacancy with { color = 24 }));
        Check(
            roster.Snapshot.Revision > beforeClose
                && roster.Snapshot.RosterKey == initial.RosterKey
                && roster.Snapshot.OpenSlots is [{ Slot: 3 }],
            "closing a seat changes the display without changing player identity"
        );
        Phase(MenuPhase.Lobby, 0, Message(Human(), Human("Guest#1111", 3, 2), first));
        Check(
            roster.Snapshot.OpenSlots is [{ Slot: 1 }] && roster.Snapshot.Players.Count == 2,
            "a joining player replaces the vacancy without an extra player record"
        );
        Phase(MenuPhase.Loading, 0);
        Check(roster.Snapshot.Frozen && roster.Snapshot.OpenSlots is [{ Slot: 1 }], "loading preserves empty seats");
        Phase(MenuPhase.Lobby, 0, Message(Human(), first, first));
        Check(
            roster.Snapshot.OpenSlots.Count == 0 && roster.Snapshot.Players.Count == 0,
            "malformed updates clear both seats and people"
        );
        var tracker = new PostGameReviewTracker();
        var opponent = new
        {
            slot = 4,
            slotStatus = 2,
            slotType = 0,
            team = 1,
            id = 2,
            name = "Opponent#1234",
            gatewayId = 20,
        };
        Phase(MenuPhase.Lobby, 0, Message(Human(), first, opponent, vacancy));
        tracker.Observe(MenuPhase.Lobby, roster.Snapshot, 1, start);
        tracker.Observe(MenuPhase.Playing, roster.Snapshot, 1, start);
        var ended = tracker.FinishGame(start.AddMinutes(20));
        Check(
            ended is { Players.Count: 2, OpenSlots.Count: 2 }
                && MatchReviewView.Waiting(ended).OpenSlots is [_, { ColorIndex: 9 }],
            "the observed game and its review keep the seats separate from the two human players"
        );
        Phase(MenuPhase.Lobby, 0, Message(Human()));
        Phase(MenuPhase.Playing, 1);
        Check(roster.LastPlayed == null, "a game in progress is not the last finished game");
        Phase(MenuPhase.Results, 2);
        Phase(MenuPhase.Lobby, 3, Message(Human("FixtureNext#3101")));
        Phase(MenuPhase.Playing, 4);
        Check(roster.LastPlayed is [{ Name: "Fixture#1234" }], "last roster survives the next lobby and game");
        Phase(MenuPhase.Results, 5);
        Check(
            roster.LastPlayed is [{ Name: "FixtureNext#3101" }] && roster.FinishedUtc == start.AddSeconds(5),
            "score screen replaces the last roster"
        );
        Console.WriteLine($"{checks} lobby-player checks passed.");
    }
}
