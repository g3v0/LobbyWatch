using System.Diagnostics.CodeAnalysis;

namespace LobbyWatch;

public enum MapHashOutcome
{
    Success,
    Failure,
    Cancelled,
}

public sealed record MapHashWork(string Path, long Generation, string Reason, bool ForceHash);

public sealed record MapHashCompletion(bool AcceptResult, bool FollowUpQueued, string Reason);

public sealed record MapHashSchedulerSnapshot(
    int PendingPaths,
    bool HasActiveWork,
    bool IsPaused,
    long Requested,
    long Coalesced,
    long Started,
    long Accepted,
    long Rejected,
    long Failed,
    long Cancelled,
    long Invalidated,
    long Pauses,
    string LastReason
);

/// <summary>
/// UI-thread-owned, serialized scheduling policy; performs no file I/O or work.
/// Paths must already be canonicalized by the caller. Call Complete before
/// publishing a result. Pause invalidates an active result and retains dirty work;
/// the caller owns cancellation and must still complete that active work.
/// </summary>
public sealed class MapHashScheduler
{
    sealed class Entry(string path, long order, string reason, bool forceHash)
    {
        public readonly string Path = path;
        public string Reason = reason;
        public long Order = order;
        public long StartedGeneration;
        public bool ForceHash = forceHash;
        public bool Pending = true;
        public DateTimeOffset RetryAt = DateTimeOffset.MinValue;
    }

    readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    MapHashWork? active;
    long generation,
        order,
        requested,
        coalesced,
        started,
        accepted,
        rejected,
        failed,
        cancelled,
        invalidated,
        pauses;
    bool paused;
    string lastReason = "Idle";
    public TimeSpan RetryDelay { get; }

    public MapHashScheduler(TimeSpan? retryDelay = null)
    {
        RetryDelay = retryDelay ?? TimeSpan.FromSeconds(5);
        if (RetryDelay <= TimeSpan.Zero || RetryDelay > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(retryDelay));
    }

    public MapHashSchedulerSnapshot Snapshot =>
        new(
            entries.Values.Count(e => e.Pending),
            active is not null,
            paused,
            requested,
            coalesced,
            started,
            accepted,
            rejected,
            failed,
            cancelled,
            invalidated,
            pauses,
            lastReason
        );

    /// <summary>True while the current observation has queued or running work.</summary>
    public bool HasPending(string path) => entries.ContainsKey(path);

    // Forget and Clear retire the entry even while its worker is winding down.
    Entry? EntryFor(MapHashWork work) =>
        entries.TryGetValue(work.Path, out var entry) && entry.StartedGeneration == work.Generation ? entry : null;

    /// <summary>True while this worker belongs to its original queue entry. Complete decides whether to accept its bytes.</summary>
    public bool IsTracking(MapHashWork work) => active is not null && active == work && EntryFor(work) != null;

    void QueueFollowUp(Entry entry)
    {
        if (entry.Pending)
            return;
        entry.Pending = true;
        entry.Order = ++order;
    }

    public void Request(string path, string reason, bool forceHash = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        requested++;
        if (!entries.TryGetValue(path, out var entry))
        {
            entries.Add(path, new(path, ++order, reason, forceHash));
            lastReason = "Queued: " + reason;
            return;
        }
        coalesced++;
        if (forceHash)
        {
            entry.ForceHash = true;
            entry.Reason = reason;
            QueueFollowUp(entry);
        }
        lastReason = "Coalesced: " + reason;
    }

    /// <summary>Invalidate the prior result and require one full hash when allowed.</summary>
    public void Invalidate(string path, string reason)
    {
        Request(path, reason, true);
        invalidated++;
        lastReason = "Invalidated: " + reason;
    }

    /// <summary>
    /// Forget one unavailable or unobserved path. Active work still owns the
    /// single slot until Complete, but its result cannot recreate the entry.
    /// A later explicit Request starts a fresh lifetime for this path.
    /// </summary>
    public void Forget(string path, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (entries.Remove(path))
            invalidated++;
        lastReason = "Forgotten: " + reason;
    }

    /// <summary>Forget the current scope; an old active completion cannot repopulate it.</summary>
    public void Clear(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        invalidated += entries.Count;
        entries.Clear();
        lastReason = "Cleared: " + reason;
    }

    public void SetPaused(bool value)
    {
        if (paused == value)
            return;
        paused = value;
        if (value)
        {
            pauses++;
            if (active is not null && EntryFor(active) is { } entry)
                QueueFollowUp(entry);
        }
        lastReason = value ? "Paused; dirty work retained" : "Resumed; dirty work retained";
    }

    public bool TryStart(DateTimeOffset now, [NotNullWhen(true)] out MapHashWork? work)
    {
        work = null;
        if (paused || active is not null)
            return false;
        var next = entries.Values.Where(e => e.Pending && e.RetryAt <= now).MinBy(e => e.Order);
        if (next is null)
            return false;
        next.Pending = false;
        // Every lease gets its own generation, including retries. A duplicate
        // completion from a cancelled attempt cannot complete its replacement.
        next.StartedGeneration = ++generation;
        active = work = new(next.Path, next.StartedGeneration, next.Reason, next.ForceHash);
        started++;
        lastReason = "Started: " + next.Reason;
        return true;
    }

    public MapHashCompletion Complete(MapHashWork work, MapHashOutcome outcome, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!Enum.IsDefined(outcome))
            throw new ArgumentOutOfRangeException(nameof(outcome));
        if (active != work)
            return new(
                false,
                entries.TryGetValue(work.Path, out var ignored) && ignored.Pending,
                "Completion did not match active work"
            );
        active = null;
        var entry = EntryFor(work);
        if (outcome == MapHashOutcome.Success && entry is { Pending: false } && !paused)
        {
            entries.Remove(work.Path);
            accepted++;
            lastReason = "Accepted: " + work.Reason;
            return new(true, false, lastReason);
        }
        rejected++;
        if (outcome == MapHashOutcome.Failure)
            failed++;
        if (outcome == MapHashOutcome.Cancelled)
            cancelled++;
        if (entry == null)
        {
            lastReason = "Rejected: scope invalidated";
            return new(false, entries.ContainsKey(work.Path), lastReason);
        }

        QueueFollowUp(entry);
        if (outcome == MapHashOutcome.Failure)
        {
            DateTimeOffset retry = now + RetryDelay;
            if (retry > entry.RetryAt)
                entry.RetryAt = retry;
        }
        lastReason = outcome switch
        {
            MapHashOutcome.Failure => "Retry delayed after a failed hash",
            MapHashOutcome.Cancelled => "Cancelled; dirty work retained",
            _ => paused
                ? "Rejected while paused; dirty work retained"
                : "Rejected older generation; follow-up retained",
        };
        return new(false, true, lastReason);
    }
}
