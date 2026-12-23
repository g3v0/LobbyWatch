using System.Diagnostics;
using System.Runtime.InteropServices;
using LobbyWatch;

internal static partial class Program
{
    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetNameFromIDList(nint item, uint form, out nint name);

    static void PresentationSmoke(string destination)
    {
        string output = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string state = Path.Combine(
            Path.GetDirectoryName(output)!,
            "presentation-state-" + Guid.NewGuid().ToString("N")
        );
        string mapsFolder = Directory.CreateDirectory(Path.Combine(state, "maps")).FullName;
        var store = new SettingsStore(Path.Combine(state, "settings.json"));
        store.Save(new Settings { MapsFolder = mapsFolder });
        using var host = new MainForm(true, state, false);
        host.Shown += async (_, _) =>
        {
            var checks = new List<string>();
            void Check(bool ok, string message)
            {
                if (!ok)
                    throw new Exception(message);
                checks.Add(message);
            }
            try
            {
                var revealed = new List<string>();
                string shellTarget = Path.Combine(Path.GetDirectoryName(output)!, "Map, côte 1.w3x");
                File.WriteAllText(shellTarget, "Explorer selection fixture");
                bool IsTarget(nint item)
                {
                    // Read the exact filesystem item that the shell would select, without opening a window.
                    int result = SHGetNameFromIDList(
                        item,
                        0x80058000 /* SIGDN_FILESYSPATH */
                        ,
                        out var name
                    );
                    try
                    {
                        return result >= 0
                            && string.Equals(
                                Marshal.PtrToStringUni(name),
                                shellTarget,
                                StringComparison.OrdinalIgnoreCase
                            );
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(name);
                    }
                }
                Check(
                    ExplorerSelection.TrySelect(shellTarget, IsTarget),
                    "The shell resolves the exact file including spaces, punctuation and accents"
                );
                File.Delete(shellTarget);
                Check(
                    !ExplorerSelection.TrySelect(shellTarget, _ => throw new Exception("Unexpected shell item")),
                    "A deleted file cannot open the wrong location"
                );
                using (
                    var evidence = new WardEvidence(path =>
                    {
                        revealed.Add(path);
                        return true;
                    })
                    {
                        Width = 320,
                    }
                )
                {
                    string[] paths = [@"C:\Fixture\Copies, old\Map A.w3x", @"C:\Fixture\Download\Map A.w3x"];
                    var files = paths
                        .Select(p => new EvidenceFile(p, "", "", "Unknown"))
                        .Append(new("Map B.w3x", "", "", ""))
                        .ToArray();
                    evidence.SetDocument(files);
                    AppTheme.Apply(evidence);
                    var buttons = evidence
                        .Controls.Find("RevealEvidenceFile", false)
                        .OfType<Button>()
                        .OrderBy(b => b.TabIndex)
                        .ToArray();
                    Check(
                        buttons.Length == paths.Length
                            && buttons.Select(b => b.AccessibleDescription).SequenceEqual(paths),
                        "Each absolute file path has its own Explorer button, including same-name files in different folders"
                    );
                    Check(
                        buttons.All(b =>
                            b.TabStop
                            && b.Width == b.Height
                            && b.AccessibleName!.Contains("File Explorer")
                            && evidence.ClientRectangle.Contains(b.Bounds)
                        )
                            && buttons[0].Bottom < buttons[1].Top,
                        "Explorer buttons are keyboard accessible and sit on separate cards"
                    );
                    evidence.Width = 240;
                    evidence.SetDocument(files);
                    Check(
                        buttons.All(b => evidence.Controls.Contains(b) && evidence.ClientRectangle.Contains(b.Bounds)),
                        "Wrapping a narrow file card keeps its Explorer button and keyboard order"
                    );
                    buttons[1].PerformClick();
                    buttons[0].PerformClick();
                    Check(revealed.SequenceEqual(paths.Reverse()), "Each Explorer action selects its own full path");
                    evidence.SetDocument([files[1]]);
                    buttons[0].PerformClick();
                    Check(
                        buttons[1].IsDisposed && revealed[^1] == paths[1],
                        "After switching maps only the current path can be selected"
                    );
                }
                host.DiagnosticAdvanced(true);
                ((Button)host.Controls.Find("MenuAction.Connect", true).Single()).Enabled = true;
                Size initialSize = host.Size;
                void CheckMenuActions(Size size, string scenario)
                {
                    host.Size = size;
                    host.PerformLayout();
                    foreach (string name in new[] { "Connect", "Listings", "Status", "Settings" })
                    {
                        var button = host.Controls.Find("MenuAction." + name, true).OfType<Button>().Single();
                        // Simulate a required confirmation without connecting to a game.
                        Check(
                            MenuActionUnobscured(host, button),
                            $"{scenario}: {name} action is fully visible and receives hit tests across its surface. {hitTestFailure}"
                        );
                        if (name != "Connect")
                            Check(button.Enabled, $"{scenario}: {name} action remains enabled");
                    }
                    using var picture = new Bitmap(host.Width, host.Height);
                    host.DrawToBitmap(picture, new Rectangle(Point.Empty, host.Size));
                    picture.Save(Path.Combine(Path.GetDirectoryName(output)!, "menu-actions-" + scenario + ".png"));
                }
                CheckMenuActions(initialSize, "normal");
                CheckMenuActions(host.MinimumSize, "minimum");
                host.Size = initialSize;
                host.PerformLayout();
                var settings = new Settings();
                settings.Presentation.AdvancedMode = true;
                settings.Presentation.Corner = DisplayCorner.BottomLeft;
                using (var editor = new SettingsForm(settings))
                {
                    editor.CreateControl();
                    Check(
                        editor.DiagnosticEditsIsolated && editor.EditedSettings == null,
                        "Settings editing is isolated until Save"
                    );
                    Check(
                        editor.DiagnosticDraftSnapshot.Presentation.Corner == DisplayCorner.BottomLeft,
                        "Configured corner is available before opening settings"
                    );
                    var clone = editor.DiagnosticDraftSnapshot;
                    clone.Presentation.KnownCheat.Label = "Changed outside dialog";
                    Check(
                        editor.DiagnosticDraftSnapshot.Presentation.KnownCheat.Label
                            != clone.Presentation.KnownCheat.Label
                            && settings.Presentation.KnownCheat.Label == "Known cheat",
                        "Diagnostic snapshots cannot mutate editor or live settings"
                    );
                    Check(
                        editor.DiagnosticSnapshot.Categories == 4 && !editor.DiagnosticSnapshot.Badge,
                        "All four categories exist and the desktop badge defaults off"
                    );
                    editor.Show(host);
                    Check(
                        editor.DiagnosticDraftSnapshot.Presentation.Corner == DisplayCorner.BottomLeft,
                        "Opening settings preserves the configured corner"
                    );
                    var tabs = editor
                        .Controls.OfType<TableLayoutPanel>()
                        .Single()
                        .Controls.OfType<TabControl>()
                        .Single();
                    for (int index = 0; index < tabs.TabPages.Count; index++)
                    {
                        tabs.SelectedIndex = index;
                        editor.PerformLayout();
                        using var picture = new Bitmap(editor.Width, editor.Height);
                        editor.DrawToBitmap(picture, new Rectangle(0, 0, editor.Width, editor.Height));
                        picture.Save(Path.Combine(Path.GetDirectoryName(output)!, $"settings-preview-{index}.png"));
                    }
                    editor.Close();
                    Check(editor.EditedSettings == null, "Closing settings without Save preserves live settings");
                }
                // Let the closed settings window return focus before measuring the badge.
                await Task.Delay(200);
                using (var badge = new StatusDisplayForm())
                {
                    int activations = 0;
                    badge.Activated += (_, _) => activations++;
                    settings.Presentation.MonitorIndex = 31;
                    settings.Presentation.Opacity = 1;
                    void CheckOperationPreservesFocus(string stage, Action operation)
                    {
                        nint before = GetForegroundWindow();
                        operation();
                        nint after = GetForegroundWindow();
                        nint badgeWindow = badge.IsHandleCreated ? badge.Handle : 0;
                        Check(
                            after == before
                                && (badgeWindow == 0 || after != badgeWindow)
                                && !badge.ContainsFocus
                                && activations == 0,
                            $"{stage} synchronously preserves foreground (before={before}, after={after}, badge={badgeWindow}, activations={activations})"
                        );
                    }
                    void CheckBadgeFocus(string stage)
                    {
                        nint after = GetForegroundWindow();
                        // Other applications may legitimately change foreground
                        // while this fixture awaits message processing. The badge
                        // must never activate, including transiently in that wait.
                        Check(
                            after != badge.Handle && !badge.ContainsFocus && activations == 0,
                            $"{stage} remains nonactivating after settling (foreground={after}, badge={badge.Handle}, activations={activations})"
                        );
                    }
                    CheckOperationPreservesFocus("Initial badge configuration", () =>
                        badge.Configure(settings.Presentation)
                    );
                    var historical = new SelectedLobbyDisplay(
                        "Fixture file",
                        "Last check: No known signatures",
                        "Checks paused",
                        "#123456",
                        true
                    );
                    badge.Render(historical);
                    CheckOperationPreservesFocus("Initial automatic badge show", () => badge.SetDisplayVisible(true));
                    await Task.Delay(100);
                    var actual = badge.DiagnosticSnapshot;
                    Check(
                        !badge.ShowInTaskbar
                            && badge.FormBorderStyle == FormBorderStyle.None
                            && actual.NonActivatingShow
                            && actual.TopMost
                            && (GetWindowLongPtr(badge.Handle, -20).ToInt64() & 0x08080028) == 0x08080028,
                        "Badge's actual native window is nonactivating, layered, click-through and topmost"
                    );
                    CheckBadgeFocus("Initial automatic badge show");
                    Check(
                        badge.DiagnosticBoundsWithinScreen,
                        "Unavailable monitor selection is clamped to a real work area"
                    );
                    Check(
                        actual.Cue.Contains("Checks paused") && actual.Body.Contains("No known signature"),
                        "Paused evidence remains visibly qualified"
                    );
                    CheckOperationPreservesFocus("Automatic badge hide", () => badge.SetDisplayVisible(false));
                    await Task.Delay(50);
                    Check(!badge.Visible, "Badge can hide before a later automatic show");
                    CheckBadgeFocus("Automatic badge hide");
                    CheckOperationPreservesFocus("Repeated automatic badge show", () => badge.SetDisplayVisible(true));
                    await Task.Delay(100);
                    Check(
                        badge.Visible && badge.DiagnosticSnapshot.TopMost,
                        "Repeated badge show retains native topmost placement"
                    );
                    CheckBadgeFocus("Repeated automatic badge show");
                    foreach (double opacity in new[] { 0.55, 1.0 })
                    {
                        settings.Presentation.Opacity = opacity;
                        CheckOperationPreservesFocus($"Visible opacity update to {opacity}", () =>
                            badge.Configure(settings.Presentation)
                        );
                        await Task.Delay(50);
                        Check(
                            (GetWindowLongPtr(badge.Handle, -20).ToInt64() & 0x08080028) == 0x08080028,
                            $"Visible opacity update to {opacity} retains all native badge styles"
                        );
                        CheckBadgeFocus($"Visible opacity update to {opacity}");
                    }
                    Rectangle previousBounds = badge.Bounds;
                    settings.Presentation.Corner = DisplayCorner.TopRight;
                    CheckOperationPreservesFocus("Visible badge reposition", () =>
                        badge.Configure(settings.Presentation)
                    );
                    await Task.Delay(50);
                    Check(
                        badge.Bounds != previousBounds
                            && badge.DiagnosticBoundsWithinScreen
                            && badge.DiagnosticSnapshot.TopMost,
                        "Visible badge reposition changes its corner while retaining on-screen native topmost bounds"
                    );
                    CheckBadgeFocus("Visible badge reposition");
                    long rendered = badge.DiagnosticRenderCount;
                    long allocated = GC.GetAllocatedBytesForCurrentThread();
                    var timer = Stopwatch.StartNew();
                    for (int i = 0; i < 1000; i++)
                        badge.Render(historical);
                    timer.Stop();
                    Check(
                        badge.DiagnosticRenderCount == rendered,
                        "One thousand unchanged presentations do not redraw controls"
                    );
                    var performance = new
                    {
                        renders = 1000,
                        milliseconds = timer.Elapsed.TotalMilliseconds,
                        allocated_bytes = GC.GetAllocatedBytesForCurrentThread() - allocated,
                    };
                    File.WriteAllText(
                        Path.Combine(Path.GetDirectoryName(output)!, "display-render-performance.json"),
                        LobbyWatch.Json.Write(performance)
                    );
                    using (var picture = new Bitmap(badge.Width, badge.Height))
                    {
                        badge.DrawToBitmap(picture, badge.ClientRectangle);
                        picture.Save(Path.Combine(Path.GetDirectoryName(output)!, "badge-preview.png"));
                    }
                    badge.Render(
                        new(new string('x', 1000), new string('y', 10000), new string('z', 1000), "invalid", true)
                    );
                    Check(
                        badge.DiagnosticSnapshot.Title.Length <= 101
                            && badge.DiagnosticSnapshot.Body.Length <= 641
                            && badge.DiagnosticSnapshot.Cue.Length <= 221,
                        "Display text and invalid colors are bounded"
                    );
                    CheckOperationPreservesFocus("Final badge hide", () => badge.SetDisplayVisible(false));
                    Check(!badge.Visible, "Visibility gate hides the badge immediately");
                }
                Check(!StatusAlertSound.TryPlay(MapDisplayCategory.KnownCheat, false), "Disabled sound does not play");
                string identityState = Path.Combine(Path.GetDirectoryName(output)!, "identity-labels");
                var identity = WriteIdentityFixture(identityState, cheat: true);
                using (var monitor = new MainForm(true, identityState, false))
                {
                    string CopyLabel() =>
                        monitor
                            .CurrentEvidencePage()
                            .OfType<EvidenceFile>()
                            .Single(f => f.Path == identity.OfficialPath)
                            .Standing;
                    monitor.DiagnosticMonitoringView(identity.Highlighted(IdentityFixture.OtherSha1));
                    Check(
                        CopyLabel() == "Older release (Verified)",
                        "The listed namesake carries its verified file verdict"
                    );
                    var edited = monitor.DiagnosticSettings;
                    edited.Presentation.Trusted.Label = "Fixture trusted";
                    await monitor.DiagnosticApplySettings(edited);
                    monitor.DiagnosticMonitoringView(identity.Highlighted(IdentityFixture.OtherSha1));
                    Check(
                        CopyLabel() == "Fixture trusted (Verified)",
                        "Changing the trusted verdict updates the namesake on the current card's Evidence page"
                    );
                    CheckHistoricalFileVerdicts(monitor, identity, Check);
                }
                var disabled = new Settings
                {
                    MapsFolder = mapsFolder,
                    Observation = new()
                    {
                        MenuTransport = MenuTransportKind.Disabled,
                        ListingIdentityEnabled = false,
                        OpenMapDetectionEnabled = false,
                    },
                };
                await host.DiagnosticApplySettings(disabled);
                Check(
                    host.DiagnosticSettings.Observation.MenuTransport == MenuTransportKind.Disabled
                        && !host.DiagnosticSettings.Observation.OpenMapDetectionEnabled,
                    "Provider and map-source settings apply independently"
                );
                string hash = new('a', 64);
                var presentation = host.DiagnosticPresentation(hash);
                Check(
                    presentation.Category == MapDisplayCategory.Unknown
                        && !presentation.Serialized.Contains("\"display\""),
                    "Unclassified local bytes stay unknown; derived display state is not persisted in history"
                );
                var direct = disabled.DeepClone();
                direct.Observation.MenuTransport = MenuTransportKind.DirectSocket;
                await host.DiagnosticApplySettings(direct);
                Check(
                    host.DiagnosticSettings.Observation.MenuTransport == MenuTransportKind.DirectSocket
                        && !host.DiagnosticSettings.Observation.ListingIdentityEnabled,
                    "Changing message feed leaves listing reads disabled"
                );
                await CheckSettingsApplication(host, state, Check);
                File.WriteAllText(
                    output,
                    LobbyWatch.Json.Write(
                        new
                        {
                            passed = true,
                            checks = checks.Count,
                            descriptions = checks,
                            game_access = "None; preview form and synthetic evidence only",
                        }
                    )
                );
            }
            catch (Exception error)
            {
                Environment.ExitCode = 1;
                File.WriteAllText(
                    output,
                    LobbyWatch.Json.Write(
                        new
                        {
                            passed = false,
                            checks = checks.Count,
                            descriptions = checks,
                            error = error.ToString(),
                        }
                    )
                );
            }
            finally
            {
                host.Close();
            }
        };
        Application.Run(host);
    }

