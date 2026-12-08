using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

namespace WPIC.Services;

/// <summary>
/// Один HttpClient на приложение: каждый новый экземпляр держит свой пул соединений
/// и свой таймаут, а их в проекте было пять. Таймаут задаётся на конкретный запрос.
/// </summary>
public static class Net
{
    private static readonly HttpClient Client = Create();

    public static HttpClient Http => Client;

    private static HttpClient Create()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 8
        })
        {
            // Глобального лимита нет намеренно: он действовал на всю загрузку целиком,
            // и 302 МБ установщика на медленном канале не успевали скачаться.
            // Время ожидания задаётся на каждый запрос, а зависание на середине
            // файла ловит watchdog в DownloadFileAsync.
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WPIC/1.3 (Windows Post-Install Client)");
        return client;
    }

    /// <summary>GET с телом, прочитанным внутри таймаута. null — ответ не 2xx.</summary>
    public static async Task<string?> GetStringAsync(
        string url, TimeSpan timeout, CancellationToken ct = default, string? accept = null)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (accept != null) request.Headers.Accept.ParseAdd(accept);
        using var response = await Client.SendAsync(request, linked.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
    }

    /// <summary>GET с двоичным телом. null — ответ не 2xx.</summary>
    public static async Task<byte[]?> GetBytesAsync(
        string url, TimeSpan timeout, CancellationToken ct = default)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var response = await Client.GetAsync(url, linked.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// GET потоком для скачивания файлов: таймаут действует на получение заголовков,
    /// тело читается уже с токеном вызывающего (иначе большой файл не успеет скачаться).
    /// </summary>
    public static async Task<HttpResponseMessage?> GetStreamAsync(
        string url, TimeSpan timeout, CancellationToken ct = default)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var response = await Client
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, linked.Token)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }
        return response;
    }

    /// <summary>
    /// Скачивание файла с прогрессом по байтам.
    /// headerTimeout ограничивает только ожидание заголовков ответа, а stallTimeout —
    /// паузу между пакетами данных: медленная, но живая передача не обрывается,
    /// а зависший сервер обрывается.
    /// </summary>
    public static async Task<bool> DownloadFileAsync(
        string url, string destination, TimeSpan headerTimeout, CancellationToken ct,
        Action<long, long>? progress = null, TimeSpan? stallTimeout = null)
    {
        using var response = await GetStreamAsync(url, headerTimeout, ct).ConfigureAwait(false);
        if (response == null) return false;

        var stall = stallTimeout ?? TimeSpan.FromSeconds(90);
        using var stallCts = new CancellationTokenSource();
        stallCts.CancelAfter(stall);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stallCts.Token);

        var total = response.Content.Headers.ContentLength ?? 0;
        await using var source = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None,
            81920, useAsync: true);

        var buffer = new byte[81920];
        long read = 0;
        int chunk;
        while ((chunk = await source.ReadAsync(buffer, linked.Token).ConfigureAwait(false)) > 0)
        {
            // данные идут — сбрасываем watchdog
            stallCts.CancelAfter(stall);
            await target.WriteAsync(buffer.AsMemory(0, chunk), linked.Token).ConfigureAwait(false);
            read += chunk;
            progress?.Invoke(read, total);
        }
        return true;
    }
}
