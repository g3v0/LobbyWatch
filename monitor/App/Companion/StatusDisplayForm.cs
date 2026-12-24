using System.Diagnostics;
using System.Media;
using System.Runtime.InteropServices;
using LobbyWatch;

// Presentation only. The caller supplies an aggregate, evidence-scoped message
// and decides visibility (including Warcraft foreground and preview policy).
internal sealed partial class StatusDisplayForm : Form
{
    const int ExTopMost = 0x8,
        ExTransparent = 0x20,
        ExToolWindow = 0x80,
        ExLayered = 0x80000,
        ExNoActivate = 0x08000000;
    const uint PositionNoSize = 0x1,
        PositionNoMove = 0x2,
        PositionNoActivate = 0x10,
        PositionNoOwnerZOrder = 0x200;
    readonly Label headline = new()
    {
        Dock = DockStyle.Top,
        Height = 36,
        AccessibleName = "Lobby or map",
        UseMnemonic = false,
    };
    readonly WardPill body = new() { AccessibleName = "Map verdict", Symbol = WardIcon.Guard };
    readonly WardPill cue = new() { AccessibleName = "Activity", Symbol = WardIcon.Clock };
    readonly WardText mapLine = new() { AccessibleName = "Map" };
    readonly WardText hostLine = new() { AccessibleName = "Host" };
    readonly WardPill[] warnings = MapFlagText
        .Each(
            MapFlags.NotTheAdvertisedFile
                | MapFlags.UnpublishedVersion
                | MapFlags.OfficialNameDifferentHash
                | MapFlags.SameNameDifferentFile
                | MapFlagText.VersionInfo
        )
        .Select(flag => new WardPill
        {
            Name = "Warning" + flag,
            Symbol = WardFlagIcons.For(flag),
            Flag = flag,
            ForeColor = WardFlagIcons.HeadlineColor(flag),
            Visible = false,
        })
        .ToArray();

