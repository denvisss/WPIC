using System.IO;
using System.Text.Json;
using WPIC.Services;
using Xunit;

namespace WPIC.Tests;

public class ProfileServiceTests
{
    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), "wpic-profile-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void Capture_TrimsDeduplicatesAndSkipsEmpty()
    {
        var profile = ProfileService.Capture(
            new[] { "steam", " Steam ", "", "vlc" },
            new[] { "show-file-extensions", "SHOW-FILE-EXTENSIONS" },
            "test");

        Assert.Equal("test", profile.Name);
        Assert.Equal(new[] { "steam", "vlc" }, profile.Apps);
        Assert.Equal(new[] { "show-file-extensions" }, profile.Tweaks);
        Assert.NotEqual(default, profile.SavedUtc);
    }

    [Fact]
    public void Capture_EmptyInput_ProducesEmptyLists()
    {
        var profile = ProfileService.Capture(Array.Empty<string>(), Array.Empty<string>(), "empty");
        Assert.Empty(profile.Apps);
        Assert.Empty(profile.Tweaks);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var path = TempPath();
        try
        {
            ProfileService.Save(path, ProfileService.Capture(
                new[] { "steam", "vlc" }, new[] { "show-file-extensions" }, "мой профиль"));

            var loaded = ProfileService.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal("мой профиль", loaded!.Name);
            Assert.Equal(new[] { "steam", "vlc" }, loaded.Apps);
            Assert.Equal(new[] { "show-file-extensions" }, loaded.Tweaks);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Save_OverwritesExistingProfile()
    {
        var path = TempPath();
        try
        {
            ProfileService.Save(path, ProfileService.Capture(new[] { "steam" }, Array.Empty<string>(), "first"));
            ProfileService.Save(path, ProfileService.Capture(new[] { "vlc" }, new[] { "t1" }, "second"));

            var loaded = ProfileService.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal("second", loaded!.Name);
            Assert.Equal(new[] { "vlc" }, loaded.Apps);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Load_MissingOrBrokenFile_ReturnsNull()
    {
        Assert.Null(ProfileService.Load(TempPath()));

        var path = TempPath();
        try
        {
            File.WriteAllText(path, "not json {");
            Assert.Null(ProfileService.Load(path));

            File.WriteAllText(path, "null");
            Assert.Null(ProfileService.Load(path));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Load_ProfileWithoutLists_ReturnsEmptyLists()
    {
        var path = TempPath();
        try
        {
            File.WriteAllText(path, """{"Name":"bare"}""");
            var loaded = ProfileService.Load(path);
            Assert.NotNull(loaded);
            Assert.Empty(loaded!.Apps);
            Assert.Empty(loaded.Tweaks);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Capture_HugeInput_IsCapped()
    {
        var ids = Enumerable.Range(0, 6000).Select(i => "app" + i).ToArray();
        Assert.Equal(5000, ProfileService.Capture(ids, Array.Empty<string>(), "big").Apps.Count);
    }

    [Fact]
    public void SuggestedFileName_IsJson()
    {
        Assert.EndsWith(".json", ProfileService.SuggestedFileName(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("profile", ProfileService.SuggestedFileName(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FileFilter_MentionsJson()
    {
        Assert.Contains("*.json", ProfileService.FileFilter);
    }
}

/// <summary>Ротация журналов: старые файлы удаляются, свежие и посторонние остаются.</summary>
public class LogRetentionTests
{
    [Fact]
    public void DeleteOldLogs_RemovesOnlyExpiredLogFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wpic-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var old = Path.Combine(dir, "log-2020-01-01.txt");
            var fresh = Path.Combine(dir, "log-2999-01-01.txt");
            var foreign = Path.Combine(dir, "notes.txt");
            File.WriteAllText(old, "old");
            File.WriteAllText(fresh, "fresh");
            File.WriteAllText(foreign, "keep");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-90));
            File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddDays(-90));

            var removed = LogService.DeleteOldLogs(dir, 30);

            Assert.Equal(1, removed);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(foreign));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DeleteOldLogs_MissingDirectory_ReturnsZero() =>
        Assert.Equal(0, LogService.DeleteOldLogs(
            Path.Combine(Path.GetTempPath(), "wpic-none-" + Guid.NewGuid().ToString("N")), 30));

    [Fact]
    public void DeleteOldLogs_NothingExpired_KeepsEverything()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wpic-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "log-2026-01-01.txt");
            File.WriteAllText(file, "recent");
            Assert.Equal(0, LogService.DeleteOldLogs(dir, 30));
            Assert.True(File.Exists(file));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

/// <summary>Файлы локализации должны содержать все ключи, которые использует интерфейс.</summary>
public class LocalizationKeyTests
{
    private static Dictionary<string, string> Read(string language)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Resources", $"strings.{language}.json");
        Assert.True(File.Exists(path), "не найден файл локализации: " + path);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Json.Options)
               ?? new Dictionary<string, string>();
    }

    [Fact]
    public void EveryRussianKey_ExistsInEnglish()
    {
        var ru = Read("ru");
        var en = Read("en");
        var missing = ru.Keys.Where(k => !en.ContainsKey(k)).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, "ключи есть только в ru: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("main.profile")]
    [InlineData("profile.save")]
    [InlineData("profile.load")]
    [InlineData("profile.title")]
    [InlineData("profile.filter")]
    [InlineData("profile.saved")]
    [InlineData("profile.loaded")]
    [InlineData("profile.error")]
    [InlineData("apps.upgrade.all")]
    [InlineData("apps.catalog.filterHint")]
    [InlineData("tweaks.filterHint")]
    [InlineData("tweaks.signOut.summary")]
    public void FeatureKeys_ExistInBothLanguages(string key)
    {
        Assert.True(Read("ru").ContainsKey(key), "нет в ru: " + key);
        Assert.True(Read("en").ContainsKey(key), "нет в en: " + key);
    }
}
