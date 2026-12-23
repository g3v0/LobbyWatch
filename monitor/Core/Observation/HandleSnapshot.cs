using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace LobbyWatch;

// These native handle-table structures are confined to this adapter. Unsupported
// Windows layouts produce an explicit failure, never an empty successful result.
public static class HandleSnapshot
{
    const uint QueryInformation = 0x400,
        Duplicate = 0x40;
    const int InformationClass = 51;

    [StructLayout(LayoutKind.Sequential)]
    struct Entry
    {
        public nint Handle;
        public nuint HandleCount,
            PointerCount;
        public uint Access,
            TypeIndex,
            Attributes,
            Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileTime
    {
        public uint Low,
            High;
        public long Value => ((long)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessTimes(
        nint process,
        out FileTime created,
        out FileTime exited,
        out FileTime kernel,
        out FileTime user
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeProcess(nint process, out uint code);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(nint process, uint flags, StringBuilder path, ref uint size);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(nint process, int infoClass, nint buffer, int length, out int returned);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DuplicateHandle(
        nint sourceProcess,
        nint source,
        nint targetProcess,
        out nint target,
        uint access,
        bool inherit,
        uint flags
    );

    [DllImport("kernel32.dll")]
    static extern uint GetFileType(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(nint file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateFile(
        string name,
        uint access,
        uint share,
        nint attributes,
        uint disposition,
        uint flags,
        nint template
    );

    static string Normalize(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
            return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    static string ResolveRoot(string root)
    {
        nint directory = CreateFile(Path.GetFullPath(root), 0, 7, 0, 3, 0x02000000, 0);
        if (directory == -1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Map folder is unavailable");
        try
        {
            var buffer = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandle(directory, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity)
                throw new Win32Exception();
            return Normalize(buffer.ToString());
        }
        finally
        {
            CloseHandle(directory);
        }
    }

    static List<Entry> Enumerate(nint process)
    {
        int size = 32768;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (size > 16 * 1024 * 1024 || size < 16)
                throw new InvalidDataException("Unexpected handle table size");
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt64(buffer, 0);
                int status = NtQueryInformationProcess(process, InformationClass, buffer, size, out int needed);
                if (status == unchecked((int)0xc0000004))
                {
                    size = Math.Max(size * 2, needed);
                    continue;
                }
                if (status < 0)
                    throw new InvalidOperationException($"Handle query failed: 0x{status:x8}");
                long count = Marshal.ReadInt64(buffer);
                int entrySize = Marshal.SizeOf<Entry>();
                if (count < 0 || count > (size - 16) / entrySize)
                    throw new InvalidDataException("Unsupported handle table layout");
                var result = new List<Entry>((int)count);
                for (int i = 0; i < count; i++)
                    result.Add(Marshal.PtrToStructure<Entry>(buffer + 16 + i * entrySize));
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        throw new IOException("Handle table kept changing");
    }

    static uint FileTypeIndex()
    {
        using var file = File.Open(
            Environment.ProcessPath!,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete
        );
        nint value = file.SafeFileHandle.DangerousGetHandle();
        return Enumerate(GetCurrentProcess()).Single(e => e.Handle == value).TypeIndex;
    }

    public static ProbeResult Capture(ProbeRequest request)
    {
        nint target = OpenProcess(QueryInformation | Duplicate, false, request.Pid);
        if (target == 0)
        {
            int code = Marshal.GetLastWin32Error();
            return new(request.Pid, request.StartedTicks, false, new Win32Exception(code).Message, code, []);
        }
        try
        {
            if (!GetExitCodeProcess(target, out uint exit) || exit != 259)
                throw new IOException("Game process has exited");
            if (request.Executable.Length > 0 || request.ProcessName.Length > 0)
            {
                var image = new StringBuilder(32768);
                uint size = (uint)image.Capacity;
                if (!QueryFullProcessImageName(target, 0, image, ref size))
                    throw new Win32Exception();
                if (
                    request.Executable.Length > 0
                    && !string.Equals(image.ToString(), request.Executable, StringComparison.OrdinalIgnoreCase)
                )
                    throw new IOException("Executable does not match the configured game");
                if (
                    request.ProcessName.Length > 0
                    && !string.Equals(
                        Path.GetFileNameWithoutExtension(image.ToString()),
                        request.ProcessName,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    throw new IOException("Process does not match the selected game");
            }
            if (!GetProcessTimes(target, out var created, out _, out _, out _))
                throw new Win32Exception();
            long actualTicks = DateTime.FromFileTimeUtc(created.Value).Ticks;
            if (request.StartedTicks != 0 && request.StartedTicks != actualTicks)
                throw new IOException("Game process was replaced");
            uint fileIndex = FileTypeIndex();
            string root = ResolveRoot(request.Root);
            var paths = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var identities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int unresolved = 0;
            var buffer = new StringBuilder(32768);
            foreach (var entry in Enumerate(target).Where(e => e.TypeIndex == fileIndex))
            {
                if (!DuplicateHandle(target, entry.Handle, GetCurrentProcess(), out nint local, 0, false, 2))
                {
                    if (Marshal.GetLastWin32Error() != 6)
                        unresolved++; // Only an invalid/closed handle is an expected race.
                    continue;
                }
                try
                {
                    if (GetFileType(local) != 1)
                        continue; // Disk files only; pipes are never queried.
                    buffer.Clear();
                    uint length = GetFinalPathNameByHandle(local, buffer, (uint)buffer.Capacity, 0);
                    if (length == 0 || length >= buffer.Capacity)
                    {
                        unresolved++;
                        continue;
                    }
                    string path = Normalize(buffer.ToString());
                    if (!PathPolicy.IsMap(path) || !PathPolicy.IsWithin(path, root))
                        continue;
                    paths[path] = paths.GetValueOrDefault(path) + 1;
                    string identity = Fingerprints.Identity(local);
                    if (identities.TryGetValue(path, out string? oldIdentity) && oldIdentity != identity)
                        unresolved++;
                    identities[path] = identity;
                }
                finally
                {
                    CloseHandle(local);
                } // Never close source handles or read through a duplicate.
            }
            if (!GetExitCodeProcess(target, out exit) || exit != 259)
                throw new IOException("Game process exited during observation");
            return new(
                request.Pid,
                actualTicks,
                unresolved == 0,
                unresolved > 0 ? $"Could not resolve {unresolved} disk handle(s)" : null,
                0,
                paths.Select(p => new OpenMap(p.Key, p.Value, identities[p.Key])).ToList()
            );
        }
        catch (Exception e)
        {
            return new(
                request.Pid,
                request.StartedTicks,
                false,
                e.Message,
                e is Win32Exception w ? w.NativeErrorCode : -1,
                []
            );
        }
        finally
        {
            CloseHandle(target);
        }
    }
}
