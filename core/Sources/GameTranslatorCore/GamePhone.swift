// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GTA 6'daki telefonun sohbet ekranını okur ve mesajları balon balon ayırır (GameTranslator'ın kendi tasarımı:
/// docs/superpowers/specs/2026-11-22-oyun-ici-ekran-yazilari-tasarim.md).
///
/// Telefonun piksel çerçevesi aranmaz; Vision eğik telefondaki yazıyı da okuduğu için ekran yazılardan tanınır:
/// - sağ altta "SCROLL"/"SEND" ile "EXIT" tuş ipuçları ya da sohbetteki "New message(s)" ayracı,
/// - üstte ortalanmış kısa bir kişi adı ve altında aynı sol kenara yaslı satırlar.
/// Duraklatma menüsü (üstte "JASON & LUCIA · MAP · BRIEF · PROGRESS") aynı tuş ipuçlarını gösterir; o ekran sohbet sayılmaz.
public enum GamePhone {
    public enum Side: Equatable, Sendable { case incoming, outgoing }

    public struct Bubble: Equatable, Sendable {
        /// Balonun metni, satırları boşlukla birleşik.
        public var text: String
        public var box: TextBox
        public var side: Side
        /// Konum kartı ("Pelican Valley", "Crastenburg Hotel"): yer adıdır, çevrilmez.
        public var isPlace: Bool
        /// Satırların tipik yüksekliği (TV yazı boyunu buna göre seçer).
        public var lineHeight: Double
    }

    public struct Chat: Equatable, Sendable {
        /// Sohbetin kişisi (ekranın üstündeki ad).
        public var contact: String
        /// Telefonun eğikliği, derece (16:9 ekranda; eksi: yazılar aşağı indikçe sola kayıyor).
        public var angle: Double
        public var bubbles: [Bubble]
    }

    /// Okunan karede telefonun sohbet ekranı varsa onu döndürür.
    public static func chat(in reading: Reading) -> Chat? {
        let lines = reading.lines.filter { $0.box != nil }
        guard !isPauseMenu(lines), hasChatEvidence(lines) else { return nil }

        // Göstergeler (para, pusula, harita) ve alttaki altyazı/yorum yazısı sohbetin parçası değildir.
        var candidates = lines.filter { line in
            let b = line.box!
            return b.top > 0.12 && b.top < 0.81 && b.left < 0.85 && b.right > 0.15 && !isSeparator(line.text)
                && ScreenTranslation.isWords(line.text)
        }.sorted { $0.box!.top < $1.box!.top }
        guard let header = candidates.first, isName(header.text) else { return nil }
        let center = (header.box!.left + header.box!.right) / 2
        candidates = candidates.dropFirst().filter { $0.box!.left >= center - 0.17 && $0.box!.right <= center + 0.17 }
        guard !candidates.isEmpty else { return nil }

        let (slope, angle) = tilt(candidates)
        let reference = candidates[0].box!.top
        func adjustedLeft(_ line: TextLine) -> Double { line.box!.left - slope * (line.box!.top - reference) }
        let baseline = candidates.map(adjustedLeft).min()!

        let pitches = zip(candidates, candidates.dropFirst()).map { $1.box!.top - $0.box!.top }.sorted()
        let pitch = pitches.isEmpty ? 0.02 : pitches[pitches.count / 2]

        var groups: [(side: Side, lines: [TextLine])] = []
        for line in candidates {
            let side: Side = adjustedLeft(line) - baseline > 0.045 ? .outgoing : .incoming
            if var last = groups.last, last.side == side, let previous = last.lines.last?.box {
                let box = line.box!
                let gap = box.top - previous.bottom
                let height = min(box.bottom - box.top, previous.bottom - previous.top)
                // Aynı balon: satır aralığı tipik aralık kadar ve arada boşluk yok. Balonlar arasında hem aralık büyür
                // hem boşluk kalır (eğik telefonda kutular uzadığı için yalnız boşluğa bakmak yetmez).
                if box.top - previous.top <= pitch * 1.6, gap <= height * 0.8 {
                    last.lines.append(line)
                    groups[groups.count - 1] = last
                    continue
                }
            }
            groups.append((side, [line]))
        }

        let bubbles = groups.map { group -> Bubble in
            let text = group.lines.map { $0.text.trimmingCharacters(in: .whitespaces) }.joined(separator: " ")
            let box = group.lines.dropFirst().reduce(group.lines[0].box!) { $0.union($1.box!) }
            let heights = group.lines.map { $0.box!.bottom - $0.box!.top }.sorted()
            // Eğik telefonda satır kutuları uzar; yazı boyu satır aralığından daha doğru çıkar (TV çeviriyi buna göre yazar).
            let place = placeName(text)
            return Bubble(text: place ?? text, box: box, side: group.side, isPlace: place != nil,
                          lineHeight: min(heights[heights.count / 2], pitch * 0.8))
        }
        guard bubbles.contains(where: { !$0.isPlace }) else { return nil }
        // Açı en uzun balonun satırlarından daha doğru çıkar (sola yaslı, aynı kenar; konum kartı karışmaz).
        let longest = groups.max { $0.lines.count < $1.lines.count }!.lines
        let refined = longest.count >= 3 ? fit(longest.map { ($0.box!.top, $0.box!.left) }) : nil
        return Chat(contact: header.text.trimmingCharacters(in: .whitespaces), angle: refined?.angle ?? angle, bubbles: bubbles)
    }

