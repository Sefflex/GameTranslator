// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GTA 6 duraklatma menüsünün üstündeki sekme çubuğu: sözcük kutuları ve renkli (seçili) olanın sırası
/// (Windows: GtaMenuVision.cs MenuBar).
public struct MenuBar: Hashable, Sendable {
    public var words: [PixelRect]
    public var selected: Int

    public init(words: [PixelRect], selected: Int) {
        self.words = words
        self.selected = selected
    }
}

/// Görüntüden bulunan menü kartı: dış çerçeve, üstteki renkli çizgi (yoksa nil) ve kalınlığı, kartın düz zemin rengi.
/// `label`: çizgisiz, tek satırlık kısa etiket (kart değil) (Windows: MenuBox).
public struct MenuBox: Hashable, Sendable {
    public var rect: PixelRect
    public var line: Rgb?
    public var lineHeight: Int
    public var bg: Rgb
    public var label: Bool

    public init(rect: PixelRect, line: Rgb?, lineHeight: Int, bg: Rgb, label: Bool) {
        self.rect = rect
        self.line = line
        self.lineHeight = lineHeight
        self.bg = bg
        self.label = label
    }
}

/// Menü sekmesi: kutusu, yazısının kutusu, zemin ve yazı rengi, seçili mi ve İngilizce adı (Windows: MenuTab).
public struct MenuTab: Hashable, Sendable {
    public var rect: PixelRect
    public var text: PixelRect
    public var bg: Rgb
    public var fg: Rgb
    public var selected: Bool
    public var en: String

    public init(rect: PixelRect, text: PixelRect, bg: Rgb, fg: Rgb, selected: Bool, en: String) {
        self.rect = rect
        self.text = text
        self.bg = bg
        self.fg = fg
        self.selected = selected
        self.en = en
    }
}

/// Menü dosyalarında C#'ın tamsayı yuvarlamasıyla aynı yuvarlama: `(int)Math.Round(value)` (yarıda çifte).
@inline(__always) func menuRound(_ value: Double) -> Int { Int(value.rounded(.toNearestOrEven)) }

/// GTA 6 menülerinin piksel düzeyinde tanınması: sekme çubuğu, harita kenarındaki simge şeridi ve bilgi kartları.
/// Ölçüler 1920×1080 kareye göre verilir ve karenin boyutuna ölçeklenir; yazı tanıma burada çalışmaz
/// (Windows: GtaMenuVision.cs).
public enum GtaMenuVision {
    /// Solda sabit duran kartın (harita, ayarlar) kenarları, kare genişliğine oranla.
    private static let fixedLeft = 159.0 / 1920.0
    private static let fixedRight = 663.0 / 1920.0

    /// İmlecin yanında açılan kartın kenarları; dikeyde ekranın ortasına hizalıdır.
    private static let cursorLeft = 1031.0 / 1920.0
    private static let cursorRight = 1566.0 / 1920.0

    /// Kartın sol kenarından yazının başladığı yere kadar olan boşluk (1920'de 20 piksel).
    static let textInset = 20.0 / 1920.0

    private typealias Mean = (r: Double, g: Double, b: Double)

    /// Kareye oranla verilen alanı piksel dikdörtgenine çevirir (en az 1×1).
    static func area(_ frame: PixelImage, _ x: Double, _ y: Double, _ w: Double, _ h: Double) -> PixelRect {
        PixelRect(x: Int(x * Double(frame.width)), y: Int(y * Double(frame.height)),
                  w: max(1, Int(w * Double(frame.width))), h: max(1, Int(h * Double(frame.height))))
    }

    /// Beyaza yakın, renksiz açık piksel (seçili olmayan sekme yazısı).
    static func white(_ p: Rgb) -> Bool { p.low >= 140 && p.high - p.low <= 45 }

    /// Parlak ve belirgin renkli piksel (seçili sekmenin vurgu rengi).
    static func tinted(_ p: Rgb) -> Bool { p.high >= 130 && p.high - p.low >= 50 }

    /// Koyu kart zemininde yazı sayılacak kadar parlak piksel.
    static func ink(_ p: Rgb) -> Bool { p.high >= 130 }

