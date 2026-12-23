using System.Drawing.Drawing2D;

internal class WheelSafeComboBox : ComboBox
{
    protected override void WndProc(ref Message message)
    {
        if (message.Msg != EditorWheel.MessageId)
            base.WndProc(ref message);
        else if (!DroppedDown)
            EditorWheel.ScrollPage(this, ref message);
    }
}

// Native selection, dropdown, keyboard navigation and accessibility remain with
// ComboBox. Only the closed face and list items use the application's palette.
internal class WardComboBox : WheelSafeComboBox
{
    protected override CreateParams CreateParams
    {
        get
        {
            SetStyle(ControlStyles.ApplyThemingImplicitly, false);
            return base.CreateParams;
        }
    }

    public WardComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = AppTheme.Surface;
        ForeColor = AppTheme.Ink;
        IntegralHeight = true;
        MaxDropDownItems = 8;
        UpdateMetrics();
    }

    int Px(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    void UpdateMetrics() => ItemHeight = Math.Max(Px(26), Font.Height + Px(10));

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateMetrics();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        UpdateMetrics();
    }

    // The owner-drawn face is taller than a stock combo box. Report the real
    // height, or a layout panel sizes the control to the stock height and the
    // control immediately grows back, twice per layout pass.
    public override Size GetPreferredSize(Size proposedSize)
    {
        var size = base.GetPreferredSize(proposedSize);
        return new(size.Width, IsHandleCreated ? Height : ItemHeight + 6);
    }

    // While its list is open, a combo box reports the row under the pointer (or
    // the one reached with the arrow keys) as SelectedIndex, before anything
    // has been chosen. Code that draws from SelectedIndex therefore follows the
    // pointer: the history filter re-filtered its table for every option that
    // was merely passed over, which also closed the list.
    //
    // ChosenIndex is the answer to "what did the user pick". It stays at the
    // value the list opened with until the list has closed and Windows has
    // finished applying or cancelling the selection. Anything that redraws,
    // filters or saves reads ChosenIndex / ChosenItem and listens to
    // ChosenChanged; SelectedIndex is for setting a value from code.
    bool choosing,
        accepted;
    int beforeChoosing = -1;
    public int ChosenIndex => choosing ? beforeChoosing : SelectedIndex;
    public object? ChosenItem => ChosenIndex is var index && index >= 0 && index < Items.Count ? Items[index] : null;

    /// <summary>Raised once per settled choice, never while the list is open.</summary>
    public event EventHandler? ChosenChanged;

    protected override void OnDropDown(EventArgs e)
    {
        if (!choosing)
        {
            beforeChoosing = SelectedIndex;
            choosing = true;
            accepted = false;
        }
        base.OnDropDown(e);
    }

    protected override void OnDropDownClosed(EventArgs e)
    {
        base.OnDropDownClosed(e);
        // The close notification arrives before the selection is final (a
        // click reports its change afterwards, a cancel restores the old row),
        // so the outcome is read once those messages have been handled.
        if (IsHandleCreated)
            BeginInvoke(SettleChoice);
        else
            SettleChoice();
    }

    void SettleChoice()
    {
        if (!choosing || IsDisposed || IsHandleCreated && DroppedDown)
            return;
        // Escape or a click elsewhere cancels. Windows leaves a row reached
        // with the arrow keys selected even then, so it is put back here.
        if (!accepted && SelectedIndex != beforeChoosing && beforeChoosing < Items.Count)
            SelectedIndex = beforeChoosing;
        choosing = false;
        if (SelectedIndex != beforeChoosing)
            ChosenChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnSelectionChangeCommitted(EventArgs e)
    {
        accepted = true;
        base.OnSelectionChangeCommitted(e);
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (!choosing)
            ChosenChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        // A list that goes away with its window never reports closing.
        choosing = false;
        base.OnHandleDestroyed(e);
    }

    // The height of a drop-down list belongs to Windows: the item height plus
    // the frame. A layout panel does not know that and asks for the stock
    // height on every pass; Windows shrinks the control and grows it back, and
    // an open list closes on that resize. WinForms never sees the size change,
    // so nothing reported it. Once the control exists, it keeps its height.
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified) =>
        base.SetBoundsCore(x, y, width, IsHandleCreated ? Height : height, specified);

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using var fill = new SolidBrush(selected ? AppTheme.Selection : AppTheme.Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        string text = e.Index >= 0 && e.Index < Items.Count ? GetItemText(Items[e.Index]) ?? "" : Text;
        var textBounds = Rectangle.Inflate(e.Bounds, -Px(10), 0);
        DrawChoice(e.Graphics, e.Index, text, textBounds);
        if ((e.State & DrawItemState.Focus) != 0)
            e.DrawFocusRectangle();
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        const int paint = 0x000F,
            print = 0x0317,
            printClient = 0x0318;
        if (message.Msg == paint && IsHandleCreated)
        {
            using var graphics = Graphics.FromHwnd(Handle);
            DrawFace(graphics);
        }
        else if (message.Msg is print or printClient && message.WParam != 0)
        {
            using var graphics = Graphics.FromHdc(message.WParam);
            DrawFace(graphics);
        }
    }

    internal sealed record ItalicExample(string Before, string Example, string After)
    {
        public override string ToString() => Before + Example + After;
    }

    bool personalRatings;

    // Narrow panes may use a short caption on the closed face. Keep the full
    // option text for the drop-down, keyboard search and accessibility.
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    internal Func<object, string?>? CompactCaption { get; init; }

    internal void AddPersonalRatings(string separator = "/")
    {
        personalRatings = true;
        Items.AddRange(["Unrated", .. Enumerable.Range(1, 5).Select(value => $"{value}{separator}5")]);
    }

    void DrawChoice(Graphics g, int index, string text, Rectangle box)
    {
        const TextFormatFlags format =
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        Color ink;
        if (!Enabled)
            ink = AppTheme.Muted;
        else if (personalRatings)
            ink = AppTheme.PersonalRatingInk(index);
        else
            ink = ForeColor;
        if (index < 0 || Items[index] is not ItalicExample sample)
        {
            TextRenderer.DrawText(g, text, Font, box, ink, format | TextFormatFlags.EndEllipsis);
            return;
        }
        foreach (
            var (part, font) in new[] { (sample.Before, Font), (sample.Example, AppTheme.Italic), (sample.After, Font) }
        )
        {
            if (part.Length == 0 || box.Width <= 0)
                continue;
            TextRenderer.DrawText(
                g,
                part,
                font,
                box,
                ink,
                format | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis
            );
            int width = TextRenderer.MeasureText(g, part, font, Size.Empty, format | TextFormatFlags.NoPadding).Width;
            box = Rectangle.FromLTRB(box.Left + width, box.Top, box.Right, box.Bottom);
        }
    }

    void DrawFace(Graphics graphics)
    {
        if (Width < 2 || Height < 2)
            return;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        using var path = WardPaint.Round(new Rectangle(0, 0, Width - 1, Height - 1), Px(6));
        using var fill = new SolidBrush(AppTheme.Surface);
        using var border = new Pen(Focused ? AppTheme.Accent : AppTheme.Border);
        graphics.FillPath(fill, path);
        graphics.DrawPath(border, path);
        Color ink = Enabled ? ForeColor : AppTheme.Muted;
        var face = new Rectangle(Px(10), 0, Math.Max(1, Width - Px(42)), Height);
        string caption = Text;
        if (
            CompactCaption != null
            && SelectedItem is { } item
            && TextRenderer.MeasureText(graphics, caption, Font).Width > face.Width
        )
            caption = CompactCaption(item) ?? caption;
        DrawChoice(graphics, SelectedIndex, caption, face);
        int x = Width - Px(18),
            y = Height / 2;
        using var caret = new Pen(ink, Math.Max(1, 1.5f * DeviceDpi / 96f))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        graphics.DrawLines(
            caret,
            [new Point(x - Px(4), y - Px(2)), new Point(x, y + Px(2)), new Point(x + Px(4), y - Px(2))]
        );
    }
}

