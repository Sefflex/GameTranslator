// SPDX-License-Identifier: AGPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GameTranslator.App.Services;
using GameTranslator.Core;
using GameTranslator.Shell;

namespace GameTranslator.App.Views;

/// <summary>
/// Oyun telefonunun (GTA 6'da mesajlar, kişiler, uygulamalar) bilgisayar ekranındaki yan paneli: telefondaki her parça
/// (başlık, bölüm, liste satırı, mesaj balonu) çevrilmiş metniyle telefonun yanında, aynı boyda bir telefon görünümünde
/// çizilir. PhoneColumn açıksa çerçevesiz, yarı saydam bir sütun olur.
/// </summary>
internal static class DesktopPhonePanel
{
    /// <summary>Baş harf rozetlerinin renkleri; aynı ad her zaman aynı rengi alır.</summary>
    private static readonly string[] InitialColors = ["#5b8def", "#e0794c", "#4caf7a", "#b06bd6", "#d6577a", "#3fa7b5", "#c9a227", "#7a86a0"];

    /// <summary>Liste başlığı olan bölüm adları (rozetsiz, soluk çizilir); diğer bölümler bir kişinin adıdır.</summary>
    private static readonly string[] ListHeaders = ["messages", "suggested", "contacts", "pinned", "recent", "mesajlar", "önerilen"];

