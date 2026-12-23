using System.Runtime.InteropServices;
using Wc3.SimpleApi;

namespace LobbyWatch.Replays;

public sealed record ActiveRecording(RecordingSetup Setup, DateTimeOffset Created);

/// <summary>Samples only the named temporary recordings. Each instance follows one connection and game phase.</summary>
public sealed class ActiveRecordingReader
{
    readonly Dictionary<string, (string Identity, long Size)> previous = new(StringComparer.OrdinalIgnoreCase);
    readonly string root;
    readonly Func<string, GameProcess, bool> usedBy;

    public ActiveRecordingReader()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Warcraft III"), UsedBy)
    { }

    internal ActiveRecordingReader(string root, Func<string, GameProcess, bool> usedBy)
    {
        this.root = root;
        this.usedBy = usedBy;
    }

    public ActiveRecording? Poll(GameProcess game)
    {
        try
        {
            List<string> paths = [Path.Combine(root, "Replays", "TempReplay.w3g")];
            string accounts = Path.Combine(root, "BattleNet");
            if (Directory.Exists(accounts))
            {
                var folders = Directory.EnumerateDirectories(accounts).Take(65).ToArray();
                if (folders.Length > 64)
                    return null;
                paths.AddRange(folders.Select(f => Path.Combine(f, "Replays", "TempReplay.w3g")));
            }
            ActiveRecording? found = null;
            foreach (string path in paths)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        previous.Remove(path);
                        continue;
                    }
                    using var file = Open(path);
                    var stamp = Fingerprints.Stamp(file);
                    var old = previous.GetValueOrDefault(path);
                    previous[path] = (stamp.Identity, stamp.Length);
                    if (old.Identity != stamp.Identity || stamp.Length <= old.Size || stamp.Length < 80)
                        continue;
                    if (!usedBy(path, game))
                        continue;
                    var setup = ReplayInspector.ReadRecordingSetup(file);
                    using var current = Open(path);
                    if (
                        setup == null
                        || Fingerprints.Stamp(current).Identity != stamp.Identity
                        || current.Length < stamp.Length
                    )
                        continue;
                    if (found != null)
                        return null;
                    found = new(setup, File.GetCreationTimeUtc(file.SafeFileHandle));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    previous.Remove(path);
                }
            }
            return found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static FileStream Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            Fingerprints.CheckExactPath(stream);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    // Windows Restart Manager identifies holders of one named file by PID and process start time.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo
    {
        public int Pid;
        public System.Runtime.InteropServices.ComTypes.FILETIME Started;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string App;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string Service;
        public uint Type,
            Status,
            Session;
        public int Restartable;
    }

    [DllImport("rstrtmgr.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(
        uint handle,
        uint files,
        string[] names,
        uint apps,
        nint processes,
        uint services,
        nint serviceNames
    );

    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(
        uint handle,
        out uint needed,
        ref uint count,
        [Out] ProcessInfo[] info,
        out uint reasons
    );

    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint handle);

    internal static bool UsedBy(string path, GameProcess game)
    {
        var key = new System.Text.StringBuilder(33);
        if (RmStartSession(out uint session, 0, key) != 0)
            return false;
        try
        {
            if (RmRegisterResources(session, 1, [path], 0, 0, 0, 0) != 0)
                return false;
            var holders = new ProcessInfo[16];
            uint count = (uint)holders.Length;
            if (RmGetList(session, out _, ref count, holders, out _) != 0)
                return false;
            long started = new DateTime(game.StartedTicks, DateTimeKind.Utc).ToFileTimeUtc();
            return holders
                .Take((int)count)
                .Any(p =>
                    p.Pid == game.Pid
                    && ((long)p.Started.dwHighDateTime << 32 | (uint)p.Started.dwLowDateTime) == started
                );
        }
        finally
        {
            RmEndSession(session);
        }
    }

    [DllImport("rstrtmgr.dll", EntryPoint = "RmStartSession", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint handle, uint flags, System.Text.StringBuilder key);
}