    static void CheckHistoricalFileVerdicts(MainForm monitor, IdentityFixture fixture, Action<bool, string> check)
    {
        PreviewHandles(monitor);
        monitor.DiagnosticMonitoringView(new(new(MenuPhase.Menus), new(null, null, "fixture", false), true, 1, 1));
        monitor.DiagnosticDiscoveryActivity(
            new(MapActivityKind.Files, "files", "", "Open files", "", "", false, true),
            fixture.Maps
        );
        monitor.DiagnosticClearRows();
        monitor.DiagnosticShowLocalFiles();
        monitor.DiagnosticObserveFile(fixture.SavedPath);
        var row = monitor.DiagnosticDiscoveryRow(fixture.SavedPath)!;
        var card = monitor.Controls.Find("CurrentMapCard", true).OfType<CurrentMapCard>().Single();
        var details = monitor.Controls.Find("SelectionEvidence", true).OfType<WardEvidence>().Single();
        row.AdvertisementMismatch = "The checked file differed from the lobby's advertised hash.";
        foreach (
            var (hash, caption) in new[]
            {
                (IdentityFixture.OtherSha256, "Last check: Known cheat"),
                (new string('c', 64), "Last check: Fake map"),
            }
        )
        {
            row.Hash = hash;
            row.AcceptVerification(DateTimeOffset.UtcNow);
            row.BeginVerification(MapVerificationReason.FileReplaced, true);
            monitor.DiagnosticRefreshRows();
            check(
                card.Display is { Historical: true, Strong: false } shown
                    && shown.Body == caption
                    && details.Document.OfType<EvidenceBadge>().First().Text == caption
                    && row.Hash.Length == 0,
                "The card and Details preserve the previous file's verdict and qualify it during recheck: " + caption
            );
        }
    }

