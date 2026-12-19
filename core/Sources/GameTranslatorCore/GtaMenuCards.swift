// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Menü kartındaki bir satır: yazısı, büyük harfle mi, solundaki simge ve sağa yaslı değeri (fiyat, sayı)
/// (Windows: GtaMenuCards.cs MenuCardRow).
public struct MenuCardRow: Hashable, Sendable {
    public var text: String
    public var caps: Bool
    public var icon: PixelRect?
    public var value: String
    public var valueRect: PixelRect?
    public var valueColor: Rgb?

    public init(text: String, caps: Bool, icon: PixelRect? = nil, value: String = "", valueRect: PixelRect? = nil, valueColor: Rgb? = nil) {
        self.text = text
        self.caps = caps
        self.icon = icon
        self.value = value
        self.valueRect = valueRect
        self.valueColor = valueColor
    }
}

/// Kartın altında duran düğme ipucu (büyük harfli eylem) ve yeri (Windows: MenuPrompt).
public struct MenuPrompt: Hashable, Sendable {
    public var text: String
    public var rect: PixelRect

    public init(text: String, rect: PixelRect) {
        self.text = text
        self.rect = rect
    }
}

/// Okunmuş menü kartı: çerçeve, üstteki renkli çizgi ve kalınlığı, başlık resmi, başlığın üstündeki küçük satır
/// (`head`), büyük harfli başlık ve satırlar. `label`: tek satırlık etiket (Windows: MenuCard).
public struct MenuCard: Hashable, Sendable {
    public var rect: PixelRect
    public var border: Rgb?
    public var borderHeight: Int
    public var picture: PixelRect?
    public var head: String
    public var title: String
    public var rows: [MenuCardRow]
    public var label: Bool
    /// Kartın zemin rengi; çeviri bu renkle boyanır.
    public var bg = Rgb(30, 30, 40)
    public var prompts: [MenuPrompt] = []
    /// Kartın (ve altındaki ipuçlarının) bittiği satır; kurulurken çerçevenin alt kenarıdır.
    public var below: Int

    public init(rect: PixelRect, border: Rgb?, borderHeight: Int, picture: PixelRect?, head: String, title: String,
                rows: [MenuCardRow], label: Bool) {
        self.rect = rect
        self.border = border
        self.borderHeight = borderHeight
        self.picture = picture
        self.head = head
        self.title = title
        self.rows = rows
        self.label = label
        self.below = rect.bottom
    }
}

/// GTA 6 menü kartlarının okunması (`GtaMenuVision` kartın yerini bulduktan sonra): kart yazı bantlarına bölünür,
/// resim / simge / sağdaki değer ayrılır, kart siyah-üstü-beyaza çevrilip yazı tanımaya verilir ve satırlar başlık,
/// satır ve değer olarak toplanır (Windows: GtaMenuCards.cs).
public enum GtaMenuCards {
    /// Kartta yatay bir yazı bandı: üst-alt satırı ve içindeki sözcük kutuları.
    struct InkBand: Hashable {
        var top: Int
        var bottom: Int
        var words: [PixelRect]
        var mid: Int { (top + bottom) / 2 }
    }

    /// Bir bandın parçaları: yazı sözcükleri, sağdaki değer, soldaki resim ya da simge ve okunan yazı.
    private final class Part {
        var band: InkBand
        var text: [PixelRect]
        var value: [PixelRect] = []
        var picture: PixelRect?
        var icon: PixelRect?
        /// Yazı simgeye yer bırakacak kadar içeriden başlıyor.
        var indented = false
        var read = ""
        var caps = false

        init(_ band: InkBand, _ text: [PixelRect]) {
            self.band = band
            self.text = text
        }

        /// Sözcük yüksekliklerinin ortancası (başlık satırını ayırmak için).
        var cap: Int { text.isEmpty ? 0 : text.map(\.h).sorted()[text.count / 2] }
    }

    /// 1920 genişliğindeki karede verilen piksel ölçüsünü bu kareye ölçekler.
    private static func scale(_ frame: PixelImage, _ pixels1920: Double) -> Int {
        menuRound(Double(frame.width) * pixels1920 / 1920)
    }

