// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** GTA 6 duraklatma menüsünün üstündeki sekme çubuğu: sözcük kutuları ve renkli (seçili) olanın sırası (Windows: MenuBar). */
data class MenuBar(val words: List<PixelRect>, val selected: Int)

/**
 * Görüntüden bulunan menü kartı: dış çerçeve, üstteki renkli çizgi (yoksa null) ve kalınlığı, kartın düz zemin rengi.
 * [label]: çizgisiz, tek satırlık kısa etiket (kart değil) (Windows: MenuBox).
 */
data class MenuBox(val rect: PixelRect, val line: Rgb?, val lineHeight: Int, val bg: Rgb, val label: Boolean)

/** Menü sekmesi: kutusu, yazısının kutusu, zemin ve yazı rengi, seçili mi ve İngilizce adı (Windows: MenuTab). */
data class MenuTab(val rect: PixelRect, val text: PixelRect, val bg: Rgb, val fg: Rgb, val selected: Boolean, val en: String)

/** Menü dosyalarında C#'ın tamsayı yuvarlamasıyla aynı yuvarlama: `(int)Math.Round(value)` (yarıda çifte). */
internal fun menuRound(value: Double): Int = Math.rint(value).toInt()

/**
 * GTA 6 menülerinin piksel düzeyinde tanınması: sekme çubuğu, harita kenarındaki simge şeridi ve bilgi kartları.
 * Ölçüler 1920×1080 kareye göre verilir ve karenin boyutuna ölçeklenir; yazı tanıma burada çalışmaz
 * (Windows: GtaMenuVision.cs).
 */
object GtaMenuVision {
    /** Solda sabit duran kartın (harita, ayarlar) kenarları, kare genişliğine oranla. */
    private const val FIXED_LEFT = 159.0 / 1920.0
    private const val FIXED_RIGHT = 663.0 / 1920.0

    /** İmlecin yanında açılan kartın kenarları; dikeyde ekranın ortasına hizalıdır. */
    private const val CURSOR_LEFT = 1031.0 / 1920.0
    private const val CURSOR_RIGHT = 1566.0 / 1920.0

    /** Kartın sol kenarından yazının başladığı yere kadar olan boşluk (1920'de 20 piksel). */
    internal const val TEXT_INSET = 20.0 / 1920.0

    /** Satırların ortalama rengi (kanal başına). */
    private class Mean(val r: Double, val g: Double, val b: Double)

    /** Kareye oranla verilen alanı piksel dikdörtgenine çevirir (en az 1×1). */
    internal fun area(frame: PixelImage, x: Double, y: Double, w: Double, h: Double): PixelRect =
        PixelRect((x * frame.width).toInt(), (y * frame.height).toInt(), max(1, (w * frame.width).toInt()), max(1, (h * frame.height).toInt()))

    /** Beyaza yakın, renksiz açık piksel (seçili olmayan sekme yazısı). */
    internal fun white(p: Rgb): Boolean = p.low >= 140 && p.high - p.low <= 45

    /** Parlak ve belirgin renkli piksel (seçili sekmenin vurgu rengi). */
    internal fun tinted(p: Rgb): Boolean = p.high >= 130 && p.high - p.low >= 50

    /** Koyu kart zemininde yazı sayılacak kadar parlak piksel. */
    internal fun ink(p: Rgb): Boolean = p.high >= 130

