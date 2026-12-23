using LobbyWatch;

internal static partial class Program
{
    static (LobbyVisit Live, LobbyVisit Replay, FileFingerprint Used) WriteMergedReplayFixture(string state)
    {
        var (_, file) = WriteDownloadedOfficialFixture(state);
        var start = new DateTimeOffset(2026, 2, 12, 19, 10, 0, TimeSpan.Zero);
        var end = start.AddMinutes(28);
        const string owner = "SampleWillow#8941";
        var match = new RecordedMatch(
            new string('6', 64),
            new string('7', 64),
            "Sample replay.w3g",
            end,
            end,
            IdentityFixture.MapName,
            file.Sha1,
            "Sample pool",
            "",
            (long)(end - start).TotalMilliseconds,
            true,
            "Sample teams",
            [
                new(owner, 1, 0, 0, null, null, null, null, false),
                new(IdentityFixture.Host, 2, 1, 1, null, null, null, null, false),
            ],
            null,
            "Sample result"
        )
        {
            ReplayEvidenceVersion = ReplayMatchImporter.EvidenceVersion,
            MapFile = IdentityFixture.Listed,
            Host = IdentityFixture.Host,
            LobbyName = IdentityFixture.Lobby,
        };
        var history = new MatchHistoryStore(Path.Combine(state, "match-history.json"));
        history.SavePreferences(new() { OwnBattleTag = owner });
        history.Import([match]);
        var live = new LobbyVisit(
            "observed-numbered-file",
            IdentityFixture.Lobby,
            "",
            IdentityFixture.MapName,
            IdentityFixture.Listed,
            "",
            "Played",
            start
        )
        {
            CheckedFileInUse = file,
            GameReportedPath = file.Path,
        };
        var legacy = new LobbyVisit(
            match.Id,
            match.LobbyName,
            match.Host,
            match.MapName,
            match.MapFile,
            file.Sha1,
            "Played",
            end
        )
        {
            ReplayId = match.Id,
        };
        using var catalog = new Catalog(Path.Combine(state, "catalog.sqlite"));
        catalog.SaveLobby(live);
        catalog.SaveLobby(legacy);
        return (live, legacy, file);
    }

    static LobbyVisit ShowMergedReplay(MainForm form, LobbyVisit legacy)
    {
        form.RefreshQuickPlayers(MenuPhase.Menus, PlayerRosterSnapshot.Empty, null, null, legacy);
        form.DiagnosticMonitoringView(new(new(MenuPhase.Menus), new(null, null, "fixture", false), true, 1, 1));
        var grid = (DataGridView)form.Controls.Find("RecentLobbies", true).Single();
        var row = grid.Rows.Cast<DataGridViewRow>().Single();
        grid.CurrentCell = row.Cells[0];
        return (LobbyVisit)row.DataBoundItem!;
    }

    static bool ShowsMergedReplay(WardEvidence page, LobbyVisit live, LobbyVisit legacy, FileFingerprint file)
    {
        string played = live.SeenUtc.ToLocalTime().ToString("MMM d, yyyy · HH:mm");
        string saved = legacy.SeenUtc.ToLocalTime().ToString("MMM d, yyyy · HH:mm");
        var fields = page.Document.OfType<EvidenceField>().ToArray();
        bool Field(string label, string value) => fields.Any(f => f.Label == label && f.Value == value);
        string copied = page.PlainText();
        return Field("Seen", played)
            && Field("Replay saved", saved)
            && Field("Host", legacy.Host)
            && Field("Lobby SHA-1", "Unconfirmed")
            && Field("Replay map SHA-1", file.Sha1)
            && page.Document.OfType<EvidenceFile>().FirstOrDefault()
                is { Relation: "Observed in use by Warcraft III" } first
            && first.Path == file.Path
            && first.Sha256 == file.Sha256
            && new[]
            {
                "Replay saved: " + saved,
                "Seen: " + played,
                legacy.Host,
                "Lobby SHA-1: Unconfirmed",
                "Replay map SHA-1: " + file.Sha1,
                file.Path,
                file.Sha256,
            }.All(copied.Contains);
    }

    static void CheckMergedReplayDetails(string state, Action<bool, string> check)
    {
        var (live, old, file) = WriteMergedReplayFixture(state);
        using var form = new MainForm(true, state, false);
        PreviewHandles(form);
        var merged = ShowMergedReplay(form, old);
        var details = (WardEvidence)form.Controls.Find("SelectionEvidence", true).Single();
        var card = form.DiagnosticLobbyCard(merged);
        string first = live.SeenUtc.ToLocalTime().ToString("HH:mm"),
            last = old.SeenUtc.ToLocalTime().ToString("HH:mm");
        check(
            card.When.Contains(first) && card.When.Contains(last) && card.When.Contains('–'),
            "the merged Played card includes the observed start and the replay-based end of that game"
        );
        CheckPlayedCardTimes(live, form.StateFor(merged), check);
        check(
            merged.Id == live.Id
                && merged.Host == old.Host
                && merged.Sha1 == ""
                && merged.ReplayMapSha1 == file.Sha1
                && ShowsMergedReplay(details, live, old, file),
            "Played Details and Copy as text show the replay host, both timestamps, the numbered file checked in use and the separate replay and missing lobby digests"
        );
    }

