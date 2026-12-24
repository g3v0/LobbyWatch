using LobbyWatch;

internal sealed partial class MatchHistoryForm
{
    readonly WardButton chooseColumns = new()
    {
        Name = "MatchColumns",
        Text = "Columns…",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
    };
    readonly Action<MatchColumnSetting[]>? saveColumns;
    MatchColumnSetting[] columnLayout = [];
    bool arrangingColumns;

    static bool NormalColumn(string key) =>
        key is "Saved" or "LobbyAndMap" or "Host" or "Result" or "Evidence" or "MapReview";

    static (int Minimum, int Default) ColumnWidth(string key) =>
        key switch
        {
            "LobbyAndMap" => (150, 188),
            "Host" => (126, 148),
            "Saved" => (112, 118),
            "Evidence" => (124, 145),
            "MapReview" => (126, 136),
            "GameElo" => (110, 132),
            "Length" => (74, 80),
            _ => (96, 102),
        };

    DataGridViewColumn[] GridColumns() => matches.Columns.Cast<DataGridViewColumn>().ToArray();

    MatchColumnSetting[] DefaultColumns() =>
        GridColumns()
            .Select(c => new MatchColumnSetting(
                c.DataPropertyName,
                NormalColumn(c.DataPropertyName),
                ColumnWidth(c.DataPropertyName).Default
            ))
            .ToArray();

    void ConfigureMatchColumns(MatchColumnSetting[] saved)
    {
        var defaults = DefaultColumns();
        columnLayout = saved
            .Where(c => defaults.Any(d => c.Key == d.Key))
            .Concat(defaults)
            .DistinctBy(c => c.Key)
            .ToArray();
        matches.AllowUserToResizeColumns = true;
        matches.ScrollBars = ScrollBars.Both;
        foreach (var column in GridColumns())
        {
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            column.MinimumWidth = ColumnWidth(column.DataPropertyName).Minimum;
            column.Resizable = DataGridViewTriState.True;
        }
        matches.ColumnWidthChanged += (_, e) =>
        {
            if (arrangingColumns || e.Column == null)
                return;
            string key = e.Column.DataPropertyName;
            columnLayout = columnLayout.Select(c => c.Key == key ? c with { Width = e.Column.Width } : c).ToArray();
            PersistColumns();
        };
        matches.ClientSizeChanged += (_, _) => FitDefaultMatchColumns();
    }

    // Fit complete columns through Host first. The remaining columns can
    // scroll into view. Never persist a transient split or window size.
    void FitDefaultMatchColumns()
    {
        if (arrangingColumns || matches.ClientSize.Width == 0 || !columnLayout.SequenceEqual(DefaultColumns()))
            return;
        var visible = GridColumns().Where(c => c.Visible).OrderBy(c => c.DisplayIndex).ToArray();
        int available = matches.ClientSize.Width - SystemInformation.VerticalScrollBarWidth;
        int count = visible.Length;
        int minimum = visible.Sum(c => c.MinimumWidth);
        while (count > 4 && minimum > available)
            minimum -= visible[--count].MinimumWidth;
        // Give the BattleTag room for its numeric suffix before distributing
        // spare space. Keep manual resize limits independent of this preference.
        int spare = Math.Max(0, available - minimum);
        int hostRoom = Math.Min(spare, 14);
        int extra = spare - hostRoom;
        int desired = visible.Take(count).Sum(c => ColumnWidth(c.DataPropertyName).Default - c.MinimumWidth);
        desired -= hostRoom;
        arrangingColumns = true;
        try
        {
            for (int i = 0; i < visible.Length; i++)
            {
                var column = visible[i];
                int width = ColumnWidth(column.DataPropertyName).Default;
                if (i < count)
                {
                    int basis = column.MinimumWidth + (column.DataPropertyName == "Host" ? hostRoom : 0);
                    int room = width - basis;
                    int share = desired == 0 ? 0 : (int)Math.Round((double)extra * room / desired);
                    width = basis + share;
                    extra -= share;
                    desired -= room;
                }
                if (column.Width != width)
                    column.Width = width;
            }
        }
        finally
        {
            arrangingColumns = false;
        }
    }

