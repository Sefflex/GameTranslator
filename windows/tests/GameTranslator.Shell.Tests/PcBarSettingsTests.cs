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

    /// Kullanıcının fareyle çizdiği kutu (yer + boyut) kaydedilip geri okunur; eski ayar dosyasında yoktur.
    [Fact]
    public void HandDrawnBoxSurvivesSaveAndLoad()
    {
        var bar = new PcBarSettings(Box: new PcBarBox(0.25, 0.8, 0.5, 0.09));
        var json = JsonSerializer.Serialize(new UserSettings { PcBar = bar });
        Assert.Equal(bar, JsonSerializer.Deserialize<UserSettings>(json)!.PcBar.Normalized());
        Assert.Null(JsonSerializer.Deserialize<UserSettings>("""{"PcBar":{"Opacity":50}}""")!.PcBar.Box);
    }

    [Fact]
    public void BoxOnASecondMonitorIsKept()
    {
        // Çalışma alanının dışına (soldaki ya da sağdaki ekrana) taşınmış kutu geçerlidir
        var box = new PcBarBox(-0.6, 0.1, 0.4, 0.08);
        Assert.Equal(box, new PcBarSettings(Box: box).Normalized().Box);
        Assert.Equal(1.3, new PcBarSettings(Box: box with { Left = 1.3 }).Normalized().Box!.Left);
    }

    [Theory]
    [InlineData(0.5, 0.5, 0.0, 0.1)]                    // genişlik yok
    [InlineData(0.5, 0.5, 0.3, -0.1)]                   // eksi yükseklik
    [InlineData(double.NaN, 0.5, 0.3, 0.1)]
    [InlineData(0.5, double.PositiveInfinity, 0.3, 0.1)]
    [InlineData(40, 0.5, 0.3, 0.1)]                     // ekranlardan çok uzakta
    public void BrokenBoxIsDropped(double left, double top, double width, double height) =>
        Assert.Null(new PcBarSettings(Box: new PcBarBox(left, top, width, height)).Normalized().Box);

    [Fact]
    public void BoxSizeIsKeptWithinUsableLimits()
    {
        var tiny = new PcBarSettings(Box: new PcBarBox(0.1, 0.1, 0.001, 0.001)).Normalized().Box!;
        Assert.Equal((PcBarBox.MinWidth, PcBarBox.MinHeight), (tiny.Width, tiny.Height));
        var huge = new PcBarSettings(Box: new PcBarBox(0, 0, 9, 9)).Normalized().Box!;
        Assert.Equal((1.5, 1.0), (huge.Width, huge.Height));
    }

    [Fact]
    public void OutOfRangeValuesAreClamped()
    {
        var bar = new PcBarSettings(Opacity: 250, Padding: -3, Corner: 99).Normalized();
        Assert.Equal((100, 0, 30), (bar.Opacity, bar.Padding, bar.Corner));
    }
}
