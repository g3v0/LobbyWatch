using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Wc3.SimpleApi;

// Tokens stay in the connector: never persist or include them in diagnostics.
internal sealed record BrowserCandidate(
    GameProcess Process,
    int ParentPid,
    bool MainMenu,
    bool Subprocess,
    string[] CommandLineTokens,
    string ProcessType = ""
);

internal static class BrowserSessionUrls
{
    static readonly string[] Prefixes =
    [
        "http://127.0.0.1:",
        "http://localhost:",
        "http://[::1]:",
        "ws://127.0.0.1:",
        "ws://localhost:",
        "ws://[::1]:",
    ];

    public static string[] Find(ReadOnlySpan<byte> bytes, IReadOnlySet<int> ports)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (bool wide in new[] { false, true })
        foreach (string prefix in Prefixes)
        {
            byte[] needle = (wide ? Encoding.Unicode : Encoding.ASCII).GetBytes(prefix);
            int step = wide ? 2 : 1,
                cursor = 0;
            while (cursor < bytes.Length && result.Count < 16)
            {
                int relative = bytes[cursor..].IndexOf(needle);
                if (relative < 0)
                    break;
                int begin = cursor + relative,
                    end = begin;
                cursor = begin + step;
                while (end + step <= bytes.Length && end - begin < 512 * step)
                {
                    byte value = bytes[end];
                    if (
                        value <= 32
                        || value >= 127
                        || value is (byte)'"' or (byte)'\''
                        || (wide && bytes[end + 1] != 0)
                    )
                        break;
                    end += step;
                }
                if (end + step > bytes.Length || end - begin >= 512 * step)
                    continue;
                string url = (wide ? Encoding.Unicode : Encoding.ASCII).GetString(bytes[begin..end]);
                if (
                    !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || !uri.IsLoopback
                    || !ports.Contains(uri.Port)
                    || uri.UserInfo.Length != 0
                    || uri.Fragment.Length != 0
                )
                    continue;
                string? token = null;
                if (uri.Scheme == "http" && uri.AbsolutePath == "/webui/index.html")
                {
                    var fields = uri
                        .Query.TrimStart('?')
                        .Split('&')
                        .Where(s => s.StartsWith("guid=", StringComparison.Ordinal))
                        .ToArray();
                    if (fields.Length == 1)
                        token = fields[0][5..];
                }
                else if (
                    uri.Scheme == "ws"
                    && uri.AbsolutePath.StartsWith("/webui-socket/", StringComparison.Ordinal)
                    && uri.Query.Length == 0
                )
                    token = uri.AbsolutePath[14..];
                if (
                    token is not null
                    && token.Length is >= 11 and <= 32
                    && token.All(c => c is >= '0' and <= '9')
                    && SessionTokens.Find(Encoding.ASCII.GetBytes(url + "\0")).Contains(token)
                )
                    result.Add(token);
            }
        }
        return result.ToArray();
    }
}

internal interface IBrowserMemory : IDisposable
{
    long BytesRead { get; }
    long AttemptedBytes { get; }
    bool Finished { get; }
    void Slice(MemoryVisitor visitor, CancellationToken token, long maxBytes, int milliseconds);
}

internal sealed class BrowserSessionDiscovery : ISessionSource
{
    internal const long MaximumAttemptedBytes = 128L * 1024 * 1024;
    const int MaximumActiveMilliseconds = 5000;
    readonly GameProcess game;
    readonly Func<GameProcess, IReadOnlySet<int>, BrowserCandidate[]> enumerate;
    readonly Func<GameProcess, IBrowserMemory> open;
    readonly Func<GameProcess, IReadOnlySet<int>> ports;
    readonly Action<GameProcess> validate;
    readonly List<string> cached = [];
    BrowserCandidate? browser;
    IBrowserMemory? memory;
    long retiredBytes,
        retiredAttempts;
    double scanMilliseconds;
    bool exhausted;
    public bool IsExhausted => exhausted;
    public string Detail { get; private set; } = "Waiting for the matching Warcraft menu browser";
    public long BytesRead => retiredBytes + (memory?.BytesRead ?? 0);
    public long AttemptedBytes => retiredAttempts + (memory?.AttemptedBytes ?? 0);
    public IReadOnlyList<string> Cached
    {
        get
        {
            if (cached.Count > 0 && browser is not null)
                try
                {
                    validate(game);
                    validate(browser.Process);
                }
                catch (Exception e)
                    when (e is IOException or Win32Exception or InvalidOperationException or ArgumentException)
                {
                    cached.Clear();
                    Detail = "Menu browser changed; waiting for its replacement";
                }
            return cached;
        }
    }

    public BrowserSessionDiscovery(GameProcess game)
        : this(
            game,
            BrowserProcesses.Read,
            p => new BrowserMemory(p),
            p => OwnedPorts.Read(p).Select(e => e.Port).ToHashSet(),
            p => p.Validate()
        ) { }