    /**
     * Ekranın üstündeki sekme çubuğunu arar: koyu zeminde aynı hizada 4–10 kısa sözcük, ilk ve son sözcük benzer
     * genişlikte ve ortaya göre simetrik (kenarlardaki düğme simgeleri), aralarında tam bir tanesi renkli. Bulamazsa null.
     */
    fun hubBar(frame: PixelImage): MenuBar? {
        val width = frame.width
        val fh = frame.height
        if (width < 640 || fh < 360) return null
        val band = area(frame, 0.28, 0.024, 0.44, 0.0375)
        // 0: zemin, 1: beyaz yazı, 2: renkli yazı.
        val ink = ByteArray(band.w * band.h)
        var inked = 0
        var dark = 0
        for (y in 0 until band.h) {
            for (x in 0 until band.w) {
                val p = GtaPhoneVision.px(frame, band.x + x, band.y + y)
                val kind = if (tinted(p)) 2 else if (white(p)) 1 else 0
                ink[y * band.w + x] = kind.toByte()
                if (kind != 0) inked++ else if (p.high <= 110) dark++
            }
        }
        val total = band.w * band.h
        if (inked * 100 < total * 3 || inked * 100 > total * 35 || dark * 100 < (total - inked) * 80) return null

        // Sütunları sözcüklere böl: aradaki boşluk bu genişliği aşınca yeni sözcük başlar.
        val gap = max(4, menuRound(width * 0.0075))
        val words = ArrayList<Pair<PixelRect, Double>>()
        var start = -1
        var last = -1

        // Biten sözcüğün kutusunu ve renkli piksel payını ekler.
        fun close() {
            if (start < 0) return
            var top = Int.MAX_VALUE
            var bottom = -1
            var count = 0
            var tintedCount = 0
            for (y in 0 until band.h) {
                for (x in start..last) {
                    val kind = ink[y * band.w + x].toInt()
                    if (kind == 0) continue
                    count++
                    if (kind == 2) tintedCount++
                    top = min(top, y)
                    bottom = max(bottom, y)
                }
            }
            if (count > 0) {
                words.add(PixelRect(band.x + start, band.y + top, last - start + 1, bottom - top + 1) to tintedCount.toDouble() / count)
            }
            start = -1
        }

        for (x in 0 until band.w) {
            var any = false
            var y = 0
            while (y < band.h && !any) {
                any = ink[y * band.w + x].toInt() != 0
                y++
            }
            if (!any) continue
            if (start >= 0 && x - last > gap) close()
            if (start < 0) start = x
            last = x
        }
        close()

        if (words.size < 4 || words.size > 10) return null
        val tops = words.map { it.first.y }.sorted()
        val bottoms = words.map { it.first.bottom }.sorted()
        val midTop = tops[tops.size / 2]
        val midBottom = bottoms[bottoms.size / 2]
        val fhD = fh.toDouble()
        // Sözcükler aynı satırda ve sekme yazısı boyunda olmalı.
        if (words.any { abs(it.first.y - midTop) > fhD * 0.0038 || abs(it.first.bottom - midBottom) > fhD * 0.0038 }) return null
        if (midBottom - midTop < fhD * 0.015 || midBottom - midTop > fhD * 0.027) return null
        // İlk ve son "sözcük" sekme değiştirme düğmeleridir: küçük, eş genişlikte, çubuğu ortalar.
        val w = width.toDouble()
        val first = words[0].first
        val lastWord = words[words.size - 1].first
        if (first.w < w * 0.009 || first.w > w * 0.021 || abs(first.w - lastWord.w) > w * 0.0045) return null
        if (abs((first.x + lastWord.right) / 2.0 - w / 2.0) > w * 0.009) return null
        // Tam bir sekme renkli (seçili); düğmeler renkli olamaz.
        val colored = words.indexOfFirst { it.second >= 0.6 }
        if (colored <= 0 || colored == words.size - 1) return null
        if (words.withIndex().any { it.index != colored && it.value.second > 0.3 }) return null
        return MenuBar(words.map { it.first }, colored)
    }

