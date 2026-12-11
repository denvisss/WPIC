using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WPIC.Models;

namespace WPIC.Services;

/// <summary>
/// Работа с winget: установка, поиск, список обновлений, метаданные пакетов,
/// а также определение уже установленных программ по реестру.
/// </summary>
public static class WingetService
{
    public static async Task<bool> IsAvailableAsync() => (await ProbeAsync()).Available;

    /// <summary>Доступность и версия одним запуском: `winget --version` и есть проверка.</summary>
    public static async Task<(bool Available, string? Version)> ProbeAsync(CancellationToken ct = default)
    {
        try
        {
            var (code, lines) = await RunAsync("--version", null, ct);
            if (code != 0) return (false, null);
            var version = lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            return (true, version);
        }
        catch (OperationCanceledException)
        {
            // отмена — это не «winget недоступен»: различаем, чтобы не врать в интерфейсе
            throw;
        }
        catch
        {
            return (false, null);
        }
    }

    // ---------- установка ----------

    public static Task<int> InstallAsync(AppPackage app, IProgress<string>? log, CancellationToken ct = default) =>
        InstallByIdAsync(app.Name, app.WingetId, log, ct);

    public static async Task<int> InstallByIdAsync(string name, string wingetId, IProgress<string>? log, CancellationToken ct = default)
    {
        log?.Report(L10n.T("winget.log.install", name, wingetId));
        var args =
            $"install --id {Quote(wingetId)} -e --silent " +
            "--accept-package-agreements --accept-source-agreements --disable-interactivity";
        var (code, _) = await RunMutationAsync(args, log, ct);
        log?.Report(code == 0
            ? L10n.T("winget.log.installed", name)
            : L10n.T("winget.log.exitCode", name, code));
        ReportService.Add(ReportKind.Install, name, wingetId, code == 0);
        return code;
    }

    /// <summary>Удаляет пакет через winget. 0 — успех; 0x8A150014 означает «пакет не найден».</summary>
    public static async Task<int> UninstallAsync(string name, string wingetId, IProgress<string>? log, CancellationToken ct = default)
    {
        log?.Report(L10n.T("winget.log.uninstall", name, wingetId));
        var args =
            $"uninstall --id {Quote(wingetId)} -e --silent " +
            "--accept-source-agreements --disable-interactivity";
        var (code, _) = await RunMutationAsync(args, log, ct);
        log?.Report(code == 0
            ? L10n.T("winget.log.uninstalled", name)
            : L10n.T("winget.log.exitCode", name, code));
        ReportService.Add(ReportKind.Uninstall, name, wingetId, code == 0);
        return code;
    }

    // ---------- поиск ----------

    public static async Task<List<SearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        var variants = SearchQueryExpander.Expand(query);
        if (variants.Count == 0) return new List<SearchResult>();

        // все варианты запускаются параллельно, результаты сливаются в порядке вариантов
        var searches = variants
            .Select(v => RunAsync($"search {Quote(v)} --disable-interactivity", null, ct))
            .ToArray();

