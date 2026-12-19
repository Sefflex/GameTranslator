// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.atan
import kotlin.math.max
import kotlin.math.min

/**
 * GTA 6'daki telefonun ekranını yazılardan değil pikselden bulur (Windows: PhoneScreen.cs; aynı kurallar). Telefon
 * ekranı oyun görüntüsünde açık renkli (beyaz/kırık beyaz), az doygun, dik duran bir dikdörtgendir; çevresinde koyu
 * telefon gövdesi vardır. Kare [CELL] piksellik hücrelere bölünür (1080p'ye göre ölçeklenir), her hücrenin açıklığı
 * ölçülür ve açık hücrelerin bağlı kümeleri (blob) aranır. Küme önce en sıkı eşikle (175) aranır; bulunamazsa eşik adım
 * adım düşürülür (gölgede ya da gece sahnesinde ekran daha koyu görünür).
 *
 * Bir kümenin telefon sayılması için: dik dikdörtgen biçimi, satırlarının çoğunun dolu olması, karenin kenarına
 * değmemesi, düşük eşikte çevresinden belirgin açık olması, telefon boyu/yeri ([phoneShaped]), iki yanında koyu gövde
 * (`framed`) ve içinin bir arayüz gibi görünmesi (düz zemin üstünde koyu yazı satırları).
 *
 * Kutular kareye göre oranlardır ([TextBox]; Windows'taki CropRegion'ın karşılığı).
 */
object PhoneScreen {
    /** Hücre boyu, 1080p karede piksel. */
    private const val CELL = 6

    /** Açık hücre eşikleri, sıkıdan gevşeğe; ilk tutan eşiğin sonucu alınır. */
    private val levels = intArrayOf(175, 130, 100, 75)

    /**
     * Bir aramanın sonucu ve tanılaması. [screen]: telefon ekranının karedeki yeri ya da telefon yoksa null.
     * [rejection]: telefona en çok benzeyip elenen adayın nedeni (Windows: LastRejection). [trace]: istenmişse elenen her
     * aday nedeniyle (Windows: Trace); çok küçük kümeler (200 hücreden az) yazılmaz.
     */
    data class Search(val screen: TextBox?, val rejection: String?, val trace: List<String>)

    /** Kutunun ortanca parlaklığı, zemin payı ve mürekkep payı ([uiStats]). */
    data class UiStats(val median: Int, val background: Double, val ink: Double)

    /** Telefon ekranının karedeki yeri (oranlarla) ya da telefon yoksa null. */
    fun find(image: PixelImage): TextBox? = search(image).screen

    /** [find] ile aynı arama, tanılamasıyla. [trace] açıksa elenen adaylar da yazılır. */
    fun search(image: PixelImage, trace: Boolean = false): Search {
        val cell = max(2, CELL * image.height / 1080)
        val columns = image.width / cell
        val rows = image.height / cell
        val context = Context(image, image.pixels, cell, columns, rows, trace)
        if (columns < 16 || rows < 16) return Search(null, null, emptyList())
        context.level = cellLevels(context)
        context.bubble = bubbleCells(context)
        for (threshold in levels) {
            val screen = findAt(context, threshold)
            if (screen != null) return Search(screen, context.rejection, context.trace)
        }
        return Search(null, context.rejection, context.trace)
    }

    /** Bir aramanın ortak durumu (Windows'ta iş parçacığına özel durağan alanlar). */
    private class Context(
        val image: PixelImage,
        val pixels: IntArray,
        val cell: Int,
        val columns: Int,
        val rows: Int,
        val tracing: Boolean,
    ) {
        var level = IntArray(0)

        /**
         * Mavi (giden mesaj) balon hücreleri. Mavi balonlar açık hücre sayılmaz; ekranı bölmesinler diye küme bunların
         * üstünden uzatılır (`extendThroughBubbles`).
         */
        var bubble = BooleanArray(0)
        var rejection: String? = null
        val trace = ArrayList<String>()

        /** Hücre birimindeki bir adayı eleme nedeniyle izlemeye yazar; çok küçük kümeler (200 hücreden az) yazılmaz. */
        fun why(reason: String, threshold: Int, left: Int, top: Int, right: Int, bottom: Int, count: Int) {
            if (!tracing || count < 200) return
            val w = image.width.toDouble()
            val h = image.height.toDouble()
            val x0 = NetMath.fixed((left * cell).toDouble() * 100.0 / w, 0)
            val x1 = NetMath.fixed(((right + 1) * cell).toDouble() * 100.0 / w, 0)
            val y0 = NetMath.fixed((top * cell).toDouble() * 100.0 / h, 0)
            val y1 = NetMath.fixed(((bottom + 1) * cell).toDouble() * 100.0 / h, 0)
            val filled = NetMath.fixed(count.toDouble() * 100.0 / ((right - left + 1) * (bottom - top + 1)).toDouble(), 0)
            trace.add("  eşik $threshold: $reason x%$x0-$x1 y%$y0-$y1 dolu $filled%")
        }
    }

