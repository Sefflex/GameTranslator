// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GTA 6'da telefon kapalıyken sağ altta beliren mesaj bildirimi balonunu pikselden bulur (Windows:
/// MessageNotification.cs). Arama karenin sağ alt dörtte birinde yapılır (soldan %70, üstten %50 sonrası); kare 1080p'de
/// ~4 piksellik adımlarla örneklenir. Açık (gri/beyaz ya da hafif mavi) ve birbirine renkçe yakın örneklerin bağlı
/// kümeleri aranır; balon sayılması için küme ekranın sağ kenarına yakın bitmeli, boyu sınırlar içinde olmalı, kutusunun
/// en az %70'i dolu olmalı, içinde yazı kadar koyu piksel bulunmalı (%1–25) ve çevresi açık olmamalı (açık bir duvar ya da
/// gökyüzü balon değildir).
///
/// Kutular `TextBox` olarak (karenin kenarlarına oranla) döner; Windows'taki `CropRegion(Top, Bottom, Left, Right)`
/// ile aynı değerler.
public enum MessageNotification {
    /// Arama alanının solu (kare genişliğine oran).
    public static let searchLeft = 0.7

    /// Arama alanının üstü (kare yüksekliğine oran).
    public static let searchTop = 0.5

    /// Balon genişliği sınırları (kare genişliğine oran).
    public static let minWidth = 0.09
    public static let maxWidth = 0.26

    /// Balon yüksekliği sınırları (kare yüksekliğine oran).
    public static let minHeight = 0.05
    public static let maxHeight = 0.28

    /// Balonun sağ kenarı en az buraya ulaşmalı: bildirim ekranın sağ kenarına yaslıdır.
    public static let minRight = 0.95

    /// Aynı kümeye giren komşu örneklerin kanal başına en büyük renk farkı (Windows'ta da denemeler için değiştirilebilir).
    static var similar = 18

    /// Balon zemini rengi: açık gri (en koyu kanal ≥ 140, doygunluk ≤ 25), çok açık ve hafif renkli (≥ 195, ≤ 60) ya da
    /// hafif mavi (≥ 115, mavi en parlak kanal ve maviden kırmızı farkı 10–30).
    public static func isBubbleLight(_ r: Int, _ g: Int, _ b: Int) -> Bool {
        let low = min(r, min(g, b))
        let high = max(r, max(g, b))
        return (low >= 140 && high - low <= 25) || (low >= 195 && high - low <= 60) || (low >= 115 && b == high && (10...30).contains(b - r))
    }

