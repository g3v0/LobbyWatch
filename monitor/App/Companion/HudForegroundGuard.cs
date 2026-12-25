// Both the Windows foreground hook and the dashboard refresh sample this UI-thread gate.
internal sealed class HudForegroundGuard : IDisposable
{
    // Alt+Tab can pass through several different windows. Stop a repeated
    // A-B-A-B exchange on its third switch, including the observed ~57 ms
    // utility activations. Bound storms that keep changing handles as well.
    const int BurstWindowMs = 240,
        MaxSwitches = 5,
        MultiWindowMs = BurstWindowMs * 2,
        QuietMs = 180;
    readonly List<(nint From, long At)> switches = new(MaxSwitches);
    readonly Func<nint> foreground;
    readonly Action<nint> apply;
    readonly System.Windows.Forms.Timer settleTimer = new();
    nint observed,
        applied;
    long lastChange,
        burstStart;
    int burstChanges;
    bool initialized,
        dispatching,
        disposed;
    public bool Settling => settleTimer.Enabled;
    internal event Action<TimeSpan, int>? BurstEnded;

    // A posted resume can outlive the notification that requested it.
    internal nint Current => !disposed && !Settling && applied != 0 && foreground() == applied ? applied : 0;

    internal HudForegroundGuard(Func<nint> foreground, Action<nint> apply)
    {
        this.foreground = foreground;
        this.apply = apply;
        settleTimer.Tick += (_, _) =>
        {
            Refresh();
            if (!disposed && Settling)
                settleTimer.Interval = (int)Math.Clamp(QuietMs - (Environment.TickCount64 - lastChange), 1, QuietMs);
        };
    }

    bool RapidSwitching(nint next, long now)
    {
        // The longer window catches sustained churn at the same rate even
        // when an application keeps replacing its window or passing through 0.
        while (switches.Count != 0 && now - switches[0].At > MultiWindowMs)
            switches.RemoveAt(0);
        switches.Add((observed, now));
        bool alternating =
            switches.Count >= 3
            && now - switches[^3].At <= BurstWindowMs
            && switches[^3].From == observed
            && switches[^2].From == next;
        return alternating || switches.Count >= MaxSwitches;
    }

    public nint Refresh()
    {
        if (disposed)
            return 0;
        nint window = foreground();
        long now = Environment.TickCount64;
        if (initialized && observed != window)
        {
            lastChange = now;
            if (Settling)
                burstChanges++;
            else if (dispatching || RapidSwitching(window, now))
            {
                switches.Clear();
                burstStart = now;
                burstChanges = 1;
                settleTimer.Interval = QuietMs;
                settleTimer.Start();
            }
        }
        initialized = true;
        observed = window;
        if (Settling)
        {
            // Leave the timer running through a storm. No timer restart or work item per event.
            if (now - lastChange < QuietMs)
                return Publish(0);
            settleTimer.Stop();
            BurstEnded?.Invoke(TimeSpan.FromMilliseconds(now - burstStart), burstChanges);
        }
        return Publish(window);
    }

    nint Publish(nint window)
    {
        if (dispatching || applied == window)
            return window;
        dispatching = true;
        try
        {
            applied = window;
            apply(window);
            // If a window operation delivered a nested focus change, release the old
            // target once. The timer reconciles the new one after the callback unwinds.
            if (!disposed && Settling && applied != 0)
            {
                applied = 0;
                apply(0);
            }
            return applied;
        }
        finally
        {
            dispatching = false;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        settleTimer.Dispose();
    }
}
