using LobbyWatch;

internal sealed partial class SettingsForm
{
    sealed class ObservationPage : TabPage
    {
        readonly WardToggle observeMenus = new()
        {
            Name = "MenuObservationSetting",
            Text = "Follow Warcraft menus and lobbies",
            AutoSize = true,
        };
        readonly WardToggle openMaps = new()
        {
            Text = "Check local map files and completed downloads",
            AutoSize = true,
        };
        readonly WardToggle listingIdentities = new()
        {
            Text = "Read each listing's advertised map hash from the game",
            AutoSize = true,
        };
        readonly WardToggle menuConfirmation = new()
        {
            Name = "MenuConfirmationSetting",
            Text = "Wait for my confirmation before connecting to a new session",
            AutoSize = true,
        };
        readonly WardToggle followHighlight = new()
        {
            Text = "Follow the lobby highlighted in the game list (experimental)",
            AutoSize = true,
        };
        readonly WardNumericUpDown listIconInterval = new()
        {
            Name = "ListIconPollSetting",
            Minimum = ObservationSettings.MinListIconPollMilliseconds,
            Maximum = ObservationSettings.MaxListIconPollMilliseconds,
            Increment = 20,
        };
        readonly WardNumericUpDown listingHashInterval = new()
        {
            Name = "ListingHashPollSetting",
            Minimum = ObservationSettings.MinListingHashPollMilliseconds,
            Maximum = ObservationSettings.MaxListingHashPollMilliseconds,
            Increment = 25,
        };
        readonly WardNumericUpDown highlightInterval = new()
        {
            Name = "HighlightPollSetting",
            Minimum = ObservationSettings.MinPollMilliseconds,
            Maximum = ObservationSettings.MaxHighlightPollMilliseconds,
            Increment = 250,
        };
        readonly WardNumericUpDown scoreboardInterval = new()
        {
            Name = "ScoreboardPollSetting",
            Minimum = ObservationSettings.MinPollMilliseconds,
            Maximum = ObservationSettings.MaxScoreboardPollMilliseconds,
            Increment = 250,
        };

