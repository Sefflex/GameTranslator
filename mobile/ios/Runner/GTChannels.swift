// SPDX-License-Identifier: AGPL-3.0-only

import Flutter
import GTNative
import UIKit

/// Flutter arayüzü ile yerel motor (GTNative.Engine) arasındaki köprü; Android'deki MainActivity.kt ile aynı kanallar,
/// yöntemler ve dönüş biçimleri: "gt/bridge" yöntem kanalı, "gt/events" durum akışı, "gt/subtitles" altyazı olayları,
/// "gt/tv" ve "gt/tv/events" TV'ye uygulama kurma (iPhone'da henüz kurulum yok).
final class GTChannels: NSObject {
    private let engine = Engine.shared
    private var store: Store { engine.store }

    static func register(with registrar: FlutterPluginRegistrar) {
        let channels = GTChannels()
        let messenger = registrar.messenger()
        FlutterMethodChannel(name: "gt/bridge", binaryMessenger: messenger).setMethodCallHandler(channels.handle)
        FlutterEventChannel(name: "gt/events", binaryMessenger: messenger).setStreamHandler(StateStream(engine: channels.engine))
        FlutterEventChannel(name: "gt/subtitles", binaryMessenger: messenger).setStreamHandler(SubtitleStream(engine: channels.engine))
        FlutterMethodChannel(name: "gt/tv", binaryMessenger: messenger).setMethodCallHandler(channels.handleTv)
        FlutterEventChannel(name: "gt/tv/events", binaryMessenger: messenger).setStreamHandler(SilentStream())
        retained.append(channels)
    }

    /// Kanallar uygulama boyunca yaşar.
    private static var retained: [GTChannels] = []

    // MARK: - gt/bridge

    private func handle(_ call: FlutterMethodCall, _ result: @escaping FlutterResult) {
        let args = call.arguments as? [String: Any]
        switch call.method {
        case "getState": result(engine.state())
        case "getSetup": result(setup())
        case "getSettings": result(store.settings.jsonText)
        case "getLanguages": result(Languages.maps())
        case "setSettings":
            guard let text = call.arguments as? String, let settings = Settings.from(text: text) else {
                return result(FlutterError(code: "bad_settings", message: "Ayarlar okunamadı", details: nil))
            }
            store.settings = settings
            engine.applySettings()
            result(nil)
        case "setAccountId":
            guard let bytes = (call.arguments as? String).flatMap(Store.decode), bytes.count == 8 else {
                return result(FlutterError(code: "bad_account", message: "Hesap kimliği 8 bayt olmalı", details: nil))
            }
            store.accountId = bytes
            result(nil)
        case "forgetAccount":
            store.accountId = nil
            store.console = nil
            result(nil)
        case "setIntroSeen":
            store.introSeen = call.arguments as? Bool ?? true
            result(nil)
        case "forgetConsole":
            store.console = nil
            result(nil)
        case "discover":
            let hosts = args?["hosts"] as? [String] ?? []
            let timeout = args?["timeoutMs"] as? Int ?? 3000
            Task {
                let found = await engine.discover(extra: hosts, timeoutMs: timeout)
                await MainActor.run { result(found) }
            }
        case "register":
            let host = (args?["host"] as? String ?? "").trimmingCharacters(in: .whitespaces)
            let pin = args?["pin"] as? Int ?? -1
            guard !host.isEmpty, pin >= 0 else {
                return result(FlutterError(code: "bad_arguments", message: "Adres ve kod gerekli", details: nil))
            }
            Task {
                let outcome = await engine.register(host: host, pin: pin)
                await MainActor.run { result(outcome) }
            }
        case "start":
            // Çeviri açıkken ekran kararmasın (Android'de ön plan hizmeti var; iPhone'da uygulama önde kalmalı).
            UIApplication.shared.isIdleTimerDisabled = true
            engine.start()
            result(nil)
        case "stop":
            UIApplication.shared.isIdleTimerDisabled = false
            engine.stop()
            result(nil)
        case "snapshot":
            let width = call.arguments as? Int ?? 960
            DispatchQueue.global(qos: .userInitiated).async { [engine] in
                let jpeg = engine.snapshot(maxWidth: width)
                DispatchQueue.main.async { result(jpeg.map { FlutterStandardTypedData(bytes: $0) }) }
            }
        case "testSubtitle":
            engine.sendTestSubtitle()
            result(nil)
        case "logs": result(engine.logLines())
        case "getHistory":
            DispatchQueue.global(qos: .userInitiated).async { [engine] in
                let entries = engine.historyEntries()
                DispatchQueue.main.async { result(entries) }
            }
        case "clearHistory":
            engine.clearHistory()
            result(nil)
        case "keepScreenOn":
            UIApplication.shared.isIdleTimerDisabled = call.arguments as? Bool == true
            result(nil)
        case "getScreenPrefs":
            result(["scale": store.screenScale, "previous": store.screenPrevious, "displayServer": store.displayServer as Any])
        case "setScreenPrefs":
            if let scale = args?["scale"] as? Double { store.screenScale = scale }
            if let previous = args?["previous"] as? Bool { store.screenPrevious = previous }
            result(nil)
        // "Bilgisayarın altyazısını göster": ağdaki GameTranslator'ı bulur, sayfasını telefondaki köprüden açar.
        case "findDisplayServer":
            DispatchQueue.global(qos: .userInitiated).async { [engine] in
                let found = engine.findDisplayServer()
                DispatchQueue.main.async { result(found) }
            }
        case "probeDisplayServer":
            let text = call.arguments as? String ?? ""
            DispatchQueue.global(qos: .userInitiated).async { [engine] in
                let found = engine.probeDisplayServer(text)
                DispatchQueue.main.async { result(found) }
            }
        case "openDisplayRelay":
            let host = args?["host"] as? String ?? "", port = args?["port"] as? Int ?? ServerAddress.defaultPort
            DispatchQueue.global(qos: .userInitiated).async { [engine] in
                let local = try? engine.openDisplayRelay(host: host, port: port)
                DispatchQueue.main.async {
                    result(local ?? FlutterError(code: "relay", message: "Köprü açılamadı", details: nil))
                }
            }
        case "closeDisplayRelay":
            engine.closeDisplayRelay()
            result(nil)
        case "setConsoleKind":
            store.consoleKind = call.arguments as? String ?? Store.kindPS5
            result(nil)
        // Xbox (Beta) iPhone'da henüz yok.
        case "xboxStartSignIn", "xboxAwaitSignIn", "xboxConsoles":
            result(["ok": false, "error": UiText.code("xs_service", "iOS"), "needsSignIn": false])
        case "xboxCancelSignIn", "xboxForgetConsole", "xboxSignOut", "xboxSelectConsole":
            result(nil)
        default:
            result(FlutterMethodNotImplemented)
        }
    }

