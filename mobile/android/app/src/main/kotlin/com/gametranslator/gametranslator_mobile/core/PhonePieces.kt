// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** Telefon ekranındaki bir parçanın türü (Windows: PhonePieceKind); [raw] Windows/Mac'teki adıdır. */
enum class PhonePieceKind(val raw: String) {
    /** Üstteki başlık: kişi ya da grup adı, uygulama adı ("Messages"). */
    TITLE("title"),

    /** Gelen mesaj balonu (sola yaslı). */
    INCOMING("incoming"),

    /** Giden mesaj balonu (sağa yaslı, mavi). */
    OUTGOING("outgoing"),

    /** Ortalanmış kısa etiket: "New messages", "Today", "Typing..." gibi. */
    LABEL("label"),

    /** Mesaj listesinde bir sohbet satırı: kişi adı ([PhonePiece.name]) ve son mesajın başı. */
    LIST_ROW("listRow"),

    /** Konum kartı: yer adı, çevrilmez. */
    PLACE("place"),

    /** Liste bölüm başlığı ("Pinned", "Recent") ya da grup sohbetinde virgüllü üye listesi. */
    SECTION("section");

    companion object {
        fun of(raw: String): PhonePieceKind? = entries.firstOrNull { it.raw == raw }
    }
}

/**
 * Telefon ekranının bir parçası; kutu ekrana göre oranlardır ([PhoneSession] gösterirken kareye taşır). [name]: liste
 * satırında kişi adı, grup sohbetinde balonun üstündeki gönderen adı; yoksa null.
 */
data class PhonePiece(val kind: PhonePieceKind, val text: String, val box: TextBox, val name: String? = null)

/**
 * Telefon ekranının okumasını parçalara ayırır (Windows: PhonePieces.cs; aynı kurallar). Satırlar yukarıdan aşağı
 * sıralanır; en üstteki kısa satır başlık olur, altındaki küçük harfli durum satırı ("online", "typing") ve "3 members"
 * atlanır. Kalan satırlar sol kenarı ve satır aralığı tutan gruplara (balon ya da liste satırı) toplanır. Ekran bir
 * mesaj listesine benziyorsa (alt alta, aynı sol kenara yaslı, adla başlayan iki satırlık gruplar) her grup bir liste
 * satırıdır; değilse sohbettir ve her grup bir balondur. Balonun gelen mi giden mi olduğu, ekranın sol ve sağ yazı
 * zarfına (eğik telefonda eğik doğru) olan uzaklığından anlaşılır.
 */
object PhonePieces {
    /** Mesaj listesi bölüm başlıkları (küçük harf, sondaki nokta atılmış). */
    private val listHeaders = listOf("messages", "suggested", "contacts", "pinned", "recent")

    /** Sohbet içindeki ortalanmış etiketler; tek satır ve ekranın ortasına yakınsa etiket sayılır. */
    private val labels = listOf("new message", "new messages", "suggested", "today", "yesterday", "messages encrypted", "typing", "typing...")

    private val memberCount = Regex("(?i)^(\\d+\\s+)?members?$")

    /** Yeri bilinen satır (kutusu null olmayan [TextLine]). */
    private fun TextLine.at(): TextBox = box!!

