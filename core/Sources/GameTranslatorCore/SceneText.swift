// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Altyazı bölgesine düşen sahne yazıları (tabela, plaka, dükkân adı; Windows: SceneText): ortadan uzak, büyük harfli,
/// kısa ve cümle gibi bitmeyen yazılar puan toplar; eşiği geçen satır altyazı sayılmaz.
public enum SceneText {
    /// Sahne yazısı sayılmak için gereken en az puan.
    public static let threshold = 3

    /// Plaka: "ABC 123", "12-XYZ".
    private static let plate = Patterns.make(#"^(?:[A-Z]{1,4}[ -]?\d{2,4}[A-Z]?|\d{1,4}[ -]?[A-Z]{2,4})$"#)

    /// Konuşmacı etiketiyle başlayan satır ("Lucia: ...") her zaman altyazıdır.
    private static let speakerLabel = Patterns.make(#"^\s*[A-Z][\w&.' -]{0,29}:\s"#)

    /// Sahne yazısı puanı: yatay ortası ekran ortasından %12'den uzaksa +2, tamamı büyük harf ve en çok üç sözcükse +2,
    /// plakaysa +2, en çok iki sözcük ve cümle gibi bitmiyorsa +1.
    public static func score(_ text: String, centerX: Double?) -> Int {
        let trimmed = text.netTrimmed
        let words = trimmed.netWords
        let letters = trimmed.netLetters
        var score = 0
        if let x = centerX, abs(x - 0.5) > 0.12 { score += 2 }
        if letters.count >= 2 && letters.allSatisfy(NetChar.isUpper) && words.count <= 3 { score += 2 }
        if Patterns.matches(plate, trimmed) { score += 2 }
        if words.count <= 2 && !SubtitleStabilizer.endsSentence(trimmed) { score += 1 }
        return score
    }

    /// Satır sahne yazısı mı; konuşmacı etiketli ya da beş ve daha çok sözcüklü küçük harfli satır asla değildir.
    public static func isScene(_ text: String, centerX: Double?) -> Bool {
        let trimmed = text.netTrimmed
        if Patterns.matches(speakerLabel, trimmed) { return false }
        if trimmed.netWords.count >= 5 && trimmed.netHasLower { return false }
        return score(trimmed, centerX: centerX) >= threshold
    }

    /// Okumadan sahne yazılarını atar; satırın yatay ortası `area` içindeki yerinden hesaplanır.
    public static func without(_ reading: Reading, in area: TextBox) -> Reading {
        let kept = reading.lines.filter { line in
            let centerX = line.box.map { box -> Double in
                let placed = box.placed(in: area)
                return (placed.left + placed.right) / 2
            }
            return !isScene(line.text, centerX: centerX)
        }
        return kept.count == reading.lines.count ? reading : Reading(lines: kept)
    }
}
