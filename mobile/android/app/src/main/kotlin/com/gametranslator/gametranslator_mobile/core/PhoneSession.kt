// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min

/** Telefon oturumunun bir karedeki kararı (Windows: PhoneChange); [raw] Windows/Mac'teki adıdır. */
enum class PhoneChange(val raw: String) {
    NONE("none"),

    /** Telefon (yeni ya da değişen içerikle) gösterilir. */
    SHOW("show"),

    /** Telefon kapandı; panel kaldırılır. */
    CLOSE("close"),
}

/** Gösterilen telefon: ekranın karedeki yeri ve parçaları (kutular kareye göre oranlar). */
data class PhoneView(val screen: TextBox, val pieces: List<PhonePiece>)

/** Bir karenin sonucu: karar ve (gösterilecekse) telefon. */
data class PhoneStep(val change: PhoneChange, val view: PhoneView?)

/**
 * Telefonu kare kare izler ve çeviri panelinin (yan panel/sütun) ne zaman açılıp değişeceğine karar verir (Windows:
 * PhoneSession.cs; aynı kurallar). Her karede ekran [PhoneScreen.find] ile aranır; bulunan ekran kırpılıp iki kez okunur
 * (olduğu gibi ve kontrastı gerilmiş: [PhoneTilt.stretched]), sözcüğe daha çok benzeyen okuma [PhonePieces.split] ile
 * parçalara ayrılır. Panel ancak telefon iki karede tutarlı görülünce açılır; ekran iki karede bulunamazsa ya da iki
 * karede mesaj dışı bir uygulamaya geçilirse kapanır. Ekran yerinden oynamadıkça ve pikseli değişmedikçe yeniden okunmaz.
 *
 * Okuyucu ([RegionReader]) kırpılmış ekranı okur; satır kutuları okunan görüntüye oranla verilir. Okuyucunun hatası
 * [step]'ten dışarı atılır (Windows'ta da istisna yukarı çıkar). Nesne iş parçacığı güvenli değildir: kareler sırayla verilir.
 */
class PhoneSession(private val reader: RegionReader) {
    private var shownView: PhoneView? = null

    /** Son okunan ekranın piksel imzası: değişmediyse yeniden okunmaz. */
    private var signature: IntArray? = null

    private var confirmations = 0
    private var misses = 0
    private var offScreens = 0

    /** Gösterilenden farklı okunan içerik; bir kare daha aynı okununca gösterilir (kaydırma sırasındaki bulanık kare çevrilmez). */
    private var pendingContent: List<PhonePiece>? = null

    /** Panelin boyu: ekran ölçümü kareden kareye biraz oynar, panel titremesin diye ilk boy tutulur. */
    private var lockedWidth = 0.0
    private var lockedHeight = 0.0

    private var bigChanges = 0

    val isOpen: Boolean get() = shownView != null

    val shown: PhoneView? get() = shownView

    /** Son karede bulunan telefon adayı (doğrulanmamış olabilir; önizlemede çerçeve çizmek için). */
    var candidate: TextBox? = null
        private set

    /** Son karede telefonun neden gösterilmediği (tanılama; günlüğe yazılır); gösterildiyse null. */
    var note: String? = null
        private set

    /** Çevirisi hazır mı (paket ya da önbellek). Değişen içeriğin tümü biliniyorsa ikinci kare beklenmeden gösterilir. */
    var known: ((String) -> Boolean)? = null

    /** Kareyi işler; ekran bu karede [PhoneScreen.find] ile aranır. */
    fun step(image: PixelImage): PhoneStep = step(image, PhoneScreen.find(image))

