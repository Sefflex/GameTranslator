// SPDX-License-Identifier: AGPL-3.0-only

using System.Runtime.InteropServices.WindowsRuntime;
using GameTranslator.Core;
using GameTranslator.RemotePlay;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace GameTranslator.App.Services;

/// <summary>Bilgisayarın gördüğü bir video yakalama aygıtı (yakalama kartı, web kamerası).</summary>
public sealed record CaptureDevice(string Id, string Name)
{
    /// <summary>Yakalama kartı olduğu adından belli olanlar (Elgato, AVerMedia vb.) önce seçilir.</summary>
    public bool LooksLikeCaptureCard =>
        CardWords.Any(word => Name.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] CardWords =
        ["Elgato", "Game Capture", "HD60", "4K60", "4K X", "4K S", "Cam Link", "AVerMedia", "Live Gamer", "Capture",
         "HDMI", "USB Video", "UVC", "Razer Ripsaw", "Magewell", "EVGA XR1", "Genki ShadowCast"];
}

/// <summary>
/// Yakalama kartını (Elgato HD60 S+/X, 4K X, Cam Link, AVerMedia ...) Windows'un kamera arayüzüyle (Media Foundation)
/// doğrudan okuyan IStreamSession. Kart Windows'a kamera gibi görünür; OBS ya da kartın kendi uygulaması gerekmez.
/// Kareler BGRA olarak saniyede en çok 15 kez verilir. Aygıt çıkarılır ya da başka uygulama alırsa 3 saniyede bir
/// yeniden denenir. PS5'te HDCP açıkken kart siyah görüntü verir; bu durum günlüğe bir kez yazılır.
/// </summary>
public sealed class CaptureDeviceStreamSession : IStreamSession
{
    public event Action<Frame>? FrameReceived;
    public event Action<SessionState>? StateChanged;
#pragma warning disable CS0067
    public event Action<RegisteredConsole>? ConsoleMoved;
#pragma warning restore CS0067

    /// <summary>Ayarlarda aygıtı gösteren önek: "device:Elgato HD60 X".</summary>
    public const string Prefix = "device:";

    private readonly string? wantedName;
    private CancellationTokenSource? cts;
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private bool running, streaming;
    private long lastFrameAt, darkSince;
    private bool darkReported;

    /// <param name="wantedName">Aygıtın adı; null ise yakalama kartına benzeyen ilk aygıt, o da yoksa ilk aygıt.</param>
    public CaptureDeviceStreamSession(string? wantedName) => this.wantedName = string.IsNullOrWhiteSpace(wantedName) ? null : wantedName;

    /// <summary>Renkli görüntü veren aygıtlar (yakalama kartları önce).</summary>
    public static async Task<IReadOnlyList<CaptureDevice>> ListAsync()
    {
        try
        {
            var groups = await MediaFrameSourceGroup.FindAllAsync();
            return groups
                .Where(g => g.SourceInfos.Any(IsColorVideo))
                .Select(g => new CaptureDevice(g.Id, g.DisplayName))
                .OrderByDescending(d => d.LooksLikeCaptureCard)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Arayüz iş parçacığından da güvenle çağrılabilen eşzamanlı liste.</summary>
    public static IReadOnlyList<CaptureDevice> List() => Task.Run(ListAsync).GetAwaiter().GetResult();

    private static bool IsColorVideo(MediaFrameSourceInfo info) =>
        info.SourceKind == MediaFrameSourceKind.Color &&
        info.MediaStreamType is MediaStreamType.VideoRecord or MediaStreamType.VideoPreview;

    public void Start()
    {
        if (running) return;
        running = true;
        streaming = false;
        cts = new CancellationTokenSource();
        StateChanged?.Invoke(SessionState.Connecting);
        var token = cts.Token;
        _ = Task.Run(() => RunAsync(token));
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (running && !token.IsCancellationRequested)
        {
            try
            {
                await OpenAsync();
                return;   // açıldı; kareler FrameArrived'dan gelir, aygıt düşerse OnFailed yeniden başlatır
            }
            catch (Exception error)
            {
                await CloseAsync();
                SubtitleLog.Write($"yakalama kartı açılamadı: {error.Message}");
                StateChanged?.Invoke(SessionState.Disconnected(DisconnectKind.NotFound, error.Message));
            }
            try { await Task.Delay(3000, token); } catch (OperationCanceledException) { return; }
            if (running) StateChanged?.Invoke(SessionState.Connecting);
        }
    }

    private async Task OpenAsync()
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync();
        var usable = groups.Where(g => g.SourceInfos.Any(IsColorVideo)).ToList();
        var group = (wantedName is null ? null : usable.FirstOrDefault(g => string.Equals(g.DisplayName, wantedName, StringComparison.OrdinalIgnoreCase)))
                    ?? (wantedName is null ? usable.FirstOrDefault(g => new CaptureDevice(g.Id, g.DisplayName).LooksLikeCaptureCard) ?? usable.FirstOrDefault() : null)
                    ?? throw new InvalidOperationException(Localizer.Current["No capture card was found. Check the USB cable and close other apps using the card."]);

        // Önce tam denetimle (görüntü boyutu seçilebilsin); kartı başka uygulama tutuyorsa yalnız okuma izniyle.
        capture = new MediaCapture();
        var exclusive = true;
        try
        {
            await capture.InitializeAsync(Settings(group, MediaCaptureSharingMode.ExclusiveControl));
        }
        catch
        {
            capture.Dispose();
            capture = new MediaCapture();
            exclusive = false;
            await capture.InitializeAsync(Settings(group, MediaCaptureSharingMode.SharedReadOnly));
        }
        capture.Failed += OnFailed;

        var source = capture.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color && s.Info.MediaStreamType == MediaStreamType.VideoRecord)
                     ?? capture.FrameSources.Values.First(s => IsColorVideo(s.Info));
        if (exclusive && Best(source.SupportedFormats) is { } format)
        {
            try { await source.SetFormatAsync(format); } catch { }
        }

        reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        reader.FrameArrived += OnFrameArrived;
        var status = await reader.StartAsync();
        if (status != MediaFrameReaderStartStatus.Success)
            throw new InvalidOperationException(Localizer.Current.Format("The capture card did not start (%@). Close other apps using the card (OBS, the card's own app) and try again.", status.ToString()));

        var size = source.CurrentFormat?.VideoFormat;
        SubtitleLog.Write($"yakalama kartı açıldı: \"{group.DisplayName}\" {size?.Width}x{size?.Height}" + (exclusive ? "" : " (paylaşımlı; başka uygulama da kullanıyor)"));
    }

