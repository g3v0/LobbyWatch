using System.Text.Json;

namespace LobbyWatch;

public enum MenuPhase
{
    Unknown,
    Menus,
    Browser,
    Lobby,
    Loading,
    Playing,
    Results,
}

/// <summary>The last compatible selected listing and its native-read hash before a lobby stay.</summary>
public sealed record SelectedListingEvidence(string LobbyName, string MapFile, string Sha1, DateTimeOffset ReadUtc);

public sealed record MenuSnapshot(
    MenuPhase Phase = MenuPhase.Unknown,
    string Detail = "Waiting for menu events",
    string MapName = "",
    string MapFile = "",
    bool? IsHost = null,
    int? FilledSlots = null,
    int? TotalSlots = null,
    int? LoadingPercent = null,
    bool Countdown = false,
    long Messages = 0
)
{
    public string LobbyName { get; init; } = "";
    public Wc3.SimpleApi.GameListing? JoinedListing { get; init; }
    public string Host { get; init; } = "";
    public string LobbySha1 { get; init; } = "";
    public string RecordingKey { get; init; } = "";
    public string RecordingSha1 { get; init; } = "";
    public string ResumedVisitId { get; init; } = "";
    public bool AttachedDuringPlay { get; init; }
    public bool AttachedInLobby { get; init; }
    public SelectedListingEvidence? BeforeJoin { get; init; }

    /// <summary>The settled lobby contradicted the selected listing for this stay.</summary>
    public bool BeforeJoinWithdrawn { get; init; }

    /// <summary>Numbers one stay in a lobby, from entering it until leaving it or the game ending; 0 outside one.
    /// Everything that means "this lobby" keys on it. It changes only when the lobby does: not when the game
    /// reports another path for the same map, and not when the players, host or advertised hash become known.</summary>
    public long LobbyStay { get; init; }

    /// <summary>The game has not sent this lobby's players yet. Its first setup message names the map by the
    /// host's file name; the game then settles which local file that is, which may be a copy saved under another
    /// name, and sends the players. Until then the reported path says nothing about the lobby's map.</summary>
    public bool LobbyPending { get; init; }
    public string GameReportedPath { get; init; } = "";

    /// <summary>A display-only title from a map report received before Warcraft's current phase could be established.</summary>
    public string LastReportedMapTitle { get; init; } = "";
    public bool HostFileOnly { get; init; }

    /// <summary>How long a lobby may stay pending before its reported path is used as it is.</summary>
    public static readonly TimeSpan SettleLimit = TimeSpan.FromSeconds(10);
    public bool GameExited { get; init; }
    public bool LobbyLeft { get; init; }
    public bool SuspendAutomatic =>
        Phase is MenuPhase.Menus or MenuPhase.Loading or MenuPhase.Playing or MenuPhase.Results;
    public string Label =>
        Phase switch
        {
            MenuPhase.Menus => "Menus",
            MenuPhase.Browser => "Custom-game list",
            MenuPhase.Lobby => "Lobby",
            MenuPhase.Loading => "Loading",
            MenuPhase.Playing => "Playing",
            MenuPhase.Results => "Results",
            _ => "State unknown",
        };
    public string Summary =>
        Label
        + (MapName.Length > 0 ? " · " + GameText.Plain(MapName) : "")
        + (Phase == MenuPhase.Lobby && TotalSlots.HasValue ? $" · {FilledSlots}/{TotalSlots} slots" : "")
        + (Phase == MenuPhase.Lobby && IsHost == true ? " · Hosting" : "")
        + (Phase == MenuPhase.Lobby && Countdown ? " · Starting…" : "")
        + (Phase == MenuPhase.Loading && LoadingPercent.HasValue ? $" · {LoadingPercent}%" : "");
}

// The observer retains only these selected fields, never whole payloads or player/chat data.
// Calls are serialized by MenuObserver. The class is also usable for deterministic replay tests.
public sealed class MenuState
{
    internal string LastMessageType { get; private set; } = "";
    internal string DownloadFile { get; private set; } = "";
    public MenuSnapshot Snapshot { get; private set; } = new();
    public Dictionary<string, long> EventCounts { get; } = new(StringComparer.Ordinal);
    readonly Queue<MenuMessage> messages = new();
    long sequence,
        stays;
    int retainedCharacters;
    bool fullBodies;
    bool awaitingInitialPhase = true;
    DateTimeOffset? initialDisabledScreen,
        initialGameUiActive,
        gamePhaseObserved;
    DateTimeOffset connectionOpened;

