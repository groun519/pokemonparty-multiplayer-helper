using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PartyHelper.Core;

// The service job kills only its owned tree. A separate game job tracks launcher children
// without killing the game when hosting ends or the helper itself closes.
public sealed class OwnedProcess : IDisposable
{
    private readonly SafeFileHandle job;
    private bool disposed;
    public int InitialProcessId { get; }

    private OwnedProcess(SafeFileHandle job, int processId) { this.job = job; InitialProcessId = processId; }

    public static OwnedProcess Start(ProcessCommand command, bool stopOnDispose, bool visible = true)
    {
        var job = Native.CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        try
        {
            if (stopOnDispose)
            {
                var limits = new JobLimits();
                limits.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (!Native.SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>())) throw new Win32Exception();
            }
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            var line = new StringBuilder(string.Join(" ", new[] { Quote(command.FileName) }.Concat(command.Arguments.Select(Quote))));
            // Suspend before job assignment so even a very short-lived launcher cannot leak children.
            if (!Native.CreateProcessW(command.FileName, line, IntPtr.Zero, IntPtr.Zero, false,
                    0x4u | (stopOnDispose || !visible ? 0x08000000u : 0), IntPtr.Zero, command.WorkingDirectory, ref startup, out var created))
                throw new Win32Exception();
            try
            {
                if (!Native.AssignProcessToJobObject(job, created.Process))
                {
                    var error = Marshal.GetLastWin32Error();
                    Native.TerminateProcess(created.Process, 1);
                    throw new Win32Exception(error);
                }
                if (Native.ResumeThread(created.Thread) == uint.MaxValue)
                {
                    var error = Marshal.GetLastWin32Error();
                    Native.TerminateProcess(created.Process, 1);
                    throw new Win32Exception(error);
                }
                return new OwnedProcess(job, checked((int)created.ProcessId));
            }
            finally { Native.CloseHandle(created.Thread); Native.CloseHandle(created.Process); }
        }
        catch { job.Dispose(); throw; }
    }

    public IReadOnlyList<int> ProcessIds
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var size = 8 + IntPtr.Size * 1024;
            var memory = Marshal.AllocHGlobal(size);
            try
            {
                if (!Native.QueryInformationJobObject(job, 3, memory, size, out _)) throw new Win32Exception();
                var count = Marshal.ReadInt32(memory, 4);
                var ids = new int[count];
                for (var i = 0; i < count; i++) ids[i] = checked((int)Marshal.ReadIntPtr(memory, 8 + i * IntPtr.Size));
                return ids;
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
    }

    public bool Running => !disposed && ProcessIds.Count > 0;

    public async Task WaitForExitAsync(CancellationToken token)
    {
        while (Running) await Task.Delay(150, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    public async Task StopAsync()
    {
        if (disposed) return;
        var processes = new List<Process>();
        try
        {
            foreach (var id in ProcessIds)
                try { processes.Add(Process.GetProcessById(id)); } catch (ArgumentException) { }
            if (Running && !Native.TerminateJobObject(job, 0)) throw new Win32Exception();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Task.WhenAll(processes.Select(process => process.WaitForExitAsync(timeout.Token))).ConfigureAwait(false);
            await WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public void Dispose() { if (disposed) return; disposed = true; job.Dispose(); }

    public static string Quote(string value)
    {
        // Windows CommandLineToArgvW escaping; no cmd.exe or shell interpretation.
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\') { slashes++; continue; }
            if (ch == '"') text.Append('\\', slashes * 2 + 1).Append('"');
            else text.Append('\\', slashes).Append(ch);
            slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }

    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
    {
        public long PerProcessTime, PerJobTime;
        public uint LimitFlags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] private struct JobLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public uint X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public ushort ShowWindow, ReservedCount;
        public IntPtr Reserved2, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct CreatedProcess { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
    private static class Native
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern SafeFileHandle CreateJobObjectW(IntPtr security, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref JobLimits info, int length);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool QueryInformationJobObject(SafeFileHandle job, int type, IntPtr info, int length, out int returned);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool CreateProcessW(string file, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out CreatedProcess process);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool TerminateJobObject(SafeFileHandle job, uint code);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool CloseHandle(IntPtr handle);
    }
}
