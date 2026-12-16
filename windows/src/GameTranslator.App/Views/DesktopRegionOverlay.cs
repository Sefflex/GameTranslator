// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using GameTranslator.Core;
using GameTranslator.Shell;
using TextBox = GameTranslator.Core.TextBox;

namespace GameTranslator.App.Views;

/// <summary>
/// Bilgisayar ekranında sürekli okunan ek alanların (görev yazısı, ipucu kutusu, telefon mesajı) çevirisi: oyunun
/// bulunduğu ekranın tamamını kaplayan şeffaf, tıklama geçiren pencere. Her çeviri oyundaki İngilizce yazının üstünü
/// örter; altyazının yazı tipi ve rengiyle yazılır, tuşlar simge, renkli sözcükler oyundaki renkte (TV ve OBS ile aynı).
/// Altyazı penceresi gibi ekran kaydından gizlenir (yayına OBS kaplaması gider). Bilgisayarda altyazı açıkken görünür.
/// Oyun profilinde (GTA 6) aynı pencerede telefon paneli, düğme ipuçları, sohbet balonu ve oyun menüsünün çevirisi de çizilir.
/// </summary>
public sealed class DesktopRegionOverlay : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    private const double Pad = 0.004;
    private const double MinFont = 11, MaxFont = 48;
    private static DesktopRegionOverlay? _instance;
    private readonly Canvas _canvas = new();
    private readonly Dictionary<string, Border> _boxes = [];
    /// <summary>Kutunun kendi yeri (İngilizce yazının üstü), taşınmadan önce; piksel.</summary>
    private readonly Dictionary<string, Point> _base = [];

    /// <summary>Elle taşınan kutuların kayması (ayardan; <see cref="UserSettings.PcRegionOffsets"/>).</summary>
    public static IReadOnlyDictionary<string, PcOffset> Offsets { get; set; } = new Dictionary<string, PcOffset>();

    private static bool _moving;
    private static Dictionary<string, PcOffset> _moved = [];
    private static Action<IReadOnlyDictionary<string, PcOffset>>? _onMoved;
    private Border? _dragging;
    private Point _dragStart, _boxStart;

    /// <summary>Kutular fareyle taşınıyor mu.</summary>
    public static bool IsMoving => _moving;

    /// <summary>Pencerede hiçbir şey kalmadı (ek alan kutusu, telefon, ipucu, sohbet, menü): pencere gizlenir.</summary>
    private bool Nothing => _boxes.Count == 0 && _phone is null && _hints.Count == 0 && _chat is null && _menu.Count == 0;

    private DesktopRegionOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            ApplyClickThrough(!_moving);
        };
    }

    /// <summary>Taşırken pencere fareyi alır (yalnız kutuların üstünde; saydam yerler yine geçirir), değilse geçirir.</summary>
    private void ApplyClickThrough(bool through)
    {
        IsHitTestVisible = !through;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, through ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT);
    }

    /// <summary>
    /// Kutuları fareyle taşıma: açık alanların kutuları (çevirisi yoksa alan adıyla bir örnek) görünür, sürüklenir;
    /// kutuya çift tıklamak ya da <see cref="EndMove"/> bitirir ve kaymalar <paramref name="onMoved"/> ile kaydedilir.
    /// </summary>
    public static void BeginMove(IReadOnlyList<WatchedArea> areas, SubtitleStyle? style, Action<IReadOnlyDictionary<string, PcOffset>> onMoved)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            _moving = true;
            _moved = new Dictionary<string, PcOffset>(Offsets);
            _onMoved = onMoved;
            _instance ??= new DesktopRegionOverlay();
            var window = _instance;
            foreach (var area in areas)
            {
                if (window._boxes.ContainsKey(area.Id)) continue;
                var r = area.Region;
                // Çevirisi henüz gelmemiş alan için örnek: oyundaki yazının yerinde, tek satır.
                var height = Math.Min(r.Bottom - r.Top, 0.05);
                window.Place(area.Id, area.Name + " ✥", new TextBox(r.Left, r.Top, r.Right, r.Top + height), height, style);
            }
            foreach (var border in window._boxes.Values) border.Cursor = Cursors.SizeAll;
            if (!window.IsVisible) window.Show();
            window.ApplyClickThrough(false);
        });
    }

    /// <summary>Taşımayı bitirir, kaymaları kaydeder.</summary>
    public static void EndMove()
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!_moving) return;
            _moving = false;
            Offsets = _moved;
            _onMoved?.Invoke(_moved);
            _onMoved = null;
            if (_instance is not { } window) return;
            window.ApplyClickThrough(true);
            foreach (var border in window._boxes.Values) border.ClearValue(CursorProperty);
            // Taşıma için konan örnek kutular kalkar; gerçek çeviriler sonraki okumada gelir.
            foreach (var id in window._boxes.Where(pair => pair.Value.Tag is "sample").Select(pair => pair.Key).ToList()) window.Remove(id);
        });
    }

    /// <summary>Bütün kutular İngilizce yazının üstüne döner (kaymalar silinir).</summary>
    public static void ResetPositions()
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            Offsets = new Dictionary<string, PcOffset>();
            _moved = [];
            if (_instance is not { } window) return;
            foreach (var (id, border) in window._boxes)
                if (window._base.TryGetValue(id, out var at)) { Canvas.SetLeft(border, at.X); Canvas.SetTop(border, at.Y); }
        });
    }

    private void OnBoxDown(object sender, MouseButtonEventArgs e)
    {
        if (!_moving || sender is not Border border) return;
        if (e.ClickCount >= 2) { EndMove(); return; }
        _dragging = border;
        _dragStart = e.GetPosition(_canvas);
        _boxStart = new Point(Canvas.GetLeft(border), Canvas.GetTop(border));
        border.CaptureMouse();
        e.Handled = true;
    }

    private void OnBoxMove(object sender, MouseEventArgs e)
    {
        if (_dragging is not { } border || !ReferenceEquals(sender, border)) return;
        var now = e.GetPosition(_canvas);
        var x = Math.Clamp(_boxStart.X + now.X - _dragStart.X, 0, Math.Max(0, Width - border.ActualWidth));
        var y = Math.Clamp(_boxStart.Y + now.Y - _dragStart.Y, 0, Math.Max(0, Height - border.ActualHeight));
        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);
    }

    private void OnBoxUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging is not { } border) return;
        border.ReleaseMouseCapture();
        _dragging = null;
        var id = _boxes.FirstOrDefault(pair => ReferenceEquals(pair.Value, border)).Key;
        if (id is null || !_base.TryGetValue(id, out var at) || Width <= 0 || Height <= 0) return;
        _moved[id] = new PcOffset((Canvas.GetLeft(border) - at.X) / Width, (Canvas.GetTop(border) - at.Y) / Height);
    }

    /// <summary>Ek alanın çevirisi; <paramref name="text"/> boşsa o alanın kutusu kalkar.</summary>
    public static void Show(string id, string text, TextBox? box, double? lineHeight, SubtitleStyle? style)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!DesktopSubtitleOverlay.IsOverlayEnabled || string.IsNullOrWhiteSpace(text) || box is null)
            {
                // Taşırken alan boşalsa da kutusu kalır (yerini göstermek için)
                if (!_moving) _instance?.Remove(id);
                return;
            }
            _instance ??= new DesktopRegionOverlay();
            _instance.Place(id, text, box.Value, lineHeight, style);
        });
    }

    /// <summary>Bütün ek alan kutularını kaldırır.</summary>
    public static void Clear()
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_instance is not { } window || _moving) return;
            window._canvas.Children.Clear();
            window._boxes.Clear();
            window._base.Clear();
            window._phone = null;
            window._hints.Clear();
            window._chat = null;
            window._menu.Clear();
            window.Hide();
        });
    }

    private Border? _phone;
    private readonly List<TextBlock> _hints = [];

    /// <summary>Düğme ipuçlarının yazı tipi: oyundaki ipucu yazısına yakın dar, kalın Oswald (uygulamayla gelir).</summary>
    private static readonly FontFamily HintFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Oswald, Arial Narrow, Arial");

    /// <summary>
    /// Oyundaki düğme ipuçlarının çevirisi. Above olmayan ipuçları düğme simgelerinin oluşturduğu sütunun soluna, kendi
    /// satırlarının ortasına yazılır; Above olanlar simgenin üstüne.
    /// Yan yana üstteki ipuçları birbirine taşacaksa hepsi aynı oranda küçültülür. Boş liste ipuçlarını kaldırır.
    /// </summary>
    public static void ShowHints(IReadOnlyList<ButtonHint> hints, SubtitleStyle? style)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_instance is { } old)
            {
                foreach (var block in old._hints) old._canvas.Children.Remove(block);
                old._hints.Clear();
            }
            if (hints.Count == 0 || !DesktopSubtitleOverlay.IsOverlayEnabled)
            {
                if (_instance is { Nothing: true } empty) empty.Hide();
                return;
            }
            _instance ??= new DesktopRegionOverlay();
            var self = _instance;
            var work = DesktopSubtitleOverlay.WorkArea();
            self.Left = work.Left; self.Top = work.Top; self.Width = work.Width; self.Height = work.Height;
            if (!self.IsVisible) self.Show();

            // Yazı boyu bütün ipuçlarında aynı: oyundaki ipucu yüksekliklerinin ortancası.
            var heights = hints.Select(x => x.Box.Bottom - x.Box.Top).Order().ToList();
            var line = heights[heights.Count / 2] * work.Height;
            var column = hints.Where(x => !x.Above).Select(x => x.Box.Left).DefaultIfEmpty(1).Min();
            foreach (var hint in hints)
            {
                var height = (hint.Box.Bottom - hint.Box.Top) * work.Height;
                var block = new TextBlock
                {
                    Text = hint.Text,
                    FontSize = Math.Max(10, line * 0.8),
                    FontWeight = FontWeights.Bold,
                    FontFamily = HintFont,
                    Foreground = Brushes.White,
                    Effect = new DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = 5, Opacity = 1 },
                    IsHitTestVisible = false,
                };
                block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (hint.Above)
                {
                    Canvas.SetLeft(block, hint.Box.Left * work.Width);
                    Canvas.SetTop(block, hint.Box.Top * work.Height - block.DesiredSize.Height);
                }
                else
                {
                    Canvas.SetLeft(block, Math.Max(0, column * work.Width - line * 0.7 - block.DesiredSize.Width));
                    Canvas.SetTop(block, hint.Box.Top * work.Height + (height - block.DesiredSize.Height) / 2);
                }
                self._canvas.Children.Add(block);
                self._hints.Add(block);
            }

            var above = hints.Select((hint, i) => (hint, block: self._hints[i])).Where(x => x.hint.Above).OrderBy(x => x.hint.Box.Left).ToList();
            var shrink = 1.0;
            for (var i = 0; i + 1 < above.Count; i++)
            {
                var room = (above[i + 1].hint.Box.Left - above[i].hint.Box.Left) * work.Width - line * 0.4;
                if (above[i].block.DesiredSize.Width > 0 && room > 0) shrink = Math.Min(shrink, room / above[i].block.DesiredSize.Width);
            }
            if (shrink < 1)
            {
                foreach (var (hint, block) in above)
                {
                    block.FontSize = Math.Max(10, line * 0.8 * shrink);
                    block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Canvas.SetTop(block, hint.Box.Top * work.Height - block.DesiredSize.Height);
                }
            }
        });
    }

    /// <summary>Oyun telefonunun çevirisi telefonun yanında bir panelde (DesktopPhonePanel); null paneli kaldırır.</summary>
    public static void ShowPhone(PhonePanelView? view, SubtitleStyle? style)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (view is null || !DesktopSubtitleOverlay.IsOverlayEnabled)
            {
                if (_instance is { _phone: { } old } window)
                {
                    window._canvas.Children.Remove(old);
                    window._phone = null;
                    if (window.Nothing) window.Hide();
                }
                return;
            }
            _instance ??= new DesktopRegionOverlay();
            var self = _instance;
            var work = DesktopSubtitleOverlay.WorkArea();
            self.Left = work.Left; self.Top = work.Top; self.Width = work.Width; self.Height = work.Height;
            if (!self.IsVisible) self.Show();
            if (self._phone is { } previous) self._canvas.Children.Remove(previous);
            var panel = DesktopPhonePanel.Build(view, new Rect(0, 0, work.Width, work.Height), style);
            var at = DesktopPhonePanel.Position(view, new Rect(0, 0, work.Width, work.Height), panel.Width);
            Canvas.SetLeft(panel, at.X);
            Canvas.SetTop(panel, at.Y);
            self._canvas.Children.Add(panel);
            self._phone = panel;
        });
    }

    private void Remove(string id)
    {
        if (!_boxes.Remove(id, out var border)) return;
        _base.Remove(id);
        _canvas.Children.Remove(border);
        if (Nothing) Hide();
    }

    private void Place(string id, string text, TextBox box, double? lineHeight, SubtitleStyle? style)
    {
        var work = DesktopSubtitleOverlay.WorkArea();
        Left = work.Left; Top = work.Top; Width = work.Width; Height = work.Height;
        if (!IsVisible) Show();

        if (!_boxes.TryGetValue(id, out var border))
        {
            border = new Border
            {
                // İngilizce yazı seçilmesin diye örtücü; TV ve OBS'deki ek alan kutusuyla aynı renk (koyuluk ayardan).
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                Child = new TextBlock { LineHeight = double.NaN },
            };
            border.MouseLeftButtonDown += OnBoxDown;
            border.MouseMove += OnBoxMove;
            border.MouseLeftButtonUp += OnBoxUp;
            if (_moving) border.Cursor = Cursors.SizeAll;
            _boxes[id] = border;
            _canvas.Children.Add(border);
        }
        var block = (TextBlock)border.Child;
        // Ek alan görünümü (Okuma Alanı ayarları): zemin koyuluğu, yazı rengi, yazı boyu.
        var alpha = (byte)Math.Round(Math.Clamp(style?.RegionBackground ?? 100, 0, 100) * 255 / 100.0);
        border.Background = new SolidColorBrush(Color.FromArgb(alpha, 28, 28, 32));
        var colorHex = (style?.RegionTextColor ?? style?.TextColor ?? SubtitleTextColor.White).Hex();
        block.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
        block.Effect = alpha < 180 ? new DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = 6, Opacity = 1 } : null;
        block.FontWeight = style?.Bold == true ? FontWeights.Bold : FontWeights.SemiBold;
        if (style is not null && Services.InstalledFonts.Family(style.Font) is { } family) block.FontFamily = family;
        else block.ClearValue(TextBlock.FontFamilyProperty);
        block.FlowDirection = Languages.IsRtlText(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        double left = Math.Max(0, box.Left - Pad), top = Math.Max(0, box.Top - Pad);
        var boxWidth = (Math.Min(1, box.Right + Pad) - left) * work.Width;
        var boxHeight = (Math.Min(1, box.Bottom + Pad) - top) * work.Height;
        var line = lineHeight is > 0 ? lineHeight.Value * work.Height : boxHeight;
        var center = (box.Left + box.Right) / 2;
        var centered = Math.Abs(center - 0.5) < 0.12;
        block.TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left;
        // Oyundaki yazı tek satırsa çeviri de tek satır kalır: kutu en çok %35 genişler, yetmezse yazı küçülür.
        var single = !text.Contains('\n') && (box.Bottom - box.Top) * work.Height < line * 1.6;
        var size = Math.Clamp(line * 0.95 * Math.Clamp(style?.RegionTextScale ?? 100, 70, 150) / 100.0, MinFont, MaxFont * 1.5);
        // Yardım kutusu ("help"): oyundaki kutunun üstü örtülmez; çeviri sağında, koyu bir kutuda satırlara bölünerek durur.
        var help = id == "help";
        border.CornerRadius = new CornerRadius(help ? 4 : 6);
        border.Padding = help ? new Thickness(line * 0.6, line * 0.45, line * 0.6, line * 0.45) : new Thickness(8, 2, 8, 2);
        double width, x;
        if (help)
        {
            border.Background = new SolidColorBrush(Color.FromArgb(224, 38, 38, 42));
            block.Effect = null;
            block.FontWeight = FontWeights.Medium;
            block.TextAlignment = TextAlignment.Left;
            x = (box.Right + Pad + 0.012) * work.Width;
            width = Math.Max(120, Math.Min(work.Width * 0.99 - x, boxWidth * 1.1));
            block.TextWrapping = TextWrapping.Wrap;
            top = Math.Max(0, top - line * 0.45 / work.Height);
            single = false;
        }
        else if (single)
        {
            width = Math.Min(work.Width - 4, boxWidth * 1.35);
            x = centered ? left * work.Width - (width - boxWidth) / 2 : center > 0.5 ? left * work.Width - (width - boxWidth) : left * work.Width;
            x = Math.Clamp(x, 2, work.Width - width - 2);
            block.TextWrapping = TextWrapping.NoWrap;
        }
        else
        {
            width = Math.Max(60, boxWidth);
            x = left * work.Width;
            block.TextWrapping = TextWrapping.Wrap;
        }
        border.Width = width;
        border.MinHeight = boxHeight;
        // Örnek kutu (taşıma sırasında, çevirisi olmayan alan) gerçek çeviri gelince örnek olmaktan çıkar.
        border.Tag = _moving && text.EndsWith(" ✥", StringComparison.Ordinal) ? "sample" : null;
        // Kendi yeri İngilizce yazının üstü; elle taşındıysa kayması eklenir. Taşınırken kutu sürüklenen yerde kalır.
        var home = new Point(x, top * work.Height);
        _base[id] = home;
        if (_dragging != border)
        {
            var offset = (_moving ? _moved : Offsets).TryGetValue(id, out var o) ? o : null;
            Canvas.SetLeft(border, Math.Clamp(home.X + (offset?.X ?? 0) * work.Width, 0, Math.Max(0, work.Width - width)));
            Canvas.SetTop(border, Math.Clamp(home.Y + (offset?.Y ?? 0) * work.Height, 0, Math.Max(0, work.Height - boxHeight)));
        }
        var inner = width - border.Padding.Left - border.Padding.Right;
        var limit = Math.Max(boxHeight * 1.35, line * 2.4);
        while (true)
        {
            block.FontSize = size;
            block.Inlines.Clear();
            Services.ButtonInlines.Append(block.Inlines, text, size);
            block.Measure(new Size(single ? double.PositiveInfinity : inner, double.PositiveInfinity));
            var fits = single ? block.DesiredSize.Width <= inner : block.DesiredSize.Height <= limit;
            if (fits || size <= MinFont) break;
            size -= 1;
        }
    }

    private Border? _chat;
    private readonly List<UIElement> _menu = [];

    /// <summary>Menü başlıklarının yazı tipi (dar, kalın Barlow Condensed; uygulamayla gelir), gövde yazısı Arial.</summary>
    private static readonly FontFamily TitleFont = new(new Uri("pack://application:,,,/GameTranslator;component/"), "./Assets/Fonts/#Barlow Condensed, Arial Narrow, Arial");
    private static readonly FontFamily BodyFont = new("Arial");

    /// <summary>
    /// Oyun içi sohbet mesajının çevirisi: oyundaki sohbet kutusunun hemen üstünde, gönderenin baş harf rozeti ve adıyla
    /// bir balon. Resimler (rozet) altyazı sunucusundan (<paramref name="port"/>) alınır. null ya da boş metin balonu kaldırır.
    /// </summary>
    public static void ShowChat(ChatView? chat, SubtitleStyle? style, int port)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_instance is { _chat: { } old } window)
            {
                window._canvas.Children.Remove(old);
                window._chat = null;
            }
            if (chat is null || chat.Text.Length == 0 || !DesktopSubtitleOverlay.IsOverlayEnabled)
            {
                if (_instance is { Nothing: true } empty) empty.Hide();
                return;
            }
            var self = Ready();
            var work = DesktopSubtitleOverlay.WorkArea();
            var W = work.Width;
            var H = work.Height;
            var line = (chat.Line is > 0 ? chat.Line.Value : 0.022) * H;
            var size = Math.Clamp(line * 0.95, 14, 48);
            var family = style is not null ? Services.InstalledFonts.Family(style.Font) : null;
            var color = Brush(chat.Foreground, Color.FromRgb(28, 28, 30));
            var lines = new StackPanel();
            if (chat.Sender is { Length: > 0 } sender)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, line * 0.15) };
                var badge = DesktopPhonePanel.Badge(sender, Math.Round(line * 1.6));
                badge.Margin = new Thickness(0, 0, line * 0.35, 0);
                badge.VerticalAlignment = VerticalAlignment.Center;
                head.Children.Add(badge);
                head.Children.Add(Text(sender, size, color, FontWeights.Bold, family));
                lines.Children.Add(head);
            }
            lines.Children.Add(Text(chat.Text, size, color, FontWeights.Medium, family, wrap: true));
            var content = new Grid { Children = { lines } };
            if (chat.Badge is { } icon && Picture(icon, port) is { } image)
            {
                image.Height = Math.Round(line * 1.1);
                image.HorizontalAlignment = HorizontalAlignment.Right;
                image.VerticalAlignment = VerticalAlignment.Top;
                content.Children.Add(image);
            }
            var width = Math.Max(60, (chat.Box.Right - chat.Box.Left) * W);
            var bubble = new Border
            {
                Background = Brush(chat.Background, Color.FromRgb(220, 220, 222)),
                CornerRadius = new CornerRadius(H * 0.012),
                Padding = new Thickness(line * 0.55, line * 0.35, line * 0.55, line * 0.35),
                Width = width,
                Child = content,
                IsHitTestVisible = false,
            };
            bubble.Measure(new Size(width, double.PositiveInfinity));
            Canvas.SetLeft(bubble, chat.Box.Left * W);
            Canvas.SetTop(bubble, Math.Max(2, chat.Box.Top * H - bubble.DesiredSize.Height - H * 0.008));
            self._canvas.Children.Add(bubble);
            self._chat = bubble;
        });
    }

    /// <summary>
    /// Oyun menüsünün çevirisi (JSON: sekmeler "tabs", liste "list", kartlar "cards"; konumlar ekranın oranı). Menü öğeleri
    /// oyundaki yerlerinin üstüne çizilir; null menüyü kaldırır.
    /// </summary>
    public static void ShowMenu(string? json, int port)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (_instance is { } old)
            {
                foreach (var element in old._menu) old._canvas.Children.Remove(element);
                old._menu.Clear();
            }
            if (json is null || !DesktopSubtitleOverlay.IsOverlayEnabled)
            {
                if (_instance is { Nothing: true } empty) empty.Hide();
                return;
            }
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var self = Ready();
            var work = DesktopSubtitleOverlay.WorkArea();
            self.DrawMenu(root, work.Width, work.Height, port);
            if (self.Nothing) self.Hide();
        });
    }

    /// <summary>Menünün pencere açmadan çizilmiş hali (ekran görüntüsü üretimi ve sınama için).</summary>
    internal static Canvas MenuPreview(string json, double W, double H)
    {
        var preview = new DesktopRegionOverlay();
        preview.Content = null;
        using var doc = JsonDocument.Parse(json);
        preview.DrawMenu(doc.RootElement, W, H, 0);
        return preview._canvas;
    }

    /// <summary>Pencereyi kurar, altyazı alanına yerleştirir ve gösterir.</summary>
    private static DesktopRegionOverlay Ready()
    {
        _instance ??= new DesktopRegionOverlay();
        var window = _instance;
        var work = DesktopSubtitleOverlay.WorkArea();
        window.Left = work.Left; window.Top = work.Top; window.Width = work.Width; window.Height = work.Height;
        if (!window.IsVisible) window.Show();
        return window;
    }

    /// <summary>Menü öğesini (sonra topluca kaldırılmak üzere) tuvale koyar.</summary>
    private void Add(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _canvas.Children.Add(element);
        _menu.Add(element);
    }

    /// <param name="W">Alanın genişliği (DIP).</param>
    /// <param name="H">Alanın yüksekliği (DIP).</param>
    private void DrawMenu(JsonElement data, double W, double H, int port)
    {
        // "full": menü tam ekran (üstte sekme şeridi var); kartlar şeridin altında kalır.
        var full = !data.TryGetProperty("full", out var fullValue) || fullValue.ValueKind != JsonValueKind.False;

        // Sekmeler: her biri kendi yerinde ortalanır. Çeviri komşu sekmeye taşacaksa hepsi aynı oranda (en çok %28) küçülür.
        var tabs = Items(data, "tabs").Select(tab => (Tab: tab, Rect: Rect(tab, "rect")))
            .Where(x => x.Rect is not null && Str(x.Tab, "text") is { Length: > 0 }).ToList();
        var made = new List<(Border Box, TextBlock Block, Rect At, double Size)>();
        var fit = 1.0;
        for (var i = 0; i < tabs.Count; i++)
        {
            var (tab, slot) = tabs[i];
            var at = slot!.Value;
            var text = Str(tab, "text");
            var cap = (Num(tab, "cap") ?? at.Height * 0.5) * H;
            var block = Text(text!, Math.Max(12, cap / 0.7), Brush(Str(tab, "fg"), Colors.White), FontWeights.Bold, TitleFont);
            block.TextAlignment = TextAlignment.Center;
            var box = new Border
            {
                Background = Brush(Str(tab, "bg"), Color.FromRgb(14, 18, 32)),
                Height = at.Height * H,
                MinWidth = at.Width * W,
                Padding = new Thickness(cap * 0.3, 0, cap * 0.3, 0),
                Child = block,
                IsHitTestVisible = false,
            };
            block.VerticalAlignment = VerticalAlignment.Center;
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var before = i > 0 ? (at.X - tabs[i - 1].Rect!.Value.Right) / 2 : 0.006;
            var after = i + 1 < tabs.Count ? (tabs[i + 1].Rect!.Value.X - at.Right) / 2 : 0.006;
            var room = (at.Width + 2 * Math.Max(0, Math.Min(before, after))) * W;
            if (box.DesiredSize.Width > room) fit = Math.Min(fit, room / box.DesiredSize.Width);
            made.Add((box, block, at, block.FontSize));
        }
        foreach (var (box, block, at, size) in made)
        {
            if (fit < 1) block.FontSize = Math.Max(12, Math.Floor(size * Math.Max(0.72, fit)));
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Add(box, (at.X + at.Width / 2) * W - box.DesiredSize.Width / 2, at.Y * H);
        }

        // Liste satırları: hepsi aynı boyda (oyundaki yazı yüksekliklerinin ortancası), satırın soluna yaslı.
        var rows = Items(data, "list").ToList();
        var caps = rows.Select(data => (Num(data, "cap") ?? Rect(data, "rect")?.Height ?? 0.022) * H).Order().ToList();
        if (caps.Count > 0)
        {
            var cap = caps[caps.Count / 2];
            var pad = Math.Round(cap * 0.35);
            foreach (var row in rows)
            {
                if (Rect(row, "rect") is not { } at || Str(row, "text") is not { Length: > 0 } text) continue;
                var block = Text(text, Math.Max(12, cap / 0.72), Brush(Str(row, "fg"), Colors.White), FontWeights.Normal, BodyFont);
                block.VerticalAlignment = VerticalAlignment.Center;
                var box = new Border
                {
                    Background = Brush(Str(row, "bg"), Color.FromRgb(43, 41, 57)),
                    Height = cap + pad * 2,
                    MinWidth = at.Width * W + pad,
                    Padding = new Thickness(0, 0, pad * 0.6, 0),
                    Child = block,
                    IsHitTestVisible = false,
                };
                Add(box, at.X * W, (at.Y + at.Height / 2) * H - cap / 2 - pad);
            }
        }

        // Kartlar (açıklama kutuları): oyundaki yerleri dolu sayılır, çeviri boş bir yere konur (PlaceCard).
        var taken = new List<Rect>();
        var cards = new List<(JsonElement Card, Rect Rect, Rect Area)>();
        foreach (var card in Items(data, "cards"))
        {
            if (Rect(card, "rect") is not { } rect) continue;
            var area = Rect(card, "area") ?? rect;
            cards.Add((card, rect, area));
            taken.Add(Scale(area, W, H));
        }
        foreach (var (card, rect, area) in cards)
        {
            var spot = PlaceCard(card, rect, area, taken, full, W, H, port);
            taken.Add(spot);
            // Kartın düğme ipuçları: oyundaki simgenin sağında.
            foreach (var prompt in Items(card, "prompts"))
            {
                if (Rect(prompt, "rect") is not { } at || Str(prompt, "text") is not { Length: > 0 } text) continue;
                var block = Text(text, Math.Round(0.0172 * H / 0.7), Brushes.White, FontWeights.Bold, TitleFont);
                block.Effect = new DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = 3, Opacity = 1 };
                block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Add(block, (at.X + at.Width) * W + 0.0285 * W, (at.Y + at.Height / 2) * H - block.DesiredSize.Height / 2);
            }
        }
    }

    /// <summary>
    /// Kartı başka bir şeyin üstüne binmeyen ilk yere koyar: oyundaki kutunun altına (tam boy, sonra %90), üstüne, en son
    /// sağına (etiket kartı değilse). Hiçbiri olmazsa %85 boyla kutunun altına, ekrandan taşmayacak şekilde.
    /// </summary>
    private Rect PlaceCard(JsonElement card, Rect rect, Rect area, List<Rect> taken, bool full, double W, double H, int port)
    {
        var gap = 0.0083 * H;
        var x = rect.X * W;
        var width = rect.Width * W;
        var right = rect.X > 0.4;
        var minY = (full ? 0.0875 : 0.008) * H;
        var maxY = (right ? 0.897 : 0.94) * H;
        var tries = new List<(double X, double Width, double? Top, double? Bottom, double Scale)>
        {
            (x, width, area.Bottom * H + gap, null, 1.0),
            (x, width, area.Bottom * H + gap, null, 0.9),
            (x, width, null, rect.Y * H - gap, 0.9),
        };
        if (!Bool(card, "label"))
            tries.Add((x + width + gap, right ? W - (x + width + gap) - 0.008 * W : width, rect.Y * H, null, 0.9));
        foreach (var t in tries)
        {
            var box = Card(card, t.Width, W, H, t.Scale, port);
            box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var height = box.DesiredSize.Height;
            var y = t.Bottom is { } bottom ? bottom - height : t.Top!.Value;
            var spot = new Rect(t.X, y, box.DesiredSize.Width, height);
            if (y < minY - 1 || y + height > maxY + 1 || taken.Any(o => o.IntersectsWith(Shrink(spot)))) continue;
            Add(box, t.X, y);
            return spot;
        }
        var last = Card(card, width, W, H, 0.85, port);
        last.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var lastY = Math.Max(0, Math.Min(area.Bottom * H + gap, 0.985 * H - last.DesiredSize.Height));
        Add(last, x, lastY);
        return new Rect(x, lastY, last.DesiredSize.Width, last.DesiredSize.Height);
    }

    /// <summary>Kenarları birer piksel içeri alınmış dikdörtgen: yalnız kenarı değen kutular çakışmış sayılmaz.</summary>
    private static Rect Shrink(Rect r) => new(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2));

    /// <summary>
    /// Menü kartı: başlık ("head"), resimli ad ("title", "pic"), satırlar ("rows": simge, yazı, sağda değer ya da değer
    /// resmi; "caps" satırları başlık yazısıyla) ya da tek metin. "label" kartı tek satırlık bir etikettir. Ölçüler 1080p'ye
    /// göredir, <paramref name="scale"/> ile küçültülebilir.
    /// </summary>
    private static Border Card(JsonElement card, double width, double W, double H, double scale, int port)
    {
        var unit = H / 1080;
        var title = (Num(card, "titleH") ?? 0.0267) * H * scale;
        var size = Math.Max(12, Math.Round((Num(card, "textH") ?? 0.0244) * H * 0.93 * scale));
        var heading = Math.Max(12, Math.Round(17.5 * unit * scale / 0.7));
        var color = new SolidColorBrush(Color.FromRgb(242, 242, 245));
        var lines = new StackPanel();
        var border = new Border
        {
            Background = Brush(Str(card, "bg"), Color.FromRgb(14, 16, 30), 0.95),
            Child = lines,
            IsHitTestVisible = false,
        };
        if (Bool(card, "label"))
        {
            border.MinWidth = width;
            border.Padding = new Thickness(20 * unit, 13 * unit, 20 * unit, 13 * unit);
            var text = Items(card, "rows").Select(row => Str(row, "text")).FirstOrDefault() ?? Str(card, "text") ?? "";
            lines.Children.Add(Text(text, size, color, FontWeights.Normal, BodyFont));
            return border;
        }

        border.Width = width;
        border.Padding = new Thickness(20 * unit, 12 * unit, 20 * unit, 16 * unit);
        if (Str(card, "border") is { } edge) border.BorderBrush = Brush(edge, Color.FromRgb(253, 135, 176));
        border.BorderThickness = new Thickness(0, Str(card, "border") == null ? 0 : Math.Max(2, Math.Round((Num(card, "borderH") ?? 0.0037) * H)), 0, 0);
        if (Str(card, "head") is { Length: > 0 } head)
        {
            var block = Text(head, heading, color, FontWeights.Bold, TitleFont);
            block.Margin = new Thickness(0, 4 * unit, 0, 8 * unit);
            lines.Children.Add(block);
        }
        if (Str(card, "title") is { Length: > 0 } name)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7 * unit * scale) };
            var side = Math.Round(48 * unit * scale);
            if (Str(card, "pic") is { } pic && Picture(pic, port) is { } image)
            {
                image.Width = image.Height = side;
                image.Stretch = Stretch.UniformToFill;
                image.Margin = new Thickness(0, 0, 10 * unit, 0);
                row.Children.Add(image);
            }
            var block = Text(name, Math.Round(title * 0.9 / 0.7), Brushes.White, FontWeights.Bold, TitleFont);
            block.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(block);
            lines.Children.Add(row);
        }

        var rows = Items(card, "rows").ToList();
        if (rows.Count == 0 && Str(card, "text") is { Length: > 0 } body)
            lines.Children.Add(Text(body, size, color, FontWeights.Normal, BodyFont, wrap: true));
        for (var i = 0; i < rows.Count; i++)
        {
            var data = rows[i];
            var caps = Bool(data, "caps");
            var line = new DockPanel { Margin = new Thickness(0, (caps ? 5 : 3) * unit, 0, (caps ? 5 : 3) * unit), LastChildFill = true };
            // Değerli iki başlık satırı arasına ince çizgi.
            if (i > 0 && caps && Bool(rows[i - 1], "caps") && (Str(data, "value") != null || Str(data, "valuePic") != null))
            {
                line.Margin = new Thickness(0, 5 * unit, 0, 5 * unit);
                lines.Children.Add(new Border
                {
                    Height = 1,
                    Background = new SolidColorBrush(Color.FromArgb(33, 255, 255, 255)),
                    Margin = new Thickness(0, 2 * unit, 0, 2 * unit),
                });
            }
            if (Str(data, "icon") is { } icon && Picture(icon, port) is { } image)
            {
                image.Height = Math.Round(Math.Min((Num(data, "iconH") ?? 0.027) * 1080, 34) * unit * scale);
                image.Margin = new Thickness(0, 0, 9 * unit, 0);
                image.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(image, Dock.Left);
                line.Children.Add(image);
            }
            if (Str(data, "value") is { Length: > 0 } value)
            {
                var block = Text(value, heading, Brush(Str(data, "valueFg"), Colors.White), FontWeights.Bold, TitleFont);
                block.Margin = new Thickness(heading * 0.8, 0, 0, 0);
                DockPanel.SetDock(block, Dock.Right);
                line.Children.Add(block);
            }
            else if (Str(data, "valuePic") is { } valuePic && Picture(valuePic, port) is { } picture)
            {
                picture.Height = Math.Round((Num(data, "valueH") ?? 0.02) * 1080 * unit * scale);
                DockPanel.SetDock(picture, Dock.Right);
                line.Children.Add(picture);
            }
            var label = caps
                ? Text(Str(data, "text") ?? "", heading, color, FontWeights.Bold, TitleFont)
                : Text(Str(data, "text") ?? "", size, color, FontWeights.Normal, BodyFont, wrap: true);
            label.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(label);
            lines.Children.Add(line);
        }
        return border;
    }

    private static TextBlock Text(string text, double size, Brush color, FontWeight weight, FontFamily? family, bool wrap = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = color,
        FontWeight = weight,
        FontFamily = family ?? BodyFont,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        IsHitTestVisible = false,
    };

    // Menü JSON'unu okuma yardımcıları: eksik ya da yanlış türdeki alan null (dizi için boş) sayılır.
    private static IEnumerable<JsonElement> Items(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : new List<JsonElement>();

    private static string? Str(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Num(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static bool Bool(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>[x, y, genişlik, yükseklik] (ekranın oranı); boyu sıfır ya da sayı olmayan değer null.</summary>
    private static Rect? Rect(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 4) return null;
        var n = value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN).ToArray();
        return n.Any(double.IsNaN) || n[2] <= 0 || n[3] <= 0 ? null : new Rect(n[0], n[1], n[2], n[3]);
    }

    private static Rect Scale(Rect r, double W, double H) => new(r.X * W, r.Y * H, r.Width * W, r.Height * H);

    /// <summary>CSS rengi ("#rrggbb" ya da "rgb(r, g, b)"); okunamazsa <paramref name="fallback"/>. Saydamlık <paramref name="alpha"/>.</summary>
    private static SolidColorBrush Brush(string? css, Color fallback, double alpha = 1)
    {
        var color = fallback;
        if (css is not null)
        {
            var rgb = Regex.Match(css, @"rgba?\((\d+),\s*(\d+),\s*(\d+)");
            if (css.StartsWith('#') && css.Length == 7 && int.TryParse(css[1..], NumberStyles.HexNumber, null, out var hex))
                color = Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
            else if (rgb.Success)
                color = Color.FromRgb(byte.Parse(rgb.Groups[1].Value), byte.Parse(rgb.Groups[2].Value), byte.Parse(rgb.Groups[3].Value));
        }
        color.A = (byte)Math.Round(255 * alpha);
        return new SolidColorBrush(color);
    }

    /// <summary>Menüdeki resim: "data:" adresi ya da altyazı sunucusundaki yol ("/..."); açılamazsa null.</summary>
    private static Image? Picture(string source, int port)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            if (source.StartsWith("data:", StringComparison.Ordinal) && source.IndexOf(',') is var comma and > 0)
                bitmap.StreamSource = new MemoryStream(Convert.FromBase64String(source[(comma + 1)..]));
            else if (source.StartsWith('/') && port > 0)
                bitmap.UriSource = new Uri($"http://127.0.0.1:{port}{source}");
            else
                return null;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            return new Image { Source = bitmap, IsHitTestVisible = false };
        }
        catch
        {
            return null;
        }
    }
}
