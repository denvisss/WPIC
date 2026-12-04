using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WPIC.Services;

public class UpdateInfo
{
    public string Version { get; set; } = "";
    public string Tag { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Опубликованный рядом с файлом SHA-256 (пусто, если релиз его не содержит).</summary>
    public string Sha256 { get; set; } = "";
    public string Sha256Url { get; set; } = "";
}

/// <summary>
/// Обновление программы из релизов GitHub. Проверка выполняется только при запуске
/// (и вручную из настроек). Full-вариант обновляется тихим запуском Inno-установщика,
/// portable — подменой exe через cmd-скрипт после выхода программы.
/// </summary>
public static class UpdateService
{
    public const string RepoUrl = "https://github.com/denvisss/WPIC";
    public const string DiscussionsUrl = RepoUrl + "/discussions";
    private const string LatestApi = "https://api.github.com/repos/denvisss/WPIC/releases/latest";
    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Найденное обновление (null = не найдено или проверка ещё не выполнялась).</summary>
    public static UpdateInfo? Pending { get; private set; }
    public static event Action? PendingChanged;

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

    /// <summary>Full-установщик Inno Setup оставляет unins000.exe рядом с exe.</summary>
    public static bool IsInstalledFull => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    public static string Variant => IsInstalledFull ? "full" : "portable";

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        UpdateInfo? info = null;
        try
        {
            var json = await Net.GetStringAsync(LatestApi, ApiTimeout, ct, "application/vnd.github+json");
            if (json != null) info = ParseRelease(json, CurrentVersion, Variant);
        }
        catch
        {
            // недоступность GitHub не мешает работе программы
        }
        Pending = info;
        PendingChanged?.Invoke();
        return info;
    }

    /// <summary>Разбор ответа releases/latest: пропуск черновиков и prerelease, поиск ассета своего варианта.</summary>
    public static UpdateInfo? ParseRelease(string json, Version current, string variant)
    {
        GhRelease? release;
        try
        {
            release = JsonSerializer.Deserialize<GhRelease>(json, Json.Options);
        }
        catch (JsonException)
        {
            return null;
        }
        if (release == null || release.Draft || release.Prerelease) return null;

        var tag = release.TagName.TrimStart('v', 'V');
        if (!Version.TryParse(tag, out var version) || version <= current) return null;

        var assetName = $"WPIC_{tag}-{variant}.exe";
        var asset = release.Assets?.FirstOrDefault(a =>
            string.Equals(a.Name, assetName, StringComparison.OrdinalIgnoreCase));
        if (asset == null || string.IsNullOrEmpty(asset.BrowserDownloadUrl)) return null;

        // Сборка релиза кладёт рядом файл <имя>.sha256 — по нему проверяется скачанное.
        var sidecar = release.Assets?.FirstOrDefault(a =>
            string.Equals(a.Name, assetName + ".sha256", StringComparison.OrdinalIgnoreCase));

        return new UpdateInfo
        {
            Version = tag,
            Tag = release.TagName,
            DownloadUrl = asset.BrowserDownloadUrl,
            Size = asset.Size,
            Sha256Url = sidecar?.BrowserDownloadUrl ?? ""
        };
    }