// Give wheel input to the scrollable page before the native editor can use it
// to select an item or spin a number. Preserve the original precision and keys.
internal static class EditorWheel
{
    internal const int MessageId = 0x020A; // WM_MOUSEWHEEL

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    internal static void ScrollPage(Control editor, ref Message message)
    {
        for (var parent = editor.Parent; parent != null; parent = parent.Parent)
            if (parent is ScrollableControl { AutoScroll: true } page && page.VerticalScroll.Visible)
            {
                message.Result = SendMessage(page.Handle, message.Msg, message.WParam, message.LParam);
                return;
            }
    }
}

internal sealed class WardNumericUpDown : NumericUpDown
{
    protected override void WndProc(ref Message message)
    {
        if (message.Msg == EditorWheel.MessageId)
            EditorWheel.ScrollPage(this, ref message);
        else
            base.WndProc(ref message);
    }
}

// A multi-line note keeps the native editor inside the same rounded field used
// by single-line inputs, so every text entry in the app reads as one family.
internal sealed class WardTextFrame : Panel
{
    internal static Color FieldColor => SystemInformation.HighContrast ? SystemColors.Window : AppTheme.Canvas;

    public WardTextFrame(TextBox editor)
    {
        ResizeRedraw = true;
        DoubleBuffered = true;
        BackColor = FieldColor;
        Padding = new(10, 8, 4, 8);
        editor.BorderStyle = BorderStyle.None;
        editor.BackColor = FieldColor;
        editor.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : AppTheme.Ink;
        editor.Dock = DockStyle.Fill;
        editor.Margin = Padding.Empty;
        Controls.Add(editor);
        editor.Enter += (_, _) => Invalidate();
        editor.Leave += (_, _) => Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = WardPaint.Round(new Rectangle(0, 0, Width - 1, Height - 1), 6 * DeviceDpi / 96f);
        using var fill = new SolidBrush(FieldColor);
        using var border = new Pen(
            SystemInformation.HighContrast ? (ContainsFocus ? SystemColors.Highlight : SystemColors.WindowText)
            : ContainsFocus ? AppTheme.Accent
            : AppTheme.Border
        );
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
    }
}

