using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindow")]
    static extern nint NextFixtureWindow(nint hwnd, int direction);

    // Test the actual desktop stack independently of the overlay policy.
    static bool Between(Form front, Form mark, Form game)
    {
        if (!mark.Visible || !front.Visible || !game.Visible)
            return false;
        bool seen = false;
        nint window = front.Handle;
        for (int i = 0; window != 0 && i < 128; i++, window = NextFixtureWindow(window, 2))
        {
            if (window == mark.Handle)
                seen = true;
            if (window == game.Handle)
                return seen;
        }
        return false;
    }

    // Compose the same synthetic game scene as the other overlay captures.
    // Include the actual covering window only after checking its native order.
    static void PaintCover(Graphics g, Form game, Form front, params Form[] marks)
    {
        if (!front.Bounds.IntersectsWith(game.Bounds) || marks.Any(mark => !Between(front, mark, game)))
            throw new InvalidOperationException("The covering window was not above every inline mark");
        using var picture = new Bitmap(front.Width, front.Height);
        PaintWindow(front, picture);
        g.DrawImageUnscaled(picture, front.Left - game.Left, front.Top - game.Top);
    }

    static Task CaptureLobbyOverlays(string root, string state, List<string> saved) =>
        ExerciseLobbyViewport(state, (picture, name) =>
        {
            picture.Save(Path.Combine(root, name + ".png"));
            saved.Add(name + ".png");
        });

    static async Task WaitFor(Func<bool> ok, string fault)
    {
        for (int i = 0; i < 150 && !ok(); i++)
            await Task.Delay(20);
        if (!ok())
            throw new InvalidOperationException(fault);
    }

    static async Task CheckForegroundBurst()
    {
        // Synthetic HWNDs only. Drive the same input used by the hook and the periodic refresh.
        nint warcraft = 10,
            copilot = 20,
            editor = 30,
            switcher = 40,
            foreground = warcraft;
        var applied = new List<nint>();
        using (var mixed = new HudForegroundGuard(() => foreground, applied.Add))
        {
            // A single trip through the task switcher may include a moment
            // without a foreground window. Don't delay the final game event.
            foreach (nint step in new nint[] { warcraft, switcher, editor, 0, warcraft })
            {
                foreground = step;
                if (mixed.Refresh() != step || mixed.Settling || mixed.Current != step)
                    throw new InvalidOperationException("A short multi-window switch was mistaken for a focus loop");
            }
            foreground = copilot;
            if (mixed.Refresh() != 0 || !mixed.Settling || applied[^1] != 0)
                throw new InvalidOperationException("A continuing multi-window burst escaped the focus guard");
        }
        applied.Clear();
        using var guard = new HudForegroundGuard(() => foreground, applied.Add);
        var bursts = new List<(TimeSpan Duration, int Changes)>();
        guard.BurstEnded += (duration, changes) => bursts.Add((duration, changes));
        nint Focus(nint window)
        {
            foreground = window;
            return guard.Refresh();
        }
        if (Focus(warcraft) != warcraft || Focus(copilot) != copilot || Focus(warcraft) != warcraft)
            throw new InvalidOperationException("An ordinary focus switch or quick return was delayed");
        for (int i = 0; i < 20; i++)
        {
            if (Focus(i % 2 == 0 ? copilot : warcraft) != 0 || guard.Refresh() != 0 || guard.Current != 0)
                throw new InvalidOperationException("Rapid Warcraft/Copilot switches escaped the foreground fail-safe");
            await Task.Delay(50);
        }
        if (!applied.SequenceEqual([warcraft, copilot, warcraft, (nint)0]))
            throw new InvalidOperationException("A focus burst repeatedly dispatched overlay or shortcut work");
        // The timer must sample the actual final window even if its notification is still queued.
        foreground = editor;
        await WaitFor(() => !guard.Settling, "The foreground fail-safe never recovered");
        if (bursts.Count != 1 || bursts[0].Changes != 21 || bursts[0].Duration.TotalMilliseconds < 180)
            throw new InvalidOperationException("Rapid focus changes did not produce one bounded burst measurement");
        if (applied.Count != 5 || applied[^1] != editor || Focus(warcraft) != warcraft)
            throw new InvalidOperationException(
                "Focus recovery replayed a stale window or delayed the next ordinary switch"
            );
        Focus(editor);
        Focus(warcraft);
        if (!guard.Settling)
            throw new InvalidOperationException("A second foreground burst was missed");
        int beforeClose = applied.Count;
        guard.Dispose();
        await Task.Delay(300);
        if (guard.Refresh() != 0 || applied.Count != beforeClose)
            throw new InvalidOperationException("A pending foreground timer dispatched after shutdown");

        // A native window operation can deliver another notification before its handler returns.
        foreground = copilot;
        applied.Clear();
        HudForegroundGuard? nested = null;
        using var reentrant = new HudForegroundGuard(
            () => foreground,
            window =>
            {
                applied.Add(window);
                if (window != copilot)
                    return;
                foreground = warcraft;
                nested!.Refresh();
                if (applied.Count != 1)
                    throw new InvalidOperationException("Foreground work reentered its own handler");
            }
        );
        nested = reentrant;
        reentrant.Refresh();
        await WaitFor(() => !reentrant.Settling, "A nested focus change never settled");
        if (!applied.SequenceEqual([copilot, (nint)0, warcraft]))
            throw new InvalidOperationException("A nested focus change left the wrong foreground target");
    }

    static LobbyRowMark[] CheckVerdictColors(bool filled)
    {
        var settings = new PresentationSettings();
        LobbyRowMark Mark(MapFlags flags = MapFlags.None, MapReputationKind? kind = null) =>
            LobbyRowMark.FromVerdict(settings, MapDisplayCategory.Unknown, flags, kind, "Unknown", filled);
        var variant = Mark(kind: MapReputationKind.UnofficialVariant);
        var older = Mark(MapFlags.OlderUnsupported);
        var newer = Mark(MapFlags.NewerUnconfirmed);
        var unknown = Mark();
        if (
            variant.Icon != WardIcon.Source
            || variant.Color != AppTheme.Variant
            || variant.Color == unknown.Color
            || older.Icon != WardIcon.Clock
            || newer.Icon != WardIcon.ArrowUp
            || unknown.Icon != WardIcon.Question
            || LobbyRowMark.Pending.Color != AppTheme.Unverified
            || LobbyRowMark.Pending.Filled
            || new[] { older, newer, unknown, Mark(MapFlags.AnnouncedVersion) }.Any(mark =>
                mark.Color != AppTheme.Unverified || mark.Filled != filled
            )
            || variant.Filled != filled
            || Mark(MapFlags.OfficialNameDifferentHash, MapReputationKind.UnofficialVariant).Color != AppTheme.FakeMap
        )
            throw new InvalidOperationException("Map verdict color, symbol, warning priority or local fill changed");
        settings.Unknown.ColorRgb = "#C781DC";
        if (Mark().Color.ToArgb() != Color.FromArgb(199, 129, 220).ToArgb())
            throw new InvalidOperationException("The custom map color was ignored");
        return [variant, older, newer, unknown];
    }

    static async Task ExerciseLobbyViewport(string state, Action<Bitmap, string>? save = null)
    {
        await CheckForegroundBurst();
        using var table = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            Bounds = new(50, 70, 740, 254),
            BackColor = Color.FromArgb(26, 30, 34),
            AutoScaleMode = AutoScaleMode.None,
        };
        var records = FixtureListings(100, 4).ToDictionary(r => r.Listing.Id);
        await CheckOverlayScales(table.Handle, state, records, save);
        var settings = new PresentationSettings();
        var trusted = LobbyRowMark.FromVerdict(
            settings,
            MapDisplayCategory.Trusted,
            MapFlags.None,
            MapReputationKind.OfficialRelease,
            "",
            true
        );
        var warn = LobbyRowMark.FromVerdict(
            settings,
            MapDisplayCategory.ReviewRequired,
            MapFlags.None,
            null,
            "",
            false
        );
        var cheat = LobbyRowMark.FromVerdict(
            settings,
            MapDisplayCategory.KnownCheat,
            MapFlags.None,
            MapReputationKind.KnownCheat,
            "",
            true
        );
        var advertised = LobbyRowMark.FromVerdict(
            settings,
            MapDisplayCategory.Trusted,
            MapFlags.None,
            MapReputationKind.OfficialRelease,
            "",
            false
        );
        trusted = trusted with { Host = HostWarning.Avoid };
        warn = warn with { Host = HostWarning.Cheater };
        var marks = new Dictionary<int, LobbyRowMark>
        {
            [100] = trusted,
            [101] = warn,
            [102] = cheat with { Host = HostWarning.Cheater | HostWarning.Avoid },
            [103] = advertised,
        };
        int[] ids = [100, 101, 102, 103];
        int selected = 101,
            reads = 0;
        const string gameName = "Evening lobby";
        int scroll = 0;
        LobbyHostField? field = null;
        var paneWarning = HostWarning.Cheater;
        void PaintTable(Graphics graphics)
        {
            graphics.Clear(table.BackColor);
            void Label(string text, int x, int y, Color ink) =>
                TextRenderer.DrawText(graphics, text, table.Font, new Point(x, y), ink);
            Label("Players", 12, 15, Color.Silver);
            Label("Game name", 133, 15, Color.Silver);
            Label("Map name", 357, 15, Color.Silver);
            Label("Ping", 590, 15, Color.Silver);
            for (int i = 0; i < ids.Length; i++)
            {
                int top = 45 + i * 50 - scroll;
                bool active = ids[i] == selected;
                var color = active ? Color.Gold : Color.White;
                if (active)
                    graphics.DrawRectangle(Pens.Gold, 4, top, 732, 48);
                Label(i + 2 + "/8", 12, top + 17, color);
                Label(gameName, 133, top + 17, color);
                Label("Sample map", 357, top + 17, color);
                Label("32 ms", 590, top + 17, color);
            }
            if (field != null)
            {
                graphics.FillRectangle(Brushes.Black, field.Options);
                Label("GAME DETAILS", 761, 15, Color.Silver);
                int valueRight = (int)field.Value.Right;
                void Option(string key, string value, int top)
                {
                    Label(key, 761, top, Color.Gold);
                    TextRenderer.DrawText(
                        graphics,
                        value,
                        table.Font,
                        new Rectangle(825, top, valueRight - 825, 16),
                        Color.White,
                        TextFormatFlags.NoPadding | TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                    );
                }
                Option("HOST:", field.Selection.Host, 112);
                Option("GAME SPEED:", "Fast", 136);
                Option("OBSERVERS:", "No Observers", 160);
                Option("VISIBILITY:", "Default", 184);
                if (valueRight == 1096)
                {
                    graphics.FillRectangle(Brushes.DimGray, 1132, 109, 9, 106);
                    graphics.FillRectangle(Brushes.SteelBlue, 1132, 109, 9, 67);
                }
            }
        }
        table.Paint += (_, e) => PaintTable(e.Graphics);
        table.Show();
        bool activeContext = true,
            leaveDuringRead = false,
            missOnce = false,
            missingComponent = false,
            lastReadMissing = false,
            unavailable = false;
        int delay = 0;
        async Task<LobbyViewportSnapshot?> SlowRead()
        {
            await Task.Delay(delay);
            return Snapshot();
        }
        TaskCompletionSource<LobbyViewportSnapshot?>? suspended = null;
        LobbyViewportSnapshot Snapshot()
        {
            var rows = ids.Select(
                    (id, i) => new LobbyViewportRow(id, gameName, "Sample map", 119, 724, 70 + i * 50 - scroll)
                )
                .ToArray();
            return new(
                new(table.ClientSize.Width, table.ClientSize.Height, 50, selected, rows) { HostField = field },
                records,
                1,
                1
            );
        }
        Task<LobbyViewportSnapshot?> Read(int pid, CancellationToken token)
        {
            reads++;
            if (leaveDuringRead)
            {
                activeContext = false;
                return Task.FromResult<LobbyViewportSnapshot?>(null);
            }
            if (suspended != null)
                return suspended.Task;
            if (delay != 0)
                return SlowRead();
            lastReadMissing = missingComponent;
            var result = missOnce || unavailable || lastReadMissing ? null : Snapshot();
            missOnce = false;
            return Task.FromResult(result);
        }
        Func<nint, Rectangle> boundsFor = _ => table.Bounds;
        nint otherForeground = 0;
        bool settling = false;
        int pausedChecks = 0;
        var personalNotes = new Dictionary<string, PlayerNote>(StringComparer.OrdinalIgnoreCase);
        Point hostPointer = new(-20000, -20000);
        using var overlay = new LobbyVerdictOverlay(
            Read,
            (_, _, _) => activeContext && !lastReadMissing,
            (item, _) => marks[item.Listing.Id],
            game =>
            {
                if (otherForeground == 0)
                    return new(boundsFor(game));
                pausedChecks++;
                return LobbyRowSurface.Locate(game, 0, otherForeground) with { Paused = settling };
            },
            hostWarning: name => name == IdentityFixture.Host ? paneWarning : HostWarning.None,
            hostNote: name => personalNotes.GetValueOrDefault(name),
            possibleRedraw: (_, _, _) => activeContext && lastReadMissing
        );
        overlay.HostHover.Pointer = () => hostPointer;
        Bitmap MarkedTable()
        {
            var picture = new Bitmap(table.Width, table.Height);
            using var graphics = Graphics.FromImage(picture);
            // Use the fixture's own painter for the synthetic Warcraft list.
            // The row strip is the bitmap actually presented to its native window.
            PaintTable(graphics);
            graphics.DrawImageUnscaled(overlay.DisplayedFrame!, overlay.Left - table.Left, overlay.Top - table.Top);
            if (overlay.HostPane is { Visible: true, Frame: { } host } pane)
                graphics.DrawImageUnscaled(host, pane.Left - table.Left, pane.Top - table.Top);
            if (overlay.HostHover is { Visible: true, Frame: { } card } hover)
                graphics.DrawImageUnscaled(card, hover.Left - table.Left, hover.Top - table.Top);
            return picture;
        }
        void Capture(string name, Form? cover = null)
        {
            if (save == null)
                return;
            using var picture = MarkedTable();
            if (cover != null)
            {
                using var g = Graphics.FromImage(picture);
                PaintCover(g, table, cover, overlay, overlay.HostPane);
            }
            save(picture, name);
        }
        void CaptureTogether(Form badge, Form hud)
        {
            if (save == null)
                return;
            if (!badge.Visible)
            {
                using var card = new Bitmap(hud.Width, hud.Height);
                PaintWindow(hud, card);
                save(card, "host-warning-hud");
                return;
            }
            badge.Location = new(table.Right + 8, table.Top);
            hud.Location = new(table.Left, table.Bottom + 8);
            var bounds = Rectangle.Union(Rectangle.Union(table.Bounds, badge.Bounds), hud.Bounds);
            using var picture = new Bitmap(bounds.Width, bounds.Height);
            using (var g = Graphics.FromImage(picture))
            {
                g.Clear(AppTheme.Canvas);
                using var list = MarkedTable();
                g.DrawImageUnscaled(list, table.Left - bounds.Left, table.Top - bounds.Top);
                foreach (var surface in new[] { badge, hud })
                {
                    using var window = new Bitmap(surface.Width, surface.Height);
                    PaintWindow(surface, window);
                    g.DrawImageUnscaled(window, surface.Left - bounds.Left, surface.Top - bounds.Top);
                }
            }
            save(picture, "warcraft-row-verdicts-badge-hud");
        }
        overlay.Track(table.Handle, 1, LobbyRowPlacement.BeforeGameName);
        await WaitFor(
            () =>
                overlay.Visible
                && overlay.Drawn.Any(g =>
                    g.Key == ListingDisplayRow.KeyFor(records[selected].Listing) && g.Mark == warn
                ),
            "Selected lobby warning missing"
        );
        const int overlayStyles = 0x08080028; // NOACTIVATE, LAYERED, TRANSPARENT, TOPMOST
        if ((GetWindowLongPtr(overlay.Handle, -20).ToInt64() & overlayStyles) != overlayStyles)
            throw new InvalidOperationException("Row window lost its nonactivating, click-through or topmost style");
        using (var owner = new MainForm(true, Path.Combine(state, "viewport-policy"), false))
            await owner.CheckLobbyDisplayOverlap(
                table,
                overlay,
                records[101],
                client => boundsFor = client,
                () => reads,
                () => Capture("warcraft-list-refocused"),
                CaptureTogether
            );
        boundsFor = _ => table.Bounds;
        if (overlay.Drawn[0].Mark != trusted || overlay.Drawn[0].Box.Right + 1 >= table.Left + 133)
            throw new InvalidOperationException("Lobby mark covered the game name");
        Capture("warcraft-row-verdicts-before-name");
        var normalMarks = marks;
        foreach (bool local in new[] { true, false })
        {
            var palette = CheckVerdictColors(local);
            marks = ids.Zip(palette).ToDictionary(pair => pair.First, pair => pair.Second);
            await WaitFor(
                () => overlay.Drawn.Select(row => row.Mark).SequenceEqual(palette),
                "The list did not paint the reviewed variant and unverified maps"
            );
            Capture(local ? "warcraft-list-colors-local" : "warcraft-list-colors-advertised");
        }
        marks = normalMarks;
        table.Width = 1160;
        var observed = new SelectionObservation(
            selected,
            gameName,
            "Sample.w3x",
            IdentityFixture.Host,
            DateTimeOffset.UtcNow
        );
        var hostField = new LobbyHostField(observed, new(949, 112, 147, 16), new(740, 102, 420, 130));
        field = hostField;
        var pane = overlay.HostPane;
        await WaitFor(
            () => pane.Visible && pane.Warning == HostWarning.Cheater,
            "The selected host had no warning in the right pane"
        );
        using (var owner = new MainForm(true, Path.Combine(state, "second-screen"), false))
        using (
            var other = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = new(table.Left, table.Bottom + 24, 360, 160),
                BackColor = Color.SlateGray,
            }
        )
        {
            owner.FixtureOverlayWindow(table.Handle, table.Handle);
            other.Paint += (_, args) =>
                TextRenderer.DrawText(args.Graphics, "Other window", AppTheme.Strong, new Point(16, 18), Color.White);
            other.Show();
            otherForeground = other.Handle;
            nint Target() => owner.FixtureOverlayWindow(other.Handle, 0);
            if (Target() != table.Handle)
                throw new InvalidOperationException(
                    "Clicking an unrelated, non-overlapping window stopped the visible lobby list"
                );
            var previous = overlay.DisplayedFrame;
            var previousHost = pane.Frame;
            int beforeSwitch = reads;
            overlay.ForegroundChanged(Target());
            overlay.Track(Target(), Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
            await Task.Delay(1200);
            if (
                !overlay.Visible
                || !pane.Visible
                || overlay.DisplayedFrame != previous
                || pane.Frame != previousHost
                || reads <= beforeSwitch
            )
                throw new InvalidOperationException(
                    "Uncovered list or selected host stopped refreshing or flashed on focus loss"
                );
            Capture("warcraft-list-background");
            var top = overlay.Drawn[0].Box;
            using (
                var taskbar = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    TopMost = true,
                    Bounds = new(table.Left, table.Bottom - 48, table.Width, 48),
                }
            )
            {
                taskbar.Show();
                await WaitFor(
                    () => Between(taskbar, overlay, table) && Between(taskbar, pane, table),
                    "The taskbar edge must sit above the bottom verdict"
                );
                if (overlay.Drawn.Count != 4 || overlay.Drawn[0].Box != top || overlay.DisplayedFrame != previous)
                    throw new InvalidOperationException("The taskbar edge rescaled or repainted the icons");
            }
            using (
                var covering = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Bounds = table.Bounds,
                }
            )
            {
                covering.Show();
                SetFixtureActiveWindow(other.Handle);
                if (Target() != 0)
                    throw new InvalidOperationException("An intervening window was mistaken for an uncovered game");
                overlay.ForegroundChanged(Target());
                if (overlay.Visible || pane.Visible)
                    throw new InvalidOperationException("Overlays remained above a third window");
            }
            overlay.Track(Target(), Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
            await WaitFor(() => overlay.Visible && pane.Visible, "No rows after the covering app closed");
            other.Location = new(pane.Left - 16, pane.Top - 16);
            if (Target() != table.Handle)
                throw new InvalidOperationException("Covering the host pane retired the uncovered list");
            await WaitFor(
                () => Between(other, overlay, table) && Between(other, pane, table),
                "The host pane and list must stay between the game and the covering window"
            );
            previous = overlay.DisplayedFrame;
            beforeSwitch = reads;
            other.Bounds = new(table.Left, table.Top + 95, 310, 60);
            await Task.Delay(1200);
            if (
                overlay.DisplayedFrame != previous
                || reads <= beforeSwitch
                || !Between(other, overlay, table)
                || !Between(other, pane, table)
                || overlay.Drawn.Count != 4
                || overlay.Drawn[0].Box != top
            )
                throw new InvalidOperationException("Covering one middle row interrupted the rest of the live list");
            Capture("warcraft-list-partial", other);
            paneWarning = HostWarning.None;
            await WaitFor(() => !pane.Visible, "Covered list stopped responding to host changes");
            other.Location = new(pane.Left - 120, pane.Top - 18);
            paneWarning = HostWarning.Cheater;
            await WaitFor(() => Between(other, pane, table), "A new host warning appeared over the covering app");
            if (overlay.DisplayedFrame != previous)
                throw new InvalidOperationException("Showing a covered host repainted the list");
            using (
                var right = new Form
                {
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Bounds = new(table.Left + 580, table.Top, 580, table.Height),
                }
            )
            {
                right.Show();
                other.Bounds = new(table.Left, table.Top, 580, table.Height);
                if (Target() != 0)
                    throw new InvalidOperationException("Two adjacent windows hid the whole game but kept reads alive");
                await WaitFor(() => !overlay.Visible && !pane.Visible, "A fully covered game retained the list");
                other.Width -= 20;
                if (Target() != table.Handle)
                    throw new InvalidOperationException("A visible gap between two windows was discarded");
                overlay.Track(Target(), Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
                await WaitFor(
                    () =>
                        Between(other, overlay, table)
                        && Between(right, overlay, table)
                        && Between(other, pane, table)
                        && Between(right, pane, table),
                    "New marks appeared over a covering window"
                );
            }
            other.Location = new(table.Left, table.Bottom + 24);
            table.WindowState = FormWindowState.Minimized;
            if (Target() != 0)
                throw new InvalidOperationException("A minimized game remained a background target");
            table.WindowState = FormWindowState.Normal;
            SetFixtureActiveWindow(other.Handle);
            overlay.Track(Target(), Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
            await WaitFor(
                () => overlay.Visible && pane.Visible,
                "Uncovering the game needed a click to restore the list"
            );
            otherForeground = 0;
            overlay.ForegroundChanged(table.Handle);
        }
        if (
            pane.Bounds != table.RectangleToScreen(new(1101, 112, 16, 16))
            || (GetWindowLongPtr(pane.Handle, -20).ToInt64() & overlayStyles) != overlayStyles
        )
            throw new InvalidOperationException(
                "Host icon must sit just after the value and pass clicks through to Warcraft"
            );
        Capture("warcraft-host-pane");
        var stable = overlay.DisplayedFrame;
        // The same 420 px pane can leave 30 px instead of 64 px after the host.
        field = hostField with { Value = new(1023.5f, 112, 106.5f, 16) };
        await WaitFor(
            () => pane.Visible && pane.Bounds == table.RectangleToScreen(new(1135, 112, 16, 16)),
            "The narrower right margin lost the selected host warning"
        );
        Capture("warcraft-host-pane-narrow");
        var scaled = LobbyHostOverlay.Position(hostField, new(-1740, 20, 1740, 381), 1.5f, 1.5f);
        if (
            scaled != new Rectangle(-88, 188, 24, 24)
            || !LobbyHostOverlay
                .Position(hostField with { Options = new(740, 102, 380, 130) }, table.Bounds, 1, 1)
                .IsEmpty
        )
            throw new InvalidOperationException(
                "Scaled host placement lost its client origin or crowded the scrollbar"
            );
        field = hostField with { Value = new(949, 105, 147, 16) };
        await WaitFor(() => pane.Top == table.Top + 105, "Scrolling the options did not move the host icon");
        field = hostField with { Value = new(949, 101, 147, 16) };
        await WaitFor(() => !pane.Visible, "A partially clipped host retained its icon");
        field = hostField;
        paneWarning = HostWarning.Avoid;
        await WaitFor(() => pane.Visible && pane.Warning == HostWarning.Avoid, "Avoid did not follow the host");
        field = hostField with { Selection = observed with { ListingId = 100 } };
        await WaitFor(() => !pane.Visible, "A selection change inherited the old warning");
        field = hostField;
        paneWarning = HostWarning.Cheater | HostWarning.Avoid;
        await WaitFor(() => pane.Visible && pane.Warning == paneWarning, "Combined host warning missing");
        paneWarning = HostWarning.None;
        await WaitFor(() => !pane.Visible, "A cleared warning stayed visible");
        if (overlay.DisplayedFrame != stable)
            throw new InvalidOperationException("Host pane changes repainted the list");
        // Only the square beside the map and the selected host's square expose private notes.
        var originalRecords = records;
        records = new(originalRecords);
        PlayerNote SampleHost(int id, string name, string note, int? rating = null, bool avoid = false)
        {
            records[id] = records[id] with { Listing = records[id].Listing with { Host = name } };
            return personalNotes[name] = new(name, note, avoid, DateTimeOffset.UtcNow, "1") { PersonalRating = rating };
        }
        static Point CenterOf(Rectangle box) => new(box.Left + box.Width / 2, box.Top + box.Height / 2);
        Point HostPoint(int index)
        {
            var row = overlay.Drawn[index];
            return CenterOf(row.Mark.HostBox(row.Box));
        }
        var avoided = SampleHost(100, "SampleElm#2241", "Left twice before the start.", 1, true);
        var saved = SampleHost(101, IdentityFixture.Host, "Coordinates lanes & sends.\nPrefers 3v3.", 4);
        var noteOnly = SampleHost(102, "SampleFir#3122", "Usually hosts on Fridays.");
        var rated = SampleHost(103, "SampleOak#2530", "", 5);
        var combined = marks[102];
        marks[101] = warn with { Host = HostWarning.Saved };
        marks[102] = cheat with { Host = HostWarning.Saved };
        marks[103] = advertised with { Host = HostWarning.Saved };
        paneWarning = HostWarning.Saved;
        await WaitFor(
            () =>
                pane.Visible
                && pane.Warning == HostWarning.Saved
                && overlay.Drawn.Count == ids.Length
                && overlay.Drawn.All(row => row.Mark == marks[row.Id])
                && overlay.Drawn[1].Style == new HostIconStyle(4, true)
                && overlay.Drawn[2].Style == new HostIconStyle(null, true)
                && overlay.Drawn[3].Style == new HostIconStyle(5, false),
            "Personal host icons must agree on the list and selected host."
        );
        Capture("warcraft-host-personal");
        var hover = overlay.HostHover;
        async Task HoverHost(Point point, PlayerNote expected)
        {
            hostPointer = point;
            await WaitFor(
                () => hover.Showing?.PersonalNote == expected && hover.Frame != null,
                $"Missing or stale host card for {expected.BattleTag}"
            );
        }
        await HoverHost(HostPoint(1), saved);
        Capture("warcraft-host-hover");
        if ((GetWindowLongPtr(hover.Handle, -20).ToInt64() & overlayStyles) != overlayStyles)
            throw new InvalidOperationException("Host notes must not take focus or intercept clicks");
        hostPointer = CenterOf(overlay.Drawn[1].Box);
        await WaitFor(() => !hover.Visible, "The round map verdict showed a host note");
        await HoverHost(HostPoint(2), noteOnly);
        save?.Invoke(hover.Frame!, "warcraft-host-note-only");
        await HoverHost(HostPoint(3), rated);
        save?.Invoke(hover.Frame!, "warcraft-host-rating-only");
        await HoverHost(HostPoint(0), avoided);
        save?.Invoke(hover.Frame!, "warcraft-host-avoid");
        await HoverHost(CenterOf(pane.Bounds), saved);
        var listPixels = overlay.DisplayedFrame;
        var panePixels = pane.Frame;
        var edited = personalNotes[saved.BattleTag] = saved with { Note = "Good calls & clear pings." };
        await HoverHost(hostPointer, edited);
        if (overlay.DisplayedFrame != listPixels || pane.Frame != panePixels)
            throw new InvalidOperationException("An edit to note text repainted host icons");
        personalNotes[saved.BattleTag] = edited with { PersonalRating = 5 };
        await WaitFor(
            () =>
                pane.Frame != panePixels
                && overlay.Drawn[1].Style == new HostIconStyle(5, true)
                && hover.Showing?.PersonalNote?.PersonalRating == 5,
            "An edited rating did not reach both icons and the open card"
        );
        save?.Invoke(hover.Frame!, "warcraft-host-pane-hover");
        // The renderer lost the list while the socket still reports browsing.
        // The first such completion must remove the strip and the host card.
        leaveDuringRead = true;
        await WaitFor(() => !activeContext, "No list exit observation");
        if (
            overlay.Visible
            || overlay.Drawn.Count != 0
            || overlay.DisplayedFrame != null
            || pane.Visible
            || hover.Visible
        )
            throw new InvalidOperationException("Closing Custom Games left icons or host details until another poll");
        leaveDuringRead = false;
        activeContext = true;
        await WaitFor(() => overlay.Visible && pane.Visible && hover.Visible, "List did not recover after reopening");
        field = null;
        await WaitFor(() => !pane.Visible && !hover.Visible, "A hidden host field retained its note");
        hostPointer = new(-20000, -20000);
        field = hostField;
        personalNotes.Clear();
        records = originalRecords;
        marks[101] = warn;
        marks[102] = combined;
        marks[103] = advertised;
        paneWarning = HostWarning.Cheater;
        overlay.Track(table.Handle, 1, LobbyRowPlacement.AfterPing);
        await WaitFor(
            () => pane.Visible && overlay.Drawn[0].Box.Left > table.Left + 640,
            "After ping lost the host field"
        );
        overlay.ForegroundChanged(0);
        if (pane.Visible)
            throw new InvalidOperationException("Host warning survived focus loss");
        field = null;
        table.Width = 740;
        overlay.Track(table.Handle, Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
        await WaitFor(() => overlay.Visible && !pane.Visible, "List did not return on its own");
        var original = overlay.DisplayedFrame;
        marks[100] = trusted with { Host = HostWarning.None };
        await WaitFor(
            () => overlay.DisplayedFrame != original && overlay.Drawn[0].Mark.Host == HostWarning.None,
            "Changing only the Avoid flag did not repaint the host icon"
        );
        marks[100] = trusted;
        await WaitFor(() => overlay.Drawn[0].Mark == trusted, "The host mark did not return");
        var frame = overlay.DisplayedFrame;
        using (
            var utility = new Form
            {
                FormBorderStyle = FormBorderStyle.FixedToolWindow,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Bounds = new(table.Right - 100, table.Top, 90, 70),
            }
        )
        {
            utility.Show();
            suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int before = reads;
            await WaitFor(() => reads > before, "No in-flight read for utility focus check");
            before = reads;
            for (int pulse = 0; pulse < 3; pulse++)
            {
                settling = true;
                otherForeground = utility.Handle;
                overlay.ForegroundChanged(0);
                overlay.Track(0, Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
                await Task.Delay(45);
                if (!overlay.Visible || overlay.DisplayedFrame != frame || reads != before)
                    throw new InvalidOperationException(
                        "An unobscured utility focus pulse discarded or reread the validated strip"
                    );
                settling = false;
                otherForeground = 0;
                overlay.ForegroundChanged(table.Handle);
            }
            // Complete the interrupted read after the game regains focus. The
            // stale result must never overwrite the frame or renew its age.
            var previous = marks[100];
            marks[100] = cheat;
            suspended.SetResult(Snapshot());
            suspended = null;
            await Task.Yield();
            if (overlay.DisplayedFrame != frame || overlay.Drawn[0].Mark != previous)
                throw new InvalidOperationException("An interrupted read painted during refocus");
            marks[100] = previous;
            otherForeground = utility.Handle;
            utility.Location = overlay.Location;
            overlay.ForegroundChanged(table.Handle);
            if (!Between(utility, overlay, table))
                throw new InvalidOperationException("Icons remained above an overlapping utility");
            utility.Location = new(table.Right - 100, table.Top);
            await WaitFor(
                () => reads > before && overlay.Visible,
                "A stable utility window prevented fresh observations"
            );
            otherForeground = 0;
            overlay.Track(table.Handle, Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
            await WaitFor(() => overlay.Visible, "Missing frame after utility moved away");
            suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
            before = reads;
            await WaitFor(() => reads > before, "No pending observation for the expiry check");
            otherForeground = utility.Handle;
            settling = true;
            pausedChecks = 0;
            overlay.ForegroundChanged(0);
            before = reads;
            suspended.SetResult(null);
            suspended = null;
            await WaitFor(() => !overlay.Visible, "Unsettled focus extended the frame past its evidence lifetime");
            if (reads != before)
                throw new InvalidOperationException("Rows polled during focus guard suspension");
            if (pausedChecks > 12)
                throw new InvalidOperationException(
                    $"Paused row visibility checked {pausedChecks} times before expiry"
                );
            settling = false;
            otherForeground = 0;
            overlay.Track(table.Handle, Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
            await WaitFor(() => overlay.Visible, "Rows failed to return after expiry");
            using var otherApp = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = table.Bounds,
            };
            otherApp.Show();
            SetFixtureActiveWindow(utility.Handle);
            otherForeground = utility.Handle;
            overlay.ForegroundChanged(0);
            if (overlay.Visible)
                throw new InvalidOperationException("Utility focus exposed icons above another application");
            otherForeground = 0;
        }
        overlay.Track(table.Handle, Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
        await WaitFor(() => overlay.Visible, "Missing rows after utility closed");
        frame = overlay.DisplayedFrame;
        overlay.SetPollInterval(int.MaxValue);
        if (overlay.PollInterval != 300 || overlay.DisplayedFrame != frame || !overlay.Visible)
            throw new InvalidOperationException("Slowing list icon updates replaced a current frame");
        overlay.SetPollInterval(int.MinValue);
        if (overlay.PollInterval != 60 || overlay.DisplayedFrame != frame || !overlay.Visible)
            throw new InvalidOperationException("Speeding up list icons discarded a current frame");
        overlay.SetPollInterval(ObservationSettings.DefaultListIconPollMilliseconds);
        int initial = reads;
        records[100] = records[100] with { Listing = records[100].Listing with { Players = 5, Ping = 90 } };
        missOnce = true;
        await WaitFor(() => reads >= initial + 4, "Viewport polling stopped");
        if (frame != overlay.DisplayedFrame || !overlay.Visible)
            throw new InvalidOperationException("Unchanged marks repainted or disappeared");
        var stripBounds = overlay.Bounds;
        scroll = 9;
        await WaitFor(() => overlay.Top == stripBounds.Top - scroll, "Scrolling did not move the strip");
        if (overlay.DisplayedFrame != frame || !overlay.Visible || overlay.Drawn.Count != ids.Length)
            throw new InvalidOperationException("Moving the same icons repainted or hid the strip");
        Capture("warcraft-list-scroll");
        ids = [101, 102, 103];
        await WaitFor(() => overlay.Drawn.Count == 3, "A smaller scroll window did not update");
        if (
            overlay.Height >= stripBounds.Height
            || overlay.Drawn[0].Mark != marks[101]
            || overlay.Bounds != LobbyVerdictOverlay.ClientBounds(overlay.Handle)
        )
            throw new InvalidOperationException(
                $"Expected a shorter strip than {stripBounds} starting with {marks[101]}. Saw {overlay.Bounds}, native {LobbyVerdictOverlay.ClientBounds(overlay.Handle)}, first {overlay.Drawn[0].Mark}"
            );
        Capture("warcraft-list-scroll-shorter");
        scroll = 0;
        ids = [100, 101, 102, 103];
        await WaitFor(() => overlay.Drawn.Count == 4 && overlay.Bounds == stripBounds, "Scrolling back lost the strip");
        frame = overlay.DisplayedFrame;
        // A table redraw can span two samples. An identical recovery must
        // never hide, dispose or recreate the last confirmed strip.
        int hidden = 0;
        void Visibility(object? sender, EventArgs e)
        {
            if (!overlay.Visible)
                hidden++;
        }
        overlay.VisibleChanged += Visibility;
        Capture("warcraft-list-before-redraw");
        initial = reads;
        unavailable = true;
        await WaitFor(() => reads >= initial + 2, "No consecutive renderer misses");
        if (!overlay.Visible || overlay.DisplayedFrame != frame)
            throw new InvalidOperationException("A brief list redraw discarded the whole icon column");
        Capture("warcraft-list-during-redraw");
        unavailable = false;
        await WaitFor(() => reads >= initial + 3, "No recovery read after the redraw");
        if (hidden != 0 || !overlay.Visible || overlay.DisplayedFrame != frame)
            throw new InvalidOperationException("Recovering the same list replaced the icon column");
        Capture("warcraft-list-after-redraw");
        // Reproduce the 1.13.10 trace after releasing the scrollbar. Both
        // renderer walks miss the component on two successive polls, while
        // the same menu session and client stay active.
        scroll = 7;
        await WaitFor(() => overlay.Top == stripBounds.Top - scroll, "No settled frame after scrolling");
        Capture("warcraft-list-scroll-settled");
        initial = reads;
        missingComponent = true;
        await WaitFor(() => reads >= initial + 2, "No consecutive component gaps");
        if (hidden != 0 || !overlay.Visible || overlay.DisplayedFrame != frame || overlay.HostPane.Visible)
            throw new InvalidOperationException("The last measured strip blinked during a component gap");
        Capture("warcraft-list-scroll-gap");
        missingComponent = false;
        await WaitFor(() => !lastReadMissing, "No successful measurement after a component gap");
        overlay.VisibleChanged -= Visibility;
        if (hidden != 0 || overlay.DisplayedFrame != frame || overlay.Top != stripBounds.Top - scroll)
            throw new InvalidOperationException("The recovered component caused a blink or moved the strip");
        Capture("warcraft-list-scroll-recovered");
        scroll = 0;
        await WaitFor(() => overlay.Bounds == stripBounds, "No return to the original list position");
        initial = reads;
        missingComponent = true;
        await WaitFor(() => reads >= initial + 3, "No sustained component absence");
        if (overlay.Visible || overlay.DisplayedFrame != null)
            throw new InvalidOperationException("Missing component left a ghost strip after the third poll");
        missingComponent = false;
        await WaitFor(() => overlay.Visible, "List did not return after a sustained component absence");
        initial = reads;
        unavailable = true;
        await WaitFor(() => reads >= initial + 3, "No sustained renderer misses");
        if (overlay.Visible || overlay.DisplayedFrame != null)
            throw new InvalidOperationException("A failed recovery left a stale strip during retry backoff");
        unavailable = false;
        await WaitFor(() => overlay.Visible, "List did not return after sustained misses");
        frame = overlay.DisplayedFrame;
        marks[100] = trusted with { Label = "Updated classification text" };
        await WaitFor(() => overlay.Drawn[0].Mark == marks[100], "Row metadata did not update");
        if (frame != overlay.DisplayedFrame)
            throw new InvalidOperationException("Metadata-only change uploaded identical pixels");
        // Mouse messages are addressed only to the fixture. Simulate a busy renderer
        // returning coherent rows after a slow refocus, followed by hover-only changes.
        overlay.ForegroundChanged(0);
        delay = 210;
        overlay.Track(table.Handle, 1, LobbyRowPlacement.BeforeGameName);
        await WaitFor(() => overlay.Visible, "Slow coherent viewport never restored the row marks after refocus");
        frame = overlay.DisplayedFrame;
        hidden = 0;
        overlay.VisibleChanged += Visibility;
        initial = reads;
        for (int i = 0; i < 85; i++)
        {
            selected = ids[i % ids.Length];
            SendWindowMessage(table.Handle, 0x0200, 0, ((65 + i % 160) << 16) | (130 + i));
            await Task.Delay(16);
        }
        overlay.VisibleChanged -= Visibility;
        if (
            hidden != 0
            || !overlay.Visible
            || frame != overlay.DisplayedFrame
            || reads <= initial
            || reads - initial > 5
        )
            throw new InvalidOperationException(
                $"Slow hover: {hidden} hides, {reads - initial} reads, frame changed: {frame != overlay.DisplayedFrame}"
            );
        delay = 0;
        suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        initial = reads;
        await WaitFor(() => reads > initial, "No viewport to suspend");
        var old = suspended;
        overlay.ForegroundChanged(0);
        overlay.Track(table.Handle, 1, LobbyRowPlacement.BeforeGameName);
        initial = reads;
        await Task.Delay(300);
        if (overlay.Visible || reads != initial)
            throw new InvalidOperationException("Refocus overlapped a cancelled read");
        var stale = suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        old.SetException(new IOException("Retired target"));
        await WaitFor(() => reads > initial, "Refocus did not resume after cancellation");
        suspended = null;
        stale.SetResult(Snapshot() with { GeometryCheckedAt = Environment.TickCount64 - 2000 });
        await Task.Delay(40);
        if (overlay.Visible)
            throw new InvalidOperationException("An old viewport became fresh in the UI queue");
        await WaitFor(() => overlay.Visible, "A cancelled read's failure blocked refocus");
        // A stalled renderer must eventually lose its marks, even with the game focused.
        suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await WaitFor(() => !overlay.Visible, "An unconfirmed frame never expired");
        unavailable = true;
        suspended.SetResult(null);
        suspended = null;
        initial = reads;
        await Task.Delay(1250);
        if (overlay.Visible || reads <= initial || reads - initial > 5)
            throw new InvalidOperationException("Unavailable viewport kept repainting or retrying at full rate");
        unavailable = false;
        ids = [101, 102];
        records.Remove(102); // A newly visible row can precede the socket update.
        await WaitFor(
            () =>
                overlay.Drawn.Count == 2
                && overlay.Drawn[0].Id == 101
                && overlay.Drawn[1].Mark.Icon == WardIcon.Question
                && overlay.Drawn[1].Mark.Host == HostWarning.None,
            "A reordered or pending row inherited the previous lobby's verdict"
        );
        overlay.Track(table.Handle, 1, LobbyRowPlacement.AfterPing);
        await WaitFor(
            () => overlay.Drawn.Count == 2 && overlay.Drawn[0].Box.Left > table.Left + 640,
            "After-ping placement missing"
        );
        Capture("warcraft-row-verdicts-after-ping");
        suspended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        initial = reads;
        await WaitFor(() => reads > initial, "No sample in flight");
        overlay.ForegroundChanged(0);
        suspended.SetResult(Snapshot());
        await Task.Delay(150);
        if (overlay.Visible || overlay.Drawn.Count != 0)
            throw new InvalidOperationException("Lost focus republished old marks");
        suspended = null;
        overlay.Track(table.Handle, 1, LobbyRowPlacement.BeforeGameName);
        await WaitFor(() => overlay.Visible, "Marks failed to return");
        overlay.ClearIfRetired();
        if (!overlay.Visible)
            throw new InvalidOperationException("A delayed exit event cleared the newly opened list");
        initial = reads;
        missingComponent = true;
        await WaitFor(() => reads >= initial + 2, "No redraw before the menu transition");
        if (!overlay.Visible)
            throw new InvalidOperationException("The icon column disappeared before leaving the list");
        activeContext = false;
        overlay.ClearIfRetired();
        if (overlay.Visible || overlay.Drawn.Count != 0)
            throw new InvalidOperationException("Marks survived the end of browsing");
        missingComponent = false;
        activeContext = true;
        await WaitFor(() => overlay.Visible, "List did not recover after a menu transition");
        activeContext = false;
        await WaitFor(() => !overlay.Visible, "Polling did not retire an inactive list");
        overlay.Track(0, 0, LobbyRowPlacement.Off);
        await CheckBrowserRefresh(table, Path.Combine(state, "browser-refresh"));
        await CheckHostWarnings(Path.Combine(state, "host-warnings"), save);
        await ExerciseCreateGameViewport(Path.Combine(state, "picker-rows"), save);
        await ExerciseRoomAnnotations(state, save);
    }

    static async Task CheckHostWarnings(string state, Action<Bitmap, string>? save)
    {
        var fixture = WriteIdentityFixture(state);
        var notes = new PlayerNotesStore(Path.Combine(state, "players.json"));
        BattleTag.TryParse("KnownHost#7100", out var noted);
        BattleTag.TryParse("KnownHost#7101", out var rated);
        BattleTag.TryParse("KnownHost#7102", out var avoided);
        notes.Save(noted!, "Private note", false, null);
        notes.SaveWithRating(rated!, "", false, 5, null);
        notes.Save(avoided!, "", true, null);
        using var owner = new MainForm(true, state, false);
        owner.DiagnosticUseFixturePublisher();
        owner.Show();
        async Task Capture(Form form, string name)
        {
            if (save == null)
                return;
            await Task.Delay(250);
            form.Update();
            using var image = new Bitmap(form.Width, form.Height);
            PaintWindow(form, image);
            save(image, name);
        }
        ListingAssociation Earlier(long generation, int minutes)
        {
            var item = fixture.Highlighted(IdentityFixture.OtherSha1, generation: generation).Highlight.Association!;
            return item with
            {
                Listing = item.Listing with { FirstSeenUtc = item.Listing.FirstSeenUtc.AddMinutes(-minutes) },
            };
        }
        var fake = Earlier(1, 33);
        var second = Earlier(2, 22);
        var selection = fixture.Highlighted(IdentityFixture.OfficialSha1, generation: 3);
        var current = selection.Highlight.Association!;
        var legit = current with
        {
            Listing = current.Listing with { FirstSeenUtc = current.Listing.FirstSeenUtc.AddMinutes(-11), Players = 4 },
        };
        selection = selection with
        {
            Highlight = selection.Highlight with
            {
                Association = legit,
                Selection = new(legit.Listing, DateTimeOffset.UtcNow),
            },
        };
        HostWarning PersonalMark(string host) =>
            owner.LobbyMark(fixture.Highlighted(IdentityFixture.OfficialSha1, host: host).Highlight.Association!).Host;
        if (
            PersonalMark("KnownHost#7100") != HostWarning.Saved
            || PersonalMark("KnownHost#7101") != HostWarning.Saved
            || PersonalMark("KnownHost#7102") != HostWarning.Avoid
            || PersonalMark("KnownHost#7103") != HostWarning.None
        )
            throw new InvalidOperationException(
                "Personal host icons must follow the exact saved BattleTag by default."
            );
        owner.ObserveFixtureListings(fake, second);
        var tooSoon = owner.DiagnosticMonitoringView(selection);
        const string warning = "Fake listings in 2 of 3 sessions";
        if (
            !tooSoon.Card.Contains("0 legit · 2 fake")
            || tooSoon.Card.Contains("Fake listings in ")
            || tooSoon.Card.Contains("Cheater")
            || owner.LobbyMark(legit).Host != HostWarning.None
        )
            throw new InvalidOperationException("Two fake sessions must not trigger a host warning");
        owner.ObserveFixtureListings(fake, second, legit);
        var quiet = owner.DiagnosticMonitoringView(selection);
        var statusBadge = owner.DiagnosticBadgeDisplay!;
        var badgeHost = statusBadge.Controls.Find("DisplayHost", true).OfType<WardText>().Single();
        if (
            !quiet.Card.Contains("1 legit · 2 fake")
            || quiet.Card.Contains(warning)
            || owner.LobbyMark(legit) is not { Icon: WardIcon.Check, Host: HostWarning.None }
            || badgeHost.HostMark != HostWarning.None
        )
            throw new InvalidOperationException(
                "Automatic host warnings must start off without hiding the map verdict or counts."
            );
        await Capture(owner, "host-warning-default");
        statusBadge.SetDisplayVisible(true);
        await Capture(statusBadge, "host-warning-badge-default");
        statusBadge.SetDisplayVisible(false);
        using (var options = new SettingsForm(owner.DiagnosticSettings))
        {
            options.Show(owner);
            var settingsTabs = (TabControl)options.Controls.Find("SettingsTabs", true).Single();
            var gamePage = settingsTabs.TabPages.Cast<TabPage>().Single(p => p.Text == "In game");
            settingsTabs.SelectedTab = gamePage;
            var toggle = (WardToggle)options.Controls.Find("AutomaticHostWarnings", true).Single();
            toggle.Checked = true;
            var scroll = (ScrollableControl)gamePage.Controls[0];
            scroll.AutoScrollPosition = new(0, scroll.VerticalScroll.Maximum);
            await Capture(options, "host-warning-settings");
            var minimum = (NumericUpDown)options.Controls.Find("HostMinimumSessions", true).Single();
            minimum.Value = 4;
            await owner.DiagnosticApplySettings(options.DiagnosticDraftSnapshot);
            if (owner.LobbyMark(legit).Host != HostWarning.None)
                throw new InvalidOperationException("A stricter minimum must suppress the host warning.");
            minimum.Value = 3;
            await owner.DiagnosticApplySettings(options.DiagnosticDraftSnapshot);
        }
        // The screenshots and settings workflow can outlast the two-second
        // highlight. Simulate the next poll of the same listing on returning.
        selection = selection with
        {
            Highlight = selection.Highlight with { Selection = new(legit.Listing, DateTimeOffset.UtcNow) },
        };
        var shown = owner.DiagnosticMonitoringView(selection);
        if (
            !shown.Card.Contains("1 legit · 2 fake")
            || !shown.Card.Contains(warning)
            || shown.Card.Contains("Cheater")
            || owner.LobbyMark(legit) is not { Icon: WardIcon.Check, Host: HostWarning.Cheater }
            || statusBadge.Controls.Find("DisplayHost", true).OfType<WardText>().Single().HostMark
                != HostWarning.Cheater
        )
            throw new InvalidOperationException(
                "A trusted map should show its host's separate fake-map history on all selected displays: " + shown.Card
            );
        long renders = statusBadge.DiagnosticRenderCount;
        owner.ObserveFixtureListings(legit);
        owner.DiagnosticMonitoringView(selection);
        if (statusBadge.DiagnosticRenderCount != renders)
            throw new InvalidOperationException("An unchanged host repainted the badge");
        var rehosts = Enumerable
            .Range(5, 5)
            .Select(id =>
            {
                var item = fixture.Highlighted(IdentityFixture.OfficialSha1, generation: id).Highlight.Association!;
                return item with
                {
                    Listing = item.Listing with { FirstSeenUtc = legit.Listing.FirstSeenUtc.AddSeconds(id) },
                };
            })
            .ToArray();
        owner.ObserveFixtureListings(rehosts);
        var grouped = owner.DiagnosticMonitoringView(selection);
        if (
            !grouped.Card.Contains("6 legit · 2 fake")
            || !grouped.Card.Contains("2 of 3 sessions with fakes")
            || !grouped.Card.Contains("5 legit excluded from sessions")
            || owner.LobbyMark(legit).Host != HostWarning.Cheater
        )
            throw new InvalidOperationException("A rehost burst changed the warning or hid its session counts");
        await Capture(owner, "host-warning-selected");
        // Changing workspace refreshes the preview selection. Capture the badge before navigating.
        statusBadge.SetDisplayVisible(true);
        await Capture(statusBadge, "host-warning-badge");
        statusBadge.SetDisplayVisible(false);
        ((Button)owner.Controls.Find("MenuAction.Recent", true).Single()).PerformClick();
        var search = (TextBox)owner.Controls.Find("MapSearch", true).Single();
        search.Text = IdentityFixture.Host;
        if (!search.Visible)
            throw new InvalidOperationException("The history filter must be visible in the capture.");
        await Capture(owner, "monitor-filter-active");
        ((Button)owner.Controls.Find("ClearMapSearch", true).Single()).PerformClick();
        if (search.TextLength != 0)
            throw new InvalidOperationException("Clear must remove the host filter.");
        ((CheckBox)owner.Controls.Find("AdvancedMode", true).Single()).Checked = true;
        ((Button)owner.Controls.Find("MenuAction.Listings", true).Single()).PerformClick();
        var page = (ListingsForm)owner.DiagnosticWorkspace("Listings")!;
        var grid = Descendants(page).OfType<WardGrid>().Single();
        var listings = FixtureListings(1, 7).Concat(FixtureListings(999, 5)).ToArray();
        listings[6] = legit;
        listings[7] = listings[7] with { Listing = listings[7].Listing with { Host = IdentityFixture.Host } };
        page.RefreshRows(listings, null);
        grid.CurrentCell = grid.Rows[6].Cells[0];
        grid.DiagnosticClickCell(0, 6);
        grid.FirstDisplayedScrollingRowIndex = 5;
        if (
            grid.Rows[7].DataBoundItem is not ListingDisplayRow { Hosting.Record.Cheater: true }
            || !Descendants(page)
                .OfType<TextBox>()
                .Any(t =>
                    t.Text.Contains("6 legit · 2 fake")
                    && t.Text.Contains("2 of 3 sessions with fakes")
                    && t.Text.Contains("11m 00s observed")
                    && t.Text.Contains("Peak 4 · Est. joins 3")
                )
        )
            throw new InvalidOperationException("Listing details and pending maps must retain the host warning");
        ((Button)page.Controls.Find("PauseListings", true).Single()).PerformClick();
        await Capture(owner, "host-warning-listings");
        var normal = owner.Size;
        owner.Size = owner.MinimumSize;
        grid.FirstDisplayedScrollingRowIndex = 5;
        await Capture(owner, "host-warning-listings-minimum");
        foreach (DataGridViewColumn column in grid.Columns)
        {
            int visible = grid.GetColumnDisplayRectangle(column.Index, true).Width;
            int header = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, false);
            if (visible != column.Width || column.Width < header)
                throw new InvalidOperationException(
                    $"Minimum listing width: {column.HeaderText} needs {header}px, width {column.Width}px, visible {visible}px"
                );
        }
        ((Button)owner.Controls.Find("MenuAction.Players", true).Single()).PerformClick();
        var players = (PlayersForm)owner.DiagnosticWorkspace("Players")!;
        var tabs = (TabControl)players.Controls.Find("PlayerTabs", true).Single();
        tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().SingleOrDefault(t => t.Text == "Hosts")
            ?? throw new InvalidOperationException(
                "Players must list flagged hosts even without a saved note or a match"
            );
        var hosts = (WardGrid)players.Controls.Find("HostRecords", true).Single();
        if (
            hosts.Rows.Count != 1
            || !Equals(hosts.Rows[0].Cells["BattleTag"].Value, IdentityFixture.Host)
            || !Equals(hosts.Rows[0].Cells["Fake"].Value, 2)
            || !Equals(hosts.Rows[0].Cells["Legit"].Value, 6)
        )
            throw new InvalidOperationException(
                "Hosts must include every classified listing under the original BattleTag"
            );
        hosts.DiagnosticClickCell(0, 0);
        await Capture(owner, "players-hosts-minimum");
        foreach (DataGridViewColumn column in hosts.Columns)
            if (
                hosts.GetColumnDisplayRectangle(column.Index, true).Width != column.Width
                || column.Width < column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.ColumnHeader, false)
            )
                throw new InvalidOperationException(
                    $"The default {column.HeaderText} column must fit at minimum width"
                );
        var totals = (WardText)players.Controls.Find("HostTotals", true).Single();
        if (
            !totals.Text.Contains("Excluded from sessions: 5")
            || WardText.Measure(totals.Runs) > totals.Width
            || players.Controls.Find("HostReason", true).Single().Text != warning
            || !Equals(hosts.Rows[0].Cells["FakeSessions"].Value, "2 / 3")
        )
            throw new InvalidOperationException(
                "Host details must distinguish listings from sessions and show uncredited legit listings"
            );
        var note = (TextBox)players.Controls.Find("PlayerNote", true).Single();
        note.Text = "Private host draft";
        note.SelectionStart = 5;
        var source = hosts.DataSource;
        var scope = (WardComboBox)players.Controls.Find("HostFilter", true).Single();
        scope.Focus();
        scope.DroppedDown = true;
        if (!PointAtListItem(scope, 2))
            throw new InvalidOperationException("Could not highlight All hosts");
        var tie = fixture.Highlighted(IdentityFixture.OfficialSha1, generation: 4);
        owner.ObserveFixtureListings(tie.Highlight.Association!);
        if (!owner.DiagnosticMonitoringView(tie).Card.Contains(warning))
            throw new InvalidOperationException("A solo legit listing cleared the host warning");
        players.RefreshTick();
        if (
            !scope.DroppedDown
            || scope.ChosenIndex != 0
            || !ReferenceEquals(source, hosts.DataSource)
            || !Equals(hosts.CurrentRow?.Cells["Legit"].Value, 7)
        )
            throw new InvalidOperationException("A new listing reset the open filter or the selected host");
        scope.DroppedDown = false;
        await Task.Delay(150);
        var attended = tie.Highlight.Association!;
        owner.ObserveFixtureListings(attended with { Listing = attended.Listing with { Players = 2 } });
        var updated = owner.DiagnosticMonitoringView(tie);
        if (
            !updated.Card.Contains("7 legit · 2 fake")
            || !updated.Card.Contains("2 of 4 sessions with fakes")
            || updated.Card.Contains("Fake listings in ")
            || updated.Card.Contains("Cheater")
            || statusBadge.Controls.Find("DisplayHost", true).OfType<WardText>().Single().HostMark != HostWarning.None
        )
            throw new InvalidOperationException("The selected host warning did not clear on a tie");
        players.RefreshTick();
        if (hosts.Rows.Count != 0 || note.Text != "Private host draft" || note.SelectionStart != 5 || !note.Enabled)
            throw new InvalidOperationException(
                "A cleared warning must leave the flagged list and preserve a private draft"
            );
        await Capture(owner, "players-hosts-cleared");
        scope.SelectedIndex = 1;
        if (hosts.Rows.Count != 1 || !Equals(hosts.Rows[0].Cells["Legit"].Value, 7))
            throw new InvalidOperationException("A previously flagged host must still appear under any fake listing");
        ((CheckBox)players.Controls.Find("PlayerAvoid", true).Single()).Checked = true;
        players.Save();
        int generation = 20;
        void Sample(string name, string outcomes)
        {
            foreach (char outcome in outcomes)
            {
                var item = fixture
                    .Highlighted(
                        outcome == 'F' ? IdentityFixture.OtherSha1 : IdentityFixture.OfficialSha1,
                        generation: generation++,
                        host: name
                    )
                    .Highlight.Association!;
                owner.ObserveFixtureListings(
                    item with
                    {
                        Listing = item.Listing with
                        {
                            FirstSeenUtc = item.Listing.FirstSeenUtc.AddMinutes(-11 * generation),
                            Players = 3,
                        },
                    }
                );
            }
        }
        Sample("SampleMoss#6132", "F");
        Sample("SampleSage#3410", "FFFLF");
        Sample("SampleRain#4649", "LLLL");
        Sample("SampleOak#5108", "FLFFLLLL");
        owner.DiagnosticMonitoringView(tie);
        players.RefreshTick();
        if (
            hosts.Rows.Count != 4
            || !Equals(hosts.CurrentRow?.Cells["BattleTag"].Value, IdentityFixture.Host)
            || !ControlHelp.GridDetailFor(hosts, hosts.CurrentRow!.Index, 0).Contains("Avoid")
        )
            throw new InvalidOperationException(
                "New hosts must preserve the selected account and its separate Avoid flag"
            );
        scope.SelectedIndex = 0;
        if (
            scope.Text != "Repeated fake listings"
            || hosts.Rows.Count != 2
            || !Equals(hosts.Rows[0].Cells["Fake"].Value, 4)
            || !Equals(hosts.Rows[1].Cells["Recent"].Value, "3 / 5")
            || !ControlHelp.GridDetailFor(hosts, 0, 0).Contains("Fake listings in 4 of 5 sessions")
            || !ControlHelp.GridDetailFor(hosts, 1, 0).Contains("Fake listings in 3 of the last 5 sessions")
        )
            throw new InvalidOperationException("Overall and recent warnings belong in descending fake session order");
        if (
            new HostSummary(new(2, 4, 6, 4, 3), false).Reason
            != "Fake listings in 4 of 6 sessions, including 3 of the last 5"
        )
            throw new InvalidOperationException(
                "A host warning must explain both the full and recent counts when they differ."
            );
        owner.Size = normal;
        hosts.DiagnosticClickCell(0, 1);
        await Capture(owner, "players-hosts");
        scope.SelectedIndex = 2;
        var sort = (WardComboBox)players.Controls.Find("HostOrder", true).Single();
        sort.SelectedIndex = 3;
        if (hosts.Rows.Count != 5 || !Equals(hosts.Rows[0].Cells["BattleTag"].Value, IdentityFixture.Host))
            throw new InvalidOperationException(
                "All hosts must include legit-only listings and support sorting by newest listing"
            );
        hosts.DiagnosticClickCell(0, 0);
        await Capture(owner, "players-hosts-all");
        players.ActiveSearch.Text = "moss#6132";
        if (hosts.Rows.Count != 1 || !Equals(hosts.Rows[0].Cells["Fake"].Value, 1) || note.Text != "Private host draft")
            throw new InvalidOperationException(
                "Search must keep namesakes distinct and the private note bound to the edited host"
            );
    }

    static async Task CheckBrowserRefresh(Form game, string state)
    {
        var fixture = WriteIdentityFixture(state, cheat: true);
        BattleTag.TryParse(IdentityFixture.Host, out var host);
        new PlayerNotesStore(Path.Combine(state, "players.json")).Save(host!, "", true, null);
        using var owner = new MainForm(true, state, false);
        // The refresh sequence starts with the publisher's current release.
        // Keep the bundled newer betas out of this simulated single-release feed.
        owner.DiagnosticUseFixturePublisher();
        var pending = fixture.Highlighted("");
        var row = pending.Highlight.Selection!.Listing;
        var gap = new ListingAssociation(row, AssociationStatus.Missing, null, "fixture", null);
        var item = fixture.Highlighted(IdentityFixture.OfficialSha1).Highlight.Association!;
        int reads = 0;
        GameListing? departed = null;
        bool removed = false;
        bool away = false;
        float center = 70;
        Task<LobbyViewportSnapshot?> Read(int pid, CancellationToken token)
        {
            reads++;
            var view = new LobbyViewport(
                game.Width,
                game.Height,
                50,
                row.Id,
                removed ? [] : [new(away ? row.Id + 1 : row.Id, row.Name, row.MapName, 119, 724, center)]
            );
            var live = new Dictionary<int, ListingAssociation>();
            if (departed == null && !removed && !away)
                live.Add(row.Id, item);
            return Task.FromResult<LobbyViewportSnapshot?>(
                new(view, live, 1, 1)
                {
                    Departed = departed == null ? null : new Dictionary<int, GameListing> { [row.Id] = departed },
                }
            );
        }
        var trace = new OverlayTimings(state);
        using var strip = new LobbyVerdictOverlay(Read, (_, _, _) => true, owner.LobbyMark, _ => new(game.Bounds))
        {
            Timings = trace,
        };
        strip.Track(game.Handle, Environment.ProcessId, LobbyRowPlacement.BeforeGameName);
        async Task Expect(WardIcon icon)
        {
            int before = reads;
            await WaitFor(() => reads > before, "No listing refresh");
            if (strip.Drawn.Single().Mark.Icon != icon)
                throw new InvalidOperationException(
                    $"Expected {icon} on listing refresh, saw {strip.Drawn.Single().Mark.Label}"
                );
        }
        await Expect(WardIcon.Check);
        if (strip.DisplayedFrame!.Width < 2 * strip.Drawn.Single().Box.Width)
            throw new InvalidOperationException("An avoided host needs a second icon beside the trusted map");
        var green = strip.DisplayedFrame;
        item = gap;
        owner.DiagnosticMonitoringView(pending);
        await Expect(WardIcon.Check);
        if (strip.DisplayedFrame != green)
            throw new InvalidOperationException("A waiting highlight repainted the verified row");
        // Only the highlight saw the next digest. Moving off it must keep
        // the proven red cross through a blank row refresh.
        owner.DiagnosticMonitoringView(fixture.Highlighted(IdentityFixture.OtherSha1));
        await Expect(WardIcon.Cross);
        var red = strip.DisplayedFrame;
        owner.DiagnosticMonitoringView(pending with { Highlight = new(null, null, "", true) });
        await Expect(WardIcon.Cross);
        if (strip.DisplayedFrame != red)
            throw new InvalidOperationException("Leaving the highlight repainted the known-cheat row");
        away = true;
        await Expect(WardIcon.Question);
        away = false;
        await Expect(WardIcon.Cross);
        away = true;
        await Expect(WardIcon.Question);
        away = false;
        item = gap with { Listing = row with { Generation = row.Generation + 1 } };
        await Expect(WardIcon.Question);
        item = gap;
        await Expect(WardIcon.Question);
        item = fixture.Highlighted(IdentityFixture.OtherSha1).Highlight.Association!;
        await Expect(WardIcon.Cross);
        away = true;
        await Expect(WardIcon.Question);
        await Task.Delay(1100);
        away = false;
        item = gap;
        await Expect(WardIcon.Question);
        item = fixture.Highlighted(IdentityFixture.OtherSha1).Highlight.Association!;
        await Expect(WardIcon.Cross);
        item = gap with { Status = AssociationStatus.Ambiguous };
        await Expect(WardIcon.Warning);
        item = gap;
        await Expect(WardIcon.Question);
        foreach (
            var (digest, icon) in new[]
            {
                (IdentityFixture.OfficialSha1, WardIcon.Check),
                (IdentityFixture.OtherSha1, WardIcon.Cross),
            }
        )
        {
            item = fixture.Highlighted(digest).Highlight.Association!;
            await Expect(icon);
            var frame = strip.DisplayedFrame;
            departed = item.Listing with { LastSeenUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
            await Expect(icon);
            await Expect(icon);
            if (strip.DisplayedFrame != frame)
                throw new InvalidOperationException("A closing row repainted its last frame");
            removed = true;
            await WaitFor(() => !strip.Visible && strip.Drawn.Count == 0, "A departed game left a ghost icon");
            removed = false;
            await Expect(WardIcon.Question); // Same text and ID after a gap cannot resurrect the mark.
            departed = null;
        }
        await Expect(WardIcon.Cross);
        departed = item.Listing with { Generation = item.Listing.Generation + 1 };
        await Expect(WardIcon.Question);
        departed = null;
        await Expect(WardIcon.Cross);
        departed = item.Listing;
        var beforeMove = strip.Drawn.Single().Box;
        center += 50;
        await Expect(WardIcon.Cross);
        if (strip.Drawn.Single().Box.Top != beforeMove.Top + 50)
            throw new InvalidOperationException("A closing game's icon did not follow its measured row");
        departed = item.Listing with { Host = "different host" };
        await Expect(WardIcon.Question);
        if (strip.Drawn.Single().Mark.Host != HostWarning.None)
            throw new InvalidOperationException("A replaced host inherited the Avoid mark");
        await trace.Complete();
        var log = File.ReadAllText(Path.Combine(state, "overlay-timings.log"));
        if (!log.Contains("ListMove") || !log.Contains("ListFrame") || log.Contains(IdentityFixture.Host))
            throw new InvalidOperationException("Expected anonymous scroll and verdict timings");
    }

    static async Task ExerciseCreateGameViewport(string state, Action<Bitmap, string>? save)
    {
        var source = WriteCreateGameFixture(state);
        string folder = Path.Combine(state, "Maps", "Copy 1");
        var release = source with { Folder = folder, Index = 1, Listed = 3 };
        var modified = release with { FileName = "Crossing~1.w3x", Index = 2 };
        string copy = Path.Combine(folder, modified.FileName);
        File.Copy(Path.Combine(source.Folder, source.FileName), copy);
        using var owner = new MainForm(true, state, false);
        using var table = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            Bounds = new(50, 70, 520, 190),
            BackColor = AppTheme.Surface,
        };
        table.Show();
        SelectedLocalMap[] files = [release, modified];
        Task<LobbyViewportSnapshot?> Read(int pid, CancellationToken token)
        {
            var rows = files
                .Select(
                    (f, i) =>
                        new LobbyViewportRow(f.Index, null, null, 66, 500, 92 + 50 * i)
                        {
                            LocalFile = f,
                            IconSpace = 15,
                        }
                )
                .ToArray();
            return Task.FromResult<LobbyViewportSnapshot?>(
                new(
                    new(520, 190, 48, files[^1].Index, rows) { CreateGame = true },
                    new Dictionary<int, ListingAssociation>(),
                    1,
                    1
                )
            );
        }
        nint foreground = table.Handle;
        using var overlay = new LobbyVerdictOverlay(
            Read,
            (_, _, _) => true,
            (_, _) => throw new InvalidOperationException("Unexpected lobby lookup"),
            game => LobbyRowSurface.Locate(game, foreground == table.Handle ? game : 0, foreground),
            owner.CreateGameMarks
        );
        async Task WaitFor(params WardIcon[] icons)
        {
            for (int i = 0; i < 200; i++)
            {
                if (overlay.Drawn.Select(g => g.Mark.Icon).SequenceEqual(icons))
                    return;
                await Task.Delay(25);
            }
            throw new InvalidOperationException(
                "Create Game row verdicts: " + string.Join(", ", overlay.Drawn.Select(g => g.Mark.Label))
            );
        }
        void Capture(string name)
        {
            if (save == null)
                return;
            using var bitmap = new Bitmap(table.Width, table.Height);
            using var g = Graphics.FromImage(bitmap);
            g.Clear(table.BackColor);
            TextRenderer.DrawText(g, "Create Game", AppTheme.Strong, new Point(16, 12), AppTheme.Ink);
            TextRenderer.DrawText(g, "↑   Parent folder", table.Font, new Point(20, 42), AppTheme.Muted);
            for (int i = 0; i < files.Length; i++)
            {
                int y = 92 + 50 * i;
                g.DrawRectangle(Pens.DimGray, 9, y - 22, 500, 44);
                TextRenderer.DrawText(g, "8", table.Font, new Point(32, y - 9), AppTheme.Muted);
                TextRenderer.DrawText(g, "Sample Crossing", table.Font, new Point(77, y - 9), AppTheme.Ink);
            }
            g.DrawImageUnscaled(overlay.DisplayedFrame!, overlay.Left - table.Left, overlay.Top - table.Top);
            save(bitmap, name);
        }
        owner.ShowPickerFixture(table, overlay);
        await WaitFor(WardIcon.Check, WardIcon.Cross);
        if (overlay.Drawn.Any(g => !g.Mark.Filled || g.Box.Width != 15))
            throw new InvalidOperationException("Local file or name-gap geometry lost");
        Capture("create-game-row-verdicts-before-name");
        using (
            var other = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Bounds = new(table.Right + 24, table.Top, 200, 140),
            }
        )
        {
            other.Show();
            foreground = other.Handle;
            overlay.ForegroundChanged(owner.FixtureOverlayWindow(foreground, 0));
            other.Location = new(table.Left + 40, table.Top + 60);
            await Program.WaitFor(
                () => Between(other, overlay, table),
                "Create Game marks appeared above a covering window"
            );
            files = [modified with { Index = 0, Listed = 1 }];
            await WaitFor(WardIcon.Cross);
            if (!Between(other, overlay, table))
                throw new InvalidOperationException("Picker update jumped above the other app");
            foreground = table.Handle;
        }
        overlay.Track(table.Handle, Environment.ProcessId, LobbyRowPlacement.AfterPing);
        files = [modified, release];
        await WaitFor(WardIcon.Cross, WardIcon.Check);
        if (overlay.Drawn.Any(g => g.Box.Left < table.Left + 450))
            throw new InvalidOperationException("Missing trailing picker icons");
        Capture("create-game-row-verdicts-right");
        File.Copy(Path.Combine(folder, release.FileName), copy, true);
        await WaitFor(WardIcon.Check, WardIcon.Check);
        overlay.Track(0, 0, LobbyRowPlacement.Off);
    }
}

internal sealed partial class MainForm
{
    // All preview windows have the same PID. Supply the simulated foreground
    // classification, then use the real HWNDs and Windows stacking order.
    internal nint FixtureOverlayWindow(nint foreground, nint focused, JoinedLobbyOverlay? room = null)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Requires an isolated preview");
        observedGamePid = Environment.ProcessId;
        roomOverlay = room;
        try
        {
            return LobbyOverlayWindow(foreground, focused);
        }
        finally
        {
            roomOverlay = null;
        }
    }

    internal void ObserveFixtureListings(params ListingAssociation[] rows)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Requires an isolated preview");
        hostHistory.Collect(rows, DateTimeOffset.UtcNow);
    }

    internal void ShowPickerFixture(Form game, LobbyVerdictOverlay rows)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Requires an isolated preview");
        observedGamePid = Environment.ProcessId;
        lobbyOverlay = rows;
        try
        {
            var view = new MenuActivityView(
                new(MenuPhase.Browser),
                new(null, null, "", false) { CreateGameOpen = true },
                true,
                1,
                1
            );
            RefreshLobbyDisplays(view, new("Create Game", "", "", "#697C95", false), null, game.Handle);
        }
        finally
        {
            lobbyOverlay = null;
        }
    }

    internal async Task CheckLobbyDisplayOverlap(
        Form game,
        LobbyVerdictOverlay rows,
        ListingAssociation item,
        Action<Func<nint, Rectangle>> useClient,
        Func<int> reads,
        Action captureRefocus,
        Action<Form, Form> capture
    )
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Requires an isolated preview");
        using var window = new StatusDisplayForm();
        using var players = new GameHudForm(
            new(Path.Combine(state, "players.json")),
            Screen.PrimaryScreen!.WorkingArea
        );
        var card = new SelectedLobbyDisplay("Evening lobby", "Review", "", "#cf863a", true)
        {
            Browsing = true,
            MapName = item.Listing.MapName,
            Category = MapDisplayCategory.ReviewRequired,
            HostName = Program.IdentityFixture.Host,
            Hosting = new(new(4, 3, 7, 3, 3), false),
        };
        var view = new MenuActivityView(
            new(MenuPhase.Browser),
            new(new(item.Listing, DateTimeOffset.UtcNow), item, "", true),
            true,
            1,
            1
        );
        var problems = new List<string>();
        badge = window;
        lobbyOverlay = rows;
        observedGamePid = hudGamePid = Environment.ProcessId;
        hudGameWindow = game.Handle;
        settings.MonitoringEnabled = true;
        settings.Presentation.LobbyRows = LobbyRowPlacement.BeforeGameName;
        window.Configure(settings.Presentation);
        window.Render(card);
        nint foreground = game.Handle;
        useClient(handle => RowSurface(handle, foreground).Bounds);
        try
        {
            foreach (var mode in new[] { BadgeMode.Brief, BadgeMode.WhileBrowsing, BadgeMode.Never })
            {
                settings.Presentation.BadgeMode = mode;
                RefreshLobbyDisplays(view, card, "fixture", game.Handle);
                if (mode == BadgeMode.Brief)
                    await Task.Delay(700);
                if (window.Visible != (mode != BadgeMode.Never) || !rows.Visible)
                    problems.Add($"selected row with badge mode {mode}");
            }
            hud = players;
            players.Render(card, [], MenuPhase.Browser);
            players.Show();
            foreach (bool cardInsideHud in new[] { false, true })
            {
                settings.Presentation.HudShowsCard = cardInsideHud;
                players.SetShowsCard(cardInsideHud);
                players.Render(card, [], MenuPhase.Browser);
                foreach (nint focus in new[] { game.Handle, players.Handle })
                {
                    foreground = focus;
                    rows.ForegroundChanged(LobbyGameWindow(focus));
                    RefreshLobbyDisplays(view, card, "fixture", focus);
                    if (focus == players.Handle)
                    {
                        int before = reads();
                        await Task.Delay(700);
                        if (reads() <= before)
                            problems.Add("polling stopped while the HUD had focus");
                    }
                    if (
                        !rows.Visible
                        || window.Visible == cardInsideHud
                        || RowSurface(game.Handle, focus).Bounds != game.RectangleToScreen(game.ClientRectangle)
                    )
                        problems.Add($"HUD card {cardInsideHud}, focus on {(focus == game.Handle ? "game" : "HUD")}");
                    else if (focus == players.Handle)
                    {
                        if (cardInsideHud)
                        {
                            var panel = (CurrentMapCard)players.Controls.Find("CurrentMapCard", true).Single();
                            var host = panel.Controls.Find("Host", true).OfType<StatusFact>().Single();
                            if (
                                !host.Visible
                                || host.HostMark != HostWarning.Cheater
                                || panel.Height < panel.ContentHeight + panel.Padding.Vertical
                            )
                                problems.Add(
                                    $"host warning missing or clipped on the HUD card ({panel.Height}px high, needs {panel.ContentHeight + panel.Padding.Vertical}px)"
                                );
                        }
                        capture(window, players);
                    }
                }
            }
            rows.ForegroundChanged(LobbyGameWindow(0));
            RefreshLobbyDisplays(view, card, "fixture", players.Handle);
            if (rows.Visible || !RowSurface(game.Handle, players.Handle).Bounds.IsEmpty)
                problems.Add("HUD over another application");
            hud = null;
            foreground = game.Handle;
            // Drive the actual foreground handler with a synthetic source and
            // no dashboard tick. A queued resume must resample both focus and phase.
            _ = Handle;
            using var guard = hudFocus = new HudForegroundGuard(() => foreground, OnHudForeground);
            previewMenuView = view;
            int beforeReturn = reads();
            guard.Refresh();
            if (!overlayResumePosted || reads() != beforeReturn)
                problems.Add("refocus must post the read outside the foreground handler");
            foreground = 0;
            await InvokeAsync(() => { });
            if (rows.Visible || reads() != beforeReturn || overlayResumePosted)
                problems.Add("queued refocus after switching away");
            guard.Refresh();
            foreground = game.Handle;
            guard.Refresh();
            previewMenuView = view with { Menu = new(MenuPhase.Loading) };
            await InvokeAsync(() => { });
            if (rows.Visible || reads() != beforeReturn)
                problems.Add("queued refocus after leaving the list");
            previewMenuView = view;
            // Three quick transitions must defer work until the guard settles.
            foreground = 0;
            guard.Refresh();
            foreground = game.Handle;
            guard.Refresh();
            if (!guard.Settling || overlayResumePosted)
                problems.Add("overlay resumed during rapid focus changes");
            for (int i = 0; i < 100 && !rows.Visible; i++)
                await Task.Delay(20);
            if (!rows.Visible || reads() <= beforeReturn)
                problems.Add("no overlay after focus settled without a dashboard tick");
            foreground = 0;
            guard.Refresh();
            beforeReturn = reads();
            foreground = game.Handle;
            guard.Refresh();
            guard.Refresh();
            await InvokeAsync(() => { });
            if (!rows.Visible || reads() != beforeReturn + 1)
                problems.Add("ordinary return did not restart once before the next dashboard tick");
            else
                captureRefocus();
            settings.Presentation.BadgeMode = BadgeMode.WhileBrowsing;
            RefreshLobbyDisplays(view, card, "fixture", game.Handle);
            if (!rows.Visible || !window.Visible)
                problems.Add("returning to Warcraft after closing the HUD");
            if (problems.Count != 0)
                throw new InvalidOperationException("Lobby display regressions: " + string.Join(", ", problems));
        }
        finally
        {
            hudFocus = null;
            previewMenuView = null;
            hud = null;
            lobbyOverlay = null;
            badge = null;
        }
    }
}
