using System.IO;
using System.Text.Json;

namespace WPIC.Services;

/// <summary>Сохранённый набор приложений и твиков: «моя стандартная настройка Windows».</summary>
public sealed class SetupProfile
{
    public string Name { get; set; } = "";
    public List<string> Apps { get; set; } = new();
    public List<string> Tweaks { get; set; } = new();
    public DateTime SavedUtc { get; set; }
}

/// <summary>
/// Профили конфигурации: выбранные приложения и твики сохраняются в JSON и
/// восстанавливаются после переустановки Windows или на другой машине.
/// </summary>
public static class ProfileService
{
    /// <summary>Разумный предел: защита от файла, в котором перечислены тысячи записей.</summary>
    private const int MaxEntries = 5000;

    public static string DefaultDirectory => Path.Combine(LogService.DataDirectory, "profiles");

    /// <summary>Фильтр для диалога выбора файла.</summary>
    public static string FileFilter => L10n.T("profile.filter");

    public static string SuggestedFileName() => $"wpic-profile-{DateTime.Now:yyyy-MM-dd}.json";

    public static SetupProfile Capture(IEnumerable<string> appIds, IEnumerable<string> tweakIds, string name) => new()
    {
        Name = name,
        Apps = Normalize(appIds),
        Tweaks = Normalize(tweakIds),
        SavedUtc = DateTime.UtcNow
    };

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
            return profile;
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("profile.error", ex.Message));
            return null;
        }
    }

    /// <summary>Пустые и повторяющиеся идентификаторы отбрасываются, порядок сохраняется.</summary>
    private static List<string> Normalize(IEnumerable<string>? ids) =>
        (ids ?? Enumerable.Empty<string>())
        .Select(id => id?.Trim() ?? "")
        .Where(id => id.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(MaxEntries)
        .ToList();
}
