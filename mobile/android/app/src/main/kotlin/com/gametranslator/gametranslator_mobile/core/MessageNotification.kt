// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * GTA 6'da telefon kapalıyken sağ altta beliren mesaj bildirimi balonunu pikselden bulur (Windows: MessageNotification.cs).
 * Arama karenin sağ alt dörtte birinde yapılır (soldan %70, üstten %50 sonrası); kare 1080p'de ~4 piksellik adımlarla
 * örneklenir. Açık (gri/beyaz ya da hafif mavi) ve birbirine renkçe yakın örneklerin bağlı kümeleri aranır; balon sayılması
 * için küme ekranın sağ kenarına yakın bitmeli, boyu sınırlar içinde olmalı, kutusunun en az %70'i dolu olmalı, içinde yazı
 * kadar koyu piksel bulunmalı (%1–25) ve çevresi açık olmamalı (açık bir duvar ya da gökyüzü balon değildir).
 *
 * Kutular [TextBox] olarak (karenin kenarlarına oranla) döner; Windows'taki `CropRegion(Top, Bottom, Left, Right)` ile aynı
 * değerler.
 */
object MessageNotification {
    /** Arama alanının solu (kare genişliğine oran). */
    const val SEARCH_LEFT = 0.7

    /** Arama alanının üstü (kare yüksekliğine oran). */
    const val SEARCH_TOP = 0.5

    /** Balon genişliği sınırları (kare genişliğine oran). */
    const val MIN_WIDTH = 0.09
    const val MAX_WIDTH = 0.26

    /** Balon yüksekliği sınırları (kare yüksekliğine oran). */
    const val MIN_HEIGHT = 0.05
    const val MAX_HEIGHT = 0.28

    /** Balonun sağ kenarı en az buraya ulaşmalı: bildirim ekranın sağ kenarına yaslıdır. */
    const val MIN_RIGHT = 0.95

    /** Aynı kümeye giren komşu örneklerin kanal başına en büyük renk farkı (Windows'ta da denemeler için değiştirilebilir). */
    @Volatile
    internal var similar = 18

    /**
     * Balon zemini rengi: açık gri (en koyu kanal ≥ 140, doygunluk ≤ 25), çok açık ve hafif renkli (≥ 195, ≤ 60) ya da hafif
     * mavi (≥ 115, mavi en parlak kanal ve maviden kırmızı farkı 10–30).
     */
    fun isBubbleLight(r: Int, g: Int, b: Int): Boolean {
        val low = min(r, min(g, b))
        val high = max(r, max(g, b))
        return (low >= 140 && high - low <= 25) || (low >= 195 && high - low <= 60) || (low >= 115 && b == high && b - r in 10..30)
    }

