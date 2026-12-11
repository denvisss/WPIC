using System.Globalization;
using System.IO;
using System.Windows.Media;
using WPIC.Models;
using WPIC.Services;

namespace WPIC.ViewModels;

public class BuiltinAppVm : ObservableObject
{
    public BuiltinAppVm(BuiltinApp app)
    {
        App = app;
        Icon = LoadIcon(app.IconPath);
    }

    public BuiltinAppVm(RemovedAppRecord record) => Record = record;

    public BuiltinApp? App { get; }
    public RemovedAppRecord? Record { get; }
    public bool IsInstalled => App != null;
    public string PackageName => App?.Name ?? Record!.Name;

    /// <summary>Название: из каталога, иначе из манифеста, иначе из имени пакета.</summary>
    public string Name
    {
        get
        {
            var catalogName = Entry?.NameText(BuiltinAppService.EnglishUi);
            if (!string.IsNullOrWhiteSpace(catalogName)) return catalogName!;
            if (IsInstalled) return App!.DisplayName.Length > 0 ? App.DisplayName : PackageName;
            return BuiltinAppService.Prettify(PackageName);
        }
    }

    /// <summary>green | yellow | red — цвет индикатора опасности.</summary>
    public string Risk => BuiltinAppService.RiskOf(PackageName);

    /// <summary>recommended | optional | caution | system.</summary>
    public string Tier => BuiltinAppService.TierOf(PackageName);

    /// <summary>Удаление заблокировано навсегда: приложение системное или не восстанавливается.</summary>
    public bool IsBlocked => BuiltinAppService.IsBlocked(PackageName);

    /// <summary>Удаление ломает конкретный сценарий и требует явного разрешения.</summary>
    public bool NeedsPermission => BuiltinAppService.NeedsPermission(PackageName);

    /// <summary>Пакет помечен системой как неудаляемый (NonRemovable в манифесте).</summary>
    public bool IsSelectable => IsInstalled ? !App!.NonRemovable && !IsBlocked : true;

    /// <summary>Запись каталога: уровень, категория и описание.</summary>
    public BloatEntry? Entry => BuiltinAppService.EntryOf(PackageName);

    /// <summary>Что это за приложение.</summary>
    public string About => Entry?.AboutText(BuiltinAppService.EnglishUi) ?? "";

    public bool HasAbout => About.Length > 0;

    /// <summary>Что произойдёт при удалении — главное, что нужно прочитать перед галочкой.</summary>
    public string Impact => Entry?.ImpactText(BuiltinAppService.EnglishUi) ?? "";

    public bool HasImpact => Impact.Length > 0;

    /// <summary>Совместимость с прежним именем: предупреждение об удалении.</summary>
    public string Warning => Impact;
    public bool HasWarning => HasImpact;

    /// <summary>
    /// Включён ли режим «разрешить рискованное». Даже при нём галочка ставится
    /// только после отдельного подтверждения — см. BuiltinAppsTab.
    /// Системные записи этот режим не открывает никогда.
    /// </summary>
    private bool _allowUnsafe;
    public bool AllowUnsafe
    {
        get => _allowUnsafe;
        set
        {
            if (!Set(ref _allowUnsafe, value)) return;
            Raise(nameof(CanSelect));
            if (!CanSelect) IsSelected = false;
        }
    }

    /// <summary>Можно ли отметить галочку прямо сейчас.</summary>
    public bool CanSelect => IsSelectable && (!NeedsPermission || _allowUnsafe);

    public ImageSource? Icon { get; }

    public string DateText
    {
        get
        {
            var culture = CultureInfo.GetCultureInfo(L10n.CurrentLanguage == "ru" ? "ru-RU" : "en-US");
            if (IsInstalled)
                return App!.InstallDate is { } installed
                    ? L10n.T("bloat.date.installed", installed.ToString("d", culture))
                    : "";
            return L10n.T("bloat.date.removed", Record!.RemovedUtc.ToLocalTime().ToString("d", culture));
        }
    }

    public string Status => IsInstalled
        ? IsBlocked ? L10n.T("bloat.status.system")
            : App!.NonRemovable ? L10n.T("bloat.status.nonRemovable")
            : L10n.T("bloat.status.installed")
        : L10n.T("bloat.status.removed");

    /// <summary>Подпись уровня опасности: «безопасно», «по желанию», «осторожно», «не удалять».</summary>
    public string RiskLabel => L10n.T("bloat.tier." + Tier);

    public string Group => IsInstalled ? L10n.T("bloat.group.installed") : L10n.T("bloat.group.removed");

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value && CanSelect);
    }

    /// <summary>Категория каталога: ads, games, oem… Пусто для записей вне каталога.</summary>
    public string Category => Entry?.Category ?? "";

    /// <summary>Приложение, которого нет в каталоге: мы не знаем, что это и чем грозит удаление.</summary>
    public bool IsUncatalogued => Entry == null && IsInstalled;

    public string CategoryName
    {
        get
        {
            var category = Category;
            if (category.Length == 0) return L10n.T("bloat.cat.unknown");
            var key = "bloat.cat." + category;
            var text = L10n.T(key);
            return text == key ? category : text;
        }
    }

    public void RefreshLanguage() => Raise(null);

    private static ImageSource? LoadIcon(string? path)
    {
        if (path == null || !File.Exists(path)) return null;
        try
        {
            return IconService.ToImageSource(File.ReadAllBytes(path));
        }
        catch
        {
            return null;
        }
    }
}
