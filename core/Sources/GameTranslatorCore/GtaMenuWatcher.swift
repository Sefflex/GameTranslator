// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

// MARK: - Örtü yükü (TV'ye giden "menu" olayının içeriği)

/// Örtüdeki bir sekme ya da ana liste satırı. Anahtarlar Windows'taki yükün JSON adlarıdır.
public struct MenuOverlayItem: Hashable, Sendable, Encodable {
    /// Karenin boyuna oranla [x, y, genişlik, yükseklik] (dört basamak).
    public var rect: [Double]
    /// Zemin ve yazı rengi ("#rrggbb").
    public var bg: String
    public var fg: String
    /// Çeviri.
    public var text: String
    /// Seçili sekme / satır.
    public var sel: Bool
    /// Yazı yüksekliği (kare oranı).
    public var cap: Double
}

/// Kart satırı: çeviri, büyük harfli mi, simge resmi, sağdaki değer (çevrilmiş yazı ya da resim).
public struct MenuOverlayRow: Hashable, Sendable, Encodable {
    public var text: String
    /// Yalnız büyük harfli satırda `true`; yoksa yükte bulunmaz.
    public var caps: Bool?
    public var icon: String?
    public var iconH: Double?
    public var value: String?
    public var valueFg: String?
    public var valuePic: String?
    public var valueH: Double?
}

/// Kartın altındaki düğme ipucu.
public struct MenuOverlayPrompt: Hashable, Sendable, Encodable {
    public var rect: [Double]
    public var text: String
}

/// Örtüdeki kart (harita kartı, imleç kartı, işaret kartı ya da tek satırlık etiket).
public struct MenuOverlayCard: Hashable, Sendable, Encodable {
    public var rect: [Double]
    public var rows: [MenuOverlayRow]
    public var title: String
    public var titleH: Double
    /// Büyük harfsiz satırların birleşik çevirisi.
    public var text: String
    public var textH: Double
    public var bg: String
    public var head: String?
    /// Yalnız etikette `true`.
    public var label: Bool?
    public var border: String?
    public var borderH: Double?
    public var pic: String?
    /// Kart ve altındaki ipuçlarının kapladığı alan (ipucu yoksa yükte bulunmaz).
    public var area: [Double]?
    public var prompts: [MenuOverlayPrompt]?
}

/// Menünün örtü yükü: `kind` her zaman "menu". `list` yalnız ana listede bulunur; `full`: sekme çubuğu açık (menü ekranın
/// çoğunu kaplar). Windows'taki `SortedDictionary` yükünün aynısı; JSON'a çevrilirken anahtarlar sıralanır.
public struct MenuOverlay: Hashable, Sendable, Encodable {
    public var kind = "menu"
    public var tabs: [MenuOverlayItem]
    public var cards: [MenuOverlayCard]
    public var list: [MenuOverlayItem]?
    public var full: Bool

    /// Windows'taki JSON (anahtarlar sıralı).
    public func json() -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return (try? encoder.encode(self)) ?? Data("{}".utf8)
    }
}

/// Menü yazılarının çeviri motoru: `translate` metinleri sırayla çevirir (bloklar); bir istekte en çok `batchSize`
/// metin gider (Windows: çevrimiçi motora altı, yerel motora bir).
public struct MenuTranslator {
    public var batchSize: Int
    public var translate: ([String]) throws -> [String]

    public init(batchSize: Int, translate: @escaping ([String]) throws -> [String]) {
        self.batchSize = max(1, batchSize)
        self.translate = translate
    }
}

/// GTA 6'nın duraklatma menüsünü izler: ana liste (Harita, Ayarlar, Mağaza…), üst sekme çubuğu ve haritadaki kartlar
/// (sabit kart ile imlecin gösterdiği kart). Okuduğunu çevirip ekranın üstüne konacak bir yük olarak `send`'e verir;
/// menü kalkınca `clear` çağrılır (Windows: GtaMenuWatcher.cs).
///
/// Kullanım: kareler `feed` ile verilir; aralık dolmadıysa kare atlanır, okuma `executor`'da (varsayılanı ayrı bir sıra)
/// `step` ile yapılır. Kendi sırasında çalışan motor `step`'i doğrudan da çağırabilir (aralık ve bayatlama denetimi
/// `feed`'dedir). Çeviri `translationExecutor`'da yürür; çeviri gelince son kare yeniden işlenir.
public final class GtaMenuWatcher: @unchecked Sendable {
    /// Bir kart yerinin (sabit kart ya da imleç kartı) hafızası: son görülen ve son okunan iz, okunan kart ve altındaki
    /// düğme ipuçları. İz değişmedikçe kart yeniden okunmaz.
    private final class CardSlot {
        var seen: [UInt8]?
        var mask: [UInt8]?
        var card: MenuCard?
        var readAt = GtaMenuWatcher.never
        var misses = 0
        var prompts: [MenuPrompt] = []
        /// İpuçlarının ait olduğu kart (başlığı ya da ilk satırı); kart değişince ipuçları sıfırlanır.
        var promptsOf = ""
        var promptsAt = GtaMenuWatcher.never
        var promptMisses = 0

        func clear() {
            seen = nil
            mask = nil
            card = nil
            readAt = GtaMenuWatcher.never
            misses = 0
            prompts = []
            promptsOf = ""
            promptsAt = GtaMenuWatcher.never
            promptMisses = 0
        }
    }

    /// C#'taki DateTime.MinValue: hiç olmamış an (çıkarmada taşmaz).
    private static let never = Int64.min / 4

    /// Ana listenin satırları; okunan yazı bu adlardan biriyle bitmelidir (önündeki simge harfe dönüşebilir).
    private static let hubNames: [(key: String, turkish: String)] = [
        ("PHOTOSTUDIO", "Fotoğraf Stüdyosu"),
        ("SETTINGS", "Ayarlar"),
        ("STORE", "Mağaza"),
        ("HELP", "Yardım"),
        ("GAME", "Oyun"),
        ("MAP", "Harita"),
        ("ONLINE", "Çevrimiçi"),
        ("QUIT", "Çıkış"),
    ]

    /// Ana listenin son okuması: iz aynı kaldıkça `hubMemoMs` boyunca yeniden okunmaz.
    private var hubMemo: (mask: [UInt8], items: [MenuOverlayItem], covers: [TextBox], read: Int64)?
    private static let hubMemoMs: Int64 = 2000

    /// Yeri bu kadar (kare oranı) oynayan öğe yerinde sayılır; yazı tanımanın titremesi örtüyü oynatmasın.
    public static let jitter = 0.006

    private let makeReader: () throws -> RegionReader?
    private let makeTranslator: () throws -> MenuTranslator?
    private let pack: (String) -> String?
    private let send: (MenuOverlay) -> Void
    private let clear: () -> Void
    private let publishImage: ((Data) -> String)?
    private let now: () -> Int64
    private let executor: WorkRunner
    private let translationExecutor: WorkRunner

    /// Paylaşılan durum (besleme, okuma ve çeviri arasında).
    private let gate = NSLock()
    /// Okuma durumu: `step` ve `reset` aynı anda çalışmaz.
    private let stepLock = NSRecursiveLock()
    private var translations: [String: String] = [:]
    private var failed: [String: Int64] = [:]
    private var wanted: [String] = []
    private var inFlight: Set<String> = []
    private var pictures: [String: String] = [:]
    private var placed: [String: [Double]] = [:]
    private var pendingFrame: PixelImage?
    private var lastFrame: PixelImage?
    private var started = false
    private var running = false
    private var disposed = false
    private var reader: GtaPhoneReader?
    private var translator: MenuTranslator?
    private var translating = false
    private var lastFeed = GtaMenuWatcher.never
    private var lastSent: MenuOverlay?
    private var shown = false
    private var lastConfirmed = GtaMenuWatcher.never