        public ObservationPage(ObservationSettings settings)
            : base("Monitoring")
        {
            Restore(settings);
            var content = Vertical();
            Controls.Add(content);
            // Each explanation says what the option does for the player first, then
            // what it reads from the game, in ordinary words.
            AddText(content, "How LobbyWatch follows the game", true);
            content.Controls.Add(observeMenus);
            AddText(
                content,
                "LobbyWatch listens for menu and lobby updates on this computer. To find the game's local connection, it reads a small, fixed-size part of Warcraft's memory."
            );
            menuConfirmation.Enabled = observeMenus.Checked;
            observeMenus.CheckedChanged += (_, _) => menuConfirmation.Enabled = observeMenus.Checked;
            content.Controls.Add(menuConfirmation);
            AddText(
                content,
                "LobbyWatch normally connects when Warcraft starts. With confirmation on, open Custom Games or enter a lobby, then click “I’m in Custom Games” in LobbyWatch once per session."
            );
            AddText(content, "Local maps", true);
            content.Controls.Add(openMaps);
            AddText(
                content,
                "Verifies the map file for the lobby you are in, including a download once it finishes. Files seen earlier stay in history. Checks pause while a game is loading or being played."
            );
            AddText(content, "Custom Games", true);
            content.Controls.Add(followHighlight);
            AddText(
                content,
                "See the highlighted lobby's map before joining. On supported Warcraft versions, LobbyWatch reads the selection from a small, fixed-size part of game memory. If the selection is unavailable, it stays unknown."
            );
            content.Controls.Add(listingIdentities);
            AddText(
                content,
                "Compare the map hash advertised by a lobby with known maps while you browse. This also reads game memory. LobbyWatch verifies the local file separately after download."
            );
            AddText(content, "Check intervals", true);
            content.Controls.Add(Field("List icons (ms)", listIconInterval));
            content.Controls.Add(Field("Listing hashes (ms)", listingHashInterval));
            content.Controls.Add(Field("Highlighted lobby (ms)", highlightInterval));
            content.Controls.Add(Field("Final scoreboard (ms)", scoreboardInterval));
            AddText(
                content,
                "Shorter intervals use more resources. List icons follow scrolling. Listing hashes identify maps. Warcraft controls when new lobbies arrive."
            );
            ControlHelp.Set(
                observeMenus,
                "Observe game menus",
                "Listen to Warcraft's menu and lobby messages on this computer. Turn this off to disconnect LobbyWatch from the game's menu socket."
            );
            ControlHelp.Set(
                menuConfirmation,
                "Confirm a new connection",
                "Require I’m in Custom Games before discovering a new game session. Use it only while Warcraft is at Custom Games or a lobby."
            );
            ControlHelp.Set(
                openMaps,
                "Check local map files",
                "Observe the current lobby's local map and completed downloads. Automatic checks pause during confirmed loading and gameplay."
            );
            ControlHelp.Set(
                followHighlight,
                "Follow the highlighted lobby",
                "Follow the lobby you highlight in Custom Games before you join or download. This reads a small, fixed-size part of the game's memory on supported Warcraft versions. A selection that cannot be read stays unknown."
            );
            ControlHelp.Set(
                listingIdentities,
                "Read advertised map hashes",
                "Read each listing's advertised map hash from a small, fixed-size part of the game's memory on supported Warcraft versions. LobbyWatch keeps local counts of legit and fake listings by full host BattleTag, including lobbies you never select. Downloaded files still need verification."
            );
            ControlHelp.Set(
                listIconInterval,
                "List icon interval",
                "How soon icons follow moving rows in Custom Games and Create Game. Slow or unsuccessful reads wait longer. Default 120 ms."
            );
            ControlHelp.Set(
                listingHashInterval,
                "Listing hash interval",
                "How often LobbyWatch checks batches of advertised map hashes in Custom Games. Shorter intervals can identify new lobbies sooner. Default 250 ms."
            );
            ControlHelp.Set(
                highlightInterval,
                "Highlighted lobby interval",
                $"How often LobbyWatch checks which row is selected in Custom Games. Default {ObservationSettings.DefaultHighlightPollMilliseconds} ms. Create Game checks the selected file every 500 ms. List icons refresh separately."
            );
            ControlHelp.Set(
                scoreboardInterval,
                "Final scoreboard interval",
                "How often LobbyWatch looks for the final board in supported Legion TD games. Leaving between checks can miss the board. Shorter intervals increase polling. Default 2000 ms."
            );
        }

        public void Restore(ObservationSettings settings)
        {
            observeMenus.Checked = settings.MenuTransport == MenuTransportKind.DirectSocket;
            openMaps.Checked = settings.OpenMapDetectionEnabled;
            listingIdentities.Checked = settings.ListingIdentityEnabled;
            followHighlight.Checked = settings.FollowHighlightedLobby;
            listIconInterval.Value = settings.ListIconPollMilliseconds;
            listingHashInterval.Value = settings.ListingHashPollMilliseconds;
            highlightInterval.Value = settings.HighlightPollMilliseconds;
            scoreboardInterval.Value = settings.ScoreboardPollMilliseconds;
            menuConfirmation.Checked = settings.RequireMenuConfirmation;
        }

        public void ApplyTo(ObservationSettings settings)
        {
            settings.MenuTransport = observeMenus.Checked ? MenuTransportKind.DirectSocket : MenuTransportKind.Disabled;
            settings.OpenMapDetectionEnabled = openMaps.Checked;
            settings.ListingIdentityEnabled = listingIdentities.Checked;
            settings.FollowHighlightedLobby = followHighlight.Checked;
            settings.ListIconPollMilliseconds = (int)listIconInterval.Value;
            settings.ListingHashPollMilliseconds = (int)listingHashInterval.Value;
            settings.HighlightPollMilliseconds = (int)highlightInterval.Value;
            settings.ScoreboardPollMilliseconds = (int)scoreboardInterval.Value;
            settings.RequireMenuConfirmation = menuConfirmation.Checked;
        }
    }
}
