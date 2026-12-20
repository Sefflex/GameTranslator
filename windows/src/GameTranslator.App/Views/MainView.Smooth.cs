// SPDX-License-Identifier: AGPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GameTranslator.App.Services;
using GameTranslator.Core;
using GameTranslator.Shell;

namespace GameTranslator.App.Views;

/// <summary>
/// Akıcı ekran sekmeleri (NVIDIA ve AMD aynı paneli kullanır): ekran kartı denetimi, NVIDIA bileşeninin lisans onayıyla
/// indirilmesi, kart / ses / ekran / kalite ayarları, başlatma ve çalışırken anlık ölçümler. Bkz. Services.SmoothScreen.
/// </summary>
public partial class MainView
{
    /// <summary>Kontroller ayardan doldurulurken seçim olayları ayarı yeniden yazmasın.</summary>
    private bool smoothLoading;
    /// <summary>SmoothScreen olaylarına bir kez bağlanılır (panel her açılışta yenilenir).</summary>
    private bool smoothWired;
    /// <summary>Süren NVIDIA bileşeni indirmesi (yoksa null).</summary>
    private CancellationTokenSource? smoothDownload;
    /// <summary>Çalışırken ölçümleri saniyede bir yeniler.</summary>
    private DispatcherTimer? smoothTimer;
    /// <summary>Ekran kartı denetiminin sonucu (SmoothScreen.Probe); null: denetleniyor.</summary>
    private (int Code, string Message)? smoothProbe;
    /// <summary>Panelin gösterdiği arka uç: SmoothScreen.Nvidia ya da SmoothScreen.Amd.</summary>
    private int smoothBackend;

    private SmoothScreenSettings SmoothSettings => (controller.Settings.SmoothScreen ?? new SmoothScreenSettings()).Normalized();

    private void SaveSmooth(Func<SmoothScreenSettings, SmoothScreenSettings> change) =>
        controller.Settings = controller.Settings with { SmoothScreen = change(SmoothSettings).Normalized() };

