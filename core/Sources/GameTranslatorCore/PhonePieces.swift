// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Telefon ekranındaki bir parçanın türü (Windows: PhonePieceKind).
public enum PhonePieceKind: String, Hashable, Sendable, CaseIterable {
    /// Üstteki başlık: kişi ya da grup adı, uygulama adı ("Messages").
    case title
    /// Gelen mesaj balonu (sola yaslı).
    case incoming
    /// Giden mesaj balonu (sağa yaslı, mavi).
    case outgoing
    /// Ortalanmış kısa etiket: "New messages", "Today", "Typing..." gibi.
    case label
    /// Mesaj listesinde bir sohbet satırı: kişi adı (`PhonePiece.name`) ve son mesajın başı.
    case listRow
    /// Konum kartı: yer adı, çevrilmez.
    case place
    /// Liste bölüm başlığı ("Pinned", "Recent") ya da grup sohbetinde virgüllü üye listesi.
    case section
}

/// Telefon ekranının bir parçası; kutu ekrana göre oranlardır (`PhoneSession` gösterirken kareye taşır).
public struct PhonePiece: Hashable, Sendable {
    public var kind: PhonePieceKind
    public var text: String
    public var box: TextBox
    /// Liste satırında kişi adı, grup sohbetinde balonun üstündeki gönderen adı; yoksa nil.
    public var name: String?

    public init(kind: PhonePieceKind, text: String, box: TextBox, name: String? = nil) {
        self.kind = kind
        self.text = text
        self.box = box
        self.name = name
    }
}

/// Telefon ekranının okumasını parçalara ayırır (Windows: PhonePieces.cs; aynı kurallar). Satırlar yukarıdan aşağı
/// sıralanır; en üstteki kısa satır başlık olur, altındaki küçük harfli durum satırı ("online", "typing") ve "3 members"
/// atlanır. Kalan satırlar sol kenarı ve satır aralığı tutan gruplara (balon ya da liste satırı) toplanır. Ekran bir
/// mesaj listesine benziyorsa (alt alta, aynı sol kenara yaslı, adla başlayan iki satırlık gruplar) her grup bir liste
/// satırıdır; değilse sohbettir ve her grup bir balondur. Balonun gelen mi giden mi olduğu, ekranın sol ve sağ yazı
/// zarfına (eğik telefonda eğik doğru) olan uzaklığından anlaşılır.
public enum PhonePieces {
    /// Mesaj listesi bölüm başlıkları (küçük harf, sondaki nokta atılmış).
    private static let listHeaders: [String] = ["messages", "suggested", "contacts", "pinned", "recent"]

    /// Sohbet içindeki ortalanmış etiketler; tek satır ve ekranın ortasına yakınsa etiket sayılır.
    private static let labels: [String] = ["new message", "new messages", "suggested", "today", "yesterday", "messages encrypted", "typing", "typing..."]

    private static let memberCount = Patterns.make("(?i)^(\\d+\\s+)?members?$")

