// SPDX-License-Identifier: AGPL-3.0-only

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;
using GameTranslator.App.Controls;
using GameTranslator.App.Services;
using GameTranslator.Core;
using GameTranslator.Core.LgTv;
using GameTranslator.RemotePlay;
using GameTranslator.Shell;
using GameTranslator.Translation;
using Microsoft.Win32;

namespace GameTranslator.App.Views;

/// <summary>Altyazı geçmişi öğesi.</summary>
public sealed class SubtitleHistoryItem
{
    public required string Turkish { get; init; }
    public required string English { get; init; }
    public required string Time { get; init; }
    /// <summary>Satır oyun paketinden mi geldi (insan çevirisi) yoksa çeviri motorundan mı.</summary>
    public bool FromPack { get; init; }
    public string Summary => $"[{Time}] {(FromPack ? "📦" : "📺")} {Turkish}  |  🎮 {English}";
}

/// <summary>Ana ekran: Mac sürümüyle birebir aynı 2 panelli modern arayüz ve 5 sekme.</summary>
public partial class MainView : UserControl
{
    private readonly AppController controller;
    private readonly DispatcherTimer connectionWatch = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly ObservableCollection<SubtitleHistoryItem> history = new();
    private bool loading = true;
    private string selectedColor = "#FFFFFF";
    private bool isMutePc = true;
    private string selectedPreset = "BottomCenter";
    private int isRenderingLiveFrame = 0;
    private DateTime lastThumbnailUpdate = DateTime.MinValue;

    public MainView(AppController controller)
    {
        this.controller = controller;
        DataContext = controller;
        InitializeComponent();

        HistoryListBox.ItemsSource = history;
        controller.PropertyChanged += OnChanged;
        connectionWatch.Tick += async (_, _) => await controller.CheckConnectionsAsync();

        // Geçmiş denetleyicide tutulur ve history.json'a yazılır; önceki oturumların satırları da görünür.
        ReloadHistory();

        Loaded += (_, _) =>
        {
            connectionWatch.Start();
            LoadSettings();
            UpdateOcrBox();
            UpdateTvPreview();
        };

        Action patchUpdatedHandler = () =>
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(UpdatePatchUi);
        };
        CommunityPatchManager.Shared.PatchesUpdated += patchUpdatedHandler;
        // Altyazı kutusu fareyle yeniden çizilince (çift tık) ayar kaydedilir
        DesktopSubtitleOverlay.BarEdited += OnOverlayBarEdited;

        Unloaded += (_, _) =>
        {
            controller.PropertyChanged -= OnChanged;
            connectionWatch.Stop();
            CommunityPatchManager.Shared.PatchesUpdated -= patchUpdatedHandler;
            DesktopSubtitleOverlay.BarEdited -= OnOverlayBarEdited;
        };