    /// Ekranın üstündeki sekme çubuğunu arar: koyu zeminde aynı hizada 4–10 kısa sözcük, ilk ve son sözcük benzer
    /// genişlikte ve ortaya göre simetrik (kenarlardaki düğme simgeleri), aralarında tam bir tanesi renkli. Bulamazsa nil.
    public static func hubBar(_ frame: PixelImage) -> MenuBar? {
        let width = frame.width
        let fh = frame.height
        if width < 640 || fh < 360 { return nil }
        let band = area(frame, 0.28, 0.024, 0.44, 0.0375)
        // 0: zemin, 1: beyaz yazı, 2: renkli yazı.
        var ink = [UInt8](repeating: 0, count: band.w * band.h)
        var inked = 0
        var dark = 0
        for y in 0..<band.h {
            for x in 0..<band.w {
                let p = GtaPhoneVision.px(frame, band.x + x, band.y + y)
                let kind: UInt8 = tinted(p) ? 2 : white(p) ? 1 : 0
                ink[y * band.w + x] = kind
                if kind != 0 { inked += 1 } else if p.high <= 110 { dark += 1 }
            }
        }
        let total = band.w * band.h
        if inked * 100 < total * 3 || inked * 100 > total * 35 || dark * 100 < (total - inked) * 80 { return nil }

        // Sütunları sözcüklere böl: aradaki boşluk bu genişliği aşınca yeni sözcük başlar.
        let gap = max(4, menuRound(Double(width) * 0.0075))
        var words: [(rect: PixelRect, tint: Double)] = []
        var start = -1
        var last = -1

        // Biten sözcüğün kutusunu ve renkli piksel payını ekler.
        func close() {
            if start < 0 { return }
            var top = Int.max
            var bottom = -1
            var count = 0
            var tintedCount = 0
            for y in 0..<band.h {
                for x in start...last {
                    let kind = ink[y * band.w + x]
                    if kind == 0 { continue }
                    count += 1
                    if kind == 2 { tintedCount += 1 }
                    top = min(top, y)
                    bottom = max(bottom, y)
                }
            }
            if count > 0 {
                words.append((PixelRect(x: band.x + start, y: band.y + top, w: last - start + 1, h: bottom - top + 1),
                              Double(tintedCount) / Double(count)))
            }
            start = -1
        }

        for x in 0..<band.w {
            var any = false
            var y = 0
            while y < band.h && !any {
                any = ink[y * band.w + x] != 0
                y += 1
            }
            if !any { continue }
            if start >= 0 && x - last > gap { close() }
            if start < 0 { start = x }
            last = x
        }
        close()

        if words.count < 4 || words.count > 10 { return nil }
        let tops = words.map(\.rect.y).sorted()
        let bottoms = words.map(\.rect.bottom).sorted()
        let midTop = tops[tops.count / 2]
        let midBottom = bottoms[bottoms.count / 2]
        let fhD = Double(fh)
        // Sözcükler aynı satırda ve sekme yazısı boyunda olmalı.
        if words.contains(where: { Double(abs($0.rect.y - midTop)) > fhD * 0.0038 || Double(abs($0.rect.bottom - midBottom)) > fhD * 0.0038 }) {
            return nil
        }
        if Double(midBottom - midTop) < fhD * 0.015 || Double(midBottom - midTop) > fhD * 0.027 { return nil }
        // İlk ve son "sözcük" sekme değiştirme düğmeleridir: küçük, eş genişlikte, çubuğu ortalar.
        let w = Double(width)
        let first = words[0].rect
        let lastWord = words[words.count - 1].rect
        if Double(first.w) < w * 0.009 || Double(first.w) > w * 0.021 || Double(abs(first.w - lastWord.w)) > w * 0.0045 { return nil }
        if abs(Double(first.x + lastWord.right) / 2.0 - w / 2.0) > w * 0.009 { return nil }
        // Tam bir sekme renkli (seçili); düğmeler renkli olamaz.
        let colored = words.firstIndex(where: { $0.tint >= 0.6 }) ?? -1
        if colored <= 0 || colored == words.count - 1 { return nil }
        if words.enumerated().contains(where: { $0.offset != colored && $0.element.tint > 0.3 }) { return nil }
        return MenuBar(words: words.map(\.rect), selected: colored)
    }