    /// Telefon ekranının kaba yeri, tam karenin okumasından (Windows: GamePhone.ScreenArea): telefon ekranı ortaya yakın,
    /// dar bir yazı sütunudur. Ortası yatayda %30–80 arasında kalan dar (karenin dörtte birinden kısa) satırların ortanca
    /// ortası bulunur; ortası buna 0,06'dan yakın ve iki yanı 0,15 içinde kalan en az dört satırın kutusu, en az karenin
    /// dörtte biri yüksekse ekrandır.
    public static func screenArea(_ reading: Reading) -> TextBox? {
        func center(_ b: TextBox) -> Double { (b.left + b.right) / 2 }
        var boxes: [TextBox] = []
        for line in reading.lines {
            guard let b = line.box, b.right - b.left <= 0.25, line.text.filter(\.isNetLetterOrDigit).count >= 2 else { continue }
            let c = center(b)
            if c >= 0.3 && c <= 0.8 { boxes.append(b) }
        }
        if boxes.count < 4 { return nil }
        let centers = boxes.map(center).sorted()
        let middle = centers[centers.count / 2]
        let column = boxes.filter { (b: TextBox) -> Bool in
            abs(center(b) - middle) <= 0.06 && b.left >= middle - 0.15 && b.right <= middle + 0.15
        }
        if column.count < 4 { return nil }
        let area = column.dropFirst().reduce(column[0]) { $0.union($1) }
        return area.bottom - area.top >= 0.25 ? area : nil
    }

    // MARK: - Tanıma ipuçları

    private static func isPauseMenu(_ lines: [TextLine]) -> Bool {
        lines.contains { line in
            let text = line.text.uppercased()
            return line.box!.top < 0.1 && (text.contains("BRIEF") || text.contains("PROGRESS") || text.contains("JASON & LUCIA"))
        }
    }

    private static func hasChatEvidence(_ lines: [TextLine]) -> Bool {
        let hints = Set(lines.filter { $0.box!.left > 0.8 && $0.box!.top > 0.75 }
            .flatMap { $0.text.uppercased().split(whereSeparator: { !$0.isLetter }).map(String.init) })
        if hints.contains("EXIT") && (hints.contains("SCROLL") || hints.contains("SEND")) { return true }
        return lines.contains { isSeparator($0.text) }
    }

    /// Okunmamış mesajların üstündeki ayraç ve konum kartı yüklenirken çıkan "Locating...".
    static func isSeparator(_ text: String) -> Bool {
        let t = text.trimmingCharacters(in: .whitespaces).lowercased()
        return t == "new message" || t == "new messages" || t.hasPrefix("locating")
    }

    /// Kişi adı: bir ya da iki sözcük, yalnız harf (ör. "Donnie", "Brian").
    private static func isName(_ text: String) -> Bool {
        let words = text.split(whereSeparator: \.isWhitespace)
        return (1...2).contains(words.count) && words.allSatisfy { $0.allSatisfy(\.isLetter) && $0.first!.isUppercase }
    }