    private fun red(pixels: IntArray, index: Int): Int = (pixels[index] shr 16) and 0xFF
    private fun green(pixels: IntArray, index: Int): Int = (pixels[index] shr 8) and 0xFF
    private fun blue(pixels: IntArray, index: Int): Int = pixels[index] and 0xFF

    /** Parlaklık (Windows: (R·3 + G·6 + B) / 10, tamsayı). */
    private fun luma(pixels: IntArray, index: Int): Int = (red(pixels, index) * 3 + green(pixels, index) * 6 + blue(pixels, index)) / 10

    /**
     * Her hücrenin açıklığı: dört köşesinden ve ortasından beş örnek alınır; az doygun (gri/beyaz) ya da sıcak beyaz
     * örneklerin en koyu kanalı sayılır. En az üç böyle örnek yoksa hücre -1 (renkli: ekran değil). Değer, örneklerin
     * üçüncü en açığıdır: hücreye düşen tek bir yazı pikseli hücreyi koyu göstermez.
     */
    private fun cellLevels(context: Context): IntArray {
        val cell = context.cell
        val columns = context.columns
        val rows = context.rows
        val width = context.image.width
        val pixels = context.pixels
        val level = IntArray(columns * rows)
        val samples = arrayOf(intArrayOf(1, 1), intArrayOf(cell - 2, 1), intArrayOf(1, cell - 2), intArrayOf(cell - 2, cell - 2), intArrayOf(cell / 2, cell / 2))
        val values = IntArray(5)
        for (row in 0 until rows) {
            for (column in 0 until columns) {
                var count = 0
                for (s in samples) {
                    val i = (row * cell + s[1]) * width + column * cell + s[0]
                    val r = red(pixels, i)
                    val g = green(pixels, i)
                    val b = blue(pixels, i)
                    val low = min(r, min(g, b))
                    if (max(r, max(g, b)) - low <= 30 || warmWhite(r, g, b)) {
                        values[count] = low
                        count++
                    }
                }
                if (count < 3) {
                    level[row * columns + column] = -1
                    continue
                }
                val sorted = values.copyOfRange(0, count).also { it.sort() }
                level[row * columns + column] = sorted[count - 3]
            }
        }
        return level
    }

    /** Sıcak (sarımsı) beyaz: oyun ekranı sarı ışıkta ya da gece filtresinde bu tonu alır. */
    fun warmWhite(r: Int, g: Int, b: Int): Boolean = r >= g && g >= b && r - b <= 50 && b >= 120

    /** Mavi balon hücreleri: beş örnekten en az üçü belirgin mavi (B ≥ 110, B − R ≥ 25, B ≥ G). */
    private fun bubbleCells(context: Context): BooleanArray {
        val cell = context.cell
        val columns = context.columns
        val rows = context.rows
        val width = context.image.width
        val pixels = context.pixels
        val blueCells = BooleanArray(columns * rows)
        val samples = arrayOf(intArrayOf(1, 1), intArrayOf(cell - 2, 1), intArrayOf(1, cell - 2), intArrayOf(cell - 2, cell - 2), intArrayOf(cell / 2, cell / 2))
        for (row in 0 until rows) {
            for (column in 0 until columns) {
                var count = 0
                for (s in samples) {
                    val i = (row * cell + s[1]) * width + column * cell + s[0]
                    val r = red(pixels, i)
                    val g = green(pixels, i)
                    val b = blue(pixels, i)
                    if (b >= 110 && b - r >= 25 && b >= g) count++
                }
                blueCells[row * columns + column] = count >= 3
            }
        }
        return blueCells
    }

