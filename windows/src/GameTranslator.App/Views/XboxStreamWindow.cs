// SPDX-License-Identifier: AGPL-3.0-only

using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using GameTranslator.App.Services;
using GameTranslator.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace GameTranslator.App.Views;

/// <summary>
/// Uygulamanın kendi Xbox penceresi: gömülü tarayıcıda (WebView2) Xbox'ın uzaktan oynatma sayfası açılır. PS5'teki "arka
/// planda gizli oturum"un Xbox karşılığıdır: kullanıcı bir kez Microsoft hesabıyla girip konsolunu (ya da bulut oyununu)
/// başlatır; sonraki seferlerde çeviri başlayınca pencere ekranın dışında, sesi kapalı açılır ve son akış adresine gider.
/// <para>
/// Akışın başladığı adresten değil sayfadaki oynayan videodan anlaşılır (adres biçimi siteye göre değişiyor:
/// xbox.com/…/play/… ve play.xbox.com/…); video başlayınca o anki adres "son akış" olarak kaydedilir.
/// </para>
/// Gömülü tarayıcı ekran dışındayken de çizer (denendi), görüntü <see cref="WindowCaptureService.CaptureClient"/> ile alınır.
/// Oturum çerezleri <c>%LOCALAPPDATA%\GameTranslator\xbox-web</c> içinde kalır; uygulama parolayı görmez.
/// </summary>
public sealed class XboxStreamWindow : Window
{
    /// <summary>Konsoldan uzaktan oynatma sayfası (Türkiye'de açık; bulut oyunları her bölgede yok).</summary>
    public const string HomeUrl = "https://www.xbox.com/remoteplay";

    /// <summary>Arka planda (ekran dışında) açıkken iç alanın boyutu: okunan görüntünün çözünürlüğü.</summary>
    private const int BackgroundWidth = 1600, BackgroundHeight = 900;
    private const double OffScreen = -20000;
    /// <summary>Arka planda açılan pencerede bu kadar sürede akış başlamazsa kullanıcının bir şey yapması gerekiyordur.</summary>
    private static readonly TimeSpan BackgroundPatience = TimeSpan.FromSeconds(40);

    private static XboxStreamWindow? instance;
    private static CoreWebView2Environment? environment;

    private readonly WebView2 browser = new();
    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool ready, background, reallyClose, polling;
    private DateTime backgroundSince;
    private Rect shownBounds = new(double.NaN, double.NaN, 1280, 760);

    /// <summary>Yakalama iş parçacığından okunur.</summary>
    public static IntPtr Handle { get; private set; }
    /// <summary>Sayfanın başlığı (oyun adı buradan okunur); pencere yoksa null.</summary>
    public static string? PageTitle { get; private set; }
    /// <summary>Sayfada oyun görüntüsü oynuyor mu. Oynamıyorsa (giriş, konsol seçimi, yükleniyor) kare okunmaz.</summary>
    public static bool Streaming { get; private set; }
    /// <summary>Oynayan videonun pencerenin iç alanındaki yeri (piksel); bilinmiyorsa null (bütün alan okunur).</summary>
    public static Int32Rect? VideoArea { get; private set; }
    public static bool IsOpen => instance is not null;
    public static bool InBackground => instance is { background: true };
    public static event Action? Changed;

    /// <summary>Deneme aracı için: açılışta gidilecek adres (kayıtlı akış ve ana sayfa yerine).</summary>
    public static string? StartUrlOverride { get; set; }
    /// <summary>Çeviri Xbox kaynağıyla sürüyor mu; sürüyorsa pencere kapatılınca arka plana alınır.</summary>
    public static Func<bool>? KeepAlive { get; set; }

    private static string UrlFile => Path.Combine(AppPaths.Data, "xbox-url.txt");

    /// <summary>Son oynatılan akışın adresi (konsol ya da bulut oyunu); yoksa null.</summary>
    public static string? SavedUrl
    {
        get
        {
            try { return File.Exists(UrlFile) && File.ReadAllText(UrlFile).Trim() is { Length: > 0 } url && IsXboxUrl(url) ? url : null; }
            catch (IOException) { return null; }
        }
    }

