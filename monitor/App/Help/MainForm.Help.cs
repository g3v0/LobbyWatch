internal sealed partial class MainForm
{
    void ShowCurrentHelp()
    {
        Form page =
            activeWorkspace != WorkspaceId.Monitor
            && workspaces.TryGetValue(activeWorkspace, out var current)
            && !current.TopLevel
            && current.Visible
                ? current
                : this;
        ControlHelp.Enable(page).ShowOverview();
    }

    void ConfigureControlHelp()
    {
        string? ScanUnavailable() =>
            scanning || folderScanning ? "Wait for the current scan to finish, or use Cancel." : null;
        string? SelectionUnavailable() =>
            ScanUnavailable() ?? "Select a lobby with a matching local copy, or select a local file.";
        string MenuConfirmationUnavailable()
        {
            if (!settings.MonitoringEnabled)
                return "Start monitoring first.";
            if (!settings.MenuDetectionEnabled)
                return "Enable automatic game-state detection in Game status first.";
            if (switchingProviders)
                return "Wait for the game-state provider to finish changing.";
            return "A new session must need confirmation. Open Warcraft's menus; an existing connection needs no extra confirmation.";
        }
        void Help(string name, string title, string body, Func<string?>? unavailable = null) =>
            ControlHelp.Set(Controls.Find(name, true).Single(), title, body, unavailable);

        Help(
            "MenuAction.Monitor",
            "Map monitor",
            "Follow the current map and lobby. Choose Details for verification evidence. In Advanced mode the history and inspector share this page."
        );
        Help(
            "MenuAction.Recent",
            "History",
            "Search past lobbies and map files. View details shows the map and players by team. Use View players to edit player notes. Choose Current to return to live players."
        );
        Help(
            "ViewVisitPlayers",
            "Players from this game",
            "View the selected lobby’s players, rate them and edit private notes. A roster is available only for a current lobby or a recorded game."
        );
        Help(
            "CheckMapFolder",
            "Check a map folder",
            "Check maps directly inside one folder. Guided cleanup lets you recycle or quarantine fake maps, restore verified filenames and get missing official copies. Check several rows or choose Select all to confirm one batch per step. Your configured download folder stays the same.",
            ScanUnavailable
        );
        Help(
            "MenuAction.LocalMaps",
            "Local maps",
            "Filter local maps by title, filename, hash or finding. Select a file to see its full hashes and saved evidence."
        );
        Help(
            "MenuAction.Listings",
            "Custom games",
            "Check which map a lobby advertises. Save its hash before downloading so you can check whether the file matches."
        );
        Help(
            "MenuAction.Players",
            "Players",
            "View the lobby roster and keep private notes, Avoid flags and personal ratings on this computer. "
                + "Open Hosts to see how often each host advertised a fake map. "
                + "Open Matches to import replays and review game stats. In Advanced mode, Replay archive appears when older rating imports are available."
        );
        Help(
            "MenuAction.History",
            "Match history",
            "Analyze recent saved replays, review results, and see each player's recorded W/L, reported game ELO and your record as teammates or opponents. Unresolved results are not counted."
        );
        Help(
            "MenuAction.Catalog",
            "Map catalogs",
            "Browse and search hashes, find local copies, open release links and manage your own decisions."
        );
        Help(
            "MenuAction.Sources",
            "Catalog updates",
            "Enable lists, check for updates and configure signed and community feeds."
        );
        Help(
            "MenuAction.Status",
            "Game status",
            "Inspect the game connection and recent messages when monitoring seems stuck. Pausing the message view freezes that view while collection continues."
        );
        Help(
            "MenuAction.Settings",
            "Settings",
            "Choose monitoring, displays and alerts. Updates shows app releases and signed map definitions. An app download requires your approval."
        );
        Help(
            "GettingStartedFolder",
            "Map download folder",
            "Choose the folder where Warcraft saves downloaded maps. You can change it again in Settings → Maps."
        );
        Help(
            "CurrentLobbyPlayers",
            "Lobby players",
            "The count includes everyone on the current roster. Open it in Players, or use the Players tab beside Details for a game in History."
        );
        Help(
            "CurrentMapEvidence",
            "Inspect current map",
            "See the hashes, sources and checks behind the verdict on this card. Use View details for a game in History.",
            () => "There is no current map to inspect."
        );
        Help(
            "InspectFile",
            "Lobby or file details",
            "Inspect the selected lobby, host, map identity and local copy.",
            SelectionUnavailable
        );
        Help(
            "ClearMapSearch",
            "Clear search",
            "Show all local history again. You can also press Escape while typing in the search box.",
            () => "Enter a search first; all local history is already shown."
        );
        ControlHelp.Set(
            pause,
            "Automatic monitoring",
            "Pause or resume automatic game and map checks. You can still check a folder manually."
        );
        ControlHelp.Set(cancelScan, "Cancel the check", "Stop the current operation and skip the remaining files.");
        ControlHelp.Set(
            connectFromMenus,
            "Confirm your game is in menus",
            "Use this only while Warcraft is at Custom Games or a lobby. This confirmation allows a new game-state connection. Map checks still wait for fresh menu or lobby events.",
            MenuConfirmationUnavailable
        );
        ControlHelp.Set(
            elevate,
            "Allow an elevated monitor",
            "Restart the file-monitoring helper with administrator permission after an access failure. Windows will ask for approval; the main app keeps its normal permissions."
        );
    }
}