    bool sizingBadge;
    readonly WardSymbol resultIcon = new() { Name = "DisplayResultIcon", Symbol = WardIcon.Guard };
    readonly Panel accent = new() { Dock = DockStyle.Left, Width = 4 };
    int monitorIndex = -1;
    DisplayCorner corner;
    Rectangle configuredWorkArea;
    bool placed,
        resourcesDisposed;
    double configuredOpacity = 1;
    readonly System.Windows.Forms.Timer badgeFade = new() { Interval = 16 };
    long fadeStarted;
    double fadeFrom;
    BadgeTarget? badgeTarget;
    SelectedLobbyDisplay? rendered;
    bool reserveActivity;
    long renderCount,
        textChanges;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", ExactSpelling = true, SetLastError = true)]
    static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetLayeredWindowAttributes(nint window, uint color, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    static extern bool ReadSystemParameter(uint action, uint parameter, out int value, uint flags);

    internal static bool ClientAreaAnimationsEnabled =>
        ReadSystemParameter(0x1042, 0, out int enabled, 0) ? enabled != 0 : SystemInformation.UIEffectsEnabled;

    public StatusDisplayForm()
    {
        badgeFade.Tick += (_, _) => AdvanceBadgeFade();
        Text = "LobbyWatch status badge";
        body.Name = "BadgeVerdict";
        cue.Name = "BadgeActivity";
        Font = AppTheme.Body;
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        // Keep managed TopMost false: Form.SetVisibleCore explicitly calls
        // SetFocus for a managed topmost form despite ShowWithoutActivation.
        // Native z-order is maintained separately with SWP_NOACTIVATE below.
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = AppTheme.Canvas;
        ForeColor = AppTheme.Ink;
        Size = new(360, 116);
        cue.ForeColor = AppTheme.Muted;
        var content = new Panel { Dock = DockStyle.Fill };
        cue.BackColor = AppTheme.Canvas;
        foreach (var label in new[] { mapLine, hostLine })
        {
            label.Dock = DockStyle.None;
            label.AutoSize = false;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.UseMnemonic = false;
            content.Controls.Add(label);
        }
        mapLine.Name = "DisplayMapName";
        hostLine.Name = "DisplayHost";
        content.Controls.AddRange(warnings);
        content.Controls.Add(accent);
        content.Padding = Padding.Empty;
        content.BackColor = AppTheme.Canvas;
        headline.Font = AppTheme.Brand;
        headline.ForeColor = AppTheme.Ink;
        headline.Name = "BadgeMap";
        headline.Dock = body.Dock = cue.Dock = DockStyle.None;
        cue.Padding = Padding.Empty;
        headline.TextAlign = body.TextAlign = cue.TextAlign = ContentAlignment.MiddleLeft;
        content.Controls.AddRange([resultIcon, headline, body, cue]);
        Controls.Add(content);
        content.Paint += (_, e) =>
        {
            using var pen = new Pen(AppTheme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, content.Width - 1, content.Height - 1);
        };
        content.SizeChanged += (_, _) =>
        {
            LayoutBadge();
            content.Invalidate(); // Clear the old border when a status line appears or disappears.
        };
        LayoutBadge();
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        WardText.ClearCache();
        base.OnDpiChanged(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        EnsureBadgeLayering();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= ExTopMost | ExTransparent | ExToolWindow | ExLayered | ExNoActivate;
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0084)
        {
            message.Result = (nint)(-1);
            return;
        } // HTTRANSPARENT
        if (message.Msg == 0x0021)
        {
            message.Result = (nint)3;
            return;
        } // MA_NOACTIVATE
        base.WndProc(ref message);
    }

    public void Configure(PresentationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var screens = Screen.AllScreens;
        int selected = Math.Clamp(settings.MonitorIndex, 0, screens.Length - 1);
        Rectangle work = screens[selected].WorkingArea;
        bool reposition =
            !placed || selected != monitorIndex || settings.Corner != corner || work != configuredWorkArea;
        monitorIndex = selected;
        corner = settings.Corner;
        configuredWorkArea = work;
        double requestedOpacity = double.IsFinite(settings.Opacity) ? Math.Clamp(settings.Opacity, 0.35, 1) : 0.9;
        configuredOpacity = requestedOpacity;
        if (!badgeFade.Enabled)
            SetBadgeOpacity(requestedOpacity);
        if (reposition)
            Place(work);
    }

    public void Render(SelectedLobbyDisplay display)
    {
        if (rendered == display)
            return;
        // Keep the context on the same baselines when an activity finishes in this lobby.
        reserveActivity =
            display.Activity.Length > 0
            || reserveActivity && rendered != null && display with { Activity = rendered.Activity } == rendered;
        rendered = display;
        renderCount++;
        var color = display.Suspicious ? AppTheme.FakeMap : ParseColor(display.Color);
        var symbol = MainForm.VerdictIcon(display);
        body.Symbol = symbol;
        var indicator = WardFlagIcons.Indicator(display.Flags, symbol, color);
        accent.BackColor = indicator.Ink;
        body.ForeColor = WardChip.VerdictColor(
            display.Category,
            color,
            display.Strong,
            display.Suspicious,
            display.ReputationKind,
            display.Flags
        );
        headline.ForeColor = AppTheme.Ink;
        SetLine(headline, display.Title.Length > 0 ? display.Title : display.MapName, 100);
        SetLine(body, display.VisibleVerdict, 640);
        SetLine(cue, display.Activity, 220);
        Fact(mapLine, "Map", display.MapName, TextRole.Value);
        Fact(hostLine, "Host", display.HostName, TextRole.Name);
        hostLine.SetHostMark(display.Hosting.Warning);
        void Fact(WardText line, string label, string raw, TextRole role)
        {
            line.SetRuns(WardText.Fact(label, CompactMapStatus.SafeText(raw, int.MaxValue), role));
            line.SetVisible(line.Runs.Length > 0);
        }
        foreach (var pill in warnings)
        {
            bool show = MapFlagText.Primary(display.SeparateFlags) == pill.Flag;
            SetText(pill, show ? MapFlagText.Headline(pill.Flag) : "");
            pill.SetVisible(show);
        }
        if (resultIcon.Symbol != indicator.Symbol)
        {
            resultIcon.Symbol = indicator.Symbol;
            resultIcon.Invalidate();
        }
        resultIcon.ForeColor = indicator.Ink;
        LayoutBadge();
        AccessibleDescription = string.Join(
            "\n",
            new[] { headline.Text, body.Text, display.WarningText }
                .Concat([cue.Text, mapLine.Text, hostLine.Text, display.Hosting.Detail])
                .Where(s => s.Length > 0)
        );
    }

    void SetLine(Label line, string value, int limit)
    {
        SetText(line, Bounded(value, limit));
        line.SetVisible(value.Length > 0);
    }

    void SetBadgeOpacity(double value)
    {
        if (Opacity == value)
            return;
        Opacity = value;
        EnsureBadgeLayering();
    }

    public void SetBadgeTarget(BadgeTarget target)
    {
        if (badgeTarget == target || IsDisposed)
            return;
        badgeTarget = target;
        badgeFade.Stop();
        if (target == BadgeTarget.FadeOut && Visible && ClientAreaAnimationsEnabled)
        {
            fadeFrom = Opacity;
            fadeStarted = Stopwatch.GetTimestamp();
            badgeFade.Start();
            return;
        }
        SetDisplayVisible(target == BadgeTarget.Shown);
    }

    void AdvanceBadgeFade()
    {
        double remaining = Math.Max(0, 1 - Stopwatch.GetElapsedTime(fadeStarted).TotalMilliseconds / 400);
        SetBadgeOpacity(fadeFrom * remaining);
        if (remaining == 0)
        {
            badgeFade.Stop();
            SetDisplayVisible(false);
        }
    }

    public void SetDisplayVisible(bool visible)
    {
        if (IsDisposed)
            return;
        if (!visible)
        {
            this.SetVisible(false);
            return;
        }
        if (!placed)
            Place((Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea);
        SetBadgeOpacity(configuredOpacity); // A new answer can interrupt a fade while still visible.
        if (!Visible)
        {
            this.SetVisible(true);
            // Native handle creation can apply a final scale/size adjustment.
            Place(Screen.AllScreens[Math.Clamp(monitorIndex, 0, Screen.AllScreens.Length - 1)].WorkingArea);
            EnsureBadgeTopMost();
        }
    }

    void Place(Rectangle work)
    {
        int margin = Math.Min(16, Math.Min(work.Width, work.Height) / 8);
        Width = Math.Min((int)Math.Round(360 * DeviceDpi / 96f), Math.Max(1, work.Width - margin * 2));
        LayoutBadge();
        Height = Math.Min(Height, Math.Max(1, work.Height - margin * 2));
        bool right = corner is DisplayCorner.TopRight or DisplayCorner.BottomRight;
        bool bottom = corner is DisplayCorner.BottomLeft or DisplayCorner.BottomRight;
        int x = right ? work.Right - Width - margin : work.Left + margin;
        int y = bottom ? work.Bottom - Height - margin : work.Top + margin;
        Location = new(
            Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - Width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - Height))
        );
        placed = true;
    }

