// SPDX-License-Identifier: AGPL-3.0-only

using GameTranslator.Core;
using GameTranslator.Core.LgTv;
using GameTranslator.RemotePlay;

namespace GameTranslator.Shell.Tests;

public class ExtraRegionTests
{
    private static (AppController Controller, FakeServices Services) Ready()
    {
        var services = new FakeServices();
        var store = new MemoryStore();
        store.Save(StoreKeys.AccountId, Enumerable.Repeat((byte)1, 8).ToArray());
        store.Save(StoreKeys.Console, new RegisteredConsole("192.168.1.253", "PS5", Enumerable.Repeat((byte)0x31, 16).ToArray(), Enumerable.Repeat((byte)2, 16).ToArray()));
        store.Save(StoreKeys.Tv, new LgTv("LG TV", "127.0.0.1"));
        store.Save(StoreKeys.TvKey, "tv-key");
        return (AppControllerTests.Make(services, store), services);
    }

    /// <summary>Profilin sürekli okunan alanına düşen satır altyazı sayılmaz (GTA 6: görev yazısı altyazı şeridinin altında).</summary>
    [Fact]
    public void SubtitleReadingSkipsLinesInsideExtraAreas()
    {
        var watched = new UserSettings().WithGameProfile("gta6").WatchedAreas();
        // Okunan alan altyazı şeridi %76–100; satırlar bu alana göre (0–1) verilir.
        var area = new TextBox(0.1, 0.76, 0.9, 1.0);
        var subtitle = new TextLine("Lucia: Get in, we're late.", new TextBox(0.2, 0.30, 0.8, 0.40));   // ekranda ~%84
        var objective = new TextLine("Follow Brian", new TextBox(0.45, 0.80, 0.55, 0.88));           // ekranda ~%96, ortada
        var kept = AppController.WithoutWatchedAreas(new Reading([subtitle, objective]), area, watched);
        Assert.Equal(["Lucia: Get in, we're late."], kept.Lines.Select(line => line.Text));
        Assert.Same(kept, AppController.WithoutWatchedAreas(kept, area, []));
    }

    /// <summary>
    /// 1.9.4: sürekli okunan alanlar oyun profilinden gelir. GTA 6 profili üç alanı (görev, ipucu kutusu, telefon mesajı)
    /// okur; GTA 6 seçeneklerinde HUD kapanınca görev ve ipucu, mesaj kartı kapanınca telefon mesajı okunmaz.
    /// </summary>
    [Fact]
    public void Gta6ProfileWatchesItsThreeAreas()
    {
        var settings = new UserSettings().WithGameProfile("gta6");
        Assert.Equal(["objective", "help", "phone_message"], settings.WatchedAreas().Select(area => area.Id));
        Assert.Equal(["phone_message"], (settings with { Gta6 = new Gta6Options(Hud: false) }).WatchedAreas().Select(area => area.Id));
        Assert.Equal(["objective", "help"], (settings with { Gta6 = new Gta6Options(MessageCard: false) }).WatchedAreas().Select(area => area.Id));
    }

    /// <summary>Eski tek tık GTA 6 ayarı yuvaları hâlâ doldurur, ama sürekli okuma artık profile bağlıdır.</summary>
    [Fact]
    public void Gta6ReadingFillsTheSlots()
    {
        var settings = new UserSettings { AutoRegion = false }.WithGta6Reading();
        Assert.True(settings.AutoRegion);
        Assert.True(settings.HasExtraPreset(ExtraAreaPreset.BottomObjective));
        Assert.True(settings.HasExtraPreset(ExtraAreaPreset.HelpBox));
        Assert.True(settings.HasExtraPreset(ExtraAreaPreset.PhoneMessage));
        Assert.Empty(settings.WatchedAreas());
    }

