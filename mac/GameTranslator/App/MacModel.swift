// SPDX-License-Identifier: AGPL-3.0-only

import AppKit
import Foundation
import GameTranslatorCore
import GTNative
import Observation
import RemotePlay

/// Motorun arayüze yansıyan durumu (GTNative.Engine.state()'in tipli hâli; anahtarlar Android ve iPhone ile aynı).
struct EngineState: Equatable {
    var phase = "idle"
    var message = ""
    var running = false
    var tvClients = 0
    var otherServer: String?
    var serverPort = 0
    var localAddress: String?
    var lastSource = ""
    var lastTranslation = ""
    var lastRead = ""
    var frames: Int64 = 0
    var frameWidth = 0
    var frameHeight = 0
    var translated = 0
    var packHits = 0
    var packGame = ""
    var runningGame = ""

    init() {}

    init(_ map: [String: Any]) {
        phase = map["phase"] as? String ?? "idle"
        message = map["message"] as? String ?? ""
        running = map["running"] as? Bool ?? false
        tvClients = map["tvClients"] as? Int ?? 0
        otherServer = map["otherServer"] as? String
        serverPort = map["serverPort"] as? Int ?? 0
        localAddress = map["localAddress"] as? String
        lastSource = map["lastSource"] as? String ?? ""
        lastTranslation = map["lastTranslation"] as? String ?? ""
        lastRead = map["lastRead"] as? String ?? ""
        frames = (map["frames"] as? NSNumber)?.int64Value ?? 0
        frameWidth = map["frameWidth"] as? Int ?? 0
        frameHeight = map["frameHeight"] as? Int ?? 0
        translated = map["translated"] as? Int ?? 0
        packHits = map["packHits"] as? Int ?? 0
        packGame = map["packGame"] as? String ?? ""
        runningGame = map["runningGame"] as? String ?? ""
    }

    var streaming: Bool { phase == "streaming" }
    var connecting: Bool { ["starting", "connecting", "waking", "reconnecting"].contains(phase) }
    /// Çeviri açık ya da açılıyor (durdur düğmesi gösterilir).
    var active: Bool { running || !(phase == "idle" || phase == "failed") }
}

/// Mac arayüzünün tek modeli: GTNative motoru (PS5/Xbox oturumu, okuma, çeviri, TV sunucusu), kayıtlar ve TV kurulumu.
/// Bilgisayardaki AppController'ın karşılığı. Ana iş parçacığında yaşar; motor kendi kuyruklarında çalışır.
@MainActor
@Observable
final class MacModel {
    let engine: Engine
    let store: Store
    let tv: TvInstall
    let xbox = XboxAccount.shared
    /// Mac'e özgü tercihler (görüntü kaynağı, ekran katmanı, OBS görünümü, dublaj).
    let preferences = MacPreferences()

    private(set) var state = EngineState()
    /// Ayarlar (Android ve iPhone ile aynı JSON). Değiştirilince kaydedilir ve motora uygulanır.
    var settings: Settings {
        didSet {
            guard settings != oldValue else { return }
            store.settings = settings
            engine.applySettings()
        }
    }

    /// PS5 eşleştirmesi ve hesap.
    private(set) var console: RegisteredConsole?
    private(set) var hasAccount = false
    var consoleKind: String {
        didSet { store.consoleKind = consoleKind }
    }
    var introSeen: Bool {
        didSet { store.introSeen = introSeen }
    }

    /// Kurulum tamam mı (PS5: hesap ve eşleştirme; Xbox: giriş ve seçili konsol).
    var ready: Bool {
        consoleKind == Store.kindXbox ? (xbox.signedIn && xbox.selectedConsole != nil) : (hasAccount && console != nil)
    }

    /// Ekranda TV'deki altyazının kopyası (Mac ekranı katmanı ve "bu Mac'te göster" için).
    private(set) var screenSubtitle: String?

    init(engine: Engine = .shared) {
        self.engine = engine
        store = engine.store
        settings = engine.store.settings
        consoleKind = engine.store.consoleKind
        introSeen = engine.store.introSeen
        tv = TvInstall(packagesDirectory: Bundle.main.url(forResource: "tv-app", withExtension: nil),
                       samsungCaDirectory: Bundle.main.url(forResource: "samsung-ca", withExtension: nil))
        tv.onLog = { [engine] line in engine.note(1, "tv: \(line)") }
        reloadSetup()
        state = EngineState(engine.state())
        engine.onChanged = { [weak self] map in
            MainActor.assumeIsolated { self?.state = EngineState(map) }
        }
        engine.onSubtitle = { [weak self] event in
            MainActor.assumeIsolated {
                guard let self else { return }
                if event["type"] as? String == "subtitle" { self.screenSubtitle = event["text"] as? String } else { self.screenSubtitle = nil }
            }
        }
    }

    func reloadSetup() {
        console = store.console
        hasAccount = store.accountId != nil
    }

    // MARK: - Çeviri

    func start() {
        // Çeviri açıkken Mac uyumasın (PS5 oturumu ve TV sunucusu sürsün).
        sleepActivity = ProcessInfo.processInfo.beginActivity(options: [.idleSystemSleepDisabled, .userInitiated],
                                                             reason: "GameTranslator çeviri yapıyor")
        engine.start()
    }

    func stop() {
        engine.stop()
        if let sleepActivity { ProcessInfo.processInfo.endActivity(sleepActivity) }
        sleepActivity = nil
    }

    func toggle() { state.active ? stop() : start() }

    private var sleepActivity: NSObjectProtocol?

    func sendTestSubtitle() { engine.sendTestSubtitle() }

    // MARK: - PS5 hesabı ve eşleştirme

    /// PSN girişinin dönüş adresinden hesap kimliği (8 bayt) alınır ve saklanır.
    func finishPSNLogin(redirect: URL) async throws {
        let id = try await PSNAccount.accountId(fromRedirect: redirect)
        store.accountId = id
        reloadSetup()
    }

    func forgetAccount() {
        store.accountId = nil
        store.console = nil
        reloadSetup()
    }

    func forgetConsole() {
        store.console = nil
        reloadSetup()
    }

    func discover(hosts: [String] = []) async -> [[String: Any]] { await engine.discover(extra: hosts, timeoutMs: 3000) }

    /// PS5'in "Cihazı Bağla" koduyla eşleştirme; başarısızsa yerelleştirilecek ileti kodu döner.
    func register(host: String, pin: Int) async -> (ok: Bool, detail: String?) {
        let outcome = await engine.register(host: host, pin: pin)
        reloadSetup()
        return (outcome["ok"] as? Bool ?? false, outcome["detail"] as? String)
    }

    // MARK: - Yardımcılar

    func snapshot(width: Int = 1280) -> NSImage? {
        engine.snapshot(maxWidth: width).flatMap { NSImage(data: $0) }
    }

    var logs: [String] { engine.logLines() }
    var history: [[String: Any]] { engine.historyEntries() }
    func clearHistory() { engine.clearHistory() }

    /// "@anahtar␟değer" biçimindeki motor iletisinin okunur hâli.
    func describe(_ message: String) -> String { MessageText.text(message) }
}