    /** Bildirim balonunun karedeki yeri ya da yoksa null; birden çok aday varsa en büyüğü. */
    fun find(frame: PixelImage): TextBox? {
        val frameWidth = frame.width
        val frameHeight = frame.height
        if (frameWidth < 64 || frameHeight < 36) return null
        val step = max(1, frameWidth / 480)
        val x0 = (frameWidth * SEARCH_LEFT).toInt()
        val y0 = (frameHeight * SEARCH_TOP).toInt()
        val columns = (frameWidth - x0) / step
        val rows = (frameHeight - y0) / step
        if (columns < 4 || rows < 4) return null
        val total = columns * rows
        val light = BooleanArray(total)
        val dark = BooleanArray(total)
        val color = IntArray(total)
        val pixels = frame.pixels
        for (row in 0 until rows) {
            for (column in 0 until columns) {
                val p = pixels[(y0 + row * step) * frameWidth + x0 + column * step]
                val r = (p shr 16) and 0xFF
                val g = (p shr 8) and 0xFF
                val b = p and 0xFF
                val at = row * columns + column
                light[at] = isBubbleLight(r, g, b)
                color[at] = (r shl 16) or (g shl 8) or b
                dark[at] = (r * 3 + g * 6 + b) / 10 < 90
            }
        }

        var best: TextBox? = null
        var bestArea = 0
        val visited = BooleanArray(total)
        val queue = IntArray(total)
        val similar = similar
        for (start in 0 until total) {
            if (!light[start] || visited[start]) continue
            var left = columns
            var right = -1
            var top = rows
            var bottom = -1
            var count = 0
            visited[start] = true
            var head = 0
            var tail = 0
            queue[tail++] = start
            while (head < tail) {
                val i = queue[head++]
                val r = i / columns
                val c = i % columns
                count++
                left = min(left, c)
                right = max(right, c)
                top = min(top, r)
                bottom = max(bottom, r)
                for (next in intArrayOf(i - 1, i + 1, i - columns, i + columns)) {
                    // Satır sonundan bir sonraki satırın başına geçilmez.
                    if (next >= 0 && next < total && !visited[next] && light[next] && close(color[i], color[next], similar) &&
                        (next != i - 1 || c != 0) && (next != i + 1 || c != columns - 1)
                    ) {
                        visited[next] = true
                        queue[tail++] = next
                    }
                }
            }
            val width = right - left + 1
            val height = bottom - top + 1
            val widthShare = (width * step).toDouble() / frameWidth
            val heightShare = (height * step).toDouble() / frameHeight
            val rightEdge = (x0 + (right + 1) * step).toDouble() / frameWidth
            // Arama alanının kenarına değen küme (alan dışına taşan açık yüzey) balon değildir.
            if ((x0 + left * step).toDouble() / frameWidth < 0.75 || top == 0 || right == columns - 1 || bottom == rows - 1 ||
                widthShare < MIN_WIDTH || widthShare > MAX_WIDTH || heightShare < MIN_HEIGHT || heightShare > MAX_HEIGHT ||
                rightEdge < MIN_RIGHT
            ) continue
            val area = width * height
            if (count.toDouble() < area * 0.7) continue
            var ink = 0
            for (r in top..bottom) for (c in left..right) if (dark[r * columns + c]) ink++
            if (ink.toDouble() < area * 0.01 || ink.toDouble() > area * 0.25 ||
                ringLightShare(light, columns, rows, left, top, right, bottom) > 0.35 || area <= bestArea
            ) continue
            bestArea = area
            best = TextBox(
                (x0 + left * step).toDouble() / frameWidth,
                (y0 + top * step).toDouble() / frameHeight,
                min(1.0, rightEdge),
                min(1.0, (y0 + (bottom + 1) * step).toDouble() / frameHeight),
            )
        }
        return best
    }

    /** İki paketli rengin (0xRRGGBB) her kanalı [similar] içinde. */
    private fun close(a: Int, b: Int, similar: Int): Boolean =
        abs((a shr 16) - (b shr 16)) <= similar && abs(((a shr 8) and 0xFF) - ((b shr 8) and 0xFF)) <= similar &&
            abs((a and 0xFF) - (b and 0xFF)) <= similar

    /** Balonun zemin ve yazı rengi ("rgb(r, g, b)"). */
    data class Colors(val background: String, val foreground: String)

    /**
     * Balonun zemin ve yazı rengi: balon rengindeki piksellerin ortalaması zemin, koyu (en parlak kanalı 110'dan az)
     * piksellerin ortalaması yazı. Sohbet balonu çeviriyi bu renklerle çizer.
     */
    fun colors(frame: PixelImage, box: TextBox): Colors {
        var lightR = 0
        var lightG = 0
        var lightB = 0
        var lightCount = 0
        var darkR = 0
        var darkG = 0
        var darkB = 0
        var darkCount = 0
        val x0 = (box.left * frame.width).toInt()
        val x1 = min(frame.width, (box.right * frame.width).toInt())
        val y0 = (box.top * frame.height).toInt()
        val y1 = min(frame.height, (box.bottom * frame.height).toInt())
        var y = y0
        while (y < y1) {
            var x = x0
            while (x < x1) {
                val r = frame.red(x, y)
                val g = frame.green(x, y)
                val b = frame.blue(x, y)
                if (isBubbleLight(r, g, b)) {
                    lightR += r
                    lightG += g
                    lightB += b
                    lightCount++
                } else if (max(r, max(g, b)) < 110) {
                    darkR += r
                    darkG += g
                    darkB += b
                    darkCount++
                }
                x += 2
            }
            y += 2
        }
        fun rgb(r: Int, g: Int, b: Int, n: Int, fallback: String): String = if (n == 0) fallback else "rgb(${r / n}, ${g / n}, ${b / n})"
        return Colors(
            rgb(lightR, lightG, lightB, lightCount, "rgb(220, 220, 222)"),
            rgb(darkR, darkG, darkB, darkCount, "rgb(28, 28, 30)"),
        )
    }