    /// Bildirim balonunun karedeki yeri ya da yoksa nil; birden çok aday varsa en büyüğü.
    public static func find(_ frame: PixelImage) -> TextBox? {
        let frameWidth = frame.width, frameHeight = frame.height
        if frameWidth < 64 || frameHeight < 36 { return nil }
        let step = max(1, frameWidth / 480)
        let x0 = Int(Double(frameWidth) * searchLeft)
        let y0 = Int(Double(frameHeight) * searchTop)
        let columns = (frameWidth - x0) / step
        let rows = (frameHeight - y0) / step
        if columns < 4 || rows < 4 { return nil }
        let total = columns * rows
        var light = [Bool](repeating: false, count: total)
        var dark = [Bool](repeating: false, count: total)
        var color = [Int](repeating: 0, count: total)
        frame.pixels.withUnsafeBufferPointer { pixels in
            for row in 0..<rows {
                for column in 0..<columns {
                    let p = pixels[(y0 + row * step) * frameWidth + x0 + column * step]
                    let r = Int((p >> 16) & 0xFF), g = Int((p >> 8) & 0xFF), b = Int(p & 0xFF)
                    let at = row * columns + column
                    light[at] = isBubbleLight(r, g, b)
                    color[at] = (r << 16) | (g << 8) | b
                    dark[at] = (r * 3 + g * 6 + b) / 10 < 90
                }
            }
        }

        var best: TextBox?
        var bestArea = 0
        var visited = [Bool](repeating: false, count: total)
        var queue = [Int]()
        queue.reserveCapacity(total)
        for start in 0..<total {
            if !light[start] || visited[start] { continue }
            var left = columns, right = -1, top = rows, bottom = -1, count = 0
            visited[start] = true
            queue.removeAll(keepingCapacity: true)
            queue.append(start)
            var head = 0
            while head < queue.count {
                let i = queue[head]
                head += 1
                let r = i / columns
                let c = i % columns
                count += 1
                left = min(left, c)
                right = max(right, c)
                top = min(top, r)
                bottom = max(bottom, r)
                for next in [i - 1, i + 1, i - columns, i + columns] {
                    // Satır sonundan bir sonraki satırın başına geçilmez.
                    if next >= 0, next < total, !visited[next], light[next], close(color[i], color[next]),
                       next != i - 1 || c != 0, next != i + 1 || c != columns - 1 {
                        visited[next] = true
                        queue.append(next)
                    }
                }
            }
            let width = right - left + 1
            let height = bottom - top + 1
            let widthShare = Double(width * step) / Double(frameWidth)
            let heightShare = Double(height * step) / Double(frameHeight)
            let rightEdge = Double(x0 + (right + 1) * step) / Double(frameWidth)
            // Arama alanının kenarına değen küme (alan dışına taşan açık yüzey) balon değildir.
            if Double(x0 + left * step) / Double(frameWidth) < 0.75 || top == 0 || right == columns - 1 || bottom == rows - 1
                || widthShare < minWidth || widthShare > maxWidth || heightShare < minHeight || heightShare > maxHeight || rightEdge < minRight {
                continue
            }
            let area = width * height
            if Double(count) < Double(area) * 0.7 { continue }
            var ink = 0
            for r in top...bottom {
                for c in left...right where dark[r * columns + c] { ink += 1 }
            }
            if Double(ink) < Double(area) * 0.01 || Double(ink) > Double(area) * 0.25
                || ringLightShare(light, columns, rows, left, top, right, bottom) > 0.35 || area <= bestArea {
                continue
            }
            bestArea = area
            best = TextBox(left: Double(x0 + left * step) / Double(frameWidth),
                           top: Double(y0 + top * step) / Double(frameHeight),
                           right: min(1, rightEdge),
                           bottom: min(1, Double(y0 + (bottom + 1) * step) / Double(frameHeight)))
        }
        return best
    }

