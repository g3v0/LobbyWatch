using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security;
using Microsoft.Win32.SafeHandles;

namespace LobbyWatch;

public readonly record struct MapReaderStats(
    int Reads,
    int Workers,
    int Failed,
    int Cached,
    TimeSpan Elapsed,
    TimeSpan Parsing,
    TimeSpan FailedTime
)
{
    // Wall time outside file parsing includes launch, scheduling, pipes and reply validation.
    public TimeSpan Overhead => Elapsed - FailedTime - Parsing;
}

// A session belongs to one sequential title pass, or to exactly one detail
// or download check. No shared queue between the UI and a folder scan.
internal sealed class MapReaderSession : IDisposable
{
    SafeFileHandle? job;
    SafeProcessHandle? process;
    AnonymousPipeServerStream? requests,
        responses;
    BinaryWriter? writer;
    BinaryReader? reader;
    int sequence;
    internal int Starts { get; private set; }
    int reads,
        failed,
        cached;
    TimeSpan elapsed,
        parsing,
        failedTime;
    internal MapReaderStats Stats => new(reads, Starts, failed, cached, elapsed, parsing, failedTime);

    internal void CacheHit() => cached++;

    internal TimeSpan Deadline { get; init; } = TimeSpan.FromSeconds(5);

    internal (string Title, string Source, string HeaderTitle) Titles(
        FileStream file,
        ushort language,
        CancellationToken token,
        bool download = false
    ) => Request(file, language, download ? MapRead.Download : MapRead.Title, token, MapReaderProtocol.ReadTitle);

    internal LocalMapDetails Details(FileStream file, ushort language, MapRead kind, CancellationToken token)
    {
        var (info, image) = Request(file, language, kind, token, input => MapReaderProtocol.ReadDetails(input, kind));
        return new(info, image is { } p ? new(p.Width, p.Height, p.Bgra) : null) { Reader = Stats };
    }

    void Start()
    {
        job = MapReaderSandbox.CreateJob();
        requests = new(PipeDirection.Out, HandleInheritability.Inheritable, 65536);
        responses = new(PipeDirection.In, HandleInheritability.Inheritable, 65536);
        process = MapReaderSandbox.Start(job, requests, responses);
        writer = new BinaryWriter(requests);
        reader = new BinaryReader(new BufferedStream(responses, 65536));
        sequence = 0;
        Starts++;
    }

    T Request<T>(FileStream file, ushort language, MapRead kind, CancellationToken token, Func<BinaryReader, T> decode)
    {
        token.ThrowIfCancellationRequested();
        long start = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (Deadline == TimeSpan.Zero)
            timeout.Cancel();
        else
            timeout.CancelAfter(Deadline);
        try
        {
            if (kind != MapRead.Title || sequence == MapReaderProtocol.BatchSize)
                Stop();
            if (job == null)
                Start();
            // Closing the last job handle kills the worker, breaking a blocked
            // pipe read even inside a native codec that ignores cancellation.
            using var interrupt = timeout.Token.Register(static state => ((SafeFileHandle)state!).Dispose(), job!);
            timeout.Token.ThrowIfCancellationRequested();
            long handle = MapReaderSandbox.ShareReadHandle(process!, file);
            writer!.Write(MapReaderProtocol.Version);
            writer.Write(++sequence);
            writer.Write((byte)kind);
            writer.Write(language);
            writer.Write(handle);
            writer.Flush();
            if (reader!.ReadInt32() != MapReaderProtocol.Version || reader.ReadInt32() != sequence)
                throw new InvalidDataException("Unexpected isolated map reader response.");
            long ticks = reader.ReadInt64();
            T result = decode(reader);
            timeout.Token.ThrowIfCancellationRequested();
            if (kind != MapRead.Title)
                Stop();
            var duration = Stopwatch.GetElapsedTime(start);
            // Treat worker telemetry as untrusted. It can never affect a verdict or the deadline.
            parsing += TimeSpan.FromTicks(Math.Clamp(ticks, 0, duration.Ticks));
            elapsed += duration;
            reads++;
            return result;
        }
        catch (Exception e)
            when (e
                    is Win32Exception
                        or IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or FormatException
                        or ArgumentException
                        or InvalidOperationException
                        or OperationCanceledException
                        or SecurityException
            )
        {
            string diagnostic = e is Win32Exception native ? $" (Windows error {native.NativeErrorCode})" : "";
            if (process != null && e is IOException && !timeout.IsCancellationRequested)
                diagnostic = MapReaderSandbox.ExitDetail(process);
            Stop();
            token.ThrowIfCancellationRequested();
            var duration = Stopwatch.GetElapsedTime(start);
            elapsed += duration;
            failedTime += duration;
            failed++;
            throw new IOException(
                timeout.IsCancellationRequested
                    ? "The isolated map reader timed out."
                    : $"The isolated map reader could not read this file{diagnostic}.",
                e
            );
        }
    }

    void Stop()
    {
        job?.Dispose();
        job = null;
        process?.Dispose();
        process = null;
        reader?.Dispose();
        reader = null;
        writer?.Dispose();
        writer = null;
        responses?.Dispose();
        responses = null;
        requests?.Dispose();
        requests = null;
    }

    public void Dispose() => Stop();
}