    /**
     * Balonun sağ üstündeki uygulama simgesi (renkli kare işaret), piksel olarak: balonun sağ beşte birinde, ad satırının
     * altına kadar belirgin doygun (en parlak − en koyu kanal > 60) piksellerin kutusu. En az 20 piksel ve aşağı yukarı kare
     * (en/boy 1,5'i geçmez) olmalı; çevresine bir piksel pay eklenir. PNG'si [FramePng.encode] ile alınır.
     *
     * @param nameBottom Gönderen adı satırının altı, balona göre oran (bilinmiyorsa üçte bir).
     */
    fun badge(frame: PixelImage, box: TextBox, nameBottom: Double): PixelRect? {
        val left = (box.left * frame.width).toInt()
        val top = (box.top * frame.height).toInt()
        val width = ((box.right - box.left) * frame.width).toInt()
        val height = ((box.bottom - box.top) * frame.height).toInt()
        val x0 = left + width * 4 / 5
        val y0 = top + 2
        val searchWidth = width / 5 - 2
        val searchHeight = max((nameBottom * height).toInt(), 12) + 4
        var minX = Int.MAX_VALUE
        var minY = Int.MAX_VALUE
        var maxX = 0
        var maxY = 0
        var count = 0
        for (y in y0 until min(y0 + searchHeight, frame.height)) {
            for (x in x0 until min(x0 + searchWidth, frame.width)) {
                val r = frame.red(x, y)
                val g = frame.green(x, y)
                val b = frame.blue(x, y)
                if (max(r, max(g, b)) - min(r, min(g, b)) > 60) {
                    minX = min(minX, x)
                    minY = min(minY, y)
                    maxX = max(maxX, x)
                    maxY = max(maxY, y)
                    count++
                }
            }
        }
        if (count < 20) return null
        val w = maxX - minX + 1
        val h = maxY - minY + 1
        if (w < 8 || h < 8 || w * 10 > h * 15 || h * 10 > w * 15) return null
        return PixelRect(max(0, minX - 1), max(0, minY - 1), w + 2, h + 2)
    }

    /** Kutunun iki örneklik çevresinde açık örneklerin payı. */
    private fun ringLightShare(light: BooleanArray, columns: Int, rows: Int, left: Int, top: Int, right: Int, bottom: Int): Double {
        var total = 0
        var lit = 0
        for (r in (top - 2)..(bottom + 2)) {
            for (c in (left - 2)..(right + 2)) {
                if ((r in top..bottom && c in left..right) || r < 0 || r >= rows || c < 0 || c >= columns) continue
                total++
                if (light[r * columns + c]) lit++
            }
        }
        return if (total == 0) 0.0 else lit.toDouble() / total
    }
}

/**
 * Bildirim balonunun gösterimini kareden kareye sürdürür (Windows: NotificationTracker). Bulunan balon kısa bir an
 * bulunamazsa hemen kaldırılmaz: balonun pikseli değişmediyse (balon hâlâ orada, yalnız bu karede tanınmadı) ya da balon yeni
 * belirdiyse [STILL_HOLD_MS], piksel değiştiyse (balon kayıp gitti) [GONE_MS] sonra kalkar. Gösterilen balonun içinde daha
 * küçük bir aday bulunursa (balonun bir parçası) ve piksel değişmediyse gösterilen korunur.
 */
class NotificationTracker {
    private var shown: TextBox? = null
    private var lastSeen = 0L
    private var firstSeen = 0L