    /// İki paketli rengin (0xRRGGBB) her kanalı `similar` içinde.
    private static func close(_ a: Int, _ b: Int) -> Bool {
        abs((a >> 16) - (b >> 16)) <= similar && abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) <= similar && abs((a & 0xFF) - (b & 0xFF)) <= similar
    }

    /// Balonun zemin ve yazı rengi ("rgb(r, g, b)"): balon rengindeki piksellerin ortalaması zemin, koyu (en parlak
    /// kanalı 110'dan az) piksellerin ortalaması yazı. Sohbet balonu çeviriyi bu renklerle çizer.
    public static func colors(_ frame: PixelImage, _ box: TextBox) -> (background: String, foreground: String) {
        var lightR = 0, lightG = 0, lightB = 0, lightCount = 0
        var darkR = 0, darkG = 0, darkB = 0, darkCount = 0
        let x0 = Int(box.left * Double(frame.width))
        let x1 = min(frame.width, Int(box.right * Double(frame.width)))
        let y0 = Int(box.top * Double(frame.height))
        let y1 = min(frame.height, Int(box.bottom * Double(frame.height)))
        var y = y0
        while y < y1 {
            var x = x0
            while x < x1 {
                let r = frame.red(x, y), g = frame.green(x, y), b = frame.blue(x, y)
                if isBubbleLight(r, g, b) {
                    lightR += r
                    lightG += g
                    lightB += b
                    lightCount += 1
                } else if max(r, max(g, b)) < 110 {
                    darkR += r
                    darkG += g
                    darkB += b
                    darkCount += 1
                }
                x += 2
            }
            y += 2
        }
        func rgb(_ r: Int, _ g: Int, _ b: Int, _ n: Int, _ fallback: String) -> String {
            n == 0 ? fallback : "rgb(\(r / n), \(g / n), \(b / n))"
        }
        return (rgb(lightR, lightG, lightB, lightCount, "rgb(220, 220, 222)"), rgb(darkR, darkG, darkB, darkCount, "rgb(28, 28, 30)"))
    }

    /// Balonun sağ üstündeki uygulama simgesi (renkli kare işaret), piksel olarak: balonun sağ beşte birinde, ad satırının
    /// altına kadar belirgin doygun (en parlak − en koyu kanal > 60) piksellerin kutusu. En az 20 piksel ve aşağı yukarı
    /// kare (en/boy 1,5'i geçmez) olmalı; çevresine bir piksel pay eklenir. PNG'si `FramePng.encode` ile alınır.
    /// - Parameter nameBottom: Gönderen adı satırının altı, balona göre oran (bilinmiyorsa üçte bir).
    public static func badge(_ frame: PixelImage, _ box: TextBox, nameBottom: Double) -> PixelRect? {
        let left = Int(box.left * Double(frame.width))
        let top = Int(box.top * Double(frame.height))
        let width = Int((box.right - box.left) * Double(frame.width))
        let height = Int((box.bottom - box.top) * Double(frame.height))
        let x0 = left + width * 4 / 5
        let y0 = top + 2
        let searchWidth = width / 5 - 2
        let searchHeight = max(Int(nameBottom * Double(height)), 12) + 4
        var minX = Int(Int32.max), minY = Int(Int32.max), maxX = 0, maxY = 0, count = 0
        var y = y0
        while y < min(y0 + searchHeight, frame.height) {
            var x = x0
            while x < min(x0 + searchWidth, frame.width) {
                let r = frame.red(x, y), g = frame.green(x, y), b = frame.blue(x, y)
                if max(r, max(g, b)) - min(r, min(g, b)) > 60 {
                    minX = min(minX, x)
                    minY = min(minY, y)
                    maxX = max(maxX, x)
                    maxY = max(maxY, y)
                    count += 1
                }
                x += 1
            }
            y += 1
        }
        if count < 20 { return nil }
        let w = maxX - minX + 1
        let h = maxY - minY + 1
        if w < 8 || h < 8 || w * 10 > h * 15 || h * 10 > w * 15 { return nil }
        return PixelRect(x: max(0, minX - 1), y: max(0, minY - 1), w: w + 2, h: h + 2)
    }

    /// Kutunun iki örneklik çevresinde açık örneklerin payı.
    private static func ringLightShare(_ light: [Bool], _ columns: Int, _ rows: Int, _ left: Int, _ top: Int, _ right: Int, _ bottom: Int) -> Double {
        var total = 0
        var lit = 0
        for r in (top - 2)...(bottom + 2) {
            for c in (left - 2)...(right + 2) {
                if (r >= top && r <= bottom && c >= left && c <= right) || r < 0 || r >= rows || c < 0 || c >= columns { continue }
                total += 1
                if light[r * columns + c] { lit += 1 }
            }
        }
        return total == 0 ? 0 : Double(lit) / Double(total)
    }
}

/// Bildirim balonunun gösterimini kareden kareye sürdürür (Windows: NotificationTracker). Bulunan balon kısa bir an
/// bulunamazsa hemen kaldırılmaz: balonun pikseli değişmediyse (balon hâlâ orada, yalnız bu karede tanınmadı) ya da balon
/// yeni belirdiyse `stillHoldMs`, piksel değiştiyse (balon kayıp gitti) `goneMs` sonra kalkar. Gösterilen balonun içinde
/// daha küçük bir aday bulunursa (balonun bir parçası) ve piksel değişmediyse gösterilen korunur.
public final class NotificationTracker {
    /// Kare verilmediğinde balonun görülmeden tutulduğu süre.
    public static let holdMs: Int64 = 600

    /// Piksel değişmediğinde ya da balon yeni belirdiğinde tutma süresi.
    public static let stillHoldMs: Int64 = 2500