    private func setup() -> [String: Any] {
        let console = store.console
        return [
            "hasAccount": store.accountId != nil,
            "accountId": store.accountId.map(Store.encode) as Any,
            "consoleHost": console?.host as Any,
            "consoleName": console?.name as Any,
            "introSeen": store.introSeen,
            "consoleKind": store.consoleKind,
            "xboxSignedIn": false,
            "xboxConsoleName": NSNull(),
            "version": Bundle.main.infoDictionary?["CFBundleShortVersionString"] as Any,
        ]
    }

    // MARK: - gt/tv (iPhone'da TV'ye kurulum henüz yok; arama ve kayıtlı TV boş döner)

    private func handleTv(_ call: FlutterMethodCall, _ result: @escaping FlutterResult) {
        switch call.method {
        case "bundled": result([String: String]())
        case "phoneAddress": result(Engine.localAddress())
        case "saved", "samsungSignIn": result(nil)
        case "forget", "samsungSignInAbort", "cancel": result(nil)
        case "normalize": result(Self.normalizeAddress(call.arguments as? String ?? ""))
        case "find": result([Any]())
        case "check": result(["ready": false, "keyServer": false, "hasKey": false, "reachable": false])
        case "samsungSignInWait": result(["ok": false, "error": "UNSUPPORTED", "detail": "iOS"])
        case "openUrl":
            guard let text = call.arguments as? String, let url = URL(string: text) else { return result(false) }
            UIApplication.shared.open(url) { opened in result(opened) }
        case "install":
            result(["ok": false, "error": "UNSUPPORTED", "detail": "TV'ye kurulum iPhone'da henüz desteklenmiyor"])
        default:
            result(FlutterMethodNotImplemented)
        }
    }

    /// Elle yazılan IPv4 adresini temizler; adres değilse nil.
    static func normalizeAddress(_ text: String) -> String? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let parts = trimmed.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 4 else { return nil }
        var numbers: [Int] = []
        for part in parts {
            guard !part.isEmpty, part.count <= 3, let value = Int(part), (0...255).contains(value) else { return nil }
            numbers.append(value)
        }
        return numbers.map(String.init).joined(separator: ".")
    }
}

/// "gt/events": motor durumu (bağlanınca hemen bir kez, sonra değiştikçe).
private final class StateStream: NSObject, FlutterStreamHandler {
    let engine: Engine
    init(engine: Engine) { self.engine = engine }

    func onListen(withArguments arguments: Any?, eventSink events: @escaping FlutterEventSink) -> FlutterError? {
        engine.onChanged = { state in events(state) }
        events(engine.state())
        return nil
    }

    func onCancel(withArguments arguments: Any?) -> FlutterError? {
        engine.onChanged = nil
        return nil
    }
}

/// "gt/subtitles": "Bu telefonda göster" ekranının altyazı olayları.
private final class SubtitleStream: NSObject, FlutterStreamHandler {
    let engine: Engine
    init(engine: Engine) { self.engine = engine }

    func onListen(withArguments arguments: Any?, eventSink events: @escaping FlutterEventSink) -> FlutterError? {
        engine.onSubtitle = { event in events(event) }
        return nil
    }

    func onCancel(withArguments arguments: Any?) -> FlutterError? {
        engine.onSubtitle = nil
        return nil
    }
}

/// "gt/tv/events": kurulum olmadığı için olay da yok.
private final class SilentStream: NSObject, FlutterStreamHandler {
    func onListen(withArguments arguments: Any?, eventSink events: @escaping FlutterEventSink) -> FlutterError? { nil }
    func onCancel(withArguments arguments: Any?) -> FlutterError? { nil }
}