    /** Gösterilen balonun piksel imzası. */
    private var print: IntArray? = null

    /** Bu karede gösterilecek balon ya da null. */
    fun next(found: TextBox?, nowMs: Long, frame: PixelImage? = null): TextBox? {
        val current = shown
        val signature = print
        if (found != null && current != null && !near(current, found) && area(found) < area(current) &&
            frame != null && signature != null && !RegionSignature.changed(signature, RegionSignature.of(frame, current))
        ) {
            lastSeen = nowMs
            return shown
        }
        if (found != null) {
            lastSeen = nowMs
            if (current == null) firstSeen = nowMs
            if (current == null || !near(current, found)) shown = found
            if (frame != null) print = RegionSignature.of(frame, shown!!)
            return shown
        }
        val last = current ?: return null
        val unseen = nowMs - lastSeen
        if (frame == null || signature == null) {
            if (unseen >= HOLD_MS) reset()
            return shown
        }
        val still = nowMs - firstSeen < SETTLE_MS || !RegionSignature.changed(signature, RegionSignature.of(frame, last))
        if (unseen >= (if (still) STILL_HOLD_MS else GONE_MS)) reset()
        return shown
    }

    fun reset() {
        shown = null
        print = null
    }

    companion object {
        /** Kare verilmediğinde balonun görülmeden tutulduğu süre. */
        const val HOLD_MS = 600L

        /** Piksel değişmediğinde ya da balon yeni belirdiğinde tutma süresi. */
        const val STILL_HOLD_MS = 2500L

        /** Piksel değiştiğinde tutma süresi. */
        const val GONE_MS = 300L

        /** Balon belirdikten sonra kayma/açılma canlandırmasının sürdüğü kabul edilen süre. */
        const val SETTLE_MS = 1200L

        private fun area(a: TextBox): Double = (a.right - a.left) * (a.bottom - a.top)

        private fun near(a: TextBox, b: TextBox): Boolean =
            abs(a.top - b.top) <= 0.03 && abs(a.bottom - b.bottom) <= 0.03 && abs(a.left - b.left) <= 0.03 && abs(a.right - b.right) <= 0.03
    }
}

/**
 * Telefon mesajı kartının okunması ve sohbet balonuna çevrilmesi (Windows: AppController'daki "phone_message" alanı kuralları
 * ve SendChat). Ek alan okuyucusunun ShapeReading / RetryStrip / KeepAsIs kancalarının ve sohbet balonunun platformdan
 * bağımsız kısmı. Okuma, satırların listesidir (Windows'taki Reading.Lines).
 */
object MessageCard {
    /**
     * Okunan kartın çevrilecek satırları: arama kartı ("Lucia 0:42", "Calling") hiç çevrilmez (boş okuma); kartın süsleri
     * (küçük harf içermeyen satırlar: saat, başlık) atılır, satır başındaki simge harfi silinir.
     */
    fun shape(reading: List<TextLine>): List<TextLine> {
        if (Gta6Text.isCallCard(reading)) return emptyList()
        return reading.filter { !Gta6Text.isMessageCardNoise(it.text) }.map { TextLine(Gta6Text.withoutLeadingIcon(it.text), it.box) }
    }

    /** İlk satır kartın aşağısındaysa (üstü %25'ten aşağıda) kartın üstü kırpılmış olabilir: yeniden okunacak şerit (karta göre oran), yoksa null. */
    fun retryStrip(reading: List<TextLine>): TextBox? {
        val first = reading.firstOrNull()?.box ?: return null
        if (first.top <= 0.25 || first.top <= 0.08) return null
        return TextBox(0.125, 0.0, 0.625, first.top - 0.02)
    }

    /** Paragraf gönderen adı mı (çevrilmeden bırakılır). */
    fun keepsAsIs(paragraph: String): Boolean = Gta6Text.isSenderName(paragraph)