    /// Alandaki yazı bantlarını bulur: yazı pikseli olan satırlar birleşir (küçük boşluklar atlanır), her bant da
    /// sütun boşluklarından sözcüklere bölünür. Çok ince bantlar (çizgi, gürültü) atılır.
    static func bands(_ frame: PixelImage, _ x0: Int, _ x1: Int, _ y0: Int, _ y1: Int) -> [InkBand] {
        let w = max(0, x1 - x0)
        let h = max(0, y1 - y0)
        var ink = [Bool](repeating: false, count: w * h)
        var perRow = [Int](repeating: 0, count: h)
        for y in 0..<h {
            for x in 0..<w where GtaMenuVision.ink(GtaPhoneVision.px(frame, x0 + x, y0 + y)) {
                ink[y * w + x] = true
                perRow[y] += 1
            }
        }
        let rowGap = max(2, menuRound(Double(frame.height * 4) / 1080.0))
        let minHeight = max(4, menuRound(Double(frame.height * 8) / 1080.0))
        let wordGap = max(3, scale(frame, 6.5))
        var result: [InkBand] = []
        var start = -1
        var last = -1

        func close() {
            if start < 0 { return }
            if last - start + 1 >= minHeight {
                var words: [PixelRect] = []
                var from = -1
                var to = -1

                // Biten sözcüğün kutusunu ekler.
                func word() {
                    if from < 0 { return }
                    var top = Int.max
                    var bottom = -1
                    for y in start...last {
                        for x in from...to where ink[y * w + x] {
                            top = min(top, y)
                            bottom = max(bottom, y)
                        }
                    }
                    words.append(PixelRect(x: x0 + from, y: y0 + top, w: to - from + 1, h: bottom - top + 1))
                    from = -1
                }

                for x in 0..<w {
                    var any = false
                    var y = start
                    while y <= last && !any {
                        any = ink[y * w + x]
                        y += 1
                    }
                    if !any { continue }
                    if from >= 0 && x - to > wordGap { word() }
                    if from < 0 { from = x }
                    to = x
                }
                word()
                if !words.isEmpty { result.append(InkBand(top: y0 + start, bottom: y0 + last + 1, words: words)) }
            }
            start = -1
        }

        for y in 0..<h {
            if perRow[y] < 2 { continue }
            if start >= 0 && y - last > rowGap { close() }
            if start < 0 { start = y }
            last = y
        }
        close()
        return result
    }