    /// Haritanın solundaki dikey simge şeridinde kaç simge var: 1080p'de 56 piksel arayla dizilmiş, aralarında ve
    /// sağlarında koyu boşluk olan beyaz simgeler. İlk uymayan simgede sayım durur.
    public static func mapIcons(_ frame: PixelImage) -> Int {
        let width = frame.width
        let height = frame.height
        if width < 640 || height < 360 { return 0 }
        let x = menuRound(Double(width * 56) / 1920.0)
        let halfW = max(5, menuRound(Double(width * 18) / 1920.0))
        let halfH = max(5, menuRound(Double(height * 18) / 1080.0))
        let gapHalf = max(1, menuRound(Double(height * 3) / 1080.0))
        let rightFrom = x + menuRound(Double(width * 28) / 1920.0)
        let rightTo = x + menuRound(Double(width * 33) / 1920.0)
        var count = 0
        for i in 0..<9 {
            let y = menuRound(Double(height * (142 + i * 56)) / 1080.0)
            // Simge yerinde biraz beyaz olmalı, ama tamamı beyaz değil.
            let whiteShare = share(frame, x - halfW, x + halfW, y - halfH, y + halfH, white)
            if whiteShare < 0.05 || whiteShare > 0.92 { break }
            let gapY = menuRound(Double(height * (142 + i * 56 + 28)) / 1080.0)
            if share(frame, x - halfW - 2, x + halfW + 2, gapY - gapHalf, gapY + gapHalf, { $0.high <= 95 }) < 0.85 ||
                share(frame, rightFrom, rightTo, y - halfH, y + halfH, { $0.high <= 95 }) < 0.85 {
                break
            }
            count += 1
        }
        return count
    }

    /// Harita ekranı açık: solda en az dört simgelik şerit var.
    public static func mapStrip(_ frame: PixelImage) -> Bool { mapIcons(frame) >= 4 }

    /// Alandaki (iki pikselde bir örneklenen) piksellerin kuralı sağlayan payı.
    private static func share(_ frame: PixelImage, _ x0: Int, _ x1: Int, _ y0: Int, _ y1: Int, _ rule: (Rgb) -> Bool) -> Double {
        var total = 0
        var hits = 0
        for y in stride(from: y0, through: y1, by: 2) {
            for x in stride(from: x0, through: x1, by: 2) {
                total += 1
                if rule(GtaPhoneVision.px(frame, x, y)) { hits += 1 }
            }
        }
        return total == 0 ? 0 : Double(hits) / Double(total)
    }

    /// Haritada solda sabit duran bilgi kartı (üst kenarı ekranın ~%10'unda).
    public static func fixedCard(_ frame: PixelImage) -> MenuBox? { cardAt(frame, fixedLeft, fixedRight, centred: false) }

    /// İmlecin üstündeki yerin bilgi kartı: ekranın sağ yarısında, dikeyde ortalanmış.
    public static func cursorCard(_ frame: PixelImage) -> MenuBox? { cardAt(frame, cursorLeft, cursorRight, centred: true) }

