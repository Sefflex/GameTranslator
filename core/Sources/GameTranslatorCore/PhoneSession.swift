// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Telefon oturumunun bir karedeki kararı (Windows: PhoneChange).
public enum PhoneChange: String, Hashable, Sendable {
    case none
    /// Telefon (yeni ya da değişen içerikle) gösterilir.
    case show
    /// Telefon kapandı; panel kaldırılır.
    case close
}

/// Gösterilen telefon: ekranın karedeki yeri ve parçaları (kutular kareye göre oranlar).
public struct PhoneView: Hashable, Sendable {
    public var screen: TextBox
    public var pieces: [PhonePiece]

    public init(screen: TextBox, pieces: [PhonePiece]) {
        self.screen = screen
        self.pieces = pieces
    }
}

/// Telefonu kare kare izler ve çeviri panelinin (yan panel/sütun) ne zaman açılıp değişeceğine karar verir (Windows:
/// PhoneSession.cs; aynı kurallar). Her karede ekran `PhoneScreen.find` ile aranır; bulunan ekran kırpılıp iki kez okunur
/// (olduğu gibi ve kontrastı gerilmiş: `PhoneTilt.stretched`), sözcüğe daha çok benzeyen okuma `PhonePieces.split` ile
/// parçalara ayrılır. Panel ancak telefon iki karede tutarlı görülünce açılır; ekran iki karede bulunamazsa ya da iki
/// karede mesaj dışı bir uygulamaya geçilirse kapanır. Ekran yerinden oynamadıkça ve pikseli değişmedikçe yeniden okunmaz.
///
/// Okuyucu (`RegionReader`) kırpılmış ekranı okur; satır kutuları okunan görüntüye oranla verilir. Okuyucunun hatası
/// `step`'ten dışarı atılır (Windows'ta da istisna yukarı çıkar). Nesne iş parçacığı güvenli değildir: kareler sırayla verilir.
public final class PhoneSession {
    /// Telefon açıkken sağ altta görünen tuş ipuçları.
    private static let buttons = ["SCROLL", "SEND", "BACK", "SELECT", "EXIT", "OPTIONS", "REPLY"]

    /// Duraklatma menüsünün sekmeleri: ikisi birden okunursa açık alan telefon değil menüdür.
    private static let menuTabs = ["MAP", "BRIEF", "PROGRESS", "SETTINGS", "JASON & LUCIA", "GAME"]

    private let reader: RegionReader

    private var shownView: PhoneView?

    /// Son okunan ekranın piksel imzası: değişmediyse yeniden okunmaz.
    private var signature: [UInt8]?

    private var confirmations = 0
    private var misses = 0
    private var offScreens = 0

    /// Gösterilenden farklı okunan içerik; bir kare daha aynı okununca gösterilir (kaydırma sırasındaki bulanık kare çevrilmez).
    private var pendingContent: [PhonePiece]?

    /// Panelin boyu: ekran ölçümü kareden kareye biraz oynar, panel titremesin diye ilk boy tutulur.
    private var lockedWidth = 0.0
    private var lockedHeight = 0.0

    private var bigChanges = 0

    public init(reader: RegionReader) {
        self.reader = reader
    }

    public var isOpen: Bool { shownView != nil }

    public var shown: PhoneView? { shownView }

    /// Son karede bulunan telefon adayı (doğrulanmamış olabilir; önizlemede çerçeve çizmek için).
    public private(set) var candidate: TextBox?

    /// Son karede telefonun neden gösterilmediği (tanılama; günlüğe yazılır); gösterildiyse nil.
    public private(set) var note: String?

    /// Çevirisi hazır mı (paket ya da önbellek). Değişen içeriğin tümü biliniyorsa ikinci kare beklenmeden gösterilir.
    public var known: ((String) -> Bool)?

    /// Kareyi işler; ekran bu karede `PhoneScreen.find` ile aranır.
    public func step(_ image: PixelImage) throws -> (change: PhoneChange, view: PhoneView?) {
        try step(image, found: PhoneScreen.find(image))
    }

