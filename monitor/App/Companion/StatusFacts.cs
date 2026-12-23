using LobbyWatch;

// Each item owns its text, accessible name, help text and clipping rectangle.
internal sealed class StatusFact : WardText
{
    readonly WardIcon symbol;

    internal StatusFact(string name, WardIcon symbol)
    {
        Name = AccessibleName = name;
        this.symbol = symbol;
        Font = AppTheme.Small;
        ForeColor = AppTheme.Muted;
        AutoSize = false;
        UseMnemonic = false;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
    }

    internal int TextInset => WardText.LineHeight(Font) + LogicalToDeviceUnits(5);
    internal int NaturalWidth => TextInset + WardText.Measure(Runs);

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal bool MiddleEllipsis { get; init; }

    internal IReadOnlyList<TextRun> VisibleRuns()
    {
        if (!MiddleEllipsis || Runs.Length != 2 || NaturalWidth <= Width)
            return Runs;
        var value = Runs[1];
        int room = Width - TextInset - WardText.Measure([Runs[0]]);
        var text = ShortenMiddle(value.Text, s => WardText.Measure([value with { Text = s }]) <= room);
        return [Runs[0], value with { Text = text }];
    }

    internal void ShowValue(string value, TextRole role = TextRole.Value, HostSummary hosting = default)
    {
        value = CompactMapStatus.SafeText(value, int.MaxValue);
        SetRuns(WardText.Fact(AccessibleName ?? Name, value, role));
        SetHostMark(hosting.Warning);
        string description = hosting == default ? value : value + "\r\n" + hosting.Detail;
        if (AccessibleDescription != description)
        {
            AccessibleDescription = description;
            ControlHelp.SetDetail(this, description);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Text.Length == 0)
            return;
        int icon = WardText.LineHeight(Font),
            left = TextInset;
        var box = new Rectangle(0, (Height - icon) / 2, icon, icon);
        if (HostMark == HostWarning.None)
            WardPaint.Icon(e.Graphics, symbol, box, ForeColor);
        else
            HostIcon.Paint(e.Graphics, box, HostMark);
        Draw(e.Graphics, new Rectangle(left, 0, Math.Max(1, Width - left), Height), VisibleRuns());
    }
}

internal sealed class StatusFacts : TableLayoutPanel
{
    readonly StatusFact[] items;

    internal StatusFacts(params (string Name, WardIcon Icon)[] fields)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        RowCount = 1;
        ColumnCount = fields.Length;
        RowStyles.Add(new(SizeType.Percent, 100));
        items = fields.Select(f => new StatusFact(f.Name, f.Icon)).ToArray();
        for (int i = 0; i < items.Length; i++)
        {
            ColumnStyles.Add(new(SizeType.Percent, 1));
            Controls.Add(items[i], i, 0);
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal int HostIndex { get; init; } = -1;

    internal string ValueAt(int index) => items[index].AccessibleDescription ?? "";

    internal string DetailAt(int index) => ControlHelp.DetailFor(items[index]);

    internal void SetDetail(int index, string detail) => ControlHelp.SetDetail(items[index], detail);

    internal void SetLabel(int index, string label)
    {
        if (items[index].AccessibleName != label)
            items[index].AccessibleName = label;
    }

    internal void SetInk(int index, Color color) => items[index].ForeColor = color;

    internal int LineHeight => WardText.LineHeight(AppTheme.Small) + LogicalToDeviceUnits(8);

    /// <summary>Lines in use. One until <see cref="Fit"/> finds the facts do not fit side by side.</summary>
    internal int Lines { get; private set; } = 1;
    int wanted;
    (int, string)? arranged;

    public override Size GetPreferredSize(Size proposedSize) => new(1, LineHeight * Lines);

    /// <summary>Columns share the available width equally. Use the most columns that fit every visible fact.</summary>
    internal void Fit(int width)
    {
        int[] natural = items
            .Where(i => i.Runs.Length > 0)
            .Select(i => WardText.Measure(i.Runs) + WardText.LineHeight(i.Font) + LogicalToDeviceUnits(12))
            .ToArray();
        wanted =
            natural.Length == 0 || width <= 0 ? 0 : Math.Clamp(width / Math.Max(1, natural.Max()), 1, natural.Length);
        Arrange();
    }

    internal void Stack()
    {
        wanted = 1;
        Arrange();
    }

    void Arrange()
    {
        var shown = items.Where(i => i.Text.Length > 0).ToArray();
        var key = (wanted, string.Join("|", shown.Select(i => i.Name)));
        if (arranged == key)
            return;
        arranged = key;
        int columns = wanted == 0 ? Math.Max(1, shown.Length) : wanted;
        int lines = Math.Max(1, (shown.Length + columns - 1) / columns);
        SuspendLayout();
        foreach (var item in items)
            item.SetVisible(item.Text.Length > 0);
        ColumnStyles.Clear();
        RowStyles.Clear();
        ColumnCount = columns;
        RowCount = lines;
        for (int c = 0; c < columns; c++)
            ColumnStyles.Add(new(SizeType.Percent, 1));
        for (int r = 0; r < lines; r++)
            RowStyles.Add(
                lines == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, LineHeight)
            );
        foreach (var item in items.Where(i => i.Text.Length == 0))
            SetCellPosition(item, new(-1, -1));
        for (int i = 0; i < shown.Length; i++)
            SetCellPosition(shown[i], new(i % columns, i / columns));
        Lines = lines;
        ResumeLayout(true);
    }

    internal void ShowFacts(params string[] values)
    {
        for (int i = 0; i < items.Length; i++)
        {
            items[i].ShowValue(values[i], i == HostIndex ? TextRole.Name : TextRole.Value);
        }
        Arrange();
    }
}
