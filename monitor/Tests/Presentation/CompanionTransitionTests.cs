using LobbyWatch;

// Settings written by earlier versions can still contain companion window
// options. Loading them must preserve the other displays and monitoring choices.
internal static class CompanionTransitionTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
        }

        const string previous = """
            {
              "monitoring_enabled": false,
              "presentation": {
                "companion_enabled": true, "companion_always_on_top": true,
                "companion_shortcut": true, "companion_collapse": "LoadingAndPlaying",
                "monitor_index": 2, "hud_shows_card": true, "post_game_review": false
              },
              "observation": { "highlight_poll_milliseconds": 500, "scoreboard_poll_milliseconds": 1250 }
            }
            """;
        var settings = Json.Read<Settings>(previous).Normalize();
        Check(
            !settings.MonitoringEnabled
                && settings.Presentation is { MonitorIndex: 2, HudShowsCard: true, PostGameReview: false },
            "obsolete window preferences do not reset the HUD, review, display or monitoring"
        );
        Check(
            settings.Presentation.BadgeMode == BadgeMode.Never,
            "removing the window does not enable the desktop badge"
        );
        Check(
            settings.Observation
                is {
                    ListIconPollMilliseconds: 120,
                    ListingHashPollMilliseconds: 250,
                    HighlightPollMilliseconds: 500,
                    ScoreboardPollMilliseconds: 1250
                },
            "existing intervals survive alongside new defaults"
        );
        settings.Presentation.BadgeMode = BadgeMode.Brief;
        var saved = Json.Write(settings.DeepClone());
        Check(
            !saved.Contains("companion", StringComparison.OrdinalIgnoreCase),
            "saving drops obsolete window settings"
        );
        Check(
            Json.Read<Settings>(saved).Presentation
                is { BadgeMode: BadgeMode.Brief, MonitorIndex: 2, HudShowsCard: true },
            "independent badge and HUD choices still round trip"
        );
        Console.WriteLine($"{checks} companion-transition checks passed.");
    }
}