    /** [found]: bu karede bulunan ekran ([PhoneScreen.find], ya da yerinde durduğu için tutulan ekran); bulunamadıysa null. */
    fun step(image: PixelImage, found: TextBox?): PhoneStep {
        note = null
        candidate = found
        if (found == null) {
            confirmations = 0
            if (shownView != null) {
                misses++
                if (misses >= 2) return close()
            }
            return PhoneStep(PhoneChange.NONE, null)
        }
        var screen: TextBox = found
        misses = 0
        val print = RegionSignature.of(image, screen)
        val before = shownView
        val previousPrint = signature
        if (before != null && pendingContent == null && previousPrint != null && near(before.screen, screen) &&
            !RegionSignature.changed(previousPrint, print)
        ) {
            return PhoneStep(PhoneChange.NONE, null)
        }

        val crop = image.area(screen)
        var reading = readable(reader.read(crop).lines)
        val stretched = readable(reader.read(PhoneTilt.stretched(crop)).lines)
        if (OcrNoise.score(text(stretched)) > OcrNoise.score(text(reading))) reading = stretched
        var pieces = byBubbleColor(image, screen, PhonePieces.split(reading))
        if (pieces.isEmpty() || !confirmed(image, pieces)) {
            note = if (pieces.isEmpty()) {
                "telefon adayında yazı okunmadı"
            } else {
                "telefon adayı doğrulanmadı (${pieces.size} parça: ${pieces.take(3).joinToString(" / ") { it.text }})"
            }
            confirmations = 0
            if (shownView != null) {
                misses++
                if (misses >= 2) return close()
            }
            return PhoneStep(PhoneChange.NONE, null)
        }
        // Mesaj dışı bir uygulama (harita, kamera…): panel açılmaz; açıksa başlık değişince ya da başlıksız ekranda kapanır.
        val current = shownView
        if (!isMessaging(pieces) && (current == null || titleChanged(current.pieces, pieces) || pieces.none { it.kind == PhonePieceKind.TITLE })) {
            note = "telefon mesaj ekranında değil; panel açılmaz"
            confirmations = 0
            if (shownView != null) {
                offScreens++
                if (offScreens >= 2) return close()
            }
            return PhoneStep(PhoneChange.NONE, null)
        }
        offScreens = 0
        signature = print
        if (shownView == null) {
            confirmations++
            if (confirmations < 2) return PhoneStep(PhoneChange.NONE, null)
        }
        val shownNow = shownView
        if (shownNow != null) {
            if (sameContent(pieces, shownNow.pieces)) {
                if (near(shownNow.screen, screen, 0.05)) return PhoneStep(PhoneChange.NONE, null)
            } else {
                val pending = pendingContent
                if ((pending == null || !sameContent(pieces, pending)) && !titleChanged(shownNow.pieces, pieces) && !allKnown(pieces)) {
                    pendingContent = pieces
                    return PhoneStep(PhoneChange.NONE, null)
                }
            }
            pieces = keepFirstReadings(pieces, shownNow.pieces)
        }
        pendingContent = null
        if (shownNow != null && near(shownNow.screen, screen, 0.05)) screen = shownNow.screen
        screen = steady(screen)
        val placedScreen = screen
        val view = PhoneView(screen, pieces.map { it.copy(box = placed(it.box, placedScreen)) })
        shownView = view
        return PhoneStep(PhoneChange.SHOW, view)
    }

    /** Tüm balonların ve liste satırlarının çevirisi hazır. */
    private fun allKnown(pieces: List<PhonePiece>): Boolean {
        val known = known ?: return false
        val texts = pieces.filter { it.kind == PhonePieceKind.INCOMING || it.kind == PhonePieceKind.OUTGOING || it.kind == PhonePieceKind.LIST_ROW }
        return texts.isNotEmpty() && texts.all { known(it.text) }
    }