// Keep real editable controls (including selection, validation and native number
// keys) inside a consistent padded field, instead of replacing their behavior.
internal sealed class WardInputFrame : Panel
{
    readonly Control editor;

    public WardInputFrame(Control editor)
    {
        this.editor = editor;
        ResizeRedraw = true;
        DoubleBuffered = true;
        BackColor = AppTheme.Surface;
        if (editor is TextBox box)
            box.BorderStyle = BorderStyle.None;
        if (editor is NumericUpDown number)
            number.BorderStyle = BorderStyle.None;
        editor.Margin = Padding.Empty;
        Controls.Add(editor);
        editor.Enter += (_, _) => Invalidate();
        editor.Leave += (_, _) => Invalidate();
        Height = Math.Max(36, editor.PreferredSize.Height + 14);
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (editor == null)
            return;
        int inset = (int)Math.Round(10 * DeviceDpi / 96f);
        int height = editor.PreferredSize.Height;
        editor.SetBounds(inset, Math.Max(0, (Height - height) / 2), Math.Max(1, Width - inset * 2), height);
    }

    public override Size GetPreferredSize(Size proposedSize) =>
        new(
            Width,
            Math.Max(
                (int)Math.Round(36 * DeviceDpi / 96f),
                editor.PreferredSize.Height + (int)Math.Round(14 * DeviceDpi / 96f)
            )
        );

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = WardPaint.Round(new Rectangle(0, 0, Width - 1, Height - 1), 6 * DeviceDpi / 96f);
        using var fill = new SolidBrush(AppTheme.Surface);
        using var border = new Pen(ContainsFocus ? AppTheme.Accent : AppTheme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
    }
}