    sealed record LoadingMap(string Name, string File, DateTimeOffset Received, bool Conflicting = false);

    LoadingMap? pendingMap;
    (string Name, string File)? departedLobby;
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    public IReadOnlyList<MenuMessage> RecentMessages => messages.ToArray();
    public bool IncludeFullBodies
    {
        get => fullBodies;
        set
        {
            if (fullBodies != value)
            {
                fullBodies = value;
                ClearMessages();
            }
        }
    }

    public void ClearMessages()
    {
        messages.Clear();
        retainedCharacters = 0;
    }

    void Keep(string direction, string type, string summary, string body, bool full)
    {
        bool truncated = body.Length > 65536;
        if (truncated)
            body = body[..65536] + "\n[Message truncated at 64K characters]";
        var item = new MenuMessage(++sequence, DateTime.UtcNow, direction, type, summary, body, full, truncated);
        messages.Enqueue(item);
        retainedCharacters += body.Length;
        while (messages.Count > 200 || retainedCharacters > 2 * 1024 * 1024)
            retainedCharacters -= messages.Dequeue().Body.Length;
    }

    public void Unavailable(string detail)
    {
        ClearMapCandidate();
        awaitingInitialPhase = false;
        if (Snapshot.Phase != MenuPhase.Unknown || Snapshot.Detail != detail)
            Keep("Observer", "ObserverStatus", detail, detail, false);
        departedLobby = null;
        DownloadFile = "";
        Snapshot = new(Detail: detail, Messages: Snapshot.Messages);
    }

    bool HasStrongPause => Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing or MenuPhase.Results;
    internal bool CanReadRecording =>
        Snapshot.RecordingKey.Length == 0
        && (awaitingInitialPhase || Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing);

    internal void AttachRecording(Replays.RecordingSetup setup, LobbyVisit? saved, DateTimeOffset now)
    {
        bool late = Snapshot.LobbyStay == 0;
        if (
            pendingMap is { } candidate
            && (candidate.Conflicting || !MapFileNames.SameRelease(candidate.File, setup.Map.Path))
        )
            ClearMapCandidate();
        ObserveGamePhase(Snapshot.Phase == MenuPhase.Loading ? MenuPhase.Loading : MenuPhase.Playing, now);
        Snapshot = Snapshot with
        {
            LobbyStay = late ? ++stays : Snapshot.LobbyStay,
            AttachedDuringPlay = late || saved != null || Snapshot.AttachedDuringPlay,
            RecordingKey = setup.Key,
            RecordingSha1 = setup.Map.Sha1,
            ResumedVisitId = saved?.Id ?? "",
            LobbyName = Snapshot.LobbyName.Length > 0 ? Snapshot.LobbyName : setup.LobbyName,
            MapFile = Snapshot.MapFile.Length > 0 ? Snapshot.MapFile : setup.Map.Path,
            MapName =
                Snapshot.MapName.Length > 0 ? Snapshot.MapName
                : saved is { MapName.Length: > 0 } ? saved.MapName
                : Display(MapFileNames.Leaf(setup.Map.Path)),
            Host =
                Snapshot.Host.Length > 0 ? Snapshot.Host
                : saved is { Host.Length: > 0 } ? saved.Host
                : setup.Map.Host,
            LobbySha1 = saved?.Sha1 ?? Snapshot.LobbySha1,
            BeforeJoin = saved?.BeforeJoin ?? Snapshot.BeforeJoin,
        };
    }

    // A transport interruption is not evidence that the same game process ended
    // its match. Keep a confirmed pause until an explicit game/menu transition.
    public void TransportUnavailable(string detail)
    {
        if (!HasStrongPause)
        {
            Unavailable(detail);
            return;
        }
        ClearMapCandidate();
        if (Snapshot.Detail != detail)
            Keep("Observer", "ObserverStatus", detail, detail, false);
        Snapshot = Snapshot with { Detail = detail };
    }

    internal void Connected(string detail)
    {
        TransportUnavailable(detail);
        connectionOpened = DateTimeOffset.UtcNow;
        awaitingInitialPhase = Snapshot.Phase == MenuPhase.Unknown;
    }

    void UnknownScreen(string description)
    {
        if (HasStrongPause)
            TransportUnavailable(description + "; automatic checks remain paused");
        else
        {
            bool initial = awaitingInitialPhase;
            Unavailable(description + "; ordinary polling");
            awaitingInitialPhase = initial;
        }
    }

