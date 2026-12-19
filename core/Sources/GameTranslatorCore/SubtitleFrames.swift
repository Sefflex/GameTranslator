// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// TV'ye giden olayların JSON değeri. Anahtarlar sıralı yazılır (Windows'taki SortedDictionary ile aynı çıktı); Türkçe
/// harfler kaçışsız gider, sayılar dört basamağa yuvarlanır ve sondaki sıfırlar atılır (0.8750 → 0.875).
public indirect enum FrameValue: Equatable, Sendable {
    case string(String)
    case int(Int64)
    case bool(Bool)
    /// 0–1 arasına kısılır, dört basamağa yuvarlanır (Windows'taki SubtitleServer.Round: decimal, banker's yuvarlama).
    case ratio(Double)
    /// Olduğu gibi yazılan sayı (Windows'ta JSON'a double olarak giden değer: 0.925, 1, 1E-05); kısılmaz, yuvarlanmaz.
    case number(Double)
    case array([FrameValue])
    case object([String: FrameValue])

    public var json: String {
        var output = ""
        write(to: &output)
        return output
    }

    private func write(to output: inout String) {
        switch self {
        case .string(let text): Self.quote(text, into: &output)
        case .int(let value): output += String(value)
        case .bool(let value): output += value ? "true" : "false"
        case .ratio(let value): output += Self.ratioText(value)
        case .number(let value): output += Self.numberText(value)
        case .array(let items):
            output += "["
            for (index, item) in items.enumerated() {
                if index > 0 { output += "," }
                item.write(to: &output)
            }
            output += "]"
        case .object(let members):
            output += "{"
            // Sıra: UTF-16 kod birimi sırası (.NET'in sıralı sözlüğü ve Kotlin'in elle yazdığı sırayla aynı; anahtarlar ASCII).
            for (index, key) in members.keys.sorted(by: { Array($0.utf16).lexicographicallyPrecedes(Array($1.utf16)) }).enumerated() {
                if index > 0 { output += "," }
                Self.quote(key, into: &output)
                output += ":"
                members[key]!.write(to: &output)
            }
            output += "}"
        }
    }

    /// Dört basamağa yuvarlanır, sondaki sıfırlar atılır. Windows'taki gibi önce 15 anlamlı basamaklı decimal'e çevrilir,
    /// sonra yarımlar çifte yuvarlanır (0.12345 → 0.1234, 0.00005 → 0).
    static func ratioText(_ value: Double) -> String {
        let clamped = value.isNaN ? 0 : min(1, max(0, value))
        let scaled = Int(decimalScaled(clamped, digits: 4))
        if scaled >= 10000 { return "1" }
        if scaled <= 0 { return "0" }
        var digits = String(scaled)
        while digits.count < 4 { digits = "0" + digits }
        while digits.hasSuffix("0") { digits.removeLast() }
        return "0." + digits
    }

    /// C#'taki `Math.Round((decimal)value, digits)` × 10^digits: double 15 anlamlı basamaklı decimal'e çevrilir (C#'ın
    /// double → decimal dönüşümü), sonra yarımlar çifte yuvarlanır (MidpointRounding.ToEven).
    static func decimalScaled(_ value: Double, digits: Int) -> Int64 {
        guard value != 0, value.isFinite else { return 0 }
        // "%.14e": tam 15 anlamlı basamak ("1.23450000000000e-01").
        let text = String(format: "%.14e", abs(value))
        let parts = text.split(separator: "e")
        guard parts.count == 2, let exponent = Int(parts[1]), let mantissa = Int64(parts[0].replacingOccurrences(of: ".", with: "")) else { return 0 }
        let shift = exponent - 14 + digits
        var result: Int64
        if shift >= 0 {
            result = mantissa
            for _ in 0..<shift { result = result.multipliedReportingOverflow(by: 10).partialValue }
        } else if -shift > 18 {
            result = 0
        } else {
            var power: Int64 = 1
            for _ in 0..<(-shift) { power *= 10 }
            result = mantissa / power
            let rest = mantissa % power, half = power / 2
            if rest > half || (rest == half && result % 2 == 1) { result += 1 }
        }
        return value < 0 ? -result : result
    }

    /// C#'taki System.Text.Json'un double yazışı: en kısa geri dönüşlü basamaklar; 1E-05 ve 1E+17'den itibaren bilimsel
    /// gösterim, tam sayıda ".0" yok ("1", "0.925", "-0").
    static func numberText(_ value: Double) -> String {
        guard value.isFinite else { return "0" }
        let negative = value.sign == .minus
        // Swift'in description'ı da en kısa geri dönüşlü basamakları verir ("0.0267", "1e-05", "1.0"); biçimi değiştirilir.
        let description = "\(abs(value))"
        let pieces = description.lowercased().split(separator: "e")
        let exponent = pieces.count > 1 ? Int(pieces[1]) ?? 0 : 0
        let mantissa = pieces[0].split(separator: ".", omittingEmptySubsequences: false)
        let whole = String(mantissa[0]), fraction = mantissa.count > 1 ? String(mantissa[1]) : ""
        var digits = Array(whole + fraction)
        var scale = whole.count + exponent
        while digits.first == "0" {
            digits.removeFirst()
            scale -= 1
        }
        while digits.last == "0" { digits.removeLast() }
        let sign = negative ? "-" : ""
        if digits.isEmpty { return sign + "0" }
        if scale > 17 || scale < -3 {
            let power = scale - 1
            let magnitude = String(abs(power))
            return sign + String(digits[0]) + (digits.count > 1 ? "." + String(digits[1...]) : "") + "E" + (power < 0 ? "-" : "+")
                + (magnitude.count < 2 ? "0" + magnitude : magnitude)
        }
        if scale <= 0 { return sign + "0." + String(repeating: "0", count: -scale) + String(digits) }
        if scale >= digits.count { return sign + String(digits) + String(repeating: "0", count: scale - digits.count) }
        return sign + String(digits[..<scale]) + "." + String(digits[scale...])
    }

    static func quote(_ text: String, into output: inout String) {
        output += "\""
        for scalar in text.unicodeScalars {
            switch scalar {
            case "\"": output += "\\\""
            case "\\": output += "\\\\"
            case "\n": output += "\\n"
            case "\r": output += "\\r"
            case "\t": output += "\\t"
            case "\u{08}": output += "\\b"
            case "\u{0C}": output += "\\f"
            default:
                if escaped(scalar) {
                    // BMP dışındaki karakter (emoji) iki UTF-16 yarısıyla yazılır: "\uD83D\uDE00".
                    for unit in String(scalar).utf16 {
                        let hex = String(unit, radix: 16, uppercase: true)
                        output += "\\u" + String(repeating: "0", count: 4 - hex.count) + hex
                    }
                } else {
                    output.unicodeScalars.append(scalar)
                }
            }
        }
        output += "\""
    }

    /// Windows'taki System.Text.Json (UnsafeRelaxedJsonEscaping) "\u" ile yazdığı karakterler: denetim karakterleri,
    /// boşluk dışındaki aralıklar ve satır / paragraf ayırıcıları, özel kullanım ve tanımsız karakterler, BOM ve BMP dışı
    /// karakterler. Türkçe ve Arapça harfler olduğu gibi gider.
    private static func escaped(_ scalar: Unicode.Scalar) -> Bool {
        if scalar.value < 0x20 || scalar.value > 0xFFFF || scalar.value == 0xFEFF { return true }
        switch scalar.properties.generalCategory {
        case .control, .lineSeparator, .paragraphSeparator, .privateUse, .unassigned, .surrogate: return true
        case .spaceSeparator: return scalar.value != 0x20
        default: return false
        }
    }
}