    /// Verilen kenarlar arasında koyu, düz zeminli kartı arar. Kartın içi (sol kenarın hemen sağı) ile dışı (hemen solu)
    /// satır satır karşılaştırılır: içi tek renkte ve dışından farklıysa kart oradadır. Üstteki renkli çizgi varsa üst
    /// kenarı o belirler; ortalanmış kartta görünmeyen kenar ortaya göre simetrik tamamlanır. Çizgisiz ve kısa kart
    /// tek satırlık etikettir; genişliği yazıya göre daraltılır.
    private static func cardAt(_ frame: PixelImage, _ leftAt: Double, _ rightAt: Double, centred: Bool) -> MenuBox? {
        let width = frame.width
        let height = frame.height
        if width < 640 || height < 360 { return nil }
        let w = Double(width)
        let h = Double(height)
        let left = menuRound(leftAt * w)
        let right = menuRound(rightAt * w)
        // Kartın sol kenarının hemen içi ve hemen dışı.
        let insideFrom = left + max(2, menuRound(Double(width * 3) / 1920.0))
        let insideTo = left + max(5, menuRound(Double(width * 14) / 1920.0))
        let outsideFrom = left - max(4, menuRound(Double(width * 10) / 1920.0))
        let outsideTo = left - max(2, menuRound(Double(width * 3) / 1920.0))
        let scanTop = menuRound(h * (centred ? 0.2 : 0.085))
        let scanBottom = menuRound(h * (centred ? 0.8 : 0.72))
        // Kartın kesin bulunduğu satırlar: ortalanmış kartta ekranın ortası, sabit kartta üst kısmı.
        let seedTop = menuRound(h * (centred ? 0.489 : 0.114))
        let seedBottom = menuRound(h * (centred ? 0.511 : 0.134))
        let rows = scanBottom - scanTop
        var inside = [Mean](repeating: (0, 0, 0), count: max(0, rows))
        var outside = [Mean](repeating: (0, 0, 0), count: max(0, rows))
        var flat = [Bool](repeating: false, count: max(0, rows))
        var seeds: [Int] = []
        if seedBottom - seedTop + 1 > 0 {
            for i in (seedTop - scanTop)..<(seedTop - scanTop + seedBottom - seedTop + 1) where i >= 0 && i < rows { seeds.append(i) }
        }
        if seeds.isEmpty { return nil }
        for i in seeds { (inside[i], flat[i]) = rowMean(frame, insideFrom, insideTo, scanTop + i) }
        let pad: Mean = (middle(seeds.map { inside[$0].r }), middle(seeds.map { inside[$0].g }), middle(seeds.map { inside[$0].b }))
        // Kart zemini koyu ve renksizdir.
        let brightest = max(pad.r, max(pad.g, pad.b))
        if brightest > 90 || brightest - min(pad.r, min(pad.g, pad.b)) > 45 { return nil }
        if seeds.filter({ flat[$0] && far(inside[$0], pad) <= 9 }).count * 10 < seeds.count * 8 { return nil }
        for i in 0..<rows {
            (inside[i], flat[i]) = rowMean(frame, insideFrom, insideTo, scanTop + i)
            outside[i] = rowMean(frame, outsideFrom, outsideTo, scanTop + i).mean
        }
        let reach = max(1, menuRound(Double(height * 2) / 1080.0))

        // Satırın rengi komşularıyla (±reach satır) ortalanır.
        func smooth(_ source: [Mean], _ i: Int) -> Mean {
            var r = 0.0, g = 0.0, b = 0.0
            var n = 0
            var j = max(0, i - reach)
            while j <= min(rows - 1, i + reach) {
                r += source[j].r
                g += source[j].g
                b += source[j].b
                j += 1
                n += 1
            }
            return (r / Double(n), g / Double(n), b / Double(n))
        }

        // Satır kart zemininde: düz ve (komşularıyla yumuşatılmış) rengi zemine yakın.
        func like(_ i: Int) -> Bool { i >= 0 && i < rows && flat[i] && far(smooth(inside, i), pad) <= 6.5 }

        if seeds.filter(like).count * 10 < seeds.count * 8 { return nil }

        // Zemin rengi sürdükçe yukarı ve aşağı genişlet; birkaç satırlık kesintiler atlanır.
        let step = max(1, menuRound(Double(height * 2) / 1080.0))
        var first = seeds[0]
        var end = seeds[seeds.count - 1]
        while true {
            let grow = (1...step).first(where: { like(first - $0) }) ?? 0
            if grow <= 0 { break }
            first -= grow
        }
        while true {
            let grow = (1...step).first(where: { like(end + $0) }) ?? 0
            if grow <= 0 { break }
            end += grow
        }
        var top = scanTop + first
        var bottom = scanTop + end + 1
        // Tarama alanının kenarına dayandıysa gerçek kenar görülmedi.
        var topOpen = first <= 2
        let bottomOpen = end >= rows - 3
        let accent = accentLine(frame, left, right, top)
        if let line = accent { (top, topOpen) = (line.y, false) }
        if centred {
            let mid = height / 2
            var above = mid - top
            var below = bottom - mid
            if above <= 0 || below <= 0 { return nil }
            if topOpen && bottomOpen {
                // İki kenar da görünmüyor: yazının kapladığı yerden ortaya göre simetrik kart çıkar.
                guard let text = textExtent(frame, left, right, mid, scanTop, scanBottom) else { return nil }
                above = max(mid - text.top, text.bottom - mid) + menuRound(Double(height * 22) / 1080.0)
                below = above
                (top, bottom) = (mid - above, mid + below)
            } else {
                // Kart ortaya göre simetriktir: güvenilmeyen yarı öbürüne eşitlenir.
                if bottomOpen || Double(below - above) > h * 0.009 {
                    below = above
                } else if topOpen || (accent == nil && Double(above - below) > h * 0.045) {
                    above = below
                }
                (top, bottom) = (mid - above, mid + below)
            }
        } else {
            if Double(top) < h * 0.092 || Double(top) > h * 0.113 { return nil }
            if bottomOpen {
                guard let text = textExtent(frame, left, right, seedTop, scanTop, scanBottom) else { return nil }
                bottom = text.bottom + menuRound(Double(height * 22) / 1080.0)
            }
        }
        if Double(bottom - top) < h * 0.05 || Double(bottom - top) > h * 0.62 { return nil }

        // Kartın içi dışından ayrışmalı; çizgisiz kartta satırların en az %35'i.
        var counted = 0
        var differs = 0
        for i in stride(from: max(0, top - scanTop + 5), to: min(rows, bottom - scanTop - 5), by: 1) {
            counted += 1
            if far(smooth(inside, i), smooth(outside, i)) >= 6 { differs += 1 }
        }
        if accent == nil && differs * 100 < counted * 35 { return nil }

        // Yazı kartın sol kenarından belli bir uzaklıkta başlar.
        let inkTop = top + (accent.map { $0.height + 3 } ?? 3)
        let inkBottom = bottom - 3
        var textLeft = -1
        var x = left + menuRound(Double(width * 8) / 1920.0)
        while x < right - menuRound(Double(width * 8) / 1920.0) && textLeft < 0 {
            var hits = 0
            var y = inkTop
            while y < inkBottom && hits < 3 {
                if ink(GtaPhoneVision.px(frame, x, y)) { hits += 1 }
                y += 1
            }
            if hits >= 3 { textLeft = x }
            x += 1
        }
        if textLeft < left + menuRound(Double(width * 15) / 1920.0) || textLeft > left + menuRound(Double(width * 29) / 1920.0) { return nil }
        let bg = Rgb(menuRound(pad.r), menuRound(pad.g), menuRound(pad.b))
        if accent == nil && Double(bottom - top) <= h * 0.082 {
            // Etiket: yazının bittiği yere kadar (büyük boşlukta durur).
            var textRight = textLeft
            let maxGap = max(5, menuRound(Double(width * 16) / 1920.0))
            var x = textLeft
            while x < min(width, left + menuRound(w * 0.4)) && x - textRight <= maxGap {
                for y in stride(from: inkTop, to: inkBottom, by: 1) where ink(GtaPhoneVision.px(frame, x, y)) {
                    textRight = x
                    break
                }
                x += 1
            }
            return MenuBox(rect: PixelRect(x: left, y: top, w: textRight + menuRound(w * textInset) - left, h: bottom - top),
                           line: nil, lineHeight: 0, bg: bg, label: true)
        }
        return MenuBox(rect: PixelRect(x: left, y: top, w: right - left, h: bottom - top), line: accent?.color,
                       lineHeight: accent?.height ?? 0, bg: bg, label: false)
    }