    void LayoutBadge()
    {
        if (sizingBadge)
            return;
        sizingBadge = true;
        try
        {
            float scale = DeviceDpi / 96f;
            int Px(int value) => (int)Math.Round(value * scale);
            int x = Px(58),
                width = Math.Max(1, ClientSize.Width - x - Px(14));
            int top = Px(10);
            void Line(Label line, bool reserve = false)
            {
                if (line.Text.Length == 0 && !reserve)
                    return;
                int lineHeight = line is WardPill ? WardChip.Height(DeviceDpi) : line.Font.Height + Px(4);
                int lineWidth = line is WardPill pill ? Math.Min(width, pill.NeededWidth) : width;
                line.SetBounds(x, top, Math.Max(1, lineWidth), lineHeight);
                top += lineHeight + Px(WardChip.Gap);
            }
            resultIcon.SetBounds(Px(12), top, Px(34), Px(34));
            Line(headline);
            Line(body);
            foreach (var warning in warnings)
                Line(warning);
            Line(cue, reserveActivity);
            Line(mapLine);
            Line(hostLine);
            int height = Math.Max(resultIcon.Bottom, top) + Px(9);
            if (ClientSize.Height != height)
            {
                ClientSize = new(ClientSize.Width, height);
            }
            if (placed)
            {
                var work = configuredWorkArea;
                if (work.IsEmpty)
                    work = Screen.FromControl(this).WorkingArea;
                int margin = Math.Min(16, Math.Min(work.Width, work.Height) / 8);
                int badgeX = corner is DisplayCorner.TopRight or DisplayCorner.BottomRight
                    ? work.Right - Width - margin
                    : work.Left + margin;
                int y = corner is DisplayCorner.BottomLeft or DisplayCorner.BottomRight
                    ? work.Bottom - Height - margin
                    : work.Top + margin;
                Location = new(
                    Math.Clamp(badgeX, work.Left, Math.Max(work.Left, work.Right - Width)),
                    Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - Height))
                );
            }
        }
        finally
        {
            sizingBadge = false;
        }
    }

    void EnsureBadgeLayering()
    {
        if (!IsHandleCreated)
            return;
        // Form.Opacity may remove layering when changed to 100%. Keep the
        // owned badge layered/transparent even at alpha 255 for click-through.
        nint style = GetWindowLongPtr(Handle, -20);
        long required = style.ToInt64() | ExLayered | ExTransparent | ExNoActivate | ExToolWindow;
        if (style.ToInt64() != required)
            SetWindowLongPtr(Handle, -20, (nint)required);
        SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(Opacity * 255), 2);
        EnsureBadgeTopMost();
    }

    void EnsureBadgeTopMost()
    {
        if (!IsHandleCreated)
            return;
        // Form.TopMost's setter omits SWP_NOACTIVATE, so never use it here.
        SetWindowPos(
            Handle,
            (nint)(-1),
            0,
            0,
            0,
            0,
            PositionNoMove | PositionNoSize | PositionNoActivate | PositionNoOwnerZOrder
        );
    }

    void SetText(Label label, string text)
    {
        if (label.Text != text)
        {
            label.Text = text;
            textChanges++;
        }
    }

    static string Bounded(string? text, int maximum)
    {
        // Strip Warcraft colour codes even when a caller passes the original title.
        string safe = LobbyWatch.CompactMapStatus.SafeText(text ?? "", maximum + 1);
        return safe.Length > maximum ? safe[..maximum] + "…" : safe;
    }

    internal static Color ParseColor(string? colorRgb) =>
        colorRgb is { Length: 7 } && colorRgb[0] == '#' && LobbyWatch.Digests.IsHex(colorRgb[1..], 6)
            ? ColorTranslator.FromHtml(colorRgb)
            : Color.FromArgb(105, 124, 149);

    public (
        bool NonActivatingShow,
        int ExtendedStyle,
        bool TopMost,
        bool Visible,
        Rectangle Bounds,
        string Title,
        string Body,
        string Cue
    ) DiagnosticSnapshot
    {
        get
        {
            int style = IsHandleCreated ? (int)GetWindowLongPtr(Handle, -20).ToInt64() : CreateParams.ExStyle;
            return (
                ShowWithoutActivation,
                style,
                IsHandleCreated && (style & ExTopMost) != 0,
                Visible,
                Bounds,
                headline.Text,
                body.Text,
                cue.Text
            );
        }
    }
    public long DiagnosticRenderCount => renderCount;
    public long DiagnosticTextChanges => textChanges;
    public bool DiagnosticBoundsWithinScreen => Screen.AllScreens.Any(screen => screen.WorkingArea.Contains(Bounds));

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            badgeFade.Dispose();
        }
        base.Dispose(disposing);
    }
}

// Local system sounds only. The parent selects the category and enables the
// alert; this global bound also applies to explicitly requested sound previews.
internal static class StatusAlertSound
{
    static readonly object gate = new();
    static long lastPlayed;
    static bool played;

    public static bool TryPlay(MapDisplayCategory category, bool enabled)
    {
        if (!enabled)
            return false;
        lock (gate)
        {
            if (played && Stopwatch.GetElapsedTime(lastPlayed) < TimeSpan.FromSeconds(5))
                return false;
            lastPlayed = Stopwatch.GetTimestamp();
            played = true;
        }
        SystemSound sound = category switch
        {
            MapDisplayCategory.KnownCheat => SystemSounds.Hand,
            MapDisplayCategory.ReviewRequired => SystemSounds.Exclamation,
            MapDisplayCategory.Trusted => SystemSounds.Asterisk,
            _ => SystemSounds.Beep,
        };
        try
        {
            sound.Play();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