    /// Okuyucu bu kadar süre menüyü doğrulamazsa (takıldıysa) örtü kaldırılır.
    private static let staleMs: Int64 = 2500
    private var staleClosed = false
    private var covered: [TextBox] = []

    /// Menü açılıp kapanırken ya da kart değişirken kareler bu aralıkla, beklemeden okunur.
    private static let hurryMs: Int64 = 90
    private var hurry = false
    private var readerMissingLogged = false

    /// Üst sekmelerin bilinen çevirileri (harfleri bitişik, büyük harfle); sıra benzer ad aramasında önemlidir.
    private static let tabNames: [(key: String, turkish: String)] = [
        ("JASONLUCIA", "JASON VE LUCIA"),
        ("MAP", "HARİTA"),
        ("BRIEF", "ÖZET"),
        ("PROGRESS", "İLERLEME"),
        ("BASICS", "TEMEL BİLGİLER"),
        ("INVENTORY", "ENVANTER"),
        ("VEHICLES", "ARAÇLAR"),
        ("WANTEDHEAT", "ARANMA VE TAKİP"),
        ("COMBATMOVEMENT", "DÖVÜŞ VE HAREKET"),
        ("MONEY", "PARA"),
        ("EXPLORATION", "KEŞİF"),
        ("CONTROLSCHEME", "KONTROL ŞEMASI"),
        ("CONTROLLER", "KUMANDA"),
        ("GAMEPLAY", "OYNANIŞ"),
        ("DISPLAY", "EKRAN"),
        ("UI", "ARAYÜZ"),
        ("CAMERA", "KAMERA"),
        ("AUDIO", "SES"),
        ("ACCOUNT", "HESAP"),
        ("GENERAL", "GENEL"),
        ("SETTINGS", "AYARLAR"),
        ("GALLERY", "GALERİ"),
        ("STATS", "İSTATİSTİKLER"),
        ("HELP", "YARDIM"),
        ("STORE", "MAĞAZA"),
    ]

    /// Ad olan sekmeler çevrilmez, oyundaki hali kalır.
    private static let tabKeepNames: Set<String> = ["JASON", "LUCIA"]

    private var menuShown = false
    private var menuHits = 0
    private var menuMisses = 0
    private var tabsMemo: (signature: [UInt8], tabs: [MenuTab])?

    /// Okunmuş sekme adları, sözcüğün yerine göre; aynı sekme bir daha yazı tanımaya verilmez.
    private var tabNamesRead: [(word: PixelRect, en: String)] = []
    private let fixedCard = CardSlot()
    private let cursorCard = CardSlot()

    /// Daha önce okunmuş kartlar izleriyle; imleç bir karta geri dönünce yeniden okunmaz.
    private var knownCards: [(mask: [UInt8], card: MenuCard)] = []

    private static let cardEveryMs: Int64 = 900
    private static let promptsEveryMs: Int64 = 1500
    /// Kartın ipuçları henüz bulunamadıysa daha sık denenir.
    private static let promptsRetryMs: Int64 = 350

    /// Kart başlığının ve satır yazısının yüksekliği (kare oranı).
    private static let cardTitleHeight = 0.0267
    private static let cardTextHeight = 0.0244

    /// Kapalıyken kareler okunmaz, örtü kaldırılır.
    public var enabled: () -> Bool = { true }

    /// Kayıt satırları (dosyaya yazılmaz; uygulama isterse kaydeder).
    public var note: ((String) -> Void)?

    /// İki okuma arasındaki en kısa süre (milisaniye).
    public var intervalMs: Int64 = 250

    /// Çevirinin büyük harfe çevrileceği dil (Türkçe "i" → "İ"); varsayılanı değişmez kural.
    public var culture: () -> Locale = { Locale(identifier: "en_US_POSIX") }

    /// - Parameters:
    ///   - reader: Yazı tanıma motoru; kurulamazsa (nil ya da hata) menü okunmaz.
    ///   - translator: Paketin bilmediği metinler için çeviri motoru.
    ///   - pack: Oyun paketindeki hazır çeviri.
    ///   - send: Örtü yükü (değişince gönderilir).
    ///   - clear: Menü kalkınca örtüyü siler.
    ///   - clock: Tekdüze artan saat, milisaniye.
    ///   - publishImage: Simge resmini (PNG) adrese çevirir; yoksa resim data adresi olarak gömülür.
    ///   - executor: `feed`'in verdiği karelerin okunduğu yer; nil ise ayrı bir sıra.
    ///   - translationExecutor: Çevirinin yürüdüğü yer.
    public init(reader: @escaping () throws -> RegionReader?, translator: @escaping () throws -> MenuTranslator?,
                pack: @escaping (String) -> String?, send: @escaping (MenuOverlay) -> Void, clear: @escaping () -> Void,
                clock: @escaping () -> Int64 = monotonicMilliseconds, publishImage: ((Data) -> String)? = nil,
                executor: WorkRunner? = nil,
                translationExecutor: @escaping WorkRunner = { DispatchQueue.global(qos: .utility).async(execute: $0) }) {
        self.makeReader = reader
        self.makeTranslator = translator
        self.pack = pack
        self.send = send
        self.clear = clear
        self.publishImage = publishImage
        self.now = clock
        if let executor {
            self.executor = executor
        } else {
            let queue = DispatchQueue(label: "GTA 6 menü", qos: .utility)
            self.executor = { queue.async(execute: $0) }
        }
        self.translationExecutor = translationExecutor
    }

    private func locked<T>(_ body: () -> T) -> T {
        gate.lock()
        defer { gate.unlock() }
        return body()
    }

    // MARK: Besleme

    /// Kutunun ortası menü örtüsünün altında mı; orada okunan yazı altyazı sayılmaz.
    public func covers(_ box: TextBox) -> Bool {
        let boxes = locked { covered }
        let cx = (box.left + box.right) / 2
        let cy = (box.top + box.bottom) / 2
        return boxes.contains { cx >= $0.left - 0.01 && cx <= $0.right + 0.01 && cy >= $0.top - 0.01 && cy <= $0.bottom + 0.01 }
    }

    /// Kareyi izleyiciye verir; aralık dolmadıysa atlanır. Okuma `executor`'da yapılır (bekleyen kare varsa yenisi
    /// onun yerine geçer).
    public func feed(_ frame: PixelImage) {
        if locked({ disposed }) { return }
        if !enabled() {
            hide()
            return
        }
        let time = now()
        let stale = locked { shown && time - lastConfirmed > Self.staleMs }
        if stale {
            note?("menü: doğrulanmadı, kalktı")
            locked { staleClosed = true }
            hide()
        }
        let first: Bool = locked {
            let interval = hurry ? min(intervalMs, Self.hurryMs) : intervalMs
            if time - lastFeed < interval { return false }
            lastFeed = time
            pendingFrame = frame
            return true
        }
        if !first { return }
        let starting = locked { () -> Bool in
            if started { return false }
            started = true
            return true
        }
        if starting { note?("menü izleyicisi başladı") }
        wake()
    }