    /// Kartı okur. Resim, simge ve değerler zemin rengiyle boyanıp kart tek seferde yazı tanımaya verilir; satırlar
    /// bantlara dağıtılır. Kartın başındaki büyük harfli ve iri satırlar başlıktır (üstlerindeki küçük büyük harfli
    /// satır başlık üstüdür); büyük harfsiz ve değersiz art arda satırlar tek paragrafa birleşir. Okunacak yazı yoksa nil.
    public static func read(_ frame: PixelImage, reader: GtaPhoneReader, box: MenuBox) -> MenuCard? {
        let height = frame.height
        let textLeft = box.rect.x + menuRound(Double(frame.width) * GtaMenuVision.textInset)
        let top = box.rect.y + (box.line == nil ? 3 : box.lineHeight + 2)
        let bottom = box.rect.bottom - 2
        let right = box.rect.right - max(2, scale(frame, 4))
        var parts = bands(frame, textLeft - max(2, scale(frame, 5)), right, top, bottom).map { split(frame, $0, textLeft, box) }
        if parts.isEmpty { return nil }

        let card = frame.crop(box.rect.x, box.rect.y, box.rect.w, box.rect.h)
        for part in parts {
            if let picture = part.picture { paint(card, grow(picture, 3).moved(-box.rect.x, -box.rect.y), box.bg) }
            if part.indented && !part.text.isEmpty {
                // Simge yazı tanımayı şaşırtmasın diye satırın solu silinir.
                let from = textLeft - scale(frame, 6)
                paint(card, PixelRect(x: from, y: part.band.mid - scale(frame, 20), w: part.text[0].x - scale(frame, 4) - from, h: scale(frame, 40))
                    .moved(-box.rect.x, -box.rect.y), box.bg)
            }
            if !part.value.isEmpty {
                // Değer ayrıca okunur; kart okunurken değerden kartın sağ kenarına kadar zeminle boyanır.
                var value = grow(union(part.value), 5)
                value.w = box.rect.right - value.x
                paint(card, value.moved(-box.rect.x, -box.rect.y), GtaPhoneVision.px(frame, value.x - 6, part.band.top - 5))
            }
        }
        blackOnWhite(card, box.bg)
        let lines = reader.readLines(card, area: PixelRect(x: 0, y: 0, w: card.width, h: card.height)).map {
            PhoneOcrLine($0.text, rect: $0.rect.moved(box.rect.x, box.rect.y))
        }
        let slack = max(2, menuRound(Double(height * 5) / 1080.0))
        for part in parts {
            let own = lines.filter { $0.rect.midY >= part.band.top - slack && $0.rect.midY < part.band.bottom + slack }.stableSorted(by: { $0.rect.x })
            part.read = tidy(own.map(\.text).joined(separator: " "))
            // Kart bütün okunurken kaçan satır tek başına yeniden okunur.
            if part.read.isEmpty && !part.text.isEmpty {
                part.read = tidy(readArea(frame, reader, grow(union(part.text), max(6, scale(frame, 10))), box.bg))
            }
            part.caps = isCaps(part.read)
        }
        parts = parts.filter { !$0.read.isEmpty || !$0.value.isEmpty }
        if parts.isEmpty { return nil }

        if box.label {
            let text = parts.map(\.read).filter { !$0.isEmpty }.joined(separator: " ")
            if MenuText.letterCount(text) < 2 { return nil }
            var card = MenuCard(rect: box.rect, border: nil, borderHeight: 0, picture: nil, head: "", title: "",
                                rows: [MenuCardRow(text: text, caps: false)], label: true)
            card.bg = box.bg
            return card
        }

        // Başlık harfleri 1080p'de 21,5 pikselden iridir.
        let titleHeight = Double(height) * 21.5 / 1080
        var i = 0
        var head = ""
        var title = ""
        var titlePicture: PixelRect?
        if parts.count > 1, parts[0].caps, parts[0].value.isEmpty, parts[0].picture == nil, Double(parts[0].cap) < titleHeight,
           parts[1].caps, Double(parts[1].cap) >= titleHeight {
            head = parts[0].read
            i = 1
        }
        while i < parts.count, parts[i].caps, parts[i].value.isEmpty, Double(parts[i].cap) >= titleHeight {
            title = (title + " " + parts[i].read).netTrim()
            if titlePicture == nil { titlePicture = parts[i].picture }
            i += 1
        }
        var rows: [MenuCardRow] = []
        var previous: Part?
        while i < parts.count {
            let part = parts[i]
            let plain = !part.caps && part.value.isEmpty && !part.read.isEmpty
            // Bir önceki düz satırın devamı (aynı girintide, simgesiz): paragrafa eklenir.
            var continues = false
            if plain, let previous, let lastRow = rows.last, !lastRow.caps, lastRow.valueRect == nil, part.icon == nil {
                continues = part.indented == previous.indented
            }
            if continues {
                rows[rows.count - 1].text = rows[rows.count - 1].text + " " + part.read
            } else {
                let (value, valueRect, valueColor) = readValue(frame, reader, part, box.bg)
                rows.append(MenuCardRow(text: part.read, caps: part.caps, icon: part.icon, value: value, valueRect: valueRect, valueColor: valueColor))
            }
            previous = plain ? part : nil
            i += 1
        }
        if title.isEmpty && !rows.contains(where: { MenuText.letterCount($0.text) >= 3 }) { return nil }
        var result = MenuCard(rect: box.rect, border: box.line, borderHeight: box.lineHeight, picture: titlePicture, head: head,
                              title: title, rows: rows, label: false)
        result.bg = box.bg
        return result
    }

    /// Kartın altında ipucu olabilir mi: kart ekranın üst yarısında kalıyorsa.
    static func hasPrompts(_ frame: PixelImage, _ card: PixelRect) -> Bool {
        Double(card.y + card.bottom) / 2.0 < Double(frame.height) / 2.0 - Double(frame.height * 5) / 1080.0
    }

