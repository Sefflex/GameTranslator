// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Konuşmacı adının oyundaki rengi (GTA 6'da her konuşmacının kendi rengi var; Windows: SpeakerColor): TV, OBS ve ikinci
/// ekran adı aynı renkte yazar (`SubtitleServer.sendSpeakerColors`, `SubtitleFrames.speakers`).
public enum SpeakerColor {
    /// Satırın "Ad:" kısmındaki harf piksellerinin ortanca rengi ("rgb(r, g, b)"). Harf pikseli: parlak ve yanında koyu
    /// kenarı olan piksel. Ad kısmının yeri harf sayısına göre tahmin edilir. Ad yoksa, yeterince harf pikseli
    /// bulunmazsa ya da renk griye yakınsa (beyaz ad) nil.
    /// - Parameter line: Satırın karedeki yeri (kareye oranla).
    public static func measure(_ frame: PixelImage, line: TextBox, text: String) -> String? {
        // C#'taki IndexOf(':') ve Length: UTF-16 sırası.
        guard let colon = text.units.firstIndex(of: 0x3A), colon >= 2 else { return nil }
        let share = (Double(colon) + 0.5) / Double(max(1, text.netLength))
        let left = line.left, right = line.left + (line.right - line.left) * share
        let x0 = Int(left * Double(frame.width)), x1 = Int(right * Double(frame.width))
        let y0 = Int(line.top * Double(frame.height)), y1 = Int(line.bottom * Double(frame.height))
        if x1 - x0 < 6 || y1 - y0 < 4 { return nil }
        var reds: [Int] = [], greens: [Int] = [], blues: [Int] = []
        var total = 0
        var y = y0
        while y < y1 {
            // Her ikinci sütun yeter.
            var x = x0
            while x < x1 {
                if x >= 0 && y >= 0 && x < frame.width && y < frame.height {
                    total += 1
                    let r = frame.red(x, y), g = frame.green(x, y), b = frame.blue(x, y)
                    if max(r, g, b) >= 120 && insideStroke(frame, x, y) {
                        reds.append(r)
                        greens.append(g)
                        blues.append(b)
                    }
                }
                x += 2
            }
            y += 1
        }
        // Harf pikseli bakılanların %3'ünden azsa ölçüm güvenilmez.
        if total == 0 || reds.count * 100 < total * 3 { return nil }
        reds.sort()
        greens.sort()
        blues.sort()
        let middle = reds.count / 2
        let red = reds[middle], green = greens[middle], blue = blues[middle]
        if max(red, green, blue) - min(red, green, blue) < 28 { return nil }
        return "rgb(\(red), \(green), \(blue))"
    }

    /// Piksel harfin içinde mi: iki yanında (soldan ve sağdan ya da üstten ve alttan) dört piksel içinde koyu kenar var.
    private static func insideStroke(_ frame: PixelImage, _ x: Int, _ y: Int) -> Bool {
        (dark(frame, x, y, -1, 0) && dark(frame, x, y, 1, 0)) || (dark(frame, x, y, 0, -1) && dark(frame, x, y, 0, 1))
    }

    private static func dark(_ frame: PixelImage, _ x: Int, _ y: Int, _ dx: Int, _ dy: Int) -> Bool {
        for step in 1...4 {
            let px = x + dx * step, py = y + dy * step
            if px < 0 || py < 0 || px >= frame.width || py >= frame.height { return false }
            if max(frame.red(px, py), frame.green(px, py), frame.blue(px, py)) < 80 { return true }
        }
        return false
    }

    /// İki ölçüm aynı renk mi (her kanalda en çok 40 fark): ad bir kez yanlış ölçülürse renk değişmesin. Okunamayan
    /// ölçüm (Windows'ta hata verir) aynı sayılmaz.
    public static func similar(_ a: String, _ b: String) -> Bool {
        guard let first = parse(a), let second = parse(b) else { return false }
        return abs(first[0] - second[0]) <= 40 && abs(first[1] - second[1]) <= 40 && abs(first[2] - second[2]) <= 40
    }

    private static func parse(_ text: String) -> [Int]? {
        let parts = text.replacingOccurrences(of: "rgb(", with: "").replacingOccurrences(of: ")", with: "")
            .split(separator: ",", omittingEmptySubsequences: false)
            .map { Int(String($0).netTrimmed) }
        guard parts.count == 3, !parts.contains(where: { $0 == nil }) else { return nil }
        return parts.compactMap { $0 }
    }
}
