internal sealed partial class HiveMapBrowser
{
    readonly WardButton back = Button("Back");
    readonly WardButton reload = Button("Reload");
    readonly WardButton external = Button("Open in browser", WardIcon.PopOut);
    readonly WardButton save = Button("Save and check", WardIcon.Guard, true);
    readonly WardButton cancel = Button("Cancel");
    readonly WardButton add = Button("Add to maps…", WardIcon.Add, true);
    readonly WardButton choose = Button("Choose version…", WardIcon.Map, true);
    readonly WardButton show = Button("Show download", WardIcon.Folder);
    readonly WardButton hash = Button("Copy SHA-256", WardIcon.Copy);
    readonly WardButton close = Button("Close");
    readonly Label address = Line(AppTheme.Small, AppTheme.Ink);
    readonly Label title = Line(AppTheme.Strong, AppTheme.Info);
    readonly Label detail = Line(AppTheme.Small, AppTheme.Muted);
    readonly WardSymbol icon = new();
    readonly Panel toolbar = new();
    readonly Panel footer = new();
    readonly Label placeholder = Line(AppTheme.Body, AppTheme.Muted);
    readonly WardProgressBar progress = new()
    {
        Style = ProgressBarStyle.Continuous,
        Maximum = 1000,
        Visible = false,
    };
    WardButton[] actions = [];
    string pagePath = "";
    string? destinationText;
    bool arranged;

    static Label Line(Font font, Color ink) =>
        new()
        {
            Font = font,
            ForeColor = ink,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            UseMnemonic = false,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
        };

    static WardButton Button(string text, WardIcon? symbol = null, bool primary = false)
    {
        var button = new WardButton { Text = text, Symbol = symbol };
        AppTheme.Button(button, primary);
        return button;
    }