    /// Kartın hemen altındaki düğme ipuçlarını okur: zeminden bağımsız olsun diye yalnız koyu kenarlı beyaz yazı
    /// bırakılır (`whiteOnAnything`); her satırdan baştaki ve sondaki büyük harfli olmayan parçalar atılır.
    static func readPrompts(_ frame: PixelImage, reader: GtaPhoneReader, box: MenuBox) -> [MenuPrompt] {
        let height = frame.height
        let x = box.rect.x + scale(frame, 12)
        let area = PixelRect(x: x, y: box.rect.bottom + menuRound(Double(height * 8) / 1080.0), w: scale(frame, 420),
                             h: menuRound(Double(height * 96) / 1080.0))
        let image = frame.crop(area.x, area.y, area.w, area.h)
        if Double(image.height) < Double(height * 40) / 1080.0 || !whiteOnAnything(image, height) { return [] }

        func word(_ t: String) -> Bool { MenuText.letterCount(t) >= 3 && isCaps(t) }

        var prompts: [MenuPrompt] = []
        for line in GtaPhoneReader.visualLines(reader.readLines(image, area: PixelRect(x: 0, y: 0, w: image.width, h: image.height))) {
            var words = line.text.spaceWords
            while let first = words.first, !word(first) { words.removeFirst() }
            while let last = words.last, !word(last) { words.removeLast() }
            let text = tidy(words.joined(separator: " "))
            // İpucu yazısı 1080p'de 12–44 piksel boyunda ve kartın sol kenarına yakın başlar.
            if MenuText.length(text) < 3 || !isCaps(text) || Double(line.rect.h) < Double(height * 12) / 1080.0 ||
                Double(line.rect.h) > Double(height * 44) / 1080.0 || line.rect.x > scale(frame, 70) {
                continue
            }
            prompts.append(MenuPrompt(text: text, rect: PixelRect(x: x, y: area.y + line.rect.y, w: max(line.rect.right, scale(frame, 60)), h: line.rect.h)))
        }
        return prompts
    }

    /// Resmi yerinde siyah-üstü-beyaza çevirir: en açık piksellere göre bir beyaz eşiği seçilir ve yalnız yakınında koyu
    /// piksel olan (yani koyu kenarlı) beyaz pikseller siyah yazı olarak kalır. Döner: yazı payı makul mü (%1–%30).
    private static func whiteOnAnything(_ image: PixelImage, _ frameHeight: Int) -> Bool {
        let width = image.width
        let height = image.height
        var histogram = [Int](repeating: 0, count: 256)
        for y in 0..<height {
            for x in 0..<width { histogram[GtaPhoneVision.px(image, x, y).low] += 1 }
        }
        // Piksellerin en açık %0,4'ünün başladığı düzey.
        var level = 255
        var seen = 0
        while level > 120 {
            seen += histogram[level]
            if seen * 250 >= width * height { break }
            level -= 1
        }
        let white = max(140, level * 84 / 100)
        let reach = max(2, menuRound(Double(frameHeight * 4) / 1080.0))
        var text = [Bool](repeating: false, count: width * height)
        var count = 0
        for y in 0..<height {
            for x in 0..<width {
                let p = GtaPhoneVision.px(image, x, y)
                if p.low < white || p.high - p.low > 45 { continue }
                var outlined = false
                var d = 1
                while d <= reach && !outlined {
                    outlined = (x >= d && GtaPhoneVision.px(image, x - d, y).high < 70) ||
                        (x + d < width && GtaPhoneVision.px(image, x + d, y).high < 70) ||
                        (y >= d && GtaPhoneVision.px(image, x, y - d).high < 70) ||
                        (y + d < height && GtaPhoneVision.px(image, x, y + d).high < 70)
                    d += 1
                }
                text[y * width + x] = outlined
                if outlined { count += 1 }
            }
        }
        for i in 0..<(width * height) {
            let shade = text[i] ? 0 : 255
            image.pixels[i] = PixelImage.opaque(shade, shade, shade)
        }
        return count * 100 > width * height && count * 100 < width * height * 30
    }

