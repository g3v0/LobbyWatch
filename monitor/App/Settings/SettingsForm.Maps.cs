using LobbyWatch;

internal sealed partial class SettingsForm
{
    readonly TextBox mapFolder = new()
    {
        Name = "MapsFolderSetting",
        ReadOnly = true,
        AccessibleName = "Warcraft download folder",
    };
    readonly TextBox gamePath = new()
    {
        Name = "GameExecutableSetting",
        ReadOnly = true,
        AccessibleName = "Warcraft executable",
        PlaceholderText = "Detect automatically",
    };
    readonly WardToggle latestSelection = new()
    {
        Name = "LatestSelectionSetting",
        Text = "Keep only the last highlighted lobby in history",
        AutoSize = true,
    };
    readonly WardToggle splitSearch = new()
    {
        Name = "SplitMapSearchSetting",
        Text = "Search for each word separately in Local maps",
        AutoSize = true,
    };
    readonly WardComboBox mapArtwork = new() { Name = "MapArtworkSetting", Width = 340 };
    readonly WardToggle mapUpdates = new()
    {
        Name = "MapUpdatesSetting",
        Text = "Offer map updates on startup",
        AutoSize = true,
    };
    internal Func<Task<string>>? RefreshPublishers;

    TabPage MapsPage()
    {
        var page = new TabPage("Maps");
        var content = Vertical();
        page.Controls.Add(content);
        AddText(content, "Warcraft III", true);
        mapFolder.Text = draft.MapsFolder;
        gamePath.Text = draft.GameExecutable;
        void PathRow(TextBox field, string caption, Action choose)
        {
            void ShowEnd()
            {
                field.Select(field.TextLength, 0);
                field.ScrollToCaret();
                ControlHelp.SetDetail(field, field.Text);
            }
            field.HandleCreated += (_, _) => ShowEnd();
            field.TextChanged += (_, _) => ShowEnd();
            var line = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                Margin = new(0, 4, 0, 4),
            };
            var button = new WardButton
            {
                Text = caption,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
            };
            button.Click += (_, _) => choose();
            line.Controls.Add(new WardInputFrame(field) { Width = 420, Anchor = AnchorStyles.Left });
            line.Controls.Add(button);
            content.Controls.Add(line);
            ControlHelp.Set(button, field.AccessibleName!, "Choose a path, then use Apply or Save to start using it.");
        }
        PathRow(mapFolder, "Choose map folder…", () =>
        {
            using var dialog = new FolderBrowserDialog
            {
                SelectedPath = mapFolder.Text,
                Description = "Warcraft III downloads folder",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                mapFolder.Text = dialog.SelectedPath;
        });
        PathRow(gamePath, "Choose Warcraft executable…", () =>
        {
            using var dialog = new OpenFileDialog
            {
                Filter = "Windows programs|*.exe",
                Title = "Choose the Warcraft III executable",
            };
            if (dialog.ShowDialog(this) == DialogResult.OK)
                gamePath.Text = dialog.FileName;
        });

        AddText(content, "Map history", true);
        mapLocations.Checked = draft.Presentation.ShowMapLocationCount;
        content.Controls.Add(mapLocations);
        ControlHelp.Set(
            mapLocations,
            "Map location counts",
            "In Map monitor → History → Local map files, show how many paths share the same verified file and status. Hiding the count keeps all locations in the details."
        );
        playedTime.Items.AddRange(["Start and end", "Start only", "End only"]);
        playedTime.SelectedIndex = (int)draft.Presentation.PlayedTime;
        content.Controls.Add(Field("Played game times", playedTime));
        ControlHelp.Set(
            playedTime,
            "Played game times",
            "Choose which times appear on Played cards in the Map monitor history."
        );
        AddText(content, "Lobbies and search", true);
        latestSelection.Checked = draft.Presentation.OnlyLatestSelected;
        splitSearch.Checked = draft.Presentation.SplitLocalMapSearch;
        content.Controls.Add(latestSelection);
        AddText(content, "Joined and played games always stay in history.");
        content.Controls.Add(splitSearch);
        AddText(
            content,
            "Words can match in any order across columns. Use double quotes for a phrase, such as “River Crossing”. Turn this off to search for the entire line."
        );

        AddText(content, "Local map images", true);
        mapArtwork.Items.AddRange(["Verified releases only", "Never", "All maps"]);
        mapArtwork.SelectedIndex = (int)draft.Presentation.MapArtwork;
        content.Controls.Add(Field("Load automatically", mapArtwork));
        AddText(
            content,
            "You can always choose Load image for one preview or loading screen. Map descriptions appear automatically."
        );
        ControlHelp.Set(
            mapArtwork,
            "Automatic images",
            "Verified releases match a publisher’s hash. All maps includes unknown files and known cheats. Every image opens in the isolated reader."
        );

        AddText(content, "Publisher releases", true);
        mapUpdates.Checked = draft.Presentation.OfferMapUpdates;
        content.Controls.Add(mapUpdates);
        AddText(
            content,
            "When Warcraft is closed, check the download folder and subfolders for older releases. Requires monitoring and local file checks. You decide what to download."
        );
        var refresh = new WardButton
        {
            Name = "RefreshPublishers",
            Text = "Refresh publisher list",
            AutoSize = true,
        };
        var result = new Label
        {
            AutoSize = true,
            ForeColor = AppTheme.Muted,
            MaximumSize = new(640, 0),
            UseMnemonic = false,
        };
        refresh.Click += async (_, _) =>
        {
            if (RefreshPublishers == null)
                return;
            refresh.Enabled = false;
            result.Text = "Checking releases…";
            try
            {
                string message = await RefreshPublishers();
                if (!IsDisposed)
                    result.Text = message;
            }
            finally
            {
                if (!IsDisposed)
                    refresh.Enabled = true;
            }
        };
        content.Controls.Add(refresh);
        content.Controls.Add(result);
        ControlHelp.Set(
            refresh,
            "Refresh publisher list",
            "Check the enabled GitHub publisher lists only. Other catalogs keep their own schedules."
        );
        ControlHelp.Set(
            mapUpdates,
            "Map updates",
            "Check installed maps by hash. Download offers appear only after a successful release check."
        );
        ControlHelp.Set(
            latestSelection,
            "Highlighted lobbies",
            "Turn this off to keep earlier selections as well as the latest one."
        );
        ControlHelp.Set(
            splitSearch,
            "Word search",
            "Every word or quoted phrase must occur somewhere in the same row."
        );
        return page;
    }
}