    /**
     * Haritanın solundaki dikey simge şeridinde kaç simge var: 1080p'de 56 piksel arayla dizilmiş, aralarında ve
     * sağlarında koyu boşluk olan beyaz simgeler. İlk uymayan simgede sayım durur.
     */
    fun mapIcons(frame: PixelImage): Int {
        val width = frame.width
        val height = frame.height
        if (width < 640 || height < 360) return 0
        val x = menuRound(width * 56 / 1920.0)
        val halfW = max(5, menuRound(width * 18 / 1920.0))
        val halfH = max(5, menuRound(height * 18 / 1080.0))
        val gapHalf = max(1, menuRound(height * 3 / 1080.0))
        val rightFrom = x + menuRound(width * 28 / 1920.0)
        val rightTo = x + menuRound(width * 33 / 1920.0)
        var count = 0
        for (i in 0 until 9) {
            val y = menuRound(height * (142 + i * 56) / 1080.0)
            // Simge yerinde biraz beyaz olmalı, ama tamamı beyaz değil.
            val whiteShare = share(frame, x - halfW, x + halfW, y - halfH, y + halfH, ::white)
            if (whiteShare < 0.05 || whiteShare > 0.92) break
            val gapY = menuRound(height * (142 + i * 56 + 28) / 1080.0)
            if (share(frame, x - halfW - 2, x + halfW + 2, gapY - gapHalf, gapY + gapHalf) { it.high <= 95 } < 0.85 ||
                share(frame, rightFrom, rightTo, y - halfH, y + halfH) { it.high <= 95 } < 0.85
            ) break
            count++
        }
        return count
    }

    /** Harita ekranı açık: solda en az dört simgelik şerit var. */
    fun mapStrip(frame: PixelImage): Boolean = mapIcons(frame) >= 4

    /** Alandaki (iki pikselde bir örneklenen) piksellerin kuralı sağlayan payı. */
    private fun share(frame: PixelImage, x0: Int, x1: Int, y0: Int, y1: Int, rule: (Rgb) -> Boolean): Double {
        var total = 0
        var hits = 0
        var y = y0
        while (y <= y1) {
            var x = x0
            while (x <= x1) {
                total++
                if (rule(GtaPhoneVision.px(frame, x, y))) hits++
                x += 2
            }
            y += 2
        }
        return if (total == 0) 0.0 else hits.toDouble() / total
    }

    /** Haritada solda sabit duran bilgi kartı (üst kenarı ekranın ~%10'unda). */
    fun fixedCard(frame: PixelImage): MenuBox? = cardAt(frame, FIXED_LEFT, FIXED_RIGHT, centred = false)

    /** İmlecin üstündeki yerin bilgi kartı: ekranın sağ yarısında, dikeyde ortalanmış. */
    fun cursorCard(frame: PixelImage): MenuBox? = cardAt(frame, CURSOR_LEFT, CURSOR_RIGHT, centred = true)

