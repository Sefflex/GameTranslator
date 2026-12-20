// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Bir oyuna özel ayarlar (Resources/profiles altındaki json; Windows: GameProfile): oyunu nasıl tanıyacağımız, ekranın
/// hangi bölgelerinin okunacağı, altyazı bölgesi, zamanlama ve konuşmacı adlarının Türkçesi.
public struct GameProfile: Equatable, Sendable {
    public var id: String
    public var name: String
    public var detect: ProfileDetect
    public var areas: [ProfileArea]
    public var timing: ProfileTiming
    public var subtitle: ProfileSubtitle?
    /// İngilizce konuşmacı etiketi → Türkçesi ("Cop" → "Polis"); profilde yoksa nil.
    public var speakerRoles: [String: String]?

    public init(id: String, name: String, detect: ProfileDetect, areas: [ProfileArea], timing: ProfileTiming,
                subtitle: ProfileSubtitle? = nil, speakerRoles: [String: String]? = nil) {
        self.id = id
        self.name = name
        self.detect = detect
        self.areas = areas
        self.timing = timing
        self.subtitle = subtitle
        self.speakerRoles = speakerRoles
    }

    /// Konuşmacı etiketinin profildeki karşılığı (büyük / küçük harf ayrımı yok). Etiket ekranda tamamen büyük harfle
    /// yazılmışsa karşılığı da Türkçe kurallarla büyük harfe çevrilir ("COP" → "POLİS"); profilde yoksa nil.
    public func speakerRole(_ label: String) -> String? {
        guard let speakerRoles else { return nil }
        let trimmed = label.netTrimmed
        // Anahtarlar sıralı gezilir: büyük / küçük harf farkıyla iki kez yazılmış etikette sonuç her seferinde aynı olsun.
        for english in speakerRoles.keys.sorted() where english.netEqualsIgnoringCase(trimmed) {
            let turkish = speakerRoles[english]!
            let letters = trimmed.netLetters
            return !letters.isEmpty && letters.allSatisfy(NetChar.isUpper) && trimmed.netLength > 1 ? turkish.netUpper(turkish: true) : turkish
        }
        return nil
    }
}

/// Oyunu tanıma ipuçları: oyun adında ya da pencere başlığında geçen sözcükler (küçük harfle) ve oyunun çeviri paketleri.
public struct ProfileDetect: Equatable, Sendable {
    public var names: [String]
    public var windowTitles: [String]
    public var packs: [String]?

    public init(names: [String], windowTitles: [String], packs: [String]? = nil) {
        self.names = names
        self.windowTitles = windowTitles
        self.packs = packs
    }
}

/// Ekranda ayrıca okunan bir bölge (görev yazısı, yardım kutusu, telefon mesajı); `kind` ne olduğunu söyler. `region`
/// karenin kenarlarına oranla (Windows'taki CropRegion).
public struct ProfileArea: Equatable, Sendable {
    public var id: String
    public var kind: String
    public var region: TextBox

    public init(id: String, kind: String, region: TextBox) {
        self.id = id
        self.kind = kind
        self.region = region
    }
}

/// Altyazı bölgesi: `auto` açıksa otomatik bulunur, değilse `region` kullanılır.
public struct ProfileSubtitle: Equatable, Sendable {
    public var auto: Bool
    public var region: TextBox?

    public init(auto: Bool, region: TextBox?) {
        self.auto = auto
        self.region = region
    }
}

/// Bölge okumalarının zamanlaması (milisaniye): yazının sabit kalma ve kaybolup temizlenme süreleri.
public struct ProfileTiming: Equatable, Sendable {
    public var stableMs: Int
    public var clearMs: Int

    public init(stableMs: Int, clearMs: Int) {
        self.stableMs = stableMs
        self.clearMs = clearMs
    }
}

/// Pakete gömülü oyun profilleri (`profiles/*.json`; Windows: GameProfiles) ve çalışan oyuna uyan profili bulma.
public enum GameProfiles {
    /// Gömülü profiller, dosya adına göre sıralı; ilk kullanımda bir kez okunur.
    public static let builtin: [GameProfile] = {
        let urls = Bundle.module.urls(forResourcesWithExtension: "json", subdirectory: "profiles") ?? []
        return urls.sorted { $0.lastPathComponent < $1.lastPathComponent }.compactMap { url in
            (try? Data(contentsOf: url)).flatMap { parse($0) }
        }
    }()

    /// Kimliğiyle profil ("gta6"); büyük / küçük harf ayrımı yok.
    public static func find(_ id: String?) -> GameProfile? {
        guard let id else { return nil }
        return builtin.first { $0.id.netEqualsIgnoringCase(id) }
    }

    /// Çalışan oyunun adında ya da pencere başlığında profilin tanıma sözcüklerinden biri tam sözcük olarak geçiyorsa o
    /// profil ("Grand Theft Auto VI").
    public static func match(game: RunningGame?, windowTitle: String?) -> GameProfile? {
        match(game: game, windowTitle: windowTitle, in: builtin)
    }

