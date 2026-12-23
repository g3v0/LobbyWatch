using LobbyWatch;

internal static partial class Program
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct HelpInfoFixture
    {
        public uint Size;
        public int ContextType,
            ControlId;
        public nint Item,
            ContextId;
        public Point Mouse;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint SendHelpFixture(nint window, uint message, nint wParam, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetActiveWindow")]
    static extern nint FixtureActiveWindow();

    static void HelpSmoke(string destination)
    {
        string output = Path.GetFullPath(destination),
            root = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(root);
        using var host = new MainForm(true, Path.Combine(root, "help-state-" + Guid.NewGuid().ToString("N")), false);
        var checks = new List<string>();
        void Check(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            checks.Add(message);
        }
        static bool Key(Control source, Keys key, int messageId = 0x0100)
        {
            var message = Message.Create(source.Handle, messageId, (nint)key, 0);
            return Application.FilterMessage(ref message);
        }
        static bool Right(Control target, bool parentRoute = false, Point? at = null)
        {
            var source = parentRoute ? target.Parent! : target;
            Point point = source.PointToClient(
                target.PointToScreen(at ?? new Point(target.Width / 2, target.Height / 2))
            );
            nint position = (nint)((point.X & 0xffff) | ((point.Y & 0xffff) << 16));
            var down = Message.Create(source.Handle, 0x0204, (nint)2, position);
            var up = Message.Create(source.Handle, 0x0205, 0, position);
            bool consumedDown = Application.FilterMessage(ref down);
            bool consumedUp = Application.FilterMessage(ref up);
            return consumedDown && consumedUp;
        }
        host.Shown += async (_, _) =>
        {
            try
            {
                host.DiagnosticAdvanced(true);
                host.DiagnosticShowLocalFiles();
                host.DiagnosticClearRows();
                var help = ControlHelp.Enable(host);
                var analyze = (Button)host.Controls.Find("InspectFile", true).Single();
                var connect = (Button)host.Controls.Find("MenuAction.Connect", true).Single();
                var search = (TextBox)host.Controls.Find("MapSearch", true).Single();
                var clear = (Button)host.Controls.Find("ClearMapSearch", true).Single();
                int activations = 0;
                analyze.Click += (_, _) => activations++;
                connect.Click += (_, _) => activations++;
                Check(!analyze.Enabled, "No selected file disables the file action");
                Check(Right(analyze, parentRoute: true), "Right-click routed to parent finds disabled button");
                Check(help.DiagnosticPopup is { Visible: true }, "Disabled action opens help");
                Check(
                    help.DiagnosticPopup!.AccessibleDescription!.Contains("select a local file"),
                    "Help explains the missing selection"
                );
                Check(activations == 0, "Requesting help does not activate a disabled action");
                Check(
                    Key(help.DiagnosticPopup, Keys.Escape) && !help.DiagnosticPopup.Visible,
                    "Escape dismisses the popup"
                );
                Check(!connect.Visible && !connect.Enabled, "Connection confirmation stays out of the idle interface");
                connect.Enabled = true;
                host.PerformLayout();
                Check(Right(connect), "Relevant connection confirmation has contextual help");
                Check(
                    help.DiagnosticPopup!.AccessibleDescription!.Contains("confirmation"),
                    "Connection help explains its prerequisites"
                );
                Key(help.DiagnosticPopup, Keys.Escape);
                connect.Enabled = false;
                Check(!Right(search), "Text field keeps its ordinary right-click menu");
                host.DiagnosticReviewRows();
                Check(analyze.Enabled, "Choosing fixture history enables the file action");
                Check(
                    Right(analyze) && !help.DiagnosticPopup!.AccessibleDescription!.Contains("Currently unavailable"),
                    "Enabled action omits stale disabled advice"
                );
                Check(activations == 0, "Right-click on enabled action does not start analysis");
                var previous = help.DiagnosticPopup!;
                Key(previous, Keys.Escape);
                analyze.Focus();
                Check(Key(analyze, Keys.F1) && help.DiagnosticPopup!.Visible, "F1 opens help for a focused action");
                Check(previous.IsDisposed, "Replacing help disposes the prior popup");
                Key(help.DiagnosticPopup!, Keys.Escape);
                Check(Key(analyze, Keys.Apps) && help.DiagnosticPopup!.Visible, "Keyboard context-menu key opens help");
                Key(help.DiagnosticPopup!, Keys.Escape);
                Check(activations == 0, "Keyboard help does not activate the action");
                Check(!Key(analyze, Keys.F10, 0x0104), "Unmodified F10 retains normal Windows menu handling");
                var input = search.Bounds;
                Check(!clear.Enabled && !clear.Visible, "Clear search starts hidden with an empty query");
                search.Text = "legion";
                Check(
                    clear.Visible
                        && clear.Enabled
                        && clear.Parent == search.Parent
                        && clear.Parent!.ClientRectangle.Contains(clear.Bounds)
                        && search.Bounds == input
                        && clear.Left >= search.Right
                        && ((DataGridView)host.Controls.Find("MapHistory", true).Single()).Rows.Count == 1,
                    "The inline clear button leaves the typing area stable"
                );
                clear.PerformClick();
                Check(
                    search.TextLength == 0
                        && !clear.Enabled
                        && !clear.Visible
                        && search.Focused
                        && search.Bounds == input,
                    "Clear search restores the query and focuses search"
                );
                Check(
                    ((DataGridView)host.Controls.Find("MapHistory", true).Single()).Rows.Count == 3,
                    "Clearing search restores all history"
                );
                Check(
                    analyze.AccessibleDescription!.Contains("map identity"),
                    "Control description exposes the explanation to accessibility clients"
                );

                connect.Enabled = true;
                search.Text = "legion";
                foreach (Size size in new[] { host.Size, host.MinimumSize })
                {
                    host.Size = size;
                    host.PerformLayout();
                    Check(
                        MenuActionUnobscured(host, clear) && clear.Left >= search.Right,
                        "Inline clear is reachable while filtering at " + size
                    );
                    Check(Right(connect, parentRoute: true), "Help opens at " + size);
                    var popup = help.DiagnosticPopup!;
                    Check(
                        Screen.FromControl(connect).WorkingArea.Contains(popup.Bounds),
                        "Help stays inside the screen at " + size
                    );
                    Check(
                        host.RectangleToScreen(host.ClientRectangle).Contains(popup.Bounds),
                        "Help stays inside the window at " + size
                    );
                    var content = (TableLayoutPanel)((ToolStripControlHost)popup.Items[0]).Control;
                    Check(
                        content.Controls.Cast<Control>().All(label => content.ClientRectangle.Contains(label.Bounds)),
                        "Help text fits its popup at " + size
                    );
                    Key(popup, Keys.Escape);
                }
                clear.PerformClick();
                Check(!clear.Visible && search.Focused, "Clear hides again at minimum size");
                host.Size = new(1320, 880);
                host.PerformLayout();
                var compare = (Button)host.Controls.Find("InspectFile", true).Single();
                Check(Right(compare), "Comparison help opens without choosing a file");
                using (var picture = new Bitmap(host.Width, host.Height))
                {
                    host.DrawToBitmap(picture, new Rectangle(Point.Empty, host.Size));
                    var popup = help.DiagnosticPopup!;
                    using var bubble = new Bitmap(popup.Width, popup.Height);
                    popup.DrawToBitmap(bubble, new Rectangle(Point.Empty, popup.Size));
                    using var drawing = Graphics.FromImage(picture);
                    drawing.DrawImageUnscaled(bubble, popup.Left - host.Left, popup.Top - host.Top);
                    picture.Save(Path.Combine(root, "right-click-help.png"));
                    bubble.Save(Path.Combine(root, "help-popup.png"));
                }
                Key(help.DiagnosticPopup!, Keys.Escape);
                async Task QueuedF1(Control target, ControlHelp handler, string expected)
                {
                    target.Focus();
                    Check(
                        PostMessage(target.Handle, 0x0100, (nint)Keys.F1, 1),
                        "Queue F1 to own control: " + target.Name
                    );
                    PostMessage(target.Handle, 0x0101, (nint)Keys.F1, unchecked((nint)0xC0000001));
                    for (int i = 0; i < 25 && handler.DiagnosticPopup?.Visible != true; i++)
                        await Task.Delay(20);
                    // A help bubble closes itself when another application is
                    // active, so this check only means something while this
                    // fixture holds the foreground. Say so instead of blaming help.
                    GetWindowThreadProcessId(GetForegroundWindow(), out uint foregroundProcess);
                    bool ours = foregroundProcess == (uint)Environment.ProcessId;
                    var popup = handler.DiagnosticPopup;
                    string popupState = popup switch
                    {
                        null => "none",
                        { Visible: true } => "'" + popup.AccessibleName + "'",
                        _ => "hidden",
                    };
                    Check(
                        popup is { Visible: true } && popup.AccessibleName == expected,
                        (
                            ours
                                ? ""
                                : "INCONCLUSIVE, another application had keyboard focus while this ran; rerun with the desktop idle. "
                        )
                            + "Queued F1 reaches "
                            + expected
                            + " from "
                            + target.GetType().Name
                            + $" (popup: {popupState}, focused: {target.Focused}, detached: {(target.FindForm() as Form)?.TopLevel})"
                    );
                    Key(handler.DiagnosticPopup!, Keys.Escape);
                }
                await QueuedF1(search, help, "LobbyWatch help");
                await QueuedF1(host.Controls.Find("MapHistory", true).Single(), help, "LobbyWatch help");
                Check(
                    !Right(search) && !Key(search, Keys.Apps),
                    "Page fallback does not replace text editing context menus"
                );
                using (
                    var sample = new Form
                    {
                        Text = "Help targets",
                        ClientSize = new(540, 360),
                        ShowInTaskbar = false,
                    }
                )
                using (var actions = new ContextMenuStrip())
                {
                    AppTheme.Window(sample);
                    var grid = new DataGridView
                    {
                        Bounds = new(8, 8, 510, 180),
                        ReadOnly = true,
                        AllowUserToAddRows = false,
                    };
                    AppTheme.Grid(grid);
                    grid.Columns.Add("Name", "Name");
                    grid.Rows.Add("First map");
                    grid.Rows.Add("Second map");
                    grid.Rows[0].Cells[0].ToolTipText = "First map details";
                    grid.Rows[1].Cells[0].ToolTipText = "Details for the second map";
                    grid.Columns[0].HeaderCell.ToolTipText = "Map file names";
                    var tabs = new LobbyWatchTabs { Bounds = new(8, 190, 510, 86) };
                    tabs.TabPages.Add("Current");
                    tabs.TabPages.Add(new TabPage("History") { ToolTipText = "Previously checked maps" });
                    var value = new Label
                    {
                        Bounds = new(8, 286, 80, 30),
                        Text = "Full fixture text beyond the label width",
                    };
                    var menuAction = new Button
                    {
                        Bounds = new(100, 286, 150, 34),
                        Text = "Actions",
                        ContextMenuStrip = actions,
                    };
                    actions.Items.Add("Choose an action");
                    ControlHelp.Set(menuAction, "Actions", "Explanation of the available actions");
                    sample.Controls.AddRange([grid, tabs, value, menuAction]);
                    sample.Show(host);
                    var targetHelp = ControlHelp.Enable(sample);
                    static Point Center(Rectangle bounds) =>
                        new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                    Check(
                        !grid.ShowCellToolTips && !tabs.ShowToolTips,
                        "Data grids and tabs keep native hover tips off"
                    );
                    grid.CurrentCell = grid.Rows[0].Cells[0];
                    Check(
                        Right(grid, at: Center(grid.GetCellDisplayRectangle(0, 1, false)))
                            && targetHelp.DiagnosticPopup?.AccessibleDescription == "Details for the second map"
                            && grid.CurrentCell.RowIndex == 0,
                        "Right-click opens the hit cell's details without selecting its row"
                    );
                    Key(targetHelp.DiagnosticPopup!, Keys.Escape);
                    Check(
                        Key(grid, Keys.Apps)
                            && targetHelp.DiagnosticPopup?.AccessibleDescription == "First map details",
                        "Keyboard context help uses the current cell"
                    );
                    Key(targetHelp.DiagnosticPopup!, Keys.Escape);
                    string fullHash = new('a', 64),
                        fullPath = @"C:\Fixture\Maps with spaces\Example.w3x";
                    grid.Rows[1].Cells[0].ToolTipText = $"SHA-256: {fullHash}\nPath: {fullPath}";
                    Check(
                        Right(grid, at: Center(grid.GetCellDisplayRectangle(0, 1, false))),
                        "A data cell opens its copyable details"
                    );
                    var copyHost = (ToolStripControlHost)targetHelp.DiagnosticPopup!.Items[0];
                    var editor = copyHost.Control.Controls.Find("HelpDetailText", true).OfType<RichTextBox>().Single();
                    editor.Select(editor.Text.IndexOf(fullHash, StringComparison.Ordinal), fullHash.Length);
                    Check(
                        editor.ReadOnly
                            && editor.ShortcutsEnabled
                            && editor.SelectedText == fullHash
                            && editor.SelectionFont?.Name == AppTheme.Mono.Name,
                        "the complete hash is selectable in its own monospace run and supports Ctrl+C"
                    );
                    editor.Select(editor.Text.IndexOf(fullPath, StringComparison.Ordinal), fullPath.Length);
                    Check(
                        editor.SelectedText == fullPath
                            && editor.SelectionFont?.Name == AppTheme.Mono.Name
                            && grid.CurrentCell.RowIndex == 0,
                        "right-click keeps the row selection and exposes the clicked row's complete path"
                    );
                    Key(targetHelp.DiagnosticPopup!, Keys.Escape);
                    Check(
                        Right(grid, at: Center(grid.GetCellDisplayRectangle(0, -1, false)))
                            && targetHelp.DiagnosticPopup?.AccessibleDescription == "Map file names",
                        "Column header help uses the hit header"
                    );
                    Key(targetHelp.DiagnosticPopup!, Keys.Escape);
                    Check(
                        Right(tabs, at: Center(tabs.GetTabRect(1)))
                            && tabs.SelectedIndex == 0
                            && targetHelp.DiagnosticPopup?.AccessibleDescription == "Previously checked maps",
                        "Tab header help follows the pointer without switching tabs"
                    );
                    Key(targetHelp.DiagnosticPopup!, Keys.Escape);
                    // Activate the fixture's own UI thread window. The input desktop's
                    // foreground window can legitimately belong to another process.
                    SetFixtureActiveWindow(sample.Handle);
                    Check(
                        FixtureActiveWindow() == sample.Handle,
                        $"Help owner is active on its UI thread (active {FixtureActiveWindow():X}, expected {sample.Handle:X})"
                    );
                    Check(
                        Right(value) && targetHelp.DiagnosticPopup?.AccessibleDescription == value.Text,
                        "A clipped label's full current text is available on demand"
                    );
                    using (var another = new Form { Text = "Other fixture window", ShowInTaskbar = false })
                    {
                        another.Show(host);
                        SetFixtureActiveWindow(another.Handle);
                        for (int i = 0; i < 40 && targetHelp.DiagnosticPopup!.Visible; i++)
                            await Task.Delay(25);
                        Check(
                            FixtureActiveWindow() == another.Handle && targetHelp.DiagnosticPopup?.Visible == false,
                            $"Activating another window dismisses contextual help (active {FixtureActiveWindow():X}, expected {another.Handle:X}, owner {sample.Handle:X}, popup visible {targetHelp.DiagnosticPopup?.Visible})"
                        );
                        another.Close();
                        SetFixtureActiveWindow(sample.Handle);
                    }
                    foreach (bool notifyPopup in new[] { false, true })
                    {
                        Check(
                            Right(value) && targetHelp.DiagnosticPopup is { Visible: true },
                            "Help reopens for a native application-deactivation check"
                        );
                        var opened = targetHelp.DiagnosticPopup!;
                        var notified = notifyPopup ? opened.Handle : sample.Handle;
                        // WM_ACTIVATEAPP(FALSE) is sent when switching to a different
                        // application's window. Deliver it without leaving the hidden desktop.
                        SendHelpFixture(notified, 0x001C, 0, 0);
                        Check(
                            !opened.Visible,
                            $"A sent WM_ACTIVATEAPP(FALSE) dismisses help on {(notifyPopup ? "popup" : "owner")} {notified:X}"
                        );
                    }
                    Check(!Right(menuAction), "An explicit action menu has priority over contextual help");
                    ControlHelp.SetDetail(menuAction, "Latest action context");
                    Check(
                        Key(menuAction, Keys.F1)
                            && targetHelp.DiagnosticPopup?.AccessibleDescription
                                == "Explanation of the available actions\n\nLatest action context",
                        "F1 combines action help with its current value"
                    );
                    Key(targetHelp.DiagnosticPopup!, Keys.Escape);
                    string longNote = string.Join(
                        "\n",
                        Enumerable.Repeat("Fixture note line", 180).Append("Last line of the fixture")
                    );
                    ControlHelp.SetDetail(value, longNote);
                    Check(
                        Key(value, Keys.F1) && targetHelp.DiagnosticPopup?.AccessibleDescription == longNote,
                        "F1 on a value with no static topic opens its current full detail"
                    );
                    var longPopup = targetHelp.DiagnosticPopup!;
                    var scroller = (Panel)((ToolStripControlHost)longPopup.Items[0]).Control;
                    Check(
                        !longPopup.ShowItemToolTips
                            && Screen.FromControl(sample).WorkingArea.Contains(longPopup.Bounds)
                            && scroller.VerticalScroll.Visible,
                        "Long help fits the screen with a scrollbar"
                    );
                    Check(
                        Key(longPopup, Keys.End)
                            && -scroller.AutoScrollPosition.Y + scroller.ClientSize.Height
                                >= scroller.DisplayRectangle.Height - 2,
                        "End scrolls to the final line of long help"
                    );
                    Check(
                        Key(longPopup, Keys.Home) && scroller.AutoScrollPosition.Y == 0 && Key(longPopup, Keys.Escape),
                        "Home returns to the beginning and Escape closes long help"
                    );
                    sample.Close();
                }
                search.Focus();
                var nativeHelp = new HelpInfoFixture
                {
                    Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<HelpInfoFixture>(),
                    ContextType = 1,
                    Item = search.Handle,
                    Mouse = search.PointToScreen(Point.Empty),
                };
                nint helpMemory = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)nativeHelp.Size);
                try
                {
                    System.Runtime.InteropServices.Marshal.StructureToPtr(nativeHelp, helpMemory, false);
                    SendHelpFixture(search.Handle, 0x0053, 0, helpMemory);
                    Check(
                        help.DiagnosticPopup is { Visible: true, AccessibleName: "LobbyWatch help" },
                        "Native WM_HELP bubbles from a text field to page help"
                    );
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(helpMemory);
                }
                Key(help.DiagnosticPopup!, Keys.Escape);

                ((Button)host.Controls.Find("MenuAction.Players", true).Single()).PerformClick();
                var playersPage = host.DiagnosticWorkspace("Players")!;
                var playersHelp = ControlHelp.Enable(playersPage);
                var playerSearch = playersPage.Controls.Find("PlayerSearch", true).Single();
                await QueuedF1(playerSearch, playersHelp, "Players help");
                var moveWorkspace = (Button)host.Controls.Find("WorkspaceWindow", true).Single();
                moveWorkspace.PerformClick();
                Check(playersPage.TopLevel, "Help fixture detaches the existing player workspace");
                await QueuedF1(playerSearch, playersHelp, "Players help");
                playersPage.Close();
                for (int i = 0; i < 25 && playersPage.TopLevel; i++)
                    await Task.Delay(20);
                Check(!playersPage.TopLevel, "Closing the detached workspace re-embeds it");
                await QueuedF1(playerSearch, playersHelp, "Players help");
                ((Button)host.Controls.Find("MenuAction.History", true).Single()).PerformClick();
                var matchesPage = host.DiagnosticWorkspace("History")!;
                var matchesHelp = ControlHelp.Enable(matchesPage);
                await QueuedF1(matchesPage.Controls.Find("HistoryPlayer", true).Single(), matchesHelp, "Matches help");
                var helpLink = (LinkLabel)host.Controls.Find("OpenHelp", true).Single();
                typeof(LinkLabel)
                    .GetMethod(
                        "OnLinkClicked",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
                    )!
                    .Invoke(helpLink, [new LinkLabelLinkClickedEventArgs(helpLink.Links[0])]);
                Check(
                    matchesHelp.DiagnosticPopup is { Visible: true, AccessibleName: "Matches help" },
                    "Help link opens the displayed workspace's overview"
                );
                Key(matchesHelp.DiagnosticPopup!, Keys.Escape);
                ((Button)host.Controls.Find("MenuAction.Monitor", true).Single()).PerformClick();

                using (var editor = new SettingsForm(new()))
                {
                    editor.Show(host);
                    var save = (Button)editor.AcceptButton!;
                    Check(Right(save), "Owned settings window has independent help");
                    var settingsHelp = ControlHelp.Enable(editor);
                    Check(
                        settingsHelp.DiagnosticPopup is { Visible: true } && help.DiagnosticPopup?.Visible != true,
                        "Help stays scoped to its own window"
                    );
                    Key(settingsHelp.DiagnosticPopup!, Keys.Escape);
                    var tabs = (TabControl)editor.Controls.Find("SettingsTabs", true).Single();
                    tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(page => page.Text == "Displays");
                    await QueuedF1(
                        editor.Controls.Find("BadgeModeSetting", true).Single(),
                        settingsHelp,
                        "Settings help"
                    );
                    Check(Right(save), "Contextual help still opens after page fallback");
                    var popup = settingsHelp.DiagnosticPopup!;
                    editor.Dispose();
                    Check(popup.IsDisposed, "Disposing a window also disposes its open help");
                }
                Right(compare);
                var last = help.DiagnosticPopup!;
                host.Close();
                Check(last.IsDisposed, "Closing the host removes its open help and message filter");
                File.WriteAllText(
                    output,
                    Json.Write(
                        new
                        {
                            passed = true,
                            checks,
                            game_access = false,
                            input = "Queued F1 and WM_HELP to owned fixture windows plus context-menu filter checks; no desktop input injection",
                        }
                    )
                );
            }
            catch (Exception error)
            {
                Environment.ExitCode = 1;
                File.WriteAllText(
                    output,
                    Json.Write(
                        new
                        {
                            passed = false,
                            checks,
                            error = error.ToString(),
                        }
                    )
                );
                host.Close();
            }
        };
        Application.Run(host);
    }
}