    internal BrowserSessionDiscovery(
        GameProcess game,
        Func<GameProcess, IReadOnlySet<int>, BrowserCandidate[]> enumerate,
        Func<GameProcess, IBrowserMemory> open,
        Func<GameProcess, IReadOnlySet<int>> ports,
        Action<GameProcess> validate
    )
    {
        this.game = game;
        this.enumerate = enumerate;
        this.open = open;
        this.ports = ports;
        this.validate = validate;
    }

    internal static BrowserCandidate? Select(GameProcess game, IEnumerable<BrowserCandidate> candidates)
    {
        var valid = candidates
            .Where(c =>
                c.ParentPid == game.Pid
                && c.Process.StartedTicks >= game.StartedTicks
                && SameInstallation(game.Executable, c.Process.Executable)
            )
            .ToArray();
        var menu = valid.Where(c => c.MainMenu && !c.Subprocess).ToArray();
        if (menu.Length == 1)
            return menu[0];
        if (menu.Length > 1)
            return null;
        var roots = valid.Where(c => !c.Subprocess).ToArray();
        return roots.Length == 1 ? roots[0] : null;
    }

    internal static bool SameInstallation(string gameImage, string browserImage)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(gameImage));
        return directory is not null
            && Path.GetFileName(browserImage).Equals("BlizzardBrowser.exe", StringComparison.OrdinalIgnoreCase)
            && Path.GetFullPath(browserImage)
                .StartsWith(
                    Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase
                );
    }

    public string[] Advance(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        validate(game);
        var listeners = ports(game);
        var next = Select(game, enumerate(game, listeners));
        if (next is null)
        {
            cached.Clear();
            Detail = "No unambiguous Warcraft menu browser; waiting for it to start";
            return [];
        }
        if (browser?.Process != next.Process)
        {
            RetireMemory();
            browser = next;
            cached.Clear();
            exhausted = false;
            scanMilliseconds = 0;
            cached.AddRange(next.CommandLineTokens.Take(16));
            if (cached.Count > 0)
            {
                Detail = "Menu session found in the matching browser's launch URL";
                return cached.ToArray();
            }
        }
        if (exhausted)
            return [];
        try
        {
            memory ??= open(next.Process);
            long remaining = MaximumAttemptedBytes - memory.AttemptedBytes;
            int milliseconds = (int)Math.Ceiling(MaximumActiveMilliseconds - scanMilliseconds);
            if (remaining <= 0 || milliseconds <= 0 || memory.Finished)
            {
                Exhaust();
                return [];
            }
            var watch = Stopwatch.StartNew();
            try
            {
                memory.Slice(
                    (_, bytes) =>
                    {
                        foreach (string value in BrowserSessionUrls.Find(bytes, listeners))
                            if (!cached.Contains(value))
                                cached.Add(value);
                        return cached.Count > 0;
                    },
                    token,
                    Math.Min(8L * 1024 * 1024, remaining),
                    Math.Min(100, milliseconds)
                );
            }
            finally
            {
                scanMilliseconds += watch.Elapsed.TotalMilliseconds;
            }
            validate(game);
            validate(next.Process);
            if (cached.Count > 0)
                Detail = "Menu session found in the matching browser";
            else if (
                memory.Finished
                || memory.AttemptedBytes >= MaximumAttemptedBytes
                || scanMilliseconds >= MaximumActiveMilliseconds
            )
                Exhaust();
            else
                Detail = "Searching the menu browser once (128 MiB maximum; no game-memory sweep)";
            return cached.ToArray();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 5)
        {
            Exhaust(
                "Menu-browser read access denied; no elevation requested. Restart Warcraft or retry detection manually"
            );
            return [];
        }
    }

    void Exhaust(string? detail = null)
    {
        exhausted = true;
        Detail = detail
            ?? "Menu session unavailable within the browser search budget; restart Warcraft or retry detection manually";
        RetireMemory();
    }

    void RetireMemory()
    {
        if (memory is not null)
        {
            retiredBytes += memory.BytesRead;
            retiredAttempts += memory.AttemptedBytes;
            memory.Dispose();
            memory = null;
        }
    }

    public void Reject(string value) => cached.Remove(value);

    public void Dispose()
    {
        cached.Clear();
        RetireMemory();
    }

    sealed class BrowserMemory(GameProcess process) : IBrowserMemory
    {
        readonly ReadOnlyMemory memory = new(process);
        public long BytesRead => memory.BytesRead;
        public long AttemptedBytes => memory.AttemptedBytes;
        public bool Finished => memory.Finished;

        public void Slice(MemoryVisitor visitor, CancellationToken token, long maxBytes, int milliseconds) =>
            memory.Slice(visitor, false, token, maxBytes, milliseconds, privateOnly: true);

        public void Dispose() => memory.Dispose();
    }
}

