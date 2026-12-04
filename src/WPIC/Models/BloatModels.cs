namespace WPIC.Models;

/// <summary>Уровень безопасности удаления встроенного приложения.</summary>
public static class BloatTier
{
    public const string Safe = "safe";
    public const string Optional = "optional";
    public const string Unsafe = "unsafe";
}

/// <summary>Одна запись курируемого списка встроенных приложений (configs/bloat.json).</summary>
public class BloatEntry
{
    public string Id { get; set; } = "";
    /// <summary>safe | optional | unsafe</summary>
    public string Tier { get; set; } = BloatTier.Optional;
    /// <summary>news | games | comms | productivity | media | xbox | ai | tools | oem | system</summary>
    public string Category { get; set; } = "tools";
    /// <summary>Чем опасно удаление — показывается рядом с названием.</summary>
    public string? Note { get; set; }

    public bool IsUnsafe => string.Equals(Tier, BloatTier.Unsafe, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Именованный набор приложений: «Xbox», «Игры», «OEM-мусор».</summary>
public class BloatPreset
{
    public string Key { get; set; } = "";
    public List<string> Ids { get; set; } = new();
}

public class BloatCatalog
{
    public List<BloatEntry> Apps { get; set; } = new();
    public List<BloatPreset> Presets { get; set; } = new();
}