    /// `found`: bu karede bulunan ekran (`PhoneScreen.find`, ya da yerinde durduğu için tutulan ekran); bulunamadıysa nil.
    public func step(_ image: PixelImage, found: TextBox?) throws -> (change: PhoneChange, view: PhoneView?) {
        note = nil
        candidate = found
        guard var screen = found else {
            confirmations = 0
            if shownView != nil {
                misses += 1
                if misses >= 2 { return close() }
            }
            return (.none, nil)
        }
        misses = 0
        let print = RegionSignature.of(image, screen)
        if let shown = shownView, pendingContent == nil, let signature, Self.near(shown.screen, screen), !RegionSignature.changed(signature, print) {
            return (.none, nil)
        }

        let crop = image.area(screen)!
        var reading = Reading(lines: try reader.read(crop).lines)
        let stretched = Reading(lines: try reader.read(PhoneTilt.stretched(crop)).lines)
        if OcrNoise.score(stretched.text) > OcrNoise.score(reading.text) { reading = stretched }
        var pieces = Self.byBubbleColor(image, screen, PhonePieces.split(reading))
        if try pieces.isEmpty || !confirmed(image, pieces) {
            note = pieces.isEmpty
                ? "telefon adayında yazı okunmadı"
                : "telefon adayı doğrulanmadı (\(pieces.count) parça: \(pieces.prefix(3).map(\.text).joined(separator: " / ")))"
            confirmations = 0
            if shownView != nil {
                misses += 1
                if misses >= 2 { return close() }
            }
            return (.none, nil)
        }
        // Mesaj dışı bir uygulama (harita, kamera…): panel açılmaz; açıksa başlık değişince ya da başlıksız ekranda kapanır.
        if !Self.isMessaging(pieces)
            && (shownView == nil || Self.titleChanged(shownView!.pieces, pieces) || !pieces.contains { $0.kind == .title }) {
            note = "telefon mesaj ekranında değil; panel açılmaz"
            confirmations = 0
            if shownView != nil {
                offScreens += 1
                if offScreens >= 2 { return close() }
            }
            return (.none, nil)
        }
        offScreens = 0
        signature = print
        if shownView == nil {
            confirmations += 1
            if confirmations < 2 { return (.none, nil) }
        }
        if let shown = shownView {
            if Self.sameContent(pieces, shown.pieces) {
                if Self.near(shown.screen, screen, 0.05) { return (.none, nil) }
            } else if (pendingContent == nil || !Self.sameContent(pieces, pendingContent!)) && !Self.titleChanged(shown.pieces, pieces)
                        && !allKnown(pieces) {
                pendingContent = pieces
                return (.none, nil)
            }
            pieces = Self.keepFirstReadings(pieces, shown.pieces)
        }
        pendingContent = nil
        if let shown = shownView, Self.near(shown.screen, screen, 0.05) { screen = shown.screen }
        screen = steady(screen)
        let placedScreen = screen
        let view = PhoneView(screen: screen, pieces: pieces.map { piece in
            var placed = piece
            placed.box = Self.placed(piece.box, placedScreen)
            return placed
        })
        shownView = view
        return (.show, view)
    }

    /// Mesajlaşma ekranı mı: en az iki liste satırı, "Messages" başlığı ya da cümleye benzeyen (en az üç sözcük ya da
    /// noktalamayla biten) bir balon.
    public static func isMessaging(_ pieces: [PhonePiece]) -> Bool {
        if pieces.filter({ $0.kind == .listRow }).count >= 2 { return true }
        if pieces.contains(where: { $0.kind == .title && $0.text.netTrim().trimEnd(".").lowercased() == "messages" }) { return true }
        return pieces.contains { p in
            guard p.kind == .incoming || p.kind == .outgoing else { return false }
            let trimmed = p.text.netTrimEnd()
            return p.text.spaceWords.count >= 3 || trimmed.netIndexOfAny(".!?") == trimmed.count - 1
        }
    }