    /// <summary>
    /// Разбор файла контрольной суммы: "хеш  имя_файла" (формат Get-FileHash / sha256sum).
    /// Возвращает null, если хеш не похож на SHA-256.
    /// </summary>
    public static string? ParseChecksum(string content, string? expectedFileName = null)
    {
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 64) continue;
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var hash = parts[0];
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) continue;
            if (expectedFileName != null && parts.Length > 1 &&
                !string.Equals(parts[1].TrimStart('*'), expectedFileName, StringComparison.OrdinalIgnoreCase))
                continue;
            return hash.ToLowerInvariant();
        }
        return null;
    }

    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "WPIC-update");
        Directory.CreateDirectory(dir);
        var fileName = $"WPIC_{info.Version}-{Variant}.exe";
        var target = Path.Combine(dir, fileName);

        var total = info.Size;
        var ok = await Net.DownloadFileAsync(info.DownloadUrl, target, DownloadTimeout, ct, (read, length) =>
        {
            var size = length > 0 ? length : total;
            if (size > 0) progress?.Report(Math.Min(100.0, read * 100.0 / size));
        });
        if (!ok) throw new InvalidOperationException(L10n.T("update.err.download"));

        progress?.Report(100);
        await VerifyAsync(info, target, fileName, ct);
        return target;
    }

    /// <summary>
    /// Сверяет скачанный файл с опубликованным .sha256. Подменённый файл не должен установиться,
    /// поэтому при несовпадении (или если объявленный файл контрольной суммы не удалось получить)
    /// загрузка считается неудачной и файл удаляется.
    /// </summary>
    private static async Task VerifyAsync(UpdateInfo info, string path, string fileName, CancellationToken ct)
    {
        var expected = info.Sha256;
        if (expected.Length == 0 && info.Sha256Url.Length > 0)
        {
            var sidecar = await Net.GetStringAsync(info.Sha256Url, ApiTimeout, ct);
            expected = sidecar == null ? "" : ParseChecksum(sidecar, fileName) ?? "";
            // Релиз объявил контрольную сумму, но получить её не удалось — не ставим непроверенный файл.
            if (expected.Length == 0) throw new InvalidOperationException(L10n.T("update.err.checksum"));
        }
        // Релиз вообще без файла контрольной суммы (старые версии): проверять нечем.
        if (expected.Length == 0) return;

        string actual;
        await using (var stream = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();

        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) return;

        try { File.Delete(path); } catch { /* файл удалится при следующей попытке */ }
        throw new InvalidOperationException(L10n.T("update.err.checksum"));
    }

    /// <summary>Full: тихая установка поверх текущей версии; вызывающий код закрывает программу.</summary>
    public static void LaunchInstaller(string installerPath)
    {
        Process.Start(new ProcessStartInfo(installerPath)
        {
            Arguments = "/SILENT /NORESTART /SUPPRESSMSGBOXES",
            UseShellExecute = true
        });
    }

    public static string BuildPortableSwapScript(string newExe, string currentExe)
    {
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine(":wait");
        sb.AppendLine($"move /y \"{currentExe}\" \"{currentExe}.old\" >nul 2>&1");
        sb.AppendLine("if errorlevel 1 (");
        sb.AppendLine("    timeout /t 1 /nobreak >nul");
        sb.AppendLine("    goto wait");
        sb.AppendLine(")");
        sb.AppendLine($"move /y \"{newExe}\" \"{currentExe}\" >nul");
        sb.AppendLine($"start \"\" \"{currentExe}\"");
        sb.AppendLine("(goto) 2>nul & del \"%~f0\"");
        return sb.ToString();
    }

    /// <summary>Portable: скрипт подмены exe стартует после закрытия программы.</summary>
    public static void LaunchPortableSwap(string newExe)
    {
        var currentExe = Environment.ProcessPath
            ?? throw new InvalidOperationException(L10n.T("update.err.processPath"));
        var dir = Path.Combine(Path.GetTempPath(), "WPIC-update");
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "swap.cmd");
        File.WriteAllText(script, BuildPortableSwapScript(newExe, currentExe), Encoding.ASCII);
        Process.Start(new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/c \"\"{script}\"\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    /// <summary>Удаление старого exe после portable-обновления (вызывается при запуске).</summary>
    public static void CleanupOldPortable()
    {
        try
        {
            var old = (Environment.ProcessPath ?? "") + ".old";
            if (File.Exists(old)) File.Delete(old);
        }
        catch
        {
            // файл может быть ещё занят; попробуем при следующем запуске
        }
    }

    private sealed class GhRelease
    {
        [System.Text.Json.Serialization.JsonPropertyName("tag_name")]
        public string TagName { get; set; } = "";
        public bool Draft { get; set; }
        public bool Prerelease { get; set; }
        public List<GhAsset>? Assets { get; set; }
    }

    private sealed class GhAsset
    {
        public string Name { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = "";
        public long Size { get; set; }
    }
}