    /**
     * Mavi balonlar açık hücre sayılmadığından ekran kümesi balonda kesilebilir. Küme, satırlarının en az %60'ı açık ya
     * da mavi olduğu sürece aşağı ve yukarı (en çok kendi boyu kadar) uzatılır.
     */
    private fun extendThroughBubbles(blob: Blob, light: BooleanArray, context: Context) {
        val blueCells = context.bubble
        val columns = context.columns
        val rows = context.rows
        if (blueCells.size != light.size) return
        val left = blob.left
        val right = blob.right
        val width = right - left + 1
        val height = blob.bottom - blob.top + 1
        fun rowFits(r: Int): Boolean {
            var filled = 0
            for (c in left..right) if (light[r * columns + c] || blueCells[r * columns + c]) filled++
            return filled * 10 >= width * 6
        }
        for (k in 0 until height) {
            if (blob.bottom + 1 >= rows - 1 || !rowFits(blob.bottom + 1)) break
            blob.add(blob.bottom + 1, left, right)
        }
        for (k in 0 until height) {
            if (blob.top - 1 <= 0 || !rowFits(blob.top - 1)) break
            blob.add(blob.top - 1, left, right)
        }
    }

    /**
     * Bir eşikte telefonu arar: açık hücrelerin dört komşulu kümeleri bulunur, alt alta duran ve genişlikleri tutan
     * kümeler birleştirilir (ekrandaki yatay bir şerit, ör. başlık çubuğu ya da balon, ekranı ikiye bölebilir), sonra
     * en büyük uygun küme seçilir.
     */
    private fun findAt(context: Context, threshold: Int): TextBox? {
        val level = context.level
        val columns = context.columns
        val rows = context.rows
        val cell = context.cell
        val image = context.image
        val light = BooleanArray(level.size) { level[it] >= threshold }

        val visited = BooleanArray(level.size)
        val queue = IntArray(level.size)
        val blobs = ArrayList<Blob>()
        for (start in light.indices) {
            if (!light[start] || visited[start]) continue
            val blob = Blob(rows)
            visited[start] = true
            var tail = 0
            queue[tail++] = start
            var head = 0
            while (head < tail) {
                val i = queue[head++]
                val r = i / columns
                val c = i % columns
                blob.add(r, c)
                if (c > 0 && !visited[i - 1] && light[i - 1]) {
                    visited[i - 1] = true
                    queue[tail++] = i - 1
                }
                if (c < columns - 1 && !visited[i + 1] && light[i + 1]) {
                    visited[i + 1] = true
                    queue[tail++] = i + 1
                }
                if (r > 0 && !visited[i - columns] && light[i - columns]) {
                    visited[i - columns] = true
                    queue[tail++] = i - columns
                }
                if (r < rows - 1 && !visited[i + columns] && light[i + columns]) {
                    visited[i + columns] = true
                    queue[tail++] = i + columns
                }
            }
            if (blob.count >= 20) blobs.add(blob)
        }

        // Birleştirme: alttaki küme üsttekiyle en az %80 yatay örtüşür, aradaki boşluk ekran boyunun %15'ini aşmaz,
        // dar olan genişin en az %60'ı kadardır ve üstteki küme karenin en üst yirmide birinde değildir (oyun göstergeleri).
        val gap = max(2, rows * 15 / 100)
        var merged = true
        while (merged) {
            merged = false
            var i = 0
            while (i < blobs.size && !merged) {
                var j = 0
                while (j < blobs.size && !merged) {
                    val current = j
                    j++
                    if (i == current) continue
                    val upper = blobs[i]
                    val lower = blobs[current]
                    if (lower.top < upper.top) continue
                    val overlap = min(upper.right, lower.right) - max(upper.left, lower.left) + 1
                    val narrow = min(upper.right - upper.left, lower.right - lower.left) + 1
                    if (overlap.toDouble() < narrow.toDouble() * 0.8 || lower.top - upper.bottom > gap) continue
                    val wide = max(upper.right - upper.left, lower.right - lower.left) + 1
                    if (narrow.toDouble() < wide.toDouble() * 0.6 || upper.top <= rows / 20) continue
                    upper.merge(lower)
                    blobs.removeAt(current)
                    merged = true
                }
                i++
            }
        }

        var best: TextBox? = null
        var bestCount = 0
        for (blob in blobs) {
            if (blob.count >= 60) extendThroughBubbles(blob, light, context)
            val left = blob.left
            val right = blob.right
            val top = blob.top
            val bottom = blob.bottom
            val count = blob.count
            if (count <= bestCount) continue
            val widthPx = (right - left + 1) * cell
            val heightPx = (bottom - top + 1) * cell
            // Dik olmalı; genişliği karenin %12'sinden az ya da yüksekliğinin %52'sinden çok olamaz.
            if (heightPx <= widthPx || widthPx < image.width * 12 / 100 || widthPx > image.height * 52 / 100) {
                context.why("biçim", threshold, left, top, right, bottom, count)
                continue
            }
            // Satırların en az %60'ı dolu, dolu satırlar da kutu genişliğinin ortalama %60'ını kaplamalı (dağınık ışık değil).
            var filledCells = 0
            var filledRows = 0
            for (r in top..bottom) {
                if (blob.rowMax[r] < 0) continue
                filledRows++
                filledCells += blob.rowMax[r] - blob.rowMin[r] + 1
            }
            val height = bottom - top + 1
            if (filledRows.toDouble() < height.toDouble() * 0.6 || filledCells.toDouble() < ((right - left + 1) * filledRows).toDouble() * 0.6) {
                context.why("az dolu", threshold, left, top, right, bottom, count)
                continue
            }
            // Karenin kenarına değen küme gökyüzü ya da duvardır; telefon her yanından gövdeyle çevrilidir.
            if (left == 0 || top == 0 || right == columns - 1 || bottom == rows - 1) {
                context.why("kenar", threshold, left, top, right, bottom, count)
                continue
            }
            // Gevşek eşiklerde ekran çevresinden en az 15 birim açık olmalı (soluk sahne bütünüyle tek küme olmasın).
            if (threshold < levels[0] && contrast(level, columns, rows, left, top, right, bottom) < 15) {
                context.why("karşıtlık", threshold, left, top, right, bottom, count)
                continue
            }
            val region = TextBox(
                (left * cell).toDouble() / image.width,
                (top * cell).toDouble() / image.height,
                min(1.0, ((right + 1) * cell).toDouble() / image.width),
                min(1.0, ((bottom + 1) * cell).toDouble() / image.height),
            )
            val shaped = phoneShaped(region, widthPx, heightPx)
            if (!shaped || !framed(context, left, top, right, bottom, blob.rowMin, blob.rowMax)) {
                context.why(if (shaped) "çerçeve" else "boy/yer", threshold, left, top, right, bottom, count)
                context.rejection = "${if (shaped) "çerçeve yok" else "boyu/yeri tutmadı"} (x %${NetMath.fixed(region.left * 100, 0)}–" +
                    "${NetMath.fixed(region.right * 100, 0)}, y %${NetMath.fixed(region.top * 100, 0)}–${NetMath.fixed(region.bottom * 100, 0)}, " +
                    "eşik $threshold)"
            } else if (!looksLikeUi(image, region) || textRowShare(image, region) < 0.06) {
                if (context.tracing) {
                    val stats = uiStats(image, region)
                    val reason = "arayüz değil (yazı satırı ${NetMath.fixed(textRowShare(image, region), 2)}, ortanca ${stats.median}, " +
                        "zemin ${NetMath.fixed(stats.background, 2)}, mürekkep ${NetMath.fixed(stats.ink, 3)})"
                    context.why(reason, threshold, left, top, right, bottom, count)
                }
            } else {
                best = region
                bestCount = count
            }
        }
        return best
    }

