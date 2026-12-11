using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using WPIC.Models;

namespace WPIC.Services;

public class BuiltinApp
{
    public string Name { get; set; } = "";
    public string PackageFullName { get; set; } = "";
    public string PackageFamilyName { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public bool NonRemovable { get; set; }
    public string DisplayName { get; set; } = "";
    public DateTime? InstallDate { get; set; }
    public string? IconPath { get; set; }

    /// <summary>
    /// Программа вне Store (Edge, OneDrive): не видна в Get-AppxPackage,
    /// проверяется и удаляется через winget.
    /// </summary>
    public bool IsWinget { get; set; }
}

public class RemovedAppRecord
{
    public string Name { get; set; } = "";
    public string PackageFullName { get; set; } = "";
    public string PackageFamilyName { get; set; } = "";
    public DateTime RemovedUtc { get; set; }

    /// <summary>Удалено через winget: возвращается командой winget install, а не Add-AppxPackage.</summary>
    public bool IsWinget { get; set; }
}

public class ProvisionedPackage
{
    public string DisplayName { get; set; } = "";
    public string PackageName { get; set; } = "";
}

/// <summary>
/// Курируемый список встроенных UWP-приложений Windows: показываются только установленные
/// приложения из каталога (Appx, Main-пакеты). Удаление для текущего пользователя с проверкой
/// факта удаления, опционально вместе с provisioned-пакетом; восстановление из встроенного
/// образа Windows. Удалённые через WPIC приложения запоминаются в bloat-removed.json.
/// </summary>
public static class BuiltinAppService
{
    private static string RemovedFile => Path.Combine(LogService.DataDirectory, "bloat-removed.json");

    /// <summary>
    /// Курируемый каталог встроенных приложений из configs/bloat.json.
    /// safe — удаляется безопасно, optional — решение осознанное,
    /// unsafe — ломает систему, удаление заблокировано до явного разрешения.
    /// </summary>
    private static readonly Lazy<BloatCatalog> Bloat = new(LoadBloatCatalog);

    private static BloatCatalog LoadBloatCatalog()
    {
        try
        {
            return ConfigService.LoadBloat();
        }
        catch (Exception ex)
        {
            LogService.Log(L10n.T("bloat.log.catalogError", ex.Message));
            return new BloatCatalog();
        }
    }

    private static readonly Dictionary<string, BloatEntry> Entries = BuildEntries();

    private static Dictionary<string, BloatEntry> BuildEntries()
    {
        var map = new Dictionary<string, BloatEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Bloat.Value.Apps)
            if (entry.Id.Length > 0) map[entry.Id] = entry;
        return map;
    }

    public static IReadOnlyCollection<string> Catalog => Entries.Keys.ToList();

    public static IReadOnlyList<BloatPreset> Presets => Bloat.Value.Presets;

    /// <summary>Запись каталога для пакета; null — пакета в каталоге нет.</summary>
    public static BloatEntry? EntryOf(string packageName) =>
        Entries.TryGetValue(packageName, out var entry) ? entry : null;

    public static bool InCatalog(string packageName) => Entries.ContainsKey(packageName);

    /// <summary>Уровень записи каталога; вне каталога — optional.</summary>
    public static string TierOf(string packageName) =>
        EntryOf(packageName)?.NormalizedTier ?? BloatTier.Optional;

    /// <summary>Удаление заблокировано навсегда: ломает Windows или не восстанавливается.</summary>
    public static bool IsBlocked(string packageName) => TierOf(packageName) == BloatTier.System;

    /// <summary>Требует явного разрешения: ломает конкретный сценарий.</summary>
    public static bool NeedsPermission(string packageName) => TierOf(packageName) == BloatTier.Caution;

    /// <summary>Совместимость с прежним вызовом: «опасное» значит требующее разрешения.</summary>
    public static bool IsUnsafe(string packageName) => NeedsPermission(packageName);

    /// <summary>Насколько безопасно удалять приложение: green | yellow | red.</summary>
    public static string RiskOf(string packageName) => TierOf(packageName) switch
    {
        BloatTier.Recommended => "green",
        BloatTier.Optional => "yellow",
        _ => "red"
    };

    /// <summary>Приложение из этой версии Windows; записи для другой системы не показываем.</summary>
    public static bool SupportsCurrentOs(string packageName)
    {
        var entry = EntryOf(packageName);
        return entry == null || entry.SupportsOs(DriverPackService.IsWindows11);
    }