    /// <summary>Hazır alan boş ilk yuvaya girer; üç yuva doluysa ayar değişmez; kapatınca yuva boşalır.</summary>
    [Fact]
    public void PresetAreasFillFreeSlotsUpToThree()
    {
        var settings = new UserSettings()
            .WithExtraPreset(ExtraAreaPreset.HelpBox, true)
            .WithExtraPreset(ExtraAreaPreset.PhoneMessage, true)
            .WithExtraPreset(ExtraAreaPreset.Quest, true);
        Assert.True(settings.HasExtraPreset(ExtraAreaPreset.Quest));
        var full = settings.WithExtraPreset(ExtraAreaPreset.Notification, true);
        Assert.False(full.HasExtraPreset(ExtraAreaPreset.Notification));
        Assert.Equal(settings, full);
        var freed = settings.WithExtraPreset(ExtraAreaPreset.PhoneMessage, false).WithExtraPreset(ExtraAreaPreset.Notification, true);
        Assert.True(freed.HasExtraPreset(ExtraAreaPreset.Notification));
        Assert.False(freed.HasExtraPreset(ExtraAreaPreset.PhoneMessage));
    }

    [Fact]
    public void LiveRegionsAreOffByDefault()
    {
        var settings = new UserSettings();
        Assert.Empty(settings.WatchedAreas());
        for (var slot = 1; slot <= UserSettings.ExtraRegionCount; slot++) Assert.False(settings.ExtraLive(slot));
    }

    /// <summary>1.9.4: elle açılan "sürekli oku" yuvaları okunmaz; yalnız seçili profilin alanları okunur.</summary>
    [Fact]
    public void OnlyProfileAreasAreWatched()
    {
        var settings = new UserSettings().WithExtraRegion(1, ExtraAreaPreset.Quest.Region()).WithExtraLive(1, true);
        Assert.Empty(settings.WatchedAreas());
        var objective = settings.WithGameProfile("gta6").WatchedAreas()[0];
        Assert.Equal("objective", objective.Id);
        Assert.Equal("GTA 6 gorev", objective.Name);
        Assert.Empty(settings.WithGameProfile("gta6").WithGameProfile(null).WatchedAreas());
    }

    [Fact]
    public void ExtraRegionsAreOffByDefault()
    {
        var settings = new UserSettings();
        Assert.Null(settings.ExtraRegion(1));
        Assert.Null(settings.ExtraRegion(2));
    }

    [Fact]
    public void ExtraRegionIsSetAndClearedBySlot()
    {
        var region = new CropRegion(0.1, 0.3, 0.6, 0.95);
        var settings = new UserSettings().WithExtraRegion(2, region);
        Assert.Null(settings.ExtraRegion(1));
        Assert.Equal(region, settings.ExtraRegion(2));
        Assert.Null(settings.WithExtraRegion(2, null).ExtraRegion(2));
    }

    [Fact]
    public async Task UnconfiguredRegionDoesNothing()
    {
        var (controller, _) = Ready();
        Assert.Equal(ExtraRegionOutcome.NotConfigured, await controller.TranslateExtraRegionAsync(1));
    }

    [Fact]
    public async Task NothingHappensWhileTranslationIsStopped()
    {
        var (controller, _) = Ready();
        controller.Settings = controller.Settings.WithExtraRegion(1, new CropRegion());
        Assert.Equal(ExtraRegionOutcome.NotRunning, await controller.TranslateExtraRegionAsync(1));
    }

    [Fact]
    public async Task EmptyRegionReportsNoText()
    {
        var (controller, services) = Ready();
        controller.Settings = controller.Settings.WithExtraRegion(1, new CropRegion());
        await controller.StartAsync();
        services.Streams[0].Emit(Frame.Blank(64, 64));
        Assert.Equal(ExtraRegionOutcome.NoText, await controller.TranslateExtraRegionAsync(1));
        controller.Stop();
    }

    [Fact]
    public void FreeAreaResultShowsOnTheTvByDefault() =>
        Assert.Equal(ResultTarget.Tv, new UserSettings().FreeAreaTarget);

    [Fact]
    public async Task FreeAreaDoesNothingWhileTranslationIsStopped()
    {
        var (controller, _) = Ready();
        var (outcome, result) = await controller.TranslateAreaAsync(Frame.Blank(64, 64), new CropRegion());
        Assert.Equal(ExtraRegionOutcome.NotRunning, outcome);
        Assert.Null(result);
    }

    [Fact]
    public async Task FreeAreaWithoutTextReportsNoText()
    {
        var (controller, _) = Ready();
        await controller.StartAsync();
        var (outcome, result) = await controller.TranslateAreaAsync(Frame.Blank(64, 64), new CropRegion(0.2, 0.4, 0.2, 0.4));
        Assert.Equal(ExtraRegionOutcome.NoText, outcome);
        Assert.Null(result);
        controller.Stop();
    }

