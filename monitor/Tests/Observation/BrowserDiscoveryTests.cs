using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wc3.SimpleApi;

internal static class BrowserDiscoveryTests
{
    const string FixtureSwitch = "--browser-discovery-fixture";

    sealed record NativeFixture(
        string Mode,
        int ParentPid,
        long ParentStartedTicks,
        string ParentExecutable,
        int Port,
        string Token,
        string ReadyPath,
        string StopPath
    );

    sealed record FixtureReady(int Pid, long StartedTicks, string Mode, int AllocatedBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint VirtualAlloc(nint address, nuint size, uint type, uint protection);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool VirtualFree(nint address, nuint size, uint type);

    // The renamed apphost enters only this branch, before any normal test dispatch.
    public static async Task<bool> TryRunFixture(string[] args)
    {
        if (args.Length == 0 || args[0] != FixtureSwitch)
            return false;
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess || args.Length < 3 || args[2] != "--uid=1")
            throw new InvalidOperationException(
                "Native browser fixture needs Windows x64 and its exact launch arguments"
            );
        if (
            !string.Equals(
                Path.GetFileName(Environment.ProcessPath),
                "BlizzardBrowser.exe",
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidOperationException("Fixture must run from the test-owned BlizzardBrowser.exe apphost");
        var configFile = new FileInfo(args[1]);
        if (configFile.Length is < 1 or > 4096)
            throw new InvalidDataException("Invalid browser fixture configuration size");
        var config = JsonSerializer.Deserialize<NativeFixture>(await File.ReadAllTextAsync(configFile.FullName))
            ?? throw new InvalidDataException("Missing fixture configuration");
        if (
            config.Mode is not ("launch" or "memory")
            || config.Port is < 1 or > 65535
            || config.Token.Length != 20
            || !config.Token.All(char.IsAsciiDigit)
        )
            throw new InvalidDataException("Invalid browser fixture configuration");
        string fixtureDirectory = configFile.DirectoryName!;
        if (
            Path.GetDirectoryName(Path.GetFullPath(config.ReadyPath)) != fixtureDirectory
            || Path.GetDirectoryName(Path.GetFullPath(config.StopPath)) != fixtureDirectory
        )
            throw new InvalidDataException("Fixture signals must stay beside their configuration");
        var parent = GameProcess.Capture(config.ParentPid, config.ParentStartedTicks, config.ParentExecutable);
        using var self = Process.GetCurrentProcess();
        string url = $"http://127.0.0.1:{config.Port}/webui/index.html?guid={config.Token}";
        if (
            (config.Mode == "launch" && (args.Length != 4 || args[3] != url))
            || (config.Mode == "memory" && args.Length != 3)
        )
            throw new InvalidDataException("Fixture command line does not match the requested mode");
        nint allocation = 0;
        try
        {
            if (config.Mode == "memory")
            {
                // A low private page makes the bounded production scanner deterministic.
                // VirtualAlloc runs inside this synthetic child; no other process is written.
                for (int hint = 0x10000000; hint < 0x11000000 && allocation == 0; hint += 0x10000)
                    allocation = VirtualAlloc((nint)hint, 4096, 0x3000, 4);
                if (allocation == 0)
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "Cannot allocate the fixture's low private page"
                    );
                byte[] ascii = Encoding.ASCII.GetBytes(url + "\0"),
                    wide = Encoding.Unicode.GetBytes(url + "\0");
                Marshal.Copy(ascii, 0, allocation, ascii.Length);
                Marshal.Copy(wide, 0, allocation + 512, wide.Length);
            }
            var ready = new FixtureReady(
                self.Id,
                self.StartTime.ToUniversalTime().Ticks,
                config.Mode,
                allocation == 0 ? 0 : 4096
            );
            string pending = config.ReadyPath + ".pending";
            await File.WriteAllTextAsync(pending, JsonSerializer.Serialize(ready));
            File.Move(pending, config.ReadyPath);
            var lifetime = Stopwatch.StartNew();
            while (!File.Exists(config.StopPath) && lifetime.Elapsed < TimeSpan.FromSeconds(45))
            {
                parent.Validate();
                await Task.Delay(100);
            }
        }
        finally
        {
            if (allocation != 0 && !VirtualFree(allocation, 0, 0x8000))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return true;
    }

    public static async Task Run()
    {
        int checks = 0;
        void Check(bool value, string detail)
        {
            if (!value)
                throw new Exception(detail);
            checks++;
            Console.WriteLine("PASS " + detail);
        }
        const string session = "1234567890123456789";
        const int port = 12345;
        var ports = new HashSet<int> { port };
        string page = $"http://127.0.0.1:{port}/webui/index.html?guid={session}";
        string socket = $"ws://127.0.0.1:{port}/webui-socket/{session}";
        Check(
            BrowserSessionUrls.Find(Encoding.ASCII.GetBytes(page + "\0"), ports).Single() == session,
            "browser ASCII URL resolves an owned game port"
        );
        Check(
            BrowserSessionUrls.Find(Encoding.Unicode.GetBytes(socket + "\0"), ports).Single() == session,
            "browser UTF-16 WebSocket URL resolves session"
        );
        Check(
            BrowserSessionUrls.Find(Encoding.ASCII.GetBytes(page), ports).Length == 0,
            "unterminated browser URL is rejected"
        );
        Check(
            BrowserSessionUrls.Find(Encoding.ASCII.GetBytes(page.Replace(":12345/", ":23456/") + "\0"), ports).Length
                == 0,
            "another process port cannot supply a session"
        );
        Check(
            BrowserSessionUrls
                .Find(Encoding.ASCII.GetBytes(page.Replace("127.0.0.1", "example.com") + "\0"), ports)
                .Length == 0,
            "nonloopback URL cannot supply a session"
        );
        Check(
            BrowserSessionUrls.Find(Encoding.ASCII.GetBytes(page + "&guid=" + session + "\0"), ports).Length == 0,
            "duplicate GUID query fields are rejected"
        );
        Check(
            BrowserSessionUrls.Find(Encoding.ASCII.GetBytes(page + "111111111111111111111111111111111\0"), ports).Length
                == 0,
            "oversized URL session is rejected"
        );

        var game = new GameProcess(10, 100, @"C:\Warcraft\x86_64\Warcraft III.exe", "fixture");
        var browser = new GameProcess(11, 110, @"C:\Warcraft\x86_64\BlizzardBrowser.exe", "fixture");
        var menu = new BrowserCandidate(browser, game.Pid, true, false, []);
        Check(BrowserSessionDiscovery.Select(game, [menu]) == menu, "matching direct menu-browser child selected");
        Check(
            BrowserSessionDiscovery.Select(game, [menu with { ParentPid = 12 }]) is null,
            "another game's browser is rejected"
        );
        Check(
            BrowserSessionDiscovery.Select(game, [menu with { Process = browser with { StartedTicks = 99 } }]) is null,
            "browser predating game cannot inherit reused parent PID"
        );
        Check(
            BrowserSessionDiscovery.Select(
                game,
                [menu with { Process = browser with { Executable = @"C:\Warcraft\x86_64-other\BlizzardBrowser.exe" } }]
            )
                is null,
            "sibling installation prefix is rejected"
        );
        var other = menu with { Process = browser with { Pid = 12 }, MainMenu = false };
        Check(
            BrowserSessionDiscovery.Select(game, [menu, other]) == menu,
            "unique uid1 menu browser wins over another browser"
        );
        Check(
            BrowserSessionDiscovery.Select(game, [menu, other with { MainMenu = true }]) is null,
            "ambiguous menu browsers fail closed"
        );
        Check(
            BrowserSessionDiscovery.Select(game, [menu with { Subprocess = true }]) is null,
            "Chromium renderer or utility process is not selected"
        );

        var failedMemory = new FakeMemory();
        int opens = 0;
        using (
            var discovery = new BrowserSessionDiscovery(
                game,
                (_, _) => [menu],
                _ =>
                {
                    opens++;
                    return failedMemory;
                },
                _ => ports,
                _ => { }
            )
        )
        {
            for (int i = 0; i < 40; i++)
                discovery.Advance(CancellationToken.None);
            Check(
                discovery.IsExhausted
                    && discovery.AttemptedBytes == BrowserSessionDiscovery.MaximumAttemptedBytes
                    && discovery.BytesRead == 0,
                "failed memory reads consume the exact hard attempted-byte budget"
            );
            int slices = failedMemory.Slices;
            for (int i = 0; i < 10; i++)
                discovery.Advance(CancellationToken.None);
            Check(
                opens == 1 && failedMemory.Slices == slices && failedMemory.Disposed,
                "exhausted browser discovery never automatically scans again"
            );
        }
        var foundMemory = new FakeMemory { Payload = Encoding.ASCII.GetBytes(page + "\0") };
        using (
            var discovery = new BrowserSessionDiscovery(game, (_, _) => [menu], _ => foundMemory, _ => ports, _ => { })
        )
        {
            Check(
                discovery.Advance(CancellationToken.None).Single() == session,
                "bounded browser memory discovery finds complete session URL"
            );
            int slices = foundMemory.Slices;
            for (int i = 0; i < 10; i++)
                _ = discovery.Cached.Single();
            Check(foundMemory.Slices == slices, "cached session reconnect does not rescan browser memory");
        }
        using (
            var discovery = new BrowserSessionDiscovery(
                game,
                (_, _) => [menu with { CommandLineTokens = [session] }],
                _ => throw new Exception("Memory should not open"),
                _ => ports,
                _ => { }
            )
        )
            Check(
                discovery.Advance(CancellationToken.None).Single() == session && discovery.AttemptedBytes == 0,
                "valid launch URL avoids memory search entirely"
            );
        int deniedOpens = 0;
        using (
            var discovery = new BrowserSessionDiscovery(
                game,
                (_, _) => [menu],
                _ =>
                {
                    deniedOpens++;
                    throw new Win32Exception(5);
                },
                _ => ports,
                _ => { }
            )
        )
        {
            discovery.Advance(CancellationToken.None);
            discovery.Advance(CancellationToken.None);
            Check(
                discovery.IsExhausted && deniedOpens == 1 && discovery.Detail.Contains("denied"),
                "read access denial is explicit and does not retry memory access"
            );
        }
        BrowserCandidate current = menu;
        var memories = new List<FakeMemory>();
        using (
            var discovery = new BrowserSessionDiscovery(
                game,
                (_, _) => [current],
                _ =>
                {
                    var value = new FakeMemory { EndAfterSlice = true };
                    memories.Add(value);
                    return value;
                },
                _ => ports,
                _ => { }
            )
        )
        {
            discovery.Advance(CancellationToken.None);
            current = menu with { Process = browser with { StartedTicks = 120 } };
            discovery.Advance(CancellationToken.None);
            Check(
                memories.Count == 2 && memories.All(m => m.Disposed),
                "new browser creation time permits one new discovery budget"
            );
        }
        using (var cancelled = new CancellationTokenSource())
        using (
            var discovery = new BrowserSessionDiscovery(
                game,
                (_, _) => throw new Exception("Enumeration should not run"),
                _ => throw new Exception(),
                _ => ports,
                _ => { }
            )
        )
        {
            cancelled.Cancel();
            try
            {
                discovery.Advance(cancelled.Token);
                throw new Exception("Cancellation ignored");
            }
            catch (OperationCanceledException)
            {
                Check(true, "cancellation prevents browser enumeration and reads");
            }
        }

        using var self = Process.GetCurrentProcess();
        var ownProcess = GameProcess.Capture(self.Id, self.StartTime.ToUniversalTime().Ticks, Environment.ProcessPath!);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int callbacks = 0;
        var statusFailure = new IOException("consumer failure");
        var client = new LocalApiClient { SessionSource = _ => new FixtureSession(session) };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await client.RunAsync(
                ownProcess,
                _ =>
                {
                    callbacks++;
                    throw statusFailure;
                },
                _ => { },
                deadline.Token
            );
            throw new Exception("Callback failure swallowed");
        }
        catch (LocalApiCallbackException error)
        {
            Check(
                ReferenceEquals(error.InnerException, statusFailure) && callbacks == 1,
                "status callback failure propagates once without transport retry"
            );
        }
        using var socketFixture = new TextSocket();
        var messageFailure = new InvalidOperationException("consumer failure");
        try
        {
            await LocalApiClient.ReceiveAsync(socketFixture, 1024, _ => throw messageFailure, deadline.Token);
            throw new Exception("Callback failure swallowed");
        }
        catch (LocalApiCallbackException error)
        {
            Check(
                ReferenceEquals(error.InnerException, messageFailure),
                "message callback failure keeps original exception outside retry filter"
            );
        }
        await RunNativeFixtures(ownProcess, listener, Check);
        Console.WriteLine($"{checks} browser discovery checks passed.");
    }

    static async Task RunNativeFixtures(GameProcess ownProcess, TcpListener listener, Action<bool, string> check)
    {
        if (
            !OperatingSystem.IsWindows()
            || !Environment.Is64BitProcess
            || !string.Equals(
                Path.GetFileName(Environment.ProcessPath),
                "Tests.exe",
                StringComparison.OrdinalIgnoreCase
            )
        )
            throw new InvalidOperationException(
                "Native browser fixtures require Windows x64: run Tests.exe directly from a writable directory with its complete build output"
            );
        string executable = Environment.ProcessPath!,
            directory = Path.GetDirectoryName(executable)!;
        string browserPath = Path.Combine(directory, "BlizzardBrowser.exe");
        if (File.Exists(browserPath))
            throw new IOException(
                "Native browser fixture refuses to replace an existing neighboring BlizzardBrowser.exe"
            );
        string fixtureDirectory = Path.Combine(directory, ".browser-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureDirectory);
        byte[] apphostHash = SHA256.HashData(File.ReadAllBytes(executable));
        bool createdBrowser = false,
            childrenStopped = true;
        try
        {
            using (var source = File.OpenRead(executable))
            using (var target = new FileStream(browserPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                createdBrowser = true;
                await source.CopyToAsync(target);
            }
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            foreach (string mode in new[] { "launch", "memory" })
            {
                string configPath = Path.Combine(fixtureDirectory, mode + ".json"),
                    readyPath = Path.Combine(fixtureDirectory, mode + ".ready"),
                    stopPath = Path.Combine(fixtureDirectory, mode + ".stop");
                string token =
                    "1234567890"
                    + RandomNumberGenerator
                        .GetInt32(1_000_000_000, int.MaxValue)
                        .ToString(System.Globalization.CultureInfo.InvariantCulture);
                var config = new NativeFixture(
                    mode,
                    ownProcess.Pid,
                    ownProcess.StartedTicks,
                    ownProcess.Executable,
                    port,
                    token,
                    readyPath,
                    stopPath
                );
                await File.WriteAllTextAsync(configPath, JsonSerializer.Serialize(config));
                var start = new ProcessStartInfo(browserPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = directory,
                };
                start.ArgumentList.Add(FixtureSwitch);
                start.ArgumentList.Add(configPath);
                start.ArgumentList.Add("--uid=1");
                if (mode == "launch")
                    start.ArgumentList.Add($"http://127.0.0.1:{port}/webui/index.html?guid={token}");
                using var child = Process.Start(start) ?? throw new IOException("Native fixture child did not start");
                childrenStopped = false;
                long childStarted = child.StartTime.ToUniversalTime().Ticks;
                try
                {
                    using var fixtureDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    while (!File.Exists(readyPath))
                    {
                        if (child.HasExited)
                            throw new IOException(
                                $"Native {mode} fixture exited before readiness (code {child.ExitCode})"
                            );
                        await Task.Delay(50, fixtureDeadline.Token);
                    }
                    string readyText;
                    while (true)
                    {
                        fixtureDeadline.Token.ThrowIfCancellationRequested();
                        if (child.HasExited)
                            throw new IOException(
                                $"Native {mode} fixture exited before readiness could be read (code {child.ExitCode})"
                            );
                        try
                        {
                            readyText = await File.ReadAllTextAsync(readyPath, fixtureDeadline.Token);
                            break;
                        }
                        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
                        {
                            // Windows/WSL can briefly retain a sharing lock after the child
                            // publishes the readiness file. Retry only sharing/lock violations,
                            // within the same deadline; malformed or missing data still fails.
                            await Task.Delay(25, fixtureDeadline.Token);
                        }
                    }
                    var ready = JsonSerializer.Deserialize<FixtureReady>(readyText)
                        ?? throw new InvalidDataException("Fixture readiness missing");
                    check(
                        ready.Pid == child.Id
                            && ready.StartedTicks == childStarted
                            && ready.Mode == mode
                            && ready.AllocatedBytes == (mode == "memory" ? 4096 : 0),
                        $"native {mode} fixture readiness pins the exact child identity"
                    );
                    var ports = OwnedPorts.Read(ownProcess).Select(endpoint => endpoint.Port).ToHashSet();
                    check(ports.Contains(port), $"native {mode} fixture listener belongs to its parent process");
                    var candidate = BrowserSessionDiscovery.Select(
                        ownProcess,
                        BrowserProcesses.Read(ownProcess, ports)
                    );
                    check(
                        candidate is not null
                            && candidate.Process.Pid == child.Id
                            && candidate.Process.StartedTicks == childStarted
                            && candidate.ParentPid == ownProcess.Pid
                            && candidate.MainMenu
                            && !candidate.Subprocess
                            && candidate.Process.Executable.Equals(browserPath, StringComparison.OrdinalIgnoreCase),
                        $"native {mode} fixture Toolhelp and process-query APIs identify the owned menu child"
                    );
                    check(
                        mode == "launch"
                            ? candidate!.CommandLineTokens.SequenceEqual([token])
                            : candidate!.CommandLineTokens.Length == 0,
                        $"native {mode} fixture command-line parsing exposes only the expected URL"
                    );
                    using var discovery = new BrowserSessionDiscovery(ownProcess);
                    string[] found = [];
                    while (found.Length == 0 && !discovery.IsExhausted)
                    {
                        found = discovery.Advance(fixtureDeadline.Token);
                        if (found.Length == 0)
                            await Task.Delay(25, fixtureDeadline.Token);
                    }
                    check(
                        found.SequenceEqual([token]),
                        $"native {mode} fixture production discovery finds its synthetic session"
                    );
                    check(
                        mode == "launch"
                            ? discovery.AttemptedBytes == 0 && discovery.BytesRead == 0
                            : discovery.AttemptedBytes is > 0 and <= BrowserSessionDiscovery.MaximumAttemptedBytes
                                && discovery.BytesRead > 0,
                        $"native {mode} fixture obeys the production memory-read budget"
                    );
                    long attempts = discovery.AttemptedBytes;
                    bool cacheValid = true;
                    for (int repeat = 0; repeat < 5; repeat++)
                        cacheValid &= discovery.Cached.SequenceEqual([token]) && discovery.AttemptedBytes == attempts;
                    check(cacheValid, $"native {mode} cached reconnects perform no memory reads");
                    Console.WriteLine(
                        $"Native {mode} discovery: attempted={discovery.AttemptedBytes}, read={discovery.BytesRead} bytes."
                    );
                }
                finally
                {
                    await File.WriteAllTextAsync(stopPath, "stop");
                    try
                    {
                        using var stopDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await child.WaitForExitAsync(stopDeadline.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Retained process handle plus creation time avoids killing a reused PID.
                        if (
                            !child.HasExited
                            && child.StartTime.ToUniversalTime().Ticks == childStarted
                            && child.MainModule?.FileName.Equals(browserPath, StringComparison.OrdinalIgnoreCase)
                                == true
                        )
                            child.Kill();
                        using var killDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        try
                        {
                            await child.WaitForExitAsync(killDeadline.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            childrenStopped = false;
                            throw new IOException("Fixture child did not stop; its owned files were retained");
                        }
                    }
                    childrenStopped = child.HasExited;
                }
                check(child.ExitCode == 0, $"native {mode} fixture exited normally and freed its private allocation");
            }
        }
        finally
        {
            if (childrenStopped)
            {
                if (
                    createdBrowser
                    && File.Exists(browserPath)
                    && SHA256.HashData(File.ReadAllBytes(browserPath)).SequenceEqual(apphostHash)
                )
                    File.Delete(browserPath);
                Directory.Delete(fixtureDirectory, recursive: true);
            }
        }
    }

    sealed class FakeMemory : IBrowserMemory
    {
        public byte[]? Payload;
        public bool EndAfterSlice;
        public int Slices;
        public bool Disposed;
        public long BytesRead { get; private set; }
        public long AttemptedBytes { get; private set; }
        public bool Finished { get; private set; }

        public void Slice(MemoryVisitor visitor, CancellationToken token, long maxBytes, int milliseconds)
        {
            if (Disposed)
                throw new ObjectDisposedException(nameof(FakeMemory));
            token.ThrowIfCancellationRequested();
            Slices++;
            AttemptedBytes += maxBytes;
            if (Payload is not null)
            {
                BytesRead += Payload.Length;
                visitor(0, Payload);
            }
            Finished = EndAfterSlice;
        }

        public void Dispose() => Disposed = true;
    }

    sealed class FixtureSession(string token) : ISessionSource
    {
        public long BytesRead => 0;
        public IReadOnlyList<string> Cached => [token];

        public string[] Advance(CancellationToken cancellation) => [token];

        public void Reject(string value) { }

        public void Dispose() { }
    }

    sealed class TextSocket : WebSocket
    {
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override void Abort() { }

        public override void Dispose() { }

        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken token) =>
            Task.CompletedTask;

        public override Task CloseOutputAsync(
            WebSocketCloseStatus status,
            string? description,
            CancellationToken token
        ) => Task.CompletedTask;

        public override Task SendAsync(
            ArraySegment<byte> buffer,
            WebSocketMessageType type,
            bool end,
            CancellationToken token
        ) => throw new NotSupportedException();

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
        {
            buffer.Array![buffer.Offset] = (byte)'{';
            buffer.Array[buffer.Offset + 1] = (byte)'}';
            return Task.FromResult(new WebSocketReceiveResult(2, WebSocketMessageType.Text, true));
        }
    }
}