    /// Piksel değiştiğinde tutma süresi.
    public static let goneMs: Int64 = 300

    /// Balon belirdikten sonra kayma/açılma canlandırmasının sürdüğü kabul edilen süre.
    public static let settleMs: Int64 = 1200

    private var shown: TextBox?
    private var lastSeen: Int64 = 0
    private var firstSeen: Int64 = 0

    /// Gösterilen balonun piksel imzası.
    private var print: [UInt8]?

    public init() {}

    /// Bu karede gösterilecek balon ya da nil.
    public func next(_ found: TextBox?, nowMs: Int64, frame: PixelImage? = nil) -> TextBox? {
        if let found, let current = shown, !Self.near(current, found), Self.area(found) < Self.area(current),
           let frame, let print, !RegionSignature.changed(print, RegionSignature.of(frame, current)) {
            lastSeen = nowMs
            return shown
        }
        if let found {
            lastSeen = nowMs
            if shown == nil { firstSeen = nowMs }
            if let previous = shown, Self.near(previous, found) {} else { shown = found }
            if let frame { print = RegionSignature.of(frame, shown!) }
            return shown
        }
        guard let last = shown else { return nil }
        let unseen = nowMs - lastSeen
        guard let frame, let print else {
            if unseen >= Self.holdMs { reset() }
            return shown
        }
        let still = nowMs - firstSeen < Self.settleMs || !RegionSignature.changed(print, RegionSignature.of(frame, last))
        if unseen >= (still ? Self.stillHoldMs : Self.goneMs) { reset() }
        return shown
    }

    public func reset() {
        shown = nil
        print = nil
    }

    private static func area(_ a: TextBox) -> Double { (a.right - a.left) * (a.bottom - a.top) }

    private static func near(_ a: TextBox, _ b: TextBox) -> Bool {
        abs(a.top - b.top) <= 0.03 && abs(a.bottom - b.bottom) <= 0.03 && abs(a.left - b.left) <= 0.03 && abs(a.right - b.right) <= 0.03
    }
}

/// Telefon mesajı kartının okunması ve sohbet balonuna çevrilmesi (Windows: AppController'daki "phone_message" alanı
/// kuralları ve SendChat). Ek alan okuyucusunun ShapeReading / RetryStrip / KeepAsIs kancalarının ve sohbet balonunun
/// platformdan bağımsız kısmı.
public enum MessageCard {
    /// Okunan kartın çevrilecek satırları: arama kartı ("Lucia 0:42", "Calling") hiç çevrilmez (boş okuma); kartın
    /// süsleri (küçük harf içermeyen satırlar: saat, başlık) atılır, satır başındaki simge harfi silinir.
    public static func shape(_ reading: Reading) -> Reading {
        if Gta6Text.isCallCard(reading) { return .empty }
        return Reading(lines: reading.lines.filter { !Gta6Text.isMessageCardNoise($0.text) }
            .map { TextLine(Gta6Text.withoutLeadingIcon($0.text), box: $0.box) })
    }

    /// İlk satır kartın aşağısındaysa (üstü %25'ten aşağıda) kartın üstü kırpılmış olabilir: yeniden okunacak şerit
    /// (karta göre oran), yoksa nil.
    public static func retryStrip(_ reading: Reading) -> TextBox? {
        guard let first = reading.lines.first?.box, first.top > 0.25, first.top > 0.08 else { return nil }
        return TextBox(left: 0.125, top: 0, right: 0.625, bottom: first.top - 0.02)
    }

    /// Paragraf gönderen adı mı (çevrilmeden bırakılır).
    public static func keepsAsIs(_ paragraph: String) -> Bool { Gta6Text.isSenderName(paragraph) }

    /// Sohbet balonu: gönderen adı (ilk satır adsa), mesajın kendisi, kartın yeri ve renkleri, uygulama işaretinin karedeki
    /// yeri (PNG'si `FramePng.encode(frame, badge)` ile).
    public struct Chat: Equatable, Sendable {
        public var sender: String?
        public var message: String
        public var box: TextBox
        public var background: String?
        public var foreground: String?
        public var badge: PixelRect?
        /// Gönderen adının satırı kartın okumasında bulundu mu (günlük için).
        public var senderLineFound: Bool
    }

