// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Tuş çubuğundaki bir komutun Türkçesi ve ekrandaki yeri (0–1; Windows: ButtonHint). `above`: aynı satırdaki birden
/// çok komuttan biri. `english`: sözlükte olmayan seçenek yazısı, olduğu gibi (çevirisi uygulamada yapılır).
public struct ButtonHint: Equatable, Sendable {
    public var text: String
    public var box: TextBox
    public var above: Bool
    public var english: String?

    public init(text: String, box: TextBox, above: Bool = false, english: String? = nil) {
        self.text = text
        self.box = box
        self.above = above
        self.english = english
    }
}

/// Ekranın sağ altındaki tuş çubuğu ("SET DESTINATION ✕  BACK ○"; Windows: ButtonHints): büyük harfli komutlar
/// `UiPrompts` sözlüğünden Türkçeleştirilip yerlerinde gösterilir.
public enum ButtonHints {
    /// Tuş çubuğunun okunduğu bölge: ekranın sağ alt köşesi (karenin kenarlarına oranla).
    public static let area = TextBox(left: 0.66, top: 0.45, right: 1.0, bottom: 1.0)

    private static let capitalWords = Patterns.make(#"[A-Z][A-Z0-9]*(?:\s+[A-Z][A-Z0-9]*)*"#)
    private static let nonSpace = Patterns.make(#"\S+"#)

    /// `area` okumasındaki komutlar, yukarıdan aşağı. Yalnız bölgenin sağ kısmındaki (0,7'den sağa uzanan) ve harflerinin
    /// en az %80'i büyük olan satırlara bakılır. Sözlükte olmayan seçenek yazıları yalnız içlerinden biri soru soruyorsa
    /// ("?") eklenir. Okumanın kutuları `area`ya göredir; ipuçlarının kutuları karenin tamamına göre döner.
    public static func find(_ reading: Reading) -> [ButtonHint] {
        var hints: [ButtonHint] = []
        var choices: [ButtonHint] = []
        let width = area.right - area.left
        let height = area.bottom - area.top
        for line in reading.lines {
            guard let box = line.box, box.right >= 0.7 else { continue }
            let text = line.text
            let letters = text.netLetters
            if letters.isEmpty || letters.filter(NetChar.isUpper).count * 10 < letters.count * 8 { continue }
            let found = commands(text)
            if found.count <= 1 {
                let placed = TextBox(left: area.left + box.left * width, top: area.top + box.top * height,
                                     right: area.left + box.right * width, bottom: area.top + box.bottom * height)
                if let command = command(text) {
                    hints.append(ButtonHint(text: command.netUpper(turkish: true), box: placed))
                    continue
                }
                if let choice = choiceText(text) { choices.append(ButtonHint(text: choice, box: placed, english: choice)) }
                continue
            }
            // Aynı satırda birden çok komut: her biri satırdaki yerinden başlar.
            for (turkish, start) in found {
                let at = Double(start) / Double(max(1, text.netLength))
                let left = box.left + (box.right - box.left) * at
                hints.append(ButtonHint(text: turkish.netUpper(turkish: true),
                                        box: TextBox(left: area.left + left * width, top: area.top + box.top * height,
                                                     right: area.left + box.right * width, bottom: area.top + box.bottom * height),
                                        above: true))
            }
        }
        if choices.contains(where: { $0.english!.contains("?") }) { hints += choices }
        return hints.netOrdered(by: { $0.box.top })
    }

    /// Seçenek yazısı: sondaki ve baştaki tek harfli parçalar (simgeden okunmuş) atılır; sondaki "?" kalır, baştaki rakam
    /// kalır. Üç harfli bir sözcük kalmazsa nil.
    static func choiceText(_ text: String) -> String? {
        var words = text.netWords
        while let last = words.last, last.netLetterCount <= 1, !last.contains("?") { words.removeLast() }
        while let first = words.first, first.netLetterCount <= 1, !NetChar.isDigit(first.utf16.first!) { words.removeFirst() }
        let choice = words.joined(separator: " ")
        return choice.split(separator: " ", omittingEmptySubsequences: false).contains { String($0).netLetterCount >= 3 } ? choice : nil
    }

    /// Satırdaki ilk tanınan komutun Türkçesi. Büyük harfli sözcük öbeği olduğu gibi, sonundaki tek harf (simgeden
    /// okunmuş) atılarak ya da son karakteri kırpılarak sözlükte aranır.
    public static func command(_ text: String) -> String? {
        let ns = text as NSString
        for match in capitalWords.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
            let words = ns.substring(with: match.range).netTrimmed
            if let whole = UiPrompts.lookup(words) { return whole }
            let units = words.units
            if let space = units.lastIndex(of: 0x20), space > 0, units.count - space - 1 <= 1,
               let withoutLetter = UiPrompts.lookup(String(units: units[..<space])) {
                return withoutLetter
            }
            if units.count > 3, let trimmed = UiPrompts.lookup(String(units: units.dropLast())) { return trimmed }
        }
        return nil
    }

    /// Satırdaki bütün komutlar ve başladıkları karakter (UTF-16 sırası, C#'taki gibi): büyük harfli sözcükler soldan
    /// sağa, en uzun (en çok üç sözcük) eşleşme önce denenerek sözlükte aranır.
    public static func commands(_ text: String) -> [(turkish: String, start: Int)] {
        let ns = text as NSString
        var words: [(word: String, start: Int)] = []
        for match in capitalWords.matches(in: text, range: NSRange(location: 0, length: ns.length)) {
            let value = ns.substring(with: match.range)
            let inner = value as NSString
            for word in nonSpace.matches(in: value, range: NSRange(location: 0, length: inner.length)) {
                words.append((inner.substring(with: word.range), match.range.location + word.range.location))
            }
        }
        var found: [(turkish: String, start: Int)] = []
        var i = 0
        while i < words.count {
            var matched = false
            var count = min(3, words.count - i)
            while count >= 1 && !matched {
                if let turkish = UiPrompts.lookup(words[i..<(i + count)].map(\.word).joined(separator: " ")) {
                    found.append((turkish, words[i].start))
                    i += count
                    matched = true
                }
                count -= 1
            }
            if !matched { i += 1 }
        }
        return found
    }

    /// İki çubuk aynı mı: aynı komutlar, yerleri %2'den az oynamış.
    public static func same(_ a: [ButtonHint], _ b: [ButtonHint]) -> Bool {
        a.count == b.count && zip(a, b).allSatisfy { first, second in
            first.text == second.text && abs(first.box.top - second.box.top) < 0.02 && abs(first.box.left - second.box.left) < 0.02
        }
    }
}
