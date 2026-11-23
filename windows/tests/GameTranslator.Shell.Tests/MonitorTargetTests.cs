// SPDX-License-Identifier: AGPL-3.0-only

using GameTranslator.Shell;
using Xunit;

namespace GameTranslator.Shell.Tests;

/// <summary>
/// Bilgisayardaki altyazı, açılışta kullanıcının seçtiği monitörde çıkmalı; ekran ölçeklemesi %100 değilken de yeri
/// kaymamalı (1.8.46 sonrası kullanıcı bildirimi: her açılışta altyazı ekranın üstüne çıkıyordu).
/// </summary>
public sealed class MonitorTargetTests
{
    private static readonly IReadOnlyList<MonitorArea> Two =
    [
        new(0, 0, 0, 1920, 1020, 1.5, true),
        new(1, 1920, 0, 1920, 1040, 1.0, false),
    ];

    [Fact]
    public void TryParseIndex_ReadsMonitorTargets()
    {
        Assert.True(MonitorTarget.TryParseIndex("monitor:1", out var index));
        Assert.Equal(1, index);
        Assert.True(MonitorTarget.TryParseIndex("MONITOR:0", out index));
        Assert.Equal(0, index);
        Assert.False(MonitorTarget.TryParseIndex("window:PS Remote Play", out _));
        Assert.False(MonitorTarget.TryParseIndex("monitor:x", out _));
        Assert.False(MonitorTarget.TryParseIndex(null, out _));
    }

    [Fact]
    public void Resolve_PicksTheSavedMonitor() => Assert.Equal(1, MonitorTarget.Resolve("monitor:1", Two)!.Index);

    [Fact]
    public void Resolve_MissingMonitorFallsBackToPrimary() => Assert.True(MonitorTarget.Resolve("monitor:5", Two)!.IsPrimary);

    [Fact]
    public void Resolve_NonMonitorTargetIsNull()
    {
        Assert.Null(MonitorTarget.Resolve("capture:Elgato HD60 X", Two));
        Assert.Null(MonitorTarget.Resolve(null, Two));
        Assert.Null(MonitorTarget.Resolve("monitor:0", []));
    }

    [Fact]
    public void ToDips_DividesBySystemScale() =>
        Assert.Equal((0d, 0d, 1280d, 680d), MonitorTarget.ToDips(new(0, 0, 0, 1920, 1020, 1.5, true), 1.5));

    [Fact]
    public void ToDips_SecondMonitorUsesTheSameSystemScale()
    {
        var (left, top, width, height) = MonitorTarget.ToDips(new(1, 1920, 0, 1920, 1040, 1.0, false), 1.5);
        Assert.Equal(1280d, left);
        Assert.Equal(0d, top);
        Assert.Equal(1280d, width);
        Assert.Equal(1040d / 1.5, height, 6);
    }

    [Fact]
    public void ToDips_ZeroOrNegativeScaleIsTreatedAsHundredPercent() =>
        Assert.Equal((0d, 0d, 1920d, 1080d), MonitorTarget.ToDips(new(0, 0, 0, 1920, 1080, 1.0, true), 0));
}