    /// Ekran kırpıntısının okumasını parçalara ayırır (kutular kırpıntıya göre oranlardır).
    public static func split(_ reading: Reading) -> [PhonePiece] {
        // Ekranın en üst ve en alt kenarına yapışık satırlar (saat, pil, yarım kalmış satır) ve tek harflik kırıntılar atılır.
        var lines = reading.lines.map(withoutIcon)
            .filter { line in
                guard let box = line.box else { return false }
                return box.top > 0.008 && box.bottom < 0.992 && line.text.filter(\.isNetLetterOrDigit).count >= 2
            }
            .stableSorted { $0.box!.top }
        if lines.isEmpty { return [] }
        let heights = lines.map { $0.box!.bottom - $0.box!.top }.sorted()
        let lineHeight = heights[heights.count / 2]
        // Tipik satırın 2,2 katından yüksek kutular (resim, duvar kağıdı okuması) atılır; başlık kalır.
        if lines.count >= 3 {
            lines = lines.enumerated().filter { $0.offset == 0 || $0.element.box!.bottom - $0.element.box!.top <= lineHeight * 2.2 }.map(\.element)
        }

        var pieces: [PhonePiece] = []
        var start = 0
        // Başlık: ekranın üst %12'sinde, en çok sekiz sözcük, cümle noktalaması yok.
        if let first = lines[0].box, first.top < 0.12, words(lines[0].text) <= 8, lines[0].text.netIndexOfAny(".!?") < 0 {
            pieces.append(PhonePiece(kind: .title, text: lines[0].text.netTrim(), box: first))
            start = 1
        }
        // Grup sohbetinde başlığın altındaki "3 members".
        if start == 1 && start < lines.count && lines[start].box!.top < 0.16 && isMemberCount(lines[start].text) { start += 1 }
        // Başlığın altındaki küçük harfli durum satırı ("online", "typing…"): üst %22'de en çok üç sözcükse ya da üst
        // %14'te ve altındaki satırdan ayrık duruyorsa atlanır. Başlık yoksa yalnız üst %14'te.
        if start < lines.count, let lead = lines[start].text.netTrimStart().first, lead.isNetLower {
            let status = lines[start].text.netTrimStart()
            let box = lines[start].box!
            let skip: Bool
            if start == 0 {
                skip = box.top < 0.14
            } else {
                skip = (box.top < 0.22 && words(status) <= 3)
                    || (box.top < 0.14 && (start + 1 >= lines.count || !(lines[start + 1].box!.top - box.bottom <= lineHeight * 0.9)))
            }
            if skip { start += 1 }
        }

        var groups = group(Array(lines[start...]), lineHeight)
        let isList = !lines.prefix(3).contains { isMemberCount($0.text) } && !hasOutgoing(groups) && Self.isList(groups, pieces.first?.text)
        // Listede, sola kaymış "başlık" aslında ilk satırın kişi adıdır (liste başlıksız açılmış): başlık geri alınır.
        if isList && start == 1 && !pieces.isEmpty && pieces[0].kind == .title && lines[0].box!.left > 0.15
            && !listHeaders.contains(pieces[0].text.netTrim().trimEnd(".").lowercased()) {
            pieces.removeAll()
            groups = group(lines, lineHeight)
        }
        let boxes = groups.map(union)
        let leftEdge = envelope(boxes.map { (($0.top + $0.bottom) / 2, $0.left) }, lower: true)
        let rightEdge = envelope(boxes.map { (($0.top + $0.bottom) / 2, $0.right) }, lower: false)
        for group in groups {
            let box = union(group)
            let middle = (box.top + box.bottom) / 2
            pieces.append(isList ? listRow(group) : piece(group, edgeLeft: leftEdge(middle), edgeRight: rightEdge(middle)))
        }
        return pieces
    }

    /// Grupların sol (`lower`) ya da sağ kenarlarının zarfı: yüksekliğe göre kenar konumu. Eğik telefonda kenar bir
    /// doğrudur; kenar noktalarına doğru uydurulur (eğim ±0,15 ile sınırlı), doğrudan içeri kalan noktalar (karşı
    /// taraftaki balonlar) atılıp üç kez yinelenir, sonra doğru en dıştaki noktaya kaydırılır. Üçten az grupta düz kenar.
    private static func envelope(_ points: [(y: Double, x: Double)], lower: Bool) -> (Double) -> Double {
        if points.isEmpty { return { _ in lower ? 0.05 : 0.95 } }
        let flat = lower ? points.map(\.x).min()! : points.map(\.x).max()!
        if points.count < 3 { return { _ in flat } }
        var fit = points
        var a = flat
        var slope = 0.0
        for _ in 0..<3 {
            if fit.count < 2 { break }
            let my = fit.reduce(0.0) { $0 + $1.y } / Double(fit.count)
            let mx = fit.reduce(0.0) { $0 + $1.x } / Double(fit.count)
            let syy = fit.reduce(0.0) { $0 + ($1.y - my) * ($1.y - my) }
            slope = syy <= 1e-6 ? 0 : min(max(fit.reduce(0.0) { $0 + ($1.y - my) * ($1.x - mx) } / syy, -0.15), 0.15)
            a = mx - slope * my
            let (ca, cs) = (a, slope)
            let edge = points.filter { lower ? $0.x <= ca + cs * $0.y + 0.02 : $0.x >= ca + cs * $0.y - 0.02 }
            if edge.count < 2 { break }
            fit = edge
        }
        let (sa, ss) = (a, slope)
        let distances = points.map { $0.x - (sa + ss * $0.y) }
        let offset = lower ? distances.min()! : distances.max()!
        let (fa, fs) = (a + offset, slope)
        return { y in fa + fs * y }
    }