    /**
     * Panelin boyunu sabit tutar: ilk ölçülen boy kilitlenir, ekran yalnız ortasına göre taşınır. Boy üç kare üst üste
     * %25'ten çok farklı ölçülürse (telefon yaklaştı/uzaklaştı) yeni boy kilitlenir.
     */
    private fun steady(screen: TextBox): TextBox {
        val width = screen.right - screen.left
        val height = screen.bottom - screen.top
        if (lockedWidth <= 0) {
            lockedWidth = width
            lockedHeight = height
            return screen
        }
        if (!(abs(height - lockedHeight) > lockedHeight * 0.25 || abs(width - lockedWidth) > lockedWidth * 0.25)) {
            bigChanges = 0
        } else {
            bigChanges++
            if (bigChanges >= 3) {
                bigChanges = 0
                lockedWidth = width
                lockedHeight = height
                return screen
            }
        }
        return sized(screen, lockedWidth, lockedHeight)
    }

    fun reset() {
        shownView = null
        signature = null
        pendingContent = null
        confirmations = 0
        misses = 0
        offScreens = 0
    }

    private fun close(): PhoneStep {
        reset()
        return PhoneStep(PhoneChange.CLOSE, null)
    }

    /**
     * Bulunan açık alan gerçekten telefon mu: duraklatma menüsünün iki sekmesi okunursa değil; başlık, etiket ya da liste
     * satırı varsa evet; yoksa sağ alt köşede telefonun tuş ipuçlarından biri okunmalı.
     */
    private fun confirmed(image: PixelImage, pieces: List<PhonePiece>): Boolean {
        val all = pieces.joinToString(" ") { it.text }.phoneUpper()
        if (MENU_TABS.count { all.contains(it) } >= 2) return false
        if (pieces.any { it.kind == PhonePieceKind.TITLE || it.kind == PhonePieceKind.LABEL || it.kind == PhonePieceKind.LIST_ROW }) return true
        val cornerImage = image.area(TextBox(0.78, 0.75, 1.0, 1.0))
        val corner = text(readable(reader.read(cornerImage).lines)).phoneUpper()
        return BUTTONS.count { corner.contains(it) } >= 1
    }

