using LobbyWatch;

internal sealed partial class MatchHistoryForm
{
    internal override Control ActiveSearch => player;

    Control BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new(0, 0, 0, 6),
        };
        header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        header.RowStyles.Add(new(SizeType.AutoSize));
        var heading = AppTheme.Label("Matches", AppTheme.Heading);
        heading.AutoSize = true;
        heading.Margin = new(0, 0, 20, 0);
        counts.SetInk(2, AppTheme.Warning);
        counts.AutoSize = true;
        counts.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        counts.SizeChanged += (_, _) => counts.Fit(counts.ClientSize.Width);
        header.Controls.Add(heading, 0, 0);
        header.Controls.Add(counts, 1, 0);
        return header;
    }

    void AddPreferencesAndFooter(TableLayoutPanel layout, RowStyle preferencesRow)
    {
        bool preferencesOpen = store.Preferences.Folder.Length == 0;
        var optionsButton = new WardButton
        {
            Name = "ReplayOptions",
            Symbol = WardIcon.Settings,
            Text = "Replay options",
            AutoSize = true,
        };
        var preferences = BuildPreferences();
        void ShowPreferences()
        {
            preferences.Visible = preferencesOpen;
            preferencesRow.Height = preferencesOpen ? LogicalToDeviceUnits(86) : 0;
        }
        optionsButton.Click += (_, _) =>
        {
            preferencesOpen = !preferencesOpen;
            ShowPreferences();
        };
        ShowPreferences();
        layout.Controls.Add(preferences, 0, 4);
        layout.Controls.Add(AppTheme.Divider(new(0, 8, 0, 8)), 0, 5);

        var footer = new TableLayoutPanel
        {
            Name = "MatchesFooter",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 6,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 1; i < footer.ColumnCount; i++)
            footer.ColumnStyles.Add(new(SizeType.AutoSize));
        footer.RowStyles.Add(new(SizeType.AutoSize));
        status.Name = "ReplayImportStatus";
        status.AutoSize = true;
        status.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        status.SizeChanged += (_, _) => status.Fit(status.ClientSize.Width);
        footer.Controls.Add(status, 0, 0);
        footer.Controls.Add(importIssues, 1, 0);
        importIssues.LinkClicked += (_, _) => ShowImportProblems();
        ControlHelp.Set(
            importIssues,
            "Replay import issues",
            "Show the exact filename and reason for each replay that could not be imported in the last scan. Files are kept and retried by the next scan."
        );
        int col = 2;
        foreach (var button in new Control[] { optionsButton, importFile, scan, cancel })
        {
            button.Anchor = AnchorStyles.Right;
            button.Margin = new(6, 0, 0, 0);
            footer.Controls.Add(button, col++, 0);
        }
        layout.Controls.Add(footer, 0, 6);
    }

    TableLayoutPanel BuildFilterRow()
    {
        // One row, vertically centred: the labels, both filters and the reset
        // button have different natural heights.
        var filters = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        // Let Player and Map share the remaining space after reserving both actions.
        for (int i = 0; i < filters.ColumnCount; i++)
            filters.ColumnStyles.Add(i is 1 or 3 ? new(SizeType.Percent, i == 1 ? 46 : 54) : new(SizeType.AutoSize));
        filters.RowStyles.Add(new(SizeType.Percent, 100));
        var all = new WardButton
        {
            Name = "AllPlayers",
            Text = "All players",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new(8, 0, 0, 0),
        };
        player.Anchor = pool.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        games.Anchor = AnchorStyles.Left;
        games.Items.AddRange([
            GamesFilter.Normal,
            GamesFilter.All,
            new GamesFilter("Cheat-map games only", standing => standing == MapStanding.Cheat),
            new GamesFilter("Map needs review", standing => standing == MapStanding.Unreviewed),
        ]);
        games.SelectedIndex = 0;
        Label FilterLabel(string text, int left) =>
            new()
            {
                Text = text,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new(left, 0, 6, 0),
                ForeColor = AppTheme.Muted,
            };
        filters.Controls.Add(FilterLabel("Player", 0), 0, 0);
        filters.Controls.Add(player, 1, 0);
        filters.Controls.Add(FilterLabel("Map", 10), 2, 0);
        filters.Controls.Add(pool, 3, 0);
        filters.Controls.Add(FilterLabel("Games", 10), 4, 0);
        filters.Controls.Add(games, 5, 0);
        filters.Controls.Add(all, 6, 0);
        ControlHelp.Set(
            games,
            "Which games to list",
            "A game on a map file known to contain a cheat pack (listed in the catalog, found by a saved scan, or marked by you) is discarded: no result and no win or loss. Such games are left out of the list unless you choose to see them. A game on a map file LobbyWatch does not recognise keeps its result but is not counted until you accept the file or mark it as a cheat map under Record result as."
        );
        all.Click += (_, _) => player.Text = "";
        ControlHelp.Set(
            all,
            "All recorded matches",
            "Clear the player filter. Results are shown from your perspective when your BattleTag is present."
        );
        return filters;
    }

    void ConfigureTables(TableLayoutPanel filters, MatchColumnSetting[] savedColumns)
    {
        Columns(
            matches,
            [
                ("Saved", "Saved", 16),
                ("Lobby / map", "LobbyAndMap", 28),
                ("Result", "Result", 9),
                ("Host", "Host", 20),
                ("Evidence", "Evidence", 17),
                ("Map file", "MapReview", 18),
                ("Local skill", "LocalSkill", 14),
                ("Game ELO", "GameElo", 10),
                ("Length", "Length", 8),
            ]
        );
        Columns(
            participants,
            [
                ("BattleTag", "BattleTag", 24),
                ("Team", "Team", 9),
                ("Result", "Result", 14),
                ("Local skill before → after", "LocalSkill", 20),
                ("Game ELO", "GameElo", 17),
                ("Departure", "EarlyLeave", 16),
            ]
        );
        // Keep the host independently readable beside the lobby and map.
        matches.Columns.Cast<DataGridViewColumn>().Single(c => c.DataPropertyName == "Host").Name = "HostColumn";
        ConfigureMatchColumns(savedColumns);
        filters.Controls.Add(chooseColumns, 7, 0);
        chooseColumns.Click += (_, _) => ChooseColumns();
        matches.DataSource = matchRows;
        ApplyColumns();
        matches.AccessibleName = "Recorded matches";
        participants.AccessibleName = "Match participants";
        if (!advanced)
        {
            foreach (DataGridViewColumn column in participants.Columns)
            {
                if (column.DataPropertyName is "Team" or "GameElo" or "EarlyLeave")
                    column.Visible = false;
            }
        }
        foreach (DataGridViewColumn column in participants.Columns)
        {
            column.MinimumWidth = column.DataPropertyName switch
            {
                "BattleTag" => 160,
                "Result" => 100,
                "Team" => 75,
                "LocalSkill" => Math.Max(130, TextRenderer.MeasureText(column.HeaderText, AppTheme.Strong).Width + 24),
                _ => 130,
            };
        }
    }

    Control BuildWorkspaceSplit(Action<ResolvedMatch>? openReview, Action<PostGameSession>? reviewObserved)
    {
        var workspace = new WardSplit(label: "Resize match list and match details")
        {
            Name = "MatchesSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FirstMinimum = AppTheme.Body.Height * 20,
            SecondMinimum = AppTheme.Body.Height * 19,
        };
        var inspector = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            BackColor = AppTheme.Surface,
        };
        inspector.ColumnStyles.Add(new(SizeType.Percent, 100));
        inspector.RowStyles.Add(new(SizeType.Percent, 100));
        inspector.RowStyles.Add(new(SizeType.AutoSize));
        var rosterPage = new TabPage("Participants");
        var rosterLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
        };
        rosterLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        rosterLayout.RowStyles.Add(new(SizeType.Absolute, LogicalToDeviceUnits(32)));
        rosterLayout.RowStyles.Add(new(SizeType.Percent, 100));
        rosterLayout.RowStyles.Add(new(SizeType.AutoSize));
        rosterLayout.RowStyles.Add(new(SizeType.AutoSize));
        var allColumns = new WardToggle
        {
            Name = "ParticipantDetails",
            Text = "ELO & departure details",
            Dock = DockStyle.Fill,
            Checked = advanced,
        };
        allColumns.CheckedChanged += (_, _) =>
        {
            foreach (DataGridViewColumn column in participants.Columns)
            {
                if (column.DataPropertyName is "Team" or "GameElo" or "EarlyLeave")
                    column.Visible = allColumns.Checked;
            }
        };
        rosterLayout.Controls.Add(allColumns, 0, 0);
        participantFacts.MinimumSize = new(1, AppTheme.Body.Height + 6);
        participants.DataSource = participantRows;
        participants.CurrentCellChanged += (_, _) => RenderParticipantFacts();
        rosterLayout.Controls.Add(participantFacts, 0, 2);
        rosterLayout.Controls.Add(participantElo, 0, 3);
        participantElo.SizeChanged += (_, _) => participantElo.Fit(participantElo.ClientSize.Width);
        rosterLayout.Controls.Add(participants, 0, 1);
        rosterPage.Controls.Add(rosterLayout);
        var proofPage = new TabPage("Result evidence") { Padding = new(12, 10, 6, 10), BackColor = AppTheme.Surface };
        evidence.BorderStyle = BorderStyle.None;
        evidence.BackColor = AppTheme.Surface;
        // Establish the caret before the tab gives this report keyboard focus.
        evidence.Enter += (_, _) =>
        {
            if (evidence.SelectionLength == 0)
                evidence.Select(evidence.SelectionStart, 0);
        };
        proofPage.Controls.Add(evidence);
        var overviewPage = new TabPage("Overview");
        var overviewScroll = new WardScrollPanel { Dock = DockStyle.Fill, AutoScroll = true };
        selectedMatch.Dock = DockStyle.Top;
        selectedMatch.Height = LogicalToDeviceUnits(238);
        overviewScroll.Controls.Add(selectedMatch);
        overviewScroll.Controls.Add(matchMap);
        overviewPage.Controls.Add(overviewScroll);
        matchTabs.TabPages.AddRange([overviewPage, rosterPage, proofPage]);
        inspector.Controls.Add(matchTabs, 0, 0);
        // Keep the choice aligned with its Save button at every divider position.
        var review = new TableLayoutPanel
        {
            Name = "MatchReviewActions",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = AppTheme.Inset,
            Padding = new(10, 4, 10, 6),
            Margin = Padding.Empty,
        };
        review.ColumnStyles.Add(new(SizeType.Percent, 100));
        review.RowStyles.Add(new(SizeType.AutoSize));
        review.RowStyles.Add(new(SizeType.AutoSize));
        var caption = AppTheme.Label("Record result as", AppTheme.Strong);
        caption.AutoSize = true;
        decision.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        AppTheme.Button(saveResult, primary: true);
        if (openReview != null)
        {
            var reviewPlayers = new WardButton
            {
                Name = "ReviewMatchPlayers",
                Text = "Review players…",
                AutoSize = true,
            };
            reviewPlayers.Enabled = matches.CurrentRow != null;
            matches.CurrentCellChanged += (_, _) => reviewPlayers.Enabled = matches.CurrentRow != null;
            reviewPlayers.Click += (_, _) =>
            {
                if (matches.CurrentRow?.DataBoundItem is not MatchRow row)
                    return;
                if (
                    reviewObserved != null
                    && store.ObservedGames.FirstOrDefault(g => g.Id == row.HistoryKey) is { } observed
                )
                    reviewObserved(observed);
                else if (store.Snapshot.Matches.FirstOrDefault(m => m.Match.Id == row.Id) is { } game)
                    openReview(game);
            };
            ControlHelp.Set(
                reviewPlayers,
                "Review this match",
                "See both teams and available result/departure evidence, then save personal ratings, avoid flags and notes."
            );
            review.Controls.Add(CommandRow(caption, reviewPlayers), 0, 0);
        }
        else
            review.Controls.Add(caption, 0, 0);
        // Dock the button first. Resizing the native combo can synchronously
        // paint this row before a table has positioned its second column.
        var resultRow = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = saveResult.Margin,
        };
        var choice = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new(0, 0, decision.Margin.Right + saveResult.Margin.Left, 0),
        };
        resultRow.MinimumSize = new(0, Math.Max(decision.PreferredSize.Height, saveResult.PreferredSize.Height));
        decision.Dock = DockStyle.Fill;
        saveResult.Dock = DockStyle.Right;
        choice.Controls.Add(decision);
        resultRow.Controls.Add(choice);
        resultRow.Controls.Add(saveResult);
        review.Controls.Add(resultRow, 0, 1);
        inspector.Controls.Add(review, 0, 1);
        workspace.SetPanes(matches, inspector);
        return workspace;
    }

    void WireGridPainting()
    {
        ControlHelp.SetGridDetail(participants, (r, c) =>
            r >= 0
            && c >= 0
            && participants.Columns[c].DataPropertyName == "BattleTag"
            && participants.Rows[r].DataBoundItem is ParticipantRow p
                ? WardRosterPaint.WithColorName(p.BattleTag, p.ColorIndex)
                : null
        );
        ControlHelp.SetGridDetail(matches, (rowIndex, columnIndex) =>
            rowIndex >= 0
            && matches.Columns[columnIndex].DataPropertyName == "MapReview"
            && matches.Rows[rowIndex].DataBoundItem is MatchRow { Standing: MapStanding.NotTracked }
                ? "No map-file standing is recorded for this game."
                : null
        );
        matches.RowTemplate.Height = Math.Max(
            LogicalToDeviceUnits(56),
            AppTheme.Strong.Height + AppTheme.Small.Height + LogicalToDeviceUnits(16)
        );
        foreach (var table in new[] { matches, participants })
        {
            table.CellPainting += (_, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0)
                    return;
                string property = table.Columns[e.ColumnIndex].DataPropertyName;
                if (property is "BattleTag" or "Host")
                {
                    var participant = table.Rows[e.RowIndex].DataBoundItem as ParticipantRow;
                    bool owner = participant?.IsOwner == true;
                    MainForm.PaintPlayerName(
                        e,
                        participant?.Name ?? Convert.ToString(e.Value) ?? "",
                        null,
                        false,
                        owner,
                        showOwnerLabel: owner,
                        colorIndex: participant?.ColorIndex
                    );
                }
                else if (property == "Result")
                    WardRosterPaint.Badge(
                        e,
                        Convert.ToString(e.Value) ?? "—",
                        table.Rows[e.RowIndex].DataBoundItem switch
                        {
                            MatchRow { Standing: MapStanding.Cheat } => AppTheme.Danger,
                            MatchRow { MapWarning: true } => AppTheme.FakeMap,
                            MatchRow { Held: true } => AppTheme.Warning,
                            _ => MatchOverview.OutcomeColor(Convert.ToString(e.Value) ?? ""),
                        }
                    );
                else if (property == "MapReview" && table.Rows[e.RowIndex].DataBoundItem is MatchRow map)
                    WardRosterPaint.Badge(
                        e,
                        map.MapReview,
                        map.Standing switch
                        {
                            MapStanding.Cheat => AppTheme.Danger,
                            MapStanding.Official or MapStanding.Accepted => AppTheme.Good,
                            MapStanding.NotTracked => AppTheme.Muted,
                            _ => AppTheme.Warning,
                        }
                    );
                else if (property == "Evidence")
                    WardRosterPaint.Badge(
                        e,
                        Convert.ToString(e.Value) ?? "",
                        table.Rows[e.RowIndex].DataBoundItem is MatchRow { Standing: MapStanding.Cheat }
                            ? AppTheme.Danger
                            : AppTheme.Muted
                    );
                // The lobby name and the map are two facts; draw them on two lines
                // instead of relying on the grid to wrap an embedded line break.
                else if (property == "LobbyAndMap" && table.Rows[e.RowIndex].DataBoundItem is MatchRow row)
                    WardRosterPaint.TwoLine(
                        e,
                        GameText.Plain(row.Map),
                        row.MapName != row.Map ? GameText.Plain(row.MapName) : ""
                    );
            };
        }
    }
}