    /// Bekleyen kare varsa okuyucuyu çalıştırır (zaten çalışıyorsa o alır).
    private func wake() {
        let start = locked { () -> Bool in
            if running || disposed || pendingFrame == nil { return false }
            running = true
            return true
        }
        if start { executor { [weak self] in self?.drain() } }
    }

    private func drain() {
        while true {
            let frame = locked { () -> PixelImage? in
                let frame = disposed ? nil : pendingFrame
                pendingFrame = nil
                if frame == nil { running = false }
                return frame
            }
            guard let frame else { return }
            step(frame)
        }
    }

    /// Çeviri gelince son kare yeniden işlenir; yeni kare beklenmeden örtü güncellenir.
    private func nudge() {
        let go = locked { () -> Bool in
            if disposed || !started { return false }
            if pendingFrame == nil, let last = lastFrame { pendingFrame = last }
            return true
        }
        if go { wake() }
    }

    /// İzleyiciyi durdurur; bekleyen kare okunmaz.
    public func dispose() {
        locked {
            disposed = true
            pendingFrame = nil
        }
    }

    /// Bir kareyi okur ve yükü yayınlar (Windows: Step). Bloklar; `reset` ile aynı anda çalışmaz.
    public func step(_ frame: PixelImage) {
        stepLock.lock()
        defer { stepLock.unlock() }
        let wasStale: Bool = locked {
            lastFrame = frame
            hurry = false
            let stale = staleClosed
            staleClosed = false
            return stale
        }
        let time = now()
        if wasStale {
            closeMenu()
            hubMemo = nil
        }
        if let phoneReader = phoneReader() { menuStep(frame, phoneReader, time) }
    }

    /// Motorlar değişince (dil, yazı tanıma, çeviri) hafıza ve örtü sıfırlanır.
    public func reset() {
        locked {
            reader = nil
            translator = nil
            wanted.removeAll()
            failed.removeAll()
        }
        stepLock.lock()
        closeMenu()
        tabNamesRead.removeAll()
        knownCards.removeAll()
        stepLock.unlock()
        hide()
    }

    private func phoneReader() -> GtaPhoneReader? {
        if let reader = locked({ reader }) { return reader }
        var textReader: RegionReader?
        do {
            textReader = try makeReader()
        } catch {
            textReader = nil
            note?("menü okuyucusu kurulamadı: \(error)")
        }
        guard let textReader else {
            if !readerMissingLogged { note?("menü okuyucusu yok (yazı tanıma kurulamadı)") }
            readerMissingLogged = true
            return nil
        }
        return locked {
            if let reader { return reader }
            let made = GtaPhoneReader(reader: textReader)
            reader = made
            return made
        }
    }

    /// Yükü gönderir (öncekiyle aynıysa göndermez) ve menünün hâlâ ekranda olduğunu doğrular.
    private func publish(_ payload: MenuOverlay, _ boxes: [TextBox]) {
        let fresh = locked { () -> Bool in
            covered = boxes
            lastConfirmed = now()
            if payload == lastSent { return false }
            lastSent = payload
            shown = true
            return true
        }
        if fresh { send(payload) }
    }

    private func hide() {
        let wasShown = locked { () -> Bool in
            covered = []
            if !shown { return false }
            shown = false
            lastSent = nil
            pictures.removeAll()
            placed.removeAll()
            wanted.removeAll()
            return true
        }
        if wasShown { clear() }
    }

    /// Öğenin kare oranındaki yeri; önceki yerinden en çok `jitter` oynadıysa önceki yer kalır.
    private func placedAt(_ key: String, _ rect: PixelRect, _ frame: PixelImage) -> [Double] {
        let fraction = rect.fraction(width: frame.width, height: frame.height)
        return locked {
            if let old = placed[key], zip(old, fraction).allSatisfy({ abs($0 - $1) <= Self.jitter }) { return old }
            placed[key] = fraction
            return fraction
        }
    }

    // MARK: Çeviri

    /// Metnin çevirisi: önce hafıza, sonra oyun paketi. Yoksa nil (çeviri motoruna `want` ile istenir). Kesik ("..."
    /// ya da "…" ile biten) metnin çevirisi de "…" ile biter.
    private func translation(_ en: String) -> String? {
        let (request, cut) = Self.prepare(en)
        if request.isEmpty { return "" }
        var value = locked { translations[request] }
        if value == nil {
            value = pack(en) ?? (cut ? pack(request) : nil)
            if let found = value, !found.isEmpty { locked { translations[request] = found } }
        }
        guard let value, !value.netTrim().isEmpty else { return nil }
        return cut ? Self.trimEnd(value.netTrim(), ".… ") + "…" : value.netTrim()
    }

    /// Çeviriye gidecek metin. Kart yazısı "..." ile kesilmişse son (yarım kalmış) sözcük de atılır, böylece çeviri
    /// yarım sözcüğe takılmaz.
    static func prepare(_ en: String) -> (request: String, cut: Bool) {
        var text = en.netTrim()
        if !text.hasSuffix("...") && !text.unicodeScalars.last.map({ $0 == "…" }).orFalse { return (text, false) }
        text = trimEnd(text, ".… ")
        let words = text.spaceWords
        if words.count >= 3 { text = words.dropLast().joined(separator: " ") }
        return (trimEnd(text, ",;: "), true)
    }

    /// C# TrimEnd(chars): sondaki verilen karakterler atılır.
    private static func trimEnd(_ text: String, _ chars: String) -> String {
        let set = Set(chars.unicodeScalars)
        var scalars = Array(text.unicodeScalars)
        while let last = scalars.last, set.contains(last) { scalars.removeLast() }
        var out = String.UnicodeScalarView()
        out.append(contentsOf: scalars)
        return String(out)
    }

    /// Ekranda çevirisi eksik metinler; yalnız bunlar çevrilir (menü değişince eski istekler düşer).
    private func want(_ texts: [String]) {
        locked {
            wanted.removeAll()
            for text in texts.map({ Self.prepare($0).request }) where !text.isEmpty && !wanted.contains(text) { wanted.append(text) }
        }
        if !texts.isEmpty { pump() }
    }

    /// İstenen metinleri arka planda çevirir; motora `batchSize`'ar verir. Başarısız metin 20 sn yeniden denenmez. Her
    /// çeviriden sonra son kare yeniden işlenir.
    private func pump() {
        let go = locked { () -> Bool in
            if translating { return false }
            translating = true
            return true
        }
        if !go { return }
        translationExecutor { [weak self] in
            guard let self else { return }
            defer { self.locked { self.translating = false } }
            while !self.locked({ self.disposed }) {
                var engine = self.locked { self.translator }
                if engine == nil {
                    do {
                        engine = try self.makeTranslator()
                    } catch {
                        self.note?("menü çeviri motoru kurulamadı: \(error)")
                    }
                    guard let made = engine else { break }
                    self.locked { if self.translator == nil { self.translator = made } }
                }
                guard let engine else { break }
                let batch: [String] = self.locked {
                    let time = self.now()
                    var batch: [String] = []
                    for text in self.wanted where batch.count < engine.batchSize {
                        if self.translations[text] != nil || self.inFlight.contains(text) { continue }
                        if let at = self.failed[text], time - at < 20_000 { continue }
                        batch.append(text)
                    }
                    for text in batch { self.inFlight.insert(text) }
                    return batch
                }
                if batch.isEmpty { break }
                do {
                    let results = try engine.translate(batch)
                    self.locked {
                        for (i, text) in batch.enumerated() where i < results.count && !results[i].netTrim().isEmpty {
                            self.translations[text] = results[i].netTrim()
                        }
                        for text in batch { self.inFlight.remove(text) }
                    }
                    self.nudge()
                } catch {
                    self.locked {
                        for text in batch {
                            self.failed[text] = self.now()
                            self.inFlight.remove(text)
                        }
                    }
                    self.note?("menü çevrilemedi: \(error)")
                }
            }
        }
    }