    /// Bandı parçalarına ayırır: solda kare resim (yazı 1080p'de ~50–63 piksel içeriden başlıyorsa ve kare dolu ise),
    /// yoksa küçük simge (yazı ~36–62 piksel içeride), ve sağ kenara dayanan, aradaki en geniş boşluktan sonraki değer.
    private static func split(_ frame: PixelImage, _ band: InkBand, _ textLeft: Int, _ box: MenuBox) -> Part {
        let words = band.words.stableSorted(by: { $0.x })
        let part = Part(band, words)
        let size = scale(frame, 48)
        let afterPicture = words.filter { $0.right - textLeft > scale(frame, 51) }
        if let firstAfter = afterPicture.first, firstAfter.x - textLeft >= scale(frame, 50), firstAfter.x - textLeft <= scale(frame, 63) {
            let mid = firstAfter.y + firstAfter.h / 2
            let square = PixelRect(x: textLeft - max(1, scale(frame, 1)), y: mid - size / 2, w: size, h: size)
            if filled(frame, square, box.bg) >= 0.5 {
                part.picture = square
                part.text = afterPicture
            }
        }
        if part.picture == nil {
            var lead: [PixelRect] = []
            for w in words {
                if w.right - textLeft <= scale(frame, 33) { lead.append(w) } else { break }
            }
            let rest = Array(words.dropFirst(lead.count))
            // Soldaki parça yazıya çok yakınsa simge değil yazının kendisidir (iri tek harf hariç).
            if let restFirst = rest.first, restFirst.x - textLeft >= scale(frame, 36), restFirst.x - textLeft <= scale(frame, 62),
               lead.isEmpty || restFirst.x - lead[lead.count - 1].right >= scale(frame, 13) ||
               (lead.count == 1 && Double(lead[0].h) >= Double(frame.height) * 25.5 / 1080 && restFirst.x - lead[0].right >= scale(frame, 10)) {
                part.indented = true
                part.text = rest
                part.icon = iconBox(frame, textLeft, restFirst, box)
            }
        }
        var widest = -1
        if part.text.count > 1 {
            for i in 1..<part.text.count {
                if widest < 0 || part.text[i].x - part.text[i - 1].right > part.text[widest].x - part.text[widest - 1].right { widest = i }
            }
        }
        if widest > 0 && part.text[widest].x - part.text[widest - 1].right >= scale(frame, 50) &&
            box.rect.right - part.text[part.text.count - 1].right <= scale(frame, 64) {
            part.value = Array(part.text[widest...])
            part.text = Array(part.text[..<widest])
        }
        return part
    }

    /// Alanın (ikide bir örneklenmiş) zeminden belirgin farklı piksel payı.
    private static func filled(_ frame: PixelImage, _ r: PixelRect, _ bg: Rgb) -> Double {
        var total = 0
        var hits = 0
        for y in stride(from: r.y, to: r.bottom, by: 2) {
            for x in stride(from: r.x, to: r.right, by: 2) {
                total += 1
                if Rgb.distance(GtaPhoneVision.px(frame, x, y), bg) >= 18 { hits += 1 }
            }
        }
        return total == 0 ? 0 : Double(hits) / Double(total)
    }

    /// Yazının solundaki simgenin kutusu: zeminden farklı piksellerin sınırı; çok küçükse nil.
    private static func iconBox(_ frame: PixelImage, _ textLeft: Int, _ text: PixelRect, _ box: MenuBox) -> PixelRect? {
        let x0 = textLeft - scale(frame, 3)
        let x1 = text.x - scale(frame, 6)
        let mid = text.y + min(text.h, scale(frame, 20)) / 2
        let reach = scale(frame, 18)
        var left = Int.max
        var top = Int.max
        var right = -1
        var bottom = -1
        var y = max(box.rect.y, mid - reach)
        while y <= min(box.rect.bottom - 1, mid + reach) {
            var x = x0
            while x <= x1 {
                if Rgb.distance(GtaPhoneVision.px(frame, x, y), box.bg) >= 24 {
                    left = min(left, x)
                    top = min(top, y)
                    right = max(right, x)
                    bottom = max(bottom, y)
                }
                x += 1
            }
            y += 1
        }
        if right < 0 || right - left + 1 < scale(frame, 8) || bottom - top + 1 < scale(frame, 8) { return nil }
        return grow(PixelRect(x: left, y: top, w: right - left + 1, h: bottom - top + 1), 1)
    }