    /** Ekran kırpıntısının okumasını parçalara ayırır (kutular kırpıntıya göre oranlardır). */
    fun split(reading: List<TextLine>): List<PhonePiece> {
        // Ekranın en üst ve en alt kenarına yapışık satırlar (saat, pil, yarım kalmış satır) ve tek harflik kırıntılar atılır.
        var lines = reading.map(::withoutIcon)
            .filter { line ->
                val box = line.box ?: return@filter false
                box.top > 0.008 && box.bottom < 0.992 && line.text.count { it.isNetLetterOrDigit } >= 2
            }
            .stableSorted { it.at().top }
        if (lines.isEmpty()) return emptyList()
        val heights = lines.map { it.at().bottom - it.at().top }.sorted()
        val lineHeight = heights[heights.size / 2]
        // Tipik satırın 2,2 katından yüksek kutular (resim, duvar kağıdı okuması) atılır; başlık kalır.
        if (lines.size >= 3) {
            lines = lines.filterIndexed { index, line -> index == 0 || line.at().bottom - line.at().top <= lineHeight * 2.2 }
        }

        val pieces = ArrayList<PhonePiece>()
        var start = 0
        // Başlık: ekranın üst %12'sinde, en çok sekiz sözcük, cümle noktalaması yok.
        val first = lines[0].at()
        if (first.top < 0.12 && words(lines[0].text) <= 8 && lines[0].text.netIndexOfAny(".!?") < 0) {
            pieces.add(PhonePiece(PhonePieceKind.TITLE, lines[0].text.netTrim(), first))
            start = 1
        }
        // Grup sohbetinde başlığın altındaki "3 members".
        if (start == 1 && start < lines.size && lines[start].at().top < 0.16 && isMemberCount(lines[start].text)) start++
        // Başlığın altındaki küçük harfli durum satırı ("online", "typing…"): üst %22'de en çok üç sözcükse ya da üst
        // %14'te ve altındaki satırdan ayrık duruyorsa atlanır. Başlık yoksa yalnız üst %14'te.
        if (start < lines.size) {
            val status = lines[start].text.netTrimStart()
            if (status.isNotEmpty() && status[0].isNetLower) {
                val box = lines[start].at()
                val skip = if (start == 0) {
                    box.top < 0.14
                } else {
                    (box.top < 0.22 && words(status) <= 3) ||
                        (box.top < 0.14 && (start + 1 >= lines.size || !(lines[start + 1].at().top - box.bottom <= lineHeight * 0.9)))
                }
                if (skip) start++
            }
        }

        var groups = group(lines.subList(start, lines.size), lineHeight)
        val isList = lines.take(3).none { isMemberCount(it.text) } && !hasOutgoing(groups) && isList(groups, pieces.firstOrNull()?.text)
        // Listede, sola kaymış "başlık" aslında ilk satırın kişi adıdır (liste başlıksız açılmış): başlık geri alınır.
        if (isList && start == 1 && pieces.isNotEmpty() && pieces[0].kind == PhonePieceKind.TITLE && lines[0].at().left > 0.15 &&
            !listHeaders.contains(pieces[0].text.netTrim().trimEnd('.').phoneLower())
        ) {
            pieces.clear()
            groups = group(lines, lineHeight)
        }
        val boxes = groups.map(::union)
        val leftEdge = envelope(boxes.map { Point((it.top + it.bottom) / 2, it.left) }, lower = true)
        val rightEdge = envelope(boxes.map { Point((it.top + it.bottom) / 2, it.right) }, lower = false)
        for (group in groups) {
            val box = union(group)
            val middle = (box.top + box.bottom) / 2
            pieces.add(if (isList) listRow(group) else piece(group, leftEdge(middle), rightEdge(middle)))
        }
        return pieces
    }

    /** Zarf noktası: yükseklik ve kenar konumu. */
    private class Point(val y: Double, val x: Double)

    /**
     * Grupların sol ([lower]) ya da sağ kenarlarının zarfı: yüksekliğe göre kenar konumu. Eğik telefonda kenar bir
     * doğrudur; kenar noktalarına doğru uydurulur (eğim ±0,15 ile sınırlı), doğrudan içeri kalan noktalar (karşı
     * taraftaki balonlar) atılıp üç kez yinelenir, sonra doğru en dıştaki noktaya kaydırılır. Üçten az grupta düz kenar.
     */
    private fun envelope(points: List<Point>, lower: Boolean): (Double) -> Double {
        if (points.isEmpty()) return { if (lower) 0.05 else 0.95 }
        val flat = if (lower) points.minOf { it.x } else points.maxOf { it.x }
        if (points.size < 3) return { flat }
        var fit = points
        var a = flat
        var slope = 0.0
        for (k in 0 until 3) {
            if (fit.size < 2) break
            val my = fit.fold(0.0) { acc, p -> acc + p.y } / fit.size
            val mx = fit.fold(0.0) { acc, p -> acc + p.x } / fit.size
            val syy = fit.fold(0.0) { acc, p -> acc + (p.y - my) * (p.y - my) }
            slope = if (syy <= 1e-6) 0.0 else min(max(fit.fold(0.0) { acc, p -> acc + (p.y - my) * (p.x - mx) } / syy, -0.15), 0.15)
            a = mx - slope * my
            val ca = a
            val cs = slope
            val edge = points.filter { if (lower) it.x <= ca + cs * it.y + 0.02 else it.x >= ca + cs * it.y - 0.02 }
            if (edge.size < 2) break
            fit = edge
        }
        val sa = a
        val ss = slope
        val distances = points.map { it.x - (sa + ss * it.y) }
        val offset = if (lower) distances.min() else distances.max()
        val fa = a + offset
        val fs = slope
        return { y -> fa + fs * y }
    }

