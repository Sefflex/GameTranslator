// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GTA 6'daki telefonun ekranını yazılardan değil pikselden bulur (Windows: PhoneScreen.cs; aynı kurallar). Telefon
/// ekranı oyun görüntüsünde açık renkli (beyaz/kırık beyaz), az doygun, dik duran bir dikdörtgendir; çevresinde koyu
/// telefon gövdesi vardır. Kare `cell` piksellik hücrelere bölünür (1080p'ye göre ölçeklenir), her hücrenin açıklığı
/// ölçülür ve açık hücrelerin bağlı kümeleri (blob) aranır. Küme önce en sıkı eşikle (175) aranır; bulunamazsa eşik adım
/// adım düşürülür (gölgede ya da gece sahnesinde ekran daha koyu görünür).
///
/// Bir kümenin telefon sayılması için: dik dikdörtgen biçimi, satırlarının çoğunun dolu olması, karenin kenarına
/// değmemesi, düşük eşikte çevresinden belirgin açık olması, telefon boyu/yeri (`phoneShaped`), iki yanında koyu gövde
/// (`framed`) ve içinin bir arayüz gibi görünmesi (düz zemin üstünde koyu yazı satırları).
///
/// Kutular kareye göre oranlardır (`TextBox`; Windows'taki CropRegion'ın karşılığı).
public enum PhoneScreen {
    /// Hücre boyu, 1080p karede piksel.
    private static let cell = 6

    /// Açık hücre eşikleri, sıkıdan gevşeğe; ilk tutan eşiğin sonucu alınır.
    private static let levels = [175, 130, 100, 75]

    /// Bir aramanın sonucu ve tanılaması.
    public struct Search: Sendable {
        /// Telefon ekranının karedeki yeri (oranlarla) ya da telefon yoksa nil.
        public var screen: TextBox?
        /// Telefona en çok benzeyip elenen adayın nedeni (tanılama: günlük ve ayar ekranı için; Windows: LastRejection).
        public var rejection: String?
        /// İstenmişse elenen her aday nedeniyle (Windows: Trace); çok küçük kümeler (200 hücreden az) yazılmaz.
        public var trace: [String]
    }

    /// Telefon ekranının karedeki yeri (oranlarla) ya da telefon yoksa nil.
    public static func find(_ image: PixelImage) -> TextBox? { search(image).screen }

    /// `find` ile aynı arama, tanılamasıyla. `trace` açıksa elenen adaylar da yazılır.
    public static func search(_ image: PixelImage, trace: Bool = false) -> Search {
        let cell = max(2, Self.cell * image.height / 1080)
        let columns = image.width / cell
        let rows = image.height / cell
        var context = Context(image: image, pixels: image.pixels, cell: cell, columns: columns, rows: rows, tracing: trace)
        if columns < 16 || rows < 16 { return Search(screen: nil, rejection: nil, trace: []) }
        context.level = cellLevels(context)
        context.bubble = bubbleCells(context)
        for threshold in levels {
            if let screen = findAt(&context, threshold: threshold) {
                return Search(screen: screen, rejection: context.rejection, trace: context.trace)
            }
        }
        return Search(screen: nil, rejection: context.rejection, trace: context.trace)
    }

    /// Bir aramanın ortak durumu (Windows'ta iş parçacığına özel durağan alanlar).
    private struct Context {
        let image: PixelImage
        let pixels: [UInt32]
        let cell: Int
        let columns: Int
        let rows: Int
        let tracing: Bool
        var level: [Int] = []
        /// Mavi (giden mesaj) balon hücreleri. Mavi balonlar açık hücre sayılmaz; ekranı bölmesinler diye küme bunların
        /// üstünden uzatılır (`extendThroughBubbles`).
        var bubble: [Bool] = []
        var rejection: String?
        var trace: [String] = []

        init(image: PixelImage, pixels: [UInt32], cell: Int, columns: Int, rows: Int, tracing: Bool) {
            self.image = image
            self.pixels = pixels
            self.cell = cell
            self.columns = columns
            self.rows = rows
            self.tracing = tracing
        }

