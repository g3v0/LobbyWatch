using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    // Run the actual layered windows on the hidden desktop. Supply synthetic
    // client origins and renderer units independently of the desktop's DPI.
    static async Task CheckOverlayScales(
        nint target,
        string state,
        Dictionary<int, ListingAssociation> listings,
        Action<Bitmap, string>? save
    )
    {
        Size[] screens =
        [
            new(1280, 720),
            new(1366, 768),
            new(1280, 960),
            new(1920, 1080),
            new(1920, 1200),
            new(2560, 1440),
            new(3440, 1440),
            new(3840, 2160),
        ];
        int[] densities = [96, 120, 144, 192];
        var notes = new PlayerNotesStore(Path.Combine(state, "scale-notes.json"));
        LobbyPlayer Player(int slot, string name)
        {
            BattleTag.TryParse(name, out var tag);
            return new(slot, slot + 1, slot / 8, name, tag, false, false, "", "");
        }
        var rated = Player(0, "SampleOak#3021");
        var blank = Player(8, "SamplePine#3022");
        var tag = rated.Identity!;
        const string sampleNote = "Left two games early at 0:42";
        notes.SaveWithRating(tag, sampleNote, false, 4, null);
        var history = new MatchHistoryStore(Path.Combine(state, "scale-games.json"));
        AddHudFixtureMatch(history, [rated, Player(9, "SampleFir#3023")]);
        var key = new MenuObserver.RoomKey(Environment.ProcessId, 1, 1, 1);
        var selection = new SelectionObservation(
            100,
            "Sample",
            "Sample.w3x",
            IdentityFixture.Host,
            DateTimeOffset.UtcNow
        );
        var header = new JoinedLobbyOverlay.Mark("Official (Verified)", WardIcon.Shield, AppTheme.Good);
        var marks = new Dictionary<int, LobbyRowMark>
        {
            [100] = new(WardIcon.Check, "Trusted", AppTheme.Good, true) { Host = HostWarning.Avoid },
            [101] = new(WardIcon.Warning, "Review", AppTheme.Warning, false) { Host = HostWarning.Cheater },
            [102] = new(WardIcon.Cross, "Cheat", AppTheme.Danger, true)
            {
                Host = HostWarning.Cheater | HostWarning.Avoid,
            },
            [103] = new(WardIcon.Question, "Unknown", AppTheme.Muted, false),
        };
        using var sheet = new Bitmap(1040, 45 + 86 * screens.Length);
        using var pen = Graphics.FromImage(sheet);
        pen.Clear(AppTheme.Canvas);
        void Label(string text, int x, int y) =>
            TextRenderer.DrawText(pen, text, AppTheme.Strong, new Point(x, y), AppTheme.Ink);
        Label("Client / scale", 12, 12);
        Label("List", 225, 12);
        Label("Host", 323, 12);
        Label("File", 389, 12);
        Label("Player", 456, 12);
        Label("Record", 577, 12);
        Label("Add", 690, 12);
        Label("Lobby", 776, 12);
        var errors = new HashSet<string>();
        using var badge = new StatusDisplayForm();
        using var hud = new GameHudForm(notes, new(0, 0, 1280, 720), history, showsCard: true);
        var card = BadgeScenes()["official-verified"] with { Hosting = new(new(1, 2, 3, 2, 2), true) };
        badge.Render(card);
        PreviewHandles(badge);
        LobbyPlayer[] roster =
        [
            rated,
            Player(1, "SampleAsh#3023"),
            Player(2, "SampleElm#3024"),
            Player(3, "SampleYew#3025"),
            blank,
            Player(9, "SampleFir#3026"),
            Player(10, "SampleBeech#3027"),
            Player(11, "SampleMaple#3028"),
        ];
        hud.Render(card, roster.Select((p, i) => p with { ColorIndex = i }).ToArray(), legion: true);
        hud.Show();
        for (int i = 0; i < screens.Length; i++)
            foreach (int dpi in densities)
            {
                Size size = screens[i];
                float scale = dpi / 96f;
                // Include left and upper monitors. A width-independent vertical
                // scale lets the side pane move with 4:3, 16:10 and ultrawide.
                var client = new Rectangle(
                    i % 2 == 0 ? -size.Width : 37,
                    i % 3 == 0 ? -size.Height : 19,
                    size.Width,
                    size.Height
                );
                float w = size.Width / scale,
                    h = size.Height / scale;
                float unit = h / 1080;
                float U(float value) => value * unit;
                int Px(float value) => (int)Math.Round(value * size.Height / 1080);
                string mode = $"{size.Width}×{size.Height} at {dpi * 100 / 96}%";
                void Check(bool ok, string what)
                {
                    if (!ok)
                        errors.Add($"{mode} {what}");
                }
                int y = 80 + i * 86;
                bool sample = dpi == densities[i % densities.Length];
                if (sample)
                    Label(mode, 12, y - 9);
                void Copy(Bitmap image, Rectangle source, int x)
                {
                    Check(new Rectangle(Point.Empty, image.Size).Contains(source), "clipped frame");
                    if (sample)
                        pen.DrawImage(
                            image,
                            new Rectangle(x, y - source.Height / 2, source.Width, source.Height),
                            source,
                            GraphicsUnit.Pixel
                        );
                }

                var rows = marks
                    .Keys.Select(id => new LobbyViewportRow(
                        id,
                        "Sample",
                        "Map",
                        U(252),
                        w - U(560),
                        U(285 + 50 * (id - 100))
                    ))
                    .ToArray();
                var picker = rows.Select(r =>
                        r with
                        {
                            LocalFile = new("Sample", "File.w3x", r.Id, 104),
                            IconSpace = U(15),
                        }
                    )
                    .ToArray();
                var pane = new RectangleF(w - U(483), U(530), U(420), U(130));
                foreach (bool files in new[] { false, true })
                foreach (var placement in new[] { LobbyRowPlacement.BeforeGameName, LobbyRowPlacement.AfterPing })
                {
                    bool before = placement == LobbyRowPlacement.BeforeGameName;
                    float margin = U(before ? 30 : 64);
                    var value = new RectangleF(pane.Right - margin - U(135), U(540), U(135), U(16));
                    var view = new LobbyViewport(w, h, U(50), 100, files ? picker : rows)
                    {
                        CreateGame = files,
                        HostField = files ? null : new(selection, value, pane),
                    };
                    using var overlay = new LobbyVerdictOverlay(
                        (_, _) => Task.FromResult<LobbyViewportSnapshot?>(new(view, listings, 1, 1)),
                        (_, _, _) => true,
                        (a, _) => marks[a.Listing.Id],
                        _ => new(client),
                        _ => marks.ToDictionary(pair => pair.Key, pair => pair.Value with { Host = HostWarning.None }),
                        _ => before ? HostWarning.Cheater : HostWarning.Avoid
                    );
                    overlay.Track(target, key.Pid, placement);
                    string where = (files ? "picker " : "browser ") + placement;
                    Check(overlay.Visible && overlay.Drawn.Count == 4, where + " missing rows");
                    var occupied = new List<Rectangle>();
                    foreach (var glyph in overlay.Drawn)
                    {
                        var box = glyph.Box;
                        var row = view.Rows[glyph.Id - 100];
                        float expected = before ? row.NameLeft * scale : row.PingRight * scale - box.Width;
                        var both = glyph.Mark.Bounds(box);
                        Check(
                            client.Contains(both)
                                && Math.Abs(box.Left + box.Width / 2f - client.Left - expected) <= 1
                                && Math.Abs(box.Top + box.Height / 2f - client.Top - row.CenterY * scale) <= 1
                                && !occupied.Any(both.IntersectsWith),
                            where + " misaligned or overlapping icons"
                        );
                        occupied.Add(both);
                        Check(
                            Math.Abs(box.Width - Px(files && before ? 15 : 19.5f)) <= 1 && box.Width == box.Height,
                            where + " size"
                        );
                        var host = glyph.Mark.HostBox(box);
                        Check(
                            files
                                ? host.IsEmpty && (!before || box.Width <= row.IconSpace * scale)
                                : glyph.Mark.Host == marks[glyph.Id].Host && (host.IsEmpty || host.Right < box.Left),
                            where + " host or file gap"
                        );
                        var image = overlay.DisplayedFrame!;
                        both.Offset(-overlay.Left, -overlay.Top);
                        if (before && glyph.Id == 101)
                            Copy(image, both, files ? 389 : 216);
                        // An outline must fit inside the advertised box, especially
                        // in the narrow space between the file medal and its title.
                        int right = box.Right - overlay.Left,
                            center = both.Top + both.Height / 2;
                        Check(
                            image.GetPixel(right - box.Width / 2, center).A > 0
                                && image.GetPixel(right, center).A == 0
                                && image.GetPixel(right + 1, center).A == 0,
                            where + " missing ink or spill beyond the icon"
                        );
                    }
                    var hostPane = overlay.HostPane;
                    Check(hostPane.Visible != files, where + " host pane visibility");
                    if (hostPane.Visible)
                    {
                        var host = hostPane.Bounds;
                        Check(
                            host.Left - client.Left > value.Right * scale
                                && host.Right - client.Left < pane.Right * scale
                                && Math.Abs(host.Top + host.Height / 2f - client.Top - Px(548)) <= 1
                                && Math.Abs(host.Height - Px(16)) <= 1,
                            where + " selected host placement"
                        );
                        if (before)
                            Copy(hostPane.Frame!, new(Point.Empty, host.Size), 323);
                    }
                }

                var field = new RoomPlayerField(0, rated.Name, new(U(110), U(300), U(370), U(30)), U(210), U(70));
                var tight = new RoomPlayerField(
                    8,
                    blank.Name,
                    new(U(825), U(300), U(300), U(30)),
                    U(1124),
                    U(790),
                    U(730)
                );
                var room = new RoomViewport(new(w, h), "Sample", new(U(30), U(90), U(530), U(34)), [field, tight])
                {
                    BesideGameName = new(U(200), U(124), U(i % 2 == 0 ? 345 : 5), U(24)),
                };
                using var joined = new JoinedLobbyOverlay(
                    (_, _) => Task.FromResult<RoomViewport?>(room),
                    _ => key,
                    _ => new(client),
                    _ => { },
                    _ => { }
                );
                joined.RecordHover.Pointer = () => new(int.MinValue, int.MinValue);
                joined.Track(target, key, [rated, blank], default, notes, header, history.Snapshot);
                foreach (var id in new[] { "verdict", tag.Key, "record:" + tag.Key, blank.Identity!.Key })
                {
                    if (!joined.Chips.TryGetValue(id, out var chip))
                    {
                        Check(false, "missing " + (id.StartsWith("record:") ? "record" : id));
                        continue;
                    }
                    var box = chip.Bounds;
                    Check(
                        chip.Visible
                            && client.Contains(box)
                            && !joined.Chips.Values.Any(c => c != chip && c.Bounds.IntersectsWith(box)),
                        "clipped or overlapping room marks"
                    );
                    Check(
                        chip.Frame?.Size == box.Size
                            && chip.Content != null
                            && (
                                id == "verdict" ? chip.Content == header
                                : id == tag.Key ? chip.Content is { Icon: WardIcon.Note, Text: "4★" }
                                : id == blank.Identity.Key ? chip.Content.Icon == WardIcon.Add
                                : chip.Content.RecordOnly && box.Height >= 14
                            ),
                        "incorrect room glyph or frame size"
                    );
                    box.Offset(-client.Left, -client.Top);
                    var allowed =
                        id == "verdict" ? (i % 2 == 0 ? room.BesideGameName : room.HeaderSpace)
                        : id == blank.Identity.Key
                            ? RectangleF.FromLTRB(
                                tight.GutterLeft,
                                tight.NameField.Top,
                                tight.RowLeft,
                                tight.NameField.Bottom
                            )
                        : RectangleF.FromLTRB(
                            field.TextRight,
                            field.NameField.Top,
                            field.NameField.Right,
                            field.NameField.Bottom
                        );
                    var bounds = Rectangle.Round(
                        new RectangleF(
                            allowed.X * scale,
                            allowed.Y * scale,
                            allowed.Width * scale,
                            allowed.Height * scale
                        )
                    );
                    bounds.Inflate(1, 1);
                    Check(bounds.Contains(box), "room mark outside its available space");
                    Copy(
                        chip.Frame!,
                        new(Point.Empty, box.Size),
                        id == "verdict" ? 750
                            : id == tag.Key ? 450
                            : id == blank.Identity.Key ? 692
                            : 565
                    );
                }
                // Project the available desktop into the runner's WinForms units.
                // At 200%, a 1280x720 display has room for only 640x360 at 96 DPI.
                float ratio = hud.DeviceDpi / (float)dpi;
                var work = Rectangle.Round(
                    new RectangleF(client.X * ratio, client.Y * ratio, size.Width * ratio, size.Height * ratio)
                );
                hud.SetWorkArea(work);
                var panel = (CurrentMapCard)hud.Controls.Find("CurrentMapCard", true).Single();
                var fact = panel.Controls.Find("Host", true).OfType<StatusFact>().Single();
                Check(work.Contains(hud.Bounds), $"HUD {hud.Bounds} outside {work}");
                var area = hud.RectangleToClient(fact.RectangleToScreen(fact.ClientRectangle));
                Check(
                    fact.Visible
                        && fact.HostMark == card.Hosting.Warning
                        && fact.Width > fact.TextInset
                        && hud.ClientRectangle.Contains(area),
                    $"host {area} clipped in {hud.ClientRectangle} with card {panel.Bounds}, context {fact.Parent!.Bounds}"
                );
                var close = hud.Controls.Find("HudClose", true).Single();
                Check(
                    hud.ClientRectangle.Contains(hud.RectangleToClient(close.RectangleToScreen(close.ClientRectangle))),
                    "HUD close button clipped"
                );
                var tips = (WardButton)hud.Controls.Find("HudGuideToggle", true).Single();
                var legend = (Label)hud.Controls.Find("HudGuide", true).Single();
                Check(
                    tips.Visible
                        && tips.CanShowText(tips.Text, tips.Width)
                        && tips.Right <= close.Left
                        && (
                            work.Height <= hud.LogicalToDeviceUnits(420)
                                ? !legend.Visible && tips.Text == "Show tips"
                                : legend.Visible
                                    && legend.Height >= legend.PreferredHeight
                                    && hud.ClientRectangle.Contains(
                                        hud.RectangleToClient(legend.RectangleToScreen(legend.ClientRectangle))
                                    )
                        ),
                    $"HUD tips incorrect at {work.Size}"
                );
                var grid = (WardGrid)hud.Controls.Find("HudPlayers", true).Single();
                foreach (var column in new[] { "Rating", "Avoid", "Note" })
                {
                    var cell = grid.GetCellDisplayRectangle(grid.Columns[column]!.Index, 0, true);
                    Check(
                        cell.Width >= grid.Columns[column]!.MinimumWidth && cell.Right <= grid.ClientSize.Width,
                        $"HUD {column} clipped at {work.Size}: {cell}"
                    );
                }
                Check(
                    grid.DisplayedRowCount(false) >= 5,
                    $"only {grid.DisplayedRowCount(false)} full HUD rows in {grid.ClientSize} at {work.Size}"
                );
                Check(
                    grid.Columns["Team"]!.Visible
                        && grid.Rows[0].Cells["Team"].Value?.ToString() == "West"
                        && grid.Rows[4].Cells["Team"].Value?.ToString() == "East",
                    $"team side missing at {work.Size}"
                );
                Check(
                    grid.Columns["WinRate"]!.Visible == (grid.Columns["Record"]!.HeaderText == "W / L / D"),
                    $"record header must match the visible columns at {work.Size}"
                );
                if (work.Width == hud.LogicalToDeviceUnits(640))
                {
                    var note = grid.Rows[0].Cells["Note"];
                    var style = note.InheritedStyle;
                    int prefix =
                        TextRenderer.MeasureText("Left two games…", style.Font).Width + style.Padding.Horizontal + 4;
                    Check(
                        note.Size.Width >= prefix
                            && note.Size.Width >= hud.LogicalToDeviceUnits(132)
                            && ControlHelp.GridDetailFor(grid, 0, note.ColumnIndex).Contains(sampleNote),
                        $"compact notes need room for the opening words and access to the full value ({note.Size.Width}px)"
                    );
                    Check(
                        grid.Columns["Record"]!.Visible
                            && grid.Rows[0].Cells["Record"].FormattedValue?.ToString() == "1-0-0\n100%",
                        "compact records must retain the win rate"
                    );
                }
                if (work.Height <= hud.LogicalToDeviceUnits(420))
                    Check(
                        grid.DisplayedRowCount(false) == grid.DisplayedRowCount(true)
                            && (
                                grid.DisplayedRowCount(false) == 8
                                || grid.Controls.OfType<VScrollBar>().Any(bar => bar.Visible)
                            ),
                        $"partial HUD row or missing scrollbar at {work.Size}"
                    );
                if (size.Height == 720 && dpi == 192 && save != null)
                {
                    // PrintWindow cannot reliably composite a grid outside the
                    // hidden desktop. Retain the tested size at a visible origin.
                    hud.SetWorkArea(new(Point.Empty, work.Size));
                    await Task.Delay(200);
                    hud.Refresh();
                    using var picture = new Bitmap(hud.Width, hud.Height);
                    PaintWindow(hud, picture);
                    save(picture, "hud-small-work-area");
                }
                {
                    badge.PlaceFixture(work);
                    var line = badge.Controls.Find("DisplayHost", true).OfType<WardText>().Single();
                    var verdict = badge.Controls.Find("BadgeVerdict", true).OfType<WardPill>().Single();
                    Check(
                        work.Contains(badge.Bounds)
                            && line.HostMark == card.Hosting.Warning
                            && line.Parent!.ClientRectangle.Contains(line.Bounds)
                            && line.Width >= WardText.Measure(line.Runs) + WardChip.Px(22, line.DeviceDpi)
                            && verdict.Symbol != null
                            && verdict.Width >= verdict.NeededWidth
                            && !line.Bounds.IntersectsWith(verdict.Bounds),
                        "badge clipped or overlapping icons"
                    );
                }
                using var arrow = LobbyRecordPointer.DrawArrow(scale);
                Check(
                    arrow.GetPixel((int)(3 * scale), (int)(9 * scale)).A > 0
                        && arrow.GetPixel(arrow.Width - 1, arrow.Height - 1).A == 0,
                    "record pointer"
                );
                CheckDesktopInk(dpi, card.Hosting.Warning, Check);
            }
        save?.Invoke(sheet, "overlay-scales");
        hud.SetWorkArea(new(0, 0, 640, 360));
        var table = (WardGrid)hud.Controls.Find("HudPlayers", true).Single();
        var toggle = (Button)hud.Controls.Find("HudGuideToggle", true).Single();
        toggle.PerformClick();
        if (
            !hud.Controls.Find("HudGuide", true).Single().Visible
            || table.DisplayedRowCount(false) < 4
            || table.DisplayedRowCount(false) != table.DisplayedRowCount(true)
        )
            errors.Add("compact tips should leave whole player rows");
        table.FirstDisplayedScrollingRowIndex = 7;
        if (table.GetCellDisplayRectangle(table.Columns["Team"]!.Index, 7, true).Height != table.Rows[7].Height)
            errors.Add("scrolling should expose the entire final team row");
        if (save != null)
        {
            // As above, give the compositor a frame after moving the window,
            // opening the guide and scrolling. Check the settled viewport too.
            await Task.Delay(200);
            if (
                table.DisplayedRowCount(false) < 4
                || table.DisplayedRowCount(false) != table.DisplayedRowCount(true)
                || table.GetCellDisplayRectangle(table.Columns["Team"]!.Index, 7, true).Height != table.Rows[7].Height
            )
                errors.Add("the scrolled roster changed after painting");
            hud.Refresh();
            using var picture = new Bitmap(hud.Width, hud.Height);
            PaintWindow(hud, picture);
            save(picture, "hud-small-tips");
        }
        table.FirstDisplayedScrollingRowIndex = 0;
        toggle.PerformClick();
        void Key(string column, Keys key)
        {
            table.CurrentCell = table.Rows[0].Cells[column];
            SendWindowMessage(table.Handle, 0x0100, (nint)key, 0);
        }
        Key("Rating", Keys.D2);
        Key("Avoid", Keys.Space);
        Key("Note", Keys.F2);
        var editor = (TextBox)hud.Controls.Find("HudNoteEditor", true).Single();
        if (notes.Find(tag) is not { PersonalRating: 2, Avoid: true } || !editor.Visible || editor.Text != sampleNote)
            throw new InvalidOperationException(
                "The HUD keyboard controls must edit the selected player's rating, Avoid flag and note."
            );
        editor.Text = "Discard this draft";
        hud.Escape();
        if (editor.Visible || notes.Find(tag)?.Note != sampleNote)
            throw new InvalidOperationException("Esc must discard only the note draft.");
        if (errors.Count != 0)
            throw new InvalidOperationException(
                $"Overlay scaling ({errors.Count}): " + string.Join(", ", errors.Take(12))
            );
    }

    static void CheckDesktopInk(int dpi, HostWarning warning, Action<bool, string> check)
    {
        int size = WardChip.Px(18, dpi),
            gap = WardChip.Px(4, dpi);
        int height = WardChip.Height(dpi);
        using var image = new Bitmap(WardChip.Width("Official", WardIcon.Shield, dpi) + gap + size, height);
        image.SetResolution(dpi, dpi);
        using var g = Graphics.FromImage(image);
        g.Clear(AppTheme.Canvas);
        WardChip.Draw(g, new(0, 0, image.Width - gap - size, height), "Official", WardIcon.Shield, AppTheme.Good, dpi);
        HostIcon.Paint(g, new(image.Width - size, (height - size) / 2, size, size), warning);
        bool HasInk(int start, int width, Func<Color, bool> matches) =>
            Enumerable
                .Range(start, width)
                .Any(x => Enumerable.Range(0, height).Any(y => matches(image.GetPixel(x, y))));
        check(
            HasInk(WardChip.Px(8, dpi), WardChip.Px(15, dpi), c => c.G > 140 && c.G > c.R * 2)
                && HasInk(image.Width - size, size, c => c.R > 200 && c.G < 130)
                && !HasInk(image.Width - size - gap, gap, c => c.ToArgb() != AppTheme.Canvas.ToArgb()),
            "status glyph ink or gap"
        );
    }
}

internal sealed partial class StatusDisplayForm
{
    internal void PlaceFixture(Rectangle work)
    {
        configuredWorkArea = work;
        Place(work);
    }
}
