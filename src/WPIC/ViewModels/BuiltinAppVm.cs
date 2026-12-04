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
    public string Name => App?.DisplayName ?? BuiltinAppService.Prettify(Record!.Name);
    public string Risk => BuiltinAppService.RiskOf(PackageName);
    public bool IsSelectable => IsInstalled ? !App!.NonRemovable : true;

    /// <summary>Запись каталога: уровень, категория и предупреждение об удалении.</summary>
    public BloatEntry? Entry => BuiltinAppService.EntryOf(PackageName);

    /// <summary>Удаление опасно для системы — выбор заблокирован, пока не разрешено явно.</summary>
    public bool IsUnsafe => Entry?.IsUnsafe == true;

    /// <summary>Чем опасно удаление этого пакета (пусто, если безопасно).</summary>
    public string Warning => Entry?.Note ?? "";

    public bool HasWarning => Warning.Length > 0;

    /// <summary>
    /// Включён ли режим «разрешить опасное». Даже при нём галочка ставится
    /// только после отдельного подтверждения — см. BuiltinAppsTab.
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
    public bool CanSelect => IsSelectable && (!IsUnsafe || _allowUnsafe);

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
        ? App!.NonRemovable ? L10n.T("bloat.status.nonRemovable") : L10n.T("bloat.status.installed")
        : L10n.T("bloat.status.removed");

    public string RiskLabel => L10n.T("tweaks.risk." + Risk);

    public string Group => IsInstalled ? L10n.T("bloat.group.installed") : L10n.T("bloat.group.removed");

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value && CanSelect);
    }

    /// <summary>Категория каталога: news, games, oem… Пусто для записей вне каталога.</summary>
    public string Category => Entry?.Category ?? "";

    public string CategoryName
    {
        get
        {
            var category = Category;
            if (category.Length == 0) return "";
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