        /// Hücre birimindeki bir adayı eleme nedeniyle izlemeye yazar; çok küçük kümeler (200 hücreden az) yazılmaz.
        mutating func why(_ reason: String, _ threshold: Int, _ left: Int, _ top: Int, _ right: Int, _ bottom: Int, _ count: Int) {
            if !tracing || count < 200 { return }
            let w = Double(image.width), h = Double(image.height)
            let x0 = NetMath.fixed(Double(left * cell) * 100.0 / w, 0)
            let x1 = NetMath.fixed(Double((right + 1) * cell) * 100.0 / w, 0)
            let y0 = NetMath.fixed(Double(top * cell) * 100.0 / h, 0)
            let y1 = NetMath.fixed(Double((bottom + 1) * cell) * 100.0 / h, 0)
            let filled = NetMath.fixed(Double(count) * 100.0 / Double((right - left + 1) * (bottom - top + 1)), 0)
            trace.append("  eşik \(threshold): \(reason) x%\(x0)-\(x1) y%\(y0)-\(y1) dolu \(filled)%")
        }
    }

    /// Pikselin R, G, B kanalları (Windows'taki BGRA bayt sırasının karşılığı; dizin y·genişlik + x).
    @inline(__always) private static func channels(_ pixels: [UInt32], _ index: Int) -> (r: Int, g: Int, b: Int) {
        let p = pixels[index]
        return (Int((p >> 16) & 0xFF), Int((p >> 8) & 0xFF), Int(p & 0xFF))
    }

    /// Parlaklık (Windows: (R·3 + G·6 + B) / 10, tamsayı).
    @inline(__always) private static func luma(_ pixels: [UInt32], _ index: Int) -> Int {
        let c = channels(pixels, index)
        return (c.r * 3 + c.g * 6 + c.b) / 10
    }

    /// Her hücrenin açıklığı: dört köşesinden ve ortasından beş örnek alınır; az doygun (gri/beyaz) ya da sıcak beyaz
    /// örneklerin en koyu kanalı sayılır. En az üç böyle örnek yoksa hücre -1 (renkli: ekran değil). Değer, örneklerin
    /// üçüncü en açığıdır: hücreye düşen tek bir yazı pikseli hücreyi koyu göstermez.
    private static func cellLevels(_ context: Context) -> [Int] {
        let cell = context.cell, columns = context.columns, rows = context.rows, width = context.image.width
        let pixels = context.pixels
        var level = [Int](repeating: 0, count: columns * rows)
        let samples = [(1, 1), (cell - 2, 1), (1, cell - 2), (cell - 2, cell - 2), (cell / 2, cell / 2)]
        var values = [Int](repeating: 0, count: 5)
        for row in 0..<rows {
            for column in 0..<columns {
                var count = 0
                for (dx, dy) in samples {
                    let (r, g, b) = channels(pixels, (row * cell + dy) * width + column * cell + dx)
                    let low = min(r, min(g, b))
                    if max(r, max(g, b)) - low <= 30 || warmWhite(r, g, b) {
                        values[count] = low
                        count += 1
                    }
                }
                if count < 3 {
                    level[row * columns + column] = -1
                    continue
                }
                let sorted = values[0..<count].sorted()
                level[row * columns + column] = sorted[count - 3]
            }
        }
        return level
    }

    /// Sıcak (sarımsı) beyaz: oyun ekranı sarı ışıkta ya da gece filtresinde bu tonu alır.
    public static func warmWhite(_ r: Int, _ g: Int, _ b: Int) -> Bool { r >= g && g >= b && r - b <= 50 && b >= 120 }

    /// Mavi balon hücreleri: beş örnekten en az üçü belirgin mavi (B ≥ 110, B − R ≥ 25, B ≥ G).
    private static func bubbleCells(_ context: Context) -> [Bool] {
        let cell = context.cell, columns = context.columns, rows = context.rows, width = context.image.width
        let pixels = context.pixels
        var blue = [Bool](repeating: false, count: columns * rows)
        let samples = [(1, 1), (cell - 2, 1), (1, cell - 2), (cell - 2, cell - 2), (cell / 2, cell / 2)]
        for row in 0..<rows {
            for column in 0..<columns {
                var count = 0
                for (dx, dy) in samples {
                    let (r, g, b) = channels(pixels, (row * cell + dy) * width + column * cell + dx)
                    if b >= 110 && b - r >= 25 && b >= g { count += 1 }
                }
                blue[row * columns + column] = count >= 3
            }
        }
        return blue
    }