    /// Balon yönünü renkle düzeltir. Yazı zarfından çıkan yön, ekranı boydan boya kaplayan balonda belirsizdir. Önce
    /// belirgin mavi (B − R ≥ 60) gelen balonlar gideni yapılır (gönderen adı olanlar hariç). Sonra en az üç balon varsa
    /// geniş (ekranın %62'si ve üstü) balonlar, dar giden ve dar gelen balonların ortalama maviliğinden hangisine
    /// yakınsa o yöne konur (iki ortalama en az 10 birim ayrık olmalı).
    private static func byBubbleColor(_ image: PixelImage, _ screen: TextBox, _ input: [PhonePiece]) -> [PhonePiece] {
        var pieces = input
        let bubbles = input.enumerated().filter { $0.element.kind == .incoming || $0.element.kind == .outgoing }
        var recolored = input
        var changed = false
        for (index, piece) in bubbles where piece.kind == .incoming && piece.name == nil && blueness(image, placed(piece.box, screen)) >= 60 {
            recolored[index].kind = .outgoing
            changed = true
        }
        if changed { pieces = recolored }
        if bubbles.count < 3 { return pieces }
        // Not: aşağıdaki seçimler (Windows'taki gibi) renkle düzeltilmeden önceki türlere bakar.
        let wide = bubbles.filter { $0.element.box.right - $0.element.box.left >= 0.62 }
        if wide.isEmpty { return pieces }
        let narrow = bubbles.filter { $0.element.box.right - $0.element.box.left < 0.62 }
        let outgoing = narrow.filter { $0.element.kind == .outgoing }.map { blueness(image, placed($0.element.box, screen)) }
        let incoming = narrow.filter { $0.element.kind == .incoming }.map { blueness(image, placed($0.element.box, screen)) }
        if outgoing.isEmpty || incoming.isEmpty { return pieces }
        let outBlue = outgoing.reduce(0, +) / Double(outgoing.count)
        let inBlue = incoming.reduce(0, +) / Double(incoming.count)
        if abs(outBlue - inBlue) < 10 { return pieces }
        var result = pieces
        for (index, piece) in wide {
            let blue = blueness(image, placed(piece.box, screen))
            var updated = piece
            updated.kind = abs(blue - outBlue) < abs(blue - inBlue) ? .outgoing : .incoming
            result[index] = updated
        }
        return result
    }

    /// Balon zemininin maviliği: mavi kanal eksi kırmızı kanal.
    private static func blueness(_ image: PixelImage, _ box: TextBox) -> Double {
        let parts = PhoneColors.measure(image, box).background.replacingOccurrences(of: "rgb(", with: "")
            .replacingOccurrences(of: ")", with: "").split(separator: ",", omittingEmptySubsequences: false)
        guard parts.count == 3, let r = Int(String(parts[0]).netTrim()), let b = Int(String(parts[2]).netTrim()) else { return 0 }
        return Double(b - r)
    }

    /// İki okumada da başlık var ve farklı: başka bir sohbete geçildi.
    private static func titleChanged(_ before: [PhonePiece], _ now: [PhonePiece]) -> Bool {
        guard let old = before.first(where: { $0.kind == .title })?.text, let current = now.first(where: { $0.kind == .title })?.text else {
            return false
        }
        return old.uppercased() != current.uppercased()
    }

    /// Tüm balonların ve liste satırlarının çevirisi hazır.
    private func allKnown(_ pieces: [PhonePiece]) -> Bool {
        guard let known else { return false }
        let texts = pieces.filter { $0.kind == .incoming || $0.kind == .outgoing || $0.kind == .listRow }
        return !texts.isEmpty && texts.allSatisfy { known($0.text) }
    }

    /// Panelin boyunu sabit tutar: ilk ölçülen boy kilitlenir, ekran yalnız ortasına göre taşınır. Boy üç kare üst üste
    /// %25'ten çok farklı ölçülürse (telefon yaklaştı/uzaklaştı) yeni boy kilitlenir.
    private func steady(_ screen: TextBox) -> TextBox {
        let width = screen.right - screen.left
        let height = screen.bottom - screen.top
        if lockedWidth <= 0 {
            (lockedWidth, lockedHeight) = (width, height)
            return screen
        }
        if !(abs(height - lockedHeight) > lockedHeight * 0.25 || abs(width - lockedWidth) > lockedWidth * 0.25) {
            bigChanges = 0
        } else {
            bigChanges += 1
            if bigChanges >= 3 {
                bigChanges = 0
                (lockedWidth, lockedHeight) = (width, height)
                return screen
            }
        }
        return Self.sized(screen, lockedWidth, lockedHeight)
    }

    /// Ekranın ortasında, verilen boyda ve karenin içinde kalan kutu.
    private static func sized(_ screen: TextBox, _ width: Double, _ height: Double) -> TextBox {
        let middleX = (screen.left + screen.right) / 2
        let middleY = (screen.top + screen.bottom) / 2
        let left = netClamp(middleX - width / 2, 0, 1 - width)
        let top = netClamp(middleY - height / 2, 0, 1 - height)
        return TextBox(left: left, top: top, right: left + width, bottom: top + height)
    }

