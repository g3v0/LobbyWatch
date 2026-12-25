using LobbyWatch;

/// <summary>Shared visual language for native Windows controls.</summary>
internal static class AppTheme
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, object> styledButtons = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridView, object> styledGrids = new();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, object> styledFrames = new();
    public static readonly Color Canvas = Color.FromArgb(15, 23, 42);
    public static readonly Color Surface = Color.FromArgb(30, 41, 59);
    public static readonly Color Ink = Color.FromArgb(248, 250, 252);
    public static readonly Color Muted = Color.FromArgb(170, 186, 207);
    public static readonly Color Border = Color.FromArgb(51, 65, 85);
    public static readonly Color Accent = Color.FromArgb(37, 99, 170);
    public static readonly Color Rail = Color.FromArgb(17, 28, 45);
    public static readonly Color RailHover = Color.FromArgb(39, 57, 80);
    public static readonly Color Selection = Color.FromArgb(43, 65, 89);
    public static readonly Color Warning = Color.FromArgb(253, 186, 116);
    public static readonly Color Info = Color.FromArgb(147, 197, 253);

    /// <summary>Confirmed cheats and a file in use that differs from the lobby hash.</summary>
    public static readonly Color Danger = Color.FromArgb(248, 113, 113);
    public static readonly Color FakeMap = ColorTranslator.FromHtml(CompactMapStatus.FakeMapRgb);

    /// <summary>Secondary cautions such as a scan needing review or a hash comparison.</summary>
    public static readonly Color Suspicious = ColorTranslator.FromHtml(LobbyWatch.CompactMapStatus.SuspiciousRgb);

    /// <summary>For a file or hash that is what it should be.</summary>
    public static readonly Color Good = Color.FromArgb(74, 222, 128);

    // Map verdicts need more separation than the blue-tinted UI text colors.
    public static readonly Color Variant = Color.FromArgb(88, 169, 255);
    public static readonly Color Unverified = Color.FromArgb(184, 189, 197);

    /// <summary>The ground of a card set into a surface.</summary>
    public static readonly Color Inset = Color.FromArgb(22, 32, 49);

    /// <summary>Semantic palette for destructive actions, accents, and disabled states.</summary>
    public static readonly Color SelectionAccent = Color.FromArgb(100, 185, 237);
    public static readonly Color SuccessSurface = Color.FromArgb(21, 105, 67);
    public static readonly Color SuccessHover = Color.FromArgb(28, 128, 82);
    public static readonly Color WarningInk = Color.FromArgb(255, 178, 163);
    public static readonly Color DangerSurface = Color.FromArgb(56, 28, 34);
    public static readonly Color DangerHover = Color.FromArgb(78, 36, 44);
    public static readonly Color DangerBorder = Color.FromArgb(148, 66, 74);
    public static readonly Color DangerInk = Color.FromArgb(254, 202, 202);
    public static readonly Color DisabledInk = Color.FromArgb(110, 126, 148);
    public static readonly Color DisabledBorder = Color.FromArgb(40, 52, 70);

    // Personal ratings share one palette on both the regular and selected backgrounds.
    internal static Color PersonalRatingInk(int? rating) =>
        rating switch
        {
            1 => Color.FromArgb(255, 140, 148),
            2 => Color.FromArgb(255, 170, 112),
            3 => Color.FromArgb(255, 210, 113),
            4 => Color.FromArgb(186, 230, 133),
            5 => Color.FromArgb(93, 221, 151),
            _ => Muted,
        };

    public static Color VerdictInk(Color color, bool suspicious) => suspicious ? FakeMap : ReadableAccent(color);

    public static Color ReadableAccent(Color color) =>
        Color.FromArgb((color.R + 255) / 2, (color.G + 255) / 2, (color.B + 255) / 2);

    public static readonly Font Body = new("Segoe UI", 10);
    public static readonly Font Strong = new("Segoe UI Semibold", 10);
    public static readonly Font Small = new("Segoe UI", 9);
    public static readonly Font Heading = new("Segoe UI Semibold", 22);
    public static readonly Font Brand = new("Segoe UI Semibold", 15);
    public static readonly Font Mono = new("Consolas", 9);

    // Keep the multi-size icon for WinForms to select the caption and taskbar frames.
    static readonly Icon windowIcon = new(typeof(AppTheme), "LobbyWatch.ico");
    internal static readonly Icon SmallIcon = new(windowIcon, SystemInformation.SmallIconSize);
    internal static readonly Bitmap Logo = LoadLogo();

    static Bitmap LoadLogo()
    {
        // The sidebar and setup always show the map, even in a small layout.
        using var full = new Icon(windowIcon, 128, 128);
        return full.ToBitmap();
    }

    public static readonly Font ChipFont = new("Segoe UI Semibold", 9);
    static readonly Font FactLabel = new("Segoe UI", 10, FontStyle.Bold);
    static BattleTagStyle playerStyle;

    internal static void ApplyPlayerStyle(BattleTagStyle style)
    {
        if (playerStyle == style)
            return;
        playerStyle = style;
        WardText.ClearCache();
        static void Remeasure(Control control)
        {
            if (control is CurrentMapCard card)
                card.ArrangeContext();
            if (control is MatchReviewHeader header)
                header.PerformLayout();
            if (control is WardEvidence evidence)
                evidence.Arrange();
            foreach (Control child in control.Controls)
                Remeasure(child);
        }
        foreach (Form form in Application.OpenForms)
        {
            if (form.Parent != null)
                continue; // Embedded workspaces are children of the main window.
            Remeasure(form);
            form.Invalidate(true);
        }
    }

    internal static readonly Font Italic = new("Segoe UI", 10, FontStyle.Italic);

    internal static (Font Font, Color Color) RunStyle(TextRole role) =>
        role switch
        {
            TextRole.Label => (FactLabel, Color.FromArgb(151, 197, 233)),
            TextRole.Name or TextRole.OwnerName => (
                playerStyle == BattleTagStyle.NameItalic ? Italic : Body,
                role == TextRole.OwnerName ? Good : Ink
            ),
            TextRole.Tag => (playerStyle == BattleTagStyle.TagItalic ? Italic : Body, Color.FromArgb(141, 157, 178)),
            TextRole.Strong => (Strong, Ink),
            TextRole.Muted => (Body, Muted),
            TextRole.Mono => (Mono, Ink),
            TextRole.Alarm => (Strong, Danger),
            TextRole.Caution => (Strong, Suspicious),
            TextRole.Good => (Strong, Good),
            _ => (Body, Ink),
        };

    public static void Chrome(Form form)
    {
        if (styledFrames.TryGetValue(form, out _))
            return;
        styledFrames.Add(form, new());
        form.Icon = windowIcon;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) && !SystemInformation.HighContrast)
        {
            // Use the framework properties so colors survive activation, resize
            // and handle recreation instead of being reset by its native theme.
            form.FormBorderColor = Border;
            form.FormCaptionBackColor = Rail;
            form.FormCaptionTextColor = Ink;
        }
    }

    public static void Window(Form form)
    {
        ControlHelp.Enable(form);
        Chrome(form);
        form.Font = Body;
        form.BackColor = Canvas;
        form.ForeColor = Ink;
    }

    public static void Button(
        Button button,
        bool primary = false,
        bool navigation = false,
        bool danger = false,
        bool compact = false
    )
    {
        button.Font = Strong;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = navigation || primary ? 0 : 1;
        button.FlatAppearance.BorderColor = danger ? DangerBorder : Border;
        var (hover, background) = (navigation, primary, danger) switch
        {
            (true, _, _) => (RailHover, Rail),
            (_, true, _) => (Color.FromArgb(43, 116, 194), Accent),
            (_, _, true) => (DangerHover, DangerSurface),
            _ => (Selection, Surface),
        };
        button.FlatAppearance.MouseOverBackColor = hover;
        button.FlatAppearance.MouseDownBackColor = danger ? Color.FromArgb(92, 42, 52) : Selection;
        button.BackColor = background;
        button.ForeColor =
            navigation || primary ? Color.White
            : danger ? DangerInk
            : Ink;
        button.UseVisualStyleBackColor = false;
        button.Padding = compact ? new Padding(8, 3, 8, 3) : new Padding(10, 3, 10, 3);
        button.MinimumSize = new Size(button.MinimumSize.Width, Math.Max(button.MinimumSize.Height, 34));
        button.Cursor = Cursors.Hand;
        if (!styledButtons.TryGetValue(button, out _))
        {
            styledButtons.Add(button, new());
            button.Paint += (_, e) =>
            {
                if (button.Enabled || button is WardButton)
                    return;
                using var background = new SolidBrush(Inset);
                using var border = new Pen(DisabledBorder);
                e.Graphics.FillRectangle(background, button.ClientRectangle);
                e.Graphics.DrawRectangle(border, 0, 0, button.Width - 1, button.Height - 1);
                TextRenderer.DrawText(
                    e.Graphics,
                    button.Text,
                    button.Font,
                    button.ClientRectangle,
                    DisabledInk,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                );
            };
        }
    }

    public static Panel Divider(Padding? margin = null) =>
        new()
        {
            Height = 1,
            Dock = DockStyle.Fill,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = margin ?? Padding.Empty,
            BackColor = SystemInformation.HighContrast ? SystemColors.WindowText : Border,
        };

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern nint SendMessage(nint hWnd, int msg, nint wParam, string lParam);

    public static void SetCueBanner(ComboBox combo, string placeholder)
    {
        const int CB_SETCUEBANNER = 0x1703;
        void Apply()
        {
            if (combo.IsHandleCreated)
                SendMessage(combo.Handle, CB_SETCUEBANNER, 0, placeholder);
        }
        combo.HandleCreated += (_, _) => Apply();
        Apply();
    }

    public static void Grid(DataGridView grid)
    {
        if (styledGrids.TryGetValue(grid, out _))
            return;
        styledGrids.Add(grid, new());
        grid.ShowCellToolTips = false;
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.None;
        grid.GridColor = Border;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface,
            ForeColor = Muted,
            Font = Strong,
            SelectionBackColor = Surface,
            SelectionForeColor = Ink,
            Padding = new Padding(8, 4, 8, 4),
        };
        grid.ColumnHeadersHeight = 40;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface,
            ForeColor = Ink,
            Font = Body,
            SelectionBackColor = Selection,
            SelectionForeColor = Ink,
            Padding = new Padding(8, 4, 8, 4),
        };
        grid.RowTemplate.Height = 46;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Surface;
        grid.AllowUserToResizeRows = false;
    }

    public static void Apply(Control root)
    {
        foreach (Control control in root.Controls)
        {
            switch (control)
            {
                case DataGridView grid:
                    Grid(grid);
                    break;
                case Button button when !styledButtons.TryGetValue(button, out _):
                    Button(button);
                    break;
                case TextBoxBase box:
                    box.BackColor =
                        box.Parent is WardTextFrame ? WardTextFrame.FieldColor
                        : SystemInformation.HighContrast ? SystemColors.Window
                        : Surface;
                    box.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Ink;
                    break;
                case ComboBox combo:
                    combo.BackColor = Surface;
                    combo.ForeColor = Ink;
                    combo.FlatStyle = FlatStyle.Flat;
                    if (combo.DrawMode != DrawMode.OwnerDrawFixed)
                    {
                        combo.DrawMode = DrawMode.OwnerDrawFixed;
                        combo.DrawItem += (_, e) =>
                        {
                            using var background = new SolidBrush(
                                (e.State & DrawItemState.Selected) != 0 ? Selection : Surface
                            );
                            e.Graphics.FillRectangle(background, e.Bounds);
                            string text = e.Index >= 0 ? combo.GetItemText(combo.Items[e.Index]) ?? "" : combo.Text;
                            TextRenderer.DrawText(
                                e.Graphics,
                                text,
                                combo.Font,
                                e.Bounds,
                                Ink,
                                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                            );
                            if ((e.State & DrawItemState.Focus) != 0)
                                e.DrawFocusRectangle();
                        };
                    }
                    break;
                case NumericUpDown number:
                    number.BackColor = Surface;
                    number.ForeColor = Ink;
                    break;
                case TabControl tabs when tabs.DrawMode != TabDrawMode.OwnerDrawFixed:
                    tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                    tabs.DrawItem += (_, e) =>
                    {
                        if (e.Index < 0)
                            return;
                        using var brush = new SolidBrush(e.Index == tabs.SelectedIndex ? Selection : Canvas);
                        e.Graphics.FillRectangle(brush, e.Bounds);
                        TextRenderer.DrawText(
                            e.Graphics,
                            tabs.TabPages[e.Index].Text,
                            tabs.Font,
                            e.Bounds,
                            Ink,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                        );
                        if ((e.State & DrawItemState.Focus) != 0)
                            e.DrawFocusRectangle();
                    };
                    break;
                case TabPage page:
                    page.BackColor = Surface;
                    page.ForeColor = Ink;
                    break;
                case CheckBox check:
                    check.ForeColor = Ink;
                    break;
                case Label label when label.ForeColor == SystemColors.ControlText:
                    label.ForeColor = Ink;
                    break;
            }
            if (
                control is not TextBoxBase
                && (control.BackColor == Color.White || control.BackColor == SystemColors.Control)
            )
                control.BackColor = Surface;
            Apply(control);
        }
    }

    public static Label Label(string text, Font? font = null, Color? color = null) =>
        new()
        {
            Text = text,
            Font = font ?? Body,
            ForeColor = color ?? Ink,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false,
            Margin = Padding.Empty,
        };

    public static Control ClearableSearchField(TextBox box, string clearName, WardIcon icon = WardIcon.Search)
    {
        var field = SearchField(box, icon);
        // Reserve space even while Clear is hidden so the text and caret never move.
        field.Padding = new(36, 9, 36, 7);
        var clear = new WardButton
        {
            Name = clearName,
            AccessibleName = "Clear search",
            Symbol = WardIcon.Cross,
            Visible = false,
            Enabled = false,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        Button(clear);
        clear.MinimumSize = Size.Empty;
        clear.FlatAppearance.BorderSize = 0;
        clear.Padding = Padding.Empty;
        clear.SetBounds(field.Width - 31, (field.Height - 26) / 2, 26, 26);
        field.Controls.Add(clear);
        clear.Click += (_, _) =>
        {
            box.Clear();
            box.Focus();
        };
        box.TextChanged += (_, _) => clear.Visible = clear.Enabled = box.TextLength > 0;
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                box.Clear();
                e.SuppressKeyPress = true;
            }
        };
        return field;
    }

    public static Control SearchField(TextBox box, WardIcon icon = WardIcon.Search)
    {
        var frame = new WardSearchFrame
        {
            Dock = DockStyle.Fill,
            Padding = new(36, 9, 12, 7),
            Margin = new(0, 3, 6, 3),
            BackColor = Surface,
        };
        box.BorderStyle = BorderStyle.None;
        box.Margin = Padding.Empty;
        box.Dock = DockStyle.Fill;
        frame.Paint += (_, e) => WardPaint.Icon(e.Graphics, icon, new(10, (frame.Height - 17) / 2, 17, 17), Muted);
        frame.Controls.Add(box);
        return frame;
    }
}
