using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace WPIC.Services;

/// <summary>
/// Единая точка запуска внешних процессов (winget, pnputil, 7-Zip, PowerShell).
/// Оба потока читаются одновременно, и результат возвращается только после того,
/// как оба дочитаны до конца. Без этого большой stderr вешает процесс навсегда,
/// а хвост stdout может потеряться, и таблица winget разберётся неполностью.
/// </summary>
public static class ProcessRunner
{
    /// <summary>
    /// Предел ожидания для команд-запросов (списки, поиск, show, pnputil).
    /// Без предела зависшая внешняя программа блокирует вкладку навсегда.
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Предел для установки и удаления пакетов. Ставить общий 10-минутный лимит нельзя:
    /// установка Visual Studio или .NET SDK на медленной машине идёт дольше, и прежний
    /// код убивал процесс вместе с запущенным установщиком, оставляя пакет
    /// в полуустановленном состоянии.
    /// </summary>
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(90);

    /// <summary>Сколько установка может молчать, прежде чем считаться зависшей.</summary>
    public static readonly TimeSpan InstallIdleTimeout = TimeSpan.FromMinutes(20);
    /// <param name="ExitCode">Код выхода процесса.</param>
    /// <param name="StandardOutput">Весь stdout.</param>
    /// <param name="ErrorOutput">Весь stderr.</param>
    /// <param name="Lines">Строки stdout (для разбора табличного вывода).</param>
    public sealed record Result(int ExitCode, string StandardOutput, string ErrorOutput, IReadOnlyList<string> Lines)
    {
        /// <summary>stdout и stderr вместе — для журнала и сообщений об ошибке.</summary>
        public string Output => ErrorOutput.Length == 0 ? StandardOutput : StandardOutput + ErrorOutput;
    }

    /// <summary>Запуск с аргументами-списком: экранирование делает сам .NET.</summary>
    public static Task<Result> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        CancellationToken ct = default,
        Action<string>? onLine = null,
        Encoding? encoding = null,
        string linePrefix = "",
        string errorPrefix = "",
        TimeSpan? timeout = null,
        TimeSpan? idleTimeout = null)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        return RunAsync(psi, ct, onLine, encoding, linePrefix, errorPrefix, timeout, idleTimeout);
    }

    /// <summary>Запуск с готовой строкой аргументов (winget принимает её целиком).</summary>
    public static Task<Result> RunAsync(
        string fileName,
        string arguments,
        CancellationToken ct = default,
        Action<string>? onLine = null,
        Encoding? encoding = null,
        string linePrefix = "",
        string errorPrefix = "",
        TimeSpan? timeout = null,
        TimeSpan? idleTimeout = null)
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        return RunAsync(psi, ct, onLine, encoding, linePrefix, errorPrefix, timeout, idleTimeout);
    }

    private static async Task<Result> RunAsync(
        ProcessStartInfo psi, CancellationToken ct, Action<string>? onLine,
        Encoding? encoding, string linePrefix, string errorPrefix,
        TimeSpan? timeout, TimeSpan? idleTimeout)
    {
        if (encoding != null)
        {
            psi.StandardOutputEncoding = encoding;
            psi.StandardErrorEncoding = encoding;
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException(L10n.T("proc.err.start"));

        var limit = timeout ?? DefaultTimeout;

        // Отмена вызывающего, общий предел и тишина процесса различаются: все три убивают
        // процесс, но сообщают пользователю разное.
        using var timeoutCts = new CancellationTokenSource(limit);
        using var idleCts = new CancellationTokenSource(idleTimeout ?? Timeout.InfiniteTimeSpan);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token, idleCts.Token);
        using var registration = linked.Token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var lines = new List<string>();

        async Task PumpAsync(StreamReader reader, StringBuilder sink, bool isError)
        {
            while (await reader.ReadLineAsync(linked.Token).ConfigureAwait(false) is { } text)
            {
                // Процесс говорит — значит, он жив: сбрасываем сторож тишины.
                if (idleTimeout.HasValue) idleCts.CancelAfter(idleTimeout.Value);
                lock (sink) sink.AppendLine(text);
                if (!isError) lock (lines) lines.Add(text);
                if (!string.IsNullOrWhiteSpace(text))
                    onLine?.Invoke((isError ? errorPrefix : linePrefix) + text);
            }
        }

        // Оба потока стартуют до ожидания: иначе переполненный буфер stderr блокирует процесс.
        var outputPump = PumpAsync(process.StandardOutput, stdout, false);
        var errorPump = PumpAsync(process.StandardError, stderr, true);

        try
        {
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            // Дочитываем хвост: WaitForExitAsync не гарантирует, что потоки уже прочитаны.
            await Task.WhenAll(outputPump, errorPump).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Потоки уже отменены тем же токеном: дочитывание не должно подменять
            // исходное исключение собственным OperationCanceledException.
            await DrainAsync(outputPump, errorPump).ConfigureAwait(false);
            throw StopReason(ct, timeoutCts, idleCts, idleTimeout, limit);
        }

        // Процесс мог быть убит по таймауту, а потоки при этом закрыться раньше,
        // чем отмена дойдёт до чтения: тогда WaitForExitAsync завершается штатно,
        // и без этой проверки таймаут выглядел бы как успешное выполнение.
        if (linked.IsCancellationRequested)
        {
            await DrainAsync(outputPump, errorPump).ConfigureAwait(false);
            throw StopReason(ct, timeoutCts, idleCts, idleTimeout, limit);
        }

        return new Result(process.ExitCode, stdout.ToString(), stderr.ToString(), lines);
    }

    /// <summary>Почему процесс остановлен: отмена вызывающего или один из двух пределов.</summary>
    private static Exception StopReason(
        CancellationToken ct, CancellationTokenSource timeoutCts, CancellationTokenSource idleCts,
        TimeSpan? idleTimeout, TimeSpan limit)
    {
        if (ct.IsCancellationRequested) return new OperationCanceledException(ct);
        var seconds = (int)Math.Round((idleCts.IsCancellationRequested && idleTimeout.HasValue
            ? idleTimeout.Value
            : limit).TotalSeconds);
        return new TimeoutException(L10n.T("proc.err.timeout", seconds));
    }

    /// <summary>Дочитывает потоки, подавляя их отмену: вызывающий уже получил причину остановки.</summary>
    private static async Task DrainAsync(params Task[] pumps)
    {
        try { await Task.WhenAll(pumps).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }
}