    /// "WANTED HEAT" → "Wanted Heat": büyük harfli menü yazısı paket ve motor için cümle düzenine getirilir.
    static func titleCase(_ words: String) -> String {
        words.spaceWords.map { word -> String in
            var scalars = Array(word.unicodeScalars)
            guard let first = scalars.first else { return word }
            scalars.removeFirst()
            var rest = String.UnicodeScalarView()
            rest.append(contentsOf: scalars)
            return String(MenuText.upper(first)) + MenuText.lowerInvariant(String(rest))
        }.joined(separator: " ")
    }

    /// Karedeki bir parçanın (simge, kart resmi) resim adresi; anahtar başına bir kez üretilir.
    private func picture(_ frame: PixelImage, _ rect: PixelRect, _ height: Int, _ key: String) -> String? {
        if let known = locked({ pictures[key] }) { return known }
        guard let png = MenuPng.encode(frame, rect, height) else { return nil }
        let url = publishImage.map { $0(png) } ?? "data:image/png;base64," + png.base64EncodedString()
        return locked {
            pictures[key] = url
            return url
        }
    }

    private static func letters(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for s in MenuText.upperInvariant(text).unicodeScalars where MenuText.isLetter(s) { out.append(s) }
        return String(out)
    }

    private var turkish: Bool {
        let language = culture().identifier.lowercased().split(whereSeparator: { $0 == "_" || $0 == "-" }).first.map(String.init) ?? ""
        return language == "tr" || language == "az"
    }

    // Türkçe ve Azerice aynı büyük harf kurallarını kullanır. Hazır etiketler yalnız Türkçe içindir.
    private var useTurkishLabels: Bool { culture().language.languageCode?.identifier == "tr" }

    // MARK: Ana liste

    /// OCR sonucunu sakla, bekleyen çevirileri her yayında yeniden denetle.
    private func localizedHub(_ rows: [MenuOverlayItem]) -> [MenuOverlayItem] {
        if useTurkishLabels { return rows }
        var missing: [String] = []
        let result = rows.map { row in
            var item = row
            let title = Self.titleCase(row.text)
            if let value = translation(title) {
                item.text = MenuText.upper(value, turkish: turkish)
            } else {
                missing.append(title)
            }
            return item
        }
        want(missing)
        return result
    }

    /// Sol üstteki ana liste (oyun duraklatılınca açılan ilk menü). Panel gibi görünmüyorsa ya da üçten az satır
    /// tanınırsa liste yok sayılır. `covers` çevirinin örttüğü yerlerdir.
    private func hubList(_ frame: PixelImage, _ phoneReader: GtaPhoneReader, _ time: Int64) -> (items: [MenuOverlayItem], covers: [TextBox])? {
        let area = GtaMenuVision.area(frame, 0.015, 0.17, 0.27, 0.48)
        if !Self.looksLikePanel(frame, area) { return nil }
        let mask: [UInt8] = [1, 1] + Self.textMask(frame, area, 32, 24, GtaMenuVision.white)
        if let memo = hubMemo, time - memo.read < Self.hubMemoMs, Self.sameMask(memo.mask, mask) {
            return (memo.items, memo.covers)
        }
        var items: [MenuOverlayItem] = []
        var boxes: [TextBox] = []
        for line in phoneReader.readLines(frame, area: area) {
            if let item = Self.hubItem(frame, area, line, useTurkishLabels) {
                items.append(item.payload)
                boxes.append(item.box)
            }
        }
        if items.count < 3 {
            hubMemo = nil
            return nil
        }
        hubMemo = (mask, items, boxes, time)
        return (items, boxes)
    }

    /// Ana listenin bir satırı: yazı bilinen bir adla bitiyorsa çevirisi, önündeki simge dışarıda kalacak şekilde
    /// daraltılmış kutusu ve renkleri. Açık renk zemin seçili satırdır (yazısı koyu).
    private static func hubItem(_ frame: PixelImage, _ area: PixelRect, _ line: PhoneOcrLine, _ useTurkishLabels: Bool) -> (payload: MenuOverlayItem, box: TextBox)? {
        let text = Array(line.text.netTrim().unicodeScalars)
        var lettersView = String.UnicodeScalarView()
        for s in text where MenuText.isLetter(s) { lettersView.append(s) }
        let letters = MenuText.upperInvariant(String(lettersView))
        let letterScalars = Array(letters.unicodeScalars)
        let letterCount = letterScalars.count
        for (key, turkish) in hubNames {
            let keyCount = key.unicodeScalars.count
            // Sonu anahtarla bitiyor mu (sıralı karşılaştırma) ve önünde en çok iki fazla harf var mı.
            guard letterCount >= keyCount, letterScalars.suffix(keyCount).elementsEqual(key.unicodeScalars) else { continue }
            if letterCount - keyCount > 2 { continue }
            // Adın ilk harfinin yazıdaki yeri: önündeki fazla harfler (simge) atlanır.
            let skip = letterCount - keyCount
            var start = 0
            var seen = 0
            while start < text.count {
                if MenuText.isLetter(text[start]) {
                    if seen == skip { break }
                    seen += 1
                }
                start += 1
            }
            let whole = line.rect.moved(area.x, area.y)
            let x = whole.x + menuRound(Double(whole.w) * Double(start) / Double(max(1, text.count)))
            let rect = PixelRect(x: x, y: whole.y, w: max(1, whole.right - x), h: whole.h)
            let bg = GtaPhoneVision.px(frame, min(frame.width - 1, rect.right + max(4, rect.h / 2)), rect.midY)
            let selected = bg.low >= 140
            let w = Double(frame.width), h = Double(frame.height)
            let payload = MenuOverlayItem(
                rect: [NetMath.round(Double(rect.x) / w, 4), NetMath.round(Double(rect.y) / h, 4),
                       NetMath.round(Double(rect.w) / w, 4), NetMath.round(Double(rect.h) / h, 4)],
                bg: bg.hex, fg: selected ? "#1c1c26" : "#ffffff",
                text: useTurkishLabels ? turkish : String(String.UnicodeScalarView(text[start...])), sel: selected,
                cap: NetMath.round(Double(rect.h) / h, 4))
            return (payload, rect.textBox(width: frame.width, height: frame.height))
        }
        return nil
    }

    /// Alanın sağ kenarına yakın dikey bir çizgi çoğunlukla menü panelinin koyu mavimsi ya da gri zemini mi; oyun
    /// sahnesindeki rastgele yazılar ana liste sanılmasın.
    private static func looksLikePanel(_ frame: PixelImage, _ area: PixelRect) -> Bool {
        let x = area.x + area.w * 9 / 10
        var panel = 0
        var total = 0
        for y in stride(from: area.y, to: area.bottom, by: max(1, area.h / 40)) {
            let p = GtaPhoneVision.px(frame, x, y)
            total += 1
            if (p.high < 90 && p.b - p.g >= 6 && p.b >= p.r) || (p.low >= 100 && p.high - p.low <= 14) { panel += 1 }
        }
        return total > 0 && panel * 10 >= total * 8
    }