    /**
     * Telefon boyu ve yeri: yüksekliği karenin %36–86'sı, en/boy oranı 1,4–2,6 (dik telefon), ortası yatayda %30–80
     * arasında (telefon ekranın ortasına yakın tutulur; kenardaki açık alanlar telefon değildir).
     */
    fun phoneShaped(box: TextBox, widthPx: Int, heightPx: Int): Boolean {
        val height = box.bottom - box.top
        val ratio = heightPx.toDouble() / max(1, widthPx).toDouble()
        val middle = (box.left + box.right) / 2
        return height >= 0.36 && height <= 0.86 && ratio >= 1.4 && ratio <= 2.6 && middle >= 0.3 && middle <= 0.8
    }

    /**
     * Ekranın iki yanında koyu gövde var mı: dolu satırların en az %70'inde hem solda hem sağda, satır ucundan ya da
     * kutu kenarından dört hücre içinde koyu (ya da ekrandan belirgin koyu) bir piksel bulunmalı.
     */
    private fun framed(context: Context, left: Int, top: Int, right: Int, bottom: Int, rowMin: IntArray, rowMax: IntArray): Boolean {
        val cell = context.cell
        val columns = context.columns
        var rows = 0
        var framed = 0
        for (r in top..bottom) {
            if (rowMax[r] < 0) continue
            rows++
            val y = r * cell + cell / 2
            val screen = rowLevel(context.level, columns, r, rowMin[r], rowMax[r])
            val leftDark = darkNear(context, y, rowMin[r] - 1, -1, screen) || darkNear(context, y, left - 1, -1, screen)
            val rightDark = darkNear(context, y, rowMax[r] + 1, 1, screen) || darkNear(context, y, right + 1, 1, screen)
            if (leftDark && rightDark) framed++
        }
        return rows > 0 && framed * 10 >= rows * 7
    }

