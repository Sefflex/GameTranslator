// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using GameTranslator.Core;
using TextBox = GameTranslator.Core.TextBox;

namespace GameTranslator.App.Views;

/// <summary>
/// Bilgisayar ekranında sürekli okunan ek alanların (görev yazısı, ipucu kutusu, telefon mesajı) çevirisi: oyunun
/// bulunduğu ekranın tamamını kaplayan şeffaf, tıklama geçiren pencere. Her çeviri oyundaki İngilizce yazının üstünü
/// örter; altyazının yazı tipi ve rengiyle yazılır, tuşlar simge, renkli sözcükler oyundaki renkte (TV ve OBS ile aynı).
/// Altyazı penceresi gibi ekran kaydından gizlenir (yayına OBS kaplaması gider). Bilgisayarda altyazı açıkken görünür.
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
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
    }

    /// <summary>Ek alanın çevirisi; <paramref name="text"/> boşsa o alanın kutusu kalkar.</summary>
    public static void Show(string id, string text, TextBox? box, double? lineHeight, SubtitleStyle? style)
    {
        if (Application.Current == null) return;
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!DesktopSubtitleOverlay.IsOverlayEnabled || string.IsNullOrWhiteSpace(text) || box is null)
            {
                _instance?.Remove(id);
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
            if (_instance is not { } window) return;
            window._canvas.Children.Clear();
            window._boxes.Clear();
            window.Hide();
        });
    }

    private void Remove(string id)
    {
        if (!_boxes.Remove(id, out var border)) return;
        _canvas.Children.Remove(border);
        if (_boxes.Count == 0) Hide();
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
            _boxes[id] = border;
            _canvas.Children.Add(border);
        }
        var block = (TextBlock)border.Child;
        // Ek alan görünümü (Okuma Alanı ayarları): zemin koyuluğu, yazı rengi, yazı boyu.
        var alpha = (byte)Math.Round(Math.Clamp(style?.RegionBackground ?? 100, 0, 100) * 255 / 100.0);
        border.Background = new SolidColorBrush(Color.FromArgb(alpha, 28, 28, 32));
        var colorHex = (style?.RegionTextColor ?? style?.TextColor ?? SubtitleTextColor.White).Hex();
        block.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
        block.Effect = alpha < 180 ? new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, ShadowDepth = 0, BlurRadius = 6, Opacity = 1 } : null;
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
        double width, x;
        if (single)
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
        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, top * work.Height);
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
}
