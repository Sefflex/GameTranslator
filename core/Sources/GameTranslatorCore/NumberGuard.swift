// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Çeviride sayıların (fiyat, uzaklık, saat, yüzde) değerini korur.
///
/// Önce normal çeviri yapılır; çeviri motorları sayıları çoğunlukla doğru yerelleştirir ("$1,250" → "1.250 dolar") ve bu
/// kabul edilir. İngilizcedeki bir değer çeviride kaybolmuş ya da değişmişse (Google, 2026-11-22: "124 ft" → "120 metre")
/// çeviri bir kez daha, sayılar yer tutucuyla korunarak istenir; o da tutmazsa kaybolan sayılar sona parantezle eklenir.
/// Sayıları baştan korumak dilbilgisini bozduğu için (Google: "3:45'e kadar" yerine "⟦1⟧ tarihine kadar") yalnız
/// gerektiğinde yapılır.
public enum NumberGuard {
    /// Yer tutucuyla korunmuş metin ve yerine konacak İngilizce parçalar.
    public struct Protected: Equatable, Sendable {
        public let text: String
        public let tokens: [String]
    }

    private static let unit = #"(?:\s?(?:ft|mi|km|m|mph|km/h|kg|lbs?|yd|in)\b)"#
    /// Sıra önemli: saat, para, birimli/yüzdeli sayı, yalın sayı.
    private static let tokenPattern = try! NSRegularExpression(pattern:
        #"\b\d{1,2}:\d{2}\b|[$€£]\d[\d,]*(?:\.\d+)?[KMB]?\b|%\d+(?:\.\d+)?|\b\d[\d,]*(?:\.\d+)?(?:%|"# + unit + #")?"#)
    private static let literalPattern = try! NSRegularExpression(pattern: #"\d{1,2}[:.]\d{2}(?!\d)|\d+(?:[.,]\d+)*"#)
    private static let placeholderPattern = try! NSRegularExpression(pattern: #"⟦\s*(\d+)\s*⟧"#)

    /// İngilizce metindeki sayısal parçalar, sırayla.
    public static func tokens(in english: String) -> [String] {
        matches(tokenPattern, in: english).map(\.text)
    }

    /// İngilizcedeki sayılardan çeviride aynı değerle bulunmayanlar (yerelleştirilmiş yazım kabul edilir).
    public static func missing(in translated: String, from english: String) -> [String] {
        var available = matches(literalPattern, in: translated).map { candidates($0.text) }
        var lost: [String] = []
        for token in tokens(in: english) where !isSmallBareNumber(token) {
            let wanted = values(ofToken: token)
            if let index = available.firstIndex(where: { !$0.isDisjoint(with: wanted) }) {
                available.remove(at: index)
            } else {
                lost.append(token)
            }
        }
        return lost
    }

    public static func protect(_ english: String) -> Protected {
        let found = matches(tokenPattern, in: english)
        var text = english
        for (index, match) in found.enumerated().reversed() {
            text.replaceSubrange(match.range, with: "⟦\(index)⟧")
        }
        return Protected(text: text, tokens: found.map(\.text))
    }

    /// Yer tutucuları İngilizce parçalarla değiştirir; biri bile eksikse nil.
    public static func restore(_ translated: String, _ protected: Protected) -> String? {
        let found = matches(placeholderPattern, in: translated)
        let indices = Set(found.compactMap { m -> Int? in
            guard let r = m.groups.first, let i = Int(translated[r]) else { return nil }
            return i
        })
        guard indices == Set(protected.tokens.indices) else { return nil }
        var text = translated
        for match in found.reversed() {
            guard let r = match.groups.first, let i = Int(translated[r]), protected.tokens.indices.contains(i) else { return nil }
            text.replaceSubrange(match.range, with: protected.tokens[i])
        }
        return text
    }

    /// Çeviriyi yapar ve sayıları denetler (bkz. tür açıklaması). Motor çeviri veremezse nil.
    public static func translate(_ english: String, using engine: (String) async -> String?) async -> String? {
        guard let first = await engine(english) else { return nil }
        let lost = missing(in: first, from: english)
        if lost.isEmpty { return first }
        let protected = protect(english)
        if let second = await engine(protected.text), let restored = restore(second, protected),
           missing(in: restored, from: english).isEmpty {
            return restored
        }
        return first + " (" + lost.joined(separator: ", ") + ")"
    }

    // MARK: - Değerler

    /// 0–12 arası birimsiz sayı: Türkçede çoğu zaman yazıyla çevrilir ("3 guys" → "üç adam"); denetlenmez.
    private static func isSmallBareNumber(_ token: String) -> Bool {
        guard token.allSatisfy(\.isNumber), let value = Int(token) else { return false }
        return value <= 12
    }

    /// Bir İngilizce parçanın karşılaştırılacak değerleri (saat için 12 saat farkı da kabul: "3:45 PM" → "15:45").
    private static func values(ofToken token: String) -> Set<String> {
        if let colon = token.firstIndex(of: ":"), let hour = Int(token[..<colon]) {
            let minutes = token[token.index(after: colon)...]
            return ["\(hour):\(minutes)", "\(hour + 12):\(minutes)"]
        }
        let digits = token.filter { $0.isNumber || $0 == "." || $0 == "," }
        guard let value = Double(digits.replacingOccurrences(of: ",", with: "")) else { return [] }
        return [key(value)]
    }

    /// Çevirideki bir sayının olası değerleri: hem Türkçe (1.250 = bin iki yüz elli, 1,5 = bir buçuk) hem İngilizce yazım.
    private static func candidates(_ literal: String) -> Set<String> {
        var out = Set<String>()
        if literal.count <= 5, let sep = literal.firstIndex(where: { $0 == ":" || $0 == "." }),
           let hour = Int(literal[..<sep]), hour < 24, literal[literal.index(after: sep)...].count == 2 {
            out.insert("\(hour):\(literal[literal.index(after: sep)...])")
        }
        if let turkish = Double(literal.replacingOccurrences(of: ".", with: "").replacingOccurrences(of: ",", with: ".")) { out.insert(key(turkish)) }
        if let english = Double(literal.replacingOccurrences(of: ",", with: "")) { out.insert(key(english)) }
        return out
    }

    private static func key(_ value: Double) -> String { String(format: "%.6g", value) }

    private struct Match { let text: String; let range: Range<String.Index>; let groups: [Range<String.Index>] }

    private static func matches(_ regex: NSRegularExpression, in text: String) -> [Match] {
        regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).compactMap { m in
            guard let range = Range(m.range, in: text) else { return nil }
            let groups = (1..<max(1, m.numberOfRanges)).compactMap { Range(m.range(at: $0), in: text) }
            return Match(text: String(text[range]), range: range, groups: groups)
        }
    }
}
