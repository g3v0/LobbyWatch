using System.Diagnostics;
using System.Text;
using System.Threading.Channels;

namespace LobbyWatch;

// Numeric measurements and fixed labels only. Never accept reader messages,
// paths, game data or exception text in this log.
public enum OverlayEvent
{
    Session,
    FocusGame,
    FocusAway,
    FocusBurst,
    FocusHandler,
    FocusQueue,
    ListStart,
    ListRead,
    ListScroll,
    ListMiss,
    ListAbsent,
    ListHeld,
    ListExpired,
    ListRetired,
    ListEmpty,
    ListHidden,
    ListStale,
    ListRejected,
    ListQueue,
    ListFrame,
    ListMove,
    ListPaint,
    ListUploadFailed,
    Discovery,
    HighlightDiscovery,
    JoinPending,
    JoinRoster,
    LobbyQueue,
    LobbyUpdate,
    RoomStart,
    RoomBusy,
    RoomRead,
    RoomMiss,
    RoomFirstPaint,
    RoomPaint,
    FileProbe,
    FileCheck,
    FileHash,
    FileReused,
    FileCancelled,
    FileFailed,
    Overflow,
}

public sealed class OverlayTimings
{
    internal const int RotateAt = 512 * 1024;

    readonly record struct Sample(
        DateTime Utc,
        OverlayEvent Kind,
        TimeSpan Elapsed,
        int Rows,
        int Changed,
        int Pending,
        int Omitted
    );

    readonly Channel<Sample> samples = Channel.CreateBounded<Sample>(
        new BoundedChannelOptions(512) { SingleReader = true, AllowSynchronousContinuations = false }
    );
    readonly TaskCompletionSource stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Task writer;
    int overflow;

    public OverlayTimings(string state)
    {
        writer = Drain(Path.Combine(state, "overlay-timings.log"));
        Record(OverlayEvent.Session);
    }

    public void Record(
        OverlayEvent kind,
        long started = 0,
        int rows = 0,
        int changed = 0,
        int pending = 0,
        int omitted = 0,
        TimeSpan? duration = null
    )
    {
        var elapsed = duration ?? (started == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(started));
        if (!samples.Writer.TryWrite(new(DateTime.UtcNow, kind, elapsed, rows, changed, pending, omitted)))
            Interlocked.Increment(ref overflow);
    }

    public Task Complete()
    {
        samples.Writer.TryComplete();
        stop.TrySetResult();
        return writer;
    }

    // One background writer. Never format, open a file or wait for space on
    // the UI thread or in a game observation callback.
    async Task Drain(string path)
    {
        var batch = new StringBuilder();
        while (await samples.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            await Task.WhenAny(stop.Task, Task.Delay(2000)).ConfigureAwait(false);
            batch.Clear();
            int lost = Interlocked.Exchange(ref overflow, 0);
            if (lost > 0)
                batch.AppendLine($"{DateTime.UtcNow:O} {OverlayEvent.Overflow} omitted={lost}");
            while (batch.Length < 65536 && samples.Reader.TryRead(out var s))
            {
                batch.AppendLine(
                    FormattableString.Invariant(
                        $"{s.Utc:O} {s.Kind} ms={s.Elapsed.TotalMilliseconds:F2} rows={s.Rows} changed={s.Changed} pending={s.Pending} omitted={s.Omitted}"
                    )
                );
            }
            try
            {
                if (new FileInfo(path) is { Exists: true } file && file.Length + batch.Length > RotateAt)
                    File.Move(path, path + ".previous", true);
                await File.AppendAllTextAsync(path, batch.ToString()).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Diagnostics are best effort, including when another program has the log open.
            }
        }
    }
}