    static void CheckPlayedCardTimes(LobbyVisit live, MainForm.VisitState state, Action<bool, string> check)
    {
        var day = new DateTime(2026, 2, 12);
        var start = new DateTimeOffset(day.AddHours(4).AddMinutes(50));
        var end = start.AddMinutes(20);
        var both = live with
        {
            SeenUtc = start,
            ObservedStartUtc = start,
            ObservedEndUtc = end,
            ReplayId = "replay",
            ReplaySavedUtc = end.AddMinutes(2),
            ReplayDurationMilliseconds = 15 * 60_000,
        };
        LobbyCard Card(LobbyVisit v, PlayedTimeDisplay mode = PlayedTimeDisplay.StartAndEnd) =>
            LobbyCard.From(v, state, null, false, day, mode);
        check(
            Card(both).When == "Played @ 04:50 – 05:10"
                && Card(both, PlayedTimeDisplay.StartOnly).When == "Played · start @ 04:50"
                && Card(both, PlayedTimeDisplay.EndOnly).When == "Played · end @ 05:10",
            "all Played time preferences use the observed bounds in preference to differing replay times"
        );
        var replayOnly = both with { Id = both.ReplayId, ObservedStartUtc = null, ObservedEndUtc = null };
        check(
            Card(replayOnly).When == "Played @ ~04:57 – ~05:12"
                && Card(replayOnly).HelpText.Contains("minus recorded duration"),
            "both replay-only endpoints carry an estimate mark and card help gives their source"
        );
        var savedOnly = replayOnly with { ReplayDurationMilliseconds = 0 };
        check(
            Card(savedOnly).When == "Played · end @ ~05:12"
                && Card(savedOnly, PlayedTimeDisplay.StartOnly).When == "Played · start unknown",
            "a replay with no duration supplies only its estimated end"
        );
        var legacyMatched = savedOnly with { Id = "old live row", SeenUtc = savedOnly.ReplaySavedUtc!.Value };
        check(
            Card(legacyMatched).When == "Played · end @ ~05:12",
            "a legacy importer overwriting Seen with the replay save time supplies no observed start"
        );
        var legacySession = live with { Id = "session", SessionId = "session", SeenUtc = end };
        check(
            Card(legacySession).When == "Played · end @ 05:10",
            "a legacy session-only row retains its observed end when the full session is unavailable"
        );
        var startOnly = live with { SeenUtc = start };
        check(
            Card(startOnly).When == "Played · start @ 04:50"
                && Card(startOnly, PlayedTimeDisplay.EndOnly).When == "Played · end unknown",
            "an unlinked live Played visit supplies only its observed start"
        );
        var midnight = both with
        {
            ObservedStartUtc = new DateTimeOffset(day.AddMinutes(-10)),
            ObservedEndUtc = new DateTimeOffset(day.AddMinutes(10)),
        };
        check(
            Card(midnight).When
                == $"Played @ {midnight.ObservedStartUtc:MMM d · HH:mm} – {midnight.ObservedEndUtc:MMM d · HH:mm}",
            "a game crossing midnight identifies the local date at both ends"
        );
        foreach (var stage in new[] { "Joined", "Selected" })
            check(
                Enum.GetValues<PlayedTimeDisplay>()
                    .All(mode =>
                        Card(both with { Stage = stage }, mode).When
                        == (stage == "Selected" ? "Highlighted" : stage) + " @ 04:50"
                    ),
                "the Played time preference keeps the existing " + stage + " timestamp"
            );
    }

    static async Task CaptureMergedReplay(string state, Size size, Func<Form, string, Task> shot)
    {
        var (live, legacy, file) = WriteMergedReplayFixture(state);
        using var form = new MainForm(true, state, false);
        form.DiagnosticAdvanced(true);
        form.Size = size;
        form.Show();
        ShowMergedReplay(form, legacy);
        await shot(form, "history-played-times");
        var open = form.Controls.Find("InspectFile", true).OfType<Button>().Single();
        form.BeginInvoke(open.PerformClick);
        await Task.Delay(500);
        var dialog = Application.OpenForms.Cast<Form>().Single(w => w.Modal && w.Owner == form);
        try
        {
            dialog.Size = new(780, 880);
            var scroll = dialog.Controls.OfType<WardScrollPanel>().Single();
            var page = scroll.Controls.OfType<WardEvidence>().Single();
            if (!ShowsMergedReplay(page, live, legacy, file))
                throw new InvalidOperationException(
                    "Played Details did not show the checked alias with the replay host, timestamps and digest sources."
                );
            await shot(dialog, "details-played-merged-replay");
            var reveal = scroll.Controls.Find("RevealEvidenceFile", true).First(c => Equals(c.Tag, file.Path));
            int y = scroll.PointToClient(reveal.PointToScreen(Point.Empty)).Y - scroll.AutoScrollPosition.Y;
            scroll.AutoScrollPosition = new(0, Math.Max(0, y - WardChip.Px(250, scroll.DeviceDpi)));
            await shot(dialog, "details-played-merged-replay-file");
        }
        finally
        {
            dialog.Close();
        }
    }
}
