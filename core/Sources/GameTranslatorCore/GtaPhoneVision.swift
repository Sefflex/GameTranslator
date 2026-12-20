// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Bir pikselin rengi (0–255), R, G, B sırasıyla (Windows: GtaPhoneVision.cs Rgb).
public struct Rgb: Hashable, Sendable {
    public var r: Int
    public var g: Int
    public var b: Int

    public init(_ r: Int, _ g: Int, _ b: Int) {
        self.r = r
        self.g = g
        self.b = b
    }

    /// En koyu kanal: gri/beyaz zemin ayrımında doygunluğun alt ucu.
    public var low: Int { min(r, min(g, b)) }

    /// En parlak kanal.
    public var high: Int { max(r, max(g, b)) }

    public var sum: Int { r + g + b }

    public var hex: String { String(format: "#%02x%02x%02x", r, g, b) }

    /// İki renk arasındaki en büyük kanal farkı (Chebyshev uzaklığı).
    public static func distance(_ a: Rgb, _ b: Rgb) -> Int {
        max(abs(a.r - b.r), max(abs(a.g - b.g), abs(a.b - b.b)))
    }
}

/// Piksel cinsinden dikdörtgen (sol üst köşe, genişlik, yükseklik) (Windows: PixelRect).
public struct PixelRect: Hashable, Sendable {
    public var x: Int
    public var y: Int
    public var w: Int
    public var h: Int

    public init(x: Int, y: Int, w: Int, h: Int) {
        self.x = x
        self.y = y
        self.w = w
        self.h = h
    }

    public var right: Int { x + w }
    public var bottom: Int { y + h }
    public var midY: Int { y + h / 2 }

    public func moved(_ dx: Int, _ dy: Int) -> PixelRect { PixelRect(x: x + dx, y: y + dy, w: w, h: h) }

    public func overlaps(_ other: PixelRect) -> Bool {
        x < other.right && other.x < right && y < other.bottom && other.y < bottom
    }

    public static func union(_ a: PixelRect, _ b: PixelRect) -> PixelRect {
        let x = min(a.x, b.x)
        let y = min(a.y, b.y)
        return PixelRect(x: x, y: y, w: max(a.right, b.right) - x, h: max(a.bottom, b.bottom) - y)
    }

    /// Karenin boyuna oranla [x, y, genişlik, yükseklik], dört basamak (ekran sayfasına gönderilir; C# Math.Round gibi
    /// çifte yuvarlanır).
    public func fraction(width: Int, height: Int) -> [Double] {
        [NetMath.round(Double(x) / Double(width), 4), NetMath.round(Double(y) / Double(height), 4),
         NetMath.round(Double(w) / Double(width), 4), NetMath.round(Double(h) / Double(height), 4)]
    }

    public func textBox(width: Int, height: Int) -> TextBox {
        TextBox(left: Double(x) / Double(width), top: Double(y) / Double(height),
                right: Double(right) / Double(width), bottom: Double(bottom) / Double(height))
    }
}

/// Yazı tanımanın okuduğu bir satır; yeri, okunan alanın sol üstüne göre piksel.
public struct PhoneOcrLine: Hashable, Sendable {
    public var text: String
    public var rect: PixelRect

    public init(_ text: String, rect: PixelRect) {
        self.text = text
        self.rect = rect
    }
}

/// GTA 6 telefonu ve menüsünün piksel ölçümlerinde ortak yardımcılar (Windows: GtaPhoneVision).
public enum GtaPhoneVision {
    /// (x, y) pikselinin rengi; kare dışı koordinatlar kenara çekilir.
    public static func px(_ image: PixelImage, _ x: Int, _ y: Int) -> Rgb {
        let cx = min(max(x, 0), image.width - 1)
        let cy = min(max(y, 0), image.height - 1)
        return Rgb(image.red(cx, cy), image.green(cx, cy), image.blue(cx, cy))
    }

    /// Kanal kanal ortanca renk: yazı ve simge pikselleri zemin rengini kaydırmaz.
    public static func median(_ colors: [Rgb]) -> Rgb {
        if colors.isEmpty { return Rgb(0, 0, 0) }
        func pick(_ channel: (Rgb) -> Int) -> Int {
            let values = colors.map(channel).sorted()
            return values[values.count / 2]
        }
        return Rgb(pick(\.r), pick(\.g), pick(\.b))
    }
}