    /**
     * Sohbet balonu: gönderen adı (ilk satır adsa), mesajın kendisi, kartın yeri ve renkleri, uygulama işaretinin karedeki
     * yeri (PNG'si `FramePng.encode(frame, badge)` ile). [senderLineFound]: gönderen adının satırı kartın okumasında bulundu
     * mu (günlük için).
     */
    data class Chat(
        val sender: String?,
        val message: String,
        val box: TextBox,
        val background: String?,
        val foreground: String?,
        val badge: PixelRect?,
        val senderLineFound: Boolean,
    )

    /**
     * Kartın çevrilmiş metninden sohbet balonu. Metin boşsa ya da kart ekranda değilse null (balon kaldırılır).
     *
     * @param text Kartın çevirisi (ilk satır, çevrilmeyen gönderen adı olabilir).
     * @param card Kartın karedeki yeri.
     * @param frame Kartın son görüldüğü kare (işaret buradan aranır); null ise işaret aranmaz.
     * @param cardLines Kartın son okunan ([shape] edilmiş) satırları; gönderen adının hizası buradan bulunur.
     */
    fun chat(text: String, card: TextBox?, colors: MessageNotification.Colors?, frame: PixelImage?, cardLines: List<TextLine>?): Chat? {
        if (text.isEmpty() || card == null) return null
        val lines = text.split("\n")
        val sender = if (lines.size > 1 && Gta6Text.isSenderName(lines[0])) lines[0] else null
        val message = if (sender == null) text else lines.drop(1).joinToString("\n")
        var badge: PixelRect? = null
        var senderBox: TextBox? = null
        var found = false
        if (frame != null) {
            if (sender != null) {
                val line = cardLines?.firstOrNull { NetText.trim(it.text) == sender }
                if (line != null) {
                    senderBox = line.box
                    found = line.box != null
                }
            }
            // İşaret gönderen adının hizasında aranır; ad bulunamadıysa kartın üst üçte birinde.
            badge = MessageNotification.badge(frame, card, senderBox?.bottom ?: (1.0 / 3))
        }
        return Chat(sender, message, card, colors?.background, colors?.foreground, badge, found)
    }
}

/**
 * Telefon mesajı kartının kareden kareye izlenmesi (Windows: AppController.OfferedAreas'ın kart kısmı): kart aranır,
 * [NotificationTracker] ile sürdürülür, kart değişince renkleri ölçülür, kartın son görüldüğü kare saklanır. Telefon açıkken
 * kart aranmaz.
 */
class MessageCardWatch {
    private val tracker = NotificationTracker()

    /** Şu an ekranda olan kartın yeri; yoksa null. "phone_message" alanı bu yerden okunur. */
    var card: TextBox? = null
        private set

    /** Kartın oyundaki zemin ve yazı rengi. */
    var colors: MessageNotification.Colors? = null
        private set

    /** Kartın son görüldüğü kare (uygulama işaretinin resmi buradan kesilir). */
    var frame: PixelImage? = null
        private set

    /** Kartın son okunan ([MessageCard.shape] edilmiş) satırları. */
    var cardLines: List<TextLine>? = null
        private set

    /** Kareyi işler, kartın bu karedeki yerini döner (null: kart yok, alan okunmaz). */
    fun update(image: PixelImage, nowMs: Long, phoneOpen: Boolean): TextBox? {
        if (phoneOpen) tracker.reset()
        val found = if (phoneOpen) null else tracker.next(MessageNotification.find(image), nowMs, image)
        if (found != null && (found != card || colors == null)) colors = MessageNotification.colors(image, found)
        if (found != null) frame = image
        card = found
        return found
    }

    /**
     * Okunan kartı [MessageCard.shape] ile süzer ve süzülmüşünü döner; arama kartı değilse satırları saklanır (arama kartında
     * saklanan satırlar değişmez).
     */
    fun note(reading: List<TextLine>): List<TextLine> {
        if (Gta6Text.isCallCard(reading)) return emptyList()
        val shaped = MessageCard.shape(reading)
        cardLines = shaped
        return shaped
    }

    /** Çevirinin sohbet balonu (null: balon kaldırılmalı). */
    fun chat(text: String): MessageCard.Chat? = MessageCard.chat(text, card, colors, frame, cardLines)
}