    void CreateLayout()
    {
        Text = "Hive Workshop · LobbyWatch";
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AppTheme.Window(this);
        StartPosition = FormStartPosition.CenterParent;
        address.AccessibleName = "Hive page";
        address.BackColor = AppTheme.Inset;
        placeholder.TextAlign = ContentAlignment.MiddleCenter;
        placeholder.Text = "Opening Hive Workshop…";
        title.AccessibleRole = AccessibleRole.StatusBar;
        title.LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Polite;
        back.Enabled = reload.Enabled = false;
        toolbar.Controls.AddRange([back, reload, address, external]);
        footer.Controls.AddRange([icon, title, detail, cancel, show, hash, save, choose, add, close, progress]);
        progress.BringToFront();
        toolbar.Paint += (_, e) =>
        {
            using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : AppTheme.Border);
            e.Graphics.DrawLine(pen, 0, toolbar.Height - 1, toolbar.Width - 1, toolbar.Height - 1);
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : AppTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width - 1, 0);
        };
        Controls.AddRange([toolbar, web, placeholder, footer]);
        placeholder.BringToFront();
        back.Click += (_, _) => GoBack();
        reload.Click += async (_, _) => await ReloadPage();
        external.Click += (_, _) => OpenOutside(currentPage.AbsoluteUri);
        close.Click += (_, _) => Close();
        show.Click += (_, _) =>
        {
            if (saved != null)
                OpenOutside(Path.GetDirectoryName(saved)!);
        };
        add.Click += async (_, _) => await Install();
        choose.Click += (_, _) => ChooseVersion();
        save.Click += (_, _) => decision?.Invoke(true);
        cancel.Click += (_, _) => CancelDownload();
        hash.Click += (_, _) =>
        {
            if (sha256 == null)
                return;
            try
            {
                Clipboard.SetText(sha256);
                detail.Text = "SHA-256 copied   ·   " + sha256;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                detail.Text = "Clipboard busy. Try again.";
            }
        };
        SetAddress();
        Idle();
        arranged = true;
    }

    int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    void SetAddress()
    {
        pagePath = currentPage.GetLeftPart(UriPartial.Path);
        ControlHelp.SetDetail(address, pagePath);
        address.AccessibleDescription = pagePath;
        FitAddress();
    }

    static bool Fits(Label label, string value) =>
        TextRenderer
            .MeasureText(value, label.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine)
            .Width
        <= label.ClientSize.Width - label.Padding.Horizontal;

    void FitAddress() =>
        address.Text = Fits(address, pagePath) ? pagePath : currentPage.GetLeftPart(UriPartial.Authority);

    protected override void OnLoad(EventArgs e)
    {
        var area = Screen.FromControl(Owner ?? this).WorkingArea;
        MinimumSize = new(Math.Min(area.Width, Dip(740)), Math.Min(area.Height, Dip(480)));
        Size = new(Math.Min(Dip(1480), area.Width * 95 / 100), Math.Min(Dip(980), area.Height * 95 / 100));
        var center = Owner?.Bounds ?? area;
        Location = new(
            Math.Clamp(center.Left + (center.Width - Width) / 2, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(center.Top + (center.Height - Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - Height))
        );
        base.OnLoad(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        WardText.ClearCache();
        base.OnDpiChanged(e);
    }

    int Measure(WardButton button) => button.GetPreferredSize(Size.Empty).Width;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (!arranged || WindowState == FormWindowState.Minimized)
            return;
        int w = ClientSize.Width,
            h = ClientSize.Height;
        int pad = Dip(14),
            gap = Dip(8),
            y = Dip(10),
            bh = Math.Max(Dip(36), back.Font.Height + Dip(12));
        toolbar.SetBounds(0, 0, w, bh + 2 * y);
        back.SetBounds(pad, y, Measure(back), bh);
        reload.SetBounds(back.Right + gap, y, Measure(reload), bh);
        external.SetBounds(w - pad - Measure(external), y, Measure(external), bh);
        address.Padding = new(Dip(12), 0, gap, 0);
        address.SetBounds(reload.Right + pad, y, Math.Max(1, external.Left - reload.Right - pad * 2), bh);
        FitAddress();

        int line = Math.Max(title.Font.Height, detail.Font.Height) + Dip(3);
        int row = Math.Max(line * 2, bh),
            symbol = Dip(38);
        int x = pad + symbol + Dip(12);
        int group = actions.Sum(button => Measure(button) + gap) - gap;
        bool stack = w - pad - group - x < Dip(425);
        int bottom = 2 * y + row + (stack ? gap + bh : 0);
        footer.SetBounds(0, h - bottom, w, bottom);
        progress.SetBounds(0, 0, w, Dip(4));
        icon.SetBounds(pad, y + (row - symbol) / 2, symbol, symbol);
        int available = w - x - pad - (stack ? 0 : group + pad);
        title.SetBounds(x, y, available, line);
        detail.SetBounds(x, y + line, available, line);
        if (destinationText != null)
            detail.Text = WardText.ShortenMiddle(destinationText, value => Fits(detail, value));
        int left = w - pad - group;
        foreach (var button in actions)
        {
            button.SetBounds(left, stack ? y + row + gap : y + (row - bh) / 2, Measure(button), bh);
            left = button.Right + gap;
        }
        web.SetBounds(0, toolbar.Bottom, w, Math.Max(1, footer.Top - toolbar.Bottom));
        placeholder.Bounds = web.Bounds;
    }

    void Status(string heading, string message, WardIcon symbol, Color ink, params WardButton[] buttons)
    {
        title.Text = heading;
        destinationText =
            folder.Root.Length > 0 && message.EndsWith(folder.Root, StringComparison.Ordinal) ? message : null;
        detail.Text = message;
        ControlHelp.SetDetail(title, heading);
        ControlHelp.SetDetail(detail, message);
        icon.Symbol = symbol;
        icon.ForeColor = title.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : ink;
        icon.Invalidate();
        progress.Visible = false;
        progress.Style = ProgressBarStyle.Continuous;
        actions = [.. buttons, close];
        foreach (var button in footer.Controls.OfType<WardButton>())
            button.Visible = actions.Contains(button);
        PerformLayout();
    }

    void Idle() =>
        Status(
            "Choose a map download on Hive",
            "After verification, you can add it to " + folder.Root,
            WardIcon.Map,
            AppTheme.Info
        );

    void Warning(string heading, string message, params WardButton[] buttons) =>
        Status(heading, message, WardIcon.Warning, AppTheme.Warning, buttons);

    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch (key)
        {
            case Keys.Alt | Keys.Left:
                GoBack();
                return true;
            case Keys.F5:
                reload.PerformClick();
                return true;
            case Keys.Escape when decision != null:
                CancelDownload();
                return true;
            case Keys.Escape when transfer == null && !copying:
                Close();
                return true;
            default:
                return base.ProcessCmdKey(ref msg, key);
        }
    }
}
