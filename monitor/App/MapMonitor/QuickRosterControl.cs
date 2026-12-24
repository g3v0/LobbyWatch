using System.ComponentModel;
using LobbyWatch;
using Wc3.SimpleApi;

internal sealed record QuickPlayer(
    string Name,
    BattleTag? Identity,
    bool Avoid,
    bool IsOwner,
    int? Rating,
    string Team,
    string TeamResult,
    string Result,
    int? ColorIndex,
    string Note,
    string Elo,
    bool LastElo,
    string EloHelp
)
{
    internal bool Compact { get; init; }
    internal bool StartsTeam { get; init; }
    internal int TeamIndex { get; init; }
    internal int? Slot { get; init; }
    internal bool Empty { get; init; }
    internal bool Editable { get; init; }
    public string Summary =>
        Empty
            ? WardRosterPaint.WithColorName($"Empty\n{Team}", ColorIndex)
            : string.Join(
                "\n",
                new[]
                {
                    Name,
                    WardRosterPaint.WithColorName(
                        string.Join(" · ", new[] { Team, Result }.Where(s => s.Length > 0)),
                        ColorIndex
                    ),
                    IsOwner ? "(You)" : "",
                    Avoid ? "Avoid" : "",
                    Rating is int n ? $"{n}/5" : "",
                    Elo.Length > 0 ? (LastElo ? "Last ELO " : "Game ELO ") + Elo : "ELO unavailable",
                    Note,
                    EloHelp,
                }.Where(s => s.Length > 0)
            );
}

internal sealed record QuickRosterUpdate(
    bool Simple,
    string? VisitId,
    PlayerOwner Owner,
    QuickPlayer[] Rows,
    string PlayerHeading,
    string ColumnHeader,
    bool EmptyGame,
    string ContextText,
    string EmptyMessage,
    bool ShowEmptyAction,
    bool EmptyActionPaused
);