/// TV uygulamasının, OBS katmanının ve ikinci ekranın okuduğu Server-Sent Events çerçeveleri (Windows'taki
/// SubtitleServer.cs ile aynı protokol). Yalnız metin üretir; ağ işi `SubtitleServer`'dadır, böylece her platformda sınanır.
public enum SubtitleFrames {
    /// Bağlantı canlı tutma çerçevesi: yorum satırını EventSource görmez; adlı "ping" olayını TV görür ve bir süre
    /// gelmezse yarı açık kalmış bağlantıyı kapatıp yeniden bağlanır.
    public static let ping = ": ping\n\nevent: ping\ndata: {}\n\n"

    /// `/hello` yanıtı. TV uygulaması küçük harfle "gametranslator" arar (Android TV "couchsubs" da arar). `active`: çeviri
    /// şu an çalışıyor; ağda başka bir GameTranslator da açıksa TV uygulaması (1.0.6+) çeviri yapana bağlanır.
    public static func helloBody(active: Bool) -> String {
        "{\"active\":\(active),\"app\":\"gametranslator\",\"name\":\"GameTranslator\",\"type\":\"gametrans\",\"legacy\":\"couchsubs\",\"product\":\"couchsubs\"}"
    }

    public static func frame(_ event: String, _ json: [String: FrameValue] = [:]) -> String {
        "event: \(event)\ndata: \(FrameValue.object(json).json)\n\n"
    }

    public static func box(_ box: TextBox) -> FrameValue {
        .object(["bottom": .ratio(box.bottom), "left": .ratio(box.left), "right": .ratio(box.right), "top": .ratio(box.top)])
    }