    /// `profiles` içinden eşleşen ilk profil (sınamalar için ayrı).
    public static func match(game: RunningGame?, windowTitle: String?, in profiles: [GameProfile]) -> GameProfile? {
        profiles.first { profile in
            if let name = game?.name, profile.detect.names.contains(where: { containsWord(name, $0) }) { return true }
            if let windowTitle, profile.detect.windowTitles.contains(where: { containsWord(windowTitle, $0) }) { return true }
            return false
        }
    }

    /// Seçili çeviri paketine bağlı profil ("gta-6" → GTA 6 profili).
    public static func matchPack(_ packId: String?) -> GameProfile? {
        guard let packId else { return nil }
        return builtin.first { $0.detect.packs?.contains { $0.netEqualsIgnoringCase(packId) } ?? false }
    }

    /// `word` (küçük harfle yazılmış) metinde iki yanı harf ya da rakam olmadan geçiyor mu: "gta vi" "GTA VI" başlığında
    /// bulunur, "gta vice" içinde bulunmaz.
    static func containsWord(_ text: String, _ word: String) -> Bool {
        let lower = text.netLower().units, needle = word.units
        if needle.isEmpty {
            // C#: boş sözcük her yerde bulunur; sözcük sınırı ilk yerde aranır.
            for at in 0...lower.count where (at == 0 || !NetChar.isLetterOrDigit(lower[at - 1])) &&
                (at == lower.count || !NetChar.isLetterOrDigit(lower[at])) { return true }
            return false
        }
        guard needle.count <= lower.count else { return false }
        for at in 0...(lower.count - needle.count) where lower[at..<(at + needle.count)].elementsEqual(needle) {
            let end = at + needle.count
            if (at == 0 || !NetChar.isLetterOrDigit(lower[at - 1])) && (end == lower.count || !NetChar.isLetterOrDigit(lower[end])) {
                return true
            }
        }
        return false
    }

    // MARK: - JSON

    /// Profil JSON'unu çözer (alan adlarında büyük / küçük harf ayrımı yok; Windows'taki System.Text.Json ayarıyla aynı).
    /// Eksik bölge kenarları Windows'taki CropRegion varsayılanlarını alır; zorunlu alanı olmayan JSON nil döner.
    public static func parse(_ data: Data) -> GameProfile? {
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else { return nil }
        let json = Fields(root)
        guard let id = json.string("id"), let name = json.string("name") else { return nil }
        let detectJson = json.object("detect")
        let detect = ProfileDetect(names: detectJson?.strings("names") ?? [], windowTitles: detectJson?.strings("windowTitles") ?? [],
                                   packs: detectJson?.strings("packs"))
        let areas: [ProfileArea] = (json.array("areas") ?? []).compactMap { item in
            guard let area = (item as? [String: Any]).map(Fields.init) else { return nil }
            return ProfileArea(id: area.string("id") ?? "", kind: area.string("kind") ?? "", region: region(area.object("region")) ?? defaultRegion)
        }
        let timingJson = json.object("timing")
        let timing = ProfileTiming(stableMs: timingJson?.int("stableMs") ?? 0, clearMs: timingJson?.int("clearMs") ?? 0)
        let subtitle = json.object("subtitle").map { ProfileSubtitle(auto: $0.bool("auto") ?? false, region: region($0.object("region"))) }
        var roles: [String: String]?
        if let object = json.object("speakerRoles") {
            roles = [:]
            for (key, value) in object.values { if let text = value as? String { roles![key] = text } }
        }
        return GameProfile(id: id, name: name, detect: detect, areas: areas, timing: timing, subtitle: subtitle, speakerRoles: roles)
    }

    /// Windows'taki CropRegion'ın varsayılanları (alan JSON'da yoksa).
    private static let defaultRegion = TextBox(left: 0.14, top: 0.62, right: 0.86, bottom: 0.97)

    private static func region(_ json: Fields?) -> TextBox? {
        guard let json else { return nil }
        return TextBox(left: json.double("left") ?? defaultRegion.left, top: json.double("top") ?? defaultRegion.top,
                       right: json.double("right") ?? defaultRegion.right, bottom: json.double("bottom") ?? defaultRegion.bottom)
    }

    /// Büyük / küçük harf ayrımsız alan okuma.
    private struct Fields {
        let values: [String: Any]
        init(_ values: [String: Any]) { self.values = values }

        func value(_ name: String) -> Any? {
            if let exact = values[name] { return exact }
            return values.first { $0.key.netEqualsIgnoringCase(name) }?.value
        }

        func string(_ name: String) -> String? { value(name) as? String }
        func object(_ name: String) -> Fields? { (value(name) as? [String: Any]).map(Fields.init) }
        func array(_ name: String) -> [Any]? { value(name) as? [Any] }
        func strings(_ name: String) -> [String]? { array(name)?.compactMap { $0 as? String } }
        func double(_ name: String) -> Double? { (value(name) as? NSNumber)?.doubleValue }
        func int(_ name: String) -> Int? { (value(name) as? NSNumber)?.intValue }

        func bool(_ name: String) -> Bool? { value(name) as? Bool }
    }
}