    /// <summary>Paneli kurar. Yazı telefonun ekranına sığmazsa yazı boyu %10'ar küçültülerek yeniden dizilir.</summary>
    /// <param name="work">Altyazının yerleştiği alan (DIP); parça konumları bunun içinde orandır.</param>
    public static Border Build(PhonePanelView view, Rect work, SubtitleStyle? style)
    {
        var screen = view.Screen;
        var width = (screen.Right - screen.Left) * work.Width;
        var height = (screen.Bottom - screen.Top) * work.Height;
        var bezel = Math.Max(4, Math.Round(width * 0.035));
        var column = view.Column;
        var background = column ? Color.FromArgb(158, 12, 12, 16) : Parse(view.Background, Color.FromRgb(238, 238, 240));
        var foreground = column ? Color.FromRgb(245, 245, 247) : Parse(view.Foreground, Color.FromRgb(28, 28, 30));
        var fontSize = Math.Clamp(Math.Round(height * 0.042 * Math.Clamp(style?.RegionTextScale ?? 100, 70, 150) / 100.0), 11, 40);
        var family = style is not null ? InstalledFonts.Family(style.Font) : null;
        var canvas = new Canvas { Width = width, Height = height, ClipToBounds = true };
        var minFontSize = Math.Max(10, Math.Round(fontSize * 0.6));

        while (true)
        {
            canvas.Children.Clear();
            var badge = Math.Min(fontSize * 2.1, width * 0.12);
            // Parçalar telefondaki yerlerinde durur; çeviri uzunsa alttakiler aşağı itilir (üst üste binmez).
            var bottom = 0.0;
            foreach (var piece in view.Pieces)
            {
                if (string.IsNullOrWhiteSpace(piece.Text)) continue;
                var top = (piece.Box.Top - screen.Top) * work.Height;
                var left = (piece.Box.Left - screen.Left) / Math.Max(1e-6, screen.Right - screen.Left);
                UIElement element;
                switch (piece.Kind)
                {
                    case "title":
                    {
                        // Telefonda ortada duran başlık ortalanır, soldaki sola yaslanır.
                        var centered = left > 0.3;
                        element = Text(piece.Text, fontSize * 1.25, foreground, FontWeights.Bold, family,
                            centered ? TextAlignment.Center : TextAlignment.Left, centered ? width : width * 0.9);
                        Canvas.SetLeft(element, centered ? 0 : width * 0.05);
                        break;
                    }
                    case "section":
                    {
                        var header = ListHeaders.Contains(new string(piece.Text.ToLowerInvariant().Where(char.IsLetter).ToArray()));
                        var label = Text(piece.Text, fontSize, foreground, FontWeights.Bold, family, TextAlignment.Left, width * (header ? 0.9 : 0.77));
                        label.Opacity = header ? 0.75 : 1.0;
                        if (header)
                        {
                            element = label;
                            Canvas.SetLeft(element, width * 0.05);
                            break;
                        }
                        var row = new Canvas { Width = width, Height = badge };
                        var initial = Badge(piece.Text, badge);
                        Canvas.SetLeft(initial, width * 0.05);
                        Canvas.SetTop(initial, -fontSize * 0.4);
                        Canvas.SetLeft(label, width * 0.19);
                        row.Children.Add(initial);
                        row.Children.Add(label);
                        element = row;
                        Canvas.SetLeft(element, 0);
                        break;
                    }
                    case "label":
                    {
                        var label = Text(piece.Text, fontSize * 0.85, foreground, FontWeights.Normal, family, TextAlignment.Center, width);
                        label.Opacity = 0.6;
                        element = label;
                        Canvas.SetLeft(element, 0);
                        break;
                    }
                    case "listrow":
                    {
                        // Kişi listesindeki satır: rozet, kalın ad ve altında son mesaj.
                        var row = new Canvas { Width = width };
                        if (!string.IsNullOrEmpty(piece.Name))
                        {
                            var initial = Badge(piece.Name, badge);
                            Canvas.SetLeft(initial, width * 0.05);
                            row.Children.Add(initial);
                        }
                        var lines = new StackPanel { Width = width * 0.77 };
                        var name = Text(piece.Name ?? "", fontSize, foreground, FontWeights.Bold, family, TextAlignment.Left, width * 0.77);
                        name.TextTrimming = TextTrimming.CharacterEllipsis;
                        name.TextWrapping = TextWrapping.NoWrap;
                        var message = Text(piece.Text, fontSize, foreground, FontWeights.Normal, family, TextAlignment.Left, width * 0.77);
                        message.Opacity = 0.72;
                        lines.Children.Add(name);
                        lines.Children.Add(message);
                        Canvas.SetLeft(lines, width * 0.19);
                        row.Children.Add(lines);
                        lines.Measure(new Size(width * 0.77, double.PositiveInfinity));
                        row.Height = Math.Max(badge, lines.DesiredSize.Height);
                        element = row;
                        Canvas.SetLeft(element, 0);
                        break;
                    }
                    default:
                    {
                        // Mesaj balonu: giden sağa yaslanır; gelenin gönderen adı varsa solunda rozeti durur.
                        var avatar = fontSize * 1.8;
                        var outgoing = piece.Kind == "outgoing";
                        var bubble = new Border
                        {
                            Padding = new Thickness(fontSize * 0.6, fontSize * 0.35, fontSize * 0.6, fontSize * 0.35),
                            CornerRadius = new CornerRadius(fontSize * 0.8),
                            Background = new SolidColorBrush(Parse(piece.Background, Color.FromRgb(225, 225, 230))),
                            MaxWidth = width * 0.78,
                        };
                        var lines = new StackPanel();
                        var textColor = Parse(piece.Foreground, foreground);
                        if (!string.IsNullOrEmpty(piece.Name))
                            lines.Children.Add(Fit(Text(piece.Name, fontSize * 0.85, textColor, FontWeights.Bold, family, TextAlignment.Left, width * 0.72)));
                        lines.Children.Add(Fit(Text(piece.Text, fontSize, textColor, FontWeights.Normal, family, TextAlignment.Left, width * 0.72)));
                        bubble.Child = lines;
                        bubble.Measure(new Size(width * 0.78, double.PositiveInfinity));
                        if (outgoing)
                        {
                            element = bubble;
                            Canvas.SetLeft(element, Math.Max(0, width * 0.96 - bubble.DesiredSize.Width));
                        }
                        else if (!string.IsNullOrEmpty(piece.Name))
                        {
                            var row = new Canvas { Width = width };
                            var initial = Badge(piece.Name, avatar);
                            Canvas.SetLeft(initial, width * 0.04);
                            Canvas.SetLeft(bubble, width * 0.04 + avatar + fontSize * 0.4);
                            row.Children.Add(initial);
                            row.Children.Add(bubble);
                            row.Height = Math.Max(avatar, bubble.DesiredSize.Height);
                            element = row;
                            Canvas.SetLeft(element, 0);
                        }
                        else
                        {
                            element = bubble;
                            Canvas.SetLeft(element, width * 0.04);
                        }
                        break;
                    }
                }
                element.Measure(new Size(width, double.PositiveInfinity));
                var y = Math.Max(top, bottom);
                Canvas.SetTop(element, y);
                canvas.Children.Add(element);
                bottom = y + Math.Max(element.DesiredSize.Height, piece.Kind is "listrow" or "section" ? badge : 0) + fontSize * 0.35;
            }
            if (bottom <= height || fontSize <= minFontSize) break;
            fontSize = Math.Max(minFontSize, Math.Floor(fontSize * 0.9));
        }

        return new Border
        {
            Width = width + bezel * 2,
            Height = height + bezel * 2,
            Background = new SolidColorBrush(background),
            BorderBrush = column ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(14, 14, 18)),
            BorderThickness = new Thickness(bezel),
            CornerRadius = new CornerRadius(column ? width * 0.04 : width * 0.1),
            Child = canvas,
            IsHitTestVisible = false,
        };
    }

    /// <summary>Panelin yeri: telefon ekranın sağ yarısındaysa soluna, değilse sağına; üstü telefonun üstüyle hizalı.</summary>
    public static Point Position(PhonePanelView view, Rect work, double panelWidth)
    {
        var screen = view.Screen;
        var gap = work.Width * 0.012;
        var x = Math.Clamp(screen.Left + screen.Right > 1 ? screen.Left * work.Width - gap - panelWidth : screen.Right * work.Width + gap,
            2, Math.Max(2, work.Width - panelWidth - 2));
        var bezel = Math.Max(4, Math.Round((screen.Right - screen.Left) * work.Width * 0.035));
        return new Point(x, Math.Max(0, screen.Top * work.Height - bezel));
    }

    private static TextBlock Text(string text, double size, Color color, FontWeight weight, FontFamily? family, TextAlignment align, double width)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = new SolidColorBrush(color),
            FontWeight = weight,
            TextAlignment = align,
            TextWrapping = TextWrapping.Wrap,
            Width = width,
            FlowDirection = Languages.IsRtlText(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        if (family is not null) block.FontFamily = family;
        return block;
    }

    /// <summary>Sabit genişlik yerine en çok genişlik: balon kısa metinde dar kalır.</summary>
    private static TextBlock Fit(TextBlock block)
    {
        block.MaxWidth = block.Width;
        block.Width = double.NaN;
        return block;
    }

    /// <summary>Adın baş harfini gösteren yuvarlak rozet.</summary>
    internal static Border Badge(string name, double side)
    {
        var letters = new string(name.SkipWhile(c => !char.IsLetterOrDigit(c)).ToArray());
        var hash = 0;
        foreach (var c in letters) hash = (hash * 31 + c) % 9973;
        return new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(side / 2),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(InitialColors[hash % InitialColors.Length])),
            Child = new TextBlock
            {
                Text = letters.Length > 0 ? char.ToUpperInvariant(letters[0]).ToString() : "",
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = side * 0.48,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    /// <summary>"rgb(r, g, b)" biçimindeki rengi okur; okunamazsa verilen renk.</summary>
    private static Color Parse(string? rgb, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(rgb)) return fallback;
        var parts = rgb.Replace("rgb(", "").Replace(")", "").Split(',');
        if (parts.Length != 3 || !byte.TryParse(parts[0].Trim(), out var r) || !byte.TryParse(parts[1].Trim(), out var g) || !byte.TryParse(parts[2].Trim(), out var b))
            return fallback;
        return Color.FromRgb(r, g, b);
    }
}
