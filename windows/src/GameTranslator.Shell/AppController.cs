// SPDX-License-Identifier: AGPL-3.0-only

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameTranslator.Core;
using GameTranslator.Core.Dubbing;
using GameTranslator.Core.LgTv;
using GameTranslator.Core.Profiles;
using GameTranslator.RemotePlay;
using GameTranslator.Translation;

namespace GameTranslator.Shell;

/// <summary>
/// Uygulamanın durumu ve akışı (Mac'teki AppModel'in karşılığı): kurulum sihirbazı, çeviriyi
/// başlatma/durdurma, PS5 ve TV durumları. Arayüz bu nesneye bağlanır; olaylar <c>post</c> ile
/// arayüz iş parçacığına aktarılır.
/// </summary>
public sealed class AppController : INotifyPropertyChanged, IDisposable
{
    public const string TvAppId = "com.gametranslator.tv";
    public const int DefaultServerPort = 8787;

    private readonly IAppServices services;
    private readonly IAppStore store;
    private readonly ISettingsStore settingsStore;
    private readonly ISleepGuard sleep;
    private readonly Localizer text;
    private readonly Action<Action> post;

    private OnboardingStep step;
    private byte[]? accountId;
    private RegisteredConsole? console;
    private string? xboxToken;
    private XboxConsole? xboxConsole;
    /// <summary>Hesap unutulunca artar; eski oturumdan geç gelen jeton yenilemesi yeni kaydın üstüne yazmasın.</summary>
    private int xboxGeneration;
    private LgTv? tv;
    private TvAppState tvApp = TvAppState.Unknown;
    /// <summary>Son eşleşmede TV uygulaması açılamadı.</summary>
    private bool tvAppMissing;
    /// <summary>TV uygulaması denetimi sürüyor (bekleme ekranı ve çeviri başlangıcı aynı anda çağırabilir).</summary>
    private bool refreshingTvApp;
    private int? devModeHoursLeft;
    private UserSettings settings;
    private bool isRunning;
    private bool isStarting;
    private SessionState sessionState = SessionState.Disconnected(DisconnectKind.Stopped);
    private int tvClients;
    private string lastSource = "";
    private string lastTranslation = "";
    private TranslatorStatus translatorStatus = TranslatorStatus.Ready;
    private bool ocrMissing;
    private Frame? lastFrame;
    private bool modelDownloading;
    private double modelProgress;
    private string? modelError;
    private Task? modelDownload;

    private SubtitleServer server = new(DefaultServerPort);
    private bool serverStarted;
    private IStreamSession? session;
    private IKeeper? keeper;
    private SubtitlePipeline? pipeline;
    /// <summary>Hattın yazı okuyucusu; ek bölgelerin tek seferlik okuması da bunu kullanır.</summary>
    private ITextReader? activeReader;
    private int extraBusy;
    private bool subtitlesPaused;
    /// <summary>Oyundaki altyazının son görüldüğü yer; deneme altyazısı TV'de oraya yerleşir.</summary>
    private TextBox? lastSubtitleBox;
    /// <summary>Hatta aynı anda tek kare girer; durdurma ve yeni hat kapıyı sıfırlar, takılan okuma hattı yeniden kurdurur (CouchSubs 7175247).</summary>
    private readonly FrameGate frameGate = new();
    private Dubber? dubber;
    private string? updateVersion;
    private bool updating;
    private double updateProgress;
    private string? updateError;
    private bool dubbingDownloading;
    private double dubbingProgress;
    private string? dubbingError;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppController(IAppServices services, IAppStore store, ISettingsStore settingsStore, ISleepGuard sleep, Localizer text, Action<Action> post)
    {
        this.services = services;
        this.store = store;
        this.settingsStore = settingsStore;
        this.sleep = sleep;
        this.text = text;
        this.post = post;
        accountId = store.Load<byte[]>(StoreKeys.AccountId);
        console = store.Load<RegisteredConsole>(StoreKeys.Console);
        if (services.Xbox is { } xbox) xbox.TokenUpdated += OnXboxTokenUpdated;
        xboxToken = store.Load<string>(StoreKeys.XboxToken);
        xboxConsole = store.Load<XboxConsole>(StoreKeys.XboxConsole);
        tv = store.Load<LgTv>(StoreKeys.Tv);
        settings = settingsStore.Load();
        history = services.HistoryFile is { } historyFile ? SubtitleHistory.Load(historyFile) : new SubtitleHistory();
        var ready = accountId is not null && console is not null && tv is not null && store.Load<string>(StoreKeys.TvKey) is not null;
        step = OnboardingStep.Done;
        server.ClientsChanged += OnClientsChanged;
        _ = Task.Run(async () =>
        {
            try { await StartServerAsync(); } catch { }
            try { await CommunityPatchManager.Shared.UpdateFromRemoteRepoAsync(); } catch { }
        });
        StartPool();
    }

    // --- Geçmiş ve canlı ölçümler (CouchSubs 93ffdba) ---

    /// <summary>Çevrilen satırların geçmişi (arayüz iş parçacığında değişir); oturumlar arasında history.json'da kalır.</summary>
    private readonly SubtitleHistory history;
    /// <summary>Geçmiş dosyaya sırayla yazılır; yazmalar üst üste binmez.</summary>
    private Task historySave = Task.CompletedTask;
    private string metricsText = "";

    /// <summary>TV'ye giden son satırın ölçümleri tek satırda ("OCR 40 ms · Çeviri 300 ms · Gecikme 520 ms"); satır gelene kadar boş.</summary>
    public string MetricsText { get => metricsText; private set => Set(ref metricsText, value); }
    /// <summary>Çevrilen satırlar, en yenisi başta (bu ve önceki oturumlar). Değişince bu özellik bildirilir.</summary>
    public IReadOnlyList<SubtitleHistory.Entry> History => [.. history.Entries];

    /// <summary>Gösterilen satır geçmişe eklenir (arayüz iş parçacığında) ve dosyaya yazılır.</summary>
    private void AddToHistory(string source, string translation, LineOrigin origin)
    {
        if (!history.Add(source, translation, origin)) return;
        Changed(nameof(History));
        SaveHistory();
    }

    /// <summary>Geçmişi siler (dosyadaki de boşalır).</summary>
    public void ClearHistory()
    {
        history.Clear();
        Changed(nameof(History));
        SaveHistory();
    }

    /// <summary>Bekleyen geçmiş yazmalarının bitmesini bekler (testler ve kapanış için).</summary>
    public Task WaitForHistoryAsync() => historySave;

