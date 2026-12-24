internal sealed record HelpTopic(string Title, string Description);

internal static class HelpTopics
{
    public static HelpTopic ForWindow(string type, string title) =>
        type switch
        {
            "MainForm" => new(
                "LobbyWatch help",
                "Current shows the map verdict and live players. Click a player's pencil or select their row and press Enter to rate them or edit a private note. Empty marks an open seat. History shows earlier lobbies and map files. View details shows the selected game’s map and players by team. Use View players for notes and ratings. Back to history returns to the list. Check folder opens a page where you can verify one folder. Choose Guided cleanup to review flagged files, restore publisher filenames and find missing official releases. You can move a fake to the Recycle Bin or keep a disabled copy in Quarantine. Check the paths before confirming. Copies with identical contents share a history row. Last check shows the most recent completed check. Search any filename or open File details to see every location. Optional location counts are in Settings → Maps. In Simple mode, use Alt+1 for Current, Alt+2 for History and Alt+3 for Check folder. In Advanced mode, Alt+1 through Alt+4 open Map monitor, Players, Matches and Local maps. Use Players for private notes and ratings, and Matches for saved results and post-game reviews.\n\nPress F1 on a button for its explanation, or elsewhere for page help. Right-click a map, a table cell or a status line for its details. Right-click a button to read about its action. Search and note fields keep their normal editing menus."
            ),
            "PlayersForm" => new(
                "Players help",
                "Type part of a name to filter the roster or saved players. Enter a full BattleTag such as Name#1234 and choose Add player to start a private note. Edit player opens a saved entry. If a search hides the player you’re editing, choose Clear search to return without losing your draft. Press Escape in the search field to clear it.\n\nCheck the BattleTag in the editor. Choose Save for that player or press Ctrl+S to keep the note, Avoid flag and your 1–5 rating. Removing those details keeps your matches and replays. Player history opens recorded matches. Game ELO comes from match history. Experimental local skill is calculated separately and stays hidden unless you turn it on in Settings → General.\n\nOpen Matches to import a replay. In Advanced mode, Replay archive shows older standalone imports when available. Ratings without a reliable match link stay in the archive. Removing an archive entry leaves match history intact."
            ),
            "FolderCheckForm" => new(
                "Check folder help",
                "Enter a folder or choose Browse, then Start check. Use download folder restores the path from Settings → Maps. Only files in this folder are checked. Updates lists newer releases for installed maps. Browse catalog finds other publisher downloads. Open a category to review individual files or choose Guided cleanup to work through the findings. When the arrows are available, use Alt+Left and Alt+Right to move between results. You confirm changes before they happen."
            ),
            "LocalMapsForm" => new(
                "Local maps help",
                "Local maps checks the folder when you first open this page. Refresh checks for changes. Browse opens another folder without changing your settings. Cancel stops a check and keeps completed results.\n\nIgnore spaces when sorting applies to filenames and in-game names. Search words can match across columns. Use double quotes for phrases. Select a map for its preview, hashes and path. Drag the divider to resize the details. Check entire folder includes maps hidden by search. Guided cleanup covers flagged files, verified filenames and missing official copies. Recycle moves a file to the Recycle Bin. Quarantine keeps a copy with .disabled added to its name. Skip leaves a suggestion for later. Finish review summarizes changes and unresolved warnings. Missing maps looks for the latest listed release of the same edition. The flagged file’s details show the version it claimed. Updates shows installed maps with newer releases. Choose More views to browse the catalog. Check download verifies one saved map before offering to copy it into this folder. Use Re-check folder after saving here directly."
            ),
            "MatchHistoryForm" => new(
                "Matches help",
                "LobbyWatch records observed two-team games without a saved replay. For an identified roster, choose the winning team, a draw or Ignore and select Save result. Automatic restores the evidence-based result. Review players opens quick ratings, notes and local Avoid flags.\n\n"
                    + "Replay options sets your BattleTag and optional replay folder. Scan replays imports recent files. Import file opens a single replay. A replay can add evidence or recover a missed game. It cannot recreate the final scoreboard.\n\n"
                    + "The Legion scoreboard supplies game ELO. Select a participant for the recorded evidence. File, folder and post-game imports stay offline. Replay options → Legion stats… offers optional online recovery for missing starting stats. Check the destination and participants before confirming recovery for a player, a game, selected replay files or all missing stats in history."
                    + "\n\nOnly wins and losses affect win rate. The replay can show when a player left. It cannot tell you why."
            ),
            "SettingsForm" => new(
                "Settings help",
                "Use Ctrl+F to find a setting. Press Enter to jump to it and F3 for the next match. Run setup reviews monitoring, the map folder and game displays.\n\nGeneral controls monitoring, the window and match reviews. Maps covers paths, updates, history and search. In game controls lobby icons, notes and the players HUD. Displays controls the desktop badge. Labels and alerts covers result colors, notifications and sounds. Advanced mode adds Observation for how LobbyWatch follows Warcraft.\n\nReset page asks before restoring defaults on the open tab. Blue dots mark tabs with edits. Apply saves and keeps Settings open. Save also closes the window. Cancel discards edits since the last save."
            ),
            "ListingsForm" => new(
                "Custom games help",
                "Select a lobby to see the hash its host advertises. Choose Pin before download to save it. After the download, choose Verify downloaded file to compare the file on your PC with the saved hash.\n\nFollow Warcraft highlight follows the game's selected listing when supported. Missing or stale evidence stays unknown."
            ),
            "MenuMessagesForm" => new(
                "Game status help",
                "Choose Exit details to see the last recorded Warcraft exit and nearby socket and overlay events in local time. Pausing or clearing messages leaves the exit history intact. Full message bodies are optional and can contain private account or chat data.\n\nUse F1 on an action to learn what it changes."
            ),
            "PostGameReviewForm" => new(
                "Post-game review help",
                "Select a player to see their result, departure and games left across your Match History. A recorded early departure can give that player a loss in a drawn match. Overall W/L counts their personal wins and losses. Advanced mode shows your own wins and losses as teammates and opponents, plus their game ELO.\n\nChoose Save player or press Ctrl+S to save your private rating, Avoid flag and note. Match History opens this game’s Overview and keeps your draft open."
            ),
            _ when title == "Catalog updates" => new(
                "Catalog updates help",
                "In Catalogs, manage the signed LobbyWatch list, your own decisions and community links. Open Map sources for publisher links and checks for each series. Choose the check frequency separately for each source. Manual keeps existing matches. Direct Strike patch checks and Tower Survivors version checks are manual by default. Download on Hive opens the map page in LobbyWatch."
            ),
            _ when title == "Map catalogs" => new(
                "Map catalogs help",
                "Press Ctrl+F to search by map, version or hash. On this PC shows checked copies in the maps folder. Recheck files updates those matches. Select an entry to see its source and any download link.\n\nAn official release is listed by a publisher or signed catalog. Verified means an indexed copy matches its SHA-256. Choose Add beside My catalog to record your own decision. Open My catalog to use the file selected in Map monitor, view your entries or import and export them. Drag either divider to resize the panes. Double-click it to reset."
            ),
            _ when title == "Message type counts" => new(
                "Message counts help",
                "These are counts of message types observed from the game's local connection. Use them to see whether lobby and game-state events are arriving. This view does not send commands to Warcraft or change monitoring."
            ),
            _ => new(
                string.IsNullOrWhiteSpace(title) ? "LobbyWatch help" : title + " · Help",
                "Press F1 on an action button for its explanation, including why a greyed-out action is unavailable. Right-click a button for its explanation or a value for its details. Text fields keep their normal editing menus.\n\nUse Tab to move between controls. Press Escape or click outside to dismiss help. Opening help never runs an action."
            ),
        };
}
