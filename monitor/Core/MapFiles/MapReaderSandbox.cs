using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LobbyWatch;

// The map folder, app directory and state directory get no new ACLs. Only
// the staged code is readable and executable by this capability-free identity.
internal static class MapReaderSandbox
{
    const string Profile = "LobbyWatch.MapReader.v1";
    const string Executable = "LobbyWatch.MapReader.exe";

    sealed record Installation(string Path, SecurityIdentifier Identity, string Desktop);

    static readonly Lazy<Installation> Worker = new(Prepare);

    static Installation Prepare()
    {
        int hr = CreateAppContainerProfile(
            Profile,
            "LobbyWatch map reader",
            "Offline map metadata and artwork",
            0,
            0,
            out nint sid
        );
        if (hr == unchecked((int)0x800700B7))
            hr = DeriveAppContainerSidFromAppContainerName(Profile, out sid);
        if (hr < 0)
            throw new IOException($"Windows could not create the map reader sandbox (0x{hr:X8}).");
        SecurityIdentifier identity;
        try
        {
            identity = new SecurityIdentifier(sid);
        }
        finally
        {
            FreeSid(sid);
        }

        string source = AppContext.BaseDirectory;
        if (
            !Path.IsPathFullyQualified(source)
            || !Path.IsPathFullyQualified(Path.GetTempPath())
            || Path.GetPathRoot(source)!.StartsWith(@"\\")
            || Path.GetPathRoot(Path.GetTempPath())!.StartsWith(@"\\")
        )
            throw new IOException("The map reader requires local app and temporary folders.");
        var directory = Directory.CreateTempSubdirectory("LobbyWatch-Reader-");
        List<string> files = [Executable];
        // A normal development build is framework-dependent. The packaged worker is one AOT image.
        if (File.Exists(Path.Combine(source, "LobbyWatch.MapReader.runtimeconfig.json")))
            files.AddRange([
                "LobbyWatch.MapReader.dll",
                "LobbyWatch.MapReader.deps.json",
                "LobbyWatch.MapReader.runtimeconfig.json",
                "Wc3.Mpq.dll",
            ]);
        void Cleanup()
        {
            try
            {
                foreach (string name in files)
                    File.Delete(Path.Combine(directory.FullName, name));
                directory.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            acl.AddAccessRule(
                new FileSystemAccessRule(
                    user.User!,
                    FileSystemRights.FullControl,
                    inherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                )
            );
            acl.AddAccessRule(
                new FileSystemAccessRule(
                    identity,
                    FileSystemRights.ReadAndExecute,
                    inherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                )
            );
            directory.SetAccessControl(acl);
            foreach (string name in files)
            {
                string input = Path.Combine(source, name);
                if ((File.GetAttributes(input) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Invalid reader file.");
                using var from = File.OpenRead(input);
                using var to = new FileStream(
                    Path.Combine(directory.FullName, name),
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                );
                from.CopyTo(to);
            }
            // An inherited desktop may deny the restricted token access. Keep
            // the reader off the user's desktop, including during UI checks.
            string desktop = "LobbyWatchReader-" + Guid.NewGuid().ToString("N");
            string owner = user.User!.Value;
            var handle = Task
                .Factory.StartNew(
                    () => CreateReaderDesktop(desktop, owner, identity.Value),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                )
                .GetAwaiter()
                .GetResult();
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                handle.Dispose();
                Cleanup();
            };
            return new(Path.Combine(directory.FullName, Executable), identity, desktop);
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    // CreateDesktop connects the calling thread to the new desktop, so use a
    // dedicated short-lived thread. Never switch desktops or allow the reader
    // to activate this one. GDI+ can create private message windows here.
    static DesktopHandle CreateReaderDesktop(string name, string owner, string reader)
    {
        const uint createWindow = 2;
        string acl = $"D:P(A;;GA;;;{owner})(A;;0xC7;;;{reader})S:(ML;;NW;;;LW)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(acl, 1, out nint descriptor, out _))
            throw new Win32Exception();
        try
        {
            var access = new SecurityAttributes
            {
                Size = Marshal.SizeOf<SecurityAttributes>(),
                Descriptor = descriptor,
            };
            var handle = CreateDesktop(name, 0, 0, 0, createWindow, ref access);
            if (handle.IsInvalid)
                throw new Win32Exception();
            return handle;
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    internal static SafeFileHandle CreateJob()
    {
        const uint killOnClose = 0x2000,
            activeProcess = 8,
            jobTime = 4,
            memory = 0x200;
        var job = CreateJobObject(0, null);
        if (job.IsInvalid)
            throw new Win32Exception();
        var limits = new ExtendedLimits
        {
            Basic = new BasicLimits
            {
                Flags = killOnClose | activeProcess | jobTime | memory,
                ActiveProcesses = 1,
                JobTime = TimeSpan.FromSeconds(8).Ticks,
            },
            JobMemory = 256 * 1024 * 1024,
        };
        if (SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
            return job;
        var error = new Win32Exception();
        job.Dispose();
        throw error;
    }

    internal static SafeProcessHandle Start(
        SafeFileHandle job,
        AnonymousPipeServerStream requests,
        AnonymousPipeServerStream responses
    )
    {
        var worker = Worker.Value;
        const nuint securityCapabilities = 0x20009,
            handleList = 0x20002;
        const uint suspended = 4,
            unicode = 0x400,
            extended = 0x80000,
            belowNormal = 0x4000,
            noWindow = 0x8000000;
        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
        nint attributes = 0,
            sid = 0,
            capabilities = 0,
            handles = 0,
            environment = 0,
            desktop = 0;
        bool initialized = false;
        try
        {
            attributes = Marshal.AllocHGlobal((nint)bytes);
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref bytes))
                throw new Win32Exception();
            initialized = true;
            byte[] identifier = new byte[worker.Identity.BinaryLength];
            worker.Identity.GetBinaryForm(identifier, 0);
            sid = Marshal.AllocHGlobal(identifier.Length);
            Marshal.Copy(identifier, 0, sid, identifier.Length);
            capabilities = Marshal.AllocHGlobal(Marshal.SizeOf<Capabilities>());
            Marshal.StructureToPtr(new Capabilities { Sid = sid }, capabilities, false);
            if (
                !UpdateProcThreadAttribute(
                    attributes,
                    0,
                    securityCapabilities,
                    capabilities,
                    (nuint)Marshal.SizeOf<Capabilities>(),
                    0,
                    0
                )
            )
                throw new Win32Exception();

            nint input = requests.ClientSafePipeHandle.DangerousGetHandle();
            nint output = responses.ClientSafePipeHandle.DangerousGetHandle();
            handles = Marshal.AllocHGlobal(2 * IntPtr.Size);
            Marshal.WriteIntPtr(handles, input);
            Marshal.WriteIntPtr(handles, IntPtr.Size, output);
            if (!UpdateProcThreadAttribute(attributes, 0, handleList, handles, (nuint)(2 * IntPtr.Size), 0, 0))
                throw new Win32Exception();

            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            // Windows rewrites the profile paths when creating the AppContainer.
            // Supply the required entries without inheriting the host environment.
            var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["APPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                ["DOTNET_EnableDiagnostics"] = "0",
                ["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ["PATH"] = Path.Combine(windows, "System32"),
                ["SystemRoot"] = windows,
                ["TEMP"] = Path.GetTempPath(),
                ["TMP"] = Path.GetTempPath(),
                ["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ["WINDIR"] = windows,
            };
            environment = Marshal.StringToHGlobalUni(
                string.Join('\0', variables.Select(v => v.Key + "=" + v.Value)) + "\0"
            );
            desktop = Marshal.StringToHGlobalUni(worker.Desktop);
            var startup = new StartupEx
            {
                Startup = new Startup
                {
                    Size = Marshal.SizeOf<StartupEx>(),
                    Desktop = desktop,
                    Flags = 0x100,
                    Input = input,
                    Output = output,
                    Error = output,
                },
                Attributes = attributes,
            };
            if (
                !CreateProcess(
                    worker.Path,
                    new StringBuilder($"\"{worker.Path}\""),
                    0,
                    0,
                    true,
                    suspended | unicode | extended | noWindow | belowNormal,
                    environment,
                    Path.GetDirectoryName(worker.Path)!,
                    ref startup,
                    out var child
                )
            )
                throw new Win32Exception();
            var process = new SafeProcessHandle(child.Process, true);
            using var thread = new SafeFileHandle(child.Thread, true);
            try
            {
                // No code runs until the job limits and AppContainer are in effect.
                if (!AssignProcessToJobObject(job, process))
                    throw new Win32Exception();
                VerifyToken(process);
                requests.DisposeLocalCopyOfClientHandle();
                responses.DisposeLocalCopyOfClientHandle();
                if (ResumeThread(thread) == uint.MaxValue)
                    throw new Win32Exception();
                return process;
            }
            catch
            {
                TerminateProcess(process, 1);
                process.Dispose();
                throw;
            }
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(sid);
            Marshal.FreeHGlobal(capabilities);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(environment);
            Marshal.FreeHGlobal(desktop);
        }
    }

    static void VerifyToken(SafeProcessHandle process)
    {
        const int tokenQuery = 8,
            isAppContainer = 29,
            tokenCapabilities = 30;
        if (!OpenProcessToken(process, tokenQuery, out var token))
            throw new Win32Exception();
        using (token)
        {
            uint size = (uint)Marshal.SizeOf<TokenGroups>();
            if (
                !GetTokenInformation(token, isAppContainer, out var value, size, out _)
                || value.Count != 1
                || !GetTokenInformation(token, tokenCapabilities, out var groups, size, out _)
                || groups.Count != 0
            )
                throw new IOException("Windows could not confirm the isolated map reader's restrictions.");
        }
    }

    internal static long ShareReadHandle(SafeProcessHandle process, FileStream map)
    {
        if (
            map.CanWrite
            || !map.CanRead
            || !DuplicateHandle(-1, map.SafeFileHandle, process, out nint handle, 0, false, 2)
        )
            throw new IOException("Could not pass the read-only map to the isolated reader.");
        return handle;
    }

    internal static string ExitDetail(SafeProcessHandle process) =>
        WaitForSingleObject(process, 50) == 0 && GetExitCodeProcess(process, out uint code)
            ? $" (exit 0x{code:X8})"
            : "";

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    sealed class DesktopHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseDesktop(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SecurityAttributes
    {
        public int Size;
        public nint Descriptor;
        public int Inherit;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern DesktopHandle CreateDesktop(
        string name,
        nint device,
        nint mode,
        uint flags,
        uint access,
        ref SecurityAttributes attributes
    );

    [DllImport("user32.dll")]
    static extern bool CloseDesktop(nint desktop);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string text,
        uint version,
        out nint descriptor,
        out uint size
    );

    [DllImport("kernel32.dll")]
    static extern nint LocalFree(nint value);

    [StructLayout(LayoutKind.Sequential)]
    struct Capabilities
    {
        public nint Sid,
            Groups;
        public uint Count,
            Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TokenGroups
    {
        public uint Count;
        public nint Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public int Size;
        public nint Reserved,
            Desktop,
            Title;
        public uint X,
            Y,
            XSize,
            YSize,
            XChars,
            YChars,
            Fill,
            Flags;
        public short Show,
            ReservedCount;
        public nint ReservedBytes,
            Input,
            Output,
            Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupEx
    {
        public Startup Startup;
        public nint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo
    {
        public nint Process,
            Thread;
        public uint Pid,
            Tid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits
    {
        public long ProcessTime,
            JobTime;
        public uint Flags;
        public nuint MinWorkingSet,
            MaxWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority,
            Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters
    {
        public ulong ReadOps,
            WriteOps,
            OtherOps,
            ReadBytes,
            WriteBytes,
            OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public nuint ProcessMemory,
            JobMemory,
            PeakProcessMemory,
            PeakJobMemory;
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    static extern int CreateAppContainerProfile(
        string name,
        string display,
        string description,
        nint capabilities,
        uint count,
        out nint sid
    );

    [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
    static extern int DeriveAppContainerSidFromAppContainerName(string name, out nint sid);

    [DllImport("advapi32.dll")]
    static extern nint FreeSid(nint sid);

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(SafeProcessHandle process, int access, out SafeFileHandle token);

    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(
        SafeFileHandle token,
        int kind,
        out TokenGroups value,
        uint size,
        out uint returned
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(
        nint list,
        uint flags,
        nuint attribute,
        nint value,
        nuint size,
        nint previous,
        nint returned
    );

    [DllImport("kernel32.dll")]
    static extern void DeleteProcThreadAttributeList(nint list);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(
        string app,
        StringBuilder command,
        nint processAttributes,
        nint threadAttributes,
        bool inherit,
        uint flags,
        nint environment,
        string directory,
        ref StartupEx startup,
        out ProcessInfo process
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateJobObject(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(SafeProcessHandle process, uint code);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DuplicateHandle(
        nint source,
        SafeFileHandle file,
        SafeProcessHandle target,
        out nint copy,
        uint access,
        bool inherit,
        uint options
    );
}