    /// Mavi balonlar açık hücre sayılmadığından ekran kümesi balonda kesilebilir. Küme, satırlarının en az %60'ı açık ya
    /// da mavi olduğu sürece aşağı ve yukarı (en çok kendi boyu kadar) uzatılır.
    private static func extendThroughBubbles(_ blob: Blob, _ light: [Bool], _ context: Context) {
        let blue = context.bubble
        let columns = context.columns, rows = context.rows
        if blue.count != light.count { return }
        let left = blob.left
        let right = blob.right
        let width = right - left + 1
        let height = blob.bottom - blob.top + 1
        func rowFits(_ r: Int) -> Bool {
            var filled = 0
            for c in left...right where light[r * columns + c] || blue[r * columns + c] { filled += 1 }
            return filled * 10 >= width * 6
        }
        for _ in 0..<height {
            if blob.bottom + 1 >= rows - 1 || !rowFits(blob.bottom + 1) { break }
            blob.add(blob.bottom + 1, left, right)
        }
        for _ in 0..<height {
            if blob.top - 1 <= 0 || !rowFits(blob.top - 1) { break }
            blob.add(blob.top - 1, left, right)
        }
    }

    /// Bir eşikte telefonu arar: açık hücrelerin dört komşulu kümeleri bulunur, alt alta duran ve genişlikleri tutan
    /// kümeler birleştirilir (ekrandaki yatay bir şerit, ör. başlık çubuğu ya da balon, ekranı ikiye bölebilir), sonra
    /// en büyük uygun küme seçilir.
    private static func findAt(_ context: inout Context, threshold: Int) -> TextBox? {
        let level = context.level
        let columns = context.columns, rows = context.rows, cell = context.cell
        let image = context.image
        let light = level.map { $0 >= threshold }

        var visited = [Bool](repeating: false, count: level.count)
        var queue: [Int] = []
        var blobs: [Blob] = []
        for start in 0..<light.count {
            if !light[start] || visited[start] { continue }
            let blob = Blob(rows: rows)
            visited[start] = true
            queue.removeAll(keepingCapacity: true)
            queue.append(start)
            var head = 0
            while head < queue.count {
                let i = queue[head]
                head += 1
                let r = i / columns
                let c = i % columns
                blob.add(r, c)
                if c > 0 && !visited[i - 1] && light[i - 1] {
                    visited[i - 1] = true
                    queue.append(i - 1)
                }
                if c < columns - 1 && !visited[i + 1] && light[i + 1] {
                    visited[i + 1] = true
                    queue.append(i + 1)
                }
                if r > 0 && !visited[i - columns] && light[i - columns] {
                    visited[i - columns] = true
                    queue.append(i - columns)
                }
                if r < rows - 1 && !visited[i + columns] && light[i + columns] {
                    visited[i + columns] = true
                    queue.append(i + columns)
                }
            }
            if blob.count >= 20 { blobs.append(blob) }
        }

        // Birleştirme: alttaki küme üsttekiyle en az %80 yatay örtüşür, aradaki boşluk ekran boyunun %15'ini aşmaz,
        // dar olan genişin en az %60'ı kadardır ve üstteki küme karenin en üst yirmide birinde değildir (oyun göstergeleri).
        let gap = max(2, rows * 15 / 100)
        var merged = true
        while merged {
            merged = false
            var i = 0
            while i < blobs.count && !merged {
                var j = 0
                while j < blobs.count && !merged {
                    defer { j += 1 }
                    if i == j { continue }
                    let upper = blobs[i]
                    let lower = blobs[j]
                    if lower.top < upper.top { continue }
                    let overlap = min(upper.right, lower.right) - max(upper.left, lower.left) + 1
                    let narrow = min(upper.right - upper.left, lower.right - lower.left) + 1
                    if Double(overlap) < Double(narrow) * 0.8 || lower.top - upper.bottom > gap { continue }
                    let wide = max(upper.right - upper.left, lower.right - lower.left) + 1
                    if Double(narrow) < Double(wide) * 0.6 || upper.top <= rows / 20 { continue }
                    upper.merge(lower)
                    blobs.remove(at: j)
                    merged = true
                }
                i += 1
            }
        }

        var best: TextBox?
        var bestCount = 0
        for blob in blobs {
            if blob.count >= 60 { extendThroughBubbles(blob, light, context) }
            let left = blob.left
            let right = blob.right
            let top = blob.top
            let bottom = blob.bottom
            let count = blob.count
            if count <= bestCount { continue }
            let widthPx = (right - left + 1) * cell
            let heightPx = (bottom - top + 1) * cell
            // Dik olmalı; genişliği karenin %12'sinden az ya da yüksekliğinin %52'sinden çok olamaz.
            if heightPx <= widthPx || widthPx < image.width * 12 / 100 || widthPx > image.height * 52 / 100 {
                context.why("biçim", threshold, left, top, right, bottom, count)
                continue
            }
            // Satırların en az %60'ı dolu, dolu satırlar da kutu genişliğinin ortalama %60'ını kaplamalı (dağınık ışık değil).
            var filledCells = 0
            var filledRows = 0
            for r in top...bottom {
                if blob.rowMax[r] < 0 { continue }
                filledRows += 1
                filledCells += blob.rowMax[r] - blob.rowMin[r] + 1
            }
            let height = bottom - top + 1
            if Double(filledRows) < Double(height) * 0.6 || Double(filledCells) < Double((right - left + 1) * filledRows) * 0.6 {
                context.why("az dolu", threshold, left, top, right, bottom, count)
                continue
            }
            // Karenin kenarına değen küme gökyüzü ya da duvardır; telefon her yanından gövdeyle çevrilidir.
            if left == 0 || top == 0 || right == columns - 1 || bottom == rows - 1 {
                context.why("kenar", threshold, left, top, right, bottom, count)
                continue
            }
            // Gevşek eşiklerde ekran çevresinden en az 15 birim açık olmalı (soluk sahne bütünüyle tek küme olmasın).
            if threshold < levels[0] && contrast(level, columns, rows, left, top, right, bottom) < 15 {
                context.why("karşıtlık", threshold, left, top, right, bottom, count)
                continue
            }
            let region = TextBox(
                left: Double(left * cell) / Double(image.width),
                top: Double(top * cell) / Double(image.height),
                right: min(1, Double((right + 1) * cell) / Double(image.width)),
                bottom: min(1, Double((bottom + 1) * cell) / Double(image.height)))
            let shaped = phoneShaped(region, widthPx: widthPx, heightPx: heightPx)
            if !shaped || !framed(context, left, top, right, bottom, blob.rowMin, blob.rowMax) {
                context.why(shaped ? "çerçeve" : "boy/yer", threshold, left, top, right, bottom, count)
                context.rejection = "\(shaped ? "çerçeve yok" : "boyu/yeri tutmadı") (x %\(NetMath.fixed(region.left * 100, 0))–"
                    + "\(NetMath.fixed(region.right * 100, 0)), y %\(NetMath.fixed(region.top * 100, 0))–\(NetMath.fixed(region.bottom * 100, 0)), "
                    + "eşik \(threshold))"
            } else if !looksLikeUi(image, region) || textRowShare(image, region) < 0.06 {
                if context.tracing {
                    let stats = uiStats(image, region)
                    let reason = "arayüz değil (yazı satırı \(NetMath.fixed(textRowShare(image, region), 2)), ortanca \(stats.median), "
                        + "zemin \(NetMath.fixed(stats.background, 2)), mürekkep \(NetMath.fixed(stats.ink, 3)))"
                    context.why(reason, threshold, left, top, right, bottom, count)
                }
            } else {
                best = region
                bestCount = count
            }
        }
        return best
    }

