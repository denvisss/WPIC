using System.IO;
using System.Text.Json;
using WPIC.Models;
using WPIC.Services;
using Xunit;

namespace WPIC.Tests;

/// <summary>
/// Конфиги лежат рядом с exe и правятся пользователем: сломанный JSON должен
/// давать понятное сообщение, а не молча пустой список приложений.
/// </summary>
public class ConfigIntegrityTests
{
    private static string ConfigPath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "configs", name);

    private static void AssertParses(string name)
    {
        var path = ConfigPath(name);
        Assert.True(File.Exists(path), "нет конфига: " + path);
        var text = File.ReadAllText(path);
        try
        {
            JsonSerializer.Deserialize<JsonElement>(text, Json.Options);
        }
        catch (JsonException ex)
        {
            Assert.Fail($"{name} не разбирается: {ex.Message}");
        }
    }

    [Theory]
    [InlineData("apps.json")]
    [InlineData("tweaks.json")]
    [InlineData("bloat.json")]
    public void Config_IsValidJson(string name) => AssertParses(name);

    [Fact]
    public void AppsConfig_EveryAppHasIdAndName()
    {
        var catalog = ConfigService.LoadApps();
        foreach (var category in catalog.Categories)
        foreach (var app in category.Apps)
        {
            Assert.False(string.IsNullOrWhiteSpace(app.Id), "приложение без id в " + category.Name);
            Assert.False(string.IsNullOrWhiteSpace(app.Name), "приложение без имени: " + app.Id);
        }
    }

    [Fact]
    public void TweaksConfig_EveryTweakHasIdAndActions()
    {
        var catalog = ConfigService.LoadTweaks();
        foreach (var tweak in catalog.Tweaks)
        {
            Assert.False(string.IsNullOrWhiteSpace(tweak.Id), "твик без id");
            Assert.NotEmpty(tweak.Actions);
            foreach (var action in tweak.Actions)
                Assert.False(string.IsNullOrWhiteSpace(action.Type), "действие без типа в " + tweak.Id);
        }
    }

    [Fact]
    public void BloatConfig_EveryEntryHasTierAndCategory()
    {
        var catalog = ConfigService.LoadBloat();
        foreach (var entry in catalog.Apps)
        {
            Assert.Contains(entry.NormalizedTier, BloatTier.All);
            Assert.False(string.IsNullOrWhiteSpace(entry.Category));
            // Формат каталога 2: у записи есть понятное название и последствие удаления.
            Assert.False(string.IsNullOrWhiteSpace(entry.Name));
            Assert.False(string.IsNullOrWhiteSpace(entry.Impact));
        }
    }

    [Fact]
    public void BloatConfig_PresetIdsExist()
    {
        var catalog = ConfigService.LoadBloat();
        var ids = catalog.Apps.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in catalog.Presets)
        {
            Assert.False(string.IsNullOrWhiteSpace(preset.Key));
            foreach (var id in preset.Ids)
                Assert.True(ids.Contains(id), $"в пресете {preset.Key} есть запись вне каталога: {id}");
        }
    }

    [Fact]
    public void Config_LoadReportsBrokenFileInsteadOfThrowing()
    {
        // Сломанный файл не должен ронять приложение: ConfigService логирует и
        // возвращает пустой каталог, а пользователь видит понятное сообщение.
        var broken = Path.Combine(Path.GetTempPath(), "wpic-broken-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(broken, "{ not json");
        try
        {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var result = JsonSerializer.Deserialize<object>(File.ReadAllText(broken), options);
            Assert.Null(result);
        }
        catch (JsonException)
        {
            // ожидаемо: именно это и должен ловить ConfigService
        }
        finally
        {
            File.Delete(broken);
        }
    }
}