    void ApplyMatchColumns()
    {
        arrangingColumns = true;
        try
        {
            chooseColumns.SetVisible(advanced);
            var columns = GridColumns().ToDictionary(c => c.DataPropertyName);
            var order = advanced ? columnLayout : DefaultColumns();
            var visible = columnLayout
                .Where(c => (advanced ? c.Visible : NormalColumn(c.Key)) && (c.Key != "LocalSkill" || localSkill))
                .Select(c => c.Key)
                .ToHashSet();
            if (visible.Count == 0)
                visible.Add("Saved");
            for (int i = 0; i < order.Length; i++)
            {
                var column = columns[order[i].Key];
                column.DisplayIndex = i;
                column.Visible = visible.Contains(order[i].Key);
                var width = columnLayout.First(c => c.Key == column.DataPropertyName).Width;
                column.Width = Math.Clamp(width, column.MinimumWidth, 4000);
            }
        }
        finally
        {
            arrangingColumns = false;
        }
        FitDefaultMatchColumns();
    }

    void PersistColumns()
    {
        try
        {
            saveColumns?.Invoke(columnLayout.ToArray());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowError(error);
        }
    }

    internal MatchColumnChooser ColumnChooser() =>
        new(
            columnLayout,
            DefaultColumns(),
            GridColumns().ToDictionary(c => c.DataPropertyName, c => c.HeaderText),
            localSkill
        );

    void ChooseColumns()
    {
        using var dialog = ColumnChooser();
        if (dialog.ShowDialog(this) == DialogResult.OK)
            SetMatchColumns(dialog.Choices());
    }

    internal void SetMatchColumns(MatchColumnSetting[] choices)
    {
        columnLayout = choices;
        ApplyMatchColumns();
        PersistColumns();
    }
}

internal sealed class MatchColumnChooser : Form
{
    readonly CheckedListBox list = new()
    {
        Name = "ColumnChecklist",
        CheckOnClick = true,
        Dock = DockStyle.Fill,
        IntegralHeight = false,
    };
    readonly Dictionary<string, string> labels;
    readonly bool localSkill;

    sealed record Choice(MatchColumnSetting Setting, string Label)
    {
        public override string ToString() => Label;
    }

    internal MatchColumnChooser(
        MatchColumnSetting[] initial,
        MatchColumnSetting[] defaults,
        Dictionary<string, string> labels,
        bool localSkill
    )
    {
        this.labels = labels;
        this.localSkill = localSkill;
        Text = "Match columns";
        ClientSize = new(420, 350);
        MinimumSize = new(370, 320);
        StartPosition = FormStartPosition.CenterParent;
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new(12),
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.Controls.Add(list, 0, 0);
        var edit = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        var up = new WardButton { Text = "Move up", AutoSize = true };
        var down = new WardButton { Text = "Move down", AutoSize = true };
        var reset = new WardButton { Text = "Reset to defaults", AutoSize = true };
        up.Click += (_, _) => MoveItem(-1);
        down.Click += (_, _) => MoveItem(1);
        reset.Click += (_, _) => Populate(defaults);
        edit.Controls.AddRange([up, down, reset]);
        root.Controls.Add(edit, 0, 1);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
        };
        var ok = new WardButton
        {
            Text = "Apply",
            AutoSize = true,
            DialogResult = DialogResult.OK,
        };
        var cancel = new WardButton
        {
            Text = "Cancel",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        actions.Controls.AddRange([ok, cancel]);
        AcceptButton = ok;
        CancelButton = cancel;
        root.Controls.Add(actions, 0, 2);
        Controls.Add(root);
        AppTheme.Window(this);
        AppTheme.Apply(this);
        Populate(initial);
        FormClosing += (_, e) =>
        {
            if (
                DialogResult == DialogResult.OK
                && !Choices().Any(c => c.Visible && (localSkill || c.Key != "LocalSkill"))
            )
            {
                e.Cancel = true;
                MessageBox.Show(this, "Choose at least one available column.", Text);
            }
        };
    }

    void Populate(MatchColumnSetting[] choices)
    {
        list.Items.Clear();
        foreach (var item in choices)
            list.Items.Add(
                new Choice(
                    item,
                    labels[item.Key] + (item.Key == "LocalSkill" && !localSkill ? " (off in Settings)" : "")
                ),
                item.Visible
            );
    }

    internal void MoveItem(int offset)
    {
        int from = list.SelectedIndex,
            to = from + offset;
        if (from < 0 || to < 0 || to >= list.Items.Count)
            return;
        var item = list.Items[from];
        var state = list.GetItemCheckState(from);
        list.Items.RemoveAt(from);
        list.Items.Insert(to, item);
        list.SetItemCheckState(to, state);
        list.SelectedIndex = to;
    }

    internal MatchColumnSetting[] Choices() =>
        list
            .Items.Cast<Choice>()
            .Select((item, index) => item.Setting with { Visible = list.GetItemChecked(index) })
            .ToArray();
}
