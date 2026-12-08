namespace WPIC;

/// <summary>
/// Аргументы командной строки.
/// Кроме отладочных переопределений поддерживается автоматический прогон
/// по профилю: --profile=путь (применить набор) и --dry-run (только показать).
/// </summary>
public static class AppArgs
{
    public static string? ThemeOverride { get; private set; }
    public static string? LangOverride { get; private set; }
    public static string? SearchQuery { get; private set; }

    /// <summary>Путь к профилю для автоматического прогона.</summary>
    public static string? ProfilePath { get; private set; }

    /// <summary>Показывать, что изменится, ничего не применяя.</summary>
    public static bool DryRun { get; private set; }

    /// <summary>Автоматический прогон включён (профиль задан).</summary>
    public static bool AutoRun => ProfilePath != null;

    public static void Parse(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.StartsWith("--theme=", StringComparison.OrdinalIgnoreCase))
                ThemeOverride = arg[8..].ToLowerInvariant();
            else if (arg.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                LangOverride = arg[7..].ToLowerInvariant();
            else if (arg.StartsWith("--search=", StringComparison.OrdinalIgnoreCase))
                SearchQuery = Uri.UnescapeDataString(arg[9..]);
            else if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                ProfilePath = arg[10..].Trim('"');
            else if (arg.Equals("--dry-run", StringComparison.OrdinalIgnoreCase))
                DryRun = true;
        }
    }
}
