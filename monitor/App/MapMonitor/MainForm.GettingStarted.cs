internal sealed partial class MainForm
{
    readonly Panel gettingStarted = new()
    {
        Name = "GettingStarted",
        AccessibleName = "Getting started",
        Dock = DockStyle.Fill,
        AutoScroll = true,
        BackColor = AppTheme.Surface,
        Visible = false,
    };
    Control? historyList;

    Control BuildGettingStarted()
    {
        var steps = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new(14, 10, 14, 10),
            Margin = Padding.Empty,
            BackColor = AppTheme.Surface,
        };
        steps.ColumnStyles.Add(new(SizeType.Percent, 100));
        void Add(Control item, Padding margin)
        {
            int row = steps.RowStyles.Count;
            steps.RowStyles.Add(new(SizeType.AutoSize));
            item.Margin = margin;
            steps.Controls.Add(item, 0, row);
        }
        Label Line(string text, Font font, Color color)
        {
            var line = AppTheme.Label(text, font, color);
            line.Dock = DockStyle.Top;
            line.AutoSize = true;
            return line;
        }
        Add(Line("Getting started", AppTheme.Brand, AppTheme.Ink), new(0, 0, 0, 12));
        Add(Line("Follow a lobby", AppTheme.Strong, AppTheme.Ink), Padding.Empty);
        Add(
            Line(
                "With monitoring on, open Custom Games in Warcraft III and select a lobby. You can choose where LobbyWatch looks for downloaded maps.",
                AppTheme.Body,
                AppTheme.Muted
            ),
            new(0, 3, 0, 6)
        );
        var folder = Button("Choose map folder…", ChooseFolder);
        folder.Name = "GettingStartedFolder";
        folder.Symbol = WardIcon.Folder;
        folder.Anchor = AnchorStyles.Left;
        Add(folder, new(0, 0, 0, 15));
        Add(Line("Check downloaded maps", AppTheme.Strong, AppTheme.Ink), Padding.Empty);
        Add(
            Line(
                "Open Check folder to review the download path and check your maps against publisher releases and known cheat definitions. Warcraft can stay closed.",
                AppTheme.Body,
                AppTheme.Muted
            ),
            new(0, 3, 0, 8)
        );
        var checkFolder = Button("Check folder", ShowFolderCheck);
        checkFolder.Name = "GettingStartedCheckFolder";
        checkFolder.Symbol = WardIcon.Review;
        checkFolder.Anchor = AnchorStyles.Left;
        AppTheme.Button(checkFolder, primary: true);
        Add(checkFolder, Padding.Empty);
        gettingStarted.Controls.Add(steps);
        return gettingStarted;
    }
}