    /** Bir satırın ekran içindeki ortanca açıklığı (renkli hücreler sayılmaz). */
    private fun rowLevel(level: IntArray, columns: Int, r: Int, from: Int, to: Int): Int {
        val values = ArrayList<Int>()
        if (from <= to) for (c in from..to) if (level[r * columns + c] >= 0) values.add(level[r * columns + c])
        if (values.isEmpty()) return 255
        values.sort()
        return values[values.size / 2]
    }

    /** [from] hücresinden [step] yönünde dört hücre içinde koyu piksel: en parlak kanalı 90'dan az ya da ekranın açıklığından 45 birim koyu. */
    private fun darkNear(context: Context, y: Int, from: Int, step: Int, screen: Int): Boolean {
        val cell = context.cell
        val columns = context.columns
        val width = context.image.width
        for (k in 0 until 4) {
            val c = from + k * step
            if (c < 0 || c >= columns) return false
            val i = y * width + c * cell + cell / 2
            val high = max(blue(context.pixels, i), max(green(context.pixels, i), red(context.pixels, i)))
            if (high < 90 || high < screen - 45) return true
        }
        return false
    }

    /** Kutunun ortanca açıklığı ile iki hücrelik çevresinin ortanca açıklığı arasındaki fark. */
    private fun contrast(level: IntArray, columns: Int, rows: Int, left: Int, top: Int, right: Int, bottom: Int): Int {
        val inside = ArrayList<Int>()
        val around = ArrayList<Int>()
        for (r in max(0, top - 2)..min(rows - 1, bottom + 2)) {
            for (c in max(0, left - 2)..min(columns - 1, right + 2)) {
                val value = max(0, level[r * columns + c])
                if (r >= top && r <= bottom && c >= left && c <= right) inside.add(value) else around.add(value)
            }
        }
        if (inside.isEmpty() || around.isEmpty()) return 0
        return inside.sorted()[inside.size / 2] - around.sorted()[around.size / 2]
    }

    /** Kutunun ortanca parlaklığı (dört pikselde bir örnek). */
    fun medianLuma(image: PixelImage, box: TextBox): Int {
        val x0 = (box.left * image.width).toInt()
        val x1 = (box.right * image.width).toInt()
        val y0 = (box.top * image.height).toInt()
        val y1 = (box.bottom * image.height).toInt()
        val pixels = image.pixels
        val lumas = ArrayList<Int>()
        var y = y0
        while (y < y1) {
            var x = x0
            while (x < x1) {
                lumas.add(luma(pixels, y * image.width + x))
                x += 4
            }
            y += 4
        }
        return if (lumas.isEmpty()) 0 else lumas.sorted()[lumas.size / 2]
    }

    /** Gösterilen telefon hâlâ yerinde mi: kutunun en az %45'i açık ekran rengi. */
    fun stillThere(image: PixelImage, box: TextBox): Boolean = screenShare(image, box) >= 0.45

    /** Kutu üstüne 7×14 ızgarada düşen örneklerden açık, az doygun (ya da sıcak beyaz) olanların payı. */
    fun screenShare(image: PixelImage, box: TextBox): Double {
        val pixels = image.pixels
        var screen = 0
        var total = 0
        for (row in 0 until 14) {
            for (column in 0 until 7) {
                val x = ((box.left + (box.right - box.left) * (column + 0.5) / 7) * image.width).toInt()
                val y = ((box.top + (box.bottom - box.top) * (row + 0.5) / 14) * image.height).toInt()
                if (x < 0 || y < 0 || x >= image.width || y >= image.height) continue
                val i = y * image.width + x
                val r = red(pixels, i)
                val g = green(pixels, i)
                val b = blue(pixels, i)
                val low = min(r, min(g, b))
                val high = max(r, max(g, b))
                total++
                if (low >= 118 && (high - low <= 45 || warmWhite(r, g, b))) screen++
            }
        }
        return if (total == 0) 0.0 else screen.toDouble() / total
    }

