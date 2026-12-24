using LobbyWatch;

// Text remains the complete accessible description. The painted view gives each
// existing metric its own place; it never computes ratings or result decisions.
internal sealed class MatchOverview : Label
{
    readonly MatchReviewHeader header = new() { Dock = DockStyle.Top };
    string personal = "",
        skill = "",
        elo = "",
        personalLabel = "";
    (string, string, string, string)? shown;
    string exclusion = "";
    bool showSkill;

    /// <summary>Local skill is an experimental setting; without it Game ELO takes the first place.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public bool ShowSkill
    {
        get => showSkill;
        set
        {
            if (showSkill == value)
                return;
            showSkill = value;
            FitHeight();
            Invalidate();
        }
    }

    public MatchOverview()
    {
        DoubleBuffered = true;
        header.Height = header.GetPreferredSize(Size.Empty).Height;
        Controls.Add(header);
        header.SizeChanged += (_, _) =>
        {
            FitHeight();
            Invalidate();
        };
    }

    bool PairMetrics =>
        !showSkill
        && personalLabel.Length > 0
        && (Width - 44) / 2 >= WardChip.Width(personal, WardIcon.Matches, DeviceDpi)
        && (Width - 44) / 2
            >= Math.Max(
                TextRenderer.MeasureText(personalLabel, AppTheme.Strong).Width,
                TextRenderer.MeasureText(elo, AppTheme.Strong).Width
            );

    // The header takes as many lines as its facts need, so the height follows it.
    void FitHeight()
    {
        int body =
            exclusion.Length > 0
                ? TextRenderer
                    .MeasureText(
                        exclusion,
                        AppTheme.Body,
                        new Size(Math.Max(1, Width - 32), int.MaxValue),
                        TextFormatFlags.WordBreak
                    )
                    .Height
            : PairMetrics ? 60
            : (personalLabel.Length > 0 ? 64 : 0) + 48;
        int need = header.Bottom + 4 + body + 12;
        if (Dock == DockStyle.Top && Height != need)
            Height = need;
    }

    public void Show(
        MatchReviewView? view,
        string duration = "",
        string personal = "",
        string skill = "—",
        string elo = "—"
    )
    {
        header.Render(view, duration);
        string reason = view switch
        {
            { DiscardedMap: true } => "This map was flagged as a cheat. The game is excluded from player records.",
            { MapMismatch: not null, ShortRecording: true } =>
                "The file differs from the named release. The replay also ended before two minutes.",
            { ShortRecording: true } => "This recording ended before two minutes and counts as an incomplete start.",
            { MapMismatch: not null, Result: "Ignored" } =>
                "The file differs from the named release. See Result evidence for the exclusion reason.",
            _ => "",
        };
        string label = personal.Length > 0 ? "PLAYER RESULT" : "";
        var next = (personal, skill, elo, label);
        if (shown == next && reason == exclusion)
            return;
        exclusion = reason;
        shown = next;
        (this.personal, this.skill, this.elo, personalLabel) = next;
        FitHeight();
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleDescription = Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(AppTheme.Surface);
        int w = Width - 32;
        int half = (w - 12) / 2;
        int y = header.Bottom + 4;
        if (exclusion.Length > 0)
        {
            TextRenderer.DrawText(
                g,
                exclusion,
                AppTheme.Body,
                new Rectangle(16, y, w, Math.Max(1, Height - y)),
                AppTheme.Muted,
                TextFormatFlags.WordBreak
            );
            return;
        }
        if (personalLabel.Length > 0)
        {
            bool paired = PairMetrics;
            Result(g, new(16, y, paired ? half : w, 60), personalLabel, personal, OutcomeColor(personal));
            if (paired)
            {
                Metric(g, new(28 + half, y, half, 48), "GAME ELO", elo);
                return;
            }
            y += 64;
        }
        if (showSkill)
            Metric(g, new(16, y, half, 48), "LOCAL SKILL", skill);
        Metric(g, new(showSkill ? 28 + half : 16, y, showSkill ? half : w, 48), "GAME ELO", elo);
    }

    static void Result(Graphics g, Rectangle r, string label, string value, Color color)
    {
        var caption = new[] { new TextRun(label + ":", TextRole.Label) };
        WardText.Draw(g, new(r.X, r.Y, r.Width, AppTheme.Strong.Height), caption);
        int dpi = (int)Math.Round(g.DpiX);
        WardChip.Draw(
            g,
            new(r.X, r.Y + AppTheme.Strong.Height + WardChip.Px(4, dpi), r.Width, WardChip.Height(dpi)),
            value,
            WardIcon.Matches,
            color,
            dpi
        );
    }

    internal static Color OutcomeColor(string value)
    {
        if (value.StartsWith("Win", StringComparison.OrdinalIgnoreCase))
            return Color.FromArgb(125, 214, 170);
        if (value.StartsWith("Loss", StringComparison.OrdinalIgnoreCase))
            return Color.FromArgb(242, 147, 147);
        return AppTheme.Muted;
    }

    static void Metric(Graphics g, Rectangle r, string label, string value)
    {
        TextRenderer.DrawText(
            g,
            label,
            AppTheme.Small,
            new Rectangle(r.X, r.Y, r.Width, 20),
            AppTheme.Muted,
            TextFormatFlags.EndEllipsis
        );
        TextRenderer.DrawText(
            g,
            value,
            AppTheme.Strong,
            new Rectangle(r.X, r.Y + 22, r.Width, 24),
            AppTheme.Ink,
            TextFormatFlags.EndEllipsis
        );
    }
}