    /// Satırın [x0, x1] aralığındaki ortalama rengi ve parlaklığının düz (en çok 30 fark) olup olmadığı.
    private static func rowMean(_ frame: PixelImage, _ x0: Int, _ x1: Int, _ y: Int) -> (mean: Mean, flat: Bool) {
        var r = 0.0, g = 0.0, b = 0.0
        var lo = 255
        var hi = 0
        var n = 0
        var x = x0
        while x <= x1 {
            let p = GtaPhoneVision.px(frame, x, y)
            r += Double(p.r)
            g += Double(p.g)
            b += Double(p.b)
            let luma = (p.r * 3 + p.g * 6 + p.b) / 10
            lo = min(lo, luma)
            hi = max(hi, luma)
            x += 1
            n += 1
        }
        return ((r / Double(n), g / Double(n), b / Double(n)), hi - lo <= 30)
    }

    private static func middle(_ values: [Double]) -> Double {
        let sorted = values.sorted()
        return sorted[sorted.count / 2]
    }

    /// İki renk arasındaki en büyük kanal farkı.
    private static func far(_ a: Mean, _ b: Mean) -> Double {
        max(abs(a.r - b.r), max(abs(a.g - b.g), abs(a.b - b.b)))
    }

    /// Kartın üst kenarındaki renkli vurgu çizgisini aşağıdan yukarı arar: satırın çoğu aynı belirgin renkte olan,
    /// birkaç piksel kalınlığında bir şerit. Satırlar arasında renk çok değişirse (kenar yumuşatması dışında) çizgi
    /// orada biter. Döner: üst satır, kalınlık ve en parlak rengi.
    private static func accentLine(_ frame: PixelImage, _ left: Int, _ right: Int, _ top: Int) -> (y: Int, height: Int, color: Rgb)? {
        let reach = max(3, menuRound(Double(frame.height * 4) / 1080.0))
        let maxHeight = max(4, menuRound(Double(frame.height * 7) / 1080.0))
        var lineTop = -1
        var lineBottom = -1
        var colors: [Rgb] = []
        var y = min(frame.height - 1, top + reach)
        while y >= max(0, top - 4 * reach) {
            defer { y -= 1 }
            var row: [Rgb] = []
            for x in stride(from: left + 4, to: right - 4, by: 4) { row.append(GtaPhoneVision.px(frame, x, y)) }
            if row.isEmpty { return nil }
            let median = GtaPhoneVision.median(row)
            let coloured = median.high >= 100 && median.high - median.low >= 26 &&
                row.filter({ Rgb.distance($0, median) <= 40 }).count * 100 >= row.count * 85
            // İlk iki satır kenar yumuşatması yüzünden daha farklı olabilir.
            let jump: Int
            switch colors.count {
            case 0: jump = 255
            case 1: jump = median.high > colors[0].high ? 120 : 70
            default: jump = 45
            }
            if !coloured || (!colors.isEmpty && Rgb.distance(median, colors[colors.count - 1]) > jump) {
                // Çizgi bitti; henüz başlamadıysa kartın üst kenarından fazla uzaklaşmadan aramayı sürdür.
                if lineBottom >= 0 { break }
                if y < top - reach { return nil }
                continue
            }
            if lineBottom < 0 { lineBottom = y }
            lineTop = y
            colors.append(median)
            if lineBottom - lineTop + 1 > maxHeight { return nil }
        }
        if lineBottom < 0 || lineBottom - lineTop + 1 < 2 { return nil }
        // OrderByDescending(High).First(): en parlaklardan ilki.
        var best = colors[0]
        for c in colors.dropFirst() where c.high > best.high { best = c }
        return (lineTop, lineBottom - lineTop + 1, best)
    }

