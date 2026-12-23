// Both the Windows foreground hook and the dashboard refresh sample this UI-thread gate.
internal sealed class HudForegroundGuard : IDisposable
{
    // An ordinary switch and quick return pass immediately. Three switches within this
    // window include the repeated ~57 ms utility activations observed with Warcraft.
    const int BurstWindowMs = 240,
        QuietMs = 180;
    readonly Func<nint> foreground;
    readonly Action<nint> apply;
    readonly System.Windows.Forms.Timer settleTimer = new();
    nint observed,
        applied;
    long? previousChange,
        lastChange;
    bool initialized,
        dispatching,
        disposed;
    public bool Settling => settleTimer.Enabled;

    internal HudForegroundGuard(Func<nint> foreground, Action<nint> apply)
    {
        this.foreground = foreground;
        this.apply = apply;
        settleTimer.Tick += (_, _) =>
        {
            Refresh();
            if (!disposed && Settling)
                settleTimer.Interval = (int)
                    Math.Clamp(QuietMs - (Environment.TickCount64 - lastChange!.Value), 1, QuietMs);
        };
    }

    public nint Refresh()
    {
        if (disposed)
            return 0;
        nint window = foreground();
        long now = Environment.TickCount64;
        if (initialized && observed != window)
        {
            bool burst = previousChange is long first && now - first <= BurstWindowMs;
            previousChange = lastChange;
            lastChange = now;
            if ((burst || dispatching) && !Settling)
            {
                settleTimer.Interval = QuietMs;
                settleTimer.Start();
            }
        }
        initialized = true;
        observed = window;
        if (Settling)
        {
            // Leave the timer running through a storm. No timer restart or work item per event.
            if (now - lastChange!.Value < QuietMs)
                return Publish(0);
            settleTimer.Stop();
            previousChange = lastChange = null;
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
