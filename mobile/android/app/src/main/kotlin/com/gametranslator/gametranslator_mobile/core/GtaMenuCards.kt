// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.max
import kotlin.math.min

/** Menü kartındaki bir satır: yazısı, büyük harfle mi, solundaki simge ve sağa yaslı değeri (fiyat, sayı) (Windows: MenuCardRow). */
data class MenuCardRow(
    val text: String,
    val caps: Boolean,
    val icon: PixelRect? = null,
    val value: String = "",
    val valueRect: PixelRect? = null,
    val valueColor: Rgb? = null,
)

/** Kartın altında duran düğme ipucu (büyük harfli eylem) ve yeri (Windows: MenuPrompt). */
data class MenuPrompt(val text: String, val rect: PixelRect)

/**
 * Okunmuş menü kartı: çerçeve, üstteki renkli çizgi ve kalınlığı, başlık resmi, başlığın üstündeki küçük satır ([head]),
 * büyük harfli başlık ve satırlar. [label]: tek satırlık etiket. [bg]: kartın zemin rengi (çeviri bu renkle boyanır);
 * [below]: kartın (ve altındaki ipuçlarının) bittiği satır, kurulurken çerçevenin alt kenarı (Windows: MenuCard).
 */
data class MenuCard(
    val rect: PixelRect,
    val border: Rgb?,
    val borderHeight: Int,
    val picture: PixelRect?,
    val head: String,
    val title: String,
    val rows: List<MenuCardRow>,
    val label: Boolean,
    val bg: Rgb = Rgb(30, 30, 40),
    val prompts: List<MenuPrompt> = emptyList(),
    val below: Int = rect.bottom,
)

/**
 * GTA 6 menü kartlarının okunması ([GtaMenuVision] kartın yerini bulduktan sonra): kart yazı bantlarına bölünür, resim /
 * simge / sağdaki değer ayrılır, kart siyah-üstü-beyaza çevrilip yazı tanımaya verilir ve satırlar başlık, satır ve
 * değer olarak toplanır (Windows: GtaMenuCards.cs).
 */
object GtaMenuCards {
    /** Kartta yatay bir yazı bandı: üst-alt satırı ve içindeki sözcük kutuları. */
    internal data class InkBand(val top: Int, val bottom: Int, val words: List<PixelRect>) {
        val mid: Int get() = (top + bottom) / 2
    }

    /** Bir bandın parçaları: yazı sözcükleri, sağdaki değer, soldaki resim ya da simge ve okunan yazı. */
    private class Part(val band: InkBand, var text: List<PixelRect>) {
        var value: List<PixelRect> = emptyList()
        var picture: PixelRect? = null
        var icon: PixelRect? = null
        /** Yazı simgeye yer bırakacak kadar içeriden başlıyor. */
        var indented = false
        var read = ""
        var caps = false

        /** Sözcük yüksekliklerinin ortancası (başlık satırını ayırmak için). */
        val cap: Int get() = if (text.isEmpty()) 0 else text.map { it.h }.sorted()[text.size / 2]
    }

    /** 1920 genişliğindeki karede verilen piksel ölçüsünü bu kareye ölçekler. */
    private fun scale(frame: PixelImage, pixels1920: Double): Int = menuRound(frame.width * pixels1920 / 1920)

    private fun scale(frame: PixelImage, pixels1920: Int): Int = scale(frame, pixels1920.toDouble())

