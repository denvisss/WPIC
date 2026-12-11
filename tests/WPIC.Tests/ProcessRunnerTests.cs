using System.IO;
using System.Text;
using WPIC.Services;
using Xunit;

namespace WPIC.Tests;

/// <summary>
/// Общий запуск процессов. Раньше stderr читался после stdout (дедлок на большом stderr)
/// и хвост вывода мог потеряться — оба случая проверяются здесь.
/// </summary>
public class ProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_CollectsAllStdoutLines()
    {
        var result = await ProcessRunner.RunAsync("cmd.exe", new[] { "/c", "echo one& echo two& echo three" });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(new[] { "one", "two", "three" }, result.Lines);
    }

    [Fact]
    public async Task RunAsync_LargeStdout_IsNotTruncated()
    {
        // 2000 строк — заметно больше буфера канала; хвост не должен потеряться
        var result = await ProcessRunner.RunAsync("cmd.exe",
            new[] { "/c", "for /L %i in (1,1,2000) do @echo line%i" });

        Assert.Equal(2000, result.Lines.Count(l => l.StartsWith("line")));
        Assert.Equal("line2000", result.Lines[^1]);
    }

    [Fact]
    public async Task RunAsync_LargeStderr_DoesNotDeadlock()
    {
        // Раньше stdout дочитывался до конца, и только потом начинался stderr:
        // на переполненном буфере stderr процесс вставал навсегда.
        var script = "for /L %i in (1,1,3000) do @echo err%i 1>&2";
        var task = ProcessRunner.RunAsync("cmd.exe", new[] { "/c", script });
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(30)));

        Assert.Same(task, finished);
        var result = await task;
        Assert.Equal(3000, result.ErrorOutput.Split('\n').Count(l => l.Trim().StartsWith("err")));
    }

    [Fact]
    public async Task RunAsync_ReportsLinesAndErrorsSeparately()
    {
        var seen = new List<string>();
        var result = await ProcessRunner.RunAsync(
            "cmd.exe",
            new[] { "/c", "echo out-line & echo err-line 1>&2" },
            onLine: line => { lock (seen) seen.Add(line); },
            linePrefix: "O:",
            errorPrefix: "E:");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("out-line", result.StandardOutput);
        Assert.Contains("err-line", result.ErrorOutput);
        // cmd добавляет пробел перед &, поэтому сравниваем без хвостовых пробелов
        Assert.Contains(seen, l => l.TrimEnd() == "O:out-line");
        Assert.Contains(seen, l => l.TrimEnd() == "E:err-line");
        Assert.DoesNotContain("err-line", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_NonZeroExitCode_IsReported()
    {
        var result = await ProcessRunner.RunAsync("cmd.exe", new[] { "/c", "exit 3" });
        Assert.Equal(3, result.ExitCode);
    }

    [Fact]
    public async Task RunAsync_Utf8Encoding_ReadsCyrillic()
    {
        const string text = "Привет";
        var path = Path.Combine(Path.GetTempPath(), "wpic-utf8-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(false));
        try
        {
            var result = await ProcessRunner.RunAsync("cmd.exe", new[] { "/c", "type", path }, encoding: Encoding.UTF8);
            Assert.Contains(text, result.StandardOutput);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RunAsync_Cancelled_ThrowsInsteadOfHanging()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ProcessRunner.RunAsync("cmd.exe", new[] { "/c", "ping -n 10 127.0.0.1 >nul" }, cts.Token));
    }

    [Fact]
    public async Task RunAsync_MissingProgram_Throws()
    {
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await ProcessRunner.RunAsync("wpic-no-such-program.exe", new[] { "--version" }));
    }

    [Fact]
    public async Task RunAsync_Timeout_ThrowsTimeoutException()
    {
        // Раньше по таймауту дочитывались уже отменённые потоки, их отмена
        // подменяла исходную причину, и вместо таймаута прилетало OperationCanceledException.
        // Второй риск — убитый процесс успевал закрыть потоки, и вызов возвращал
        // обычный результат: теперь остановка проверяется явно.
        var task = ProcessRunner.RunAsync(
            "cmd.exe", new[] { "/c", "ping -n 30 127.0.0.1 >nul" },
            timeout: TimeSpan.FromMilliseconds(400));

        await Assert.ThrowsAsync<TimeoutException>(() => task);
    }

    [Fact]
    public async Task RunAsync_IdleTimeout_KillsSilentProcess()
    {
        var task = ProcessRunner.RunAsync(
            "cmd.exe", new[] { "/c", "ping -n 30 127.0.0.1 >nul" },
            timeout: TimeSpan.FromSeconds(30),
            idleTimeout: TimeSpan.FromMilliseconds(400));

        await Assert.ThrowsAsync<TimeoutException>(() => task);
    }

    [Fact]
    public async Task RunAsync_ChattyProcess_OutlivesIdleTimeout()
    {
        // Установщик может печатать прогресс минутами: пока процесс говорит,
        // сторож тишины не должен его убивать, даже если работа идёт дольше окна.
        // Здесь строка появляется примерно раз в секунду, окно тишины — 3 с.
        var lines = 0;
        var result = await ProcessRunner.RunAsync(
            "cmd.exe",
            new[] { "/c", "for /L %i in (1,1,5) do @(echo step%i & ping -n 2 127.0.0.1 >nul)" },
            onLine: _ => Interlocked.Increment(ref lines),
            timeout: TimeSpan.FromSeconds(60),
            idleTimeout: TimeSpan.FromSeconds(3));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(5, lines);
    }
}