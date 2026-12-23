using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace Wc3.SimpleApi;

public sealed record GameProcess(int Pid, long StartedTicks, string Executable, string Version)
{
    public static GameProcess Capture(
        int pid,
        long startedTicks = 0,
        string executable = "",
        string processName = "Warcraft III"
    )
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Windows x64 is required");
        using var process = Process.GetProcessById(pid);
        string image = process.MainModule?.FileName ?? throw new IOException("Cannot identify game executable");
        long start = process.StartTime.ToUniversalTime().Ticks;
        if (
            process.HasExited
            || (startedTicks != 0 && start != startedTicks)
            || (
                executable.Length > 0
                    ? !image.Equals(executable, StringComparison.OrdinalIgnoreCase)
                    : !Path.GetFileNameWithoutExtension(image).Equals(processName, StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new GameProcessChangedException();
        return new(pid, start, image, process.MainModule!.FileVersionInfo.FileVersion ?? "");
    }

    public void Validate()
    {
        try
        {
            using var process = Process.GetProcessById(Pid);
            if (
                process.HasExited
                || process.StartTime.ToUniversalTime().Ticks != StartedTicks
                || !string.Equals(process.MainModule?.FileName, Executable, StringComparison.OrdinalIgnoreCase)
            )
                throw new GameProcessChangedException();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            throw new GameProcessChangedException();
        }
    }
}

internal static class OwnedPorts
{
    const int OwnerPidListeners = 3; // TCP_TABLE_OWNER_PID_LISTENER (IPv4 and IPv6).

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(nint table, ref int size, bool order, int family, int kind, uint reserved);

    public static IPEndPoint[] Read(GameProcess game)
    {
        game.Validate();
        var result = new List<IPEndPoint>();
        foreach (int family in new[] { 2, 23 })
        {
            int size = 0;
            uint error = GetExtendedTcpTable(0, ref size, false, family, OwnerPidListeners, 0);
            if (error != 122 && error != 0)
                throw new Win32Exception((int)error);
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (size is < 4 or > 16 * 1024 * 1024)
                    throw new IOException("Unexpected TCP table size");
                int allocated = size;
                nint buffer = Marshal.AllocHGlobal(allocated);
                try
                {
                    error = GetExtendedTcpTable(buffer, ref size, false, family, OwnerPidListeners, 0);
                    if (error == 122)
                        continue;
                    if (error != 0)
                        throw new Win32Exception((int)error);
                    int count = Marshal.ReadInt32(buffer),
                        stride = family == 2 ? 24 : 56;
                    if (count < 0 || count > (allocated - 4) / stride)
                        throw new IOException("Invalid TCP table");
                    for (int i = 0; i < count; i++)
                    {
                        nint row = buffer + 4 + i * stride;
                        if (
                            Marshal.ReadInt32(row, family == 2 ? 20 : 52) != game.Pid
                            || Marshal.ReadInt32(row, family == 2 ? 0 : 48) != 2
                        )
                            continue;
                        byte[] address = new byte[family == 2 ? 4 : 16];
                        Marshal.Copy(row + (family == 2 ? 4 : 0), address, 0, address.Length);
                        var ip = new IPAddress(address);
                        if (!IPAddress.IsLoopback(ip))
                            continue;
                        int portOffset = family == 2 ? 8 : 20;
                        int port = (Marshal.ReadByte(row, portOffset) << 8) | Marshal.ReadByte(row, portOffset + 1);
                        if (port > 0)
                            result.Add(new(ip, port));
                    }
                    break;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            if (error != 0)
                throw new IOException("TCP table kept changing");
        }
        game.Validate();
        return result.Distinct().Take(8).ToArray();
    }
}