    /**
     * Alandaki yazı bantlarını bulur: yazı pikseli olan satırlar birleşir (küçük boşluklar atlanır), her bant da sütun
     * boşluklarından sözcüklere bölünür. Çok ince bantlar (çizgi, gürültü) atılır.
     */
    internal fun bands(frame: PixelImage, x0: Int, x1: Int, y0: Int, y1: Int): List<InkBand> {
        val w = max(0, x1 - x0)
        val h = max(0, y1 - y0)
        val ink = BooleanArray(w * h)
        val perRow = IntArray(h)
        for (y in 0 until h) {
            for (x in 0 until w) {
                if (GtaMenuVision.ink(GtaPhoneVision.px(frame, x0 + x, y0 + y))) {
                    ink[y * w + x] = true
                    perRow[y]++
                }
            }
        }
        val rowGap = max(2, menuRound(frame.height * 4 / 1080.0))
        val minHeight = max(4, menuRound(frame.height * 8 / 1080.0))
        val wordGap = max(3, scale(frame, 6.5))
        val result = ArrayList<InkBand>()
        var start = -1
        var last = -1

        fun close() {
            if (start < 0) return
            if (last - start + 1 >= minHeight) {
                val words = ArrayList<PixelRect>()
                var from = -1
                var to = -1

                // Biten sözcüğün kutusunu ekler.
                fun word() {
                    if (from < 0) return
                    var top = Int.MAX_VALUE
                    var bottom = -1
                    for (y in start..last) {
                        for (x in from..to) {
                            if (ink[y * w + x]) {
                                top = min(top, y)
                                bottom = max(bottom, y)
                            }
                        }
                    }
                    words.add(PixelRect(x0 + from, y0 + top, to - from + 1, bottom - top + 1))
                    from = -1
                }

                for (x in 0 until w) {
                    var any = false
                    var y = start
                    while (y <= last && !any) {
                        any = ink[y * w + x]
                        y++
                    }
                    if (!any) continue
                    if (from >= 0 && x - to > wordGap) word()
                    if (from < 0) from = x
                    to = x
                }
                word()
                if (words.isNotEmpty()) result.add(InkBand(y0 + start, y0 + last + 1, words))
            }
            start = -1
        }

        for (y in 0 until h) {
            if (perRow[y] < 2) continue
            if (start >= 0 && y - last > rowGap) close()
            if (start < 0) start = y
            last = y
        }
        close()
        return result
    }

    /**
     * Kartı okur. Resim, simge ve değerler zemin rengiyle boyanıp kart tek seferde yazı tanımaya verilir; satırlar
     * bantlara dağıtılır. Kartın başındaki büyük harfli ve iri satırlar başlıktır (üstlerindeki küçük büyük harfli satır
     * başlık üstüdür); büyük harfsiz ve değersiz art arda satırlar tek paragrafa birleşir. Okunacak yazı yoksa null.
     */
    fun read(frame: PixelImage, reader: GtaPhoneReader, box: MenuBox): MenuCard? {
        val height = frame.height
        val textLeft = box.rect.x + menuRound(frame.width * GtaMenuVision.TEXT_INSET)
        val top = box.rect.y + (if (box.line == null) 3 else box.lineHeight + 2)
        val bottom = box.rect.bottom - 2
        val right = box.rect.right - max(2, scale(frame, 4))
        var parts = bands(frame, textLeft - max(2, scale(frame, 5)), right, top, bottom).map { split(frame, it, textLeft, box) }
        if (parts.isEmpty()) return null

        val card = frame.crop(box.rect.x, box.rect.y, box.rect.w, box.rect.h)
        for (part in parts) {
            part.picture?.let { paint(card, grow(it, 3).moved(-box.rect.x, -box.rect.y), box.bg) }
            if (part.indented && part.text.isNotEmpty()) {
                // Simge yazı tanımayı şaşırtmasın diye satırın solu silinir.
                val from = textLeft - scale(frame, 6)
                paint(card, PixelRect(from, part.band.mid - scale(frame, 20), part.text[0].x - scale(frame, 4) - from, scale(frame, 40))
                    .moved(-box.rect.x, -box.rect.y), box.bg)
            }
            if (part.value.isNotEmpty()) {
                // Değer ayrıca okunur; kart okunurken değerden kartın sağ kenarına kadar zeminle boyanır.
                val grown = grow(union(part.value), 5)
                val value = PixelRect(grown.x, grown.y, box.rect.right - grown.x, grown.h)
                paint(card, value.moved(-box.rect.x, -box.rect.y), GtaPhoneVision.px(frame, value.x - 6, part.band.top - 5))
            }
        }
        blackOnWhite(card, box.bg)
        val lines = reader.readLines(card, PixelRect(0, 0, card.width, card.height)).map { PhoneOcrLine(it.text, it.rect.moved(box.rect.x, box.rect.y)) }
        val slack = max(2, menuRound(height * 5 / 1080.0))
        for (part in parts) {
            val own = lines.filter { it.rect.midY >= part.band.top - slack && it.rect.midY < part.band.bottom + slack }.sortedBy { it.rect.x }
            part.read = tidy(own.joinToString(" ") { it.text })
            // Kart bütün okunurken kaçan satır tek başına yeniden okunur.
            if (part.read.isEmpty() && part.text.isNotEmpty()) {
                part.read = tidy(readArea(frame, reader, grow(union(part.text), max(6, scale(frame, 10))), box.bg))
            }
            part.caps = isCaps(part.read)
        }
        parts = parts.filter { it.read.isNotEmpty() || it.value.isNotEmpty() }
        if (parts.isEmpty()) return null

        if (box.label) {
            val text = parts.map { it.read }.filter { it.isNotEmpty() }.joinToString(" ")
            if (MenuText.letterCount(text) < 2) return null
            return MenuCard(box.rect, null, 0, null, "", "", listOf(MenuCardRow(text, caps = false)), label = true, bg = box.bg)
        }

        // Başlık harfleri 1080p'de 21,5 pikselden iridir.
        val titleHeight = height * 21.5 / 1080
        var i = 0
        var head = ""
        var title = ""
        var titlePicture: PixelRect? = null
        if (parts.size > 1 && parts[0].caps && parts[0].value.isEmpty() && parts[0].picture == null && parts[0].cap < titleHeight &&
            parts[1].caps && parts[1].cap >= titleHeight
        ) {
            head = parts[0].read
            i = 1
        }
        while (i < parts.size && parts[i].caps && parts[i].value.isEmpty() && parts[i].cap >= titleHeight) {
            title = MenuText.trim(title + " " + parts[i].read)
            if (titlePicture == null) titlePicture = parts[i].picture
            i++
        }
        val rows = ArrayList<MenuCardRow>()
        var previous: Part? = null
        while (i < parts.size) {
            val part = parts[i]
            val plain = !part.caps && part.value.isEmpty() && part.read.isNotEmpty()
            // Bir önceki düz satırın devamı (aynı girintide, simgesiz): paragrafa eklenir.
            var continues = false
            val lastRow = rows.lastOrNull()
            if (plain && previous != null && lastRow != null && !lastRow.caps && lastRow.valueRect == null && part.icon == null) {
                continues = part.indented == previous.indented
            }
            if (continues) {
                rows[rows.size - 1] = lastRow!!.copy(text = lastRow.text + " " + part.read)
            } else {
                val value = readValue(frame, reader, part, box.bg)
                rows.add(MenuCardRow(part.read, part.caps, part.icon, value.text, value.rect, value.color))
            }
            previous = if (plain) part else null
            i++
        }
        if (title.isEmpty() && rows.none { MenuText.letterCount(it.text) >= 3 }) return null
        return MenuCard(box.rect, box.line, box.lineHeight, titlePicture, head, title, rows, label = false, bg = box.bg)
    }