    /// <summary>Paneli arka uca göre yazar, aygıt listelerini doldurur ve ekran kartını (arka planda) denetler.</summary>
    private async void RefreshSmoothPanel(int backend)
    {
        if (smoothBackend != backend) smoothProbe = null;
        smoothBackend = backend;
        var amd = backend == SmoothScreen.Amd;
        SmoothTitle.Text = amd ? Localizer.Current["Smooth Screen (AMD)"] : Localizer.Current["Smooth Screen (NVIDIA)"];
        SmoothIntro.Text = amd
            ? Localizer.Current["For capture card players: your AMD graphics card adds a new frame between every two frames of the game, so a 30 fps game plays at 60 fps on your computer screen. The sound of the card plays along, and the Turkish subtitles stay on top. It does not work with Remote Play."]
            : Localizer.Current["For capture card players: your NVIDIA graphics card adds a new frame between every two frames of the game, so a 30 fps game plays at 60 fps on your computer screen. The sound of the card plays along, and the Turkish subtitles stay on top. It does not work with Remote Play."];
        SmoothNeedsText.Text = amd
            ? Localizer.Current["Needs an AMD Radeon graphics card and AMD Software: Adrenalin 24.6.1 or newer. It comes with the AMD driver; there is nothing to download."]
            : Localizer.Current["Needs an NVIDIA GeForce RTX 40 or RTX 50 series card and an up-to-date driver."];
        // AMD'nin kare üretimi sürücüyle gelir; indirilecek bileşen yalnız NVIDIA'da var.
        SmoothNvidiaComponent.Visibility = amd ? Visibility.Collapsed : Visibility.Visible;
        UpdateSmoothState();
        if (!smoothWired)
        {
            smoothWired = true;
            // Akıcı ekran kapanınca altyazı ayarlardaki görüntü kaynağının ekranına döner.
            SmoothScreen.OverlayTarget = () => controller.Settings.DesktopWindowName;
            SmoothScreen.RunningChanged += _ => UpdateSmoothState();
            SmoothScreen.Stopped += reason =>
            {
                if (reason is not null) SmoothStateText.Text = reason;
            };
        }

        smoothLoading = true;
        try
        {
            var smooth = SmoothSettings;
            SmoothDeviceChoice.Items.Clear();
            SmoothDeviceChoice.Items.Add(new ComboBoxItem { Content = Localizer.Current["Automatic"], Tag = "" });
            foreach (var device in await Task.Run(() => CaptureDeviceStreamSession.List()))
                SmoothDeviceChoice.Items.Add(new ComboBoxItem { Content = device.Name, Tag = device.Name });
            Select(SmoothDeviceChoice, smooth.Device ?? "");

            SmoothAudioChoice.Items.Clear();
            SmoothAudioChoice.Items.Add(new ComboBoxItem { Content = Localizer.Current["Automatic (the card's sound)"], Tag = "" });
            SmoothAudioChoice.Items.Add(new ComboBoxItem { Content = Localizer.Current["No sound"], Tag = SmoothScreenSettings.NoAudio });
            foreach (var (id, name) in await SmoothScreen.AudioInputsAsync())
                SmoothAudioChoice.Items.Add(new ComboBoxItem { Content = name, Tag = id });
            Select(SmoothAudioChoice, smooth.AudioDevice ?? "");

            SmoothMonitorChoice.Items.Clear();
            foreach (var monitor in WindowCaptureService.GetDisplayMonitors())
            {
                SmoothMonitorChoice.Items.Add(new ComboBoxItem
                {
                    Content = Localizer.Current.Format("Monitor %@", monitor.Index + 1) + $": {monitor.Width}x{monitor.Height}" +
                              (monitor.IsPrimary ? " " + Localizer.Current["(Main Display)"] : ""),
                    Tag = monitor.Index.ToString(),
                });
            }
            Select(SmoothMonitorChoice, smooth.Monitor.ToString());
            if (SmoothMonitorChoice.SelectedIndex < 0 && SmoothMonitorChoice.Items.Count > 0) SmoothMonitorChoice.SelectedIndex = 0;

            Select(SmoothQualityChoice, smooth.Quality.ToString());
            SmoothAudioOffset.Value = smooth.AudioOffsetMs;
            SmoothUpscaleCheck.IsChecked = !smooth.NoUpscale;
            SmoothAudioOffsetText.Text = OffsetText(smooth.AudioOffsetMs);
        }
        finally
        {
            smoothLoading = false;
        }

        // Denetim beklerken kullanıcı öbür sekmeye geçtiyse sonuç yazılmaz.
        var probe = await Task.Run(() => SmoothScreen.Probe(backend));
        if (smoothBackend != backend) return;
        smoothProbe = probe;
        UpdateSmoothState();
    }

    /// <summary>Etiketi verilen öğeyi seçer; yoksa ilk öğeyi.</summary>
    private static void Select(ComboBox box, string tag)
    {
        foreach (var item in box.Items)
        {
            if (item is ComboBoxItem { Tag: string value } choice && value == tag)
            {
                box.SelectedItem = choice;
                return;
            }
        }
        box.SelectedIndex = box.Items.Count > 0 ? 0 : -1;
    }

    /// <summary>Ses gecikmesinin yazısı: 0 "Otomatik", değilse "+40 ms" gibi.</summary>
    private static string OffsetText(int ms) => ms == 0 ? Localizer.Current["Auto"] : $"{ms:+0;-0} ms";