    companion object {
        /** Telefon açıkken sağ altta görünen tuş ipuçları. */
        private val BUTTONS = listOf("SCROLL", "SEND", "BACK", "SELECT", "EXIT", "OPTIONS", "REPLY")

        /** Duraklatma menüsünün sekmeleri: ikisi birden okunursa açık alan telefon değil menüdür. */
        private val MENU_TABS = listOf("MAP", "BRIEF", "PROGRESS", "SETTINGS", "JASON & LUCIA", "GAME")

        /** C#'taki Reading gibi: yalnız boşluktan oluşan satırlar atılır. */
        private fun readable(lines: List<TextLine>): List<TextLine> = lines.filter { line -> !line.text.all { it.isNetWhiteSpace } }

        /** C# Reading.Text: satırlar alt alta. */
        private fun text(lines: List<TextLine>): String = lines.joinToString("\n") { it.text }

        /**
         * Mesajlaşma ekranı mı: en az iki liste satırı, "Messages" başlığı ya da cümleye benzeyen (en az üç sözcük ya da
         * noktalamayla biten) bir balon.
         */
        fun isMessaging(pieces: List<PhonePiece>): Boolean {
            if (pieces.count { it.kind == PhonePieceKind.LIST_ROW } >= 2) return true
            if (pieces.any { it.kind == PhonePieceKind.TITLE && it.text.netTrim().trimEnd('.').phoneLower() == "messages" }) return true
            return pieces.any { p ->
                if (p.kind != PhonePieceKind.INCOMING && p.kind != PhonePieceKind.OUTGOING) return@any false
                val trimmed = p.text.netTrimEnd()
                p.text.spaceWords.size >= 3 || trimmed.netIndexOfAny(".!?") == trimmed.length - 1
            }
        }

        /**
         * Balon yönünü renkle düzeltir. Yazı zarfından çıkan yön, ekranı boydan boya kaplayan balonda belirsizdir. Önce
         * belirgin mavi (B − R ≥ 60) gelen balonlar gideni yapılır (gönderen adı olanlar hariç). Sonra en az üç balon varsa
         * geniş (ekranın %62'si ve üstü) balonlar, dar giden ve dar gelen balonların ortalama maviliğinden hangisine
         * yakınsa o yöne konur (iki ortalama en az 10 birim ayrık olmalı).
         */
        private fun byBubbleColor(image: PixelImage, screen: TextBox, input: List<PhonePiece>): List<PhonePiece> {
            var pieces = input
            val bubbles = input.withIndex().filter { it.value.kind == PhonePieceKind.INCOMING || it.value.kind == PhonePieceKind.OUTGOING }
            val recolored = input.toMutableList()
            var changed = false
            for ((index, piece) in bubbles) {
                if (piece.kind == PhonePieceKind.INCOMING && piece.name == null && blueness(image, placed(piece.box, screen)) >= 60) {
                    recolored[index] = recolored[index].copy(kind = PhonePieceKind.OUTGOING)
                    changed = true
                }
            }
            if (changed) pieces = recolored
            if (bubbles.size < 3) return pieces
            // Not: aşağıdaki seçimler (Windows'taki gibi) renkle düzeltilmeden önceki türlere bakar.
            val wide = bubbles.filter { it.value.box.right - it.value.box.left >= 0.62 }
            if (wide.isEmpty()) return pieces
            val narrow = bubbles.filter { it.value.box.right - it.value.box.left < 0.62 }
            val outgoing = narrow.filter { it.value.kind == PhonePieceKind.OUTGOING }.map { blueness(image, placed(it.value.box, screen)) }
            val incoming = narrow.filter { it.value.kind == PhonePieceKind.INCOMING }.map { blueness(image, placed(it.value.box, screen)) }
            if (outgoing.isEmpty() || incoming.isEmpty()) return pieces
            val outBlue = outgoing.fold(0.0) { acc, v -> acc + v } / outgoing.size
            val inBlue = incoming.fold(0.0) { acc, v -> acc + v } / incoming.size
            if (abs(outBlue - inBlue) < 10) return pieces
            val result = pieces.toMutableList()
            for ((index, piece) in wide) {
                val blue = blueness(image, placed(piece.box, screen))
                result[index] = piece.copy(kind = if (abs(blue - outBlue) < abs(blue - inBlue)) PhonePieceKind.OUTGOING else PhonePieceKind.INCOMING)
            }
            return result
        }

        /** Balon zemininin maviliği: mavi kanal eksi kırmızı kanal. */
        private fun blueness(image: PixelImage, box: TextBox): Double {
            val parts = PhoneColors.measure(image, box).background.replace("rgb(", "").replace(")", "").split(',')
            if (parts.size != 3) return 0.0
            val r = parts[0].netTrim().toIntOrNull() ?: return 0.0
            val b = parts[2].netTrim().toIntOrNull() ?: return 0.0
            return (b - r).toDouble()
        }

        /** İki okumada da başlık var ve farklı: başka bir sohbete geçildi. */
        private fun titleChanged(before: List<PhonePiece>, now: List<PhonePiece>): Boolean {
            val old = before.firstOrNull { it.kind == PhonePieceKind.TITLE }?.text ?: return false
            val current = now.firstOrNull { it.kind == PhonePieceKind.TITLE }?.text ?: return false
            return old.phoneUpper() != current.phoneUpper()
        }

        /** Ekranın ortasında, verilen boyda ve karenin içinde kalan kutu. */
        private fun sized(screen: TextBox, width: Double, height: Double): TextBox {
            val middleX = (screen.left + screen.right) / 2
            val middleY = (screen.top + screen.bottom) / 2
            val left = netClamp(middleX - width / 2, 0.0, 1 - width)
            val top = netClamp(middleY - height / 2, 0.0, 1 - height)
            return TextBox(left, top, left + width, top + height)
        }

        /** C# Math.Clamp: alt sınır üst sınırdan büyükse (ekrandan büyük kutu) .NET hata verir; burada alt sınır alınır. */
        private fun netClamp(value: Double, low: Double, high: Double): Double {
            if (low > high) return low
            return min(max(value, low), high)
        }

        /**
         * İki okuma aynı içerik mi (etiketler sayılmaz). Parça sayısı en çok bir farklı olabilir: kaydırırken en üstteki ya
         * da en alttaki balon yarım kalıp okunmayabilir; kalanlar sırayla aynı olmalı.
         */
        fun sameContent(a: List<PhonePiece>, b: List<PhonePiece>): Boolean {
            val x = a.filter { it.kind != PhonePieceKind.LABEL }
            val y = b.filter { it.kind != PhonePieceKind.LABEL }
            if (abs(x.size - y.size) > 1) return false
            if (x.size == y.size && aligned(x, y, 0, 0, x.size)) return true
            if (x.size == y.size + 1) return aligned(x, y, 1, 0, y.size) || aligned(x, y, 0, 0, y.size)
            if (y.size == x.size + 1) return aligned(x, y, 0, 1, x.size) || aligned(x, y, 0, 0, x.size)
            return false
        }

        private fun aligned(x: List<PhonePiece>, y: List<PhonePiece>, xs: Int, ys: Int, count: Int): Boolean {
            if (count == 0) return x.size == y.size
            for (i in 0 until count) if (!samePiece(x[xs + i], y[ys + i])) return false
            return true
        }

        /**
         * Aynı parça mı: ikisi de başlık ya da ikisi de başlık değil, ad ve yazı benzer; ya da kısa olan (en az 8 harf)
         * uzun olanın içinde (yarım okunan balon).
         */
        fun samePiece(a: PhonePiece, b: PhonePiece): Boolean {
            if ((a.kind == PhonePieceKind.TITLE) != (b.kind == PhonePieceKind.TITLE)) return false
            val x = TextMatch.normalize((a.name ?: "") + " " + a.text)
            val y = TextMatch.normalize((b.name ?: "") + " " + b.text)
            if (TextMatch.isSimilar(x, y)) return true
            val longer = if (x.length > y.length) x else y
            val shorter = if (x.length > y.length) y else x
            return shorter.length >= 8 && longer.contains(shorter)
        }

        /**
         * Gösterilen parçaların ilk okumaları korunur: aynı balon yeniden okununca yazı tanıma birkaç harfi farklı okuyabilir,
         * çeviri boşuna yenilenmesin. Yeni okuma eskisinden belirgin uzunsa (eski yarım kalmıştı) yenisi alınır.
         */
        private fun keepFirstReadings(fresh: List<PhonePiece>, old: List<PhonePiece>): List<PhonePiece> {
            val used = BooleanArray(old.size)
            val result = ArrayList<PhonePiece>(fresh.size)
            for (piece in fresh) {
                var match = -1
                for (i in old.indices) {
                    if (!used[i] && old[i].kind != PhonePieceKind.LABEL && samePiece(piece, old[i])) {
                        match = i
                        break
                    }
                }
                if (match < 0) {
                    result.add(piece)
                    continue
                }
                used[match] = true
                val kept = if (old[match].text.length.toDouble() >= piece.text.length.toDouble() * 0.8) old[match] else piece
                result.add(piece.copy(text = kept.text, name = kept.name ?: piece.name))
            }
            return result
        }

        /** Ekrana göre kutuyu kareye göre kutuya çevirir. */
        private fun placed(box: TextBox, screen: TextBox): TextBox {
            val width = screen.right - screen.left
            val height = screen.bottom - screen.top
            return TextBox(
                screen.left + box.left * width, screen.top + box.top * height,
                screen.left + box.right * width, screen.top + box.bottom * height,
            )
        }

        private fun near(a: TextBox, b: TextBox, tolerance: Double = 0.03): Boolean =
            abs(a.top - b.top) <= tolerance && abs(a.bottom - b.bottom) <= tolerance && abs(a.left - b.left) <= tolerance &&
                abs(a.right - b.right) <= tolerance
    }
}

