using System.Drawing.Drawing2D;
using LobbyWatch;

internal sealed record LobbyCard(
    string Title,
    string Map,
    LobbyCard.PlayerLine Host,
    string When,
    bool SelectedOnly,
    bool Joined,
    MainForm.VisitState State,
    MapFlags Warning,
    string HelpText
)
{
    const TextFormatFlags TextFormat =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

    static int WidthOf(string text, Font font) => WardText.LineWidth(text, font);

    internal string? Result { get; init; }

    internal static string? PersonalResult(
        LobbyVisit visit,
        IReadOnlyDictionary<string, ResolvedMatch> games,
        IReadOnlyDictionary<string, PostGameSession> sessions,
        string? configuredOwner
    )
    {
        if (visit.Stage != LobbyVisitStage.Played)
            return null;
        var game = games.GetValueOrDefault(visit.ReplayId.Length > 0 ? visit.ReplayId : visit.SessionId);
        if (game == null)
            return null;
        var session = sessions.GetValueOrDefault(visit.SessionId);
        var owner = PlayerOwner.Resolve(session?.Players, configuredOwner);
        if (
            owner.Identity == null
            || session?.Players.Any(p => p.IsObserver && owner.IsOwner(p.Identity, p.IsSelf)) == true
        )
            return null;
        var matches = game
            .Match.Players.Where(p => MatchLedger.Key(p.BattleTag) == owner.Identity.Key)
            .Take(2)
            .ToArray();
        return matches is [var player] && game.CountsPersonal(player) ? game.ResultFor(player) : null;
    }

    internal static LobbyCard From(
        LobbyVisit visit,
        MainForm.VisitState state,
        PlayerNote? note,
        bool owner,
        DateTime today,
        PlayedTimeDisplay playedTime = PlayedTimeDisplay.StartAndEnd,
        string? result = null,
        HostRecord record = default
    )
    {
        if (owner)
            note = null;
        var hosting = new HostSummary(owner ? default : record, note?.Avoid == true);
        string title = GameText.Plain(visit.Name),
            map = GameText.Plain(visit.MapName);
        string file = GameText.Plain(MapFileNames.Leaf(visit.MapFile)),
            host = GameText.Plain(visit.Host);
        var (when, timeHelp) = CardTime(visit, today, playedTime);
        // A namesake describes another file in today's inventory, not this visit.
        var visitFlags = state.Flags & ~MapFlags.SameNameDifferentFile;
        string help = string.Join(
            "\r\n",
            new[]
            {
                title,
                visitFlags.HasFlag(MapFlags.NotTheAdvertisedFile)
                    ? MapFlagText.Headline(MapFlags.NotTheAdvertisedFile) + "\r\nLobby hash: " + state.Verdict
                    : state.Verdict,
                map.Length > 0 ? "Map: " + map : "",
                file.Length > 0 ? "File: " + file : "",
                host.Length > 0 ? "Host: " + host : "",
                hosting.Record.Total > 0 ? "Hosted maps: " + hosting.Counts : "",
                hosting.Reason,
            }
                .Concat(
                    MapFlagText
                        .Each(visitFlags & ~MapFlagText.VersionInfo)
                        .Select(flag => "Warning: " + MapFlagText.Label(flag))
                )
                .Concat([
                    note == null ? "" : MainForm.NoteSummary(note, "\r\n"),
                    result == null ? "" : "Your result: " + result,
                    timeHelp,
                ])
                .Where(line => line.Length > 0)
        );
        return new(
            title,
            map.Length > 0 ? map : GameText.Plain(file),
            Player(host, note, true, owner, owner) with
            {
                HostMark = hosting.Warning,
            },
            when,
            visit.Stage == LobbyVisitStage.Selected,
            visit.Stage == LobbyVisitStage.Joined,
            state,
            MapFlagText.Primary(visitFlags),
            help
        )
        {
            Result = result,
        };
    }

    static (string When, string Help) CardTime(LobbyVisit visit, DateTime today, PlayedTimeDisplay display)
    {
        string Stamp(DateTimeOffset local, bool date) => local.ToString(date ? "MMM d · HH:mm" : "HH:mm");
        var seen = visit.SeenUtc.ToLocalTime();
        if (visit.Stage != LobbyVisitStage.Played)
            return (
                (visit.Stage == LobbyVisitStage.Selected ? "Highlighted" : visit.Stage.ToString())
                    + " @ "
                    + Stamp(seen, seen.Date != today),
                seen.ToString("f")
            );

        // Older visits used SeenUtc for three different events. A synthesized session
        // row was stamped at its end; a replay row was stamped when its file was saved.
        // Older matched rows could also be overwritten by either of those imports.
        bool separateLiveStart =
            visit.Recovery?.MissedStart != true
            && visit.SessionId.Length == 0
            && (
                visit.ReplayId.Length == 0
                || visit.BeforeReplay != null && visit.ReplaySavedUtc != null && visit.SeenUtc != visit.ReplaySavedUtc
            );
        var start = visit.ObservedStartUtc ?? (separateLiveStart ? visit.SeenUtc : (DateTimeOffset?)null);
        var end = visit.ObservedEndUtc ?? (visit.Id == visit.SessionId ? visit.SeenUtc : (DateTimeOffset?)null);
        var saved = visit.ReplaySavedUtc ?? (visit.Id == visit.ReplayId ? visit.SeenUtc : (DateTimeOffset?)null);
        bool estimateStart = false,
            estimateEnd = false;
        if (end == null && saved is { } last && (start == null || last >= start))
        {
            end = last;
            estimateEnd = true;
        }
        if (
            start == null
            && saved is { } stamp
            && visit.ReplayDurationMilliseconds > 0
            && visit.ReplayDurationMilliseconds < stamp.UtcTicks / TimeSpan.TicksPerMillisecond
        )
        {
            var fromReplay = stamp.ToUniversalTime() - TimeSpan.FromMilliseconds(visit.ReplayDurationMilliseconds);
            if (fromReplay <= end)
            {
                start = fromReplay;
                estimateStart = true;
            }
        }
        start = start?.ToLocalTime();
        end = end?.ToLocalTime();
        string startHelp = "Start time unavailable";
        if (start is { } s)
            startHelp =
                (estimateStart ? "Estimated start (replay save time minus recorded duration): " : "Observed start: ")
                + s.ToString("f");
        string endHelp = "End time unavailable";
        if (end is { } e)
            endHelp = (estimateEnd ? "Estimated end (replay save time): " : "Observed end: ") + e.ToString("f");
        string help = startHelp + "\r\n" + endHelp;
        string From(DateTimeOffset value, bool date) => (estimateStart ? "~" : "") + Stamp(value, date);
        string To(DateTimeOffset value, bool date) => (estimateEnd ? "~" : "") + Stamp(value, date);
        if (display == PlayedTimeDisplay.StartAndEnd && start is { } first && end is { } lastTime)
        {
            bool overnight = first.Date != lastTime.Date;
            string a = From(first, overnight || first.Date != today),
                b = To(lastTime, overnight);
            if (first.Offset != lastTime.Offset)
            {
                a += first.ToString(" zzz");
                b += lastTime.ToString(" zzz");
            }
            return ($"Played @ {a} – {b}", help);
        }
        if (display != PlayedTimeDisplay.EndOnly && start is { } started)
            return ("Played · start @ " + From(started, started.Date != today), help);
        if (display != PlayedTimeDisplay.StartOnly && end is { } ended)
            return ("Played · end @ " + To(ended, ended.Date != today), help);
        return (
            display switch
            {
                PlayedTimeDisplay.StartOnly => "Played · start unknown",
                PlayedTimeDisplay.EndOnly => "Played · end unknown",
                _ => "Played · seen @ " + Stamp(seen, seen.Date != today),
            },
            help
        );
    }

    internal static PlayerLine Player(string raw, PlayerNote? note, bool rating, bool owner, bool showOwnerLabel)
    {
        int? personalRating = rating && !owner ? note?.PersonalRating : null;
        string ratingText = "";
        if (owner && showOwnerLabel)
            ratingText = "(You)";
        else if (personalRating is int n)
            ratingText = $"{n}/5";
        return new(
            GameText.Plain(raw),
            !owner && note?.Avoid == true,
            !owner && note != null && (rating || note.Note.Length > 0),
            ratingText,
            owner
        )
        {
            PersonalRating = personalRating,
        };
    }

    internal sealed record PlayerLine(string Name, bool Avoid, bool Note, string Rating, bool Owner)
    {
        internal HostWarning HostMark { get; init; }
        internal int? PersonalRating { get; init; }

        int MarksWidth(int dpi)
        {
            int gap = WardChip.Px(5, dpi),
                icon = WardChip.Px(16, dpi);
            return ((Avoid || HostMark != HostWarning.None ? 1 : 0) + (Note ? 1 : 0)) * (icon + gap)
                + (Rating.Length == 0 ? 0 : gap + WidthOf(Rating, AppTheme.Small));
        }

        internal int Width(int dpi) => WardText.Measure(WardText.Player(Name, Owner)) + MarksWidth(dpi);

        internal void Draw(Graphics g, Rectangle box, int dpi)
        {
            var runs = WardText.Player(Name, Owner);
            int width = Math.Clamp(box.Width - MarksWidth(dpi), 0, WardText.Measure(runs));
            WardText.Draw(g, new(box.Left, box.Top, width, box.Height), runs);
            int x = box.Left + width,
                gap = WardChip.Px(5, dpi),
                size = WardChip.Px(16, dpi);
            void Icon(WardIcon icon, Color color)
            {
                x += gap;
                if (x + size <= box.Right)
                    WardPaint.Icon(g, icon, new(x, box.Top + (box.Height - size) / 2, size, size), color);
                x += size;
            }
            if (HostMark != HostWarning.None)
            {
                x += gap;
                if (x + size <= box.Right)
                    HostIcon.Paint(g, new(x, box.Top + (box.Height - size) / 2, size, size), HostMark);
                x += size;
            }
            else if (Avoid)
                Icon(WardIcon.Warning, AppTheme.Danger);
            if (Note)
                Icon(WardIcon.Note, Avoid ? AppTheme.Danger : AppTheme.Muted);
            if (Rating.Length > 0 && box.Right > x + gap)
                TextRenderer.DrawText(
                    g,
                    Rating,
                    AppTheme.Small,
                    Rectangle.FromLTRB(x + gap, box.Top, box.Right, box.Bottom),
                    AppTheme.PersonalRatingInk(PersonalRating),
                    TextFormat | TextFormatFlags.VerticalCenter
                );
        }
    }

    internal DashStyle OutlineStyle => SelectedOnly ? DashStyle.Dash : DashStyle.Solid;
    internal Color Background => SelectedOnly ? AppTheme.Canvas : AppTheme.Inset;
    internal Color? VerdictBar =>
        Warning == MapFlags.NotTheAdvertisedFile ? AppTheme.Danger
        : State.AccentBar ? State.Ink
        : null;

    readonly record struct Badge(string Text, WardIcon Icon, Color Ink, MapFlags PaintFlag);

    static Badge IdentityBadge(MapFlags flag) =>
        new(MapFlagText.Headline(flag), WardFlagIcons.For(flag), WardFlagIcons.Color(flag), flag);

    Badge? HistoryBadge =>
        Warning switch
        {
            MapFlags.NotTheAdvertisedFile => IdentityBadge(Warning),
            _ when State.Category == MapDisplayCategory.KnownCheat => new Badge(
                "Known cheat",
                WardIcon.Warning,
                State.BadgeColor,
                MapFlags.None
            ),
            _ when State.Suspicious => new Badge(
                MapFlagText.Fraudulent,
                WardIcon.Warning,
                AppTheme.FakeMap,
                MapFlags.None
            ),
            MapFlags.OfficialNameDifferentHash or MapFlags.UnpublishedVersion => new Badge(
                MapFlagText.Fraudulent,
                WardFlagIcons.For(Warning),
                AppTheme.FakeMap,
                MapFlags.None
            ),
            MapFlags.OlderRelease when State.Category == MapDisplayCategory.Trusted => new Badge(
                State.Verdict,
                State.Icon,
                State.BadgeColor,
                MapFlags.None
            ),
            MapFlags.OlderUnsupported
            or MapFlags.NewerUnconfirmed
            or MapFlags.AnnouncedVersion when State.Category == MapDisplayCategory.Unknown => IdentityBadge(Warning),
            MapFlags.None when State.Kind == MapReputationKind.UnofficialVariant => new Badge(
                "Unofficial variant",
                WardIcon.Source,
                State.BadgeColor,
                MapFlags.None
            ),
            MapFlags.None when State.Category == MapDisplayCategory.ReviewRequired => new Badge(
                "Review required",
                WardIcon.Review,
                State.BadgeColor,
                MapFlags.None
            ),
            MapFlags.None when State.Kind == MapReputationKind.OfficialRelease || State.PublisherFamily.Length > 0 =>
                new Badge(State.Verdict, State.Icon, State.BadgeColor, MapFlags.None),
            _ => null,
        };

    internal readonly record struct Layout(
        Rectangle Card,
        Rectangle Title,
        Rectangle Host,
        Rectangle Icon,
        Rectangle Map,
        Rectangle Warning,
        Rectangle Stage,
        Rectangle Result
    );

    const int MapMinimum = 135;

    internal static int MinimumPaneWidth(int dpi)
    {
        // Include the list frame and scrollbar, the card margins, the map icon and the gap.
        int stamp = WidthOf("Highlighted @ 00:00", AppTheme.Small);
        return WardChip.Px(52 + 55 + MapMinimum, dpi) + stamp;
    }

    internal static int RowHeight(int width, int dpi)
    {
        // Use a uniform height for a given pane, independent of the visits being refreshed.
        int badge = WardChip.Width("Official release (Advertised)", WardIcon.Shield, dpi, compact: true);
        int needed = WardChip.Px(MapMinimum + 160 + 64, dpi) + badge;
        return WardChip.Px(width < needed ? 82 : 62, dpi);
    }

    internal Layout Measure(Rectangle cell, int dpi)
    {
        int Px(int n) => WardChip.Px(n, dpi);
        var card = Rectangle.Inflate(cell, -Px(2), -Px(3));
        int left = card.Left + Px(12),
            right = Math.Max(left, card.Right - Px(10)),
            gap = Px(8);
        bool stack = cell.Height >= Px(82);
        int mid = card.Top + card.Height / (stack ? 3 : 2);
        int lineEnd = stack ? mid + (card.Bottom - mid) / 2 : card.Bottom;
        int resultWidth = Result == null ? 0 : WidthOf(Result, AppTheme.ChipFont) + Px(15);
        int titleReserve = Math.Min(WidthOf(Title, AppTheme.Strong), Px(112));
        int hostRoom = Math.Max(0, right - left - titleReserve - gap - (resultWidth > 0 ? resultWidth + gap : 0));
        int hostLeft = right - Math.Min(hostRoom, Host.Width(dpi));
        var host = Rectangle.FromLTRB(hostLeft, card.Top, right, mid);
        var result = new Rectangle(host.Left - gap - resultWidth, card.Top, resultWidth, mid - card.Top);
        var title = Rectangle.FromLTRB(left, card.Top, Math.Max(left, result.Left - (resultWidth > 0 ? gap : 0)), mid);
        int iconSize = Px(16);
        int chip = HistoryBadge is { } badge
            ? WardChip.Width(badge.Text, badge.Icon, dpi, badge.PaintFlag, compact: true)
            : 0;
        int mapText = WidthOf(Map, AppTheme.Small);
        // Keep ordinary activity stamps intact. Reserve a short map name for long date ranges.
        int stamp = WidthOf(When, AppTheme.Small);
        int mapReserve = iconSize + Px(5) + (chip > 0 ? gap + chip : 0);
        if (stack)
            mapReserve = iconSize + Px(5) + Math.Min(mapText, Px(MapMinimum));
        else if (stamp > Px(160))
            mapReserve += Math.Min(mapText, Px(88));
        int stageLeft = Math.Clamp(right - stamp, Math.Min(right, left + mapReserve + gap), right);
        var stage = Rectangle.FromLTRB(stageLeft, mid, right, lineEnd);
        var icon = new Rectangle(left, mid + (stage.Height - iconSize) / 2, iconSize, iconSize);
        int mapLeft = icon.Right + Px(5),
            end = Math.Max(mapLeft, stageLeft - gap);
        int mapWidth = Math.Min(mapText, Math.Max(0, end - mapLeft - (!stack && chip > 0 ? chip + gap : 0)));
        var map = new Rectangle(mapLeft, mid, mapWidth, stage.Height);
        int start = Math.Min(end, map.Right + (mapWidth > 0 ? gap : 0));
        var warning = stack
            ? new Rectangle(mapLeft, lineEnd, Math.Min(chip, Math.Max(0, right - mapLeft)), card.Bottom - lineEnd)
            : new Rectangle(start, mid, Math.Min(chip, end - start), stage.Height);
        return new(card, title, host, icon, map, warning, stage, result);
    }

    internal void Draw(Graphics g, Rectangle cell, int dpi, bool selected)
    {
        var box = Measure(cell, dpi);
        if (box.Card.Width <= 0 || box.Card.Height <= 0)
            return;
        using var path = WardPaint.Round(box.Card, WardChip.Px(7, dpi));
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(Background);
        g.FillPath(fill, path);
        var withinCard = g.Save();
        g.SetClip(path, CombineMode.Intersect);
        int titleEnd = box.Title.Left + Math.Min(box.Title.Width, WidthOf(Title, AppTheme.Strong));
        int mapEnd = Math.Max(box.Map.Right, box.Warning.Right);
        LobbyCardArt
            .For(State)
            .Draw(
                g,
                box.Card,
                Math.Max(titleEnd, mapEnd),
                Math.Min(box.Result.Left, box.Stage.Left),
                dpi,
                Result,
                Background,
                selected
            );
        int x = box.Card.Left;
        void Stripe(Color ink, int width)
        {
            using var brush = new SolidBrush(ink);
            g.FillRectangle(brush, x, box.Card.Top, width, box.Card.Height);
            x += width;
        }
        if (VerdictBar is { } bar)
            Stripe(bar, WardChip.Px(3, dpi));
        if (Joined)
            Stripe(AppTheme.Accent, WardChip.Px(2, dpi));
        g.Restore(withinCard);
        Color outline;
        if (selected)
            outline = AppTheme.ReadableAccent(AppTheme.Selection);
        else
            outline = SelectedOnly ? Color.FromArgb(150, AppTheme.Muted) : AppTheme.Border;
        float thickness = (selected ? 2 : 1) + (SelectedOnly ? 0.5f : 0);
        using var border = new Pen(outline, thickness) { DashStyle = OutlineStyle };
        g.DrawPath(border, path);
        var flags = TextFormat | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(g, Title, AppTheme.Strong, box.Title, AppTheme.Ink, flags);
        Host.Draw(g, box.Host, dpi);
        if (Result != null && box.Result.Left >= box.Title.Left)
            DrawResult(g, box.Result, dpi, Result);
        var indicator =
            Warning == MapFlags.NotTheAdvertisedFile
                ? WardFlagIcons.Indicator(Warning, State.Icon, State.Ink)
                : (Symbol: State.Icon, Ink: State.Ink);
        WardPaint.Icon(g, indicator.Symbol, box.Icon, indicator.Ink);
        TextRenderer.DrawText(g, Map, AppTheme.Small, box.Map, AppTheme.Muted, flags);
        if (box.Warning.Width > 0 && HistoryBadge is { } badge)
            WardChip.Draw(
                g,
                box.Warning,
                badge.Text,
                badge.Icon,
                badge.Ink,
                dpi,
                badge.PaintFlag,
                outlineBackground: Color.FromArgb(140, Background),
                compact: true
            );
        TextRenderer.DrawText(g, When, AppTheme.Small, box.Stage, AppTheme.Muted, flags | TextFormatFlags.Right);
        g.Restore(saved);
    }

    static void DrawResult(Graphics g, Rectangle slot, int dpi, string result)
    {
        Color ink = LobbyCardArt.ResultInk(result);
        int notch = WardChip.Px(5, dpi),
            height = WardText.LineHeight(AppTheme.ChipFont) + WardChip.Px(2, dpi);
        var r = new Rectangle(slot.Left, slot.Top + (slot.Height - height) / 2, slot.Width, height);
        Point[] pennant =
        [
            r.Location,
            new(r.Right, r.Top),
            new(r.Right - notch, r.Top + height / 2),
            new(r.Right, r.Bottom),
            new(r.Left, r.Bottom),
        ];
        using var fill = new SolidBrush(Color.FromArgb(39, ink));
        g.FillPolygon(fill, pennant);
        TextRenderer.DrawText(
            g,
            result,
            AppTheme.ChipFont,
            new Rectangle(r.X, r.Y, r.Width - notch, height),
            ink,
            TextFormat | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
        );
    }
}
