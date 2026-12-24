using System.ComponentModel;
using LobbyWatch;

internal sealed class CatalogWorkspace : WorkspaceForm
{
    internal Action<string?> Reload = _ => { };
    internal Action<CatalogMap, CatalogTarget>? SelectMap;
    internal Action<string, string>? SelectSeries;
    internal override Control? ActiveSearch => Controls.Find("CatalogSearch", true).FirstOrDefault();

    CatalogWorkspace(string title, string name)
    {
        Text = title;
        Name = name;
        Size = new(1100, 720);
        MinimumSize = new(890, 650);
        StartPosition = FormStartPosition.CenterParent;
        VisibleChanged += (_, _) =>
        {
            if (Visible)
                Reload(null);
        };
    }

    internal CatalogWorkspace(Control tabs, Control actions)
        : this("Catalog updates", "CatalogUpdates")
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new(20, 12, 20, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(TitleRow(Text), 0, 0);
        tabs.Margin = Padding.Empty;
        layout.Controls.Add(tabs, 0, 1);
        layout.Controls.Add(ActionFooter("CatalogUpdatesFooter", [], [actions]), 0, 2);
        Controls.Add(layout);
        AppTheme.Window(this);
        AppTheme.Apply(this);
    }

    internal static TabPage UpdateTab(string title, WardGrid grid, WardEvidence details, params Control[] buttons)
    {
        var tab = new TabPage(title) { Padding = new(0, 8, 0, 0) };
        var list = new WardCard { Padding = new(8) };
        list.Controls.Add(grid);
        // The useful actions depend on the selected source or series. Flow only
        // visible buttons and let them wrap when the inspector is narrowed.
        var card = Inspector(details, Actions(buttons));
        int fullGrid =
            grid.Columns.Cast<DataGridViewColumn>().Sum(c => c.MinimumWidth)
            + list.Padding.Horizontal
            + SystemInformation.VerticalScrollBarWidth;
        var split = new WardSplit(label: "Resize " + title.ToLowerInvariant() + " and details")
        {
            Name = grid.Name + "Split",
            Dock = DockStyle.Fill,
            FirstMinimum = AppTheme.Body.Height * 20,
            SecondMinimum = AppTheme.Body.Height * 16,
            PreferredFirstSize = room => Math.Max(fullGrid, (int)(room * 0.58)),
        };
        split.SetPanes(list, card);
        tab.Controls.Add(split);
        return tab;
    }

    static WardCard Inspector(
        WardEvidence details,
        Control commands,
        Control? header = null,
        bool actionsAtBottom = false
    )
    {
        var scroll = new WardScrollPanel
        {
            Name = details.Name + "Scroll",
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = AppTheme.Surface,
            Margin = Padding.Empty,
        };
        scroll.Controls.Add(details);
        var panel = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = actionsAtBottom ? 4 : 2,
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Surface,
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        if (actionsAtBottom)
        {
            panel.RowStyles.Add(new(SizeType.AutoSize));
            panel.RowStyles.Add(new(SizeType.Percent, 100));
            panel.RowStyles.Add(new(SizeType.AutoSize));
            panel.RowStyles.Add(new(SizeType.AutoSize));
            if (header != null)
            {
                header.Margin = new(0, 0, 0, 4);
                panel.Controls.Add(header, 0, 0);
            }
            panel.Controls.Add(WardScrollTrack.Wrap(scroll), 0, 1);
            panel.Controls.Add(AppTheme.Divider(new(0, 6, 0, 6)), 0, 2);
            commands.Margin = Padding.Empty;
            panel.Controls.Add(commands, 0, 3);
        }
        else
        {
            panel.RowStyles.Add(new(SizeType.AutoSize));
            panel.RowStyles.Add(new(SizeType.Percent, 100));
            commands.Margin = new(0, 0, 0, 6);
            panel.Controls.Add(commands, 0, 0);
            panel.Controls.Add(WardScrollTrack.Wrap(scroll), 0, 1);
        }
        var card = new WardCard { Padding = new(12, 6, 8, 8) };
        card.Controls.Add(panel);
        return card;
    }

