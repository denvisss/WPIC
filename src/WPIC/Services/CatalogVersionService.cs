using System.IO;
using System.Text.Json;

namespace WPIC.Services;

/// <summary>
/// Актуальные версии пакетов каталога из winget. Кэш на диске показывается сразу при запуске,
/// затем версии обновляются в фоне (параллельные запросы search --id).
/// Кэш считается свежим сутки: иначе при каждом запуске выполнялось бы по запросу
/// на каждое приложение каталога.
/// </summary>
public static class CatalogVersionService
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    /// <summary>Пауза после неудачного обновления: без сети не долбим winget при каждом старте.</summary>
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);

    private static string CachePath => Path.Combine(LogService.DataDirectory, "catalog-versions.json");

    public static Dictionary<string, string> LoadCache() => LoadCache(out _, out _);

    private static Dictionary<string, string> LoadCache(out DateTime fetchedUtc) => LoadCache(out fetchedUtc, out _);

    private static Dictionary<string, string> LoadCache(out DateTime fetchedUtc, out DateTime attemptUtc)
    {
        fetchedUtc = DateTime.MinValue;
        attemptUtc = DateTime.MinValue;
        try
        {
            if (File.Exists(CachePath))
            {
                var cache = JsonSerializer.Deserialize<VersionCache>(File.ReadAllText(CachePath), Json.Options);
                if (cache?.Versions != null)
                {
                    fetchedUtc = cache.FetchedUtc;
                    attemptUtc = cache.AttemptUtc;
                    return new Dictionary<string, string>(cache.Versions, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch
        {
            // повреждённый кэш игнорируем
        }
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Свеж ли кэш версий: если да, повторный обход winget не нужен.
    /// Учитывается и неудачная попытка: на машине без сети иначе каждый запуск
    /// заново запускал бы десятки процессов `winget search`.
    /// </summary>
    public static bool IsCacheFresh()
    {
        var versions = LoadCache(out var fetchedUtc, out var attemptUtc);
        if (versions.Count > 0 && DateTime.UtcNow - fetchedUtc < Ttl) return true;
        return DateTime.UtcNow - attemptUtc < RetryAfterFailure;
    }

    public static async Task RefreshAsync(
        IEnumerable<string> packageIds, Action<string, string> onVersion, CancellationToken ct = default)
    {
        var ids = packageIds.Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return;

        var versions = LoadCache(out var previousFetched);
        var queriesOk = 0;
        var succeeded = 0;
        using var gate = new SemaphoreSlim(5);
        var tasks = ids.Select(async id =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var args = $"search --id \"{id.Replace("\"", "")}\" -e --accept-source-agreements --disable-interactivity";
                var (code, lines) = await WingetService.RunAsync(args, null, ct);
                if (code != 0) return;
                Interlocked.Increment(ref queriesOk);
                var version = ParseExactVersion(lines, id);
                if (version == null || version.Length == 0) return;
                lock (versions)
                {
                    versions[id] = version;
                    succeeded++;
                }
                onVersion(id, version);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // пакет не найден или winget недоступен — останется кэш
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks);

        try
        {
            Dictionary<string, string> snapshot;
            lock (versions) snapshot = new Dictionary<string, string>(versions, StringComparer.OrdinalIgnoreCase);

            // Метка времени обновляется только когда хотя бы один запрос действительно
            // выполнился: иначе после сбоя сети кэш считался бы свежим на сутки.
            // Но при полном провале прежняя метка сохраняется, а не сбрасывается в MinValue:
            // иначе на машине без сети каждый запуск порождал бы десятки процессов winget.
            var fetched = queriesOk > 0 ? DateTime.UtcNow : previousFetched;
            File.WriteAllText(CachePath, JsonSerializer.Serialize(
                new VersionCache
                {
                    FetchedUtc = fetched,
                    AttemptUtc = DateTime.UtcNow,
                    Versions = snapshot
                }, Json.Options));
            if (queriesOk == 0)
                LogService.Log(L10n.T("winget.log.versionsFailed", ids.Count));
        }
        catch
        {
            // кэш не критичен
        }
    }

    /// <summary>
    /// Версия из вывода `search --id … -e`: единственная строка результата, токен после идентификатора.
    /// В узких таблицах winget столбцы разделены одним пробелом, поэтому общий TableParser не подходит.
    /// </summary>
    public static string? ParseExactVersion(IEnumerable<string> lines, string packageId)
    {
        foreach (var line in lines)
        {
            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < tokens.Length - 1; i++)
                if (string.Equals(tokens[i], packageId, StringComparison.OrdinalIgnoreCase))
                    return tokens[i + 1];
        }
        return null;
    }

    private sealed class VersionCache
    {
        public DateTime FetchedUtc { get; set; }
        /// <summary>Время последней попытки обновления (успешной или нет).</summary>
        public DateTime AttemptUtc { get; set; }
        public Dictionary<string, string> Versions { get; set; } = new();
    }
}