    /// Telefon boyu ve yeri: yüksekliği karenin %36–86'sı, en/boy oranı 1,4–2,6 (dik telefon), ortası yatayda %30–80
    /// arasında (telefon ekranın ortasına yakın tutulur; kenardaki açık alanlar telefon değildir).
    public static func phoneShaped(_ box: TextBox, widthPx: Int, heightPx: Int) -> Bool {
        let height = box.bottom - box.top
        let ratio = Double(heightPx) / Double(max(1, widthPx))
        let middle = (box.left + box.right) / 2
        return height >= 0.36 && height <= 0.86 && ratio >= 1.4 && ratio <= 2.6 && middle >= 0.3 && middle <= 0.8
    }

    /// Ekranın iki yanında koyu gövde var mı: dolu satırların en az %70'inde hem solda hem sağda, satır ucundan ya da
    /// kutu kenarından dört hücre içinde koyu (ya da ekrandan belirgin koyu) bir piksel bulunmalı.
    private static func framed(_ context: Context, _ left: Int, _ top: Int, _ right: Int, _ bottom: Int,
                               _ rowMin: [Int], _ rowMax: [Int]) -> Bool {
        let cell = context.cell, columns = context.columns
        var rows = 0
        var framed = 0
        for r in top...bottom {
            if rowMax[r] < 0 { continue }
            rows += 1
            let y = r * cell + cell / 2
            let screen = rowLevel(context.level, columns, r, rowMin[r], rowMax[r])
            let leftDark = darkNear(context, y, rowMin[r] - 1, -1, screen) || darkNear(context, y, left - 1, -1, screen)
            let rightDark = darkNear(context, y, rowMax[r] + 1, 1, screen) || darkNear(context, y, right + 1, 1, screen)
            if leftDark && rightDark { framed += 1 }
        }
        return rows > 0 && framed * 10 >= rows * 7
    }