internal static partial class BrowserProcesses
{
    [GeneratedRegex(@"(?:^|\s)--uid(?:=|\s+)1(?=\s|$)", RegexOptions.CultureInvariant, 50)]
    private static partial Regex MainUidPattern();

    [GeneratedRegex(@"(?:^|\s)--type(?:=|\s+)", RegexOptions.CultureInvariant, 50)]
    private static partial Regex SubprocessTypePattern();

    [GeneratedRegex(@"(?:^|\s)--type=([a-z-]+)(?=\s|$)", RegexOptions.CultureInvariant, 50)]
    private static partial Regex SubprocessKindPattern();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public uint Size,
            Usage,
            Pid;
        public nuint Heap;
        public uint Module,
            Threads,
            Parent;
        public int Priority;
        public uint Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicInformation
    {
        public nint ExitStatus,
            Peb,
            Affinity,
            Priority,
            Pid,
            Parent;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct UnicodeString
    {
        public ushort Length,
            MaximumLength;
        public nint Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32First(SafeFileHandle snapshot, ref Entry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32Next(SafeFileHandle snapshot, ref Entry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessTimes(
        SafeProcessHandle process,
        out long creation,
        out long exit,
        out long kernel,
        out long user
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(
        SafeProcessHandle process,
        uint flags,
        StringBuilder path,
        ref int length
    );

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(
        SafeProcessHandle process,
        int kind,
        nint buffer,
        int length,
        out int required
    );

    public static BrowserCandidate[] Read(GameProcess game, IReadOnlySet<int> ports)
    {
        game.Validate();
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var result = new List<BrowserCandidate>();
        var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
        bool more = Process32First(snapshot, ref entry);
        int examined = 0;
        while (more && examined++ < 65536)
        {
            if (
                entry.Parent == game.Pid
                && entry.Name.Equals("BlizzardBrowser.exe", StringComparison.OrdinalIgnoreCase)
            )
            {
                try
                {
                    var child = GameProcess.Capture((int)entry.Pid, processName: "BlizzardBrowser");
                    if (
                        child.StartedTicks >= game.StartedTicks
                        && BrowserSessionDiscovery.SameInstallation(game.Executable, child.Executable)
                    )
                    {
                        string command = CommandLine(game, child);
                        bool main = MainUidPattern().IsMatch(command);
                        bool subprocess = SubprocessTypePattern().IsMatch(command);
                        result.Add(
                            new(
                                child,
                                game.Pid,
                                main,
                                subprocess,
                                BrowserSessionUrls.Find(Encoding.Unicode.GetBytes(command + "\0"), ports),
                                SubprocessKindPattern().Match(command).Groups[1].Value
                            )
                        );
                    }
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException) { }
                if (result.Count > 8)
                    throw new IOException("Too many Warcraft menu browsers");
            }
            more = Process32Next(snapshot, ref entry);
        }
        game.Validate();
        return result.ToArray();
    }

    static string CommandLine(GameProcess game, GameProcess child)
    {
        using var handle = OpenProcess(0x410, false, child.Pid);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var path = new StringBuilder(32768);
        int capacity = path.Capacity;
        if (
            !GetProcessTimes(handle, out long created, out _, out _, out _)
            || DateTime.FromFileTimeUtc(created).Ticks != child.StartedTicks
            || !QueryFullProcessImageName(handle, 0, path, ref capacity)
            || !path.ToString().Equals(child.Executable, StringComparison.OrdinalIgnoreCase)
        )
            throw new IOException("Menu browser changed");
        int size = Marshal.SizeOf<BasicInformation>();
        nint basic = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(handle, 0, basic, size, out int returned) != 0 || returned < size)
                throw new IOException("Cannot identify menu-browser parent");
            var info = Marshal.PtrToStructure<BasicInformation>(basic);
            if (info.Pid != child.Pid || info.Parent != game.Pid)
                throw new IOException("Menu-browser parent changed");
        }
        finally
        {
            Marshal.FreeHGlobal(basic);
        }
        game.Validate();
        // Class 60 returns text in the caller's buffer; no remote PEB offsets.
        _ = NtQueryInformationProcess(handle, 60, 0, 0, out int required);
        if (required is < 16 or > 65552)
            return "";
        nint buffer = Marshal.AllocHGlobal(required);
        try
        {
            if (NtQueryInformationProcess(handle, 60, buffer, required, out _) != 0)
                return "";
            var text = Marshal.PtrToStructure<UnicodeString>(buffer);
            long offset = text.Buffer.ToInt64() - buffer.ToInt64();
            if (
                text.Length % 2 != 0
                || text.MaximumLength < text.Length
                || offset < 16
                || offset > required
                || text.Length > required - offset
            )
                return "";
            return Marshal.PtrToStringUni(text.Buffer, text.Length / 2) ?? "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