    [Fact]
    public void SnapshotRequestReachesListeners()
    {
        var (controller, _) = Ready();
        var raised = 0;
        controller.SnapshotRequested += () => raised++;
        controller.RequestSnapshot();
        Assert.Equal(1, raised);
    }

    [Fact]
    public void ExtraAreaResultsShowOnTheTvByDefault()
    {
        var settings = new UserSettings();
        for (var slot = 1; slot <= UserSettings.ExtraRegionCount; slot++) Assert.Equal(ResultTarget.Tv, settings.ExtraTarget(slot));
    }

    [Fact]
    public void ThirdAreaAndItsTargetAreStoredSeparately()
    {
        var region = new CropRegion(0.3, 0.6, 0.3, 0.7);
        var settings = new UserSettings().WithExtraRegion(3, region).WithExtraTarget(3, ResultTarget.Both);
        Assert.Equal(region, settings.ExtraRegion(3));
        Assert.Equal(ResultTarget.Both, settings.ExtraTarget(3));
        Assert.Null(settings.ExtraRegion(1));
        Assert.Equal(ResultTarget.Tv, settings.ExtraTarget(1));
    }

    [Fact]
    public async Task PcTargetRaisesThePcResultOnly()
    {
        var (controller, services) = Ready();
        controller.Settings = controller.Settings.WithExtraRegion(3, new CropRegion()).WithExtraTarget(3, ResultTarget.Pc);
        await controller.StartAsync();
        services.Streams[0].Emit(Frame.Blank(64, 64));
        string? shown = null;
        controller.PcResultReady += (text, _) => shown = text;
        Assert.Equal(ExtraRegionOutcome.NoText, await controller.TranslateExtraRegionAsync(3));
        Assert.Equal("No text found in this area.", shown);
        controller.Stop();
    }

    [Fact]
    public async Task TvTargetDoesNotRaiseThePcResult()
    {
        var (controller, services) = Ready();
        controller.Settings = controller.Settings.WithExtraRegion(1, new CropRegion());
        await controller.StartAsync();
        services.Streams[0].Emit(Frame.Blank(64, 64));
        var raised = false;
        controller.PcResultReady += (_, _) => raised = true;
        await controller.TranslateExtraRegionAsync(1);
        Assert.False(raised);
        controller.Stop();
    }
}

public class ScreenTranslationControllerTests
{
    private static (AppController Controller, FakeServices Services) Ready()
    {
        var services = new FakeServices();
        var store = new MemoryStore();
        store.Save(StoreKeys.AccountId, Enumerable.Repeat((byte)1, 8).ToArray());
        store.Save(StoreKeys.Console, new RegisteredConsole("192.168.1.253", "PS5", Enumerable.Repeat((byte)0x31, 16).ToArray(), Enumerable.Repeat((byte)2, 16).ToArray()));
        store.Save(StoreKeys.Tv, new LgTv("LG TV", "127.0.0.1"));
        store.Save(StoreKeys.TvKey, "tv-key");
        return (AppControllerTests.Make(services, store), services);
    }

    [Fact]
    public async Task DoesNothingWhileTranslationIsStopped()
    {
        var (controller, _) = Ready();
        Assert.Equal(ScreenOutcome.NotRunning, await controller.TranslateScreenAsync());
    }

    [Fact]
    public async Task EmptyScreenReportsNoText()
    {
        var (controller, services) = Ready();
        await controller.StartAsync();
        services.Streams[0].Emit(Frame.Blank(64, 64));
        Assert.Equal(ScreenOutcome.NoText, await controller.TranslateScreenAsync());
        controller.Stop();
    }

    [Fact]
    public async Task SecondPressRemovesTheTranslations()
    {
        var (controller, services) = Ready();
        services.ReaderLines = new Reading([new TextLine("Open the door.", new TextBox(0.4, 0.8, 0.6, 0.84))]);
        await controller.StartAsync();
        services.Streams[0].Emit(Frame.Blank(64, 64));
        Assert.Equal(ScreenOutcome.Shown, await controller.TranslateScreenAsync());
        Assert.Equal(ScreenOutcome.Cleared, await controller.TranslateScreenAsync());
        Assert.Equal(ScreenOutcome.Shown, await controller.TranslateScreenAsync());
        controller.Stop();
    }
}