    /** Kartın altında ipucu olabilir mi: kart ekranın üst yarısında kalıyorsa. */
    internal fun hasPrompts(frame: PixelImage, card: PixelRect): Boolean =
        (card.y + card.bottom) / 2.0 < frame.height / 2.0 - frame.height * 5 / 1080.0

    /**
     * Kartın hemen altındaki düğme ipuçlarını okur: zeminden bağımsız olsun diye yalnız koyu kenarlı beyaz yazı bırakılır
     * ([whiteOnAnything]); her satırdan baştaki ve sondaki büyük harfli olmayan parçalar atılır.
     */
    internal fun readPrompts(frame: PixelImage, reader: GtaPhoneReader, box: MenuBox): List<MenuPrompt> {
        val height = frame.height
        val x = box.rect.x + scale(frame, 12)
        val area = PixelRect(x, box.rect.bottom + menuRound(height * 8 / 1080.0), scale(frame, 420), menuRound(height * 96 / 1080.0))
        val image = frame.crop(area.x, area.y, area.w, area.h)
        if (image.height < height * 40 / 1080.0 || !whiteOnAnything(image, height)) return emptyList()

        fun word(t: String) = MenuText.letterCount(t) >= 3 && isCaps(t)

        val prompts = ArrayList<MenuPrompt>()
        for (line in GtaPhoneReader.visualLines(reader.readLines(image, PixelRect(0, 0, image.width, image.height)))) {
            val words = MenuText.spaceWords(line.text).toMutableList()
            while (words.isNotEmpty() && !word(words.first())) words.removeAt(0)
            while (words.isNotEmpty() && !word(words.last())) words.removeAt(words.size - 1)
            val text = tidy(words.joinToString(" "))
            // İpucu yazısı 1080p'de 12–44 piksel boyunda ve kartın sol kenarına yakın başlar.
            if (text.length < 3 || !isCaps(text) || line.rect.h < height * 12 / 1080.0 || line.rect.h > height * 44 / 1080.0 ||
                line.rect.x > scale(frame, 70)
            ) continue
            prompts.add(MenuPrompt(text, PixelRect(x, area.y + line.rect.y, max(line.rect.right, scale(frame, 60)), line.rect.h)))
        }
        return prompts
    }