    /// <summary>Язык интерфейса английский: выбирает En-варианты текстов каталога.</summary>
    public static bool EnglishUi => string.Equals(L10n.CurrentLanguage, "en", StringComparison.OrdinalIgnoreCase);

    /// <summary>Идентификаторы пресета; пусто, если пресета нет.</summary>
    public static IReadOnlyList<string> PresetIds(string key) =>
        Presets.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase))?.Ids
        ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// <summary>Оставляет только приложения из каталога; из нескольких версий берёт новейшую.</summary>
    public static List<BuiltinApp> MatchCatalog(List<BuiltinApp> packages) =>
        packages.Where(p => InCatalog(p.Name))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(PackageVersion).First())
            .ToList();

    private static Version PackageVersion(BuiltinApp app)
    {
        var parts = app.PackageFullName.Split('_');
        return parts.Length > 1 && Version.TryParse(parts[1], out var version) ? version : new Version(0, 0);
    }

    public static async Task<List<BuiltinApp>> ListAsync(CancellationToken ct = default)
    {
        const string script =
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
            "Get-AppxPackage -PackageTypeFilter Main | " +
            "Select-Object Name, PackageFullName, PackageFamilyName, InstallLocation, NonRemovable | " +
            "ConvertTo-Json -Depth 3";
        var json = await RunPowerShellAsync(script, ct);
        var apps = MatchCatalog(ParsePackages(json))
            .Where(a => SupportsCurrentOs(a.Name))
            .ToList();
        foreach (var app in apps)
        {
            var (displayName, iconPath) = ReadManifest(app.InstallLocation);
            // Понятное название из каталога важнее манифеста: манифест часто отдаёт
            // служебное имя вроде Microsoft.BingNews или пустую строку.
            var catalogName = EntryOf(app.Name)?.NameText(EnglishUi);
            app.DisplayName = !string.IsNullOrWhiteSpace(catalogName)
                ? catalogName!
                : ResolveDisplayName(app.PackageFullName, displayName) ?? FriendlyName(app);
            app.IconPath = iconPath;
            try
            {
                if (Directory.Exists(app.InstallLocation))
                    app.InstallDate = Directory.GetCreationTime(app.InstallLocation);
            }
            catch
            {
                // дата не критична
            }
        }

        apps.AddRange(await ListDesktopEntriesAsync(ct));
        return apps.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Программы вне Store (Edge, OneDrive) не видны в Get-AppxPackage: их присутствие
    /// проверяется через winget, а удаление идёт командой winget uninstall.
    /// Без этого записи таких приложений в каталоге были бы нерабочими.
    /// </summary>
    private static async Task<List<BuiltinApp>> ListDesktopEntriesAsync(CancellationToken ct)
    {
        var entries = Bloat.Value.Apps
            .Where(e => e.IsWingetRemoval && e.SupportsOs(DriverPackService.IsWindows11))
            .ToList();
        if (entries.Count == 0) return new List<BuiltinApp>();

        HashSet<string> installed;
        try
        {
            installed = await WingetService.GetInstalledIdsAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // winget недоступен — показывать нечего, раздел работает без этих записей
            return new List<BuiltinApp>();
        }
        if (installed.Count == 0) return new List<BuiltinApp>();

        return entries
            .Where(entry => installed.Contains(entry.Id))
            .Select(entry => new BuiltinApp
            {
                Name = entry.Id,
                DisplayName = entry.NameText(EnglishUi) is { Length: > 0 } name ? name : entry.Id,
                IsWinget = true
            })
            .ToList();
    }

    /// <summary>ConvertTo-Json отдаёт объект для одного пакета и массив для нескольких.</summary>
    public static List<BuiltinApp> ParsePackages(string json)
    {
        json = json.Trim();
        if (json.Length == 0) return new List<BuiltinApp>();
        try
        {
            if (json.StartsWith("["))
                return JsonSerializer.Deserialize<List<BuiltinApp>>(json, Json.Options) ?? new List<BuiltinApp>();
            var single = JsonSerializer.Deserialize<BuiltinApp>(json, Json.Options);
            return single == null ? new List<BuiltinApp>() : new List<BuiltinApp> { single };
        }
        catch (JsonException)
        {
            return new List<BuiltinApp>();
        }
    }

    /// <summary>AppxManifest.xml: понятное имя и путь к иконке из uap:VisualElements.</summary>
    public static (string? DisplayName, string? IconPath) ReadManifest(string installLocation)
    {
        try
        {
            var manifest = Path.Combine(installLocation, "AppxManifest.xml");
            if (!File.Exists(manifest)) return (null, null);
            var doc = XDocument.Load(manifest);
            XNamespace uap = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
            var visual = doc.Descendants(uap + "VisualElements").FirstOrDefault();
            if (visual == null) return (null, null);

            var name = (string?)visual.Attribute("DisplayName");

            var icon = (string?)visual.Attribute("Square44x44List")
                       ?? (string?)visual.Attribute("Square44x44Logo")
                       ?? (string?)visual.Attribute("Square150x150Logo");
            return (name, ResolveIcon(installLocation, icon));
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>ms-resource:… разрешается в локализованное имя через PRI пакета (shlwapi).</summary>
    public static string? ResolveDisplayName(string packageFullName, string? manifestName)
    {
        if (string.IsNullOrEmpty(manifestName)) return null;
        if (!manifestName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return manifestName;
        var candidates = new List<string> { manifestName };
        // голое имя ресурса в PRI лежит под префиксом Resources/
        if (!manifestName.Contains('/'))
            candidates.Add("ms-resource:Resources/" + manifestName["ms-resource:".Length..]);
        foreach (var candidate in candidates)
        {
            var source = "@{" + packageFullName + "? " + candidate + "}";
            var buffer = new StringBuilder(512);
            if (SHLoadIndirectString(source, buffer, buffer.Capacity, IntPtr.Zero) == 0 && buffer.Length > 0)
                return buffer.ToString();
        }
        return null;
    }

    /// <summary>Пакеты системных компонентов называются GUID — имя берётся из папки установки.</summary>
    private static string FriendlyName(BuiltinApp app)
    {
        if (!Regex.IsMatch(app.Name, "^[0-9a-fA-F]{8}-")) return Prettify(app.Name);
        var stem = Path.GetFileName(app.InstallLocation.TrimEnd('\\', '/')).Split('_')[0];
        foreach (var prefix in new[] { "Microsoft.Windows.", "Microsoft." })
            if (stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                stem = stem[prefix.Length..];
                break;
            }
        return Prettify(stem);
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

    private static string? ResolveIcon(string installLocation, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return null;
        var full = Path.Combine(installLocation, relative.Replace('/', '\\'));
        if (File.Exists(full)) return full;

        // в манифесте часто указан базовый файл, а на диске лежат scale/contrast-варианты
        try
        {
            var dir = Path.GetDirectoryName(full);
            if (dir == null || !Directory.Exists(dir)) return null;
            var baseName = Path.GetFileNameWithoutExtension(full);
            var candidates = Directory.GetFiles(dir, baseName + "*.*")
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                .ToList();
            return candidates.FirstOrDefault(f => f.Contains("scale-200", StringComparison.OrdinalIgnoreCase))
                   ?? candidates.FirstOrDefault(f => f.Contains("scale-100", StringComparison.OrdinalIgnoreCase))
                   ?? candidates.FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Microsoft.WindowsCalculator → Windows Calculator.</summary>
    public static string Prettify(string packageName)
    {
        if (DisplayOverrides.TryGetValue(packageName, out var known)) return known;
        var last = packageName.Split('.').Last();
        last = Regex.Replace(last, "(?<=[a-z0-9])(?=[A-Z])", " ");
        last = Regex.Replace(last, "(?<=[A-Za-z])(?=[0-9])", " ");
        return last;
    }

    private static readonly Dictionary<string, string> DisplayOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.549981C3F5F10"] = "Cortana",
        ["Microsoft.MicrosoftEdge.Stable"] = "Microsoft Edge",
        ["Microsoft.MicrosoftEdge"] = "Microsoft Edge",
        ["MicrosoftWindows.Client.WebExperience"] = "Windows Widgets",
        ["MicrosoftCorporationII.QuickAssist"] = "Quick Assist",
        ["Microsoft.WindowsNotepad"] = "Notepad",
        ["Microsoft.WindowsTerminal"] = "Windows Terminal",
        ["Microsoft.Paint"] = "Paint",
        ["Microsoft.ScreenSketch"] = "Snipping Tool",
        ["Microsoft.Todos"] = "Microsoft To Do",
        ["Microsoft.PowerAutomateDesktop"] = "Power Automate",
        ["Microsoft.OutlookForWindows"] = "Outlook",
        ["Microsoft.Windows.DevHome"] = "Dev Home",
        ["Microsoft.BingSearch"] = "Bing Search",
        ["Microsoft.LinkedIn"] = "LinkedIn",
        ["Microsoft.Windows.Cortana"] = "Cortana",
        ["microsoft.windowscommunicationsapps"] = "Mail & Calendar",
        ["Microsoft.GamingApp"] = "Xbox",
        ["MicrosoftCorporationII.MicrosoftFamily"] = "Family Safety",
        ["Microsoft.HEIFImageExtension"] = "HEIF Image Extension",
        ["Microsoft.HEVCVideoExtension"] = "HEVC Video Extension",
        ["Microsoft.VP9VideoExtensions"] = "VP9 Video Extensions",
        ["Microsoft.WebpImageExtension"] = "Webp Image Extension",
        ["Microsoft.RawImageExtension"] = "Raw Image Extension",
        ["Microsoft.WebMediaExtensions"] = "Web Media Extensions"
    };
    public static List<RemovedAppRecord> LoadRemoved()
    {
        try
        {
            if (File.Exists(RemovedFile))
                return JsonSerializer.Deserialize<List<RemovedAppRecord>>(File.ReadAllText(RemovedFile), Json.Options)
                       ?? new List<RemovedAppRecord>();
        }
        catch
        {
            // повреждённый журнал не критичен
        }
        return new List<RemovedAppRecord>();
    }

    private static void SaveRemoved(List<RemovedAppRecord> records)
    {
        Directory.CreateDirectory(LogService.DataDirectory);
        // Атомарная запись: падение посреди сохранения не должно терять
        // журнал уже удалённых приложений (иначе они «исчезали» из списка восстановления).
        var temporary = RemovedFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(records, Json.Options));
        File.Move(temporary, RemovedFile, overwrite: true);
    }

    public static async Task RemoveAsync(BuiltinApp app, IProgress<string>? log = null, bool removeProvisioned = false, CancellationToken ct = default)
    {
        // Программы вне Store удаляются своим способом: Remove-AppxPackage их не видит.
        if (app.IsWinget)
        {
            await RemoveDesktopAsync(app, log, ct);
            return;
        }

        log?.Report(L10n.T("bloat.log.removing", app.DisplayName));
        try
        {
            var script =
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                $"Remove-AppxPackage -Package '{Escape(app.PackageFullName)}' -ErrorAction Stop";
            await RunPowerShellAsync(script, ct);

            // Remove-AppxPackage может завершиться успешно, не удалив пакет, — проверяем факт
            var check =
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                $"if (Get-AppxPackage | Where-Object {{ $_.PackageFullName -eq '{Escape(app.PackageFullName)}' }}) {{ 'present' }}";
            if ((await RunPowerShellAsync(check, ct)).Contains("present"))
                throw new InvalidOperationException(L10n.T("bloat.err.stillPresent"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportService.Add(ReportKind.BloatRemove, app.DisplayName, ex.Message, false);
            throw;
        }

        SaveRemoval(new RemovedAppRecord
        {
            Name = app.Name,
            PackageFullName = app.PackageFullName,
            PackageFamilyName = app.PackageFamilyName,
            RemovedUtc = DateTime.UtcNow
        });
        log?.Report(L10n.T("bloat.log.removed", app.DisplayName));
        ReportService.Add(ReportKind.BloatRemove, app.DisplayName,
            removeProvisioned ? L10n.T("report.detail.provisioned") : "", true);

        if (removeProvisioned)
            await RemoveProvisionedAsync(app.Name, log, ct);
    }

    /// <summary>Удаление программы вне Store через winget с проверкой факта удаления.</summary>
    private static async Task RemoveDesktopAsync(BuiltinApp app, IProgress<string>? log, CancellationToken ct)
    {
        log?.Report(L10n.T("bloat.log.removing", app.DisplayName));
        try
        {
            var code = await WingetService.UninstallAsync(app.DisplayName, app.Name, log, ct);
            if (code != 0)
                throw new InvalidOperationException(L10n.T("bloat.err.wingetExit", code));

            var still = await WingetService.GetInstalledIdsAsync(ct);
            if (still.Contains(app.Name))
                throw new InvalidOperationException(L10n.T("bloat.err.stillPresent"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportService.Add(ReportKind.BloatRemove, app.DisplayName, ex.Message, false);
            throw;
        }

        SaveRemoval(new RemovedAppRecord
        {
            Name = app.Name,
            RemovedUtc = DateTime.UtcNow,
            IsWinget = true
        });
        log?.Report(L10n.T("bloat.log.removed", app.DisplayName));
        ReportService.Add(ReportKind.BloatRemove, app.DisplayName, "", true);
    }

    /// <summary>Запоминает удаление, чтобы приложение можно было показать в списке и вернуть.</summary>
    private static void SaveRemoval(RemovedAppRecord record)
    {
        var records = LoadRemoved();
        records.RemoveAll(r => r.IsWinget == record.IsWinget &&
            (record.IsWinget
                ? string.Equals(r.Name, record.Name, StringComparison.OrdinalIgnoreCase)
                : string.Equals(r.PackageFamilyName, record.PackageFamilyName, StringComparison.OrdinalIgnoreCase)));
        records.Add(record);
        SaveRemoved(records);
    }

    /// <summary>Удаляет provisioned-пакет, чтобы приложение не ставилось новым пользователям.</summary>
    private static async Task RemoveProvisionedAsync(string appName, IProgress<string>? log, CancellationToken ct)
    {
        try
        {
            const string listScript =
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                "Get-AppxProvisionedPackage -Online | Select-Object DisplayName, PackageName | ConvertTo-Json -Depth 3";
            var match = MatchProvisioned(ParseProvisioned(await RunPowerShellAsync(listScript, ct)), appName);
            if (match == null)
            {
                log?.Report(L10n.T("bloat.log.provisionedNone", appName));
                return;
            }
            var script =
                "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                $"Remove-AppxProvisionedPackage -Online -PackageName '{Escape(match.PackageName)}' -ErrorAction Stop | Out-Null";
            await RunPowerShellAsync(script, ct);
            log?.Report(L10n.T("bloat.log.provisionedRemoved", appName));
        }
        catch (Exception ex)
        {
            // приложение уже удалено для текущего пользователя; provisioned — дополнительная опция
            log?.Report(L10n.T("bloat.log.provisionedError", appName, ex.Message));
        }
    }

    public static List<ProvisionedPackage> ParseProvisioned(string json)
    {
        json = json.Trim();
        if (json.Length == 0) return new List<ProvisionedPackage>();
        try
        {
            if (json.StartsWith("["))
                return JsonSerializer.Deserialize<List<ProvisionedPackage>>(json, Json.Options) ?? new List<ProvisionedPackage>();
            var single = JsonSerializer.Deserialize<ProvisionedPackage>(json, Json.Options);
            return single == null ? new List<ProvisionedPackage>() : new List<ProvisionedPackage> { single };
        }
        catch (JsonException)
        {
            return new List<ProvisionedPackage>();
        }
    }

    public static ProvisionedPackage? MatchProvisioned(List<ProvisionedPackage> packages, string appName) =>
        packages.FirstOrDefault(p => string.Equals(p.DisplayName, appName, StringComparison.OrdinalIgnoreCase));

    public static async Task RestoreAsync(RemovedAppRecord record, IProgress<string>? log = null, CancellationToken ct = default)
    {
        var display = EntryOf(record.Name)?.NameText(EnglishUi) is { Length: > 0 } catalogName
            ? catalogName
            : Prettify(record.Name);
        log?.Report(L10n.T("bloat.log.restoring", display));
        try
        {
            if (record.IsWinget)
            {
                // Программа вне Store возвращается установкой через winget.
                var code = await WingetService.InstallByIdAsync(display, record.Name, log, ct);
                if (code != 0) throw new InvalidOperationException(L10n.T("bloat.err.wingetExit", code));
            }
            else
            {
                var script =
                    "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                    $"Add-AppxPackage -RegisterByFamilyName -MainPackage '{Escape(record.PackageFamilyName)}' -ErrorAction Stop";
                await RunPowerShellAsync(script, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportService.Add(ReportKind.BloatRestore, display, ex.Message, false);
            throw;
        }

        var records = LoadRemoved();
        records.RemoveAll(r => record.IsWinget
            ? r.IsWinget && string.Equals(r.Name, record.Name, StringComparison.OrdinalIgnoreCase)
            : !r.IsWinget && string.Equals(r.PackageFamilyName, record.PackageFamilyName, StringComparison.OrdinalIgnoreCase));
        SaveRemoved(records);
        log?.Report(L10n.T("bloat.log.restored", display));
        ReportService.Add(ReportKind.BloatRestore, display, "", true);
    }

    private static string Escape(string value) => value.Replace("'", "''");

    private static async Task<string> RunPowerShellAsync(string script, CancellationToken ct)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var result = await ProcessRunner.RunAsync(
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded },
            ct,
            encoding: Encoding.UTF8);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.ErrorOutput.Trim().Length > 0
                ? result.ErrorOutput.Trim()
                : L10n.T("bloat.err.psExit", result.ExitCode));
        return result.StandardOutput;
    }
}
