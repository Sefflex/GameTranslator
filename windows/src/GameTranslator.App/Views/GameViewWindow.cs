// SPDX-License-Identifier: AGPL-3.0-only

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameTranslator.Core;
using GameTranslator.Shell;

namespace GameTranslator.App.Views;

/// <summary>
/// Okunan oyun görüntüsünü (AppController.LastFrame) bilgisayarda ayrı bir pencerede gösterir (Capiche bağlantısıyla
/// açılır). Tek kopya açılır; kareler saniyede en çok ~30 kez çizilir.
/// </summary>
public sealed class GameViewWindow : Window
{
    private static GameViewWindow? _open;

    private readonly AppController controller;
    private readonly Image image = new() { Stretch = Stretch.Uniform };
    private WriteableBitmap? bitmap;
    private long lastDraw;

    private GameViewWindow(AppController controller)
    {
        this.controller = controller;
        Title = "GameTranslator – " + Localizer.Current["Game window"];
        Width = 1280;
        Height = 720;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // Görüntü gelene kadar altta görünen ipucu.
        var hint = new TextBlock
        {
            Text = Localizer.Current["Start the translation to see the game here."],
            Foreground = Brushes.Gray,
            FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Content = new Grid { Children = { hint, image } };
        controller.PropertyChanged += OnChanged;
        Closed += (_, _) =>
        {
            controller.PropertyChanged -= OnChanged;
            _open = null;
        };
        if (controller.LastFrame is { } frame) Draw(frame);
    }

    /// <summary>Pencereyi açar; zaten açıksa öne getirir.</summary>
    public static void Open(AppController controller)
    {
        if (_open is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        _open = new GameViewWindow(controller);
        _open.Show();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppController.LastFrame) || controller.LastFrame is not { } frame) return;
        var now = Environment.TickCount64;
        if (now - lastDraw < 33) return;
        lastDraw = now;
        Draw(frame);
    }

    private void Draw(GameTranslator.Core.Frame frame)
    {
        if (bitmap is null || bitmap.PixelWidth != frame.Width || bitmap.PixelHeight != frame.Height)
        {
            bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
            image.Source = bitmap;
        }
        bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Stride, 0);
    }
}