    static async Task CheckSettingsApplication(MainForm host, string state, Action<bool, string> check)
    {
        var allowed = host.DiagnosticSettings;
        allowed.Presentation.AdvancedMode = true;
        allowed.Observation.ListingIdentityEnabled = true;
        await host.DiagnosticApplySettings(allowed);
        ((Button)host.Controls.Find("MenuAction.Listings", true).Single()).PerformClick();
        var resolve = (CheckBox)host.Controls.Find("ResolveListingHashes", true).Single();
        check(resolve.Enabled && resolve.Checked, "Listings starts with permission to resolve hashes");
        resolve.Checked = false;
        await host.DiagnosticApplySettings(host.DiagnosticSettings);
        check(!resolve.Checked, "Saving unchanged settings keeps hash reads switched off in the open Listings view");
        var style = host.DiagnosticSettings;
        style.Presentation.Unknown.Label = "Pending classification";
        await host.DiagnosticApplySettings(style);
        check(
            !resolve.Checked && host.DiagnosticSettings.Presentation.Unknown.Label == "Pending classification",
            "Changing a category label keeps hash reads switched off in the open Listings view"
        );

        var requested = host.DiagnosticSettings;
        requested.Presentation.MainAlwaysOnTop = true;
        requested.Observation.MenuTransport = MenuTransportKind.Disabled;
        string file = Path.Combine(state, "settings.json");
        bool rejected = false;
        using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try
            {
                await host.DiagnosticApplySettings(requested);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                rejected = true;
            }
        }
        var live = host.DiagnosticSettings;
        var saved = new SettingsStore(file).Load();
        check(
            rejected
                && saved.Error == null
                && !saved.Value.Presentation.MainAlwaysOnTop
                && saved.Value.Observation.MenuTransport == MenuTransportKind.DirectSocket,
            "The locked settings file rejects replacement and retains the saved pin and transport"
        );
        check(
            !live.Presentation.MainAlwaysOnTop
                && (GetWindowLongPtr(host.Handle, -20).ToInt64() & 8) == 0
                && live.Observation.MenuTransport == MenuTransportKind.DirectSocket,
            "A failed settings write leaves the live preferences and main window pin intact"
        );
        check(
            host.DiagnosticWatchedFolder == null,
            "Changing observation settings in preview never attaches a maps folder watcher"
        );

