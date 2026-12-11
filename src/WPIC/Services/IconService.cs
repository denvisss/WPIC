using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WPIC.Services;

/// <summary>
/// Загрузка иконок приложений по домашней странице пакета (из `winget show`).
/// Источники по очереди: кэш на диске, сервис иконок DuckDuckGo, apple-touch-icon, favicon.
/// </summary>
public static class IconService
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static string CacheDir => Path.Combine(LogService.DataDirectory, "icons");

    /// <summary>
    /// Декодированные иконки в памяти: строки каталога перезапрашивают одну и ту же иконку
    /// при обновлении списка, и каждый раз это было чтение файла плюс декодирование картинки.
    /// Картинки заморожены (Freeze), поэтому их безопасно отдавать разным строкам.
    /// </summary>
    private static readonly ConcurrentDictionary<string, ImageSource> Memory = new();

    /// <summary>Байты иконок в памяти: без повторного чтения файла кэша на каждый показ.</summary>
    private static readonly ConcurrentDictionary<string, byte[]> Bytes = new();

    /// <summary>
    /// Готовая иконка пакета: домашняя страница из манифеста → байты → ImageSource.
    /// Используется каталогом, списком обновлений и результатами поиска.
    /// </summary>
    public static async Task<ImageSource?> LoadForPackageAsync(string packageId, CancellationToken ct = default)
    {
        string? homepage = null;
        try { homepage = (await PackageMetaService.GetAsync(packageId, ct))?.Homepage; }
        catch { /* метаданные не критичны — попробуем угадать домен по идентификатору */ }

        var host = ResolveHost(homepage, packageId, out _);
        if (host != null && Memory.TryGetValue(host, out var known)) return known;

        var bytes = await FetchIconBytesAsync(homepage, ct, packageId);
        var image = ToImageSource(bytes);
        if (host != null && image != null) Memory[host] = image;
        return image;
    }

    /// <summary>Выполняет задачи с ограничением параллелизма: сеть не любит десятки запросов сразу.</summary>
    public static async Task ForEachBoundedAsync<T>(
        IEnumerable<T> items, int parallelism, Func<T, Task> body, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(parallelism);
        var tasks = items.Select(async item =>
        {
            await gate.WaitAsync(ct);
            try { await body(item); }
            catch (OperationCanceledException)
            {
                // отмена — это не ошибка загрузки иконки: пробрасываем дальше
                throw;
            }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);
    }

    public static async Task<byte[]?> FetchIconBytesAsync(string? homepageUrl, CancellationToken ct = default, string? packageId = null)
    {
        var host = ResolveHost(homepageUrl, packageId, out var guessed);
        if (string.IsNullOrEmpty(host)) return null;

        if (Bytes.TryGetValue(host, out var known)) return known;

        Directory.CreateDirectory(CacheDir);
        var cacheFile = Path.Combine(CacheDir, MakeSafe(host) + ".ico");
        if (File.Exists(cacheFile))
        {
            try
            {
                var cached = await File.ReadAllBytesAsync(cacheFile, ct);
                if (cached.Length > 0)
                {
                    Bytes[host] = cached;
                    return cached;
                }
            }
            catch
            {
                // игнорируем повреждённый кэш
            }
        }

        var urls = guessed
            ? new[] { $"https://icons.duckduckgo.com/ip3/{host}.ico" }
            : new[]
            {
                $"https://icons.duckduckgo.com/ip3/{host}.ico",
                $"https://{host}/apple-touch-icon.png",
                $"https://{host}/favicon.ico"
            };

        foreach (var url in urls)
        {
            try
            {
                var bytes = await Net.GetBytesAsync(url, Timeout, ct);
                if (bytes == null || !LooksLikeImage(bytes)) continue;
                Bytes[host] = bytes;
                await File.WriteAllBytesAsync(cacheFile, bytes, ct);
                return bytes;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // пробуем следующий источник
            }
        }
        return null;
    }

    /// <summary>Домен иконки: из домашней страницы, иначе угаданный по идентификатору пакета.</summary>
    private static string? ResolveHost(string? homepageUrl, string? packageId, out bool guessed)
    {
        guessed = false;
        var host = TryGetHost(homepageUrl);
        if (host != null) return host;
        if (string.IsNullOrWhiteSpace(packageId)) return null;

        // Без домашней страницы пробуем домен издателя: Google.Chrome → google.com
        var parts = packageId.Split('.');
        if (parts.Length < 2 || parts[0].Length <= 1) return null;
        guessed = true;
        return parts[0].ToLowerInvariant() + ".com";
    }

    public static ImageSource? ToImageSource(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        try
        {
            var image = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms;
            image.DecodePixelWidth = 96;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            var host = new Uri(url).Host;
            return string.IsNullOrEmpty(host) ? null : host;
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeImage(byte[] b)
    {
        if (b.Length < 16) return false;
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;                 // PNG
        if (b[0] == 0x00 && b[1] == 0x00 && b[2] == 0x01 && b[3] == 0x00) return true;                 // ICO
        if (b[0] == 0xFF && b[1] == 0xD8) return true;                                                 // JPEG
        if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46) return true;                                 // GIF
        if (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46) return true;                 // WEBP
        return false;
    }

    private static string MakeSafe(string s) => string.Join("_", s.Split(Path.GetInvalidFileNameChars()));
}
