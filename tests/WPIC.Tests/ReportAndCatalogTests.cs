using System.IO;
using System.Text;
using System.Text.Json;
using WPIC.Models;
using WPIC.Services;
using Xunit;

namespace WPIC.Tests;

/// <summary>
/// Новые разделы: отчёт о работе, обновление каталога, профиль с встроенными
/// приложениями и экспорт профиля в формат winget.
/// </summary>
public class ReportAndCatalogTests
{
    // ---------- отчёт ----------

    [Fact]
    public void Report_CountsEntriesAndRendersTable()
    {
        ReportService.Clear();
        ReportService.Add(ReportKind.Install, "Firefox", "Mozilla.Firefox", true);
        ReportService.Add(ReportKind.Install, "Chrome", "Google.Chrome", false);
        ReportService.Add(ReportKind.TweakApply, "Тёмная тема", "", true);

        var html = ReportService.BuildHtml();

        Assert.Contains("Firefox", html);
        Assert.Contains("Chrome", html);
        Assert.Contains("Тёмная тема", html);
        Assert.Contains("<table>", html);
        // две успешные записи из трёх
        Assert.Equal(3, ReportService.Count);
        ReportService.Clear();
        Assert.Equal(0, ReportService.Count);
    }

    [Fact]
    public void Report_EscapesHtmlInTargets()
    {
        ReportService.Clear();
        // Имя пакета приходит из внешнего источника: html-теги в нём не должны исполниться.
        ReportService.Add(ReportKind.Install, "<script>alert(1)</script>", "", true);

        var html = ReportService.BuildHtml();

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        ReportService.Clear();
    }

    [Fact]
    public void Report_EmptySessionSaysNothingChanged()
    {
        ReportService.Clear();
        var html = ReportService.BuildHtml();
        Assert.Contains(L10n.T("report.empty"), html);
        Assert.DoesNotContain("<table>", html);
    }

    [Fact]
    public void Report_WriteHtml_CreatesReadableFile()
    {
        ReportService.Clear();
        ReportService.Add(ReportKind.Upgrade, "7-Zip", "25.01 → 26.00", true);

        var path = ReportService.WriteHtml();
        try
        {
            Assert.True(File.Exists(path));
            Assert.EndsWith(".html", path, StringComparison.OrdinalIgnoreCase);

            var text = File.ReadAllText(path, Encoding.UTF8);
            Assert.Contains("<!DOCTYPE html>", text);
            Assert.Contains("7-Zip", text);
            // Отчёт открывается локально: внешние стили и скрипты в нём не нужны.
            Assert.DoesNotContain("<script", text);
            Assert.DoesNotContain("http://", text);
        }
        finally
        {
            File.Delete(path);
            ReportService.Clear();
        }
    }

    // ---------- обновление каталога ----------

    private static byte[] AppsJson(string id) => Encoding.UTF8.GetBytes($$"""
    {
      "categories": [
        { "name": "Тест", "key": "test", "apps": [ { "id": "{{id}}", "name": "{{id}}", "wingetId": "Test.{{id}}" } ] }
      ]
    }
    """);

    [Fact]
    public void CatalogUpdate_AcceptsFileWithMatchingHash()
    {
        var bytes = AppsJson("sample");
        var hash = CatalogUpdateService.Sha256Hex(bytes);

        Assert.True(CatalogUpdateService.Accepts("apps.json", bytes, hash));
        // Регистр контрольной суммы не важен: манифест может быть собран разными инструментами.
        Assert.True(CatalogUpdateService.Accepts("apps.json", bytes, hash.ToUpperInvariant()));
    }

    [Fact]
    public void CatalogUpdate_RejectsWrongHash()
    {
        var bytes = AppsJson("sample");
        Assert.False(CatalogUpdateService.Accepts("apps.json", bytes, new string('0', 64)));
    }

    [Fact]
    public void CatalogUpdate_RejectsFileWithoutHash()
    {
        // Без суммы обновление каталога стало бы способом подсунуть произвольный список.
        Assert.False(CatalogUpdateService.Accepts("apps.json", AppsJson("sample"), null));
        Assert.False(CatalogUpdateService.Accepts("apps.json", AppsJson("sample"), "  "));
    }

    [Fact]
    public void CatalogUpdate_RejectsUnknownFileName()
    {
        var bytes = AppsJson("sample");
        var hash = CatalogUpdateService.Sha256Hex(bytes);
        Assert.False(CatalogUpdateService.Accepts("../evil.json", bytes, hash));
        Assert.False(CatalogUpdateService.Accepts("settings.json", bytes, hash));
    }

    [Fact]
    public void CatalogUpdate_RejectsContentThatDoesNotParse()
    {
        var broken = Encoding.UTF8.GetBytes("{ not json");
        var hash = CatalogUpdateService.Sha256Hex(broken);
        Assert.False(CatalogUpdateService.Accepts("apps.json", broken, hash));

        var empty = Encoding.UTF8.GetBytes("""{ "categories": [] }""");
        Assert.False(CatalogUpdateService.Accepts("apps.json", empty, CatalogUpdateService.Sha256Hex(empty)));
    }

