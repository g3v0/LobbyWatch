using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace LobbyWatch;

/// <summary>Read-only open-file observation; independent of menu messages and advertised identities.</summary>
public interface IOpenMapSource : IDisposable
{
    bool Elevated { get; }
    Task Start(bool elevated);
    Task<ProbeResult> Capture(ProbeRequest request);
}

public sealed class ProbeClient(string executable) : IOpenMapSource
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    sealed class Session(NamedPipeServerStream pipe, Process process, bool elevated) : IDisposable
    {
        internal readonly StreamReader Reader = new(pipe, Encoding.UTF8, false, 4096, true);
        internal readonly StreamWriter Writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        internal bool Elevated => elevated;
        internal bool Exited => process.HasExited;

        public void Dispose()
        {
            pipe.Dispose();
            Reader.Dispose();
            try
            {
                Writer.Dispose();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException) { }
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception)
            { /* An elevated helper exits on pipe closure. */
            }
            process.Dispose();
        }
    }

    readonly SemaphoreSlim serial = new(1, 1);
    readonly object gate = new();
    int generation;
    Session? ready;
    CancellationTokenSource? operation;
    public bool Elevated
    {
        get
        {
            lock (gate)
                return ready?.Elevated == true;
        }
    }

    // Request/response protocol: the peer must wait for our reply before sending another frame.
    public static async Task<string?> ReadFrame(StreamReader reader, int limit, CancellationToken token = default)
    {
        char[] buffer = new char[Math.Min(limit, 4096)];
        var text = new StringBuilder();
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0)
                return null;
            int end = Array.IndexOf(buffer, '\n', 0, count);
            int length = end < 0 ? count : end;
            if (text.Length + length > limit || end >= 0 && end != count - 1)
                return null;
            text.Append(buffer, 0, length);
            if (end >= 0)
                return text.ToString().TrimEnd('\r');
        }
    }

    public async Task Start(bool elevated) => await Run(elevated, null);

    public async Task<ProbeResult> Capture(ProbeRequest request) =>
        await Run(false, request) ?? throw new IOException("Monitoring helper stopped");

    async Task<ProbeResult?> Run(bool elevated, ProbeRequest? request)
    {
        int epoch;
        lock (gate)
            epoch = generation;
        await serial.WaitAsync();
        using var stop = new CancellationTokenSource();
        try
        {
            Session? session;
            lock (gate)
            {
                if (epoch != generation)
                    throw new OperationCanceledException();
                operation = stop;
                if (request == null || ready?.Exited == true)
                    Close();
                session = ready;
            }
            if (session == null)
            {
                stop.CancelAfter(TimeSpan.FromSeconds(15));
                session = await Connect(elevated, stop.Token);
                lock (gate)
                {
                    if (epoch != generation)
                    {
                        session.Dispose();
                        throw new OperationCanceledException();
                    }
                    ready = session;
                }
            }
            if (request == null)
                return null;
            stop.CancelAfter(TimeSpan.FromSeconds(3));
            await session.Writer.WriteLineAsync(Json.Write(request).AsMemory(), stop.Token);
            string line = await ReadFrame(session.Reader, 4 * 1024 * 1024, stop.Token)
                ?? throw new IOException("Missing or oversized monitoring response");
            var result = Json.Read<ProbeResult>(line);
            stop.Token.ThrowIfCancellationRequested();
            if (result.Pid != request.Pid || request.StartedTicks != 0 && result.StartedTicks != request.StartedTicks)
                throw new IOException("Monitoring response belongs to another game");
            return result;
        }
        catch
        {
            lock (gate)
                if (epoch == generation)
                    Close();
            throw;
        }
        finally
        {
            lock (gate)
                operation = null;
            serial.Release();
        }
    }

    async Task<Session> Connect(bool elevated, CancellationToken token)
    {
        string name = "LobbyWatch-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(
            name,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
        );
        Process? process = null;
        Session? session = null;
        try
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = elevated,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            info.ArgumentList.Add("--pipe");
            info.ArgumentList.Add(name);
            if (elevated)
                info.Verb = "runas";
            process = Process.Start(info) ?? throw new IOException("Could not start monitoring helper");
            await pipe.WaitForConnectionAsync(token);
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != process.Id)
                throw new IOException("Wrong helper connection");
            session = new(pipe, process, elevated);
            using var hello = JsonDocument.Parse(
                await ReadFrame(session.Reader, 256, token) ?? throw new IOException("Helper disconnected")
            );
            if (hello.RootElement.GetProperty("pid").GetInt32() != process.Id)
                throw new IOException("Wrong helper greeting");
            return session;
        }
        catch
        {
            if (session == null)
            {
                pipe.Dispose();
                process?.Dispose();
            }
            else
                session.Dispose();
            throw;
        }
    }

    void Close()
    {
        var prior = ready;
        ready = null;
        prior?.Dispose();
    }

    public void Dispose()
    {
        lock (gate)
        {
            generation++;
            operation?.Cancel();
            Close();
        }
    }
}