    /**
     * Resmi yerinde siyah-üstü-beyaza çevirir: en açık piksellere göre bir beyaz eşiği seçilir ve yalnız yakınında koyu
     * piksel olan (yani koyu kenarlı) beyaz pikseller siyah yazı olarak kalır. Döner: yazı payı makul mü (%1–%30).
     */
    private fun whiteOnAnything(image: PixelImage, frameHeight: Int): Boolean {
        val width = image.width
        val height = image.height
        val histogram = IntArray(256)
        for (y in 0 until height) for (x in 0 until width) histogram[GtaPhoneVision.px(image, x, y).low]++
        // Piksellerin en açık %0,4'ünün başladığı düzey.
        var level = 255
        var seen = 0
        while (level > 120) {
            seen += histogram[level]
            if (seen * 250 >= width * height) break
            level--
        }
        val white = max(140, level * 84 / 100)
        val reach = max(2, menuRound(frameHeight * 4 / 1080.0))
        val text = BooleanArray(width * height)
        var count = 0
        for (y in 0 until height) {
            for (x in 0 until width) {
                val p = GtaPhoneVision.px(image, x, y)
                if (p.low < white || p.high - p.low > 45) continue
                var outlined = false
                var d = 1
                while (d <= reach && !outlined) {
                    outlined = (x >= d && GtaPhoneVision.px(image, x - d, y).high < 70) ||
                        (x + d < width && GtaPhoneVision.px(image, x + d, y).high < 70) ||
                        (y >= d && GtaPhoneVision.px(image, x, y - d).high < 70) ||
                        (y + d < height && GtaPhoneVision.px(image, x, y + d).high < 70)
                    d++
                }
                text[y * width + x] = outlined
                if (outlined) count++
            }
        }
        for (i in 0 until width * height) image.pixels[i] = if (text[i]) OPAQUE_BLACK else OPAQUE_WHITE
        return count * 100 > width * height && count * 100 < width * height * 30
    }

    private const val OPAQUE_BLACK = 0xFF000000.toInt()
    private const val OPAQUE_WHITE = 0xFFFFFFFF.toInt()

    /**
     * Bandı parçalarına ayırır: solda kare resim (yazı 1080p'de ~50–63 piksel içeriden başlıyorsa ve kare dolu ise), yoksa
     * küçük simge (yazı ~36–62 piksel içeride), ve sağ kenara dayanan, aradaki en geniş boşluktan sonraki değer.
     */
    private fun split(frame: PixelImage, band: InkBand, textLeft: Int, box: MenuBox): Part {
        val words = band.words.sortedBy { it.x }
        val part = Part(band, words)
        val size = scale(frame, 48)
        val afterPicture = words.filter { it.right - textLeft > scale(frame, 51) }
        val firstAfter = afterPicture.firstOrNull()
        if (firstAfter != null && firstAfter.x - textLeft >= scale(frame, 50) && firstAfter.x - textLeft <= scale(frame, 63)) {
            val mid = firstAfter.y + firstAfter.h / 2
            val square = PixelRect(textLeft - max(1, scale(frame, 1)), mid - size / 2, size, size)
            if (filled(frame, square, box.bg) >= 0.5) {
                part.picture = square
                part.text = afterPicture
            }
        }
        if (part.picture == null) {
            val lead = ArrayList<PixelRect>()
            for (w in words) {
                if (w.right - textLeft <= scale(frame, 33)) lead.add(w) else break
            }
            val rest = words.drop(lead.size)
            val restFirst = rest.firstOrNull()
            // Soldaki parça yazıya çok yakınsa simge değil yazının kendisidir (iri tek harf hariç).
            if (restFirst != null && restFirst.x - textLeft >= scale(frame, 36) && restFirst.x - textLeft <= scale(frame, 62) &&
                (lead.isEmpty() || restFirst.x - lead[lead.size - 1].right >= scale(frame, 13) ||
                    (lead.size == 1 && lead[0].h >= frame.height * 25.5 / 1080 && restFirst.x - lead[0].right >= scale(frame, 10)))
            ) {
                part.indented = true
                part.text = rest
                part.icon = iconBox(frame, textLeft, restFirst, box)
            }
        }
        val text = part.text
        var widest = -1
        if (text.size > 1) {
            for (i in 1 until text.size) {
                if (widest < 0 || text[i].x - text[i - 1].right > text[widest].x - text[widest - 1].right) widest = i
            }
        }
        if (widest > 0 && text[widest].x - text[widest - 1].right >= scale(frame, 50) && box.rect.right - text[text.size - 1].right <= scale(frame, 64)) {
            part.value = text.subList(widest, text.size).toList()
            part.text = text.subList(0, widest).toList()
        }
        return part
    }