    /// `subtitle` olayı. `paragraphs`: metin satır satır, sola yaslı gösterilir (görev paneli gibi başlık ve maddeli
    /// yazılar). `replaces`: satır az önce gösterilenin uzamış ya da düzelmiş okumasıdır; TV onu öncekinin üstüne yığmaz.
    /// Örtme yerleşiminde zemin tek parça olsun diye kutu çevirinin sığacağı kadar büyütülür (`CoverFit`, `cover` ile
    /// satırdan satıra zıplamaz); `source` oyunun altyazısının gerçek yeridir (TV 1.0.5+ çeviriyi oraya sığdırır).
    public static func subtitle(_ text: String, durationMs: Int, box: TextBox?, style: SubtitleStyle?, paragraphs: Bool = false,
                                replaces: Bool = false, at: Int64, cover: StableCover? = nil, source: StableCover? = nil) -> String {
        var json: [String: FrameValue] = ["at": .int(at), "duration": .int(Int64(durationMs)), "text": .string(text)]
        if paragraphs { json["paragraphs"] = .bool(true) }
        if replaces { json["replace"] = .bool(true) }
        if let box {
            let covers = style?.placement == .cover && !paragraphs
            if covers, let style {
                let fitted = CoverFit.box(box, text: text, fontSize: style.fontSize)
                json["box"] = Self.box(cover?.next(fitted, newLine: !replaces) ?? fitted)
                json["source"] = Self.box(source?.next(box, newLine: !replaces) ?? box)
            } else {
                json["box"] = Self.box(box)
            }
        }
        return frame("subtitle", json)
    }

    /// `style` olayının gövdesi (Windows'taki StyleJson ile aynı alanlar). Örtmede çevirinin kendi zemini kapatılır (yalnız
    /// örtü kalır), önceki satır da üstüne yığılmaz. `fontUrl`: fontun sunucudaki adresi (yoksa ""; yalnız font seçiliyse yazılır).
    /// `arabicFontUrl`: Arapça altyazının gömülü fontunun adresi (seçilen font Arap harflerini içermeyebilir; yoksa "").
    public static func styleJSON(_ style: SubtitleStyle, fontUrl: String? = nil, arabicFontUrl: String? = nil) -> [String: FrameValue] {
        let cover = style.placement == .cover
        let palette = style.speakerColor ? SpeakerColors.palette(style.textColor) : []
        let family = SubtitleFonts.family(style.font)
        return [
            "arabicFontUrl": .string(arabicFontUrl ?? ""),
            "background": .int(Int64(cover ? 0 : min(100, max(0, style.background)))),
            "bold": .bool(style.bold),
            "bottomPercent": .int(Int64(style.bottomPercent)),
            "color": .string(style.textColor.hex),
            "displayMode": .string(style.displayMode.rawValue),
            "fontFamily": .string(family ?? ""),
            "fontSize": .int(Int64(style.fontSize)),
            "fontUrl": .string(family == nil ? "" : fontUrl ?? ""),
            "placement": .string(style.placement.rawValue),
            "regionBackground": .int(Int64(min(100, max(0, style.regionBackground)))),
            "regionColor": .string(style.regionTextColor?.hex ?? ""),
            "regionScale": .int(Int64(min(150, max(70, style.regionTextScale)))),
            // Konuşmacı adının rengi ("" kapalı); eski TV uygulaması yalnız bunu kullanır.
            "speakerColor": .string(palette.first ?? ""),
            // Her konuşmacıya ayrı renk (yeni TV uygulaması, OBS, ikinci ekran).
            "speakerColors": .array(palette.map { .string($0) }),
            "stackPrevious": .bool(style.stackPrevious && !cover),
            "textColor": .string(style.textColor.rawValue),
        ]
    }

    public static func style(_ style: SubtitleStyle, fontUrl: String? = nil, arabicFontUrl: String? = nil) -> String {
        frame("style", styleJSON(style, fontUrl: fontUrl, arabicFontUrl: arabicFontUrl))
    }

    /// Sürekli okunan ek alanın çevirisi: alanın kimliği (`id`), çeviri (`text`; boşsa kutu kalkar), yazının karedeki yeri
    /// (`box`) ve satır yüksekliği (`line`). Ana altyazıya dokunmaz; olayı tanımayan eski TV uygulamaları yok sayar.
    public static func region(id: String, text: String, box: TextBox?, lineHeight: Double? = nil) -> String {
        var json: [String: FrameValue] = ["id": .string(id), "text": .string(text)]
        if let box { json["box"] = Self.box(box) }
        if let lineHeight { json["line"] = .ratio(lineHeight) }
        return frame("region", json)
    }

    public static let regionClear = frame("region-clear")
    public static let clear = frame("clear")
    public static let screenClear = frame("screen-clear")
    public static let speechStop = frame("speech-stop")

