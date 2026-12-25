using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Wc3.SimpleApi;

/// <summary>Experimental Windows CEF/V8 selection provider. Only reads when the
/// caller confirms browsing and either fresh listings or the Create Game screen. No
/// capture drivers, injection, region scans or persistent process handles.</summary>
public sealed class CefSelectedListingReader(GameProcess game) : ISelectedListingReader
{
    sealed record Renderer(GameProcess Process, ulong Module, int[] Threads, CefSelectionLayout Layout)
    {
        public int PreferredThread { get; set; }
    }

    Renderer[] renderers = [];
    long enumerateAt;
    bool disposed;
    string? verifiedFile;
    string? rejectedFile;
    public long BytesRead { get; private set; }
    public long AttemptedBytes { get; private set; }
    public long Samples { get; private set; }
    public long RejectedSamples { get; private set; }
    public TimeSpan LastDiscoveryTime { get; private set; }

    public SelectionReadResult Read(SelectionReadRequest request, CancellationToken token)
    {
        LastDiscoveryTime = TimeSpan.Zero;
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Listings);
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (
            request.JoinedRoom
                ? request.IsBrowsing || request.CreateGame || !request.ReadViewport
                : !request.IsBrowsing
                    || !request.CreateGame && !request.Listings.Any(row => SelectionBinding.Fresh(row, now))
        )
            return new(null, "Selection following paused until fresh Custom Games listings");
        Samples++;
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            return new(null, "Selection following requires Windows x64");
        try
        {
            game.Validate();
            if (Environment.TickCount64 >= enumerateAt)
            {
                enumerateAt = Environment.TickCount64 + 5000;
                long started = Stopwatch.GetTimestamp();
                try
                {
                    renderers = Discover(token);
                }
                catch
                {
                    renderers = [];
                    throw;
                }
                finally
                {
                    LastDiscoveryTime = Stopwatch.GetElapsedTime(started);
                }
            }
            long before = AttemptedBytes;
            int sampleBudget = request.ReadViewport ? 256 * 1024 : 128 * 1024;
            var elapsed = Stopwatch.StartNew();
            SelectionReadResult? selected = null;
            foreach (var renderer in renderers)
            {
                bool missingOnFirstWalk = false;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    if (AttemptedBytes - before >= sampleBudget || elapsed.ElapsedMilliseconds >= 150)
                        throw new CefReadRejected("Selection sample limit reached");
                    CefBudget? budget = null;
                    try
                    {
                        using var memory = new ReadOnlyMemory(renderer.Process);
                        budget = new(
                            memory.Read,
                            token,
                            Math.Min(
                                request.ReadViewport ? 192 * 1024 : 65536,
                                sampleBudget - (int)(AttemptedBytes - before)
                            ),
                            Math.Max(1, Math.Min(100, 150 - (int)elapsed.ElapsedMilliseconds))
                        );
                        if (!budget.Read(renderer.Module, 2).AsSpan().SequenceEqual("MZ"u8))
                            throw new CefReadRejected("Renderer module changed");
                        foreach (int tid in renderer.Threads.OrderBy(id => id == renderer.PreferredThread ? 0 : 1))
                        {
                            budget.Check();
                            ulong teb = ThreadTeb(renderer.Process.Pid, tid);
                            if (teb == 0)
                                continue;
                            var observation = renderer.Layout.Read(
                                budget,
                                renderer.Module,
                                teb,
                                now,
                                request.CreateGame,
                                request.ReadViewport,
                                request.JoinedRoom,
                                request.ReadHostField
                            );
                            if (observation != null)
                            {
                                renderer.PreferredThread = tid;
                                renderer.Process.Validate();
                                game.Validate();
                                token.ThrowIfCancellationRequested();
                                if (selected != null)
                                    throw new CefReadRejected("Multiple renderer selections are ambiguous");
                                selected = observation;
                                break;
                            }
                        }
                        break;
                    }
                    catch (CefSelectionMissing e) when (attempt == 0)
                    {
                        // Dispose occurs before this delay. Start again at fresh roots.
                        missingOnFirstWalk = e.ScreenMissing;
                        if (token.WaitHandle.WaitOne(15))
                            token.ThrowIfCancellationRequested();
                    }
                    catch (CefSelectionMissing e)
                        when (request.ReadViewport
                            && !request.JoinedRoom
                            && selected == null
                            && missingOnFirstWalk
                            && e.ScreenMissing
                        )
                    {
                        token.ThrowIfCancellationRequested();
                        RejectedSamples++;
                        return new(null, "The list component was unavailable on both reads.")
                        {
                            ListScreenMissing = true,
                        };
                    }
                    finally
                    {
                        if (budget != null)
                        {
                            BytesRead += budget.Received;
                            AttemptedBytes += budget.Attempted;
                        }
                    }
                }
            }
            if (selected != null)
                return selected;
            RejectedSamples++;
            if (request.ReadViewport)
                return new(null, "No current row layout available from the menu renderer.");
            return new(
                null,
                request.CreateGame ? "No current selected file available" : "No current highlighted lobby available"
            );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (NativeProfileResolution.IsExpectedFailure(e) || e is DecoderFallbackException)
        {
            RejectedSamples++;
            if (e is GameProcessChangedException)
            {
                renderers = [];
                enumerateAt = Environment.TickCount64 + 3000;
            }
            string detail = e switch
            {
                CefSelectionMissing => "Menu is updating; selection unavailable",
                NativeBuildMismatchException => "Unsupported browser build; selection following unavailable",
                CefReadRejected => "Selection unavailable: " + e.Message,
                _ => "Selection read unavailable; no current selection accepted",
            };
            return new(null, detail);
        }
    }

    Renderer[] Discover(CancellationToken token)
    {
        var profile = NativeBuildProfile.Resolve(game, token).Profile;
        if (profile == null)
            throw new NativeBuildMismatchException();
        var layout = profile.Layouts.Renderer;
        var empty = new HashSet<int>();
        var parent = BrowserSessionDiscovery.Select(game, BrowserProcesses.Read(game, empty))?.Process;
        if (parent == null)
            return [];
        var children = BrowserProcesses.Read(parent, empty).Where(x => x.ProcessType == "renderer").ToArray();
        if (children.Length > 4)
            throw new CefReadRejected("Renderer count exceeds bound");
        var result = new List<Renderer>();
        foreach (var child in children)
        {
            token.ThrowIfCancellationRequested();
            using var process = Process.GetProcessById(child.Process.Pid);
            var modules = process
                .Modules.Cast<ProcessModule>()
                .Where(m => m.ModuleName.Equals("libcef.dll", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (modules.Length != 1 || modules[0].ModuleMemorySize != layout.ImageSize)
                throw new NativeBuildMismatchException();
            string path = Path.GetFullPath(modules[0].FileName);
            if (
                !path.Equals(
                    Path.Combine(Path.GetDirectoryName(child.Process.Executable)!, "libcef.dll"),
                    StringComparison.OrdinalIgnoreCase
                )
            )
                throw new NativeBuildMismatchException();
            VerifyFile(path, layout, token);
            ulong module = (ulong)modules[0].BaseAddress;
            if ((module & 0xffff) != 0 || !NativeBuildProfile.IsUserPointer(module, layout.ImageSize))
                throw new NativeBuildMismatchException();
            int[] threads = process.Threads.Cast<ProcessThread>().Select(t => t.Id).Take(65).ToArray();
            if (threads.Length > 64)
                throw new CefReadRejected("Renderer thread limit exceeded");
            var previous = renderers.FirstOrDefault(r =>
                r.Process.Pid == child.Process.Pid
                && r.Process.StartedTicks == child.Process.StartedTicks
                && r.Module == module
            );
            result.Add(
                new(child.Process, module, threads, previous?.Layout ?? new(layout))
                {
                    PreferredThread = previous?.PreferredThread ?? 0,
                }
            );
            child.Process.Validate();
        }
        parent.Validate();
        game.Validate();
        return result.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfo
    {
        public uint Attributes,
            CreationLow,
            CreationHigh,
            AccessLow,
            AccessHigh,
            WriteLow,
            WriteHigh,
            Volume,
            SizeHigh,
            SizeLow,
            Links,
            IndexHigh,
            IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfo info);

    void VerifyFile(string path, CefBuildLayout layout, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != layout.FileLength || !GetFileInformationByHandle(file.SafeFileHandle, out var info))
            throw new NativeBuildMismatchException();
        string key =
            $"{path}:{info.Volume}:{info.IndexHigh}:{info.IndexLow}:{info.CreationHigh}:{info.CreationLow}:{info.WriteHigh}:{info.WriteLow}";
        if (key == verifiedFile)
            return;
        if (key == rejectedFile)
            throw new NativeBuildMismatchException();
        token.ThrowIfCancellationRequested();
        string hash = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        token.ThrowIfCancellationRequested();
        if (hash != layout.Sha256)
        {
            rejectedFile = key;
            throw new NativeBuildMismatchException();
        }
        verifiedFile = key;
        rejectedFile = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ThreadInfo
    {
        public int ExitStatus;
        public nint Teb;
        public nuint Pid,
            Tid,
            Affinity;
        public int Priority,
            BasePriority;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle OpenThread(uint access, bool inherit, int tid);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationThread(
        SafeFileHandle thread,
        int kind,
        out ThreadInfo info,
        int length,
        nint returned
    );

    static ulong ThreadTeb(int pid, int tid)
    {
        using var handle = OpenThread(0x40, false, tid);
        if (handle.IsInvalid)
            return 0;
        if (
            NtQueryInformationThread(handle, 0, out var info, Marshal.SizeOf<ThreadInfo>(), 0) != 0
            || info.Pid != (nuint)pid
            || info.Tid != (nuint)tid
        )
            return 0;
        return (ulong)info.Teb;
    }

    public void Dispose()
    {
        disposed = true;
        renderers = [];
        verifiedFile = null;
        rejectedFile = null;
    }
}