        var results = new List<SearchResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var search in searches)
        {
            var (_, lines) = await search;
            foreach (var r in TableParser.Parse(lines))
            {
                if (!seen.Add(r.Id.Length > 0 ? r.Id : r.Name)) continue;
                results.Add(new SearchResult { Name = r.Name, Id = r.Id, Version = r.Version, Source = r.Source });
            }
        }
        return results;
    }

    // ---------- обновления ----------

    public static async Task<List<UpgradeEntry>> ListUpgradesAsync(CancellationToken ct = default)
    {
        var (code, lines) = await RunAsync("upgrade --disable-interactivity", null, ct);
        if (code != 0)
        {
            // Раньше код возврата игнорировался, и сбой winget выглядел как «обновлений нет».
            LogService.Log(L10n.T("winget.log.upgradeListFailed", code));
            return new List<UpgradeEntry>();
        }
        return TableParser.Parse(lines)
            .Select(r => new UpgradeEntry { Name = r.Name, Id = r.Id, Version = r.Version, Available = r.Extra })
            .ToList();
    }

    public static async Task<int> UpgradeAsync(UpgradeEntry entry, IProgress<string>? log, CancellationToken ct = default)
    {
        log?.Report(L10n.T("winget.log.upgrade", entry.Name, entry.Id, entry.Version, entry.Available));
        var args =
            $"upgrade --id {Quote(entry.Id)} -e --silent --include-unknown " +
            "--accept-package-agreements --accept-source-agreements --disable-interactivity";
        var (code, _) = await RunMutationAsync(args, log, ct);
        log?.Report(code == 0
            ? L10n.T("winget.log.upgraded", entry.Name)
            : L10n.T("winget.log.exitCode", entry.Name, code));
        ReportService.Add(ReportKind.Upgrade, entry.Name, $"{entry.Version} → {entry.Available}", code == 0);
        return code;
    }

    // ---------- метаданные пакета ----------

    /// <summary>
    /// Описание, издатель и домашняя страница пакета (вывод `winget show`).
    /// Разбор не зависит от языка системы: подписи winget локализованы, поэтому
    /// используется структура вывода (см. WingetShowParser).
    /// </summary>
    public static async Task<PackageDetails?> ShowDetailsAsync(string packageId, CancellationToken ct = default)
    {
        var (code, lines) = await RunAsync($"show --id {Quote(packageId)} -e --disable-interactivity", null, ct);
        if (code != 0)
        {
            LogService.Log(L10n.T("winget.log.showFailed", packageId, code));
            return null;
        }

        var details = WingetShowParser.Parse(lines);
        if (details.Description == null && details.Homepage == null)
            LogService.Log(L10n.T("winget.log.showEmpty", packageId));
        return details;
    }

    // ---------- компоненты Windows ----------

    /// <summary>Включает компонент Windows через DISM (например NetFx3). Коды 0 и 3010 — успех.</summary>
    public static async Task<int> EnableWindowsFeatureAsync(string featureName, IProgress<string>? log, CancellationToken ct = default)
    {
        log?.Report(L10n.T("winget.log.feature", featureName));
        var (code, _) = await RunMutationAsync(
            "dism.exe",
            $"/Online /Enable-Feature /FeatureName:{featureName} /All /NoRestart /English",
            log, ct);
        log?.Report(code is 0 or 3010
            ? L10n.T("winget.log.featureDone", featureName)
            : L10n.T("winget.log.exitCode", featureName, code));
        return code;
    }

    // ---------- запуск winget ----------

    /// <summary>Запускает winget и читает его вывод построчно (вывод собирается и передаётся в progress).</summary>
    public static Task<(int ExitCode, IReadOnlyList<string> Lines)> RunAsync(
        string arguments, IProgress<string>? progress, CancellationToken ct = default) =>
        RunProcessAsync(WingetPath(), arguments, progress, ct);

    /// <summary>Команда winget, изменяющая систему: установка, обновление, удаление.</summary>
    private static Task<(int ExitCode, IReadOnlyList<string> Lines)> RunMutationAsync(
        string arguments, IProgress<string>? progress, CancellationToken ct) =>
        RunMutationAsync(WingetPath(), arguments, progress, ct);

    private static string WingetPath()
    {
        var alias = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "winget.exe");
        return System.IO.File.Exists(alias) ? alias : "winget";
    }

    private static async Task<(int ExitCode, IReadOnlyList<string> Lines)> RunProcessAsync(
        string fileName, string arguments, IProgress<string>? progress, CancellationToken ct,
        TimeSpan? timeout = null, TimeSpan? idleTimeout = null)
    {
        var result = await ProcessRunner.RunAsync(
            fileName,
            arguments,
            ct,
            progress is null ? null : progress.Report,
            Encoding.UTF8,
            linePrefix: "  ",
            errorPrefix: "  [!] ",
            timeout: timeout,
            idleTimeout: idleTimeout);
        return (result.ExitCode, result.Lines);
    }

    /// <summary>
    /// Запуск команды, изменяющей систему: установка, обновление, удаление, компонент Windows.
    /// Отдельный предел нужен потому, что такие команды штатно идут дольше запросов.
    /// </summary>
    private static Task<(int ExitCode, IReadOnlyList<string> Lines)> RunMutationAsync(
        string fileName, string arguments, IProgress<string>? progress, CancellationToken ct) =>
        RunProcessAsync(fileName, arguments, progress, ct,
            ProcessRunner.InstallTimeout, ProcessRunner.InstallIdleTimeout);

    /// <summary>
    /// Оборачивает значение в кавычки для командной строки winget.
    /// Кавычки внутри экранируются обратным слэшем: раньше они просто удалялись,
    /// и идентификатор с кавычкой превращался в другой пакет.
    /// </summary>
    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    // ---------- установленные программы ----------

    /// <summary>Идентификаторы установленных пакетов по выводу `winget list` (точное совпадение с wingetId).</summary>
    public static async Task<HashSet<string>> GetInstalledIdsAsync(CancellationToken ct = default)
    {
        try
        {
            var (code, lines) = await RunAsync("list --disable-interactivity", null, ct);
            if (code != 0)
            {
                LogService.Log(L10n.T("winget.log.listFailed", code));
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            return TableParser.Parse(lines)
                .Select(r => r.Id)
                .Where(id => id.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // winget недоступен — останется проверка по реестру
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>Установлено ли приложение: по winget-идентификаторам (все пакеты записи) либо по имени в реестре Uninstall.</summary>
    public static bool IsInstalled(AppPackage pkg, HashSet<string> installedIds, HashSet<string> displayNames)
    {
        var targets = pkg.InstallTargets;
        if (targets.Count > 0 && targets.All(id => installedIds.Contains(id))) return true;
        foreach (var name in displayNames)
        {
            if (string.Equals(name, pkg.Name, StringComparison.OrdinalIgnoreCase)) return true;
            // DisplayName часто содержит суффикс версии/архитектуры: "7-Zip 26.06 (x64 edition)", "Mozilla Firefox (x64 ru)"
            if (name.Length > pkg.Name.Length &&
                name.StartsWith(pkg.Name, StringComparison.OrdinalIgnoreCase) &&
                name[pkg.Name.Length] is ' ' or '(' or '.') return true;
        }
        return false;
    }

    /// <summary>Список установленных программ по ключам реестра Uninstall.</summary>
    public static HashSet<string> GetInstalledDisplayNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new[]
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };
        var bases = new[] { Registry.LocalMachine, Registry.CurrentUser };

        foreach (var baseKey in bases)
        foreach (var root in roots)
        {
            using var key = baseKey.OpenSubKey(root);
            if (key == null) continue;

            foreach (var subName in key.GetSubKeyNames())
            {
                using var sub = key.OpenSubKey(subName);
                if (sub == null) continue;

                var displayName = sub.GetValue("DisplayName") as string;
                if (string.IsNullOrWhiteSpace(displayName)) continue;

                var systemComponent = sub.GetValue("SystemComponent");
                if (systemComponent is int sc && sc == 1) continue; // скрытые записи (обновления и т.п.)

                names.Add(displayName);
            }
        }
        return names;
    }
}
