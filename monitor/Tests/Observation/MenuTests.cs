using System.Text.Json;
using LobbyWatch;

internal static class MenuTests
{
    public static async Task Run()
    {
        int checks = 0;
        void Check(bool condition, string text)
        {
            if (!condition)
                throw new Exception(text);
            checks++;
            Console.WriteLine("PASS " + text);
        }
        var state = new MenuState();
        void Event(string type, object payload) =>
            state.Apply(JsonSerializer.Serialize(new { messageType = type, payload }));
        void Screen(string value) => Event("SetGlueScreen", new { screen = value });
        Check(!state.Snapshot.SuspendAutomatic, "late attachment starts unknown with polling fallback");
        state.TransportUnavailable("No transport yet");
        Check(
            state.Snapshot.Phase == MenuPhase.Unknown && !state.Snapshot.SuspendAutomatic,
            "transport loss without strong game evidence keeps ordinary polling"
        );
        Screen("DISABLED_SCREEN");
        Check(state.Snapshot.Phase == MenuPhase.Unknown, "disabled screen alone does not prove gameplay");
        Screen("MAIN_MENU");
        Check(state.Snapshot.SuspendAutomatic, "main menu suspends automatic checks");
        Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
        Check(
            !state.Snapshot.SuspendAutomatic && state.Snapshot.Phase == MenuPhase.Browser,
            "browser resumes automatic checks"
        );
        Event(
            "GameLobbySetup",
            new
            {
                isHost = true,
                mapData = new { mapName = "Fixture", mapPath = "Maps\\Fixture.w3x" },
                teamData = new { filledPlayableSlots = 2, playableSlots = 8 },
                players = new[] { new { name = "PRIVATE_PLAYER" } },
            }
        );
        Check(
            state.Snapshot.IsHost == true && state.Snapshot.FilledSlots == 2 && state.Snapshot.TotalSlots == 8,
            "lobby metadata extracts host and slot counts"
        );
        Check(
            !Json.Write(state.Snapshot).Contains("PRIVATE_PLAYER"),
            "player identity excluded from retained snapshot"
        );
        // One stay in a lobby has one number, whatever the game sends during it.
        var stays = new MenuState();
        void Glue(string value) =>
            stays.Apply(
                JsonSerializer.Serialize(new { messageType = "SetGlueScreen", payload = new { screen = value } })
            );
        void Room(string name, string file) =>
            stays.Apply(
                JsonSerializer.Serialize(
                    new
                    {
                        messageType = "GameLobbySetup",
                        payload = new { lobbyName = name, mapData = new { mapName = "Fixture", mapPath = file } },
                    }
                )
            );
        Check(stays.Snapshot.LobbyStay == 0 && !stays.Snapshot.LobbyPending, "no lobby, no stay");
        Glue("GAME_LOBBY");
        long firstStay = stays.Snapshot.LobbyStay;
        Check(
            firstStay > 0 && stays.Snapshot.LobbyPending,
            "the lobby screen starts a stay that waits for its players"
        );
        Room("Room", "C:/Fixture/Maps/Download/A.w3x");
        Check(
            stays.Snapshot.LobbyStay == firstStay && stays.Snapshot.LobbyPending,
            "the first setup message belongs to the stay the lobby screen started"
        );
        string roomSha = new('c', 40);
        stays.SettleLobby("Host#1234", roomSha);
        Check(
            !stays.Snapshot.LobbyPending && stays.Snapshot.Host == "Host#1234" && stays.Snapshot.LobbySha1 == roomSha,
            "players settle the lobby"
        );
        Room("Room", "C:/Fixture/Maps/Download/A~1.w3x");
        Check(
            stays.Snapshot is { MapFile: "C:/Fixture/Maps/Download/A~1.w3x", Host: "Host#1234", LobbyPending: false }
                && stays.Snapshot.LobbyStay == firstStay
                && stays.Snapshot.LobbySha1 == roomSha,
            "another path for the map is the same lobby and keeps its host and advertised hash"
        );
        Room("", "C:/Fixture/Maps/Download/A~1.w3x");
        Room("Room", "C:/Fixture/Maps/Download/A~1.w3x");
        Check(
            stays.Snapshot.LobbyStay == firstStay && stays.Snapshot.Host == "Host#1234",
            "a message without the lobby name is not another lobby"
        );
        Glue("LOADING_SCREEN");
        Glue("DISABLED_SCREEN");
        Check(
            stays.Snapshot.Phase == MenuPhase.Playing
                && stays.Snapshot.LobbyStay == firstStay
                && stays.Snapshot.LobbySha1 == roomSha,
            "the game continues the stay it started from"
        );
        Glue("SCORE_SCREEN");
        Glue("MULTIPLAYER_CUSTOM_GAMES_SETUP");
        Check(
            stays.Snapshot.LobbyStay == 0 && !stays.Snapshot.LobbyPending && stays.Snapshot.LobbySha1 == "",
            "leaving ends the stay"
        );
        Glue("GAME_LOBBY");
        long secondStay = stays.Snapshot.LobbyStay;
        Check(secondStay > firstStay, "the next lobby is another stay");
        Room("Room", "C:/Fixture/Maps/Download/A.w3x");
        stays.SettleLobby("Host#1234", roomSha);
        Room("Other room", "C:/Fixture/Maps/Download/A.w3x");
        Check(
            stays.Snapshot.LobbyStay > secondStay && stays.Snapshot is { Host: "", LobbySha1: "", LobbyPending: true },
            "another lobby name without the lobby screen closing is another lobby, and inherits nothing"
        );
        Glue("MULTIPLAYER_CUSTOM_GAMES_SETUP");
        Room("Other room", "C:/Fixture/Maps/Download/A~1.w3x");
        Check(
            stays.Snapshot is { Phase: MenuPhase.Browser, LobbyStay: 0 },
            "a late setup cannot undo an explicit return to the browser"
        );
        Glue("GAME_LOBBY");
        Room("Other room", "C:/Fixture/Maps/Download/A.w3x");
        long leftStay = stays.Snapshot.LobbyStay;
        stays.Apply("""{"messageType":"MultiplayerGameLeave","payload":{}}""");
        Room("Fixture invite", "C:/Fixture/Maps/Download/B.w3x");
        Check(
            stays.Snapshot
                is { Phase: MenuPhase.Lobby, LobbyName: "Fixture invite", LobbyPending: true, GameExited: false }
                && stays.Snapshot.LobbyStay > leftStay,
            "a distinguishable invite after leaving opens a new stay without a browser list"
        );
        var pathState = new MenuState();
        void MapPath(string value) =>
            pathState.Apply(
                JsonSerializer.Serialize(
                    new
                    {
                        messageType = "GameLobbySetup",
                        payload = new { mapData = new { mapName = "Fixture", mapPath = value } },
                    }
                )
            );
        string longMapPath = "C:/Fixture/Maps/Download/" + new string('a', 160) + "/Legion(1).w3x";
        MapPath(longMapPath);
        Check(
            pathState.Snapshot.MapFile == longMapPath
                && LocalMapPaths.Resolve(pathState.Snapshot.MapFile, @"C:\Fixture\Maps\Download")
                    == longMapPath.Replace('/', '\\'),
            "lobby file identity is not truncated to the 180-character display label limit"
        );
        MapPath("C:/Fixture/Maps/Download/Legion\n(1).w3x");
        Check(
            LocalMapPaths.Resolve(pathState.Snapshot.MapFile, @"C:\Fixture\Maps\Download") == null,
            "invalid path characters are rejected instead of silently selecting a different file"
        );
        MapPath(new string('x', 2049));
        Check(
            pathState.Snapshot.MapFile.Length == 0,
            "oversized lobby path is rejected without retaining or truncating identity"
        );
        CheckMessagePreview(Check);
        Event("LobbyCountdown", new { details = new { countdownActive = true } });
        Check(state.Snapshot.Countdown && !state.Snapshot.SuspendAutomatic, "countdown does not claim gameplay");
        Screen("LOADING_SCREEN");
        Event("LoadProgressUpdate", new { details = new { fillPercentage = 0.45 } });
        Check(
            state.Snapshot.SuspendAutomatic && state.Snapshot.LoadingPercent == 45,
            "loading suspends checks and exposes bounded progress"
        );
        state.TransportUnavailable("Connection interrupted while loading");
        Check(
            state.Snapshot.Phase == MenuPhase.Loading
                && state.Snapshot.SuspendAutomatic
                && state.Snapshot.LoadingPercent == 45,
            "transport loss preserves known loading state and progress"
        );
        Event("LoadProgressUpdate", new { details = new { fillPercentage = 500 } });
        Check(state.Snapshot.LoadingPercent == 45, "invalid progress rejected");
        Screen("DISABLED_SCREEN");
        Check(state.Snapshot.Phase == MenuPhase.Playing, "ordered loading-to-disabled transition identifies gameplay");
        state.TransportUnavailable("Socket disconnected");
        Check(
            state.Snapshot.Phase == MenuPhase.Playing
                && state.Snapshot.SuspendAutomatic
                && state.Snapshot.MapName == "Fixture",
            "disconnect cannot wake a known running game"
        );
        Event("GameList", new { games = Array.Empty<object>() });
        Event("MultiplayerGameCreateResult", new { details = new { success = false } });
        Check(
            state.Snapshot.Phase == MenuPhase.Playing,
            "background list and misleading failure message cannot resume gameplay checks"
        );
        state.TransportUnavailable("Direct socket reconnected; waiting for state events");
        Event("GameList", new { games = Array.Empty<object>() });
        Check(
            state.Snapshot.Phase == MenuPhase.Playing && state.Snapshot.SuspendAutomatic,
            "reconnect and background list preserve the gameplay pause"
        );
        Screen("NEW_UNKNOWN_SCREEN");
        Check(
            state.Snapshot.Phase == MenuPhase.Playing && state.Snapshot.SuspendAutomatic,
            "unrecognized screen cannot discard positive gameplay evidence"
        );
        Event("GameLobbySetup", new { });
        Check(state.Snapshot.Phase == MenuPhase.Playing, "late lobby snapshot cannot overwrite gameplay");
        Check(
            state.Apply("{\"messageType\":\"ExitedGame\",\"payload\":{\"\":\"\"}}"),
            "empty-key JSON is supported without PowerShell parsing failure"
        );
        Check(
            state.Snapshot.Phase == MenuPhase.Unknown && !state.Snapshot.SuspendAutomatic,
            "positive game exit releases preserved gameplay pause"
        );
        Event("UpdateScoreInfo", new { });
        Event("MultiplayerGameLeave", new { });
        Event("ExitedGame", new { });
        Check(
            state.Snapshot.Phase == MenuPhase.Results && state.Snapshot.SuspendAutomatic,
            "results screen remains quiet"
        );
        state.TransportUnavailable("Results connection interrupted");
        Screen("DISABLED_SCREEN");
        Check(
            state.Snapshot.Phase == MenuPhase.Results && state.Snapshot.SuspendAutomatic,
            "transport loss and unknown disabled screen preserve results pause"
        );
        Screen("MULTIPLAYER_CUSTOM_GAMES_SETUP");
        Check(
            state.Snapshot.Phase == MenuPhase.Browser
                && state.Snapshot.MapFile == ""
                && !state.Snapshot.SuspendAutomatic,
            "return to browser clears stale lobby context and resumes"
        );
        Screen("NEW_UNKNOWN_SCREEN");
        Check(
            !state.Snapshot.SuspendAutomatic && state.Snapshot.Phase == MenuPhase.Unknown,
            "unrecognized screens fall back instead of remaining paused"
        );
        Screen("MAIN_MENU");
        Event("GameList", new { games = Array.Empty<object>() });
        Check(state.Snapshot.Phase == MenuPhase.Browser, "a game list received on the socket identifies the browser");
        Check(!state.Apply("[]") && !state.Apply("{oops"), "malformed event envelopes rejected");
        Event("ChatMessage", new { content = "PRIVATE_CHAT" });
        Check(!Json.Write(state.Snapshot).Contains("PRIVATE_CHAT"), "chat body discarded");
        Check(
            !Json.Write(state.RecentMessages).Contains("PRIVATE_CHAT"),
            "default debug history omits private message bodies"
        );
        state.IncludeFullBodies = true;
        Check(state.RecentMessages.Count == 0, "enabling full bodies starts a fresh debug buffer");
        Event("ChatMessage", new { content = "PRIVATE_DEBUG_FIXTURE" });
        Check(
            state.RecentMessages.Single().FullBody
                && state.RecentMessages.Single().Body.Contains("PRIVATE_DEBUG_FIXTURE"),
            "explicit full-body mode makes messages inspectable"
        );
        Event("ChatMessage", new { content = new string('x', 100000) });
        Check(
            state.RecentMessages.Last().Truncated && state.RecentMessages.Last().Body.Length < 66000,
            "large debug bodies are visibly truncated"
        );
        for (int i = 0; i < 230; i++)
            Event("ChatMessage", new { content = new string('x', 12000) });
        Check(
            state.RecentMessages.Count <= 200 && state.RecentMessages.Sum(m => m.Body.Length) <= 2 * 1024 * 1024,
            "debug history respects both message-count and memory bounds"
        );
        state.IncludeFullBodies = false;
        Check(state.RecentMessages.Count == 0, "disabling full bodies clears retained private debug messages");
        Screen("LOADING_SCREEN");
        Screen("DISABLED_SCREEN");
        state.Unavailable("Process changed or explicit stop");
        Check(
            state.Snapshot.Phase == MenuPhase.Unknown
                && !state.Snapshot.SuspendAutomatic
                && state.Snapshot.MapName == "",
            "explicit reset clears stale state and metadata"
        );

        var replay = new MenuState();
        var transitions = new List<MenuPhase>();
        foreach (
            string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "menu-transitions.jsonl"))
        )
        {
            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.GetProperty("from_game").GetBoolean())
                continue;
            var old = replay.Snapshot.Phase;
            CheckApply(replay.Apply(doc.RootElement.GetProperty("message").GetRawText()));
            if (old != replay.Snapshot.Phase)
                transitions.Add(replay.Snapshot.Phase);
        }
        Check(
            transitions.Count(p => p == MenuPhase.Loading) == 2
                && transitions.Count(p => p == MenuPhase.Playing) == 2
                && transitions.Count(p => p == MenuPhase.Results) == 2,
            "both sanitized real walkthroughs reproduce loading/gameplay/results"
        );
        Check(
            replay.Snapshot.Phase == MenuPhase.Results && replay.Snapshot.SuspendAutomatic,
            "the final game broadcast with a recognized phase is the results screen"
        );
        checks += await MenuTransportTests.Run();
        Console.WriteLine($"{checks} menu checks passed.");
    }

    static void CheckMessagePreview(Action<bool, string> check)
    {
        var menu = new MenuState();
        menu.Apply(
            """
            {"messageType":"SetGlueScreen","payload":{"screen":"LOADING_SCREEN\u202e"}}
            """
        );
        var screen = menu.RecentMessages.Last();
        using var screenBody = JsonDocument.Parse(screen.Body);
        check(
            menu.Snapshot.Phase == MenuPhase.Unknown
                && screen.Summary == "LOADING_SCREEN"
                && screenBody.RootElement.GetProperty("selected_fields").GetProperty("screen").GetString()
                    == "LOADING_SCREEN",
            "a sanitized screen preview cannot establish a phase from a different wire name"
        );

        menu.Apply(
            """
            {"messageType":"GameLobbySetup","payload":{"lobbyName":"Room","isHost":false,"mapData":{"mapName":"Fixture\u202e Title","mapPath":"Maps\\Download\\Example\nMap.w3x"},"teamData":{"filledPlayableSlots":9,"playableSlots":8},"players":[{"name":"PRIVATE_ROSTER_FIXTURE"}]}}
            """
        );
        var lobby = menu.RecentMessages.Last();
        using var lobbyBody = JsonDocument.Parse(lobby.Body);
        var lobbyFields = lobbyBody.RootElement.GetProperty("selected_fields");
        check(
            menu.Snapshot
                is {
                    Phase: MenuPhase.Lobby,
                    MapName: "Fixture Title",
                    MapFile: "Maps\\Download\\Example\nMap.w3x",
                    IsHost: false,
                    FilledSlots: null,
                    TotalSlots: null
                }
                && lobby.Summary == "Fixture Title"
                && lobbyFields.GetProperty("map_name").GetString() == lobby.Summary
                && lobbyFields.GetProperty("map_file").GetString() == @"Maps\Download\ExampleMap.w3x"
                && !lobbyFields.GetProperty("is_host").GetBoolean()
                && lobbyFields.GetProperty("filled_slots").GetInt32() == 9
                && lobbyFields.GetProperty("total_slots").GetInt32() == 8
                && !lobby.Body.Contains("PRIVATE_ROSTER_FIXTURE"),
            "lobby preview removes unsafe display characters and retains the independently reported counts without the roster"
        );

        menu.Apply("""{"messageType":"LobbyCountdown","payload":{"details":{"countdownActive":"true"}}}""");
        var countdown = menu.RecentMessages.Last();
        using var countdownBody = JsonDocument.Parse(countdown.Body);
        check(
            !menu.Snapshot.Countdown
                && countdown.Summary == "Countdown inactive"
                && countdownBody.RootElement.GetProperty("selected_fields").GetProperty("active").ValueKind
                    == JsonValueKind.Null,
            "a non-Boolean countdown value stays absent in the preview and cannot start the game"
        );

        menu.Apply("""{"messageType":"LobbyCountdown","payload":{"details":{"countdownActive":true}}}""");
        menu.Apply("""{"messageType":"LoadProgressUpdate","payload":{"details":{"fillPercentage":0.456}}}""");
        var loading = menu.RecentMessages.Last();
        using var loadingBody = JsonDocument.Parse(loading.Body);
        check(
            menu.Snapshot is { Phase: MenuPhase.Loading, LoadingPercent: 46 }
                && loading.Summary == "46%"
                && loadingBody.RootElement.GetProperty("selected_fields").GetProperty("fill_percentage").GetDouble()
                    == 0.456,
            "loading state and summary round the same fraction retained in the preview"
        );
    }

    static void CheckApply(bool valid)
    {
        if (!valid)
            throw new Exception("Sanitized fixture rejected");
    }
}