    // MARK: Menü adımı

    /// Bir karede menüyü bulur ve yayınlar. Üstte sekme çubuğu varsa sekmeler ve (haritadaysa) kartlar; çubuk yoksa
    /// imlecin gösterdiği kart ya da ana liste. Menü açılırken iki kare doğrulanır, kapanırken iki kare beklenir.
    @discardableResult
    private func menuStep(_ frame: PixelImage, _ phoneReader: GtaPhoneReader, _ time: Int64) -> Bool {
        let bar = GtaMenuVision.hubBar(frame)
        let onMap = GtaMenuVision.mapStrip(frame)
        let cursorBox = onMap || bar == nil ? GtaMenuVision.cursorCard(frame) : nil
        var marker: MenuCard?
        if bar == nil && !onMap {
            // Sekme çubuğu yok: harita dışında bir işaretin kartı ya da ana liste.
            if let box = cursorBox, box.line != nil, !box.label { marker = card(cursorCard, box, frame, phoneReader, time) }
            if (marker?.title.isEmpty ?? true) {
                if let (list, hubCovers) = hubList(frame, phoneReader, time) {
                    menuMisses = 0
                    fixedCard.clear()
                    cursorCard.clear()
                    if !menuShown { note?("menü: ana liste, \(list.count) satır") }
                    menuShown = true
                    publish(MenuOverlay(tabs: [], cards: [], list: localizedHub(list), full: false), hubCovers)
                    return true
                }
                menuHits = 0
                if !menuShown { return false }
                menuMisses += 1
                if menuMisses < 2 {
                    setHurry()
                    return true
                }
                closeMenu()
                hubMemo = nil
                note?("menü: kalktı")
                hide()
                return false
            }
        }
        menuMisses = 0
        if !menuShown && marker == nil {
            menuHits += 1
            if menuHits < 2 {
                setHurry()
                return true
            }
        }
        let tabs = self.tabs(frame, phoneReader, bar)
        var cards: [(key: String, card: MenuCard)] = []
        if onMap {
            if let found = card(fixedCard, GtaMenuVision.fixedCard(frame), frame, phoneReader, time) { cards.append(("card", found)) }
            if let cursor = card(cursorCard, cursorBox, frame, phoneReader, time) {
                cards.append(("cursor", withPrompts(cursor, cursorBox, marker: false, frame, phoneReader, time)))
            }
        } else {
            fixedCard.clear()
            if let marker {
                cards.append(("cursor", withPrompts(marker, cursorBox, marker: true, frame, phoneReader, time)))
            } else {
                cursorCard.clear()
            }
        }
        if !menuShown {
            note?("menü: \(tabs.count) sekme, \(onMap ? "harita" : marker == nil ? "harita değil" : "işaret"), \(cards.count) kart")
        }
        menuShown = true
        var covers = tabs.map { $0.rect.textBox(width: frame.width, height: frame.height) }
        // Sekme çubuğu varken menü ekranın çoğunu kaplar; altındaki yazılar altyazı değildir.
        if bar != nil { covers.append(TextBox(left: 0, top: 0, right: 0.75, bottom: 0.88)) }
        for (_, card) in cards {
            covers.append(card.rect.textBox(width: frame.width, height: frame.height))
            if card.below > card.rect.bottom {
                var under = card.rect
                under.y = card.rect.bottom
                under.h = card.below - card.rect.bottom
                covers.append(under.textBox(width: frame.width, height: frame.height))
            }
        }
        publish(menuPayload(frame, tabs, cards, full: bar != nil), covers)
        return true
    }

    private func setHurry() { locked { hurry = true } }

    /// İmleç kartının altındaki düğme ipuçlarını ekler. İpuçları kart değişene dek hatırlanır, belli aralıkla yeniden
    /// okunur; yazı tanıma bir sözcüğü az farklı okuduysa eski yazı kalır (örtü titremesin).
    private func withPrompts(_ card: MenuCard, _ box: MenuBox?, marker: Bool, _ frame: PixelImage, _ phoneReader: GtaPhoneReader,
                             _ time: Int64) -> MenuCard {
        let slot = cursorCard
        if card.label || (!marker && !GtaMenuCards.hasPrompts(frame, card.rect)) {
            slot.prompts = []
            slot.promptsOf = ""
            return card
        }
        let owner = !card.title.isEmpty ? card.title : card.rows.first?.text ?? ""
        if slot.promptsOf != owner {
            slot.prompts = []
            slot.promptsOf = owner
            slot.promptsAt = Self.never
            slot.promptMisses = 0
        }
        let every = slot.prompts.isEmpty && slot.promptMisses < 6 ? Self.promptsRetryMs : Self.promptsEveryMs
        if let box, time - slot.promptsAt >= every {
            slot.promptsAt = time
            let read = GtaMenuCards.readPrompts(frame, reader: phoneReader, box: box)
            if read.isEmpty {
                slot.promptMisses += 1
                if slot.promptMisses >= 2 { slot.prompts = [] }
            } else {
                slot.promptMisses = 0
                let old = slot.prompts
                slot.prompts = read.map { p in
                    if let match = old.first(where: { TextMatch.isSimilar($0.text, p.text, threshold: 0.8) }) {
                        return MenuPrompt(text: match.text, rect: p.rect)
                    }
                    return p
                }
            }
        }
        // Kartın altındaki boşluk (1080p'de işaret kartında 92, harita kartında 58 piksel) da örtülür.
        let gap = menuRound(Double(frame.height * (marker ? 92 : 58)) / 1080.0)
        var result = card
        result.prompts = slot.prompts
        result.below = max(card.rect.bottom + gap, slot.prompts.map { $0.rect.midY + frame.height * 20 / 1080 }.max() ?? 0)
        return result
    }

    private func closeMenu() {
        menuShown = false
        menuHits = 0
        menuMisses = 0
        tabsMemo = nil
        fixedCard.clear()
        cursorCard.clear()
    }

    /// Üst sekmeler; çubuğun izi (seçili sekme, sekme sayısı ve yazılar) değişmedikçe yeniden okunmaz.
    private func tabs(_ frame: PixelImage, _ phoneReader: GtaPhoneReader, _ bar: MenuBar?) -> [MenuTab] {
        guard let bar else { return [] }
        let signature: [UInt8] = [UInt8(truncatingIfNeeded: bar.selected), UInt8(truncatingIfNeeded: bar.words.count)] +
            Self.textMask(frame, GtaMenuVision.area(frame, 0.28, 0.024, 0.44, 0.0375), 64, 4) { GtaMenuVision.white($0) || GtaMenuVision.tinted($0) }
        if let memo = tabsMemo, !memo.tabs.isEmpty, Self.sameMask(memo.signature, signature) { return memo.tabs }
        let tabs = readTabs(frame, phoneReader, bar)
        tabsMemo = (signature, tabs)
        return tabs
    }

