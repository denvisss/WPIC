using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WPIC.Models;

namespace WPIC.Services;

/// <summary>Итог обновления каталога: что скачали и чем закончилось.</summary>
public sealed record CatalogUpdateResult(bool Updated, int Files, string Version, string Message);

/// <summary>
/// Обновление каталогов (приложения, твики, встроенные приложения) без выпуска новой версии
/// программы. Источник — манифест с перечнем файлов и их SHA-256.
/// Файл принимается только при совпадении контрольной суммы и успешном разборе,
/// поэтому повреждённая или подменённая загрузка не может испортить каталог.
/// </summary>
public static class CatalogUpdateService
{
    /// <summary>Манифест обновлений каталога.</summary>
    public static string ManifestUrl { get; set; } =
        "https://raw.githubusercontent.com/denvisss/WPIC/main/catalog/manifest.json";

    /// <summary>Обновлять можно только эти файлы: имя приходит из сети и не должно стать путём.</summary>
    private static readonly string[] AllowedFiles = { "apps.json", "tweaks.json", "bloat.json" };

    /// <summary>Предел размера файла каталога: защита от ответа, который займёт всю память.</summary>
    private const long MaxFileBytes = 8L * 1024 * 1024;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static string StatePath => Path.Combine(LogService.DataDirectory, "catalog-update.json");