        bool appliedWhileOpen = false;
        bool original = host.DiagnosticSettings.Presentation.ShowMapLocationCount;
        host.BeginInvoke(() =>
        {
            var dialog = Application.OpenForms.OfType<SettingsForm>().Single();
            try
            {
                var counts = (CheckBox)dialog.Controls.Find("MapLocationCountSetting", true).Single();
                counts.Checked = !original;
                ((Button)dialog.Controls.Find("ApplySettings", true).Single()).PerformClick();
                appliedWhileOpen =
                    dialog.Visible
                    && host.DiagnosticSettings.Presentation.ShowMapLocationCount != original
                    && new SettingsStore(file).Load().Value.Presentation.ShowMapLocationCount != original;
                counts.Checked = original;
            }
            finally
            {
                ((Button)dialog.CancelButton!).PerformClick();
            }
        });
        ((Button)host.Controls.Find("MenuAction.Settings", true).Single()).PerformClick();
        check(
            appliedWhileOpen
                && host.DiagnosticSettings.Presentation.ShowMapLocationCount != original
                && new SettingsStore(file).Load().Value.Presentation.ShowMapLocationCount != original,
            "The sidebar Settings dialog applies to the running app and disk before closing, and Cancel keeps that save"
        );
    }

    static string hitTestFailure = "";

    static bool MenuActionUnobscured(Form host, Button button)
    {
        hitTestFailure = "";
        if (!button.Visible || button.Width < 8 || button.Height < 8 || button.Parent is null)
            return false;
        Rectangle screenBounds = button.RectangleToScreen(button.ClientRectangle);
        Point[] points =
        [
            new(2, 2),
            new(button.Width - 3, 2),
            new(2, button.Height - 3),
            new(button.Width - 3, button.Height - 3),
            new(button.Width / 2, button.Height / 2),
        ];
        Control expectedChild = button;
        for (Control? ancestor = button.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.Visible || !ancestor.RectangleToScreen(ancestor.ClientRectangle).Contains(screenBounds))
            {
                hitTestFailure =
                    $"Clipped by {ancestor.Name}/{ancestor.GetType().Name}: {ancestor.RectangleToScreen(ancestor.ClientRectangle)}, button {screenBounds}";
                return false;
            }
            foreach (Point point in points)
            {
                Point local = ancestor.PointToClient(button.PointToScreen(point));
                if (ancestor.GetChildAtPoint(local, GetChildAtPointSkip.Invisible) != expectedChild)
                {
                    hitTestFailure =
                        $"Hit {ancestor.GetChildAtPoint(local, GetChildAtPointSkip.Invisible)?.Name} instead of {expectedChild.Name} in {ancestor.Name}/{ancestor.GetType().Name} at {local}";
                    return false;
                }
            }
            if (ReferenceEquals(ancestor, host))
                return true;
            expectedChild = ancestor;
        }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr(nint window, int index);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint GetForegroundWindow();
}
