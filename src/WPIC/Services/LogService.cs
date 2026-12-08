using System.Collections.Concurrent;
using System.IO;

namespace WPIC.Services;

/// <summary>
/// Единый журнал: окно «Журнал» + файл на диске.
/// Файловая запись идёт в отдельном потоке: раньше она выполнялась на UI-потоке
/// (Progress&lt;T&gt; доставляет строки именно туда), и каждая запись была
/// файловым I/O в кадре отрисовки.
/// </summary>
public static class LogService
{
    public static event Action<string>? EntryAdded;

    public static string DataDirectory { get; } = EnsureDataDirectory();

    /// <summary>Папка журналов переименована вместе с приложением; старая %LOCALAPPDATA%\WIC переносится один раз.</summary>
    private static string EnsureDataDirectory()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var current = Path.Combine(appData, "WPIC");
        var legacy = Path.Combine(appData, "WIC");
        try
        {
            if (!Directory.Exists(current) && Directory.Exists(legacy))
                Directory.Move(legacy, current);
        }
        catch
        {
            // старая папка занята другим процессом — продолжим с чистым каталогом
        }
        return current;
    }

    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    private static readonly object FileLock = new();

    /// <summary>Сколько дней хранить журналы: файлы по дате копятся при каждом запуске.</summary>
    private const int RetentionDays = 30;

    private static bool _retentionApplied;

    /// <summary>Очередь строк на запись в файл.</summary>
    private static readonly BlockingCollection<string> Pending = new();

    static LogService()
    {
        var writer = new Thread(WriteLoop)
        {
            IsBackground = true,
            Name = "WPIC log writer"
        };
        writer.Start();
    }

    public static void Log(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        EntryAdded?.Invoke(line);
        // В очередь, а не в файл: вызывающий поток не ждёт диск.
        if (!Pending.IsAddingCompleted) Pending.Add(line);
    }

    /// <summary>Писатель очереди: единственный поток, который трогает файлы журнала.</summary>
    private static void WriteLoop()
    {
        foreach (var line in Pending.GetConsumingEnumerable())
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                lock (FileLock)
                {
                    ApplyRetention();
                    File.AppendAllText(
                        Path.Combine(LogDirectory, $"log-{DateTime.Now:yyyy-MM-dd}.txt"),
                        line + Environment.NewLine);
                }
            }
            catch
            {
                // журнал не должен ломать работу приложения
            }
        }
    }

    /// <summary>Удаляет журналы старше срока хранения. Выполняется один раз за процесс.</summary>
    private static void ApplyRetention()
    {
        if (_retentionApplied) return;
        _retentionApplied = true;
        DeleteOldLogs(LogDirectory, RetentionDays);
    }

    /// <summary>Удаляет из папки файлы log-*.txt старше retentionDays. Возвращает число удалённых.</summary>
    public static int DeleteOldLogs(string directory, int retentionDays)
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(directory)) return 0;
            var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
            foreach (var file in Directory.EnumerateFiles(directory, "log-*.txt"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoff) continue;
                    File.Delete(file);
                    removed++;
                }
                catch (IOException)
                {
                    // файл занят другим процессом — удалится при следующем запуске
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return removed;
    }
}
