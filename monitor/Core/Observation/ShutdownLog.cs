using System.Globalization;
using System.Text;
using Wc3.SimpleApi;

namespace LobbyWatch;

// Fixed events only. No message bodies, peer text, process IDs, names, paths or session data.
public sealed class ShutdownLog(string state, bool enabled)
{
    const int RotateAt = 65536;
    readonly Queue<string> pending = new();
    bool afterExit;
    int exitRevision;
    public int ExitRevision => Volatile.Read(ref exitRevision);
    Task writer = Task.CompletedTask;
    bool writing;

    public void Socket(SocketEvent value) => Record("Socket." + value);

    public void GamePresence(bool present) => Record(present ? "Game.Detected" : "Game.ExitObserved");

    public void OverlaysCleared() => Record("Overlay.TrackingStopped");

    internal Task Drained
    {
        get
        {
            lock (pending)
                return writer;
        }
    }

    void Record(string label)
    {
        if (!enabled)
            return;
        lock (pending)
        {
            if (pending.Count >= 64)
                return;
            pending.Enqueue($"{DateTime.UtcNow:O} {label}\n");
            // Include late cleanup after ProcessExited, without rereading the log for
            // ordinary overlay changes while browsing a new game.
            if (label == "Game.Detected")
                afterExit = false;
            if (label == "Game.ExitObserved")
                afterExit = true;
            if (afterExit)
                Interlocked.Increment(ref exitRevision);
            if (writing)
                return;
            writing = true;
            writer = Task.Run(Drain);
        }
    }

    public async Task<ShutdownReport> LastExitAsync()
    {
        if (!enabled)
            return ShutdownReport.Empty;
        await Drained.ConfigureAwait(false);
        return await Task.Run(ReadLastExit).ConfigureAwait(false);
    }

    ShutdownReport ReadLastExit()
    {
        var entries = new List<ShutdownEntry>();
        bool partial = false;
        string path = Path.Combine(state, "shutdown.log");
        Read(path + ".previous");
        Read(path);
        // Use file order so a later launch or a wall-clock correction cannot replace
        // an observed exit with an unrelated socket disconnect.
        int exit = entries.FindLastIndex(e => e.Step == ShutdownStep.ExitObserved);
        if (exit < 0)
            return ShutdownReport.Empty with { Partial = partial };
        DateTime when = entries[exit].Utc;
        int first = exit,
            last = exit;
        // Keep even a damaged or unusually busy log small enough to display and copy.
        while (first > 0 && InWindow(entries[first - 1], before: true))
        {
            if (exit - first == 48)
            {
                partial = true;
                break;
            }
            first--;
        }
        while (last + 1 < entries.Count && InWindow(entries[last + 1], before: false))
        {
            if (last - exit == 15)
            {
                partial = true;
                break;
            }
            last++;
        }
        return new(when, entries.GetRange(first, last - first + 1), partial);

        bool InWindow(ShutdownEntry entry, bool before)
        {
            if (entry.Step is ShutdownStep.Detected or ShutdownStep.ExitObserved)
                return false;
            var seconds = (entry.Utc - when).TotalSeconds;
            return before ? seconds is >= -60 and <= 0 : seconds is >= 0 and <= 10;
        }

        void Read(string file)
        {
            try
            {
                using var stream = new FileStream(
                    file,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete
                );
                // Rotation happens just before the next append. Allow one final record.
                long length = stream.Length;
                if (length > RotateAt + 128)
                {
                    partial = true;
                    return;
                }
                var bytes = new byte[(int)length];
                stream.ReadExactly(bytes);
                foreach (
                    string raw in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                )
                {
                    string line = raw.TrimEnd('\r');
                    int separator = line.IndexOf(' ');
                    if (
                        separator < 0
                        || !DateTime.TryParseExact(
                            line.AsSpan(0, separator),
                            "O",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind,
                            out var utc
                        )
                        || utc.Kind != DateTimeKind.Utc
                    )
                    {
                        partial = true;
                        continue;
                    }
                    ShutdownStep? step = line[(separator + 1)..] switch
                    {
                        "Game.Detected" => ShutdownStep.Detected,
                        "Game.ExitObserved" => ShutdownStep.ExitObserved,
                        "Overlay.TrackingStopped" => ShutdownStep.TrackingStopped,
                        "Socket.Connected" => ShutdownStep.Connected,
                        "Socket.CloseReceived" => ShutdownStep.CloseReceived,
                        "Socket.PeerGoingAway" => ShutdownStep.PeerGoingAway,
                        "Socket.CloseAcknowledged" => ShutdownStep.CloseAcknowledged,
                        "Socket.CloseFailed" => ShutdownStep.CloseFailed,
                        "Socket.CloseTimedOut" => ShutdownStep.CloseTimedOut,
                        "Socket.Aborted" => ShutdownStep.Aborted,
                        "Socket.ReconnectDeferred" => ShutdownStep.ReconnectDeferred,
                        _ => null,
                    };
                    if (step.HasValue)
                        entries.Add(new(utc, step.Value));
                    else
                        partial = true;
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                partial = true;
            }
        }
    }

    void Drain()
    {
        string path = Path.Combine(state, "shutdown.log");
        while (true)
        {
            string line;
            lock (pending)
            {
                if (pending.Count == 0)
                {
                    writing = false;
                    return;
                }
                line = pending.Dequeue();
            }
            try
            {
                if (new FileInfo(path) is { Exists: true, Length: >= RotateAt })
                    File.Move(path, path + ".previous", true);
                File.AppendAllText(path, line);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

public enum ShutdownStep
{
    Detected,
    ExitObserved,
    TrackingStopped,
    Connected,
    CloseReceived,
    PeerGoingAway,
    CloseAcknowledged,
    CloseFailed,
    CloseTimedOut,
    Aborted,
    ReconnectDeferred,
}

public sealed record ShutdownEntry(DateTime Utc, ShutdownStep Step);

public sealed record ShutdownReport(DateTime? ExitUtc, IReadOnlyList<ShutdownEntry> Timeline, bool Partial)
{
    public static readonly ShutdownReport Empty = new(null, [], false);

    // A failed acknowledgement is normally followed by an abort. Keep the
    // specific result, and discard earlier handshakes when a socket reconnects.
    public ShutdownStep? CloseResult
    {
        get
        {
            ShutdownStep? result = null;
            foreach (var entry in Timeline)
                switch (entry.Step)
                {
                    case ShutdownStep.Connected:
                        result = null;
                        break;
                    case ShutdownStep.Aborted when result is ShutdownStep.CloseTimedOut or ShutdownStep.CloseFailed:
                        break;
                    case ShutdownStep.Aborted
                    or ShutdownStep.CloseAcknowledged
                    or ShutdownStep.CloseFailed
                    or ShutdownStep.CloseTimedOut
                    or ShutdownStep.CloseReceived
                    or ShutdownStep.PeerGoingAway:
                        result = entry.Step;
                        break;
                }
            return result;
        }
    }
}
