// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import Darwin
import Foundation
import GameTranslatorCore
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

    // MARK: Parçalar

    public let store: Store
    let server = SubtitleServer()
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

    private let packLock = NSLock()
    private var packs: GamePackLibrary?

    private var historyStore: PhoneHistory?
    private let historyLock = NSLock()
    private let historyQueue = DispatchQueue(label: "gt.history", qos: .utility)

    /// Uygulamanın dosya klasörü (geçmiş, ortak havuz kuyruğu).
    let filesDirectory: URL
    /// Uygulamayla gelen oyun paketlerinin klasörü (Runner'ın "packs" klasörü); yoksa paketsiz.
    public var bundledPacks: URL? = Bundle.main.url(forResource: "packs", withExtension: nil)
    /// "GameTranslator 1.8.48" gibi; havuza gönderilir.
    public var appVersion: String = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "?"

    init(store: Store = Store(), filesDirectory: URL? = nil) {
        self.store = store
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        self.filesDirectory = filesDirectory ?? support.appendingPathComponent("GameTranslator", isDirectory: true)
        try? FileManager.default.createDirectory(at: self.filesDirectory, withIntermediateDirectories: true)
        settings = store.settings
        server.onClientsChanged = { [weak self] _ in self?.notifyChanged() }
        RemotePlayLog.observe { [weak self] line in self?.log(2, "remoteplay: \(line)") }
    }

    private static func now() -> TimeInterval { ProcessInfo.processInfo.systemUptime }

    // MARK: - Durum

    public func state() -> [String: Any] {
        let address = Self.localAddress()
        return stateLock.withLock {
            [
                "phase": phase, "message": message, "running": running, "tvClients": server.connectedClients,
                "otherServer": NSNull(), "serverPort": serverPort, "localAddress": address ?? NSNull(),
                "lastSource": lastSource, "lastTranslation": lastTranslation, "lastRead": lastRead,
                "frames": frameCount, "frameWidth": frameWidth, "frameHeight": frameHeight, "translated": translatedCount,
                "packHits": packHits, "packGame": packGame, "runningGame": runningGame, "nativeAvailable": true,
            ]
        }
    }

    public func logLines() -> [String] { logLock.withLock { logs } }

    /// Arayüz ve köprü tarafındaki olaylar da aynı günlüğe yazılır (Ayarlar > Günlük).
    public func note(_ level: Int, _ text: String) { log(level, text) }

    func log(_ level: Int, _ text: String) {
        let line = "\(level == 0 ? "E" : level == 1 ? "W" : "I") \(text)"
        #if DEBUG
        print("GameTranslator \(line)")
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
        let event = screenLine.show(text, durationMs: durationMs, replaces: replaces, now: Self.now())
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
            if store.consoleKind == Store.kindXbox { return setPhase("failed", UiText.code("need_xbox_setup")) }
            guard let console = store.console, let account = store.accountId else {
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
            startServer()
            buildPipeline()
            watchRunningGame()
            connect(console, account: account)
        }
    }

    public func stop() {
        let active = isRunning() || session != nil
        if active { setPhase("stopping") }
        control.async { [self] in
            guard isRunning() || session != nil else { return setPhase("idle") }
            stateLock.withLock { running = false; runningGame = "" }
            poolTimer?.cancel()
            poolTimer = nil
            gameTimer?.cancel()
            gameTimer = nil
            if let pool { DispatchQueue.global(qos: .utility).async { pool.flush() } }
            session?.stop()
            session = nil
            pipeline?.reset()
            pipeline = nil
            server.clearRegions()
            clearSubtitle()
            server.stop()
            stateLock.withLock { serverPort = 0 }
            frameLock.withLock { frame = nil }
            setPhase("idle")
        }
    }

    /// Ayarlar değişti: görünüm hemen TV'ye gider; dil ya da çeviri motoru değiştiyse hat yeniden kurulur.
    public func applySettings() {
        control.async { [self] in
            let before = settings
            let now = store.settings
            settings = now
            guard isRunning() else { return }
            if now.style != before.style { server.sendStyle(now.style.subtitleStyle) }
            if now.sharePool != before.sharePool { pool?.setEnabled(now.sharePool) }
            if now.engine != before.engine || now.deepLKey != before.deepLKey || now.sourceLanguage != before.sourceLanguage
                || now.targetLanguage != before.targetLanguage || now.glossary != before.glossary || now.packsEnabled != before.packsEnabled {
                buildPipeline()
            }
            if now.region != before.region || now.autoRegion != before.autoRegion {
                readQueue.async { self.scheduler.reset() }
                pipeline?.reset()
            }
        }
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
        server.active = true
        server.sendStyle(settings.style.subtitleStyle)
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
        let prefixed = PrefixTranslator(inner: engine)
        let words = s.sourceLanguage == "en" ? EnglishWords.builtIn : nil
        let misspelling = words.map { words in Misspelling(isWord: { words.isWord($0) }) }
        let continuation = ContinuationTranslator(
            inner: { text in await prefixed.translate(text.replacingOccurrences(of: "\n", with: " ")) },
            looksMisread: misspelling.map { m in { m.looksMisread($0) } },
            phrasebook: turkishExtras ? { ShortPhrases.translate($0) } : nil)
        let translator = ClosureTranslator { text in (try? await continuation.translate(text)) ?? nil }

        let built = SubtitlePipeline(translator: translator, sink: sink)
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
        if s.packsEnabled && turkishExtras, let library = packLibrary() {
            DispatchQueue.global(qos: .utility).async { [weak self] in
                let started = Date()
                let infos = library.infos
                self?.log(2, "oyun paketleri: \(infos.count) paket, \(infos.reduce(0) { $0 + $1.entries }) satır (\(Int(Date().timeIntervalSince(started) * 1000)) ms)")
                self?.applyDetectedGame(library)
            }
            let gate = PackGate()
            built.packLookup = { text in
                let match = PackTranslation.match(library, text)
                return library.gameKnown ? match : gate.filter(text, match)
            }
            built.onPackHit = { [weak self] source, match in
                guard let self else { return }
                self.lastPackSource = source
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
    }

    // MARK: - Oyun paketleri

    private func packLibrary() -> GamePackLibrary? {
        packLock.withLock {
            if let packs { return packs }
            guard let folder = bundledPacks else {
                log(1, "uygulamada oyun paketi yok")
                return nil
            }
            let library = GamePackLibrary(bundled: { GamePackLibrary.files(in: folder) }, userDirectory: nil)
            packs = library
            return library
        }
    }

    /// PS5'in bildirdiği oyunun paketi (varsa) seçilir; paketler kapalıysa ya da oyun yoksa seçim kalkar.
    private func applyDetectedGame(_ library: GamePackLibrary) {
        library.detected = settings.packsEnabled ? library.findByGameName(ps5Game?.name) : nil
    }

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
                setPhase("failed", UiText.code("no_wake"))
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
        guard go else { return }
        readQueue.async { [weak self] in
            self?.readFrame(image)
            self?.frameLock.withLock { self?.reading = false }
        }
    }

    /// Şerit öğrenilene kadar (otomatik bölge) okunan alan: ekranın alt yarısına yakın, kenarlar hariç. Otomatik altyazı
    /// bulma (SubtitleFinder) henüz taşınmadı; otomatikte bu geniş alan okunur ve altyazı bloğu içinden seçilir.
    static let autoStart = Region(top: 0.55, bottom: 0.98, left: 0.08, right: 0.92)

    private func readFrame(_ image: CGImage) {
        guard let current = pipeline else { return }
        let region = (settings.autoRegion ? Self.autoStart : settings.region).box
        guard let crop = Frames.crop(image, to: region) else { return }
        let lines: [String]
        let box: TextBox?
        switch scheduler.plan(signature: Frames.signature(of: crop)) {
        case .reuse:
            lines = lastLines
            box = lastBox
        case .read(let deep):
            do {
                var found = try reader.readLines(crop, deep: deep)
                // Kumanda ipuçları ve okuma çöpleri altyazı değildir; alandaki menüler yerine altyazı bloğu seçilir.
                found = found.withoutButtonPrompts().withoutOcrNoise().subtitleBlock(in: region)
                let placed = found.placed(in: region)
                lines = placed.lines.map(\.text)
                box = placed.box
                scheduler.record(placed.text)
                lastLines = lines
                lastBox = box
            } catch {
                log(1, "yazı tanıma başarısız: \(error)")
                return
            }
        }
        current.onRead(lines, box: box)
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
            server.sendStyle(settings.style.subtitleStyle)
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
