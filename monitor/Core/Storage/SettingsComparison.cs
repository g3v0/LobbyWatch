namespace LobbyWatch;

public sealed record SettingDifference(string Section, string Setting, string Current, string Default);

public static class SettingsComparison
{
    // Compare the same normalized model used by Apply. Layout collections represent
    // saved choices, not a stable list of monitor or column IDs across machines.
    public static List<SettingDifference> Differences(Settings edited, MapCatalogs? catalogs = null)
    {
        var defaults = new Settings().Normalize();
        var current = edited.DeepClone();
        var result = new List<SettingDifference>();
        var baseline = Values(defaults);
        foreach (var (key, value) in Values(current))
            if (baseline[key] != value)
                result.Add(new(key.Section, key.Name, value, baseline[key]));
        if (catalogs == null)
            return result;
        if (catalogs.SignedOverride.Length != 0)
            result.Add(new("Catalogs", "Signed feed address", "Custom", "Built-in"));
        foreach (var source in catalogs.Sources().Append(catalogs.TowerSource))
        {
            string name = source.GitHub ? source.Metadata?.Family ?? source.Name : source.Name;
            if (source.Community)
                result.Add(
                    new("Community", name, source.Enabled ? source.Schedule.Label : "Disabled", "No subscription")
                );
            else if (!source.Enabled)
                result.Add(new("Catalogs", name, "Disabled", "Enabled"));
            if (!source.Schedule.IsDefault && !source.Community)
                result.Add(
                    new(
                        "Frequency",
                        name,
                        source.Schedule.Label,
                        source.Schedule.Select(source.Schedule.DefaultMinutes).Label
                    )
                );
        }
        return result;

        Dictionary<(string Section, string Name), string> Values(Settings s)
        {
            var fields = new Dictionary<(string, string), string>();
            string section = "General";
            void Add(string name, object value) =>
                fields.Add(
                    (section, name),
                    value switch
                    {
                        bool toggle => toggle ? "On" : "Off",
                        Enum option => System.Text.RegularExpressions.Regex.Replace(
                            option.ToString(),
                            "(?<=[a-z])(?=[A-Z])",
                            " "
                        ),
                        _ => value.ToString() ?? "",
                    }
                );
            var p = s.Presentation;
            var o = s.Observation;
            Add("Advanced mode", p.AdvancedMode);
            Add("Monitoring", s.MonitoringEnabled);
            Add("Close to tray", p.CloseToTray);
            Add("Minimize to tray", p.MinimizeToTray);
            Add("Main window on top", p.MainAlwaysOnTop);
            Add("Match review on top", p.ReviewAlwaysOnTop);
            Add("Post-game review", p.PostGameReview);
            Add("Local skill", p.LocalSkill);
            Add("Player names", p.BattleTagStyle);
            section = "Monitoring";
            Add("Game detection", s.MenuDetectionEnabled);
            Add("Follow menus and lobbies", o.MenuTransport);
            Add("Require menu confirmation", o.RequireMenuConfirmation);
            Add("Read listing hashes", o.ListingIdentityEnabled);
            Add("Follow highlighted lobby", o.FollowHighlightedLobby);
            Add("List icon interval", $"{o.ListIconPollMilliseconds} ms");
            Add("Listing hash interval", $"{o.ListingHashPollMilliseconds} ms");
            Add("Highlighted lobby interval", $"{o.HighlightPollMilliseconds} ms");
            Add("Scoreboard interval", $"{o.ScoreboardPollMilliseconds} ms");
            Add("Local file checks", o.OpenMapDetectionEnabled);
            section = "Updates";
            Add("App checks", s.AppSchedule.Label);
            Add("Release channel", s.IncludeReleaseCandidates ? "Stable + previews" : "Stable");
            Add("Restart when updating from Settings", s.RestartAfterUpdate);
            section = "Maps";
            Add(
                "Maps folder",
                s.MapsFolder.Equals(defaults.MapsFolder, StringComparison.OrdinalIgnoreCase)
                    ? "Download folder"
                    : "Custom"
            );
            Add("Game executable", s.GameExecutable.Length == 0 ? "Automatic" : "Custom");
            Add("Confirmed large folders", s.ConfirmedLargeMapFolders.Count);
            Add("Show map location count", p.ShowMapLocationCount);
            Add("Played time", p.PlayedTime);
            Add("Latest selection only", p.OnlyLatestSelected);
            Add("Search by word", p.SplitLocalMapSearch);
            Add("Map artwork", p.MapArtwork);
            Add("Offer updates at startup", p.OfferMapUpdates);
            section = "In game";
            Add("Lobby verdict icons", p.LobbyRows);
            Add("Automatic host warnings", p.HostWarnings.Enabled);
            Add("Minimum host sessions", p.HostWarnings.MinimumSessions);
            Add("Fake sessions above", $"{p.HostWarnings.OverallPercent}%");
            Add($"Fake sessions in last {HostRecord.RecentWindow}", p.HostWarnings.RecentFake);
            Add("Joined lobby annotations", p.JoinedLobbyAnnotations);
            Add("HUD shortcut", p.HudShortcut);
            Add("Show card in HUD", p.HudShowsCard);
            section = "Displays";
            Add("Desktop badge", p.BadgeMode);
            Add("Monitor", p.MonitorIndex + 1);
            Add("Corner", p.Corner);
            Add("Opacity", p.Opacity.ToString("P0"));
            Add("Badge duration", $"{p.DurationSeconds} s");
            foreach (var category in Enum.GetValues<MapDisplayCategory>())
            {
                var style = p.Style(category);
                section = category switch
                {
                    MapDisplayCategory.KnownCheat => "Known cheat",
                    MapDisplayCategory.ReviewRequired => "Review",
                    _ => category.ToString(),
                };
                Add("Label", style.Label);
                Add("Color", style.ColorRgb);
                Add("Tray alerts", style.TrayEnabled);
                Add("Sound", style.SoundEnabled);
            }
            section = "Layout";
            Add("HUD offset", $"{p.HudOffset.X}, {p.HudOffset.Y}");
            Add("HUD guide dismissed", p.HudGuideDismissed);
            Add("Monitor split", p.MonitorSplit.ToString("0.##%"));
            Add(
                "Side tab",
                p.MonitorSideTab switch
                {
                    1 => "Players",
                    2 => "Raw text",
                    _ => "Details",
                }
            );
            Add("Lobby history filter", p.LobbyHistoryScope);
            Add("Saved match columns", p.MatchColumns.Length);
            Add("Saved player column widths", p.PlayerColumnWidths.Count);
            Add("Saved pane positions", p.WorkspaceSplits.Count);
            return fields;
        }
    }
}