    /// <summary>Kart denetimi, bileşen durumu ve başlat düğmesi; çalışırken ölçüm satırı.</summary>
    private void UpdateSmoothState()
    {
        var amd = smoothBackend == SmoothScreen.Amd;
        var runtimeReady = amd || NvidiaRuntime.IsInstalled;
        var probe = smoothProbe;
        // NVIDIA'da "bileşen yok" hatası kartın uygun olduğunu gösterir: bileşen indirilince çalışır.
        var gpuReady = probe is { Code: SmoothScreen.Ok } || !amd && probe is { Code: SmoothScreen.ErrRuntime };
        SmoothGpuText.Text = probe switch
        {
            null => Localizer.Current["Checking the graphics card…"],
            { Code: SmoothScreen.Ok } => "✓ " + probe.Value.Message,
            { Code: SmoothScreen.ErrRuntime } when !amd => "✓ " + Localizer.Current["NVIDIA RTX graphics card found"],
            _ => "✕ " + SmoothScreen.Describe(probe.Value.Code, probe.Value.Message, smoothBackend),
        };
        SmoothRuntimeText.Text = runtimeReady
            ? "✓ " + Localizer.Current["The NVIDIA component is installed."]
            : Localizer.Current.Format("The NVIDIA component (about %@ MB) is needed once. It comes from NVIDIA's own server.", (NvidiaRuntime.DownloadBytes / (1024 * 1024)).ToString());
        SmoothDownloadPanel.Visibility = NvidiaRuntime.IsInstalled ? Visibility.Collapsed : Visibility.Visible;
        SmoothRemoveButton.Visibility = NvidiaRuntime.IsInstalled && !SmoothScreen.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        SmoothDownloadButton.IsEnabled = SmoothLicenseCheck.IsChecked == true && smoothDownload is null && gpuReady;

        var running = SmoothScreen.IsRunning;
        SmoothStartButton.Content = running ? Localizer.Current["Stop Smooth Screen"] : Localizer.Current["Start Smooth Screen"];
        SmoothStartButton.IsEnabled = running || runtimeReady && gpuReady;
        if (running)
        {
            SmoothStateText.Text = Localizer.Current["Running. Press Esc on the picture to close it."];
            SmoothStatsText.Visibility = Visibility.Visible;
            smoothTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateSmoothStats(), Dispatcher);
            smoothTimer.Start();
        }
        else
        {
            smoothTimer?.Stop();
            SmoothStatsText.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>"Oyun 30 fps → ekran 60 fps · 1920x1080 · gecikme 31 ms" gibi tek satır.</summary>
    private void UpdateSmoothStats()
    {
        if (SmoothScreen.CurrentStats() is { } stats)
        {
            var size = stats.Upscaler != 0
                ? $"{stats.Width}x{stats.Height} → {stats.OutWidth}x{stats.OutHeight} ({(stats.Upscaler == 2 ? "AMD Video Super Resolution" : "NVIDIA RTX Video")}, {stats.UpscaleMs:0.0} ms)"
                : $"{stats.Width}x{stats.Height}";
            SmoothStatsText.Text = Localizer.Current.Format("Game %@ fps → screen %@ fps", stats.DistinctFps.ToString("0"), stats.OutputFps.ToString("0")) +
                                   "  ·  " + size +
                                   "  ·  " + Localizer.Current.Format("delay %@ ms", stats.DelayMs.ToString("0")) +
                                   (stats.AudioDelayMs > 0 ? "  ·  " + Localizer.Current.Format("sound %@ ms", stats.AudioDelayMs.ToString("0")) : "") +
                                   (stats.FgActive != 0 ? $"  ·  {(SmoothScreen.Backend == SmoothScreen.Amd ? "AMD" : "NVIDIA")} {stats.VfgMs:0.0} ms" : "");
        }
    }

    private void OnSmoothSetting(object sender, SelectionChangedEventArgs e)
    {
        if (loading || smoothLoading) return;
        SaveSmooth(s => s with
        {
            Device = Tag(SmoothDeviceChoice) is { Length: > 0 } device ? device : null,
            AudioDevice = Tag(SmoothAudioChoice) is { Length: > 0 } audio ? audio : null,
            Monitor = int.TryParse(Tag(SmoothMonitorChoice), out var monitor) ? monitor : 0,
            Quality = int.TryParse(Tag(SmoothQualityChoice), out var quality) ? quality : 1,
        });

        static string Tag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    }

    /// <summary>Ses gecikmesi açıkken de hemen uygulanır.</summary>
    private void OnSmoothAudioOffset(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Kaydırıcı XAML kurulurken, yazı alanı oluşmadan olay verebilir.
        if (SmoothAudioOffsetText == null) return;
        var ms = (int)Math.Round(e.NewValue);
        SmoothAudioOffsetText.Text = OffsetText(ms);
        if (loading || smoothLoading) return;
        SaveSmooth(s => s with { AudioOffsetMs = ms });
        SmoothScreen.SetAudioOffset(ms);
    }

    private void OnSmoothLicense(object sender, RoutedEventArgs e) => UpdateSmoothState();

    private void OnSmoothUpscale(object sender, RoutedEventArgs e)
    {
        if (loading || smoothLoading) return;
        SaveSmooth(s => s with { NoUpscale = SmoothUpscaleCheck.IsChecked != true });
    }

    private void OnSmoothLicenseLink(object sender, RoutedEventArgs e) => CapicheLink.Browse(NvidiaRuntime.LicenseUrl);

    private void OnSmoothTermsLink(object sender, RoutedEventArgs e) => CapicheLink.Browse(NvidiaRuntime.AiTermsUrl);

    /// <summary>Lisans onaylanınca NVIDIA bileşeni NVIDIA'nın sunucusundan indirilir; sonra kart yeniden denetlenir.</summary>
    private async void OnSmoothDownload(object sender, RoutedEventArgs e)
    {
        if (smoothDownload is not null) return;
        smoothDownload = new CancellationTokenSource();
        SmoothDownloadProgress.Visibility = Visibility.Visible;
        SmoothDownloadProgress.Value = 0;
        SmoothDownloadText.Text = Localizer.Current["Downloading from NVIDIA…"];
        UpdateSmoothState();
        var progress = new Progress<double>(p =>
        {
            SmoothDownloadProgress.Value = p;
            SmoothDownloadText.Text = $"{p * 100:0}%";
        });
        try
        {
            var token = smoothDownload.Token;
            await Task.Run(() => NvidiaRuntime.InstallAsync(progress, token), token);
            SmoothDownloadText.Text = "";
            SubtitleLog.Write("akıcı ekran: kullanıcı NVIDIA lisansını kabul edip bileşeni indirdi");
        }
        catch (Exception ex)
        {
            SubtitleLog.Write($"akıcı ekran: NVIDIA bileşeni inmedi: {ex.Message}");
            SmoothDownloadText.Text = Localizer.Current["Download failed. Check the internet connection and try again."];
        }
        finally
        {
            smoothDownload = null;
            SmoothDownloadProgress.Visibility = Visibility.Collapsed;
        }
        smoothProbe = await Task.Run(() => SmoothScreen.Probe(SmoothScreen.Nvidia));
        UpdateSmoothState();
    }

    /// <summary>Bileşeni siler; lisans onayı da geri alınır (yeniden indirmek için yeniden onaylanır).</summary>
    private void OnSmoothRemove(object sender, RoutedEventArgs e)
    {
        if (SmoothScreen.IsRunning) return;
        NvidiaRuntime.Remove();
        SmoothLicenseCheck.IsChecked = false;
        UpdateSmoothState();
    }

    private async void OnSmoothStart(object sender, RoutedEventArgs e)
    {
        if (SmoothScreen.IsRunning)
        {
            SubtitleLog.Write("akıcı ekran: kullanıcı durdurdu");
            SmoothScreen.Stop();
            UpdateSmoothState();
            return;
        }
        SmoothStartButton.IsEnabled = false;
        SmoothStateText.Text = smoothBackend == SmoothScreen.Amd ? Localizer.Current["Starting…"] : Localizer.Current["Starting… (loading the NVIDIA model)"];
        var error = await SmoothScreen.StartAsync(controller.Settings, smoothBackend);
        if (error is not null) SmoothStateText.Text = error;
        UpdateSmoothState();
    }
}
