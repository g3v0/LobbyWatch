using LobbyWatch;
using Wc3.SimpleApi;

internal sealed partial class MainForm
{
    QuickRosterControl? quickPlayers;
    readonly TabPage playersTab = new("Players")
    {
        Name = "PlayersTab",
        BackColor = AppTheme.Surface,
        Padding = new(10, 10, 10, 6),
    };
    const string NoRecordedPlayers = "No players were recorded for this game.";

    readonly record struct QuickRevisionKey(
        bool Simple,
        bool CurrentOnly,
        bool MonitoringEnabled,
        string? QuickVisit,
        long RosterRevision,
        MenuPhase Phase,
        bool WaitingForGame,
        string? ActiveId,
        string? RecentId,
        int? RecentWinner,
        long? MatchRevision,
        long? NotesRevision,
        string Query,
        bool Historical,
        string? SelectedId,
        string? SelectedStage,
        string? SelectedSessionId,
        string? SelectedReplayId
    );

    QuickRevisionKey? quickRevision;
    int displayedLobbyPlayerCount;
    bool quickNotesFailed;
    bool quickHistoryFailed;

    QuickRosterControl BuildQuickPlayers() =>
        new(
            Button,
            () => settings.Presentation.AdvancedMode,
            () => playerNotes,
            tag => HostOwner.IsOwner(tag),
            RefreshQuickPlayers,
            RenderMonitorHeading,
            () =>
            {
                quickRevision = null;
                RenderMonitorHeading();
            },
            () =>
            {
                if (!settings.MonitoringEnabled)
                    ToggleMonitoring();
                else
                    ShowFolderCheck();
            },
            NoRecordedPlayers
        );

    void RefreshQuickPlayers() =>
        RefreshQuickPlayers(
            (previewMenuView?.Menu ?? menuObserver.Snapshot).Phase,
            menuObserver.Players,
            menuObserver.ActiveGame,
            LatestReviewSession,
            SelectedVisit
        );

