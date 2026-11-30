using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using PartyHelper.Core;

internal static class StartupDiagnostic
{
    internal static (uint Returned, string Path) ImagePath(int id, int capacity)
    {
        using var process = Process.GetProcessById(id);
        var path = new StringBuilder(capacity);
        var returned = GetModuleFileNameExW(process.SafeHandle, IntPtr.Zero, path, (uint)capacity);
        if (returned == 0) throw new Win32Exception();
        return (returned, path.ToString());
    }
    public static async Task RunAsync(string folder, string output)
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("The diagnostic expects a 64-bit process.");
        if (!Path.GetFullPath(ReadDirectory(Environment.ProcessId)).TrimEnd('\\').Equals(Environment.CurrentDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new PlatformNotSupportedException("The current Windows process-parameter layout was not verified.");
        var game = GameInstallation.Inspect(folder);
        Directory.CreateDirectory(output);
        var start = new ProcessStartInfo(game.Game.FileName) {
            WorkingDirectory = game.Game.WorkingDirectory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = new Process { StartInfo = start };
        var messages = new List<string>();
        var sync = new object();
        void RecordLine(string? line)
        {
            if (line is null || !(line.Contains("Game.ini", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("No script file", StringComparison.OrdinalIgnoreCase) || line.Contains("initializing", StringComparison.OrdinalIgnoreCase))) return;
            lock (sync) { if (messages.Count < 30) messages.Add(line); }
        }
        process.OutputDataReceived += (_, e) => RecordLine(e.Data);
        process.ErrorDataReceived += (_, e) => RecordLine(e.Data);
        process.Start(); process.BeginOutputReadLine(); process.BeginErrorReadLine();
        Console.WriteLine($"OWN_GAME_DIAGNOSTIC_PID={process.Id}");
        var samples = new List<object>();
        var watch = Stopwatch.StartNew();
        try
        {
            while (!process.HasExited && watch.Elapsed < TimeSpan.FromSeconds(50))
            {
                process.Refresh();
                var sample = new { seconds = Math.Round(watch.Elapsed.TotalSeconds, 1), pid = process.Id,
                    actualDirectory = ReadDirectory(process.Id), configuredDirectory = start.WorkingDirectory,
                    windowTitle = process.MainWindowTitle, hasWindow = process.MainWindowHandle != IntPtr.Zero };
                samples.Add(sample);
                string[] observed; lock (sync) observed = messages.ToArray();
                File.WriteAllText(Path.Combine(output, "samples.json"), JsonSerializer.Serialize(new { samples, messages = observed }, new JsonSerializerOptions { WriteIndented = true }));
                if (samples.Count == 1 || samples.Count == 4) Console.WriteLine(JsonSerializer.Serialize(sample));
                await Task.Delay(1000);
            }
        }
        finally
        {
            var forced = !process.HasExited;
            if (forced) process.Kill(entireProcessTree: true); // This diagnostic owns this newly started game only.
            await process.WaitForExitAsync();
            File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { pid = process.Id, forcedCleanup = forced, exitCode = process.ExitCode, sourceModified = false }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static string ReadDirectory(int id)
    {
        using var process = Process.GetProcessById(id);
        var status = NtQueryInformationProcess(process.SafeHandle, 0, out var basic, Marshal.SizeOf<BasicInfo>(), out _);
        if (status != 0) throw new Win32Exception($"NtQueryInformationProcess: 0x{status:x}");
        var parameters = ReadPointer(process.SafeHandle, basic.Peb + 0x20);
        var header = Read(process.SafeHandle, parameters + 0x38, 16);
        var length = BitConverter.ToUInt16(header);
        if (length == 0 || length > 32768 || length % 2 != 0) throw new InvalidDataException("Invalid current-directory metadata.");
        var buffer = new IntPtr(BitConverter.ToInt64(header, 8));
        return Encoding.Unicode.GetString(Read(process.SafeHandle, buffer, length));
    }

    private static IntPtr ReadPointer(SafeProcessHandle process, IntPtr address) => new(BitConverter.ToInt64(Read(process, address, 8)));
    private static byte[] Read(SafeProcessHandle process, IntPtr address, int size)
    {
        var result = new byte[size];
        if (!ReadProcessMemory(process, address, result, result.Length, out var read) || read.ToInt64() != size) throw new Win32Exception();
        return result;
    }
    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo { public IntPtr Reserved, Peb, Reserved2, Reserved3, Id, Reserved4; }
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(SafeProcessHandle process, int type, out BasicInfo info, int size, out int returned);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetModuleFileNameExW(SafeProcessHandle process, IntPtr module, StringBuilder name, uint capacity);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ReadProcessMemory(SafeProcessHandle process, IntPtr address, byte[] buffer, int size, out IntPtr read);
}