    /// C# Math.Clamp: alt sınır üst sınırdan büyükse (ekrandan büyük kutu) .NET hata verir; burada alt sınır alınır.
    private static func netClamp(_ value: Double, _ low: Double, _ high: Double) -> Double {
        if low > high { return low }
        return min(max(value, low), high)
    }

    public func reset() {
        shownView = nil
        signature = nil
        pendingContent = nil
        confirmations = 0
        misses = 0
        offScreens = 0
    }

    /// İki okuma aynı içerik mi (etiketler sayılmaz). Parça sayısı en çok bir farklı olabilir: kaydırırken en üstteki ya
    /// da en alttaki balon yarım kalıp okunmayabilir; kalanlar sırayla aynı olmalı.
    public static func sameContent(_ a: [PhonePiece], _ b: [PhonePiece]) -> Bool {
        let x = a.filter { $0.kind != .label }
        let y = b.filter { $0.kind != .label }
        if abs(x.count - y.count) > 1 { return false }
        if x.count == y.count && aligned(x, y, 0, 0, x.count) { return true }
        if x.count == y.count + 1 { return aligned(x, y, 1, 0, y.count) || aligned(x, y, 0, 0, y.count) }
        if y.count == x.count + 1 { return aligned(x, y, 0, 1, x.count) || aligned(x, y, 0, 0, x.count) }
        return false
    }

    private static func aligned(_ x: [PhonePiece], _ y: [PhonePiece], _ xs: Int, _ ys: Int, _ count: Int) -> Bool {
        if count == 0 { return x.count == y.count }
        for i in 0..<count where !samePiece(x[xs + i], y[ys + i]) { return false }
        return true
    }

    /// Aynı parça mı: ikisi de başlık ya da ikisi de başlık değil, ad ve yazı benzer; ya da kısa olan (en az 8 harf)
    /// uzun olanın içinde (yarım okunan balon).
    public static func samePiece(_ a: PhonePiece, _ b: PhonePiece) -> Bool {
        if (a.kind == .title) != (b.kind == .title) { return false }
        let x = TextMatch.normalize((a.name ?? "") + " " + a.text)
        let y = TextMatch.normalize((b.name ?? "") + " " + b.text)
        if TextMatch.isSimilar(x, y) { return true }
        let (longer, shorter) = x.count > y.count ? (x, y) : (y, x)
        return shorter.count >= 8 && longer.contains(shorter)
    }

    /// Gösterilen parçaların ilk okumaları korunur: aynı balon yeniden okununca yazı tanıma birkaç harfi farklı okuyabilir,
    /// çeviri boşuna yenilenmesin. Yeni okuma eskisinden belirgin uzunsa (eski yarım kalmıştı) yenisi alınır.
    private static func keepFirstReadings(_ fresh: [PhonePiece], _ old: [PhonePiece]) -> [PhonePiece] {
        var used = [Bool](repeating: false, count: old.count)
        var result: [PhonePiece] = []
        result.reserveCapacity(fresh.count)
        for piece in fresh {
            var match = -1
            for i in old.indices where !used[i] && old[i].kind != .label && samePiece(piece, old[i]) {
                match = i
                break
            }
            if match < 0 {
                result.append(piece)
                continue
            }
            used[match] = true
            let kept = Double(old[match].text.count) >= Double(piece.text.count) * 0.8 ? old[match] : piece
            var updated = piece
            updated.text = kept.text
            updated.name = kept.name ?? piece.name
            result.append(updated)
        }
        return result
    }

    private func close() -> (change: PhoneChange, view: PhoneView?) {
        reset()
        return (.close, nil)
    }

    /// Bulunan açık alan gerçekten telefon mu: duraklatma menüsünün iki sekmesi okunursa değil; başlık, etiket ya da liste
    /// satırı varsa evet; yoksa sağ alt köşede telefonun tuş ipuçlarından biri okunmalı.
    private func confirmed(_ image: PixelImage, _ pieces: [PhonePiece]) throws -> Bool {
        let all = pieces.map(\.text).joined(separator: " ").uppercased()
        if Self.menuTabs.filter({ all.contains($0) }).count >= 2 { return false }
        if pieces.contains(where: { $0.kind == .title || $0.kind == .label || $0.kind == .listRow }) { return true }
        let cornerImage = image.area(TextBox(left: 0.78, top: 0.75, right: 1, bottom: 1))!
        let corner = Reading(lines: try reader.read(cornerImage).lines).text.uppercased()
        return Self.buttons.filter { corner.contains($0) }.count >= 1
    }