    void EnsurePlayerNotes()
    {
        if (playerNotes == null && !quickNotesFailed)
        {
            try
            {
                playerNotes = new(Path.Combine(state, "players.json"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                quickNotesFailed = true;
                quickPlayers?.SetNotesUnavailable(error.Message);
            }
        }
    }

    void EnsureVisitHistory(LobbyVisit selected)
    {
        if (
            selected.WasJoined
            && (selected.SessionId.Length > 0 || selected.ReplayId.Length > 0)
            && matchHistory == null
            && !quickHistoryFailed
        )
        {
            try
            {
                EnsureMatchHistory();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                quickHistoryFailed = true;
                status.Text = "Match history unavailable: " + error.Message;
            }
        }
    }

    MatchReviewView? RecordedVisit(LobbyVisit selected)
    {
        if (!selected.WasJoined || matchHistory == null)
            return null;
        var session = matchHistory.ObservedGames.FirstOrDefault(g => g.Id == selected.SessionId);
        var ledger = matchHistory.Snapshot;
        var replay = ledger.Matches.FirstOrDefault(m => m.Match.Id == selected.ReplayId)
            ?? (session == null ? null : ledger.FindObservedMatch(session));
        if (replay != null)
            return MatchReviewView.From(replay, ledger, session, matchHistory.Preferences.OwnBattleTag);
        return session == null ? null : CurrentReview(session);
    }

    IEnumerable<EvidenceBlock> VisitRoster(LobbyVisit visit)
    {
        EnsureVisitHistory(visit);
        var recorded = RecordedVisit(visit);
        var players = new List<(string Team, string Name)>();
        if (recorded != null)
            players.AddRange(recorded.Players.Select(p => (recorded.TeamLabel(p.Team), p.Name)));
        else if (visit.Id == visits.CurrentId && visit.WasJoined && settings.MonitoringEnabled)
            players.AddRange(
                HudPlayers(previewMenuView?.Menu ?? menuObserver.Snapshot)
                    .OrderBy(p => p.Team)
                    .ThenBy(p => p.Slot)
                    .Select(p => (p.IsObserver ? "Observer" : MatchReviewView.TeamLabel(p.Team, false), p.Name))
            );

        if (players.Count == 0)
        {
            yield return new EvidenceField("Players", "No players recorded for this visit.");
            yield break;
        }
        yield return new EvidenceHeading($"Players ({players.Count})");
        foreach (var team in players.GroupBy(p => p.Team))
            yield return new EvidenceField(team.Key, string.Join("   ·   ", team.Select(p => p.Name)));
    }

    internal void RefreshQuickPlayers(
        MenuPhase phase,
        PlayerRosterSnapshot roster,
        PostGameSession? active,
        PostGameSession? recent,
        LobbyVisit? selected = null
    )
    {
        if (quickPlayers == null)
            return;
        EnsurePlayerNotes();
        bool simple = !settings.Presentation.AdvancedMode;
        bool currentOnly = simple && reviewedVisit == null;
        if (simple)
            recent = null;
        // History can follow a new lobby while a previous game's roster is open.
        if (reviewedVisit is { } visit)
            selected = visits.Find(visit.Id) ?? visit;
        bool inGame = phase is MenuPhase.Playing or MenuPhase.Loading;
        // This shortcut opens the current roster even when History shows an older match.
        int count = settings.MonitoringEnabled && (inGame || phase == MenuPhase.Lobby) ? roster.Players.Count : 0;
        if (count != displayedLobbyPlayerCount)
        {
            currentLobbyPlayers.Text = count > 0 ? $"Lobby players ({count})" : "Lobby players";
            displayedLobbyPlayerCount = count;
        }
        bool historical =
            selected != null && (!(inGame || phase == MenuPhase.Lobby) || selected.Id != visits.CurrentId);
        string? visitId = currentOnly ? visits.CurrentId : selected?.Id;
        if (historical && selected != null)
            EnsureVisitHistory(selected);
        // A selected visit may need its replay linked even while Current is on screen.
        // Keep that lookup above, but never substitute its players for the live roster.
        if (currentOnly)
        {
            selected = null;
            historical = false;
        }
        // Keep a lookup typed in Advanced, but never filter a Simple roster by it.
        string query = simple ? "" : quickPlayers.SearchText.Trim();
        // The process can appear or disappear before the menu or player list changes.
        bool waitingForGame = phase == MenuPhase.Unknown && observedGamePid == 0;
        var key = new QuickRevisionKey(
            simple,
            currentOnly,
            settings.MonitoringEnabled,
            visitId,
            roster.Revision,
            phase,
            waitingForGame,
            active?.Id,
            recent?.Id,
            recent?.ScoreWinner,
            matchHistory?.Revision,
            playerNotes?.Revision,
            query,
            historical,
            selected?.Id,
            selected?.Stage,
            selected?.SessionId,
            selected?.ReplayId
        );
        if (key == quickRevision)
            return;
        quickRevision = key;
        RenderQuickPlayers(quickPlayers, key, roster, active, recent, selected);
    }

    // Keep the closures used to build player rows off the unchanged timer path.
    void RenderQuickPlayers(
        QuickRosterControl control,
        in QuickRevisionKey key,
        PlayerRosterSnapshot roster,
        PostGameSession? active,
        PostGameSession? recent,
        LobbyVisit? selected
    )
    {
        bool simple = key.Simple,
            currentOnly = key.CurrentOnly,
            historical = key.Historical;
        string query = key.Query;
        var phase = key.Phase;
        bool inGame = phase is MenuPhase.Playing or MenuPhase.Loading;
        bool postGame = !inGame && phase != MenuPhase.Lobby && recent != null;
        IReadOnlyList<LobbyPlayer> people;
        IReadOnlyList<OpenPlayerSlot>? open = null;
        if (currentOnly && (!key.MonitoringEnabled || !inGame && phase != MenuPhase.Lobby))
            people = [];
        else if (inGame && active != null)
        {
            people = active.Players;
            open = active.OpenSlots ?? [];
        }
        else
        {
            people = postGame ? recent!.Players : roster.Players;
            if (inGame || phase == MenuPhase.Lobby)
                open = roster.OpenSlots;
        }
        MatchReviewView? recorded =
            historical && selected != null ? RecordedVisit(selected)
            : postGame ? CurrentReview(recent!)
            : null;
        var history = matchHistory?.Snapshot;
        if (recorded != null)
            recorded = recorded.WithRatingHistory(history);
        var owner = PlayerOwner.Resolve(historical ? null : people, matchHistory?.Preferences.OwnBattleTag);
        QuickPlayer Row(
            string name,
            BattleTag? tag,
            PlayerNote? note,
            string team,
            bool self = false,
            MatchReviewPlayer? reading = null,
            string teamResult = "",
            LobbyPlayer? member = null
        )
        {
            self = recorded != null && team.Length > 0 ? self : owner.IsOwner(tag, self);
            if (self)
                note = null;
            if (reading == null && team.Length > 0 && tag != null)
                reading = new MatchReviewPlayer(name, tag, -1, "", "", "Not reported", "")
                {
                    HasReportedElo = false,
                }.WithRatingHistory(history, historical ? selected?.SeenUtc : null);
            string result = reading != null && PlayerMatchResult.IsKnown(reading.Result) ? reading.Result : teamResult;
            bool last = reading?.LastEloDate != null;
            return new(
                name,
                tag,
                note?.Avoid == true,
                self,
                note?.PersonalRating,
                team,
                teamResult,
                result,
                member?.ColorIndex ?? reading?.ColorIndex,
                note?.Note.ReplaceLineEndings(" ").Trim() ?? "",
                reading != null && (last || reading.HasReportedElo) ? reading.GameElo : "",
                last,
                reading?.EloHelp ?? ""
            )
            {
                TeamIndex = member?.Team ?? reading?.Team ?? -1,
                Slot = member?.Slot ?? reading?.Slot,
                Editable = !self && tag != null && playerNotes != null,
            };
        }
        QuickPlayer[] live = [];
        if (recorded != null)
        {
            live = recorded
                .Players.Select(p =>
                {
                    string teamResult =
                        p.Team < 0 ? ""
                        : recorded.Draw ? PlayerMatchResult.Draw
                        : recorded.WinningSide is int winner
                            ? (p.Team == winner ? PlayerMatchResult.Win : PlayerMatchResult.Loss)
                        : "";
                    return Row(
                        p.Name,
                        p.Identity,
                        p.Identity == null ? null : playerNotes?.Find(p.Identity),
                        recorded.TeamLabel(p.Team),
                        p.IsOwner,
                        p,
                        teamResult: teamResult
                    );
                })
                .ToArray();
        }
        else if (!historical)
        {
            live = people
                .OrderBy(p => p.Team)
                .ThenBy(p => p.Slot)
                .Select(p =>
                    Row(
                        p.Name,
                        p.Identity,
                        p.Identity == null ? null : playerNotes?.Find(p.Identity),
                        p.IsObserver ? "Observer" : MatchReviewView.TeamLabel(p.Team, false),
                        p.IsSelf,
                        member: p
                    )
                )
                .ToArray();
        }
        bool gameRoster = currentOnly || selected != null || inGame || phase == MenuPhase.Lobby || postGame;
        IEnumerable<QuickPlayer> all = gameRoster
            ? live
            : (playerNotes?.All() ?? [])
                .Select(p =>
                {
                    BattleTag.TryParse(p.BattleTag, out var tag);
                    return Row(p.BattleTag, tag, p, "");
                })
                .Where(p => !p.IsOwner || owner.ExactSearch(query));
        if (query.Length > 0)
            all = all.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        // Only decorate this game's display. Empty seats never enter player
        // storage, the account lookup, ratings, results or the player count.
        if (historical)
            open = recorded?.OpenSlots;
        if (simple && open is { Count: > 0 })
        {
            bool unconfirmed = recorded != null && recorded.Players.All(p => p.Team < 0);
            all = all.Concat(
                    open.Select(s =>
                    {
                        int team = unconfirmed ? -1 : s.Team;
                        return new QuickPlayer(
                            "Empty",
                            null,
                            false,
                            false,
                            null,
                            MatchReviewView.TeamLabel(team, recorded?.NamedSides == true),
                            "",
                            "",
                            s.ColorIndex,
                            "",
                            "",
                            false,
                            ""
                        )
                        {
                            Empty = true,
                            Slot = s.Slot,
                            TeamIndex = team,
                        };
                    })
                )
                .OrderBy(p => p.TeamIndex)
                .ThenBy(p => p.Slot ?? int.MaxValue);
        }
        var rows = all.GroupBy(p => p.Team)
            .SelectMany(team =>
                team.Select((p, i) => p with { Compact = simple, StartsTeam = i == 0 && p.Team.Length > 0 })
            )
            .ToArray();
        int occupied = historical ? live.Length : people.Count(p => !p.IsObserver);
        string playerHeading =
            !simple ? "Player"
            : open == null ? $"Players ({occupied})"
            : $"Players ({occupied}/{occupied + open.Count})";
        string header = simple ? $"{playerHeading}, My rating, Game ELO, Notes" : "Player, My rating, Game ELO";
        bool emptyGame = gameRoster && live.Length == 0 && rows.Length == 0;
        string context;
        if (live.Length == 0)
            context = quickNotesFailed ? "Saved notes unavailable" : "Saved players";
        else if (historical)
            context = "Selected game";
        else if (inGame)
            context = "In game";
        else
            context = postGame ? "Last match" : "Current lobby";
        // A known result is already on the team ribbons. Keep context for live,
        // saved and unresolved rosters, where the heading supplies different information.
        string contextText =
            recorded != null && live.Any(p => p.TeamResult.Length > 0) ? ""
            : recorded != null ? recorded.Result
            : context;
        string emptyMessage =
            !emptyGame ? "No matching players."
            : !currentOnly ? NoRecordedPlayers
            : !settings.MonitoringEnabled ? "Resume monitoring to see players here."
            : phase == MenuPhase.Lobby || inGame ? "Waiting for the player list…"
            : key.WaitingForGame ? "Launch Warcraft III and join a lobby to see players here."
            : "Join a lobby to see players here.";
        bool showEmptyAction = currentOnly && emptyGame && (!settings.MonitoringEnabled || key.WaitingForGame);
        if (
            control.ApplyUpdate(
                new QuickRosterUpdate(
                    simple,
                    key.QuickVisit,
                    owner,
                    rows,
                    playerHeading,
                    header,
                    emptyGame,
                    contextText,
                    emptyMessage,
                    showEmptyAction,
                    !settings.MonitoringEnabled
                )
            )
        )
            playersTab.AccessibleDescription = emptyGame ? NoRecordedPlayers : context;
    }

    internal static string MapIdentityCaption(MapDisplayCategory category, bool verified, bool historical) =>
        category switch
        {
            MapDisplayCategory.KnownCheat => "Known cheat",
            MapDisplayCategory.ReviewRequired => "Review",
            _ when historical => "Needs recheck",
            MapDisplayCategory.Trusted => verified ? "Verified" : "Trusted",
            _ => "Unknown",
        };

    void FormatMapCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= grid.Rows.Count)
            return;
        if (e.ColumnIndex == 1)
        {
            if (e.Value is string seen && DateTime.TryParse(seen, out var time))
            {
                e.Value = time.Date == localToday() ? time.ToString("HH:mm") : time.ToString("MMM d");
                e.FormattingApplied = true;
            }
            return;
        }

        var row = grid.Rows[e.RowIndex];
        if (row.DataBoundItem is not MapHistoryEntry entry)
            return;
        if (e.ColumnIndex == 0)
        {
            row.Cells[0].ToolTipText = string.Join(
                "\r\n",
                entry.Locations.Select(location => GameText.Plain(location.Path))
            );
            return;
        }
        if (e.ColumnIndex != 2)
            return;

        var result = entry.Result;
        var compact = CompactMapStatus.From(DisplayFor(result), flags: result.Flags);
        if (compact.Suspicious && !result.VerificationPending)
        {
            e.Value = compact.Caption;
            e.FormattingApplied = true;
        }
        if (e.CellStyle is { } style)
            style.ForeColor = AppTheme.VerdictInk(ColorTranslator.FromHtml(compact.ColorRgb), compact.Suspicious);
    }

