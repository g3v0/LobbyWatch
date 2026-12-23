namespace LobbyWatch;

public sealed record MenuMessage(
    long Sequence,
    DateTime Utc,
    string Direction,
    string Type,
    string Summary,
    string Body,
    bool FullBody,
    bool Truncated
)
{
    internal const string TypeProperty = "messageType";
    internal const string PayloadProperty = "payload";

    public string LocalTime => Utc.ToLocalTime().ToString("HH:mm:ss.fff");
}

// Wire names handled by the menu state machine and observer.
internal static class MenuMessageTypes
{
    public const string ExitedGame = "ExitedGame";
    public const string GameList = "GameList";
    public const string GameListClear = "GameListClear";
    public const string GameListRemove = "GameListRemove";
    public const string GameListUpdate = "GameListUpdate";
    public const string GameLobbySetup = "GameLobbySetup";
    public const string HideDownloadModal = "HideDownloadModal";
    public const string IsGameUiActive = "IsGameUIActive";
    public const string LoadProgressUpdate = "LoadProgressUpdate";
    public const string LobbyCountdown = "LobbyCountdown";
    public const string LoggedOut = "LoggedOut";
    public const string MapList = "MapList";
    public const string MultiplayerGameCreateResult = "MultiplayerGameCreateResult";
    public const string MultiplayerGameLeave = "MultiplayerGameLeave";
    public const string MultiplayerGameListFilters = "MultiplayerGameListFilters";
    public const string SetGlueScreen = "SetGlueScreen";
    public const string ShowDownloadModal = "ShowDownloadModal";
    public const string UpdateLoadingScreenInfo = "UpdateLoadingScreenInfo";
    public const string UpdateScoreInfo = "UpdateScoreInfo";
}