    /**
     * Verilen kenarlar arasında koyu, düz zeminli kartı arar. Kartın içi (sol kenarın hemen sağı) ile dışı (hemen solu)
     * satır satır karşılaştırılır: içi tek renkte ve dışından farklıysa kart oradadır. Üstteki renkli çizgi varsa üst
     * kenarı o belirler; ortalanmış kartta görünmeyen kenar ortaya göre simetrik tamamlanır. Çizgisiz ve kısa kart
     * tek satırlık etikettir; genişliği yazıya göre daraltılır.
     */
    private fun cardAt(frame: PixelImage, leftAt: Double, rightAt: Double, centred: Boolean): MenuBox? {
        val width = frame.width
        val height = frame.height
        if (width < 640 || height < 360) return null
        val w = width.toDouble()
        val h = height.toDouble()
        val left = menuRound(leftAt * w)
        val right = menuRound(rightAt * w)
        // Kartın sol kenarının hemen içi ve hemen dışı.
        val insideFrom = left + max(2, menuRound(width * 3 / 1920.0))
        val insideTo = left + max(5, menuRound(width * 14 / 1920.0))
        val outsideFrom = left - max(4, menuRound(width * 10 / 1920.0))
        val outsideTo = left - max(2, menuRound(width * 3 / 1920.0))
        val scanTop = menuRound(h * (if (centred) 0.2 else 0.085))
        val scanBottom = menuRound(h * (if (centred) 0.8 else 0.72))
        // Kartın kesin bulunduğu satırlar: ortalanmış kartta ekranın ortası, sabit kartta üst kısmı.
        val seedTop = menuRound(h * (if (centred) 0.489 else 0.114))
        val seedBottom = menuRound(h * (if (centred) 0.511 else 0.134))
        val rows = scanBottom - scanTop
        val zero = Mean(0.0, 0.0, 0.0)
        val inside = Array(max(0, rows)) { zero }
        val outside = Array(max(0, rows)) { zero }
        val flat = BooleanArray(max(0, rows))
        val seeds = ArrayList<Int>()
        for (i in (seedTop - scanTop) until (seedTop - scanTop + seedBottom - seedTop + 1)) if (i in 0 until rows) seeds.add(i)
        if (seeds.isEmpty()) return null
        for (i in seeds) {
            val (mean, isFlat) = rowMean(frame, insideFrom, insideTo, scanTop + i)
            inside[i] = mean
            flat[i] = isFlat
        }
        val pad = Mean(middle(seeds.map { inside[it].r }), middle(seeds.map { inside[it].g }), middle(seeds.map { inside[it].b }))
        // Kart zemini koyu ve renksizdir.
        val brightest = max(pad.r, max(pad.g, pad.b))
        if (brightest > 90 || brightest - min(pad.r, min(pad.g, pad.b)) > 45) return null
        if (seeds.count { flat[it] && far(inside[it], pad) <= 9 } * 10 < seeds.size * 8) return null
        for (i in 0 until rows) {
            val (mean, isFlat) = rowMean(frame, insideFrom, insideTo, scanTop + i)
            inside[i] = mean
            flat[i] = isFlat
            outside[i] = rowMean(frame, outsideFrom, outsideTo, scanTop + i).first
        }
        val reach = max(1, menuRound(height * 2 / 1080.0))

        // Satırın rengi komşularıyla (±reach satır) ortalanır.
        fun smooth(source: Array<Mean>, i: Int): Mean {
            var r = 0.0
            var g = 0.0
            var b = 0.0
            var n = 0
            var j = max(0, i - reach)
            while (j <= min(rows - 1, i + reach)) {
                r += source[j].r
                g += source[j].g
                b += source[j].b
                j++
                n++
            }
            return Mean(r / n, g / n, b / n)
        }

        // Satır kart zemininde: düz ve (komşularıyla yumuşatılmış) rengi zemine yakın.
        fun like(i: Int): Boolean = i in 0 until rows && flat[i] && far(smooth(inside, i), pad) <= 6.5

        if (seeds.count { like(it) } * 10 < seeds.size * 8) return null

        // Zemin rengi sürdükçe yukarı ve aşağı genişlet; birkaç satırlık kesintiler atlanır.
        val step = max(1, menuRound(height * 2 / 1080.0))
        var first = seeds[0]
        var end = seeds[seeds.size - 1]
        while (true) {
            val grow = (1..step).firstOrNull { like(first - it) } ?: 0
            if (grow <= 0) break
            first -= grow
        }
        while (true) {
            val grow = (1..step).firstOrNull { like(end + it) } ?: 0
            if (grow <= 0) break
            end += grow
        }
        var top = scanTop + first
        var bottom = scanTop + end + 1
        // Tarama alanının kenarına dayandıysa gerçek kenar görülmedi.
        var topOpen = first <= 2
        val bottomOpen = end >= rows - 3
        val accent = accentLine(frame, left, right, top)
        if (accent != null) {
            top = accent.y
            topOpen = false
        }
        if (centred) {
            val mid = height / 2
            var above = mid - top
            var below = bottom - mid
            if (above <= 0 || below <= 0) return null
            if (topOpen && bottomOpen) {
                // İki kenar da görünmüyor: yazının kapladığı yerden ortaya göre simetrik kart çıkar.
                val text = textExtent(frame, left, right, mid, scanTop, scanBottom) ?: return null
                above = max(mid - text.first, text.second - mid) + menuRound(height * 22 / 1080.0)
                below = above
            } else if (bottomOpen || below - above > h * 0.009) {
                // Kart ortaya göre simetriktir: güvenilmeyen yarı öbürüne eşitlenir.
                below = above
            } else if (topOpen || (accent == null && above - below > h * 0.045)) {
                above = below
            }
            top = mid - above
            bottom = mid + below
        } else {
            if (top < h * 0.092 || top > h * 0.113) return null
            if (bottomOpen) {
                val text = textExtent(frame, left, right, seedTop, scanTop, scanBottom) ?: return null
                bottom = text.second + menuRound(height * 22 / 1080.0)
            }
        }
        if (bottom - top < h * 0.05 || bottom - top > h * 0.62) return null

        // Kartın içi dışından ayrışmalı; çizgisiz kartta satırların en az %35'i.
        var counted = 0
        var differs = 0
        for (i in max(0, top - scanTop + 5) until min(rows, bottom - scanTop - 5)) {
            counted++
            if (far(smooth(inside, i), smooth(outside, i)) >= 6) differs++
        }
        if (accent == null && differs * 100 < counted * 35) return null

        // Yazı kartın sol kenarından belli bir uzaklıkta başlar.
        val inkTop = top + (if (accent != null) accent.height + 3 else 3)
        val inkBottom = bottom - 3
        var textLeft = -1
        var x = left + menuRound(width * 8 / 1920.0)
        while (x < right - menuRound(width * 8 / 1920.0) && textLeft < 0) {
            var hits = 0
            var y = inkTop
            while (y < inkBottom && hits < 3) {
                if (ink(GtaPhoneVision.px(frame, x, y))) hits++
                y++
            }
            if (hits >= 3) textLeft = x
            x++
        }
        if (textLeft < left + menuRound(width * 15 / 1920.0) || textLeft > left + menuRound(width * 29 / 1920.0)) return null
        val bg = Rgb(menuRound(pad.r), menuRound(pad.g), menuRound(pad.b))
        if (accent == null && bottom - top <= h * 0.082) {
            // Etiket: yazının bittiği yere kadar (büyük boşlukta durur).
            var textRight = textLeft
            val maxGap = max(5, menuRound(width * 16 / 1920.0))
            var cx = textLeft
            while (cx < min(width, left + menuRound(w * 0.4)) && cx - textRight <= maxGap) {
                for (y in inkTop until inkBottom) {
                    if (ink(GtaPhoneVision.px(frame, cx, y))) {
                        textRight = cx
                        break
                    }
                }
                cx++
            }
            return MenuBox(PixelRect(left, top, textRight + menuRound(w * TEXT_INSET) - left, bottom - top), null, 0, bg, label = true)
        }
        return MenuBox(PixelRect(left, top, right - left, bottom - top), accent?.color, accent?.height ?: 0, bg, label = false)
    }