        Refresh();
        FillGames();
        UpdateOverlayStatusUi(DesktopSubtitleOverlay.IsOverlayEnabled);
        _ = controller.CheckForUpdateAsync();
    }

    private void LoadSettings()
    {
        loading = true;
        var s = controller.Settings;

        // Sliders & Ayarlar
        TextSizeSlider.Value = Math.Clamp(s.Style.FontSize, TextSizeSlider.Minimum, TextSizeSlider.Maximum);
        TextSizeLabel.Text = $"{Math.Round(TextSizeSlider.Value)} px";

        BackgroundSlider.Value = Math.Clamp(s.Style.Background, BackgroundSlider.Minimum, BackgroundSlider.Maximum);
        BackgroundLabel.Text = $"%{Math.Round(BackgroundSlider.Value)}";

        BottomPercentSlider.Value = Math.Clamp(s.Style.BottomPercent, BottomPercentSlider.Minimum, BottomPercentSlider.Maximum);
        BottomPercentLabel.Text = $"%{Math.Round(BottomPercentSlider.Value)}";

        ShowPcBar((s.PcBar ?? new()).Normalized());

        // Renk
        selectedColor = s.Style.TextColor == SubtitleTextColor.Yellow ? "#FFE600" : "#FFFFFF";
        UpdateColorSelection();

        // Kırpma Alanı (CropRegion)
        CropTopSlider.Value = s.Region.Top;
        CropBottomSlider.Value = s.Region.Bottom;
        CropLeftSlider.Value = s.Region.Left;
        CropRightSlider.Value = s.Region.Right;

        if (s.AutoRegion)
        {
            selectedPreset = "Auto";
            ShortcutPresetText.Text = "Otomatik";
        }

        CropTopLabel.Text = $"%{Math.Round(s.Region.Top * 100)}";
        CropBottomLabel.Text = $"%{Math.Round(s.Region.Bottom * 100)}";
        CropLeftLabel.Text = $"%{Math.Round(s.Region.Left * 100)}";
        CropRightLabel.Text = $"%{Math.Round(s.Region.Right * 100)}";

        // Checkboxlar
        BoldCheck.IsChecked = s.Style.Bold;
        SpeakerColorCheck.IsChecked = s.Style.SpeakerColor;
        SharePoolCheck.IsChecked = s.SharePool;
        DubbingCheck.IsChecked = s.DubbingEnabled;
        MutePcCheck.IsChecked = isMutePc;
        UpdatePcSesiButton();

        // Yerleşim Dropdown
        foreach (ComboBoxItem item in PlacementBox.Items)
        {
            if (string.Equals((string)item.Tag, s.Style.Placement.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                PlacementBox.SelectedItem = item;
                break;
            }
        }

        ShowLanguages(s);

        // Dil Dropdown
        foreach (ComboBoxItem item in LanguageBox.Items)
        {
            if (string.Equals((string)item.Tag, s.SourceLanguage, StringComparison.OrdinalIgnoreCase))
            {
                LanguageBox.SelectedItem = item;
                break;
            }
        }

        ObsText.Text = $"OBS overlay: http://localhost:{controller.ServerPort}/obs";
        UpdateSecondScreen();

        // Video Giriş Kaynağı (Remote Play / Capture Card / Desktop)
        if (s.VideoSource == VideoSourceType.CaptureCard)
        {
            SourceRadioCaptureCard.IsChecked = true;
            SourceWindowPickerCard.Visibility = Visibility.Visible;
            if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Visible;
            PopulateSourceWindows();
            if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "📹 Yakalama Kartı Canlı Akış";
            if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Yakalama Kartı Bekleniyor";
        }
        else if (s.VideoSource == VideoSourceType.DesktopScreen)
        {
            SourceRadioDesktop.IsChecked = true;
            SourceWindowPickerCard.Visibility = Visibility.Visible;
            if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Visible;
            PopulateSourceWindows();
            if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "🖥️ Masaüstü / OBS Canlı Akış";
            if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Masaüstü Akışı Bekleniyor";
        }
        else if (s.VideoSource == VideoSourceType.Xbox)
        {
            SourceRadioXbox.IsChecked = true;
            ShowXboxSource();
        }
        else
        {
            SourceRadioRemotePlay.IsChecked = true;
            SourceWindowPickerCard.Visibility = Visibility.Collapsed;
            if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Collapsed;
            if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "PS5 görüntüsü";
            if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Görüntü bekleniyor";
        }

        if (controller.HasGeminiKey && GeminiKeyInput != null)
        {
            GeminiKeyInput.Password = "************";
        }

        UpdateModelSelectionUi();
        UpdatePatchUi();

        loading = false;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppController.IsRunning) 
            or nameof(AppController.TranslatorStatus) 
            or nameof(AppController.ModelInstalled)
            or nameof(AppController.Console)
            or nameof(AppController.Tv)
            or nameof(AppController.TvClients)
            or nameof(AppController.Ps5StatusText)
            or nameof(AppController.TvStatusText))
        {
            Refresh();
        }

        // Xbox: giriş bitti, konsol seçildi, bağlantı durumu değişti → karttaki durum güncellenir
        if (e.PropertyName is nameof(AppController.HasXboxAccount) or nameof(AppController.SelectedXboxConsole) or nameof(AppController.XboxReady)
            or nameof(AppController.IsRunning) or nameof(AppController.Ps5StatusText))
            UpdateXboxStatus();

        if (e.PropertyName == nameof(AppController.LastFrame))
        {
            if (controller.LastFrame != null)
            {
                UpdateLiveFrame(controller.LastFrame);
            }
            else
            {
                if (LiveStreamImage != null) LiveStreamImage.Source = null;
                if (ThumbnailStreamImage != null) ThumbnailStreamImage.Source = null;
                if (StreamPlaceholder != null) StreamPlaceholder.Visibility = Visibility.Visible;
                if (ThumbnailPlaceholder != null) ThumbnailPlaceholder.Visibility = Visibility.Visible;
            }
        }

        if (e.PropertyName == nameof(AppController.LastTranslation) && !string.IsNullOrWhiteSpace(controller.LastTranslation))
        {
            MonitorTurkishText.Text = controller.LastTranslation;
            MonitorEnglishText.Text = string.IsNullOrWhiteSpace(controller.LastSource) ? "Subtitles active" : controller.LastSource;
        }

        if (e.PropertyName == nameof(AppController.History)) ReloadHistory();
    }

    /// <summary>Listeyi denetleyicinin geçmişinden yeniden kurar (en çok 200 satır; satır başına bir kez çağrılır).</summary>
    private void ReloadHistory()
    {
        history.Clear();
        foreach (var entry in controller.History)
            history.Add(new SubtitleHistoryItem
            {
                Turkish = entry.Translation,
                English = entry.Source,
                Time = entry.Date.ToLocalTime().ToString(entry.Date.ToLocalTime().Date == DateTime.Today ? "HH:mm:ss" : "dd.MM HH:mm"),
                FromPack = entry.Origin == LineOrigin.Pack,
            });
    }

    private void OnClearHistory(object sender, RoutedEventArgs e) => controller.ClearHistory();

    private void Refresh()
    {
        var running = controller.IsRunning;
        Toggle.Background = new SolidColorBrush(
            running ? Color.FromRgb(220, 38, 38) : Color.FromRgb(10, 132, 255));
        ToggleGlyph.Text = running ? Glyphs.Stop : Glyphs.Play;
        ToggleText.Text = running ? "Çeviriyi Durdur" : "Çeviriyi Başlat";

        bool hasFrame = LiveStreamImage?.Source != null;
        bool isStreaming = running && hasFrame;

        StreamThumbnailDot.Fill = new SolidColorBrush(isStreaming
            ? Color.FromRgb(16, 185, 129)
            : (running ? Color.FromRgb(245, 158, 11) : Color.FromRgb(156, 163, 175)));
        StreamThumbnailBadge.Text = isStreaming ? "CANLI" : (running ? "BAĞLANIYOR" : "KAPALI");
        StreamThumbnailBadge.Foreground = new SolidColorBrush(isStreaming ? Color.FromRgb(56, 189, 248) : Color.FromArgb(140, 255, 255, 255));
        ThumbnailStatusText.Text = isStreaming ? "PS5 Canlı Akışı Aktif" : (running ? "PS5 Yayını Bekleniyor..." : "Görüntü bekleniyor");
        LiveBadgeText.Text = isStreaming ? "Canlı" : (running ? "Bekleniyor" : "Beklemede");

        // PS5 Durum Satırı
        if (Ps5StatusDot != null && Ps5StatusLabel != null)
        {
            var paired = controller.Console != null;
            Ps5StatusDot.Fill = new SolidColorBrush(paired ? Color.FromRgb(16, 185, 129) : Color.FromRgb(156, 163, 175));
            Ps5StatusLabel.Text = paired ? $"Eşleşti ({controller.Console!.Host})" : "Eşleşmedi";
        }

        // TV Durum Satırı (Bağlandı: Yeşil | Bekleniyor: Sarı)
        if (TvStatusDot != null && TvStatusLabel != null)
        {
            var tvConnected = controller.TvClients > 0;
            TvStatusDot.Fill = new SolidColorBrush(tvConnected ? Color.FromRgb(16, 185, 129) : (controller.Tv != null ? Color.FromRgb(245, 158, 11) : Color.FromRgb(148, 163, 184)));
            TvStatusLabel.Text = tvConnected
                ? (controller.TvClients == 1 ? $"{controller.Tv?.Name ?? "TV"} (Bağlandı)" : $"{controller.TvClients} TV Bağlandı")
                : (controller.Tv != null ? $"{controller.Tv.Name} (Bağlantı Bekleniyor)" : "TV uygulaması bekleniyor");

            if (TvActionButton != null)
            {
                TvActionButton.Content = "Ayarla";
            }
        }

        RefreshHome(running, isStreaming);

        if (!running)
        {
            if (LiveStreamImage != null) LiveStreamImage.Source = null;
            if (ThumbnailStreamImage != null) ThumbnailStreamImage.Source = null;
            if (StreamPlaceholder != null)
            {
                StreamPlaceholder.Visibility = Visibility.Visible;
                if (StreamPlaceholderTitle != null) StreamPlaceholderTitle.Text = "Görüntü yok";
                if (StreamPlaceholderSubtitle != null) StreamPlaceholderSubtitle.Text = "Görüntüyü görmek için çeviriyi başlat.";
            }
            if (ThumbnailPlaceholder != null) ThumbnailPlaceholder.Visibility = Visibility.Visible;
        }
        else
        {
            if (LiveStreamImage?.Source == null && StreamPlaceholder != null)
            {
                StreamPlaceholder.Visibility = Visibility.Visible;
                if (StreamPlaceholderTitle != null) StreamPlaceholderTitle.Text = "PS5 Canlı Yayını Bekleniyor...";
                if (StreamPlaceholderSubtitle != null) StreamPlaceholderSubtitle.Text = "PS5 konsolunuza bağlanılıyor, görüntü otomatik olarak buraya yansıyacaktır.";
            }
        }
    }

    /// <summary>
    /// Ana ekranın durumu (mobildeki gibi): tek cümlelik ipucu, PS5 → Bilgisayar → TV zinciri ve yalnız bir sorun
    /// varken görünen uyarı.
    /// </summary>
    private void RefreshHome(bool running, bool streaming)
    {
        if (HomeHint == null) return;
        var green = (Brush)FindResource("successBrush");
        var orange = (Brush)FindResource("warningBrush");
        var idle = (Brush)FindResource("idleBrush");
        var red = (Brush)FindResource("dangerBrush");
        var phase = controller.SessionState.Phase;
        var paired = controller.Console != null;
        var tvOn = controller.TvClients > 0;

        ToggleText.Text = running ? "Çeviri açık" : "Çeviri kapalı";
        (HomePs5Text.Text, HomePs5Dot.Fill) = !paired ? ("Eşleşmedi", red)
            : streaming || phase == SessionPhase.Streaming ? ("Bağlı", green)
            : running ? ("Bağlanıyor", orange)
            : ("Eşleşti", idle);
        (HomePcText.Text, HomePcDot.Fill) = running ? ("Çeviriyor", green) : ("Hazır", idle);
        (HomeTvText.Text, HomeTvDot.Fill) = tvOn ? ("Bağlı", green) : running ? ("Bekleniyor", orange) : ("Bağlı değil", idle);
        HomeTvText.ToolTip = controller.Tv?.Name;
        HomePs5Text.ToolTip = controller.Console?.Host;

        HomeHint.Text = !running ? "Oyunda altyazıları aç, sonra başlat."
            : !tvOn ? "TV'de GameTranslator'ı aç; çeviri oyunun üstünde görünür."
            : "Oynayabilirsin; çeviri TV'de oyunun üstünde görünür.";

        // Uyarı yalnız bir şey yolunda değilken.
        (string Title, string Text)? notice = !paired
            ? ("PS5 eşleştirilmedi", "Ayarlar'daki Bağlantı sekmesinden PS5'i bir kez eşleştir.")
            : phase == SessionPhase.Disconnected && controller.SessionState.Reason is { Kind: not DisconnectKind.Stopped }
                ? ("PS5'e bağlanılamadı", controller.Ps5StatusText)
                : running && !tvOn && controller.Tv is null
                    ? ("TV seçilmedi", "Ayarlar'daki Bağlantı sekmesinden TV'ni ekle; çeviri şimdilik bilgisayarda görünür.")
                    : null;
        HomeNotice.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        if (notice is { } n)
        {
            HomeNoticeTitle.Text = n.Title;
            HomeNoticeText.Text = n.Text;
        }
        HomePresetText.Text = ShortcutPresetText.Text;
    }

    private void UpdateLiveFrame(GameTranslator.Core.Frame frame)
    {
        // Donmayı engellemek için önceki render bitmediyse bu kareyi atla (Frame Throttling)
        if (Interlocked.CompareExchange(ref isRenderingLiveFrame, 1, 0) != 0) return;

        try
        {
            bool ocrVisible = TabOcrArea?.IsChecked == true && PanelOcrArea?.Visibility == Visibility.Visible;
            bool updateThumb = (DateTime.UtcNow - lastThumbnailUpdate).TotalMilliseconds > 1200;

            if (ocrVisible || updateThumb)
            {
                if (ocrVisible && LiveStreamImage != null)
                {
                    var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Pixels, frame.Stride);
                    bitmap.Freeze();
                    LiveStreamImage.Source = bitmap;
                    if (StreamPlaceholder != null) StreamPlaceholder.Visibility = Visibility.Collapsed;
                }
                if (updateThumb)
                {
                    lastThumbnailUpdate = DateTime.UtcNow;
                    var thumbBmp = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Pixels, frame.Stride);
                    thumbBmp.Freeze();
                    if (ThumbnailStreamImage != null) ThumbnailStreamImage.Source = thumbBmp;
                    if (ThumbnailPlaceholder != null) ThumbnailPlaceholder.Visibility = Visibility.Collapsed;
                }
            }

            if (StreamThumbnailDot != null) StreamThumbnailDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
            if (StreamThumbnailBadge != null)
            {
                StreamThumbnailBadge.Text = "1080p CANLI";
                StreamThumbnailBadge.Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248));
            }
            if (ThumbnailStatusText != null)
            {
                ThumbnailStatusText.Text = controller.Settings.VideoSource switch
                {
                    VideoSourceType.DesktopScreen => "Masaüstü Akışı Aktif",
                    VideoSourceType.CaptureCard => "Yakalama Kartı Aktif",
                    VideoSourceType.Xbox => "Xbox Akışı Aktif",
                    _ => "PS5 Canlı Akışı Aktif"
                };
            }
            if (LiveBadgeText != null) LiveBadgeText.Text = "Canlı";
        }
        catch { }
        finally
        {
            Volatile.Write(ref isRenderingLiveFrame, 0);
        }
    }

    private async void OnToggle(object sender, RoutedEventArgs e)
    {
        if (controller.IsRunning)
        {
            controller.Stop();
        }
        else
        {
            if (controller.Console == null || controller.Tv == null)
            {
                // Eğer konsol henüz eşleştirilmediyse kayıtlı yapılandırmayı kontrol et
                if (controller.Console == null)
                {
                    var savedHost = ChiakiLauncher.GetSavedHost();
                    if (!string.IsNullOrWhiteSpace(savedHost))
                    {
                        var nick = ChiakiLauncher.GetRegisteredNickname(savedHost) ?? "PS5";
                        controller.SetRegisteredConsole(new RegisteredConsole(savedHost, nick, controller.AccountId ?? new byte[16], new byte[16]));
                    }
                }

                // TV henüz seçilmediyse varsayılan Bilgisayar & OBS ekran modunu etkinleştir
                if (controller.Tv == null)
                {
                    try
                    {
                        await controller.PairAsync(new LgTv("PC & OBS", "127.0.0.1", TvBrand.AndroidTv));
                    }
                    catch { }
                }
            }
            await controller.StartAsync();
        }
    }

    // --- Sekme Yönetimi ---

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        if (PanelOcrArea == null || PanelDisplay == null || PanelModels == null || PanelSystem == null || PanelGuide == null) return;

        PanelOcrArea.Visibility = TabOcrArea.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelDisplay.Visibility = TabDisplay.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelModels.Visibility = TabModels.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSystem.Visibility = TabSystem.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelGuide.Visibility = TabGuide.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (TabOcrArea.IsChecked == true) UpdateOcrBox();
        if (TabDisplay.IsChecked == true) UpdateTvPreview();
    }

    // --- Ana ekran ve Ayarlar ekranı ---

    /// <summary>Ayarlar ekranını istenen sekmeyle açar (ana ekran mobildeki gibi sadedir; ayrıntılar burada).</summary>
    private void ShowSettings(RadioButton tab)
    {
        tab.IsChecked = true;
        HomeLayer.Visibility = Visibility.Collapsed;
        SettingsLayer.Visibility = Visibility.Visible;
        if (tab == TabOcrArea) UpdateOcrBox();
        if (tab == TabDisplay) UpdateTvPreview();
        if (tab == TabSystem) UpdateSecondScreen();
    }

    /// <summary>Ekran görüntüsü aracı (--render-screens) "TV Görünümü" sekmesini çizebilsin diye.</summary>
    public void ShowDisplayTab()
    {
        ShowSettings(TabDisplay);
        foreach (var panel in new[] { PanelOcrArea, PanelModels, PanelSystem, PanelGuide }) panel.Visibility = Visibility.Collapsed;
        PanelDisplay.Visibility = Visibility.Visible;
    }

    private void OnBackHome(object sender, RoutedEventArgs e)
    {
        SettingsLayer.Visibility = Visibility.Collapsed;
        HomeLayer.Visibility = Visibility.Visible;
        Refresh();
    }

    private void OnOcrShortcut(object sender, RoutedEventArgs e) => ShowSettings(TabOcrArea);

    private void OnDisplayShortcut(object sender, RoutedEventArgs e) => ShowSettings(TabDisplay);

    private void OnGuideShortcut(object sender, RoutedEventArgs e) => ShowSettings(TabGuide);

    /// <summary>Oyun seçme penceresi (paketler yüklenmeden açılmaz; yükleme sürerken liste eksik kalırdı).</summary>
    private void OnGameShortcut(object sender, RoutedEventArgs e)
    {
        if (!CommunityPatchManager.Shared.PacksReady) return;
        GamePickerWindow.Open(Window.GetWindow(this));
        FillGames();
    }

    /// <summary>Ana ekrandaki ve ayarlardaki seçili oyun yazısı.</summary>
    private void FillGames()
    {
        var pm = CommunityPatchManager.Shared;
        var selected = pm.SelectedGameId;
        // Paketler henüz yükleniyor: ad yükleme bitince gelen olayla yazılır, arayüz beklemez.
        // Otomatik'te PS5'in bildirdiği oyun da yazılır ("Otomatik · Mafia: The Old Country").
        var name = selected is null ? (pm.RunningGame?.Name is { } running ? $"Otomatik · {running}" : "Otomatik")
            : pm.PacksReady ? pm.Games.FirstOrDefault(g => g.Id == selected).Title ?? selected
            : "…";
        if (HomeGameText != null) HomeGameText.Text = name;
        if (GameSelectText != null) GameSelectText.Text = name;
    }

    private void OnSettingsButton(object sender, RoutedEventArgs e) => ShowSettings(TabOcrArea);

    // --- Tab 1: Oyun Okuma Alanı & Şablonlar ---

    private void OnPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        selectedPreset = tag;

        loading = true;
        switch (tag)
        {
            case "Auto":
                // Altyazının yeri kendiliğinden bulunur; aşağıdaki kutu yalnız elle seçimde kullanılır.
                ShortcutPresetText.Text = "Otomatik";
                controller.Settings = controller.Settings with { AutoRegion = true };
                loading = false;
                return;
            case "BottomCenter":
                CropTopSlider.Value = 0.72;
                CropBottomSlider.Value = 0.85;
                CropLeftSlider.Value = 0.16;
                CropRightSlider.Value = 0.84;
                ShortcutPresetText.Text = "Alt Orta (Standart)";
                break;
            case "BottomWide":
                CropTopSlider.Value = 0.65;
                CropBottomSlider.Value = 0.94;
                CropLeftSlider.Value = 0.08;
                CropRightSlider.Value = 0.92;
                ShortcutPresetText.Text = "Geniş Alt Bant";
                break;
            case "FullBottom":
                CropTopSlider.Value = 0.50;
                CropBottomSlider.Value = 0.98;
                CropLeftSlider.Value = 0.02;
                CropRightSlider.Value = 0.98;
                ShortcutPresetText.Text = "Tüm Alt Yarı";
                break;
            case "TopBanner":
                CropTopSlider.Value = 0.03;
                CropBottomSlider.Value = 0.22;
                CropLeftSlider.Value = 0.08;
                CropRightSlider.Value = 0.92;
                ShortcutPresetText.Text = "Üst Bölge (Görevler)";
                break;
            case "Custom":
                ShortcutPresetText.Text = "Özel Kutu";
                break;
        }

        controller.Settings = controller.Settings with
        {
            AutoRegion = false,
            Region = new CropRegion(CropTopSlider.Value, CropBottomSlider.Value, CropLeftSlider.Value, CropRightSlider.Value)
        };
        UpdateOcrBox();
        loading = false;
    }

    private void OnCropSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        selectedPreset = "Custom";
        ShortcutPresetText.Text = "Özel Kutu";

        controller.Settings = controller.Settings with
        {
            AutoRegion = false,
            Region = new CropRegion(CropTopSlider.Value, CropBottomSlider.Value, CropLeftSlider.Value, CropRightSlider.Value)
        };
        UpdateOcrBox();
    }

    private void OnOcrCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateOcrBox();
    }

    private void UpdateOcrBox()
    {
        if (OcrCanvas == null || OcrBoxBorder == null || CropTopSlider == null || CropBottomSlider == null || CropLeftSlider == null || CropRightSlider == null) return;
        var w = OcrCanvas.ActualWidth;
        var h = OcrCanvas.ActualHeight;
        if (w <= 10 || h <= 10)
        {
            w = 520;
            h = 230;
        }

        var top = CropTopSlider.Value;
        var bottom = CropBottomSlider.Value;
        var left = CropLeftSlider.Value;
        var right = CropRightSlider.Value;

        var boxX = left * w;
        var boxY = top * h;
        var boxW = Math.Max(40, (right - left) * w);
        var boxH = Math.Max(20, (bottom - top) * h);

        Canvas.SetLeft(OcrBoxBorder, boxX);
        Canvas.SetTop(OcrBoxBorder, boxY);
        OcrBoxBorder.Width = boxW;
        OcrBoxBorder.Height = boxH;

        if (CropTopLabel != null) CropTopLabel.Text = $"%{Math.Round(top * 100)}";
        if (CropBottomLabel != null) CropBottomLabel.Text = $"%{Math.Round(bottom * 100)}";
        if (CropLeftLabel != null) CropLeftLabel.Text = $"%{Math.Round(left * 100)}";
        if (CropRightLabel != null) CropRightLabel.Text = $"%{Math.Round(right * 100)}";
    }

    private void OnLaunchChiakiManual(object sender, RoutedEventArgs e)
    {
        try
        {
            var host = controller.Console?.Host;
            var name = controller.Console?.Name;
            if (!string.IsNullOrWhiteSpace(host))
            {
                ChiakiLauncher.SyncConfig(host);
            }
            if (!ChiakiLauncher.LaunchOrBringToFront(host, name))
            {
                MessageBox.Show(
                    "Chiaki uygulaması bulunamadı. Lütfen 'chiaki/chiaki.exe' dosyasının uygulama klasöründe olduğunu kontrol edin.",
                    "Chiaki Bulunamadı",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Chiaki başlatılamadı: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnRefreshCapture(object sender, RoutedEventArgs e)
    {
        try
        {
            var s = controller.Settings;
            if (s.VideoSource is VideoSourceType.CaptureCard or VideoSourceType.DesktopScreen or VideoSourceType.Xbox)
            {
                var target = s.DesktopWindowName;
                GameTranslator.Core.Frame? frame = null;

                if (s.VideoSource == VideoSourceType.Xbox)
                {
                    var xbox = WindowCaptureService.FindXboxWindow(out _);
                    if (xbox != IntPtr.Zero) frame = WindowCaptureService.Capture(xbox);
                    UpdateXboxStatus();
                }
                else if (!string.IsNullOrWhiteSpace(target) && target.StartsWith("window:", StringComparison.OrdinalIgnoreCase))
                {
                    var winTitle = target["window:".Length..];
                    var hWnd = WindowCaptureService.FindWindowBySubstring(winTitle);
                    if (hWnd != IntPtr.Zero) frame = WindowCaptureService.Capture(hWnd);
                }
                else if (!string.IsNullOrWhiteSpace(target) && target.StartsWith("monitor:", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(target["monitor:".Length..], out int mIndex))
                    {
                        var monitors = WindowCaptureService.GetDisplayMonitors();
                        var targetMon = monitors.FirstOrDefault(m => m.Index == mIndex) ?? monitors.FirstOrDefault(m => m.IsPrimary);
                        if (targetMon != null) frame = WindowCaptureService.CaptureScreen(targetMon.Left, targetMon.Top, targetMon.Width, targetMon.Height);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(target))
                {
                    var hWnd = WindowCaptureService.FindWindowBySubstring(target);
                    if (hWnd != IntPtr.Zero) frame = WindowCaptureService.Capture(hWnd);
                }
                else
                {
                    // Yalnızca hiçbir hedef seçilmemişse varsayılan ekranı yakala
                    var monitors = WindowCaptureService.GetDisplayMonitors();
                    var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
                    if (primary != null) frame = WindowCaptureService.CaptureScreen(primary.Left, primary.Top, primary.Width, primary.Height);
                }

                if (frame != null)
                {
                    controller.FeedFrame(frame);
                    UpdateLiveFrame(frame);
                    return;
                }
            }
            else
            {
                var hWnd = WindowCaptureService.FindTargetWindow(out var title);
                if (hWnd != IntPtr.Zero)
                {
                    var frame = WindowCaptureService.Capture(hWnd);
                    if (frame != null)
                    {
                        controller.FeedFrame(frame);
                        UpdateLiveFrame(frame);
                        return;
                    }
                }
            }

            MessageBox.Show(
                "Hedef pencere veya canlı görüntü kaynağı bulunamadı.\n\n" +
                "Lütfen oyun pencerenizin veya PS5 akışınızın açık olduğundan emin olun.",
                "Görüntü Alınamadı",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Görüntü yakalama hatası: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // --- Tab 2: TV Görünümü & Renkler ---

    private void OnColorWhite(object sender, RoutedEventArgs e) => SelectColor("#FFFFFF");
    private void OnColorYellow(object sender, RoutedEventArgs e) => SelectColor("#FFE600");
    private void OnColorCyan(object sender, RoutedEventArgs e) => SelectColor("#38BDF8");
    private void OnColorGreen(object sender, RoutedEventArgs e) => SelectColor("#10B981");
    private void OnColorOrange(object sender, RoutedEventArgs e) => SelectColor("#FF9F0A");

    private void SelectColor(string hex)
    {
        selectedColor = hex;
        UpdateColorSelection();

        var textColor = hex == "#FFE600" ? SubtitleTextColor.Yellow : SubtitleTextColor.White;
        controller.Settings = controller.Settings with
        {
            Style = controller.Settings.Style with { TextColor = textColor }
        };
        controller.SyncStyle();
        UpdateTvPreview();
    }

    private void UpdateColorSelection()
    {
        ColorWhiteBorder.BorderBrush = selectedColor == "#FFFFFF" ? new SolidColorBrush(Color.FromRgb(10, 132, 255)) : Brushes.Transparent;
        ColorYellowBorder.BorderBrush = selectedColor == "#FFE600" ? new SolidColorBrush(Color.FromRgb(10, 132, 255)) : Brushes.Transparent;
        ColorCyanBorder.BorderBrush = selectedColor == "#38BDF8" ? new SolidColorBrush(Color.FromRgb(10, 132, 255)) : Brushes.Transparent;
        ColorGreenBorder.BorderBrush = selectedColor == "#10B981" ? new SolidColorBrush(Color.FromRgb(10, 132, 255)) : Brushes.Transparent;
        ColorOrangeBorder.BorderBrush = selectedColor == "#FF9F0A" ? new SolidColorBrush(Color.FromRgb(10, 132, 255)) : Brushes.Transparent;
    }

    private void OnTextSize(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        var val = (int)Math.Round(e.NewValue);
        TextSizeLabel.Text = $"{val} px";
        controller.Settings = controller.Settings with { Style = controller.Settings.Style with { FontSize = val } };
        controller.SyncStyle();
        UpdateTvPreview();
    }

    private void OnBackground(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        var val = (int)Math.Round(e.NewValue);
        BackgroundLabel.Text = $"%{val}";
        controller.Settings = controller.Settings with { Style = controller.Settings.Style with { Background = val } };
        controller.SyncStyle();
        UpdateTvPreview();
    }

    private void OnBottomPercent(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        var val = (int)Math.Round(e.NewValue);
        BottomPercentLabel.Text = $"%{val}";
        controller.Settings = controller.Settings with { Style = controller.Settings.Style with { BottomPercent = val } };
        controller.SyncStyle();
        UpdateTvPreview();
    }

    private void OnPlacement(object sender, SelectionChangedEventArgs e)
    {
        if (loading || PlacementBox.SelectedItem is not ComboBoxItem item) return;
        if (Enum.TryParse<SubtitlePlacement>((string)item.Tag, true, out var placement))
        {
            controller.Settings = controller.Settings with { Style = controller.Settings.Style with { Placement = placement } };
            controller.SyncStyle();
            UpdateTvPreview();
        }
    }

    private void OnLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (loading || LanguageBox.SelectedItem is not ComboBoxItem item) return;
        var lang = (string)item.Tag;
        controller.Settings = controller.Settings with { SourceLanguage = lang };
        UpdateTargetLanguageNote();
    }

    // --- Çeviri dili ve uygulama dili ---

    /// <summary>İki dil kutusunu doldurur ve ayardaki değerleri seçer (olay tetiklemeden).</summary>
    private void ShowLanguages(UserSettings s)
    {
        var was = loading;
        loading = true;
        var ui = Localizer.Current.Language;
        TargetLanguageBox.Items.Clear();
        var target = Languages.OrDefault(s.TargetLanguage).Code;
        foreach (var language in Languages.Targets)
        {
            var item = new ComboBoxItem { Content = language.Label(ui), Tag = language.Code };
            TargetLanguageBox.Items.Add(item);
            if (language.Code == target) TargetLanguageBox.SelectedItem = item;
        }
        UiLanguageBox.Items.Clear();
        var chosen = Localizer.UiLanguages.Any(l => l.Code == s.UiLanguage) ? s.UiLanguage : "auto";
        foreach (var (code, name) in new[] { ("auto", ui == "tr" ? "Otomatik (Windows'un dili)" : "Automatic (Windows language)") }.Concat(Localizer.UiLanguages))
        {
            var item = new ComboBoxItem { Content = name, Tag = code };
            UiLanguageBox.Items.Add(item);
            if (code == chosen) UiLanguageBox.SelectedItem = item;
        }
        loading = was;
        UpdateTargetLanguageNote();
    }

    private void OnTargetLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (loading || TargetLanguageBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        controller.Settings = controller.Settings with { TargetLanguage = code };
        UpdateTargetLanguageNote();
    }

    private bool uiLanguageChanged;

    private void OnUiLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (loading || UiLanguageBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        controller.Settings = controller.Settings with { UiLanguage = code };
        uiLanguageChanged = true;
        UpdateTargetLanguageNote();
    }

    /// <summary>
    /// Çeviri dili Türkçe değilken neyin değiştiğini söyler: hazır paketler ve dublaj yalnız Türkçe; seçili motor o dile
    /// çevirmiyorsa çeviriyi Google yapar. Arayüz dili değiştiyse yeniden açılış gerektiği de burada yazar.
    /// </summary>
    private void UpdateTargetLanguageNote()
    {
        if (TargetLanguageNote == null) return;
        var s = controller.Settings;
        var turkishUi = Localizer.Current.Language == "tr";
        var notes = new List<string>();
        var language = Languages.OrDefault(s.TargetLanguage);
        if (!controller.TurkishExtras)
            notes.Add(turkishUi
                ? "Hazır oyun paketleri, terim sözlüğü ve Türkçe dublaj yalnız İngilizce oyunları Türkçeye çevirirken kullanılır; bu dil çiftinde her satır çeviri motoruyla çevrilir."
                : "Ready-made game packs, the term glossary and Turkish dubbing are only used when translating English games into Turkish; for this language pair every line goes through the translation engine.");
        if (!controller.EngineCoversTarget)
        {
            var engine = s.Engine == TranslationEngine.DeepL ? "DeepL" : turkishUi ? "Cihaz üstü model" : "The on-device model";
            notes.Add(turkishUi
                ? $"{engine} {language.TurkishName} diline çevirmiyor; bu dilde çeviriyi Google yapar (internet gerekir). Daha iyi sonuç için Modeller sekmesinden Gemini'yi seçebilirsin."
                : $"{engine} does not translate into {language.EnglishName}; Google translates instead (needs internet). For better results choose Gemini in the Models tab.");
        }
        if (uiLanguageChanged)
            notes.Add(turkishUi ? "Uygulama dili, GameTranslator'ı kapatıp yeniden açınca değişir." : "The app language changes after you close and reopen GameTranslator.");
        TargetLanguageNote.Text = string.Join("\n", notes);
        TargetLanguageNote.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBold(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        controller.Settings = controller.Settings with { Style = controller.Settings.Style with { Bold = BoldCheck.IsChecked == true } };
        controller.SyncStyle();
        UpdateTvPreview();
    }

    private void OnSharePool(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        controller.Settings = controller.Settings with { SharePool = SharePoolCheck.IsChecked == true };
    }

    private void OnSpeakerColor(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        controller.Settings = controller.Settings with { Style = controller.Settings.Style with { SpeakerColor = SpeakerColorCheck.IsChecked == true } };
        controller.SyncStyle();
        UpdateTvPreview();
    }

    private void OnDubbing(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        controller.Settings = controller.Settings with { DubbingEnabled = DubbingCheck.IsChecked == true };
    }

    private void OnMutePc(object sender, RoutedEventArgs e)
    {
        isMutePc = MutePcCheck.IsChecked == true;
        UpdatePcSesiButton();
    }

    private void OnPcSesiToggle(object sender, RoutedEventArgs e)
    {
        isMutePc = !isMutePc;
        MutePcCheck.IsChecked = isMutePc;
        UpdatePcSesiButton();
    }

    private void UpdatePcSesiButton()
    {
        if (PcSesiButton == null) return;
        PcSesiButton.Content = isMutePc ? "Sessiz" : "Açık";
        var color = isMutePc ? Color.FromRgb(239, 68, 68) : Color.FromRgb(16, 185, 129);
        PcSesiButton.Foreground = new SolidColorBrush(color);
        PcSesiButton.Background = new SolidColorBrush(Color.FromArgb(31, color.R, color.G, color.B));
        PcSesiButton.BorderBrush = new SolidColorBrush(color);
    }

    private void UpdateTvPreview()
    {
        if (TvPreviewSubtitleText == null || TvPreviewSubtitleBox == null || TextSizeSlider == null || BoldCheck == null || BackgroundSlider == null || BottomPercentSlider == null) return;
        try
        {
            var converter = new BrushConverter();
            if (converter.ConvertFromString(selectedColor) is Brush brush)
                TvPreviewSubtitleText.Foreground = brush;
        }
        catch { }

        var size = TextSizeSlider.Value;
        TvPreviewSubtitleText.FontSize = Math.Max(11, size * 0.35);
        TvPreviewSubtitleText.FontWeight = BoldCheck.IsChecked == true ? FontWeights.Bold : FontWeights.Normal;

        var opacity = BackgroundSlider.Value / 100.0;
        var byteAlpha = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        TvPreviewSubtitleBox.Background = new SolidColorBrush(Color.FromArgb(byteAlpha, 0, 0, 0));

        var bottomPx = BottomPercentSlider.Value * 1.5;
        TvPreviewSubtitleBox.Margin = new Thickness(0, 0, 0, bottomPx);
    }

    private void OnTestSubtitle(object sender, RoutedEventArgs e) => controller.SendTestSubtitle();

    // --- İkinci ekran (TV'm desteklenmiyor) ---

    private string? shownSecondScreenUrl;

    /// <summary>İkinci ekran adresini ve QR kodunu gösterir; adres (ağ ya da port) değiştiyse QR yeniden çizilir.</summary>
    private void UpdateSecondScreen()
    {
        if (SecondScreenUrlText == null || SecondScreenQr == null) return;
        var url = controller.SecondScreenUrl;
        if (url == shownSecondScreenUrl && SecondScreenQr.Source != null) return;
        shownSecondScreenUrl = url;
        if (url is null)
        {
            SecondScreenUrlText.Text = "Ağ bağlantısı bulunamadı";
            SecondScreenQr.Source = null;
            SecondScreenHint.Text = "Bilgisayar Wi-Fi'ye ya da kabloyla ağa bağlı olmalı; bağlanınca adres burada görünür.";
            return;
        }
        SecondScreenUrlText.Text = url;
        try
        {
            using var generator = new QRCoder.QRCodeGenerator();
            using var data = generator.CreateQrCode(url, QRCoder.QRCodeGenerator.ECCLevel.M);
            var png = new QRCoder.PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            SecondScreenQr.Source = image;
        }
        catch (Exception)
        {
            SecondScreenQr.Source = null;   // QR çizilemese de adres yazılı durur
        }
    }

    private void OnCopySecondScreen(object sender, RoutedEventArgs e)
    {
        if (controller.SecondScreenUrl is not { } url) return;
        try { Clipboard.SetText(url); SecondScreenHint.Text = "Adres kopyalandı. Telefonun ya da tabletin tarayıcısına yapıştır (aynı Wi-Fi'de olmalı)."; }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private void OnOpenSecondScreen(object sender, RoutedEventArgs e)
    {
        if (controller.SecondScreenUrl is { } url) controller.OpenInBrowser(new Uri(url));
    }

    /// <summary>Rehber sekmesini "TV'm desteklenmiyor" bölümü görünecek şekilde açar.</summary>
    private void OnOpenSecondScreenGuide(object sender, RoutedEventArgs e) => ShowSecondScreenGuide();

    public void ShowSecondScreenGuide()
    {
        ShowSettings(TabGuide);
        foreach (var panel in new[] { PanelOcrArea, PanelDisplay, PanelModels, PanelSystem }) panel.Visibility = Visibility.Collapsed;
        PanelGuide.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => SecondScreenGuideSection.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>Ekran görüntüsü aracı için: Bağlantı sekmesi (ikinci ekran kartı görünür).</summary>
    public void ShowConnectionTab()
    {
        ShowSettings(TabSystem);
        foreach (var panel in new[] { PanelOcrArea, PanelDisplay, PanelModels, PanelGuide }) panel.Visibility = Visibility.Collapsed;
        PanelSystem.Visibility = Visibility.Visible;
        UpdateSecondScreen();
    }

    // --- PC altyazı barı ---

    /// <summary>Kaydırıcıları ve etiketleri verilen bar ayarına getirir (olay tetiklemeden).</summary>
    private void ShowPcBar(PcBarSettings bar)
    {
        var was = loading;
        loading = true;
        PcBarOpacitySlider.Value = bar.Opacity;
        // En sol (kaydırıcının alt sınırı) "Otomatik" demektir. Kutu fareyle çizildiyse kaydırıcı onun genişliğini gösterir.
        var width = bar.Box is { } box ? (int)Math.Round(box.Width * 100) : bar.WidthPercent;
        PcBarWidthSlider.Value = width <= 0 ? PcBarWidthSlider.Minimum : Math.Clamp(width, PcBarWidthSlider.Minimum, PcBarWidthSlider.Maximum);
        PcBarPaddingSlider.Value = bar.Padding;
        PcBarCornerSlider.Value = bar.Corner;
        PcBarBorderCheck.IsChecked = bar.Border;
        loading = was;
        UpdatePcBarLabels(bar);
    }

    private void UpdatePcBarLabels(PcBarSettings bar)
    {
        PcBarOpacityLabel.Text = bar.Opacity == 0 ? "Yok" : $"%{bar.Opacity}";
        PcBarWidthLabel.Text = bar.Box is { } box ? $"Elle · %{Math.Round(box.Width * 100)}" : bar.WidthPercent <= 0 ? "Otomatik" : $"%{bar.WidthPercent}";
        PcBarPaddingLabel.Text = $"{bar.Padding} px";
        PcBarCornerLabel.Text = $"{bar.Corner} px";
        if (PcBarBoxHint != null)
        {
            PcBarBoxHint.Text = bar.Box is null
                ? "İpucu: \"Altyazıyı Konumlandır\"a basıp kutuyu kenarından tutarak istediğin boyuta çekebilir, ortasından tutup istediğin yere taşıyabilirsin."
                : "Barın yeri ve boyutu elle verildi: her satır tam o kutuda çıkar. Değiştirmek için \"Altyazıyı Konumlandır\", kendiliğinden yerleşime dönmek için \"Sıfırla\".";
        }
    }

    private PcBarSettings ReadPcBar()
    {
        var current = (controller.Settings.PcBar ?? new()).Normalized();
        var width = (int)Math.Round(PcBarWidthSlider.Value);
        var box = current.Box;
        var widthPercent = width < PcBarSettings.MinWidthPercent ? 0 : width;
        if (box is not null)
        {
            // Kutu fareyle çizilmişken genişlik kaydırıcısı kutuyu ortasından genişletir ya da daraltır; yeri ve yüksekliği kalır.
            // En sola ("Otomatik") çekilirse kutu bırakılır.
            if (widthPercent == 0) box = null;
            else if (Math.Abs(widthPercent - Math.Round(box.Width * 100)) >= 1)
            {
                var newWidth = widthPercent / 100.0;
                box = box with { Left = box.Left + (box.Width - newWidth) / 2, Width = newWidth };
            }
        }
        return new PcBarSettings(
            Opacity: (int)Math.Round(PcBarOpacitySlider.Value),
            WidthPercent: box is null ? widthPercent : current.WidthPercent,
            Padding: (int)Math.Round(PcBarPaddingSlider.Value),
            Corner: (int)Math.Round(PcBarCornerSlider.Value),
            Border: PcBarBorderCheck.IsChecked == true,
            Box: box).Normalized();
    }

    private void OnPcBar(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyPcBar();

    private void OnPcBarToggle(object sender, RoutedEventArgs e) => ApplyPcBar();

    private void OnPcBarReset(object sender, RoutedEventArgs e)
    {
        // Konumlandırma kutusu açıksa önce kapanır (kaydedeceği kutu hemen ardından silinir)
        if (DesktopSubtitleOverlay.IsPositioning) DesktopSubtitleOverlay.FinishPositioning();
        var defaults = new PcBarSettings();
        controller.Settings = controller.Settings with { PcBar = defaults };
        DesktopSubtitleOverlay.Bar = defaults;
        ShowPcBar(defaults);
    }

    private void ApplyPcBar()
    {
        if (loading || PcBarCornerSlider == null || PcBarBorderCheck == null) return;
        var bar = ReadPcBar();
        UpdatePcBarLabels(bar);
        if (bar == controller.Settings.PcBar) return;
        controller.Settings = controller.Settings with { PcBar = bar };
        DesktopSubtitleOverlay.Bar = bar;
        // Ayar değişirken sonucu görmek için ekranda kısa bir örnek satır (katman açıksa; konumlandırma kutusu açıkken
        // değişiklik zaten kutunun kendisinde görünür)
        if (DesktopSubtitleOverlay.IsOverlayEnabled && !DesktopSubtitleOverlay.IsPositioning)
            DesktopSubtitleOverlay.Display("Örnek altyazı: bar böyle görünecek.", 2500, controller.Settings.Style, controller.LastSubtitleBox);
    }

    /// <summary>Kullanıcı kutuyu fareyle çizip çift tıkladı: yeni yer ve boyut kaydedilir, kaydırıcılar ona göre gösterilir.</summary>
    private void OnOverlayBarEdited(PcBarSettings bar)
    {
        controller.Settings = controller.Settings with { PcBar = bar };
        ShowPcBar(bar);
        if (DesktopSubtitleOverlay.IsOverlayEnabled)
            DesktopSubtitleOverlay.Display("Örnek altyazı: bar bundan sonra burada çıkacak.", 3000, controller.Settings.Style, controller.LastSubtitleBox);
    }

    private void OnDragOverlayPosition(object sender, RoutedEventArgs e)
    {
        DesktopSubtitleOverlay.StartDragMode();
    }

    private void OnDesktopOverlayToggle(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox cb)
        {
            var isEnabled = cb.IsChecked == true;
            DesktopSubtitleOverlay.IsOverlayEnabled = isEnabled;
            UpdateOverlayStatusUi(isEnabled);
        }
    }

    private void OnToggleOverlayButton(object sender, RoutedEventArgs e)
    {
        var newState = !DesktopSubtitleOverlay.IsOverlayEnabled;
        DesktopSubtitleOverlay.IsOverlayEnabled = newState;
        if (DesktopOverlayCheck != null) DesktopOverlayCheck.IsChecked = newState;
        UpdateOverlayStatusUi(newState);
    }

    private void UpdateOverlayStatusUi(bool enabled)
    {
        if (OverlayStatusDot != null)
        {
            OverlayStatusDot.Fill = new SolidColorBrush(enabled ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x94, 0xA3, 0xB8));
        }
        if (OverlayToggleButton != null)
        {
            OverlayToggleButton.Content = enabled ? "Açık (Ekranda)" : "Kapalı";
        }
    }

    // --- Tab 3: Modeller ---

    private void OnModelSelected(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        TranslationEngine targetEngine = TranslationEngine.DirectML;

        if (RadioModelGemini.IsChecked == true)
        {
            if (!controller.HasGeminiKey)
            {
                MessageBox.Show("Google Gemini modelini kullanabilmek için lütfen aşağıya bir Gemini API anahtarı girip 'Kaydet ve Aktif Et' butonuna basın.", "API Anahtarı Gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
                UpdateModelSelectionUi();
                return;
            }
            targetEngine = TranslationEngine.Gemini;
        }
        else if (RadioModelDeepL.IsChecked == true)
        {
            if (!controller.HasDeepLKey)
            {
                MessageBox.Show("DeepL modelini kullanabilmek için lütfen aşağıya bir DeepL API anahtarı girip 'Kaydet ve Aktif Et' butonuna basın.", "API Anahtarı Gerekli", MessageBoxButton.OK, MessageBoxImage.Information);
                UpdateModelSelectionUi();
                return;
            }
            targetEngine = TranslationEngine.DeepL;
        }
        else
        {
            targetEngine = TranslationEngine.DirectML;
        }

        controller.Settings = controller.Settings with { Engine = targetEngine, OnlineTranslation = (targetEngine != TranslationEngine.DirectML) };
        UpdateModelSelectionUi();
    }

    private async void OnGeminiSave(object sender, RoutedEventArgs e)
    {
        var key = GeminiKeyInput.Password?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            MessageBox.Show("Lütfen geçerli bir Google Gemini API anahtarı girin.", "Anahtar Eksik", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var check = await controller.SetGeminiKeyAsync(key);
        if (check.State is OnlineKeyState.Valid or OnlineKeyState.QuotaExceeded)
        {
            controller.Settings = controller.Settings with { Engine = TranslationEngine.Gemini, OnlineTranslation = true };
            UpdateModelSelectionUi();
            controller.SendTestSubtitle();
            MessageBox.Show("Google Gemini API anahtarı başarıyla doğrulandı ve aktif model olarak ayarlandı!", "Gemini Aktif", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show("Girilen Google Gemini API anahtarı geçersiz veya Google sunucusuna bağlanılamadı. Lütfen anahtarınızı kontrol edin.", "Bağlantı Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnDeepLSave(object sender, RoutedEventArgs e)
    {
        var key = DeepLKeyInput.Password?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            MessageBox.Show("Lütfen geçerli bir DeepL API anahtarı girin.", "Anahtar Eksik", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var check = await controller.SetDeepLKeyAsync(key);
        if (check.State is OnlineKeyState.Valid or OnlineKeyState.QuotaExceeded)
        {
            controller.Settings = controller.Settings with { Engine = TranslationEngine.DeepL, OnlineTranslation = true };
            UpdateModelSelectionUi();
            controller.SendTestSubtitle();
            MessageBox.Show("DeepL API anahtarı doğrulandı ve aktif model olarak ayarlandı!", "DeepL Aktif", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show("Girilen DeepL API anahtarı geçersiz veya sunucuya bağlanılamadı.", "Bağlantı Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateModelSelectionUi()
    {
        if (BorderDirectMl == null || BorderGemini == null || BorderDeepL == null) return;

        var prevLoading = loading;
        loading = true;
        try
        {
            var engine = controller.Settings.Engine;

            // Radio Buttons
            if (RadioModelDirectMl != null) RadioModelDirectMl.IsChecked = (engine == TranslationEngine.DirectML);
            if (RadioModelGemini != null) RadioModelGemini.IsChecked = (engine == TranslationEngine.Gemini);
            if (RadioModelDeepL != null) RadioModelDeepL.IsChecked = (engine == TranslationEngine.DeepL);

            // Badges
            if (BadgeDirectMl != null) BadgeDirectMl.Visibility = (engine == TranslationEngine.DirectML) ? Visibility.Visible : Visibility.Collapsed;
            if (BadgeGemini != null) BadgeGemini.Visibility = (engine == TranslationEngine.Gemini) ? Visibility.Visible : Visibility.Collapsed;
            if (BadgeDeepL != null) BadgeDeepL.Visibility = (engine == TranslationEngine.DeepL) ? Visibility.Visible : Visibility.Collapsed;

            // Border Glow
            var activeBrush = new SolidColorBrush(Color.FromRgb(10, 132, 255));
            var inactiveBrush = new SolidColorBrush(Color.FromRgb(31, 41, 61));

            BorderDirectMl.BorderBrush = (engine == TranslationEngine.DirectML) ? activeBrush : inactiveBrush;
            BorderGemini.BorderBrush = (engine == TranslationEngine.Gemini) ? activeBrush : inactiveBrush;
            BorderDeepL.BorderBrush = (engine == TranslationEngine.DeepL) ? activeBrush : inactiveBrush;
        }
        finally
        {
            loading = prevLoading;
        }
    }

    private void OnCardDirectMlClick(object sender, MouseButtonEventArgs e)
    {
        controller.Settings = controller.Settings with { Engine = TranslationEngine.DirectML, OnlineTranslation = false };
        UpdateModelSelectionUi();
    }

    private void OnCardGeminiClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is PasswordBox || e.OriginalSource is Button) return;

        if (controller.HasGeminiKey)
        {
            controller.Settings = controller.Settings with { Engine = TranslationEngine.Gemini, OnlineTranslation = true };
            UpdateModelSelectionUi();
        }
        else
        {
            GeminiKeyInput?.Focus();
        }
    }

    private void OnCardDeepLClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is PasswordBox || e.OriginalSource is Button) return;

        if (controller.HasDeepLKey)
        {
            controller.Settings = controller.Settings with { Engine = TranslationEngine.DeepL, OnlineTranslation = true };
            UpdateModelSelectionUi();
        }
        else
        {
            DeepLKeyInput?.Focus();
        }
    }

    // --- Geçmiş Dışa Aktarma ---

    private void OnExportTxt(object sender, RoutedEventArgs e)
    {
        if (history.Count == 0)
        {
            MessageBox.Show("Dışa aktarılacak altyazı geçmişi henüz yok.", "Geçmiş Boş", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog { Filter = "Metin Dosyası (*.txt)|*.txt", FileName = "GameTranslator_Altyazi_Gecmisi.txt" };
        if (dlg.ShowDialog() == true)
        {
            var lines = history.Select(h => $"{h.Time}\tTV: {h.Turkish}\tPS5: {h.English}");
            File.WriteAllLines(dlg.FileName, lines);
            MessageBox.Show("Altyazı geçmişi başarıyla kaydedildi!", "Dışa Aktarıldı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void OnExportJson(object sender, RoutedEventArgs e)
    {
        if (history.Count == 0)
        {
            MessageBox.Show("Dışa aktarılacak altyazı geçmişi henüz yok.", "Geçmiş Boş", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new SaveFileDialog { Filter = "JSON Dosyası (*.json)|*.json", FileName = "GameTranslator_Altyazi_Gecmisi.json" };
        if (dlg.ShowDialog() == true)
        {
            var json = JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(dlg.FileName, json);
            MessageBox.Show("Altyazı geçmişi JSON formatında kaydedildi!", "Dışa Aktarıldı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // --- Genel Aksiyonlar & Footer ---

    private void OnCopyObs(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText($"http://localhost:{controller.ServerPort}/obs");
        MessageBox.Show("OBS URL adresi panoya kopyalandı:\nhttp://localhost:" + controller.ServerPort + "/obs", "Kopyalandı", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnAbout(object sender, RoutedEventArgs e)
    {
        new AboutWindow { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void OnResetAll(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("GameTranslator ayarları sıfırlansın mı?", "Ayarları Sıfırla",
            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            controller.ResetSettings();
            LoadSettings();
            UpdateOcrBox();
            UpdateTvPreview();
        }
    }

    private void OnReinstall(object sender, RoutedEventArgs e)
    {
        controller.Step = OnboardingStep.Welcome;
    }

    private void OnTvActionButton(object sender, RoutedEventArgs e)
    {
        OnReinstall(sender, e);
    }

    private void OnDone(object sender, RoutedEventArgs e) => OnBackHome(sender, e);

    private void OnHyperlink(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
    }

    // --- Video Giriş Kaynağı (Remote Play, Capture Card, Masaüstü/OBS) ---

    private void OnVideoSourceChanged(object sender, RoutedEventArgs e)
    {
        if (loading) return;

        // Eski donmuş kareyi ve görüntüleri anında sıfırla
        if (LiveStreamImage != null) LiveStreamImage.Source = null;
        if (ThumbnailStreamImage != null) ThumbnailStreamImage.Source = null;
        if (StreamPlaceholder != null) StreamPlaceholder.Visibility = Visibility.Visible;
        if (ThumbnailPlaceholder != null) ThumbnailPlaceholder.Visibility = Visibility.Visible;
        controller.ClearLastFrame();

        VideoSourceType newSource;
        if (SourceXboxCard != null) SourceXboxCard.Visibility = Visibility.Collapsed;
        if (SourceRadioXbox.IsChecked == true)
        {
            newSource = VideoSourceType.Xbox;
            ShowXboxSource();
        }
        else if (SourceRadioCaptureCard.IsChecked == true)
        {
            newSource = VideoSourceType.CaptureCard;
            SourceWindowPickerCard.Visibility = Visibility.Visible;
            if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Visible;
            PopulateSourceWindows();
            if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "📹 Yakalama Kartı Canlı Akış";
            if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Yakalama Kartı Bekleniyor";
        }
        else if (SourceRadioDesktop.IsChecked == true)
        {
            newSource = VideoSourceType.DesktopScreen;
            SourceWindowPickerCard.Visibility = Visibility.Visible;
            if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Visible;
            PopulateSourceWindows();
            if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "🖥️ Masaüstü / OBS Canlı Akış";
            if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Masaüstü Akışı Bekleniyor";
        }
        else
        {
            newSource = VideoSourceType.RemotePlay;
            SourceWindowPickerCard.Visibility = Visibility.Collapsed;
            if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Collapsed;
            if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "PS5 görüntüsü";
            if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Görüntü bekleniyor";
        }

        controller.Settings = controller.Settings with { VideoSource = newSource };
    }

    private void OnRefreshWindows(object sender, RoutedEventArgs e)
    {
        PopulateSourceWindows();
    }

    /// <summary>Xbox kaynağı seçildi: pencere seçimi gizlenir (kendiliğinden bulunur), bulunan pencere gösterilir.</summary>
    private void ShowXboxSource()
    {
        SourceWindowPickerCard.Visibility = Visibility.Collapsed;
        if (QuickSourcePickerCard != null) QuickSourcePickerCard.Visibility = Visibility.Collapsed;
        if (SourceXboxCard != null) SourceXboxCard.Visibility = Visibility.Visible;
        if (StreamThumbnailTitle != null) StreamThumbnailTitle.Text = "Xbox görüntüsü";
        if (ThumbnailStatusText != null) ThumbnailStatusText.Text = "Xbox penceresi bekleniyor";
        UpdateXboxStatus();
    }

    private void OnRefreshXbox(object sender, RoutedEventArgs e) => UpdateXboxStatus();

    /// <summary>Xbox kartındaki "Rehber": Rehber sekmesini açıp Xbox bölümüne kaydırır.</summary>
    private void OnOpenXboxGuide(object sender, RoutedEventArgs e) => ShowXboxGuide();

    /// <summary>Rehberdeki "Bağlantı sekmesini aç": kaynağın seçildiği sekmeye götürür.</summary>
    private void OnOpenXboxSource(object sender, RoutedEventArgs e) => ShowSettings(TabSystem);

    /// <summary>Rehber sekmesini Xbox bölümü görünecek şekilde açar (ekran görüntüsü aracı da kullanır).</summary>
    public void ShowXboxGuide()
    {
        ShowSettings(TabGuide);
        foreach (var panel in new[] { PanelOcrArea, PanelDisplay, PanelModels, PanelSystem }) panel.Visibility = Visibility.Collapsed;
        PanelGuide.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => XboxGuideSection.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>Ekran görüntüsü aracı için: Bağlantı sekmesi, kaynak olarak Xbox seçili.</summary>
    public void ShowXboxSourceTab()
    {
        ShowSettings(TabSystem);
        foreach (var panel in new[] { PanelOcrArea, PanelDisplay, PanelModels, PanelGuide }) panel.Visibility = Visibility.Collapsed;
        PanelSystem.Visibility = Visibility.Visible;
        var was = loading;
        loading = true;
        SourceRadioXbox.IsChecked = true;
        loading = was;
        ShowXboxSource();
    }

    private void SetXboxStatus(string text, string brush)
    {
        XboxWindowStatus.Text = text;
        XboxWindowStatus.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    private XboxLoginChallenge? xboxLogin;
    private bool xboxLoggingIn, xboxLoadingConsoles, xboxConsolesLoaded;
    private string? xboxError;

    /// <summary>Xbox kartının durumu: Xbox ev yayını (varsayılan: giriş + konsol) ya da kullanıcının açtığı pencere.</summary>
    private void UpdateXboxStatus()
    {
        if (XboxWindowStatus == null || XboxExternalCheck == null) return;
        var external = controller.Settings.XboxExternalWindow || !controller.XboxAvailable;
        var was = loading;
        loading = true;
        XboxExternalCheck.IsChecked = external;
        // Xbox bileşeni bu kurulumda yoksa (kaynak koddan derlenen kopya) yalnız pencere yolu kalır
        XboxExternalCheck.IsEnabled = controller.XboxAvailable;
        loading = was;
        XboxBuiltInPanel.Visibility = external ? Visibility.Collapsed : Visibility.Visible;
        XboxExternalPanel.Visibility = external ? Visibility.Visible : Visibility.Collapsed;

        if (external)
        {
            if (WindowCaptureService.FindXboxWindow(out var title) == IntPtr.Zero)
                SetXboxStatus("Xbox penceresi bulunamadı (oyunu Xbox uygulamasında ya da xbox.com/play'de aç)", "warningBrush");
            else
                SetXboxStatus(XboxWindow.GameName(title) is { } found ? $"Bulundu: {found}" : $"Bulundu: {title}", "successBrush");
            return;
        }

        var signedIn = controller.HasXboxAccount;
        var console = controller.SelectedXboxConsole;
        if (xboxError is not null) SetXboxStatus(xboxError, "dangerBrush");
        else if (xboxLoggingIn) SetXboxStatus("Microsoft girişi bekleniyor", "warningBrush");
        else if (!signedIn) SetXboxStatus("Xbox bağlanmadı", "textSecondaryBrush");
        else if (console is null) SetXboxStatus(xboxLoadingConsoles ? "Konsollar aranıyor…" : "Xbox'ını seç", "warningBrush");
        else SetXboxStatus(controller.IsRunning ? $"{console.Name}: {controller.Ps5StatusText}" : $"Hazır: {console.Name}. Çeviriyi başlatınca bağlanır.", "successBrush");

        XboxLoginPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        XboxLoginButton.IsEnabled = !xboxLoggingIn;
        XboxLoginButton.Content = xboxLoggingIn ? "Giriş bekleniyor…" : "Microsoft hesabıyla giriş yap";
        XboxCodePanel.Visibility = xboxLoggingIn && xboxLogin is not null ? Visibility.Visible : Visibility.Collapsed;
        if (xboxLogin is not null) XboxCodeText.Text = xboxLogin.Code;
        XboxConsolePanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        XboxSteps.Text = signedIn && console is not null
            ? "Kurulu. Yalnızca çeviriyi başlat: uygulama konsola kendisi bağlanır, pencere açılmaz. Konsol \"Uyku\" modunda ve uzak özellikler açık olmalı."
            : "Bir kez: Microsoft hesabınla giriş yap ve Xbox'ını seç. Sonraki seferlerde yalnızca çeviriyi başlatırsın; uygulama konsola kendisi bağlanır, pencere açılmaz.";
        if (signedIn && !xboxConsolesLoaded && !xboxLoadingConsoles) _ = LoadXboxConsolesAsync();
    }

    private async void OnXboxLogin(object sender, RoutedEventArgs e)
    {
        if (xboxLoggingIn) return;
        xboxLoggingIn = true;
        xboxError = null;
        xboxLogin = null;
        UpdateXboxStatus();
        try
        {
            xboxLogin = await controller.BeginXboxLoginAsync();
            UpdateXboxStatus();
            await controller.CompleteXboxLoginAsync();
            xboxConsolesLoaded = false;
        }
        catch (Exception error)
        {
            xboxError = "Microsoft girişi tamamlanamadı: " + error.Message;
        }
        finally
        {
            xboxLoggingIn = false;
            xboxLogin = null;
            UpdateXboxStatus();
        }
    }

    private void OnXboxCopyCode(object sender, RoutedEventArgs e)
    {
        if (xboxLogin is null) return;
        try { Clipboard.SetText(xboxLogin.Code); XboxCodeHint.Text = "Kod kopyalandı. Onayın bekleniyor…"; }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private void OnXboxOpenLoginPage(object sender, RoutedEventArgs e)
    {
        if (xboxLogin is not null) controller.OpenInBrowser(xboxLogin.Url);
    }

    private void OnXboxRefreshConsoles(object sender, RoutedEventArgs e)
    {
        xboxError = null;
        _ = LoadXboxConsolesAsync();
    }

    /// <summary>Hesaptaki konsolları listeler; tek uygun konsol varsa kendiliğinden seçilir.</summary>
    private async Task LoadXboxConsolesAsync()
    {
        if (xboxLoadingConsoles || !controller.HasXboxAccount) return;
        xboxLoadingConsoles = true;
        UpdateXboxStatus();
        try
        {
            var consoles = await controller.DiscoverXboxConsolesAsync();
            xboxConsolesLoaded = true;
            var usable = consoles.Where(c => c.StreamingEnabled).ToList();
            if (controller.SelectedXboxConsole is null && usable.Count == 1) controller.SelectXboxConsole(usable[0]);
            var was = loading;
            loading = true;
            XboxConsoleBox.Items.Clear();
            foreach (var item in consoles)
            {
                var entry = new ComboBoxItem
                {
                    Content = item.StreamingEnabled ? $"{item.Name} ({item.Model})" : $"{item.Name} ({item.Model}) · uzak özellikler kapalı",
                    Tag = item, IsEnabled = item.StreamingEnabled,
                };
                XboxConsoleBox.Items.Add(entry);
                if (item.Id == controller.SelectedXboxConsole?.Id) XboxConsoleBox.SelectedItem = entry;
            }
            loading = was;
            XboxConsoleHint.Text = consoles.Count == 0
                ? "Bu hesapta Xbox bulunamadı. Konsolda aynı Microsoft hesabıyla oturum açtığından emin ol, sonra \"Konsolları yenile\"ye bas."
                : usable.Count < consoles.Count
                    ? "Soluk görünen konsolda uzak özellikler kapalı: Xbox'ta Ayarlar › Cihazlar ve bağlantılar › Uzak özellikler › \"Uzak özellikleri etkinleştir\"."
                    : "";
            XboxConsoleHint.Visibility = XboxConsoleHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception error)
        {
            xboxConsolesLoaded = true;   // hata her güncellemede yeniden denenmesin; kullanıcı "yenile"ye basar
            xboxError = "Konsollar alınamadı: " + error.Message;
        }
        finally
        {
            xboxLoadingConsoles = false;
            UpdateXboxStatus();
        }
    }

    private void OnXboxConsoleSelected(object sender, SelectionChangedEventArgs e)
    {
        if (loading || XboxConsoleBox.SelectedItem is not ComboBoxItem { Tag: XboxConsole selected }) return;
        xboxError = null;
        controller.SelectXboxConsole(selected);
        UpdateXboxStatus();
    }

    private void OnXboxForget(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Microsoft oturumu ve seçili Xbox bu bilgisayardan silinsin mi? Yeniden bağlanırken giriş yapman gerekir.", "Xbox",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        controller.ForgetXbox();
        xboxError = null;
        xboxConsolesLoaded = false;
        XboxConsoleBox.Items.Clear();
        UpdateXboxStatus();
    }

    private void OnXboxExternal(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        controller.Settings = controller.Settings with { XboxExternalWindow = XboxExternalCheck.IsChecked == true };
        UpdateXboxStatus();
    }
    private bool populatingSourceWindows;
    private void PopulateSourceWindows()
    {
        if (populatingSourceWindows) return;
        populatingSourceWindows = true;
        try
        {
            if (SourceWindowComboBox != null) SourceWindowComboBox.Items.Clear();
            if (QuickSourceWindowComboBox != null) QuickSourceWindowComboBox.Items.Clear();

            ComboBoxItem? toSelectMain = null;
            ComboBoxItem? toSelectQuick = null;
            var currentTarget = controller.Settings.DesktopWindowName;

            // 1. Açık Pencereler & OBS Projektörleri (Öncelikli Seçim!)
            var titles = WindowCaptureService.GetTopLevelWindowTitles();
            if (titles.Count > 0)
            {
                var h1 = new ComboBoxItem { Content = "── 🪟 Açık Oyun Pencereleri & OBS ──", IsEnabled = false, FontWeight = FontWeights.Bold };
                var h1q = new ComboBoxItem { Content = "── 🪟 Açık Oyun Pencereleri & OBS ──", IsEnabled = false, FontWeight = FontWeights.Bold };
                SourceWindowComboBox?.Items.Add(h1);
                QuickSourceWindowComboBox?.Items.Add(h1q);

                foreach (var title in titles)
                {
                    var tag = $"window:{title}";
                    var item1 = new ComboBoxItem { Content = $"🪟 {title}", Tag = tag };
                    var item2 = new ComboBoxItem { Content = $"🪟 {title}", Tag = tag };
                    SourceWindowComboBox?.Items.Add(item1);
                    QuickSourceWindowComboBox?.Items.Add(item2);

                    if (!string.IsNullOrEmpty(currentTarget) && (currentTarget == tag || currentTarget == title || title.Contains(currentTarget, StringComparison.OrdinalIgnoreCase)))
                    {
                        toSelectMain = item1;
                        toSelectQuick = item2;
                    }
                }
            }

            // 2. Fiziksel Monitörler (Tüm Masaüstü)
            var monitors = WindowCaptureService.GetDisplayMonitors();
            var h2 = new ComboBoxItem { Content = "── 🖥️ Tüm Ekran / Monitörler ──", IsEnabled = false, FontWeight = FontWeights.Bold };
            var h2q = new ComboBoxItem { Content = "── 🖥️ Tüm Ekran / Monitörler ──", IsEnabled = false, FontWeight = FontWeights.Bold };
            SourceWindowComboBox?.Items.Add(h2);
            QuickSourceWindowComboBox?.Items.Add(h2q);

            foreach (var mon in monitors)
            {
                var tag = $"monitor:{mon.Index}";
                var item1 = new ComboBoxItem { Content = $"🖥️ {mon.Name} (Tüm Ekran)", Tag = tag };
                var item2 = new ComboBoxItem { Content = $"🖥️ {mon.Name} (Tüm Ekran)", Tag = tag };
                SourceWindowComboBox?.Items.Add(item1);
                QuickSourceWindowComboBox?.Items.Add(item2);

                if (currentTarget == tag)
                {
                    toSelectMain = item1;
                    toSelectQuick = item2;
                }
            }

            // Eğer daha önce bir hedef seçilmemişse: Açık bir pencere varsa İLK PENCEREYİ seç, yoksa monitörü seç!
            if (toSelectMain == null)
            {
                if (SourceWindowComboBox != null)
                {
                    foreach (ComboBoxItem it in SourceWindowComboBox.Items)
                    {
                        if (it.IsEnabled && it.Tag != null)
                        {
                            toSelectMain = it;
                            break;
                        }
                    }
                }
                if (QuickSourceWindowComboBox != null)
                {
                    foreach (ComboBoxItem it in QuickSourceWindowComboBox.Items)
                    {
                        if (it.IsEnabled && it.Tag != null)
                        {
                            toSelectQuick = it;
                            break;
                        }
                    }
                }
            }

            if (SourceWindowComboBox != null && toSelectMain != null)
            {
                SourceWindowComboBox.SelectedItem = toSelectMain;
            }
            if (QuickSourceWindowComboBox != null && toSelectQuick != null)
            {
                QuickSourceWindowComboBox.SelectedItem = toSelectQuick;
            }

            // Eğer ayarda henüz bir hedef kayıtlı değilse, seçilen öğeyi kaydet
            if (string.IsNullOrEmpty(currentTarget) && toSelectMain?.Tag is string defTarget)
            {
                controller.Settings = controller.Settings with { DesktopWindowName = defTarget };
            }
        }
        catch { }
        finally
        {
            populatingSourceWindows = false;
        }
    }

    private void OnSourceWindowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (loading || populatingSourceWindows) return;
        if (SourceWindowComboBox.SelectedItem is ComboBoxItem item && item.Tag is string target && !string.IsNullOrEmpty(target))
        {
            controller.Settings = controller.Settings with { DesktopWindowName = target };
            if (QuickSourceWindowComboBox != null)
            {
                foreach (ComboBoxItem q in QuickSourceWindowComboBox.Items)
                {
                    if ((q.Tag as string) == target)
                    {
                        QuickSourceWindowComboBox.SelectedItem = q;
                        break;
                    }
                }
            }

            if (target.StartsWith("monitor:", StringComparison.OrdinalIgnoreCase) && int.TryParse(target["monitor:".Length..], out int mIndex))
            {
                var monitors = WindowCaptureService.GetDisplayMonitors();
                if (monitors.FirstOrDefault(m => m.Index == mIndex) is { } mon)
                {
                    DesktopSubtitleOverlay.SetTargetMonitor(mon.Left, mon.Top, mon.Width, mon.Height);
                }
            }
        }
    }

    private void OnQuickSourceWindowSelected(object sender, SelectionChangedEventArgs e)
    {
        if (loading || populatingSourceWindows) return;
        if (QuickSourceWindowComboBox?.SelectedItem is ComboBoxItem item && item.Tag is string target && !string.IsNullOrEmpty(target))
        {
            controller.Settings = controller.Settings with { DesktopWindowName = target };
            if (SourceWindowComboBox != null)
            {
                foreach (ComboBoxItem m in SourceWindowComboBox.Items)
                {
                    if ((m.Tag as string) == target)
                    {
                        SourceWindowComboBox.SelectedItem = m;
                        break;
                    }
                }
            }

            if (target.StartsWith("monitor:", StringComparison.OrdinalIgnoreCase) && int.TryParse(target["monitor:".Length..], out int mIndex))
            {
                var monitors = WindowCaptureService.GetDisplayMonitors();
                if (monitors.FirstOrDefault(m => m.Index == mIndex) is { } mon)
                {
                    DesktopSubtitleOverlay.SetTargetMonitor(mon.Left, mon.Top, mon.Width, mon.Height);
                }
            }
        }
    }

    private void UpdatePatchUi()
    {
        try
        {
            var pm = CommunityPatchManager.Shared;
            if (CheckCommunityPatches != null && CheckCommunityPatches.IsChecked != pm.IsEnabled)
            {
                CheckCommunityPatches.IsChecked = pm.IsEnabled;
            }
            if (PatchStatusText != null)
            {
                PatchStatusText.Text = pm.GetStatusSummary();
            }
            FillGames();
        }
        catch { }
    }

    private void OnPatchToggleChanged(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var enabled = CheckCommunityPatches?.IsChecked ?? true;
        CommunityPatchManager.Shared.IsEnabled = enabled;
        if (PatchStatusText != null)
        {
            PatchStatusText.Text = CommunityPatchManager.Shared.GetStatusSummary();
        }
    }

    private async void OnScanPatchesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PatchStatusText != null) PatchStatusText.Text = "⏳ Paketler taranıyor ve güncellemeler denetleniyor...";
            var res = await CommunityPatchManager.Shared.ScanAndReloadAsync();
            UpdatePatchUi();
            MessageBox.Show(res.Message, "Oyun Paketleri Tarandı", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Paket tarama hatası: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnImportPatchClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Oyun Yamaları (*.json;*.txt;*.srt)|*.json;*.txt;*.srt|Tüm Dosyalar (*.*)|*.*",
                Title = "Oyun Yaması Dosyası Seçin"
            };
            if (dialog.ShowDialog() == true)
            {
                var res = CommunityPatchManager.Shared.ImportFile(dialog.FileName);
                UpdatePatchUi();
                MessageBox.Show(res.Message, res.Success ? "Yama Başarıyla Yüklendi" : "Yükleme Hatası", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Dosya yükleme hatası: {ex.Message}", "Hata", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
