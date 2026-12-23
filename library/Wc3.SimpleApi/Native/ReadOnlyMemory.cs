using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Wc3.SimpleApi;

internal delegate bool MemoryVisitor(ulong address, ReadOnlySpan<byte> bytes);

internal sealed class ReadOnlyMemory : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Region
    {
        public nuint Base,
            AllocationBase;
        public uint AllocationProtect;
        public ushort Partition;
        public nuint Size;
        public uint State,
            Protect,
            Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nuint VirtualQueryEx(SafeProcessHandle p, nuint address, out Region info, nuint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(
        SafeProcessHandle p,
        nuint address,
        byte[] buffer,
        nuint length,
        out nuint read
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessTimes(
        SafeProcessHandle p,
        out long creation,
        out long exit,
        out long kernel,
        out long user
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle p, uint flags, StringBuilder path, ref int size);

    readonly SafeProcessHandle handle;
    byte[]? buffer;
    public ulong Cursor { get; private set; }
    public long BytesRead { get; private set; }
    public long AttemptedBytes { get; private set; }
    public int Failures { get; private set; }
    public bool Finished { get; private set; }

    public ReadOnlyMemory(GameProcess game)
    {
        game.Validate();
        handle = OpenProcess(0x410, false, game.Pid); // QUERY_INFORMATION | VM_READ only.
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        var path = new StringBuilder(32768);
        int length = path.Capacity;
        if (
            !GetProcessTimes(handle, out long created, out _, out _, out _)
            || DateTime.FromFileTimeUtc(created).Ticks != game.StartedTicks
            || !QueryFullProcessImageName(handle, 0, path, ref length)
            || !path.ToString().Equals(game.Executable, StringComparison.OrdinalIgnoreCase)
        )
        {
            handle.Dispose();
            throw new IOException("Game changed before memory access");
        }
    }

    public byte[] Read(ulong address, int length)
    {
        if (length is < 1 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(length));
        byte[] bytes = new byte[length];
        AttemptedBytes += length;
        bool ok = ReadProcessMemory(handle, (nuint)address, bytes, (nuint)length, out var read);
        BytesRead += (long)read;
        if (!ok)
            Failures++;
        int received = (int)Math.Min((nuint)length, read);
        return received == length ? bytes : bytes[..received];
    }

    // The scoreboard uses only ordinary data pages. Check the entire field against
    // one committed region. Module globals must belong to the verified game image.
    internal byte[] ReadDataField(ulong address, int length, ulong requiredAllocation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var regionSize = (nuint)Marshal.SizeOf<Region>();
        if (
            !NativeBuildProfile.IsUserPointer(address, length)
            || VirtualQueryEx(handle, (nuint)address, out var region, regionSize) != regionSize
            || region.State != 0x1000
            || region.Protect is not (2 or 4 or 8)
            || address < (ulong)region.Base
            || address - (ulong)region.Base >= (ulong)region.Size
            || (ulong)length > (ulong)region.Size - (address - (ulong)region.Base)
            || requiredAllocation != 0
                && (region.AllocationBase != requiredAllocation || region.Type is not (0x40000 or 0x1000000))
        )
            return [];
        token.ThrowIfCancellationRequested();
        int failures = Failures;
        var data = Read(address, length);
        return failures == Failures && data.Length == length ? data : [];
    }

    public void Slice(
        MemoryVisitor visit,
        bool writableOnly,
        CancellationToken token,
        long maxBytes = 128L * 1024 * 1024,
        int milliseconds = 200,
        bool privateOnly = false
    )
    {
        if (maxBytes < 1 || milliseconds < 1)
            return;
        buffer ??= new byte[1024 * 1024];
        var timer = Stopwatch.StartNew();
        long attempted = 0;
        while (!Finished && attempted < maxBytes && timer.ElapsedMilliseconds < milliseconds)
        {
            token.ThrowIfCancellationRequested();
            if (VirtualQueryEx(handle, (nuint)Cursor, out var region, (nuint)Marshal.SizeOf<Region>()) == 0)
            {
                Finished = true;
                break;
            }
            ulong begin = (ulong)region.Base,
                size = (ulong)region.Size;
            if (size == 0 || begin > ulong.MaxValue - size || begin + size <= Cursor)
            {
                Finished = true;
                break;
            }
            ulong end = begin + size;
            uint protection = region.Protect & 255;
            bool readable = writableOnly
                ? protection is 4 or 8 or 64 or 128
                : protection is 2 or 4 or 8 or 32 or 64 or 128;
            if (
                region.State != 0x1000
                || (region.Protect & 0x100) != 0
                || !readable
                || (privateOnly && region.Type != 0x20000)
            )
            {
                Cursor = end;
                continue;
            }
            ulong position = Math.Max(Cursor, begin);
            int length = (int)Math.Min((ulong)Math.Min(buffer.Length, maxBytes - attempted), end - position);
            if (length < 1)
                break;
            AttemptedBytes += length;
            bool ok = ReadProcessMemory(handle, (nuint)position, buffer, (nuint)length, out var count);
            int got = (int)Math.Min((nuint)length, count);
            attempted += length;
            BytesRead += got;
            if (!ok)
                Failures++;
            Cursor = position + (ulong)(ok && length > 1024 && position + (ulong)length < end ? length - 1024 : length);
            if (got > 0 && visit(position, buffer.AsSpan(0, got)))
                break;
        }
    }

    public void Dispose() => handle.Dispose();
}