    /// Satırları balonlara/liste satırlarına toplar: önceki satıra satır yüksekliğinin 0,9 katından yakın ve sol kenarı
    /// tutan (0,06'dan az kayan) satır aynı gruba girer. Gönderen adının altındaki ilk satır biraz sola taşabilir; iki
    /// satırı geçmiş grupta bir önceki satırın kenarı yeter.
    private static func group(_ lines: [TextLine], _ lineHeight: Double) -> [[TextLine]] {
        var groups: [[TextLine]] = []
        for line in lines {
            let box = line.box!
            if let group = groups.last {
                let previous = group[group.count - 1].box!
                let shift = box.left - group[0].box!.left
                let underSender = group.count == 1 && isSenderText(group[0].text) && shift > -0.14 && shift <= 0.02
                let sameEdge = group.count >= 2 && abs(box.left - previous.left) < 0.06
                if box.top - previous.bottom <= lineHeight * 0.9 && (abs(shift) < 0.06 || underSender || sameEdge) {
                    groups[groups.count - 1].append(line)
                    continue
                }
            }
            groups.append([line])
        }
        return groups
    }

    /// Ekran mesaj listesi mi: başlık "Messages" ya da bir bölüm başlığı ve en az iki çok satırlı grup var; yoksa en az üç
    /// çok satırlı grubun üçte ikisi adla başlıyor, başlangıçları (eğik telefonda eğik) tek bir sol kenarda hizalı ve bu
    /// kenar ekranın sol %12'sinden içeride.
    private static func isList(_ groups: [[TextLine]], _ title: String?) -> Bool {
        if let title, title.netTrim().trimEnd(".").lowercased() == "messages" { return true }
        let rows = groups.filter { $0.count >= 2 }
        if groups.contains(where: { $0.count == 1 && listHeaders.contains($0[0].text.netTrim().trimEnd(".").lowercased()) }) && rows.count >= 2 {
            return true
        }
        if rows.count < 3 { return false }
        if rows.filter({ nameLike($0[0].text) }).count * 3 < rows.count * 2 { return false }
        let starts = rows.map { (y: $0[0].box!.top, x: $0[0].box!.left) }
        let my = starts.reduce(0.0) { $0 + $1.y } / Double(starts.count)
        let mx = starts.reduce(0.0) { $0 + $1.x } / Double(starts.count)
        let syy = starts.reduce(0.0) { $0 + ($1.y - my) * ($1.y - my) }
        let slope = syy <= 1e-9 ? 0 : min(max(starts.reduce(0.0) { $0 + ($1.y - my) * ($1.x - mx) } / syy, -0.25), 0.25)
        let aligned = starts.filter { abs($0.x - (mx + slope * ($0.y - my))) < 0.04 }.count
        return mx > 0.12 && aligned * 3 >= rows.count * 2
    }

    /// Ad gibi: bir-dört sözcük, cümle noktalaması yok, her sözcük (baştaki parantez/tırnak atlanınca) büyük harfle başlar.
    private static func nameLike(_ value: String) -> Bool {
        let text = value.netTrim()
        let words = text.spaceWords
        return (1...4).contains(words.count) && text.netIndexOfAny(".!?…") < 0
            && words.allSatisfy { w in w == "&" || (w.trimStart("(\"'").first?.isNetUpper ?? false) }
    }