    /// Kartın çevrilmiş metninden sohbet balonu. Metin boşsa ya da kart ekranda değilse nil (balon kaldırılır).
    /// - Parameters:
    ///   - text: Kartın çevirisi (ilk satır, çevrilmeyen gönderen adı olabilir).
    ///   - card: Kartın karedeki yeri.
    ///   - frame: Kartın son görüldüğü kare (işaret buradan aranır); nil ise işaret aranmaz.
    ///   - cardLines: Kartın son okunan (`shape` edilmiş) satırları; gönderen adının hizası buradan bulunur.
    public static func chat(text: String, card: TextBox?, colors: (background: String, foreground: String)?,
                            frame: PixelImage?, cardLines: Reading?) -> Chat? {
        guard !text.isEmpty, let card else { return nil }
        let lines = text.components(separatedBy: "\n")
        let sender = lines.count > 1 && Gta6Text.isSenderName(lines[0]) ? lines[0] : nil
        let message = sender == nil ? text : lines.dropFirst().joined(separator: "\n")
        var badge: PixelRect?
        var senderBox: TextBox?
        var found = false
        if let frame {
            if let sender, let line = cardLines?.lines.first(where: { $0.text.netTrimmed == sender }) {
                senderBox = line.box
                found = line.box != nil
            }
            // İşaret gönderen adının hizasında aranır; ad bulunamadıysa kartın üst üçte birinde.
            badge = MessageNotification.badge(frame, card, nameBottom: senderBox?.bottom ?? 1.0 / 3)
        }
        return Chat(sender: sender, message: message, box: card, background: colors?.background, foreground: colors?.foreground,
                    badge: badge, senderLineFound: found)
    }
}

/// Telefon mesajı kartının kareden kareye izlenmesi (Windows: AppController.OfferedAreas'ın kart kısmı): kart aranır,
/// `NotificationTracker` ile sürdürülür, kart değişince renkleri ölçülür, kartın son görüldüğü kare saklanır. Telefon
/// açıkken kart aranmaz.
public final class MessageCardWatch {
    private let tracker = NotificationTracker()

    /// Şu an ekranda olan kartın yeri; yoksa nil. "phone_message" alanı bu yerden okunur.
    public private(set) var card: TextBox?
    /// Kartın oyundaki zemin ve yazı rengi.
    public private(set) var colors: (background: String, foreground: String)?
    /// Kartın son görüldüğü kare (uygulama işaretinin resmi buradan kesilir).
    public private(set) var frame: PixelImage?
    /// Kartın son okunan (`MessageCard.shape` edilmiş) satırları.
    public private(set) var cardLines: Reading?

    public init() {}

    /// Kareyi işler, kartın bu karedeki yerini döner (nil: kart yok, alan okunmaz).
    @discardableResult
    public func update(_ image: PixelImage, nowMs: Int64, phoneOpen: Bool) -> TextBox? {
        if phoneOpen { tracker.reset() }
        let found = phoneOpen ? nil : tracker.next(MessageNotification.find(image), nowMs: nowMs, frame: image)
        if let box = found, found != card || colors == nil { colors = MessageNotification.colors(image, box) }
        if found != nil { frame = image }
        card = found
        return found
    }

    /// Okunan kartı `MessageCard.shape` ile süzer ve süzülmüşünü döner; arama kartı değilse satırları saklanır (arama
    /// kartında saklanan satırlar değişmez).
    public func note(_ reading: Reading) -> Reading {
        if Gta6Text.isCallCard(reading) { return .empty }
        let shaped = MessageCard.shape(reading)
        cardLines = shaped
        return shaped
    }

    /// Çevirinin sohbet balonu (nil: balon kaldırılmalı).
    public func chat(_ text: String) -> MessageCard.Chat? {
        MessageCard.chat(text: text, card: card, colors: colors, frame: frame, cardLines: cardLines)
    }
}
