// Opt in before base.CreateParams is evaluated: WinForms reads these even from
// base constructors. This lets Windows theme the native scrolling parts while
// retaining its scrolling, focus, keyboard and accessibility behavior.
internal sealed class WardFlowPanel : FlowLayoutPanel
{
    protected override CreateParams CreateParams
    {
        get
        {
            SetStyle(ControlStyles.ApplyThemingImplicitly, true);
            return base.CreateParams;
        }
    }
}

internal sealed class WardScrollPanel : Panel
{
    internal void ScrollWheel(MouseEventArgs e) => OnMouseWheel(e);

    protected override CreateParams CreateParams
    {
        get
        {
            SetStyle(ControlStyles.ApplyThemingImplicitly, true);
            return base.CreateParams;
        }
    }
}

internal sealed class WardGrid : DataGridView
{
    public WardGrid()
    {
        DoubleBuffered = true;
    }

    internal WardScrollTrack? Track;

    internal void ScrollWheel(MouseEventArgs e) => OnMouseWheel(e);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Track is not { Visible: true } track)
            return;
        var area = Rectangle.FromLTRB(
            0,
            ColumnHeadersVisible ? ColumnHeadersHeight : 0,
            VerticalScrollBar.Left,
            VerticalScrollBar.Bottom
        );
        WardScrollTrack.Shade(e.Graphics, area, track.Above, track.Below);
    }

    internal void DiagnosticClickHeader(int column) =>
        OnColumnHeaderMouseClick(new(column, -1, 8, 8, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)));

    internal void DiagnosticClickCell(int column, int row, double fraction = 0.5, bool twice = false)
    {
        var cell = new DataGridViewCellEventArgs(column, row);
        if (twice)
            OnCellDoubleClick(cell);
        else
        {
            OnCellClick(cell);
            OnCellMouseClick(
                new(
                    column,
                    row,
                    (int)(Columns[column].Width * fraction),
                    Rows[row].Height / 2,
                    new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)
                )
            );
        }
    }
}

// A workspace keeps its controls, selection and drafts when it moves between
// the main shell and a separate window. Closing a detached workspace docks it.
internal class WorkspaceForm : Form
{
    // Keep commands at their measured width. A title, search field or other
    // flexible control gets the remaining room without moving its neighbours.
    protected static TableLayoutPanel CommandRow(Control leading, params Control[] commands)
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            ColumnCount = commands.Length + 1,
            RowCount = 1,
        };
        row.RowStyles.Add(new(SizeType.AutoSize));
        row.ColumnStyles.Add(new(SizeType.Percent, 100));
        row.Controls.Add(leading, 0, 0);
        for (int i = 0; i < commands.Length; i++)
        {
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            commands[i].Anchor = AnchorStyles.Left;
            row.Controls.Add(commands[i], i + 1, 0);
        }
        return row;
    }

    // Only round the initial layout. Dragging always follows the pointer.
    protected static int GridPaneHeight(DataGridView grid, Control? card, int budget)
    {
        int header = grid.ColumnHeadersHeight + (card?.Padding.Vertical ?? 0);
        int row = grid.RowTemplate.Height;
        return header + Math.Max(2, (budget - header) / row) * row;
    }

    protected static TableLayoutPanel TitleRow(string title, params Control[] commands)
    {
        var heading = AppTheme.Label(title, AppTheme.Heading);
        heading.AutoSize = true;
        var row = CommandRow(heading, commands);
        row.Margin = new(0, 0, 0, 6);
        return row;
    }

    // Standard bottom action bar: subtle top divider, secondary/left controls on the left,
    // an optional flexible status control in the middle, and primary/workflow controls on the right.
    protected static TableLayoutPanel ActionFooter(
        string name,
        IReadOnlyList<Control> left,
        IReadOnlyList<Control> right,
        bool divider = true,
        Control? status = null
    )
    {
        var bar = new TableLayoutPanel
        {
            Name = name,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            ColumnCount = left.Count + 1 + right.Count,
            RowCount = divider ? 2 : 1,
        };
        int row = 0;
        if (divider)
        {
            bar.RowStyles.Add(new(SizeType.AutoSize));
            var line = AppTheme.Divider(new(0, 8, 0, 8));
            bar.Controls.Add(line, 0, 0);
            bar.SetColumnSpan(line, bar.ColumnCount);
            row = 1;
        }
        bar.RowStyles.Add(new(SizeType.AutoSize));
        for (int i = 0; i < left.Count; i++)
        {
            bar.ColumnStyles.Add(new(SizeType.AutoSize));
            left[i].Anchor = AnchorStyles.Left;
            left[i].Margin = new(0, 0, 6, 0);
            bar.Controls.Add(left[i], i, row);
        }
        bar.ColumnStyles.Add(new(SizeType.Percent, 100));
        if (status != null)
        {
            status.Dock = DockStyle.Fill;
            status.Margin = new(0, 0, 8, 0);
            bar.Controls.Add(status, left.Count, row);
        }
        int offset = left.Count + 1;
        for (int i = 0; i < right.Count; i++)
        {
            bar.ColumnStyles.Add(new(SizeType.AutoSize));
            right[i].Anchor = AnchorStyles.Right;
            right[i].Margin = new(6, 0, 0, 0);
            bar.Controls.Add(right[i], offset + i, row);
        }
        return bar;
    }

    internal virtual Control? ActiveSearch => null;

    internal bool FocusSearch()
    {
        if (ActiveSearch is not { Visible: true, Enabled: true } target || !target.Focus())
            return false;
        if (target is TextBoxBase text)
            text.SelectAll();
        if (target is ComboBox combo)
            combo.SelectAll();
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F) && FocusSearch())
            return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Action? ReturnToWorkspace { get; set; }

    /// <summary>
    /// The work a page's one-second timer does. It runs whether or not anything
    /// happened, so it must change nothing on screen when nothing did: no
    /// rewritten text, no rebinding, no rebuilt lists. The stability suite
    /// calls this directly and fails on any change.
    /// </summary>
    internal virtual void RefreshTick() { }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        WardText.ClearCache();
        base.OnDpiChanged(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && ReturnToWorkspace != null)
        {
            e.Cancel = true;
            BeginInvoke(ReturnToWorkspace);
            return;
        }
        base.OnFormClosing(e);
    }
}
