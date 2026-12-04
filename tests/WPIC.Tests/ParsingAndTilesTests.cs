using System.Windows.Media;
using WPIC.Services;
using WPIC.ViewModels;
using Xunit;

namespace WPIC.Tests;

/// <summary>Разбор таблицы winget: имя пакета может содержать двойной пробел.</summary>
public class TableParserRobustnessTests
{
    [Fact]
    public void Parse_NameWithDoubleSpace_KeepsNameAndFindsId()
    {
        var lines = new[]
        {
            "Name                    Id                         Version    Source",
            "--------------------------------------------------------------------",
            "Microsoft  365          Microsoft.Office           16.0.1     winget"
        };

        var row = Assert.Single(TableParser.Parse(lines));
        Assert.Equal("Microsoft 365", row.Name);
        Assert.Equal("Microsoft.Office", row.Id);
        Assert.Equal("16.0.1", row.Version);
        Assert.Equal("winget", row.Source);
    }

    [Fact]
    public void Parse_NameContainingDot_IsNotMistakenForId()
    {
        var lines = new[]
        {
            "Name              Id                Version   Source",
            "------------------------------------------------------",
            "Node.js           OpenJS.NodeJS     20.11.0   winget"
        };

        var row = Assert.Single(TableParser.Parse(lines));
        Assert.Equal("Node.js", row.Name);
        Assert.Equal("OpenJS.NodeJS", row.Id);
    }

    [Fact]
    public void Parse_MicrosoftStoreId_IsRecognised()
    {
        var lines = new[]
        {
            "Name             Id                Version   Source",
            "-----------------------------------------------------",
            "WhatsApp        9NKSQGP7F2NH      Unknown   msstore"
        };

        var row = Assert.Single(TableParser.Parse(lines));
        Assert.Equal("9NKSQGP7F2NH", row.Id);
        Assert.Equal("msstore", row.Source);
    }

    [Fact]
    public void Parse_VersionColumnWithoutId_IsSkipped()
    {
        var lines = new[]
        {
            "Name   Id   Version   Source",
            "------------------------------",
            "No installed package found matching input criteria."
        };

        Assert.Empty(TableParser.Parse(lines));
    }
}

/// <summary>Проверка контрольной суммы обновления.</summary>
public class UpdateChecksumTests
{
    private const string Hash = "457e2d051fd27b5ab95684a4f036b95c9c0d6c6f6176546204857320b1386051";

    [Fact]
    public void ParseChecksum_ReadsGetFileHashFormat()
    {
        var content = $"{Hash}  WPIC_1.2.0-portable.exe\r\n";
        Assert.Equal(Hash, UpdateService.ParseChecksum(content, "WPIC_1.2.0-portable.exe"));
    }

    [Fact]
    public void ParseChecksum_IgnoresOtherFile()
    {
        var content = $"{Hash}  WPIC_1.2.0-full.exe\r\n";
        Assert.Null(UpdateService.ParseChecksum(content, "WPIC_1.2.0-portable.exe"));
        Assert.Equal(Hash, UpdateService.ParseChecksum(content));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a checksum")]
    [InlineData("zzzz2d051fd27b5ab95684a4f036b95c9c0d6c6f6176546204857320b1386051")]
    [InlineData("457e2d051fd27b5a")]
    public void ParseChecksum_RejectsInvalid(string content) =>
        Assert.Null(UpdateService.ParseChecksum(content));

    [Fact]
    public void ParseRelease_FindsChecksumSidecar()
    {
        var json = """
        {"tag_name":"v9.0.0","draft":false,"prerelease":false,"assets":[
          {"name":"WPIC_9.0.0-portable.exe","browser_download_url":"https://example.test/app.exe","size":10},
          {"name":"WPIC_9.0.0-portable.exe.sha256","browser_download_url":"https://example.test/app.exe.sha256","size":80}
        ]}
        """;

        var info = UpdateService.ParseRelease(json, new Version(0, 3, 0), "portable");
        Assert.NotNull(info);
        Assert.Equal("https://example.test/app.exe.sha256", info!.Sha256Url);
    }
}

/// <summary>Плитка-заглушка: цвет должен быть одинаковым для одного идентификатора.</summary>
public class AppTileTests
{
    [Fact]
    public void Brush_IsStableForSameId()
    {
        var first = ((SolidColorBrush)AppTile.Brush("Google.Chrome")).Color;
        var second = ((SolidColorBrush)AppTile.Brush("Google.Chrome")).Color;
        Assert.Equal(first, second);
    }

    [Fact]
    public void Brush_UsesPaletteColours()
    {
        var brush = (SolidColorBrush)AppTile.Brush("VideoLAN.VLC");
        Assert.Equal(0xFF, brush.Color.A);
    }

    [Theory]
    [InlineData("7-Zip", "7")]
    [InlineData("  vlc", "V")]
    [InlineData("", "?")]
    public void Letter_TakesFirstCharacter(string name, string expected) =>
        Assert.Equal(expected, AppTile.Letter(name));
}
