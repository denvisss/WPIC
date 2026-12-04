using System.IO;
using System.Text.Json;
using WPIC.Models;
using WPIC.Services;
using WPIC.ViewModels;
using Xunit;

namespace WPIC.Tests;

/// <summary>
/// Курируемый каталог встроенных приложений и защита от удаления опасного.
/// Именно эти проверки не дают неопытному пользователю сломать систему.
/// </summary>
public class BloatCatalogTests
{
    private static BloatCatalog ReadJson()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "configs", "bloat.json");
        Assert.True(File.Exists(path), "не найден configs/bloat.json: " + path);
        return JsonSerializer.Deserialize<BloatCatalog>(File.ReadAllText(path), Json.Options)!;
    }

    [Fact]
    public void Catalog_IsLoadedFromConfig()
    {
        var catalog = ReadJson();
        Assert.True(catalog.Apps.Count >= 100, "в каталоге мало записей: " + catalog.Apps.Count);
        Assert.NotEmpty(catalog.Presets);
    }

    [Fact]
    public void Catalog_HasNoDuplicateIds()
    {
        var ids = ReadJson().Apps.Select(a => a.Id.ToLowerInvariant()).ToList();
        var duplicates = ids.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(duplicates.Count == 0, "дубликаты: " + string.Join(", ", duplicates));
    }

    [Fact]
    public void Catalog_EveryEntryHasKnownTierAndCategory()
    {
        var knownTiers = new[] { BloatTier.Safe, BloatTier.Optional, BloatTier.Unsafe };
        var knownCategories = new[]
        {
            "news", "games", "comms", "productivity", "media", "xbox", "ai", "tools", "oem", "system"
        };
        foreach (var entry in ReadJson().Apps)
        {
            Assert.Contains(entry.Tier, knownTiers);
            Assert.Contains(entry.Category, knownCategories);
            Assert.False(string.IsNullOrWhiteSpace(entry.Id));
        }
    }

    [Fact]
    public void Catalog_UnsafeEntriesExplainTheRisk()
    {
        // У каждой опасной записи должно быть объяснение — иначе пользователь не поймёт, что сломается.
        var silent = ReadJson().Apps
            .Where(a => a.Tier == BloatTier.Unsafe && string.IsNullOrWhiteSpace(a.Note))
            .Select(a => a.Id)
            .ToList();
        Assert.True(silent.Count == 0, "опасные без пояснения: " + string.Join(", ", silent));
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.MicrosoftEdge")]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("Microsoft.Windows.Search")]
    [InlineData("Microsoft.Windows.StartMenuExperienceHost")]
    [InlineData("Microsoft.XboxIdentityProvider")]
    [InlineData("Microsoft.WindowsTerminal")]
    [InlineData("Microsoft.HEVCVideoExtension")]
    [InlineData("Microsoft.HEIFImageExtension")]
    public void CriticalPackages_AreMarkedUnsafe(string id)
    {
        Assert.True(BuiltinAppService.InCatalog(id), "нет в каталоге: " + id);
        Assert.True(BuiltinAppService.IsUnsafe(id), "должен быть unsafe: " + id);
        Assert.Equal("red", BuiltinAppService.RiskOf(id));
    }

    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic")]
    [InlineData("Microsoft.BingNews")]
    [InlineData("king.com.CandyCrushSaga")]
    [InlineData("AD2F1837.HPWelcome")]
    public void Bloatware_IsInCatalogAndSafe(string id)
    {
        Assert.True(BuiltinAppService.InCatalog(id), "нет в каталоге: " + id);
        Assert.False(BuiltinAppService.IsUnsafe(id));
    }

    [Theory]
    [InlineData("news")]
    [InlineData("xbox")]
    [InlineData("games")]
    [InlineData("oem")]
    [InlineData("thirdparty")]
    public void Preset_IdsExistInCatalog(string key)
    {
        var ids = BuiltinAppService.PresetIds(key);
        Assert.NotEmpty(ids);
        var missing = ids.Where(id => !BuiltinAppService.InCatalog(id)).ToList();
        Assert.True(missing.Count == 0, $"в пресете {key} есть записи вне каталога: " + string.Join(", ", missing));
    }

    [Fact]
    public void Preset_UnknownKey_ReturnsEmpty() =>
        Assert.Empty(BuiltinAppService.PresetIds("no-such-preset"));

    [Fact]
    public void Catalog_ContainsOemVendors()
    {
        // На ноутбуках основной мусор — утилиты производителя.
        var oem = ReadJson().Apps.Where(a => a.Category == "oem").Select(a => a.Id).ToList();
        Assert.Contains(oem, id => id.StartsWith("AD2F1837.", StringComparison.OrdinalIgnoreCase));   // HP
        Assert.Contains(oem, id => id.StartsWith("DellInc.", StringComparison.OrdinalIgnoreCase));    // Dell
        Assert.Contains(oem, id => id.Contains("Lenovo", StringComparison.OrdinalIgnoreCase));        // Lenovo
        Assert.Contains(oem, id => id.StartsWith("SAMSUNG", StringComparison.OrdinalIgnoreCase));     // Samsung
        Assert.Contains(oem, id => id.Contains("ASUS", StringComparison.OrdinalIgnoreCase));          // ASUS
    }
}