    /// Ekrana göre kutuyu kareye göre kutuya çevirir.
    private static func placed(_ box: TextBox, _ screen: TextBox) -> TextBox {
        let width = screen.right - screen.left
        let height = screen.bottom - screen.top
        return TextBox(left: screen.left + box.left * width, top: screen.top + box.top * height,
                       right: screen.left + box.right * width, bottom: screen.top + box.bottom * height)
    }

    private static func near(_ a: TextBox, _ b: TextBox, _ tolerance: Double = 0.03) -> Bool {
        abs(a.top - b.top) <= tolerance && abs(a.bottom - b.bottom) <= tolerance && abs(a.left - b.left) <= tolerance
            && abs(a.right - b.right) <= tolerance
    }
}

/// Bölgenin kaba parlaklık izi: iki karede bölge değişti mi, yazı tanımaya gerek kalmadan anlaşılır (Windows:
/// MessageNotification.cs RegionSignature).
public enum RegionSignature {
    public static func of(_ image: PixelImage, _ region: TextBox, columns: Int = 24, rows: Int = 6) -> [UInt8] {
        var signature = [UInt8](repeating: 0, count: columns * rows)
        let x0 = Int(region.left * Double(image.width))
        var x1 = Int(ceil(region.right * Double(image.width)))
        let y0 = Int(region.top * Double(image.height))
        var y1 = Int(ceil(region.bottom * Double(image.height)))
        x1 = min(x1, image.width)
        y1 = min(y1, image.height)
        if x1 <= x0 || y1 <= y0 { return signature }
        let pixels = image.pixels
        for row in 0..<rows {
            let top = y0 + (y1 - y0) * row / rows
            let bottom = max(top + 1, y0 + (y1 - y0) * (row + 1) / rows)
            for column in 0..<columns {
                let left = x0 + (x1 - x0) * column / columns
                let right = max(left + 1, x0 + (x1 - x0) * (column + 1) / columns)
                var sum = 0
                var count = 0
                var y = top
                while y < bottom && y < image.height {
                    var x = left
                    while x < right && x < image.width {
                        let p = pixels[y * image.width + x]
                        sum += (Int(p & 0xFF) + Int((p >> 8) & 0xFF) * 2 + Int((p >> 16) & 0xFF)) / 4
                        count += 1
                        x += 1
                    }
                    y += 1
                }
                signature[row * columns + column] = UInt8(truncatingIfNeeded: count == 0 ? 0 : sum / count)
            }
        }
        return signature
    }

    /// Hücre başına ortalama parlaklık farkı en az `meanThreshold` ise değişmiş; boyu farklı imzalar da değişmiş sayılır.
    public static func changed(_ a: [UInt8], _ b: [UInt8], meanThreshold: Int = 6) -> Bool {
        if a.count != b.count { return true }
        if a.isEmpty { return false }
        var total = 0
        for i in a.indices { total += abs(Int(a[i]) - Int(b[i])) }
        return total >= meanThreshold * a.count
    }
}

/// Telefonda yarım görünen mesajların ("Meet me at the…") tam çevirisini hatırlar (Windows: PhoneMemory). Balon bir kez
/// tam okunup çevrildiyse, sonra listede kesik görününce çevirinin baştan aynı oranı gösterilir.
public final class PhoneMemory {
    /// Saklama sırası (Windows'taki Dictionary eklenme sırasıyla gezilir; burada da öyle).
    private var order: [String] = []
    private var full: [String: (source: String, translation: String)] = [:]

    public init() {}

    /// Tam (kesik olmayan, en az 8 karakterlik) bir mesajı ve çevirisini saklar; 400'ü geçince bellek boşaltılır.
    public func remember(_ source: String, _ translation: String) {
        if Self.isCut(source) || source.count < 8 { return }
        if full.count > 400 {
            full.removeAll()
            order.removeAll()
        }
        let key = Self.key(source)
        if full[key] == nil { order.append(key) }
        full[key] = (source, translation)
    }