    internal CatalogWorkspace(
        Control updates,
        Control toolbar,
        WardGrid series,
        Control personal,
        Control add,
        WardGrid grid,
        WardEvidence details,
        params WardButton[] entryActions
    )
        : this("Map catalogs", "CatalogBrowser")
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new(20, 12, 20, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(TitleRow(Text), 0, 0);
        layout.Controls.Add(toolbar, 0, 1);
        var card = new WardCard { Padding = new(8) };
        card.Controls.Add(grid);
        var caption = AppTheme.Label("Map details", AppTheme.Strong, AppTheme.Info);
        caption.AutoSize = true;
        var entryBar = CommandRow(
            new Panel
            {
                Dock = DockStyle.Fill,
                Height = 1,
                Margin = Padding.Empty,
            },
            entryActions
        );
        entryBar.Name = "CatalogEntryActions";
        entryBar.MinimumSize = new(0, entryActions.Max(button => button.PreferredSize.Height + button.Margin.Vertical));
        var split = new WardSplit(stacked: true, label: "Resize catalog entries and details")
        {
            Name = "CatalogBrowserSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FirstMinimum = grid.ColumnHeadersHeight + grid.RowTemplate.Height * 2 + card.Padding.Vertical,
            SecondMinimum = AppTheme.Body.Height * 8,
            // Leave space for the publisher, hashes and links.
            PreferredFirstSize = room =>
                GridPaneHeight(
                    grid,
                    card,
                    Math.Max(room * 45 / 100 + grid.RowTemplate.Height / 2, room - AppTheme.Body.Height * 23)
                ),
        };
        split.SetPanes(card, Inspector(details, entryBar, header: caption, actionsAtBottom: true));
        var rail = new WardCard { Padding = new(6) };
        var railLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.Surface,
        };
        railLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        railLayout.RowStyles.Add(new(SizeType.Percent, 100));
        railLayout.RowStyles.Add(new(SizeType.AutoSize));
        railLayout.Controls.Add(series, 0, 0);
        railLayout.Controls.Add(Actions(personal, add), 0, 1);
        rail.Controls.Add(railLayout);
        var columns = new WardSplit(label: "Resize map series and catalog entries")
        {
            Name = "CatalogSeriesSplit",
            Dock = DockStyle.Fill,
            Margin = new(0, 6, 0, 0),
            FirstMinimum =
                series.Columns.Cast<DataGridViewColumn>().Sum(c => c.MinimumWidth)
                + rail.Padding.Horizontal
                + SystemInformation.VerticalScrollBarWidth,
            SecondMinimum = Math.Max(
                AppTheme.Body.Height * 26,
                grid.Columns.Cast<DataGridViewColumn>().Sum(c => c.MinimumWidth)
                    + card.Padding.Horizontal
                    + SystemInformation.VerticalScrollBarWidth
            ),
            PreferredFirstSize = _ => AppTheme.Strong.Height * 14,
        };
        columns.SetPanes(rail, split);
        layout.Controls.Add(columns, 0, 2);
        layout.Controls.Add(ActionFooter("CatalogBrowserFooter", [], [updates]), 0, 3);
        Controls.Add(layout);
        AppTheme.Window(this);
        AppTheme.Apply(this);
    }

    internal static FlowLayoutPanel Actions(params Control[] actions)
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = Padding.Empty,
        };
        foreach (var action in actions)
        {
            action.Margin = new(0, 3, 6, 3);
            panel.Controls.Add(action);
        }
        return panel;
    }

    internal static WardGrid Grid<T>(
        string name,
        BindingList<T> list,
        params (string Property, string Label, int Weight)[] columns
    )
    {
        var grid = new WardGrid
        {
            Name = name,
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AutoGenerateColumns = false,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
        };
        AppTheme.Grid(grid);
        foreach (var (property, caption, weight) in columns)
            grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    DataPropertyName = property,
                    Name = property,
                    HeaderText = caption,
                    FillWeight = weight,
                    MinimumWidth = TextRenderer.MeasureText(caption, AppTheme.Strong).Width + 28,
                    SortMode = DataGridViewColumnSortMode.NotSortable,
                }
            );
        grid.DataSource = list;
        return grid;
    }

    internal static WardEvidence Readout(string name) =>
        new()
        {
            Name = name,
            Dock = DockStyle.Top,
            AlignFieldLabels = true,
        };
}

/// <summary>Local entry and feed editors share the same label and value layout.</summary>
internal sealed class CatalogEditor : Form
{
    readonly TableLayoutPanel fields = new()
    {
        Dock = DockStyle.Top,
        ColumnCount = 2,
        Padding = new(16),
        AutoSize = true,
    };
    readonly Label error = AppTheme.Label("", color: AppTheme.Danger);

    internal CatalogEditor(string title)
    {
        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(fields);
        AppTheme.Window(this);
    }

    internal TextBox Input(string label, string value = "")
    {
        var input = new TextBox { Text = value };
        Field(label, new WardInputFrame(input));
        return input;
    }

    internal void Field(string label, Control input)
    {
        int row = fields.RowCount++;
        fields.RowStyles.Add(new(SizeType.AutoSize));
        var caption = AppTheme.Label(label, AppTheme.Strong);
        caption.AutoSize = true;
        caption.Margin = new(0, 3, 14, 3);
        fields.Controls.Add(caption, 0, row);
        input.Dock = DockStyle.Fill;
        fields.Controls.Add(input, 1, row);
    }

    internal bool Edit(IWin32Window owner, string action, string hint, Action save)
    {
        var accept = new WardButton { Text = action, AutoSize = true };
        var cancel = new WardButton
        {
            Text = "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        AppTheme.Button(accept, primary: true);
        AppTheme.Button(cancel);
        AcceptButton = accept;
        CancelButton = cancel;
        error.Text = hint;
        error.ForeColor = AppTheme.Muted;
        error.MinimumSize = new Size(0, AppTheme.Body.Height * 3);
        Field("", error);
        int dividerRow = fields.RowCount++;
        fields.RowStyles.Add(new(SizeType.AutoSize));
        var divider = AppTheme.Divider(new(0, 8, 0, 8));
        fields.Controls.Add(divider, 0, dividerRow);
        fields.SetColumnSpan(divider, 2);
        int footerRow = fields.RowCount++;
        fields.RowStyles.Add(new(SizeType.AutoSize));
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
        };
        accept.Margin = new(8, 0, 0, 0);
        cancel.Margin = Padding.Empty;
        footer.Controls.Add(accept);
        footer.Controls.Add(cancel);
        fields.Controls.Add(footer, 0, footerRow);
        fields.SetColumnSpan(footer, 2);
        accept.Click += (_, _) =>
        {
            try
            {
                save();
                DialogResult = DialogResult.OK;
            }
            catch (Exception e)
            {
                error.ForeColor = AppTheme.Danger;
                error.Text = e.Message;
            }
        };
        AppTheme.Apply(this);
        ClientSize = new(745, fields.GetPreferredSize(new(745, 0)).Height);
        return ShowDialog(owner) == DialogResult.OK;
    }
}