/// <summary>Блокировка выбора опасных приложений в интерфейсе.</summary>
public class BuiltinAppSafetyTests
{
    private static BuiltinAppVm Vm(string packageName, bool nonRemovable = false) =>
        new(new BuiltinApp
        {
            Name = packageName,
            PackageFullName = packageName + "_1.0.0.0_x64__8wekyb3d8bbwe",
            PackageFamilyName = packageName + "_8wekyb3d8bbwe",
            DisplayName = packageName,
            NonRemovable = nonRemovable
        });

    [Fact]
    public void UnsafeApp_CannotBeSelectedByDefault()
    {
        var vm = Vm("Microsoft.WindowsStore");
        Assert.True(vm.IsUnsafe);
        Assert.False(vm.CanSelect);

        vm.IsSelected = true;
        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void UnsafeApp_BecomesSelectableOnlyWhenAllowed()
    {
        var vm = Vm("Microsoft.WindowsStore");
        vm.AllowUnsafe = true;
        Assert.True(vm.CanSelect);
        vm.IsSelected = true;
        Assert.True(vm.IsSelected);
    }

    [Fact]
    public void DisablingUnsafeMode_ClearsSelection()
    {
        var vm = Vm("Microsoft.DesktopAppInstaller");
        vm.AllowUnsafe = true;
        vm.IsSelected = true;
        Assert.True(vm.IsSelected);

        vm.AllowUnsafe = false;
        Assert.False(vm.IsSelected);
        Assert.False(vm.CanSelect);
    }

    [Fact]
    public void SafeApp_IsSelectableRightAway()
    {
        var vm = Vm("Microsoft.BingNews");
        Assert.False(vm.IsUnsafe);
        Assert.True(vm.CanSelect);
        vm.IsSelected = true;
        Assert.True(vm.IsSelected);
    }

    [Fact]
    public void NonRemovable_IsNeverSelectable()
    {
        var vm = Vm("Microsoft.BingNews", nonRemovable: true);
        Assert.False(vm.CanSelect);
        vm.AllowUnsafe = true;
        Assert.False(vm.CanSelect);
    }

    [Fact]
    public void UnsafeApp_ExposesWarningText()
    {
        var vm = Vm("Microsoft.HEVCVideoExtension");
        Assert.True(vm.HasWarning);
        Assert.False(string.IsNullOrWhiteSpace(vm.Warning));
    }

    [Fact]
    public void SafeApp_HasNoWarning()
    {
        var vm = Vm("Microsoft.BingNews");
        Assert.False(vm.HasWarning);
    }

    [Fact]
    public void UnknownPackage_IsNotUnsafeButNotInCatalog()
    {
        var vm = Vm("Some.Vendor.SomeApp");
        Assert.False(vm.IsUnsafe);
        Assert.Null(vm.Entry);
        Assert.True(vm.CanSelect);
    }
}

/// <summary>Проверки состояния системы не должны падать на этой машине.</summary>
public class SystemHealthServiceTests
{
    [Fact]
    public async Task RunAll_ReturnsAllChecksWithoutThrowing()
    {
        var checks = await SystemHealthService.RunAllAsync();

        Assert.Equal(5, checks.Count);
        Assert.All(checks, c => Assert.False(string.IsNullOrWhiteSpace(c.Key)));
        Assert.Contains(checks, c => c.Key == "health.activation");
        Assert.Contains(checks, c => c.Key == "health.disk");
        Assert.Contains(checks, c => c.Key == "health.reboot");
        Assert.Contains(checks, c => c.Key == "health.dotnet");
        Assert.Contains(checks, c => c.Key == "health.devices");
    }

    [Fact]
    public void DiskSpace_ReportsSystemDrive()
    {
        var check = SystemHealthService.CheckDiskSpace();
        Assert.Equal("health.disk", check.Key);
        Assert.NotEqual(HealthState.Unknown, check.State);
        Assert.False(string.IsNullOrWhiteSpace(check.Detail));
    }

    [Fact]
    public void PendingReboot_IsOkOrWarning()
    {
        var check = SystemHealthService.CheckPendingReboot();
        Assert.Equal("health.reboot", check.Key);
        Assert.True(check.State is HealthState.Ok or HealthState.Warning or HealthState.Unknown);
    }

    [Fact]
    public void DotNet_DetectsFramework()
    {
        var check = SystemHealthService.CheckDotNet();
        Assert.Equal("health.dotnet", check.Key);
        Assert.NotEqual(HealthState.Unknown, check.State);
    }

    [Fact]
    public void Titles_AreLocalized()
    {
        foreach (var key in new[] { "health.activation", "health.disk", "health.reboot", "health.dotnet", "health.devices" })
        {
            var title = SystemHealthService.TitleOf(key);
            Assert.NotEqual(key + ".title", title);
            Assert.False(string.IsNullOrWhiteSpace(title));
        }
    }
}
