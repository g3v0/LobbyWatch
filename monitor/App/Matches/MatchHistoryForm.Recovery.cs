using LobbyWatch;
using LobbyWatch.Replays;
using Wc3.SimpleApi;

internal sealed partial class MatchHistoryForm
{
    string matchEvidence = "";

    void ShowPlayerEvidence()
    {
        if (participantReview == null)
            return;
        string? name = (participants.CurrentRow?.DataBoundItem as ParticipantRow)?.Name;
        var member = participantReview.Players.FirstOrDefault(p => p.Name == name);
        string section =
            member == null
                ? ""
                : $"ELO evidence   {member.Name}\r\n{member.EloHelp.ReplaceLineEndings("\r\n")}\r\n\r\n";
        if (evidence.Text != section + matchEvidence)
            evidence.Text = section + matchEvidence;
    }

    string StartupEvidence(ResolvedMatch game)
    {
        if (game.Result == MatchResultKind.Excluded || !LegionReplayMaps.IsLegion(game.Match))
            return "";
        var rows = game
            .Match.Players.Select(p => store.Snapshot.GetGameElo(game, p))
            .Where(r => r.GamesPlayed != null)
            .Select(r =>
                $"{r.BattleTag}   ELO {r.OpeningElo}   Games {r.GamesPlayed}"
                + (
                    r.Wins == null
                        ? "   (linked archive)"
                        : $"   Wins {r.Wins}   Early departures {r.Leaves}"
                            + (r.Online ? "   (online)" : "   (preserved)")
                )
            )
            .ToArray();
        return rows.Length == 0
            ? ""
            : $"\r\n\r\nReported at replay start ({rows.Length} of {game.Match.Players.Count})\r\n"
                + string.Join("\r\n", rows);
    }

    async Task ChooseReplay()
    {
        using var choose = new OpenFileDialog
        {
            Title = "Import replay offline",
            Filter = "Saved Warcraft III replays (*.w3g)|*.w3g",
            CheckFileExists = true,
            RestoreDirectory = true,
        };
        if (choose.ShowDialog(this) == DialogResult.OK)
            await RunRecovery(token => service.ImportFileAsync(choose.FileName, token));
    }

    internal LegionRecoveryDialog RecoveryDialog()
    {
        var selected = matches.CurrentRow?.DataBoundItem as MatchRow;
        var match = store.Snapshot.Matches.FirstOrDefault(g => g.Match.Id == selected?.Id)?.Match;
        return new(
            store.Preferences,
            service.DecoderHost,
            match,
            (participants.CurrentRow?.DataBoundItem as ParticipantRow)?.Name,
            match != null && service.HasLocalReplay(match.Id)
        );
    }

    async Task ConfigureRecovery()
    {
        using var dialog = RecoveryDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        if (dialog.Target == null)
            return;
        await RunRecovery(async token =>
        {
            var preview = dialog.Files is { } files
                ? await service.PrepareFilesAsync(files, null, token)
                : await service.PrepareRecoveryAsync(dialog.Target, dialog.Player, token);
            if (IsDisposed || token.IsCancellationRequested)
                return null;
            if (preview.Games == 0)
            {
                var message = preview.Problems.FirstOrDefault()?.Reason ?? "No missing starting stats. Nothing sent.";
                return new(0, 0, 0, preview.Problems) { Recovery = message };
            }
            string selected = dialog.Player is { } tag ? $"Only {tag.Display}\n\n" : "";
            if (
                MessageBox.Show(
                    this,
                    selected + preview.Disclosure,
                    "Confirm online Legion stats recovery",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2
                ) != DialogResult.OK
            )
                throw new OperationCanceledException();
            return await service.ConfirmRecoveryAsync(preview, token);
        });
    }

    async Task RunRecovery(Func<CancellationToken, Task<ReplayImportSummary?>> start)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        importing = stop;
        UpdateBusy();
        try
        {
            var result = await start(stop.Token);
            if (IsDisposed)
                return;
            RefreshView();
            if (result == null)
                status.ShowFacts("Import already running", "");
            else if (result.Recovery != null)
                status.ShowFacts(result.Recovery, result.Problems.FirstOrDefault()?.Reason ?? "");
            else
                RenderStatus();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed)
                status.ShowFacts("Cancelled · saved matches kept", "");
        }
        catch (Exception error)
        {
            ShowError(error);
        }
        finally
        {
            importing = null;
            if (!IsDisposed)
                UpdateBusy();
        }
    }
}

internal sealed class LegionRecoveryDialog : Form
{
    public string? Target { get; private set; }
    public string[]? Files { get; private set; }
    public BattleTag? Player { get; private set; }