internal sealed class PlayerRecordStrip : Label
{
    PlayerMatchSummary? record;
    string name = "";
    bool comparison;
    readonly StatusFacts context = new(
        ("Appearances or together", WardIcon.Players),
        ("Unresolved or opposed", WardIcon.Matches),
        ("Games left", WardIcon.Clock),
        ("Disconnects", WardIcon.Source),
        ("Last seen", WardIcon.Clock)
    );
    bool showSkill;

    /// <summary>Local skill is an experimental setting; without it the record and win rate share the row.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden
    )]
    public bool ShowSkill
    {
        get => showSkill;
        set
        {
            if (showSkill == value)
                return;
            showSkill = value;
            Invalidate();
        }
    }

    public PlayerRecordStrip()
    {
        DoubleBuffered = true;
        context.Dock = DockStyle.Bottom;
        context.Height = context.GetPreferredSize(Size.Empty).Height;
        Controls.Add(context);
    }

    public void Show(PlayerMatchSummary? record, string name, bool comparison)
    {
        // Repaint only for new content; this is called on every refresh.
        if (record == this.record && name == this.name && comparison == this.comparison)
            return;
        this.record = record;
        this.name = name;
        this.comparison = comparison;
        context.SetLabel(0, comparison ? "Together" : "Appearances");
        context.SetLabel(1, comparison ? "Opposed" : "Unresolved");
        if (record == null)
            context.ShowFacts("Choose a full BattleTag", "", "", "", "");
        else
            context.ShowFacts(
                comparison
                    ? $"{record.TogetherWins}W / {record.TogetherLosses}L / {record.TogetherDraws}D"
                    : record.Seen.ToString(),
                comparison
                    ? $"{record.AgainstWins}W / {record.AgainstLosses}L / {record.AgainstDraws}D"
                    : record.Unresolved.ToString(),
                record.EarlyExits.ToString(),
                record.DisconnectRecords.ToString(),
                !comparison && record.LastSeenUtc is { } last ? last.ToLocalTime().ToString("g") : ""
            );
        // A localized date and time needs more room than a single count.
        // Give the other facts equal shares of the remaining space.
        if (!comparison && record?.LastSeenUtc != null)
        {
            var date = (StatusFact)context.Controls["Last seen"]!;
            var column = context.ColumnStyles[context.GetColumn(date)];
            column.SizeType = SizeType.Absolute;
            column.Width = date.NaturalWidth + LogicalToDeviceUnits(8);
        }
        AccessibleDescription = Text;
        Invalidate();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        AccessibleDescription = Text;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(AppTheme.Canvas);
        int identityWidth = Math.Min(240, Width / 4);
        int boxes = showSkill ? 3 : 2,
            first = showSkill ? 1 : 0;
        int boxWidth = (Width - identityWidth - 24) / boxes;
        WardPaint.Icon(g, WardIcon.Players, new(10, 18, 24, 24), Color.FromArgb(140, 198, 231));
        WardText.Draw(g, new Rectangle(46, 12, identityWidth - 48, 26), WardText.Player(name));
        string caption = record switch
        {
            null => "Select a player",
            { RatedGames: < 20 } when showSkill => "Provisional (under 20 games)",
            _ => "Recorded match history",
        };
        TextRenderer.DrawText(
            g,
            caption,
            AppTheme.Small,
            new Rectangle(10, 48, identityWidth - 12, 24),
            AppTheme.Muted,
            TextFormatFlags.EndEllipsis
        );
        if (showSkill)
            DrawMetric(
                g,
                new(identityWidth, 5, boxWidth - 12, 72),
                "LOCAL SKILL",
                record?.Rating?.ToString("0") ?? (record?.RatedGames > 0 ? "Per map" : "—")
            );
        DrawMetric(
            g,
            new(identityWidth + boxWidth * first, 5, boxWidth - 12, 72),
            "WINS / LOSSES / DRAWS",
            record == null ? "—" : $"{record.Wins}  /  {record.Losses}  /  {record.Draws}"
        );
        DrawMetric(
            g,
            new(identityWidth + boxWidth * (first + 1), 5, boxWidth - 12, 72),
            "WIN RATE",
            record?.WinRate is { } rate ? rate.ToString("0.#") + "%" : "—"
        );
    }

    static void DrawMetric(Graphics g, Rectangle r, string label, string value)
    {
        using var path = WardPaint.Round(r, 8);
        using var fill = new SolidBrush(AppTheme.Surface);
        g.FillPath(fill, path);
        TextRenderer.DrawText(
            g,
            label,
            AppTheme.Small,
            new Rectangle(r.X + 14, r.Y + 8, r.Width - 28, 22),
            AppTheme.Muted,
            TextFormatFlags.EndEllipsis
        );
        TextRenderer.DrawText(
            g,
            value,
            AppTheme.Brand,
            new Rectangle(r.X + 14, r.Y + 32, r.Width - 28, 34),
            AppTheme.Ink,
            TextFormatFlags.EndEllipsis
        );
    }
}
