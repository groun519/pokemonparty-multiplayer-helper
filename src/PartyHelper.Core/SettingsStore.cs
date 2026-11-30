using System.Text.Json;

namespace PartyHelper.Core;

public sealed record AppSettings(string? GameFolder = null, bool LogsOpen = false);

public sealed class SettingsStore(string directory)
{
    private readonly string file = Path.Combine(directory, "settings.json");
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PokemonPartyHelper");

    public AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) ?? new(); }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(directory);
        var pending = file + ".pending";
        File.WriteAllText(pending, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(pending, file, true);
    }
}