    /// Bir satırın ekran içindeki ortanca açıklığı (renkli hücreler sayılmaz).
    private static func rowLevel(_ level: [Int], _ columns: Int, _ r: Int, _ from: Int, _ to: Int) -> Int {
        var values: [Int] = []
        if from <= to {
            for c in from...to where level[r * columns + c] >= 0 { values.append(level[r * columns + c]) }
        }
        if values.isEmpty { return 255 }
        values.sort()
        return values[values.count / 2]
    }

    /// `from` hücresinden `step` yönünde dört hücre içinde koyu piksel: en parlak kanalı 90'dan az ya da ekranın
    /// açıklığından 45 birim koyu.
    private static func darkNear(_ context: Context, _ y: Int, _ from: Int, _ step: Int, _ screen: Int) -> Bool {
        let cell = context.cell, columns = context.columns, width = context.image.width
        for k in 0..<4 {
            let c = from + k * step
            if c < 0 || c >= columns { return false }
            let (r, g, b) = channels(context.pixels, y * width + c * cell + cell / 2)
            let high = max(b, max(g, r))
            if high < 90 || high < screen - 45 { return true }
        }
        return false
    }

    /// Kutunun ortanca açıklığı ile iki hücrelik çevresinin ortanca açıklığı arasındaki fark.
    private static func contrast(_ level: [Int], _ columns: Int, _ rows: Int, _ left: Int, _ top: Int, _ right: Int, _ bottom: Int) -> Int {
        var inside: [Int] = []
        var around: [Int] = []
        for r in max(0, top - 2)...min(rows - 1, bottom + 2) {
            for c in max(0, left - 2)...min(columns - 1, right + 2) {
                let value = max(0, level[r * columns + c])
                if r >= top && r <= bottom && c >= left && c <= right { inside.append(value) } else { around.append(value) }
            }
        }
        if inside.isEmpty || around.isEmpty { return 0 }
        return inside.sorted()[inside.count / 2] - around.sorted()[around.count / 2]
    }

    /// Kutunun ortanca parlaklığı (dört pikselde bir örnek).
    public static func medianLuma(_ image: PixelImage, _ box: TextBox) -> Int {
        let x0 = Int(box.left * Double(image.width))
        let x1 = Int(box.right * Double(image.width))
        let y0 = Int(box.top * Double(image.height))
        let y1 = Int(box.bottom * Double(image.height))
        let pixels = image.pixels
        var lumas: [Int] = []
        var y = y0
        while y < y1 {
            var x = x0
            while x < x1 {
                lumas.append(luma(pixels, y * image.width + x))
                x += 4
            }
            y += 4
        }
        return lumas.isEmpty ? 0 : lumas.sorted()[lumas.count / 2]
    }

    /// Gösterilen telefon hâlâ yerinde mi: kutunun en az %45'i açık ekran rengi.
    public static func stillThere(_ image: PixelImage, _ box: TextBox) -> Bool { screenShare(image, box) >= 0.45 }

    /// Kutu üstüne 7×14 ızgarada düşen örneklerden açık, az doygun (ya da sıcak beyaz) olanların payı.
    public static func screenShare(_ image: PixelImage, _ box: TextBox) -> Double {
        let pixels = image.pixels
        var screen = 0
        var total = 0
        for row in 0..<14 {
            for column in 0..<7 {
                let x = Int((box.left + (box.right - box.left) * (Double(column) + 0.5) / 7) * Double(image.width))
                let y = Int((box.top + (box.bottom - box.top) * (Double(row) + 0.5) / 14) * Double(image.height))
                if x < 0 || y < 0 || x >= image.width || y >= image.height { continue }
                let (r, g, b) = channels(pixels, y * image.width + x)
                let low = min(r, min(g, b))
                let high = max(r, max(g, b))
                total += 1
                if low >= 118 && (high - low <= 45 || warmWhite(r, g, b)) { screen += 1 }
            }
        }
        return total == 0 ? 0 : Double(screen) / Double(total)
    }