/// Karenin bir bölgesini yazı tanımayla okur ve satırları piksel konumlarıyla verir. Küçük bölgeler büyütülerek okunur
/// (yazı tanıma kısa, ince satırları küçük boyda kaçırır) (Windows: GtaPhoneReader).
public struct GtaPhoneReader {
    private let reader: RegionReader

    public init(reader: RegionReader) {
        self.reader = reader
    }

    /// `darkest`: her pikselin en koyu kanalı alınır: renkli zemin (mavi balon, renkli sekme) açılır, koyu yazı kalır;
    /// renkli zeminde yazı tanıma daha iyi okur. Okuyucu hata verirse boş liste.
    public func readLines(_ image: PixelImage, area: PixelRect, darkest: Bool = false) -> [PhoneOcrLine] {
        let x = min(max(area.x, 0), image.width - 1)
        let y = min(max(area.y, 0), image.height - 1)
        let width = min(area.w, image.width - x)
        let height = min(area.h, image.height - y)
        if width < 8 || height < 8 { return [] }
        var crop = image.crop(x, y, width, height)
        if darkest { crop = Self.darkest(crop) }
        // Kısa bölge üç, orta boy iki kat büyütülür; büyük bölge olduğu gibi okunur.
        let scaled = height < 300 ? crop.scaled(3) : height < 700 ? crop.scaled(2) : crop
        guard let reading = try? reader.read(scaled) else { return [] }
        var lines: [PhoneOcrLine] = []
        for line in reading.lines {
            guard let box = line.box, !line.text.netTrim().isEmpty else { continue }
            let rect = PixelRect(
                x: Int(NetMath.round(box.left * Double(width))),
                y: Int(NetMath.round(box.top * Double(height))),
                w: max(1, Int(NetMath.round((box.right - box.left) * Double(width)))),
                h: max(1, Int(NetMath.round((box.bottom - box.top) * Double(height)))))
            lines.append(PhoneOcrLine(line.text.netTrim(), rect: rect.moved(x - area.x, y - area.y)))
        }
        return lines
    }

    /// Her pikselin en koyu kanalından gri görüntü.
    static func darkest(_ image: PixelImage) -> PixelImage {
        let source = image.pixels
        var out = [UInt32](repeating: 0, count: image.width * image.height)
        for i in 0..<(image.width * image.height) {
            let p = source[i]
            let low = Int(min((p >> 16) & 0xFF, min((p >> 8) & 0xFF, p & 0xFF)))
            out[i] = PixelImage.opaque(low, low, low)
        }
        return PixelImage(width: image.width, height: image.height, pixels: out)
    }

    /// Aynı görsel satıra düşen parçaları birleştirir: yazı tanıma bir satırı boşluklardan bölebilir. Orta yüksekliği
    /// tipik satır yüksekliğinin yarısı içinde kalan parçalar soldan sağa tek satır olur.
    public static func visualLines(_ lines: [PhoneOcrLine]) -> [PhoneOcrLine] {
        if lines.isEmpty { return [] }
        let heights = lines.map(\.rect.h).sorted()
        let height = max(heights[heights.count / 2], 6)
        var rows: [[PhoneOcrLine]] = []
        for line in lines.stableSorted(by: { $0.rect.midY }) {
            if let last = rows.last, line.rect.midY <= last[0].rect.midY + height / 2 {
                rows[rows.count - 1].append(line)
                continue
            }
            rows.append([line])
        }
        return rows.map { row in
            let ordered = row.stableSorted(by: { $0.rect.x })
            let rect = ordered.dropFirst().reduce(ordered[0].rect) { PixelRect.union($0, $1.rect) }
            return PhoneOcrLine(ordered.map(\.text).joined(separator: " "), rect: rect)
        }
    }
}

// MARK: - C# davranışını birebir taşımak için küçük yardımcılar (telefon dosyalarında ortak)

/// C#'ın Math.Round'u (çifte, yani en yakın çifte yuvarlama) ve sayı biçimleme kuralları.
enum NetMath {
    /// Math.Round(value): en yakın tamsayıya, yarıda çifte.
    static func round(_ value: Double) -> Double { value.rounded(.toNearestOrEven) }

    /// Math.Round(value, digits): değer 10^digits ile çarpılıp çifte yuvarlanır, sonra bölünür (.NET'in yaptığı gibi).
    static func round(_ value: Double, _ digits: Int) -> Double {
        let power = pow(10.0, Double(digits))
        return (value * power).rounded(.toNearestOrEven) / power
    }