    /// Bir kart yerindeki kart. Kutunun izi aynıysa son okuma (yeni yerine taşınmış olarak) kullanılır; bilinen bir
    /// kartın iziyse o kart. İz değiştiyse iki kare aynı kalması beklenir, sonra kart okunur. Kutu bir kare kaybolursa
    /// kart kalır.
    private func card(_ slot: CardSlot, _ box: MenuBox?, _ frame: PixelImage, _ phoneReader: GtaPhoneReader, _ time: Int64) -> MenuCard? {
        guard let box else {
            if slot.card != nil {
                slot.misses += 1
                if slot.misses < 2 {
                    setHurry()
                    return slot.card
                }
            }
            slot.clear()
            return nil
        }
        slot.misses = 0
        let mask = Self.cardMask(frame, box)
        let steady = slot.seen.map { Self.sameMask($0, mask) } ?? false
        slot.seen = mask
        if let last = slot.mask {
            if Self.sameMask(last, mask) && (slot.card != nil || time - slot.readAt < Self.cardEveryMs) {
                return slot.card.map { Self.at($0, box) }
            }
            if slot.card != nil && !Self.nearMask(last, mask) { slot.card = nil }
        }
        if let known = knownCards.first(where: { Self.sameMask($0.mask, mask) })?.card {
            slot.card = Self.at(known, box)
            slot.mask = mask
            slot.readAt = time
            return slot.card
        }
        if !steady {
            setHurry()
            return slot.card
        }
        if slot.card != nil && time - slot.readAt < Self.cardEveryMs { return slot.card }
        let read = GtaMenuCards.read(frame, reader: phoneReader, box: box)
        if read != nil || slot.card == nil { slot.card = read }
        slot.mask = mask
        slot.readAt = time
        if let read {
            note?("harita kartı: \(read.label ? "etiket" : "kart"), \(read.rows.count) satır")
            if knownCards.count >= 40 { knownCards.removeFirst() }
            knownCards.append((mask, read))
        }
        return slot.card
    }

    /// Kartı kutunun yeni yerine taşır (harita kayınca kart da kayar; yeniden okumaya gerek yok).
    private static func at(_ card: MenuCard, _ box: MenuBox) -> MenuCard {
        let dx = box.rect.x - card.rect.x
        let dy = box.rect.y - card.rect.y
        if dx == 0 && dy == 0 { return card }
        var moved = card
        moved.rect = card.rect.moved(dx, dy)
        moved.picture = card.picture?.moved(dx, dy)
        moved.below = card.below + dy
        moved.rows = card.rows.map { row in
            var r = row
            r.icon = row.icon?.moved(dx, dy)
            r.valueRect = row.valueRect?.moved(dx, dy)
            return r
        }
        return moved
    }

    /// Kartın üst çizgisinin altındaki yazı izi (1080p'de 12 piksellik hücreler); başta hücre sayıları.
    private static func cardMask(_ frame: PixelImage, _ box: MenuBox) -> [UInt8] {
        let cell = max(6, frame.height * 12 / 1080)
        let top = box.lineHeight + 2
        let area = PixelRect(x: box.rect.x + cell / 2, y: box.rect.y + top, w: box.rect.w - cell, h: max(cell, box.rect.h - top - 2))
        let cols = max(1, area.w / cell)
        let rows = max(1, menuRound(Double(area.h) / Double(cell)))
        return [UInt8(min(255, cols)), UInt8(min(255, rows))] + textMask(frame, area, cols, rows, GtaMenuVision.ink)
    }

    /// İki iz aynı mı: hiçbir hücre çok, en çok iki hücre belirgin farklı değil ve ortalama fark küçük.
    private static func sameMask(_ a: [UInt8], _ b: [UInt8]) -> Bool {
        if a.count != b.count || a.count < 3 || a[0] != b[0] || a[1] != b[1] { return false }
        var sum = 0
        var changed = 0
        for i in 2..<a.count {
            let d = abs(Int(a[i]) - Int(b[i]))
            if d > 110 { return false }
            if d > 48 { changed += 1 }
            sum += d
        }
        return changed <= 2 && sum / (a.count - 2) < 5
    }

    /// İki iz yakın mı (aynı kartın biraz farklı görünüşü); uzaksa eski kart bırakılır.
    private static func nearMask(_ a: [UInt8], _ b: [UInt8]) -> Bool {
        if a.count != b.count || a.count < 3 || a[0] != b[0] || a[1] != b[1] { return false }
        var sum = 0
        for i in 2..<a.count { sum += abs(Int(a[i]) - Int(b[i])) }
        return sum / (a.count - 2) < 7
    }

    /// Alanı `cols` × `rows` hücreye böler; her hücrede yazı pikseli oranı (0–255).
    private static func textMask(_ frame: PixelImage, _ area: PixelRect, _ cols: Int, _ rows: Int, _ ink: (Rgb) -> Bool) -> [UInt8] {
        var mask = [UInt8](repeating: 0, count: cols * rows)
        for row in 0..<rows {
            for col in 0..<cols {
                let x0 = area.x + col * area.w / cols
                let x1 = area.x + (col + 1) * area.w / cols
                let y0 = area.y + row * area.h / rows
                let y1 = area.y + (row + 1) * area.h / rows
                var hits = 0
                var total = 0
                for y in stride(from: y0, to: y1, by: 1) {
                    for x in stride(from: x0, to: x1, by: 1) {
                        total += 1
                        if ink(GtaPhoneVision.px(frame, x, y)) { hits += 1 }
                    }
                }
                mask[row * cols + col] = UInt8(truncatingIfNeeded: total == 0 ? 0 : hits * 255 / total)
            }
        }
        return mask
    }

    /// Çubuktaki sekmeler (baştaki ve sondaki omuz düğmesi hariç). Sekmenin adı bir kez okunur ve yerine göre
    /// hatırlanır; zemin ve yazı rengi her seferinde kareden alınır.
    private func readTabs(_ frame: PixelImage, _ phoneReader: GtaPhoneReader, _ bar: MenuBar) -> [MenuTab] {
        var tabs: [MenuTab] = []
        for i in stride(from: 1, to: bar.words.count - 1, by: 1) {
            let word = bar.words[i]
            let padX = Int(Double(word.h) * 0.6)
            let padY = Int(Double(word.h) * 0.45)
            let box = PixelRect(x: word.x - padX, y: word.y - padY, w: word.w + 2 * padX, h: word.h + 2 * padY)
            var en = tabNamesRead.first(where: { abs($0.word.x - word.x) <= 4 && abs($0.word.w - word.w) <= 5 })?.en
            if en == nil {
                let read = phoneReader.readLines(frame, area: box).map(\.text).joined(separator: " ")
                let name = read.spaceWords.filter { !Patterns.matches(Self.shoulderButton, $0) }.joined(separator: " ").netTrim()
                if MenuText.length(Self.letters(name)) < 2 { continue }
                tabNamesRead.append((word, name))
                en = name
            }
            let bg = GtaMenuVision.background(frame, box, word)
            // Yazı rengi: önce parlak yazı pikselleri, yoksa tüm yazı pikselleri.
            var ink: [Rgb] = []
            for y in stride(from: word.y, to: word.bottom, by: 1) {
                for x in stride(from: word.x, to: word.right, by: 1) {
                    let p = GtaPhoneVision.px(frame, x, y)
                    if p.high >= 190 && (GtaMenuVision.white(p) || GtaMenuVision.tinted(p)) { ink.append(p) }
                }
            }
            if ink.isEmpty {
                for y in stride(from: word.y, to: word.bottom, by: 1) {
                    for x in stride(from: word.x, to: word.right, by: 1) {
                        let p = GtaPhoneVision.px(frame, x, y)
                        if GtaMenuVision.white(p) || GtaMenuVision.tinted(p) { ink.append(p) }
                    }
                }
            }
            tabs.append(MenuTab(rect: box, text: word, bg: bg, fg: ink.isEmpty ? Rgb(255, 255, 255) : GtaPhoneVision.median(ink),
                                selected: i == bar.selected, en: en ?? ""))
        }
        return tabs
    }

