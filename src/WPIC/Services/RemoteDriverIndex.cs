using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace WPIC.Services;

/// <summary>Пак драйверов, который покрывает устройство, но ещё не скачан.</summary>
public sealed record RemotePack(
    string Name,
    string Title,
    string Url,
    string Sha256,
    long SizeBytes,
    int MatchingDrivers);

/// <summary>
/// Удалённый каталог паков драйверов. Нужен в самом частом случае: сеть по кабелю
/// работает, а Wi-Fi-адаптер без драйвера — и встроенного пака в сборке нет.
/// Приложение узнаёт по HWID, какой пак закрывает устройство, и предлагает его скачать.
/// </summary>
public static class RemoteDriverIndex
{
    /// <summary>Манифест паков. Формат готовит build/make-driver-index.ps1.</summary>
    public static string ManifestUrl { get; set; } =
        "https://raw.githubusercontent.com/denvisss/WPIC/main/catalog/drivers.json";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    /// <summary>Индекс пака меняется вместе с релизом пака, поэтому суток мало.</summary>
    private static readonly TimeSpan IndexTtl = TimeSpan.FromDays(7);

    private static string CacheDir => Path.Combine(LogService.DataDirectory, "remote-index");

    /// <summary>
    /// Ищет пак, покрывающий хотя бы одно из устройств.
    /// null — каталог недоступен, паков нет или ни один не подходит.
    /// </summary>
    public static async Task<RemotePack?> FindAsync(
        IEnumerable<string> deviceHwids, bool windows11, CancellationToken ct = default)
    {
        var hwids = deviceHwids
            .Where(h => !string.IsNullOrWhiteSpace(h))
            .SelectMany(h => new[] { h, DriverRow.NormalizeHwid(h) })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (hwids.Count == 0) return null;

        var manifest = await LoadManifestAsync(ct).ConfigureAwait(false);
        if (manifest?.Packs == null || manifest.Packs.Count == 0) return null;

        RemotePack? best = null;
        foreach (var pack in manifest.Packs)
        {
            if (string.IsNullOrWhiteSpace(pack.Name) || string.IsNullOrWhiteSpace(pack.Url)) continue;
            var index = await LoadPackIndexAsync(pack, ct).ConfigureAwait(false);
            if (index == null) continue;

            var matched = 0;
            foreach (var line in index)
            {
                var row = DriverRow.TryParse(line);
                if (row == null) continue;
                if (!windows11 && row.OsFolder != "10x64") continue;
                if (!hwids.Contains(row.Hwid, StringComparer.OrdinalIgnoreCase)) continue;
                matched++;
            }
            if (matched == 0) continue;

            // Несколько паков могут покрывать устройство: берём тот, где совпадений больше.
            if (best == null || matched > best.MatchingDrivers)
                best = new RemotePack(pack.Name, pack.Title ?? pack.Name, pack.Url,
                    pack.Sha256 ?? "", pack.SizeBytes, matched);
        }
        return best;
    }

    /// <summary>Скачивает пак в папку и проверяет контрольную сумму из манифеста.</summary>
    public static async Task<string> DownloadAsync(
        RemotePack pack, string destinationDir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationDir);
        var fileName = Path.GetFileName(new Uri(pack.Url).LocalPath);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = pack.Name + ".7z";
        var target = Path.Combine(destinationDir, fileName);

        var ok = await Net.DownloadFileAsync(pack.Url, target, Timeout, ct,
            progress == null ? null : (read, total) =>
                progress.Report(total > 0 ? read * 100.0 / total : 0)).ConfigureAwait(false);
        if (!ok)
        {
            TryDelete(target);
            throw new InvalidOperationException(L10n.T("drivers.remote.downloadFailed"));
        }

        // Сумма из манифеста обязательна: без проверки в систему попадёт произвольный архив.
        if (!string.IsNullOrWhiteSpace(pack.Sha256))
        {
            var actual = await Task.Run(() => Sha256Of(target), ct).ConfigureAwait(false);
            if (!string.Equals(actual, pack.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(target);
                throw new InvalidOperationException(L10n.T("drivers.remote.hashMismatch"));
            }
        }

        return target;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException ex) { LogService.Log(ex.Message); }
        catch (UnauthorizedAccessException ex) { LogService.Log(ex.Message); }
    }

    private static string Sha256Of(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static async Task<Manifest?> LoadManifestAsync(CancellationToken ct)
    {
        try
        {
            var text = await Net.GetStringAsync(ManifestUrl, Timeout, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(text)) return null;
            return JsonSerializer.Deserialize<Manifest>(text, Json.Options);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogService.Log(L10n.T("drivers.remote.unavailable", "timeout"));
            return null;
        }
        catch (Exception ex)
        {
            // Каталог паков — необязательный источник: без него работает встроенный пак.
            LogService.Log(L10n.T("drivers.remote.unavailable", ex.Message));
            return null;
        }
    }

    /// <summary>Строки индекса пака; кэшируются на диск, чтобы не качать при каждом открытии вкладки.</summary>
    private static async Task<List<string>?> LoadPackIndexAsync(PackEntry pack, CancellationToken ct)
    {
        Directory.CreateDirectory(CacheDir);
        var cacheFile = Path.Combine(CacheDir, MakeSafe(pack.Name) + ".tsv");
        try
        {
            if (File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < IndexTtl)
                return (await File.ReadAllLinesAsync(cacheFile, ct).ConfigureAwait(false)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // повреждённый кэш перезапишем ниже
        }

        if (string.IsNullOrWhiteSpace(pack.IndexUrl)) return null;
        string? text;
        try
        {
            text = await Net.GetStringAsync(pack.IndexUrl!, Timeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(text)) return null;

        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
        try
        {
            await File.WriteAllLinesAsync(cacheFile, lines, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // кэш не критичен
        }
        return lines;
    }

    private static string MakeSafe(string s) => string.Join("_", s.Split(Path.GetInvalidFileNameChars()));

    private sealed class Manifest
    {
        public string Version { get; set; } = "";
        public List<PackEntry> Packs { get; set; } = new();
    }

    private sealed class PackEntry
    {
        public string Name { get; set; } = "";
        public string? Title { get; set; }
        public string Url { get; set; } = "";
        public string? Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public string? IndexUrl { get; set; }
    }
}
