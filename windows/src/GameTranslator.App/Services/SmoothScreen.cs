// SPDX-License-Identifier: AGPL-3.0-only

using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using GameTranslator.App.Views;
using GameTranslator.Core;
using GameTranslator.Shell;
using Windows.Devices.Enumeration;

namespace GameTranslator.App.Services;

/// <summary>
/// Akıcı ekran: yakalama kartından gelen konsol görüntüsünü bilgisayar ekranında tam ekran ve ara kare üretimiyle
/// (NVIDIA kare üretimi ya da AMD FRC) daha akıcı gösterir. İşi yerel kitaplık (gametranslator_smooth.dll)
/// yapar; burada açılıp kapatılır, olayları ve kareleri alınır. Akıcı ekran açıkken yakalama kartını o tutar; çeviri
/// okuması kareleri ondan alır (FrameTap, CaptureDeviceStreamSession).
/// </summary>
public static class SmoothScreen
{
    public const string LibraryName = "gametranslator_smooth.dll";

    // Yerel kitaplığın olay türleri (gts_open'a verilen OnEvent).
    private const int EventClosed = 1, EventError = 2, EventLog = 3, EventStarted = 4, EventVideoRect = 5;

    /// <summary>gts_probe / gts_open dönüş kodları.</summary>
    public const int Ok = 0, ErrNoNvidia = 1, ErrOldGpu = 2, ErrRuntime = 3, ErrDevice = 4, ErrGpu = 5, ErrVfg = 6;

    /// <summary>Kare üretimi yapan arka uç.</summary>
    public const int Nvidia = 0, Amd = 1;

    /// <summary>gts_open'a verilen ayarlar; yerel kitaplıktaki yapıyla alan alan aynı olmalı.</summary>
    private struct Desc
    {
        public nint DeviceName, AudioDevice, RuntimeDir;
        public int MonitorLeft, MonitorTop, MonitorWidth, MonitorHeight;
        public int Quality, AudioOffsetMs;
        public uint Flags;
        public nint OnEvent, OnFrame, User;
        public int Backend;
    }

    /// <summary>Akıcı ekranın anlık ölçümleri (gts_stats); arayüzdeki bilgi satırında gösterilir.</summary>
    public struct Stats
    {
        public ulong FramesIn, Distinct, Duplicates, Generated, Presented, Late;
        public double InputFps, DistinctFps, OutputFps, RefreshHz, VfgMs, DelayMs, AudioDelayMs;
        public int Width, Height, FgActive, Reserved, OutWidth, OutHeight, Upscaler;
        public double UpscaleMs;
    }

    private static nint library;
    private static unsafe delegate* unmanaged[Cdecl]<int, char*, char*, int, int> probe;
    private static unsafe delegate* unmanaged[Cdecl]<Desc*, nint*, char*, int, int> open;
    private static unsafe delegate* unmanaged[Cdecl]<nint, Stats*, void> getStats;
    private static unsafe delegate* unmanaged[Cdecl]<nint, int, void> setAudioOffset;
    private static unsafe delegate* unmanaged[Cdecl]<nint, void> close;
    private static nint session;
    private static bool ownsCard;
    private static readonly object gate = new();

    public static bool IsRunning => session != 0;

    /// <summary>Yakalama kartını akıcı ekran tutuyor: okuma oturumu kartı açmaz, kareleri FrameTap'ten alır.</summary>
    public static bool OwnsCard => ownsCard;

    /// <summary>Akıcı ekran kapanınca altyazının döneceği hedef (ayarlardaki görüntü kaynağı).</summary>
    public static Func<string?>? OverlayTarget { get; set; }

    public static int Backend { get; private set; }

    /// <summary>Akıcı ekranın açtığı yakalama kartı (null: otomatik seçilen).</summary>
    public static string? DeviceName { get; private set; }

    public static event Action<bool>? CardOwnershipChanged;

    /// <summary>Akıcı ekranın kartta okuduğu her kare (BGRA); çeviri okuması için.</summary>
    public static event Action<GameTranslator.Core.Frame>? FrameTap;