    /**
     * Satır açık zemin üstünde koyu yazı mı (telefon ekranındaki yazı gibi): satırın parlaklık dağılımında koyu uç
     * ortancadan en az 25 birim ve açık ucun iki katından çok uzak, en açık uç ortancaya yakın (zemin düz).
     */
    fun darkOnLight(image: PixelImage, line: TextBox): Boolean {
        val pixels = image.pixels
        val lumas = ArrayList<Int>(7 * 33)
        for (row in 0 until 7) {
            for (column in 0 until 33) {
                val x = ((line.left + (line.right - line.left) * (column + 0.5) / 33) * image.width).toInt()
                val y = ((line.top + (line.bottom - line.top) * (row + 0.5) / 7) * image.height).toInt()
                if (x < 0 || y < 0 || x >= image.width || y >= image.height) continue
                lumas.add(luma(pixels, y * image.width + x))
            }
        }
        if (lumas.size < 50) return false
        lumas.sort()
        val dark = lumas[lumas.size * 5 / 100]
        val median = lumas[lumas.size / 2]
        val bright = lumas[lumas.size * 95 / 100]
        val brightest = lumas[lumas.size * 99 / 100]
        return median - dark >= 25 && median - dark > 2 * (bright - median) && brightest - median < 30
    }

    /**
     * Kutudaki piksel satırlarından yazı satırı olanların payı: satırda ortancadan 70 birim koyu en az iki piksel var ama
     * satırın %90'ı koyu değil (koyu bir çizgi ya da gölge yazı sayılmaz).
     */
    fun textRowShare(image: PixelImage, box: TextBox): Double {
        val x0 = (box.left * image.width).toInt()
        val x1 = (box.right * image.width).toInt()
        val y0 = (box.top * image.height).toInt()
        val y1 = (box.bottom * image.height).toInt()
        val median = medianLuma(image, box)
        val pixels = image.pixels
        var rows = 0
        var textRows = 0
        var y = y0
        while (y < y1) {
            var dark = 0
            var total = 0
            var x = x0
            while (x < x1) {
                total++
                if (luma(pixels, y * image.width + x) < median - 70) dark++
                x += 2
            }
            rows++
            if (dark >= 2 && dark * 10 < total * 9) textRows++
            y += 3
        }
        return if (rows == 0) 0.0 else textRows.toDouble() / rows
    }

    /**
     * Kutunun (kenarlardan %5 içeride) ortanca parlaklığı, ortancaya yakın zemin pikselleri payı ve belirgin koyu
     * (mürekkep) piksel payı. Tanılama için; karar [looksLikeUi]'de.
     */
    fun uiStats(image: PixelImage, box: TextBox): UiStats {
        val x0 = (box.left * image.width).toInt()
        val x1 = (box.right * image.width).toInt()
        val y0 = (box.top * image.height).toInt()
        val y1 = (box.bottom * image.height).toInt()
        val marginX = (x1 - x0) / 20
        val marginY = (y1 - y0) / 20
        val pixels = image.pixels
        val lumas = ArrayList<Int>()
        var y = y0 + marginY
        while (y < y1 - marginY) {
            var x = x0 + marginX
            while (x < x1 - marginX) {
                lumas.add(luma(pixels, y * image.width + x))
                x += 3
            }
            y += 3
        }
        if (lumas.isEmpty()) return UiStats(0, 0.0, 0.0)
        val median = lumas.sorted()[lumas.size / 2]
        val background = lumas.count { abs(it - median) <= 25 }
        val ink = lumas.count { it < median - max(35, median * 2 / 5) }
        return UiStats(median, background.toDouble() / lumas.size, ink.toDouble() / lumas.size)
    }

    /**
     * Kutu bir arayüze benziyor mu: düz bir zemin (piksellerin en az %45'i ortancaya 25 birim yakın) ve üstünde yazı
     * kadar koyu mürekkep (%0,5–45). Mavi balon pikselleri zemin hesabına katılmaz; ama kutunun %70'inden çoğu maviyse
     * (balonlarla dolu sohbet) hepsi sayılır.
     */
    fun looksLikeUi(image: PixelImage, box: TextBox): Boolean {
        val x0 = (box.left * image.width).toInt()
        val x1 = (box.right * image.width).toInt()
        val y0 = (box.top * image.height).toInt()
        val y1 = (box.bottom * image.height).toInt()
        val marginX = (x1 - x0) / 20
        val marginY = (y1 - y0) / 20
        val pixels = image.pixels
        var lumas = ArrayList<Int>()
        val all = ArrayList<Int>()
        var y = y0 + marginY
        while (y < y1 - marginY) {
            var x = x0 + marginX
            while (x < x1 - marginX) {
                val i = y * image.width + x
                val r = red(pixels, i)
                val g = green(pixels, i)
                val b = blue(pixels, i)
                val luma = (r * 3 + g * 6 + b) / 10
                all.add(luma)
                if (b < 110 || b - r < 25 || b < g) lumas.add(luma)
                x += 3
            }
            y += 3
        }
        if (lumas.size * 10 < all.size * 3) lumas = all
        if (lumas.size < 100) return false
        val median = lumas.sorted()[lumas.size / 2]
        val background = lumas.count { abs(it - median) <= 25 }
        val ink = lumas.count { it < median - max(35, median * 2 / 5) }
        return background * 100 >= lumas.size * 45 && ink * 1000 >= lumas.size * 5 && ink * 100 <= lumas.size * 45
    }

