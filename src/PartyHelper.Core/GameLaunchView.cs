using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace PartyHelper.Core;

// The shipped SDL build truncates long executable paths before choosing its data directory.
// A junction for the whole installation is insufficient: PSAPI resolves that image to its
// long target. Keep the image itself at a short, real path; resources remain directory links.
public sealed class GameLaunchView(string cacheRoot)
{
    private static readonly HashSet<string> RuntimeExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".ini", ".json", ".sf2" };

    public ProcessCommand CommandFor(GameInstallation installation)
    {
        if (!NeedsView(installation)) return installation.Game;
        var source = NormalizeSource(installation.Folder);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant())))[..12].ToLowerInvariant();
        var directory = Path.GetFullPath(Path.Combine(cacheRoot, key));
        var executable = Path.Combine(directory, Path.GetFileName(installation.Game.FileName));
        if (executable.Length >= 128) throw new InvalidOperationException("앱의 게임 실행 경로가 너무 깁니다.");
        if (source.StartsWith(Path.GetFullPath(cacheRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("앱의 임시 실행 폴더 대신 원본 게임 폴더를 선택하세요.");
        return new(executable, directory, installation.Game.Arguments);
    }

    public ProcessCommand Prepare(GameInstallation installation)
    {
        var command = CommandFor(installation);
        if (!NeedsView(installation)) return command;
        Directory.CreateDirectory(cacheRoot);
        RequireRealDirectory(cacheRoot);
        var directory = command.WorkingDirectory;
        var marker = Path.Combine(directory, ".party-helper-view.json");
        if (Directory.Exists(directory))
        {
            RequireRealDirectory(directory);
            if (!File.Exists(marker)) throw new InvalidOperationException("게임 실행 캐시의 소유권을 확인하지 못했습니다.");
            var owner = JsonSerializer.Deserialize<Owner>(File.ReadAllText(marker));
            if (owner is null || !NormalizeSource(owner.Source).Equals(NormalizeSource(installation.Folder), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("게임 실행 캐시가 다른 설치를 가리킵니다.");
        }
        else
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(marker, JsonSerializer.Serialize(new Owner(NormalizeSource(installation.Folder))));
        }
        foreach (var source in Directory.EnumerateFiles(installation.Folder))
        {
            if (!RuntimeExtensions.Contains(Path.GetExtension(source))) continue;
            var destination = Path.Combine(directory, Path.GetFileName(source));
            if (File.Exists(destination))
            {
                if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("게임 실행 캐시에 예상하지 못한 파일 링크가 있습니다.");
                if (SameBytes(source, destination)) continue;
                // Delete only the named file inside this verified, real app-owned cache directory.
                // Removing a hard link never removes the original installation's directory entry.
                File.Delete(destination);
            }
            if (!CreateHardLinkW(destination, source, IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                if (error is not (1 or 17 or 50)) throw new Win32Exception(error);
                File.Copy(source, destination); // Cross-volume/non-NTFS image; original bytes remain unchanged.
            }
        }
        foreach (var source in Directory.EnumerateDirectories(installation.Folder))
        {
            var destination = Path.Combine(directory, Path.GetFileName(source));
            if (Directory.Exists(destination))
            {
                var target = new DirectoryInfo(destination).LinkTarget;
                if (target is null || !Path.GetFullPath(target).Equals(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("게임 자료 연결의 목적지를 확인하지 못했습니다.");
            }
            else CreateJunction(destination, source);
        }
        return command;
    }

    private static bool NeedsView(GameInstallation installation) => installation.ExpectedWindowTitle is not null && installation.Game.FileName.Length >= 128;
    private static string NormalizeSource(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    private static bool SameBytes(string source, string destination)
    {
        if (new FileInfo(source).Length != new FileInfo(destination).Length) return false;
        using var original = File.OpenRead(source); using var copy = File.OpenRead(destination);
        return SHA256.HashData(original).AsSpan().SequenceEqual(SHA256.HashData(copy));
    }
    private static void RequireRealDirectory(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("앱의 게임 실행 캐시가 예상하지 못한 폴더 링크입니다.");
    }
    private static void CreateJunction(string link, string target)
    {
        var print = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (print.StartsWith(@"\\", StringComparison.Ordinal)) throw new InvalidOperationException("긴 네트워크 경로의 게임 실행은 지원하지 않습니다.");
        var substitute = @"\??\" + print;
        var substituteBytes = Encoding.Unicode.GetBytes(substitute);
        var printBytes = Encoding.Unicode.GetBytes(print);
        var data = new byte[16 + substituteBytes.Length + 2 + printBytes.Length + 2];
        BitConverter.TryWriteBytes(data.AsSpan(0), 0xA0000003u);
        BitConverter.TryWriteBytes(data.AsSpan(4), checked((ushort)(data.Length - 8)));
        BitConverter.TryWriteBytes(data.AsSpan(10), checked((ushort)substituteBytes.Length));
        BitConverter.TryWriteBytes(data.AsSpan(12), checked((ushort)(substituteBytes.Length + 2)));
        BitConverter.TryWriteBytes(data.AsSpan(14), checked((ushort)printBytes.Length));
        substituteBytes.CopyTo(data, 16); printBytes.CopyTo(data, 18 + substituteBytes.Length);
        if (!CreateDirectoryW(link, IntPtr.Zero)) throw new Win32Exception();
        try
        {
            using var handle = CreateFileW(link, 0x40000000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid || !DeviceIoControl(handle, 0x000900A4, data, data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception();
        }
        catch
        {
            // Only this call's newly created empty directory may be removed; never recurse.
            try { if (new DirectoryInfo(link).LinkTarget is null) Directory.Delete(link, recursive: false); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
    private sealed record Owner(string Source);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string name, string target, IntPtr security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateDirectoryW(string name, IntPtr security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int size, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