    /// Satırın sağdaki değerini okur: satır bütün okunur ve değerin hizasından sonraki yazı alınır (bulunamazsa
    /// satırın kendi sözcükleri atlanır); olmazsa değer tek başına okunur. Rengi parlak piksellerin üst üçte birinden.
    private static func readValue(_ frame: PixelImage, _ reader: GtaPhoneReader, _ part: Part, _ bg: Rgb) -> (String, PixelRect?, Rgb?) {
        if part.value.isEmpty { return ("", nil, nil) }
        let value = union(part.value)
        var text = ""
        if !part.text.isEmpty {
            let area = grow(PixelRect.union(union(part.text), value), max(6, scale(frame, 10)))
            let from = value.x - area.x - scale(frame, 24)
            let lines = readAreaLines(frame, reader, area, bg)
            let right = lines.filter { $0.rect.x >= from }
            if !right.isEmpty {
                text = valueText(right.map(\.text).joined(separator: " "))
            } else {
                let all = lines.map(\.text).joined(separator: " ").spaceWords
                text = valueText(all.dropFirst(part.read.spaceWords.count).joined(separator: " "))
            }
        }
        if text.isEmpty { text = valueText(readArea(frame, reader, grow(value, max(6, scale(frame, 9))), bg)) }
        var bright: [Rgb] = []
        for y in value.y..<max(value.y, value.bottom) {
            for x in value.x..<max(value.x, value.right) {
                let p = GtaPhoneVision.px(frame, x, y)
                if p.high >= 110 { bright.append(p) }
            }
        }
        if bright.isEmpty { return (text, value, nil) }
        // OrderByDescending(High) kararlıdır: eşit parlaklıktakiler ilk sıralarını korur.
        let ordered = bright.stableSorted(by: { -$0.high })
        return (text, value, GtaPhoneVision.median(Array(ordered.prefix(max(1, bright.count / 3)))))
    }

    /// Okunan değerden yalnız değer sayılacak parçaları bırakır: rakam, ayraç ya da büyük harfli sözcük.
    /// Harfsiz sonuçta para birimi ya da ayraç yoksa boş döner.
    static func valueText(_ read: String) -> String {
        func dash(_ t: String) -> Bool { t == "/" || t == "-" || t == "–" || t == "—" }

        var tokens = tidy(read).spaceWords.filter {
            MenuText.hasAsciiDigit($0) || dash($0) || (MenuText.letterCount($0) >= 3 && isCaps($0))
        }
        while let last = tokens.last, dash(last) { tokens.removeLast() }
        while let first = tokens.first, dash(first) { tokens.removeFirst() }
        let text = tokens.joined(separator: " ")
        if MenuText.letterCount(text) < 3 && (!MenuText.hasAsciiDigit(text) || !text.unicodeScalars.contains(where: { "$€£/%-–+:".unicodeScalars.contains($0) })) {
            return ""
        }
        return text
    }

    /// Alanı siyah-üstü-beyaza çevirip okur; satırlar soldan sağa.
    private static func readAreaLines(_ frame: PixelImage, _ reader: GtaPhoneReader, _ area: PixelRect, _ bg: Rgb) -> [PhoneOcrLine] {
        let image = frame.crop(area.x, area.y, area.w, area.h)
        blackOnWhite(image, bg)
        return reader.readLines(image, area: PixelRect(x: 0, y: 0, w: image.width, h: image.height)).stableSorted(by: { $0.rect.x })
    }

    private static func readArea(_ frame: PixelImage, _ reader: GtaPhoneReader, _ area: PixelRect, _ bg: Rgb) -> String {
        readAreaLines(frame, reader, area, bg).map(\.text).joined(separator: " ")
    }

    /// Resmi yerinde koyu zeminli açık yazıdan beyaz zeminli siyah yazıya çevirir: parlaklık, zeminin biraz üstü ile
    /// en açık piksellerin düzeyi arasında yeniden ölçeklenir ve tersine çevrilir.
    private static func blackOnWhite(_ image: PixelImage, _ bg: Rgb) {
        var histogram = [Int](repeating: 0, count: 256)
        for p in image.pixels.prefix(image.width * image.height) {
            histogram[Int(max((p >> 16) & 0xFF, max((p >> 8) & 0xFF, p & 0xFF)))] += 1
        }
        // Piksellerin en açık %0,5'inin başladığı düzey.
        var level = 255
        var seen = 0
        let total = image.width * image.height
        while level > 140 {
            seen += histogram[level]
            if seen * 200 >= total { break }
            level -= 1
        }
        let black = max(bg.high + 25, min(105, level / 2))
        let range = max(30, level - black)
        for i in 0..<total {
            let p = image.pixels[i]
            let bright = Int(max((p >> 16) & 0xFF, max((p >> 8) & 0xFF, p & 0xFF)))
            let shade = 255 - min(max((bright - black) * 255 / range, 0), 255)
            image.pixels[i] = PixelImage.opaque(shade, shade, shade)
        }
    }

    /// Harflerin en az %90'ı büyük (en az iki harf).
    static func isCaps(_ text: String) -> Bool {
        let letters = MenuText.letterCount(text)
        return letters >= 2 && MenuText.upperCount(text) * 10 >= letters * 9
    }

