// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Düğme simgeleri ve renkli parçalar çıkarılmış satır: simgeler "{1}", renkli parçalar "<c1>…</c1>" yer tutucusuyla
/// çeviriye gider, çeviriden sonra `fill` ile yerlerine geri konur (Windows: LineTemplate.cs).
public struct LineTemplate: Hashable, Sendable {
    public var plain: String
    public var icons: [String]
    public var colors: [String]

    public init(plain: String, icons: [String], colors: [String]) {
        self.plain = plain
        self.icons = icons
        self.colors = colors
    }

    /// Okumadaki renkli parça: "⁅#rrggbb|yazı⁆".
    private static let coloredPart = try! NSRegularExpression(pattern: "⁅(#[0-9a-fA-F]{6})\\|([^⁆]*)⁆")
    private static let iconSlot = try! NSRegularExpression(pattern: "\\{(\\d+)\\}")
    private static let colorSpan = try! NSRegularExpression(pattern: "<c(\\d+)>(.*?)</c\\1>")
    private static let spaces = try! NSRegularExpression(pattern: " {2,}")

    /// Yer tutucular atılmış düz yazı: önbellek ve karşılaştırma anahtarı.
    public var key: String {
        let text = Regexes.replace(Self.colorSpan, in: plain) { match, ns in Regexes.group(match, 2, in: ns) }
        var key = ""
        for word in text.split(separator: " ").map(String.init) {
            let bare = Regexes.replace(Self.iconSlot, in: word, with: "")
            // Yalnız yer tutucudan oluşan sözcük atlanır.
            if !Patterns.matches(Self.iconSlot, word) || !bare.isEmpty {
                key += (key.isEmpty ? "" : " ") + bare
            }
        }
        return key
    }

    /// Satırdaki renkli parçaları ve düğme simgelerini numaralı yer tutuculara çevirir ("O" / "X" harf kalır).
    public static func strip(_ text: String) -> LineTemplate {
        var colors: [String] = []
        let plain = Regexes.replace(coloredPart, in: text) { match, ns in
            colors.append(Regexes.group(match, 1, in: ns))
            return "<c\(colors.count)>\(Regexes.group(match, 2, in: ns))</c\(colors.count)>"
        }
        var icons: [String] = []
        let tokens = plain.split(separator: " ").map(String.init).map { token -> String in
            if !ButtonPrompts.isIcon(token) || token == "O" || token == "X" { return token }
            icons.append(token)
            return "{\(icons.count)}"
        }
        return LineTemplate(plain: tokens.joined(separator: " "), icons: icons, colors: colors)
    }

    /// Çevrilmiş kalıba simgeleri ve renkleri geri koyar; çevirinin bozduğu ya da uydurduğu numaralar atılır, renkli
    /// parçanın rengi kaybolursa yazısı kalır.
    public func fill(_ translatedTemplate: String) -> String {
        let withIcons = Regexes.replace(Self.iconSlot, in: translatedTemplate) { match, ns in
            guard let n = Int(Regexes.group(match, 1, in: ns)), n >= 1, n <= icons.count else { return "" }
            return icons[n - 1]
        }
        let withColors = Regexes.replace(Self.colorSpan, in: withIcons) { match, ns in
            let inner = Regexes.group(match, 2, in: ns)
            guard let n = Int(Regexes.group(match, 1, in: ns)), n >= 1, n <= colors.count else { return inner }
            return "⁅\(colors[n - 1])|\(inner)⁆"
        }
        return Regexes.replace(Self.spaces, in: withColors, with: " ").netTrim()
    }
}