    /// <summary>Версия и время последнего удачного обновления (для окна настроек).</summary>
    public static (string Version, DateTime AtUtc) LastApplied()
    {
        try
        {
            if (!File.Exists(StatePath)) return ("", DateTime.MinValue);
            var state = JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StatePath), Json.Options);
            return state == null ? ("", DateTime.MinValue) : (state.Version, state.AppliedUtc);
        }
        catch
        {
            return ("", DateTime.MinValue);
        }
    }

    public static async Task<CatalogUpdateResult> TryUpdateAsync(CancellationToken ct = default)
    {
        string? manifestText;
        try
        {
            manifestText = await Net.GetStringAsync(ManifestUrl, Timeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failed(L10n.T("catalog.update.timeout"));
        }
        catch (HttpRequestException ex)
        {
            return Failed(L10n.T("catalog.update.offline", ex.Message));
        }
        catch (Exception ex)
        {
            return Failed(L10n.T("catalog.update.offline", ex.Message));
        }

        if (string.IsNullOrWhiteSpace(manifestText)) return Failed(L10n.T("catalog.update.empty"));

        Manifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Manifest>(manifestText, Json.Options);
        }
        catch (JsonException ex)
        {
            return Failed(L10n.T("catalog.update.badManifest", ex.Message));
        }
        if (manifest?.Files == null || manifest.Files.Count == 0)
            return Failed(L10n.T("catalog.update.badManifest", "files"));

        var baseUri = new Uri(ManifestUrl);
        var accepted = new List<(string Name, byte[] Bytes)>();
        var rejected = new List<string>();

        foreach (var file in manifest.Files)
        {
            if (!AllowedFiles.Contains(file.Name, StringComparer.OrdinalIgnoreCase))
            {
                rejected.Add(file.Name);
                continue;
            }

            var url = ResolveUrl(baseUri, file.Url);
            if (url == null) { rejected.Add(file.Name); continue; }

            byte[]? bytes;
            try
            {
                bytes = await Net.GetBytesAsync(url, Timeout, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                rejected.Add(file.Name);
                continue;
            }
            catch
            {
                rejected.Add(file.Name);
                continue;
            }

            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxFileBytes)
            {
                rejected.Add(file.Name);
                continue;
            }

            // Контрольная сумма обязательна: без неё обновление каталога стало бы
            // способом подсунуть произвольный список удаляемых приложений.
            if (!Accepts(file.Name, bytes, file.Sha256))
            {
                rejected.Add(file.Name);
                continue;
            }

            accepted.Add((file.Name, bytes));
        }

        if (accepted.Count == 0)
            return Failed(L10n.T("catalog.update.nothingApplied", rejected.Count));

        try
        {
            Directory.CreateDirectory(ConfigService.ConfigDirectory);
            foreach (var (name, bytes) in accepted)
            {
                var target = Path.Combine(ConfigService.ConfigDirectory, name);
                // Прежний файл сохраняем рядом: испорченный каталог можно вернуть вручную.
                if (File.Exists(target)) File.Copy(target, target + ".bak", overwrite: true);

                var temporary = target + ".tmp";
                await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
                File.Move(temporary, target, overwrite: true);
            }

            var version = string.IsNullOrWhiteSpace(manifest.Version)
                ? DateTime.UtcNow.ToString("yyyy-MM-dd")
                : manifest.Version;
            await File.WriteAllTextAsync(StatePath,
                JsonSerializer.Serialize(new UpdateState { Version = version, AppliedUtc = DateTime.UtcNow }, Json.Options),
                ct).ConfigureAwait(false);

            var message = rejected.Count == 0
                ? L10n.T("catalog.update.done", accepted.Count, version)
                : L10n.T("catalog.update.partial", accepted.Count, version, string.Join(", ", rejected));
            LogService.Log(message);
            return new CatalogUpdateResult(true, accepted.Count, version, message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(L10n.T("catalog.update.writeFailed", ex.Message));
        }
    }

    /// <summary>
    /// Принимается ли файл каталога: имя из списка разрешённых, контрольная сумма
    /// совпадает и содержимое разбирается в свою модель. Отдельный метод — чтобы
    /// правило проверки можно было покрыть тестами без сети.
    /// </summary>
    public static bool Accepts(string name, byte[] bytes, string? expectedSha256)
    {
        if (!AllowedFiles.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
        if (bytes.Length == 0 || bytes.Length > MaxFileBytes) return false;

        if (string.IsNullOrWhiteSpace(expectedSha256) ||
            !string.Equals(Sha256(bytes), expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            LogService.Log(L10n.T("catalog.update.hashMismatch", name));
            return false;
        }

        if (!Parses(name, bytes))
        {
            LogService.Log(L10n.T("catalog.update.parseFailed", name));
            return false;
        }
        return true;
    }

    /// <summary>Контрольная сумма файла — тем же способом, что и в манифесте.</summary>
    public static string Sha256Hex(byte[] bytes) => Sha256(bytes);

    private static CatalogUpdateResult Failed(string message)
    {
        LogService.Log(message);
        return new CatalogUpdateResult(false, 0, "", message);
    }

    /// <summary>Относительный адрес разрешается от адреса манифеста; допускается только http(s).</summary>
    private static string? ResolveUrl(Uri baseUri, string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(baseUri, url, out var resolved)) return null;
        return resolved.Scheme is "http" or "https" ? resolved.ToString() : null;
    }

    /// <summary>Файл должен разбираться в свою модель и содержать хотя бы одну запись.</summary>
    private static bool Parses(string name, byte[] bytes)
    {
        try
        {
            var text = Encoding.UTF8.GetString(bytes);
            switch (name.ToLowerInvariant())
            {
                case "apps.json":
                    var apps = JsonSerializer.Deserialize<AppCatalog>(text, Json.Options);
                    return apps != null && apps.Categories.Any(c => c.Apps.Count > 0);
                case "tweaks.json":
                    var tweaks = JsonSerializer.Deserialize<TweakCatalog>(text, Json.Options);
                    return tweaks != null && tweaks.Tweaks.Count > 0;
                case "bloat.json":
                    var bloat = JsonSerializer.Deserialize<BloatCatalog>(text, Json.Options);
                    return bloat != null && bloat.Apps.Count > 0;
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class Manifest
    {
        public string Version { get; set; } = "";
        public List<ManifestFile> Files { get; set; } = new();
    }

    private sealed class ManifestFile
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }

    private sealed class UpdateState
    {
        public string Version { get; set; } = "";
        public DateTime AppliedUtc { get; set; }
    }
}
