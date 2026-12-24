using LobbyWatch;

internal sealed class MenuMessagesForm : WorkspaceForm
{
    readonly MenuObserver observer;
    readonly ShutdownLog? shutdown;
    readonly StatusFact lastExit = new("Last Warcraft exit", WardIcon.Clock);
    readonly Button exitDetails;
    ShutdownReport exitReport = ShutdownReport.Empty;
    int shownExitRevision = -1;
    bool readingExit;
    readonly StatusFact game = new("Game", WardIcon.Map);
    readonly StatusFact detail = new("Status", WardIcon.Source);
    readonly StatusFact connection = new("Connection", WardIcon.Guard);
    readonly TextBox filter = new()
    {
        Name = "MessageSearch",
        AccessibleName = "Filter messages",
        PlaceholderText = "Filter message type or summary",
    };
    internal override Control ActiveSearch => filter;
    readonly Button copyMessage,
        export,
        clear;
    readonly Label messageTitle = AppTheme.Label("Select a message to inspect it", AppTheme.Strong, AppTheme.Muted);
    readonly TextBox body = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        WordWrap = true,
        BorderStyle = BorderStyle.None,
        BackColor = AppTheme.Surface,
        Font = AppTheme.Mono,
    };
    readonly DataGridView grid = new WardGrid()
    {
        Dock = DockStyle.Fill,
        AutoGenerateColumns = false,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 500 };
    IReadOnlyList<MenuMessage> displayed = [];
    IReadOnlyList<MenuMessage> frozen = [],
        retained = [];
    bool paused;
    readonly System.ComponentModel.BindingList<MenuMessage> messages = new();
    MenuMessage? inspected;
    bool syncing;
    bool expired;
    bool resourcesDisposed;

    public MenuMessagesForm(
        MenuObserver observer,
        bool detectionEnabled,
        Action<bool> setDetection,
        ShutdownLog? shutdown = null,
        Action<IWin32Window, IEnumerable<EvidenceBlock>>? showExit = null
    )
    {
        this.observer = observer;
        this.shutdown = shutdown;
        Text = "Game status and messages";
        Size = new(1060, 760);
        MinimumSize = new(850, 600);
        StartPosition = FormStartPosition.CenterParent;
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            Padding = new(20, 12, 20, 12),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        // Keep live text in its own measured rows, clear of the filter and actions.
        var facts = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
        };
        facts.ColumnStyles.Add(new(SizeType.Percent, 60));
        facts.ColumnStyles.Add(new(SizeType.Percent, 40));
        facts.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + 6));
        facts.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + 6));
        facts.RowStyles.Add(new(SizeType.Absolute, AppTheme.Body.Height + 6));
        facts.Controls.Add(game, 0, 0);
        facts.Controls.Add(connection, 1, 0);
        facts.Controls.Add(detail, 0, 1);
        facts.SetColumnSpan(detail, 2);
        facts.Controls.Add(lastExit, 0, 2);
        facts.SetColumnSpan(lastExit, 2);
        layout.Controls.Add(facts, 0, 1);
        var options = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = Padding.Empty,
        };
        var enabled = new WardToggle
        {
            Text = "Automatic game-state detection",
            AutoSize = true,
            Checked = detectionEnabled,
        };
        var full = new WardToggle
        {
            Name = "FullMessageBodies",
            Text = "Full bodies (may include private chat/account data)",
            AutoSize = true,
            Checked = false,
        };
        enabled.CheckedChanged += (_, _) => setDetection(enabled.Checked);
        full.CheckedChanged += (_, _) =>
        {
            observer.IncludeFullBodies = full.Checked;
            displayed = [];
            frozen = [];
            inspected = null;
            body.Clear();
            RefreshMessages(true);
        };
        options.Controls.Add(enabled);
        options.Controls.Add(full);
        layout.Controls.Add(options, 0, 2);
        var privacy = AppTheme.Label(
            "Full bodies apply to future messages only. Switching this option clears the buffer. Leaving this view turns it off.",
            AppTheme.Small,
            AppTheme.Muted
        );
        privacy.AutoSize = true;
        privacy.Margin = new(3, 0, 0, 6);
        layout.Controls.Add(privacy, 0, 3);
        var pause = new WardButton
        {
            Name = "PauseMessages",
            Text = "Pause view",
            AutoSize = true,
        };
        ControlHelp.Set(
            pause,
            "Pause or resume this view",
            "Freeze the displayed messages so you can inspect them. Collection and automatic monitoring continue. Resume to see recent messages again."
        );
        ControlHelp.Set(
            enabled,
            "Automatic game-state detection",
            "Use observed game state to control automatic map work, including pausing checks during loading and gameplay."
        );
        ControlHelp.Set(
            full,
            "Include full message bodies",
            "Include complete bodies for future messages. These may contain private chat or account data. Changing this option clears the buffer; leaving this view turns it off."
        );
        pause.Click += (_, _) =>
        {
            paused = !paused;
            frozen = paused ? retained : [];
            pause.Text = paused ? "Resume view" : "Pause view";
            RefreshMessages(true);
        };
        Button Action(string caption, string help, Action callback)
        {
            var button = new WardButton { Text = caption, AutoSize = true };
            ControlHelp.Set(button, caption.TrimEnd('…'), help);
            button.Click += (_, _) =>
            {
                try
                {
                    callback();
                }
                catch (Exception e)
                {
                    MessageBox.Show(this, e.Message, Text);
                }
            };
            return button;
        }
        clear = Action(
            "Clear buffer",
            "Empty the in-memory buffer of up to 200 messages or 4 MiB. Previously exported files are kept and new messages can still arrive.",
            () =>
            {
                observer.ClearMessages();
                displayed = [];
                frozen = [];
                inspected = null;
                body.Clear();
                RefreshMessages(true);
            }
        );
        copyMessage = Action(
            "Copy message",
            "Copy the selected message as JSON to the clipboard. Full bodies can include private information when that option is enabled.",
            () =>
            {
                if (inspected is { } item)
                    Clipboard.SetText(LobbyWatch.Json.Write(item));
            }
        );
        export = Action(
            "Export visible…",
            "Save the currently displayed, filtered messages to a local log file. Review full bodies for private information before sharing the file.",
            () =>
            {
                using var dialog = new SaveFileDialog
                {
                    Filter = "Message log|*.jsonl",
                    FileName = "wc3-menu-messages-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".jsonl",
                };
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    File.WriteAllLines(dialog.FileName, displayed.Select(LobbyWatch.Json.Write));
            }
        );
        var typeCounts = Action(
            "Type counts",
            "Show how many messages of each type the observer has counted. This helps diagnose whether game-state messages are arriving.",
            () =>
            {
                using var counts = new Form
                {
                    Text = "Message type counts",
                    Size = new(540, 600),
                    StartPosition = FormStartPosition.CenterParent,
                };
                counts.Controls.Add(
                    new TextBox
                    {
                        Dock = DockStyle.Fill,
                        Multiline = true,
                        ReadOnly = true,
                        BorderStyle = BorderStyle.None,
                        BackColor = AppTheme.Surface,
                        ScrollBars = ScrollBars.Vertical,
                        Text = string.Join(
                            "\r\n",
                            observer.Counts.OrderByDescending(p => p.Value).Select(p => $"{p.Key}: {p.Value}")
                        ),
                    }
                );
                AppTheme.Window(counts);
                AppTheme.Apply(counts);
                counts.ShowDialog(this);
            }
        );
        exitDetails = Action(
            "Exit details…",
            "Review the last observed Warcraft exit, including socket and overlay events. Copy the timeline without including game messages.",
            () => showExit?.Invoke(TopLevelControl ?? this, ExitDetails(exitReport))
        );
        exitDetails.Name = "LastExitDetails";
        exitDetails.Enabled = false;
        lastExit.ShowValue(shutdown == null ? "No exit recorded yet" : "Reading local diagnostics…");
        layout.Controls.Add(TitleRow("Game status"), 0, 0);
        var actions = CommandRow(AppTheme.ClearableSearchField(filter, "ClearMessageSearch"), pause, export);
        actions.Margin = new(0, 0, 0, 4);
        layout.Controls.Add(actions, 0, 4);
        AppTheme.Grid(grid);
        foreach (
            var (title, property, weight) in new[]
            {
                ("Time", "LocalTime", 16f),
                ("Direction", "Direction", 18f),
                ("Message", "Type", 28f),
                ("Summary", "Summary", 38f),
            }
        )
            grid.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    HeaderText = title,
                    DataPropertyName = property,
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = weight,
                }
            );
        grid.CellFormatting += (_, e) =>
        {
            if (e.Value is string text && text.Contains('|'))
                e.Value = GameText.Plain(text);
        };
        grid.DataSource = messages;
        grid.CurrentCellChanged += (_, _) =>
        {
            if (!syncing && grid.CurrentRow?.DataBoundItem is MenuMessage item)
                ShowMessage(item, false);
        };
        var gridCard = new WardCard { Padding = new(8) };
        gridCard.Controls.Add(grid);
        var bodyCard = new WardCard { Padding = new(12, 4, 12, 10) };
        var header = CommandRow(messageTitle, copyMessage);
        header.Dock = DockStyle.Top;
        bodyCard.Controls.Add(body);
        bodyCard.Controls.Add(header);
        var split = new WardSplit(stacked: true, label: "Resize message list and selected message")
        {
            Name = "MessagesSplit",
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            PreferredFirstSize = room =>
                GridPaneHeight(grid, gridCard, (int)(room * 0.52) + grid.RowTemplate.Height / 2),
            FirstMinimum = grid.ColumnHeadersHeight + grid.RowTemplate.Height * 2 + gridCard.Padding.Vertical,
            SecondMinimum = AppTheme.Body.Height * 7,
        };
        split.SetPanes(gridCard, bodyCard);
        layout.Controls.Add(split, 0, 5);
        layout.Controls.Add(ActionFooter("GameStatusFooter", [clear], [typeCounts, exitDetails]), 0, 6);
        Controls.Add(layout);
        AppTheme.Window(this);
        AppTheme.Apply(this);
        AppTheme.Button(clear, danger: true);
        filter.TextChanged += (_, _) => RefreshMessages(true);
        timer.Tick += (_, _) =>
        {
            if (Visible)
                RefreshTick();
        };
        timer.Start();
        RefreshMessages(true);
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
                full.Checked = false;
            else
                RefreshExit();
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            timer.Stop();
            timer.Dispose();
            observer.IncludeFullBodies = false;
            displayed = [];
            frozen = [];
        }
        base.Dispose(disposing);
    }

    internal override void RefreshTick()
    {
        RefreshExit();
        RefreshMessages();
    }

    // Only read on first display or after a new exit or its trailing cleanup.
    // Pausing the live message buffer has no effect on this separate history.
    async void RefreshExit()
    {
        if (shutdown == null || readingExit || resourcesDisposed || shownExitRevision == shutdown.ExitRevision)
            return;
        int revision = shutdown.ExitRevision;
        readingExit = true;
        try
        {
            var report = await shutdown.LastExitAsync();
            if (resourcesDisposed || IsDisposed || revision != shutdown.ExitRevision)
                return;
            shownExitRevision = revision;
            exitReport = report;
            exitDetails.Enabled = report.ExitUtc.HasValue;
            lastExit.ShowValue(
                report.ExitUtc is { } when
                    ? $"{when.ToLocalTime():G}   ·   {CloseSummary(report)}"
                        + (report.Partial ? "   ·   Partial log" : "")
                : report.Partial ? "Exit history unavailable or incomplete"
                : "No exit recorded yet"
            );
        }
        finally
        {
            readingExit = false;
        }
    }

    static string CloseSummary(ShutdownReport report) =>
        report.CloseResult switch
        {
            ShutdownStep.CloseAcknowledged => "Socket close acknowledged",
            ShutdownStep.CloseTimedOut => "Socket close timed out",
            ShutdownStep.CloseFailed => "Socket close reply failed",
            ShutdownStep.Aborted => "Socket aborted",
            ShutdownStep.PeerGoingAway or ShutdownStep.CloseReceived => "Close requested, no reply recorded",
            _ => "No socket close recorded near exit",
        };

    internal static IEnumerable<EvidenceBlock> ExitDetails(ShutdownReport report)
    {
        if (report.ExitUtc is not DateTime when)
            yield break;
        yield return new EvidenceTitle(
            "Last Warcraft exit",
            when.ToLocalTime().ToString("dddd, d MMMM yyyy   HH:mm:ss.fff   zzz")
        );
        yield return new EvidenceField(
            "Connection",
            CloseSummary(report),
            Tone: report.CloseResult is ShutdownStep.CloseFailed or ShutdownStep.CloseTimedOut
                ? AppTheme.Warning.ToArgb()
                : 0
        );
        if (report.Partial)
            yield return new EvidenceText(
                "Some local events could not be included. This timeline may be incomplete.",
                Muted: false
            );
        yield return new EvidenceText(
            "LobbyWatch recorded the first check that found Warcraft gone. This cannot tell whether the game froze or how it was closed."
        );
        yield return new EvidenceHeading("Timeline · local time");
        foreach (var entry in report.Timeline)
        {
            string eventText = entry.Step switch
            {
                ShutdownStep.ExitObserved => "LobbyWatch detected that Warcraft had closed",
                ShutdownStep.TrackingStopped => "Stopped tracking lobby overlay icons",
                ShutdownStep.Connected => "Connected to the game socket",
                ShutdownStep.CloseReceived => "Warcraft requested a socket close",
                ShutdownStep.PeerGoingAway => "Warcraft signaled it was going away",
                ShutdownStep.CloseAcknowledged => "LobbyWatch acknowledged the close request",
                ShutdownStep.CloseFailed => "Could not send the close reply",
                ShutdownStep.CloseTimedOut => "Close reply exceeded the 300 ms limit",
                ShutdownStep.Aborted => "Socket aborted",
                ShutdownStep.ReconnectDeferred => "Delayed reconnect for 15 seconds",
                _ => "Game detected",
            };
            yield return new EvidenceField(
                entry.Utc.ToLocalTime().ToString("HH:mm:ss.fff"),
                eventText,
                Tone: entry.Step == ShutdownStep.ExitObserved ? AppTheme.Info.ToArgb() : 0
            );
        }
        if (report.Timeline.Any(e => e.Step == ShutdownStep.Aborted))
            yield return new EvidenceText("Stopping observation can also abort the socket during a routine exit.");
        yield return new EvidenceText(
            "Shows up to 60 seconds before detection and 10 seconds after. Only local diagnostic events are included."
        );
    }

    void RefreshMessages(bool force = false)
    {
        var snapshot = observer.Snapshot;
        game.ShowValue(snapshot.Summary);
        connection.ShowValue(
            (observer.GameVersion.Length > 0 ? "Warcraft " + observer.GameVersion + " · " : "")
                + observer.TransportLabel
        );
        detail.ShowValue((paused ? "View paused. Collection continues. " : "") + GameText.Plain(snapshot.Detail));
        if (paused && !force)
            return;
        RenderMessages(paused ? frozen : observer.Messages, force);
    }

    internal void RenderMessages(IReadOnlyList<MenuMessage> all, bool force = false)
    {
        retained = all;
        clear.Enabled = all.Count > 0 || inspected != null;
        var rows = all.Where(m =>
                m.Type.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                || m.Summary.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
            )
            .Reverse()
            .ToArray();
        bool retired = inspected != null && !all.Any(m => m.Sequence == inspected.Sequence);
        if (!force && retired == expired && rows.SequenceEqual(displayed))
            return;
        displayed = rows;
        export.Enabled = rows.Length > 0;
        syncing = true;
        try
        {
            grid.SyncRows(messages, rows, m => m.Sequence, inspected?.Sequence);
            var item = inspected ?? rows.FirstOrDefault();
            if (item == null)
            {
                copyMessage.Enabled = false;
                messageTitle.Text = "Select a message to inspect it";
                body.Clear();
                expired = false;
                return;
            }
            bool visible = rows.Any(m => m.Sequence == item.Sequence);
            if (!visible)
            {
                grid.ClearSelection();
                grid.CurrentCell = null;
            }
            ShowMessage(item, retired);
        }
        finally
        {
            syncing = false;
        }
    }

    void ShowMessage(MenuMessage item, bool noLongerRetained)
    {
        if (inspected == item && expired == noLongerRetained)
            return;
        inspected = item;
        expired = noLongerRetained;
        copyMessage.Enabled = true;
        messageTitle.Text = expired ? "Message no longer in buffer" : "Selected message";
        body.Text =
            (expired ? "This message is no longer in the retained history.\r\n" : "")
            + $"{item.Utc:O} · {item.Direction} · {item.Type}\r\n"
            + (item.FullBody ? "Full body" : "Selected fields; other payload content omitted")
            + (item.Truncated ? " · truncated" : "")
            + "\r\n\r\n"
            + GameText.Plain(item.Body).ReplaceLineEndings("\r\n");
    }
}