/**
 * Bölgenin kaba parlaklık izi: iki karede bölge değişti mi, yazı tanımaya gerek kalmadan anlaşılır (Windows:
 * MessageNotification.cs RegionSignature). Değerler 0–255.
 */
object RegionSignature {
    fun of(image: PixelImage, region: TextBox, columns: Int = 24, rows: Int = 6): IntArray {
        val signature = IntArray(columns * rows)
        val x0 = (region.left * image.width).toInt()
        var x1 = ceil(region.right * image.width).toInt()
        val y0 = (region.top * image.height).toInt()
        var y1 = ceil(region.bottom * image.height).toInt()
        x1 = min(x1, image.width)
        y1 = min(y1, image.height)
        if (x1 <= x0 || y1 <= y0) return signature
        val pixels = image.pixels
        for (row in 0 until rows) {
            val top = y0 + (y1 - y0) * row / rows
            val bottom = max(top + 1, y0 + (y1 - y0) * (row + 1) / rows)
            for (column in 0 until columns) {
                val left = x0 + (x1 - x0) * column / columns
                val right = max(left + 1, x0 + (x1 - x0) * (column + 1) / columns)
                var sum = 0
                var count = 0
                var y = top
                while (y < bottom && y < image.height) {
                    var x = left
                    while (x < right && x < image.width) {
                        val p = pixels[y * image.width + x]
                        sum += ((p and 0xFF) + ((p shr 8) and 0xFF) * 2 + ((p shr 16) and 0xFF)) / 4
                        count++
                        x++
                    }
                    y++
                }
                signature[row * columns + column] = (if (count == 0) 0 else sum / count) and 0xFF
            }
        }
        return signature
    }