    void PaintMapIdentity(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not MapHistoryEntry entry)
            return;
        var row = entry.Result;
        if (e.ColumnIndex == 0)
        {
            e.PaintBackground(e.ClipBounds, true);
            var r = e.CellBounds;
            WardPaint.Icon(e.Graphics!, WardIcon.Map, new(r.X + 10, r.Y + (r.Height - 20) / 2, 20, 20), AppTheme.Muted);
            int countWidth =
                entry.LocationLabel.Length == 0 ? 0 : WardChip.Width(entry.LocationLabel, null, grid.DeviceDpi) + 8;
            countWidth = Math.Min(countWidth, Math.Max(0, r.Width - 85));
            TextRenderer.DrawText(
                e.Graphics!,
                GameText.Plain(entry.Name),
                AppTheme.Strong,
                new Rectangle(r.X + 40, r.Y, Math.Max(1, r.Width - 44 - countWidth), r.Height),
                AppTheme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
            );
            if (countWidth > 0)
                WardChip.Draw(
                    e.Graphics!,
                    new(r.Right - countWidth, r.Y, countWidth - 4, r.Height),
                    entry.LocationLabel,
                    null,
                    AppTheme.Muted,
                    grid.DeviceDpi
                );
            e.Handled = true;
        }
        else if (e.ColumnIndex == 2)
        {
            var presentation = DisplayFor(row);
            bool verified = row.Hash.Length == 64 && !row.HistoricalEvidence && !row.VerificationPending;
            if (row.HistoricalEvidence)
                presentation = PresentationPolicy.ForLocal(
                    reputation.Value.LookupSha256(row.DetailsHash),
                    row.DetailsHash,
                    settings.Presentation
                );
            var compact = CompactMapStatus.From(presentation, row.HistoricalEvidence, row.Flags);
            var flag = MapFlagText.Primary(row.Flags & ~MapFlagText.VersionInfo);
            var r = Rectangle.Inflate(e.CellBounds, -4, 0);
            int dpi = grid.DeviceDpi,
                height = WardChip.Height(dpi);
            e.PaintBackground(e.ClipBounds, true);
            var top = flag == MapFlags.None ? r : new Rectangle(r.X, r.Y, r.Width, height);
            var swatch = ColorTranslator.FromHtml(compact.ColorRgb);
            var accent = WardChip.VerdictColor(
                presentation.Category,
                swatch,
                compact.Strong,
                compact.Suspicious,
                presentation.ReputationKind,
                row.Flags
            );
            string label =
                verified || row.HistoricalEvidence
                    ? compact.Caption
                    : MapIdentityCaption(presentation.Category, false, false);
            WardChip.Draw(
                e.Graphics!,
                top,
                label,
                VerdictIcon(presentation.Category, presentation.ReputationKind, compact.Suspicious),
                accent,
                dpi
            );
            if (flag != MapFlags.None)
                WardChip.Draw(
                    e.Graphics!,
                    new(r.X, r.Bottom - height, r.Width, height),
                    MapFlagText.Headline(flag),
                    FlagIcon(flag),
                    WardFlagIcons.Color(flag),
                    dpi,
                    flag
                );
            e.Handled = true;
            grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText =
                flag == MapFlags.None ? row.Status : row.Status + "\r\n" + MapFlagText.Label(flag);
        }
    }
}
