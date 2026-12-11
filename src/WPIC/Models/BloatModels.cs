namespace WPIC.Models;

/// <summary>
/// Уровень безопасности удаления встроенного приложения. Разделяет две разные
/// опасности, которые раньше смешивались в одном «unsafe»: приложение, ломающее
/// конкретный сценарий, и приложение, после которого Windows не восстановить.
/// </summary>
public static class BloatTier
{
    /// <summary>Ничего не ломается: реклама, игры, OEM-триалы, дубли утилит.</summary>
    public const string Recommended = "recommended";

    /// <summary>Приложение заменяемо: файлы откроются в другом, программу можно вернуть из Store.</summary>
    public const string Optional = "optional";

    /// <summary>Ломает конкретный сценарий — что именно, написано в Impact. Требует разрешения.</summary>
    public const string Caution = "caution";

    /// <summary>Ломает Windows или не восстанавливается: выбор заблокирован навсегда.</summary>
    public const string System = "system";

    /// <summary>
    /// Приводит уровень к текущему набору. Прежние имена (safe / unsafe) приходят
    /// из файлов каталога прошлых версий: safe — безопасно, unsafe — осторожно,
    /// потому что старый список не различал «сломает сценарий» и «сломает Windows».
    /// </summary>
    public static string Normalize(string? tier) => tier?.Trim().ToLowerInvariant() switch
    {
        Recommended or "safe" => Recommended,
        Optional or "" or null => Optional,
        Caution or "unsafe" => Caution,
        System => System,
        _ => Optional
    };

    /// <summary>Все уровни в порядке показа в интерфейсе.</summary>
    public static readonly string[] All = { Recommended, Optional, Caution, System };
}

/// <summary>Одна запись курируемого списка встроенных приложений (configs/bloat.json).</summary>
public class BloatEntry
{
    public string Id { get; set; } = "";

    /// <summary>Понятное название: манифест пакета часто отдаёт служебное имя или пустоту.</summary>
    public string? Name { get; set; }
    public string? NameEn { get; set; }

    /// <summary>Что это за приложение — одна строка, чтобы пользователь узнал его.</summary>
    public string? About { get; set; }
    public string? AboutEn { get; set; }

    /// <summary>Что произойдёт, если удалить. Для caution это причина предупреждения.</summary>
    public string? Impact { get; set; }
    public string? ImpactEn { get; set; }

    /// <summary>recommended | optional | caution | system</summary>
    public string Tier { get; set; } = BloatTier.Optional;

    /// <summary>ads | games | xbox | comms | media | office | tools | ai | phone | oem | thirdparty | system</summary>
    public string Category { get; set; } = "tools";

    /// <summary>Где встречается: win10 / win11. Пусто — в обеих системах.</summary>
    public List<string> Os { get; set; } = new();

    /// <summary>appx — Remove-AppxPackage; winget — winget uninstall для программ вне Store.</summary>
    public string Removal { get; set; } = "appx";

    /// <summary>Предупреждение из каталога прошлых версий; используется, если Impact не задан.</summary>
    public string? Note { get; set; }

    public string NormalizedTier => BloatTier.Normalize(Tier);

    /// <summary>Удаление заблокировано навсегда: система или необратимо.</summary>
    public bool IsSystem => NormalizedTier == BloatTier.System;

    /// <summary>Требует явного разрешения: ломает конкретный сценарий.</summary>
    public bool IsCaution => NormalizedTier == BloatTier.Caution;

    /// <summary>Удаляется через winget, а не Remove-AppxPackage.</summary>
    public bool IsWingetRemoval =>
        string.Equals(Removal, "winget", StringComparison.OrdinalIgnoreCase);

    /// <summary>Приложение есть в этой версии Windows.</summary>
    public bool SupportsOs(bool windows11) =>
        Os.Count == 0 || Os.Contains(windows11 ? "win11" : "win10", StringComparer.OrdinalIgnoreCase);

    /// <summary>Описание на языке интерфейса.</summary>
    public string AboutText(bool english) => (english ? AboutEn : About) ?? About ?? "";

    /// <summary>Последствие удаления на языке интерфейса.</summary>
    public string ImpactText(bool english)
    {
        var text = english ? ImpactEn : Impact;
        text ??= Impact;
        if (string.IsNullOrWhiteSpace(text)) text = Note; // каталог прошлых версий
        return text ?? "";
    }

    /// <summary>Понятное название на языке интерфейса; пусто — брать из манифеста.</summary>
    public string NameText(bool english) => (english ? NameEn : Name) ?? Name ?? "";
}

/// <summary>Именованный набор приложений: «Реклама», «Игры», «Xbox», «OEM-софт».</summary>
public class BloatPreset
{
    public string Key { get; set; } = "";
    public List<string> Ids { get; set; } = new();
}

public class BloatCatalog
{
    /// <summary>Версия формата каталога: 2 — с уровнями recommended/caution и описаниями.</summary>
    public int Version { get; set; }

    public List<BloatEntry> Apps { get; set; } = new();
    public List<BloatPreset> Presets { get; set; } = new();
}
