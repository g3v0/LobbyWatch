using LobbyWatch;

internal sealed class CurrentMapCard : WardCard
{
    internal string Summary { get; private set; } = "";
    internal string EvidenceText { get; private set; } = "No current lobby evidence.";
    protected override Color CardBorder => renderedHighlight?.Suspicious == true ? AppTheme.FakeMap : base.CardBorder;
    internal Color AccentColor { get; private set; } = AppTheme.Accent;
    internal SelectedLobbyDisplay? Display => renderedHighlight;
    SelectedLobbyDisplay? renderedHighlight;
    readonly Label highlightTitle = AppTheme.Label("CURRENT MAP", AppTheme.Strong, AppTheme.Muted);
    readonly WardPill highlightCue = new()
    {
        Symbol = WardIcon.Clock,
        AccessibleName = "Activity",
        Dock = DockStyle.Fill,
        ForeColor = Color.FromArgb(155, 196, 232),
    };
    readonly WardPill highlightedStatus = new()
    {
        Symbol = WardIcon.Shield,
        Name = "HighlightedLobby",
        AccessibleName = "Map verdict",
        Dock = DockStyle.Fill,
        UseMnemonic = false,
        Padding = new Padding(6),
    };
    readonly FlowLayoutPanel mapBadges;
    readonly WardFlags highlightFlags = new() { Name = "CurrentMapFlags", Visible = false };
    readonly TableLayoutPanel mapCardLayout;
    readonly Control? actions;
    readonly WardSymbol mapEmblem = new()
    {
        Symbol = WardIcon.Shield,
        Dock = DockStyle.Fill,
        Margin = new(0, 8, 18, 8),
    };
    readonly Label mapEyebrow = AppTheme.Label("CURRENT LOBBY", AppTheme.Small, AppTheme.Muted);
    readonly Panel context = new() { Dock = DockStyle.Fill };
    readonly StatusFact map = new("Map", WardIcon.Map);
    readonly StatusFact host = new("Host", WardIcon.Players);
    readonly StatusFact savedAs = new("Saved as", WardIcon.File) { MiddleEllipsis = true };

    internal void ArrangeContext()
    {
        int width = context.ClientSize.Width,
            height = ContextLineHeight;
        bool hasMap = map.Runs.Length > 0,
            hasHost = host.Runs.Length > 0;
        if (highlightFlags.Parent == context)
        {
            int badgeWidth = highlightFlags.NeededWidth;
            int mapGap = hasMap ? LogicalToDeviceUnits(8) : 0;
            int hostGap = hasHost ? Math.Min(LogicalToDeviceUnits(18), Math.Max(0, width - badgeWidth - mapGap)) : 0;
            int available = Math.Max(0, width - badgeWidth - mapGap - hostGap);
            int mapMinimum = hasMap ? map.TextInset + WardText.Measure([map.Runs[0]]) + LogicalToDeviceUnits(16) : 0;
            int hostWidth = hasHost ? Math.Min(host.NaturalWidth, Math.Max(0, available - mapMinimum)) : 0;
            int mapWidth = hasMap ? Math.Min(map.NaturalWidth, available - hostWidth) : 0;
            int badgeHeight = WardChip.Height(DeviceDpi);
            map.SetBounds(0, 0, mapWidth, height);
            highlightFlags.SetBounds(mapWidth + mapGap, (height - badgeHeight) / 2, badgeWidth, badgeHeight);
            int hostLeft = Math.Max(highlightFlags.Right + hostGap, Math.Min(width * 55 / 100, width - hostWidth));
            host.SetBounds(hostLeft, 0, width - hostLeft, height);
        }
        else
        {
            int gap = LogicalToDeviceUnits(18);
            int split = hasMap ? Math.Max(width * 55 / 100, map.NaturalWidth + gap) : 0;
            split = Math.Min(split, Math.Max(0, width - host.NaturalWidth));
            map.SetBounds(0, 0, hasHost ? Math.Max(0, split - gap) : width, height);
            host.SetBounds(split, 0, width - split, height);
        }
        map.SetVisible(hasMap);
        host.SetVisible(hasHost);
    }

    int ContextLineHeight => Math.Max(AppTheme.Body.Height + LogicalToDeviceUnits(6), WardChip.Height(DeviceDpi));

