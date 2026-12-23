using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using LobbyWatch;

internal static partial class Program
{
    // Do not change the machine's timer resolution. A normal Task.Delay(4)
    // after every move adds up to a Windows timer tick to every slow frame.
    sealed class SampleClock : WaitHandle
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeWaitHandle CreateWaitableTimerExW(
            nint attributes,
            nint name,
            uint flags,
            uint access
        );

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetWaitableTimer(
            Microsoft.Win32.SafeHandles.SafeWaitHandle timer,
            ref long due,
            int period,
            nint callback,
            nint state,
            bool resume
        );

        public SampleClock()
        {
            SafeWaitHandle = CreateWaitableTimerExW(0, 0, 2, 0x100002); // high resolution, synchronize and modify
            if (SafeWaitHandle.IsInvalid)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Until(double milliseconds)
        {
            long due = -(long)(milliseconds * TimeSpan.TicksPerMillisecond);
            if (due >= 0)
                return;
            if (!SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            WaitOne();
        }
    }

    // Charge a nested paint or resize only to the child that handled it.
    // These probes are attached solely during the opt-in hidden recording.
    sealed class DragProbe : NativeWindow
    {
        [ThreadStatic]
        static long nested;
        internal long Paint,
            Layout;
        internal readonly string Label;

        internal DragProbe(Control c)
        {
            Label = c.GetType().Name + "." + c.Name;
            AssignHandle(c.Handle);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_PAINT = 15,
                WM_ERASEBKGND = 20,
                WM_WINDOWPOSCHANGED = 71,
                WM_NCPAINT = 133;
            if (m.Msg is not (WM_PAINT or WM_ERASEBKGND or WM_WINDOWPOSCHANGED or WM_NCPAINT))
            {
                base.WndProc(ref m);
                return;
            }
            long start = Stopwatch.GetTimestamp(),
                past = nested;
            base.WndProc(ref m);
            long cost = Stopwatch.GetTimestamp() - start - (nested - past);
            nested += cost;
            if (m.Msg == WM_WINDOWPOSCHANGED)
                Layout += cost;
            else
                Paint += cost;
        }
    }

    static async Task RecordPaneDrags(MainForm form, string root, List<string> saved)
    {
        void Click(string name) => ((Button)form.Controls.Find(name, true).Single()).PerformClick();
        async Task Record(string name)
        {
            await Task.Delay(350);
            var split = (WardSplit)form.Controls.Find(name, true).Single();
            var grip = split.Controls.Cast<Control>().Single(c => c.AccessibleRole == AccessibleRole.Separator);
            if (!grip.Visible)
                throw new InvalidOperationException(name + " is hidden.");
            bool stacked = grip.Width > grip.Height;
            int Position() => stacked ? grip.Top : grip.Left;
            int initial = Position();
            int low = initial - split.FirstMinimum;
            int high = (stacked ? split.Height - grip.Bottom : split.Width - grip.Right) - split.SecondMinimum;
            int travel = low > high ? -Math.Min(low, 190) : Math.Min(high, 190);
            if (Math.Abs(travel) < 48)
                throw new InvalidOperationException(name + " has too little travel.");
            int PointAt(int position)
            {
                int x = grip.Width / 2,
                    y = grip.Height / 2;
                if (stacked)
                    y += position - Position();
                else
                    x += position - Position();
                return (y << 16) | (x & 0xffff);
            }

            // Sample the already-painted pixels of our own window on a second
            // thread. PrintWindow or a UI timer would mask mid-layout frames
            // and skip the entire interval when a drag blocks the UI thread.
            var region = split.RectangleToScreen(split.ClientRectangle);
            region.Offset(-form.Left, -form.Top);
            nint window = form.Handle;
            var frames = new List<(double Ms, Bitmap Pixels)>();
            var moves = new List<object>();
            var paints = new List<object>();
            var probes = Descendants(split)
                .Where(c => c.Visible && c.IsHandleCreated)
                .Select(c => new DragProbe(c))
                .ToArray();
            long origin = Stopwatch.GetTimestamp();
            var clock = Stopwatch.StartNew();
            double Ms(long ticks) => 1000d * ticks / Stopwatch.Frequency;
            split.FrameMeasured = (start, layout, end) =>
                paints.Add(
                    new
                    {
                        start = Ms(start - origin),
                        layout = Ms(layout - start),
                        paint = Ms(end - layout),
                        end = Ms(end - origin),
                        position = Position(),
                    }
                );
            using var stop = new CancellationTokenSource();
            var recording = Task.Factory.StartNew(
                () =>
                {
                    using var timing = new SampleClock();
                    while (!stop.IsCancellationRequested && frames.Count < 260)
                    {
                        var at = clock.Elapsed.TotalMilliseconds;
                        var image = ReadPanePixels(window, region);
                        frames.Add(((at + clock.Elapsed.TotalMilliseconds) / 2, image));
                        timing.Until(at + 9 - clock.Elapsed.TotalMilliseconds);
                    }
                },
                TaskCreationOptions.LongRunning
            );
            try
            {
                double down,
                    up;
                try
                {
                    await Task.Delay(130);
                    down = clock.Elapsed.TotalMilliseconds;
                    SendWindowMessage(grip.Handle, 0x0201, 1, PointAt(initial));
                    if (!grip.Capture)
                        throw new InvalidOperationException(name + " did not capture.");
                    // Wall-clock motion avoids slowing the pointer when rendering stalls.
                    const int leg = 850;
                    await Task.Factory.StartNew(
                        () =>
                        {
                            using var timing = new SampleClock();
                            while (clock.Elapsed.TotalMilliseconds - down < 2 * leg)
                            {
                                double sample = clock.Elapsed.TotalMilliseconds;
                                // At most one move in flight. On a slow frame send the
                                // current position as soon as the UI can accept it.
                                grip.Invoke(() =>
                                {
                                    double at = clock.Elapsed.TotalMilliseconds;
                                    int target =
                                        initial
                                        + (int)Math.Round(travel * Math.Max(0, 1 - Math.Abs((at - down) / leg - 1)));
                                    SendWindowMessage(grip.Handle, 0x0200, 1, PointAt(target));
                                    moves.Add(
                                        new
                                        {
                                            at,
                                            target,
                                            position = Position(),
                                            done = clock.Elapsed.TotalMilliseconds,
                                        }
                                    );
                                });
                                timing.Until(sample + 2 - clock.Elapsed.TotalMilliseconds);
                            }
                        },
                        TaskCreationOptions.LongRunning
                    );
                    SendWindowMessage(grip.Handle, 0x0202, 0, PointAt(initial));
                    up = clock.Elapsed.TotalMilliseconds;
                    await Task.Delay(180);
                }
                finally
                {
                    split.FrameMeasured = null;
                    foreach (var probe in probes)
                        probe.ReleaseHandle();
                    stop.Cancel();
                    await recording;
                    if (grip.Capture)
                        grip.Capture = false;
                }
                // Write only after the drag, so compression cannot delay a frame.
                await Task.Run(() =>
                {
                    for (int i = 0; i < frames.Count; i++)
                    {
                        string file = $"{name}-{i:D3}.png";
                        frames[i].Pixels.Save(Path.Combine(root, file), ImageFormat.Png);
                        saved.Add(file);
                    }
                    File.WriteAllText(
                        Path.Combine(root, name + ".json"),
                        Json.Write(
                            new
                            {
                                name,
                                stacked,
                                initial,
                                travel,
                                down,
                                up,
                                moves,
                                paints,
                                frames = frames.Select(f => f.Ms).ToArray(),
                                costs = probes
                                    .Select(p => new
                                    {
                                        p.Label,
                                        paint = Ms(p.Paint),
                                        layout = Ms(p.Layout),
                                    })
                                    .ToArray(),
                            }
                        )
                    );
                });
                if (frames.Count < 30 || moves.Count < 10 || Position() != initial)
                    throw new InvalidOperationException(name + " drag did not complete.");
            }
            finally
            {
                foreach (var f in frames)
                    f.Pixels.Dispose();
            }
        }

        form.DiagnosticAdvanced(true);
        form.Size = new(1320, 880);
        await Record("MonitorSplit");
        Click("MenuAction.History");
        await Record("MatchesSplit");
        Click("MenuAction.Players");
        var players = (PlayersForm)form.DiagnosticWorkspace("Players")!;
        var savedGrid = (DataGridView)players.Controls.Find("SavedPlayers", true).Single();
        var player = savedGrid
            .Rows.Cast<DataGridViewRow>()
            .Select(r => r.DataBoundItem)
            .OfType<PlayersForm.Row>()
            .First(r => r.Avoid);
        players.SelectIdentity(player.Identity!);
        await Record("PlayersSplit");
        Click("MenuAction.Catalog");
        await Record("CatalogSeriesSplit");
        Click("MenuAction.Listings");
        var listings = (ListingsForm)form.DiagnosticWorkspace("Listings")!;
        listings.RefreshRows(FixtureListings(1, 20), null);
        Descendants(listings).OfType<WardGrid>().Single().DiagnosticClickCell(0, 3);
        Click("PauseListings");
        await Record("ListingsSplit");
        Click("MenuAction.Status");
        var messages = (MenuMessagesForm)form.DiagnosticWorkspace("Status")!;
        messages.RenderMessages(Enumerable.Range(1, 8).Select(FixtureMessage).ToArray());
        Click("PauseMessages");
        await Record("MessagesSplit");
    }

    [DllImport("user32.dll")]
    static extern nint GetDCEx(nint window, nint region, uint flags);

    [DllImport("user32.dll")]
    static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll")]
    static extern bool BitBlt(nint target, int x, int y, int w, int h, nint source, int sx, int sy, uint operation);

    static Bitmap ReadPanePixels(nint window, Rectangle area)
    {
        var image = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        nint source = GetDCEx(window, 0, 3); // DCX_WINDOW | DCX_CACHE, including child pixels
        try
        {
            using var graphics = Graphics.FromImage(image);
            nint target = graphics.GetHdc();
            try
            {
                if (
                    source == 0
                    || !BitBlt(target, 0, 0, area.Width, area.Height, source, area.Left, area.Top, 0x00CC0020)
                )
                    throw new IOException("Unable to read the hidden preview window.");
            }
            finally
            {
                graphics.ReleaseHdc(target);
            }
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
        finally
        {
            if (source != 0)
                ReleaseDC(window, source);
        }
    }
}
