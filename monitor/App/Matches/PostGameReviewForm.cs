using LobbyWatch;
using Wc3.SimpleApi;

internal sealed class PostGameReviewForm : PinnableForm
{
    readonly PlayerNotesStore notes;
    readonly Func<MatchReviewView?> read;
    readonly Action<string> openResult;
    readonly Func<string, bool>? hasEvidence;
    readonly WardSplit reviewSplit;
    int preferredEditorWidth;
    readonly MatchReviewHeader header = new();
    readonly WardText identity = new();
    readonly StatusFacts playerFacts = new(
        ("Personal result", WardIcon.Matches),
        ("Departure", WardIcon.Clock),
        ("Game ELO", WardIcon.Players),
        ("Local skill", WardIcon.Note),
        ("ELO source", WardIcon.Source),
        ("Games left", WardIcon.Clock),
        ("Player color", WardIcon.Players)
    )
    {
        AutoSize = true,
    };
    readonly Label ownerMessage = AppTheme.Label("This is you.", AppTheme.Small, AppTheme.Muted);
    readonly Label ratingCaption = AppTheme.Label("Your rating · separate from ELO", AppTheme.Small);
    readonly Label feedback = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly TextBox note = new()
    {
        Name = "ReviewPlayerNote",
        Multiline = true,
        MaxLength = 4000,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
    };
    readonly WardComboBox rating = new()
    {
        Name = "ReviewPersonalRating",
        Dock = DockStyle.Top,
        AccessibleName = "Your rating for this player",
    };
    readonly CheckBox avoid = new WardToggle
    {
        Name = "ReviewAvoid",
        Text = "Avoid locally",
        Anchor = AnchorStyles.Left,
    };
    readonly Button save = new WardButton
    {
        Name = "SaveReviewPlayer",
        Text = "Save player",
        AutoSize = true,
    };
    readonly Button result = new WardButton
    {
        Name = "OpenMatchEvidence",
        Text = "Match History",
        AutoSize = true,
    };
    readonly TableLayoutPanel teams = new()
    {
        Dock = DockStyle.Top,
        ColumnCount = 1,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
    };
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 1000 };
    BattleTag? editing;
    string? version;
    MatchReviewView? view;
    long notesRevision = -1;
    bool binding,
        dirty;
    public bool HasUnsavedEdits => dirty;
    internal string? DisplayedMatchId => view?.Id;
    protected override bool ShowWithoutActivation => true;

    sealed record PlayerRow(string Name, string Result, string Departure, string Rating, MatchReviewPlayer Player)
    {
        public string Overall => Player.Record?.Overall.ToString() ?? "—";
        public string WithYou => Player.Record?.WithOwner?.ToString() ?? "—";
        public string AgainstYou => Player.Record?.AgainstOwner?.ToString() ?? "—";
        public string Elo => Player.RosterElo;
        public bool Avoid { get; init; }
        public int? PersonalRating { get; init; }
    }

    string? selectedPlayer;

    // Local skill is an experimental setting, off by default.
    bool localSkill,
        advanced;
    MatchReviewPlayer? statsPlayer;

    public PostGameReviewForm(
        PlayerNotesStore notes,
        Func<MatchReviewView?> read,
        Action<string> openResult,
        bool localSkill = false,
        bool alwaysOnTop = true,
        Func<string, bool>? hasEvidence = null,
        bool advanced = false
    )
    {
        this.notes = notes;
        this.localSkill = localSkill;
        this.advanced = advanced;
        this.read = read;
        this.openResult = openResult;
        this.hasEvidence = hasEvidence;
        SetPinned(alwaysOnTop);
        Text = "LobbyWatch · Match review";
        Size = new(1180, 720);
        MinimumSize = new(980, 600);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AppTheme.Window(this);
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new(18),
            ColumnCount = 1,
            RowCount = 3,
        };
        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 48));
        header.AutoSize = true;
        root.Controls.Add(header, 0, 0);
        preferredEditorWidth = LogicalToDeviceUnits(300);
        reviewSplit = new WardSplit(label: "Resize teams and player review")
        {
            Name = "MatchReviewSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            FirstMinimum = AppTheme.Body.Height * 21,
            SecondMinimum = preferredEditorWidth,
            PreferredFirstSize = room => room - preferredEditorWidth,
        };
        teams.ColumnStyles.Add(new(SizeType.Percent, 100));
        var rosterScroll = new WardScrollPanel { Dock = DockStyle.Fill, AutoScroll = true };
        rosterScroll.Controls.Add(teams);
        var editor = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new(12),
            ColumnCount = 1,
            RowCount = 6,
            AutoScroll = true,
            BackColor = AppTheme.Surface,
        };
        editor.ColumnStyles.Add(new(SizeType.Percent, 100));
        editor.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + 12));
        editor.RowStyles.Add(new(SizeType.AutoSize));
        editor.RowStyles.Add(new(SizeType.Absolute, AppTheme.Small.Height + 10));
        editor.RowStyles.Add(new(SizeType.AutoSize));
        editor.RowStyles.Add(new(SizeType.Percent, 100));
        editor.RowStyles.Add(new(SizeType.AutoSize));
        identity.Dock = feedback.Dock = DockStyle.Fill;
        feedback.AutoSize = false;
        rating.AddPersonalRatings(" / ");
        rating.SelectedIndex = 0;
        editor.Controls.Add(identity, 0, 0);
        editor.Controls.Add(playerFacts, 0, 1);
        var caption = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        caption.Controls.AddRange([ownerMessage, ratingCaption]);
        editor.Controls.Add(caption, 0, 2);
        var choices = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
        };
        choices.ColumnStyles.Add(new(SizeType.Percent, 100));
        choices.ColumnStyles.Add(new(SizeType.AutoSize));
        choices.Controls.Add(rating, 0, 0);
        choices.Controls.Add(avoid, 1, 0);
        editor.Controls.Add(choices, 0, 3);
        note.AccessibleName = "Private note about this player";
        note.PlaceholderText = "Private note";
        var frame = new WardTextFrame(note) { Dock = DockStyle.Fill, Margin = new(0, 6, 0, 8) };
        frame.MinimumSize = new(0, frame.Padding.Vertical + 3 * note.Font.Height);
        editor.Controls.Add(frame, 0, 4);
        var commit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        commit.ColumnStyles.Add(new(SizeType.Percent, 100));
        commit.ColumnStyles.Add(new(SizeType.AutoSize));
        feedback.MinimumSize = new(0, 2 * AppTheme.Small.Height);
        feedback.AutoEllipsis = true;
        AppTheme.Button(save, primary: true);
        commit.Controls.Add(feedback, 0, 0);
        commit.Controls.Add(save, 1, 0);
        editor.Controls.Add(commit, 0, 5);
        reviewSplit.SetPanes(rosterScroll, editor);
        root.Controls.Add(reviewSplit, 0, 1);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
        };
        var done = new WardButton
        {
            Name = "DoneMatchReview",
            Text = "Done",
            AutoSize = true,
            MinimumSize = new(148, 34),
        };
        done.Click += (_, _) => Close();
        result.Click += (_, _) =>
        {
            // A replay can replace the observed game's history row while the review is open.
            RefreshReview();
            if (result.Enabled && view != null)
                openResult(view.Id);
        };
        actions.Controls.Add(done);
        actions.Controls.Add(result);
        root.Controls.Add(actions, 0, 2);
        Controls.Add(root);
        ControlHelp.Set(
            result,
            "Match History",
            "Open this game's Overview in Matches. Your review stays open with your player and draft selected.",
            () => "This game has no saved match record yet."
        );
        ControlHelp.Set(
            avoid,
            "Your local avoid list",
            "Flags this exact BattleTag in future lobbies. It does not kick, report or automatically ban anyone. Save player to keep the change."
        );
        ControlHelp.Set(
            save,
            "Save player review",
            "Save the selected player's personal rating, avoid flag and note together. These do not change match W/L or any ELO figure. Ctrl+S also saves."
        );
        note.TextChanged += (_, _) =>
        {
            if (!binding)
                dirty = true;
        };
        avoid.CheckedChanged += (_, _) =>
        {
            if (!binding)
                dirty = true;
        };
        rating.ChosenChanged += (_, _) =>
        {
            WardRosterPaint.NoteInk(note, rating.ChosenIndex);
            if (!binding)
                dirty = true;
        };
        save.Click += (_, _) => SavePlayer();
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S)
            {
                SavePlayer();
                e.SuppressKeyPress = true;
            }
        };
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing && !LeaveEditor())
                e.Cancel = true;
        };
        refresh.Tick += (_, _) =>
        {
            if (Visible)
                RefreshReview();
        };
        Shown += (_, _) => refresh.Start();
        AppTheme.Apply(this);
        // Reserve the toggle's unwrapped width before the rating takes the remaining space.
        avoid.Size = avoid.GetPreferredSize(Size.Empty);
        done.BackColor = AppTheme.SuccessSurface;
        done.FlatAppearance.MouseOverBackColor = AppTheme.SuccessHover;
        done.ForeColor = Color.White;
        // Open with nothing selected rather than silently focusing a team list,
        // which would highlight a player the editor is not showing.
        ActiveControl = done;
        LoadPlayer(null);
        RefreshReview();
    }

    public void RefreshReview()
    {
        var next = read();
        bool available = next is { Id.Length: > 0 } && (hasEvidence == null || hasEvidence(next.Id));
        if (result.Enabled != available)
            result.Enabled = available;
        if (next == null)
            return;
        if (
            view != null
            && next with { Players = view.Players } == view
            && next.Players.SequenceEqual(view.Players)
            && notesRevision == notes.Revision
        )
            return;
        view = next;
        notesRevision = notes.Revision;
        header.Render(next);
        int textWidth = next
            .Players.SelectMany(p =>
                new[]
                {
                    WardText.Measure(WardText.Fact("Departure", p.Departure)),
                    WardText.Measure(WardText.Fact("Personal result", p.Result)),
                    WardText.Measure(WardText.Fact(p.LastEloDate == null ? "Game ELO" : "Last known ELO", p.GameElo)),
                    p.Scoreboard?.Change == null
                        ? 0
                        : WardText.Measure(WardText.Fact("ELO source", LegionScoreboard.Source)),
                    WardText.Measure(WardText.Fact("Local skill", p.LocalSkill)),
                }
            )
            .DefaultIfEmpty()
            .Max();
        int preferred = Math.Max(
            LogicalToDeviceUnits(300),
            textWidth + AppTheme.Small.Height + LogicalToDeviceUnits(46)
        );
        if (preferredEditorWidth != preferred)
        {
            preferredEditorWidth = preferred;
            if (!reviewSplit.HasChosenShare)
                reviewSplit.PerformLayout();
        }
        teams.SuspendLayout();
        try
        {
            foreach (Control old in teams.Controls.Cast<Control>().ToArray())
            {
                teams.Controls.Remove(old);
                old.Dispose();
            }
            var grouped = next.Players.GroupBy(p => p.Team).OrderBy(g => g.Key).ToArray();
            teams.RowStyles.Clear();
            teams.RowCount = grouped.Length;
            for (int i = 0; i < grouped.Length; i++)
            {
                var group = grouped[i];
                var panel = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 1,
                    RowCount = 2,
                    Margin = Padding.Empty,
                };
                panel.ColumnStyles.Add(new(SizeType.Percent, 100));
                panel.RowStyles.Add(new(SizeType.Absolute, LogicalToDeviceUnits(27)));
                panel.RowStyles.Add(new(SizeType.Percent, 100));
                panel.Controls.Add(AppTheme.Label(next.TeamLabel(group.Key), AppTheme.Strong), 0, 0);
                var grid = new WardGrid
                {
                    Name = "ReviewTeam" + i,
                    Dock = DockStyle.Fill,
                    ReadOnly = true,
                    AutoGenerateColumns = false,
                    AllowUserToAddRows = false,
                    AllowUserToDeleteRows = false,
                    RowHeadersVisible = false,
                    MultiSelect = false,
                    SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                };
                // These grids are rebuilt after the form-wide theme pass, so they
                // must be themed here or they render as stock Windows tables.
                AppTheme.Grid(grid);
                grid.RowTemplate.Height = LogicalToDeviceUnits(35);
                grid.ColumnHeadersHeight = LogicalToDeviceUnits(32);
                grid.ColumnHeadersDefaultCellStyle.Padding = new(2, 3, 2, 3);
                grid.DefaultCellStyle.Padding = new(5, 3, 5, 3);
                // The detail pane shows the full departure time. Keep the roster label short.
                bool departures = group.Any(p =>
                    p.Departure is not ("Not yet available" or "Not recorded")
                    && !p.Departure.StartsWith("No early departure", StringComparison.Ordinal)
                );
                foreach (
                    var (heading, property, width) in new[]
                    {
                        ("Player", "Name", 60),
                        ("Result", "Result", 0),
                        ("Overall W/L", "Overall", 0),
                        ("Your W/L with", "WithYou", 0),
                        ("Your W/L vs.", "AgainstYou", 0),
                        ("ELO", "Elo", 0),
                        ("Rating", "Rating", 0),
                        ("Departure", "Departure", 0),
                    }
                )
                    grid.Columns.Add(
                        new DataGridViewTextBoxColumn
                        {
                            HeaderText = heading,
                            DataPropertyName = property,
                            // Short fixed-vocabulary columns size to their content; names and notes share the rest.
                            AutoSizeMode =
                                width == 0
                                    ? DataGridViewAutoSizeColumnMode.AllCells
                                    : DataGridViewAutoSizeColumnMode.Fill,
                            FillWeight = Math.Max(1, width),
                            MinimumWidth = LogicalToDeviceUnits(
                                property switch
                                {
                                    "Name" => 130,
                                    "Result" => 55,
                                    _ => 42,
                                }
                            ),
                            Visible = property switch
                            {
                                "WithYou" or "AgainstYou" or "Elo" => advanced,
                                "Departure" => departures,
                                _ => true,
                            },
                            SortMode = DataGridViewColumnSortMode.NotSortable,
                        }
                    );
                grid.Columns[1].DefaultCellStyle.Padding = new(10, 3, 10, 3);
                grid.AccessibleName = next.TeamLabel(group.Key) + " players";
                grid.DataSource = group
                    .Select(p =>
                    {
                        var saved = p.IsOwner || p.Identity == null ? null : notes.Find(p.Identity);
                        string departure = p.Departure.StartsWith("No early departure", StringComparison.Ordinal)
                            ? "—"
                            : p.Departure.Split(" at ", 2)[0];
                        string personalRating = PlayersForm.PersonalRatingText(p.IsOwner, saved);
                        return new PlayerRow(p.Name, p.Result, departure, personalRating, p)
                        {
                            Avoid = saved?.Avoid == true,
                            PersonalRating = saved?.PersonalRating,
                        };
                    })
                    .ToArray();
                grid.CellPainting += (_, e) =>
                {
                    if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not PlayerRow row)
                        return;
                    string property = grid.Columns[e.ColumnIndex].DataPropertyName;
                    if (row.Player.IsOwner && property == "Rating")
                        WardRosterPaint.OwnerRating(e);
                    else if (property == "Result")
                        WardRosterPaint.Badge(e, row.Result, MatchOverview.OutcomeColor(row.Result));
                    else if (property == "Name")
                    {
                        e.PaintBackground(e.ClipBounds, true);
                        var r = e.CellBounds;
                        var runs = WardText.Player(row.Name, row.Player.IsOwner);
                        int inset = LogicalToDeviceUnits(5),
                            avatar = LogicalToDeviceUnits(28);
                        if (row.Player.ColorIndex.HasValue)
                        {
                            r = WardRosterPaint.DrawPlayerColor(
                                e.Graphics!,
                                Rectangle.Inflate(r, -inset, 0),
                                row.Player.ColorIndex
                            );
                            inset = 0;
                        }
                        if (!row.Player.ColorIndex.HasValue && r.Width >= WardText.Measure(runs) + avatar + 4 * inset)
                        {
                            WardRosterPaint.Avatar(
                                e.Graphics!,
                                row.Name,
                                new(r.X + inset, r.Y + (r.Height - avatar) / 2, avatar, avatar),
                                row.Avoid
                            );
                            inset += avatar + LogicalToDeviceUnits(6);
                        }
                        else if (row.Avoid)
                        {
                            int icon = LogicalToDeviceUnits(14);
                            WardPaint.Icon(
                                e.Graphics!,
                                WardIcon.Warning,
                                new(r.X + inset, r.Y + (r.Height - icon) / 2, icon, icon),
                                AppTheme.Warning
                            );
                            inset += icon + LogicalToDeviceUnits(3);
                        }
                        WardText.Draw(
                            e.Graphics!,
                            new Rectangle(r.X + inset, r.Y, r.Width - inset - 3, r.Height),
                            runs
                        );
                        e.Handled = true;
                    }
                };
                grid.CellFormatting += (_, e) =>
                {
                    if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not PlayerRow row)
                        return;
                    string property = grid.Columns[e.ColumnIndex].DataPropertyName;
                    if (property == "Rating")
                        WardRosterPaint.RatingColors(e.CellStyle, row.PersonalRating);
                    grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText = property switch
                    {
                        "Departure" => row.Player.Departure,
                        "Overall" => "This player's wins and losses in your match history.",
                        "WithYou" => "Your wins and losses when you played on the same team as this player.",
                        "AgainstYou" => "Your wins and losses when you played against this player.",
                        "Elo" => row.Player.EloHelp,
                        "Name" => WardRosterPaint.WithColorName(row.Name, row.Player.ColorIndex)
                            + (row.Avoid ? " · on your Avoid list" : ""),
                        _ => "",
                    };
                };
                grid.CellClick += (_, e) =>
                {
                    if (e.RowIndex >= 0 && grid.Rows[e.RowIndex].DataBoundItem is PlayerRow row)
                        Choose(row.Player);
                };
                grid.KeyUp += (_, e) =>
                {
                    if (
                        e.KeyCode is Keys.Enter or Keys.Up or Keys.Down
                        && grid.CurrentRow?.DataBoundItem is PlayerRow row
                    )
                        Choose(row.Player);
                };
                // A grid selects its first row whenever it (re)binds. Keep the
                // highlight tied to the player actually loaded in the editor.
                grid.DataBindingComplete += (_, _) => SyncSelection();
                // Moving the keyboard into a team picks its highlighted player,
                // so a highlighted row always means "this is who you are editing".
                grid.Enter += (_, _) =>
                    BeginInvoke(() =>
                    {
                        if (!grid.IsDisposed && grid.Focused && grid.CurrentRow?.DataBoundItem is PlayerRow row)
                            Choose(row.Player);
                    });
                panel.Controls.Add(grid, 0, 1);
                teams.RowStyles.Add(
                    new(
                        SizeType.Absolute,
                        LogicalToDeviceUnits(35)
                            + grid.ColumnHeadersHeight
                            + group.Count() * grid.RowTemplate.Height
                            + SystemInformation.HorizontalScrollBarHeight
                    )
                );
                teams.Controls.Add(panel, 0, i);
            }
        }
        finally
        {
            teams.ResumeLayout(true);
        }
        if (selectedPlayer != null)
        {
            var updated = next.Players.FirstOrDefault(p => p.Name == selectedPlayer);
            if (!dirty || updated == null || updated.IsOwner)
                LoadPlayer(updated);
            else
            {
                statsPlayer = updated;
                RenderStats();
            }
        }
        SyncSelection();
    }

    internal void SetAdvanced(bool enabled)
    {
        if (advanced == enabled)
            return;
        advanced = enabled;
        notesRevision = -1;
        RefreshReview();
    }

    void SyncSelection()
    {
        foreach (var grid in teams.Controls.Cast<Control>().SelectMany(panel => panel.Controls.OfType<DataGridView>()))
        {
            var match =
                selectedPlayer == null
                    ? null
                    : grid
                        .Rows.Cast<DataGridViewRow>()
                        .FirstOrDefault(row =>
                            row.DataBoundItem is PlayerRow item && item.Player.Name == selectedPlayer
                        );
            if (match == null)
            {
                grid.ClearSelection();
                grid.CurrentCell = null;
            }
            else if (!match.Selected || grid.CurrentCell?.RowIndex != match.Index)
            {
                grid.CurrentCell = match.Cells[0];
                match.Selected = true;
            }
        }
    }

    void Choose(MatchReviewPlayer player)
    {
        if (player.Name != selectedPlayer && LeaveEditor())
            LoadPlayer(player);
        SyncSelection();
    }

    void RenderStats()
    {
        playerFacts.SetLabel(2, statsPlayer?.LastEloDate != null ? "Last known ELO" : "Game ELO");
        playerFacts.ShowFacts(
            statsPlayer?.Result ?? "",
            statsPlayer?.Departure ?? "",
            statsPlayer?.GameElo ?? "",
            localSkill && statsPlayer != null ? statsPlayer.LocalSkill : "",
            statsPlayer?.Scoreboard?.Change != null ? LegionScoreboard.Source : "",
            statsPlayer?.Record?.GamesLeft.ToString() ?? "",
            WardRosterPaint.ColorName(statsPlayer?.ColorIndex)
        );
        playerFacts.Stack();
        playerFacts.SetDetail(2, statsPlayer?.EloHelp ?? "");
    }

    internal void SetLocalSkill(bool enabled)
    {
        if (localSkill == enabled)
            return;
        localSkill = enabled;
        RenderStats();
    }

    void LoadPlayer(MatchReviewPlayer? player)
    {
        binding = true;
        try
        {
            editing = player?.IsOwner == true ? null : player?.Identity;
            selectedPlayer = player?.Name;
            var saved = editing == null ? null : notes.Find(editing);
            version = saved?.Version;
            identity.SetRuns(
                player == null ? [new("Select a player", TextRole.Value)] : WardText.Player(player.Name, player.IsOwner)
            );
            statsPlayer = player;
            RenderStats();
            note.Text = saved?.Note ?? "";
            avoid.Checked = saved?.Avoid ?? false;
            rating.SelectedIndex = editing == null ? -1 : saved?.PersonalRating ?? 0;
            WardRosterPaint.NoteInk(note, rating.ChosenIndex);
            foreach (Control field in new Control[] { rating, avoid, note.Parent!, save, ratingCaption })
                field.SetVisible(editing != null);
            note.Enabled = avoid.Enabled = rating.Enabled = save.Enabled = editing != null;
            ownerMessage.SetVisible(player?.IsOwner == true);
            feedback.SetVisible(player != null && !player.IsOwner);
            feedback.Text =
                player != null && editing == null
                    ? "No full BattleTag available; this player cannot be saved reliably."
                    : "Ctrl+S to save";
            dirty = false;
        }
        finally
        {
            binding = false;
        }
    }

    bool SavePlayer()
    {
        if (editing == null)
            return true;
        if (read()?.Players.FirstOrDefault(p => p.Identity == editing) is not { IsOwner: false })
        {
            RefreshReview();
            return false;
        }
        try
        {
            var saved = notes.SaveWithRating(
                editing,
                note.Text,
                avoid.Checked,
                rating.ChosenIndex > 0 ? rating.ChosenIndex : null,
                version
            );
            version = saved.Version;
            dirty = false;
            RefreshReview();
            feedback.Text = "Saved locally.";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            feedback.Text = e.Message;
            return false;
        }
    }

    bool LeaveEditor()
    {
        if (!dirty)
            return true;
        var answer = MessageBox.Show(
            this,
            "Save your player review before leaving it?",
            "Unsaved player review",
            MessageBoxButtons.YesNoCancel
        );
        if (answer == DialogResult.Cancel)
            return false;
        if (answer == DialogResult.Yes)
            return SavePlayer();
        dirty = false;
        return true;
    }

    internal bool CanLeaveEditor() => LeaveEditor();

    internal void DiagnosticSelectPlayer(MatchReviewPlayer player) => Choose(player);

    internal bool DiagnosticSavePlayer() => SavePlayer();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            refresh.Dispose();
        base.Dispose(disposing);
    }
}