    /// .NET özel biçimi ("0", "0.00", "0.000"): sayı önce 15 anlamlı basamağa indirilir, sonra istenen basamakta
    /// yarıda sıfırdan uzağa yuvarlanır (printf'ten farklı: 0.145 → "0.15").
    static func fixed(_ value: Double, _ decimals: Int) -> String {
        let negative = value < 0
        let scientific = String(format: "%.14e", abs(value))
        let parts = scientific.split(separator: "e")
        var digits = Array(parts[0].replacingOccurrences(of: ".", with: "")).map { Int(String($0))! }
        var exponent = Int(parts[1])!
        // Değer = 0.d1d2…d15 × 10^(exponent + 1); tam kısmın basamak sayısı:
        var whole = exponent + 1
        let keep = whole + decimals
        if value == 0 || keep < 0 {
            digits = []
        } else if keep < digits.count {
            let roundUp = digits[keep] >= 5
            digits = Array(digits[0..<keep])
            if roundUp {
                var i = digits.count - 1
                while i >= 0 {
                    if digits[i] == 9 {
                        digits[i] = 0
                        i -= 1
                    } else {
                        digits[i] += 1
                        break
                    }
                }
                if i < 0 {
                    digits.insert(1, at: 0)
                    exponent += 1
                    whole += 1
                }
            }
        }
        // Basamakları tam ve kesir kısma yerleştir.
        var integerPart = ""
        var fractionPart = ""
        for position in 0..<max(whole, 0) {
            integerPart += position < digits.count ? String(digits[position]) : "0"
        }
        for position in 0..<decimals {
            let index = whole + position
            fractionPart += index >= 0 && index < digits.count ? String(digits[index]) : "0"
        }
        if integerPart.isEmpty { integerPart = "0" }
        let isZero = !(integerPart + fractionPart).contains { $0 != "0" }
        let body = decimals > 0 ? integerPart + "." + fractionPart : integerPart
        return negative && !isZero ? "-" + body : body
    }
}

extension Character {
    private var netCategory: Unicode.GeneralCategory? { unicodeScalars.first?.properties.generalCategory }

    /// C# char.IsUpper (Lu).
    var isNetUpper: Bool { netCategory == .uppercaseLetter }

    /// C# char.IsLower (Ll).
    var isNetLower: Bool { netCategory == .lowercaseLetter }

    /// C# char.IsLetter (L*).
    var isNetLetter: Bool {
        switch netCategory {
        case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter: return true
        default: return false
        }
    }

    /// C# char.IsDigit (Nd).
    var isNetDigit: Bool { netCategory == .decimalNumber }

    /// C# char.IsLetterOrDigit.
    var isNetLetterOrDigit: Bool { isNetLetter || isNetDigit }
}

extension String {
    /// C# Trim(): iki uçtaki boşluklar.
    func netTrim() -> String { netTrimStart().netTrimEnd() }

    /// C# TrimStart(): baştaki boşluklar.
    func netTrimStart() -> String { String(drop(while: \.isWhitespace)) }

    /// C# TrimEnd(): sondaki boşluklar.
    func netTrimEnd() -> String {
        var result = Substring(self)
        while let last = result.last, last.isWhitespace { result.removeLast() }
        return String(result)
    }

    /// C# Split(' ', StringSplitOptions.RemoveEmptyEntries).
    var spaceWords: [String] { split(separator: " ").map(String.init) }

    /// C# ToLowerInvariant() ardından yalnız harf ve rakamlar.
    var lettersAndDigitsLowered: String { String(lowercased().filter(\.isNetLetterOrDigit)) }

    /// C# IndexOfAny: `chars`'tan birinin ilk geçtiği karakter sırası; yoksa -1.
    func netIndexOfAny(_ chars: String) -> Int {
        for (offset, c) in enumerated() where chars.contains(c) { return offset }
        return -1
    }
}

extension Sequence {
    /// C# OrderBy gibi kararlı sıralama: eşit anahtarlılar ilk sıralarını korur.
    func stableSorted<Key: Comparable>(by key: (Element) -> Key) -> [Element] {
        enumerated().map { (offset: $0.offset, key: key($0.element), element: $0.element) }
            .sorted { $0.key != $1.key ? $0.key < $1.key : $0.offset < $1.offset }
            .map(\.element)
    }
}