    /** Hücre başına ortalama parlaklık farkı en az [meanThreshold] ise değişmiş; boyu farklı imzalar da değişmiş sayılır. */
    fun changed(a: IntArray, b: IntArray, meanThreshold: Int = 6): Boolean {
        if (a.size != b.size) return true
        if (a.isEmpty()) return false
        var total = 0
        for (i in a.indices) total += abs(a[i] - b[i])
        return total >= meanThreshold * a.size
    }
}

/**
 * Telefonda yarım görünen mesajların ("Meet me at the…") tam çevirisini hatırlar (Windows: PhoneMemory). Balon bir kez
 * tam okunup çevrildiyse, sonra listede kesik görününce çevirinin baştan aynı oranı gösterilir.
 */
class PhoneMemory {
    /** Saklama sırası (Windows'taki Dictionary eklenme sırasıyla gezilir; LinkedHashMap de öyle). */
    private val full = LinkedHashMap<String, Pair<String, String>>()

    /** Tam (kesik olmayan, en az 8 karakterlik) bir mesajı ve çevirisini saklar; 400'ü geçince bellek boşaltılır. */
    fun remember(source: String, translation: String) {
        if (isCut(source) || source.length < 8) return
        if (full.size > 400) full.clear()
        full[key(source)] = source to translation
    }

    /**
     * Kesik yazının çevirisi: aynı başla başlayan saklı mesajın çevirisi, görünen kısmın oranında (en az %20) bir
     * sözcük sınırında kesilip "…" eklenir. Görünen kısım neredeyse tamsa çevirinin tamamı.
     */
    fun complete(cut: String): String? {
        val head = key(uncut(cut))
        if (head.length < 6) return null
        for ((key, value) in full) {
            if (!key.startsWith(head)) continue
            val (source, translation) = value
            val share = min(max(uncut(cut).length.toDouble() / max(1, source.length).toDouble(), 0.2), 1.0)
            val length = NetMath.round(translation.length * share).toInt()
            var space = -1
            if (translation.isNotEmpty()) {
                var i = min(translation.length - 1, max(1, length))
                while (i >= 0) {
                    if (translation[i] == ' ') {
                        space = i
                        break
                    }
                    i--
                }
            }
            val part = (if (space > 3) translation.substring(0, space) else translation.substring(0, min(translation.length, length))).trimEnd(',', ' ', '.')
            return if (share >= 0.98) translation else "$part…"
        }
        return null
    }