    /// Satır açık zemin üstünde koyu yazı mı (telefon ekranındaki yazı gibi): satırın parlaklık dağılımında koyu uç
    /// ortancadan en az 25 birim ve açık ucun iki katından çok uzak, en açık uç ortancaya yakın (zemin düz).
    public static func darkOnLight(_ image: PixelImage, _ line: TextBox) -> Bool {
        let pixels = image.pixels
        var lumas: [Int] = []
        lumas.reserveCapacity(7 * 33)
        for row in 0..<7 {
            for column in 0..<33 {
                let x = Int((line.left + (line.right - line.left) * (Double(column) + 0.5) / 33) * Double(image.width))
                let y = Int((line.top + (line.bottom - line.top) * (Double(row) + 0.5) / 7) * Double(image.height))
                if x < 0 || y < 0 || x >= image.width || y >= image.height { continue }
                lumas.append(luma(pixels, y * image.width + x))
            }
        }
        if lumas.count < 50 { return false }
        lumas.sort()
        let dark = lumas[lumas.count * 5 / 100]
        let median = lumas[lumas.count / 2]
        let bright = lumas[lumas.count * 95 / 100]
        let brightest = lumas[lumas.count * 99 / 100]
        return median - dark >= 25 && median - dark > 2 * (bright - median) && brightest - median < 30
    }

    /// Kutudaki piksel satırlarından yazı satırı olanların payı: satırda ortancadan 70 birim koyu en az iki piksel var ama
    /// satırın %90'ı koyu değil (koyu bir çizgi ya da gölge yazı sayılmaz).
    public static func textRowShare(_ image: PixelImage, _ box: TextBox) -> Double {
        let x0 = Int(box.left * Double(image.width))
        let x1 = Int(box.right * Double(image.width))
        let y0 = Int(box.top * Double(image.height))
        let y1 = Int(box.bottom * Double(image.height))
        let median = medianLuma(image, box)
        let pixels = image.pixels
        var rows = 0
        var textRows = 0
        var y = y0
        while y < y1 {
            var dark = 0
            var total = 0
            var x = x0
            while x < x1 {
                total += 1
                if luma(pixels, y * image.width + x) < median - 70 { dark += 1 }
                x += 2
            }
            rows += 1
            if dark >= 2 && dark * 10 < total * 9 { textRows += 1 }
            y += 3
        }
        return rows == 0 ? 0 : Double(textRows) / Double(rows)
    }

    /// Kutunun (kenarlardan %5 içeride) ortanca parlaklığı, ortancaya yakın zemin pikselleri payı ve belirgin koyu
    /// (mürekkep) piksel payı. Tanılama için; karar `looksLikeUi`'de.
    public static func uiStats(_ image: PixelImage, _ box: TextBox) -> (median: Int, background: Double, ink: Double) {
        let x0 = Int(box.left * Double(image.width))
        let x1 = Int(box.right * Double(image.width))
        let y0 = Int(box.top * Double(image.height))
        let y1 = Int(box.bottom * Double(image.height))
        let marginX = (x1 - x0) / 20
        let marginY = (y1 - y0) / 20
        let pixels = image.pixels
        var lumas: [Int] = []
        var y = y0 + marginY
        while y < y1 - marginY {
            var x = x0 + marginX
            while x < x1 - marginX {
                lumas.append(luma(pixels, y * image.width + x))
                x += 3
            }
            y += 3
        }
        if lumas.isEmpty { return (0, 0, 0) }
        let median = lumas.sorted()[lumas.count / 2]
        let background = lumas.filter { abs($0 - median) <= 25 }.count
        let ink = lumas.filter { $0 < median - max(35, median * 2 / 5) }.count
        return (median, Double(background) / Double(lumas.count), Double(ink) / Double(lumas.count))
    }

    /// Kutu bir arayüze benziyor mu: düz bir zemin (piksellerin en az %45'i ortancaya 25 birim yakın) ve üstünde yazı
    /// kadar koyu mürekkep (%0,5–45). Mavi balon pikselleri zemin hesabına katılmaz; ama kutunun %70'inden çoğu maviyse
    /// (balonlarla dolu sohbet) hepsi sayılır.
    public static func looksLikeUi(_ image: PixelImage, _ box: TextBox) -> Bool {
        let x0 = Int(box.left * Double(image.width))
        let x1 = Int(box.right * Double(image.width))
        let y0 = Int(box.top * Double(image.height))
        let y1 = Int(box.bottom * Double(image.height))
        let marginX = (x1 - x0) / 20
        let marginY = (y1 - y0) / 20
        let pixels = image.pixels
        var lumas: [Int] = []
        var all: [Int] = []
        var y = y0 + marginY
        while y < y1 - marginY {
            var x = x0 + marginX
            while x < x1 - marginX {
                let (r, g, b) = channels(pixels, y * image.width + x)
                let luma = (r * 3 + g * 6 + b) / 10
                all.append(luma)
                if b < 110 || b - r < 25 || b < g { lumas.append(luma) }
                x += 3
            }
            y += 3
        }
        if lumas.count * 10 < all.count * 3 { lumas = all }
        if lumas.count < 100 { return false }
        let median = lumas.sorted()[lumas.count / 2]
        let background = lumas.filter { abs($0 - median) <= 25 }.count
        let ink = lumas.filter { $0 < median - max(35, median * 2 / 5) }.count
        return background * 100 >= lumas.count * 45 && ink * 1000 >= lumas.count * 5 && ink * 100 <= lumas.count * 45
    }

