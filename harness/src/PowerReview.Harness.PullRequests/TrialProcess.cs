using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PowerReview.Harness.PullRequests;

/// <summary>Runs a program on Windows so that everything it starts ends with it. .NET alone can leave a sign-in helper
/// behind that never ends, keeps the folder and holds the output of whoever started us.
/// <para>A program an agent wrote is also shielded, the way browsers contain a page: Windows refuses every change outside
/// one folder, so no files, registry, PATH or startup entries. No window of it ever appears, and it has no clipboard. It can
/// still read what the user can, and use the network. Only AppData\LocalLow and Software\AppDataLow stay open to it, which
/// Windows keeps for such programs.</para></summary>
[SupportedOSPlatform("windows")]
internal sealed class TrialProcess : IDisposable
{
    private readonly SafeFileHandle _job;
    private readonly SafeProcessHandle _process;
    private readonly RegisteredWaitHandle _wait;
    private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public AnonymousPipeServerStream Output { get; }
    public AnonymousPipeServerStream Error { get; }
    public Task Exit => _exit.Task;
    public int ExitCode => GetExitCodeProcess(_process, out var code) ? code : throw new Win32Exception();

    /// <param name="start">Command, arguments, environment and working directory. The rest is ignored.</param>
    /// <param name="shield">The one folder it may write to, with everything already in it. Without one it runs with the user's own rights.</param>
    public TrialProcess(ProcessStartInfo start, string? shield = null)
    {
        // Windows looks for the user's own programs the way it always does.
        string? program = null;
        if (shield != null)
        {
            var name = start.FileName;
            program = Path.IsPathFullyQualified(name) ? name : SearchPath.Find(Path.HasExtension(name) ? [name] : [name + ".exe", name + ".cmd", name + ".bat"])
                ?? throw new FileNotFoundException($"{name} isn't on your PATH.");
            Open(shield, $"D:(A;OICI;FA;;;{User.Value})");
            foreach (var entry in Directory.EnumerateFileSystemEntries(shield, "*", SearchOption.AllDirectories)) Open(entry);
        }

        using var token = shield == null ? null : LowToken();
        _job = CreateJobObjectW(0, null);
        if (_job.IsInvalid) throw new Win32Exception();
        var limits = shield == null ? new ExtendedLimits { Flags = KillOnClose | MayBreakAway }
            : new() { Flags = KillOnClose | DieOnException | JobMemory, JobMemory = unchecked((nuint)(4L << 30)) };
        var screen = shield == null ? 0 : AllScreenLimits;
        if (!SetInformationJobObject(_job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()) ||
            !SetInformationJobObject(_job, 4, ref screen, sizeof(uint))) throw Failed(_job);

        Output = new(PipeDirection.In, HandleInheritability.Inheritable);
        Error = new(PipeDirection.In, HandleInheritability.Inheritable);
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        nint[] pipes = [input.ClientSafePipeHandle.DangerousGetHandle(), Output.ClientSafePipeHandle.DangerousGetHandle(), Error.ClientSafePipeHandle.DangerousGetHandle()];
        nint size = 0, attributes = 0;
        // Only these three handles are inherited, and the job applies from the first instruction.
        var inherited = GCHandle.Alloc(pipes, GCHandleType.Pinned);
        var jobs = GCHandle.Alloc(new[] { _job.DangerousGetHandle() }, GCHandleType.Pinned);
        try
        {
            InitializeProcThreadAttributeList(0, 2, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size) ||
                !UpdateProcThreadAttribute(attributes, 0, HandleList, inherited.AddrOfPinnedObject(), pipes.Length * nint.Size, 0, 0) ||
                !UpdateProcThreadAttribute(attributes, 0, JobList, jobs.AddrOfPinnedObject(), nint.Size, 0, 0)) throw new Win32Exception();
            var startup = new Startup { Size = Marshal.SizeOf<Startup>(), Desktop = shield == null ? null : Backstage.Value, Flags = UseHandles, Input = pipes[0], Output = pipes[1], Error = pipes[2], Attributes = attributes };
            var command = new StringBuilder(Quote(program ?? start.FileName));
            foreach (var argument in start.ArgumentList) command.Append(' ').Append(Quote(argument));
            var environment = string.Concat(start.Environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}={p.Value}\0")) + "\0";
            const uint how = NoWindow | UnicodeEnvironment | ExtendedStartup;
            if (!(token == null ? CreateProcessW(program, command, 0, 0, true, how, environment, start.WorkingDirectory, ref startup, out var created)
                : CreateProcessAsUserW(token, program, command, 0, 0, true, how, environment, start.WorkingDirectory, ref startup, out created)))
            {
                var error = new Win32Exception();
                throw new Win32Exception(error.NativeErrorCode, $"{start.FileName} didn't start: {error.Message}");
            }
            CloseHandle(created.Thread);
            _process = new(created.Process, ownsHandle: true);
        }
        catch { Output.Dispose(); Error.Dispose(); _job.Dispose(); throw; }
        finally
        {
            if (attributes != 0) { DeleteProcThreadAttributeList(attributes); Marshal.FreeHGlobal(attributes); }
            inherited.Free();
            jobs.Free();
        }
        Output.DisposeLocalCopyOfClientHandle();
        Error.DisposeLocalCopyOfClientHandle();
        _wait = ThreadPool.RegisterWaitForSingleObject(new ProcessEnd(_process), (_, _) => _exit.TrySetResult(), null, Timeout.Infinite, true);
    }

    /// <summary>What console programs write in unless they choose otherwise.</summary>
    public static int OemCodePage => GetOEMCP();

    /// <summary>Ends it and everything it started.</summary>
    public void Kill() => TerminateJobObject(_job, 1);

    public void Dispose()
    {
        _wait.Unregister(null);
        _job.Dispose();
        _process.Dispose();
        Output.Dispose();
        Error.Dispose();
    }

    private sealed class ProcessEnd : WaitHandle
    {
        public ProcessEnd(SafeProcessHandle process) => SafeWaitHandle = new(process.DangerousGetHandle(), ownsHandle: false);
    }

    // What an administrator creates can be open to administrators only. These programs no longer count as such, so name the user.
    private static readonly Lazy<string> User = new(() =>
    {
        using var me = WindowsIdentity.GetCurrent();
        return me.User!.Value;
    });
    private static string ForUser => $"O:{User.Value}D:(A;;GA;;;{User.Value})(A;;GA;;;SY)";

    // A desktop nobody sees, open to programs at the lowest level, and away from the user's own window station. A message
    // box can't interrupt the user there, and nothing can empty their clipboard. PowerShell also starts if the desktop we
    // are on ourselves is closed to such programs. It ends with this process.
    private static readonly Lazy<string?> Backstage = new(() =>
    {
        // Windows gives every sign-in one more station, and browsers use it for the same purpose. Leave it as it is.
        nint own = GetProcessWindowStation(), station = With(ForUser, open => CreateWindowStationW(null, 0, AddDesktop | ReadName, new Access(open))), desktop = 0;
        var name = "PowerReviewerChecks-" + Environment.ProcessId;
        // A desktop is always added to the station its maker is on.
        if (station == 0 || !SetProcessWindowStation(station)) return null; // The current desktop has to do.
        try { desktop = With(ForUser + "S:(ML;;NW;;;LW)", open => CreateDesktopW(name, 0, 0, 0, GenericAll, new Access(open))); }
        finally { SetProcessWindowStation(own); }
        var place = new StringBuilder(256);
        return desktop != 0 && GetUserObjectInformationW(station, 2, place, place.Capacity * sizeof(char), out _) ? $"{place}\\{name}" : null;
    });

    // The user's own token without its privileges or administrator rights, at the integrity level of a web page.
    private static SafeAccessTokenHandle LowToken()
    {
        using var self = Process.GetCurrentProcess();
        if (!OpenProcessToken(self.SafeHandle, 0x8B, out var own)) throw new Win32Exception();
        using (own)
        {
            if (!CreateRestrictedToken(own, DisablePrivileges | LimitedUser, 0, 0, 0, 0, 0, 0, out var token)) throw new Win32Exception();
            if (!ConvertStringSidToSidW("S-1-16-4096", out var level)) throw Failed(token);
            try
            {
                var label = new TokenLabel { Sid = level, Attributes = 0x20 };
                if (!SetTokenInformation(token, 25, ref label, Marshal.SizeOf<TokenLabel>() + GetLengthSid(level))) throw Failed(token);
            }
            finally { LocalFree(level); }
            return With(ForUser, open =>
                GetSecurityDescriptorOwner(open, out var user, out _) && SetTokenInformation(token, 4, ref user, nint.Size) &&
                GetSecurityDescriptorDacl(open, out _, out var list, out _) && SetTokenInformation(token, 6, ref list, nint.Size)) ? token : throw Failed(token);
        }
    }

    // To programs at the lowest level, and to whoever the list names on top of what it inherits.
    private static void Open(string path, string list = "")
    {
        var error = With(list + (Directory.Exists(path) ? "S:(ML;OICI;NW;;;LW)" : "S:(ML;;NW;;;LW)"), open =>
            GetSecurityDescriptorSacl(open, out _, out var label, out _) && GetSecurityDescriptorDacl(open, out var listed, out var names, out _)
                ? SetNamedSecurityInfoW(path, 1, listed ? 0x14 : 0x10, 0, 0, names, label) : Marshal.GetLastPInvokeError());
        if (error != 0) throw new Win32Exception(error);
    }

    private static T With<T>(string text, Func<nint, T> use)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(text, 1, out var descriptor, 0)) throw new Win32Exception();
        try { return use(descriptor); }
        finally { LocalFree(descriptor); }
    }

    private static Win32Exception Failed(IDisposable resource)
    {
        var error = new Win32Exception();
        resource.Dispose();
        return error;
    }

    // The rules programs use to split a command line: backslashes only matter in front of a quote.
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0) return argument;
        var text = new StringBuilder("\"");
        for (int i = 0; ; i++)
        {
            int slashes = 0;
            while (i < argument.Length && argument[i] == '\\') { i++; slashes++; }
            if (i == argument.Length) return text.Append('\\', slashes * 2).Append('"').ToString();
            text.Append('\\', argument[i] == '"' ? slashes * 2 + 1 : slashes).Append(argument[i]);
        }
    }

    private const uint KillOnClose = 0x2000, MayBreakAway = 0x800, DieOnException = 0x400, JobMemory = 0x200, AllScreenLimits = 0xFF;
    private const uint GenericAll = 0x10000000, AddDesktop = 8, ReadName = 2;
    private const uint NoWindow = 0x08000000, UnicodeEnvironment = 0x400, ExtendedStartup = 0x00080000, DisablePrivileges = 1, LimitedUser = 4;
    private const int UseHandles = 0x100;
    private const nint HandleList = 0x00020002, JobList = 0x0002000D;

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumSet, MaximumSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong ReadCount, WriteCount, OtherCount, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        public int Size;
        public nint Reserved;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Desktop;
        public nint Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedData, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Created { public nint Process, Thread; public int ProcessId, ThreadId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenLabel { public nint Sid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Access(nint descriptor)
    {
        private readonly int _size = 3 * nint.Size;
        private readonly nint _descriptor = descriptor;
        private readonly int _inherited = 0;
    }

    [DllImport("advapi32", SetLastError = true)] private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32", SetLastError = true)] private static extern bool CreateRestrictedToken(SafeAccessTokenHandle token, uint flags, int disabled, nint disable, int deleted, nint delete, int restricted, nint restrict, out SafeAccessTokenHandle result);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int kind, ref TokenLabel value, int size);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SetTokenInformation(SafeAccessTokenHandle token, int kind, ref nint value, int size);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSidToSidW(string text, out nint sid);
    [DllImport("advapi32")] private static extern int GetLengthSid(nint sid);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, int revision, out nint descriptor, nint size);
    [DllImport("advapi32", SetLastError = true)] private static extern bool GetSecurityDescriptorSacl(nint descriptor, out bool present, out nint acl, out bool defaulted);
    [DllImport("advapi32", SetLastError = true)] private static extern bool GetSecurityDescriptorDacl(nint descriptor, out bool present, out nint acl, out bool defaulted);
    [DllImport("advapi32", SetLastError = true)] private static extern bool GetSecurityDescriptorOwner(nint descriptor, out nint owner, out bool defaulted);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] private static extern int SetNamedSecurityInfoW(string name, int kind, int information, nint owner, nint group, nint dacl, nint sacl);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string? program, StringBuilder command, nint processSecurity, nint threadSecurity, bool inherit, uint flags, string environment, string directory, ref Startup startup, out Created created);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CreateProcessW(string? program, StringBuilder command, nint processSecurity, nint threadSecurity, bool inherit, uint flags, string environment, string directory, ref Startup startup, out Created created);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern SafeFileHandle CreateJobObjectW(nint security, string? name);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits value, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref uint value, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, nint value, nint size, nint previous, nint returned);
    [DllImport("kernel32")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);
    [DllImport("kernel32")] private static extern int GetOEMCP();
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint rights, in Access access);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateWindowStationW(string? name, uint flags, uint rights, in Access access);
    [DllImport("user32", SetLastError = true)] private static extern nint GetProcessWindowStation();
    [DllImport("user32", SetLastError = true)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformationW(nint handle, int kind, StringBuilder text, int size, out int needed);
}
