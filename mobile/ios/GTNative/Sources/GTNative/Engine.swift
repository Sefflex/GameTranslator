// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Darwin
import Foundation
import GameTranslatorCore
import ImageIO
import RemotePlay

/// Uygulamanın çekirdeği (Android: Engine.kt): PS5 Remote Play oturumunu açar, gelen karelerde altyazı bölgesini okur,
/// çevirir ve TV'deki uygulamaya (ve telefondaki ekrana) gönderir. Tek örnek; Flutter köprüsü durumu izler.
///
/// Durum anahtarları ve evreler Android'dekiyle aynıdır: idle, starting, connecting, streaming, reconnecting, stopping,
/// failed. ("waking" ayrı gösterilmez: uyandırmayı oturum kendisi yapar, o sırada evre "connecting"dir.)
public final class Engine: @unchecked Sendable {
    public static let shared = Engine()

    /// Yazı tanıma için saniyede en çok bu kadar kare okunur (Android ile aynı).
    static let maxFps = 5.0
    static let logLines = 300
    static let runningGameEvery: TimeInterval = 45

    // MARK: Durum (yalnız `stateLock` altında)

    private let stateLock = NSLock()
    private var phase = "idle"
    private var message = ""
    private var running = false
    private var lastSource = ""
    private var lastTranslation = ""
    private var lastRead = ""
    private var frameCount: Int64 = 0
    private var frameWidth = 0
    private var frameHeight = 0
    private var translatedCount = 0
    private var packHits = 0
    private var packGame = ""
    private var runningGame = ""
    private var serverPort = 0
    /// Ağda bulunan başka GameTranslator sunucusu (açık duran bilgisayar uygulaması); TV ona bağlanmış olabilir.
    private var otherServer: String?
    /// Uygulama arka plana gitti mi (dönüşte oturum yenilenir).
    private var wasInBackground = false

    /// Durum değişince ana iş parçacığında çağrılır (en çok ~10 Hz).
    public var onChanged: (([String: Any]) -> Void)? {
        get { stateLock.withLock { changedListener } }
        set { stateLock.withLock { changedListener = newValue } }
    }
    private var changedListener: (([String: Any]) -> Void)?

    /// "Bu telefonda göster" ekranı için altyazı olayları; ana iş parçacığında. Bağlanınca ekranda duran satır gönderilir.
    public var onSubtitle: (([String: Any]) -> Void)? {
        get { stateLock.withLock { subtitleListener } }
        set {
            stateLock.withLock { subtitleListener = newValue }
            if let newValue, let current = screenLine.current(now: Self.now()) {
                DispatchQueue.main.async { newValue(current) }
            }
        }
    }
    private var subtitleListener: (([String: Any]) -> Void)?

    /// Her yeni çeviri (kaynak satır, çevirisi); ana iş parçacığında. Mac'te dublaj bunu seslendirir.
    public var onPair: ((_ source: String, _ translation: String) -> Void)? {
        get { stateLock.withLock { pairListener } }
        set { stateLock.withLock { pairListener = newValue } }
    }
    private var pairListener: ((String, String) -> Void)?

    /// Ek alan kutuları (TV'ye giden `region` çerçevelerinin aynısı); ana iş parçacığında. Mac ekranındaki katman için.
    public var onRegion: ((RegionEvent) -> Void)? {
        get { stateLock.withLock { regionListener } }
        set { stateLock.withLock { regionListener = newValue } }
    }
    private var regionListener: ((RegionEvent) -> Void)?

    private func emitRegion(_ event: RegionEvent) {
        DispatchQueue.main.async { [weak self] in self?.onRegion?(event) }
    }

    // MARK: Parçalar

    public let store: Store
    let server = SubtitleServer()
    /// TV'ye ve OBS'e altyazı gönderen sunucu (Mac: dublaj sesi, ses dosyaları ve "ekranı çevir" için).
    public var subtitleServer: SubtitleServer { server }
    private let screenLine = ScreenLine()
    private let control = DispatchQueue(label: "gt.control")
    private let readQueue = DispatchQueue(label: "gt.reader", qos: .userInitiated)
    private var logs: [String] = []
    private let logLock = NSLock()
    private var notifyPending = false

    private var settings = Settings()
    private var session: StreamSession?
    private var pipeline: SubtitlePipeline?
    private var reader = VisionReader()
    private var scheduler = ReadScheduler()
    private var lastLines: [String] = []
    private var lastBox: TextBox?

    private let frameLock = NSLock()
    private var frame: CGImage?
    private var reading = false
    private var lastReadAt: TimeInterval = 0

    private var pool: LinePool?
    private var poolTimer: DispatchSourceTimer?
    private var gameTimer: DispatchSourceTimer?
    private var ps5Game: RunningGame?
    private var lastPackSource: String?
    /// Son paket eşleşmesinin paketi (oynanan oyunu anlamak için; ör. "gta-6").
    private var lastPackId: String?

    private let packLock = NSLock()
    private var packs: GamePackLibrary?
    private var packStore: PackStore?
    /// `packs` ve `packStore`'un dili (çeviri dili değişince yeniden kurulur).
    private var packsLanguage = PackStore.language
    /// Paketler açıldı mı (açılış ve sunucudan inen paketlerle yeniden yükleme sürerken false). Hazır değilken paket
    /// aranmaz, satır doğrudan çeviri motoruna gider: paketlerin açılması (zayıf telefonda saniyeler) çeviriyi bekletmesin.
    private var packsReady = false
    private var packRefreshing = false

    private var historyStore: PhoneHistory?
    private let historyLock = NSLock()
    private let historyQueue = DispatchQueue(label: "gt.history", qos: .utility)

    /// "Bilgisayarın altyazısını göster" ekranının köprüsü (açıksa).
    let relayLock = NSLock()
    var displayRelay: DisplayRelay?

    /// Uygulamanın dosya klasörü (geçmiş, ortak havuz kuyruğu).
    let filesDirectory: URL
    /// Uygulamayla gelen oyun paketlerinin klasörü (Runner'ın "packs" klasörü); yoksa paketsiz.
    public var bundledPacks: URL? = Bundle.main.url(forResource: "packs", withExtension: nil)
    /// "GameTranslator 1.8.48" gibi; havuza gönderilir.
    public var appVersion: String = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"

    public init(store: Store = Store(), filesDirectory: URL? = nil) {
        self.store = store
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        self.filesDirectory = filesDirectory ?? support.appendingPathComponent("GameTranslator", isDirectory: true)
        try? FileManager.default.createDirectory(at: self.filesDirectory, withIntermediateDirectories: true)
        settings = store.settings
        server.onClientsChanged = { [weak self] count in
            guard let self else { return }
            if count > 0 { self.stateLock.withLock { self.otherServer = nil } }
            self.notifyChanged()
        }
        RemotePlayLog.observe { [weak self] line in self?.log(2, "remoteplay: \(line)") }
    }

    private static func now() -> TimeInterval { ProcessInfo.processInfo.systemUptime }

    // MARK: - Durum

    public func state() -> [String: Any] {
        let address = Self.localAddress()
        var result: [String: Any] = stateLock.withLock {
            [
                "phase": phase, "message": message, "running": running, "tvClients": server.connectedClients,
                "otherServer": otherServer ?? NSNull(), "serverPort": serverPort, "localAddress": address ?? NSNull(),
                "lastSource": lastSource, "lastTranslation": lastTranslation, "lastRead": lastRead,
                "frames": frameCount, "frameWidth": frameWidth, "frameHeight": frameHeight, "translated": translatedCount,
                "packHits": packHits, "packGame": packGame, "runningGame": runningGame, "nativeAvailable": true,
            ]
        }
        #if DEBUG
        result.merge(stateLock.withLock { debugState }) { _, new in new }
        #endif
        return result
    }

    #if DEBUG
    /// Yalnız hata ayıklama: arayüze giden durumun üstüne yazılan alanlar (mağaza görselleri için).
    private var debugState: [String: Any] = [:]

    public func debugOverrideState(_ fields: [String: Any]) {
        stateLock.withLock { debugState.merge(fields) { _, new in new } }
        notifyChanged()
    }