    /**
     * Satırları balonlara/liste satırlarına toplar: önceki satıra satır yüksekliğinin 0,9 katından yakın ve sol kenarı
     * tutan (0,06'dan az kayan) satır aynı gruba girer. Gönderen adının altındaki ilk satır biraz sola taşabilir; iki
     * satırı geçmiş grupta bir önceki satırın kenarı yeter.
     */
    private fun group(lines: List<TextLine>, lineHeight: Double): List<List<TextLine>> {
        val groups = ArrayList<ArrayList<TextLine>>()
        for (line in lines) {
            val box = line.at()
            val group = groups.lastOrNull()
            if (group != null) {
                val previous = group[group.size - 1].at()
                val shift = box.left - group[0].at().left
                val underSender = group.size == 1 && isSenderText(group[0].text) && shift > -0.14 && shift <= 0.02
                val sameEdge = group.size >= 2 && abs(box.left - previous.left) < 0.06
                if (box.top - previous.bottom <= lineHeight * 0.9 && (abs(shift) < 0.06 || underSender || sameEdge)) {
                    group.add(line)
                    continue
                }
            }
            groups.add(arrayListOf(line))
        }
        return groups
    }

    /**
     * Ekran mesaj listesi mi: başlık "Messages" ya da bir bölüm başlığı ve en az iki çok satırlı grup var; yoksa en az üç
     * çok satırlı grubun üçte ikisi adla başlıyor, başlangıçları (eğik telefonda eğik) tek bir sol kenarda hizalı ve bu
     * kenar ekranın sol %12'sinden içeride.
     */
    private fun isList(groups: List<List<TextLine>>, title: String?): Boolean {
        if (title != null && title.netTrim().trimEnd('.').phoneLower() == "messages") return true
        val rows = groups.filter { it.size >= 2 }
        if (groups.any { it.size == 1 && listHeaders.contains(it[0].text.netTrim().trimEnd('.').phoneLower()) } && rows.size >= 2) return true
        if (rows.size < 3) return false
        if (rows.count { nameLike(it[0].text) } * 3 < rows.size * 2) return false
        val starts = rows.map { Point(it[0].at().top, it[0].at().left) }
        val my = starts.fold(0.0) { acc, p -> acc + p.y } / starts.size
        val mx = starts.fold(0.0) { acc, p -> acc + p.x } / starts.size
        val syy = starts.fold(0.0) { acc, p -> acc + (p.y - my) * (p.y - my) }
        val slope = if (syy <= 1e-9) 0.0 else min(max(starts.fold(0.0) { acc, p -> acc + (p.y - my) * (p.x - mx) } / syy, -0.25), 0.25)
        val aligned = starts.count { abs(it.x - (mx + slope * (it.y - my))) < 0.04 }
        return mx > 0.12 && aligned * 3 >= rows.size * 2
    }

    /** Ad gibi: bir-dört sözcük, cümle noktalaması yok, her sözcük (baştaki parantez/tırnak atlanınca) büyük harfle başlar. */
    private fun nameLike(value: String): Boolean {
        val text = value.netTrim()
        val words = text.spaceWords
        return words.size in 1..4 && text.netIndexOfAny(".!?…") < 0 &&
            words.all { w -> w == "&" || (w.trimStart('(', '"', '\'').firstOrNull()?.isNetUpper ?: false) }
    }