    /// Sekmenin çevirisi: bilinen ad (yazı tanıma bir harf kaçırsa da), değilse paket ya da motor. Adlar çevrilmez.
    private func tabTranslation(_ en: String, _ missing: inout [String]) -> String? {
        let key = Self.letters(en)
        if Self.tabKeepNames.contains(key) { return nil }
        if useTurkishLabels, let known = Self.tabNames.first(where: { $0.key == key }) { return known.turkish }
        if useTurkishLabels, let near = Self.tabNames.first(where: { MenuText.length($0.key) >= 4 && TextMatch.isSimilar($0.key, key, threshold: 0.8) }) {
            return near.turkish
        }
        let title = Self.titleCase(en)
        if let translated = translation(title) { return MenuText.upper(translated, turkish: turkish) }
        missing.append(title)
        return nil
    }

    /// Büyük harfli yazının çevirisi, yine büyük harfle. Tek harf ve araç modeli ("'69 …") olduğu gibi kalır.
    private func capsTranslation(_ en: String, _ missing: inout [String]) -> String? {
        if MenuText.letterCount(en) < 2 || Patterns.matches(Self.modelName, en) { return en }
        if let translated = translation(en) ?? translation(Self.titleCase(en)) { return upper(translated, en) }
        missing.append(Self.titleCase(en))
        return nil
    }

    /// Çeviriyi büyük harfe çevirir. İngilizcede de geçen sözcükler (adlar) değişmeden büyütülür (Türkçe "İ" olmaz);
    /// kesmeden sonraki Türkçe ek kültüre göre büyütülür.
    func upper(_ translated: String, _ en: String) -> String {
        func core(_ word: String) -> String {
            var out = String.UnicodeScalarView()
            for s in word.unicodeScalars where MenuText.isLetterOrDigit(s) { out.append(s) }
            return String(out)
        }
        let separators: Set<Unicode.Scalar> = [" ", "-", "'", "’"]
        var names = Set<String>()
        var current = String.UnicodeScalarView()
        for s in en.unicodeScalars {
            if separators.contains(s) {
                if !current.isEmpty { names.insert(MenuText.upperInvariant(core(String(current)))) }
                current = String.UnicodeScalarView()
            } else {
                current.append(s)
            }
        }
        if !current.isEmpty { names.insert(MenuText.upperInvariant(core(String(current)))) }
        names = names.filter { MenuText.length($0) > 1 }
        let turkish = self.turkish
        return translated.split(separator: " ", omittingEmptySubsequences: false).map { piece -> String in
            let word = Array(String(piece).unicodeScalars)
            let apostrophe = word.firstIndex(where: { $0 == "'" || $0 == "’" }) ?? -1
            let stemScalars = apostrophe > 0 ? Array(word[..<apostrophe]) : word
            var stemView = String.UnicodeScalarView()
            stemView.append(contentsOf: stemScalars)
            let stem = String(stemView)
            var tailView = String.UnicodeScalarView()
            tailView.append(contentsOf: word[stemScalars.count...])
            let tail = String(tailView)
            if !names.contains(MenuText.upperInvariant(core(stem))) { return MenuText.upper(String(piece), turkish: turkish) }
            return MenuText.upperInvariant(stem) + MenuText.upper(tail, turkish: turkish)
        }.joined(separator: " ")
    }

    /// Satırın değerindeki sözcükler çevrilir; sayılar ve birimler yerinde kalır.
    private func valueTranslation(_ value: String, _ missing: inout [String]) -> String {
        let words = value.spaceWords.filter { $0.unicodeScalars.contains(where: MenuText.isLetter) && !MenuText.hasAsciiDigit($0) }
        if words.isEmpty { return value }
        let text = words.joined(separator: " ")
        let at = value.range(of: text, options: .literal)
        guard let translated = capsTranslation(at == nil ? value : text, &missing) else { return value }
        if let at { return String(value[..<at.lowerBound]) + translated + String(value[at.upperBound...]) }
        return translated
    }

    /// Düğme ipucunun çevirisi: önce bilinen arayüz komutları, sonra paket ya da motor.
    private func promptTranslation(_ en: String, _ missing: inout [String]) -> String? {
        let known = useTurkishLabels ? UiPrompts.translate(en) : nil
        if let translated = known ?? translation(Self.titleCase(en)) {
            return upper(Self.trimEnd(translated.netTrim(), "!.").netTrim(), en)
        }
        missing.append(Self.titleCase(en))
        return nil
    }

    /// Sekmelerin ve kartların örtü yükü; çevirisi eksik metinler çeviriye istenir.
    private func menuPayload(_ frame: PixelImage, _ tabs: [MenuTab], _ cards: [(key: String, card: MenuCard)], full: Bool) -> MenuOverlay {
        var missing: [String] = []
        var cardItems: [MenuOverlayCard] = []
        for (key, card) in cards {
            if let item = cardItem(frame, key, card, &missing) { cardItems.append(item) }
        }
        var tabItems: [MenuOverlayItem] = []
        for tab in tabs {
            guard let text = tabTranslation(tab.en, &missing) else { continue }
            tabItems.append(MenuOverlayItem(rect: placedAt("tab:" + tab.en, tab.rect, frame), bg: tab.bg.hex, fg: tab.fg.hex, text: text,
                                            sel: tab.selected, cap: NetMath.round(Double(tab.text.h) / Double(frame.height), 4)))
        }
        want(missing)
        return MenuOverlay(tabs: tabItems, cards: cardItems, list: nil, full: full)
    }