    /// `around` satırından yukarı ve aşağı yazı satırlarını izler (aralarındaki boşluk 1080p'de 44 pikseli geçene
    /// dek). Yazı tarama sınırına dayanırsa nil.
    private static func textExtent(_ frame: PixelImage, _ left: Int, _ right: Int, _ around: Int, _ limitTop: Int,
                                   _ limitBottom: Int) -> (top: Int, bottom: Int)? {
        let x0 = left + menuRound(Double(frame.width * 16) / 1920.0)
        let x1 = right - menuRound(Double(frame.width * 8) / 1920.0)
        let maxGap = menuRound(Double(frame.height * 44) / 1080.0)

        func row(_ y: Int) -> Bool {
            var hits = 0
            var x = x0
            while x < x1 && hits < 3 {
                if ink(GtaPhoneVision.px(frame, x, y)) { hits += 1 }
                x += 1
            }
            return hits >= 3
        }

        var top = Int.max
        var bottom = -1
        var lastInk = around
        var y = around
        while y >= limitTop && lastInk - y <= maxGap {
            if row(y) {
                top = y
                lastInk = y
                bottom = max(bottom, y + 1)
            }
            y -= 1
        }
        lastInk = around
        y = around
        while y < limitBottom && y - lastInk <= maxGap {
            if row(y) {
                bottom = y + 1
                lastInk = y
                top = min(top, y)
            }
            y += 1
        }
        if bottom <= 0 || top <= limitTop + 2 || bottom >= limitBottom - 2 { return nil }
        return (top, bottom)
    }

    /// Kutunun yazı dışında kalan piksellerinin (ikide bir örneklenmiş) ortanca rengi.
    static func background(_ frame: PixelImage, _ box: PixelRect, _ text: PixelRect) -> Rgb {
        var samples: [Rgb] = []
        for y in stride(from: box.y, to: box.bottom, by: 2) {
            for x in stride(from: box.x, to: box.right, by: 2)
            where x < text.x - 1 || x > text.right + 1 || y < text.y - 1 || y > text.bottom + 1 {
                samples.append(GtaPhoneVision.px(frame, x, y))
            }
        }
        return GtaPhoneVision.median(samples)
    }
}