    private fun union(lines: List<TextLine>): TextBox = lines.drop(1).fold(lines[0].at()) { acc, line -> boxUnion(acc, line.at()) }

    /**
     * Liste satırı: ilk satır kişi adı, kalanı son mesajın başı. Tek satırlık grup bir bölüm başlığı, yalnız ad ya da
     * (cümleye benziyorsa) adı okunmamış bir mesaj başıdır.
     */
    private fun listRow(lines: List<TextLine>): PhonePiece {
        val box = union(lines)
        if (lines.size == 1) {
            val text = lines[0].text.netTrim()
            if (words(text) > 3 || text.netIndexOfAny(".!?,") >= 0 || (text.firstOrNull()?.isNetLower ?: false)) {
                return PhonePiece(PhonePieceKind.LIST_ROW, text, box, "")
            }
            if (listHeaders.contains(text.trimEnd('.').phoneLower())) return PhonePiece(PhonePieceKind.SECTION, text, box)
            return PhonePiece(PhonePieceKind.LIST_ROW, "", box, withoutTrailingIcon(text))
        }
        return PhonePiece(
            PhonePieceKind.LIST_ROW, lines.drop(1).joinToString(" ") { it.text.netTrim() }, box,
            withoutTrailingIcon(lines[0].text.netTrim()),
        )
    }

    /**
     * Sohbet parçası. Ortadaki tek satırlık bilinen yazı etikettir; virgüllü ad listesi bölüm; büyük harfli kısa ad
     * konum kartıdır. Balonun sol zarftan uzaklığı 0,08'den çok ve sağ zarfa uzaklığı bunun %60'ından azsa giden mesaj,
     * değilse gelen mesajdır. Gelen balonun ilk satırı gönderen adıysa (grup sohbeti) ad ayrı tutulur.
     */
    private fun piece(lines: List<TextLine>, edgeLeft: Double = 0.05, edgeRight: Double = 0.95): PhonePiece {
        val box = union(lines)
        val text = lines.joinToString(" ") { it.text.netTrim() }
        val middle = (box.left + box.right) / 2
        if (lines.size == 1 && labels.contains(text.netTrim().trimEnd('.', ':').phoneLower()) && abs(middle - 0.5) < 0.15) {
            return PhonePiece(PhonePieceKind.LABEL, text, box)
        }
        if (lines.size == 1 && isNameList(text)) return PhonePiece(PhonePieceKind.SECTION, text.netTrim(), box)
        if (isPlace(text)) return PhonePiece(PhonePieceKind.PLACE, text, box)
        val left = box.left - edgeLeft
        val right = edgeRight - box.right
        val kind = if (left > 0.08 && right < left * 0.6) PhonePieceKind.OUTGOING else PhonePieceKind.INCOMING
        if (kind == PhonePieceKind.INCOMING && lines.size >= 2 && isSender(lines[0], lines[1])) {
            return PhonePiece(kind, lines.drop(1).joinToString(" ") { it.text.netTrim() }, box, lines[0].text.netTrim())
        }
        return PhonePiece(kind, text, box)
    }

    /** Balonun ilk satırı gönderen adı mı: ada benzer ve altındaki satırdan (en az 12 karakter sayılarak) uzun değil. */
    private fun isSender(name: TextLine, next: TextLine): Boolean =
        isSenderText(name.text) && name.text.netTrim().length <= max(next.text.netTrim().length, 12)

    /** Gönderen adı gibi: bir-üç sözcük, noktalama yok, her sözcük büyük harfle başlar ve yalnız harftir. */
    private fun isSenderText(value: String): Boolean {
        val text = value.netTrim()
        val words = text.spaceWords
        return words.size in 1..3 && text.netIndexOfAny(".,!?:…") < 0 && words.all { w -> w[0].isNetUpper && w.all { it.isNetLetter } }
    }

    /** Grup sohbeti başlığının altındaki üye sayısı ("3 members"). */
    private fun isMemberCount(text: String): Boolean = memberCount.containsMatchIn(text.netTrim())