internal sealed class QuickRosterControl : Panel
{
    readonly BindingList<QuickPlayer> rows = new();
    readonly Panel listView = new() { Dock = DockStyle.Fill };
    readonly Panel editorView = new() { Dock = DockStyle.Fill, Visible = false };
    readonly TextBox noteInput = new()
    {
        Name = "QuickNote",
        AccessibleName = "Private note",
        PlaceholderText = "Private note",
        Multiline = true,
        MaxLength = 4000,
        Dock = DockStyle.Fill,
    };
    readonly WardComboBox ratingInput = new()
    {
        Name = "QuickRating",
        AccessibleName = "Your rating",
        Font = AppTheme.Body,
    };
    readonly WardToggle avoidInput = new()
    {
        Name = "QuickAvoid",
        Text = "Avoid",
        AutoSize = true,
    };
    readonly WardText identityLabel = new() { Dock = DockStyle.Top, Height = 28 };
    readonly TextBox searchBox = new()
    {
        Name = "QuickPlayerSearch",
        PlaceholderText = "Find a BattleTag…",
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
    };
    readonly DataGridView rosterGrid = new WardGrid()
    {
        Name = "QuickPlayers",
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AutoGenerateColumns = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        ColumnHeadersVisible = true,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    readonly Label contextLabel = AppTheme.Label("", AppTheme.Small, AppTheme.Muted);
    readonly WardCard emptyCard = new() { Dock = DockStyle.Fill, BackColor = AppTheme.Inset };
    readonly Label emptyLabel = AppTheme.Label("", AppTheme.Strong, AppTheme.Ink);
    readonly Control searchInput;
    readonly WardButton editButton;
    readonly WardButton emptyAction;

    readonly Func<bool> isAdvanced;
    readonly Func<PlayerNotesStore?> getNotes;
    readonly Func<BattleTag, bool> isOwner;
    readonly Action onChanged;
    readonly Action onEditingOpened;
    readonly Action onEditingClosed;

    BattleTag? editingTag;
    string? editingVersion;
    string? editorVisit;
    string? currentVisit;
    string playerHeading = "Player";
    bool? emptyActionPaused;

    sealed record QuickDraft(string Note, int Rating, bool Avoid, string? Version);

    QuickDraft? initialRecord;
    readonly Dictionary<string, QuickDraft> drafts = new();

    internal bool IsEditing => editingTag != null;
    internal string SearchText => searchBox.Text;
    internal bool RosterVisible => rosterGrid.Visible;
    internal BindingList<QuickPlayer> Rows => rows;

    internal QuickRosterControl(
        Func<string, Action, WardButton> createButton,
        Func<bool> isAdvanced,
        Func<PlayerNotesStore?> getNotes,
        Func<BattleTag, bool> isOwner,
        Action onChanged,
        Action onEditingOpened,
        Action onEditingClosed,
        Action onEmptyAction,
        string initialEmptyText
    )
    {
        this.isAdvanced = isAdvanced;
        this.getNotes = getNotes;
        this.isOwner = isOwner;
        this.onChanged = onChanged;
        this.onEditingOpened = onEditingOpened;
        this.onEditingClosed = onEditingClosed;

        Name = "PlayerLookup";
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = AppTheme.Surface;
        emptyLabel.Text = initialEmptyText;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        contextLabel.AutoSize = true;
        contextLabel.Margin = new(3, 2, 0, 0);
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(contextLabel, 0, 2);
        layout.SetColumnSpan(contextLabel, 2);
        searchInput = AppTheme.ClearableSearchField(searchBox, "ClearQuickSearch");
        searchInput.MinimumSize = new(1, 36);
        layout.Controls.Add(searchInput, 0, 0);
        searchBox.TextChanged += (_, _) => onChanged();

        rosterGrid.Columns.Add(
            new DataGridViewTextBoxColumn
            {
                CellTemplate = new MainForm.QuickPlayerCell(),
                DataPropertyName = nameof(QuickPlayer.Summary),
                SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            }
        );
        rosterGrid.DataSource = rows;
        AppTheme.Grid(rosterGrid);
        rosterGrid.ColumnHeadersHeight = Math.Max(
            AppTheme.ChipFont.Height + rosterGrid.LogicalToDeviceUnits(8),
            rosterGrid.LogicalToDeviceUnits(26)
        );
        rosterGrid.BackgroundColor = AppTheme.Rail;
        rosterGrid.CellBorderStyle = DataGridViewCellBorderStyle.None;
        rosterGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        rosterGrid.CellPainting += (_, e) =>
        {
            if (e.ColumnIndex < 0)
                return;
            if (e.RowIndex == -1)
                MainForm.DrawQuickHeadings(
                    e.Graphics!,
                    e.CellBounds,
                    rosterGrid.DeviceDpi,
                    !isAdvanced(),
                    playerHeading
                );
            else if (rosterGrid.Rows[e.RowIndex].DataBoundItem is QuickPlayer row)
                MainForm.LayoutQuickPlayer(
                    row,
                    e.CellBounds,
                    rosterGrid.DeviceDpi,
                    e.Graphics,
                    e.State.HasFlag(DataGridViewElementStates.Selected)
                );
            else
                return;
            e.Handled = true;
        };

        QuickPlayer? PencilAt(DataGridViewCellMouseEventArgs e)
        {
            if (
                e.RowIndex < 0
                || e.RowIndex >= rosterGrid.RowCount
                || e.ColumnIndex != 0
                || rosterGrid.Rows[e.RowIndex].DataBoundItem is not QuickPlayer { Compact: true, Editable: true } row
            )
                return null;
            var bounds = new Rectangle(0, 0, rosterGrid.Columns[0].Width, rosterGrid.Rows[e.RowIndex].Height);
            return MainForm.QuickEditBounds(bounds, row.StartsTeam, rosterGrid.DeviceDpi).Contains(e.Location)
                ? row
                : null;
        }
        rosterGrid.CellMouseMove += (_, e) =>
            rosterGrid.Cursor = PencilAt(e) != null ? Cursors.Hand : Cursors.Default;
        rosterGrid.CellMouseLeave += (_, _) => rosterGrid.Cursor = Cursors.Default;
        rosterGrid.CellMouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && PencilAt(e) is { } row)
                EditPlayer(row);
        };
        rosterGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && rosterGrid.Rows[e.RowIndex].DataBoundItem is QuickPlayer row)
                EditPlayer(row);
        };
        rosterGrid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && rosterGrid.CurrentRow?.DataBoundItem is QuickPlayer row)
            {
                EditPlayer(row);
                e.Handled = true;
            }
        };

        var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        body.Controls.Add(rosterGrid);
        WardScrollTrack.Attach(rosterGrid);

        emptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        emptyLabel.AutoSize = true;
        emptyLabel.Dock = DockStyle.Fill;
        emptyLabel.BackColor = AppTheme.Inset;
        emptyLabel.Padding = new(16, emptyLabel.LogicalToDeviceUnits(42), 16, 8);
        emptyLabel.Paint += (_, e) =>
        {
            int size = emptyLabel.LogicalToDeviceUnits(28);
            int top = Math.Max(4, emptyLabel.LogicalToDeviceUnits(6));
            WardPaint.Icon(
                e.Graphics,
                WardIcon.Players,
                new((emptyLabel.Width - size) / 2, top, size, size),
                AppTheme.Info
            );
        };
        emptyAction = createButton("Check downloaded maps…", onEmptyAction);
        emptyAction.Name = "QuickEmptyAction";
        emptyAction.Anchor = AnchorStyles.None;
        emptyAction.Margin = new(0, 6, 0, 0);
        emptyAction.Visible = false;
        var emptyLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = AppTheme.Inset,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
        };
        emptyLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        emptyLayout.RowStyles.Add(new(SizeType.Percent, 50));
        emptyLayout.RowStyles.Add(new(SizeType.AutoSize));
        emptyLayout.RowStyles.Add(new(SizeType.AutoSize));
        emptyLayout.RowStyles.Add(new(SizeType.Percent, 50));
        emptyLayout.Controls.Add(emptyLabel, 0, 1);
        emptyLayout.Controls.Add(emptyAction, 0, 2);
        emptyCard.Controls.Add(emptyLayout);
        body.Controls.Add(emptyCard);
        layout.Controls.Add(body, 0, 1);
        layout.SetColumnSpan(body, 2);

        editButton = createButton("", () =>
        {
            if (rosterGrid.CurrentRow?.DataBoundItem is QuickPlayer row)
                EditPlayer(row);
        });
        editButton.AccessibleName = "Edit player";
        ControlHelp.Set(editButton, "Edit player", "Edit the selected player's private note, rating and Avoid flag.");
        rosterGrid.CurrentCellChanged += (_, _) =>
            editButton.Enabled = rosterGrid.CurrentRow?.DataBoundItem is QuickPlayer { Editable: true };
        editButton.Enabled = false;
        editButton.Symbol = WardIcon.Edit;
        editButton.Dock = DockStyle.Fill;
        editButton.AutoSize = true;
        editButton.Margin = new(0, 3, 0, 3);
        layout.Controls.Add(editButton, 1, 0);
        listView.Controls.Add(layout);
        Controls.Add(listView);

        ratingInput.AddPersonalRatings(" / ");
        ratingInput.Width =
            ratingInput.Items.Cast<string>().Max(value => TextRenderer.MeasureText(value, ratingInput.Font).Width)
            + ratingInput.LogicalToDeviceUnits(52);
        ratingInput.ChosenChanged += (_, _) => WardRosterPaint.NoteInk(noteInput, ratingInput.ChosenIndex);
        var fields = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        fields.Controls.AddRange([ratingInput, avoidInput]);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        var save = createButton("Save player", SavePlayer);
        AppTheme.Button(save, primary: true);
        actions.Controls.Add(save);
        actions.Controls.Add(createButton("Cancel", () =>
            {
                CloseEditor();
                onChanged();
            }));
        var noteFrame = new WardCard { Dock = DockStyle.Fill, Padding = new(10) };
        noteInput.BorderStyle = BorderStyle.None;
        noteFrame.Controls.Add(noteInput);
        var caption = AppTheme.Label("Private note", AppTheme.Small, AppTheme.Muted);
        caption.Dock = DockStyle.Top;
        caption.Height = caption.Font.Height + LogicalToDeviceUnits(10);
        editorView.Controls.AddRange([noteFrame, caption, fields, identityLabel, actions]);
        Controls.Add(editorView);
    }

    internal void FocusRoster() => rosterGrid.Focus();

    internal void AutoResizeRows() =>
        rosterGrid.AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders);

    internal void ApplyMode(bool advanced)
    {
        rosterGrid.AccessibleName = advanced
            ? "Players, personal ratings and game ELO"
            : "Players, personal ratings, game ELO and notes";
        rosterGrid.AccessibleDescription = advanced
            ? ""
            : "Choose the pencil or press Enter to rate a player or edit a private note.";
    }

    internal void SetNotesUnavailable(string errorMessage)
    {
        foreach (var target in new Control[] { rosterGrid, contextLabel, emptyLabel })
            ControlHelp.Set(target, "Saved notes unavailable", errorMessage + " The original file has been kept.");
    }

    void EditPlayer(QuickPlayer row)
    {
        var notes = getNotes();
        if (!row.Editable || row.Identity == null || notes == null)
            return;
        var saved = notes.Find(row.Identity);
        editingTag = row.Identity;
        editorVisit = currentVisit;
        bool restoring = drafts.TryGetValue(row.Identity.Key, out var draft);
        editingVersion = restoring ? draft!.Version : saved?.Version;
        initialRecord = new(saved?.Note ?? "", saved?.PersonalRating ?? 0, saved?.Avoid ?? false, saved?.Version);
        identityLabel.SetRuns(WardText.Player(row.Name));
        ratingInput.SelectedIndex = draft?.Rating ?? saved?.PersonalRating ?? 0;
        avoidInput.Checked = draft?.Avoid ?? saved?.Avoid ?? false;
        noteInput.Text = draft?.Note ?? saved?.Note ?? "";
        WardRosterPaint.NoteInk(noteInput, ratingInput.ChosenIndex);
        listView.SetVisible(false);
        editorView.SetVisible(true);
        editorView.BringToFront();
        onEditingOpened();
        noteInput.Focus();
    }

    void SavePlayer()
    {
        var notes = getNotes();
        if (
            editingTag == null
            || notes == null
            || !rows.Any(r => r.Identity == editingTag && !r.IsOwner)
            || isOwner(editingTag)
        )
            return;
        notes.SaveWithRating(
            editingTag,
            noteInput.Text,
            avoidInput.Checked,
            ratingInput.ChosenIndex > 0 ? ratingInput.ChosenIndex : null,
            editingVersion
        );
        CloseEditor();
        onChanged();
    }

    void CloseEditor()
    {
        if (editingTag != null)
            drafts.Remove(editingTag.Key);
        editingTag = null;
        editorView.SetVisible(false);
        listView.SetVisible(true);
        onEditingClosed();
    }

    internal bool ApplyUpdate(QuickRosterUpdate update)
    {
        currentVisit = update.VisitId;
        if (editingTag != null)
        {
            if (
                editorVisit == currentVisit
                && !update.Owner.IsOwner(editingTag)
                && !update.Rows.Any(r => r.Identity == editingTag && r.IsOwner)
            )
                return false;
            var previousTag = editingTag;
            var draft = new QuickDraft(noteInput.Text, ratingInput.ChosenIndex, avoidInput.Checked, editingVersion);
            CloseEditor();
            if (draft != initialRecord && !update.Owner.IsOwner(previousTag) && editorVisit != currentVisit)
                drafts[previousTag.Key] = draft;
        }
        playerHeading = update.PlayerHeading;
        if (rosterGrid.Columns[0].HeaderText != update.ColumnHeader)
            rosterGrid.Columns[0].HeaderText = update.ColumnHeader;
        rosterGrid.SyncRows(rows, update.Rows, p => p.Empty ? p.Slot!.Value : p.Identity?.Key ?? p.Name);
        foreach (DataGridViewRow gridRow in rosterGrid.Rows)
            if (gridRow.DataBoundItem is QuickPlayer row)
                gridRow.Cells[0].ToolTipText = row.Summary;
        searchInput.SetVisible(!update.Simple && !update.EmptyGame);
        editButton.SetVisible(!update.Simple && !update.EmptyGame);
        contextLabel.Text = update.ContextText;
        contextLabel.SetVisible(!update.Simple && !update.EmptyGame && update.ContextText.Length > 0);
        emptyLabel.Text = update.EmptyMessage;
        if (update.ShowEmptyAction)
        {
            if (emptyActionPaused != update.EmptyActionPaused)
            {
                emptyActionPaused = update.EmptyActionPaused;
                emptyAction.Text = update.EmptyActionPaused ? "Resume monitoring" : "Check downloaded maps…";
                emptyAction.Symbol = update.EmptyActionPaused ? WardIcon.Guard : WardIcon.Review;
                AppTheme.Button(emptyAction, primary: update.EmptyActionPaused);
            }
        }
        emptyAction.SetVisible(update.ShowEmptyAction);
        emptyCard.SetVisible(update.Rows.Length == 0);
        if (update.Rows.Length == 0)
            emptyCard.BringToFront();
        return true;
    }
}
