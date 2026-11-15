// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.Json;

namespace GameTranslator.Shell.Tests;

public class PcBarSettingsTests
{
    [Fact]
    public void OldSettingsFileWithoutBarGetsDefaults()
    {
        var settings = JsonSerializer.Deserialize<UserSettings>("""{"AutoRegion":true,"SourceLanguage":"en"}""")!;
        Assert.Equal(new PcBarSettings(), settings.PcBar);
    }

    [Fact]
    public void BarSurvivesSaveAndLoad()
    {
        var bar = new PcBarSettings(Opacity: 35, WidthPercent: 60, Padding: 4, Corner: 0, Border: false);
        var json = JsonSerializer.Serialize(new UserSettings { PcBar = bar });
        Assert.Equal(bar, JsonSerializer.Deserialize<UserSettings>(json)!.PcBar);
    }

    [Fact]
    public void PartlyWrittenBarKeepsDefaultsForTheRest()
    {
        var settings = JsonSerializer.Deserialize<UserSettings>("""{"PcBar":{"Opacity":0}}""")!;
        Assert.Equal(new PcBarSettings() with { Opacity = 0 }, settings.PcBar);
    }

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(7, PcBarSettings.MinWidthPercent)]
    [InlineData(55, 55)]
    [InlineData(400, 100)]
    public void WidthBelowZeroMeansAutomaticAndTheRestIsClamped(int given, int expected) =>
        Assert.Equal(expected, new PcBarSettings(WidthPercent: given).Normalized().WidthPercent);

    [Fact]
    public void OutOfRangeValuesAreClamped()
    {
        var bar = new PcBarSettings(Opacity: 250, Padding: -3, Corner: 99).Normalized();
        Assert.Equal((100, 0, 30), (bar.Opacity, bar.Padding, bar.Corner));
    }
}
