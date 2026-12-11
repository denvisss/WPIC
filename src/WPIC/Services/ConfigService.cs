using System.IO;
using System.Text.Json;
using WPIC.Models;

namespace WPIC.Services;

/// <summary>Загрузка декларативных конфигов (приложения, твики) из папки configs рядом с exe.</summary>
public static class ConfigService
{
    /// <summary>Версия формата каталога встроенных приложений, которую понимает эта сборка.</summary>
    public const int CatalogFormatVersion = 2;

    public static string ConfigDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "configs");

    public static async Task<AppCatalog> LoadAppsAsync() => await LoadAsync<AppCatalog>("apps.json");

    public static async Task<TweakCatalog> LoadTweaksAsync() => await LoadAsync<TweakCatalog>("tweaks.json");

    /// <summary>
    /// Каталог встроенных приложений. Файл рядом с exe главнее встроенного — его правят
    /// без пересборки. Но каталог прошлых версий (без описаний и новых уровней) не должен
    /// затирать более полный встроенный: после обновления программы пользователь иначе
    /// увидел бы старый список без пояснений.
    /// </summary>
    public static BloatCatalog LoadBloat()
    {
        var path = Path.Combine(ConfigDirectory, "bloat.json");
        if (File.Exists(path))
        {
            try
            {
                var file = JsonSerializer.Deserialize<BloatCatalog>(File.ReadAllText(path), Json.Options);
                if (file is { Apps.Count: > 0 })
                {
                    if (file.Version >= CatalogFormatVersion) return file;

                    var embedded = LoadEmbedded<BloatCatalog>("bloat.json");
                    if (embedded.Version > file.Version)
                    {
                        LogService.Log(L10n.T("config.log.outdated", "bloat.json", file.Version, embedded.Version));
                        return embedded;
                    }
                    return file;
                }
            }
            catch (Exception ex)
            {
                LogService.Log(L10n.T("config.log.parseError", path, ex.Message));
            }
        }
        else
        {
            LogService.Log(L10n.T("config.log.notFound", path));
        }
        return LoadEmbedded<BloatCatalog>("bloat.json");
    }

    /// <summary>Синхронная загрузка каталога приложений (для проверок целостности).</summary>
    public static AppCatalog LoadApps() => Load<AppCatalog>("apps.json");

    /// <summary>Синхронная загрузка каталога твиков (для проверок целостности).</summary>
    public static TweakCatalog LoadTweaks() => Load<TweakCatalog>("tweaks.json");
    private static async Task<T> LoadAsync<T>(string fileName) where T : new()
    {
        var path = Path.Combine(ConfigDirectory, fileName);
        if (File.Exists(path))
        {
            try
            {
                await using var stream = File.OpenRead(path);
                var result = await JsonSerializer.DeserializeAsync<T>(stream, Json.Options);
                return result ?? new T();
            }
            catch (Exception ex)
            {
                LogService.Log(L10n.T("config.log.parseError", path, ex.Message));
            }
        }
        else
        {
            LogService.Log(L10n.T("config.log.notFound", path));
        }
        return LoadEmbedded<T>(fileName);
    }

    private static T Load<T>(string fileName) where T : new()
    {
        var path = Path.Combine(ConfigDirectory, fileName);
        if (File.Exists(path))
        {
            try
            {
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) ?? new T();
            }
            catch (Exception ex)
            {
                LogService.Log(L10n.T("config.log.parseError", path, ex.Message));
            }
        }
        return LoadEmbedded<T>(fileName);
    }

    private static T LoadEmbedded<T>(string fileName) where T : new()
    {
        var embedded = ReadEmbedded("WPIC.configs." + fileName);
        if (embedded == null) return new T();
        LogService.Log(L10n.T("config.log.embedded", fileName));
        try
        {
            return JsonSerializer.Deserialize<T>(embedded, Json.Options) ?? new T();
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("config.log.parseError", fileName, ex.Message));
            return new T();
        }
    }

    private static string? ReadEmbedded(string name)
    {
        using var stream = typeof(ConfigService).Assembly.GetManifestResourceStream(name);
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