    /// Açık hücrelerin bağlı kümesi (hücre birimi); her satırın en sol ve en sağ hücresi tutulur.
    private final class Blob {
        var left = Int.max
        var right = -1
        var top = Int.max
        var bottom = -1
        var count = 0
        /// Satır başına en sol hücre; boş satırda Int.max.
        var rowMin: [Int]
        /// Satır başına en sağ hücre; boş satırda -1.
        var rowMax: [Int]

        init(rows: Int) {
            rowMin = [Int](repeating: Int.max, count: rows)
            rowMax = [Int](repeating: -1, count: rows)
        }

        /// `r` satırının `c0`–`c1` hücrelerini ekler.
        func add(_ r: Int, _ c0: Int, _ c1: Int) {
            count += c1 - c0 + 1
            left = min(left, c0)
            right = max(right, c1)
            top = min(top, r)
            bottom = max(bottom, r)
            rowMin[r] = min(rowMin[r], c0)
            rowMax[r] = max(rowMax[r], c1)
        }

        func add(_ r: Int, _ c: Int) {
            count += 1
            left = min(left, c)
            right = max(right, c)
            top = min(top, r)
            bottom = max(bottom, r)
            rowMin[r] = min(rowMin[r], c)
            rowMax[r] = max(rowMax[r], c)
        }

        func merge(_ other: Blob) {
            count += other.count
            left = min(left, other.left)
            right = max(right, other.right)
            top = min(top, other.top)
            bottom = max(bottom, other.bottom)
            for r in other.top...other.bottom where other.rowMax[r] >= 0 {
                rowMin[r] = min(rowMin[r], other.rowMin[r])
                rowMax[r] = max(rowMax[r], other.rowMax[r])
            }
        }
    }
}

/// Telefonun eğikliği ve okumaya hazırlık (Windows: PhoneTilt). Oyuncu telefonu tutarken telefon hafifçe yatık durur;
/// ekranın sol ve sağ kenarı (açık ekranın koyu gövdeye geçtiği yer) yirmi satırda bulunur ve her iki kenara doğru uydurulur.
public enum PhoneTilt {
    /// Bunun altındaki açı (radyan) düz sayılır.
    public static let minAngle = 0.03

    /// Ekranın eğikliği, radyan (kenar doğrusunun eğiminin ters yönlü açısı). Kenarlardan biri bulunamazsa ötekinin
    /// eğimi; ikisi çok farklıysa (biri balona ya da gölgeye takılmıştır) daha düz olanı alınır. 0,25 radyandan büyük açı
    /// yanlış ölçüm sayılır.
    public static func angle(_ image: PixelImage, _ box: TextBox) -> Double {
        let x0 = Int(box.left * Double(image.width))
        let x1 = Int(box.right * Double(image.width)) - 1
        let y0 = Int(box.top * Double(image.height))
        let y1 = Int(box.bottom * Double(image.height)) - 1
        if x1 - x0 < 40 || y1 - y0 < 60 { return 0 }
        let level = max(100, PhoneScreen.medianLuma(image, box) - 45)
        var leftEdge: [(y: Double, x: Double)] = []
        var rightEdge: [(y: Double, x: Double)] = []
        // Kenar, kutunun her iki yanından en çok %30 içeride aranır; üst ve alt %15 (başlık, ipuçları) atlanır.
        let reach = Double(x1 - x0) * 0.3
        for k in 0..<20 {
            let y = y0 + Int(Double(y1 - y0) * (0.15 + (0.7 * Double(k) / 19)))
            var x = x0
            while Double(x) < Double(x0) + reach {
                if light(image, x, y, level) && light(image, x + 2, y, level) {
                    leftEdge.append((Double(y), Double(x)))
                    break
                }
                x += 1
            }
            x = x1
            while Double(x) > Double(x1) - reach {
                if light(image, x, y, level) && light(image, x - 2, y, level) {
                    rightEdge.append((Double(y), Double(x)))
                    break
                }
                x -= 1
            }
        }
        let leftSlope = slope(leftEdge)
        let rightSlope = slope(rightEdge)
        let slope: Double
        if let l = leftSlope, let r = rightSlope {
            slope = abs(l - r) > 0.08 ? (abs(l) < abs(r) ? l : r) : (l + r) / 2
        } else if let one = leftSlope ?? rightSlope {
            slope = one
        } else {
            return 0
        }
        let angle = -atan(slope)
        return abs(angle) > 0.25 ? 0 : angle
    }