    /// Konum kartıysa yer adı: en çok üç sözcük, her biri büyük harfle başlar, noktalama yok. Başındaki tek karakterlik
    /// simge okuması ("9 Pelican Valley": konum iğnesi) atılır.
    static func placeName(_ text: String) -> String? {
        var words = text.split(whereSeparator: \.isWhitespace).map(String.init)
        if let first = words.first, first.count == 1, !(first.first!.isLetter && first.first!.isUppercase) { words.removeFirst() }
        if let first = words.first { words[0] = String(first.drop { !$0.isLetter }) } // ")Crastenburg": simge kırıntısı
        words.removeAll { $0.isEmpty }
        guard !words.isEmpty else { return nil }
        guard (1...3).contains(words.count), words.count >= 2 || words[0].count >= 5 else { return nil }
        let ok = words.allSatisfy { w in
            w.allSatisfy(\.isLetter) && w.first!.isUppercase && !(w.count > 1 && w == w.uppercased())
        }
        return ok ? words.joined(separator: " ") : nil
    }

    /// Satırların sol kenarı aşağı indikçe kayıyorsa telefon eğiktir. En sola yaslı satırlara (gelen mesajlar) doğru
    /// oturtulur; eğim oranı ve 16:9 ekrandaki açısı döner.
    private static func tilt(_ lines: [TextLine]) -> (slope: Double, angle: Double) {
        let minLeft = lines.map { $0.box!.left }.min()!
        let points = lines.filter { $0.box!.left <= minLeft + 0.04 }.map { ($0.box!.top, $0.box!.left) }
        guard points.count >= 3 else { return (0, 0) }
        return fit(points) ?? (0, 0)
    }

    /// (üst, sol) noktalarına en küçük kareler doğrusu: eğim ve 16:9 ekrandaki açı.
    private static func fit(_ points: [(Double, Double)]) -> (slope: Double, angle: Double)? {
        let n = Double(points.count)
        let my = points.map(\.0).reduce(0, +) / n, mx = points.map(\.1).reduce(0, +) / n
        let sxy = points.reduce(0) { $0 + ($1.0 - my) * ($1.1 - mx) }, syy = points.reduce(0) { $0 + ($1.0 - my) * ($1.0 - my) }
        guard syy > 0 else { return nil }
        var slope = sxy / syy
        if abs(slope) < 0.02 { slope = 0 }
        return (slope, atan(slope * 16.0 / 9.0) * 180 / .pi)
    }
}

/// Telefonu kare kare izler: sohbet iki okumada tutarlı görülünce gösterilir (bulanık tek kare çevrilmez), telefon iki
/// okumada görünmezse kaldırılır (tek kare kaçınca çeviriler yanıp sönmez). Aynı sohbet, telefon yerinden oynamadıkça
/// yeniden gönderilmez.
public final class PhoneWatcher {
    public enum Change: Equatable, Sendable {
        case none
        case show(GamePhone.Chat)
        case clear
    }

    private var pending: GamePhone.Chat?
    private var shown: GamePhone.Chat?
    private var misses = 0

    public init() {}

    public func next(_ reading: Reading) -> Change {
        guard let chat = GamePhone.chat(in: reading) else {
            pending = nil
            misses += 1
            if shown != nil, misses >= 2 {
                shown = nil
                return .clear
            }
            return .none
        }
        misses = 0
        defer { pending = chat }
        guard let previous = pending, Self.same(previous, chat) else { return .none }
        if let current = shown, Self.same(current, chat), !Self.moved(current, chat) { return .none }
        shown = chat
        return .show(chat)
    }

    public func reset() {
        pending = nil
        shown = nil
        misses = 0
    }

    /// Aynı kişi ve aynı mesajlar (küçük okuma farkları aynı sayılır).
    static func same(_ a: GamePhone.Chat, _ b: GamePhone.Chat) -> Bool {
        let x = a.bubbles.filter { !$0.isPlace }, y = b.bubbles.filter { !$0.isPlace }
        guard a.contact == b.contact, x.count == y.count else { return false }
        return zip(x, y).allSatisfy { TextMatch.isSimilar(TextMatch.normalize($0.text), TextMatch.normalize($1.text), threshold: 0.85) }
    }

    /// Telefon ekranda yer değiştirdi mi (oyuncu elini oynattı, sohbeti kaydırdı).
    static func moved(_ a: GamePhone.Chat, _ b: GamePhone.Chat) -> Bool {
        zip(a.bubbles, b.bubbles).contains { abs($0.box.top - $1.box.top) > 0.015 || abs($0.box.left - $1.box.left) > 0.015 }
    }
}