    /** Açık hücrelerin bağlı kümesi (hücre birimi); her satırın en sol ve en sağ hücresi tutulur. */
    private class Blob(rows: Int) {
        var left = Int.MAX_VALUE
        var right = -1
        var top = Int.MAX_VALUE
        var bottom = -1
        var count = 0

        /** Satır başına en sol hücre; boş satırda Int.MAX_VALUE. */
        val rowMin = IntArray(rows) { Int.MAX_VALUE }

        /** Satır başına en sağ hücre; boş satırda -1. */
        val rowMax = IntArray(rows) { -1 }

        /** [r] satırının [c0]–[c1] hücrelerini ekler. */
        fun add(r: Int, c0: Int, c1: Int) {
            count += c1 - c0 + 1
            left = min(left, c0)
            right = max(right, c1)
            top = min(top, r)
            bottom = max(bottom, r)
            rowMin[r] = min(rowMin[r], c0)
            rowMax[r] = max(rowMax[r], c1)
        }

        fun add(r: Int, c: Int) {
            count++
            left = min(left, c)
            right = max(right, c)
            top = min(top, r)
            bottom = max(bottom, r)
            rowMin[r] = min(rowMin[r], c)
            rowMax[r] = max(rowMax[r], c)
        }

        fun merge(other: Blob) {
            count += other.count
            left = min(left, other.left)
            right = max(right, other.right)
            top = min(top, other.top)
            bottom = max(bottom, other.bottom)
            for (r in other.top..other.bottom) {
                if (other.rowMax[r] < 0) continue
                rowMin[r] = min(rowMin[r], other.rowMin[r])
                rowMax[r] = max(rowMax[r], other.rowMax[r])
            }
        }
    }
}

/**
 * Telefonun eğikliği ve okumaya hazırlık (Windows: PhoneTilt). Oyuncu telefonu tutarken telefon hafifçe yatık durur;
 * ekranın sol ve sağ kenarı (açık ekranın koyu gövdeye geçtiği yer) yirmi satırda bulunur ve her iki kenara doğru uydurulur.
 */
object PhoneTilt {
    /** Bunun altındaki açı (radyan) düz sayılır. */
    const val MIN_ANGLE = 0.03

    /** Kenar noktası: (y, x) piksel. */
    private class EdgePoint(val y: Double, val x: Double)

    /**
     * Ekranın eğikliği, radyan (kenar doğrusunun eğiminin ters yönlü açısı). Kenarlardan biri bulunamazsa ötekinin
     * eğimi; ikisi çok farklıysa (biri balona ya da gölgeye takılmıştır) daha düz olanı alınır. 0,25 radyandan büyük açı
     * yanlış ölçüm sayılır.
     */
    fun angle(image: PixelImage, box: TextBox): Double {
        val x0 = (box.left * image.width).toInt()
        val x1 = (box.right * image.width).toInt() - 1
        val y0 = (box.top * image.height).toInt()
        val y1 = (box.bottom * image.height).toInt() - 1
        if (x1 - x0 < 40 || y1 - y0 < 60) return 0.0
        val level = max(100, PhoneScreen.medianLuma(image, box) - 45)
        val leftEdge = ArrayList<EdgePoint>()
        val rightEdge = ArrayList<EdgePoint>()
        // Kenar, kutunun her iki yanından en çok %30 içeride aranır; üst ve alt %15 (başlık, ipuçları) atlanır.
        val reach = (x1 - x0).toDouble() * 0.3
        for (k in 0 until 20) {
            val y = y0 + ((y1 - y0).toDouble() * (0.15 + (0.7 * k.toDouble() / 19))).toInt()
            var x = x0
            while (x.toDouble() < x0.toDouble() + reach) {
                if (light(image, x, y, level) && light(image, x + 2, y, level)) {
                    leftEdge.add(EdgePoint(y.toDouble(), x.toDouble()))
                    break
                }
                x++
            }
            x = x1
            while (x.toDouble() > x1.toDouble() - reach) {
                if (light(image, x, y, level) && light(image, x - 2, y, level)) {
                    rightEdge.add(EdgePoint(y.toDouble(), x.toDouble()))
                    break
                }
                x--
            }
        }
        val leftSlope = slope(leftEdge)
        val rightSlope = slope(rightEdge)
        val slope: Double = if (leftSlope != null && rightSlope != null) {
            if (abs(leftSlope - rightSlope) > 0.08) (if (abs(leftSlope) < abs(rightSlope)) leftSlope else rightSlope) else (leftSlope + rightSlope) / 2
        } else {
            leftSlope ?: rightSlope ?: return 0.0
        }
        val angle = -atan(slope)
        return if (abs(angle) > 0.25) 0.0 else angle
    }