    /** Satırın [x0, x1] aralığındaki ortalama rengi ve parlaklığının düz (en çok 30 fark) olup olmadığı. */
    private fun rowMean(frame: PixelImage, x0: Int, x1: Int, y: Int): Pair<Mean, Boolean> {
        var r = 0.0
        var g = 0.0
        var b = 0.0
        var lo = 255
        var hi = 0
        var n = 0
        var x = x0
        while (x <= x1) {
            val p = GtaPhoneVision.px(frame, x, y)
            r += p.r
            g += p.g
            b += p.b
            val luma = (p.r * 3 + p.g * 6 + p.b) / 10
            lo = min(lo, luma)
            hi = max(hi, luma)
            x++
            n++
        }
        return Mean(r / n, g / n, b / n) to (hi - lo <= 30)
    }

    private fun middle(values: List<Double>): Double {
        val sorted = values.sorted()
        return sorted[sorted.size / 2]
    }

    /** İki renk arasındaki en büyük kanal farkı. */
    private fun far(a: Mean, b: Mean): Double = max(abs(a.r - b.r), max(abs(a.g - b.g), abs(a.b - b.b)))

    /** Kartın üstündeki vurgu çizgisi: üst satırı, kalınlığı ve rengi. */
    private class Accent(val y: Int, val height: Int, val color: Rgb)

