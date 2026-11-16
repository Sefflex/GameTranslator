// SPDX-License-Identifier: AGPL-3.0-only

using GameTranslator.Core;
using GameTranslator.Core.LgTv;
using GameTranslator.RemotePlay;

namespace GameTranslator.Shell.Tests;

/// Sürekli okunan ek alanlar: ayar, ve çeviri sürerken alanın tuşa basmadan çevrilmesi.
public class LiveExtraAreaTests
{
    private static (AppController Controller, FakeServices Services) Ready(string? areaText)
    {
        var services = new FakeServices { ReaderLines = areaText is null ? null : Reading.FromText(areaText) };
        var store = new MemoryStore();
        store.Save(StoreKeys.AccountId, Enumerable.Repeat((byte)1, 8).ToArray());
        store.Save(StoreKeys.Console, new RegisteredConsole("192.168.1.253", "PS5", Enumerable.Repeat((byte)0x31, 16).ToArray(), Enumerable.Repeat((byte)2, 16).ToArray()));
        store.Save(StoreKeys.Tv, new LgTv("LG TV", "127.0.0.1"));
        store.Save(StoreKeys.TvKey, "tv-key");
        return (AppControllerTests.Make(services, store), services);
    }

    [Fact]
    public void ContinuousReadingIsOffByDefaultAndNeedsAnArea()
    {
        var settings = new UserSettings();
        Assert.Equal(0, settings.LiveExtraCount);
        // Alan çizilmeden "sürekli" tek başına bir şey okutmaz
        Assert.False(settings.WithExtraLive(2, true).ExtraLive(2));
        var on = settings.WithExtraRegion(2, new CropRegion()).WithExtraLive(2, true);
        Assert.True(on.ExtraLive(2));
        Assert.False(on.ExtraLive(1));
        Assert.Equal(1, on.LiveExtraCount);
        Assert.Equal(2, on.WithExtraRegion(3, new CropRegion()).WithExtraLive(3, true).LiveExtraCount);
        Assert.Equal(0, on.WithExtraRegion(2, null).LiveExtraCount);
    }

    [Fact]
    public void OldSettingsFileHasNoContinuousAreas()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<UserSettings>("""{"ExtraRegion1":{"Top":0.1,"Bottom":0.3,"Left":0.6,"Right":0.9}}""")!;
        Assert.NotNull(settings.ExtraRegion(1));
        Assert.False(settings.ExtraLive(1));
    }

    private static async Task<List<string>> Feed(AppController controller, FakeServices services, int milliseconds, List<string> shown)
    {
        for (var elapsed = 0; elapsed < milliseconds; elapsed += 100)
        {
            services.Streams[0].Emit(Frame.Blank(64, 64));
            await Task.Delay(100);
        }
        lock (shown) return [.. shown];
    }

    [Fact]
    public async Task LiveAreaIsTranslatedByItselfOnceAndNotRepeated()
    {
        var (controller, services) = Ready("Find the lighthouse keeper");
        controller.Settings = controller.Settings.WithExtraRegion(1, new CropRegion()).WithExtraLive(1, true).WithExtraTarget(1, ResultTarget.Pc);
        await controller.StartAsync();
        var shown = new List<string>();
        controller.PcResultReady += (text, _) => { lock (shown) shown.Add(text); };

        // İki okuma (aralık LiveAreaWatcher.EveryMs) gerekir: yazı durulunca bir kez çevrilir
        var after = await Feed(controller, services, LiveAreaWatcher.EveryMs + 900, shown);
        Assert.Equal(["TR: Find the lighthouse keeper"], after);
        // Yazı aynı kaldıkça yeniden çevrilmez
        after = await Feed(controller, services, (LiveAreaWatcher.EveryMs * 2) + 300, shown);
        Assert.Single(after);
        controller.Stop();
    }

    [Fact]
    public async Task AreaThatIsNotContinuousWaitsForItsKey()
    {
        var (controller, services) = Ready("Find the lighthouse keeper");
        controller.Settings = controller.Settings.WithExtraRegion(1, new CropRegion()).WithExtraTarget(1, ResultTarget.Pc);
        await controller.StartAsync();
        var shown = new List<string>();
        controller.PcResultReady += (text, _) => { lock (shown) shown.Add(text); };
        Assert.Empty(await Feed(controller, services, LiveAreaWatcher.EveryMs + 900, shown));
        // Tuşla (Num 1) yine çalışır
        Assert.Equal(ExtraRegionOutcome.Shown, await controller.TranslateExtraRegionAsync(1));
        controller.Stop();
    }

    [Fact]
    public async Task EmptyLiveAreaShowsNothing()
    {
        var (controller, services) = Ready(null);
        controller.Settings = controller.Settings.WithExtraRegion(1, new CropRegion()).WithExtraLive(1, true).WithExtraTarget(1, ResultTarget.Pc);
        await controller.StartAsync();
        var shown = new List<string>();
        controller.PcResultReady += (text, _) => { lock (shown) shown.Add(text); };
        // "Bu alanda yazı yok" iletisi sürekli okumada gösterilmez
        Assert.Empty(await Feed(controller, services, LiveAreaWatcher.EveryMs + 900, shown));
        controller.Stop();
    }
}
