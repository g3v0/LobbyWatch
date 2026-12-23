// One contextual help window owns its content and the activation watches that dismiss it.
internal sealed class HelpPopup : ToolStripDropDown
{
    readonly Form owner;
    readonly Control target;
    readonly Panel? scroll;
    readonly RichTextBox details;
    ActivationWatch? ownerActivation,
        popupActivation;

    public HelpPopup(Form owner, Control target, string title, string description, string? unavailable)
    {
        this.owner = owner;
        this.target = target;
        Name = "ControlHelpPopup";
        Padding = new Padding(1);
        BackColor = AppTheme.Border;
        AutoClose = true;
        ShowItemToolTips = false;
        DropShadowEnabled = true;
        AccessibleName = title;
        AccessibleDescription = description + (unavailable == null ? "" : " Currently unavailable: " + unavailable);

        var screen = Screen.FromControl(target).WorkingArea;
        int width = (int)(320 * owner.DeviceDpi / 96f);
        if (
            description.Contains("SHA-", StringComparison.OrdinalIgnoreCase)
            || Path.IsPathFullyQualified(description)
            || description.Length == 64 && description.All(char.IsAsciiHexDigit)
        )
            width = Math.Max(
                width,
                TextRenderer.MeasureText("SHA-256: " + new string('0', 64), AppTheme.Mono).Width + 12
            );
        width = Math.Min(width, Math.Max(120, Math.Min(owner.ClientSize.Width, screen.Width) - 64));
        details = SelectableText(width, description);
        var content = BuildContent(width, title, description, unavailable, details);
        int maximumHeight = Math.Max(80, screen.Height - 32);
        var preferred = content.GetPreferredSize(Size.Empty);
        Control body = content;
        if (preferred.Height > maximumHeight)
        {
            scroll = new Panel
            {
                AutoScroll = true,
                BackColor = AppTheme.Surface,
                Margin = Padding.Empty,
                Size = new(preferred.Width + SystemInformation.VerticalScrollBarWidth, maximumHeight),
                AutoScrollMinSize = preferred,
            };
            scroll.Controls.Add(content);
            body = scroll;
        }
        var host = new ToolStripControlHost(body)
        {
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            AutoSize = body == content,
        };
        if (!host.AutoSize)
            host.Size = body.Size;
        Items.Add(host);
    }

    public void ShowAt(Point? point)
    {
        // Keep the bubble beside its control and inside the window when possible.
        // The native drop-down still handles final placement at desktop edges.
        var area = Rectangle.Intersect(
            owner.RectangleToScreen(owner.ClientRectangle),
            Screen.FromControl(target).WorkingArea
        );
        var size = GetPreferredSize(Size.Empty);
        var anchor = point
            ?? (
                target == owner
                    ? owner.PointToScreen(new Point(24, 24))
                    : target.PointToScreen(new Point(0, target.Height + 4))
            );
        if (point != null)
            anchor.Offset(6, 8);
        anchor.X = Math.Max(area.Left, Math.Min(anchor.X, area.Right - size.Width));
        if (anchor.Y + size.Height > area.Bottom)
            anchor.Y = (point?.Y ?? target.PointToScreen(Point.Empty).Y) - size.Height - 4;
        anchor.Y = Math.Max(area.Top, anchor.Y);
        var window = owner.TopLevel ? owner : owner.TopLevelControl as Form ?? owner;
        try
        {
            ownerActivation = new(window.Handle, window.Handle, this);
            popupActivation = new(Handle, window.Handle, this);
            Show(target, target.PointToClient(anchor));
            if (Visible && point == null)
                details.Focus();
        }
        finally
        {
            // A cancelled opening never raises Closed.
            if (!Visible)
                ReleaseActivationWatches();
        }
    }

