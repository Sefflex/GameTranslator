// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GTA 6 ekranındaki yazılara özel kurallar (Windows: Profiles/Gta6Text): navigasyon yönergeleri, telefon kartları,
/// ipucu kutusu.
public enum Gta6Text {
    private static let directions = try! NSRegularExpression(
        pattern: #"^\s*((make\s+a\s+)?u-?turn|(turn|keep|bear|exit)\s+(left|right)|(in\s+)?\d+([.,]\d+)?\s*(ft|mi|yd|km|m)\b)"#,
        options: [.caseInsensitive])
    // Windows'ta bu iki desen büyük / küçük harfe bakmadan, sistemin kültürüyle eşleşir (RegexOptions.CultureInvariant
    // yok); Türkçe sistemde "I" yalnız "ı" ile, "i" yalnız "İ" ile eşleşir ("MISSED CALL" arama kartı sayılmaz). Aynı
    // karar için metin Türkçe kurallarla küçültülür ve küçük harfli desenle aranır (birebir dönüşüm: yerler değişmez).
    private static let directionWords = Patterns.make(#"\b(left|right|then|in|\d+([.,]\d+)?\s*(ft|mi|yd|km|m))\b"#)
    private static let duration = Patterns.make(#"(?<!\d)\d{1,2}:\d{2}(?!\d)"#)
    /// "Calling|Incoming call|Call ended|Missed call" (büyük/küçük harf duyarsız, İngilizce kurallarla; Türkçe sistemde de).
    private static let callState = Patterns.make(#"\b(calling|incoming call|call ended|missed call)\b"#)

    /// Navigasyonun sesli yönergesi ("Turn left", "In 500 ft keep right", "Make a U-turn"): yönerge kalıbıyla başlar ve
    /// yön, mesafe, "then" dışında en çok iki harf kalır.
    public static func isDirections(_ line: String) -> Bool {
        let ns = line as NSString
        guard let match = directions.firstMatch(in: line, range: NSRange(location: 0, length: ns.length)) else { return false }
        let rest = ns.substring(from: match.range.length)
        let lowered = invariantFolded(rest)
        let kept = NSMutableString(string: rest)
        for found in directionWords.matches(in: lowered, range: NSRange(location: 0, length: (lowered as NSString).length)).reversed() {
            kept.deleteCharacters(in: found.range)
        }
        return (kept as String).netLetterCount <= 2
    }

    /// Mesaj kartında küçük harf içermeyen satır (saat, büyük harfli başlık, simge) konuşma değildir.
    public static func isMessageCardNoise(_ line: String) -> Bool {
        let letters = line.netLetters
        return letters.isEmpty || letters.allSatisfy { !NetChar.isLower($0) }
    }

    /// Satırın başında simgeden okunmuş tek küçük harf ya da iki karakterlik işaret varsa ("e Jason", "@ Lucia") atılır;
    /// ardından büyük harfle başlayan bir sözcük gelmelidir. "$" simge sayılmaz.
    public static func withoutLeadingIcon(_ line: String) -> String {
        let words = line.netWords
        guard words.count >= 2, NetChar.isUpper(words[1].utf16.first!) else { return line }
        let icon = words[0].units
        let single = icon.count == 1 && NetChar.isLower(icon[0])
        let mark = icon.count <= 2 && !icon.contains(where: NetChar.isLetterOrDigit) && words[0] != "$"
        guard single || mark else { return line }
        return words.dropFirst().joined(separator: " ")
    }

    /// Telefon arama kartı: en çok iki satır; ya kısa bir yazının yanında süre ("Lucia 0:42") ya da arama durumu
    /// ("Calling", "Call ended") taşır.
    /// .NET'in `IgnoreCase | CultureInvariant` eşleşmesi gibi küçültür: "I" ile "i" aynı harftir, Türkçenin "İ" ve "ı"sı
    /// ise "i" sayılmaz (eşleşmesinler diye harf olmayan bir işarete çevrilir; uzunluk değişmez).
    static func invariantFolded(_ text: String) -> String {
        String(String.UnicodeScalarView(text.unicodeScalars.map { $0 == "İ" || $0 == "ı" ? "\u{FFFD}" : $0 })).netLower(turkish: false)
    }

    public static func isCallCard(_ reading: Reading) -> Bool {
        guard (1...2).contains(reading.lines.count) else { return false }
        let text = reading.lines.map(\.text).joined(separator: " ")
        return Patterns.matches(duration, text) && text.netLetterCount <= 24 || Patterns.matches(callState, invariantFolded(text))
    }

    /// Mesajı gönderenin adı: 2–30 karakter, noktalamasız, bir ile dört sözcük; her sözcük büyük harfle başlar ("&"
    /// olabilir) ve tamamı büyük harf değildir.
    public static func isSenderName(_ paragraph: String) -> Bool {
        let text = paragraph.netTrimmed
        guard (2...30).contains(text.netLength), !text.utf16.contains(where: { Array(".,!?:;…\"$".utf16).contains($0) }) else { return false }
        let words = text.netWords
        return (1...4).contains(words.count) && words.allSatisfy { $0 == "&" || NetChar.isUpper($0.utf16.first!) } && text.netHasLower
    }

    /// Yardım kutusunun asıl metni: üç harften kısa satırlar atılır, satırlar aralarındaki boşluğa göre (ortanca satır
    /// yüksekliğinin 1,8 katı) bloklara ayrılır ve en çok sözcüklü blok alınır. Yeterince sözcük yoksa boş okuma döner.
    public static func tipBlock(_ reading: Reading) -> Reading {
        let reading = joinedRows(reading)
        let lines = reading.lines.filter { $0.text.netLetterCount >= 3 }
        if lines.contains(where: { $0.box == nil }) { return words(lines) >= 4 ? Reading(lines: lines) : .empty }
        let heights = lines.map { $0.box!.bottom - $0.box!.top }.sorted()
        guard !heights.isEmpty else { return .empty }
        let height = heights[heights.count / 2]
        var blocks: [[TextLine]] = []
        for line in lines.netOrdered(by: { $0.box!.top }) {
            if let last = blocks.last, line.box!.top - last.map({ $0.box!.bottom }).max()! <= height * 1.8 {
                blocks[blocks.count - 1].append(line)
                continue
            }
            blocks.append([line])
        }
        // C#'taki MaxBy gibi: eşitlikte ilk blok.
        var best: [TextLine]?
        for block in blocks where best == nil || words(block) > words(best!) { best = block }
        guard let best, words(best) >= 4, best.contains(where: { words([$0]) >= 3 }) else { return .empty }
        return best.count == reading.lines.count ? reading : Reading(lines: best)
    }

    /// Yazı tanımanın parçaladığı satırları birleştirir: dikey ortası aynı satır yüksekliği içinde kalan parçalar soldan
    /// sağa tek satır olur.
    static func joinedRows(_ reading: Reading) -> Reading {
        guard reading.lines.count >= 2, !reading.lines.contains(where: { $0.box == nil }) else { return reading }
        var rows: [[TextLine]] = []
        for line in reading.lines.netOrdered(by: { $0.box!.top }) {
            let box = line.box!
            let middle = (box.top + box.bottom) / 2
            if let index = rows.firstIndex(where: { row in
                let first = row[0].box!
                return abs((first.top + first.bottom) / 2 - middle) < (first.bottom - first.top) / 2
            }) {
                rows[index].append(line)
            } else {
                rows.append([line])
            }
        }
        if rows.count == reading.lines.count { return reading }
        return Reading(lines: rows.map { row in
            let parts = row.netOrdered(by: { $0.box!.left })
            let box = parts.dropFirst().reduce(parts[0].box!) { $0.union($1.box!) }
            return TextLine(parts.map { $0.text.netTrimmed }.joined(separator: " "), box: box)
        })
    }

    /// En az iki harfli sözcüklerin sayısı.
    private static func words(_ lines: [TextLine]) -> Int {
        lines.reduce(0) { total, line in total + line.text.netWords.filter { $0.netLetterCount >= 2 }.count }
    }
}