    /**
     * Sohbette giden balon var mı: sağ kenara yaslı (en sağdan 0,06 içinde), en soldan 0,25'ten çok içeride ve ekranı
     * boydan boya kaplamayan bir grup. Listede böyle satır olmaz.
     */
    private fun hasOutgoing(groups: List<List<TextLine>>): Boolean {
        if (groups.size < 2) return false
        val boxes = groups.map(::union)
        val minLeft = boxes.minOf { it.left }
        val maxRight = boxes.maxOf { it.right }
        return boxes.any { it.left - minLeft > 0.25 && maxRight - it.right < 0.06 && it.right - it.left < 0.6 }
    }

    /**
     * Satırın başındaki simge okumasını atar ("o Lucia", "@ Pelican Bay"): baştaki en çok üç karakterlik parça tek küçük
     * harf ya da simgeye benzeyen harf (0, C, G, O, Q) ise ve arkası büyük harfle başlıyorsa, ya da parçada harf az
     * olup arkasında en az üç harf varsa. Kutunun solu atılan karakter oranında kırpılır.
     */
    fun withoutIcon(line: TextLine): TextLine {
        val text = line.text.netTrimStart()
        val space = text.indexOf(' ')
        val box = line.box
        if (space !in 1..3 || box == null) return line
        val icon = text.substring(0, space)
        val rest = text.substring(space + 1).netTrimStart()
        val glyph = icon.length == 1 && (icon[0].isNetLower || "0CGOQ".indexOf(icon[0]) >= 0)
        if ((!glyph || rest.isEmpty() || !rest[0].isNetUpper || (!icon[0].isNetLower && rest.spaceWords.size > 3)) &&
            (icon.count { it.isNetLetter } > 1 || icon.all { it.isNetLetter } || rest.count { it.isNetLetter } < 3)
        ) {
            return line
        }
        val cut = (box.right - box.left) * (text.length - rest.length).toDouble() / max(1, text.length).toDouble()
        return TextLine(rest, TextBox(box.left + cut, box.top, box.right, box.bottom))
    }

    /**
     * Virgüllü ad listesi ("Lucia, Jason, Cal Hampton"): grup sohbetinde üyeler. Her parça bir-iki büyük harfli sözcük;
     * son parçada büyük harfli sözcüklerden sonra gelen yazı kesilir.
     */
    fun isNameList(value: String): Boolean {
        val parts = value.netTrim().split(',').map { it.netTrim() }
        if (parts.size < 2) return false
        for ((i, part) in parts.withIndex()) {
            var words = part.spaceWords
            if (i == parts.size - 1) {
                words = words.takeWhile { it.isNotEmpty() && it[0].isNetUpper && it.count { c -> c.isNetLetter } >= 2 }
            }
            if (words.isEmpty() || words.size > 2 || !words.all { w -> w[0].isNetUpper && w.all { it.isNetLetter || "'-.".indexOf(it) >= 0 } }) {
                return false
            }
        }
        return true
    }

    /** Addan sonraki tek karakterlik simge okumasını atar; rakamsa (sayaç olabilir) kalır. */
    fun withoutTrailingIcon(name: String): String {
        val space = name.lastIndexOf(' ')
        if (space <= 0 || name.length - space - 1 != 1 || name[name.length - 1].isNetDigit) return name
        return name.substring(0, space).netTrimEnd()
    }

    /** Konum kartı gibi: iki-dört sözcük, noktalama yok, her sözcük büyük harfle başlar ("Pelican Bay Marina"). */
    fun isPlace(text: String): Boolean {
        val words = text.netTrim().spaceWords
        return words.size in 2..4 && text.netIndexOfAny(".,!?:…") < 0 && words.all { it[0].isNetUpper || it == "&" }
    }

    private fun words(text: String): Int = text.spaceWords.size
}

/** İki kutuyu içine alan kutu (Swift: TextBox.union); telefon dosyalarına özel. */
internal fun boxUnion(a: TextBox, b: TextBox): TextBox =
    TextBox(min(a.left, b.left), min(a.top, b.top), max(a.right, b.right), max(a.bottom, b.bottom))