    internal CurrentMapCard(Control? actions = null)
    {
        Name = "CurrentMapCard";
        Dock = DockStyle.Fill;
        this.actions = actions;
        Margin = new(0, 0, 0, actions == null ? 12 : 4);
        Padding = actions == null ? new(22, 16, 22, 16) : new(14, 8, 14, 8);
        // Only the dashboard has actions. They share the heading so the verdict,
        // warnings and map facts below can use the full width.
        var content = mapCardLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 5,
            Margin = Padding.Empty,
            BackColor = AppTheme.Surface,
        };
        content.ColumnStyles.Add(new(SizeType.Absolute, actions == null ? 86 : 54));
        content.ColumnStyles.Add(new(SizeType.Percent, 100));
        content.ColumnStyles.Add(new(SizeType.AutoSize));
        foreach (int height in MapCardRows(false))
            content.RowStyles.Add(new(SizeType.Absolute, height));
        content.Controls.Add(mapEmblem, 0, 0);
        if (actions != null)
            mapEmblem.Margin = new(0, 2, 10, 2);
        content.SetRowSpan(mapEmblem, 2);
        // Text of different sizes starts at slightly different insets; these
        // margins bring the eyebrow, title, badges and reason onto one edge.
        mapEyebrow.Margin = new(3, 0, 0, 0);
        context.Margin = new(3, 0, 0, 0);
        content.Controls.Add(mapEyebrow, 1, 0);
        highlightTitle.AccessibleName = "Lobby or map";
        highlightTitle.Font = actions == null ? AppTheme.Heading : AppTheme.Brand;
        highlightTitle.ForeColor = AppTheme.Ink;
        highlightTitle.Margin = new(actions == null ? -5 : -2, 0, 0, 0);
        content.Controls.Add(highlightTitle, 1, 1);
        var chips = mapBadges = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = true,
            Margin = new(5, 0, 0, 0),
        };
        highlightedStatus.Dock = highlightCue.Dock = DockStyle.None;
        highlightedStatus.Height = highlightCue.Height = WardChip.Height(DeviceDpi);
        highlightedStatus.Width = 280;
        highlightCue.Width = 300;
        highlightedStatus.Padding = Padding.Empty;
        highlightedStatus.Margin = Padding.Empty;
        highlightCue.ForeColor = AppTheme.Muted;
        highlightCue.Margin = new(WardChip.Gap, 0, 0, 0);
        highlightFlags.Height = WardChip.Height(DeviceDpi);
        highlightFlags.Margin = new(WardChip.Gap, 0, 0, 0);
        chips.Controls.AddRange([highlightedStatus, highlightFlags, highlightCue]);
        chips.SizeChanged += (_, _) => SizeMapBadges();
        content.Controls.Add(chips, 0, 2);
        content.SetColumnSpan(chips, 3);
        content.Controls.Add(context, 1, 3);
        content.SetColumnSpan(context, 2);
        context.Controls.AddRange([map, host]);
        savedAs.Margin = context.Margin;
        content.Controls.Add(savedAs, 1, 4);
        content.SetColumnSpan(savedAs, 2);
        foreach (Control fact in context.Controls)
            fact.Dock = DockStyle.None;
        context.SizeChanged += (_, _) => SizeMapBadges();
        if (actions != null)
        {
            content.Controls.Add(actions, 2, 0);
            content.SetRowSpan(actions, 2);
        }
        Controls.Add(content);
    }

    static int[] MapCardRows(bool compact, bool hasContext = true, bool hasSavedAs = false)
    {
        int line = compact ? 24 : 26;
        return [compact ? 0 : 22, 44, compact ? 34 : 36, hasContext ? line : 0, hasSavedAs ? line : 0];
    }

    bool compactMode,
        simpleMode,
        sizing;
    internal int ContentHeight => (int)mapCardLayout.RowStyles.Cast<RowStyle>().Sum(r => r.Height);
    internal event Action? ContentHeightChanged;

    internal void SetCompact(bool compact, bool simple = false)
    {
        if (compactMode == compact && simpleMode == simple)
            return;
        // Changing the title can resize the badge strip. Apply the new row heights
        // together so a nested layout cannot restore the previous host position.
        mapCardLayout.SuspendLayout();
        try
        {
            SetCardMode(compact, simple);
        }
        finally
        {
            mapCardLayout.ResumeLayout(true);
        }
    }

    void SetCardMode(bool compact, bool simple)
    {
        compactMode = compact;
        simpleMode = simple;
        if (actions == null)
        {
            // The compact HUD puts the lobby name beside its close button.
            highlightTitle.SetVisible(!compact);
            mapEmblem.SetVisible(!compact);
            mapCardLayout.ColumnStyles[0].Width = LogicalToDeviceUnits(compact ? 0 : 86);
        }
        if (actions != null)
            Padding = new Padding(
                LogicalToDeviceUnits(14),
                LogicalToDeviceUnits(simple ? 4 : 8),
                LogicalToDeviceUnits(14),
                LogicalToDeviceUnits(simple ? 4 : 8)
            );
        if (renderedHighlight != null)
            ShowHeader(renderedHighlight);
        SizeMapBadges();
    }

    void ShowHeader(SelectedLobbyDisplay highlight)
    {
        // Simple leads with the map. The lobby, host and saved name remain in Details.
        highlightTitle.Text =
            simpleMode && highlight.MapName.Length > 0 && !highlight.MatchFinished
                ? highlight.MapName
                : highlight.Title;
        ControlHelp.SetDetail(highlightTitle, highlightTitle.Text);
        // Only the routine file-check pause belongs in Details in Simple mode.
        // Real work (hashing, analysis) and all verdicts and warnings stay visible.
        string cue = simpleMode && highlight.FileChecksPaused ? "" : highlight.Activity;
        highlightCue.Text = cue;
        highlightCue.SetVisible(cue.Length > 0);
        ControlHelp.SetDetail(highlightCue, cue);
        Summary = string.Join(
            "\n",
            new[] { highlight.Title, highlight.VisibleVerdict, highlight.WarningText }
                .Concat([cue, map.Text, host.Text, highlight.Hosting.Detail, savedAs.Text])
                .Where(s => s.Length > 0)
        );
        EvidenceText = Summary + (highlight.Details.Length > 0 ? "\r\n\r\n" + highlight.Details : "");
        ControlHelp.SetDetail(highlightedStatus, EvidenceText);
    }

    void SizeMapBadges()
    {
        if (sizing || mapBadges == null || mapBadges.Width < 100)
            return;
        int before = ContentHeight;
        sizing = true;
        try
        {
            bool hasMap = map.Runs.Length > 0,
                hasContext = hasMap || host.Runs.Length > 0;
            bool besideMap =
                !simpleMode
                && MapFlagText.Primary(highlightFlags.Flags) == MapFlags.OfficialNameDifferentHash
                && hasContext
                && !(compactMode && renderedHighlight?.CreateGameFile == true)
                && context.ClientSize.Width >= highlightFlags.NeededWidth + (hasMap ? LogicalToDeviceUnits(8) : 0);
            Control badgeRow = besideMap ? context : mapBadges;
            if (highlightFlags.Parent != badgeRow)
            {
                badgeRow.Controls.Add(highlightFlags);
                if (!besideMap)
                    mapBadges.Controls.SetChildIndex(highlightFlags, 1);
            }
            int flagWidth = besideMap ? 0 : highlightFlags.NeededWidth;
            int width = mapBadges.ClientSize.Width,
                gap = LogicalToDeviceUnits(WardChip.Gap);
            int emblem = (int)mapCardLayout.ColumnStyles[0].Width;
            int verdictWidth = highlightedStatus.Text.Length > 0 ? highlightedStatus.NeededWidth : 0;
            int needed =
                verdictWidth
                + (flagWidth > 0 ? flagWidth + gap : 0)
                + (highlightCue.Text.Length > 0 ? highlightCue.NeededWidth + gap : 0);
            int inset = needed + emblem <= width ? emblem : 0;
            mapBadges.Padding = new(inset, 0, 0, 0);
            int room = width - inset;
            // Reserve enough rows before the lobby data arrives. Only resizing the window can move the filter below.
            int warningWidth = WardChip.Width(MapFlagText.SameName, WardIcon.File, DeviceDpi);
            int columns = Math.Clamp(width / (warningWidth + gap), 1, 3);
            int reservedLines = (3 + columns - 1) / columns;
            bool fitsTogether = needed <= room;
            int slot = fitsTogether ? room : (room - (columns - 1) * gap) / columns;
            var chips = new (Control Control, int Width)[]
            {
                (highlightedStatus, verdictWidth),
                (highlightFlags, flagWidth),
                (highlightCue, highlightCue.Text.Length > 0 ? highlightCue.NeededWidth : 0),
            };
            int used = 0,
                h = WardChip.Height(DeviceDpi);
            Control? previous = null;
            foreach (var chip in chips.Where(c => c.Width > 0))
            {
                int w = Math.Min(slot, chip.Width);
                bool wrap = used > 0 && used + gap + w > room;
                if (previous != null && mapBadges.GetFlowBreak(previous) != wrap)
                    mapBadges.SetFlowBreak(previous, wrap);
                if (wrap)
                    used = 0;
                previous = chip.Control;
                chip.Control.Margin = new(used == 0 ? 0 : gap, 0, 0, gap);
                chip.Control.Size = new(w, h);
                used += w + (used == 0 ? 0 : gap);
            }
            var rows = MapCardRows(compactMode, hasContext, savedAs.Runs.Length > 0)
                .Select(LogicalToDeviceUnits)
                .ToArray();
            if (compactMode && actions == null)
            {
                rows[1] = 0;
                rows[2] = h + gap;
            }
            rows[2] = Math.Max(rows[2], reservedLines * (h + gap));
            for (int i = 3; i <= 4; i++)
                if (rows[i] > 0)
                    rows[i] = Math.Max(rows[i], ContextLineHeight);
            if (compactMode && renderedHighlight?.CreateGameFile == true)
            {
                rows[0] = Math.Max(rows[3], ContextLineHeight);
                rows[3] = 0;
            }
            bool showLabel = !compactMode || renderedHighlight?.CreateGameFile == true;
            if (actions != null)
            {
                bool headingOnly =
                    renderedHighlight is { Body.Length: 0, Flags: MapFlags.None } && highlightCue.Text.Length == 0;
                showLabel &= !headingOnly;
                rows[0] = showLabel ? mapEyebrow.Font.Height + LogicalToDeviceUnits(2) : 0;
                rows[1] = Math.Max(
                    highlightTitle.Font.Height + LogicalToDeviceUnits(4),
                    actions.PreferredSize.Height - rows[0]
                );
                rows[2] = headingOnly ? 0 : reservedLines * (h + gap);
                if (simpleMode)
                {
                    showLabel = false;
                    rows[0] = rows[3] = rows[4] = 0;
                    rows[1] = Math.Max(
                        highlightTitle.Font.Height + LogicalToDeviceUnits(2),
                        actions.PreferredSize.Height
                    );
                    if (headingOnly)
                        rows[1] += LogicalToDeviceUnits(8);
                    rows[2] =
                        headingOnly ? 0
                        : fitsTogether ? h
                        : reservedLines * (h + gap);
                }
                context.SetVisible(!simpleMode);
                savedAs.SetVisible(!simpleMode && rows[4] > 0);
                mapBadges.SetVisible(!headingOnly);
            }
            mapEyebrow.SetVisible(showLabel);
            for (int i = 0; i < rows.Length; i++)
                if (mapCardLayout.RowStyles[i].Height != rows[i])
                    mapCardLayout.RowStyles[i].Height = rows[i];
            ArrangeContext();
        }
        finally
        {
            sizing = false;
        }
        // Resizing the HUD for a new card height can change its width too.
        // Allow that layout pass to reposition the host and map immediately.
        if (before != ContentHeight)
            ContentHeightChanged?.Invoke();
    }

    internal void Render(SelectedLobbyDisplay highlight)
    {
        // The card is the last stop for these names, whoever built the display.
        if (highlight == renderedHighlight)
            return;
        highlight = highlight.WithPlainText();
        // Skip the repaint when only Warcraft formatting changed.
        if (highlight == renderedHighlight)
            return;
        bool borderChanged = (renderedHighlight?.Suspicious == true) != highlight.Suspicious;
        renderedHighlight = highlight;
        if (borderChanged)
            Invalidate();
        mapEyebrow.Text = highlight switch
        {
            { MatchFinished: true } => "MATCH RESULT",
            { CreateGameFile: true } => MapActivityTracker.CreateCaption,
            { Browsing: true } => "SELECTED LOBBY",
            { Current: true } => "CURRENT MAP",
            _ => "MAP MONITOR",
        };
        highlightedStatus.Text = highlight.VisibleVerdict;
        highlightedStatus.SetVisible(highlight.VisibleVerdict.Length > 0);
        highlightFlags.Flags = highlight.SeparateFlags;
        highlightFlags.SetVisible(highlight.SeparateFlags != MapFlags.None);
        AccentColor = highlight.WrongFile ? AppTheme.Danger : ColorTranslator.FromHtml(highlight.Color);
        highlightedStatus.ForeColor = WardChip.VerdictColor(
            highlight.Category,
            AccentColor,
            highlight.Strong,
            highlight.Suspicious,
            highlight.ReputationKind,
            highlight.Flags
        );
        var verdictIcon = MainForm.VerdictIcon(highlight);
        (mapEmblem.Symbol, mapEmblem.ForeColor) = WardFlagIcons.Indicator(
            highlight.Flags,
            highlight.Body.Length == 0 ? WardIcon.Guard : verdictIcon,
            WardChip.Ink(highlightedStatus.ForeColor)
        );
        mapEmblem.Invalidate();
        highlightedStatus.Symbol = verdictIcon;
        map.ShowValue(highlight.MapName);
        host.ShowValue(highlight.HostName, TextRole.Name, highlight.Hosting);
        savedAs.ShowValue(highlight.SavedAs);
        ShowHeader(highlight);
        SizeMapBadges();
    }
}