    /**
     * Kartın üst kenarındaki renkli vurgu çizgisini aşağıdan yukarı arar: satırın çoğu aynı belirgin renkte olan,
     * birkaç piksel kalınlığında bir şerit. Satırlar arasında renk çok değişirse (kenar yumuşatması dışında) çizgi
     * orada biter. Döner: üst satır, kalınlık ve en parlak rengi.
     */
    private fun accentLine(frame: PixelImage, left: Int, right: Int, top: Int): Accent? {
        val reach = max(3, menuRound(frame.height * 4 / 1080.0))
        val maxHeight = max(4, menuRound(frame.height * 7 / 1080.0))
        var lineTop = -1
        var lineBottom = -1
        val colors = ArrayList<Rgb>()
        var y = min(frame.height - 1, top + reach)
        while (y >= max(0, top - 4 * reach)) {
            val row = ArrayList<Rgb>()
            var x = left + 4
            while (x < right - 4) {
                row.add(GtaPhoneVision.px(frame, x, y))
                x += 4
            }
            if (row.isEmpty()) return null
            val median = GtaPhoneVision.median(row)
            val coloured = median.high >= 100 && median.high - median.low >= 26 &&
                row.count { Rgb.distance(it, median) <= 40 } * 100 >= row.size * 85
            // İlk iki satır kenar yumuşatması yüzünden daha farklı olabilir.
            val jump = when (colors.size) {
                0 -> 255
                1 -> if (median.high > colors[0].high) 120 else 70
                else -> 45
            }
            if (!coloured || (colors.isNotEmpty() && Rgb.distance(median, colors[colors.size - 1]) > jump)) {
                // Çizgi bitti; henüz başlamadıysa kartın üst kenarından fazla uzaklaşmadan aramayı sürdür.
                if (lineBottom >= 0) break
                if (y < top - reach) return null
                y--
                continue
            }
            if (lineBottom < 0) lineBottom = y
            lineTop = y
            colors.add(median)
            if (lineBottom - lineTop + 1 > maxHeight) return null
            y--
        }
        if (lineBottom < 0 || lineBottom - lineTop + 1 < 2) return null
        // OrderByDescending(High).First(): en parlaklardan ilki.
        var best = colors[0]
        for (c in colors.drop(1)) if (c.high > best.high) best = c
        return Accent(lineTop, lineBottom - lineTop + 1, best)
    }

    /**
     * [around] satırından yukarı ve aşağı yazı satırlarını izler (aralarındaki boşluk 1080p'de 44 pikseli geçene dek).
     * Yazı tarama sınırına dayanırsa null. Döner: (üst, alt).
     */
    private fun textExtent(frame: PixelImage, left: Int, right: Int, around: Int, limitTop: Int, limitBottom: Int): Pair<Int, Int>? {
        val x0 = left + menuRound(frame.width * 16 / 1920.0)
        val x1 = right - menuRound(frame.width * 8 / 1920.0)
        val maxGap = menuRound(frame.height * 44 / 1080.0)

        fun row(y: Int): Boolean {
            var hits = 0
            var x = x0
            while (x < x1 && hits < 3) {
                if (ink(GtaPhoneVision.px(frame, x, y))) hits++
                x++
            }
            return hits >= 3
        }

        var top = Int.MAX_VALUE
        var bottom = -1
        var lastInk = around
        var y = around
        while (y >= limitTop && lastInk - y <= maxGap) {
            if (row(y)) {
                top = y
                lastInk = y
                bottom = max(bottom, y + 1)
            }
            y--
        }
        lastInk = around
        y = around
        while (y < limitBottom && y - lastInk <= maxGap) {
            if (row(y)) {
                bottom = y + 1
                lastInk = y
                top = min(top, y)
            }
            y++
        }
        if (bottom <= 0 || top <= limitTop + 2 || bottom >= limitBottom - 2) return null
        return top to bottom
    }

    /** Kutunun yazı dışında kalan piksellerinin (ikide bir örneklenmiş) ortanca rengi. */
    internal fun background(frame: PixelImage, box: PixelRect, text: PixelRect): Rgb {
        val samples = ArrayList<Rgb>()
        var y = box.y
        while (y < box.bottom) {
            var x = box.x
            while (x < box.right) {
                if (x < text.x - 1 || x > text.right + 1 || y < text.y - 1 || y > text.bottom + 1) samples.add(GtaPhoneVision.px(frame, x, y))
                x += 2
            }
            y += 2
        }
        return GtaPhoneVision.median(samples)
    }
}
