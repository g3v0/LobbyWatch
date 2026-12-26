using LobbyWatch;

internal static partial class Program
{
#if !LOBBYWATCH_DISTRIBUTION
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    // Fixture windows share one UI thread. Form.Activate would request foreground
    // activation, which a background test should never need.
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetActiveWindow")]
    internal static extern nint SetFixtureActiveWindow(nint window);

    static partial void TryRunDiagnostic(string[] args, ref bool handled);
#endif

    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // .NET 10 themes native edit controls, menus, scrollbars and common
        // dialogs as well as our painted surfaces. Windows supplies fallbacks.
        Application.SetColorMode(SystemColorMode.Dark);
#if !LOBBYWATCH_DISTRIBUTION
        if (args.Length == 2 && args[0] == "--workspace-smoke")
        {
            WorkspaceSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--postgame-smoke")
        {
            PostGameSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--settings-theme-smoke")
        {
            SettingsThemeSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--stability-smoke")
        {
            StabilitySmoke(args[1]);
            return;
        }
        if (args.Length is 2 or 3 && args[0] is "--ui-capture" or "--ui-capture-no-drags")
        {
            UiCapture(args[1], args.Length == 3 ? args[2] : null);
            return;
        }
        if (args.Length == 2 && args[0] == "--ui-capture-with-grid-drags")
        {
            UiCapture(args[1], null, gridDrags: true);
            return;
        }
        if (args.Length == 2 && args[0] == "--branding-capture")
        {
            UiCapture(args[1], null, CapturePages.Branding);
            return;
        }
        if (args.Length == 2 && args[0] == "--guide-options-capture")
        {
            UiCapture(args[1], null, CapturePages.GuideOptions);
            return;
        }
        if (args.Length == 2 && args[0] == "--folder-and-matches-capture")
        {
            UiCapture(args[1], null, CapturePages.FolderAndMatches);
            return;
        }
        if (args.Length == 2 && args[0] == "--folder-cleanup-capture")
        {
            UiCapture(args[1], null, CapturePages.FolderCleanup);
            return;
        }
        if (args.Length == 2 && args[0] == "--workspaces-capture")
        {
            UiCapture(args[1], null, CapturePages.Workspaces);
            return;
        }
        if (args.Length == 2 && args[0] == "--map-details-capture")
        {
            UiCapture(args[1], null, CapturePages.MapDetails);
            return;
        }
        if (args.Length == 2 && args[0] == "--pane-drags-capture")
        {
            UiCapture(args[1], null, CapturePages.PaneDrags);
            return;
        }
        if (args.Length == 2 && args[0] == "--lobby-overlay-capture")
        {
            UiCapture(args[1], null, CapturePages.LobbyOverlays);
            return;
        }
        if (args.Length == 2 && args[0] == "--hive-browser-capture")
        {
            HiveBrowserCapture(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--history-cards-capture")
        {
            UiCapture(args[1], null, CapturePages.HistoryCards);
            return;
        }
        if (args.Length == 3 && args[0] == "--update-banner-capture")
        {
            UiCapture(args[1], null, CapturePages.UpdateBanner, updateFeed: args[2]);
            return;
        }
        if (args.Length == 2 && args[0] == "--lobbywatch-smoke")
        {
            LobbyWatchSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--match-history-smoke")
        {
            MatchHistorySmoke(args[1]);
            return;
        }
        if (args.Length == 3 && args[0] == "--design-preview" && args[2] is "hud" or "badge")
        {
            // Own the preview loop with the dashboard: the click-through badge has no close button.
            using var shell = new MainForm(true, Path.GetFullPath(args[1]), false);
            if (args[2] == "badge")
            {
                using var badge = PreviewBadge();
                shell.Shown += (_, _) => badge.SetDisplayVisible(true);
                Application.Run(shell);
            }
            else
            {
                var scratch = Directory.CreateTempSubdirectory("LobbyWatch-hud-preview-");
                try
                {
                    var scene = HudScene(scratch.FullName);
                    using var hud = new GameHudForm(scene.Notes, Screen.FromControl(shell).WorkingArea, scene.History);
                    shell.Shown += (_, _) =>
                    {
                        hud.Render(scene.Card, scene.Players, lastRoster: scene.Players, winner: 0);
                        hud.Show();
                    };
                    Application.Run(shell);
                }
                finally
                {
                    scratch.Delete(true);
                }
            }
            return;
        }
        if (args.Length == 2 && args[0] == "--design-preview")
        {
            using var form = new MainForm(true, Path.GetFullPath(args[1]), false);
            form.DiagnosticClearRows();
            form.DiagnosticReviewRows();
            form.Text = "LobbyWatch · Design preview";
            form.RenderHighlightedStatus(BadgeScenes()["official-verified"]);
            Application.Run(form);
            return;
        }
        if (args.Length == 2 && args[0] == "--help-smoke")
        {
            HelpSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--review-smoke")
        {
            ReviewSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--discovery-smoke")
        {
            DiscoverySmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--players-smoke")
        {
            PlayersSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--activity-layout-smoke")
        {
            ActivityLayoutSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--badge-layout-smoke")
        {
            BadgeLayoutSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--selection-layout-smoke")
        {
            SelectionLayoutSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--presentation-smoke")
        {
            PresentationSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--hash-workflow-smoke")
        {
            HashWorkflowSmoke(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--perf-benchmark-smoke")
        {
            PerformanceBenchmarkSmoke(args[1]);
            return;
        }
        bool handled = false;
        TryRunDiagnostic(args, ref handled);
        if (handled)
            return;
#endif
        // An unknown diagnostic flag must never fall through into live monitoring.
        if (args.Length > 0)
        {
            Environment.ExitCode = 2;
            return;
        }
        string state = ProfilePaths.State;
        RunPortable(ProfilePaths.InstanceMutex, state, new PortableUpdates(AppContext.BaseDirectory), () =>
            new MainForm(stateOverride: state)
        );
    }

    internal static void RunPortable(
        string mutexName,
        string state,
        PortableUpdates installation,
        Func<MainForm> createWindow,
        AppUpdateSession? session = null
    )
    {
        using var singleInstance = new Mutex(true, mutexName, out bool first);
        if (!first)
        {
            MessageBox.Show("LobbyWatch is already running. Open it from the tray icon.");
            return;
        }
        void Launch(string path)
        {
            singleInstance.Dispose();
            using var child = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(path)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(path)!,
                }
            ) ?? throw new IOException("Could not start LobbyWatch.");
        }
        if (installation.Forward() is { } target)
        {
            try
            {
                Launch(target);
            }
            catch (Exception error)
            {
                MessageBox.Show("Could not start the update. Reopen LobbyWatch. " + error.Message);
            }
            return;
        }
        if (state == ProfilePaths.State)
        {
            try
            {
                ProfilePaths.MigrateIfNeeded();
            }
            catch (Exception e)
                when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                MessageBox.Show("LobbyWatch could not open your profile. " + e.Message, "LobbyWatch");
                return;
            }
        }
        if (!SetupWizard.Startup(state))
            return;
        using var mainWindow = createWindow();
        using var updates = mainWindow.ConnectUpdates(installation, session);
        Application.Run(mainWindow);
        if (mainWindow.NormalExit && updates.Finish(mainWindow.UpdateNow) is { } restart && updates.GameClosed())
        {
            try
            {
                Launch(restart);
            }
            catch (Exception error)
            {
                updates.Report("Please reopen LobbyWatch. " + error.Message);
            }
        }
    }
}
