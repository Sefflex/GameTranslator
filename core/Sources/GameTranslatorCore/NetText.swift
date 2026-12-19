// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

// Windows'taki C# kodunun karakter kuralları (char.IsLetter, char.IsUpper, ToUpperInvariant, string.Length…): C# UTF-16
// kod birimiyle çalışır, büyük / küçük harf için yalnız Lu / Ll sınıfına bakar ve harf dönüşümünü birebir (tek karaktere
// tek karakter) yapar. Swift'in Character kuralları daha geniştir (ß → SS, İ → i̇); oyun profili, tuş ipuçları ve GTA 6
// yazı kuralları aynı kararı versin diye bu yardımcılar kullanılır (modül içi).

enum NetChar {
    static func category(_ unit: UInt16) -> Unicode.GeneralCategory? {
        Unicode.Scalar(unit)?.properties.generalCategory
    }

    /// C#: char.IsLetter (Lu, Ll, Lt, Lm, Lo). Vekil (surrogate) yarıları harf değildir.
    static func isLetter(_ unit: UInt16) -> Bool {
        switch category(unit) {
        case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter: return true
        default: return false
        }
    }

    /// C#: char.IsUpper (yalnız Lu).
    static func isUpper(_ unit: UInt16) -> Bool { category(unit) == .uppercaseLetter }

    /// C#: char.IsLower (yalnız Ll).
    static func isLower(_ unit: UInt16) -> Bool { category(unit) == .lowercaseLetter }

    /// C#: char.IsDigit (Nd).
    static func isDigit(_ unit: UInt16) -> Bool { category(unit) == .decimalNumber }

    /// C#: char.IsLetterOrDigit.
    static func isLetterOrDigit(_ unit: UInt16) -> Bool { isLetter(unit) || isDigit(unit) }

    /// C#: char.IsWhiteSpace.
    static func isWhiteSpace(_ unit: UInt16) -> Bool {
        switch unit {
        case 0x09...0x0D, 0x20, 0x85, 0xA0: return true
        default:
            switch category(unit) {
            case .spaceSeparator, .lineSeparator, .paragraphSeparator: return true
            default: return false
            }
        }
    }

    /// Birebir büyük harf (C#: char.ToUpperInvariant; `turkish` ise tr-TR: i → İ). Çok karakterli karşılığı olan
    /// harf (ß) olduğu gibi kalır.
    static func upper(_ unit: UInt16, turkish: Bool = false) -> UInt16 {
        if turkish {
            if unit == 0x69 { return 0x130 }
            if unit == 0x131 { return 0x49 }
        }
        guard let scalar = Unicode.Scalar(unit) else { return unit }
        let mapped = scalar.properties.uppercaseMapping.utf16
        return mapped.count == 1 ? mapped.first! : unit
    }

    /// Birebir küçük harf (C#: char.ToLowerInvariant; `turkish` ise tr-TR: I → ı, İ → i).
    static func lower(_ unit: UInt16, turkish: Bool = false) -> UInt16 {
        if turkish {
            if unit == 0x49 { return 0x131 }
            if unit == 0x130 { return 0x69 }
        }
        if unit == 0x130 { return 0x69 }
        guard let scalar = Unicode.Scalar(unit) else { return unit }
        let mapped = scalar.properties.lowercaseMapping.utf16
        return mapped.count == 1 ? mapped.first! : unit
    }
}

extension String {
    /// UTF-16 kod birimleri (C#'taki string'in karakterleri).
    var units: [UInt16] { Array(utf16) }

    /// UTF-16 kod birimlerinden metin.
    init(units: some Collection<UInt16>) {
        self = String(decoding: Array(units), as: UTF16.self)
    }

    /// C#: string.Length.
    var netLength: Int { utf16.count }

    /// C#: Trim() (char.IsWhiteSpace).
    var netTrimmed: String {
        let u = units
        var start = 0, end = u.count
        while start < end && NetChar.isWhiteSpace(u[start]) { start += 1 }
        while end > start && NetChar.isWhiteSpace(u[end - 1]) { end -= 1 }
        return String(units: u[start..<end])
    }

    /// C#: TrimStart().
    var netTrimmedStart: String {
        let u = units
        var start = 0
        while start < u.count && NetChar.isWhiteSpace(u[start]) { start += 1 }
        return String(units: u[start...])
    }

    /// C#: TrimEnd(chars).
    func netTrimEnd(_ chars: String) -> String {
        let set = Set(chars.utf16)
        let u = units
        var end = u.count
        while end > 0 && set.contains(u[end - 1]) { end -= 1 }
        return String(units: u[..<end])
    }

    /// C#: Split(' ', StringSplitOptions.RemoveEmptyEntries).
    var netWords: [String] { split(separator: " ", omittingEmptySubsequences: true).map(String.init) }

    /// C#: Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries): her türlü boşlukta bölünür.
    var netWhitespaceWords: [String] {
        var words: [String] = []
        var current: [UInt16] = []
        for unit in utf16 {
            if NetChar.isWhiteSpace(unit) {
                if !current.isEmpty { words.append(String(units: current)) }
                current.removeAll()
            } else {
                current.append(unit)
            }
        }
        if !current.isEmpty { words.append(String(units: current)) }
        return words
    }

    /// C#: ToUpperInvariant() / ToUpper(tr-TR) (birebir dönüşüm).
    func netUpper(turkish: Bool = false) -> String { String(units: utf16.map { NetChar.upper($0, turkish: turkish) }) }

    /// C#: ToLowerInvariant() / ToLower(tr-TR) (birebir dönüşüm).
    func netLower(turkish: Bool = false) -> String { String(units: utf16.map { NetChar.lower($0, turkish: turkish) }) }

    /// C#: string.Equals(a, b, StringComparison.OrdinalIgnoreCase).
    func netEqualsIgnoringCase(_ other: String) -> Bool { netUpper() == other.netUpper() }

    /// Harf sayısı (C#: Count(char.IsLetter)).
    var netLetterCount: Int { utf16.reduce(0) { $0 + (NetChar.isLetter($1) ? 1 : 0) } }

    /// Harfleri (C#: Where(char.IsLetter)).
    var netLetters: [UInt16] { utf16.filter(NetChar.isLetter) }

    /// İçinde küçük harf var mı (C#: Any(char.IsLower)).
    var netHasLower: Bool { utf16.contains(where: NetChar.isLower) }
}

extension Sequence {
    /// C#'taki OrderBy gibi kararlı sıralama: eşit anahtarlı öğeler ilk sıralarını korur.
    func netOrdered<Key: Comparable>(by key: (Element) -> Key) -> [Element] {
        enumerated().sorted { a, b in
            let ka = key(a.element), kb = key(b.element)
            return ka < kb || (ka == kb && a.offset < b.offset)
        }.map(\.element)
    }
}
