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
    /// Предел ожидания процесса. Установка пакета через winget идёт долго,
    /// но не настолько: без предела зависшая внешняя программа блокирует вкладку навсегда.
    /// </summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);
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
        string errorPrefix = "")
    {
        var psi = new ProcessStartInfo(fileName)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) psi.ArgumentList.Add(argument);
        return RunAsync(psi, ct, onLine, encoding, linePrefix, errorPrefix);
    }

    /// <summary>Запуск с готовой строкой аргументов (winget принимает её целиком).</summary>
    public static Task<Result> RunAsync(
        string fileName,
        string arguments,
        CancellationToken ct = default,
        Action<string>? onLine = null,
        Encoding? encoding = null,
        string linePrefix = "",
        string errorPrefix = "")
    {
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        return RunAsync(psi, ct, onLine, encoding, linePrefix, errorPrefix);
    }

    private static async Task<Result> RunAsync(
        ProcessStartInfo psi, CancellationToken ct, Action<string>? onLine,
        Encoding? encoding, string linePrefix, string errorPrefix)
    {
        if (encoding != null)
        {
            psi.StandardOutputEncoding = encoding;
            psi.StandardErrorEncoding = encoding;
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException(L10n.T("proc.err.start"));

        // Таймаут нужен: без него зависший cmd/powershell блокировал вкладку навсегда.
        // Отмена вызывающего и таймаут различаются: оба убивают процесс, но сообщают разное.
        using var timeoutCts = new CancellationTokenSource(DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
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
            // Дочитываем потоки, чтобы не осталось неотслеженных исключений,
            // и различаем отмену вызывающего и собственную отмену по таймауту.
            await Task.WhenAll(outputPump, errorPump).ConfigureAwait(false);
            if (!ct.IsCancellationRequested)
                throw new TimeoutException(L10n.T("proc.err.timeout", DefaultTimeout.TotalSeconds));
            throw;
        }

        return new Result(process.ExitCode, stdout.ToString(), stderr.ToString(), lines);
    }
}
