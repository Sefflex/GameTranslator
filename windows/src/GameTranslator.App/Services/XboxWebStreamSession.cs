// SPDX-License-Identifier: AGPL-3.0-only

using System.Windows;
using GameTranslator.App.Views;
using GameTranslator.Core;
using GameTranslator.RemotePlay;

namespace GameTranslator.App.Services;

/// <summary>
/// Xbox görüntüsünü uygulamanın kendi Xbox penceresinden (<see cref="XboxStreamWindow"/>) alan oturum: çeviri başlayınca
/// pencere arka planda açılır, son akışa gider; kareler pencerenin iç alanından alınır. Çeviri durunca pencere kapanır
/// (akış biter, konsol serbest kalır); kullanıcı pencerede kendisi oynuyorsa (pencere önde) açık bırakılır.
/// </summary>
public sealed class XboxWebStreamSession : IStreamSession
{
    public event Action<Frame>? FrameReceived;
    public event Action<SessionState>? StateChanged;
#pragma warning disable CS0067
    public event Action<RegisteredConsole>? ConsoleMoved;
#pragma warning restore CS0067
    /// <summary>Sayfa başlığı değişti (oyun adı buradan okunur); pencere yoksa null.</summary>
    public event Action<string?>? SourceTitleChanged;

    private CancellationTokenSource? cts;
    private bool running;
    private bool openedByUs;

    public void Start()
    {
        if (running) return;
        running = true;
        cts = new CancellationTokenSource();
        StateChanged?.Invoke(SessionState.Connecting);
        XboxStreamWindow.KeepAlive = () => running;
        OnUi(() =>
        {
            openedByUs = !XboxStreamWindow.IsOpen;
            XboxStreamWindow.OpenForTranslation();
        });
        var token = cts.Token;
        _ = Task.Run(() => LoopAsync(token));
    }

    private async Task LoopAsync(CancellationToken token)
    {
        var streaming = false;
        string? lastTitle = null;
        var reported = false;
        long titleAt = 0;
        while (running && !token.IsCancellationRequested)
        {
            try
            {
                var handle = XboxStreamWindow.Handle;
                // Yalnız oyun görüntüsü oynarken okunur: giriş ya da konsol seçimi sayfasının yazıları altyazı sanılmasın
                var frame = handle == IntPtr.Zero || !XboxStreamWindow.Streaming ? null : Crop(WindowCaptureService.CaptureClient(handle), XboxStreamWindow.VideoArea);
                if (frame is not null)
                {
                    if (!streaming)
                    {
                        streaming = true;
                        StateChanged?.Invoke(SessionState.Streaming);
                    }
                    FrameReceived?.Invoke(frame);
                }

                var now = Environment.TickCount64;
                if (now - titleAt > 1000)
                {
                    titleAt = now;
                    var title = XboxStreamWindow.Streaming ? XboxStreamWindow.PageTitle : null;
                    if (!reported || title != lastTitle)
                    {
                        reported = true;
                        lastTitle = title;
                        try { SourceTitleChanged?.Invoke(title); } catch { }
                    }
                }
            }
            catch { }

            try { await Task.Delay(33, token); }   // ~30 kare/sn; okuma hattı zaten en çok 15 kare kullanır
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// Kareyi oynayan videonun alanına kırpar (sayfanın kenar boşlukları ve düğmeleri okunmasın; altyazı bölgesi oyun
    /// görüntüsüne göre hesaplanır). Alan bilinmiyorsa ya da kareye sığmıyorsa kare olduğu gibi döner.
    /// </summary>
    internal static Frame? Crop(Frame? frame, Int32Rect? area)
    {
        if (frame is null || area is not { } a) return frame;
        int x = Math.Clamp(a.X, 0, frame.Width), y = Math.Clamp(a.Y, 0, frame.Height);
        int width = Math.Min(a.Width, frame.Width - x), height = Math.Min(a.Height, frame.Height - y);
        if (width < 200 || height < 120 || (width == frame.Width && height == frame.Height)) return frame;
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            Buffer.BlockCopy(frame.Pixels, ((y + row) * frame.Width + x) * 4, pixels, row * width * 4, width * 4);
        return new Frame(pixels, width, height, width * 4);
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        cts?.Cancel();
        // Pencereyi biz açtıysak ve hâlâ arka plandaysa kapat; kullanıcı öne aldıysa (orada oynuyor) bırak
        OnUi(() => { if (openedByUs && XboxStreamWindow.InBackground) XboxStreamWindow.CloseStream(); });
        StateChanged?.Invoke(SessionState.Disconnected(DisconnectKind.Stopped));
    }

    public void ReconnectNow()
    {
        if (!running) return;
        Stop();
        Start();
    }

    public void Dispose()
    {
        Stop();
        cts?.Dispose();
    }

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