    [Fact]
    public void CatalogUpdate_AcceptsTweaksAndBloat()
    {
        var tweaks = Encoding.UTF8.GetBytes("""
        { "tweaks": [ { "id": "t", "name": "T", "actions": [] } ] }
        """);
        Assert.True(CatalogUpdateService.Accepts("tweaks.json", tweaks, CatalogUpdateService.Sha256Hex(tweaks)));

        var bloat = Encoding.UTF8.GetBytes("""
        { "apps": [ { "id": "b", "tier": "safe", "category": "tools" } ], "presets": [] }
        """);
        Assert.True(CatalogUpdateService.Accepts("bloat.json", bloat, CatalogUpdateService.Sha256Hex(bloat)));
    }

    // ---------- профиль ----------

    [Fact]
    public void Profile_KeepsBloatSection()
    {
        var profile = ProfileService.Capture(
            new[] { "firefox" }, new[] { "dark-theme" }, new[] { "Microsoft.BingNews", "Microsoft.XboxApp" }, "офис");

        var path = Path.Combine(Path.GetTempPath(), "wpic-profile-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            ProfileService.Save(path, profile);
            var loaded = ProfileService.Load(path);

            Assert.NotNull(loaded);
            Assert.Equal(2, loaded!.Bloat.Count);
            Assert.Contains("Microsoft.BingNews", loaded.Bloat);
            Assert.Equal(new[] { "firefox" }, loaded.Apps);
            Assert.Equal(new[] { "dark-theme" }, loaded.Tweaks);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Profile_WithoutBloatSectionLoadsAsEmpty()
    {
        // Профили, сохранённые до появления раздела, должны читаться без ошибки.
        var path = Path.Combine(Path.GetTempPath(), "wpic-profile-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{ "Name": "старый", "Apps": ["firefox"], "Tweaks": [] }""");
            var loaded = ProfileService.Load(path);

            Assert.NotNull(loaded);
            Assert.Empty(loaded!.Bloat);
            Assert.Single(loaded.Apps);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Profile_DropsDuplicateAndEmptyBloatIds()
    {
        var profile = ProfileService.Capture(
            Array.Empty<string>(), Array.Empty<string>(),
            new[] { "A", "a", "", "  ", "B" }, "тест");

        Assert.Equal(new[] { "A", "B" }, profile.Bloat);
    }

    // ---------- экспорт в winget configuration ----------

    [Fact]
    public void WingetExport_ListsSelectedApps()
    {
        var profile = ProfileService.Capture(
            new[] { "firefox", "chrome", "unknown" }, Array.Empty<string>(), Array.Empty<string>(), "тест");

        var yaml = ProfileService.ToWingetConfiguration(profile, id => id switch
        {
            "firefox" => "Mozilla.Firefox",
            "chrome" => "Google.Chrome",
            _ => null
        });

        Assert.Contains("configurationVersion: 0.2.0", yaml);
        Assert.Contains("Microsoft.WinGet.DSC/WinGetPackage", yaml);
        Assert.Contains("\"Mozilla.Firefox\"", yaml);
        Assert.Contains("\"Google.Chrome\"", yaml);
        // Приложение без winget-идентификатора в файл не попадает.
        Assert.DoesNotContain("unknown", yaml);
        Assert.Equal(2, yaml.Split("resource: Microsoft.WinGet.DSC/WinGetPackage").Length - 1);
    }

    [Fact]
    public void WingetExport_WithoutAppsHasEmptyResourceList()
    {
        var profile = ProfileService.Capture(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), "пусто");
        var yaml = ProfileService.ToWingetConfiguration(profile, _ => null);

        Assert.Contains("resources: []", yaml);
    }

    [Fact]
    public void WingetExport_DoesNotRepeatSamePackage()
    {
        // Две записи каталога могут указывать на один пакет: в файле он должен быть один раз.
        var profile = ProfileService.Capture(
            new[] { "a", "b" }, Array.Empty<string>(), Array.Empty<string>(), "тест");

        var yaml = ProfileService.ToWingetConfiguration(profile, _ => "Same.Package");

        Assert.Equal(1, yaml.Split("resource: Microsoft.WinGet.DSC/WinGetPackage").Length - 1);
    }

    // ---------- каталог приложений ----------

    [Fact]
    public void Catalog_HasDotNetDesktopEntryForHealthFix()
    {
        // Панель состояния ссылается на запись каталога по идентификатору.
        var catalog = ConfigService.LoadApps();
        var app = catalog.Categories.SelectMany(c => c.Apps)
            .FirstOrDefault(a => a.Id == "dotnet-desktop");

        Assert.NotNull(app);
        Assert.False(string.IsNullOrWhiteSpace(app!.WingetId));
    }

    // ---------- панель состояния ----------

    [Fact]
    public void HealthRow_ShowsFixButtonOnlyWhenThereIsAFix()
    {
        var withFix = new WPIC.ViewModels.HealthCheckVm(
            new HealthCheck("health.dotnet", HealthState.Warning, "нет .NET 8", "dotnet-desktop"));
        var withoutFix = new WPIC.ViewModels.HealthCheckVm(
            new HealthCheck("health.disk", HealthState.Ok, "достаточно места"));

        Assert.True(withFix.HasFix);
        Assert.Equal(System.Windows.Visibility.Visible, withFix.FixVisibility);
        Assert.Equal("dotnet-desktop", withFix.FixAppId);

        Assert.False(withoutFix.HasFix);
        Assert.Equal(System.Windows.Visibility.Collapsed, withoutFix.FixVisibility);
    }
}
