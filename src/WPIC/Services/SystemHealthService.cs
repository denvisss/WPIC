using System.IO;
using System.Management;
using Microsoft.Win32;

namespace WPIC.Services;

public enum HealthState { Ok, Warning, Problem, Unknown }

/// <summary>Одна проверка состояния системы. FixAppId — запись каталога, которая устраняет проблему.</summary>
public sealed record HealthCheck(string Key, HealthState State, string Detail, string? FixAppId = null);

/// <summary>
/// Проверки «всё ли готово после установки Windows»: активация, свободное место,
/// ожидающая перезагрузка, рантаймы .NET и устройства без драйвера.
/// </summary>
public static class SystemHealthService
{
    /// <summary>Меньше этого объёма на системном диске — предупреждение.</summary>
    private const long LowDiskBytes = 10L * 1024 * 1024 * 1024;

    public static async Task<List<HealthCheck>> RunAllAsync(CancellationToken ct = default)
    {
        var checks = new List<HealthCheck>();
        checks.Add(await Task.Run(CheckActivation, ct));
        checks.Add(CheckDiskSpace());
        checks.Add(CheckPendingReboot());
        checks.Add(CheckDotNet());
        checks.Add(await Task.Run(CheckProblemDevices, ct));
        return checks;
    }

    /// <summary>Активация Windows: LicenseStatus 1 означает «активирована».</summary>
    public static HealthCheck CheckActivation()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, LicenseStatus FROM SoftwareLicensingProduct " +
                "WHERE PartialProductKey IS NOT NULL AND ApplicationId LIKE '55c92734-d682-4d71-983e-d6ec3f16059f'");
            foreach (var obj in searcher.Get())
            {
                using (obj)
                {
                    var status = Convert.ToInt32(obj["LicenseStatus"] ?? 0);
                    var name = obj["Name"] as string ?? "Windows";
                    return status switch
                    {
                        1 => new HealthCheck("health.activation", HealthState.Ok, L10n.T("health.activation.ok", name)),
                        0 => new HealthCheck("health.activation", HealthState.Problem, L10n.T("health.activation.notActivated")),
                        _ => new HealthCheck("health.activation", HealthState.Warning, L10n.T("health.activation.other", status))
                    };
                }
            }
            return new HealthCheck("health.activation", HealthState.Unknown, L10n.T("health.activation.unknown"));
        }
        catch (Exception ex)
        {
            return new HealthCheck("health.activation", HealthState.Unknown, ex.Message);
        }
    }

    /// <summary>Свободное место на системном диске.</summary>
    public static HealthCheck CheckDiskSpace()
    {
        try
        {
            var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
            var drive = new DriveInfo(root);
            var freeGb = drive.AvailableFreeSpace / 1024.0 / 1024 / 1024;
            var totalGb = drive.TotalSize / 1024.0 / 1024 / 1024;
            var detail = L10n.T("health.disk.detail", drive.Name.TrimEnd('\\'), freeGb, totalGb);
            var state = drive.AvailableFreeSpace < LowDiskBytes ? HealthState.Warning : HealthState.Ok;
            return new HealthCheck("health.disk", state, detail);
        }
        catch (Exception ex)
        {
            return new HealthCheck("health.disk", HealthState.Unknown, ex.Message);
        }
    }

    /// <summary>Windows ждёт перезагрузки после обновлений или установки компонентов.</summary>
    public static HealthCheck CheckPendingReboot()
    {
        var pending = new List<string>();
        try
        {
            // Ключи закрываем сразу: иначе хэндлы RegistryKey висели до сборки мусора.
            using (var cbs = Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                if (cbs != null) pending.Add("CBS");

            using (var update = Registry.LocalMachine.OpenSubKey(
                       @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                if (update != null) pending.Add("WindowsUpdate");

            using (var session = Registry.LocalMachine.OpenSubKey(
                       @"SYSTEM\CurrentControlSet\Control\Session Manager"))
                if (session?.GetValue("PendingFileRenameOperations") != null) pending.Add("PendingFileRename");
        }
        catch (Exception ex)
        {
            return new HealthCheck("health.reboot", HealthState.Unknown, ex.Message);
        }

        return pending.Count == 0
            ? new HealthCheck("health.reboot", HealthState.Ok, L10n.T("health.reboot.ok"))
            : new HealthCheck("health.reboot", HealthState.Warning, L10n.T("health.reboot.pending", string.Join(", ", pending)));
    }

    /// <summary>Установлены ли .NET Framework 4.8 и .NET 8 Desktop Runtime.</summary>
    public static HealthCheck CheckDotNet()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full");
            var release = key?.GetValue("Release") is int value ? value : 0;
            var frameworkOk = release >= 528040;
            var framework = frameworkOk
                ? L10n.T("health.dotnet.framework", "4.8")
                : release > 0
                    ? L10n.T("health.dotnet.frameworkOld", "4.8")
                    : L10n.T("health.dotnet.frameworkMissing");

            var desktopRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            var hasDesktop8 = Directory.Exists(desktopRoot) &&
                              Directory.EnumerateDirectories(desktopRoot).Any(d =>
                                  Path.GetFileName(d).StartsWith("8.", StringComparison.Ordinal));

            var detail = framework + " · " + L10n.T(hasDesktop8 ? "health.dotnet.desktopOk" : "health.dotnet.desktopMissing");
            var state = frameworkOk ? HealthState.Ok : HealthState.Warning;

            // Недостающий компонент можно поставить прямо из каталога приложений:
            // раньше проверка сообщала о проблеме, но не предлагала ничего сделать.
            var fix = !frameworkOk ? "dotnet-framework" : !hasDesktop8 ? "dotnet-desktop" : null;
            return new HealthCheck("health.dotnet", state, detail, fix);
        }
        catch (Exception ex)
        {
            return new HealthCheck("health.dotnet", HealthState.Unknown, ex.Message);
        }
    }

    /// <summary>Устройства с ошибкой драйвера.</summary>
    public static HealthCheck CheckProblemDevices()
    {
        try
        {
            var problems = DriverService.GetProblemDevices();
            return problems.Count == 0
                ? new HealthCheck("health.devices", HealthState.Ok, L10n.T("health.devices.ok"))
                : new HealthCheck("health.devices", HealthState.Warning,
                    L10n.T("health.devices.problems", problems.Count,
                        string.Join(", ", problems.Take(3).Select(p => p.Name))));
        }
        catch (Exception ex)
        {
            return new HealthCheck("health.devices", HealthState.Unknown, ex.Message);
        }
    }

    /// <summary>Локализованное название проверки по её ключу.</summary>
    public static string TitleOf(string key) => L10n.T(key + ".title");
}