    public LegionRecoveryDialog(
        ReplayHistorySettings options,
        string host,
        RecordedMatch? match,
        string? participant = null,
        bool located = false
    )
    {
        Text = "LobbyWatch · Legion TD stats";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AppTheme.Window(this);
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new(24, 18, 24, 18),
            Dock = DockStyle.Fill,
        };
        Controls.Add(layout);
        void Paragraph(string text, Font? font = null, Color? color = null)
        {
            var label = AppTheme.Label(text, font, color);
            label.AutoSize = true;
            label.MaximumSize = new(570, 0);
            label.Margin = new(0, 0, 0, 12);
            layout.Controls.Add(label);
        }
        Paragraph("Optional online recovery", AppTheme.Heading);
        Paragraph(
            "Recover missing starting ELO, games played, wins and early departures from saved Legion TD Team OZE replays."
        );
        Paragraph(
            host.Length == 0
                ? "Online recovery is unavailable. Check decoder-host.txt beside LobbyWatch.exe. Replay import works offline."
                : "Online service   " + host,
            AppTheme.Body,
            host.Length == 0 ? AppTheme.Warning : AppTheme.Info
        );
        Paragraph(RecoveryPreview.PrivacyNotice, AppTheme.Body, AppTheme.Muted);
        Paragraph(
            "Choose up to 64 replay files to import locally, or use saved history. Preview all missing stats together. Nothing is sent until you confirm."
        );
        var pickerRow = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            Margin = new(0, 0, 0, 10),
        };
        pickerRow.ColumnStyles.Add(new(SizeType.AutoSize));
        pickerRow.ColumnStyles.Add(new(SizeType.Percent, 100));
        var pickerLabel = AppTheme.Label("Participant", AppTheme.Strong);
        pickerLabel.AutoSize = true;
        pickerLabel.Anchor = AnchorStyles.Left;
        pickerLabel.Margin = new(0, 0, 12, 0);
        var select = new WheelSafeComboBox
        {
            Name = "RecoveryPlayer",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 320,
            Anchor = AnchorStyles.Left,
            AccessibleName = "Participant to recover",
        };
        if (match != null)
            foreach (var p in match.Players)
                select.Items.Add(p.BattleTag);
        if (select.Items.Count > 0)
            select.SelectedIndex = Math.Max(0, select.FindStringExact(participant ?? options.OwnBattleTag));
        pickerRow.Controls.Add(pickerLabel, 0, 0);
        pickerRow.Controls.Add(select, 1, 0);
        layout.Controls.Add(pickerRow);
        bool ready = options.Folder.Length > 0 && host.Length > 0;
        bool selected =
            (ready || located && host.Length > 0)
            && match is { ReplaySha256.Length: > 0 }
            && (
                LegionReplayMaps.IsLegion(match)
                || LegionReplayMaps.Find(match.MapSha1) != null
                || LegionReplayMaps.VersionFromFileName(match.MapFile) != null
            );
        if (options.Folder.Length == 0)
            Paragraph("Set a folder in Replay options for history recovery, or import one file to recover that game.");
        var scopeCard = new WardCard
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new(14, 12, 14, 8),
            Margin = new(0, 0, 0, 4),
        };
        var scopeList = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = Padding.Empty,
            BackColor = AppTheme.Surface,
        };
        scopeList.ColumnStyles.Add(new(SizeType.Percent, 100));
        scopeCard.Controls.Add(scopeList);
        layout.Controls.Add(scopeCard);
        Button Action(
            Control hostPanel,
            string name,
            string text,
            bool enabled,
            string? id,
            bool individual = false,
            bool files = false
        )
        {
            var b = new WardButton
            {
                Name = name,
                Text = text,
                AutoSize = true,
                Enabled = enabled,
                Dock = hostPanel == scopeList ? DockStyle.Fill : DockStyle.None,
                Margin = hostPanel == scopeList ? new(0, 0, 0, 6) : Padding.Empty,
            };
            b.Click += (_, _) =>
            {
                if (files)
                {
                    using var choose = new OpenFileDialog
                    {
                        Title = "Import up to 64 replays offline and preview missing Legion stats",
                        InitialDirectory = options.Folder,
                        Filter = "Saved Warcraft III replays (*.w3g)|*.w3g",
                        Multiselect = true,
                        CheckFileExists = true,
                        RestoreDirectory = true,
                    };
                    if (choose.ShowDialog(this) != DialogResult.OK)
                        return;
                    if (choose.FileNames.Length > 64)
                    {
                        MessageBox.Show(this, "Select up to 64 replays at a time.", Text);
                        return;
                    }
                    Files = choose.FileNames;
                }
                if (individual)
                {
                    if (!BattleTag.TryParse(select.SelectedItem as string ?? "", out var player))
                        return;
                    Player = player;
                }
                Target = id;
                DialogResult = id == null ? DialogResult.Cancel : DialogResult.OK;
            };
            hostPanel.Controls.Add(b);
            return b;
        }
        Action(
            scopeList,
            "RecoverPlayer",
            "Preview this player in this game",
            selected && select.Items.Count > 0,
            match?.Id,
            true
        );
        Action(scopeList, "RecoverSelected", "Preview this game", selected, match?.Id);
        Action(scopeList, "RecoverFiles", "Choose multiple replays…", host.Length > 0, "", files: true);
        Action(scopeList, "RecoverHistory", "Preview all missing stats in history", ready, "");
        layout.Controls.Add(AppTheme.Divider(new(0, 10, 0, 10)));
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty,
        };
        CancelButton = Action(footer, "CancelRecovery", "Cancel", true, null);
        layout.Controls.Add(footer);
        AppTheme.Apply(this);
    }
}