    /// Kesik yazının çevirisi: aynı başla başlayan saklı mesajın çevirisi, görünen kısmın oranında (en az %20) bir
    /// sözcük sınırında kesilip "…" eklenir. Görünen kısım neredeyse tamsa çevirinin tamamı.
    public func complete(_ cut: String) -> String? {
        let head = Self.key(Self.uncut(cut))
        if head.count < 6 { return nil }
        for key in order {
            guard key.hasPrefix(head), let (source, translation) = full[key] else { continue }
            let share = min(max(Double(Self.uncut(cut).count) / Double(max(1, source.count)), 0.2), 1)
            let chars = Array(translation)
            let length = Int(NetMath.round(Double(chars.count) * share))
            var space = -1
            if !chars.isEmpty {
                let from = min(chars.count - 1, max(1, length))
                var i = from
                while i >= 0 {
                    if chars[i] == " " {
                        space = i
                        break
                    }
                    i -= 1
                }
            }
            let part = (space > 3 ? String(chars[0..<space]) : String(chars[0..<min(chars.count, length)])).trimEnd(", .")
            return share >= 0.98 ? translation : part + "…"
        }
        return nil
    }

    /// Yazı "…" ya da "..." ile bitiyor: ekranda kesilmiş.
    public static func isCut(_ text: String) -> Bool {
        let trimmed = text.netTrimEnd()
        return trimmed.hasSuffix("…") || trimmed.hasSuffix("...")
    }

    public static func uncut(_ text: String) -> String { text.netTrimEnd().trimEnd("…. ,") }

    /// Kesik yazının güvenilir kısmı: son (yarım olabilecek) sözcük atılır; üç sözcükten kısaysa olduğu gibi.
    public static func visibleHead(_ text: String) -> String {
        let head = Array(uncut(text))
        let space = head.lastIndex(of: " ") ?? -1
        if String(head).spaceWords.count < 3 || space <= 0 { return String(head) }
        return String(head[0..<space]).trimEnd(", ")
    }

    private static func key(_ text: String) -> String { text.lettersAndDigitsLowered }
}

/// Telefon balonunun zemin ve yazı rengi: panelde çeviri aynı renklerle gösterilir (Windows: PhoneColors).
public enum PhoneColors {
    /// Kutudaki piksellerin parlaklık ortancası zemindir; ona yakın (45 birim) pikseller zemin rengini, ondan uzak (120
    /// birimden çok), az doygun ve zeminin karşıtı (açık zeminde koyu, koyu zeminde açık) pikseller yazı rengini verir.
    /// Ölçülemezse açık gri zemin, zemine göre koyu ya da beyaz yazı. Renkler "rgb(r, g, b)" biçiminde.
    public static func measure(_ image: PixelImage, _ box: TextBox) -> (background: String, foreground: String) {
        let x0 = max(0, Int(box.left * Double(image.width)))
        let x1 = min(image.width, Int(box.right * Double(image.width)))
        let y0 = max(0, Int(box.top * Double(image.height)))
        let y1 = min(image.height, Int(box.bottom * Double(image.height)))
        let source = image.pixels
        var pixels: [Rgb] = []
        var y = y0
        while y < y1 {
            var x = x0
            while x < x1 {
                let p = source[y * image.width + x]
                pixels.append(Rgb(Int((p >> 16) & 0xFF), Int((p >> 8) & 0xFF), Int(p & 0xFF)))
                x += 2
            }
            y += 2
        }
        if pixels.isEmpty { return ("rgb(235, 235, 237)", "rgb(28, 28, 30)") }
        func distance(_ a: Rgb, _ b: Rgb) -> Int { abs(a.r - b.r) + abs(a.g - b.g) + abs(a.b - b.b) }
        func luma(_ c: Rgb) -> Int { (c.r * 3 + c.g * 6 + c.b) / 10 }
        func rgb(_ list: [Rgb], _ fallback: String) -> String {
            if list.isEmpty { return fallback }
            let n = Double(list.count)
            let r = Int(Double(list.reduce(0) { $0 + $1.r }) / n)
            let g = Int(Double(list.reduce(0) { $0 + $1.g }) / n)
            let b = Int(Double(list.reduce(0) { $0 + $1.b }) / n)
            return "rgb(\(r), \(g), \(b))"
        }
        let median = pixels.stableSorted(by: luma)[pixels.count / 2]
        let background = pixels.filter { distance($0, median) <= 45 }
        let light = luma(median) > 140
        let ink = pixels.filter { c in
            distance(c, median) > 120 && c.high - c.low <= 60 && (light ? luma(c) < luma(median) : luma(c) > luma(median))
        }
        let back = rgb(background, "rgb(235, 235, 237)")
        let fallback = luma(median) > 140 ? "rgb(28, 28, 30)" : "rgb(255, 255, 255)"
        return (back, rgb(ink, fallback))
    }
}