    /** Ekran rengi: en az [level] parlak ve az doygun. */
    private fun light(image: PixelImage, x: Int, y: Int, level: Int): Boolean {
        if (x < 0 || y < 0 || x >= image.width || y >= image.height) return false
        val r = image.red(x, y)
        val g = image.green(x, y)
        val b = image.blue(x, y)
        return (r * 3 + g * 6 + b) / 10 >= level && max(r, max(g, b)) - min(r, min(g, b)) <= 45
    }

    /**
     * Kenar noktalarına doğru (x = a + eğim·y). En az sekiz nokta gerekir; ilk uydurmadan sonra uzak noktalar (dörtte üç
     * diliminin 1,5 katından ya da 4 pikselden uzak) atılıp yeniden uydurulur. Kalanlar ortalama 6 pikselden çok
     * sapıyorsa kenar düz değildir: null.
     */
    private fun slope(points: List<EdgePoint>): Double? {
        if (points.size < 8) return null
        fun sum(list: List<EdgePoint>, value: (EdgePoint) -> Double): Double = list.fold(0.0) { acc, p -> acc + value(p) }
        fun average(list: List<EdgePoint>, value: (EdgePoint) -> Double): Double = sum(list, value) / list.size
        var my = average(points) { it.y }
        var mx = average(points) { it.x }
        var sxy = sum(points) { (it.y - my) * (it.x - mx) }
        var syy = sum(points) { (it.y - my) * (it.y - my) }
        if (syy <= 0) return null
        var s = sxy / syy
        val residual = points.map { abs(it.x - (mx + s * (it.y - my))) }.sorted()
        val limit = max(4.0, residual[residual.size * 3 / 4] * 1.5)
        val fy = my
        val fx = mx
        val fs = s
        val kept = points.filter { abs(it.x - (fx + fs * (it.y - fy))) <= limit }
        if (kept.size < 8) return null
        my = average(kept) { it.y }
        mx = average(kept) { it.x }
        sxy = sum(kept) { (it.y - my) * (it.x - mx) }
        syy = sum(kept) { (it.y - my) * (it.y - my) }
        if (syy <= 0) return null
        s = sxy / syy
        val ky = my
        val kx = mx
        val ks = s
        return if (average(kept) { abs(it.x - (kx + ks * (it.y - ky))) } > 6) null else s
    }

    /**
     * Gri ve kontrastı gerilmiş kopya: en koyu ve en açık %2 kırpılır, arası 0–255'e yayılır. Soluk ya da sarımsı
     * ekranda yazı tanıma bu kopyayı daha iyi okuyabilir; iki okumadan iyisi seçilir.
     */
    fun stretched(image: PixelImage): PixelImage {
        val count = image.width * image.height
        val pixels = image.pixels
        val luma = IntArray(count)
        val histogram = IntArray(256)
        for (i in 0 until count) {
            val p = pixels[i]
            val value = (((p shr 16) and 0xFF) * 3 + ((p shr 8) and 0xFF) * 6 + (p and 0xFF)) / 10
            luma[i] = value
            histogram[value]++
        }
        var low = 0
        var high = 255
        var seen = 0
        while (low < 255) {
            seen += histogram[low]
            if (seen >= count / 50) break
            low++
        }
        seen = 0
        while (high > 0) {
            seen += histogram[high]
            if (!(seen < count / 50)) break
            high--
        }
        val range = max(1, high - low)
        val out = IntArray(count)
        for (i in 0 until count) {
            val value = min(max((luma[i] - low) * 255 / range, 0), 255)
            out[i] = opaquePixel(value, value, value)
        }
        return PixelImage(image.width, image.height, out)
    }
}
