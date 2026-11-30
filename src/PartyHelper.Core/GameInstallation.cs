using System.Text.Json;

namespace PartyHelper.Core;

public sealed record ProcessCommand(string FileName, string WorkingDirectory, IReadOnlyList<string> Arguments);

public sealed record GameInstallation(string Folder, ProcessCommand Game, ProcessCommand Server, int Port, string? ExpectedWindowTitle = null)
{
    public static GameInstallation Inspect(string folder)
    {
        var root = Path.GetFullPath(folder);
        if (!Directory.Exists(root)) throw new InvalidOperationException("게임 폴더를 찾을 수 없습니다.");
        var gamePath = Path.Combine(root, "Game.exe");
        var serverFolder = Path.Combine(root, "Server-Windows");
        var serverPath = Path.Combine(serverFolder, "Server.rb");
        var rubyPath = Path.Combine(serverFolder, "ruby", "bin", "ruby.exe");
        var configPath = Path.Combine(serverFolder, "config.ini");
        if (!File.Exists(gamePath)) throw new InvalidOperationException("이 폴더에서 Game.exe를 찾지 못했습니다.");
        foreach (var required in new[] { "Game.ini", "mkxp.json", "x64-msvcrt-ruby310.dll", "zlib1.dll", Path.Combine("Data", "Scripts.rxdata") })
            if (!File.Exists(Path.Combine(root, required))) throw new InvalidOperationException("게임 파일이 일부 없습니다. 원본 압축파일을 모두 풀어주세요.");
        if (!File.Exists(serverPath) || !File.Exists(rubyPath) || !File.Exists(configPath))
            throw new InvalidOperationException("Server-Windows 폴더의 원본 서버를 찾지 못했습니다.");
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadLines(configPath))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#') || line.StartsWith('[')) continue;
            var split = line.IndexOf('=');
            if (split > 0) values[line[..split].Trim()] = line[(split + 1)..].Trim();
        }
        if (!values.TryGetValue("port", out var portText) || !int.TryParse(portText, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException("서버의 UDP 포트 설정을 확인하지 못했습니다.");
        if (values.GetValueOrDefault("use_tcp")?.Equals("false", StringComparison.OrdinalIgnoreCase) != true)
            throw new InvalidOperationException("이 버전은 원본 UDP 서버 설정을 지원합니다.");
        if (values.GetValueOrDefault("host") != "0.0.0.0")
            throw new InvalidOperationException("서버의 LAN 수신 설정을 확인하지 못했습니다.");
        var titleLine = File.ReadLines(Path.Combine(root, "Game.ini")).FirstOrDefault(line => line.TrimStart().StartsWith("Title=", StringComparison.OrdinalIgnoreCase));
        var title = titleLine?[(titleLine.IndexOf('=') + 1)..].Trim();
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException("원본 Game.ini의 실행 제목을 확인하지 못했습니다.");
        using var launchConfig = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mkxp.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (launchConfig.RootElement.TryGetProperty("windowTitle", out var windowTitle) && windowTitle.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(windowTitle.GetString())) title = windowTitle.GetString();
        return new(root, new(gamePath, root, []), new(rubyPath, serverFolder, [serverPath]), port, title);
    }
}