    /** Alanın (ikide bir örneklenmiş) zeminden belirgin farklı piksel payı. */
    private fun filled(frame: PixelImage, r: PixelRect, bg: Rgb): Double {
        var total = 0
        var hits = 0
        var y = r.y
        while (y < r.bottom) {
            var x = r.x
            while (x < r.right) {
                total++
                if (Rgb.distance(GtaPhoneVision.px(frame, x, y), bg) >= 18) hits++
                x += 2
            }
            y += 2
        }
        return if (total == 0) 0.0 else hits.toDouble() / total
    }

    /** Yazının solundaki simgenin kutusu: zeminden farklı piksellerin sınırı; çok küçükse null. */
    private fun iconBox(frame: PixelImage, textLeft: Int, text: PixelRect, box: MenuBox): PixelRect? {
        val x0 = textLeft - scale(frame, 3)
        val x1 = text.x - scale(frame, 6)
        val mid = text.y + min(text.h, scale(frame, 20)) / 2
        val reach = scale(frame, 18)
        var left = Int.MAX_VALUE
        var top = Int.MAX_VALUE
        var right = -1
        var bottom = -1
        var y = max(box.rect.y, mid - reach)
        while (y <= min(box.rect.bottom - 1, mid + reach)) {
            var x = x0
            while (x <= x1) {
                if (Rgb.distance(GtaPhoneVision.px(frame, x, y), box.bg) >= 24) {
                    left = min(left, x)
                    top = min(top, y)
                    right = max(right, x)
                    bottom = max(bottom, y)
                }
                x++
            }
            y++
        }
        if (right < 0 || right - left + 1 < scale(frame, 8) || bottom - top + 1 < scale(frame, 8)) return null
        return grow(PixelRect(left, top, right - left + 1, bottom - top + 1), 1)
    }

    /** Satırın değeri: yazısı, yeri ve rengi. */
    private class ValueRead(val text: String, val rect: PixelRect?, val color: Rgb?)

    /**
     * Satırın sağdaki değerini okur: satır bütün okunur ve değerin hizasından sonraki yazı alınır (bulunamazsa satırın
     * kendi sözcükleri atlanır); olmazsa değer tek başına okunur. Rengi parlak piksellerin üst üçte birinden.
     */
    private fun readValue(frame: PixelImage, reader: GtaPhoneReader, part: Part, bg: Rgb): ValueRead {
        if (part.value.isEmpty()) return ValueRead("", null, null)
        val value = union(part.value)
        var text = ""
        if (part.text.isNotEmpty()) {
            val area = grow(PixelRect.union(union(part.text), value), max(6, scale(frame, 10)))
            val from = value.x - area.x - scale(frame, 24)
            val lines = readAreaLines(frame, reader, area, bg)
            val right = lines.filter { it.rect.x >= from }
            text = if (right.isNotEmpty()) {
                valueText(right.joinToString(" ") { it.text })
            } else {
                val all = MenuText.spaceWords(lines.joinToString(" ") { it.text })
                valueText(all.drop(MenuText.spaceWords(part.read).size).joinToString(" "))
            }
        }
        if (text.isEmpty()) text = valueText(readArea(frame, reader, grow(value, max(6, scale(frame, 9))), bg))
        val bright = ArrayList<Rgb>()
        for (y in value.y until max(value.y, value.bottom)) {
            for (x in value.x until max(value.x, value.right)) {
                val p = GtaPhoneVision.px(frame, x, y)
                if (p.high >= 110) bright.add(p)
            }
        }
        if (bright.isEmpty()) return ValueRead(text, value, null)
        // OrderByDescending(High) kararlıdır: eşit parlaklıktakiler ilk sıralarını korur.
        val ordered = bright.sortedByDescending { it.high }
        return ValueRead(text, value, GtaPhoneVision.median(ordered.take(max(1, bright.size / 3))))
    }