    /// Ekran rengi: en az `level` parlak ve az doygun.
    private static func light(_ image: PixelImage, _ x: Int, _ y: Int, _ level: Int) -> Bool {
        if x < 0 || y < 0 || x >= image.width || y >= image.height { return false }
        let r = image.red(x, y), g = image.green(x, y), b = image.blue(x, y)
        return (r * 3 + g * 6 + b) / 10 >= level && max(r, max(g, b)) - min(r, min(g, b)) <= 45
    }

    /// Kenar noktalarına doğru (x = a + eğim·y). En az sekiz nokta gerekir; ilk uydurmadan sonra uzak noktalar (dörtte üç
    /// diliminin 1,5 katından ya da 4 pikselden uzak) atılıp yeniden uydurulur. Kalanlar ortalama 6 pikselden çok
    /// sapıyorsa kenar düz değildir: nil.
    private static func slope(_ points: [(y: Double, x: Double)]) -> Double? {
        if points.count < 8 { return nil }
        func average(_ list: [(y: Double, x: Double)], _ value: ((y: Double, x: Double)) -> Double) -> Double {
            list.reduce(0.0) { $0 + value($1) } / Double(list.count)
        }
        func sum(_ list: [(y: Double, x: Double)], _ value: ((y: Double, x: Double)) -> Double) -> Double {
            list.reduce(0.0) { $0 + value($1) }
        }
        var my = average(points) { $0.y }
        var mx = average(points) { $0.x }
        var sxy = sum(points) { ($0.y - my) * ($0.x - mx) }
        var syy = sum(points) { ($0.y - my) * ($0.y - my) }
        if syy <= 0 { return nil }
        var s = sxy / syy
        let residual = points.map { abs($0.x - (mx + s * ($0.y - my))) }.sorted()
        let limit = max(4, residual[residual.count * 3 / 4] * 1.5)
        let (fy, fx, fs) = (my, mx, s)
        let kept = points.filter { abs($0.x - (fx + fs * ($0.y - fy))) <= limit }
        if kept.count < 8 { return nil }
        my = average(kept) { $0.y }
        mx = average(kept) { $0.x }
        sxy = sum(kept) { ($0.y - my) * ($0.x - mx) }
        syy = sum(kept) { ($0.y - my) * ($0.y - my) }
        if syy <= 0 { return nil }
        s = sxy / syy
        let (ky, kx, ks) = (my, mx, s)
        return average(kept) { abs($0.x - (kx + ks * ($0.y - ky))) } > 6 ? nil : s
    }

    /// Gri ve kontrastı gerilmiş kopya: en koyu ve en açık %2 kırpılır, arası 0–255'e yayılır. Soluk ya da sarımsı
    /// ekranda yazı tanıma bu kopyayı daha iyi okuyabilir; iki okumadan iyisi seçilir.
    public static func stretched(_ image: PixelImage) -> PixelImage {
        let count = image.width * image.height
        let pixels = image.pixels
        var luma = [Int](repeating: 0, count: count)
        var histogram = [Int](repeating: 0, count: 256)
        for i in 0..<count {
            let p = pixels[i]
            let value = (Int((p >> 16) & 0xFF) * 3 + Int((p >> 8) & 0xFF) * 6 + Int(p & 0xFF)) / 10
            luma[i] = value
            histogram[value] += 1
        }
        var low = 0
        var high = 255
        var seen = 0
        while low < 255 {
            seen += histogram[low]
            if seen >= count / 50 { break }
            low += 1
        }
        seen = 0
        while high > 0 {
            seen += histogram[high]
            if !(seen < count / 50) { break }
            high -= 1
        }
        let range = max(1, high - low)
        var out = [UInt32](repeating: 0, count: count)
        for i in 0..<count {
            let value = min(max((luma[i] - low) * 255 / range, 0), 255)
            out[i] = PixelImage.opaque(value, value, value)
        }
        return PixelImage(width: image.width, height: image.height, pixels: out)
    }
}
