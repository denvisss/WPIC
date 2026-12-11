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
    public void Catalog_HasCurrentFormatVersion()
    {
        // Версия формата позволяет отличить новый каталог от старого файла рядом с exe.
        Assert.True(ReadJson().Version >= ConfigService.CatalogFormatVersion);
    }

    [Fact]
    public void Catalog_EveryEntryHasKnownTierAndCategory()
    {
        var knownCategories = new[]
        {
            "ads", "games", "xbox", "comms", "media", "office", "tools", "ai", "phone", "oem",
            "thirdparty", "system"
        };
        foreach (var entry in ReadJson().Apps)
        {
            Assert.Contains(entry.NormalizedTier, BloatTier.All);
            Assert.Contains(entry.Category, knownCategories);
            Assert.False(string.IsNullOrWhiteSpace(entry.Id));
        }
    }

    [Fact]
    public void Catalog_EveryEntryExplainsItself()
    {
        // У каждой записи должно быть понятное название, описание и последствие удаления
        // на двух языках: иначе строка вида Microsoft.BingNews ничего не говорит пользователю.
        var incomplete = ReadJson().Apps
            .Where(a => string.IsNullOrWhiteSpace(a.Name)
                        || string.IsNullOrWhiteSpace(a.NameEn)
                        || string.IsNullOrWhiteSpace(a.About)
                        || string.IsNullOrWhiteSpace(a.AboutEn)
                        || string.IsNullOrWhiteSpace(a.Impact)
                        || string.IsNullOrWhiteSpace(a.ImpactEn))
            .Select(a => a.Id)
            .ToList();
        Assert.True(incomplete.Count == 0, "без описания: " + string.Join(", ", incomplete));
    }

    [Fact]
    public void Catalog_OnlyWin10EntriesAreMarkedLegacy()
    {
        // Записи, которых нет в Windows 11, должны иметь os = ["win10"].
        var legacy = new[]
        {
            "Microsoft.Windows.Cortana", "Microsoft.MicrosoftMahjong", "Microsoft.3DBuilder",
            "Microsoft.Print3D", "Microsoft.SkypeApp", "Microsoft.MixedReality.Portal"
        };
        foreach (var id in legacy)
        {
            var entry = ReadJson().Apps.Single(a => a.Id == id);
            Assert.Contains("win10", entry.Os);
            Assert.False(entry.SupportsOs(windows11: true), id + " не должен показываться на Windows 11");
        }
    }

    [Fact]
    public void Catalog_HasNoRemovedLegacyEdgeEntries()
    {
        // Appx-пакетов старого Edge нет с 2021 года: записи были мёртвыми.
        var ids = ReadJson().Apps.Select(a => a.Id).ToList();
        Assert.DoesNotContain("Microsoft.MicrosoftEdge.Stable", ids);
        // Рабочая запись — Edge как программа вне Store, удаляемая через winget.
        var edge = ReadJson().Apps.Single(a => a.Id == "Microsoft.Edge");
        Assert.True(edge.IsWingetRemoval);
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("Microsoft.Windows.Search")]
    [InlineData("Microsoft.Windows.StartMenuExperienceHost")]
    [InlineData("Microsoft.Windows.ShellExperienceHost")]
    [InlineData("Microsoft.HEVCVideoExtension")]
    [InlineData("Microsoft.HEIFImageExtension")]
    [InlineData("Microsoft.VP9VideoExtensions")]
    public void CriticalPackages_AreBlockedForever(string id)
    {
        Assert.True(BuiltinAppService.InCatalog(id), "нет в каталоге: " + id);
        Assert.True(BuiltinAppService.IsBlocked(id), "должен быть заблокирован: " + id);
        Assert.Equal("red", BuiltinAppService.RiskOf(id));
    }

    [Theory]
    [InlineData("Microsoft.XboxIdentityProvider")]
    [InlineData("Microsoft.Xbox.TCUI")]
    [InlineData("Microsoft.WindowsTerminal")]
    [InlineData("Microsoft.OneDrive")]
    public void ScenarioBreakingApps_NeedPermissionButAreNotBlocked(string id)
    {
        Assert.True(BuiltinAppService.InCatalog(id), "нет в каталоге: " + id);
        Assert.True(BuiltinAppService.NeedsPermission(id), "должен требовать разрешения: " + id);
        Assert.False(BuiltinAppService.IsBlocked(id), "не должен быть заблокирован навсегда: " + id);
    }

    [Theory]
    [InlineData("SpotifyAB.SpotifyMusic")]
    [InlineData("Microsoft.BingNews")]
    [InlineData("king.com.CandyCrushSaga")]
    [InlineData("AD2F1837.HPWelcome")]
    public void Bloatware_IsRecommendedAndNotBlocked(string id)
    {
        Assert.True(BuiltinAppService.InCatalog(id), "нет в каталоге: " + id);
        Assert.False(BuiltinAppService.IsBlocked(id));
        Assert.False(BuiltinAppService.NeedsPermission(id));
        Assert.Equal("green", BuiltinAppService.RiskOf(id));
    }

    [Theory]
    [InlineData("ads")]
    [InlineData("games")]
    [InlineData("xbox")]
    [InlineData("social")]
    [InlineData("thirdparty")]
    [InlineData("oem")]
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

    [Fact]
    public void Catalog_SeparatesVendorToolsFromStoreTrials()
    {
        // Раньше сторонние пробные приложения лежали в категории oem вместе с утилитами вендоров.
        var catalog = ReadJson();
        Assert.Equal("thirdparty", catalog.Apps.Single(a => a.Id == "Flipboard.Flipboard").Category);
        Assert.Equal("thirdparty", catalog.Apps.Single(a => a.Id == "SpotifyAB.SpotifyMusic").Category);
        Assert.Equal("oem", catalog.Apps.Single(a => a.Id == "AD2F1837.HPWelcome").Category);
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
    public void SystemApp_IsBlockedEvenWithPermission()
    {
        var vm = Vm("Microsoft.WindowsStore");
        Assert.True(vm.IsBlocked);
        Assert.False(vm.CanSelect);

        // Тумблер «разрешить рискованное» не должен открывать системные приложения.
        vm.AllowUnsafe = true;
        Assert.False(vm.CanSelect);

        vm.IsSelected = true;
        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void CautionApp_NeedsExplicitPermission()
    {
        var vm = Vm("Microsoft.WindowsTerminal");
        Assert.True(vm.NeedsPermission);
        Assert.False(vm.CanSelect);

        vm.AllowUnsafe = true;
        Assert.True(vm.CanSelect);
        vm.IsSelected = true;
        Assert.True(vm.IsSelected);

        vm.AllowUnsafe = false;
        Assert.False(vm.IsSelected);
    }

    [Fact]
    public void RecommendedApp_IsSelectableRightAway()
    {
        var vm = Vm("Microsoft.BingNews");
        Assert.False(vm.NeedsPermission);
        Assert.False(vm.IsBlocked);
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
    public void Row_ShowsAboutAndImpact()
    {
        // Тексты каталога есть на двух языках: тест не должен зависеть от текущего языка интерфейса.
        var vm = Vm("Microsoft.HEVCVideoExtension");
        Assert.True(vm.HasImpact);
        Assert.Contains("HEVC", vm.Impact, StringComparison.OrdinalIgnoreCase);

        var news = Vm("Microsoft.BingNews");
        Assert.True(news.HasAbout);
        Assert.False(string.IsNullOrWhiteSpace(news.About));
    }

    [Fact]
    public void Row_UsesHumanNameFromCatalog()
    {
        // Манифест отдаёт служебное имя — в списке должно быть понятное, на любом из двух языков.
        Assert.Contains(Vm("Microsoft.BingNews").Name, new[] { "Новости Bing", "Bing News" });
        Assert.Contains(Vm("Microsoft.StartExperiencesApp").Name,
            new[] { "Рекомендации в меню Пуск", "Start Menu Recommendations" });
    }

    [Fact]
    public void UnknownPackage_IsNotBlockedButMarkedUncatalogued()
    {
        var vm = Vm("Some.Vendor.SomeApp");
        Assert.Null(vm.Entry);
        Assert.False(vm.IsBlocked);
        Assert.True(vm.IsUncatalogued);
        Assert.True(vm.CanSelect);
    }

    [Fact]
    public void RemovedRecord_IsNotMarkedUncatalogued()
    {
        var vm = new BuiltinAppVm(new RemovedAppRecord { Name = "Some.Vendor.SomeApp" });
        Assert.False(vm.IsUncatalogued);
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