    /**
     * Okunan değerden yalnız değer sayılacak parçaları bırakır: rakam, ayraç ya da büyük harfli sözcük. Harfsiz sonuçta
     * para birimi ya da ayraç yoksa boş döner.
     */
    internal fun valueText(read: String): String {
        fun dash(t: String) = t == "/" || t == "-" || t == "–" || t == "—"

        val tokens = MenuText.spaceWords(tidy(read))
            .filter { MenuText.hasAsciiDigit(it) || dash(it) || (MenuText.letterCount(it) >= 3 && isCaps(it)) }.toMutableList()
        while (tokens.isNotEmpty() && dash(tokens.last())) tokens.removeAt(tokens.size - 1)
        while (tokens.isNotEmpty() && dash(tokens.first())) tokens.removeAt(0)
        val text = tokens.joinToString(" ")
        if (MenuText.letterCount(text) < 3 && (!MenuText.hasAsciiDigit(text) || text.none { it in "$€£/%-–+:" })) return ""
        return text
    }

    /** Alanı siyah-üstü-beyaza çevirip okur; satırlar soldan sağa. */
    private fun readAreaLines(frame: PixelImage, reader: GtaPhoneReader, area: PixelRect, bg: Rgb): List<PhoneOcrLine> {
        val image = frame.crop(area.x, area.y, area.w, area.h)
        blackOnWhite(image, bg)
        return reader.readLines(image, PixelRect(0, 0, image.width, image.height)).sortedBy { it.rect.x }
    }

    private fun readArea(frame: PixelImage, reader: GtaPhoneReader, area: PixelRect, bg: Rgb): String =
        readAreaLines(frame, reader, area, bg).joinToString(" ") { it.text }

    /**
     * Resmi yerinde koyu zeminli açık yazıdan beyaz zeminli siyah yazıya çevirir: parlaklık, zeminin biraz üstü ile en
     * açık piksellerin düzeyi arasında yeniden ölçeklenir ve tersine çevrilir.
     */
    private fun blackOnWhite(image: PixelImage, bg: Rgb) {
        val total = image.width * image.height
        val histogram = IntArray(256)
        for (i in 0 until total) histogram[brightest(image.pixels[i])]++
        // Piksellerin en açık %0,5'inin başladığı düzey.
        var level = 255
        var seen = 0
        while (level > 140) {
            seen += histogram[level]
            if (seen * 200 >= total) break
            level--
        }
        val black = max(bg.high + 25, min(105, level / 2))
        val range = max(30, level - black)
        for (i in 0 until total) {
            val shade = 255 - ((brightest(image.pixels[i]) - black) * 255 / range).coerceIn(0, 255)
            image.pixels[i] = (0xFF shl 24) or (shade shl 16) or (shade shl 8) or shade
        }
    }

    private fun brightest(p: Int): Int = max((p shr 16) and 0xFF, max((p shr 8) and 0xFF, p and 0xFF))

    /** Harflerin en az %90'ı büyük (en az iki harf). */
    internal fun isCaps(text: String): Boolean {
        val letters = MenuText.letterCount(text)
        return letters >= 2 && MenuText.upperCount(text) * 10 >= letters * 9
    }

    /** Baştaki ve sondaki harf ya da rakam içermeyen kırıntıları atar ("&", "$" gibi anlamlılar kalır). */
    internal fun tidy(text: String): String {
        fun junk(token: String) = token.none { MenuText.isLetterOrDigit(it) } && token !in setOf("&", "/", "-", "–", "+", "$")

        val tokens = MenuText.spaceWords(text).toMutableList()
        while (tokens.isNotEmpty() && junk(tokens.first())) tokens.removeAt(0)
        while (tokens.isNotEmpty() && junk(tokens.last())) tokens.removeAt(tokens.size - 1)
        return tokens.joinToString(" ")
    }

