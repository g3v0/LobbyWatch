// A UI timer still checks focus and geometry while a read is pending. Only
// the owner of the in-flight read can release it, including after a refocus.
internal sealed class ViewportPolling : IDisposable
{
    const int MaximumAge = 1000;
    int interval;
    internal int Interval => interval;
    readonly System.Windows.Forms.Timer timer = new();
    Action? tick;
    CancellationTokenSource? active;
    long started,
        nextRead,
        confirmed;
    int misses;
    bool refreshPending;

    internal ViewportPolling(int interval)
    {
        this.interval = interval;
        timer.Tick += (_, _) => tick?.Invoke();
    }

    internal void SetInterval(int milliseconds)
    {
        if (interval == milliseconds)
            return;
        interval = milliseconds;
        if (tick == null)
            return;
        // Keep the current frame and in-flight owner. Its completion schedules
        // the next read using the new interval, including any required backoff.
        if (active == null && misses == 0)
            nextRead = Math.Min(nextRead, Environment.TickCount64 + interval);
        Wake(interval);
    }

    internal void Start(Action sample)
    {
        tick = sample;
        Wake(interval);
        sample();
    }

    internal void Stop()
    {
        tick = null;
        timer.Stop();
        active?.Cancel();
        nextRead = confirmed = 0;
        refreshPending = false;
        misses = 0;
    }

    internal void PauseRead()
    {
        // A completion can have armed a 1 ms wake for refocus. Check
        // visibility and expiry at the normal cadence while reads are paused.
        Wake(interval);
        if (active is not { IsCancellationRequested: false })
            return;
        nextRead = Math.Max(nextRead, Environment.TickCount64 + interval);
        active.Cancel();
    }

    internal void RequestRead()
    {
        // Coalesce requests during a read. Its stable rows can still be used,
        // and End wakes the timer for a fresh sample as soon as it drains.
        nextRead = 0;
        refreshPending = active != null;
    }

    void Wake(long delay)
    {
        // Rearm from completion instead of rounding the due time up to a
        // whole extra polling period. Keep cheap focus/expiry checks active.
        timer.Interval = (int)Math.Clamp(delay, 1, interval);
        if (!timer.Enabled)
            timer.Start();
    }

    internal CancellationTokenSource? Begin()
    {
        long now = Environment.TickCount64;
        if (active != null)
            return null;
        if (now < nextRead)
        {
            Wake(nextRead - now);
            return null;
        }
        Wake(interval);
        started = now;
        return active = new();
    }

    // Discovery precedes a validated snapshot. Waiting on the UI thread
    // after its delivery, on the other hand, consumes the frame's usable life.
    internal static async Task<(T? Value, long At)> Observe<T>(Task<T?> read)
        where T : class
    {
        var result = await read.ConfigureAwait(false);
        return (result, Environment.TickCount64);
    }

    internal static bool Fresh(long at) => Environment.TickCount64 - at < MaximumAge;

    internal bool Expired => !Fresh(confirmed) || misses > 0 && Environment.TickCount64 - confirmed >= 3 * interval;

    // The browser can redraw across two polls. Give the existing pixels one
    // recovery read without renewing their timestamp or extending hover targets.
    internal bool FrameExpired(bool retryRedraw) =>
        retryRedraw ? misses >= 3 || !Fresh(confirmed) : misses >= 2 || Expired;

    internal void Confirm(long at) => confirmed = at;

    internal void End(CancellationTokenSource attempt, bool success, bool retryRedraw = false)
    {
        active = null;
        if (tick == null)
            return;
        if (attempt.IsCancellationRequested || refreshPending)
        {
            refreshPending = false;
            Wake(1);
            return;
        }
        long now = Environment.TickCount64;
        misses = success ? 0 : Math.Min(misses + 1, 3);
        // Rest after expensive reads. Fast consecutive failures also need a
        // quiet period so an unavailable renderer cannot trigger a busy loop.
        int backoff = retryRedraw && misses == 2 && Fresh(confirmed) ? 0 : Math.Max(0, misses - 1);
        long delay = Math.Clamp(Math.Max(interval << backoff, 2 * (now - started)), interval, success ? 360 : 1000);
        nextRead = now + delay;
        Wake(delay);
    }

    public void Dispose()
    {
        Stop();
        timer.Dispose();
    }
}