    private static func union(_ lines: [TextLine]) -> TextBox {
        lines.dropFirst().reduce(lines[0].box!) { $0.union($1.box!) }
    }

    /// Liste satırı: ilk satır kişi adı, kalanı son mesajın başı. Tek satırlık grup bir bölüm başlığı, yalnız ad ya da
    /// (cümleye benziyorsa) adı okunmamış bir mesaj başıdır.
    private static func listRow(_ lines: [TextLine]) -> PhonePiece {
        let box = union(lines)
        if lines.count == 1 {
            let text = lines[0].text.netTrim()
            if words(text) > 3 || text.netIndexOfAny(".!?,") >= 0 || (text.first?.isNetLower ?? false) {
                return PhonePiece(kind: .listRow, text: text, box: box, name: "")
            }
            if listHeaders.contains(text.trimEnd(".").lowercased()) { return PhonePiece(kind: .section, text: text, box: box) }
            return PhonePiece(kind: .listRow, text: "", box: box, name: withoutTrailingIcon(text))
        }
        return PhonePiece(kind: .listRow, text: lines.dropFirst().map { $0.text.netTrim() }.joined(separator: " "), box: box,
                          name: withoutTrailingIcon(lines[0].text.netTrim()))
    }

    /// Sohbet parçası. Ortadaki tek satırlık bilinen yazı etikettir; virgüllü ad listesi bölüm; büyük harfli kısa ad
    /// konum kartıdır. Balonun sol zarftan uzaklığı 0,08'den çok ve sağ zarfa uzaklığı bunun %60'ından azsa giden mesaj,
    /// değilse gelen mesajdır. Gelen balonun ilk satırı gönderen adıysa (grup sohbeti) ad ayrı tutulur.
    private static func piece(_ lines: [TextLine], edgeLeft: Double = 0.05, edgeRight: Double = 0.95) -> PhonePiece {
        let box = union(lines)
        let text = lines.map { $0.text.netTrim() }.joined(separator: " ")
        let middle = (box.left + box.right) / 2
        if lines.count == 1 && labels.contains(text.netTrim().trimEnd(".:").lowercased()) && abs(middle - 0.5) < 0.15 {
            return PhonePiece(kind: .label, text: text, box: box)
        }
        if lines.count == 1 && isNameList(text) { return PhonePiece(kind: .section, text: text.netTrim(), box: box) }
        if isPlace(text) { return PhonePiece(kind: .place, text: text, box: box) }
        let left = box.left - edgeLeft
        let right = edgeRight - box.right
        let kind: PhonePieceKind = left > 0.08 && right < left * 0.6 ? .outgoing : .incoming
        if kind == .incoming && lines.count >= 2 && isSender(lines[0], lines[1]) {
            return PhonePiece(kind: kind, text: lines.dropFirst().map { $0.text.netTrim() }.joined(separator: " "), box: box,
                              name: lines[0].text.netTrim())
        }
        return PhonePiece(kind: kind, text: text, box: box)
    }

    /// Balonun ilk satırı gönderen adı mı: ada benzer ve altındaki satırdan (en az 12 karakter sayılarak) uzun değil.
    private static func isSender(_ name: TextLine, _ next: TextLine) -> Bool {
        isSenderText(name.text) && name.text.netTrim().count <= max(next.text.netTrim().count, 12)
    }

    /// Gönderen adı gibi: bir-üç sözcük, noktalama yok, her sözcük büyük harfle başlar ve yalnız harftir.
    private static func isSenderText(_ value: String) -> Bool {
        let text = value.netTrim()
        let words = text.spaceWords
        return (1...3).contains(words.count) && text.netIndexOfAny(".,!?:…") < 0
            && words.allSatisfy { $0.first!.isNetUpper && $0.allSatisfy(\.isNetLetter) }
    }

    /// Grup sohbeti başlığının altındaki üye sayısı ("3 members").
    private static func isMemberCount(_ text: String) -> Bool { Patterns.matches(memberCount, text.netTrim()) }

