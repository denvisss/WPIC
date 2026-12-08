using WPIC.Services;
using Xunit;

namespace WPIC.Tests;

/// <summary>
/// Разбор вывода `pnputil /enum-drivers`. Вывод локализован, поэтому ориентируемся
/// на имя oemNN.inf (от языка не зависит), а не на подписи полей.
/// </summary>
public class PnputilParserTests
{
    // Реальный вывод pnputil на русской Windows
    private const string Russian = """
        Microsoft PnP Utility

         Published Name:     oem18.inf
         Original Name:      adafruitcircuitplayground.inf
         Provider Name:      Adafruit Industries LLC
         Class Name:         Ports
         Class GUID:         {4d36e978-e325-11ce-bfc1-08002be10318}
         Driver Version:     02/25/2016 6.2.2600.0
         Signer Name:        Adafruit Industries
         Attributes:         Legacy
         WHCP Version:       Unknown

         Published Name:     oem56.inf
         Original Name:      amdafd.inf
         Provider Name:      AMD
         Class Name:         System
         Driver Version:     06/07/2024 24.10.0.1
         Signer Name:        Microsoft Windows Hardware Compatibility Publisher
         Attributes:         Legacy

        """;

    // Тот же вывод на немецкой Windows: подписи другие, имя oemNN.inf — то же
    private const string German = """
        Microsoft PnP Utility

         Published Name:     oem3.inf
         Original Name:      nvlddmkm.inf
         Anbietername:       NVIDIA
         Klassenname:        Display
         Treiberversion:     01/02/2024 1.0.0
        """;

    [Fact]
    public void Parse_FindsAllOemDrivers()
    {
        var drivers = PnputilParser.Parse(Russian);

        Assert.Equal(2, drivers.Count);
        Assert.Equal("oem18.inf", drivers[0].PublishedName);
        Assert.Equal("oem56.inf", drivers[1].PublishedName);
    }

    [Fact]
    public void Parse_KeepsProviderAndVersion()
    {
        var drivers = PnputilParser.Parse(Russian);

        Assert.Contains("Adafruit", drivers[0].Details);
        Assert.Contains("6.2.2600.0", drivers[0].Details);
        Assert.Contains("AMD", drivers[1].Details);
    }

    [Fact]
    public void Parse_UnknownLanguage_StillFindsDrivers()
    {
        var drivers = PnputilParser.Parse(German);

        Assert.Single(drivers);
        Assert.Equal("oem3.inf", drivers[0].PublishedName);
    }

    [Fact]
    public void Parse_EmptyOutput_ReturnsEmpty()
    {
        Assert.Empty(PnputilParser.Parse(Array.Empty<string>()));
        Assert.Empty(PnputilParser.Parse(new[] { "", "   " }));
    }

    [Fact]
    public void Parse_OutputWithoutOemNames_ReturnsEmpty()
    {
        var output = "Microsoft PnP Utility\n\nNo published driver packages exist in the driver store.\n";
        Assert.Empty(PnputilParser.Parse(output));
    }

    [Theory]
    [InlineData("oem12.inf", true)]
    [InlineData("OEM12.INF", true)]
    [InlineData("oem12.inf.txt", false)]
    [InlineData("my12.inf", false)]
    [InlineData("oem12.exe", false)]
    [InlineData("oem.inf", false)]
    [InlineData("../oem12.inf", false)]
    public void IsOemName_AcceptsOnlyExactOemInf(string name, bool expected) =>
        Assert.Equal(expected, PnputilParser.IsOemName(name));

    [Fact]
    public void Parse_KeepsDriverWithEmptyDetails()
    {
        var output = "Published Name:     oem7.inf\n";
        var drivers = PnputilParser.Parse(output);

        Assert.Single(drivers);
        Assert.Equal("oem7.inf", drivers[0].PublishedName);
    }
}