    companion object {
        /** Yazı "…" ya da "..." ile bitiyor: ekranda kesilmiş. */
        fun isCut(text: String): Boolean {
            val trimmed = text.netTrimEnd()
            return trimmed.endsWith("…") || trimmed.endsWith("...")
        }

        fun uncut(text: String): String = text.netTrimEnd().trimEnd('…', '.', ' ', ',')

        /** Kesik yazının güvenilir kısmı: son (yarım olabilecek) sözcük atılır; üç sözcükten kısaysa olduğu gibi. */
        fun visibleHead(text: String): String {
            val head = uncut(text)
            val space = head.lastIndexOf(' ')
            if (head.spaceWords.size < 3 || space <= 0) return head
            return head.substring(0, space).trimEnd(',', ' ')
        }

        private fun key(text: String): String = text.lettersAndDigitsLowered
    }
}

/** Telefon balonunun zemin ve yazı rengi: panelde çeviri aynı renklerle gösterilir (Windows: PhoneColors). */
object PhoneColors {
    /** Zemin ve yazı rengi, "rgb(r, g, b)" biçiminde. */
    data class Colors(val background: String, val foreground: String)

    /**
     * Kutudaki piksellerin parlaklık ortancası zemindir; ona yakın (45 birim) pikseller zemin rengini, ondan uzak (120
     * birimden çok), az doygun ve zeminin karşıtı (açık zeminde koyu, koyu zeminde açık) pikseller yazı rengini verir.
     * Ölçülemezse açık gri zemin, zemine göre koyu ya da beyaz yazı.
     */
    fun measure(image: PixelImage, box: TextBox): Colors {
        val x0 = max(0, (box.left * image.width).toInt())
        val x1 = min(image.width, (box.right * image.width).toInt())
        val y0 = max(0, (box.top * image.height).toInt())
        val y1 = min(image.height, (box.bottom * image.height).toInt())
        val source = image.pixels
        val pixels = ArrayList<Rgb>()
        var y = y0
        while (y < y1) {
            var x = x0
            while (x < x1) {
                val p = source[y * image.width + x]
                pixels.add(Rgb((p shr 16) and 0xFF, (p shr 8) and 0xFF, p and 0xFF))
                x += 2
            }
            y += 2
        }
        if (pixels.isEmpty()) return Colors("rgb(235, 235, 237)", "rgb(28, 28, 30)")
        fun distance(a: Rgb, b: Rgb): Int = abs(a.r - b.r) + abs(a.g - b.g) + abs(a.b - b.b)
        fun luma(c: Rgb): Int = (c.r * 3 + c.g * 6 + c.b) / 10
        fun rgb(list: List<Rgb>, fallback: String): String {
            if (list.isEmpty()) return fallback
            val n = list.size.toDouble()
            val r = (list.sumOf { it.r }.toDouble() / n).toInt()
            val g = (list.sumOf { it.g }.toDouble() / n).toInt()
            val b = (list.sumOf { it.b }.toDouble() / n).toInt()
            return "rgb($r, $g, $b)"
        }
        val median = pixels.stableSorted { luma(it) }[pixels.size / 2]
        val background = pixels.filter { distance(it, median) <= 45 }
        val light = luma(median) > 140
        val ink = pixels.filter { c ->
            distance(c, median) > 120 && c.high - c.low <= 60 && (if (light) luma(c) < luma(median) else luma(c) > luma(median))
        }
        val back = rgb(background, "rgb(235, 235, 237)")
        val fallback = if (luma(median) > 140) "rgb(28, 28, 30)" else "rgb(255, 255, 255)"
        return Colors(back, rgb(ink, fallback))
    }
}