    /// <summary>Yalnız Xbox'ın kendi sitelerindeki https adresleri kaydedilir ve açılışta kullanılır.</summary>
    public static bool IsXboxUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && (uri.Host.Equals("xbox.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".xbox.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Adres bir akışı başlatıyor gibi mi (<c>…/launch/…</c>): video bulunamasa da akış sayılır.</summary>
    public static bool IsLaunchUrl(string? url) =>
        IsXboxUrl(url) && new Uri(url!).AbsolutePath.Contains("/launch/", StringComparison.OrdinalIgnoreCase);

    private static bool IsSignInUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Host.Contains("login.live.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Contains("account.live.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Contains("account.microsoft.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Pencereyi kullanıcıya gösterir (giriş, konsol seçimi ya da bilgisayarda oynamak için). UI iş parçacığında.</summary>
    public static void ShowForUser()
    {
        var window = instance ??= new XboxStreamWindow();
        window.ToForeground();
    }

    /// <summary>
    /// Çeviri başlarken: pencere yoksa açılır. Kayıtlı akış varsa ekranın dışında açılıp o adrese gider; yoksa (ilk
    /// kurulum) kullanıcıya gösterilir. Kullanıcı pencereyi zaten açtıysa (orada oynuyorsa) dokunulmaz.
    /// </summary>
    public static void OpenForTranslation()
    {
        if (instance is not null) return;
        var window = instance = new XboxStreamWindow();
        if (SavedUrl is null && StartUrlOverride is null) window.ToForeground();
        else window.ToBackground();
    }

    /// <summary>Kullanıcı pencereyi görmek istemiyor (TV'de oynuyor): ekran dışına alınır, akış sürer.</summary>
    public static void SendToBackground() => instance?.ToBackground();

    /// <summary>Pencereyi kapatır; akış biter, konsol serbest kalır.</summary>
    public static void CloseStream()
    {
        if (instance is not { } window) return;
        window.reallyClose = true;
        window.Close();
    }

    /// <summary>Kayıtlı akış adresini ve Microsoft oturumunu siler (başka hesap ya da konsol için).</summary>
    public static void Forget()
    {
        CloseStream();
        try { File.Delete(UrlFile); } catch (IOException) { }
        var folder = Path.Combine(AppPaths.Data, "xbox-web");
        void Delete() { try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        // Tarayıcı süreci dosyaları bir süre açık tutar; kapanınca silinir
        if (environment is { } env) { env.BrowserProcessExited += (_, _) => Delete(); environment = null; }
        else Delete();
        Changed?.Invoke();
    }

    /// <summary>Ses: bilgisayarda oynayan kullanıcı açar; TV'de oynayan için kapalı kalır.</summary>
    public static bool Muted
    {
        get => instance is not { ready: true } w || w.browser.CoreWebView2.IsMuted;
        set { if (instance is { ready: true } w) { w.browser.CoreWebView2.IsMuted = value; Changed?.Invoke(); } }
    }

    private XboxStreamWindow()
    {
        Title = "GameTranslator · Xbox";
        Content = browser;
        Background = System.Windows.Media.Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = false;
        Loaded += async (_, _) => await StartAsync();
        poll.Tick += async (_, _) => await PollAsync();
        Closing += (_, e) =>
        {
            // Çeviri sürerken pencereyi kapatmak akışı bitirmesin: arka plana alınır. Çeviri durunca gerçekten kapanır.
            if (!reallyClose && KeepAlive?.Invoke() == true && !background)
            {
                e.Cancel = true;
                ToBackground();
            }
        };
        Closed += (_, _) =>
        {
            poll.Stop();
            browser.Dispose();
            instance = null;
            Handle = IntPtr.Zero;
            PageTitle = null;
            Streaming = false;
            VideoArea = null;
            Changed?.Invoke();
        };
        SourceInitialized += (_, _) => Handle = new WindowInteropHelper(this).Handle;
    }

    private async Task StartAsync()
    {
        try
        {
            // Pencere ekran dışında ya da başka pencerenin arkasındayken de video çizilsin, ses kullanıcı dokunmadan başlasın
            environment ??= await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.Data, "xbox-web"), new CoreWebView2EnvironmentOptions(
                "--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows --disable-renderer-backgrounding --autoplay-policy=no-user-gesture-required"));
            await browser.EnsureCoreWebView2Async(environment);
            var core = browser.CoreWebView2;
            core.IsMuted = true;   // ses TV'den (ya da konsoldan) gelir; iki yerden duyulmasın
            core.Settings.AreDevToolsEnabled = false;
            core.DocumentTitleChanged += (_, _) => { PageTitle = core.DocumentTitle; Changed?.Invoke(); };
            // Oturum düşmüşse arka planda açılan pencere giriş için öne gelir
            core.SourceChanged += (_, _) => { if (background && IsSignInUrl(core.Source)) ToForeground(); };
            // Yeni pencere isteyen bağlantılar (giriş vb.) aynı pencerede açılır
            core.NewWindowRequested += (_, e) => { e.Handled = true; core.Navigate(e.Uri); };
            ready = true;
            core.Navigate(StartUrlOverride ?? SavedUrl ?? HomeUrl);
            poll.Start();
        }
        catch (Exception error)
        {
            SubtitleLog.Write("Xbox penceresi açılamadı (WebView2): " + error.Message);
            reallyClose = true;
            Close();
        }
    }

    /// <summary>Sayfadaki en büyük oynayan videonun yeri (cihaz pikseli): "x,y,genişlik,yükseklik"; yoksa boş.</summary>
    private const string FindVideo = """
        (function () {
          var best = null;
          document.querySelectorAll('video').forEach(function (v) {
            if (v.paused || v.readyState < 2 || v.videoWidth < 320) return;
            var r = v.getBoundingClientRect();
            if (r.width < 200 || r.height < 120) return;
            if (!best || r.width * r.height > best.width * best.height) best = r;
          });
          if (!best) return '';
          var d = window.devicePixelRatio || 1;
          return [best.left, best.top, best.width, best.height].map(function (n) { return Math.round(n * d); }).join(',');
        })()
        """;

    private async Task PollAsync()
    {
        if (!ready || polling) return;
        polling = true;
        try
        {
            var core = browser.CoreWebView2;
            var url = core.Source;
            Int32Rect? area = null;
            try
            {
                var parts = (await core.ExecuteScriptAsync(FindVideo)).Trim('"').Split(',');
                if (parts.Length == 4 && parts.All(p => int.TryParse(p, out _)))
                {
                    var n = parts.Select(int.Parse).ToArray();
                    if (n[2] >= 200 && n[3] >= 120) area = new Int32Rect(Math.Max(0, n[0]), Math.Max(0, n[1]), n[2], n[3]);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* sayfa değişiyor */ }

            var streaming = area is not null || IsLaunchUrl(url);
            if (streaming && IsXboxUrl(url) && url != SavedUrl)
            {
                try { File.WriteAllText(UrlFile, url); } catch (IOException) { }
                SubtitleLog.Write("Xbox: akış adresi kaydedildi");
            }
            // Arka planda açıldı ama akış başlamadı (konsol kapalı, seçim gerekiyor, oturum düşmüş): kullanıcıya gösterilir
            if (background && !streaming && DateTime.UtcNow - backgroundSince > BackgroundPatience)
            {
                SubtitleLog.Write("Xbox: akış kendiliğinden başlamadı, pencere gösteriliyor");
                ToForeground();
            }
            if (streaming != Streaming || area != VideoArea)
            {
                Streaming = streaming;
                VideoArea = area;
                Changed?.Invoke();
            }
        }
        finally { polling = false; }
    }

    private void ToBackground()
    {
        if (!background && IsLoaded && WindowState == WindowState.Normal) shownBounds = new Rect(Left, Top, Width, Height);
        background = true;
        backgroundSince = DateTime.UtcNow;
        ShowInTaskbar = false;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Left = OffScreen;
        Top = OffScreen;
        Width = BackgroundWidth;
        Height = BackgroundHeight;
        if (!IsVisible) Show();
        Changed?.Invoke();
    }

    private void ToForeground()
    {
        background = false;
        ShowInTaskbar = true;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        Width = shownBounds.Width;
        Height = shownBounds.Height;
        var area = SystemParameters.WorkArea;
        Left = double.IsNaN(shownBounds.Left) ? area.Left + Math.Max(0, (area.Width - Width) / 2) : shownBounds.Left;
        Top = double.IsNaN(shownBounds.Top) ? area.Top + Math.Max(0, (area.Height - Height) / 2) : shownBounds.Top;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Changed?.Invoke();
    }
}