    private static MediaCaptureInitializationSettings Settings(MediaFrameSourceGroup group, MediaCaptureSharingMode mode) => new()
    {
        SourceGroup = group,
        SharingMode = mode,
        MemoryPreference = MediaCaptureMemoryPreference.Cpu,
        StreamingCaptureMode = StreamingCaptureMode.Video,
    };

    /// <summary>1080p yeterli (altyazı okumak için); 4K kartlarda işlemciyi yormamak için en çok 1920 genişlik, en yüksek kare hızı.</summary>
    private static MediaFrameFormat? Best(IReadOnlyList<MediaFrameFormat> formats) => formats
        .Where(f => f.VideoFormat.Width <= 1920 && f.VideoFormat.Height <= 1080)
        .OrderByDescending(f => f.VideoFormat.Width * f.VideoFormat.Height)
        .ThenByDescending(f => f.FrameRate.Denominator == 0 ? 0 : (double)f.FrameRate.Numerator / f.FrameRate.Denominator)
        .FirstOrDefault();

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            // Motor saniyede en çok 15 kare ister
            var now = Environment.TickCount64;
            if (now - lastFrameAt < 66) return;
            using var reference = sender.TryAcquireLatestFrame();
            var bitmap = reference?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null) return;
            lastFrameAt = now;

            using var bgra = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8
                ? SoftwareBitmap.Copy(bitmap)
                : SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            var pixels = new byte[width * height * 4];
            bgra.CopyToBuffer(pixels.AsBuffer());
            var frame = new Frame(pixels, width, height, width * 4);

            if (!streaming)
            {
                streaming = true;
                StateChanged?.Invoke(SessionState.Streaming);
            }
            WatchForBlack(frame, now);
            FrameReceived?.Invoke(frame);
        }
        catch { }
    }

    /// <summary>Görüntü 5 saniye boyunca simsiyahsa büyük olasılıkla PS5'te HDCP açıktır; günlüğe bir kez yazılır.</summary>
    private void WatchForBlack(Frame frame, long now)
    {
        if (darkReported) return;
        long sum = 0;
        var samples = 0;
        for (var y = frame.Height / 8; y < frame.Height; y += Math.Max(1, frame.Height / 8))
            for (var x = frame.Width / 8; x < frame.Width; x += Math.Max(1, frame.Width / 8))
            {
                var i = y * frame.Stride + x * 4;
                sum += frame.Pixels[i] + frame.Pixels[i + 1] + frame.Pixels[i + 2];
                samples++;
            }
        var dark = samples > 0 && sum / (samples * 3) < 4;
        if (!dark) { darkSince = 0; return; }
        if (darkSince == 0) { darkSince = now; return; }
        if (now - darkSince < 5000) return;
        darkReported = true;
        SubtitleLog.Write("yakalama kartı: görüntü 5 saniyedir siyah. PS5'te Ayarlar › Sistem › HDMI › HDCP'yi Etkinleştir kapalı olmalı; konsol açık ve kart bağlı mı?");
    }

    private void OnFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
    {
        SubtitleLog.Write($"yakalama kartı koptu: {args.Message}");
        if (!running) return;
        _ = Task.Run(async () =>
        {
            await CloseAsync();
            streaming = false;
            StateChanged?.Invoke(SessionState.Disconnected(DisconnectKind.Network, args.Message));
            if (running && cts is { } source) await RunAsync(source.Token);
        });
    }

    private async Task CloseAsync()
    {
        var oldReader = reader;
        var oldCapture = capture;
        reader = null;
        capture = null;
        try
        {
            if (oldReader is not null)
            {
                oldReader.FrameArrived -= OnFrameArrived;
                await oldReader.StopAsync();
                oldReader.Dispose();
            }
        }
        catch { }
        try
        {
            if (oldCapture is not null)
            {
                oldCapture.Failed -= OnFailed;
                oldCapture.Dispose();
            }
        }
        catch { }
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        cts?.Cancel();
        _ = Task.Run(CloseAsync);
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
}
