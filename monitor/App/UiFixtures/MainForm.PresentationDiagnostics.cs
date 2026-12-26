using LobbyWatch;

internal sealed partial class MainForm
{
    internal Icon DiagnosticTrayIcon =>
        preview && !tray.Visible && tray.Icon is { } icon
            ? icon
            : throw new InvalidOperationException("Expected a hidden preview tray icon.");

    internal void DiagnosticSimpleRoster()
    {
        if (!preview || notifications || !SimpleCurrent || quickPlayers is not { Rows.Count: >= 4 })
            throw new InvalidOperationException("An isolated Simple roster preview is required");
        quickPlayers.Rows[1] = quickPlayers.Rows[1] with { Elo = "1972", LastElo = true };
        quickPlayers.Rows[2] = quickPlayers.Rows[2] with
        {
            Rating = 4,
            Note = "Coordinates lanes and calls waves early.",
        };
        quickPlayers.Rows[3] = quickPlayers.Rows[3] with
        {
            Rating = 1,
            Avoid = true,
            Elo = "1815",
            Note = "Left early.",
        };
    }

    internal void DiagnosticRosterScores()
    {
        if (!preview || notifications || quickPlayers is not { Rows.Count: >= 2 })
            throw new InvalidOperationException("Scoreboard examples require an isolated two-player preview");
        quickPlayers.Rows[0] = quickPlayers.Rows[0] with { Elo = "1807 → 1824 (+17)", LastElo = false };
        quickPlayers.Rows[1] = quickPlayers.Rows[1] with { Elo = "1760 → 1743 (-17)", LastElo = false };
        quickPlayers.AutoResizeRows();
    }

    // Hold the real layout steady for the compositor, even on a very fast disk.
    internal async Task CaptureFolderProgress(Func<Task> capture)
    {
        if (!preview || notifications || FolderCheck is not { } page || scanning)
            throw new InvalidOperationException("Progress capture requires an idle preview folder page.");
        page.BeginCheck();
        BeginScan("Checking map folder");
        try
        {
            ShowFolderProgress(103, 228);
            await capture();
        }
        finally
        {
            EndScan();
            operation.Text = "Ready";
            page.EndCheck(null, new MapFolderReview(catalog, official, scanner.RulesVersion));
        }
    }

    // River Crossing shares its sample hash with a stable Legion TD 2.0 upload.
    // The Updates views also use the bundled catalog, which can advance between captures.
    internal string DiagnosticLibraryUpgrade()
    {
        var snapshot = official.Snapshot;
        var installed = snapshot.Releases.Single(r => r.Name == "Legion_TD_2.0_Team_OZE.w3x");
        var latest = snapshot.OlderRelease(installed.Sha256)?.Latest
            ?? throw new InvalidOperationException("The sample Legion TD release should have a stable upgrade.");
        return $"Legion_TD_{latest}_Team_OZE.w3x";
    }

    // The simulated publisher lists a replacement for beta2. Its synthetic digest must be the
    // sole current reference while the real beta2 stays available as an earlier recorded upload.
    internal void DiagnosticUseFixturePublisher()
    {
        if (!preview || notifications)
            throw new InvalidOperationException("A simulated publisher requires an isolated preview");
        catalogs.Enable(MapCatalogs.Signed, false);
    }

    internal (string Card, string Footer, string Color, string Badge, bool BadgeVisible) DiagnosticMonitoringView(
        MenuActivityView view,
        bool localChecks = true
    )
    {
        if (!preview || notifications)
            throw new InvalidOperationException("Fixture views require an isolated preview");
        // Exercise the actual floating display through the production renderer,
        // while keeping the fixture window hidden and disconnected from Warcraft.
        badge ??= new StatusDisplayForm();
        settings.Presentation.BadgeMode = BadgeMode.Never;
        settings.Observation.OpenMapDetectionEnabled = localChecks;
        previewMenuView = view;
        diagnosticActivity = activityTracker.Update(view, settings, DateTimeOffset.UtcNow);
        RefreshStatusDisplays(view);
        RefreshUpdateNotice();
        if (
            mapCard.Display is { } card
            && (
                card.Current && card.Body.Length > 0 && monitoringLine.Text.Contains(card.Body)
                || MapFlagText
                    .Each(
                        MapFlags.OfficialNameDifferentHash
                            | MapFlags.NotTheAdvertisedFile
                            | MapFlags.SameNameDifferentFile
                    )
                    .Any(flag =>
                        monitoringLine.Text.Contains(MapFlagText.Headline(flag))
                        || monitoringLine.Text.Contains(MapFlagText.Label(flag))
                    )
            )
        )
            throw new InvalidOperationException(
                "Fixture monitoring line repeated the verdict or warning: " + monitoringLine.Text
            );
        return (
            currentMapText,
            monitoringLine.Text,
            ColorTranslator.ToHtml(mapCard.AccentColor),
            badge.DiagnosticSnapshot.Body,
            badge.Visible
        );
    }

    internal StatusDisplayForm? DiagnosticBadgeDisplay => badge;

    internal Task DiagnosticApplySettings(Settings value) => ApplySettings(value);

    internal Settings DiagnosticSettings => settings.DeepClone();

    internal (string Status, MapDisplayCategory Category, string Serialized) DiagnosticPresentation(string hash)
    {
        var row = new MapRow
        {
            Path = "harmless-presentation-fixture.w3x",
            Hash = hash,
            Observation = MapFileObservation.ManualScan,
        };
        UpdateStatus(row);
        return (row.Status, DisplayFor(row).Category, LobbyWatch.Json.Write(row));
    }
}