    static JsonElement Get(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;

    static string String(JsonElement node, string name) =>
        Get(node, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";

    static bool? Boolean(JsonElement node, string name) =>
        Get(node, name).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };

    static int? Number(JsonElement node, string name) =>
        Get(node, name) is { ValueKind: JsonValueKind.Number } value
        && value.TryGetInt32(out int n)
        && n is >= 0 and <= 100
            ? n
            : null;

    static double? Fraction(JsonElement node, string name) =>
        Get(node, name) is { ValueKind: JsonValueKind.Number } value
        && value.TryGetDouble(out double n)
        && double.IsFinite(n)
        && n is >= 0 and <= 1
            ? n
            : null;

    static string Display(string text) =>
        new(text.Where(c => !char.IsControl(c) && c != '\u202e' && c != '\u202d').Take(180).ToArray());

    // File identity must reach the path validator unchanged, not as a shortened
    // display label. Reject oversized metadata rather than resolving its prefix.
    static string FileIdentity(string text) => text.Length <= LocalMapPaths.MaximumMetadataLength ? text : "";

    public bool Apply(string json) => Apply(json, DateTimeOffset.UtcNow);

    internal bool Apply(string json, DateTimeOffset received)
    {
        if (json.Length > 2 * 1024 * 1024)
            return false;
        try
        {
            using var document = JsonDocument.Parse(json, new() { MaxDepth = 32 });
            var root = document.RootElement;
            string kind = String(root, MenuMessage.TypeProperty);
            if (kind.Length is 0 or > 80 || !kind.All(char.IsAsciiLetterOrDigit))
                return false;
            LastMessageType = kind;
            if (EventCounts.Count < 256 || EventCounts.ContainsKey(kind))
                EventCounts[kind] = EventCounts.GetValueOrDefault(kind) + 1;
            Snapshot = Snapshot with { Messages = Snapshot.Messages + 1 };
            var data = Get(root, MenuMessage.PayloadProperty);
            string summary = "Payload hidden; enable full bodies to inspect future messages";
            object? selected = null;
            switch (kind)
            {
                case MenuMessageTypes.SetGlueScreen:
                    string screen = String(data, "screen");
                    Screen(screen, received);
                    summary = Display(screen);
                    selected = new { screen = summary };
                    break;
                case MenuMessageTypes.GameList:
                    // Lists may still arrive during a transition. They must not wake a known game.
                    if (
                        Get(data, "games").ValueKind == JsonValueKind.Array
                        && Snapshot.Phase
                            is MenuPhase.Unknown
                                or MenuPhase.Browser
                                or MenuPhase.Menus
                                or MenuPhase.Results
                    )
                        Transition(MenuPhase.Browser);
                    break;
                case MenuMessageTypes.ShowDownloadModal:
                    DownloadFile = FileIdentity(String(data, "fileName"));
                    break;
                case MenuMessageTypes.HideDownloadModal:
                    DownloadFile = "";
                    break;
                case MenuMessageTypes.GameLobbySetup:
                    var setup = ObserveLobbySetup(data, json, received);
                    summary = setup.MapName;
                    selected = new
                    {
                        map_name = setup.MapName,
                        map_file = Display(setup.RawMapPath),
                        is_host = setup.IsHost,
                        filled_slots = setup.FilledSlots,
                        total_slots = setup.TotalSlots,
                    };
                    break;
                case MenuMessageTypes.LobbyCountdown:
                    bool? active = Boolean(Get(data, "details"), "countdownActive");
                    summary = active == true ? "Countdown active" : "Countdown inactive";
                    selected = new { active };
                    if (awaitingInitialPhase && active == true)
                        Transition(MenuPhase.Lobby);
                    if (Snapshot.Phase == MenuPhase.Lobby)
                        Snapshot = Snapshot with { Countdown = active == true };
                    break;
                case MenuMessageTypes.LoadProgressUpdate:
                    double? fraction = Fraction(Get(data, "details"), "fillPercentage");
                    double? percent = fraction is double progress ? Math.Round(progress * 100) : null;
                    summary = percent is double displayed ? $"{displayed}%" : "Loading progress";
                    selected = new { fill_percentage = fraction };
                    if (
                        percent is double rounded
                        && (awaitingInitialPhase || Snapshot.Countdown || Snapshot.Phase == MenuPhase.Loading)
                    )
                    {
                        ObserveGamePhase(MenuPhase.Loading, received);
                        Snapshot = Snapshot with { LoadingPercent = (int)rounded };
                    }
                    break;
                case MenuMessageTypes.UpdateLoadingScreenInfo:
                    ObserveLoadingMap(Get(data, "gameData"), received);
                    break;
                case MenuMessageTypes.IsGameUiActive:
                    if (
                        Snapshot.Phase == MenuPhase.Loading
                        && received >= connectionOpened
                        && String(data, "isActive") == "true"
                    )
                        ObserveGamePhase(MenuPhase.Playing, received);
                    else if (awaitingInitialPhase || Snapshot.Phase == MenuPhase.Playing && gamePhaseObserved == null)
                    {
                        initialGameUiActive = String(data, "isActive") == "true" ? received : null;
                        if (
                            initialGameUiActive != null
                            && initialDisabledScreen is { } disabled
                            && Recent(disabled, received)
                        )
                            ObserveGamePhase(MenuPhase.Playing, received);
                    }
                    break;
                case MenuMessageTypes.UpdateScoreInfo:
                    Transition(MenuPhase.Results);
                    break;
                case MenuMessageTypes.MultiplayerGameLeave:
                case MenuMessageTypes.ExitedGame:
                    ClearMapCandidate();
                    awaitingInitialPhase = false;
                    if (Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing)
                    {
                        Unavailable("Game ended; waiting for menu state");
                        Snapshot = Snapshot with { GameExited = true };
                    }
                    else if (Snapshot.Phase == MenuPhase.Lobby)
                    {
                        var oldLobby = (Snapshot.LobbyName, Snapshot.MapFile);
                        Unavailable("Lobby left; waiting for menu state");
                        Snapshot = Snapshot with { LobbyLeft = true };
                        departedLobby = oldLobby;
                    }
                    break;
                case MenuMessageTypes.LoggedOut:
                    Transition(MenuPhase.Menus);
                    break;
                case MenuMessageTypes.MultiplayerGameCreateResult:
                    // This also appeared with success=false after successful game loading.
                    // It is not a reliable failure/game-end signal by itself.
                    break;
            }
            string body = fullBodies
                ? root.GetRawText()
                : JsonSerializer.Serialize(
                    new { type = kind, selected_fields = selected ?? new { payload_omitted = true } },
                    Pretty
                );
            Keep("Game → menu", kind, summary, body, fullBodies);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    readonly record struct LobbySetup(
        string MapName,
        string RawMapPath,
        bool? IsHost,
        int? FilledSlots,
        int? TotalSlots
    );

    static LobbySetup ReadLobbySetup(JsonElement data, JsonElement map, string? rawMapPath = null)
    {
        var teams = Get(data, "teamData");
        return new(
            Display(String(map, "mapName")),
            rawMapPath ?? String(map, "mapPath"),
            Boolean(data, "isHost"),
            Number(teams, "filledPlayableSlots"),
            Number(teams, "playableSlots")
        );
    }

    bool AcceptsLobbySetup(string lobbyName, string mapFile, string json, DateTimeOffset received)
    {
        if (
            awaitingInitialPhase
            && (
                received < connectionOpened
                || lobbyName.Length == 0
                    && !PathPolicy.IsMap(mapFile)
                    && (
                        !Wc3.SimpleApi.LobbyPlayers.TryParse(json, out var members) || members.Count(p => p.IsSelf) != 1
                    )
            )
        )
            return false;
        // A late setup cannot resurrect the stay just left. A positive
        // lobby screen still opens a new stay, even for the same room.
        if (departedLobby is { } left && MatchesDepartedLobby(left, lobbyName, mapFile))
            return false;
        return true;
    }

    LobbySetup ObserveLobbySetup(JsonElement data, string json, DateTimeOffset received)
    {
        var map = Get(data, "mapData");
        if (HasStrongPause)
            return ReadLobbySetup(data, map);
        string lobbyName = Display(String(data, "lobbyName"));
        string rawMapPath = String(map, "mapPath");
        string mapFile = FileIdentity(rawMapPath);
        bool accepted = AcceptsLobbySetup(lobbyName, mapFile, json, received);
        if (accepted)
            Transition(MenuPhase.Lobby);
        // Game status also shows the redacted fields of a setup that arrived too late.
        var setup = ReadLobbySetup(data, map, rawMapPath);
        if (!accepted)
            return setup;
        int? filled = setup.FilledSlots,
            total = setup.TotalSlots;
        if (filled > total)
        {
            filled = null;
            total = null;
        }
        // The game sends this message again whenever anything in the
        // lobby changes, including the path of its map. Only another
        // lobby name, without the lobby screen closing in between, is
        // another lobby; what is known about this one is kept.
        bool another = Snapshot.LobbyName.Length > 0 && lobbyName.Length > 0 && lobbyName != Snapshot.LobbyName;
        string reportedPath;
        if (another)
            reportedPath = "";
        else if (Snapshot.MapFile.Length > 0 && mapFile.Length > 0)
            reportedPath = mapFile;
        else
            reportedPath = Snapshot.GameReportedPath;
        Snapshot = Snapshot with
        {
            MapName = setup.MapName,
            MapFile = mapFile,
            GameReportedPath = reportedPath,
            HostFileOnly = another || Snapshot.MapFile.Length == 0 && Snapshot.GameReportedPath.Length == 0,
            LobbyName = lobbyName,
            Host =
                Display(String(data, "playerHost")) is { Length: > 0 } reportedHost ? reportedHost
                : another ? ""
                : Snapshot.Host,
            JoinedListing = another ? null : Snapshot.JoinedListing,
            LobbySha1 = another ? "" : Snapshot.LobbySha1,
            BeforeJoin = another ? null : Snapshot.BeforeJoin,
            BeforeJoinWithdrawn = !another && Snapshot.BeforeJoinWithdrawn,
            LobbyStay = another ? ++stays : Snapshot.LobbyStay,
            AttachedInLobby = !another && Snapshot.AttachedInLobby,
            LobbyPending = another || Snapshot.LobbyPending,
            IsHost = setup.IsHost,
            FilledSlots = filled,
            TotalSlots = total,
        };
        return setup;
    }

    /// <summary>The lobby's players have arrived; with them, who hosts it and, when the listing it was joined
    /// from is recognised among them, the hash that listing advertised.</summary>
    internal void SettleLobby(string host, string sha1, Wc3.SimpleApi.GameListing? listing = null)
    {
        Snapshot = Snapshot with
        {
            Host = host,
            JoinedListing = Snapshot.JoinedListing ?? listing,
            LobbySha1 = sha1,
            LobbyPending = false,
        };
    }

    internal void SetBeforeJoin(SelectedListingEvidence? evidence)
    {
        bool withdrawn = evidence == null;
        if (Snapshot.BeforeJoin != evidence || Snapshot.BeforeJoinWithdrawn != withdrawn)
            Snapshot = Snapshot with { BeforeJoin = evidence, BeforeJoinWithdrawn = withdrawn };
    }

    internal void ReturnToBrowserFromLobby() => Transition(MenuPhase.Browser);

    static bool Recent(DateTimeOffset earlier, DateTimeOffset later) =>
        later >= earlier && later - earlier <= MenuSnapshot.SettleLimit;

    void ClearMapCandidate()
    {
        pendingMap = null;
        gamePhaseObserved = null;
        initialDisabledScreen = initialGameUiActive = null;
        if (Snapshot.LastReportedMapTitle.Length != 0)
            Snapshot = Snapshot with { LastReportedMapTitle = "" };
    }

    void ObserveLoadingMap(JsonElement gameData, DateTimeOffset received)
    {
        // Warcraft can return loading-screen data during gameplay or after the match.
        // It identifies a map only alongside live phase evidence on this connection.
        if (
            received < connectionOpened
            || Snapshot.MapFile.Length != 0
            || !(awaitingInitialPhase || Snapshot.Phase is MenuPhase.Loading or MenuPhase.Playing)
        )
            return;
        var info = Get(gameData, "mapInfo");
        string file = FileIdentity(String(info, "mapFile"));
        if (String(gameData, "gameType") != "custom" || !PathPolicy.IsMap(file))
            return;
        string name = Display(String(info, "name"));
        if (gamePhaseObserved is { } phase)
        {
            if (received >= phase)
                UseReportedMap(name, file);
            return;
        }
        if (pendingMap is { } previous && received < previous.Received)
            return;
        bool conflict =
            pendingMap is { } prior
            && Recent(prior.Received, received)
            && (prior.Conflicting || !file.Equals(prior.File, StringComparison.OrdinalIgnoreCase));
        pendingMap = new(name, file, received, conflict);
        if (Snapshot.Phase == MenuPhase.Unknown)
        {
            string title = GameText.Plain(name).Trim();
            if (
                title.Length == 0
                || Path.IsPathRooted(title)
                || title.Contains('\\')
                || title.Contains('/') && PathPolicy.IsMap(title)
            )
                title = GameText.Plain(Display(MapFileNames.Leaf(file)));
            Snapshot = Snapshot with { LastReportedMapTitle = title };
        }
    }

    void ObserveGamePhase(MenuPhase phase, DateTimeOffset received)
    {
        Transition(phase);
        if (received < connectionOpened)
            return;
        gamePhaseObserved = received;
        if (pendingMap is { Conflicting: false } map && Recent(map.Received, received))
            UseReportedMap(map.Name, map.File);
        pendingMap = null;
    }

    void UseReportedMap(string name, string file)
    {
        if (
            Snapshot.MapFile.Length == 0
            && (
                Snapshot.MapName.Length == 0
                || GameText.Plain(Snapshot.MapName).Equals(GameText.Plain(name), StringComparison.OrdinalIgnoreCase)
            )
        )
            Snapshot = Snapshot with
            {
                MapFile = file,
                MapName = Snapshot.MapName.Length > 0 ? Snapshot.MapName : name,
            };
    }

    static bool MatchesDepartedLobby((string Name, string File) left, string name, string path) =>
        (name.Length == 0 || left.Name.Length == 0 || name == left.Name)
        && (path.Length == 0 || left.File.Length == 0 || MapFileNames.SameRelease(path, left.File));

    void Transition(MenuPhase phase)
    {
        if (phase is not (MenuPhase.Playing or MenuPhase.Loading))
            ClearMapCandidate();
        bool initialLobby = awaitingInitialPhase && phase == MenuPhase.Lobby;
        awaitingInitialPhase = false;
        if (phase == Snapshot.Phase)
            return;
        if (phase != MenuPhase.Browser)
        {
            departedLobby = null;
            DownloadFile = "";
        }
        else if (Snapshot.Phase == MenuPhase.Lobby)
            departedLobby = (Snapshot.LobbyName, Snapshot.MapFile);
        bool clear = phase is MenuPhase.Menus or MenuPhase.Browser or MenuPhase.Unknown or MenuPhase.Lobby;
        // Loading and playing continue the lobby they started from, and keep its stay.
        if (clear)
            Snapshot = new(phase, "Menu connection active", Messages: Snapshot.Messages)
            {
                LobbyStay = phase == MenuPhase.Lobby ? ++stays : 0,
                LobbyPending = phase == MenuPhase.Lobby,
                AttachedInLobby = initialLobby,
            };
        else
            Snapshot = Snapshot with
            {
                Phase = phase,
                Detail = "Menu connection active",
                Countdown = false,
                LoadingPercent = null,
                LastReportedMapTitle = "",
            };
    }

    void Screen(string screen, DateTimeOffset received)
    {
        switch (screen)
        {
            case "GAME_LOBBY":
            case "CUSTOM_GAME_LOBBY":
                Transition(MenuPhase.Lobby);
                break;
            case "MULTIPLAYER_CUSTOM_GAMES_SETUP":
            case "CUSTOM_LOBBIES":
            case "CREATE_GAME_LOBBY":
                Transition(MenuPhase.Browser);
                break;
            case "LOADING_SCREEN":
                ObserveGamePhase(MenuPhase.Loading, received);
                break;
            case "DISABLED_SCREEN":
                if (Snapshot.Phase == MenuPhase.Loading)
                    ObserveGamePhase(MenuPhase.Playing, received);
                else if (awaitingInitialPhase || Snapshot.Phase == MenuPhase.Playing && gamePhaseObserved == null)
                {
                    initialDisabledScreen = received;
                    if (initialGameUiActive is { } active && Recent(active, received))
                        ObserveGamePhase(MenuPhase.Playing, received);
                }
                else if (Snapshot.Phase != MenuPhase.Playing)
                    UnknownScreen("Unrecognized disabled screen");
                break;
            case "SCORE_SCREEN":
                Transition(MenuPhase.Results);
                break;
            case "MAIN_MENU":
            case "LOGIN_DOORS":
            case "VERSUS":
                Transition(MenuPhase.Menus);
                break;
            // Overlays don't describe the underlying game state.
            case "NO_OVERLAY":
            case "null":
            case "":
                break;
            default:
                UnknownScreen("Unrecognized menu screen");
                break;
        }
    }
}