    static TableLayoutPanel BuildContent(
        int width,
        string title,
        string description,
        string? unavailable,
        RichTextBox details
    )
    {
        var content = new TableLayoutPanel
        {
            BackColor = AppTheme.Surface,
            ForeColor = AppTheme.Ink,
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16),
            Margin = Padding.Empty,
            AccessibleName = title,
            AccessibleDescription = description,
        };
        content.ColumnStyles.Add(new(SizeType.Absolute, width));
        void Text(string text, Font font, Color color, int bottom)
        {
            content.Controls.Add(
                new Label
                {
                    Text = text,
                    Font = font,
                    ForeColor = color,
                    BackColor = AppTheme.Surface,
                    AutoSize = true,
                    MaximumSize = new(width, 0),
                    UseMnemonic = false,
                    Margin = new Padding(0, 0, 0, bottom),
                    AccessibleName = text,
                }
            );
        }
        Text(title, AppTheme.Strong, AppTheme.Ink, 8);
        content.Controls.Add(details);
        if (unavailable != null)
            Text("Currently unavailable\n" + unavailable, AppTheme.Body, AppTheme.Accent, 12);
        Text("Ctrl+C copies selected text  ·  Esc closes", AppTheme.Small, AppTheme.Muted, 0);
        return content;
    }

    static RichTextBox SelectableText(int width, string description)
    {
        var box = new RichTextBox
        {
            Name = "HelpDetailText",
            AccessibleName = "Details",
            Text = description,
            ReadOnly = true,
            DetectUrls = false,
            HideSelection = false,
            ScrollBars = RichTextBoxScrollBars.None,
            BorderStyle = BorderStyle.None,
            BackColor = AppTheme.Surface,
            ForeColor = AppTheme.Ink,
            Font = AppTheme.Body,
            Width = width,
            Height = AppTheme.Body.Height + 6,
            Margin = new Padding(0, 0, 0, 12),
        };
        box.ContentsResized += (_, e) => box.Height = Math.Max(box.Font.Height + 4, e.NewRectangle.Height + 4);
        // RichEdit uses LF character offsets. Style the original value in place so a
        // selection copies the exact text, including spaces in paths and line wraps.
        box.CreateControl();
        string text = box.Text;
        int start = 0;
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.TrimStart();
            int indent = line.Length - trimmed.Length;
            int separator = trimmed.IndexOf(": ", StringComparison.Ordinal);
            bool caption =
                separator is > 0 and <= 48
                && !trimmed[..separator].Contains('\\')
                && !trimmed[..separator].Contains('/');
            if (!caption && trimmed.StartsWith("SHA-", StringComparison.OrdinalIgnoreCase))
            {
                separator = trimmed.IndexOf(' ');
                caption = separator > 0;
            }
            int valueStart = 0;
            if (caption)
            {
                int end = separator + (trimmed[separator] == ':' ? 1 : 0);
                box.Select(start + indent, end);
                box.SelectionFont = AppTheme.Strong;
                box.SelectionColor = AppTheme.Info;
                valueStart = end;
            }
            string value = trimmed[valueStart..].TrimStart();
            if (
                value.Length > 0
                && (Path.IsPathFullyQualified(value) || value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit))
            )
            {
                box.Select(start + line.Length - value.Length, value.Length);
                box.SelectionFont = AppTheme.Mono;
            }
            start += line.Length + 1;
        }
        box.Select(0, 0);
        return box;
    }

    public bool HandleNavigationKey(Keys key)
    {
        if (key == Keys.Escape)
        {
            Close();
            return true;
        }
        if (scroll == null || key is not (Keys.Home or Keys.End or Keys.PageDown or Keys.PageUp))
            return false;
        int y = key switch
        {
            Keys.Home => 0,
            Keys.End => scroll.DisplayRectangle.Height,
            Keys.PageDown => -scroll.AutoScrollPosition.Y + scroll.ClientSize.Height,
            _ => Math.Max(0, -scroll.AutoScrollPosition.Y - scroll.ClientSize.Height),
        };
        scroll.AutoScrollPosition = new(0, y);
        return true;
    }

    // Activation is sent directly to a window procedure. A queued-message filter does not
    // see it, and the drop-down may be the active HWND instead of its owning form.
    sealed class ActivationWatch : NativeWindow
    {
        readonly nint ownerHandle;
        readonly ToolStripDropDown menu;

        public ActivationWatch(nint handle, nint ownerHandle, ToolStripDropDown menu)
        {
            this.ownerHandle = ownerHandle;
            this.menu = menu;
            AssignHandle(handle);
        }

        protected override void WndProc(ref Message m)
        {
            const int activate = 0x0006,
                activateApp = 0x001C;
            bool appLost = m.Msg == activateApp && m.WParam == 0;
            bool windowLost =
                m.Msg == activate
                && (m.WParam.ToInt64() & 0xFFFF) == 0
                && m.LParam != ownerHandle
                && m.LParam != menu.Handle;
            base.WndProc(ref m);
            if ((appLost || windowLost) && menu.Visible)
                menu.Close();
        }
    }

    protected override void OnClosed(ToolStripDropDownClosedEventArgs e)
    {
        ReleaseActivationWatches();
        base.OnClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ReleaseActivationWatches();
        base.Dispose(disposing);
    }

    void ReleaseActivationWatches()
    {
        ownerActivation?.ReleaseHandle();
        popupActivation?.ReleaseHandle();
        ownerActivation = popupActivation = null;
    }
}