    /// Kartın örtü yükü: başlık, satırlar (simge ve değerleriyle), kenar rengi, resim ve düğme ipuçları. Başlık ya da
    /// uzun bir satır henüz çevrilmediyse kart hiç gösterilmez (yarı İngilizce kart çıkmasın).
    private func cardItem(_ frame: PixelImage, _ key: String, _ card: MenuCard, _ missing: inout [String]) -> MenuOverlayCard? {
        var complete = true
        let name = !card.title.isEmpty ? card.title : card.rows.first?.text ?? ""
        var title = ""
        if !card.title.isEmpty {
            if let translatedTitle = capsTranslation(card.title, &missing) { title = translatedTitle } else { complete = false }
        }
        var rows: [MenuOverlayRow] = []
        var texts: [String] = []
        for row in card.rows {
            let text: String
            if row.caps {
                text = capsTranslation(row.text, &missing) ?? row.text
            } else if row.text.isEmpty {
                text = ""
            } else if let translated = translation(row.text) {
                text = translated
            } else {
                missing.append(row.text)
                text = row.text
                // Simgeli kısa satır İngilizce kalabilir; uzun ya da simgesiz satır kartı bekletir.
                if row.icon == nil || row.text.split(separator: " ", omittingEmptySubsequences: false).count > 4 { complete = false }
            }
            var item = MenuOverlayRow(text: text)
            if row.caps {
                item.caps = true
            } else if !text.isEmpty {
                texts.append(text)
            }
            if let icon = row.icon,
               let pic = picture(frame, icon, 48, "icon:" + key + ":" + name + ":" + row.text + ":" + String(Self.iconState(frame, icon))) {
                item.icon = pic
                item.iconH = NetMath.round(Double(icon.h) / Double(frame.height), 4)
            }
            if !row.value.isEmpty {
                item.value = valueTranslation(row.value, &missing)
                // Renkli değer okunaklı kalsın diye parlatılır.
                if let color = row.valueColor, color.high - color.low >= 40 { item.valueFg = Self.bright(color).hex }
            } else if let valueRect = row.valueRect,
                      let pic = picture(frame, valueRect, 48, "value:" + key + ":" + name + ":" + row.text) {
                item.valuePic = pic
                item.valueH = NetMath.round(Double(valueRect.h) / Double(frame.height), 4)
            }
            rows.append(item)
        }
        if !complete { return nil }
        var payload = MenuOverlayCard(rect: placedAt(key + ":" + name, card.rect, frame), rows: rows, title: title,
                                      titleH: Self.cardTitleHeight, text: texts.joined(separator: " "), textH: Self.cardTextHeight,
                                      bg: card.bg.hex)
        if !card.head.isEmpty { payload.head = capsTranslation(card.head, &missing) ?? card.head }
        if card.label { payload.label = true }
        if let border = card.border {
            payload.border = border.hex
            payload.borderH = NetMath.round(Double(card.borderHeight) / Double(frame.height), 4)
        }
        if let cardPicture = card.picture, let pic = picture(frame, cardPicture, 56, "card:" + card.title) { payload.pic = pic }
        if card.below > card.rect.bottom {
            var area = card.rect
            area.h = card.below - card.rect.y
            payload.area = placedAt("area:" + key + ":" + name, area, frame)
        }
        var prompts: [MenuOverlayPrompt] = []
        for prompt in card.prompts {
            guard let text = promptTranslation(prompt.text, &missing) else { continue }
            prompts.append(MenuOverlayPrompt(rect: placedAt("prompt:" + name + ":" + prompt.text, prompt.rect, frame), text: text))
        }
        if !prompts.isEmpty { payload.prompts = prompts }
        return payload
    }

    /// Rengi en parlak kanalı 215 olacak şekilde açar (tonu korunur).
    private static func bright(_ c: Rgb) -> Rgb {
        c.high < 215 && c.high != 0 ? Rgb(c.r * 215 / c.high, c.g * 215 / c.high, c.b * 215 / c.high) : c
    }

    /// Simgenin dolu / boş hali (yazı pikseli oranı, 0–10). Aynı satırın simgesi değişince resim yeniden üretilsin diye
    /// anahtara katılır.
    private static func iconState(_ frame: PixelImage, _ icon: PixelRect) -> Int {
        var hits = 0
        var total = 0
        for y in stride(from: icon.y, to: icon.bottom, by: 2) {
            for x in stride(from: icon.x, to: icon.right, by: 2) {
                total += 1
                if GtaMenuVision.ink(GtaPhoneVision.px(frame, x, y)) { hits += 1 }
            }
        }
        return total == 0 ? 0 : hits * 10 / total
    }

    /// Yıllı araç modeli ("'69 ", "’87 "): ad olduğu için çevrilmez.
    private static let modelName = Patterns.make("^['’‘`]\\d\\d ")

    /// Sekme çubuğunun iki ucundaki omuz düğmesi ("L1", "R1"; "Rl", "LI" gibi okunabilir).
    private static let shoulderButton = try! NSRegularExpression(pattern: "^[LR][1Il|]$", options: [.caseInsensitive])
}

private extension Optional where Wrapped == Bool {
    var orFalse: Bool { self ?? false }
}

/// Menü resimlerinin PNG kodlaması (Windows: PhonePng.Encode): bölge kareye kırpılır, `height` boyuna iki doğrusal
/// ölçeklenir; 4 pikselden küçük kalırsa nil. Sıkıştırmasız DEFLATE blokları kullanılır (resimler küçüktür).
enum MenuPng {
    static func encode(_ frame: PixelImage, _ rect: PixelRect, _ height: Int) -> Data? {
        let x0 = max(0, rect.x)
        let y0 = max(0, rect.y)
        let sourceWidth = min(rect.w, frame.width - x0)
        let sourceHeight = min(rect.h, frame.height - y0)
        if sourceWidth < 4 || sourceHeight < 4 || height < 1 { return nil }
        let width = max(1, sourceWidth * height / sourceHeight)
        let stride = width * 3 + 1
        var raw = [UInt8](repeating: 0, count: height * stride)
        for ty in 0..<height {
            let at = ty * stride
            let sy = min(max((Double(ty) + 0.5) * Double(sourceHeight) / Double(height) - 0.5, 0), Double(sourceHeight - 1))
            let top = Int(sy)
            let y1 = min(top + 1, sourceHeight - 1)
            let fy = sy - Double(top)
            for tx in 0..<width {
                let sx = min(max((Double(tx) + 0.5) * Double(sourceWidth) / Double(width) - 0.5, 0), Double(sourceWidth - 1))
                let left = Int(sx)
                let x1 = min(left + 1, sourceWidth - 1)
                let fx = sx - Double(left)
                for k in 0..<3 {
                    let shift = UInt32(16 - 8 * k)
                    func p(_ x: Int, _ y: Int) -> Double { Double((frame.pixels[(y0 + y) * frame.width + x0 + x] >> shift) & 0xFF) }
                    let upper = p(left, top) + (p(x1, top) - p(left, top)) * fx
                    let lower = p(left, y1) + (p(x1, y1) - p(left, y1)) * fx
                    raw[at + 1 + tx * 3 + k] = UInt8(min(max((upper + (lower - upper) * fy).rounded(.toNearestOrEven), 0), 255))
                }
            }
        }
        var png: [UInt8] = [137, 80, 78, 71, 13, 10, 26, 10]
        var header = [UInt8]()
        header += bigEndian(UInt32(width))
        header += bigEndian(UInt32(height))
        header += [8, 2, 0, 0, 0]
        chunk(&png, "IHDR", header)
        chunk(&png, "IDAT", zlibStored(raw))
        chunk(&png, "IEND", [])
        return Data(png)
    }

    private static func bigEndian(_ value: UInt32) -> [UInt8] {
        [UInt8(value >> 24), UInt8((value >> 16) & 0xFF), UInt8((value >> 8) & 0xFF), UInt8(value & 0xFF)]
    }

    private static func chunk(_ output: inout [UInt8], _ type: String, _ data: [UInt8]) {
        output += bigEndian(UInt32(data.count))
        let body = Array(type.utf8) + data
        output += body
        output += bigEndian(Gzip.crc32(body))
    }

    /// zlib akışı, sıkıştırmasız bloklarla.
    private static func zlibStored(_ data: [UInt8]) -> [UInt8] {
        var out: [UInt8] = [0x78, 0x01]
        var offset = 0
        repeat {
            let count = min(65535, data.count - offset)
            let final: UInt8 = offset + count >= data.count ? 1 : 0
            out += [final, UInt8(count & 0xFF), UInt8(count >> 8), UInt8(~count & 0xFF), UInt8((~count >> 8) & 0xFF)]
            out += data[offset..<(offset + count)]
            offset += count
        } while offset < data.count
        var a: UInt32 = 1
        var b: UInt32 = 0
        for byte in data {
            a = (a + UInt32(byte)) % 65521
            b = (b + a) % 65521
        }
        out += bigEndian((b << 16) | a)
        return out
    }
}