    /// Baştaki ve sondaki harf ya da rakam içermeyen kırıntıları atar ("&", "$" gibi anlamlılar kalır).
    static func tidy(_ text: String) -> String {
        func junk(_ token: String) -> Bool {
            !token.unicodeScalars.contains(where: MenuText.isLetterOrDigit) && !["&", "/", "-", "–", "+", "$"].contains(token)
        }
        var tokens = text.spaceWords
        while let first = tokens.first, junk(first) { tokens.removeFirst() }
        while let last = tokens.last, junk(last) { tokens.removeLast() }
        return tokens.joined(separator: " ")
    }

    private static func grow(_ r: PixelRect, _ by: Int) -> PixelRect { PixelRect(x: r.x - by, y: r.y - by, w: r.w + 2 * by, h: r.h + 2 * by) }

    private static func union(_ rects: [PixelRect]) -> PixelRect { rects.dropFirst().reduce(rects[0], PixelRect.union) }

    /// Alanı (karenin içinde kalan kısmını) verilen renkle boyar; saydamlık değişmez.
    private static func paint(_ image: PixelImage, _ r: PixelRect, _ color: Rgb) {
        let rgb = PixelImage.opaque(color.r, color.g, color.b) & 0x00FF_FFFF
        var y = max(0, r.y)
        while y < min(image.height, r.bottom) {
            var x = max(0, r.x)
            while x < min(image.width, r.right) {
                let i = y * image.width + x
                image.pixels[i] = (image.pixels[i] & 0xFF00_0000) | rgb
                x += 1
            }
            y += 1
        }
    }
}

/// Menü yazılarında C#'ın karakter (UTF-16 birimi) sayımlarının karşılığı: Swift'te Unicode skalerleri üzerinden.
enum MenuText {
    private static func category(_ s: Unicode.Scalar) -> Unicode.GeneralCategory { s.properties.generalCategory }

    /// C# char.IsLetter.
    static func isLetter(_ s: Unicode.Scalar) -> Bool {
        switch category(s) {
        case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter: return true
        default: return false
        }
    }

    /// C# char.IsUpper.
    static func isUpper(_ s: Unicode.Scalar) -> Bool { category(s) == .uppercaseLetter }

    /// C# char.IsLetterOrDigit.
    static func isLetterOrDigit(_ s: Unicode.Scalar) -> Bool { isLetter(s) || category(s) == .decimalNumber }

    static func letterCount(_ text: String) -> Int { text.unicodeScalars.filter(isLetter).count }

    static func upperCount(_ text: String) -> Int { text.unicodeScalars.filter(isUpper).count }

    /// C# string.Length (BMP dışı karakterler hariç).
    static func length(_ text: String) -> Int { text.unicodeScalars.count }

    /// C# Any(char.IsAsciiDigit).
    static func hasAsciiDigit(_ text: String) -> Bool { text.unicodeScalars.contains { $0.value >= 48 && $0.value <= 57 } }

    /// C# ToUpperInvariant (basit eşleme: tek karaktere dönüşmeyen büyütme, "ß" gibi, olduğu gibi kalır).
    static func upperInvariant(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for s in text.unicodeScalars { out.append(upper(s)) }
        return String(out)
    }

    /// C# ToLowerInvariant (basit eşleme; "İ" → "i").
    static func lowerInvariant(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for s in text.unicodeScalars { out.append(lower(s)) }
        return String(out)
    }

    /// Kültüre göre büyütme: Türkçe ve Azericede "i" → "İ", gerisi değişmez kurala göre.
    static func upper(_ text: String, turkish: Bool) -> String {
        guard turkish else { return upperInvariant(text) }
        var out = String.UnicodeScalarView()
        for s in text.unicodeScalars { out.append(s == "i" ? "İ" : upper(s)) }
        return String(out)
    }

    static func upper(_ s: Unicode.Scalar) -> Unicode.Scalar {
        let mapped = s.properties.uppercaseMapping.unicodeScalars
        return mapped.count == 1 ? mapped.first! : s
    }

    static func lower(_ s: Unicode.Scalar) -> Unicode.Scalar {
        if s == "\u{0130}" { return "i" }
        let mapped = s.properties.lowercaseMapping.unicodeScalars
        return mapped.count == 1 ? mapped.first! : s
    }
}