    /// "Ekranı çevir" sonuçları: her çeviri yazının yeri (`box`), tipik satır yüksekliği (`line`) ve çok parçalıysa
    /// `paragraphs` ile gider. TV öncekinin yerine bunları koyar.
    public static func screen(_ items: [ScreenTranslation.Item], durationMs: Int) -> String {
        let list: [FrameValue] = items.map { item in
            var json: [String: FrameValue] = ["box": box(item.box), "line": .ratio(item.lineHeight), "text": .string(item.translation)]
            if item.paragraphs { json["paragraphs"] = .bool(true) }
            return .object(json)
        }
        return frame("screen", ["duration": .int(Int64(durationMs)), "items": .array(list)])
    }

    /// Telefon panelinin bir parçası (başlık, bölüm, liste satırı, gelen ya da giden mesaj): türü, çevirisi, gönderen,
    /// telefondaki yeri, zemin ve yazı rengi, gönderenin resmi (görüntü adresi; yoksa boş).
    public struct PhonePanelPiece: Equatable, Sendable {
        public var kind: String
        public var text: String
        public var name: String?
        public var box: TextBox
        public var background: String
        public var foreground: String
        public var avatar: String?

        public init(kind: String, text: String, name: String? = nil, box: TextBox, background: String, foreground: String, avatar: String? = nil) {
            self.kind = kind
            self.text = text
            self.name = name
            self.box = box
            self.background = background
            self.foreground = foreground
            self.avatar = avatar
        }
    }

    /// `phone` olayı (TV 1.0.21+; Windows'taki SendPhone ile aynı alanlar): telefon ekranının yeri (`screen`), panelin
    /// açılacağı yan (telefon sağdaysa sol), ekranın zemin ve yazı rengi, `style: "column"` (panel ekranın kenarında tam
    /// boy sütun) ve parçalar. `screen` nil ise panel kalkar.
    public static func phone(screen: TextBox?, pieces: [PhonePanelPiece], background: String? = nil, foreground: String? = nil,
                             column: Bool = false) -> String {
        var json: [String: FrameValue] = [:]
        if let screen {
            json["screen"] = box(screen)
            json["side"] = .string(screen.left + screen.right > 1 ? "left" : "right")
            if let background { json["bg"] = .string(background) }
            if let foreground { json["fg"] = .string(foreground) }
            if column { json["style"] = .string("column") }
            json["pieces"] = .array(pieces.map { piece in
                .object(["kind": .string(piece.kind), "text": .string(piece.text), "name": .string(piece.name ?? ""), "box": box(piece.box),
                         "bg": .string(piece.background), "fg": .string(piece.foreground), "avatar": .string(piece.avatar ?? "")])
            })
        }
        return frame("phone", json)
    }

    /// TV uygulamasının sürümü (`/events?app=1.0.33`; eski sürümler göndermez: nil).
    public static func appVersion(fromTarget target: String) -> String? {
        guard let query = target.split(separator: "?", maxSplits: 1).dropFirst().first else { return nil }
        for pair in query.split(separator: "&") {
            let parts = pair.split(separator: "=", maxSplits: 1)
            if parts.count == 2, parts[0] == "app" { return String(parts[1]).removingPercentEncoding ?? String(parts[1]) }
        }
        return nil
    }

    /// Sürüm `minimum`a eşit ya da yeni mi ("1.0.33" ≥ "1.0.21"); okunamayan ya da eksik sürüm eski sayılır.
    public static func version(_ version: String?, atLeast minimum: [Int]) -> Bool {
        guard let version else { return false }
        let parts = version.split(separator: ".").map { Int($0) }
        guard parts.count >= 2, !parts.contains(where: { $0 == nil }) else { return false }
        let numbers = parts.compactMap { $0 }
        for i in 0..<max(numbers.count, minimum.count) {
            let a = i < numbers.count ? numbers[i] : 0, b = i < minimum.count ? minimum[i] : 0
            if a != b { return a > b }
        }
        return true
    }

    /// Telefon panelini (`phone` olayı) çizen ilk TV uygulaması sürümü.
    public static let phoneTvVersion = [1, 0, 21]

    public static func speech(url: String, durationMs: Int) -> String {
        frame("speech", ["duration": .int(Int64(durationMs)), "url": .string(url)])
    }

    /// Font dosyasının sunucudaki adresi: içeriğin SHA-1'inin ilk 12 hanesi ("/font/0123456789ab.ttf"); aynı dosya için aynı kalır.
    public static func fontPath(_ file: FontFile) -> String {
        let hash = Digest.hex(Digest.sha1(file.data)).prefix(12)
        let type = file.type.lowercased()
        let ext = type.contains("otf") || type.contains("opentype") ? "otf" : "ttf"
        return "/font/\(hash).\(ext)"
    }
}