    /// Yalnız hata ayıklama: son kare yerine verilen resim (önizleme ve bölge ayarı için).
    public func debugSetFrame(_ data: Data) {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return }
        frameLock.withLock { frame = image }
    }
    #endif

    public func logLines() -> [String] { logLock.withLock { logs } }

    /// Arayüz ve köprü tarafındaki olaylar da aynı günlüğe yazılır (Ayarlar > Günlük).
    public func note(_ level: Int, _ text: String) { log(level, text) }

    func log(_ level: Int, _ text: String) {
        let line = "\(level == 0 ? "E" : level == 1 ? "W" : "I") \(text)"
        #if DEBUG
        NSLog("GameTranslator %@", line)
        #endif
        logLock.withLock {
            logs.append(line)
            if logs.count > Self.logLines { logs.removeFirst(logs.count - Self.logLines) }
        }
    }

    private func setPhase(_ value: String, _ text: String = "") {
        stateLock.withLock {
            phase = value
            message = text
        }
        log(value == "failed" ? 0 : 2, "durum: \(value) \(text)".trimmingCharacters(in: .whitespaces))
        notifyChanged()
    }

    private func isRunning() -> Bool { stateLock.withLock { running } }

    /// Arayüze en çok ~10 Hz bildirim: kare sayacı her karede değişir.
    func notifyChanged() {
        let schedule = stateLock.withLock { () -> Bool in
            if notifyPending { return false }
            notifyPending = true
            return true
        }
        guard schedule else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.1) { [weak self] in
            guard let self else { return }
            let listener = self.stateLock.withLock { () -> (([String: Any]) -> Void)? in
                self.notifyPending = false
                return self.changedListener
            }
            listener?(self.state())
        }
    }

    // MARK: - Altyazının gittiği yerler: TV sunucusu ve telefondaki ekran

    private func showSubtitle(_ text: String, durationMs: Int, box: TextBox?, replaces: Bool) {
        server.sendSubtitle(text, durationMs: durationMs, box: box, replaces: replaces)
        var event = screenLine.show(text, durationMs: durationMs, replaces: replaces, now: Self.now())
        // Oyundaki altyazının karedeki yeri (Mac ekranındaki katman onu örtebilsin); yoksa alan yok.
        if let box { event["box"] = box.eventMap }
        DispatchQueue.main.async { [weak self] in self?.onSubtitle?(event) }
    }

    private func clearSubtitle() {
        server.clear()
        let event = screenLine.clear()
        DispatchQueue.main.async { [weak self] in self?.onSubtitle?(event) }
    }

    private final class Sink: SubtitleSink, @unchecked Sendable {
        weak var engine: Engine?
        init(_ engine: Engine) { self.engine = engine }
        func show(_ text: String, durationMs: Int, box: TextBox?, replaces: Bool) {
            engine?.showSubtitle(text, durationMs: durationMs, box: box, replaces: replaces)
        }
        func clear() { engine?.clearSubtitle() }
    }
    private lazy var sink = Sink(self)

    // MARK: - Başlat / durdur

    public func start() {
        log(2, "başlat istendi (durum \(stateLock.withLock { phase }), çalışıyor=\(isRunning()))")
        control.async { [self] in
            if isRunning() {
                log(1, "başlatma yok sayıldı: çeviri zaten açık görünüyor")
                return notifyChanged()
            }
            settings = store.settings
            let isXbox = store.consoleKind == Store.kindXbox
            if isXbox {
                // Xbox (Beta): Microsoft girişi ve seçili Xbox yeter; PSN, eşleştirme ve libchiaki gerekmez.
                guard XboxAccount.shared.selectedConsole != nil, XboxAccount.shared.signedIn else {
                    return setPhase("failed", UiText.code("need_xbox_setup"))
                }
            } else if store.console == nil || store.accountId == nil {
                return setPhase("failed", UiText.code("need_ps_setup"))
            }
            stateLock.withLock {
                running = true
                frameCount = 0
                translatedCount = 0
                packHits = 0
                packGame = ""
                runningGame = ""
            }
            ps5Game = nil
            setPhase("starting")
            refreshPacks()
            startServer()
            watchForOtherServer()
            buildPipeline()
            if isXbox {
                // Xbox'ta oyunun PS5 kimliği yoktur: önceki PS5 oturumundan kalan oyun havuz satırlarına yazılmasın.
                pool?.setGame(titleId: nil, name: nil)
                connectXbox()
            } else if let console = store.console, let account = store.accountId {
                watchRunningGame()
                connect(console, account: account)
            }
        }
    }

    // MARK: - Dış görüntü kaynağı (Mac: yakalama kartı, pencere, ekran)

    /// Açık dış kaynak; konsol oturumunda nil. Denetim kuyruğunda değişir, `stateLock` altında okunur.
    private var external: FrameSource?
    /// Dış kaynaktan bu bağlantıda kare geldi mi (ilk kare evreyi "streaming" yapar).
    private var externalStreaming = false

    /// Çeviriyi konsol yerine dış kaynakla başlatır. Evreler konsoldakiyle aynıdır: starting → connecting (kaynağın
    /// adı) → ilk karede streaming. PS5'te çalışan oyun sorgulanmaz; PS5/Xbox kurulumu gerekmez.
    public func start(source: FrameSource) {
        log(2, "başlat istendi: dış kaynak \(source.label)")
        control.async { [self] in
            if isRunning() {
                log(1, "başlatma yok sayıldı: çeviri zaten açık görünüyor")
                return notifyChanged()
            }
            settings = store.settings
            stateLock.withLock {
                running = true
                frameCount = 0
                translatedCount = 0
                packHits = 0
                packGame = ""
                runningGame = ""
            }
            ps5Game = nil
            setPhase("starting")
            refreshPacks()
            startServer()
            watchForOtherServer()
            buildPipeline()
            // Dış kaynakta oyunun PS5 kimliği yoktur: önceki PS5 oturumundan kalan oyun havuz satırlarına yazılmasın.
            pool?.setGame(titleId: nil, name: nil)
            stateLock.withLock {
                external = source
                externalStreaming = false
            }
            setPhase("connecting", source.label)
            source.start(into: self)
        }
    }

    /// Dış kaynağın karesi (herhangi bir iş parçacığından). Dış kaynak açık değilse yok sayılır.
    public func submit(frame image: CGImage) {
        let first = stateLock.withLock { () -> Bool? in
            guard running, external != nil else { return nil }
            defer { externalStreaming = true }
            return !externalStreaming
        }
        guard let first else { return }
        if first { setPhase("streaming") }
        onFrame(image)
    }

    /// Dış kaynakta hata. `willRetry`: kaynak kendisi yeniden deniyor (evre "reconnecting", sonraki kare "streaming"
    /// yapar); değilse kaynak kapanır, çeviri durur ve evre "failed" olur (`message` arayüzde gösterilir).
    public func sourceFailed(_ message: String, willRetry: Bool = false) {
        if willRetry {
            let current = stateLock.withLock { () -> Bool in
                guard running, external != nil else { return false }
                externalStreaming = false
                return true
            }
            if current { setPhase("reconnecting", message) }
            return
        }
        control.async { [self] in
            guard let source = stateLock.withLock({ external }) else { return }
            stateLock.withLock {
                external = nil
                running = false
            }
            source.stop()
            setPhase("failed", message)
        }
    }

    private var hasExternal: Bool { stateLock.withLock { external != nil } }

    public func stop() {
        let active = isRunning() || session != nil || xbox != nil || hasExternal
        if active { setPhase("stopping") }
        control.async { [self] in
            guard isRunning() || session != nil || xbox != nil || hasExternal else { return setPhase("idle") }
            stateLock.withLock { running = false; runningGame = "" }
            let source = stateLock.withLock { () -> FrameSource? in
                defer { external = nil }
                return external
            }
            source?.stop()
            cancelScreen()
            poolTimer?.cancel()
            poolTimer = nil
            gameTimer?.cancel()
            gameTimer = nil
            if let pool { DispatchQueue.global(qos: .utility).async { pool.flush() } }
            session?.stop()
            session = nil
            closeXbox()
            pipeline?.reset()
            pipeline = nil
            regionWatcher?.reset()
            regionWatcher = nil
            resetCard()
            resetPhone()
            hintQueue.async { [weak self] in
                guard let self, !self.shownHints.isEmpty else { return }
                self.publishHints([])
            }
            server.sendProfile(id: nil, areas: [])
            resetMenu()
            resetAutoRegion()
            server.clearRegions()
            emitRegion(.clearAll)
            clearSubtitle()
            server.stop()
            stateLock.withLock { serverPort = 0; otherServer = nil }
            frameLock.withLock { frame = nil }
            setPhase("idle")
        }
    }

    /// Uygulama yeniden öne geldi. iPhone arka plandaki uygulamayı askıya alır (Android'deki ön plan hizmeti yok); dönüşte
    /// kopmuş oturum beklemeden yeniden kurulur, altyazı sunucusu TV'lere stili yeniden gönderir.
    public func resumed() {
        // Açılışta da "öne geldi" bildirimi gelir; oturum yalnız gerçekten arka plandan dönülünce yenilenir (yoksa
        // ilk bağlantı yarıda kesilip PS5 "başka cihazda kullanılıyor" diyordu).
        let returning = stateLock.withLock { () -> Bool in
            defer { wasInBackground = false }
            return wasInBackground
        }
        guard returning else { return }
        control.async { [self] in
            guard isRunning(), let session else { return }
            log(2, "uygulama öne geldi: PS5 oturumu yenileniyor")
            session.reconnectNow()
            sendStyle()
        }
    }

    /// Uygulama arka plana gitti (çeviri birkaç saniye içinde askıya alınır).
    public func suspended() {
        stateLock.withLock { wasInBackground = true }
        guard isRunning() else { return }
        log(1, "uygulama arka planda: iPhone çeviriyi askıya alır; GameTranslator'ı açık tutun")
    }

    /// Ayarlar değişti: görünüm hemen TV'ye gider; dil ya da çeviri motoru değiştiyse hat yeniden kurulur.
    public func applySettings() {
        control.async { [self] in
            let before = settings
            let now = store.settings
            settings = now
            guard isRunning() else { return }
            if now.style != before.style { sendStyle() }
            if now.sharePool != before.sharePool { pool?.setEnabled(now.sharePool) }
            if now.engine != before.engine || now.deepLKey != before.deepLKey || now.sourceLanguage != before.sourceLanguage
                || now.targetLanguage != before.targetLanguage || now.glossary != before.glossary || now.packsEnabled != before.packsEnabled {
                buildPipeline()
                // Çeviri dili değişti: o dilin paketleri (ilk kez ya da süresi geldiyse) iner.
                if now.targetLanguage != before.targetLanguage || now.sourceLanguage != before.sourceLanguage { refreshPacks() }
            }
            if now.region != before.region || now.autoRegion != before.autoRegion {
                readQueue.async { self.scheduler.reset() }
                pipeline?.reset()
            }
            if now.extraAreas != before.extraAreas || now.buttonLayout != before.buttonLayout {
                // Ek alan değişti: altyazı okuması alanları yeniden süzsün; okuyucu gerekiyorsa kurulur, gerekmiyorsa kalkar.
                readQueue.async { self.scheduler.reset() }
                updateRegionWatcher()
            }
        }
    }

    /// OBS katmanı ve ikinci ekranın ayrı görünümü (Mac: "OBS için ayrı görünüm"); nil ise TV'ninkiyle aynı.
    /// Denetim kuyruğunda değişir.
    private var viewerStyle: SubtitleStyle?

    /// OBS ve ikinci ekranın görünümünü TV'ninkinden ayırır (nil: TV ile aynı). Sunucu açıksa hemen gönderilir.
    public func setViewerStyle(_ style: SubtitleStyle?) {
        control.async { [self] in
            guard style != viewerStyle else { return }
            viewerStyle = style
            if stateLock.withLock({ serverPort }) != 0 { sendStyle() }
        }
    }

    /// Denetim kuyruğunda: görünüm TV'ye (ve ayrıysa OBS'e) gider.
    private func sendStyle() {
        server.sendStyle(settings.style.subtitleStyle, viewerStyle: viewerStyle)
    }

    /// Altyazı sunucusu (TV uygulaması, OBS sayfası); denetim kuyruğunda bloklayarak açılır.
    private func startServer() {
        guard stateLock.withLock({ serverPort }) == 0 else { return }
        let done = DispatchSemaphore(value: 0)
        let server = self.server
        Task.detached {
            do {
                let port = try await server.start()
                self.stateLock.withLock { self.serverPort = Int(port) }
            } catch {
                self.log(0, "altyazı sunucusu açılamadı: \(error)")
            }
            done.signal()
        }
        done.wait()
        // TV uygulaması kurulamayan TV'ler için ikinci ekran: tablette ya da başka telefonda http://telefon:8787/ekran
        if let page = Bundle.main.url(forResource: "second-screen", withExtension: "html").flatMap({ try? Data(contentsOf: $0) }) {
            server.publish(page, at: "/ekran", type: "text/html; charset=utf-8")
            server.publish(page, at: "/screen", type: "text/html; charset=utf-8")
        }
        server.active = true
        sendStyle()
        log(2, "altyazı sunucusu: \(Self.localAddress() ?? "?"):\(stateLock.withLock { serverPort })")
    }

    // MARK: - Çeviri hattı

    private func buildPipeline() {
        pipeline?.reset()
        let s = settings
        let onDevice = AppleTranslator(source: s.sourceLanguage, target: s.targetLanguage)
        let chosen = Languages.effectiveEngine(s.engine, target: s.targetLanguage)
        if chosen != s.engine { log(1, "\(s.engine) \(s.targetLanguage) diline çeviremiyor; Google kullanılıyor") }
        log(2, "çeviri motoru: \(chosen)\(chosen == "deepl" && s.deepLKey.isEmpty ? " (anahtar yok: Google)" : ""), \(s.sourceLanguage)→\(s.targetLanguage)")
        let google = GoogleGtxTranslator(source: s.sourceLanguage, target: s.targetLanguage)
        let region = Locale.current.region?.identifier ?? ""
        let online: TextTranslating?
        switch chosen {
        case "deepl":
            if !s.deepLKey.trimmingCharacters(in: .whitespaces).isEmpty, let target = Languages.deepLTarget(s.targetLanguage, region: region) {
                online = FallbackTranslator(primary: DeepLTranslator(key: s.deepLKey, source: s.sourceLanguage, target: target), fallback: google)
            } else {
                online = google
            }
        case "mlkit": online = nil
        default: online = google
        }
        // Türkçeye özgü parçalar (paketler, sözlük, kısa ünlemler, cihaz üstü çevirinin Türkçe düzeltmeleri) yalnız
        // İngilizce→Türkçede çalışır.
        let turkishExtras = PackTranslation.applies(sourceLanguage: s.sourceLanguage, targetLanguage: s.targetLanguage)
        // Oyun paketleri İngilizce→Türkçe ve İngilizce→Arapça (her dilin kendi paketleri).
        let packLanguage = PackTranslation.packLanguage(sourceLanguage: s.sourceLanguage, targetLanguage: s.targetLanguage)
        let glossary = turkishExtras ? s.parsedGlossary : Glossary.empty
        if !glossary.isEmpty { log(2, "terim sözlüğü: \(glossary.count) terim") }
        let offline: TextTranslating = turkishExtras ? FreeTranslator(inner: onDevice, glossary: glossary) : onDevice
        let onlineWithGlossary = online.map { glossary.isEmpty ? $0 : GlossaryTranslator(glossary: glossary, inner: $0) }
        // Cihaz üstü çeviri hazır değilse (model yok) Google yedektir; cihaz üstü seçildiyse önce o denenir.
        let engine: TextTranslating = onlineWithGlossary.map { FallbackTranslator(primary: $0, fallback: offline) }
            ?? FallbackTranslator(primary: offline, fallback: google)
        Task.detached {
            if await onDevice.prepare() { self.log(2, "cihaz üstü çeviri hazır (Apple Çeviri)") }
            else { self.log(1, "cihaz üstü çeviri modeli yüklü değil; çevrimiçi motor kullanılacak") }
        }
        // Ek alanlar aynı motorla çevrilir; altyazıya özgü sarmalayıcılar (konuşmacı adı, bölünmüş cümle) uygulanmaz.
        regionTranslator = engine
        let prefixed = PrefixTranslator(inner: engine)
        let words = s.sourceLanguage == "en" ? EnglishWords.builtIn : nil
        let misspelling = words.map { words in Misspelling(isWord: { words.isWord($0) }) }
        let continuation = ContinuationTranslator(
            inner: { text in await prefixed.translate(text.replacingOccurrences(of: "\n", with: " ")) },
            looksMisread: misspelling.map { m in { m.looksMisread($0) } },
            phrasebook: turkishExtras ? { ShortPhrases.translate($0) } : nil)
        // GTA 6'da konuşmacı adı Türkçede rolüyle yazılır (profilin ad → rol listesinden; Windows: Gta6.SpeakerNames).
        continuation.speakerRole = { [weak self] label in
            guard let self, self.settings.targetLanguage == "tr", self.settings.gta6SpeakerNames, self.isGta6() else { return nil }
            return GameProfiles.find("gta6")?.speakerRole(label)
        }
        let translator = ClosureTranslator { text in (try? await continuation.translate(text)) ?? nil }

        let built = SubtitlePipeline(translator: translator, sink: sink)
        // Okuma onarımı ve okumaların birleştirilmesi İngilizce sözcük listesiyle.
        if let words {
            built.englishSource = true
            built.wordCheck = { words.isWord($0) }
        }
        built.onRepeatBlocked = { [weak self] line in self?.log(2, "arayüz yazısı: \"\(line)\" yineleniyor, artık çevrilmeyecek") }
        built.onPair = { [weak self] source, translation in
            guard let self else { return }
            self.stateLock.withLock {
                self.lastSource = source
                self.lastTranslation = translation
                self.translatedCount += 1
            }
            self.addToHistory(source, translation, fromPack: self.lastPackSource == source)
            self.log(2, "çeviri: \"\(source.replacingOccurrences(of: "\n", with: " "))\" → \"\(translation)\"")
            self.notifyChanged()
            DispatchQueue.main.async { [weak self] in self?.onPair?(source, translation) }
        }
        built.onTranslateFailed = { [weak self] source in self?.log(1, "çevrilemedi: \"\(source.replacingOccurrences(of: "\n", with: " "))\"") }
        built.onReadText = { [weak self] text in
            guard let self else { return }
            let changed = self.stateLock.withLock { () -> Bool in
                guard text != self.lastRead else { return false }
                self.lastRead = text
                return true
            }
            if changed { self.notifyChanged() }
        }
        // Ek alanların paketi: önce tuş çubuğu sözlüğü ("OPEN ✕" → "Aç ✕"), sonra oyun paketi (yalnız oyun bilindiğinde).
        let regionLibrary = s.packsEnabled ? packLanguage.flatMap { packLibrary($0) } : nil
        regionPackLookup = packLanguage == nil ? nil : { text in
            if turkishExtras, let prompt = UiPrompts.translate(text) { return PackMatch(prompt) }
            guard let library = regionLibrary, self.isPacksReady(), library.gameKnown else { return nil }
            return PackTranslation.match(library, text)
        }
        if s.packsEnabled, let packLanguage, let library = packLibrary(packLanguage) {
            DispatchQueue.global(qos: .utility).async { [weak self] in
                let started = Date()
                let infos = library.infos
                self?.stateLock.withLock { self?.packsReady = true }
                self?.log(2, "oyun paketleri: \(infos.count) paket, \(infos.reduce(0) { $0 + $1.entries }) satır (\(Int(Date().timeIntervalSince(started) * 1000)) ms)")
                self?.applyDetectedGame(library)
            }
            let gate = PackGate()
            built.packLookup = { [weak self] text in
                guard self?.isPacksReady() == true else { return nil }
                let match = PackTranslation.match(library, text)
                return library.gameKnown ? match : gate.filter(text, match)
            }
            // Pakette bulunan satır bilinen satırdır: ilk karede gönderilir.
            built.knownLine = { [weak built] text in built?.packLookup?(text) != nil }
            built.onPackHit = { [weak self] source, match in
                guard let self else { return }
                self.lastPackSource = source
                self.lastPackId = match.packId
                self.stateLock.withLock {
                    self.packHits += 1
                    self.packGame = library.scopeTitle ?? match.packId ?? ""
                }
                self.log(2, "paket (\(match.packId ?? "?")): \"\(source.replacingOccurrences(of: "\n", with: " "))\"")
            }
        }
        // Ortak havuz: pakette olmayan İngilizce satırlar yeni paketler için biriktirilir, beş dakikada bir gönderilir.
        if s.sourceLanguage == "en" {
            let shared = pool ?? LinePool(file: filesDirectory.appendingPathComponent("pool.json"), app: "GameTranslator \(appVersion)",
                                          enabled: s.sharePool)
            pool = shared
            shared.setEnabled(s.sharePool)
            if let game = ps5Game { shared.setGame(titleId: game.titleId, name: game.name) }
            built.onUnpacked = { line in shared.offer(line) }
            if poolTimer == nil {
                let timer = DispatchSource.makeTimerSource(queue: .global(qos: .utility))
                let every = Double(LinePool.flushIntervalMs) / 1000
                timer.schedule(deadline: .now() + every, repeating: every)
                timer.setEventHandler { shared.flush() }
                timer.resume()
                poolTimer = timer
            }
        }
        reader = VisionReader(language: s.sourceLanguage)
        readQueue.async { self.scheduler.reset() }
        pipeline = built
        updateRegionWatcher()
    }

    // MARK: - Oyun paketleri

    /// Bir dilin paket kütüphanesi. Uygulamayla gelen paketler Türkçedir; başka dillerin paketleri yalnız sunucudan iner.
    private func packLibrary(_ language: String) -> GamePackLibrary? {
        packLock.withLock {
            if packsLanguage != language {
                packs = nil
                packStore = nil
                packsLanguage = language
            }
            if let packs { return packs }
            let turkish = language == PackStore.language
            let folder = turkish ? bundledPacks : nil
            if turkish && folder == nil {
                log(1, "uygulamada oyun paketi yok")
                return nil
            }
            let store = remotePacks()
            // Önceki paket sunucusundan kalan paketler en düşük öncelikte: aynı satır bizim paketimizde varsa onunki.
            let library = GamePackLibrary(bundled: { folder.map { GamePackLibrary.files(in: $0) } ?? [] }, userDirectory: store.folder,
                                          lowPriority: { store.legacyIds() })
            packs = library
            return library
        }
    }

    /// Ayarlardaki çeviri dilinin paket dili (paketi olmayan dilde Türkçe deposu: eskisi gibi yenilenir, kullanılmaz).
    private func settingsPackLanguage() -> String {
        PackTranslation.packLanguage(sourceLanguage: settings.sourceLanguage, targetLanguage: settings.targetLanguage) ?? PackStore.language
    }

    /// Ayarlardaki dilin deposunu seçer (dil değiştiyse açık kütüphane bırakılır, sonraki kurulumda yeniden açılır).
    private func selectPackLanguage() {
        let language = settingsPackLanguage()
        packLock.withLock {
            guard packsLanguage != language else { return }
            packs = nil
            packStore = nil
            packsLanguage = language
        }
    }

    /// Sunucudan inen paketlerin deposu (uygulamada olanlar inmez: özetleri uygulamadaki dosyalardan hesaplanır).
    private func remotePacks() -> PackStore {
        if let packStore { return packStore }
        let language = packsLanguage
        let turkish = language == PackStore.language
        let bundled = turkish ? bundledPacks : nil
        // Türkçe paketler eski klasörde kalır (güncellemede yeniden inmesin); başka diller kendi klasöründe.
        let folder = turkish ? "packs-remote" : "packs-remote-\(language)"
        let created = PackStore(directory: filesDirectory.appendingPathComponent(folder, isDirectory: true), server: HTTPPackServer(),
                                bundledHashes: {
            guard let bundled else { return [] }
            return Set(try FileManager.default.contentsOfDirectory(at: bundled, includingPropertiesForKeys: nil)
                .filter { GamePackLibrary.isPackFile($0.lastPathComponent) }
                .map { PackStore.sha256(try Data(contentsOf: $0)) })
        }, language: language)
        packStore = created
        return created
    }

    /// Haftada bir sunucudaki yeni ve güncellenen paketleri indirir (SHA-256 doğrulanır). Arka planda; değişiklik olduysa
    /// açık paketler yeniden yüklenir.
    /// Paket güncellemeleri sormadan insin mi (iPhone ve Android: evet). Mac'te Windows'taki gibi önce sorulur:
    /// `pendingPackUpdates()` ile bakılır, kullanıcı onaylarsa `installPackUpdates()`.
    public var autoRefreshPacks = true

    /// Sunucudaki yeni ya da güncellenmiş paketler (indirmez). Sunucuya ulaşılamazsa nil.
    public func pendingPackUpdates() async -> [RemotePack]? {
        selectPackLanguage()
        let store = packLock.withLock { remotePacks() }
        let bundledFolder = store.language == PackStore.language ? bundledPacks : nil
        return await Task.detached(priority: .utility) { () -> [RemotePack]? in
            // Yalnız çeviri dilinin paketleri sorulur (başka dillerin paketleri hiç inmez).
            guard let remote = (try? HTTPPackServer().list()).map({ PackStore.usable($0, language: store.language) }) else { return nil }
            var bundled: [String: String] = [:]
            if let folder = bundledFolder {
                for file in GamePackLibrary.files(in: folder) {
                    if let data = try? file.read() { bundled[GamePackLibrary.baseName(file.name)] = PackStore.sha256(data) }
                }
            }
            let installed = store.installed()
            return remote.filter { pack in
                if bundled[pack.id] == pack.sha256.lowercased() { return false }
                return !installed.contains { $0.id == pack.id && $0.version == pack.version && $0.sha256.lowercased() == pack.sha256.lowercased() }
            }
        }.value
    }

    /// Bekleyen paketleri indirir, doğrular ve hemen kullanmaya başlar (çeviri durmaz). Başarısızsa false.
    public func installPackUpdates() async -> Bool {
        selectPackLanguage()
        let store = packLock.withLock { remotePacks() }
        let result = await Task.detached(priority: .utility) { () -> PackStore.Refresh? in try? store.refresh(force: true) }.value
        guard let result else {
            log(1, "paket sunucusuna ulaşılamadı")
            return false
        }
        log(2, "paket sunucusu: \(result.downloaded.count) indirildi, \(result.removed.count) kaldırıldı")
        if !result.downloaded.isEmpty || !result.removed.isEmpty, let library = packLock.withLock({ packs }) {
            stateLock.withLock { packsReady = false }
            library.reload()
            _ = library.infos
            stateLock.withLock { packsReady = true }
        }
        return true
    }

    private func refreshPacks() {
        // Mac'te paketler sorularak kurulur; ama uygulama yeni paket sunucusuna geçtiyse elde olan oyunların yeni sürümü
        // sormadan iner (aynı oyunlar, başka sunucu).
        selectPackLanguage()
        // Türkçe dışındaki bir dilin paketleri ilk kez sormadan iner: kullanıcı o dili kendisi seçti.
        let current = packLock.withLock { remotePacks() }
        let firstOfLanguage = current.language != PackStore.language && current.installed().isEmpty
        guard settings.packsEnabled, autoRefreshPacks || current.serverChanged || firstOfLanguage else { return }
        let begin = packLock.withLock { () -> Bool in
            if packRefreshing { return false }
            packRefreshing = true
            return true
        }
        guard begin else { return }
        DispatchQueue.global(qos: .utility).async { [weak self] in
            guard let self else { return }
            defer { self.packLock.withLock { self.packRefreshing = false } }
            do {
                let store = self.packLock.withLock { self.remotePacks() }
                let result = try store.refresh(force: firstOfLanguage)
                if !result.skipped { self.log(2, "paket sunucusu: \(result.downloaded.count) indirildi, \(result.removed.count) kaldırıldı") }
                if !result.downloaded.isEmpty || !result.removed.isEmpty, let library = self.packLock.withLock({ self.packs }) {
                    self.stateLock.withLock { self.packsReady = false }
                    library.reload()
                    _ = library.infos
                    self.stateLock.withLock { self.packsReady = true }
                }
            } catch {
                self.log(1, "paket sunucusuna ulaşılamadı: \(error)")
            }
        }
    }

    /// PS5'in bildirdiği oyunun paketi (varsa) seçilir; paketler kapalıysa ya da oyun yoksa seçim kalkar.
    private func applyDetectedGame(_ library: GamePackLibrary) {
        library.detected = settings.packsEnabled ? library.findByGameName(ps5Game?.name) : nil
    }

    private func isPacksReady() -> Bool { stateLock.withLock { packsReady } }

    // MARK: - PS5'te çalışan oyun

    private func watchRunningGame() {
        gameTimer?.cancel()
        let timer = DispatchSource.makeTimerSource(queue: .global(qos: .utility))
        timer.schedule(deadline: .now(), repeating: Self.runningGameEvery)
        timer.setEventHandler { [weak self] in self?.checkRunningGame() }
        timer.resume()
        gameTimer = timer
    }

    private func checkRunningGame() {
        guard isRunning(), let host = store.console?.host, let info = Ps5Status.query(host: host, timeoutMs: 2000) else { return }
        let game = info.game
        guard game != ps5Game else { return }
        ps5Game = game
        stateLock.withLock { runningGame = game?.name ?? "" }
        pool?.setGame(titleId: game?.titleId, name: game?.name)
        let library = packLock.withLock { packs }
        if let library { applyDetectedGame(library) }
        if let game {
            log(2, "PS5'te çalışan oyun: \(game.name ?? "?") (\(game.titleId))" + (library?.detected.map { ", paket: \($0)" } ?? ", paketi yok"))
        } else {
            log(2, "PS5'te oyun çalışmıyor")
        }
        notifyChanged()
    }

    // MARK: - PS5 oturumu

    private func connect(_ console: RegisteredConsole, account: Data) {
        setPhase("connecting", console.host)
        log(2, "PS5 oturumu: \(console.name) \(console.host)")
        let created = StreamSession(console: console, accountId: account)
        created.autoWake = settings.autoWake
        created.onConsoleMoved = { [weak self] moved in
            self?.log(2, "PS5 yeni adreste bulundu: \(moved.host)")
            self?.store.console = moved
        }
        created.onState = { [weak self, weak created] state in
            guard let self, let created else { return }
            self.control.async { self.sessionChanged(state, from: created) }
        }
        created.onFrame = { [weak self] image in self?.onFrame(image) }
        session = created
        created.start()
    }

    private func sessionChanged(_ state: SessionState, from source: StreamSession) {
        guard session === source, isRunning() else { return }
        switch state {
        case .connecting:
            if stateLock.withLock({ phase }) != "connecting" { setPhase("connecting", store.console?.host ?? "") }
        case .streaming:
            setPhase("streaming")
        case .disconnected(let reason):
            switch reason {
            case .stopped:
                break
            case .consoleAsleep:
                setPhase("failed", UiText.code(settings.autoWake ? "no_wake" : "rest_mode"))
            case .inUse:
                setPhase("failed", UiText.code("in_use"))
            case .refused:
                setPhase("failed", UiText.code("refused"))
            case .network:
                setPhase("reconnecting", UiText.code("lost"))
            case .loginPasscode, .loginPasscodeIncorrect:
                stopFailed(UiText.code("login_pin"))
            case .registrationInvalid:
                stopFailed(UiText.code("refused"))
            case .notFound(let host):
                setPhase("failed", UiText.code("not_found", host))
            case .other(let text):
                setPhase("reconnecting", text)
            }
        }
    }

    /// Yeniden denemenin işe yaramayacağı hata: oturum kapanır, çeviri durur.
    private func stopFailed(_ text: String) {
        session?.stop()
        session = nil
        stateLock.withLock { running = false }
        setPhase("failed", text)
    }

    // MARK: - Xbox oturumu (Beta)

    /// Açık Xbox ev yayını oturumu; PlayStation seçiliyken hep nil.
    private var xbox: XboxStreamSession?

    /// Xbox ev yayınını açar: görüntü WebRTC ile gelir ve PS5 kareleriyle aynı okuma hattına girer. Oturum koparsa kendisi
    /// yeniden dener; yeniden giriş gerektiren hatada durur (Android: Engine.connectXbox).
    private func connectXbox() {
        guard let console = XboxAccount.shared.selectedConsole else { return setPhase("failed", UiText.code("no_xbox")) }
        closeXbox()
        setPhase("connecting", console.name)
        log(2, "Xbox oturumu: \(console.name) \(console.model)")
        var created: XboxStreamSession?
        let current: () -> Bool = { [weak self] in
            guard let self, let created else { return false }
            return self.xbox === created && self.isRunning()
        }
        let callbacks = XboxStreamCallbacks()
        callbacks.log = { [weak self] level, text in self?.log(level, "xbox: \(text)") }
        callbacks.connecting = { [weak self] in
            guard let self, current(), self.stateLock.withLock({ self.phase }) != "connecting" else { return }
            self.setPhase("connecting", console.name)
        }
        callbacks.streaming = { [weak self] in if current() { self?.setPhase("streaming") } }
        callbacks.failed = { [weak self] kind, _, willRetry in
            guard let self, current() else { return }
            let text = XboxAccount.describeStream(kind)
            if willRetry { return self.setPhase(kind == .network ? "reconnecting" : "failed", text) }
            self.control.async {
                guard let created, self.xbox === created else { return }
                self.closeXbox()
                self.stateLock.withLock { self.running = false }
                self.setPhase("failed", text)
            }
        }
        callbacks.frame = { [weak self] image in if current() { self?.onFrame(image) } }
        let session = XboxStreamSession(console: console, listener: callbacks, frameIntervalMs: Int64(1000 / Self.maxFps))
        created = session
        xbox = session
        session.start()
    }

    private func closeXbox() {
        let open = xbox
        xbox = nil
        open?.dispose()
    }

    // MARK: - Kareler ve yazı okuma

    private func onFrame(_ image: CGImage) {
        frameLock.withLock { frame = image }
        let count = stateLock.withLock { () -> Int64 in
            frameCount += 1
            frameWidth = image.width
            frameHeight = image.height
            return frameCount
        }
        if count % 5 == 1 { notifyChanged() }
        // Saniyede en çok `maxFps` okuma; önceki kare hâlâ okunuyorsa bu kare atlanır.
        let now = Self.now()
        let go = frameLock.withLock { () -> Bool in
            guard !reading, now - lastReadAt >= 1 / Self.maxFps else { return false }
            reading = true
            lastReadAt = now
            return true
        }
        offerRegions(image)
        offerPhone(image)
        guard go else { return }
        readQueue.async { [weak self] in
            self?.readFrame(image)
            self?.frameLock.withLock { self?.reading = false }
        }
    }

    /// Okuma kuyruğunda çağrılır.
    private func readFrame(_ image: CGImage) {
        guard let current = pipeline else { return }
        let auto = settings.autoRegion
        if auto { findSubtitles(image) }
        // Otomatikte okunan alan öğrenilen şerittir (henüz öğrenilmediyse ekranın alt yarısına yakın geniş alan).
        let (learned, band, moved) = autoLock.withLock { () -> (Region?, (top: Double, bottom: Double)?, Bool) in
            defer { regionMoved = false }
            return (autoRegion, autoBand, regionMoved)
        }
        if moved { scheduler.reset() }
        let region = (auto ? learned ?? Self.autoStart : settings.region).box
        guard let crop = Frames.crop(image, to: region) else { return }
        let lines: [String]
        let box: TextBox?
        switch scheduler.plan(signature: Frames.signature(of: crop)) {
        case .reuse:
            lines = lastLines
            box = lastBox
        case .read(let deep):
            do {
                // Satırların yeri tüm kareye oranla; kumanda ipuçları altyazı değildir.
                var reading = try reader.readLines(crop, deep: deep).withoutButtonPrompts()
                // GTA 6'da sahnedeki yazılar (tabela, plaka, dükkân adı) altyazı değildir (Windows: SceneText).
                if settings.gta6SceneFilter, isGta6() { reading = SceneText.without(reading, in: region) }
                var found = reading.placed(in: region).lines
                // Otomatik algılamada alan sert bir kırpma değildir: şeritteki satırlar ve onlara bitişik satırlar
                // altyazıdır; şerit henüz öğrenilmediyse ortadan belirgin biçimde uzak satırlar atılır.
                if auto { found = band.map { SubtitleFinder.grow(found, band: $0) } ?? SubtitleFinder.withoutOffCenterLines(found) }
                // Sürekli okunan ek alanların içine düşen satırlar (alttaki görev yazısı) altyazı değildir.
                found = ExtraAreas.withoutWatchedAreas(found, settings.watchedAreas)
                // Açık telefonun içindeki yazı (mesajlar, liste) altyazı değildir; panelde çevrilir.
                if settings.gta6Phone { found = withoutPhone(found) }
                // Açık GTA menüsünün içindeki satırlar altyazı değildir (menü ayrıca çevrilir).
                if let menu = menuLock.withLock({ menuWatcher }) { found = found.filter { line in line.box.map { !menu.covers($0) } ?? true } }
                // GTA VI'da altyazının hemen altındaki görev yazısı ("Drive the boat") ek alan açık olmasa da altyazı
                // değildir; çevrilmeden atılır (yalnız GTA VI: başka oyunda o bölge altyazının parçası olabilir).
                if isGta6() {
                    found = ExtraAreas.withoutWatchedAreas(found, [WatchedArea(id: "objective", name: "Görev", region: ExtraAreaPreset.bottomObjective.region)])
                }
                lines = found.map(\.text)
                box = Reading(lines: found).box
                scheduler.record(lines.joined(separator: "\n"))
                lastLines = lines
                lastBox = box
            } catch {
                log(1, "yazı tanıma başarısız: \(error)")
                return
            }
        }
        current.onRead(lines, box: box)
    }

    /// Oynanan oyun GTA VI mı: PS5'in bildirdiği oyun, PS5'e göre seçilen paket ya da son paket eşleşmesi.
    func isGta6() -> Bool {
        if Self.isGta6(name: stateLock.withLock({ runningGame })) { return true }
        if let detected = packLock.withLock({ packs })?.detected, Self.isGta6Pack(detected) { return true }
        return lastPackId.map(Self.isGta6Pack) ?? false
    }

    /// GTA VI paketleri: "gta-6" (Türkçe) ve dillerin kendi paketleri ("gta-6-ar").
    static func isGta6Pack(_ id: String) -> Bool {
        id == "gta-6" || id.hasPrefix("gta-6-")
    }

    static func isGta6(name: String) -> Bool {
        let lower = name.lowercased()
        return lower.contains("grand theft auto vi") || lower.contains("gta vi") || lower.contains("gta 6")
    }

    // MARK: - Otomatik altyazı algılama (SubtitleFinder)
    // Karenin tamamı ayrı kuyrukta aralıklı okunur (şerit öğrenilene kadar saniyede bir, sonra iki saniyede bir; Windows ve
    // Android ile aynı). Öğrenilen şerit, "otomatik" açıkken okunan alan olur.

    /// Şerit öğrenilene kadar okunan alan: ekranın alt yarısına yakın, kenarlar hariç.
    static let autoStart = Region(top: 0.55, bottom: 0.98, left: 0.08, right: 0.92)
    /// Şerit öğrenildikten sonra tam kare 5 sn'de bir okunur (Android ile aynı; 2 sn zayıf telefonda okumayı yavaşlatıyordu).
    static let findEvery: TimeInterval = 5
    static let learnEvery: TimeInterval = 1
    /// Tam kare okuması bu genişlikten büyükse küçültülür.
    static let findMaxWidth = 1280
    /// Okunan alan şeridin bu kadar üstünden ve altından başlar: uzayan altyazının satırları kesilmesin.
    static let bandMarginTop = 0.08
    static let bandMarginBottom = 0.10

    private let autoLock = NSLock()
    private let finder = SubtitleFinder()
    private let findQueue = DispatchQueue(label: "gt.finder", qos: .utility)
    private var finding = false
    private var lastFind: TimeInterval = 0
    private var findBand: (top: Double, bottom: Double)?
    private var autoBand: (top: Double, bottom: Double)?
    private var autoRegion: Region?
    private var regionMoved = false

    private func resetAutoRegion() {
        autoLock.withLock {
            findBand = nil
            autoBand = nil
            autoRegion = nil
            regionMoved = false
            lastFind = 0
        }
    }

    /// Okuma kuyruğundan çağrılır; vakti geldiyse karenin tamamını arka planda okur.
    private func findSubtitles(_ image: CGImage) {
        let now = Self.now()
        let start = autoLock.withLock { () -> Bool in
            let every = autoRegion == nil ? Self.learnEvery : Self.findEvery
            guard now - lastFind >= every, !finding else { return false }
            lastFind = now
            finding = true
            return true
        }
        guard start else { return }
        let reader = self.reader
        findQueue.async { [weak self] in
            guard let self else { return }
            defer { self.autoLock.withLock { self.finding = false } }
            let small = image.width > Self.findMaxWidth
                ? Frames.resized(image, width: Self.findMaxWidth, height: image.height * Self.findMaxWidth / image.width) : image
            guard let small, let reading = try? reader.recognize(small) else { return }
            let lines = reading.lines.compactMap { line -> TextLine? in
                let clean = OcrNoise.clean(line.text)
                return clean.isEmpty ? nil : TextLine(clean, box: line.box)
            }
            self.learnBand(lines, now: Int64(now * 1000))
        }
    }

    /// Tam karenin okumasını sınıflar; şerit belirgin biçimde değiştiyse okunan alanı günceller.
    private func learnBand(_ lines: [TextLine], now: Int64) {
        _ = finder.classify(lines, now: now)
        guard let band = finder.band else { return }
        let changed = autoLock.withLock { () -> Bool in
            // Şerit her yeni altyazıyla azıcık oynar; okunan alan yalnız belirgin değişince güncellenir.
            if let old = findBand, abs(old.top - band.top) <= 0.035, abs(old.bottom - band.bottom) <= 0.035 { return false }
            findBand = band
            autoBand = band
            autoRegion = Region(top: max(0, band.top - Self.bandMarginTop), bottom: min(0.99, band.bottom + Self.bandMarginBottom),
                                left: Self.autoStart.left, right: Self.autoStart.right)
            regionMoved = true
            return true
        }
        if changed { log(2, "otomatik: altyazı şeridi %\(Int(band.top * 100))–%\(Int(band.bottom * 100)) (okunan alan güncellendi)") }
    }

    // MARK: - Ek alanlar (RegionWatcher)
    // Görev yazısı, ipucu kutusu, telefon mesajı gibi alanlar altyazıdan ayrı, kendi kuyruğunda okunur (Android:
    // updateRegionWatcher). Tur en çok 450 ms'de bir atılır; çeviriler TV'ye ayrı kutu olarak gider. Yalnız en az bir alan
    // açıkken çalışır; ek alan satırları ortak havuza gönderilmez.

    private let regionQueue = DispatchQueue(label: "gt.regions", qos: .utility)
    private let regionPrefetch = DispatchQueue(label: "gt.region-translate", qos: .utility)
    private var regionWatcher: RegionWatcher?
    private var regionTranslator: TextTranslating?
    private var regionPackLookup: ((String) -> PackMatch?)?

    private final class Regions: RegionSender {
        weak var engine: Engine?
        init(_ engine: Engine) { self.engine = engine }
        func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) {
            engine?.server.sendRegion(id: id, text: text, box: box, lineHeight: lineHeight)
            // Telefon mesajı kartı TV'de ayrıca oyundaki gibi bir sohbet balonu olarak da gösterilir (Windows: RegionFanout).
            if id == Engine.messageCardId { engine?.sendChat(text, lineHeight: lineHeight) }
            engine?.emitRegion(.show(id: id, text: text, box: box, lineHeight: lineHeight))
        }
        func clearRegions() {
            engine?.server.clearRegions()
            engine?.emitRegion(.clearAll)
        }
    }
    private lazy var regionSender = Regions(self)

    // MARK: - Ekranı çevir (Mac: ⌥⌘T)
    // Karenin tamamı bir kez okunur, yazı grupları ayrı ayrı çevrilir (çekirdeğin ScreenTranslation'ı) ve TV her
    // çeviriyi kendi İngilizce yazısının üstüne koyar. Çeviri sürerken ya da çeviriler TV'deyken yeniden çağırmak onları
    // kaldırır (Windows ve eski Mac uygulamasıyla aynı).

    /// Süren "ekranı çevir" işi ve numarası (denetim kuyruğunda).
    private var screenTask: Task<Void, Never>?
    private var screenNumber = 0
    /// TV'deki ekran çevirilerinin kalkacağı an (`now()` cinsinden).
    private var screenShownUntil: TimeInterval = 0

    /// Çeviri açıkken son karenin tamamını çevirip TV'ye gönderir; yeniden çağrılınca çevirileri kaldırır.
    public func translateScreen() {
        control.async { [self] in
            guard isRunning(), let image = frameLock.withLock({ frame }), let translator = regionTranslator else {
                return log(1, "ekranı çevir: çeviri açık değil ya da kare yok")
            }
            if screenTask != nil || Self.now() < screenShownUntil { return cancelScreen() }
            screenNumber += 1
            let number = screenNumber
            let language = settings.sourceLanguage, ui = settings.uiLanguage
            showSubtitle(UiText.t("screen.reading", setting: ui), durationMs: 2500, box: nil, replaces: false)
            log(2, "ekranı çevir: okunuyor")
            screenTask = Task.detached(priority: .userInitiated) { [weak self] in
                guard let self else { return }
                do {
                    let reading = try VisionReader(language: language).readLines(image, deep: false)
                    let items = try await ScreenTranslation.translate(reading, using: { text in
                        await translator.translate(text) ?? text
                    }) { shown in
                        guard !Task.isCancelled else { return }
                        let milliseconds = ScreenTranslation.displayMilliseconds(shown)
                        self.server.sendScreen(shown, durationMs: milliseconds)
                        self.control.async { if self.screenNumber == number { self.screenShownUntil = Self.now() + Double(milliseconds) / 1000 } }
                    }
                    try Task.checkCancellation()
                    self.clearSubtitle()
                    if items.isEmpty { self.showSubtitle(UiText.t("screen.empty", setting: ui), durationMs: 2500, box: nil, replaces: false) }
                    self.log(2, "ekranı çevir: \(items.count) yazı grubu")
                } catch is CancellationError {
                    return
                } catch {
                    self.log(1, "ekranı çevir başarısız: \(error)")
                    self.clearSubtitle()
                }
                self.control.async { if self.screenNumber == number { self.screenTask = nil } }
            }
        }
    }

    /// Denetim kuyruğunda: süren ekran çevirisi iptal edilir, TV'deki çeviriler kalkar.
    private func cancelScreen() {
        let wasActive = screenTask != nil || Self.now() < screenShownUntil
        screenNumber += 1
        screenTask?.cancel()
        screenTask = nil
        screenShownUntil = 0
        guard wasActive else { return }
        server.clearScreen()
        clearSubtitle()
    }

    /// Denetim kuyruğunda: ek alan okuyucusu gerekiyorsa kurulur ya da güncellenir, gerekmiyorsa kaldırılır.
    private func updateRegionWatcher() {
        guard isRunning(), pipeline != nil, let engine = regionTranslator, !settings.watchedAreas.isEmpty else {
            if let watcher = regionWatcher {
                watcher.reset()
                log(2, "ek alanlar kapandı")
            }
            regionWatcher = nil
            return
        }
        let translate: TextTranslate = { text in Engine.blocking { await engine.translate(text) } }
        let watcher: RegionWatcher
        if let existing = regionWatcher {
            watcher = existing
        } else {
            let language = settings.sourceLanguage
            let queue = regionQueue, prefetch = regionPrefetch
            watcher = RegionWatcher(reader: IconReader(recognize: { image in try VisionReader(language: language).ocrLines(image) }),
                                    translator: translate, server: regionSender, intervalMs: RegionWatcher.phoneIntervalMs,
                                    executor: { work in queue.async(execute: work) }, prefetchExecutor: { work in prefetch.async(execute: work) })
            // Okuyucu kumanda simgelerini görüntüden tanır: tuş ipuçları atılmaz, simgesiyle çevrilir ("Hold ✕ to climb").
            watcher.keepsPrompts = true
            watcher.log = { [weak self] text in self?.log(2, text) }
            // Ek alana düşen altyazı satırı ek alanda çevrilmez.
            watcher.skipLine = { [weak self] text in
                let shown = self?.stateLock.withLock { self?.lastSource ?? "" } ?? ""
                return ExtraAreas.skipLine(text, shownSource: shown.isEmpty ? nil : shown)
            }
            log(2, "ek alanlar açık: \(settings.watchedAreas.count)")
        }
        watcher.translator = translate
        watcher.packLookup = regionPackLookup
        // GTA 6 telefon mesajı kartı (Windows: UpdateRegionWatcher): arama kartı çevrilmez, kartın süsleri ve satır
        // başındaki simge atılır (kalan satırlar sohbet balonu için saklanır); ilk satır aşağıdaysa kartın üstündeki şerit
        // yeniden okunur; gönderen adı çevrilmez. Kart izlenmiyorsa (ayar kapalı ya da oyun GTA 6 değil) okuma olduğu gibi.
        watcher.shapeReading = { [weak self] area, reading in
            guard area.id == Engine.messageCardId, let self, self.cardActive else { return reading }
            return self.cardLock.withLock { self.cardWatch.note(reading) }
        }
        watcher.retryStrip = { [weak self] area, reading in
            guard area.id == Engine.messageCardId, self?.cardActive == true else { return nil }
            return MessageCard.retryStrip(reading)
        }
        watcher.keepAsIs = { [weak self] area, paragraph in
            area.id == Engine.messageCardId && self?.cardActive == true && MessageCard.keepsAsIs(paragraph)
        }
        // Tuş simgelerinin kumandası: ayar Otomatik ise Xbox kaynağında Xbox, PS5'te PlayStation (Android 931fb33).
        watcher.setButtonLayout(ButtonLayout.parse(settings.buttonLayout), xboxSource: store.consoleKind == Store.kindXbox)
        if settings.sourceLanguage == "en" {
            let words = EnglishWords.builtIn
            watcher.wordCheck = { words.isWord($0) }
        } else {
            watcher.wordCheck = nil
        }
        regionWatcher = watcher
    }

    /// Kare geldikçe çağrılır; tur vakti geldiyse ek alanlar arka planda okunur (hemen döner).
    private func offerRegions(_ image: CGImage) {
        offerHints(image)
        offerMenu(image)
        sendProfileIfChanged()
        guard let watcher = regionWatcher else { return }
        watcher.offer(FrameAreas(image: image), areas: offeredAreas(image))
    }

    // MARK: - GTA 6 telefon mesajı kartı
    // Windows 1.9.4'teki gibi (AppController.OfferedAreas / SendChat): telefon kapalıyken sağ altta beliren mesaj kartı
    // karede renginden aranır (MessageCardWatch); "phone_message" alanı kartın bulunduğu yerden okunur, kart yoksa o alan
    // okunmaz. Kartın çevirisi TV'ye ayrıca oyundaki kartın yerinde, aynı renklerde bir sohbet balonu olarak gider
    // (`chat` olayı); kartın uygulama işareti resim olarak eklenir. Ayar kapalıysa ya da oyun GTA 6 değilse alan sabit
    // kutusundan düz okunur.

    static let messageCardId = "phone_message"
    /// Kartın arandığı karenin en büyük yüksekliği (kart ve işaret eşikleri 1080p karelere göre).
    private static let cardFindHeight = 1080
    private let cardQueue = DispatchQueue(label: "gt.card", qos: .utility)
    private let cardLock = NSLock()
    // cardLock altında.
    private var cardWatch = MessageCardWatch()
    private var lastChatLogged: String?
    private var chatShown = false
    // frameLock altında.
    private var cardBusy = false
    private var cardCheckedAt: TimeInterval = 0
    /// Kartın son bulunduğu yer (nil: kart yok).
    private var cardBox: TextBox?
    /// Kart izleniyor mu (ayar açık, oyun GTA 6, "phone_message" alanı seçili).
    private var cardOn = false
    /// GTA 6 telefonu açık mı (açıkken kart aranmaz: telefondaki mesajlar kart sanılmasın).
    private var phoneOpen = false

    private var cardActive: Bool { frameLock.withLock { cardOn } }

    /// Ek alan okuyucusuna verilecek alanlar: kart izleniyorsa "phone_message" alanının yeri kartın yeri olur, kart yoksa
    /// o alan bu turda okunmaz.
    private func offeredAreas(_ image: CGImage) -> [WatchedArea] {
        let areas = settings.watchedAreas
        guard let card = areas.first(where: { $0.id == Self.messageCardId }), settings.gta6MessageCard, isGta6() else {
            if frameLock.withLock({ cardOn }) { resetCard() }
            return areas
        }
        updateCard(image)
        let box = frameLock.withLock { cardBox }
        let others = areas.filter { $0.id != Self.messageCardId }
        guard let box else { return others }
        return others + [WatchedArea(id: card.id, name: card.name, region: box)]
    }

    /// Kart en çok 100 ms'de bir, kendi kuyruğunda aranır (önceki arama sürüyorsa kare atlanır). Renk, işaret ve arama
    /// aynı kareden yapılır.
    private func updateCard(_ image: CGImage) {
        let now = Self.now()
        let go = frameLock.withLock { () -> Bool in
            cardOn = true
            guard !cardBusy, now - cardCheckedAt >= 0.1 else { return false }
            cardBusy = true
            cardCheckedAt = now
            return true
        }
        guard go else { return }
        cardQueue.async { [weak self] in
            guard let self else { return }
            defer { self.frameLock.withLock { self.cardBusy = false } }
            guard let pixels = Frames.scaled(image, maxHeight: Self.cardFindHeight) else { return }
            let open = self.frameLock.withLock { self.phoneOpen }
            let (previous, found): (TextBox?, TextBox?) = self.cardLock.withLock {
                (self.cardWatch.card, self.cardWatch.update(pixels, nowMs: monotonicMilliseconds(), phoneOpen: open))
            }
            let kept = self.frameLock.withLock { () -> Bool in
                guard self.cardOn else { return false }
                self.cardBox = found
                return true
            }
            guard kept, found != previous else { return }
            if let shown = found {
                self.log(2, "bildirim kutusu: x %\(Int(shown.left * 100))–\(Int(shown.right * 100)), y %\(Int(shown.top * 100))–\(Int(shown.bottom * 100))")
            } else {
                self.log(2, "bildirim kutusu kalktı")
            }
        }
    }

    /// Kart izlemesini sıfırlar (durdurma, ayar kapandı, oyun değişti); TV'deki sohbet balonu kalkar.
    private func resetCard() {
        frameLock.withLock {
            cardOn = false
            cardBox = nil
        }
        cardQueue.async { [weak self] in
            guard let self else { return }
            let shown: Bool = self.cardLock.withLock {
                self.cardWatch = MessageCardWatch()
                self.lastChatLogged = nil
                defer { self.chatShown = false }
                return self.chatShown
            }
            if shown { self.server.sendChat(sender: nil, text: "", box: nil, background: nil, foreground: nil) }
        }
    }

    /// Kartın çevirisini sohbet balonu olarak gönderir (Windows: SendChat): ilk satır gönderen adıysa ayrı gösterilir, kartın
    /// uygulama işareti resim olarak eklenir. Metin boşsa ya da kart ekranda değilse balon kalkar. Ek alan kuyruğunda.
    fileprivate func sendChat(_ text: String, lineHeight: Double?) {
        let active = cardActive
        let (chat, frame, wasShown): (MessageCard.Chat?, PixelImage?, Bool) = cardLock.withLock {
            let chat = active ? cardWatch.chat(text) : nil
            defer { chatShown = chat != nil }
            return (chat, cardWatch.frame, chatShown)
        }
        guard let chat else {
            // Kart izlenmiyorsa balon yalnız gösteriliyorsa kaldırılır.
            if active || wasShown { server.sendChat(sender: nil, text: "", box: nil, background: nil, foreground: nil) }
            return
        }
        var badge: String?
        if let mark = chat.badge, let frame { badge = server.publishImage(FramePng.encode(frame, mark)) }
        let logged: Bool = cardLock.withLock {
            guard chat.message != lastChatLogged else { return false }
            lastChatLogged = chat.message
            return true
        }
        if logged {
            log(2, "bildirim balonu: ad \(chat.sender ?? "yok"), ad satırı \(chat.senderLineFound ? "var" : "bulunamadı"), resim yok, " +
                   "işaret \(badge == nil ? "yok" : "var")")
        }
        // Kişinin resmi henüz alınmıyor; sunucu ve sayfa yerini hazır tutuyor.
        server.sendChat(sender: chat.sender, text: chat.message, box: chat.box, background: chat.background, foreground: chat.foreground,
                        lineHeight: lineHeight, avatar: nil, badge: badge)
    }

    // MARK: - GTA 6 profili ve tuş ipuçları
    // Windows'taki gibi: GTA 6 oynanırken profil ve sürekli okunan alanları TV'ye bildirilir (`profile` olayı; TV alan
    // kutularını profile göre çizer). Sağ alttaki tuş ipuçları ("✕ Bin", cevap seçenekleri) 500 ms'de bir okunur,
    // çevrilip `hints` olayıyla gider (yalnız Türkçede: komutların hazır karşılıkları Türkçe).

    private let hintQueue = DispatchQueue(label: "gt.hints", qos: .utility)
    // frameLock altında.
    private var hintBusy = false
    private var hintReadAt: TimeInterval = 0
    private var profileCheckedAt: TimeInterval = 0
    // Yalnız ipucu kuyruğunda.
    private var shownHints: [ButtonHint] = []
    private var pendingHints: [ButtonHint]?
    private var hintMisses = 0
    private var choiceCache: [String: String] = [:]

    /// Profil olayı en çok 2 sn'de bir yeniden kurulur (aynısı gönderilmez).
    private func sendProfileIfChanged() {
        let now = Self.now()
        let go = frameLock.withLock { () -> Bool in
            guard now - profileCheckedAt >= 2 else { return false }
            profileCheckedAt = now
            return true
        }
        guard go else { return }
        guard isGta6(), let profile = GameProfiles.find("gta6") else {
            server.sendProfile(id: nil, areas: [])
            return
        }
        let areas = settings.watchedAreas.map { area in
            SubtitleFrames.ProfileFrameArea(id: area.id, kind: profile.areas.first { $0.id == area.id }?.kind ?? "", box: area.region)
        }
        server.sendProfile(id: profile.id, areas: areas)
    }

    private func offerHints(_ image: CGImage) {
        let current = settings
        guard current.gta6Hud, current.targetLanguage == "tr", current.sourceLanguage == "en", isGta6() else { return }
        let now = Self.now()
        let go = frameLock.withLock { () -> Bool in
            guard !hintBusy, now - hintReadAt >= 0.5 else { return false }
            hintBusy = true
            hintReadAt = now
            return true
        }
        guard go else { return }
        hintQueue.async { [weak self] in
            guard let self else { return }
            defer { self.frameLock.withLock { self.hintBusy = false } }
            guard let crop = Frames.crop(image, to: ButtonHints.area),
                  let reading = try? VisionReader(language: "en").readLines(crop, deep: false) else { return }
            let hints = self.withChoicesTranslated(ButtonHints.find(reading))
            if hints.isEmpty {
                self.pendingHints = nil
                // İpuçları iki okumada üst üste bulunamazsa kalkar (tek kötü okuma onları silmesin).
                self.hintMisses += 1
                if !self.shownHints.isEmpty, self.hintMisses >= 2 { self.publishHints([]) }
                return
            }
            self.hintMisses = 0
            if ButtonHints.same(hints, self.shownHints) { return }
            // Azalan ipucu listesi ancak iki okuma aynı gelirse gösterilir.
            if hints.count < self.shownHints.count, self.pendingHints.map({ !ButtonHints.same(hints, $0) }) ?? true {
                self.pendingHints = hints
                return
            }
            self.publishHints(hints)
        }
    }

    /// Cevap seçenekleri (İngilizcesi okunan ipuçları) çevrilir: önce paketten, yoksa motordan; oyundaki gibi büyük
    /// harfle yazılır. Motor çeviremezse o seçenek gösterilmez.
    private func withChoicesTranslated(_ hints: [ButtonHint]) -> [ButtonHint] {
        guard hints.contains(where: { $0.english != nil }) else { return hints }
        let turkish = Locale(identifier: "tr_TR")
        var done: [ButtonHint] = []
        for hint in hints {
            guard let english = hint.english else {
                done.append(hint)
                continue
            }
            var translated = choiceCache[english]
            if translated == nil {
                // Seçenek oyunda büyük harfle yazılı; paket ve motor için cümle biçimine çevrilir.
                let sentence = english.count <= 1 ? english : String(english.prefix(1)) + english.dropFirst().lowercased()
                if let packed = regionPackLookup?(sentence)?.text {
                    translated = packed
                } else if let translator = regionTranslator,
                          let result = Engine.blocking({ await translator.translate(sentence) })?.trimmingCharacters(in: .whitespacesAndNewlines),
                          !result.isEmpty {
                    log(2, "cevap seçeneği motora gitti: \(english)")
                    translated = result
                } else {
                    continue
                }
                choiceCache[english] = translated
            }
            var shown = hint
            shown.text = translated!.uppercased(with: turkish)
            done.append(shown)
        }
        return done
    }

    private func publishHints(_ hints: [ButtonHint]) {
        shownHints = hints
        pendingHints = nil
        server.sendHints(hints)
        if !hints.isEmpty { log(2, "tuş ipuçları: \(hints.map(\.text).joined(separator: ", "))") }
    }

    // MARK: - GTA menüsü
    // Windows'taki gibi: duraklatma menüsü, harita kartları ve sekme çubuğu okunur (GtaMenuWatcher, 250 ms'de bir);
    // çevirisi `menu` olayıyla TV'de menünün üstüne çizilir, menü kapanınca kalkar. Menü yazıları paketten, yoksa
    // motordan çevrilir. Oynanan oyun bilinmiyorsa ya da GTA ise aranır.

    private let menuLock = NSLock()
    /// menuLock altında; ilk karede kurulur, oturum bitince atılır.
    private var menuWatcher: GtaMenuWatcher?
    private var menuOfferedAt: TimeInterval = 0

    private func menuAllowed() -> Bool {
        let name = stateLock.withLock { runningGame }
        return name.isEmpty || name.localizedCaseInsensitiveContains("Grand Theft Auto") || name.localizedCaseInsensitiveContains("GTA")
    }

    private func offerMenu(_ image: CGImage) {
        guard menuAllowed(), regionTranslator != nil else { return }
        let now = Self.now()
        let watcher = menuLock.withLock { () -> GtaMenuWatcher? in
            guard now - menuOfferedAt >= 0.25 else { return nil }
            menuOfferedAt = now
            if menuWatcher == nil { menuWatcher = makeMenuWatcher() }
            return menuWatcher
        }
        guard let watcher, let frame = Frames.pixels(image, region: TextBox(left: 0, top: 0, right: 1, bottom: 1)) else { return }
        watcher.feed(frame)
    }

    private func makeMenuWatcher() -> GtaMenuWatcher {
        let language = settings.sourceLanguage
        let target = settings.targetLanguage
        let watcher = GtaMenuWatcher(
            reader: { IconReader(recognize: { image in try VisionReader(language: language).ocrLines(image) }) },
            translator: { [weak self] in
                guard let translator = self?.regionTranslator else { return nil }
                return MenuTranslator(batchSize: 1) { texts in
                    texts.map { text in Engine.blocking({ await translator.translate(text) }) ?? text }
                }
            },
            pack: { [weak self] text in self?.regionPackLookup?(text)?.text },
            send: { [weak self] overlay in self?.server.sendMenu(SubtitleFrames.MenuFrame(overlay)) },
            clear: { [weak self] in self?.server.clearMenu() },
            publishImage: { [weak self] png in self?.server.publishImage(png) ?? "" })
        watcher.culture = { Locale(identifier: target) }
        watcher.note = { [weak self] text in self?.log(2, text) }
        return watcher
    }

    private func resetMenu() {
        let watcher = menuLock.withLock { () -> GtaMenuWatcher? in
            defer { menuWatcher = nil }
            return menuWatcher
        }
        watcher?.dispose()
        server.clearMenu()
    }

    // MARK: - GTA 6 telefonu
    // Windows 1.9.4'teki gibi (AppController.GuardPhone / StepProfilePhoneAsync): telefon ekranı karede renginden bulunur
    // (PhoneScreen, en çok 100 ms'de bir), açık telefon PhoneSession'la okunur (300 ms'de bir), her parçası (başlık,
    // mesaj, liste satırı) çevrilip telefonun yanında panel olarak TV'ye gider (`phone` olayı, TV 1.0.21+). Telefonun
    // içindeki yazı altyazı sayılmaz. Yalnız İngilizce oyunda ve ayar açıkken çalışır.

    private let phoneQueue = DispatchQueue(label: "gt.phone", qos: .utility)
    /// Telefon ekranının arandığı karenin en büyük yüksekliği (eşikler yüksekliğe göre ölçeklenir).
    private static let phoneFindHeight = 720
    private static let phoneSectionHeaders: Set<String> = ["suggested", "messages", "pinned", "recent", "contacts", "favorites", "favourites"]
    /// Telefon panelinin renkleri (Windows'takiyle aynı): ekran zemini, gelen ve giden balon, yazı.
    private static let phoneScreenColor = "rgb(236, 236, 240)"
    private static let phoneIncomingBubble = "rgb(255, 255, 255)"
    private static let phoneOutgoingBubble = "rgb(206, 225, 250)"
    private static let phoneInk = "rgb(28, 28, 32)"

    // Aşağıdakiler yalnız telefon kuyruğunda kullanılır.
    private var phoneSession: PhoneSession?
    private let phoneMemory = PhoneMemory()
    private var phoneCache: [String: String] = [:]
    private var phoneKept: TextBox?
    private var phoneFoundAt: TimeInterval = 0
    private var phoneSeenAt: TimeInterval = 0
    private var phoneStepAt: TimeInterval = 0
    private var lastPhoneNote: String?
    /// Eski TV uygulamasına (1.0.21'den önce) giden "ekranı çevir" çevirileri gösteriliyor mu.
    private var phoneScreenSent = false

    // frameLock altında.
    private var phoneBusy = false
    private var phoneGuardAt: TimeInterval = 0
    /// Altyazı okumasından çıkarılan telefon bölgesi (açık telefon ya da yeni bulunmuş aday; çevresiyle).
    private var phoneExclusion: TextBox?
    /// Telefonda son 30 sn'de görülen yazılar (harf ve rakamları) → görüldüğü an.
    private var phoneTexts: [String: TimeInterval] = [:]

    private func offerPhone(_ image: CGImage) {
        let current = settings
        guard current.gta6Phone, current.sourceLanguage == "en", let translator = regionTranslator else { return }
        let now = Self.now()
        let go = frameLock.withLock { () -> Bool in
            guard !phoneBusy, now - phoneGuardAt >= 0.1 else { return false }
            phoneBusy = true
            phoneGuardAt = now
            return true
        }
        guard go else { return }
        phoneQueue.async { [weak self] in
            guard let self else { return }
            defer { self.frameLock.withLock { self.phoneBusy = false } }
            self.stepPhone(image, translator: translator, column: current.gta6PhoneColumn)
        }
    }

    /// Telefon kuyruğunda: telefonu arar, açıksa okuyup paneli gönderir.
    private func stepPhone(_ image: CGImage, translator: TextTranslating, column: Bool) {
        let now = Self.now()
        guard let small = Frames.scaled(image, maxHeight: Self.phoneFindHeight) else { return }
        // Bir an bulunamayan telefon yerinde duruyorsa (açıkken ya da 3 sn içinde bulunmuşsa) tutulur.
        var found = PhoneScreen.find(small)
        if let seen = found {
            phoneKept = seen
            phoneFoundAt = now
        } else if let kept = phoneKept, phoneSession?.isOpen == true || now - phoneFoundAt <= 3, PhoneScreen.stillThere(small, kept) {
            found = kept
        } else {
            phoneKept = nil
        }
        if let phone = found {
            phoneSeenAt = now
            let area = TextBox(left: max(0, phone.left - 0.03), top: max(0, phone.top - 0.03), right: min(1, phone.right + 0.03), bottom: min(1, phone.bottom + 0.03))
            frameLock.withLock { phoneExclusion = area }
        } else if now - phoneSeenAt > 1, phoneSession?.isOpen != true {
            frameLock.withLock { phoneExclusion = nil }
        }
        // Telefon 300 ms'de bir okunur; aday yokken ve telefon kapalıyken okunacak bir şey yok.
        guard now - phoneStepAt >= 0.3, found != nil || phoneSession?.isOpen == true else { return }
        phoneStepAt = now
        guard let full = Frames.pixels(image, region: TextBox(left: 0, top: 0, right: 1, bottom: 1)) else { return }
        let session = phoneSession ?? PhoneSession(reader: IconReader(recognize: { image in try VisionReader(language: "en").ocrLines(image) }))
        if phoneSession == nil {
            session.known = { [weak self] text in
                guard let self else { return false }
                return self.phoneCache[text] != nil || self.regionPackLookup?(text) != nil
            }
            phoneSession = session
        }
        let change: PhoneChange, view: PhoneView?
        do {
            (change, view) = try session.step(full, found: found)
        } catch {
            log(2, "telefon okunamadı: \(error)")
            return
        }
        if let note = session.note, note != lastPhoneNote { log(2, note) }
        lastPhoneNote = session.note
        if change == .close {
            frameLock.withLock { phoneOpen = false }
            server.sendPhone(screen: nil, pieces: [])
            if phoneScreenSent { server.clearScreen() }
            phoneScreenSent = false
            frameLock.withLock { phoneExclusion = nil }
            log(2, "telefon kapandı")
            return
        }
        guard change == .show, let view else { return }
        let s = view.screen
        frameLock.withLock {
            phoneOpen = true
            phoneExclusion = TextBox(left: max(0, s.left - 0.02), top: max(0, s.top - 0.02), right: min(1, s.right + 0.02), bottom: min(1, s.bottom + 0.02))
        }
        // Mesajlar önce çevrilip hatırlanır: aynı ekrandaki kesik önizlemeler bunlardan tamamlanır.
        for message in view.pieces where message.kind == .incoming || message.kind == .outgoing {
            phoneMemory.remember(message.text, translatePhone(translator, message.text))
        }
        var panel: [SubtitleFrames.PhonePanelPiece] = []
        var items: [ScreenTranslation.Item] = []
        for piece in view.pieces {
            notePhoneText(piece.text)
            if let name = piece.name { notePhoneText(name) }
            let background = piece.kind == .outgoing ? Self.phoneOutgoingBubble : Self.phoneIncomingBubble
            let translation: String
            if piece.kind == .title || piece.kind == .place {
                translation = piece.text
            } else if piece.text.isEmpty {
                translation = ""
            } else if PhonePieces.isNameList(piece.text) {
                translation = piece.text
            } else if piece.kind == .listRow, PhoneMemory.isCut(piece.text) {
                translation = phoneMemory.complete(piece.text) ?? translatePhone(translator, PhoneMemory.visibleHead(piece.text), pack: false) + "…"
            } else if piece.kind == .section {
                translation = Self.phoneSectionHeaders.contains(piece.text.trimmingCharacters(in: .whitespaces).lowercased())
                    ? translatePhone(translator, piece.text) : piece.text
            } else {
                translation = translatePhone(translator, piece.text)
            }
            panel.append(SubtitleFrames.PhonePanelPiece(kind: piece.kind.rawValue.lowercased(), text: translation, name: piece.name, box: piece.box,
                                                        background: background, foreground: Self.phoneInk))
            if piece.kind != .title && piece.kind != .place {
                items.append(ScreenTranslation.Item(source: piece.text, translation: translation, box: piece.box, lineHeight: (piece.box.bottom - piece.box.top) / 2))
            }
        }
        if phoneCache.count > 300 { phoneCache.removeAll() }
        // Eski TV uygulaması telefon panelini bilmez: ona çeviriler ekran çevirisi gibi yazıların yerinde gider.
        if server.tvAppVersions.contains(where: { !SubtitleFrames.version($0, atLeast: SubtitleFrames.phoneTvVersion) }) {
            server.sendScreen(items, durationMs: 60000)
            phoneScreenSent = true
        }
        server.sendPhone(screen: s, pieces: panel, background: Self.phoneScreenColor, foreground: Self.phoneInk, column: column)
        log(2, "telefon: \(panel.count) parça")
    }

    /// Telefon yazısının çevirisi: önce önbellekten, sonra (`pack` ise) paketten, yoksa motordan. Kesik yazının çevirisi
    /// de kesik biter.
    private func translatePhone(_ translator: TextTranslating, _ text: String, pack: Bool = true) -> String {
        if let cached = phoneCache[text] { return cached }
        var translation = text
        if pack, let packed = regionPackLookup?(text)?.text {
            translation = packed
        } else if let translated = Engine.blocking({ await translator.translate(text) })?.trimmingCharacters(in: .whitespacesAndNewlines), !translated.isEmpty {
            translation = translated
        }
        translation = RegionWatcher.keepCut(text, translation)
        phoneCache[text] = translation
        return translation
    }

    private static func phoneKey(_ text: String) -> String {
        String(text.lowercased().unicodeScalars.filter { CharacterSet.alphanumerics.contains($0) }.map(Character.init))
    }

    /// Telefonda görülen yazı not edilir (8 harf ve rakamdan kısaysa sayılmaz).
    private func notePhoneText(_ text: String) {
        let key = Self.phoneKey(text)
        guard key.count >= 8 else { return }
        let now = Self.now()
        frameLock.withLock {
            if phoneTexts.count > 200 { phoneTexts.removeAll() }
            phoneTexts[key] = now
        }
    }

    /// Altyazı okumasından telefonun içine düşen ve son 30 sn'de telefonda görülen satırlar çıkarılır (Windows:
    /// WithoutPhoneCandidate, IsPhoneText). Konuşmacı adlı satır ("Lucia: …") altyazıdır; satır telefonun kenarından
    /// biraz taşabilir.
    private func withoutPhone(_ lines: [TextLine]) -> [TextLine] {
        guard !lines.isEmpty else { return lines }
        let now = Self.now()
        let (area, texts) = frameLock.withLock { (phoneExclusion, phoneTexts) }
        if area == nil && texts.isEmpty { return lines }
        let kept = lines.filter { line in
            let key = Self.phoneKey(line.text)
            if key.count >= 8, texts.contains(where: { now - $0.value < 30 && ($0.key.contains(key) || key.contains($0.key)) }) { return false }
            guard let c = area, let box = line.box, !Self.hasSpeakerLabel(line.text) else { return true }
            let slack = (c.right - c.left) * 0.12
            let cx = (box.left + box.right) / 2, cy = (box.top + box.bottom) / 2
            return !(cx >= c.left && cx <= c.right && cy >= c.top && cy <= c.bottom && box.left >= c.left - slack && box.right <= c.right + slack)
        }
        if kept.count < lines.count { log(3, "telefondaki satır altyazı sayılmadı") }
        return kept
    }

    private static func hasSpeakerLabel(_ text: String) -> Bool {
        let line = text.drop(while: { $0.isWhitespace })
        guard let colon = line.range(of: ": "), let first = line.first, first.isUppercase else { return false }
        let label = line[line.startIndex..<colon.lowerBound]
        guard (2...30).contains(label.utf16.count) else { return false }
        return label.split(separator: " ").filter { $0 != "&" }.count <= 3 &&
            label.allSatisfy { $0.isLetter || " -.'’&".contains($0) }
    }

    /// Telefon izlemesini sıfırlar (oturum sonu); TV'deki panel kalkar.
    private func resetPhone() {
        frameLock.withLock {
            phoneExclusion = nil
            phoneOpen = false
            phoneTexts.removeAll()
        }
        phoneQueue.async { [weak self] in
            guard let self else { return }
            self.phoneSession?.reset()
            self.phoneKept = nil
            self.phoneScreenSent = false
        }
        server.sendPhone(screen: nil, pieces: [])
    }

    /// Eşzamansız çeviriyi GCD kuyruğunda bekler (ek alan turları ve çekirdeğin eşzamanlı çevirmen arayüzü için).
    static func blocking(_ body: @escaping @Sendable () async -> String?) -> String? {
        final class Box: @unchecked Sendable { var value: String? }
        let box = Box()
        let done = DispatchSemaphore(value: 0)
        Task.detached {
            box.value = await body()
            done.signal()
        }
        done.wait()
        return box.value
    }

    // MARK: - Başka GameTranslator sunucusu

    /// Çeviri başladıktan 15 sn sonra TV hâlâ bağlanmadıysa ağda başka bir GameTranslator var mı bakılır: eski TV
    /// uygulaması ilk bulduğu sunucuya bağlanır, o da çoğu zaman açık duran bilgisayar uygulamasıdır.
    private func watchForOtherServer() {
        stateLock.withLock { otherServer = nil }
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 15) { [weak self] in
            guard let self, self.isRunning(), self.server.connectedClients == 0, let own = Self.localAddress() else { return }
            guard let found = OtherServers.find(own: own), self.isRunning(), self.server.connectedClients == 0 else { return }
            self.stateLock.withLock { self.otherServer = found }
            self.log(1, "ağda başka bir GameTranslator açık: \(found) (TV ona bağlanmış olabilir)")
            self.notifyChanged()
        }
    }

    // MARK: - Altyazı geçmişi

    private var historyFile: URL { filesDirectory.appendingPathComponent("history.json") }

    private func history() -> PhoneHistory {
        historyLock.withLock {
            if let historyStore { return historyStore }
            let loaded = PhoneHistory.load(from: historyFile)
            historyStore = loaded
            return loaded
        }
    }

    /// Geçmiş, en yenisi başta (arayüz için düz eşlemeler).
    public func historyEntries() -> [[String: Any]] {
        history().entries.map { ["source": $0.source, "translation": $0.translation, "date": $0.date, "fromPack": $0.fromPack] }
    }

    #if DEBUG
    /// Yalnız hata ayıklama: arayüzün gösterdiği evre (mağaza görselleri için; oturum açılmaz).
    public func debugPhase(_ value: String, tvClients: Int = 0) {
        setPhase(value)
    }

    /// Yalnız hata ayıklama: TV'ye ve telefondaki ekrana bir altyazı (mağaza görselleri için).
    public func debugShowSubtitle(_ text: String) {
        control.async { [self] in
            startServer()
            server.active = true
            showSubtitle(text, durationMs: 120_000, box: nil, replaces: false)
        }
    }

    /// Yalnız hata ayıklama: mağaza görselleri ve denemeler için geçmişe örnek satırlar (en eskisi önce).
    public func debugSeedHistory(_ entries: [(source: String, translation: String, fromPack: Bool)]) {
        let history = history()
        history.clear()
        var date = Int64(Date().timeIntervalSince1970 * 1000) - Int64(entries.count) * 9000
        for entry in entries {
            history.add(source: entry.source, translation: entry.translation, fromPack: entry.fromPack, date: date)
            date += 9000
        }
        saveHistory()
    }
    #endif

    public func clearHistory() {
        history().clear()
        saveHistory()
    }

    private func addToHistory(_ source: String, _ translation: String, fromPack: Bool) {
        if history().add(source: source, translation: translation, fromPack: fromPack) { saveHistory() }
    }

    private func saveHistory() {
        let current = history()
        let file = historyFile
        historyQueue.async { [weak self] in
            do { try current.save(to: file) } catch { self?.log(1, "geçmiş kaydedilemedi: \(error)") }
        }
    }

    // MARK: - Arayüz için yardımcılar

    /// Son karenin JPEG görüntüsü (bölge ayarı ve önizleme için); kare yoksa nil.
    public func snapshot(maxWidth: Int) -> Data? {
        guard let image = frameLock.withLock({ frame }) else { return nil }
        return Frames.jpeg(image, maxWidth: maxWidth)
    }

    public func sendTestSubtitle() {
        control.async { [self] in
            settings = store.settings
            startServer()
            server.active = true
            sendStyle()
            let r = settings.region
            showSubtitle(UiText.t("test.subtitle", setting: settings.uiLanguage), durationMs: 8000,
                         box: TextBox(left: 0.3, top: r.bottom - 0.1, right: 0.7, bottom: r.bottom - 0.03), replaces: false)
        }
    }

    /// Telefonun yerel ağdaki IPv4 adresi (Wi-Fi, en0 öncelikli).
    public static func localAddress() -> String? {
        var fallback: String?
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0, let first = list else { return nil }
        defer { freeifaddrs(list) }
        for pointer in sequence(first: first, next: { $0.pointee.ifa_next }) {
            let entry = pointer.pointee
            guard let address = entry.ifa_addr, address.pointee.sa_family == UInt8(AF_INET),
                  entry.ifa_flags & UInt32(IFF_UP) != 0, entry.ifa_flags & UInt32(IFF_LOOPBACK) == 0 else { continue }
            var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            guard getnameinfo(address, socklen_t(address.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST) == 0 else { continue }
            let text = String(cString: host)
            let name = String(cString: entry.ifa_name)
            if name == "en0" { return text }
            // Hücresel (pdp_ip) ve VPN (utun) adresleri TV'nin göreceği adres değildir.
            if fallback == nil, name.hasPrefix("en") || name.hasPrefix("bridge") { fallback = text }
        }
        return fallback
    }

    // MARK: - Arama ve eşleştirme

    /// Ağdaki PS5'leri arar. `extra`: elle girilen adresler (genel yayın bazı ağlarda geçmez).
    public func discover(extra: [String], timeoutMs: Int) async -> [[String: Any]] {
        let timeout = Duration.milliseconds(max(500, timeoutMs))
        var found: [String: ConsoleInfo] = [:]
        await withTaskGroup(of: [ConsoleInfo].self) { group in
            group.addTask { await Console.discover(timeout: timeout) }
            for host in Set(extra.map { $0.trimmingCharacters(in: .whitespaces) }) where !host.isEmpty {
                group.addTask { await Console.discover(timeout: timeout, host: host) }
            }
            for await list in group { for info in list { found[info.host] = info } }
        }
        return found.values.sorted { $0.host < $1.host }.map { ["host": $0.host, "name": $0.name, "awake": $0.isAwake] }
    }

    /// PS5'in "Cihaz Eşleştir" koduyla kayıt (en çok ~30 sn). Başarılıysa kaydı saklar.
    public func register(host: String, pin: Int) async -> [String: Any] {
        guard let account = store.accountId else { return ["ok": false, "detail": UiText.code("need_psn")] }
        log(2, "PS5 kaydı başlıyor: \(host)")
        do {
            let console = try await Registration.register(host: host, accountId: account, pin: UInt32(clamping: pin))
            let name = console.name.trimmingCharacters(in: .whitespaces).isEmpty ? "PS5" : console.name
            store.console = RegisteredConsole(host: host, name: name, registKey: console.registKey, morning: console.morning)
            log(2, "PS5 kaydı tamam: \(name)")
            return ["ok": true, "name": name, "host": host]
        } catch let error as Registration.RegistrationError {
            let detail: String
            switch error.kind {
            case .wrongAccount: detail = UiText.code("reg_unknown_account")
            case .wrongCode: detail = UiText.code("reg_bad_code")
            case .canceled: detail = UiText.code("cancelled")
            case .noAnswer: detail = UiText.code("reg_not_ready")
            case .noReply: detail = UiText.code("reg_no_reply")
            case .inUse: detail = UiText.code("in_use")
            // iPhone'da yerel ağ izni kapalıysa paket ağa çıkamaz; Ayarlar > Gizlilik > Yerel Ağ'dan açılır.
            case .localNetworkBlocked: detail = UiText.code("reg_unreachable")
            default: detail = error.detail ?? UiText.code("reg_no_reply")
            }
            log(0, "PS5 kaydı başarısız: \(error)")
            var result: [String: Any] = ["ok": false, "detail": detail]
            if let reason = error.reason { result["reason"] = Int(Int32(bitPattern: reason)) }
            return result
        } catch {
            log(0, "PS5 kaydı başarısız: \(error)")
            return ["ok": false, "detail": "\(error)"]
        }
    }
}
