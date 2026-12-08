using WPIC.Services;
using Xunit;

namespace WPIC.Tests;

/// <summary>
/// Разбор `winget show`. Подписи полей в winget локализованы, поэтому парсер
/// обязан работать на любом языке системы — иначе описание и иконка пропадают.
/// </summary>
public class WingetShowParserTests
{
    // Реальный вывод winget 1.29 на русской системе
    private static readonly string[] Russian =
    {
        "Найдено Google Chrome [Google.Chrome]",
        "Версия: 158.0.8127.108",
        "Издатель: Google LLC",
        "URL-адрес издателя: https://www.google.com/",
        "URL-адрес службы поддержки издателя: https://support.google.com/",
        "Автор: Google LLC",
        "Моникер: chrome",
        "Описание: Chrome is the official web browser from Google, built to be fast, secure, and customizable.",
        "Домашняя страница: https://www.google.com/chrome/",
        "Лицензия: Freeware",
        "URL-адрес лицензии: https://www.google.com/chrome/terms/",
        "URL-адрес заявления о конфиденциальности: https://policies.google.com/privacy",
        "Авторское право: Copyright 2026 Google LLC. All rights reserved.",
        "Документация:",
        "  Chrome Platform Status: https://chromestatus.com/",
        "Теги:",
        "  browser",
        "  chromium"
    };

    // Тот же пакет на незнакомом языке: подписи другие, структура та же
    private static readonly string[] UnknownLanguage =
    {
        "Gefunden Google Chrome [Google.Chrome]",
        "Version: 158.0.8127.108",
        "Herausgeber: Google LLC",
        "Herausgeber-URL: https://www.google.com/",
        "Support-URL des Herausgebers: https://support.google.com/",
        "Autor: Google LLC",
        "Moniker: chrome",
        "Beschreibung: Chrome is the official web browser from Google, built to be fast, secure, and customizable.",
        "Startseite: https://www.google.com/chrome/",
        "Lizenz: Freeware",
        "Copyright 2026 Google LLC. All rights reserved.",
        "Dokumentation:",
        "  Chrome Platform Status: https://chromestatus.com/"
    };

    // Описание в несколько строк — значение подписи пустое, текст идёт с отступом
    private static readonly string[] MultilineDescription =
    {
        "Найдено PowerToys [Microsoft.PowerToys]",
        "Версия: 0.102.3101",
        "Издатель: Microsoft Corporation",
        "URL-адрес издателя: https://github.com/microsoft/PowerToys",
        "Моникер: powertoys",
        "Описание:",
        "  Microsoft PowerToys is a set of utilities for power users to tune and streamline your Windows experience for greater productivity.",
        "  Inspired by the Windows 95 era PowerToys project, this reboot provides power users with ways to squeeze more efficiency out of the Windows 10 shell and customize it for individual workflows.",
        "Домашняя страница: https://github.com/microsoft/PowerToys",
        "Лицензия: MIT"
    };

    [Fact]
    public void Parse_RussianOutput_ReadsAllFields()
    {
        var details = WingetShowParser.Parse(Russian);

        Assert.Equal("158.0.8127.108", details.Version);
        Assert.Equal("Google LLC", details.Publisher);
        Assert.Equal("Chrome is the official web browser from Google, built to be fast, secure, and customizable.",
            details.Description);
        Assert.Equal("https://www.google.com/chrome/", details.Homepage);
    }

    [Fact]
    public void Parse_UnknownLanguage_StillReadsDescriptionAndHomepage()
    {
        // подписи незнакомы парсеру — работает структурный разбор
        var details = WingetShowParser.Parse(UnknownLanguage);

        Assert.Equal("158.0.8127.108", details.Version);
        Assert.Equal("Google LLC", details.Publisher);
        Assert.NotNull(details.Description);
        Assert.Contains("official web browser", details.Description);
        Assert.Equal("https://www.google.com/chrome/", details.Homepage);
    }

    [Fact]
    public void Parse_MultilineDescription_JoinsIndentedLines()
    {
        var details = WingetShowParser.Parse(MultilineDescription);

        Assert.NotNull(details.Description);
        Assert.Contains("set of utilities for power users", details.Description);
        Assert.Contains("Inspired by the Windows 95 era", details.Description);
        Assert.Equal("https://github.com/microsoft/PowerToys", details.Homepage);
    }

    [Fact]
    public void Parse_EmptyOutput_ReturnsEmptyDetails()
    {
        var details = WingetShowParser.Parse(Array.Empty<string>());

        Assert.Null(details.Description);
        Assert.Null(details.Homepage);
        Assert.Null(details.Publisher);
    }

    [Fact]
    public void Parse_OnlyHeader_DoesNotCrash()
    {
        var details = WingetShowParser.Parse(new[] { "Найдено Что-то [Some.Id]" });

        Assert.Null(details.Description);
        Assert.Null(details.Homepage);
    }

    [Fact]
    public void SplitBlocks_KeepsIndentedLinesWithTheirBlock()
    {
        var blocks = WingetShowParser.SplitBlocks(MultilineDescription);

        var description = blocks.First(b => b.Text.Contains("PowerToys is a set of utilities"));
        Assert.Equal(2, description.Continuation.Count);
        Assert.Equal("Описание", description.Label);
    }

    [Fact]
    public void Parse_DescriptionWithColons_KeepsWholeValue()
    {
        var lines = new[]
        {
            "Found Weird [Weird.Pkg]",
            "Version: 1.0",
            "Publisher: Someone",
            "Description: Note: this is a colon inside the description text and it is long enough.",
            "Homepage: https://example.test/"
        };

        var details = WingetShowParser.Parse(lines);
        Assert.Contains("colon inside", details.Description);
        Assert.Equal("https://example.test/", details.Homepage);
    }
}
