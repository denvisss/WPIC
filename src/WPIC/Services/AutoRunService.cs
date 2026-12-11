using System.IO;
using System.Text;
using WPIC.Models;

namespace WPIC.Services;

/// <summary>Что собирается сделать автопрогон по профилю.</summary>
public sealed class AutoRunPlan
{
    public List<AppPackage> Apps { get; } = new();
    public List<Tweak> Tweaks { get; } = new();
    public List<string> UnknownAppIds { get; } = new();
    public List<string> UnknownTweakIds { get; } = new();
    public List<Tweak> UnsupportedTweaks { get; } = new();

    /// <summary>Встроенные приложения к удалению: найденные на этой машине пакеты.</summary>
    public List<BuiltinApp> Bloat { get; } = new();
    public List<string> MissingBloat { get; } = new();

    public bool IsEmpty => Apps.Count == 0 && Tweaks.Count == 0 && Bloat.Count == 0;

    /// <summary>Человекочитаемый план — показывается в dry-run и в журнале.</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine(L10n.T("autorun.plan.apps", Apps.Count));
        foreach (var app in Apps) sb.AppendLine("  • " + app.Name + "  (" + app.WingetId + ")");
        sb.AppendLine(L10n.T("autorun.plan.tweaks", Tweaks.Count));
        foreach (var tweak in Tweaks) sb.AppendLine("  • " + tweak.Name);
        if (Bloat.Count > 0)
        {
            sb.AppendLine(L10n.T("autorun.plan.bloat", Bloat.Count));
            foreach (var app in Bloat) sb.AppendLine("  • " + app.DisplayName);
        }
        if (MissingBloat.Count > 0)
            sb.AppendLine(L10n.T("autorun.plan.bloatMissing", MissingBloat.Count));
        if (UnknownAppIds.Count > 0)
            sb.AppendLine(L10n.T("autorun.plan.unknownApps", UnknownAppIds.Count, string.Join(", ", UnknownAppIds)));
        if (UnknownTweakIds.Count > 0)
            sb.AppendLine(L10n.T("autorun.plan.unknownTweaks", UnknownTweakIds.Count, string.Join(", ", UnknownTweakIds)));
        if (UnsupportedTweaks.Count > 0)
            sb.AppendLine(L10n.T("autorun.plan.unsupported", UnsupportedTweaks.Count));
        return sb.ToString();
    }
}

/// <summary>
/// Автоматический прогон по профилю: <c>WPIC.exe --profile=office.json</c>.
/// С <c>--dry-run</c> ничего не применяется — только план изменений.
/// Нужен для развёртывания на парк машин и для спокойного пользователя,
/// который сначала хочет посмотреть, что изменится.
/// </summary>
public static class AutoRunService
{
    /// <summary>Собирает план по профилю: находит приложения и твики, отмечает неизвестные.</summary>
    public static async Task<AutoRunPlan> BuildPlanAsync(string profilePath, CancellationToken ct = default)
    {
        var plan = new AutoRunPlan();
        var profile = ProfileService.Load(profilePath);
        if (profile == null)
            throw new InvalidOperationException(L10n.T("profile.error", Path.GetFileName(profilePath)));

        var apps = await ConfigService.LoadAppsAsync().ConfigureAwait(false);
        foreach (var id in profile.Apps)
        {
            var app = apps.Categories
                .SelectMany(c => c.Apps)
                .FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
            if (app == null) plan.UnknownAppIds.Add(id);
            else plan.Apps.Add(app);
        }

        var tweaks = await ConfigService.LoadTweaksAsync().ConfigureAwait(false);
        foreach (var id in profile.Tweaks)
        {
            var tweak = tweaks.Tweaks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (tweak == null) { plan.UnknownTweakIds.Add(id); continue; }
            if (!TweakService.IsSupported(tweak, TweakService.CurrentBuild, TweakService.CurrentEdition))
            {
                plan.UnsupportedTweaks.Add(tweak);
                continue;
            }
            plan.Tweaks.Add(tweak);
        }

        // Встроенные приложения: в профиле хранятся имена пакетов, но удалять можно
        // только то, что реально установлено на этой машине.
        if (profile.Bloat.Count > 0)
        {
            var installed = await BuiltinAppService.ListAsync(ct).ConfigureAwait(false);
            var byName = installed
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var name in profile.Bloat)
            {
                if (byName.TryGetValue(name, out var app) && BuiltinAppService.InCatalog(app.Name))
                    plan.Bloat.Add(app);
                else
                    plan.MissingBloat.Add(name);
            }
        }

        return plan;
    }

    /// <summary>Применяет план: ставит приложения через winget и применяет твики.</summary>
    public static async Task<bool> ExecuteAsync(AutoRunPlan plan, IProgress<string>? log, CancellationToken ct = default)
    {
        var ok = true;

        foreach (var app in plan.Apps)
        {
            foreach (var target in app.InstallTargets)
            {
                log?.Report(L10n.T("winget.log.install", app.Name, target));
                var code = await WingetService.InstallByIdAsync(app.Name, target, log, ct).ConfigureAwait(false);
                if (code != 0)
                {
                    ok = false;
                    log?.Report(L10n.T("autorun.appFailed", app.Name, code));
                }
            }
        }

        if (plan.Tweaks.Count > 0)
        {
            var service = new TweakService(LogService.DataDirectory);
            var backupDir = Path.Combine(service.BackupDirectory,
                DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_" + Guid.NewGuid().ToString("N"));
            foreach (var tweak in plan.Tweaks)
            {
                try
                {
                    log?.Report(L10n.T("tweaks.log.header", tweak.Name));
                    await service.ApplyAsync(tweak, backupDir, log).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ok = false;
                    log?.Report(L10n.T("autorun.tweakFailed", tweak.Name, ex.Message));
                }
            }
        }

        // Удаление встроенных приложений идёт последним: если оно прервётся,
        // приложения и твики уже будут применены.
        foreach (var app in plan.Bloat)
        {
            try
            {
                await BuiltinAppService.RemoveAsync(app, log, removeProvisioned: false, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ok = false;
                log?.Report(L10n.T("autorun.bloatFailed", app.DisplayName, ex.Message));
            }
        }

        return ok;
    }
}