    /// Sohbette giden balon var mı: sağ kenara yaslı (en sağdan 0,06 içinde), en soldan 0,25'ten çok içeride ve ekranı
    /// boydan boya kaplamayan bir grup. Listede böyle satır olmaz.
    private static func hasOutgoing(_ groups: [[TextLine]]) -> Bool {
        if groups.count < 2 { return false }
        let boxes = groups.map(union)
        let minLeft = boxes.map(\.left).min()!
        let maxRight = boxes.map(\.right).max()!
        return boxes.contains { $0.left - minLeft > 0.25 && maxRight - $0.right < 0.06 && $0.right - $0.left < 0.6 }
    }

    /// Satırın başındaki simge okumasını atar ("o Lucia", "@ Pelican Bay"): baştaki en çok üç karakterlik parça tek küçük
    /// harf ya da simgeye benzeyen harf (0, C, G, O, Q) ise ve arkası büyük harfle başlıyorsa, ya da parçada harf az
    /// olup arkasında en az üç harf varsa. Kutunun solu atılan karakter oranında kırpılır.
    public static func withoutIcon(_ line: TextLine) -> TextLine {
        let text = Array(line.text.netTrimStart())
        guard let space = text.firstIndex(of: " "), (1...3).contains(space), let box = line.box else { return line }
        let icon = Array(text[0..<space])
        let rest = Array(String(text[(space + 1)...]).netTrimStart())
        let glyph = icon.count == 1 && (icon[0].isNetLower || "0CGOQ".contains(icon[0]))
        if (!glyph || rest.isEmpty || !rest[0].isNetUpper || (!icon[0].isNetLower && String(rest).spaceWords.count > 3))
            && (icon.filter(\.isNetLetter).count > 1 || icon.allSatisfy(\.isNetLetter) || rest.filter(\.isNetLetter).count < 3) {
            return line
        }
        let cut = (box.right - box.left) * Double(text.count - rest.count) / Double(max(1, text.count))
        return TextLine(String(rest), box: TextBox(left: box.left + cut, top: box.top, right: box.right, bottom: box.bottom))
    }

    /// Virgüllü ad listesi ("Lucia, Jason, Cal Hampton"): grup sohbetinde üyeler. Her parça bir-iki büyük harfli sözcük;
    /// son parçada büyük harfli sözcüklerden sonra gelen yazı kesilir.
    public static func isNameList(_ value: String) -> Bool {
        let parts = value.netTrim().split(separator: ",", omittingEmptySubsequences: false).map { String($0).netTrim() }
        if parts.count < 2 { return false }
        for (i, part) in parts.enumerated() {
            var words = part.spaceWords
            if i == parts.count - 1 {
                words = Array(words.prefix { !$0.isEmpty && $0.first!.isNetUpper && $0.filter(\.isNetLetter).count >= 2 })
            }
            if words.count < 1 || words.count > 2
                || !words.allSatisfy({ w in w.first!.isNetUpper && w.allSatisfy { $0.isNetLetter || "'-.".contains($0) } }) {
                return false
            }
        }
        return true
    }

    /// Addan sonraki tek karakterlik simge okumasını atar; rakamsa (sayaç olabilir) kalır.
    public static func withoutTrailingIcon(_ name: String) -> String {
        let chars = Array(name)
        guard let space = chars.lastIndex(of: " "), space > 0, chars.count - space - 1 == 1, !chars[chars.count - 1].isNetDigit else { return name }
        return String(chars[0..<space]).netTrimEnd()
    }

    /// Konum kartı gibi: iki-dört sözcük, noktalama yok, her sözcük büyük harfle başlar ("Pelican Bay Marina").
    public static func isPlace(_ text: String) -> Bool {
        let words = text.netTrim().spaceWords
        return (2...4).contains(words.count) && text.netIndexOfAny(".,!?:…") < 0 && words.allSatisfy { $0.first!.isNetUpper || $0 == "&" }
    }

    private static func words(_ text: String) -> Int { text.spaceWords.count }
}