    private fun grow(r: PixelRect, by: Int): PixelRect = PixelRect(r.x - by, r.y - by, r.w + 2 * by, r.h + 2 * by)

    private fun union(rects: List<PixelRect>): PixelRect = rects.drop(1).fold(rects[0]) { a, b -> PixelRect.union(a, b) }

    /** Alanı (karenin içinde kalan kısmını) verilen renkle boyar; saydamlık değişmez. */
    private fun paint(image: PixelImage, r: PixelRect, color: Rgb) {
        val rgb = (color.r shl 16) or (color.g shl 8) or color.b
        for (y in max(0, r.y) until min(image.height, r.bottom)) {
            for (x in max(0, r.x) until min(image.width, r.right)) {
                val i = y * image.width + x
                image.pixels[i] = (image.pixels[i] and 0xFF000000.toInt()) or rgb
            }
        }
    }
}

/**
 * Menü yazılarında C#'ın karakter kuralları: sayımlar UTF-16 birimleri üzerinden, kategoriler .NET'teki gibi (Kotlin'in
 * isUpperCase'i Other_Uppercase'i de sayar, isWhitespace'i .NET'ten farklıdır; burada .NET karşılıkları kullanılır).
 */
internal object MenuText {
    /** C# char.IsLetter (Lu, Ll, Lt, Lm, Lo). */
    fun isLetter(c: Char): Boolean = when (Character.getType(c).toByte()) {
        Character.UPPERCASE_LETTER, Character.LOWERCASE_LETTER, Character.TITLECASE_LETTER, Character.MODIFIER_LETTER,
        Character.OTHER_LETTER -> true
        else -> false
    }

    /** C# char.IsUpper (yalnız Lu). */
    fun isUpper(c: Char): Boolean = Character.getType(c).toByte() == Character.UPPERCASE_LETTER

    /** C# char.IsLetterOrDigit. */
    fun isLetterOrDigit(c: Char): Boolean = isLetter(c) || Character.getType(c).toByte() == Character.DECIMAL_DIGIT_NUMBER

    /** C# char.IsWhiteSpace: Zs, Zl, Zp, \t–\r, U+0085. */
    fun isWhiteSpace(c: Char): Boolean = when (Character.getType(c).toByte()) {
        Character.SPACE_SEPARATOR, Character.LINE_SEPARATOR, Character.PARAGRAPH_SEPARATOR -> true
        else -> c in '\t'..'\r' || c == '\u0085'
    }

    fun letterCount(text: String): Int = text.count { isLetter(it) }

    fun upperCount(text: String): Int = text.count { isUpper(it) }

    /** C# Any(char.IsAsciiDigit). */
    fun hasAsciiDigit(text: String): Boolean = text.any { it in '0'..'9' }

    /** C# Trim(). */
    fun trim(text: String): String = text.trim { isWhiteSpace(it) }

    /** C# TrimEnd(chars). */
    fun trimEnd(text: String, chars: String): String = text.trimEnd { it in chars }

    /** C# Split(' ', StringSplitOptions.RemoveEmptyEntries). */
    fun spaceWords(text: String): List<String> = text.split(' ').filter { it.isNotEmpty() }

    /** C# int.TryParse (yalnız ASCII rakamlar); olmazsa null. */
    fun parseInt(text: String): Int? = if (text.isNotEmpty() && text.all { it in '0'..'9' }) text.toIntOrNull() else null

    /** C# char.ToUpperInvariant (basit eşleme). */
    fun upper(c: Char): Char = Character.toUpperCase(c)

    /** C# ToUpperInvariant. */
    fun upperInvariant(text: String): String {
        val out = StringBuilder(text.length)
        for (c in text) out.append(upper(c))
        return out.toString()
    }

    /** C# ToLowerInvariant ("İ" → "i"). */
    fun lowerInvariant(text: String): String {
        val out = StringBuilder(text.length)
        for (c in text) out.append(Character.toLowerCase(c))
        return out.toString()
    }

    /** Kültüre göre büyütme: Türkçe ve Azericede "i" → "İ", gerisi değişmez kurala göre. */
    fun upper(text: String, turkish: Boolean): String {
        if (!turkish) return upperInvariant(text)
        val out = StringBuilder(text.length)
        for (c in text) out.append(if (c == 'i') 'İ' else upper(c))
        return out.toString()
    }
}