    public static event Action<bool>? RunningChanged;

    /// <summary>Akıcı ekran kendiliğinden kapandı (Esc ya da hata); hata yoksa null.</summary>
    public static event Action<string?>? Stopped;

    private static void SetOwnsCard(bool value)
    {
        if (ownsCard == value) return;
        ownsCard = value;
        SubtitleLog.Write(value ? "akıcı ekran: kart akıcı ekrana geçti" : "akıcı ekran: kart okuma oturumuna döndü");
        CardOwnershipChanged?.Invoke(value);
    }

    private static unsafe bool Load(out string error)
    {
        error = "";
        if (library != 0) return true;
        try
        {
            library = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, LibraryName));
            probe = (delegate* unmanaged[Cdecl]<int, char*, char*, int, int>)NativeLibrary.GetExport(library, "gts_probe");
            open = (delegate* unmanaged[Cdecl]<Desc*, nint*, char*, int, int>)NativeLibrary.GetExport(library, "gts_open");
            getStats = (delegate* unmanaged[Cdecl]<nint, Stats*, void>)NativeLibrary.GetExport(library, "gts_stats");
            setAudioOffset = (delegate* unmanaged[Cdecl]<nint, int, void>)NativeLibrary.GetExport(library, "gts_set_audio_offset");
            close = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "gts_close");
            return true;
        }
        catch (Exception ex)
        {
            library = 0;
            error = ex.Message;
            SubtitleLog.Write($"akıcı ekran: {LibraryName} yüklenemedi: {ex.Message}");
            return false;
        }
    }

    /// <summary>Bu bilgisayarda akıcı ekranın verilen arka uçla çalışıp çalışamayacağı (ekran kartı, sürücü, NVIDIA
    /// bileşeni). Kod Ok değilse ileti nedenini anlatır.</summary>
    public static unsafe (int Code, string Message) Probe(int backend)
    {
        if (!Load(out var error)) return (ErrGpu, error);
        var message = stackalloc char[512];
        fixed (char* runtime = backend == Nvidia && NvidiaRuntime.IsInstalled ? NvidiaRuntime.Folder : null)
            return (probe(backend, runtime, message, 512), new string(message));
    }

    /// <summary>Ses girişleri (yakalama kartının sesi buradan alınır).</summary>
    public static async Task<IReadOnlyList<(string Id, string Name)>> AudioInputsAsync()
    {
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
            return devices.Where(d => d.IsEnabled).Select(d => (d.Id, d.Name)).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Akıcı ekranı açar. Kart açılmadan önce okuma oturumu kartı bırakır (SetOwnsCard). Hata yoksa null,
    /// varsa kullanıcıya gösterilecek ileti döner.</summary>
    public static async Task<string?> StartAsync(UserSettings settings, int backend)
    {
        if (IsRunning) return null;
        if (!Load(out var error)) return error;
        if (backend == Nvidia && !NvidiaRuntime.IsInstalled) return Localizer.Current["Download the NVIDIA component first."];

        var smooth = (settings.SmoothScreen ?? new SmoothScreenSettings()).Normalized();
        var device = SmoothScreenPlan.DeviceFor(smooth, settings);
        var audio = smooth.AudioDevice;
        if (audio is null)
        {
            // Ses girişi seçilmemişse kartın adına benzeyen giriş (ör. "Digital Audio Interface (HD60 X)") seçilir.
            var inputs = await AudioInputsAsync();
            audio = SmoothScreenPlan.MatchAudio(device ?? CaptureDeviceStreamSession.List().FirstOrDefault(d => d.LooksLikeCaptureCard)?.Name, inputs);
            SubtitleLog.Write("akıcı ekran: ses aygıtı otomatik: " + (audio is null ? "bulunamadı" : inputs.First(i => i.Id == audio).Name));
        }
        else if (audio == SmoothScreenSettings.NoAudio)
        {
            audio = null;
        }
        var monitors = WindowCaptureService.GetDisplayMonitors();
        var monitor = monitors.FirstOrDefault(m => m.Index == smooth.Monitor) ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();

        SetOwnsCard(true);
        var runtime = NvidiaRuntime.Folder;
        var (handle, code, message) = await Task.Run(() => OpenNative(device, audio, runtime, monitor, smooth, backend));
        if (code != Ok || handle == 0)
        {
            SetOwnsCard(false);
            SubtitleLog.Write($"akıcı ekran açılamadı ({code}): {message}");
            return Describe(code, message, backend);
        }
        lock (gate) session = handle;
        DeviceName = device;
        Backend = backend;
        SubtitleLog.Write($"akıcı ekran açıldı ({(backend == Amd ? "AMD FRC" : "NVIDIA")}): kart {device ?? "otomatik"}, ekran {monitor?.Index}, kalite {smooth.Quality}, ses {(audio is null ? "yok" : "var")}");
        RunningChanged?.Invoke(true);
        return null;
    }

    private static unsafe (nint Handle, int Code, string Message) OpenNative(string? device, string? audio, string runtime,
        WindowCaptureService.DisplayMonitorInfo? monitor, SmoothScreenSettings smooth, int backend)
    {
        // Flags: 4 = GT_SMOOTH_MARK=1 ortam değişkeniyle açılan sınama işareti, 16 = görüntü büyütme kapalı.
        const uint Mark = 4, NoUpscale = 16;
        var error = new char[512];
        nint handle = 0;
        int code;
        fixed (char* deviceName = device, audioDevice = audio, runtimeDir = runtime, errorText = error)
        {
            var desc = new Desc
            {
                DeviceName = (nint)deviceName,
                AudioDevice = (nint)audioDevice,
                RuntimeDir = (nint)runtimeDir,
                MonitorLeft = monitor?.Left ?? 0,
                MonitorTop = monitor?.Top ?? 0,
                MonitorWidth = monitor?.Width ?? 1920,
                MonitorHeight = monitor?.Height ?? 1080,
                Quality = smooth.Quality,
                AudioOffsetMs = smooth.AudioOffsetMs,
                Flags = (Environment.GetEnvironmentVariable("GT_SMOOTH_MARK") == "1" ? Mark : 0) | (smooth.NoUpscale ? NoUpscale : 0),
                OnEvent = (nint)(delegate* unmanaged[Cdecl]<nint, int, char*, void>)&OnEvent,
                OnFrame = (nint)(delegate* unmanaged[Cdecl]<nint, void*, int, int, int, void>)&OnFrame,
                Backend = backend,
            };
            code = open(&desc, &handle, errorText, error.Length);
        }
        return (handle, code, new string(error).TrimEnd('\0'));
    }

    /// <summary>Hata kodunun kullanıcıya gösterilecek açıklaması; AMD arka ucunda bazı kodların anlamı farklıdır.</summary>
    public static string Describe(int code, string message, int backend) => (code, backend) switch
    {
        (ErrNoNvidia, Amd) => Localizer.Current["No AMD graphics card was found."],
        (ErrRuntime, Amd) => Localizer.Current["The AMD driver's video component (AMF) is missing or too old. Install AMD Software: Adrenalin 24.6.1 or newer."],
        (ErrOldGpu, Amd) => $"{Localizer.Current["This AMD graphics card does not support AMD frame generation (AMF FRC)."]} ({message})",
        (ErrVfg, Amd) => $"{Localizer.Current["AMD frame generation could not start."]} ({message})",
        _ => DescribeCommon(code, message),
    };

    private static string DescribeCommon(int code, string message) => code switch
    {
        ErrNoNvidia => Localizer.Current["No NVIDIA graphics card was found."],
        ErrOldGpu => Localizer.Current["NVIDIA frame generation needs an RTX 40 or RTX 50 series card."],
        ErrRuntime => Localizer.Current["The NVIDIA component is missing or damaged. Download it again."],
        ErrDevice => $"{Localizer.Current["The capture card could not be opened. Check the USB cable and close other apps using the card (OBS, the card's own app)."]} ({message})",
        _ => $"{Localizer.Current["Smooth Screen could not start."]} ({message})",
    };

    /// <summary>Akıcı ekranı kapatır, kartı okuma oturumuna geri verir ve altyazıyı ayarlardaki hedefe döndürür.</summary>
    public static unsafe void Stop(string? reason = null)
    {
        nint handle;
        lock (gate)
        {
            handle = session;
            session = 0;
        }
        if (handle == 0) return;
        close(handle);
        DeviceName = null;
        SetOwnsCard(false);
        DesktopSubtitleOverlay.ApplyTarget(OverlayTarget?.Invoke());
        SubtitleLog.Write("akıcı ekran kapandı" + (reason is null ? "" : $": {reason}"));
        RunningChanged?.Invoke(false);
    }

    public static unsafe Stats? CurrentStats()
    {
        lock (gate)
        {
            if (session == 0) return null;
            Stats stats = default;
            getStats(session, &stats);
            return stats;
        }
    }

    /// <summary>Sesin görüntüye göre gecikmesi (ms); akıcı ekran açıkken değiştirilebilir.</summary>
    public static unsafe void SetAudioOffset(int milliseconds)
    {
        lock (gate)
        {
            if (session != 0) setAudioOffset(session, milliseconds);
        }
    }

    /// <summary>Yerel kitaplığın olayları (kendi iş parçacığından gelir; arayüz işleri Dispatcher'a aktarılır).</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnEvent(nint user, int kind, char* text)
    {
        var message = text == null ? "" : new string(text);
        switch (kind)
        {
            case EventLog:
                SubtitleLog.Write(message);
                break;
            case EventStarted:
                SubtitleLog.Write($"akıcı ekran: görüntü geldi ({message})");
                break;
            case EventVideoRect:
                Dispatch(() => PlaceOverlay(message));
                break;
            case EventClosed:
                Dispatch(() =>
                {
                    SubtitleLog.Write("akıcı ekran: kullanıcı kapattı (Esc)");
                    Stop();
                    Stopped?.Invoke(null);
                });
                break;
            case EventError:
                Dispatch(() =>
                {
                    Stop(message);
                    Stopped?.Invoke(message);
                });
                break;
        }
    }

    /// <summary>Kartta okunan kare: dinleyen varsa kopyalanıp FrameTap'e verilir (yerel bellek çağrı bitince geçersizdir).</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void OnFrame(nint user, void* bgra, int width, int height, int stride)
    {
        try
        {
            if (FrameTap is not { } tap) return;
            var pixels = new byte[stride * height];
            new ReadOnlySpan<byte>(bgra, pixels.Length).CopyTo(pixels);
            tap(new GameTranslator.Core.Frame(pixels, width, height, stride));
        }
        catch { }
    }

    private static void Dispatch(Action action)
    {
        try { Application.Current?.Dispatcher.BeginInvoke(action); } catch { }
    }

    /// <summary>Videonun ekrandaki yeri (piksel, "sol,üst,genişlik,yükseklik"): altyazı katmanı videonun üstüne yerleşir.</summary>
    private static void PlaceOverlay(string rect)
    {
        var systemScale = 1.0;
        if (Application.Current?.MainWindow is { } window && PresentationSource.FromVisual(window) is { CompositionTarget: { } device })
            systemScale = device.TransformToDevice.M11;
        else
            systemScale = VisualTreeHelper.GetDpi(new System.Windows.Controls.Border()).DpiScaleX;
        if (SmoothScreenPlan.ParseRect(rect, systemScale) is not { } video) return;
        DesktopSubtitleOverlay.SetTargetMonitor(video.Left, video.Top, video.Width, video.Height);
        SubtitleLog.Write($"akıcı ekran: altyazı katmanı videonun üstünde ({video.Width:0}x{video.Height:0} DIP)");
    }
}
