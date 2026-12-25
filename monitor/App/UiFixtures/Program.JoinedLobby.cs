using LobbyWatch;
using Wc3.SimpleApi;

internal static partial class Program
{
    static RecordedMatch AddHudFixtureMatch(
        MatchHistoryStore history,
        IEnumerable<LobbyPlayer> players,
        DateTimeOffset? saved = null
    )
    {
        var date = saved ?? DateTimeOffset.UtcNow.AddDays(-2);
        string id = new('b', 64);
        var match = new RecordedMatch(
            id,
            id,
            "Sample Lobby.w3g",
            date,
            date,
            "Sample Lobby",
            LobbyWatch.Replays.LegionReplayMaps.Supported[0].Sha1,
            "Sample pool",
            "",
            1800000,
            true,
            "Sample teams",
            players
                .Select(p => new MatchPlayer(p.Name, p.PlayerId, p.Team, p.Slot, 1750 + p.Slot, 50, 27, 1, false)
                {
                    RemoteStartupVerified = true,
                })
                .ToArray(),
            0,
            "Sample scoreboard"
        )
        {
            RemoteStartupVersion = 1,
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
        };
        history.Import([match]);
        return match;
    }

    static async Task ExerciseRoomAnnotations(string state, Action<Bitmap, string>? save)
    {
        using var game = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            Bounds = new(35, 28, 920, 236),
            BackColor = AppTheme.Canvas,
        };
        var store = new PlayerNotesStore(Path.Combine(state, "room-notes.json"));
        LobbyPlayer Player(int slot, string name, bool self = false)
        {
            BattleTag.TryParse(name, out var tag);
            return new(slot, slot + 1, slot / 8, name, tag, self, false, "", "");
        }
        var west = Player(0, "별구름#2001");
        var east = Player(8, "별구름#2002");
        var self = Player(9, "Север#1111", true);
        LobbyPlayer[] roster = [west];
        var w = west.Identity!;
        var e = east.Identity!;
        const string original = "Good calls on the last wave.";
        store.SaveWithRating(w, original, true, 4, null);
        var fields = new RoomPlayerField[]
        {
            new(0, west.Name, new(78, 108, 188, 36), 160, 30),
            new(8, east.Name, new(530, 108, 188, 36), 610, 482, 440),
            new(9, self.Name.ToLowerInvariant(), new(530, 153, 188, 36), 611, 482, 440),
        };
        var nameLine = new RectangleF(220, 37, 233, 22);
        var view = new RoomViewport(game.ClientSize, "Evening practice", new(18, 5, 435, 32), [fields[0]])
        {
            BesideGameName = nameLine,
            PlayerBounds = new(0, 72, 920, 164),
        };
        var key = new MenuObserver.RoomKey(Environment.ProcessId, 7, 8, 9);
        var status = new SelectedLobbyDisplay(view.LobbyName, "Official (Verified)", "", "#4ade80", true)
        {
            Strong = true,
            Category = MapDisplayCategory.Trusted,
        };
        var header = new JoinedLobbyOverlay.Mark(status.Body, WardIcon.Shield, AppTheme.Good);
        var history = new MatchHistoryStore(Path.Combine(state, "room-matches.json"));
        var match = AddHudFixtureMatch(history, [west, self], new(2026, 12, 1, 18, 0, 0, TimeSpan.Zero));
        using var hud = new GameHudForm(store, Screen.PrimaryScreen!.WorkingArea, history);
        using var form = new MainForm(true, Path.Combine(state, "room-policy"), false);
        nint foreground = game.Handle;
        int reads = 0;
        TaskCompletionSource<RoomViewport?>? delayed = null;
        Task<RoomViewport?> Read(MenuObserver.RoomKey k, CancellationToken token)
        {
            reads++;
            return delayed?.Task ?? Task.FromResult<RoomViewport?>(view);
        }
        var trace = new OverlayTimings(state);
        using var overlay = new JoinedLobbyOverlay(
            Read,
            _ => key,
            h => form.RoomFixtureBounds(game, hud, h, foreground),
            tag =>
            {
                hud.Render(status, roster);
                if (!hud.Visible)
                    hud.Show();
                hud.EditCurrentNote(tag);
            },
            hud.KeepAboveRoomChip
        )
        {
            Timings = trace,
        };
        Point pointer = Point.Empty;
        hud.RecordHover.Pointer = overlay.RecordHover.Pointer = () => pointer;
        bool hidden = false;
        overlay.CursorHidden = () => hidden;
        void Track() =>
            overlay.Track(game.Handle, key, roster, PlayerOwner.Resolve(roster, null), store, header, history.Snapshot);
        async Task Wait(Func<bool> done, string problem)
        {
            for (int i = 0; !done() && i < 100; i++)
                await Task.Delay(20);
            if (!done())
                throw new InvalidOperationException($"{problem} ({reads} samples, {overlay.Chips.Count} marks)");
        }
        void Check(bool ok, string problem)
        {
            if (!ok)
                throw new InvalidOperationException(problem);
        }
        Check(
            WardRosterPaint.Initials("𠮷川#1234") == "𠮷川"
                && WardRosterPaint.Initials("별#1234") == "별"
                && WardRosterPaint.Initials("e\u0301té#1234") == "E\u0301T"
                && WardRosterPaint.Initials("Север#1111") == "СЕ",
            "Avatar initials must preserve complete characters and stop before the discriminator"
        );
        void CaptureCard(PlayerRecordHover card, string file)
        {
            Check(
                Screen.FromPoint(pointer).WorkingArea.Contains(card.Bounds) && !card.Bounds.Contains(pointer),
                "Record card went off screen or covered its target"
            );
            var image = card.Frame ?? throw new InvalidOperationException("Record card has no published pixels");
            Check(
                image.Size == card.Size
                    && image.GetPixel(card.Width - 1, card.Height - 1).ToArgb() == AppTheme.Accent.ToArgb()
                    && image.GetPixel(1, 1).ToArgb() == AppTheme.Canvas.ToArgb(),
                $"Record frame {image.Size} is incomplete or does not fit its window {card.Size}"
            );
            save?.Invoke(image, file);
        }
        void Draw(Graphics g)
        {
            g.Clear(Color.FromArgb(21, 25, 31));
            void Label(string text, int x, int y) =>
                TextRenderer.DrawText(g, text, AppTheme.Strong, new Point(x, y), AppTheme.Ink);
            g.DrawRectangle(Pens.SlateGray, 12, 3, 448, 61);
            g.DrawRectangle(Pens.SlateGray, 467, 3, 434, 61);
            Label("GAME NAME   Evening practice", 22, 37);
            Label("HOST   별구름", 477, 37);
            Label("West team", 31, 80);
            Label("East team", 483, 80);
            foreach (var field in view.Players)
            {
                var rect = Rectangle.Round(field.NameField);
                g.DrawRectangle(Pens.SlateGray, rect);
                Label(field.Name.Split('#')[0], rect.Left + 4, rect.Top + 7);
                Label("100%", rect.Right + 12, rect.Top + 7);
            }
        }
        void Capture(string name, Form? cover = null)
        {
            if (save == null)
                return;
            using var picture = new Bitmap(game.Width, game.Height);
            using var g = Graphics.FromImage(picture);
            Draw(g);
            foreach (var chip in overlay.Chips.Values)
                g.DrawImageUnscaled(chip.Frame!, chip.Left - game.Left, chip.Top - game.Top);
            if (overlay.RecordPointer is { Visible: true, Frame: { } arrow } cursor)
                g.DrawImageUnscaled(arrow, cursor.Left - game.Left, cursor.Top - game.Top);
            if (cover != null)
                PaintCover(g, game, cover, overlay.Chips.Values.ToArray());
            save(picture, name);
        }
        game.Paint += (_, args) => Draw(args.Graphics);
        game.Show();
        hud.Render(status, [west, east, self], lastRoster: [west, east, self]);
        var grid = (DataGridView)hud.Controls.Find("HudPlayers", true).Single();
        var hudRows = (System.ComponentModel.BindingList<PlayersForm.Row>)grid.DataSource!;
        Check(
            grid.Columns.Contains("Record")
                && grid.Columns.Contains("Elo")
                && hudRows.Single(p => p.Identity == w) is { Record: "1 / 0 / 0", Elo: "1750" }
                && hudRows.Single(p => p.Identity == e) is { Record: "—", Elo: "—" },
            "The HUD must show tracked outcomes and known ELO for only the matching full BattleTag"
        );
        PlayersForm.Row Row(string table, BattleTag tag)
        {
            var list = (DataGridView)hud.Controls.Find(table, true).Single();
            return ((System.ComponentModel.BindingList<PlayersForm.Row>)list.DataSource!).Single(p =>
                p.Identity == tag
            );
        }
        var review = MatchReviewView.From(history.Snapshot.Matches.Single(), history.Snapshot);
        var later = match.SavedUtc.AddHours(2);
        string importId = new('c', 64);
        history.Import([
            match with
            {
                Id = importId,
                ReplaySha256 = importId,
                SavedUtc = later,
                ImportedUtc = later,
                ExplicitWinnerTeam = null,
                OutcomeEvidence = "No result",
                Players =
                [
                    match.Players[0] with
                    {
                        ReportedElo = 1810,
                        ReportedGames = 52,
                    },
                    new MatchPlayer(e.Display, 9, 1, 4, 0, 1, 0, 0, false) { RemoteStartupVerified = true },
                ],
            },
        ]);
        void RenderStats(MatchReviewView? prior, DateTimeOffset? ended = null) =>
            hud.Render(status, [west, east, self], lastRoster: [west, east, self], review: prior, ended: ended);
        RenderStats(review);
        Check(
            Row("HudPlayers", w) is { Elo: "1810", Record: "1 / 0 / 0", WinRate: "100%" }
                && Row("HudSearchResults", w) is { Elo: "1810", Record: "1 / 0 / 0" }
                && Row("HudSearchResults", e) is { Elo: "0", Record: "Unresolved" }
                && Row("HudLastPlayers", w) is { Elo: "1750", Reading.Result: "Win" }
                && Row("HudLastPlayers", e).Elo == "—"
                && Row("HudLastPlayers", w).EloHelp.Contains("Games: 50")
                && Row("HudPlayers", w).EloHelp.Contains("Games: 52"),
            "Current and search must update on import alone, while Last game uses only ELO available at that game"
        );
        RenderStats(null, match.SavedUtc.AddMinutes(1));
        Check(
            Row("HudLastPlayers", w).Elo == "1750 (last)" && Row("HudLastPlayers", w).EloHelp.Contains("Last known"),
            "A historical fallback must identify its source and exclude later ratings"
        );
        hud.SetLocalSkill(true);
        Check(
            grid.Columns["Skill"]!.Visible && Row("HudPlayers", w).Skill != "—",
            "The optional HUD local skill is separate from reported ELO"
        );
        hud.Show();
        hud.DiagnosticClickCell("Name", hudRows.IndexOf(Row("HudPlayers", w)));
        await Task.Delay(100);
        string RecordHelp(DataGridView table, int row) =>
            ControlHelp.GridDetailFor(table, row, table.Columns["Record"]!.Index);
        var help = RecordHelp(grid, hudRows.IndexOf(Row("HudPlayers", w)));
        Check(
            help.Contains("Your record against: 0W 1L 0D")
                && help.Contains("Last known ELO: 1810")
                && help.Contains(later.ToLocalTime().ToString("g"))
                && help.Contains("Games left: 0"),
            "The HUD record must show the owner's results against the player, leaves and the latest dated ELO"
        );
        var facts = hud.Controls.Find("HudPlayerFacts", true).Single();
        Check(
            facts.Visible
                && facts.Text.Contains("Tracked games")
                && facts.Height >= AppTheme.Body.Height
                && hud.RectangleToScreen(hud.ClientRectangle).Contains(facts.RectangleToScreen(facts.ClientRectangle)),
            $"The selected player's details must fit in the HUD footer ({facts.Bounds}, {facts.Parent?.Bounds})"
        );
        if (save != null)
        {
            using var stats = new Bitmap(hud.Width, hud.Height);
            // PrintWindow can succeed before the first native grid paint.
            await Wait(
                () =>
                {
                    hud.Update();
                    PaintWindow(hud, stats);
                    return stats.GetPixel(stats.Width / 2, stats.Height / 2).B > 0;
                },
                "HUD capture stayed blank"
            );
            save(stats, "game-hud-tracked-player");
        }
        async Task HoverHud(string tableName, string column, BattleTag player)
        {
            var table = (DataGridView)hud.Controls.Find(tableName, true).Single();
            int index = ((System.ComponentModel.BindingList<PlayersForm.Row>)table.DataSource!).IndexOf(
                Row(tableName, player)
            );
            var cell = table.GetCellDisplayRectangle(table.Columns[column]!.Index, index, true);
            var point = new Point(cell.Left + cell.Width / 2, cell.Top + cell.Height / 2);
            pointer = table.PointToScreen(point);
            SendWindowMessage(table.Handle, 0x0200, 0, (point.Y << 16) | point.X);
            await Wait(
                () => hud.RecordHover.Showing?.Player == player,
                $"Missing record hover over {tableName}.{column}"
            );
        }
        await HoverHud("HudPlayers", "Record", w);
        Check(
            hud.RecordHover is { Showing.Stats: { Wins: 1, AgainstLosses: 1 }, Reading.GameElo: "1810" },
            "The record popup confused player and owner results"
        );
        string missingId = new('a', 64),
            conflictId = new('e', 64);
        var missing = match with
        {
            Id = missingId,
            ReplaySha256 = missingId,
            SavedUtc = match.SavedUtc.AddDays(-3),
            ExplicitWinnerTeam = null,
            OutcomeEvidence = "No result",
        };
        history.Import([
            missing,
            missing with
            {
                Id = conflictId,
                ReplaySha256 = conflictId,
                SavedUtc = match.SavedUtc.AddDays(-2),
                ConflictingOutcomeEvidence = true,
                OutcomeEvidence = "Two results disagree",
            },
        ]);
        RenderStats(review);
        await Wait(
            () => hud.RecordHover.Showing?.Stats is { Seen: 4, Wins: 1, Losses: 0, Unresolved: 3, WinRate: 100 },
            "Unresolved results changed the player's win rate"
        );
        CaptureCard(hud.RecordHover, "game-hud-record-unresolved");
        var reasons = RecordHelp(grid, hudRows.IndexOf(Row("HudPlayers", w)));
        Check(
            reasons.Contains("No confirmed result: 2") && reasons.Contains("Conflicting results: 1"),
            "The HUD did not explain all unresolved games"
        );
        history.Decide(missingId, MatchResultKind.Excluded);
        history.Decide(conflictId, MatchResultKind.Excluded);
        RenderStats(review);
        await HoverHud("HudPlayers", "Record", w);
        string drawId = new('f', 64);
        var teammate = match with
        {
            Id = drawId,
            ReplaySha256 = drawId,
            SavedUtc = match.SavedUtc.AddDays(-1),
            Players =
            [
                match.Players[0] with
                {
                    LeftEarly = true,
                    DisconnectReported = true,
                },
                match.Players[1] with
                {
                    Team = 0,
                },
                new(e.Display, 9, 1, 8, null, null, null, null, false),
            ],
        };
        history.Import([teammate]);
        history.Decide(drawId, MatchResultKind.Draw);
        RenderStats(review);
        await Wait(
            () =>
                hud.RecordHover.Showing?.Stats
                    is {
                        Wins: 1,
                        Losses: 1,
                        Draws: 0,
                        TogetherDraws: 1,
                        AgainstLosses: 1,
                        EarlyExits: 1,
                        DisconnectRecords: 1
                    },
            "A draw with a leaver did not refresh the open HUD record"
        );
        CaptureCard(hud.RecordHover, "game-hud-record-hover");
        var tabs = (LobbyWatchTabs)hud.Controls.Find("HudTabs", true).Single();
        tabs.SelectedIndex = 1;
        Check(!hud.RecordHover.Visible, "Switching HUD tabs left a stale record");
        await HoverHud("HudLastPlayers", "WinRate", w);
        Check(
            hud.RecordHover.Reading?.GameElo == "1750" && Row("HudLastPlayers", w).Elo == "1750",
            "Last game record hover must respect the historical ELO cutoff"
        );
        var lastTable = (DataGridView)hud.Controls.Find("HudLastPlayers", true).Single();
        Check(
            RecordHelp(
                    lastTable,
                    ((System.ComponentModel.BindingList<PlayersForm.Row>)lastTable.DataSource!).IndexOf(
                        Row("HudLastPlayers", w)
                    )
                )
                .Contains("Last known ELO: 1750") && !hud.RecordHover.Visible,
            "Record help should replace the hover and respect the game date"
        );
        history.Decide(drawId, MatchResultKind.Excluded);
        RenderStats(null);
        tabs.SelectedIndex = 2;
        await HoverHud("HudSearchResults", "Record", e);
        Check(
            hud.RecordHover.Reading is { GameElo: "0", LastEloDate: not null }
                && hud.RecordHover.Showing?.Stats is { Seen: 1, Wins: 0, Losses: 0 },
            "The directory lost a known zero ELO or borrowed the namesake's record"
        );
        history.Observe(new(1, 1, 1, "Sample Lobby", later, false, [east]));
        history.Decide(importId, MatchResultKind.Excluded);
        RenderStats(null);
        await HoverHud("HudSearchResults", "Record", e);
        await Wait(
            () => hud.RecordHover.Showing?.Stats?.Seen == 0 && hud.RecordHover.Reading?.LastEloDate == null,
            "An excluded game supplied a lost rating to a player with only a sighting"
        );
        CaptureCard(hud.RecordHover, "game-hud-record-no-games");
        history.Decide(importId, null);
        hud.SetRecordFocus(false);
        Check(!hud.RecordHover.Visible, "HUD record remained over an unrelated application");
        hud.SetRecordFocus(true);
        pointer = Point.Empty;
        tabs.SelectedIndex = 0;
        hud.Hide();
        hud.SetLocalSkill(false);
        history.Decide(match.Id, MatchResultKind.Excluded);
        RenderStats(null);
        Check(
            !grid.Columns["Skill"]!.Visible
                && Row("HudPlayers", w) is { Record: "Unresolved", WinRate: "—", Elo: "1810" }
                && Row("HudSearchResults", w).Record == "Unresolved",
            "Excluding a match must remove its record from the live roster and directory"
        );
        history.Decide(match.Id, null);
        Track();
        await Wait(
            () => overlay.Chips.ContainsKey(w.Key) && overlay.Chips.ContainsKey("verdict"),
            "A one-sided lobby needed another join before its first note button appeared"
        );
        var saved = overlay.Chips[w.Key];
        Capture("joined-lobby-one-occupied-team");
        static Point Center(Rectangle bounds) => new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        pointer = Center(overlay.Chips["record:" + w.Key].Bounds);
        await Wait(() => overlay.RecordHover.Showing?.Player == w, "Unknown owner hid a tracked player's record");
        Check(overlay.RecordHover.Showing?.Owner.Identity == null, "The one-sided room invented a self identity");
        CaptureCard(overlay.RecordHover, "joined-lobby-record-unknown-owner");
        history.Decide(match.Id, MatchResultKind.Draw);
        Track();
        await Wait(
            () => saved.HoverText?.Contains("0W 0L 1D") == true,
            "A draw must update the same note button without another join"
        );
        history.Decide(match.Id, null);
        Track();
        roster = [west, east, self];
        key = key with { RosterRevision = key.RosterRevision + 1 };
        view = view with { Players = fields };
        Track();
        await Wait(() => overlay.Chips.Count == 5, "Missing joined-room annotations");
        var record = overlay.Chips["record:" + w.Key];
        Check(
            record.Content is { Text: "1W 0L", RecordOnly: true }
                && !record.Bounds.IntersectsWith(saved.Bounds)
                && !overlay.Chips.ContainsKey("record:" + e.Key)
                && overlay.Chips["record:" + self.Identity!.Key].Content?.Text == "0W 1L",
            "Record and note must fit independently, including a record for the owner and no invented 0–0"
        );
        Check(
            overlay.Chips[w.Key] == saved
                && saved.Content is { Text: "4★", Icon: WardIcon.Note }
                && saved.HoverText == original + "\nTracked record: 1W 0L"
                && overlay.Chips[e.Key].Content?.Icon == WardIcon.Add
                && !overlay.Chips.ContainsKey(self.Identity!.Key),
            "Room note, personal rating, empty-note action or owner exclusion"
        );
        Check(
            saved.Left > game.Left + fields[0].TextRight && saved.Right < game.Left + fields[0].NameField.Right,
            "Room annotation covered the player name or race field"
        );
        var add = overlay.Chips[e.Key];
        int playerCenter = game.Top + 123;
        Check(
            Math.Abs(saved.Top + saved.Height / 2 - playerCenter) <= 1
                && Math.Abs(add.Top + add.Height / 2 - playerCenter) <= 1
                && add.Width >= 27
                && add.Height >= 27,
            "Player marks must align with the names and provide a larger add-note target"
        );
        var verdict = overlay.Chips["verdict"];
        var frame = verdict.Frame!;
        int transparent = 0,
            colored = 0;
        for (int y = 0; y < frame.Height; y++)
        for (int x = 0; x < frame.Width; x++)
        {
            var pixel = frame.GetPixel(x, y);
            if (pixel.A == 0)
                transparent++;
            if (pixel.A > 100 && pixel.G > pixel.R && pixel.G > pixel.B)
                colored++;
        }
        Check(
            game.RectangleToScreen(Rectangle.Round(nameLine)).Contains(verdict.Bounds)
                && transparent > frame.Width * frame.Height / 2
                && colored > 12,
            "Inline verdict lost its position, transparency or color"
        );
        Check(
            add.Frame!.GetPixel(1, add.Height / 2).A != 0 && !string.IsNullOrEmpty(add.HoverText),
            "The enlarged plus margin must receive mouse input"
        );
        Capture("joined-lobby-ratings-notes-verdict");
        pointer = Center(record.Bounds);
        await Wait(
            () => overlay.RecordHover.Showing is { Player: var player, Stats.AgainstLosses: 1 } && player == w,
            "Missing hover on the click-through record after the owner joined"
        );
        Check(
            overlay.RecordHover
                is { Showing.Stats: { Wins: 1, AgainstLosses: 1, Together: 0 }, Reading.GameElo: "1810" },
            "The room record did not pick up the newly identified owner or latest imported ELO"
        );
        CaptureCard(overlay.RecordHover, "joined-lobby-record-hover");
        var arrow = overlay.RecordPointer;
        Check(!arrow.Visible, "A second pointer covered the Windows cursor");
        var originalRecord = record.Frame;
        var originalPopup = overlay.RecordHover.Frame;
        hidden = true;
        await Wait(
            () => arrow.Visible && arrow.Location == pointer,
            "A hidden system cursor left the pointer behind the W/L badge"
        );
        pointer.Offset(7, -3);
        await Wait(() => arrow.Location == pointer, "The pointer did not follow movement within a W/L badge");
        Check(
            PlayerRecordHover.OverWindow(pointer, game.Handle)
                && overlay.RecordHover.Frame == originalPopup
                && record.Frame == originalRecord,
            "Moving the pointer intercepted a game click or repainted the record"
        );
        Capture("joined-lobby-record-pointer");
        using (
            var other = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Bounds = new(game.Left, game.Bottom + 24, 360, 160),
                BackColor = Color.SlateGray,
            }
        )
        {
            other.Paint += (_, args) =>
                TextRenderer.DrawText(args.Graphics, "Other window", AppTheme.Strong, new Point(16, 18), Color.White);
            overlay.ForegroundChanged(form.FixtureOverlayWindow(game.Handle, game.Handle, overlay));
            other.Show();
            foreground = other.Handle;
            overlay.ForegroundChanged(form.FixtureOverlayWindow(foreground, 0, overlay));
            Check(
                !overlay.RecordHover.Visible && !arrow.Visible && saved.Visible && verdict.Visible && record.Visible,
                "Switching monitors should dismiss the hover and pointer but leave the uncovered room intact"
            );
            int beforeSwitch = reads;
            saved.Choose(Center(saved.Bounds));
            await Task.Delay(1200);
            Check(
                reads > beforeSwitch
                    && !hud.Visible
                    && !overlay.RecordHover.Visible
                    && !arrow.Visible
                    && saved.Visible
                    && record.Frame == originalRecord
                    && verdict.Frame == frame
                    && (GetWindowLongPtr(saved.Handle, -20).ToInt64() & 0x20) != 0,
                "Background room lost fresh marks, intercepted input or reopened a popup"
            );
            Capture("joined-lobby-background");
            other.Location = new(game.Left + 16, game.Top + 80);
            beforeSwitch = reads;
            await Wait(
                () =>
                    reads >= beforeSwitch + 2
                    && overlay.Chips.Count == 5
                    && overlay.Chips.Values.All(chip => Between(other, chip, game)),
                "Partial coverage lost room marks or drew them over the other app"
            );
            Check(
                overlay.Chips[w.Key] == saved
                    && record.Frame == originalRecord
                    && verdict.Frame == frame
                    && add.Visible,
                "Covering the left team disturbed the other annotations"
            );
            Capture("joined-lobby-partial", other);
            other.Location = new(game.Left, game.Bottom + 24);
            foreground = game.Handle;
            overlay.ForegroundChanged(form.FixtureOverlayWindow(foreground, game.Handle, overlay));
            Check((GetWindowLongPtr(saved.Handle, -20).ToInt64() & 0x20) == 0, "Refocus left note buttons disabled");
            delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            saved.Choose(Center(saved.Bounds));
            overlay.ForegroundChanged(form.FixtureOverlayWindow(other.Handle, 0, overlay));
            overlay.ForegroundChanged(form.FixtureOverlayWindow(game.Handle, game.Handle, overlay));
            delayed.SetResult(view);
            delayed = null;
        }
        await Wait(() => overlay.RecordHover.Visible && arrow.Visible, "Refocus did not restore the room hover");
        Check(!hud.Visible, "A note click survived switching away and back during validation");
        hidden = false;
        await Wait(() => !arrow.Visible, "A second pointer remained after the Windows cursor returned");
        hidden = true;
        await Wait(() => arrow.Visible, "The pointer did not return over the record");
        var cramped = fields[0] with
        {
            TextRight = fields[0].NameField.Right - saved.Width - 10,
            GutterLeft = fields[0].RowLeft,
        };
        view = view with { Players = [cramped, fields[1], fields[2]] };
        await Wait(() => !overlay.Chips.ContainsKey("record:" + w.Key), "Cramped player record covered another field");
        Check(
            !overlay.RecordHover.Visible && !arrow.Visible,
            "A removed record left its details or the pointer behind"
        );
        Check(
            overlay.Chips[w.Key] == saved && saved.Visible && saved.HoverText!.Contains("1W 0L"),
            "The note button must stay usable and retain the record when a name uses the remaining space"
        );
        view = view with { Players = fields };
        await Wait(
            () => overlay.Chips.ContainsKey("record:" + w.Key),
            "The record did not return when space became available"
        );
        record = overlay.Chips["record:" + w.Key];
        await Wait(() => overlay.RecordHover.Visible, "The record hover did not return");
        var cardFrame = overlay.RecordHover.Frame;
        // Hold the renderer between roster events so a hide-and-recreate cycle
        // is observable even if the next stable read would finish immediately.
        var newcomer = Player(1, "SampleSpruce#2003");
        var newField = fields[0] with { Slot = newcomer.Slot, Name = newcomer.Name, NameField = new(78, 153, 188, 36) };
        var originalFrame = saved.Frame;
        var recordFrame = record.Frame;
        void CheckNeighbors() =>
            Check(
                overlay.Chips.GetValueOrDefault(w.Key) == saved
                    && saved.Visible
                    && saved.Frame == originalFrame
                    && overlay.Chips.GetValueOrDefault("record:" + w.Key) == record
                    && record.Frame == recordFrame
                    && record.Visible
                    && overlay.Chips.GetValueOrDefault(e.Key) == add
                    && add.Visible
                    && overlay.Chips.GetValueOrDefault("verdict") == verdict
                    && verdict.Visible,
                "A change to one slot hid or recreated an unchanged room annotation"
            );
        void UpdateRoster(params LobbyPlayer[] players)
        {
            roster = players;
            key = key with { RosterRevision = key.RosterRevision + 1 };
            Track();
            CheckNeighbors();
        }
        delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int beforeJoin = reads;
        history.Observe(new(1, 1, 1, "Sample Lobby", later.AddDays(1), false, [west, east, self, newcomer]));
        UpdateRoster(west, east, self, newcomer);
        Check(reads > beforeJoin, "Joining did not request fresh geometry on the roster event");
        Check(
            overlay.RecordHover.Visible && overlay.RecordHover.Frame == cardFrame,
            "Recording the new roster hid or repainted the same player's open card"
        );
        // The joining field can be measurable before either existing team
        // finishes remounting. Do not hide the neighbors even for one frame.
        view = view with { Players = [newField] };
        delayed.SetResult(view);
        delayed = null;
        var newcomerId = newcomer.Identity!.Key;
        await Wait(() => overlay.Chips.ContainsKey(newcomerId), "The new slot did not gain a note button");
        CheckNeighbors();
        saved.Choose(new(saved.Left + 3, saved.Top + 3));
        Check(!hud.Visible, "A retained button accepted a click without a newly measured name field");
        view = view with { Players = [.. fields, newField] };
        int partial = reads;
        await Wait(() => reads > partial, "The room did not finish mounting after the join");
        CheckNeighbors();
        Check(
            overlay.RecordHover.Showing?.Player == w && overlay.RecordHover.Frame == cardFrame,
            "A join reset the unchanged player's open record"
        );
        history.Decide(importId, MatchResultKind.Excluded);
        Track();
        await Wait(() => overlay.RecordHover.Reading?.GameElo == "1750", "An open room record kept an excluded rating");
        pointer = Center(overlay.Chips["record:" + self.Identity!.Key].Bounds);
        await Wait(
            () => overlay.RecordHover.Showing?.Player == self.Identity,
            "Moving to your own record did not switch players"
        );
        Check(
            overlay.RecordHover.Showing is { Stats: { Together: 0, Opposed: 0, Losses: 1 } } && !hud.Visible,
            "The owner was compared with themselves or hovering opened the HUD"
        );
        CaptureCard(overlay.RecordHover, "joined-lobby-record-self");
        pointer = Point.Empty;
        await Wait(
            () => !overlay.RecordHover.Visible && !arrow.Visible,
            "Moving off a room record left details or a pointer behind"
        );
        var oldButton = overlay.Chips[newcomerId];
        delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        oldButton.Choose(new(oldButton.Left + 3, oldButton.Top + 3));
        var movedPlayer = Player(10, newcomer.Name);
        UpdateRoster(west, east, self, movedPlayer);
        Check(!overlay.Chips.ContainsKey(newcomerId), "The old slot kept its click target during a move");
        var movedField = newField with
        {
            Slot = 10,
            NameField = new(530, 193, 188, 36),
            TextRight = 610,
            RowLeft = 482,
            GutterLeft = 440,
        };
        view = view with { Players = [.. fields, movedField] };
        delayed.SetResult(view with { Players = [.. fields, newField] });
        delayed = null;
        await Wait(
            () =>
                overlay.Chips.TryGetValue(newcomerId, out var button)
                && game.RectangleToScreen(Rectangle.Round(movedField.NameField)).Contains(button.Bounds),
            "The moved player did not regain a button at the new slot"
        );
        Check(!hud.Visible, "A click on the old slot opened the HUD after a move");
        view = view with { Players = fields };
        UpdateRoster(west, east, self);
        Check(!overlay.Chips.ContainsKey(newcomerId), "The departing player's button stayed visible");
        view = view with { BesideGameName = new(440, 37, 13, 22) };
        await Wait(
            () => verdict.Bottom == game.Top + view.HeaderSpace.Bottom,
            "Long lobby name lost the fallback verdict"
        );
        view = view with { BesideGameName = nameLine };
        await Wait(
            () => game.RectangleToScreen(Rectangle.Round(nameLine)).Contains(verdict.Bounds),
            "Verdict did not return beside the name"
        );
        void Click(JoinedLobbyOverlay.Chip c) => c.Choose(new(c.Left + c.Width / 2, c.Top + c.Height / 2));
        Click(saved);
        var editor = (TextBox)hud.Controls.Find("HudNoteEditor", true).Single();
        await Wait(() => editor.Visible && editor.Text == original, "Room note click opened the wrong player's editor");
        foreground = hud.Handle;
        overlay.ForegroundChanged(form.RoomFixtureWindow(foreground));
        int before = reads;
        await Wait(() => reads >= before + 3, "Room tracking stopped with the HUD focused");
        Check(
            overlay.Chips[w.Key] == saved && overlay.Chips["verdict"].Visible,
            "Opening the HUD hid room annotations"
        );
        delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        before = reads;
        await Wait(() => reads > before, "No room viewport to interrupt");
        delayed.SetResult(null);
        delayed = null;
        await Wait(() => reads > before + 1, "Room viewport failed to recover from a missed read");
        Check(overlay.Chips[w.Key] == saved, "One missed room read recreated the player's note window");
        void SaveEdit(string value)
        {
            editor.Text = value;
            var keypress = Message.Create(editor.Handle, 0x0100, (nint)Keys.Enter, 0);
            editor.PreProcessMessage(ref keypress);
        }
        SaveEdit("Calls waves early, good teamwork");
        await Wait(
            () => saved.HoverText == "Calls waves early, good teamwork\nTracked record: 1W 0L",
            "Edited comment did not update on the name field"
        );
        Check(
            store.Find(w) is { PersonalRating: 4, Avoid: true },
            "Editing the room comment changed the rating or Avoid"
        );
        add.Choose(new(add.Left + 1, add.Top + add.Height / 2));
        await Wait(() => editor.Visible && editor.Text == "", "Plus did not start a new note");
        SaveEdit("Calls waves early");
        await Wait(() => overlay.Chips[e.Key].Content?.Icon == WardIcon.Note, "New comment did not get a note icon");
        // Same nickname, old slot reused before the click is revalidated.
        delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(saved);
        var moved = fields[0] with { Name = east.Name };
        view = view with { Players = [moved, fields[1]] };
        delayed.SetResult(view);
        delayed = null;
        await Wait(() => !overlay.Chips.ContainsKey(w.Key), "A recycled slot kept its old note");
        Check(!editor.Visible, "A stale room click edited the departed player");
        view = view with { Players = fields };
        await Wait(() => overlay.Chips.ContainsKey(w.Key), "The confirmed note did not return");
        view = view with { Players = [fields[1], fields[2]] };
        await Wait(() => !overlay.Chips.ContainsKey(w.Key), "Other players renewed an absent field indefinitely");
        Check(
            overlay.Chips[e.Key] == add && overlay.Chips["verdict"] == verdict,
            "One expired field reset the rest of the lobby"
        );
        view = view with { Players = [], ScrollY = 80 };
        before = reads;
        await Wait(() => reads > before, "Missing room scroll sample");
        Check(
            overlay.Chips.Count == 1 && overlay.Chips["verdict"] == verdict,
            "Scrolling past the players left stale buttons"
        );
        overlay.ForegroundChanged(form.RoomFixtureWindow(0));
        Check(overlay.Chips.Count == 0, "Room notes stayed up after switching applications");
        form.EndRoomFixture();
        await trace.Complete();
        var timings = File.ReadAllText(Path.Combine(state, "overlay-timings.log"));
        Check(timings.Contains("RoomStart") && timings.Contains("RoomFirstPaint"), "Missing first lobby paint timing");

        // The owner's latest scoreboard can arrive while the new lobby roster stays unchanged.
        void ShowBoard(int day, int shown, int change)
        {
            var end = later.AddDays(day);
            var session = new PostGameSession(
                Guid.NewGuid().ToString("N"),
                match.MapFile,
                end.AddMinutes(-30),
                end,
                [west, east, self]
            )
            {
                MapSha1 = match.MapSha1,
            };
            history.RecordScoreboard(session, end, [new(self.Name, "Win", null, change) { DisplayedElo = shown }]);
            var ledger = history.Snapshot;
            RenderStats(MatchReviewView.From(ledger.FindObservedMatch(session)!, ledger, session));
        }
        var me = self.Identity!;
        ShowBoard(2, 1972, 0);
        Check(Row("HudPlayers", me) is { IsOwner: true, Elo: "1972" }, "Missing initial owner ELO");
        ShowBoard(3, 2024, 2);
        Check(
            Row("HudPlayers", me).Elo == "2024"
                && Row("HudLastPlayers", me).Elo == "2024 (+2)"
                && Row("HudPlayers", me).EloHelp.Contains("Displayed ELO 2024"),
            "This game must follow the owner's latest displayed ELO while Last game keeps its signed change"
        );
    }
}

internal sealed partial class MainForm
{
    internal LobbyRowSurface RoomFixtureBounds(Form game, GameHudForm players, nint window, nint foreground)
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Requires an isolated preview");
        observedGamePid = hudGamePid = Environment.ProcessId;
        hudGameWindow = game.Handle;
        hud = players;
        if (foreground != game.Handle && foreground != players.Handle)
            return LobbyRowSurface.Locate(window, 0, foreground);
        return RowSurface(window, foreground);
    }

    internal nint RoomFixtureWindow(nint foreground) => LobbyGameWindow(foreground);

    internal void EndRoomFixture() => hud = null;
}