    private void SaveHistory()
    {
        if (services.HistoryFile is not { } file) return;
        var copy = history.Copy();
        historySave = historySave.ContinueWith(_ =>
        {
            try { copy.Save(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    // --- Ortak havuz (CouchSubs) ---

    private Timer? poolTimer;
    /// <summary>PS5'in bildirdiği çalışan oyun (kimlikli); PS5'e sorulamıyorsa ya da oyun yoksa null.</summary>
    private volatile RunningGame? ps5Game;

    private void StartPool()
    {
        if (services.Pool is not { } pool) return;
        pool.SetEnabled(settings.SharePool);
        // Beş dakikada bir gönderilir; sunucuya ulaşılamazsa kuyruk diskte bekler, sonra yeniden denenir.
        poolTimer = new Timer(_ => _ = pool.FlushAsync(), null, LinePool.FlushInterval, LinePool.FlushInterval);
    }

    /// <summary>Pakette olmayan İngilizce satır havuza önerilir; herhangi bir pakette olan (başka oyunun bile) gönderilmez.</summary>
    private void OfferToPool(string text)
    {
        if (settings.SourceLanguage != "en" || services.Pool is not { } pool) return;
        if (CommunityPatchManager.Shared.Match(text) is not null) return;
        // Oyun: PS5'in bildirdiği (kimlikli) önce; PS5'e sorulamıyorsa elle seçilen ya da tanınan oyun (yalnız adıyla,
        // yalnız kendi havuzumuza gider: capture kart ve Xbox ile oynayanların satırları da oyuna göre toplanır)
        pool.SetGame(ps5Game ?? CommunityPatchManager.Shared.GameForPool);
        pool.Offer(text);
    }

    // --- Durum ---

    public OnboardingStep Step
    {
        get => step;
        set
        {
            // Eşleştirme adımındaki güvenlik duvarı önerisi başka adıma taşınmaz.
            if (Set(ref step, value, [nameof(CanAdvance), nameof(StepNumber)])) ClearFirewallPrompt();
        }
    }
    public static int StepCount => (int)OnboardingStep.Done;
    public int StepNumber => Math.Min((int)step + 1, StepCount);
    public IAppServices Services => services;
    public bool HasAccount => accountId is not null;
    public byte[]? AccountId => accountId;
    public string? AccountIdBase64 => accountId != null && accountId.Length > 0 ? Convert.ToBase64String(accountId) : null;
    public RegisteredConsole? Console => console;

    // --- Xbox (ev yayını, Beta; CouchSubs'tan) ---

    /// <summary>Görüntü kaynağı Xbox ve akışı uygulama kendisi açıyor (kullanıcının açtığı pencere değil).</summary>
    public bool UsesXboxStream => settings.VideoSource == VideoSourceType.Xbox && !settings.XboxExternalWindow;
    /// <summary>Bu derlemede Xbox ev yayını var mı (yardımcı program paketlenmiş mi).</summary>
    public bool XboxAvailable => services.Xbox is not null;
    public bool HasXboxAccount => xboxToken is not null;
    public XboxConsole? SelectedXboxConsole => xboxConsole;
    /// <summary>Xbox ile çeviri başlatılabilir mi: Microsoft girişi yapılmış ve konsol seçilmiş.</summary>
    public bool XboxReady => xboxToken is not null && xboxConsole is not null;

    private IXboxService XboxOrThrow() => services.Xbox ?? throw new InvalidOperationException(text["Xbox streaming is not available in this version."]);

    /// <summary>Cihaz koduyla Microsoft girişini başlatır ve giriş sayfasını tarayıcıda açar; kod kullanıcıya gösterilir.</summary>
    public async Task<XboxLoginChallenge> BeginXboxLoginAsync()
    {
        var login = await XboxOrThrow().BeginLoginAsync();
        OpenInBrowser(login.Url);
        return login;
    }

    /// <summary>Kullanıcı kodu girene kadar bekler; jeton şifreli depoya kaydedilir.</summary>
    public async Task CompleteXboxLoginAsync()
    {
        var generation = xboxGeneration;
        var token = await XboxOrThrow().CompleteLoginAsync();
        if (generation != xboxGeneration) return;
        xboxToken = token;
        store.Save(StoreKeys.XboxToken, token);
        Changed(nameof(HasXboxAccount), nameof(XboxReady), nameof(Ps5StatusText), nameof(Ps5Tone));
    }

    private void OnXboxTokenUpdated(string token)
    {
        var generation = xboxGeneration;
        post(() =>
        {
            if (generation != xboxGeneration || xboxToken is null || token == xboxToken) return;
            xboxToken = token;
            store.Save(StoreKeys.XboxToken, token);
        });
    }

    /// <summary>Hesaptaki Xbox konsolları.</summary>
    public Task<IReadOnlyList<XboxConsole>> DiscoverXboxConsolesAsync() =>
        XboxOrThrow().DiscoverAsync(xboxToken ?? throw new InvalidOperationException(text["The Microsoft sign-in is not finished."]));

    public void SelectXboxConsole(XboxConsole selected)
    {
        if (!selected.StreamingEnabled || selected == xboxConsole) return;
        xboxConsole = selected;
        store.Save(StoreKeys.XboxConsole, selected);
        Changed(nameof(SelectedXboxConsole), nameof(XboxReady), nameof(Ps5StatusText), nameof(Ps5Tone));
        if (isRunning && UsesXboxStream) RestartStream();
    }

    /// <summary>Microsoft oturumunu ve seçili konsolu siler (başka hesap ya da konsol için).</summary>
    public void ForgetXbox()
    {
        if (isRunning && UsesXboxStream) Stop();
        xboxGeneration++;
        services.Xbox?.Clear();
        store.Remove(StoreKeys.XboxToken);
        store.Remove(StoreKeys.XboxConsole);
        xboxToken = null;
        xboxConsole = null;
        Changed(nameof(HasXboxAccount), nameof(SelectedXboxConsole), nameof(XboxReady), nameof(Ps5StatusText), nameof(Ps5Tone));
    }

    private string XboxStatusText() => sessionState.Phase switch
    {
        _ when !isRunning => xboxConsole is null ? (xboxToken is null ? text["Xbox not connected"] : text["No console selected"]) : text.Format("%@ is ready", xboxConsole.Name),
        SessionPhase.Streaming => text["Connected"],
        SessionPhase.Connecting => text["Connecting…"],
        _ when !string.IsNullOrWhiteSpace(sessionState.Reason?.Detail) => text.Format("Retrying: %@", sessionState.Reason.Detail),
        _ => text["Retrying…"],
    };

    /// <summary>
    /// Seçili kaynağın yerine kullanılacak görüntü oturumu (Windows uygulaması verir): Akıcı Ekran capture card'ı
    /// tutarken ya da PS5 eşlenmemişken görüntü capture card'dan alınır. Bunun yerine geçecek bir şey yoksa null döner.
    /// </summary>
    public Func<IStreamSession?>? SourceOverride { get; set; }

    /// <summary>Seçili kaynağa göre görüntü oturumu: yerine geçen kaynak, Xbox ev yayını ya da PS5 / pencere / yakalama kartı.</summary>
    private IStreamSession MakeSessionStream()
    {
        if (SourceOverride?.Invoke() is not { } replaced)
        {
            return UsesXboxStream && services.Xbox is { } xbox && xboxConsole is not null && xboxToken is not null
                ? xbox.MakeStream(xboxConsole, xboxToken)
                : services.MakeStream(console, accountId, settings);
        }
        return replaced;
    }

    /// <summary>Şu an yerine geçen bir kaynak var mı; denemek için açılan oturum hemen kapatılır.</summary>
    private bool HasSourceOverride()
    {
        if (SourceOverride?.Invoke() is not { } probe) return false;
        probe.Dispose();
        return true;
    }
    public SubtitleServer Server => server;
    public CommunityPatchManager PatchManager => CommunityPatchManager.Shared;

    public void SetRegisteredConsole(RegisteredConsole registered)
    {
        console = registered;
        store.Save(StoreKeys.Console, registered);
        Changed(nameof(Console), nameof(CanAdvance), nameof(Ps5StatusText), nameof(Ps5Tone));
    }

    /// <summary>
    /// Seçili oyun profilini ve sürekli okunan alanlarını TV'ye / OBS'ye bildirir (sayfa alanların kutularını profile göre
    /// çizer); profil yoksa boş gider.
    /// </summary>
    private void SendProfile()
    {
        var profile = settings.ActiveProfile;
        server.SendProfile(profile?.Id, profile is null ? [] :
        [
            .. settings.WatchedAreas().Select(area => (area.Id, profile.Areas.FirstOrDefault(a => a.Id == area.Id)?.Kind ?? "",
                new TextBox(area.Region.Left, area.Region.Top, area.Region.Right, area.Region.Bottom))),
        ]);
        Changed(nameof(TvOutdatedForProfile));
    }
    public LgTv? Tv => tv;
    public bool IsRunning { get => isRunning; private set { Set(ref isRunning, value, [nameof(Ps5StatusText), nameof(Ps5Tone), nameof(TvTone)]); server.Active = value; } }
    public bool IsStarting { get => isStarting; private set => Set(ref isStarting, value); }
    public SessionState SessionState { get => sessionState; private set => Set(ref sessionState, value, [nameof(Ps5StatusText), nameof(Ps5Tone)]); }
    public string Ps5StatusText
    {
        get
        {
            if (UsesXboxStream) return XboxStatusText();
            if (isRunning) return StatusText(sessionState, isRunning, text);
            if (console is not null) return text.Format("Paired (%@)", console.Host);
            return text["Not paired"];
        }
    }
    public StatusTone Ps5Tone => isRunning ? Ps5ToneFor(sessionState, isRunning)
        : ((UsesXboxStream ? XboxReady : console is not null) ? StatusTone.Good : StatusTone.Idle);
    /// <summary>Oyun profili seçili ama bağlı TV'lerden birinin uygulaması profili bilmeyecek kadar eski (güncellenmeli).</summary>
    public bool TvOutdatedForProfile => settings.ActiveProfile is not null && server.TvAppVersions.Any(version => !SubtitleServer.SupportsProfile(version));
    public int TvClients { get => tvClients; private set => Set(ref tvClients, value, [nameof(TvTone), nameof(TvStatusText), nameof(ConnectedTvIp)]); }
    public string? ConnectedTvIp => server.LastClientAddress;
    public StatusTone TvTone => tvClients > 0 ? StatusTone.Good : (tv is not null ? StatusTone.Warning : StatusTone.Idle);
    public string TvStatusText
    {
        get
        {
            if (tvClients > 0) return tvClients == 1 ? text.Format("%@ (Connected)", tv?.Name ?? "TV") : text.Format("%@ TVs Connected", tvClients);
            if (tv is not null) return text.Format("%@ (Waiting)", tv.Name);
            return text["Waiting for the TV app"];
        }
    }
    public string LastSource { get => lastSource; private set => Set(ref lastSource, value); }
    public string LastTranslation { get => lastTranslation; private set => Set(ref lastTranslation, value); }
    public TranslatorStatus TranslatorStatus { get => translatorStatus; private set => Set(ref translatorStatus, value); }
    /// <summary>Bilgisayarda yazı tanıma dili yok; ayarlardan eklenmesi gerekir.</summary>
    public bool OcrMissing { get => ocrMissing; private set => Set(ref ocrMissing, value); }
    /// <summary>Canlı altyazı çevirisi duraklatıldı (Num 0); ek bölge ve serbest alan çevirileri çalışmaya devam eder.</summary>
    public bool SubtitlesPaused { get => subtitlesPaused; private set => Set(ref subtitlesPaused, value); }
    public Frame? LastFrame { get => lastFrame; private set => Set(ref lastFrame, value); }
    public string? ActiveSourceLanguage { get; private set; }
    /// <summary>Sunucunun gerçekten dinlediği port (8787 doluysa rastgele bir port).</summary>
    public int ServerPort { get; private set; } = DefaultServerPort;

    /// <summary>Bu oyun dilinden hedef dile çeviri modeli var mı (ayarlarda listelenecek diller).</summary>
    public bool SupportsLanguage(string source) => services.Translation.IsSupported(source, settings.TargetLanguage);

    public bool ModelInstalled => true;
    public bool ModelDownloading { get => modelDownloading; private set => Set(ref modelDownloading, value); }
    public double ModelProgress { get => modelProgress; private set => Set(ref modelProgress, value); }
    public string? ModelError { get => modelError; private set => Set(ref modelError, value); }

    public UserSettings Settings
    {
        get => settings;
        set
        {
            var old = settings;
            if (!Set(ref settings, value)) return;
            settingsStore.Save(value);
            if (old.SharePool != value.SharePool) services.Pool?.SetEnabled(value.SharePool);
            server.SendStyle(value.Style, value.ObsStyle);
            if (old.GameProfile != value.GameProfile || old.Gta6 != value.Gta6) SendProfile();
            if (old.Dubbing != value.Dubbing) DubbingSettingsChanged(old.Dubbing);
            if (isRunning && (old.SourceLanguage != value.SourceLanguage || old.TargetLanguage != value.TargetLanguage
                              || old.OnlineTranslation != value.OnlineTranslation || old.Engine != value.Engine || old.UseGpu != value.UseGpu))
            {
                RefreshTranslatorStatus();
                MakePipeline();
            }
            if (isRunning && (old.VideoSource != value.VideoSource || old.DesktopWindowName != value.DesktopWindowName || old.ScreenIndex != value.ScreenIndex
                              || old.XboxExternalWindow != value.XboxExternalWindow))
            {
                RestartStream();
            }
            UpdateRegionWatcher();
        }
    }

    // --- Sihirbaz ---

    public bool CanAdvance => true;

    public void Advance()
    {
        if (!CanAdvance || step == OnboardingStep.Done) return;
        // Model büyük; kullanıcı diğer adımlarla uğraşırken arka planda iner.
        if (step == OnboardingStep.Welcome) StartModelDownload();
        Step = step + 1;
    }

    public void Back()
    {
        if (step > OnboardingStep.Welcome) Step = step - 1;
    }

    public async Task CompletePsnLoginAsync(Uri redirect)
    {
        var id = await services.AccountIdFromRedirectAsync(redirect);
        accountId = id;
        store.Save(StoreKeys.AccountId, id);
        Changed(nameof(HasAccount), nameof(CanAdvance));
    }

    public async Task CompletePsnLoginWithCodeAsync(string code)
    {
        var id = await PsnAccount.AccountIdAsync(code);
        accountId = id;
        store.Save(StoreKeys.AccountId, id);
        Changed(nameof(HasAccount), nameof(CanAdvance));
    }

    public async Task<string> InstallAndroidTvAppAsync(string host, Action<TvInstallEvent> onEvent)
    {
        var app = services.BundledApp(TvBrand.AndroidTv)
                  ?? throw new FileNotFoundException(text["The Android TV APK package (tv-app\\gametranslator-androidtv_1.0.0.apk) was not found."]);
        var version = await services.InstallAndroidAppAsync(host, app, onEvent);
        var target = new LgTv("Android TV", host, TvBrand.AndroidTv);
        tv = target;
        store.Save(StoreKeys.Tv, target);
        store.Save(StoreKeys.TvAppVersion, version);
        Changed(nameof(Tv));
        TvApp = new TvAppState(TvAppKind.UpToDate, version);

        try
        {
            await StartServerAsync();
            var serverAddr = ServerAddress(target);
            await services.PairTvAsync(target, null, serverAddr);
        }
        catch { }

        return version;
    }

    public Task<IReadOnlyList<ConsoleInfo>> DiscoverConsolesAsync() => services.DiscoverConsolesAsync();

    public async Task RegisterAsync(string host, string pin)
    {
        var digits = new string([.. pin.Where(char.IsDigit)]);
        if (digits.Length != 8 || !uint.TryParse(digits, out var value)) throw Error(AppError.InvalidPin);
        if (accountId is null)
        {
            // Eğer PSN girişi yapılmadıysa varsayılan yerel eşleşme kimliği ata
            accountId = System.Text.Encoding.ASCII.GetBytes("GTPS5ACC");
            store.Save(StoreKeys.AccountId, accountId);
            Changed(nameof(HasAccount));
        }
        RegisteredConsole registered;
        try
        {
            registered = await services.RegisterAsync(host, accountId, value);
        }
        catch (RegistrationException error)
        {
            // PS5 kendi kodunu bildirdiyse yanıt bize ulaşmıştır, güvenlik duvarı sebep değildir.
            if (error.Reason is null && error.Failure != RegistrationFailure.WrongAccount) await OfferFirewallAsync();
            throw RegistrationError(error);
        }
        catch (Exception error) when (error is not AppException)
        {
            await OfferFirewallAsync();
            throw;
        }
        ClearFirewallPrompt();
        console = registered;
        store.Save(StoreKeys.Console, registered);
        Changed(nameof(Console), nameof(CanAdvance), nameof(Ps5StatusText), nameof(Ps5Tone));
    }

    /// <summary>Kullanıcıya gösterilen hata; destek bildirimleri teşhis edilebilsin diye PS5'in kodu da yazılır.</summary>
    private AppException RegistrationError(RegistrationException error)
    {
        var kind = error.Failure switch
        {
            RegistrationFailure.WrongAccount => AppError.WrongAccount,
            RegistrationFailure.NoAnswer => AppError.ConsoleNoAnswer,
            RegistrationFailure.InUse => AppError.ConsoleInUse,
            RegistrationFailure.ConsoleCrashed => AppError.ConsoleCrashed,
            RegistrationFailure.VersionMismatch => AppError.ConsoleVersion,
            _ => AppError.RegistrationFailed,
        };
        var message = AppException.Describe(kind, text);
        return new AppException(kind, string.IsNullOrEmpty(error.Detail) ? message : $"{message} ({error.Detail})");
    }

    public Task<IReadOnlyList<LgTv>> DiscoverTvsAsync() => services.DiscoverTvsAsync();

    public async Task PairAsync(LgTv target)
    {
        try { await StartServerAsync(); } catch { }
        TvPairing pairing;
        try
        {
            pairing = await services.PairTvAsync(target, store.Load<string>(StoreKeys.TvKey), ServerAddress(target));
        }
        catch
        {
            pairing = new TvPairing("", false);
        }
        if (tv?.Brand != target.Brand || (target.Brand != TvBrand.AndroidTv && tv?.Host != target.Host))
            store.Remove(StoreKeys.TvAppVersion);
        tv = target;
        store.Save(StoreKeys.Tv, target);
        if (!string.IsNullOrEmpty(pairing.Key))
            store.Save(StoreKeys.TvKey, pairing.Key);
        tvAppMissing = !pairing.Launched;
        Changed(nameof(Tv), nameof(CanAdvance), nameof(CanInstallTvApp), nameof(TvStatusText), nameof(TvTone));
        try
        {
            if (target.Brand == TvBrand.Lg) await RefreshTvAppAsync();
            else _ = RefreshTvAppAsync();
        }
        catch { }
    }

    // --- TV uygulamasını kurma ---

    public TvAppState TvApp
    {
        get => tvApp;
        private set
        {
            tvApp = value;
            Changed(nameof(TvApp));
        }
    }

    /// <summary>LG geliştirici modunun kalan süresi (saat); GameTranslator uzattıktan sonra bilinir.</summary>
    public int? DevModeHoursLeft
    {
        get => devModeHoursLeft;
        private set
        {
            devModeHoursLeft = value;
            Changed(nameof(DevModeHoursLeft));
        }
    }

    /// <summary>Seçili TV'ye uygulamayı GameTranslator kurabilir mi (paket uygulamayla geldi mi)?</summary>
    public bool CanInstallTvApp => tv is { } target &&
        (target.Brand == TvBrand.Lg ? services.BundledTvAppVersion is not null : services.BundledApp(target.Brand) is not null);

    /// <summary>Samsung'un sertifika sayfasını tarayıcıda açar (arayüz atar; testlerde boş kalır).</summary>
    public Action<Uri> OpenInBrowser { get; set; } = _ => { };

    /// <summary>Samsung'da geliştirici modunda "Host PC IP" olarak yazılacak bu bilgisayarın adresi.</summary>
    public string? ComputerAddress => LocalAddress(tv is { Host.Length: > 0 } target ? target.Host : null);

    /// <summary>
    /// İkinci ekran adresi: TV uygulaması kurulamayan TV'lerde aynı Wi-Fi'deki bir telefon, tablet ya da bilgisayar bu
    /// adresi tarayıcıda açar ve çeviriyi büyük yazıyla gösterir. Ağ adresi bulunamazsa null.
    /// </summary>
    public string? SecondScreenUrl => LocalAddress(null) is { } address ? $"http://{address}:{ServerPort}{SubtitleServer.SecondScreenPath}" : null;

    /// <summary>
    /// Geliştirici modu açık TV'de uygulamayı eksikse kurar, eskiyse günceller.
    /// Anahtar yoksa ve uygulama çalışıyorsa kullanıcıdan bir şey istenmez.
    /// </summary>
    public async Task RefreshTvAppAsync()
    {
        if (tv is not { } target || refreshingTvApp) return;
        refreshingTvApp = true;
        try
        {
            switch (target.Brand)
            {
                case TvBrand.Lg: await RefreshLgAppAsync(target); break;
                case TvBrand.Samsung: await RefreshSamsungAppAsync(target); break;
                case TvBrand.AndroidTv: await RefreshAndroidAppAsync(target); break;
            }
        }
        finally
        {
            refreshingTvApp = false;
        }
    }

    private string? InstalledAppVersion => store.Load<string>(StoreKeys.TvAppVersion);

    private bool NeedsInstall(BundledTvApp bundled) =>
        InstalledAppVersion is not { } installed || DevModeInstaller.IsNewer(bundled.Version, installed);

    private async Task RefreshLgAppAsync(LgTv target)
    {
        if (services.BundledTvAppVersion is not { } bundled) return;
        if (!await services.IsDevModeOnAsync(target.Host))
        {
            TvApp = tvAppMissing ? new TvAppState(TvAppKind.DevModeOff) : TvAppState.Unknown;
            return;
        }
        if (store.Load<string>(StoreKeys.TvDevKey) is not { } devKey)
        {
            TvApp = tvAppMissing ? new TvAppState(TvAppKind.NeedsPassphrase) : TvAppState.Unknown;
            return;
        }
        await InstallTvAppAsync(target, devKey, bundled);
    }

    /// <summary>Kurulum hatasında TV'nin verdiği sebep de gösterilir; genel mesaj tek başına sorunu bulmaya yetmiyordu.</summary>
    private static TvAppState FailedState(DevModeException error) =>
        new(TvAppKind.Failed, Error: error.Error,
            Reason: error.Error is DevModeError.InstallFailed or DevModeError.NotEnoughSpace && !string.IsNullOrWhiteSpace(error.Detail)
                ? error.Detail.Trim() : null);

    /// <summary>Samsung: geliştirici modu açıksa uygulamayı imzalayıp kurar. Sertifika yoksa Samsung girişi istenir.</summary>
    private async Task RefreshSamsungAppAsync(LgTv target)
    {
        if (services.BundledApp(TvBrand.Samsung) is not { } bundled) return;
        if (!NeedsInstall(bundled))
        {
            TvApp = new TvAppState(TvAppKind.UpToDate, InstalledAppVersion ?? bundled.Version);
            return;
        }
        if (!await services.IsSamsungDevModeOnAsync(target.Host))
        {
            TvApp = new TvAppState(TvAppKind.DevModeOff);
            return;
        }
        TvApp = new TvAppState(TvAppKind.Working);
        try
        {
            await services.InstallSamsungAppAsync(target.Host, bundled, e => post(() => InstallEvent(e)));
            store.Save(StoreKeys.TvAppVersion, bundled.Version);
            TvApp = new TvAppState(TvAppKind.UpToDate, bundled.Version);
            await OpenTvAppAfterInstallAsync(target);
        }
        catch (DevModeException error)
        {
            TvApp = FailedState(error);
        }
    }

    /// <summary>Android TV: ağda ADB'si açık TV'yi bulur, uygulamayı kurar ve açar.</summary>
    private async Task RefreshAndroidAppAsync(LgTv target)
    {
        if (services.BundledApp(TvBrand.AndroidTv) is not { } bundled) return;
        var host = target.Host;
        if (host.Length == 0 || !await services.IsAndroidDebugOnAsync(host))
        {
            // Uygulama kuruluysa ve TV'de hata ayıklama kapalıysa yapılacak bir şey yok.
            if (!NeedsInstall(bundled))
            {
                TvApp = new TvAppState(TvAppKind.UpToDate, InstalledAppVersion ?? bundled.Version);
                return;
            }
            if ((await services.ScanAndroidTvsAsync()).FirstOrDefault() is not { } found)
            {
                TvApp = new TvAppState(TvAppKind.DevModeOff);
                return;
            }
            host = found;
        }
        TvApp = new TvAppState(TvAppKind.Working);
        try
        {
            var version = await services.InstallAndroidAppAsync(host, bundled, e => post(() => InstallEvent(e)));
            // TV'nin adresi bundan sonra sürüm denetimi için kullanılır.
            var located = target with { Host = host };
            tv = located;
            store.Save(StoreKeys.Tv, located);
            store.Save(StoreKeys.TvAppVersion, version);
            Changed(nameof(Tv));
            TvApp = new TvAppState(TvAppKind.UpToDate, version);
        }
        catch (DevModeException error)
        {
            TvApp = FailedState(error);
        }
    }

    private void InstallEvent(TvInstallEvent e)
    {
        // Kurulum bittikten sonra gelen geç olay sonucu ezmesin.
        if (TvApp.Kind is not (TvAppKind.Working or TvAppKind.SignIn or TvAppKind.ApproveOnTv)) return;
        switch (e.Kind)
        {
            case TvInstallEventKind.SignIn when e.Url is { } url:
                TvApp = new TvAppState(TvAppKind.SignIn, Url: url);
                OpenInBrowser(url);
                break;
            case TvInstallEventKind.ApproveOnTv:
                TvApp = new TvAppState(TvAppKind.ApproveOnTv);
                break;
            case TvInstallEventKind.Progress when TvApp.Kind == TvAppKind.SignIn:
                TvApp = new TvAppState(TvAppKind.Working);
                break;
        }
    }

    /// <summary>Key Server'dan anahtarı alır (TV ekranındaki parolayla) ve uygulamayı kurar.</summary>
    public async Task InstallTvAppAsync(string passphrase)
    {
        if (tv is not { } target || services.BundledTvAppVersion is not { } bundled) return;
        TvApp = new TvAppState(TvAppKind.Working);
        try
        {
            var devKey = await services.FetchDevKeyAsync(target.Host, passphrase.Trim());
            store.Save(StoreKeys.TvDevKey, devKey);
            await InstallTvAppAsync(target, devKey, bundled);
        }
        catch (DevModeException error)
        {
            TvApp = new TvAppState(TvAppKind.NeedsPassphrase, Error: error.Error);
        }
    }

    private async Task InstallTvAppAsync(LgTv target, string devKey, string bundled)
    {
        TvApp = new TvAppState(TvAppKind.Working);
        try
        {
            var installed = await services.InstalledTvAppVersionAsync(target.Host, devKey);
            if (installed is not null && !DevModeInstaller.IsNewer(bundled, installed))
            {
                TvApp = new TvAppState(TvAppKind.UpToDate, installed);
                await RenewDevSessionIfDueAsync(target, devKey);
                return;
            }
            await services.InstallTvAppAsync(target.Host, devKey);
            TvApp = new TvAppState(TvAppKind.UpToDate, bundled);
            tvAppMissing = false;
            await RenewDevSessionIfDueAsync(target, devKey);
            await OpenTvAppAfterInstallAsync(target);
        }
        catch (DevModeException error) when (error.Error == DevModeError.KeyRefused)
        {
            // Geliştirici modu yeniden açılınca TV yeni anahtar üretir; eskisi işe yaramaz.
            store.Remove(StoreKeys.TvDevKey);
            TvApp = new TvAppState(TvAppKind.NeedsPassphrase);
        }
        catch (DevModeException error)
        {
            TvApp = FailedState(error);
        }
    }

    /// <summary>
    /// LG geliştirici modunun 1000 saatlik süresini günde en çok bir kez baştan başlatır; kullanıcı TV'den uzatmak
    /// zorunda kalmaz.
    /// </summary>
    private async Task RenewDevSessionIfDueAsync(LgTv target, string devKey)
    {
        var last = store.Load<DateTimeOffset?>(StoreKeys.DevSessionRenewed) ?? DateTimeOffset.MinValue;
        if (DateTimeOffset.UtcNow - last < TimeSpan.FromHours(20)) return;
        if (await services.RenewDevSessionAsync(target.Host, devKey) is { } hours)
        {
            DevModeHoursLeft = hours;
            store.Save(StoreKeys.DevSessionRenewed, (DateTimeOffset?)DateTimeOffset.UtcNow);
        }
    }

    private async Task OpenTvAppAfterInstallAsync(LgTv target)
    {
        if (keeper is not null)
        {
            keeper.Reconnect();
            return;
        }
        try { await services.PairTvAsync(target, store.Load<string>(StoreKeys.TvKey), ServerAddress(target)); }
        catch (Exception) { /* TV uygulaması kuruldu; açılmadıysa kullanıcı açabilir */ }
    }

    /// <summary>TV ağda yeni bir adreste bulundu.</summary>
    public void TvMoved(LgTv moved)
    {
        tv = moved;
        store.Save(StoreKeys.Tv, moved);
        Changed(nameof(Tv));
    }

    public void StartModelDownload()
    {
        if (ModelInstalled || modelDownload is { IsCompleted: false }) return;
        ModelDownloading = true;
        ModelError = null;
        var download = services.Translation.DownloadAsync(settings.SourceLanguage, settings.TargetLanguage, new ImmediateProgress(value => post(() => ModelProgress = value)), CancellationToken.None);
        modelDownload = FinishDownload(download);
    }

    private async Task FinishDownload(Task download)
    {
        try
        {
            await download;
            post(() => ModelProgress = 1);
        }
        catch (Exception error)
        {
            post(() => ModelError = error.Message);
        }
        finally
        {
            post(() =>
            {
                ModelDownloading = false;
                Changed(nameof(ModelInstalled), nameof(CanAdvance));
                RefreshTranslatorStatus();
                // Çeviri sürerken model indiyse hat yeni çevirmenle kurulur.
                if (isRunning && TranslatorStatus == TranslatorStatus.Ready) MakePipeline();
            });
        }
    }

    public Task WaitForModelAsync() => modelDownload ?? Task.CompletedTask;

    private Func<string, FontFile?>? fontFinder;

    /// <summary>Kurulu fontun dosyasını bulan işlev (Windows uygulaması verir); TV, OBS ve ikinci ekran fontu buradan alır.</summary>
    public Func<string, FontFile?>? FontFinder
    {
        get => fontFinder;
        set => server.FindFont = fontFinder = value;
    }

    /// <summary>Yeni kurulan font aransın ve görünüm yeniden gönderilsin.</summary>
    public void RefreshFonts()
    {
        server.ForgetFonts();
        SyncStyle();
    }

    public void SyncStyle()
    {
        server.SendStyle(settings.Style, settings.ObsStyle);
    }

    public void SendTestSubtitle()
    {
        server.SendStyle(settings.Style, settings.ObsStyle);
        // Oyunda henüz altyazı görülmediyse altyazı bölgesinin altına yakın tipik bir yer kullanılır.
        var region = settings.Region;
        var box = lastSubtitleBox ?? new TextBox(0.3, region.Bottom - 0.1, 0.7, region.Bottom - 0.03);
        var msg = text["This is a test subtitle. Can you see it on top of the game?"];
        server.SendSubtitle(msg, 8000, box);
        post(() => LiveSubtitleShown?.Invoke(msg, 8000, box));
    }

    /// <summary>
    /// Num 0: canlı altyazı çevirisini duraklatır ya da sürdürür. Alan çevirirken sürekli çeviri de TV'de görünüp
    /// karışmasın diye kullanılır. TV'de kısa bir bildirim çıkar. Çeviri sürmüyorsa bir şey yapmaz.
    /// </summary>
    public void ToggleSubtitles()
    {
        if (!isRunning) return;
        var pause = !subtitlesPaused;
        SubtitlesPaused = pause;
        if (pause)
        {
            pipeline?.Reset();
            server.Clear();
            post(() => SubtitlesCleared?.Invoke());
        }
        // Duraklatınca ek bölgeler de okunmaz, kutuları kalkar.
        UpdateRegionWatcher();
        server.SendStyle(settings.Style, settings.ObsStyle);
        server.SendSubtitle(text[pause ? "Subtitle translation paused" : "Subtitle translation resumed"], 1800);
    }

    /// <summary>Num 8: ayar ekranı, oyunun şu anki görüntüsünü yeniden alsın.</summary>
    public event Action? SnapshotRequested;

    public void RequestSnapshot() => SnapshotRequested?.Invoke();

    /// <summary>Canlı çeviri metni bilgisayar ekranında da (overlay) gösterilsin diye tetiklenir (metin, süre ms, kutu koordinatı).</summary>
    public event Action<string, int, TextBox?>? LiveSubtitleShown;

    /// <summary>Son altyazının algılandığı normalize ekran koordinatı kutusu.</summary>
    public TextBox? LastSubtitleBox => lastSubtitleBox;

    /// <summary>Altyazılar temizlendiğinde masaüstü overlay'i kapatılsın diye tetiklenir.</summary>
    public event Action? SubtitlesCleared;

    /// <summary>Çeviri bilgisayarda da gösterilecekse (metin, kalma süresi ms) ile çağrılır.</summary>
    public event Action<string, int>? PcResultReady;

    /// <summary>Oynanan oyunun profili bulundu (profil seçili değilken); arayüz kullanıcıya önerir.</summary>
    public event Action<GameProfile>? ProfileSuggested;

    /// <summary>
    /// 1, 2 ya da 3 numaralı ek bölgeyi şimdi bir kez okuyup çevirir; sonuç ayardaki yere (TV, bilgisayar ya da ikisi) gider
    /// (görev paneli gibi yazılar için). Çeviri sürmüyorsa, bölge kapalıysa ya da önceki istek bitmediyse hiçbir şey yapılmaz.
    /// </summary>
    public async Task<ExtraRegionOutcome> TranslateExtraRegionAsync(int slot)
    {
        if (settings.ExtraRegion(slot) is not { } region) return ExtraRegionOutcome.NotConfigured;
        if (lastFrame is not { } frame) return ExtraRegionOutcome.NotRunning;
        var target = settings.ExtraTarget(slot);
        return (await RunRegionAsync(frame, region, target != ResultTarget.Pc, target != ResultTarget.Tv)).Outcome;
    }

    /// <summary>
    /// Serbest alan (Num 5): verilen karedeki alanı bir kez okuyup çevirir. Sonuç, ayardaki hedefe göre TV'ye de gönderilir;
    /// bilgisayarda gösterilmek üzere her durumda döner (serbest alan penceresi kendisi gösterir).
    /// </summary>
    public Task<(ExtraRegionOutcome Outcome, RegionTranslation.Result? Result)> TranslateAreaAsync(Frame frame, CropRegion region) =>
        RunRegionAsync(frame, region, settings.FreeAreaTarget != ResultTarget.Pc, false);

    private async Task<(ExtraRegionOutcome Outcome, RegionTranslation.Result? Result)> RunRegionAsync(Frame frame, CropRegion region, bool toTv, bool toPcPopup)
    {
        var reader = activeReader;
        if (!isRunning || reader is null) return (ExtraRegionOutcome.NotRunning, null);
        // Tuşa üst üste basılınca ikinci bir okuma başlamaz.
        if (Interlocked.Exchange(ref extraBusy, 1) == 1) return (ExtraRegionOutcome.Busy, null);
        try
        {
            RegionTranslation.Result? result;
            try
            {
                result = await RegionTranslation.TranslateOnceAsync(frame, region, reader, MakeTranslator());
            }
            catch (TranslatorException error)
            {
                post(() => TranslatorStatus = error.Status);
                return (ExtraRegionOutcome.TranslatorUnavailable, null);
            }
            catch
            {
                return (ExtraRegionOutcome.Failed, null);
            }
            if (result is null)
            {
                var message = text["No text found in this area."];
                if (toTv)
                {
                    server.SendStyle(settings.Style, settings.ObsStyle);
                    server.SendSubtitle(message, 2500, new TextBox(region.Left, region.Top, region.Right, region.Bottom));
                }
                if (toPcPopup) post(() => PcResultReady?.Invoke(message, 2500));
                return (ExtraRegionOutcome.NoText, null);
            }
            var milliseconds = RegionTranslation.DisplayMilliseconds(result.Translation);
            if (toTv)
            {
                server.SendStyle(settings.Style, settings.ObsStyle);
                server.SendSubtitle(result.Translation, milliseconds, result.Box, result.Structured);
            }
            post(() =>
            {
                LastSource = result.Source;
                LastTranslation = result.Translation;
                if (toPcPopup) PcResultReady?.Invoke(result.Translation, milliseconds);
            });
            return (ExtraRegionOutcome.Shown, result);
        }
        finally
        {
            Volatile.Write(ref extraBusy, 0);
        }
    }

    /// <summary>Süren "ekranı çevir" işi; yeniden basılınca iptal edilir.</summary>
    private CancellationTokenSource? screenWork;
    /// <summary>TV'deki ekran çevirilerinin kalkacağı an; bu andan önce yeniden basmak onları kaldırır.</summary>
    private DateTime screenShownUntil;

    /// <summary>
    /// Num 9: oyunun şu anki karesinin tamamını bir kez okur, her yazı grubunu ayrı çevirip TV'de kendi yerine koyar.
    /// Çeviriler hazırlandıkça TV'ye gider. Çeviri sürerken ya da çeviriler TV'deyken yeniden basmak onları kaldırır.
    /// </summary>
    public async Task<ScreenOutcome> TranslateScreenAsync()
    {
        var reader = activeReader;
        if (!isRunning || reader is null || lastFrame is not { } frame) return ScreenOutcome.NotRunning;
        if (screenWork is { } running)
        {
            running.Cancel();
            screenWork = null;
            HideScreen();
            return ScreenOutcome.Cleared;
        }
        if (DateTime.UtcNow < screenShownUntil)
        {
            HideScreen();
            return ScreenOutcome.Cleared;
        }

        using var work = new CancellationTokenSource();
        screenWork = work;
        server.SendStyle(settings.Style, settings.ObsStyle);
        server.SendSubtitle(text["Translating the screen…"], 2500);
        try
        {
            var translator = MakeTranslator();
            var items = await ScreenTranslation.TranslateAsync(frame, reader, translator, shown =>
            {
                if (work.IsCancellationRequested) return;
                server.SendScreen(shown, ScreenTranslation.DisplayMilliseconds(shown));
                screenShownUntil = DateTime.UtcNow.AddMilliseconds(ScreenTranslation.DisplayMilliseconds(shown));
            }, work.Token);
            server.Clear();
            if (items.Count == 0)
            {
                server.SendSubtitle(text["No text found on the screen."], 2500);
                return ScreenOutcome.NoText;
            }
            return ScreenOutcome.Shown;
        }
        catch (OperationCanceledException)
        {
            return ScreenOutcome.Cleared;
        }
        catch (TranslatorException error)
        {
            post(() => TranslatorStatus = error.Status);
            ShowScreenFailure(error);
            return ScreenOutcome.TranslatorUnavailable;
        }
        catch (Exception error)
        {
            SubtitleLog.Write($"ekran çevrilemedi: {error.GetType().Name}: {error.Message}");
            ShowScreenFailure(error);
            return ScreenOutcome.Failed;
        }
        finally
        {
            if (screenWork == work) screenWork = null;
        }
    }

    /// <summary>Ekran çevrilemedi: nedeni TV'de birkaç saniye görünür, sessizce kaybolmaz (CouchSubs 26edd77).</summary>
    private void ShowScreenFailure(Exception error)
    {
        server.Clear();
        var reason = (error as TranslatorException)?.Status switch
        {
            TranslatorStatus.NeedsDownload => text["the free translation model is not downloaded yet."],
            TranslatorStatus.EngineFailed => text["the free translation could not start."],
            _ => text["something went wrong, try again."],
        };
        server.SendSubtitle(text.Format("Couldn't translate the screen: %@", reason), 6000);
    }

    private void HideScreen()
    {
        screenShownUntil = default;
        server.ClearScreen();
        server.Clear();
    }

    /// <summary>Kurulumu baştan başlatır (kayıtlı her şeyi siler).</summary>
    public void ResetSetup()
    {
        Stop();
        xboxGeneration++;
        services.Xbox?.Clear();
        foreach (var key in new[] { StoreKeys.AccountId, StoreKeys.Console, StoreKeys.XboxToken, StoreKeys.XboxConsole, StoreKeys.Tv, StoreKeys.TvKey, StoreKeys.TvDevKey, StoreKeys.TvAppVersion }) store.Remove(key);
        accountId = null;
        console = null;
        xboxToken = null;
        xboxConsole = null;
        tv = null;
        tvAppMissing = false;
        TvApp = TvAppState.Unknown;
        Step = OnboardingStep.Welcome;
        Changed(nameof(HasAccount), nameof(Console), nameof(Tv), nameof(HasXboxAccount), nameof(SelectedXboxConsole), nameof(XboxReady));
    }

    /// <summary>Tüm kullanıcı ayarlarını varsayılana sıfırlar.</summary>
    public void ResetSettings()
    {
        Settings = new UserSettings();
    }

    // --- Çeviri ---

    public async Task StartAsync()
    {
        // Düğmeye iki kez basılması ya da beklerken tekrar çağrılması ikinci bir oturum açmaz.
        if (isRunning || isStarting) return;
        // Yerine geçen kaynak (capture card) varsa PS5 eşlemesi ya da Xbox girişi gerekmez.
        var overridden = HasSourceOverride();
        if (!overridden && settings.VideoSource == VideoSourceType.RemotePlay && (console is null || accountId is null))
        {
            SubtitleLog.Write("çeviri başlamadı: kaynak Remote Play ama PS5 eşlenmemiş");
            return;
        }
        // Xbox ev yayını: Microsoft girişi ve konsol seçimi olmadan başlamaz (arayüz kullanıcıyı oraya yönlendirir)
        if (!overridden && UsesXboxStream && (services.Xbox is null || !XboxReady))
        {
            SubtitleLog.Write("çeviri başlamadı: Xbox girişi ya da konsol seçimi eksik");
            return;
        }
        if (overridden) SubtitleLog.Write("çeviri: görüntü kaynağın yerine capture card'dan (Akıcı Ekran ya da eşlenmemiş Remote Play)");
        IsStarting = true;
        try
        {
            RefreshTranslatorStatus();
            try { await StartServerAsync(); } catch { /* port açılamadıysa TV durumu "bekleniyor" kalır */ }
            server.SendStyle(settings.Style, settings.ObsStyle);
            SendProfile();
            SubtitlesPaused = false;
            MakePipeline();
            if (DubbingActive) MakeDubber()?.Prepare();

            // Xbox'ta oyunun PS5 kimliği yoktur: önceki PS5 oturumundan kalan oyun havuz satırlarına yazılmasın
            if (settings.VideoSource == VideoSourceType.Xbox)
            {
                ps5Game = null;
                CommunityPatchManager.Shared.SetRunningGame(null);
            }

            var stream = MakeSessionStream();
            stream.StateChanged += state => post(() => SessionStateChanged(state));
            stream.ConsoleMoved += moved => post(() => ConsoleMoved(moved));
            stream.FrameReceived += HandleFrame;
            stream.Start();
            session = stream;

            // TV uygulamasını başlat ve açık tut; TV kapalıysa açıldığında bağlanır.
            if (tv != null)
            {
                var running = server;
                var tvKeeper = services.MakeKeeper(tv, store.Load<string>(StoreKeys.TvKey), new Dictionary<string, string> { ["server"] = ServerAddress(tv) },
                    () => running.ConnectedClients > 0, moved => post(() => TvMoved(moved)), key => post(() => store.Save(StoreKeys.TvKey, key)));
                tvKeeper.Start(TimeSpan.FromSeconds(5));
                keeper = tvKeeper;
                _ = RefreshTvAppAsync();
            }

            sleep.Begin();
            IsRunning = true;
            _ = WatchRunningGameAsync();
            UpdateTroubleClocks();
        }
        finally
        {
            IsStarting = false;
        }
    }

    // --- Oyun profili önerisi ---

    /// <summary>Son turda eşleşen paket; paket iki turda üst üste eşleşirse profil önerisine sayılır.</summary>
    private string? lastMatchedPack;
    /// <summary>Bu oturumda önerilmiş profiller; aynı profil bir kez önerilir.</summary>
    private readonly HashSet<string> suggestedProfiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Oynanan oyun bilindi (PS5'in bildirdiği ya da Xbox pencere başlığından); profili varsa önerilir.</summary>
    public void NoteGame(RunningGame? game) => Suggest(GameProfiles.Match(game, null));

    /// <summary>Oyun paketi seçildi ya da tanındı; o pakete bağlı profil varsa önerilir.</summary>
    public void NotePack(string? packId) => Suggest(GameProfiles.MatchPack(packId));

    /// <summary>
    /// Profil seçili değilken bulunan profili arayüze önerir (<see cref="ProfileSuggested"/>); reddedilmiş ya da bu
    /// oturumda zaten önerilmiş profil önerilmez.
    /// </summary>
    private void Suggest(GameProfile? found)
    {
        if (settings.GameProfile is not null || found is not { } profile) return;
        if (settings.DismissedProfiles?.Contains(profile.Id, StringComparer.OrdinalIgnoreCase) == true) return;
        lock (suggestedProfiles)
        {
            if (!suggestedProfiles.Add(profile.Id)) return;
        }
        SubtitleLog.Write($"profil önerildi: {profile.Name}");
        post(() => ProfileSuggested?.Invoke(profile));
    }

    /// <summary>Önerilen profil kabul edildi: seçilir (altyazı bölgesi profile göre ayarlanır).</summary>
    public void AcceptProfile(string id) => Settings = Settings.WithGameProfile(id);

    /// <summary>Önerilen profil reddedildi; bir daha önerilmez.</summary>
    public void DismissProfile(string id)
    {
        if (Settings.DismissedProfiles?.Contains(id, StringComparer.OrdinalIgnoreCase) == true) return;
        Settings = Settings with { DismissedProfiles = [.. Settings.DismissedProfiles ?? [], id] };
    }

    /// <summary>PS5'e çalışan oyunu sorma aralığı (soru PS5'i uyandırmaz).</summary>
    public static readonly TimeSpan RunningGameEvery = TimeSpan.FromSeconds(45);
    private int watchingGame;

    /// <summary>
    /// Çeviri açıkken PS5'e hangi oyunun çalıştığı sorulur: paketi varsa elle seçim yokken o paket ilk satırdan kullanılır,
    /// adı yapay zekâya bağlam olarak gider (CouchSubs d44bfe2'deki gibi, yerel kütüphane yerine doğrudan keşif sorusuyla).
    /// </summary>
    private async Task WatchRunningGameAsync()
    {
        if (Interlocked.Exchange(ref watchingGame, 1) == 1) return;
        try
        {
            while (isRunning)
            {
                // Xbox kaynağında oyun pencere başlığından okunur; kayıtlı PS5'in yanıtı onu ezmemeli
                if (settings.VideoSource != VideoSourceType.Xbox && console is { Host.Length: > 0 } target &&
                    await Ps5Status.QueryAsync(target.Host, TimeSpan.FromSeconds(2)).ConfigureAwait(false) is { } info)
                {
                    var pm = CommunityPatchManager.Shared;
                    // Havuz satırları oyunun kimliği ve adıyla gider; paket hazırlarken oyunlar ayrılır.
                    ps5Game = info.Game;
                    NoteGame(info.Game);
                    if (pm.SetRunningGame(info.Game))
                        SubtitleLog.Write(info.Game is { } game
                            ? $"PS5'te çalışan oyun: {game.Name} ({game.TitleId}){(pm.DetectedGameId is { } id ? $", paket: {id}" : ", paketi yok")}"
                            : "PS5'te oyun çalışmıyor");
                }
                // Xbox'ta oyun pencere başlığından tanınır.
                if (settings.VideoSource == VideoSourceType.Xbox) NoteGame(CommunityPatchManager.Shared.RunningGame);
                // Paketten profil önerisi: elle seçilen ya da tanınan paket hemen, satırlardan eşleşen paket ancak iki
                // turda üst üste eşleşirse (tek bir genel satırın başka oyunun paketine düşmesi profil önermesin).
                var patches = CommunityPatchManager.Shared;
                var matched = patches.MatchedGameId;
                NotePack(patches.SelectedGameId ?? patches.DetectedGameId ?? (matched is not null && matched == lastMatchedPack ? matched : null));
                lastMatchedPack = matched;
                await Task.Delay(RunningGameEvery).ConfigureAwait(false);
            }
        }
        catch { /* ağ hatası çeviriyi etkilemez */ }
        finally { Volatile.Write(ref watchingGame, 0); }
    }

    public void Stop()
    {
        session?.Stop();
        session?.Dispose();
        session = null;
        keeper?.Stop();
        keeper = null;
        pipeline?.Reset();
        pipeline = null;
        regionWatcher?.Reset();
        regionWatcher = null;
        menuWatcher?.Reset();
        // Yeni "Başlat" eski oturumdan kalan (belki takılmış) okumayı beklemeden temiz başlar.
        frameGate.Reset();
        activeReader = null;
        screenWork?.Cancel();
        screenWork = null;
        if (DateTime.UtcNow < screenShownUntil) server.ClearScreen();
        screenShownUntil = default;
        SubtitlesPaused = false;
        post(() => SubtitlesCleared?.Invoke());
        ActiveSourceLanguage = null;
        StopDubber();
        if (isRunning) sleep.End();
        IsRunning = false;
        LastFrame = null;
        LastSource = "";
        MetricsText = "";
        LastTranslation = "";
        SessionState = SessionState.Disconnected(DisconnectKind.Stopped);
        UpdateTroubleClocks();
        firewallRuleSeen = false;
        ClearFirewallPrompt();
    }

    /// <summary>Görüntü giriş kaynağı (Remote Play, Yakalama Kartı, Masaüstü) değişince akışı anında yeniden başlatır.</summary>
    public void RestartStream()
    {
        if (!isRunning) return;
        session?.Stop();
        session?.Dispose();
        session = null;
        LastFrame = null;

        var stream = MakeSessionStream();
        stream.StateChanged += state => post(() => SessionStateChanged(state));
        stream.ConsoleMoved += moved => post(() => ConsoleMoved(moved));
        stream.FrameReceived += HandleFrame;
        stream.Start();
        session = stream;
    }

    /// <summary>Bilgisayar uykudan uyanınca bağlantıları hemen yenile.</summary>
    public void SystemResumed()
    {
        session?.ReconnectNow();
        keeper?.Reconnect();
    }

    /// <summary>Çeviri başlamamışken bağlı olmamak bir sorun değildir; nokta gri kalır.</summary>
    public static StatusTone Ps5ToneFor(SessionState state, bool running) =>
        state.Phase == SessionPhase.Streaming ? StatusTone.Good : running ? StatusTone.Warning : StatusTone.Idle;

    public static StatusTone TvToneFor(int clients, bool running) =>
        clients > 0 ? StatusTone.Good : running ? StatusTone.Warning : StatusTone.Idle;

    /// <summary>PS5 durumunun kullanıcıya gösterilecek metni.</summary>
    public static string StatusText(SessionState state, bool running, Localizer text)
    {
        switch (state.Phase)
        {
            case SessionPhase.Streaming: return text["Connected"];
            case SessionPhase.Connecting: return text["Connecting…"];
        }
        if (!running) return text["Not connected"];
        return text[state.Reason?.Kind switch
        {
            DisconnectKind.ConsoleAsleep => "Turn on your PS5",
            DisconnectKind.InUse => "Remote Play is in use on another device",
            DisconnectKind.Refused => "The PS5 refused the connection. Set up the PS5 again.",
            DisconnectKind.LoginPasscode => "The second user has a login passcode on the PS5. Turn it off in Settings › Users and Accounts.",
            // Eskiden "Yeniden bağlanılıyor…" diye sonsuza kadar deneniyordu (CouchSubs 1e02870).
            DisconnectKind.RegistrationInvalid => "The PS5 didn't accept this pairing. Pair the PS5 again with the second account in Settings.",
            _ => "Reconnecting…",
        }];
    }

    public void Dispose()
    {
        if (services.Xbox is { } xbox) xbox.TokenUpdated -= OnXboxTokenUpdated;
        Stop();
        menuWatcher?.Dispose();
        if (services.Xbox is IDisposable disposableXbox) disposableXbox.Dispose();
        server.Dispose();
        poolTimer?.Dispose();
        // Kapanırken kuyruk bir kez daha gönderilir; en çok birkaç saniye beklenir.
        if (services.Pool is { } pool)
        {
            try { pool.FlushAsync().Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException) { }
            pool.Save();
        }
    }

    // --- İç işleyiş ---

    /// <summary>Okuma hattını güncel dillerle (yeniden) kurar.</summary>
    private void MakePipeline()
    {
        pipeline?.Reset();
        pipeline = null;
        // Ek bölge okuyucusu da yeni dil ve motorla yeniden kurulur.
        regionWatcher?.Reset();
        regionWatcher = null;
        menuWatcher?.Reset();
        // Telefon çevirmeni de yeni motorla kurulur; eski dildeki çeviriler atılır.
        phoneTranslator = null;
        phoneCache.Clear();
        phoneWatcher.Reset();
        phoneSession?.Reset();
        Volatile.Write(ref phoneArea, null);
        // Eski hatta süren okuma beklenmez; yeni hat ilk karesini hemen alır.
        frameGate.Reset();
        ActiveSourceLanguage = settings.SourceLanguage;
        var reader = services.MakeSubtitleReader(settings.SourceLanguage);
        activeReader = reader;
        OcrMissing = reader is null || !services.HasOcrLanguage(settings.SourceLanguage);
        if (reader is null) return;
        // Art arda altyazılara bölünen cümle bütün olarak çevrilir (hangi motor seçilirse seçilsin).
        // Kısa ünlemler ("Well?", "Hurry!") İngilizceden Türkçeye hazır karşılıkla çevrilir; çevirmenler bağlamsız kısa
        // satırı sözlük anlamıyla çeviriyordu ("Kuyu?", "Acele etmek!").
        var phrasebook = settings.SourceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase) &&
                         settings.TargetLanguage.StartsWith("tr", StringComparison.OrdinalIgnoreCase)
            ? ShortPhrases.Translate
            : (Func<string, string?>?)null;
        // Konuşmacı adları: Windows'un okuyucusu bazı adları hep aynı biçimde bozuyor ("Aloy" → "Alou"); adı henüz
        // doğrulanmamış satırı güçlü okuyucu da okur, onun okuduğu ad doğru ad sayılır.
        var names = new SpeakerNames();
        if (reader is HybridReader hybrid)
        {
            hybrid.NeedsStrong = names.NeedsCheck;
            hybrid.StrongRead = names.Confirm;
        }
        // Yedek okuyucu (aynı nesne dönerse yedek yoktur): asıl okuyucu boş okuyunca derin okumayı hat onunla yapar. O da
        // konuşmacı adlarını aynı biçimde doğrular; yedek varken asıl okuyucu boş karede ayrıca yoklama yapmaz.
        var spare = services.MakeSubtitleReader(settings.SourceLanguage);
        if (spare == reader) spare = null;
        if (spare is HybridReader spareHybrid)
        {
            spareHybrid.NeedsStrong = names.NeedsCheck;
            spareHybrid.StrongRead = names.Confirm;
        }
        if (reader is HybridReader probing && spare is not null) probing.ProbeWhenEmpty = false;
        // (Önce cihaz üstü çeviri gösterip Gemini'ninkini sonra yerine koyma denendi: ekrandaki yazının değişmesi
        // kullanıcıya göre mantıklı değildi; Gemini seçiliyse çeviri yine doğrudan Gemini'den gelir. Hattın Upgrader'ı kaldı.)
        var built = new SubtitlePipeline(reader, new ContinuationTranslator(new NumberGuardTranslator(MakeTranslator()), looksMisread: text => SubtitlePipeline.ExtraMisreadCheck?.Invoke(text) ?? false)
        {
            Phrasebook = phrasebook,
            Names = names,
            // GTA 6 profilinde konuşmacı adı Türkçede rolüyle yazılır (profilin ad → rol listesinden).
            SpeakerRole = label => settings.TargetLanguage == "tr" && settings.Gta6.SpeakerNames ? settings.ActiveProfile?.SpeakerRole(label) : null,
        }, server, new ReadScheduler());
        // Paket yalnız oynanan oyunun paketiyse kullanılır (başka oyunun genel satırları yanlış çeviri basıyordu).
        var packGate = new PackGate();
        // Her çeviri dilinin kendi paketleri var (Türkçe, Arapça): paketi olmayan dilde paket aranmaz. Pakette bulunmayan
        // satır ortak havuza yalnız Türkçede sunulur (havuz Türkçe paketler için).
        if (PackLanguage is { } packLanguage) CommunityPatchManager.Shared.SetPackLanguage(packLanguage);
        if (PackLanguage is not null)
        {
            if (TurkishExtras) built.PackMissed += OfferToPool;
            // Oyun elle seçildiyse paket ilk satırdan kullanılır (oyunun tanınması beklenmez).
            built.PackLookup = text => GameKnown
                ? CommunityPatchManager.Shared.Match(text)
                : packGate.Filter(text, CommunityPatchManager.Shared.Match(text));
            // Pakette bulunan satır okuyucu için bilinen satırdır.
            if (reader is HybridReader known) known.Known = text => built.PackLookup?.Invoke(text) is not null;
        }
        built.SpareReader = spare;
        // Paket beklemesi kısa tutulur: 1.5.1'deki 300 / 800 ms her satıra gecikme ekliyordu. Tam cümle zaten
        // beklemez; yarım görünen satır ve bozuk görünen okuma yalnız daha iyisine fırsat verecek kadar bekler.
        // (Başka oyunların paketleri genel satırlarda ("Leave me alone!") isabet verdiği için isabete göre ayarlanmaz.)
        // Bozuk okuma (yazım denetimine göre gerçek olmayan sözcük içeren satır) biraz daha uzun bekler: hareketli
        // sahnede düzgün okuma çoğunlukla yarım saniye içinde geliyor; temiz satır bundan etkilenmez.
        built.CleanWait = 150;
        built.PackWait = 450;
        built.EnglishSource = settings.SourceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase);
        built.SkipsTurkish = Languages.IsTurkish(settings.TargetLanguage);
        // Aynı okuma yinelenirse (yazı tanıma satırı hep böyle okuyor) beklemenin kalanı atlanır.
        built.SettledRelease = SubtitlePipeline.SettledAfterMs;
        built.TidySpeakersAndHeadings = true;
        // Otomatik algılamada şerit sert bir kırpma değildir: şeridin çevresi geniş okunur, şeritteki satırlar ve onlara
        // bitişik satırlar altyazıdır (üç dört satıra uzayan altyazının alt satırı kesiliyordu).
        // Şeride düşen arayüz yazısı (envanter çubuğu, savaş günlüğü) kısa sürede aynen yinelenir ve cümle gibi
        // bitmez; üç kez çevrildikten sonra bir süre okunmaz.
        var repeats = new RepeatedText();
        built.LineFilter = (read, area) => WithoutGarbageLines(repeats.Without(WithoutWatchedAreas(settings.AutoRegion
            ? autoBand is { } band ? SubtitleFinder.Grow(read, area, (band.Item1, band.Item2)) : WithoutOffCenterLines(read, area)
            : read, area, settings.ActiveProfile is null ? WithPhone(settings.SubtitleExclusions()) : settings.SubtitleExclusions())));
        // Profil seçiliyken pakette bulunan satır altyazı sayılır.
        built.KnownLine = text => settings.ActiveProfile is not null && built.PackLookup?.Invoke(text) is not null;
        // Profil seçiliyken telefondaki ve telefona benzeyen satırlar, yol tarifi ve az önce telefonda görülen yazı altyazı
        // değildir.
        var phoneLines = built.LineFilter;
        built.LineFilter = (read, area) =>
        {
            if (settings.ActiveProfile is null) return phoneLines(read, area);
            read = WithoutPhoneLikeLines(WithoutPhoneCandidate(read, area), area);
            if (read.Lines.Any(line => Gta6Text.IsDirections(line.Text)))
                read = new Reading(read.Lines.Where(line => !Gta6Text.IsDirections(line.Text)));
            return phoneLines(read.Lines.Any(line => IsPhoneText(line.Text)) ? new Reading(read.Lines.Where(line => !IsPhoneText(line.Text))) : read, area);
        };
        // Oyun sahnesindeki yazılar (tabela, ekran) altyazı değildir (GTA 6 seçeneği).
        var sceneLines = built.LineFilter;
        built.LineFilter = (read, area) => settings.ActiveProfile is not null && settings.Gta6.SceneFilter ? sceneLines(SceneText.Without(read, area), area) : sceneLines(read, area);
        // Açık GTA menüsünün içindeki yazılar menü olarak ayrıca çevrilir; altyazı sayılmaz.
        var menuLines = built.LineFilter;
        built.LineFilter = (read, area) => WithoutMenuLines(menuLines(read, area), area);
        built.PairShown += (source, _) =>
        {
            if (repeats.Note(source) is { } blocked) SubtitleLog.Write($"arayüz yazısı: {SubtitleLog.Excerpt(blocked)} yineleniyor, artık çevrilmeyecek");
        };
        // Cümlenin başı okunamamış parça ("bad at surrendering.") bozuk okumadır: tamamı gelsin diye bekletilir;
        // çok kısaysa ya da sözcüklerinin çoğu gerçek değilse hiç çevrilmez.
        var misread = built.LooksMisread;
        // Oyun her satırda konuşmacı adı gösteriyorsa (son üç satır adlı geldiyse) adsız okunan satır büyük olasılıkla
        // adı kaçırılmış okumadır: adlı okuması gelsin diye kısa süre bekletilir (aynı satır önce adsız sonra adlı
        // iki kez gösteriliyordu).
        var speakerStreak = 0;
        built.LooksMisread = text => misread(text) || Misspelling.IsOrphanFragment(text, built.LastPair?.Source) || LooksLikeFragment(text) ||
            (Volatile.Read(ref speakerStreak) >= 3 && !text.Contains('\n') && !HasSpeakerLabel(text));
        built.PairShown += (source, _) =>
        {
            if (HasSpeakerLabel(source)) Interlocked.Increment(ref speakerStreak);
            else Volatile.Write(ref speakerStreak, 0);
        };
        built.IsGarbage = text => (SubtitlePipeline.ExtraGarbageCheck?.Invoke(text) ?? false) ||
            (Misspelling.IsOrphanFragment(text, built.LastPair?.Source) && text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= 3);
        // Altyazı günlüğü (altyazi.log): okunan satırlar ve akıbetleri; gösterilen çevirinin kendisi de yazılır.
        built.Log = SubtitleLog.Write;
        built.MetricsReady += metrics => post(() => MetricsText = metrics.Summary(text));
        built.PairShown += (source, translation) =>
        {
            SubtitleLog.Write($"çeviri: {SubtitleLog.Excerpt(source)} ⇒ {SubtitleLog.Excerpt(translation)}");
            var box = built.LastBox;
            var origin = built.LastOrigin == "paket" ? LineOrigin.Pack : LineOrigin.Engine;
            var ms = RegionTranslation.DisplayMilliseconds(translation);
            post(() =>
            {
                LastSource = source;
                LastTranslation = translation;
                AddToHistory(source, translation, origin);
                if (box is not null) lastSubtitleBox = box;
                var targetBox = box ?? lastSubtitleBox ?? (ActiveRegion is { } r
                    ? new TextBox(r.Left, r.Top, r.Right, r.Bottom)
                    : null);
                LiveSubtitleShown?.Invoke(translation, ms, targetBox);
            });
        };
        // Model bu arada inmiş olabilir; her çeviri sonucu durumu günceller.
        built.TranslationResult += error => post(() => TranslatorStatus = error ?? TranslatorStatus.Ready);
        built.SpeechReady += lines => post(() => Speak(lines));
        pipeline = built;
        UpdateRegionWatcher();
    }

    private RegionWatcher? regionWatcher;
    /// <summary>Ek alanın okuyucusu (tuş simgelerinin kumandası ayarlanır).</summary>
    private IIconReader? regionReader;

    /// <summary>Ek alanın çevirisi TV'ye gittiğinde (kimlik, metin, yer, satır yüksekliği); bilgisayardaki pencere de gösterir.</summary>
    public event Action<string, string, TextBox?, double?>? RegionShown;
    /// <summary>GTA 6 telefonunun çevirisi bilgisayardaki pencerede de gösterilsin; null: telefon kapandı.</summary>
    public event Action<PhonePanelView?>? PhoneShown;
    /// <summary>Ek alan kutuları kalktı.</summary>
    public event Action? RegionsCleared;
    /// <summary>Telefon mesajı kartının çevirisi bilgisayardaki pencerede de gösterilsin; null: kart kalktı.</summary>
    public event Action<ChatView?>? ChatShown;
    /// <summary>GTA menüsünün çevirisi (JSON, TV'ye gidenin aynısı) bilgisayarda da gösterilsin; null: menü kapandı.</summary>
    public event Action<string?>? MenuShown;
    /// <summary>Ekranın altındaki tuş ipuçlarının çevirisi bilgisayarda da gösterilsin (boş liste: ipucu kalktı).</summary>
    public event Action<IReadOnlyList<ButtonHint>>? HintsShown;

    /// <summary>Ek alanın çevirisini hem TV'ye / OBS'ye hem bilgisayardaki pencereye iletir.</summary>
    private sealed class RegionFanout(AppController owner) : IRegionSender
    {
        public void SendRegion(string id, string text, TextBox? box, double? lineHeight = null)
        {
            owner.server.SendRegion(id, text, box, lineHeight);
            // Telefon mesajı kartı TV'de ve bilgisayarda ayrıca oyundaki gibi bir sohbet balonu olarak da gösterilir.
            if (id == "phone_message") owner.SendChat(text, lineHeight);
            owner.post(() => owner.RegionShown?.Invoke(id, text, box, lineHeight));
        }

        public void ClearRegions()
        {
            owner.server.ClearRegions();
            owner.post(() => owner.RegionsCleared?.Invoke());
        }
    }

    /// <summary>
    /// Sürekli okunan ek bölgelerin okuyucusu gerekiyorsa kurulur, gerekmiyorsa kaldırılır (kutuları TV'den kalkar).
    /// Kendi yazı tanıma motoru vardır: aynı motor iki okumayı birden yapamaz, ek bölge okuması altyazıyı bekletmesin.
    /// Paketler altyazıyla aynıdır; ek bölge satırları havuza gönderilmez (CouchSubs / Nino ile aynı).
    /// </summary>
    private void UpdateRegionWatcher()
    {
        if (regionWatcher is null) regionReader = null;
        if (pipeline is null || subtitlesPaused || settings.WatchedAreas().Count == 0)
        {
            regionWatcher?.Reset();
            regionWatcher = null;
            return;
        }
        if (regionWatcher is null)
        {
            if (services.MakeReader(settings.SourceLanguage) is not { } reader) return;
            // Ek alanın kendi okuyucusu kumanda simgelerini görüntüden tanır ("Hold ✕ to climb" → "Tırmanmak için ✕ basılı
            // tut"). Ana altyazının okuyucusu bundan etkilenmez. Tuş ipuçları ek alanda tutulmaz: ekranın altındaki tuş
            // ipuçları ayrıca okunup çevrilir (TryReadHints).
            if (reader is IIconReader) ((IIconReader)reader).ReadsIcons = true;
            regionReader = reader as IIconReader;
            regionWatcher = new RegionWatcher(reader, MakeTranslator(), new RegionFanout(this)) { Log = SubtitleLog.Write, KeepsPrompts = false, PrefetchesTranslations = true };
            // Ek alana düşen altyazı satırı (konuşmacı adlı ya da o an gösterilen altyazıya benzeyen) ek alanda çevrilmez:
            // altyazı alta kadar uzayınca son satırı görev alanında gri kutuda da gösteriliyordu.
            regionWatcher.SkipLine = text => HasSpeakerLabel(text) ||
                (pipeline?.LastPair is { } shown && TextMatch.IsSimilar(TextMatch.Normalize(shown.Source), TextMatch.Normalize(text), 0.8)) ||
                // Uzun altyazı satırının alana taşan ucu ("ot it?", "nd..."): kısa da olsa altyazının içinde geçiyorsa atlanır.
                (pipeline?.LastPair is { } last && TextMatch.Normalize(text) is { Length: >= 3 } part &&
                 TextMatch.Normalize(last.Source).Contains(part, StringComparison.Ordinal));
        }
        // GTA 6 alanları: ipucu kutusunun yalnız ipucu bloğu okunur; telefon mesajı kartında arama kartı çevrilmez, kartın
        // süsleri ve satır başındaki simge atılır (kalan satırlar sohbet balonu için saklanır).
        regionWatcher.ShapeReading = (area, reading) => area.Id switch
        {
            "help" => Gta6Text.TipBlock(reading),
            "phone_message" when Gta6Text.IsCallCard(reading) => Reading.Empty,
            "phone_message" => NoteCard(new Reading([
                    .. reading.Lines.Where(line => !Gta6Text.IsMessageCardNoise(line.Text))
                        .Select(line => line with { Text = Gta6Text.WithoutLeadingIcon(line.Text) }),
                ])),
            _ => reading,
        };
        // Açık menünün içine düşen satırlar ek alanda da çevrilmez (telefon mesajı kartı menüyle örtüşmez).
        var shapeReading = regionWatcher.ShapeReading;
        regionWatcher.ShapeReading = (area, reading) => shapeReading(area, area.Id == "phone_message" ? reading
            : WithoutMenuLines(reading, new TextBox(area.Region.Left, area.Region.Top, area.Region.Right, area.Region.Bottom)));
        // Mesaj kartının ilk satırı aşağıdaysa kartın üstü kırpılmış olabilir: kartın üstündeki şerit yeniden okunur.
        regionWatcher.RetryStrip = (area, reading) =>
            area.Id == "phone_message" && reading.Lines.Count > 0 && reading.Lines[0].Box is { } first && first.Top > 0.25 && first.Top > 0.08
                ? new CropRegion(0, first.Top - 0.02, 0.125, 0.625)
                : null;
        // Mesaj kartındaki gönderen adı çevrilmez.
        regionWatcher.KeepAsIs = (area, paragraph) => area.Id == "phone_message" && Gta6Text.IsSenderName(paragraph);
        // Tuş simgelerinin kumandası: seçim ya da kaynak değişince Otomatik karar sıfırlanır (okuyucu kendisi bakar).
        if (regionReader is not null) regionReader.ButtonLayout = settings.EffectiveButtonLayout;
        // Görev yazısı gibi kısa satırlar başka oyunların paketlerinde de geçer: paket yalnız oyun bilindiğinde kullanılır.
        // Tuş çubuğundaki komutlar ("OPEN ✕", "PUT DOWN ○") sözlükten, simgeleriyle; motora gitmez.
        var turkish = TurkishExtras;
        regionWatcher.PackLookup = PackLanguage is not null
            ? text => turkish && UiPrompts.Translate(text) is { } command ? new PackMatch(command, [])
                : GameKnown ? CommunityPatchManager.Shared.Match(text) : null
            : null;
    }

    /// <summary>
    /// Altyazı değişirken bir anlığına okunan parça gibi mi: konuşmacı adsız tek satır ve ya tek sözcük ("Yeah?",
    /// "Sit?") ya da en çok üç sözcük olup cümlenin ortasından başlıyor (",to me.", "pin Ito me."). Böyle okuma bozuk
    /// sayılır: kısa süre bekletilir, ardından tam satır gelirse atılır, gelmezse her zamanki gibi çevrilir.
    /// </summary>
    public static bool LooksLikeFragment(string text)
    {
        var line = text.Trim();
        if (line.Length == 0 || line.Contains('\n') || HasSpeakerLabel(line)) return false;
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(word => word.Any(char.IsLetter));
        if (words == 1) return true;
        if (words > 3) return false;
        var first = line.FirstOrDefault(char.IsLetter);
        return char.IsLower(first) || ",;.:-'".Contains(line[0]);
    }

    /// <summary>
    /// Birden çok satırlı okumadan okunamayan satırları çıkarır (yazı belirirken ikinci satır "wee eats etic lid entia"
    /// okunuyor ve okunan her bozuk hâli ayrı çeviri olarak gösteriliyordu). Hiç düzgün satır yoksa okuma olduğu gibi
    /// kalır; bütünüyle bozuk okumayı okuma hattının kendi denetimi ele alır.
    /// </summary>
    /// <summary>
    /// Altyazının yeri henüz öğrenilmeden geniş alan okunur; orada ekranın ortasından belirgin biçimde uzaktaki satırlar
    /// (sol üstteki görev yazısı "Activate the statues", köşe göstergeleri) altyazı sayılmaz.
    /// </summary>
    public static Reading WithoutOffCenterLines(Reading reading, TextBox area)
    {
        if (reading.Lines.Count == 0) return reading;
        var kept = reading.Lines.Where(line => line.Box is not { } box ||
            Math.Abs((box.PlacedIn(area).Left + box.PlacedIn(area).Right) / 2 - 0.5) <= 0.2).ToList();
        return kept.Count == reading.Lines.Count ? reading : new Reading(kept);
    }

    /// <summary>
    /// Zemindeki dokudan ya da filigrandan okunan, tek "sözcüklük", tümü büyük harfli ve gerçek sözcük olmayan satır
    /// ("IETTET", "HIITIIE"). Büyük harfli gerçek sözcük ("NO!", "RUN") ve kısaltmalar (en çok 3 harf) kalır.
    /// </summary>
    public static bool IsCapsJunk(string text, Func<string, bool>? isWord)
    {
        var token = text.Trim().Trim('.', ',', '!', '?', '-', '•', '\'', '"');
        if (token.Length < 4 || token.Contains(' ') || !token.All(char.IsUpper)) return false;
        return isWord is null ? !"AEIOU".Any(token.Contains) || token.Distinct().Count() * 2 <= token.Length : !isWord(token.ToLowerInvariant());
    }

    private static Reading WithoutGarbageLines(Reading reading)
    {
        if (reading.Lines.Count < 2 || SubtitlePipeline.ExtraGarbageCheck is not { } garbage) return reading;
        var word = SubtitlePipeline.ExtraWordCheck;
        var kept = reading.Lines.Where(line => !garbage(line.Text) && !IsCapsJunk(line.Text, word)).ToList();
        return kept.Count == reading.Lines.Count || kept.Count == 0 ? reading : new Reading(kept);
    }

    /// <summary>Satır "Ad: söz" biçiminde mi (ad büyük harfle başlar, en çok üç sözcüktür).</summary>
    private static bool HasSpeakerLabel(string text)
    {
        var line = text.TrimStart();
        var colon = line.IndexOf(": ", StringComparison.Ordinal);
        // "&" sözcük sayılmaz: iki kişinin birlikte konuştuğu satır ("A & B: …") da adlıdır.
        return colon is >= 2 and <= 30 && char.IsUpper(line[0]) && line[..colon].Split(' ').Count(word => word != "&") <= 3 &&
               line[..colon].All(c => char.IsLetter(c) || c is ' ' or '-' or '.' or '\'' or '’' or '&');
    }

    /// <summary>
    /// Sürekli okunan ek alanların içine düşen satırlar altyazı değildir (GTA 6'da altyazı şeridi %76–100, alttaki görev
    /// yazısı %94–97: görev yazısı altyazı gibi de çevriliyordu). Satırın ortası bir ek alanın içindeyse atılır.
    /// </summary>
    public static Reading WithoutWatchedAreas(Reading reading, TextBox area, IReadOnlyList<WatchedArea> watched)
    {
        if (watched.Count == 0 || reading.Lines.Count == 0) return reading;
        var kept = reading.Lines.Where(line => line.Box is not { } box || !watched.Any(w =>
        {
            var placed = box.PlacedIn(area);
            double cx = (placed.Left + placed.Right) / 2, cy = (placed.Top + placed.Bottom) / 2;
            return cx >= w.Region.Left && cx <= w.Region.Right && cy >= w.Region.Top && cy <= w.Region.Bottom;
        })).ToList();
        return kept.Count == reading.Lines.Count ? reading : new Reading(kept);
    }

    /// <summary>
    /// Altyazı değişirken bir anlığına okunan parça gibi mi: konuşmacı adsız tek satır ve ya tek sözcük ("Yeah?",
    /// "Sit?") ya da en çok üç sözcük olup cümlenin ortasından başlıyor (",to me.", "pin Ito me."). Böyle okuma bozuk
    /// sayılır: kısa süre bekletilir, ardından tam satır gelirse atılır, gelmezse her zamanki gibi çevrilir.
    /// </summary>
    public static bool LooksLikeFragment(string text)
    {
        var line = text.Trim();
        if (line.Length == 0 || line.Contains('\n') || HasSpeakerLabel(line)) return false;
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(word => word.Any(char.IsLetter));
        if (words == 1) return true;
        if (words > 3) return false;
        var first = line.FirstOrDefault(char.IsLetter);
        return char.IsLower(first) || ",;.:-'".Contains(line[0]);
    }

    /// <summary>
    /// Birden çok satırlı okumadan okunamayan satırları çıkarır (yazı belirirken ikinci satır "wee eats etic lid entia"
    /// okunuyor ve okunan her bozuk hâli ayrı çeviri olarak gösteriliyordu). Hiç düzgün satır yoksa okuma olduğu gibi
    /// kalır; bütünüyle bozuk okumayı okuma hattının kendi denetimi ele alır.
    /// </summary>
    /// <summary>
    /// Altyazının yeri henüz öğrenilmeden geniş alan okunur; orada ekranın ortasından belirgin biçimde uzaktaki satırlar
    /// (sol üstteki görev yazısı "Activate the statues", köşe göstergeleri) altyazı sayılmaz.
    /// </summary>
    public static Reading WithoutOffCenterLines(Reading reading, TextBox area)
    {
        if (reading.Lines.Count == 0) return reading;
        var kept = reading.Lines.Where(line => line.Box is not { } box ||
            Math.Abs((box.PlacedIn(area).Left + box.PlacedIn(area).Right) / 2 - 0.5) <= 0.2).ToList();
        return kept.Count == reading.Lines.Count ? reading : new Reading(kept);
    }

    /// <summary>
    /// Zemindeki dokudan ya da filigrandan okunan, tek "sözcüklük", tümü büyük harfli ve gerçek sözcük olmayan satır
    /// ("IETTET", "HIITIIE"). Büyük harfli gerçek sözcük ("NO!", "RUN") ve kısaltmalar (en çok 3 harf) kalır.
    /// </summary>
    public static bool IsCapsJunk(string text, Func<string, bool>? isWord)
    {
        var token = text.Trim().Trim('.', ',', '!', '?', '-', '•', '\'', '"');
        if (token.Length < 4 || token.Contains(' ') || !token.All(char.IsUpper)) return false;
        return isWord is null ? !"AEIOU".Any(token.Contains) || token.Distinct().Count() * 2 <= token.Length : !isWord(token.ToLowerInvariant());
    }

    private static Reading WithoutGarbageLines(Reading reading)
    {
        if (reading.Lines.Count < 2 || SubtitlePipeline.ExtraGarbageCheck is not { } garbage) return reading;
        var word = SubtitlePipeline.ExtraWordCheck;
        var kept = reading.Lines.Where(line => !garbage(line.Text) && !IsCapsJunk(line.Text, word)).ToList();
        return kept.Count == reading.Lines.Count || kept.Count == 0 ? reading : new Reading(kept);
    }

    /// <summary>Satır "Ad: söz" biçiminde mi (ad büyük harfle başlar, en çok üç sözcüktür).</summary>
    private static bool HasSpeakerLabel(string text)
    {
        var line = text.TrimStart();
        var colon = line.IndexOf(": ", StringComparison.Ordinal);
        return colon is >= 2 and <= 30 && char.IsUpper(line[0]) && line[..colon].Split(' ').Length <= 3 &&
               line[..colon].All(c => char.IsLetter(c) || c is ' ' or '-' or '.' or '\'' or '’');
    }

    private ITextTranslator MakeTranslator()
    {
        var local = MakeLocalTranslator();

        if (settings.Engine == TranslationEngine.Gemini && HasGeminiKey)
        {
            if (store.Load<string>(StoreKeys.GeminiKey) is { Length: > 0 } key &&
                services.MakeGeminiTranslator(key, local is UnavailableTranslator ? null : local, settings.SourceLanguage, settings.TargetLanguage) is { } gemini)
            {
                return gemini;
            }
        }
        else if (settings.Engine == TranslationEngine.DeepL && HasDeepLKey)
        {
            if (store.Load<string>(StoreKeys.DeepLKey) is { Length: > 0 } key &&
                services.MakeOnlineTranslator(key, local is UnavailableTranslator ? null : local, settings.SourceLanguage, settings.TargetLanguage) is { } online)
            {
                return online;
            }
        }

        return local;
    }

    private ITextTranslator MakeLocalTranslator()
    {
        var translation = services.Translation;
        var (source, target) = (settings.SourceLanguage, settings.TargetLanguage);
        translation.UseGpu = settings.UseGpu;
        return translation.Create(source, target);
    }

    /// <summary>Kayıtlı bir Google Gemini anahtarı var mı.</summary>
    public bool HasGeminiKey => store.Load<string>(StoreKeys.GeminiKey) is { Length: > 0 };

    /// <summary>Gemini anahtarını dener; geçerliyse kaydeder ve Gemini'yi aktif model yapar.</summary>
    public async Task<OnlineKeyCheck> SetGeminiKeyAsync(string key)
    {
        key = key.Trim();
        var check = await services.CheckGeminiKeyAsync(key);
        if (check.State is OnlineKeyState.Valid or OnlineKeyState.QuotaExceeded)
        {
            store.Save(StoreKeys.GeminiKey, key);
            Changed(nameof(HasGeminiKey));
            Settings = settings with { Engine = TranslationEngine.Gemini, OnlineTranslation = true };
            if (isRunning) MakePipeline();
            RefreshTranslatorStatus();
        }
        return check;
    }

    public void RemoveGeminiKey()
    {
        store.Remove(StoreKeys.GeminiKey);
        Changed(nameof(HasGeminiKey));
        Settings = settings with { Engine = TranslationEngine.DirectML };
        if (isRunning) MakePipeline();
        RefreshTranslatorStatus();
    }

    /// <summary>DeepL, seçili çeviri dilini destekliyorsa açılır (desteklemediği dilde ücretsiz motor çevirir).</summary>
    private bool OnlineTranslationActive =>
        settings.OnlineTranslation && Languages.Find(settings.TargetLanguage)?.DeepL is not null && HasDeepLKey;

    /// <summary>
    /// Türkçeye özgü parçalar (hazır oyun paketleri, terim sözlüğü, kısa ünlem karşılıkları, Türkçe dublaj) bu ayarlarla
    /// kullanılabilir mi: yalnız İngilizce oyun Türkçeye çevrilirken. Arayüz, başka dilde bunları gizler ya da açıklar.
    /// </summary>
    public bool TurkishExtras => settings.SourceLanguage.StartsWith("en", StringComparison.OrdinalIgnoreCase) && Languages.IsTurkish(settings.TargetLanguage);

    /// <summary>Paketi olan çeviri dilleri (sunucudaki paketlerin "lang" alanı).</summary>
    public static readonly IReadOnlySet<string> PackLanguages = new HashSet<string> { "tr", "ar" };

    /// <summary>Oyun paketlerinin dili: İngilizce oyun ve paketi olan bir çeviri dili; yoksa null (paket aranmaz).</summary>
    public static string? PackLanguageFor(string source, string target) =>
        source.StartsWith("en", StringComparison.OrdinalIgnoreCase) && Languages.Find(target)?.Code is { } code && PackLanguages.Contains(code) ? code : null;

    public string? PackLanguage => PackLanguageFor(settings.SourceLanguage, settings.TargetLanguage);

    /// <summary>
    /// Seçili motor seçili çeviri dilinde gerçekten çalışıyor mu; çalışmıyorsa çeviriyi Google yapar. Arayüz bunu söyler.
    /// </summary>
    public bool EngineCoversTarget => settings.Engine switch
    {
        TranslationEngine.DeepL => Languages.Find(settings.TargetLanguage)?.DeepL is not null,
        TranslationEngine.Gemini => true,
        // Yerel model yalnız İngilizce→Türkçedir
        _ => TurkishExtras,
    };

    /// <summary>Kayıtlı bir DeepL anahtarı var mı (anahtarın kendisi arayüze hiç dönmez).</summary>
    public bool HasDeepLKey => store.Load<string>(StoreKeys.DeepLKey) is { Length: > 0 };

    /// <summary>Anahtar denenir; geçerliyse (kotası bitmiş olsa da) şifreli depoya yazılır ve çevrimiçi çeviri açılır.</summary>
    public async Task<OnlineKeyCheck> SetDeepLKeyAsync(string key)
    {
        key = key.Trim();
        var check = await services.CheckOnlineKeyAsync(key);
        if (check.State is OnlineKeyState.Valid or OnlineKeyState.QuotaExceeded)
        {
            store.Save(StoreKeys.DeepLKey, key);
            Changed(nameof(HasDeepLKey));
            Settings = settings with { Engine = TranslationEngine.DeepL, OnlineTranslation = true };
            if (isRunning) MakePipeline();
            RefreshTranslatorStatus();
        }
        return check;
    }

    /// <summary>Kayıtlı anahtarın bu ayki kullanımı.</summary>
    public Task<OnlineKeyCheck> CheckDeepLKeyAsync() =>
        store.Load<string>(StoreKeys.DeepLKey) is { Length: > 0 } key ? services.CheckOnlineKeyAsync(key)
            : Task.FromResult(new OnlineKeyCheck(OnlineKeyState.Invalid));

    public void RemoveDeepLKey()
    {
        store.Remove(StoreKeys.DeepLKey);
        Changed(nameof(HasDeepLKey));
        Settings = settings with { Engine = TranslationEngine.DirectML, OnlineTranslation = false };
        if (isRunning) MakePipeline();
        RefreshTranslatorStatus();
    }

    private void RefreshTranslatorStatus()
    {
        TranslatorStatus = TranslatorStatus.Ready;
    }

    /// <summary>PS5'in adresi değişti: sonraki açılışlar yeni adresle başlasın.</summary>
    private void ConsoleMoved(RegisteredConsole moved)
    {
        if (console is null) return;
        console = moved;
        store.Save(StoreKeys.Console, moved);
        Changed(nameof(Console));
    }

    private void SessionStateChanged(SessionState state)
    {
        SessionState = state;
        UpdateTroubleClocks();
        // Bağlantı koptuysa TV'de eski altyazı kalmasın.
        if (state.Phase == SessionPhase.Disconnected)
        {
            pipeline?.Reset();
            regionWatcher?.Reset();
            server.Clear();
            dubber?.Stop();
        }
    }

    public void FeedFrame(Frame frame) => HandleFrame(frame);
    public void ClearLastFrame() => post(() => LastFrame = null);

    // --- GTA 6 telefon mesajı kartı ve menüler ---

    /// <summary>Sağ alttaki telefon mesajı kartını (bildirim) kareden kareye izler; anlık görünüp kaybolmalar sayılmaz.</summary>
    private readonly NotificationTracker notification = new();
    /// <summary>Şu an ekranda olan bildirim kartının yeri; yoksa null.</summary>
    private CropRegion? lastNotification;
    /// <summary>Kartın göründüğü an (kısa görünen kartları ayırmak için).</summary>
    private long notificationSince;
    /// <summary>Kısa görünüp kaybolan karttan sonra karenin bir kez daha kaydedileceği an; 0 ise yok.</summary>
    private long notificationRecheckAt;
    /// <summary>Kartın oyundaki zemin ve yazı rengi; sohbet balonu aynı renkte çizilir.</summary>
    private (string Background, string Foreground)? notificationColors;
    /// <summary>Kartın son okunan satırları (gönderen adının yerini bulmak için).</summary>
    private Reading? cardLines;
    private string? lastChatLogged;
    /// <summary>Sunucuya konan kart resimlerinin sayacı; resimler sekiz yuvada döner.</summary>
    private int chatImage;
    /// <summary>Kartın son görüldüğü kare (uygulama işaretinin resmi buradan kesilir).</summary>
    private Frame? notificationFrame;
    private GtaMenuWatcher? menuWatcher;
    private bool menuBlockedLogged;

    /// <summary>
    /// GTA menüsünün izleyicisi; ilk karede kurulur. Menü açılınca çevirisi TV'ye ve
    /// bilgisayara gider, kapanınca kalkar. Menü yazıları paketten, yoksa motordan çevrilir.
    /// </summary>
    private GtaMenuWatcher Menu => LazyInitializer.EnsureInitialized(ref menuWatcher, () => new GtaMenuWatcher(
        () => services.MakeReader(settings.SourceLanguage), MakeTranslator,
        text => PackLanguage is not null && GameKnown ? CommunityPatchManager.Shared.Match(text)?.Text : null,
        payload =>
        {
            server.SendMenu(payload);
            var json = JsonSerializer.Serialize(payload);
            post(() => MenuShown?.Invoke(json));
        },
        () =>
        {
            server.ClearMenu();
            post(() => MenuShown?.Invoke(null));
        },
        publishImage: png => server.PublishImage(png))
    {
        Culture = TargetCulture,
        Log = SubtitleLog.Write,
    });

    /// <summary>Resmi sunucuya koyar ve adresini döner (adres aynı yuvayı kullansa da "?v=" ile tarayıcı yenisini alır).</summary>
    private string PublishImage(byte[] png)
    {
        var path = $"/chat/{Interlocked.Increment(ref chatImage) % 8}.png";
        server.Publish(png, path, "image/png");
        return path + "?v=" + chatImage;
    }

    /// <summary>Kartın okunan satırları saklanır (bkz. <see cref="SendChat"/>); okuma olduğu gibi döner.</summary>
    private Reading NoteCard(Reading reading)
    {
        Volatile.Write(ref cardLines, reading);
        return reading;
    }

    /// <summary>
    /// Telefon mesajı kartının çevirisini oyundaki kartın yerinde, aynı renklerde bir sohbet balonu olarak TV'ye ve
    /// bilgisayara gönderir: ilk satır gönderen adıysa ayrı gösterilir, kartın uygulama işareti resim olarak eklenir.
    /// Metin boşsa ya da kart ekranda değilse balon kalkar.
    /// </summary>
    private void SendChat(string text, double? lineHeight)
    {
        if (text.Length == 0 || lastNotification is not { } card)
        {
            server.SendChat(null, "", null, null, null);
            post(() => ChatShown?.Invoke(null));
            return;
        }
        var lines = text.Split('\n');
        var sender = lines.Length > 1 && Gta6Text.IsSenderName(lines[0]) ? lines[0] : null;
        var message = sender is null ? text : string.Join('\n', lines.Skip(1));
        var colors = notificationColors;
        // Kişinin resmi henüz alınmıyor; sunucu ve sayfa yerini hazır tutuyor.
        string? avatar = null;
        string? badge = null;
        if (Volatile.Read(ref notificationFrame) is { } frame)
        {
            var senderBox = sender is null ? null : Volatile.Read(ref cardLines)?.Lines.FirstOrDefault(line => line.Text.Trim() == sender)?.Box;
            // İşaret gönderen adının hizasında aranır; ad bulunamadıysa kartın üst üçte birinde.
            if (MessageNotification.Badge(frame, card, senderBox?.Bottom ?? 1.0 / 3) is { } mark)
                badge = PublishImage(FramePng.Encode(frame, mark.X, mark.Y, mark.W, mark.H));
            if (text.Length > 0 && message != lastChatLogged)
            {
                lastChatLogged = message;
                SubtitleLog.Write($"bildirim balonu: ad {sender ?? "yok"}, ad satırı {(senderBox is null ? "bulunamadı" : "var")}, resim {(avatar is null ? "yok" : "var")}, işaret {(badge is null ? "yok" : "var")}");
            }
        }
        var box = new TextBox(card.Left, card.Top, card.Right, card.Bottom);
        server.SendChat(sender, message, box, colors?.Background, colors?.Foreground, lineHeight, avatar, badge);
        var view = new ChatView(sender, message, box, colors?.Background, colors?.Foreground, lineHeight, badge);
        post(() => ChatShown?.Invoke(view));
    }

    /// <summary>
    /// Ek alan okuyucusuna verilecek alanlar. GTA 6'da telefon mesajı kartı sabit bir yerde değil: kart karede aranır, alan
    /// kartın bulunduğu yer olur; kart yoksa (ya da telefon açıksa) o alan okunmaz. Kartın görünüp kaybolması günlüğe
    /// yazılır, incelemek için kareler kaydedilir.
    /// </summary>
    private IReadOnlyList<WatchedArea> OfferedAreas(Frame frame)
    {
        var areas = settings.WatchedAreas();
        var card = areas.FirstOrDefault(area => area.Id == "phone_message");
        if (card is null || settings.ActiveProfile?.Id != "gta6") return areas;
        var now = Environment.TickCount64;
        // Telefon açıkken kart aranmaz (telefondaki mesajlar kart sanılmasın).
        if (Volatile.Read(ref phoneArea) is not null) notification.Reset();
        var found = Volatile.Read(ref phoneArea) is null ? notification.Next(MessageNotification.Find(frame), now, frame) : null;
        if (found is { } box && (found != lastNotification || notificationColors is null))
            notificationColors = MessageNotification.Colors(frame, box);
        if (found is not null) Volatile.Write(ref notificationFrame, frame);
        // Kart kısa görünüp kayboldu: kare kaydedilir, biraz sonra bir kez daha (kart gerçekten gitti mi).
        if (found is null && lastNotification is not null && now - notificationSince < 1500)
        {
            SavePhoneFrame(frame, "bildirim-kisa");
            notificationRecheckAt = now + 1500;
        }
        if (notificationRecheckAt > 0 && now >= notificationRecheckAt)
        {
            notificationRecheckAt = 0;
            if (found is null) SavePhoneFrame(frame, "bildirim-sonra");
        }
        if (found != lastNotification)
        {
            if (found is not null && lastNotification is null) notificationSince = now;
            SubtitleLog.Write(found is { } shown
                ? FormattableString.Invariant($"bildirim kutusu: x %{shown.Left * 100:0}–{shown.Right * 100:0}, y %{shown.Top * 100:0}–{shown.Bottom * 100:0}")
                : "bildirim kutusu kalktı");
            lastNotification = found;
        }
        var others = areas.Where(area => area.Id != "phone_message");
        return found is { } region ? [.. others, card with { Region = region }] : [.. others];
    }

    /// <summary>Çeviri dilinin kültürü (menüdeki sayı ve büyük harf biçimi için); bilinmiyorsa değişmez kültür.</summary>
    private CultureInfo TargetCulture()
    {
        try
        {
            return CultureInfo.GetCultureInfo(settings.TargetLanguage);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture;
        }
    }

    /// <summary>GTA menüsü aranır mı: PS5'in bildirdiği oyun GTA değilse aranmaz (oyun bilinmiyorsa aranır).</summary>
    private bool MenuAllowed()
    {
        var name = ps5Game?.Name;
        return string.IsNullOrEmpty(name) || name.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase) || name.Contains("GTA", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Açık menünün içine düşen satırlar atılır (menü ayrıca çevrilir).</summary>
    private Reading WithoutMenuLines(Reading reading, TextBox area)
    {
        if (menuWatcher is not { } menu || reading.Lines.Count == 0) return reading;
        var kept = reading.Lines.Where(line => line.Box is not { } box || !menu.Covers(box.PlacedIn(area))).ToList();
        return kept.Count != reading.Lines.Count ? new Reading(kept) { Unsure = reading.Unsure } : reading;
    }

    private async void HandleFrame(Frame frame)
    {
        post(() => LastFrame = frame);
        // Menü, altyazı duraklatılmışken de izlenir.
        if (isRunning)
        {
            if (MenuAllowed()) Menu.Feed(frame);
            else if (!menuBlockedLogged)
            {
                menuBlockedLogged = true;
                SubtitleLog.Write($"menü aranmıyor: oynanan oyun GTA değil ({ps5Game?.Name})");
            }
        }
        // Duraklatıldıysa kare yalnız ek bölgeler ve serbest alan için saklanır; altyazı okunmaz.
        if (subtitlesPaused) return;
        TryFindSubtitles(frame);
        GuardPhone(frame);
        TryReadPhone(frame);
        TryReadHints(frame);
        // Önceki kare hâlâ işleniyorsa bu kare atlanır; okuma kareleri biriktirmez.
        var current = pipeline;
        if (current is null) return;
        // Ek bölgeler ayrı ve seyrek okunur (saniyede bir, kendi okuyucusuyla); altyazı okumasını beklemez, onu bekletmez.
        regionWatcher?.Offer(frame, OfferedAreas(frame));
        var entry = frameGate.TryEnter(Environment.TickCount64);
        if (entry.Kind == FrameGate.EntryKind.Stuck)
        {
            // Okuma bitmedi: önizleme canlıyken altyazı hiç gelmiyordu ve ancak uygulamayı kapatıp açmak düzeltiyordu.
            SubtitleLog.Write($"okuma {entry.Ms} ms'dir bitmedi; okuma hattı yeniden kuruldu");
            post(MakePipeline);
            return;
        }
        if (entry.Kind != FrameGate.EntryKind.Enter) return;
        try
        {
            // Altyazı süzgeçleri satırın görüntüsüne bakar (açık zeminde koyu yazı, konuşmacı rengi).
            Volatile.Write(ref subtitleFrame, frame);
            await current.ProcessAsync(frame, ActiveRegion);
        }
        catch
        {
            // Tek bir karenin okunamaması akışı durdurmaz.
        }
        finally
        {
            frameGate.Leave(entry.Token);
        }
    }

    // Otomatik altyazı algılama (SubtitleFinder): karenin tamamı ayrı bir okuyucuyla aralıklı okunur (şerit öğrenilene
    // kadar saniyede bir, sonra iki saniyede bir). Öğrenilen şerit, ayarlarda "otomatik" açıkken okunan alan olur;
    // hızlı okuma yalnız o şeritte yapılır. Bulgular altyazı günlüğüne "otomatik:" diye yazılır.
    private const int FindEveryMs = 2000;
    private const int LearnEveryMs = 1000;
    /// <summary>Şerit öğrenilene kadar okunan alan: ekranın alt yarısına yakın, kenarlar hariç.</summary>
    private static readonly CropRegion AutoStart = new(Top: 0.55, Bottom: 0.98, Left: 0.08, Right: 0.92);
    private readonly SubtitleFinder finder = new();
    private readonly HashSet<string> findLogged = [];
    private ITextReader? findReader;
    private string? findLanguage;
    private (double Top, double Bottom)? findBand;
    private volatile CropRegion? autoRegion;
    /// <summary>Öğrenilen şerit (üst, alt); okunan geniş alandaki satırlar buna göre süzülür.</summary>
    private volatile Tuple<double, double>? autoBand;
    /// <summary>Okunan alan şeridin bu kadar üstünden ve altından başlar: uzayan altyazının satırları kesilmesin.</summary>
    private const double BandMarginTop = 0.08, BandMarginBottom = 0.10;
    private long lastFind;
    private int finding;

    /// <summary>Altyazının okunduğu alan: otomatikse öğrenilen şerit (henüz öğrenilmediyse geniş alt alan), değilse elle çizilen.</summary>
    public CropRegion ActiveRegion => settings.AutoRegion ? autoRegion ?? AutoStart : settings.Region;

    /// <summary>Oynanan oyun biliniyor mu: paket seçilmiş ya da tanınmış, ya da oyun profili seçili.</summary>
    private bool GameKnown => CommunityPatchManager.Shared.GameKnown || settings.ActiveProfile is not null;

    private void TryFindSubtitles(Frame frame)
    {
        var at = Environment.TickCount64;
        if (!settings.AutoRegion && !SubtitleLog.IsEnabled) return;
        var every = autoRegion is null ? LearnEveryMs : FindEveryMs;
        if (at - lastFind < every || Interlocked.Exchange(ref finding, 1) == 1) return;
        lastFind = at;
        var language = settings.SourceLanguage;
        _ = Task.Run(() =>
        {
            try
            {
                if (findReader is null || findLanguage != language)
                {
                    findReader = services.MakeReader(language);
                    findLanguage = language;
                }
                if (findReader is not { } reader) return;
                var reading = reader.ReadLines(frame, deep: false).WithoutOcrNoise();
                var took = Environment.TickCount64 - at;
                NoteMissedCard(frame, reading, at);
                foreach (var found in finder.Classify(reading, at))
                {
                    if (!findLogged.Add(found.Verdict + ":" + TextMatch.Normalize(found.Line.Text))) continue;
                    if (findLogged.Count > 600) findLogged.Clear();
                    var box = found.Line.Box!.Value;
                    SubtitleLog.Write($"otomatik: {FindName(found.Verdict)} y=%{(box.Top + box.Bottom) * 50:0} x=%{(box.Left + box.Right) * 50:0} " +
                                      $"({took} ms) {SubtitleLog.Excerpt(found.Line.Text)}");
                }
                // Şerit her yeni altyazıyla azıcık oynar; okunan alan yalnız belirgin değişince güncellenir (alan
                // değişince okuma baştan kararlı hale gelmek zorunda kalır).
                if (finder.Band is { } band &&
                    (findBand is not { } old || Math.Abs(old.Top - band.Top) > 0.035 || Math.Abs(old.Bottom - band.Bottom) > 0.035))
                {
                    findBand = band;
                    autoBand = Tuple.Create(band.Top, band.Bottom);
                    autoRegion = new CropRegion(Math.Max(0, band.Top - BandMarginTop), Math.Min(0.99, band.Bottom + BandMarginBottom), AutoStart.Left, AutoStart.Right);
                    SubtitleLog.Write($"otomatik: altyazı şeridi %{band.Top * 100:0}–%{band.Bottom * 100:0}" +
                                      (settings.AutoRegion ? " (okunan alan güncellendi)" : " (elle seçilen alan kullanılıyor)"));
                }
            }
            catch
            {
                // Deneme okuması başarısız olursa yalnız o tarama atlanır.
            }
            finally
            {
                Volatile.Write(ref finding, 0);
            }
        });
    }

    // GTA 6 telefonu (çekirdeğin GamePhone/PhoneWatcher'ı; Mac ile aynı): kare en çok 1,2 sn'de bir tümüyle okunur, sohbet
    // iki okumada tutarlıysa her mesajın çevirisi TV'ye ve OBS'e kendi balonunun yerinde gider ("ekranı çevir" ile aynı
    // olay). Telefon kapanınca çeviriler kalkar. Yalnız İngilizce oyunda, ayar açıkken ve ekran çevirisi sürmüyorken.
    // GTA 6 profili seçiliyken telefon ayrıca izlenir (PhoneSession, 300 ms'de bir; bkz. StepProfilePhoneAsync).
    private const int PhoneEveryMs = 1200;
    private readonly PhoneWatcher phoneWatcher = new();
    private readonly Dictionary<string, string> phoneCache = [];
    private ITextReader? phoneReader;
    private long lastPhone;
    private int phoneBusy;

    // Tuş ipuçları (GTA 6, HUD seçeneği açıkken, Türkçe paketle): ekranın sağ altındaki ipuçları (cevap seçenekleri
    // dahil) yarım saniyede bir kendi okuyucusuyla okunur; çevirileri TV'ye ve bilgisayara gider.
    private ITextReader? hintReader;
    private int hintBusy;
    private long lastHintRead;
    /// <summary>Şu an gösterilen ipuçları.</summary>
    private IReadOnlyList<ButtonHint> shownHints = [];
    /// <summary>Gösterilenlerden az ipucu okundu; bir okuma daha aynısını verirse gösterilir.</summary>
    private IReadOnlyList<ButtonHint>? pendingHints;
    /// <summary>Üst üste ipucu bulunamayan okuma sayısı.</summary>
    private int hintMisses;
    /// <summary>Cevap seçeneklerinin çevirileri (İngilizcesine göre); okumalar arasında yeniden çevrilmez.</summary>
    private readonly ConcurrentDictionary<string, string> choiceCache = new();
    private ITextTranslator? choiceTranslator;

    private void TryReadHints(Frame frame)
    {
        if (settings.ActiveProfile?.Id != "gta6" || !settings.Gta6.Hud || PackLanguage != "tr") return;
        var at = Environment.TickCount64;
        if (at - lastHintRead < 500 || Interlocked.Exchange(ref hintBusy, 1) == 1) return;
        lastHintRead = at;
        _ = Task.Run(async () =>
        {
            try
            {
                hintReader ??= services.MakeReader("en");
                if (hintReader is not { } reader) return;
                var hints = await WithChoicesTranslated(ButtonHints.Find(reader.ReadLines(RegionCropper.Crop(frame, ButtonHints.Area), deep: false))).ConfigureAwait(false);
                if (hints.Count == 0)
                {
                    pendingHints = null;
                    // İpuçları iki okumada üst üste bulunamazsa kalkar (tek kötü okuma onları silmesin).
                    if (shownHints.Count > 0 && ++hintMisses >= 2) PublishHints([]);
                    return;
                }
                hintMisses = 0;
                if (ButtonHints.Same(hints, shownHints)) return;
                // Azalan ipucu listesi ancak iki okuma aynı gelirse gösterilir.
                if (hints.Count < shownHints.Count && (pendingHints is not { } pending || !ButtonHints.Same(hints, pending)))
                {
                    pendingHints = hints;
                    return;
                }
                PublishHints(hints);
            }
            catch (Exception error)
            {
                SubtitleLog.Write($"tuş ipuçları okunamadı: {error.GetType().Name}");
            }
            finally
            {
                Volatile.Write(ref hintBusy, 0);
            }
        });
    }

    /// <summary>
    /// Cevap seçenekleri (İngilizcesi okunan ipuçları) çevrilir: önce paketten, yoksa motordan; oyundaki gibi büyük harfle
    /// yazılır. Motor çeviremezse o seçenek gösterilmez.
    /// </summary>
    private async Task<IReadOnlyList<ButtonHint>> WithChoicesTranslated(IReadOnlyList<ButtonHint> hints)
    {
        if (hints.All(hint => hint.English is null)) return hints;
        var turkishCase = CultureInfo.GetCultureInfo("tr-TR");
        var done = new List<ButtonHint>();
        foreach (var hint in hints)
        {
            if (hint.English is not { } english)
            {
                done.Add(hint);
                continue;
            }
            if (!choiceCache.TryGetValue(english, out var translated))
            {
                // Seçenek oyunda büyük harfle yazılı; paket ve motor için cümle biçimine çevrilir.
                var sentence = english.Length <= 1 ? english : english[0] + english[1..].ToLowerInvariant();
                if (GameKnown && CommunityPatchManager.Shared.Match(sentence)?.Text is { } packed)
                {
                    translated = packed;
                }
                else
                {
                    SubtitleLog.Write($"cevap seçeneği motora gitti: {SubtitleLog.Excerpt(english)}");
                    try
                    {
                        translated = (await (choiceTranslator ??= new NumberGuardTranslator(MakeTranslator())).TranslateAsync(sentence).ConfigureAwait(false)).Trim();
                    }
                    catch (TranslatorException)
                    {
                        continue;
                    }
                }
                choiceCache[english] = translated;
            }
            done.Add(hint with { Text = translated.ToUpper(turkishCase) });
        }
        return done;
    }

    private void PublishHints(IReadOnlyList<ButtonHint> hints)
    {
        shownHints = hints;
        pendingHints = null;
        server.SendHints(hints);
        post(() => HintsShown?.Invoke(hints));
        if (hints.Count > 0) SubtitleLog.Write($"tuş ipuçları: {string.Join(", ", hints.Select(h => h.Text))}");
    }

    private void TryReadPhone(Frame frame)
    {
        var at = Environment.TickCount64;
        if (!settings.Gta6Phone || settings.SourceLanguage != "en" || screenWork is not null || DateTime.UtcNow < screenShownUntil) return;
        var profile = settings.ActiveProfile?.Id == "gta6";
        if (at - lastPhone < (profile ? ProfilePhoneEveryMs : PhoneEveryMs) || Interlocked.Exchange(ref phoneBusy, 1) == 1) return;
        lastPhone = at;
        if (profile)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await StepProfilePhoneAsync(frame).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    SubtitleLog.Write($"telefon okunamadı: {error.GetType().Name}: {error.Message}");
                }
                finally
                {
                    Volatile.Write(ref phoneBusy, 0);
                }
            });
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                phoneReader ??= services.MakeReader("en");
                if (phoneReader is not { } reader) return;
                var reading = reader.ReadLines(frame, deep: false);
                // Telefon ekranı açıkken oradaki yazı altyazı sayılmaz (bkz. WithPhone).
                NotePhoneScreen(GamePhone.ScreenArea(reading));
                var change = phoneWatcher.Next(reading);
                if (change.Kind == PhoneWatcher.Kind.Clear)
                {
                    Volatile.Write(ref phoneArea, null);
                    server.ClearScreen();
                    SubtitleLog.Write("telefon kapandı");
                }
                else if (change is { Kind: PhoneWatcher.Kind.Show, Chat: { } chat })
                {
                    if (chat.Bubbles.Count > 0) Volatile.Write(ref phoneArea, PhoneArea(chat));
                    var translator = phoneTranslator ??= new NumberGuardTranslator(MakeTranslator());
                    var items = new List<ScreenTranslation.Item>();
                    foreach (var bubble in chat.Bubbles.Where(b => !b.IsPlace))
                    {
                        if (!phoneCache.TryGetValue(bubble.Text, out var translated))
                        {
                            try { translated = (await translator.TranslateAsync(bubble.Text).ConfigureAwait(false)).Trim(); }
                            catch (TranslatorException) { translated = bubble.Text; }
                            phoneCache[bubble.Text] = translated;
                        }
                        items.Add(new ScreenTranslation.Item(bubble.Text, translated, bubble.Box, bubble.LineHeight));
                    }
                    if (phoneCache.Count > 300) phoneCache.Clear();
                    server.SendScreen(items, 60000);
                    SubtitleLog.Write($"telefon: {chat.Contact}, {items.Count} mesaj");
                }
            }
            catch (Exception error)
            {
                SubtitleLog.Write($"telefon okunamadı: {error.GetType().Name}: {error.Message}");
            }
            finally
            {
                Volatile.Write(ref phoneBusy, 0);
            }
        });
    }

    /// <summary>Telefon mesajlarının çevirmeni; motor ya da dil değişince yeniden kurulur.</summary>
    private ITextTranslator? phoneTranslator;

    // GTA 6 profili seçiliyken telefon: ekranı karede renginden bulunur (PhoneScreen), açık telefon PhoneSession'la
    // okunur, her parçası (başlık, mesaj, liste satırı) çevrilip telefonun yerinde panel olarak TV'ye ve bilgisayara
    // gider. Telefondaki yazı altyazı sayılmaz. İncelemek için bazı kareler telefon-kareleri klasörüne kaydedilir.
    private const int ProfilePhoneEveryMs = 300;
    private PhoneSession? phoneSession;
    /// <summary>Çevrilen mesajlar; listelerdeki kesik önizlemeler bunlardan tamamlanır.</summary>
    private readonly PhoneMemory phoneMemory = new();
    /// <summary>Karede bulunan (ya da yerinde durduğu için tutulan) telefon ekranı.</summary>
    private CropRegion? phoneCandidate;
    /// <summary>Telefonun karede son görüldüğü an.</summary>
    private long phoneSeenAt;
    private long phoneGuardAt;
    /// <summary>Son bulunan telefon; bir an bulunamasa da yerinde duruyorsa tutulur.</summary>
    private CropRegion? phoneKept;
    private long phoneFoundAt;
    private bool phoneKeptLogged;
    private string? lastPhoneRejection;
    private long phoneRejectionLoggedAt;
    private long phoneRejectSavedAt;
    private long phoneOpenSavedAt;
    /// <summary>Bu oturumda kaydedilen telefon ve bildirim kareleri (diski doldurmasın diye sınırlı).</summary>
    private int phoneFramesSaved;
    private int notificationFramesSaved;
    private long lastMissedCardSave;
    /// <summary>Telefon adayının biraz genişletilmiş alanı; içine düşen satırlar altyazı sayılmaz.</summary>
    private CropRegion? phoneCandidateArea;
    private string? lastPhoneDrop;
    /// <summary>Konuşmacı adlarının oyundaki renkleri (iki ölçümde tutarlı çıkanlar); TV'ye gönderilir.</summary>
    private readonly Dictionary<string, string> speakerColors = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Konuşmacı adının ilk ölçülen rengi; ikinci ölçüm benzerse kesinleşir.</summary>
    private readonly Dictionary<string, string> speakerColorSeen = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Okuma hattının şu an işlediği kare (altyazı süzgeçleri görüntüye bakar).</summary>
    private Frame? subtitleFrame;
    /// <summary>Telefonda son yazı görülen an.</summary>
    private long phoneTextAt;
    /// <summary>Telefonda görülen yazılar (harf ve rakamları) ve görüldükleri an; az sonra altyazı şeridinde okunursa atılır.</summary>
    private readonly Dictionary<string, long> phoneTexts = new(StringComparer.Ordinal);
    private string? lastPhoneNote;
    private CropRegion? lastPhoneCandidate;
    /// <summary>Telefon listelerinin çevrilen bölüm başlıkları; diğer bölüm adları (kişi adları) çevrilmez.</summary>
    private static readonly HashSet<string> SectionHeaders = ["suggested", "messages", "pinned", "recent", "contacts", "favorites", "favourites"];
    /// <summary>Telefon çevirilerinin kaynağı (günlük için).</summary>
    private int phoneFromPack;
    private int phoneFromEngine;
    /// <summary>Telefon panelinin renkleri: ekran zemini, gelen ve giden mesaj balonu, yazı.</summary>
    private const string PhoneScreenColor = "rgb(236, 236, 240)";
    private const string PhoneIncomingBubble = "rgb(255, 255, 255)";
    private const string PhoneOutgoingBubble = "rgb(206, 225, 250)";
    private const string PhoneInk = "rgb(28, 28, 32)";
    /// <summary>Açık telefonun alanı; altyazı okumasından ve bildirim kartı aramasından çıkarılır. Telefon kapalıysa null.</summary>
    private WatchedArea? phoneArea;
    /// <summary>Profilsiz telefonda ekranın üst üste bulunamadığı okuma sayısı.</summary>
    private int phoneScreenMisses;

    /// <summary>
    /// Sağ altta mesaj kartına benzeyen yazı var ama kart bulunamadı: kare incelemek için kaydedilir (en çok 15 sn'de bir).
    /// </summary>
    private void NoteMissedCard(Frame frame, Reading reading, long now)
    {
        if (settings.ActiveProfile?.Id != "gta6" || lastNotification is not null || Volatile.Read(ref phoneArea) is not null || now - lastMissedCardSave < 15000 ||
            !reading.Lines.Any(line => line.Box is { } box && (box.Left + box.Right) / 2 > 0.8 && (box.Top + box.Bottom) / 2 is > 0.6 and < 0.97 && line.Text.Count(char.IsLower) >= 8))
            return;
        lastMissedCardSave = now;
        SavePhoneFrame(frame, "bildirim-yok");
    }

    /// <summary>
    /// Kareyi %LOCALAPPDATA%\GameTranslator\telefon-kareleri klasörüne PNG olarak kaydeder (telefon ve bildirim
    /// tanımasını incelemek için). Oturumda en çok 120 telefon, 40 bildirim karesi; klasörde en yeni 120 dosya kalır.
    /// </summary>
    private void SavePhoneFrame(Frame frame, string why)
    {
        if (why.StartsWith("bildirim", StringComparison.Ordinal))
        {
            if (notificationFramesSaved >= 40) return;
            notificationFramesSaved++;
        }
        else
        {
            if (phoneFramesSaved >= 120) return;
            phoneFramesSaved++;
        }
        var copy = frame;
        _ = Task.Run(() =>
        {
            try
            {
                var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameTranslator", "telefon-kareleri");
                Directory.CreateDirectory(folder);
                foreach (var old in new DirectoryInfo(folder).GetFiles("*.png").OrderByDescending(f => f.CreationTimeUtc).Skip(120)) old.Delete();
                var name = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{why}.png";
                File.WriteAllBytes(Path.Combine(folder, name), FramePng.Encode(copy, 0, 0, copy.Width, copy.Height));
                SubtitleLog.Write($"telefon karesi kaydedildi: {name}");
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        });
    }

    /// <summary>Konuşmacı adının oyundaki rengi ölçülür; iki ölçümde benzer çıkarsa kesinleşir ve TV'ye gönderilir.</summary>
    private void NoteSpeakerColor(Frame frame, TextBox line, string text)
    {
        var name = text.TrimStart()[..text.TrimStart().IndexOf(':')].Trim();
        if (speakerColors.ContainsKey(name)) return;
        if (SpeakerColor.Measure(frame, line, text.TrimStart()) is not { } color) return;
        lock (speakerColors)
        {
            if (speakerColorSeen.TryGetValue(name, out var seen) && SpeakerColor.Similar(seen, color))
            {
                speakerColors[name] = color;
                SubtitleLog.Write($"konuşmacı rengi: {name} {color}");
                server.SendSpeakerColors(new Dictionary<string, string>(speakerColors));
            }
            else
            {
                speakerColorSeen[name] = color;
            }
        }
    }

    /// <summary>
    /// Konuşmacı adsız satırlardan altyazıya benzemeyenler atılır: açık zeminde koyu yazı (telefon, menü), telefon az önce
    /// görüldüyse şeridin üstündeki satırlar ve ekranın ortasında olmayanlar. Adlı satırın hemen altındaki satırlar onun
    /// devamıdır, kalır. Adlı satırlarda konuşmacının rengi ölçülür.
    /// </summary>
    private Reading WithoutPhoneLikeLines(Reading read, TextBox area)
    {
        if (read.Lines.Count == 0) return read;
        var frame = Volatile.Read(ref subtitleFrame);
        var now = Environment.TickCount64;
        var phoneRecent = now - phoneSeenAt < 5000 || (phoneTextAt > 0 && now - phoneTextAt < 30000);
        var kept = new List<TextLine>();
        string? why = null;
        TextBox? previous = null;
        foreach (var line in read.Lines.OrderBy(l => l.Box?.Top ?? 0))
        {
            // Kalan satırın hemen altındaki satır onun devamıdır.
            if (line.Box is { } box && previous is { } above && box.Top - above.Bottom < (above.Bottom - above.Top) * 1.6 && box.Top > above.Top)
            {
                previous = box;
                kept.Add(line);
                continue;
            }
            if (!HasSpeakerLabel(line.Text) && line.Box is { } own)
            {
                previous = null;
                var placed = own.PlacedIn(area);
                var cx = (placed.Left + placed.Right) / 2;
                var cy = (placed.Top + placed.Bottom) / 2;
                if (frame is not null && PhoneScreen.DarkOnLight(frame, placed)) why = "zemin";
                else if (phoneRecent && cy < 0.8) why = "ust";
                else if (Math.Abs(cx - 0.5) > 0.12) why = "kenar";
                else
                {
                    kept.Add(line);
                    continue;
                }
                var drop = why + ": " + line.Text;
                if (drop != lastPhoneDrop)
                {
                    lastPhoneDrop = drop;
                    var reason = why == "zemin" ? "açık zeminde koyu yazı" : why == "ust" ? "telefon açıkken üstte" : "ortada değil";
                    SubtitleLog.Write($"altyazı sayılmadı ({reason}): {SubtitleLog.Excerpt(line.Text)}");
                }
                continue;
            }
            previous = line.Box;
            kept.Add(line);
            if (frame is not null && line.Box is { } labeled && settings.Gta6.SpeakerNames) NoteSpeakerColor(frame, labeled.PlacedIn(area), line.Text);
        }
        return kept.Count == read.Lines.Count ? read : new Reading(kept);
    }

    /// <summary>
    /// Açık telefonun (ya da telefon adayının) içine düşen konuşmacı adsız satırlar altyazı değildir; satır telefonun
    /// kenarından biraz taşabilir.
    /// </summary>
    private Reading WithoutPhoneCandidate(Reading read, TextBox area)
    {
        var phone = Volatile.Read(ref phoneArea)?.Region ?? Volatile.Read(ref phoneCandidateArea);
        if (phone is { } c && read.Lines.Count != 0)
        {
            var slack = (c.Right - c.Left) * 0.12;
            var kept = read.Lines.Where(line =>
            {
                if (HasSpeakerLabel(line.Text) || line.Box is not { } box) return true;
                var placed = box.PlacedIn(area);
                var cx = (placed.Left + placed.Right) / 2;
                var cy = (placed.Top + placed.Bottom) / 2;
                return !(cx >= c.Left && cx <= c.Right && cy >= c.Top && cy <= c.Bottom && placed.Left >= c.Left - slack && placed.Right <= c.Right + slack);
            }).ToList();
            if (kept.Count < read.Lines.Count)
            {
                var dropped = string.Join(" / ", read.Lines.Except(kept).Select(l => l.Text));
                if (dropped != lastPhoneDrop)
                {
                    lastPhoneDrop = dropped;
                    SubtitleLog.Write($"telefondaki satır altyazı sayılmadı: {SubtitleLog.Excerpt(dropped)}");
                }
            }
            return kept.Count == read.Lines.Count ? read : new Reading(kept);
        }
        return read;
    }

    /// <summary>
    /// Telefon ekranı her karede (en çok 100 ms'de bir) renginden aranır. Bir an bulunamayan telefon yerinde duruyorsa
    /// (açıkken ya da 3 sn içinde bulunmuşsa) tutulur. Bulunan telefonun çevresi altyazı okumasından çıkarılır.
    /// </summary>
    private void GuardPhone(Frame frame)
    {
        if (settings.ActiveProfile?.Id != "gta6" || !settings.Gta6Phone) return;
        var now = Environment.TickCount64;
        if (now - phoneGuardAt < 100) return;
        phoneGuardAt = now;
        var found = PhoneScreen.Find(frame);
        if (found is null && PhoneScreen.LastRejection is { } rejection && rejection != lastPhoneRejection && now - phoneRejectionLoggedAt > 3000)
        {
            phoneRejectionLoggedAt = now;
            SubtitleLog.Write($"telefon adayı elendi: {rejection}");
            if (now - phoneRejectSavedAt > 30000)
            {
                phoneRejectSavedAt = now;
                SavePhoneFrame(frame, "elendi");
            }
        }
        lastPhoneRejection = PhoneScreen.LastRejection;
        if (found is { } seen)
        {
            phoneKept = seen;
            phoneFoundAt = now;
        }
        else if (phoneKept is { } kept && (phoneSession?.IsOpen == true || now - phoneFoundAt <= 3000) && PhoneScreen.StillThere(frame, kept))
        {
            found = kept;
            if (!phoneKeptLogged) SubtitleLog.Write("telefon bulunamadı ama yerinde duruyor; tutuluyor");
            phoneKeptLogged = true;
        }
        else
        {
            if (phoneKept is not null && phoneSession?.IsOpen == true) SavePhoneFrame(frame, "kayip");
            phoneKept = null;
            phoneKeptLogged = false;
        }
        if (found is not null && now - phoneFoundAt < 200) phoneKeptLogged = false;
        Volatile.Write(ref phoneCandidate, found);
        if (found is { } phone)
        {
            phoneSeenAt = now;
            Volatile.Write(ref phoneCandidateArea, new CropRegion(Math.Max(0, phone.Top - 0.03), Math.Min(1, phone.Bottom + 0.03), Math.Max(0, phone.Left - 0.03), Math.Min(1, phone.Right + 0.03)));
        }
        else if (now - phoneSeenAt > 1000)
        {
            Volatile.Write(ref phoneCandidateArea, null);
        }
    }

    /// <summary>Telefonda görülen yazı not edilir (yalnız harf ve rakamları; 8'den kısaysa sayılmaz).</summary>
    private void NotePhoneText(string text)
    {
        var key = new string([.. text.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
        if (key.Length < 8) return;
        lock (phoneTexts)
        {
            if (phoneTexts.Count > 200) phoneTexts.Clear();
            phoneTexts[key] = Environment.TickCount64;
            phoneTextAt = Environment.TickCount64;
        }
    }

    /// <summary>Satır son 30 sn'de telefonda görülen bir yazının parçası mı (ya da onu içeriyor mu).</summary>
    private bool IsPhoneText(string line)
    {
        var key = new string([.. line.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
        if (key.Length < 8) return false;
        var now = Environment.TickCount64;
        lock (phoneTexts)
        {
            return phoneTexts.Any(pair => now - pair.Value < 30000 &&
                (pair.Key.Contains(key, StringComparison.Ordinal) || key.Contains(pair.Key, StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Profil telefonunun bir adımı: telefon okunur; değiştiyse her parça çevrilip panel olarak TV'ye ve bilgisayara
    /// gönderilir, kapandıysa panel kalkar. Başlık ve yer adları, ad listeleri çevrilmez; kesik liste önizlemesi çevrilmiş
    /// mesajdan tamamlanır.
    /// </summary>
    private async Task StepProfilePhoneAsync(Frame frame)
    {
        phoneReader ??= services.MakeReader("en");
        if (phoneReader is not { } reader) return;
        phoneSession ??= new PhoneSession(reader)
        {
            Known = key => phoneCache.ContainsKey(key) || (PackLanguage is not null && GameKnown && CommunityPatchManager.Shared.Match(key) is not null),
        };
        var (change, view) = phoneSession.Step(frame, Volatile.Read(ref phoneCandidate));
        if (phoneSession.Note is { } note && note != lastPhoneNote) SubtitleLog.Write(note);
        lastPhoneNote = phoneSession.Note;
        if (phoneSession.Candidate is not null && !phoneSession.IsOpen && lastPhoneCandidate is null)
            SubtitleLog.Write(FormattableString.Invariant($"telefon adayı: x %{phoneSession.Candidate.Left * 100:0}–{phoneSession.Candidate.Right * 100:0}, y %{phoneSession.Candidate.Top * 100:0}–{phoneSession.Candidate.Bottom * 100:0}"));
        lastPhoneCandidate = phoneSession.Candidate;
        if (change == PhoneChange.Close)
        {
            Volatile.Write(ref phoneArea, null);
            server.SendPhone(null, []);
            post(() => PhoneShown?.Invoke(null));
            server.ClearScreen();
            SubtitleLog.Write("telefon kapandı");
            return;
        }
        if (phoneSession.IsOpen && Environment.TickCount64 - phoneOpenSavedAt > 15000)
        {
            phoneOpenSavedAt = Environment.TickCount64;
            SavePhoneFrame(frame, "acik");
        }
        if (change != PhoneChange.Show || view is null) return;
        if (Volatile.Read(ref phoneArea) is null) SavePhoneFrame(frame, "acildi");
        var s = view.Screen;
        Volatile.Write(ref phoneArea, new WatchedArea("phone", "telefon",
            new CropRegion(Math.Max(0, s.Top - 0.02), Math.Min(1, s.Bottom + 0.02), Math.Max(0, s.Left - 0.02), Math.Min(1, s.Right + 0.02))));
        var translator = phoneTranslator ??= new NumberGuardTranslator(MakeTranslator());
        var panel = new List<SubtitleServer.PhonePanelPiece>();
        var items = new List<ScreenTranslation.Item>();
        // Mesajlar önce çevrilip hatırlanır: aynı ekrandaki kesik önizlemeler bunlardan tamamlanır.
        foreach (var message in view.Pieces.Where(p => p.Kind is PhonePieceKind.Incoming or PhonePieceKind.Outgoing))
            phoneMemory.Remember(message.Text, await TranslatePhoneAsync(translator, message.Text).ConfigureAwait(false));
        foreach (var piece in view.Pieces)
        {
            NotePhoneText(piece.Text);
            if (piece.Name is { } name) NotePhoneText(name);
            var (background, foreground) = piece.Kind == PhonePieceKind.Outgoing ? (PhoneOutgoingBubble, PhoneInk) : (PhoneIncomingBubble, PhoneInk);
            var translation = piece.Kind switch
            {
                PhonePieceKind.Title or PhonePieceKind.Place => piece.Text,
                _ when piece.Text.Length == 0 => "",
                _ when PhonePieces.IsNameList(piece.Text) => piece.Text,
                PhonePieceKind.ListRow when PhoneMemory.IsCut(piece.Text) =>
                    phoneMemory.Complete(piece.Text) ?? await TranslatePhoneAsync(translator, PhoneMemory.VisibleHead(piece.Text), pack: false).ConfigureAwait(false) + "…",
                PhonePieceKind.Section => SectionHeaders.Contains(piece.Text.Trim().ToLowerInvariant())
                    ? await TranslatePhoneAsync(translator, piece.Text).ConfigureAwait(false)
                    : piece.Text,
                _ => await TranslatePhoneAsync(translator, piece.Text).ConfigureAwait(false),
            };
            panel.Add(new SubtitleServer.PhonePanelPiece(piece.Kind.ToString().ToLowerInvariant(), translation, piece.Name, piece.Box, background, foreground));
            if (piece.Kind is not (PhonePieceKind.Title or PhonePieceKind.Place))
                items.Add(new ScreenTranslation.Item(piece.Text, translation, piece.Box, (piece.Box.Bottom - piece.Box.Top) / 2));
        }
        if (phoneCache.Count > 300) phoneCache.Clear();
        // Eski TV uygulaması telefon panelini bilmez: ona çeviriler ekran çevirisi gibi yazıların yerinde gider.
        if (server.TvAppVersions.Any(version => !SubtitleServer.SupportsProfile(version))) server.SendScreen(items, 60000);
        string screenBackground = PhoneScreenColor, screenInk = PhoneInk;
        server.SendPhone(new TextBox(s.Left, s.Top, s.Right, s.Bottom), panel, screenBackground, screenInk, settings.Gta6.PhoneColumn);
        var pcView = new PhonePanelView(new TextBox(s.Left, s.Top, s.Right, s.Bottom), [.. panel], screenBackground, screenInk, settings.Gta6.PhoneColumn);
        post(() => PhoneShown?.Invoke(pcView));
        SubtitleLog.Write(FormattableString.Invariant(
            $"telefon: {panel.Count} parça (x %{s.Left * 100:0}–{s.Right * 100:0}, y %{s.Top * 100:0}–{s.Bottom * 100:0}; çeviri şimdiye dek paketten {phoneFromPack}, motordan {phoneFromEngine})"));
    }

    /// <summary>
    /// Telefon yazısının çevirisi: önce önbellekten, sonra (<paramref name="pack"/> ise) paketten, yoksa motordan. Kesik
    /// yazının çevirisi de kesik biter.
    /// </summary>
    private async Task<string> TranslatePhoneAsync(ITextTranslator translator, string text, bool pack = true)
    {
        if (phoneCache.TryGetValue(text, out var cached)) return cached;
        string translation;
        if (pack && PackLanguage is not null && GameKnown && CommunityPatchManager.Shared.Match(text)?.Text is { } packed)
        {
            translation = packed;
            phoneFromPack++;
        }
        else
        {
            phoneFromEngine++;
            SubtitleLog.Write($"telefon motora gitti{(pack ? "" : " (kesik önizleme)")}: {SubtitleLog.Excerpt(text)}");
            try
            {
                translation = (await translator.TranslateAsync(text).ConfigureAwait(false)).Trim();
            }
            catch (TranslatorException)
            {
                translation = text;
            }
        }
        translation = RegionWatcher.KeepCut(text, translation);
        phoneCache[text] = translation;
        return translation;
    }

    /// <summary>Profilsiz telefonda sohbet balonlarını kapsayan alan (biraz genişletilmiş); altyazı okumasından çıkarılır.</summary>
    public static WatchedArea PhoneArea(GamePhone.ChatScreen chat)
    {
        var box = chat.Bubbles.Skip(1).Aggregate(chat.Bubbles[0].Box, (a, b) => a.Union(b.Box));
        return new WatchedArea("phone", "telefon",
            new CropRegion(Math.Max(0, box.Top - 0.06), Math.Min(1, box.Bottom + 0.03), Math.Max(0, box.Left - 0.03), Math.Min(1, box.Right + 0.03)));
    }

    /// <summary>Profilsiz telefonda okunan telefon ekranı not edilir; iki okumada üst üste bulunamazsa kapandı sayılır.</summary>
    private void NotePhoneScreen(TextBox? screen)
    {
        if (screen is { } box)
        {
            phoneScreenMisses = 0;
            var opened = Volatile.Read(ref phoneArea) is null;
            Volatile.Write(ref phoneArea, new WatchedArea("phone", "telefon",
                new CropRegion(Math.Max(0, box.Top - 0.06), Math.Min(1, box.Bottom + 0.03), Math.Max(0, box.Left - 0.03), Math.Min(1, box.Right + 0.03))));
            if (opened) SubtitleLog.Write(FormattableString.Invariant($"telefon ekranı açık: altyazıdan çıkarılıyor (y %{box.Top * 100:0}–{box.Bottom * 100:0})"));
        }
        else if (Volatile.Read(ref phoneArea) is not null && ++phoneScreenMisses >= 2)
        {
            Volatile.Write(ref phoneArea, null);
            SubtitleLog.Write("telefon ekranı kapandı");
        }
    }

    /// <summary>Açık telefonun alanı da altyazı okumasından çıkarılacak alanlara eklenir.</summary>
    private IReadOnlyList<WatchedArea> WithPhone(IReadOnlyList<WatchedArea> areas) =>
        Volatile.Read(ref phoneArea) is { } phone ? [.. areas, phone] : areas;

    private static string FindName(SubtitleFinder.Verdict verdict) => verdict switch
    {
        SubtitleFinder.Verdict.Subtitle => "ALTYAZI",
        SubtitleFinder.Verdict.Prompt => "elendi(tuş ipucu)",
        SubtitleFinder.Verdict.Menu => "elendi(menü)",
        SubtitleFinder.Verdict.Static => "elendi(sabit yazı)",
        SubtitleFinder.Verdict.OffCenter => "elendi(ortada değil)",
        SubtitleFinder.Verdict.NotSentence => "elendi(cümle değil)",
        _ => "elendi(şerit dışı)",
    };

    private async Task StartServerAsync()
    {
        if (serverStarted) return;
        try
        {
            ServerPort = await server.StartAsync();
        }
        catch (SocketException)
        {
            // 8787 başka bir uygulamada; TV'ye adres her seferinde bildirildiği için herhangi bir boş port olur.
            server.ClientsChanged -= OnClientsChanged;
            server = new SubtitleServer(0);
            server.Active = isRunning;
            server.FindFont = fontFinder;
            server.ClientsChanged += OnClientsChanged;
            ServerPort = await server.StartAsync();
        }
        serverStarted = true;
    }

    private void OnClientsChanged(int count) => post(() =>
    {
        TvClients = count;
        // Yeni bağlanan TV'nin uygulaması eski olabilir.
        Changed(nameof(TvOutdatedForProfile));
        UpdateTroubleClocks();
    });

    /// <summary>TV ile aynı ağdaki bilgisayar adresi.</summary>
    private string ServerAddress(LgTv target) => $"http://{LocalAddress(target.Host) ?? "127.0.0.1"}:{ServerPort}";

    /// <summary>
    /// <paramref name="near"/> adresine (TV) ulaşan bu bilgisayar adresi; TV adresi bilinmiyorsa (null ya da geçersiz)
    /// Wi-Fi/Ethernet adresi. VPN ve sanal bağdaştırıcılar (Hyper-V, WSL, VirtualBox…) ancak başka adres yoksa seçilir:
    /// onlar da 192.168.x.x taşıyor ama TV onlara ulaşamıyor (CouchSubs 8f73eb9, <see cref="LocalNetwork.ChooseComputerAddress"/>).
    /// </summary>
    public static string? LocalAddress(string? near)
    {
        IPAddress? target = IPAddress.TryParse(near, out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork ? parsed : null;
        return LocalNetwork.ChooseComputerAddress(LocalNetwork.Ipv4Adapters(), target);
    }

    // --- Windows Güvenlik Duvarı ---

    /// <summary>PS5 bu kadar süre "Yeniden bağlanıyor…" kalırsa güvenlik duvarı kuralına bakılır.</summary>
    public static readonly TimeSpan Ps5TroubleDelay = TimeSpan.FromSeconds(20);
    /// <summary>TV uygulaması bu kadar süre bağlanmazsa güvenlik duvarı kuralına bakılır.</summary>
    public static readonly TimeSpan TvWaitDelay = TimeSpan.FromSeconds(60);

    private FirewallPrompt firewallPrompt;
    /// <summary>Bu çeviri oturumunda kural bulundu; her denetimde kurallar yeniden taranmaz.</summary>
    private bool firewallRuleSeen;
    private bool checkingFirewall;
    private DateTime? ps5TroubleSince;
    private DateTime? tvWaitingSince;

    /// <summary>Güvenlik duvarı kartı ya da eşleştirme adımındaki düğme; yalnız kural eksikken önerilir.</summary>
    public FirewallPrompt FirewallPrompt { get => firewallPrompt; private set => Set(ref firewallPrompt, value); }

    /// <summary>Zaman (testlerde ileri sarılır).</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    /// <summary>
    /// Ana ekran birkaç saniyede bir çağırır: PS5 20 saniyedir yeniden bağlanıyorsa ya da TV 60 saniyedir bağlanmadıysa ve
    /// güvenlik duvarında GameTranslator'a izin yoksa kart önerilir. İkisi de bağlanınca kart kalkar.
    /// </summary>
    public async Task CheckConnectionsAsync()
    {
        UpdateTroubleClocks();
        if (!isRunning || services.Firewall is not { } firewall) return;
        if (ps5TroubleSince is null && tvWaitingSince is null)
        {
            ClearFirewallPrompt();
            return;
        }
        var now = Clock();
        var stuck = now - ps5TroubleSince >= Ps5TroubleDelay || now - tvWaitingSince >= TvWaitDelay;
        if (!stuck || firewallPrompt != FirewallPrompt.None || firewallRuleSeen || checkingFirewall) return;
        checkingFirewall = true;
        try
        {
            var hasRule = await HasFirewallRuleAsync(firewall);
            if (!isRunning) return;
            if (hasRule) firewallRuleSeen = true;
            else FirewallPrompt = FirewallPrompt.Offer;
        }
        finally
        {
            checkingFirewall = false;
        }
    }

    /// <summary>
    /// Kuralı yönetici izniyle ekler. Çeviri sürüyorsa PS5 ve TV hemen yeniden denenir; eşleştirmede kullanıcı yeni
    /// kodla yeniden bağlanır.
    /// </summary>
    public async Task<bool> AllowThroughFirewallAsync()
    {
        if (services.Firewall is not { } firewall || firewallPrompt == FirewallPrompt.Working) return false;
        FirewallPrompt = FirewallPrompt.Working;
        bool added;
        try { added = await firewall.AddRuleAsync(); }
        catch (Exception) { added = false; }
        FirewallPrompt = added ? FirewallPrompt.Allowed : FirewallPrompt.Failed;
        if (!added) return false;
        firewallRuleSeen = true;
        if (isRunning)
        {
            session?.ReconnectNow();
            keeper?.Reconnect();
        }
        return true;
    }

    /// <summary>
    /// İkinci ekran kartı açıkken: güvenlik duvarı gelen bağlantıyı engelliyor mu (kural eksik ya da engelleme kuralı var).
    /// Engelliyorsa tablet sayfayı hiç alamaz ve tarayıcı beyaz ekranda bekler. Okunamazsa false (yersiz uyarı yok).
    /// </summary>
    public async Task<bool> FirewallBlocksIncomingAsync() =>
        services.Firewall is { } firewall && !await HasFirewallRuleAsync(firewall);

    /// <summary>Eşleştirme başarısız oldu: kural eksikse düğme önerilir.</summary>
    private async Task OfferFirewallAsync()
    {
        if (services.Firewall is not { } firewall || firewallPrompt == FirewallPrompt.Working) return;
        FirewallPrompt = await HasFirewallRuleAsync(firewall) ? FirewallPrompt.None : FirewallPrompt.Offer;
    }

    /// <summary>Kurallar arka planda taranır; okunamazsa kural var sayılır (yersiz öneri yapılmaz).</summary>
    private static async Task<bool> HasFirewallRuleAsync(IFirewall firewall)
    {
        try { return await Task.Run(firewall.HasRule); }
        catch (Exception) { return true; }
    }

    private void ClearFirewallPrompt()
    {
        if (firewallPrompt != FirewallPrompt.Working) FirewallPrompt = FirewallPrompt.None;
    }

    /// <summary>
    /// PS5'in ve TV'nin ne zamandan beri bağlanamadığı. PS5 uykudaysa, başka cihazdaysa ya da bağlantıyı reddettiyse
    /// sorun güvenlik duvarı değildir; sayılmaz.
    /// </summary>
    private void UpdateTroubleClocks()
    {
        var now = Clock();
        var ps5Trouble = isRunning && sessionState.Phase != SessionPhase.Streaming && sessionState.Reason?.Kind is not
            (DisconnectKind.ConsoleAsleep or DisconnectKind.InUse or DisconnectKind.Refused or DisconnectKind.LoginPasscode
             or DisconnectKind.RegistrationInvalid);
        ps5TroubleSince = ps5Trouble ? ps5TroubleSince ?? now : null;
        tvWaitingSince = isRunning && tvClients == 0 ? tvWaitingSince ?? now : null;
    }

    // --- Uygulama güncellemesi ---

    /// <summary>Yayımlanmış daha yeni sürüm varsa numarası.</summary>
    public string? UpdateVersion { get => updateVersion; private set => Set(ref updateVersion, value); }
    public bool Updating { get => updating; private set => Set(ref updating, value); }
    public double UpdateProgress { get => updateProgress; private set => Set(ref updateProgress, value); }
    public string? UpdateError { get => updateError; private set => Set(ref updateError, value); }
    /// <summary>Kurulum dosyasıyla kurulduysa tek tıkla güncellenir; değilse sürüm sayfası açılır.</summary>
    public bool CanUpdateItself => services.Updater?.CanUpdateItself == true;

    /// <summary>Açılışta ve uygulama açık kaldıkça arada bir; ağ yoksa ya da liste okunamazsa sessizce geçer.</summary>
    public async Task CheckForUpdateAsync()
    {
        if (services.Updater is not { } updater || updating) return;
        try { UpdateVersion = await updater.CheckAsync(); }
        // Güncelleme denetimi hiçbir durumda uygulamayı düşürmemeli (sunucu hatası, bozuk liste, kilitli dosya...)
        catch (Exception) { }
    }

    public async Task InstallUpdateAsync()
    {
        if (services.Updater is not { } updater || updating) return;
        if (!updater.CanUpdateItself)
        {
            OpenInBrowser(updater.DownloadPage);
            return;
        }
        Updating = true;
        UpdateError = null;
        try
        {
            // Çeviri sürüyorsa önce durur; uygulama güncellenip yeniden açılır.
            Stop();
            await updater.InstallAsync(new ImmediateProgress(value => post(() => UpdateProgress = value)));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException
                                          or UnauthorizedAccessException)
        {
            UpdateError = error.Message;
        }
        finally
        {
            Updating = false;
        }
    }

    // --- Türkçe dublaj ---

    /// <summary>Bu derlemede dublaj var mı (ses motoru uygulamayla geliyor mu).</summary>
    public bool DubbingAvailable => services.Dubbing is not null || services.FastDubbing is not null;
    public bool FastDubbingAvailable => services.FastDubbing is not null;
    /// <summary>Ayarlarda seçili motor; hızlı ses yoksa doğal sese düşer.</summary>
    private IDubbingModel? ActiveDubbing =>
        settings.Dubbing.Engine == DubbingEngine.Fast && services.FastDubbing is { } fast ? fast : services.Dubbing;
    public bool DubbingInstalled => ActiveDubbing?.IsInstalled == true;
    public long DubbingDownloadBytes => services.Dubbing?.DownloadBytes ?? 0;
    public bool DubbingDownloading { get => dubbingDownloading; private set => Set(ref dubbingDownloading, value); }
    public double DubbingProgress { get => dubbingProgress; private set => Set(ref dubbingProgress, value); }
    public string? DubbingError { get => dubbingError; private set => Set(ref dubbingError, value); }

    /// <summary>Ses modelini indirir (ilk kullanımda bir kez, ~440 MB).</summary>
    public async Task DownloadDubbingAsync()
    {
        if (services.Dubbing is not { } model || dubbingDownloading || model.IsInstalled) return;
        DubbingDownloading = true;
        DubbingError = null;
        try
        {
            await Task.Run(() => model.DownloadAsync(new ImmediateProgress(value => post(() => DubbingProgress = value)), CancellationToken.None));
            if (settings.Dubbing.Enabled && isRunning) MakeDubber()?.Prepare();
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or TaskCanceledException
                                          or UnauthorizedAccessException)
        {
            DubbingError = error.Message;
        }
        finally
        {
            DubbingDownloading = false;
            Changed(nameof(DubbingInstalled));
        }
    }

    /// <summary>Ayarlardaki "Dinle": sesi bilgisayardan çalar.</summary>
    public async Task PreviewVoiceAsync(DubbingVoice voice)
    {
        if (!DubbingInstalled) return;
        DubbingError = null;
        try { await StartServerAsync(); } catch (SocketException) { return; }
        MakeDubber()?.Preview(voice);
    }

    public void AssignVoice(DubbingVoice voice, string name)
    {
        var cast = settings.Dubbing.Cast.Copy();
        cast.Assign(voice, name);
        Settings = settings with { Dubbing = settings.Dubbing with { Cast = cast } };
    }

    /// <summary>Dublaj açık, kurulu ve çeviri dili Türkçe (sesler Türkçedir; başka dilde dublaj çalışmaz).</summary>
    public bool DubbingActive => settings.Dubbing.Enabled && DubbingInstalled && Languages.IsTurkish(settings.TargetLanguage);

    private Dubber? MakeDubber()
    {
        if (!Languages.IsTurkish(settings.TargetLanguage)) return null;
        if (dubber is not null) return dubber;
        if (ActiveDubbing is not { } model || services.Audio is not { } audio) return null;
        var made = new Dubber(model, audio, () => server, () => ServerPort, post)
        {
            Cast = settings.Dubbing.Cast.Copy(),
            Output = settings.Dubbing.Output,
        };
        made.CastChanged += cast => Settings = settings with { Dubbing = settings.Dubbing with { Cast = cast } };
        made.Failed += message => DubbingError = message;
        dubber = made;
        return made;
    }

    private void Speak(IReadOnlyList<SpokenLine> lines)
    {
        if (!settings.Dubbing.Enabled || !DubbingInstalled) return;
        MakeDubber()?.Speak(lines);
    }

    private void DubbingSettingsChanged(DubbingSettings old)
    {
        var now = settings.Dubbing;
        if (now.Engine != old.Engine)
        {
            // Motor değişti: eski dublaj kapanır, yenisi hazırlanır.
            StopDubber();
            Changed(nameof(DubbingInstalled));
            if (now.Enabled && isRunning && DubbingInstalled) MakeDubber()?.Prepare();
            return;
        }
        if (dubber is null)
        {
            if (now.Enabled && !old.Enabled && isRunning && DubbingInstalled) MakeDubber()?.Prepare();
            return;
        }
        // Dublajın kendi atadığı ses (CastChanged) zaten dublajda; kullanıcının seçimi kopyalanır.
        if (!ReferenceEquals(now.Cast, old.Cast)) dubber.Cast = now.Cast.Copy();
        if (now.Output != old.Output)
        {
            dubber.Stop();
            dubber.Output = now.Output;
        }
        if (!now.Enabled) StopDubber();
    }

    private void StopDubber()
    {
        if (dubber is not { } stopping) return;
        dubber = null;
        _ = stopping.DisposeAsync().AsTask();
    }

    private AppException Error(AppError error) => new(error, AppException.Describe(error, text));

    /// <summary>Değer değiştiyse yazar ve özelliği (ve ona bağlı olanları) bildirir.</summary>
    private bool Set<T>(ref T field, T value, string[]? also = null, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed([name, .. also ?? []]);
        return true;
    }

    private void Changed(params string[] names)
    {
        foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Model eksikken ya da dil desteklenmezken kullanılan çevirmen: nedeni bildirir.</summary>
    private sealed class UnavailableTranslator(TranslatorStatus status) : ITextTranslator
    {
        public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default) => throw new TranslatorException(status);
    }

    /// <summary>İlerlemeyi bağlama yakalamadan doğrudan iletir (post zaten arayüze aktarır).</summary>
    private sealed class ImmediateProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

/// <summary>Ek bölgenin tek seferlik çevirisinin sonucu.</summary>
public enum ExtraRegionOutcome { Shown, NoText, NotConfigured, NotRunning, Busy, TranslatorUnavailable, Failed }

/// <summary>"Ekranı çevir"in sonucu; <see cref="Cleared"/>: TV'deki çeviriler kaldırıldı ya da süren iş iptal edildi.</summary>
public enum ScreenOutcome { Shown, NoText, Cleared, NotRunning, TranslatorUnavailable, Failed }
