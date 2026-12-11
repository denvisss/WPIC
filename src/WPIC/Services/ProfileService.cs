using System.IO;
using System.Text.Json;

namespace WPIC.Services;

/// <summary>Сохранённый набор приложений, твиков и удаляемых встроенных приложений.</summary>
public sealed class SetupProfile
{
    public string Name { get; set; } = "";
    public List<string> Apps { get; set; } = new();
    public List<string> Tweaks { get; set; } = new();

    /// <summary>
    /// Пакеты встроенных приложений, отмеченные к удалению. Именно этот раздел
    /// самый рутинный при настройке новой машины, поэтому он тоже входит в профиль.
    /// </summary>
    public List<string> Bloat { get; set; } = new();

    public DateTime SavedUtc { get; set; }
}

/// <summary>
/// Профили конфигурации: выбранные приложения, твики и встроенные приложения
/// сохраняются в JSON и восстанавливаются после переустановки Windows или на другой машине.
/// </summary>
public static class ProfileService
{
    /// <summary>Разумный предел: защита от файла, в котором перечислены тысячи записей.</summary>
    private const int MaxEntries = 5000;

    public static string DefaultDirectory => Path.Combine(LogService.DataDirectory, "profiles");

    /// <summary>Фильтр для диалога выбора файла.</summary>
    public static string FileFilter => L10n.T("profile.filter");

    public static string SuggestedFileName() => $"wpic-profile-{DateTime.Now:yyyy-MM-dd}.json";

    public static SetupProfile Capture(
        IEnumerable<string> appIds, IEnumerable<string> tweakIds, IEnumerable<string> bloatIds, string name) => new()
    {
        Name = name,
        Apps = Normalize(appIds),
        Tweaks = Normalize(tweakIds),
        Bloat = Normalize(bloatIds),
        SavedUtc = DateTime.UtcNow
    };

    /// <summary>Профиль без раздела встроенных приложений (совместимость с прежним вызовом).</summary>
    public static SetupProfile Capture(
        IEnumerable<string> appIds, IEnumerable<string> tweakIds, string name) =>
        Capture(appIds, tweakIds, Enumerable.Empty<string>(), name);

    public static void Save(string path, SetupProfile profile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Через временный файл: падение посреди записи не испортит существующий профиль.
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(profile, Json.Options));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Читает профиль. null — файл повреждён или не похож на профиль.</summary>
    public static SetupProfile? Load(string path)
    {
        try
        {
            var profile = JsonSerializer.Deserialize<SetupProfile>(File.ReadAllText(path), Json.Options);
            if (profile == null) return null;
            profile.Apps = Normalize(profile.Apps);
            profile.Tweaks = Normalize(profile.Tweaks);
            profile.Bloat = Normalize(profile.Bloat);
            return profile;
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("profile.error", ex.Message));
            return null;
        }
    }

    /// <summary>
    /// Профиль в формате winget configuration (configuration.dsc.yaml).
    /// Нужен, чтобы набор приложений можно было применить не только этим приложением:
    /// формат понимает `winget configure`.
    /// </summary>
    public static string ToWingetConfiguration(SetupProfile profile, Func<string, string?> wingetIdOf)
    {
        var lines = new List<string>
        {
            "# Создано Windows Post-Install Client",
            $"# Профиль: {profile.Name}",
            "properties:",
            "  configurationVersion: 0.2.0",
            "  resources:"
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var appId in profile.Apps)
        {
            var wingetId = wingetIdOf(appId);
            if (string.IsNullOrWhiteSpace(wingetId) || !seen.Add(wingetId)) continue;
            lines.Add("    - resource: Microsoft.WinGet.DSC/WinGetPackage");
            lines.Add("      id: " + Y(wingetId));
            lines.Add("      settings:");
            lines.Add("        id: " + Y(wingetId));
            lines.Add("        source: winget");
        }

        if (lines[^1] == "  resources:")
        {
            lines.RemoveAt(lines.Count - 1);
            lines.Add("  resources: []");
        }
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>Строка YAML в кавычках: идентификаторы содержат точки и плюсы.</summary>
    private static string Y(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Пустые и повторяющиеся идентификаторы отбрасываются, порядок сохраняется.</summary>
    private static List<string> Normalize(IEnumerable<string>? ids) =>
        (ids ?? Enumerable.Empty<string>())
        .Select(id => id?.Trim() ?? "")
        .Where(id => id.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(MaxEntries)
        .ToList();
}
