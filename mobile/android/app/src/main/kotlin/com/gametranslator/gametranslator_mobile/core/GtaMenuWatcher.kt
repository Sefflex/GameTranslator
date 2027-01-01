// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.math.BigDecimal
import java.util.Base64
import java.util.Locale
import java.util.concurrent.Executor
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.locks.ReentrantLock
import java.util.zip.CRC32
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

// Örtü yükü (TV'ye giden "menu" olayının içeriği). Alan adları Windows'taki yükün JSON anahtarlarıdır.

/** Örtüdeki bir sekme ya da ana liste satırı. [rect]: kare oranı [x, y, genişlik, yükseklik] (dört basamak); [cap]: yazı yüksekliği. */
data class MenuOverlayItem(val rect: List<Double>, val bg: String, val fg: String, val text: String, val sel: Boolean, val cap: Double) {
    internal fun write(out: StringBuilder) {
        out.append("{\"bg\":").append(MenuJson.string(bg))
            .append(",\"cap\":").append(MenuJson.number(cap))
            .append(",\"fg\":").append(MenuJson.string(fg))
            .append(",\"rect\":").append(MenuJson.numbers(rect))
            .append(",\"sel\":").append(sel)
            .append(",\"text\":").append(MenuJson.string(text)).append('}')
    }
}

/** Kart satırı: çeviri, büyük harfli mi (yalnız `true` yazılır), simge resmi, sağdaki değer (çevrilmiş yazı ya da resim). */
data class MenuOverlayRow(
    val text: String,
    val caps: Boolean? = null,
    val icon: String? = null,
    val iconH: Double? = null,
    val value: String? = null,
    val valueFg: String? = null,
    val valuePic: String? = null,
    val valueH: Double? = null,
) {
    internal fun write(out: StringBuilder) {
        val fields = MenuJson.Fields(out)
        caps?.let { fields.raw("caps", it.toString()) }
        icon?.let { fields.string("icon", it) }
        iconH?.let { fields.raw("iconH", MenuJson.number(it)) }
        fields.string("text", text)
        value?.let { fields.string("value", it) }
        valueFg?.let { fields.string("valueFg", it) }
        valueH?.let { fields.raw("valueH", MenuJson.number(it)) }
        valuePic?.let { fields.string("valuePic", it) }
        fields.end()
    }
}

/** Kartın altındaki düğme ipucu. */
data class MenuOverlayPrompt(val rect: List<Double>, val text: String)

/**
 * Örtüdeki kart (harita kartı, imleç kartı, işaret kartı ya da tek satırlık etiket). [text]: büyük harfsiz satırların
 * birleşik çevirisi; [label] yalnız etikette `true`; [area]: kart ve altındaki ipuçlarının kapladığı alan (ipucu yoksa
 * yükte bulunmaz).
 */
data class MenuOverlayCard(
    val rect: List<Double>,
    val rows: List<MenuOverlayRow>,
    val title: String,
    val titleH: Double,
    val text: String,
    val textH: Double,
    val bg: String,
    val head: String? = null,
    val label: Boolean? = null,
    val border: String? = null,
    val borderH: Double? = null,
    val pic: String? = null,
    val area: List<Double>? = null,
    val prompts: List<MenuOverlayPrompt>? = null,
) {
    internal fun write(out: StringBuilder) {
        val fields = MenuJson.Fields(out)
        area?.let { fields.raw("area", MenuJson.numbers(it)) }
        fields.string("bg", bg)
        border?.let { fields.string("border", it) }
        borderH?.let { fields.raw("borderH", MenuJson.number(it)) }
        head?.let { fields.string("head", it) }
        label?.let { fields.raw("label", it.toString()) }
        pic?.let { fields.string("pic", it) }
        prompts?.let { list ->
            fields.key("prompts").append('[')
            list.forEachIndexed { i, p ->
                if (i > 0) out.append(',')
                out.append("{\"rect\":").append(MenuJson.numbers(p.rect)).append(",\"text\":").append(MenuJson.string(p.text)).append('}')
            }
            out.append(']')
        }
        fields.raw("rect", MenuJson.numbers(rect))
        fields.key("rows").append('[')
        rows.forEachIndexed { i, row ->
            if (i > 0) out.append(',')
            row.write(out)
        }
        out.append(']')
        fields.string("text", text)
        fields.raw("textH", MenuJson.number(textH))
        fields.string("title", title)
        fields.raw("titleH", MenuJson.number(titleH))
        fields.end()
    }
}

/**
 * Menünün örtü yükü: `kind` her zaman "menu". [list] yalnız ana listede bulunur; [full]: sekme çubuğu açık (menü ekranın
 * çoğunu kaplar). Windows'taki `SortedDictionary` yükünün aynısı.
 */
data class MenuOverlay(val tabs: List<MenuOverlayItem>, val cards: List<MenuOverlayCard>, val list: List<MenuOverlayItem>?, val full: Boolean) {
    val kind: String get() = "menu"

    /** Windows'taki JSON: anahtarlar sıralı, boş alanlar yok, sayılar ve kaçışlar System.Text.Json'ın yazdığı gibi. */
    fun json(): String {
        val out = StringBuilder("{\"cards\":[")
        cards.forEachIndexed { i, card ->
            if (i > 0) out.append(',')
            card.write(out)
        }
        out.append("],\"full\":").append(full).append(",\"kind\":").append(MenuJson.string(kind))
        list?.let { items ->
            out.append(",\"list\":[")
            items.forEachIndexed { i, item ->
                if (i > 0) out.append(',')
                item.write(out)
            }
            out.append(']')
        }
        out.append(",\"tabs\":[")
        tabs.forEachIndexed { i, item ->
            if (i > 0) out.append(',')
            item.write(out)
        }
        return out.append("]}").toString()
    }
}

/**
 * Menü yükünün JSON yazımı, Windows'taki SubtitleServer'ın (System.Text.Json, UnsafeRelaxedJsonEscaping) biçimiyle:
 * sayılar en kısa geri dönüşlü yazımla ("1", "0.0222", "1E-05"), yazılar Türkçe harfler kaçışsız.
 */
internal object MenuJson {
    /** Sıralı anahtarlı nesne yazıcısı: alanlar çağrı sırasıyla, virgüllerle yazılır. */
    class Fields(private val out: StringBuilder) {
        private var first = true

        init {
            out.append('{')
        }

        fun key(name: String): StringBuilder {
            if (!first) out.append(',')
            first = false
            return out.append('"').append(name).append("\":")
        }

        fun raw(name: String, value: String) {
            key(name).append(value)
        }

        fun string(name: String, value: String) {
            key(name).append(string(value))
        }

        fun end() {
            out.append('}')
        }
    }

    fun numbers(values: List<Double>): String = values.joinToString(",", "[", "]") { number(it) }

    /** .NET'in double yazımı: en kısa geri dönüşlü basamaklar; üs -5 ya da daha küçük ya da 15 ve üstüyse bilimsel ("1E-05", "1E+15"). */
    fun number(value: Double): String {
        if (value.isNaN() || value.isInfinite()) return "0"
        if (value == 0.0) return if (1.0 / value < 0) "-0" else "0"
        val decimal = BigDecimal(value.toString()).stripTrailingZeros()
        val exponent = decimal.precision() - decimal.scale() - 1
        if (exponent < -4 || exponent >= 15) {
            val digits = decimal.unscaledValue().abs().toString()
            val mantissa = if (digits.length > 1) digits[0] + "." + digits.substring(1) else digits
            val power = abs(exponent).toString().padStart(2, '0')
            return (if (value < 0) "-" else "") + mantissa + "E" + (if (exponent < 0) "-" else "+") + power
        }
        return decimal.toPlainString()
    }

    /**
     * Yazı: tırnak ve ters bölü kaçışlı, kısa kaçışlar (\b \f \n \r \t); denetim, biçim, vekil, özel kullanım, atanmamış
     * karakterler ve satır / paragraf ayıracı büyük harfli \uXXXX olur; gerisi olduğu gibi.
     */
    fun string(text: String): String {
        val out = StringBuilder(text.length + 2).append('"')
        for (c in text) {
            when (c) {
                '"' -> out.append("\\\"")
                '\\' -> out.append("\\\\")
                '\b' -> out.append("\\b")
                '\u000C' -> out.append("\\f")
                '\n' -> out.append("\\n")
                '\r' -> out.append("\\r")
                '\t' -> out.append("\\t")
                else -> when (Character.getType(c).toByte()) {
                    Character.CONTROL, Character.FORMAT, Character.SURROGATE, Character.PRIVATE_USE, Character.UNASSIGNED,
                    Character.LINE_SEPARATOR, Character.PARAGRAPH_SEPARATOR -> out.append(String.format(Locale.ROOT, "\\u%04X", c.code))
                    else -> out.append(c)
                }
            }
        }
        return out.append('"').toString()
    }
}

/**
 * Menü yazılarının çeviri motoru: [translate] metinleri sırayla çevirir (bloklar); bir istekte en çok [batchSize] metin
 * gider (Windows: çevrimiçi motora altı, yerel motora bir).
 */
class MenuTranslator(batchSize: Int, val translate: (List<String>) -> List<String>) {
    val batchSize: Int = max(1, batchSize)
}

/**
 * GTA 6'nın duraklatma menüsünü izler: ana liste (Harita, Ayarlar, Mağaza…), üst sekme çubuğu ve haritadaki kartlar
 * (sabit kart ile imlecin gösterdiği kart). Okuduğunu çevirip ekranın üstüne konacak bir yük olarak [send]'e verir; menü
 * kalkınca [clear] çağrılır (Windows: GtaMenuWatcher.cs).
 *
 * Kullanım: kareler [feed] ile verilir; aralık dolmadıysa kare atlanır, okuma [executor]'da (varsayılanı ayrı bir iş
 * parçacığı) [step] ile yapılır. Kendi iş parçacığında çalışan motor [step]'i doğrudan da çağırabilir (aralık ve bayatlama
 * denetimi [feed]'dedir). Çeviri [translationExecutor]'da yürür; çeviri gelince son kare yeniden işlenir.
 *
 * @param reader yazı tanıma motoru; kurulamazsa (null ya da hata) menü okunmaz.
 * @param translator paketin bilmediği metinler için çeviri motoru.
 * @param pack oyun paketindeki hazır çeviri.
 * @param send örtü yükü (değişince gönderilir).
 * @param clear menü kalkınca örtüyü siler.
 * @param clock tekdüze artan saat, milisaniye.
 * @param publishImage simge resmini (PNG) adrese çevirir; yoksa resim data adresi olarak gömülür.
 * @param executor [feed]'in verdiği karelerin okunduğu yer; null ise ayrı bir iş parçacığı.
 * @param translationExecutor çevirinin yürüdüğü yer; null ise ayrı bir iş parçacığı.
 */
class GtaMenuWatcher(
    private val reader: () -> RegionReader?,
    private val translator: () -> MenuTranslator?,
    private val pack: (String) -> String?,
    private val send: (MenuOverlay) -> Unit,
    private val clear: () -> Unit,
    private val clock: () -> Long = { System.nanoTime() / 1_000_000 },
    private val publishImage: ((ByteArray) -> String)? = null,
    executor: Executor? = null,
    translationExecutor: Executor? = null,
) {
    /**
     * Bir kart yerinin (sabit kart ya da imleç kartı) hafızası: son görülen ve son okunan iz, okunan kart ve altındaki
     * düğme ipuçları. İz değişmedikçe kart yeniden okunmaz.
     */
    private class CardSlot {
        var seen: IntArray? = null
        var mask: IntArray? = null
        var card: MenuCard? = null
        var readAt = NEVER
        var misses = 0
        var prompts: List<MenuPrompt> = emptyList()
        /** İpuçlarının ait olduğu kart (başlığı ya da ilk satırı); kart değişince ipuçları sıfırlanır. */
        var promptsOf = ""
        var promptsAt = NEVER
        var promptMisses = 0

        fun clear() {
            seen = null
            mask = null
            card = null
            readAt = NEVER
            misses = 0
            prompts = emptyList()
            promptsOf = ""
            promptsAt = NEVER
            promptMisses = 0
        }
    }

    /** Ana listenin son okuması: iz aynı kaldıkça [HUB_MEMO_MS] boyunca yeniden okunmaz. */
    private class HubMemo(val mask: IntArray, val items: List<MenuOverlayItem>, val covers: List<TextBox>, val read: Long)

    private class TabsMemo(val signature: IntArray, val tabs: List<MenuTab>)

    private class KnownCard(val mask: IntArray, val card: MenuCard)

    private val ownedExecutors = ArrayList<ExecutorService>()
    private val executor: Executor = executor ?: daemon("GTA 6 menü").also { ownedExecutors.add(it) }
    private val translationExecutor: Executor = translationExecutor ?: daemon("GTA 6 menü çevirisi").also { ownedExecutors.add(it) }

    /** Paylaşılan durum (besleme, okuma ve çeviri arasında). */
    private val gate = Any()
    /** Okuma durumu: [step] ve [reset] aynı anda çalışmaz. */
    private val stepLock = ReentrantLock()
    private val translations = HashMap<String, String>()
    private val failed = HashMap<String, Long>()
    private val wanted = ArrayList<String>()
    private val inFlight = HashSet<String>()
    private val pictures = HashMap<String, String>()
    private val placed = HashMap<String, List<Double>>()
    private var pendingFrame: PixelImage? = null
    private var lastFrame: PixelImage? = null
    private var started = false
    private var running = false
    private var disposed = false
    private var phoneReader: GtaPhoneReader? = null
    private var menuTranslator: MenuTranslator? = null
    private var translating = false
    private var lastFeed = NEVER
    private var lastSent: MenuOverlay? = null
    private var shown = false
    private var lastConfirmed = NEVER
    private var staleClosed = false
    private var covered: List<TextBox> = emptyList()
    private var hurry = false
    private var readerMissingLogged = false

    private var hubMemo: HubMemo? = null
    private var menuShown = false
    private var menuHits = 0
    private var menuMisses = 0
    private var tabsMemo: TabsMemo? = null

    /** Okunmuş sekme adları, sözcüğün yerine göre; aynı sekme bir daha yazı tanımaya verilmez. */
    private val tabNamesRead = ArrayList<Pair<PixelRect, String>>()
    private val fixedCard = CardSlot()
    private val cursorCard = CardSlot()

    /** Daha önce okunmuş kartlar izleriyle; imleç bir karta geri dönünce yeniden okunmaz. */
    private val knownCards = ArrayList<KnownCard>()

    /** Kapalıyken kareler okunmaz, örtü kaldırılır. */
    @Volatile var enabled: () -> Boolean = { true }

    /** Kayıt satırları (dosyaya yazılmaz; uygulama isterse kaydeder). */
    @Volatile var note: ((String) -> Unit)? = null

    /** İki okuma arasındaki en kısa süre (milisaniye). */
    @Volatile var intervalMs: Long = 250

    /** Çevirinin büyük harfe çevrileceği dil (Türkçe "i" → "İ"); varsayılanı değişmez kural. */
    @Volatile var culture: () -> Locale = { Locale.ROOT }

    private inline fun <T> locked(body: () -> T): T = synchronized(gate) { body() }

    // Besleme

    /** Kutunun ortası menü örtüsünün altında mı; orada okunan yazı altyazı sayılmaz. */
    fun covers(box: TextBox): Boolean {
        val boxes = locked { covered }
        val cx = (box.left + box.right) / 2
        val cy = (box.top + box.bottom) / 2
        return boxes.any { cx >= it.left - 0.01 && cx <= it.right + 0.01 && cy >= it.top - 0.01 && cy <= it.bottom + 0.01 }
    }

    /** Kareyi izleyiciye verir; aralık dolmadıysa atlanır. Okuma [executor]'da yapılır (bekleyen kare varsa yenisi onun yerine geçer). */
    fun feed(frame: PixelImage) {
        if (locked { disposed }) return
        if (!enabled()) {
            hide()
            return
        }
        val time = clock()
        val stale = locked { shown && time - lastConfirmed > STALE_MS }
        if (stale) {
            note?.invoke("menü: doğrulanmadı, kalktı")
            locked { staleClosed = true }
            hide()
        }
        val first = locked {
            val interval = if (hurry) min(intervalMs, HURRY_MS) else intervalMs
            if (time - lastFeed < interval) return@locked false
            lastFeed = time
            pendingFrame = frame
            true
        }
        if (!first) return
        val starting = locked {
            if (started) return@locked false
            started = true
            true
        }
        if (starting) note?.invoke("menü izleyicisi başladı")
        wake()
    }

    /** Bekleyen kare varsa okuyucuyu çalıştırır (zaten çalışıyorsa o alır). */
    private fun wake() {
        val start = locked {
            if (running || disposed || pendingFrame == null) return@locked false
            running = true
            true
        }
        if (start) executor.execute { drain() }
    }

    private fun drain() {
        while (true) {
            val frame = locked {
                val frame = if (disposed) null else pendingFrame
                pendingFrame = null
                if (frame == null) running = false
                frame
            } ?: return
            step(frame)
        }
    }

    /** Çeviri gelince son kare yeniden işlenir; yeni kare beklenmeden örtü güncellenir. */
    private fun nudge() {
        val go = locked {
            if (disposed || !started) return@locked false
            if (pendingFrame == null) lastFrame?.let { pendingFrame = it }
            true
        }
        if (go) wake()
    }

    /** İzleyiciyi durdurur; bekleyen kare okunmaz. */
    fun dispose() {
        locked {
            disposed = true
            pendingFrame = null
        }
        for (owned in ownedExecutors) owned.shutdown()
    }

    /** Bir kareyi okur ve yükü yayınlar (Windows: Step). Bloklar; [reset] ile aynı anda çalışmaz. */
    fun step(frame: PixelImage) {
        stepLock.lock()
        try {
            val wasStale = locked {
                lastFrame = frame
                hurry = false
                val stale = staleClosed
                staleClosed = false
                stale
            }
            val time = clock()
            if (wasStale) {
                closeMenu()
                hubMemo = null
            }
            val reader = phoneReader() ?: return
            menuStep(frame, reader, time)
        } finally {
            stepLock.unlock()
        }
    }

    /** Motorlar değişince (dil, yazı tanıma, çeviri) hafıza ve örtü sıfırlanır. */
    fun reset() {
        locked {
            phoneReader = null
            menuTranslator = null
            wanted.clear()
            failed.clear()
        }
        stepLock.lock()
        try {
            closeMenu()
            tabNamesRead.clear()
            knownCards.clear()
        } finally {
            stepLock.unlock()
        }
        hide()
    }

    private fun phoneReader(): GtaPhoneReader? {
        locked { phoneReader }?.let { return it }
        val textReader = try {
            reader()
        } catch (e: Exception) {
            note?.invoke("menü okuyucusu kurulamadı: $e")
            null
        }
        if (textReader == null) {
            if (!readerMissingLogged) note?.invoke("menü okuyucusu yok (yazı tanıma kurulamadı)")
            readerMissingLogged = true
            return null
        }
        return locked { phoneReader ?: GtaPhoneReader(textReader).also { phoneReader = it } }
    }

    /** Yükü gönderir (öncekiyle aynıysa göndermez) ve menünün hâlâ ekranda olduğunu doğrular. */
    private fun publish(payload: MenuOverlay, boxes: List<TextBox>) {
        val fresh = locked {
            covered = boxes
            lastConfirmed = clock()
            if (payload == lastSent) return@locked false
            lastSent = payload
            shown = true
            true
        }
        if (fresh) send(payload)
    }

    private fun hide() {
        val wasShown = locked {
            covered = emptyList()
            if (!shown) return@locked false
            shown = false
            lastSent = null
            pictures.clear()
            placed.clear()
            wanted.clear()
            true
        }
        if (wasShown) clear()
    }

    /** Öğenin kare oranındaki yeri; önceki yerinden en çok [JITTER] oynadıysa önceki yer kalır. */
    private fun placedAt(key: String, rect: PixelRect, frame: PixelImage): List<Double> {
        val fraction = rect.fraction(frame.width, frame.height)
        return locked {
            val old = placed[key]
            if (old != null && old.size == fraction.size && old.indices.all { abs(old[it] - fraction[it]) <= JITTER }) return@locked old
            placed[key] = fraction
            fraction
        }
    }

    // Çeviri

    /**
     * Metnin çevirisi: önce hafıza, sonra oyun paketi. Yoksa null (çeviri motoruna [want] ile istenir). Kesik ("..." ya da
     * "…" ile biten) metnin çevirisi de "…" ile biter.
     */
    private fun translation(en: String): String? {
        val (request, cut) = prepare(en)
        if (request.isEmpty()) return ""
        var value = locked { translations[request] }
        if (value == null) {
            val found = pack(en) ?: if (cut) pack(request) else null
            if (!found.isNullOrEmpty()) locked { translations[request] = found }
            value = found
        }
        if (value == null || MenuText.trim(value).isEmpty()) return null
        return if (cut) MenuText.trimEnd(MenuText.trim(value), ".… ") + "…" else MenuText.trim(value)
    }

    /** Ekranda çevirisi eksik metinler; yalnız bunlar çevrilir (menü değişince eski istekler düşer). */
    private fun want(texts: List<String>) {
        locked {
            wanted.clear()
            for (text in texts.map { prepare(it).first }) if (text.isNotEmpty() && text !in wanted) wanted.add(text)
        }
        if (texts.isNotEmpty()) pump()
    }

    /**
     * İstenen metinleri arka planda çevirir; motora `batchSize`'ar verir. Başarısız metin 20 sn yeniden denenmez. Her
     * çeviriden sonra son kare yeniden işlenir.
     */
    private fun pump() {
        val go = locked {
            if (translating) return@locked false
            translating = true
            true
        }
        if (!go) return
        translationExecutor.execute {
            try {
                while (!locked { disposed }) {
                    val engine = locked { menuTranslator } ?: run {
                        val made = try {
                            translator()
                        } catch (e: Exception) {
                            note?.invoke("menü çeviri motoru kurulamadı: $e")
                            null
                        }
                        if (made != null) locked { if (menuTranslator == null) menuTranslator = made }
                        made
                    } ?: break
                    val batch = locked {
                        val time = clock()
                        val batch = ArrayList<String>()
                        for (text in wanted) {
                            if (batch.size >= engine.batchSize) break
                            if (translations.containsKey(text) || text in inFlight) continue
                            val at = failed[text]
                            if (at != null && time - at < 20_000) continue
                            batch.add(text)
                        }
                        inFlight.addAll(batch)
                        batch
                    }
                    if (batch.isEmpty()) break
                    try {
                        val results = engine.translate(batch)
                        locked {
                            for ((i, text) in batch.withIndex()) {
                                if (i < results.size && MenuText.trim(results[i]).isNotEmpty()) translations[text] = MenuText.trim(results[i])
                            }
                            inFlight.removeAll(batch.toSet())
                        }
                        nudge()
                    } catch (e: Exception) {
                        locked {
                            for (text in batch) {
                                failed[text] = clock()
                                inFlight.remove(text)
                            }
                        }
                        note?.invoke("menü çevrilemedi: $e")
                    }
                }
            } finally {
                locked { translating = false }
            }
        }
    }

    /** Karedeki bir parçanın (simge, kart resmi) resim adresi; anahtar başına bir kez üretilir. */
    private fun picture(frame: PixelImage, rect: PixelRect, height: Int, key: String): String? {
        locked { pictures[key] }?.let { return it }
        val png = MenuPng.encode(frame, rect, height) ?: return null
        val url = publishImage?.invoke(png) ?: ("data:image/png;base64," + Base64.getEncoder().encodeToString(png))
        return locked {
            pictures[key] = url
            url
        }
    }

    private val turkish: Boolean
        get() {
            val language = culture().toLanguageTag().lowercase(Locale.ROOT).split('_', '-').firstOrNull() ?: ""
            return language == "tr" || language == "az"
        }

    // Ana liste

    // Türkçe ve Azerice aynı büyük harf kurallarını kullanır. Hazır etiketler yalnız Türkçe içindir.
    private val useTurkishLabels: Boolean get() = culture().language == "tr"

    /** OCR sonucunu sakla, bekleyen çevirileri her yayında yeniden denetle. */
    private fun localizedHub(rows: List<MenuOverlayItem>): List<MenuOverlayItem> {
        if (useTurkishLabels) return rows
        val missing = ArrayList<String>()
        val result = rows.map { row ->
            val title = titleCase(row.text)
            val value = translation(title)
            if (value != null) row.copy(text = MenuText.upper(value, turkish)) else {
                missing.add(title)
                row
            }
        }
        want(missing)
        return result
    }

    /**
     * Sol üstteki ana liste (oyun duraklatılınca açılan ilk menü). Panel gibi görünmüyorsa ya da üçten az satır tanınırsa
     * liste yok sayılır. İkinci değer çevirinin örttüğü yerlerdir.
     */
    private fun hubList(frame: PixelImage, phoneReader: GtaPhoneReader, time: Long): Pair<List<MenuOverlayItem>, List<TextBox>>? {
        val area = GtaMenuVision.area(frame, 0.015, 0.17, 0.27, 0.48)
        if (!looksLikePanel(frame, area)) return null
        val mask = intArrayOf(1, 1) + textMask(frame, area, 32, 24, GtaMenuVision::white)
        hubMemo?.let { memo -> if (time - memo.read < HUB_MEMO_MS && sameMask(memo.mask, mask)) return memo.items to memo.covers }
        val items = ArrayList<MenuOverlayItem>()
        val boxes = ArrayList<TextBox>()
        for (line in phoneReader.readLines(frame, area)) {
            val item = hubItem(frame, area, line, useTurkishLabels) ?: continue
            items.add(item.first)
            boxes.add(item.second)
        }
        if (items.size < 3) {
            hubMemo = null
            return null
        }
        hubMemo = HubMemo(mask, items, boxes, time)
        return items to boxes
    }

    // Menü adımı

    /**
     * Bir karede menüyü bulur ve yayınlar. Üstte sekme çubuğu varsa sekmeler ve (haritadaysa) kartlar; çubuk yoksa imlecin
     * gösterdiği kart ya da ana liste. Menü açılırken iki kare doğrulanır, kapanırken iki kare beklenir.
     */
    private fun menuStep(frame: PixelImage, phoneReader: GtaPhoneReader, time: Long): Boolean {
        val bar = GtaMenuVision.hubBar(frame)
        val onMap = GtaMenuVision.mapStrip(frame)
        val cursorBox = if (onMap || bar == null) GtaMenuVision.cursorCard(frame) else null
        var marker: MenuCard? = null
        if (bar == null && !onMap) {
            // Sekme çubuğu yok: harita dışında bir işaretin kartı ya da ana liste.
            if (cursorBox != null && cursorBox.line != null && !cursorBox.label) marker = card(cursorCard, cursorBox, frame, phoneReader, time)
            if (marker == null || marker.title.isEmpty()) {
                val hub = hubList(frame, phoneReader, time)
                if (hub != null) {
                    menuMisses = 0
                    fixedCard.clear()
                    cursorCard.clear()
                    if (!menuShown) note?.invoke("menü: ana liste, ${hub.first.size} satır")
                    menuShown = true
                    publish(MenuOverlay(emptyList(), emptyList(), localizedHub(hub.first), full = false), hub.second)
                    return true
                }
                menuHits = 0
                if (!menuShown) return false
                menuMisses++
                if (menuMisses < 2) {
                    setHurry()
                    return true
                }
                closeMenu()
                hubMemo = null
                note?.invoke("menü: kalktı")
                hide()
                return false
            }
        }
        menuMisses = 0
        if (!menuShown && marker == null) {
            menuHits++
            if (menuHits < 2) {
                setHurry()
                return true
            }
        }
        val tabs = tabs(frame, phoneReader, bar)
        val cards = ArrayList<Pair<String, MenuCard>>()
        if (onMap) {
            card(fixedCard, GtaMenuVision.fixedCard(frame), frame, phoneReader, time)?.let { cards.add("card" to it) }
            card(cursorCard, cursorBox, frame, phoneReader, time)?.let {
                cards.add("cursor" to withPrompts(it, cursorBox, marker = false, frame, phoneReader, time))
            }
        } else {
            fixedCard.clear()
            if (marker != null) {
                cards.add("cursor" to withPrompts(marker, cursorBox, marker = true, frame, phoneReader, time))
            } else {
                cursorCard.clear()
            }
        }
        if (!menuShown) {
            note?.invoke("menü: ${tabs.size} sekme, ${if (onMap) "harita" else if (marker == null) "harita değil" else "işaret"}, ${cards.size} kart")
        }
        menuShown = true
        val covers = tabs.map { it.rect.textBox(frame.width, frame.height) }.toMutableList()
        // Sekme çubuğu varken menü ekranın çoğunu kaplar; altındaki yazılar altyazı değildir.
        if (bar != null) covers.add(TextBox(0.0, 0.0, 0.75, 0.88))
        for ((_, card) in cards) {
            covers.add(card.rect.textBox(frame.width, frame.height))
            if (card.below > card.rect.bottom) {
                covers.add(PixelRect(card.rect.x, card.rect.bottom, card.rect.w, card.below - card.rect.bottom).textBox(frame.width, frame.height))
            }
        }
        publish(menuPayload(frame, tabs, cards, full = bar != null), covers)
        return true
    }

    private fun setHurry() = locked { hurry = true }

    /**
     * İmleç kartının altındaki düğme ipuçlarını ekler. İpuçları kart değişene dek hatırlanır, belli aralıkla yeniden
     * okunur; yazı tanıma bir sözcüğü az farklı okuduysa eski yazı kalır (örtü titremesin).
     */
    private fun withPrompts(card: MenuCard, box: MenuBox?, marker: Boolean, frame: PixelImage, phoneReader: GtaPhoneReader, time: Long): MenuCard {
        val slot = cursorCard
        if (card.label || (!marker && !GtaMenuCards.hasPrompts(frame, card.rect))) {
            slot.prompts = emptyList()
            slot.promptsOf = ""
            return card
        }
        val owner = card.title.ifEmpty { card.rows.firstOrNull()?.text ?: "" }
        if (slot.promptsOf != owner) {
            slot.prompts = emptyList()
            slot.promptsOf = owner
            slot.promptsAt = NEVER
            slot.promptMisses = 0
        }
        val every = if (slot.prompts.isEmpty() && slot.promptMisses < 6) PROMPTS_RETRY_MS else PROMPTS_EVERY_MS
        if (box != null && time - slot.promptsAt >= every) {
            slot.promptsAt = time
            val read = GtaMenuCards.readPrompts(frame, phoneReader, box)
            if (read.isEmpty()) {
                slot.promptMisses++
                if (slot.promptMisses >= 2) slot.prompts = emptyList()
            } else {
                slot.promptMisses = 0
                val old = slot.prompts
                slot.prompts = read.map { p ->
                    val match = old.firstOrNull { TextMatch.isSimilar(it.text, p.text, 0.8) }
                    if (match != null) MenuPrompt(match.text, p.rect) else p
                }
            }
        }
        // Kartın altındaki boşluk (1080p'de işaret kartında 92, harita kartında 58 piksel) da örtülür.
        val gap = menuRound(frame.height * (if (marker) 92 else 58) / 1080.0)
        val promptsBottom = slot.prompts.maxOfOrNull { it.rect.midY + frame.height * 20 / 1080 } ?: 0
        return card.copy(prompts = slot.prompts, below = max(card.rect.bottom + gap, promptsBottom))
    }

    private fun closeMenu() {
        menuShown = false
        menuHits = 0
        menuMisses = 0
        tabsMemo = null
        fixedCard.clear()
        cursorCard.clear()
    }

    /** Üst sekmeler; çubuğun izi (seçili sekme, sekme sayısı ve yazılar) değişmedikçe yeniden okunmaz. */
    private fun tabs(frame: PixelImage, phoneReader: GtaPhoneReader, bar: MenuBar?): List<MenuTab> {
        if (bar == null) return emptyList()
        val signature = intArrayOf(bar.selected and 0xFF, bar.words.size and 0xFF) +
            textMask(frame, GtaMenuVision.area(frame, 0.28, 0.024, 0.44, 0.0375), 64, 4) { GtaMenuVision.white(it) || GtaMenuVision.tinted(it) }
        tabsMemo?.let { memo -> if (memo.tabs.isNotEmpty() && sameMask(memo.signature, signature)) return memo.tabs }
        val tabs = readTabs(frame, phoneReader, bar)
        tabsMemo = TabsMemo(signature, tabs)
        return tabs
    }

    /**
     * Bir kart yerindeki kart. Kutunun izi aynıysa son okuma (yeni yerine taşınmış olarak) kullanılır; bilinen bir kartın
     * iziyse o kart. İz değiştiyse iki kare aynı kalması beklenir, sonra kart okunur. Kutu bir kare kaybolursa kart kalır.
     */
    private fun card(slot: CardSlot, box: MenuBox?, frame: PixelImage, phoneReader: GtaPhoneReader, time: Long): MenuCard? {
        if (box == null) {
            if (slot.card != null) {
                slot.misses++
                if (slot.misses < 2) {
                    setHurry()
                    return slot.card
                }
            }
            slot.clear()
            return null
        }
        slot.misses = 0
        val mask = cardMask(frame, box)
        val steady = slot.seen?.let { sameMask(it, mask) } ?: false
        slot.seen = mask
        val last = slot.mask
        if (last != null) {
            if (sameMask(last, mask) && (slot.card != null || time - slot.readAt < CARD_EVERY_MS)) return slot.card?.let { at(it, box) }
            if (slot.card != null && !nearMask(last, mask)) slot.card = null
        }
        val known = knownCards.firstOrNull { sameMask(it.mask, mask) }?.card
        if (known != null) {
            slot.card = at(known, box)
            slot.mask = mask
            slot.readAt = time
            return slot.card
        }
        if (!steady) {
            setHurry()
            return slot.card
        }
        if (slot.card != null && time - slot.readAt < CARD_EVERY_MS) return slot.card
        val read = GtaMenuCards.read(frame, phoneReader, box)
        if (read != null || slot.card == null) slot.card = read
        slot.mask = mask
        slot.readAt = time
        if (read != null) {
            note?.invoke("harita kartı: ${if (read.label) "etiket" else "kart"}, ${read.rows.size} satır")
            if (knownCards.size >= 40) knownCards.removeAt(0)
            knownCards.add(KnownCard(mask, read))
        }
        return slot.card
    }

    /** Çubuktaki sekmeler (baştaki ve sondaki omuz düğmesi hariç). Ad bir kez okunur ve yerine göre hatırlanır; renkler her seferinde kareden. */
    private fun readTabs(frame: PixelImage, phoneReader: GtaPhoneReader, bar: MenuBar): List<MenuTab> {
        val tabs = ArrayList<MenuTab>()
        for (i in 1 until bar.words.size - 1) {
            val word = bar.words[i]
            val padX = (word.h * 0.6).toInt()
            val padY = (word.h * 0.45).toInt()
            val box = PixelRect(word.x - padX, word.y - padY, word.w + 2 * padX, word.h + 2 * padY)
            var en = tabNamesRead.firstOrNull { abs(it.first.x - word.x) <= 4 && abs(it.first.w - word.w) <= 5 }?.second
            if (en == null) {
                val read = phoneReader.readLines(frame, box).joinToString(" ") { it.text }
                val name = MenuText.trim(MenuText.spaceWords(read).filter { !SHOULDER_BUTTON.containsMatchIn(it) }.joinToString(" "))
                if (letters(name).length < 2) continue
                tabNamesRead.add(word to name)
                en = name
            }
            val bg = GtaMenuVision.background(frame, box, word)
            // Yazı rengi: önce parlak yazı pikselleri, yoksa tüm yazı pikselleri.
            val ink = ArrayList<Rgb>()
            for (y in word.y until word.bottom) {
                for (x in word.x until word.right) {
                    val p = GtaPhoneVision.px(frame, x, y)
                    if (p.high >= 190 && (GtaMenuVision.white(p) || GtaMenuVision.tinted(p))) ink.add(p)
                }
            }
            if (ink.isEmpty()) {
                for (y in word.y until word.bottom) {
                    for (x in word.x until word.right) {
                        val p = GtaPhoneVision.px(frame, x, y)
                        if (GtaMenuVision.white(p) || GtaMenuVision.tinted(p)) ink.add(p)
                    }
                }
            }
            tabs.add(MenuTab(box, word, bg, if (ink.isEmpty()) Rgb(255, 255, 255) else GtaPhoneVision.median(ink), i == bar.selected, en))
        }
        return tabs
    }

    /** Sekmenin çevirisi: bilinen ad (yazı tanıma bir harf kaçırsa da), değilse paket ya da motor. Adlar çevrilmez. */
    private fun tabTranslation(en: String, missing: MutableList<String>): String? {
        val key = letters(en)
        if (key in TAB_KEEP_NAMES) return null
        if (useTurkishLabels) {
            TAB_NAMES.firstOrNull { it.first == key }?.let { return it.second }
            TAB_NAMES.firstOrNull { it.first.length >= 4 && TextMatch.isSimilar(it.first, key, 0.8) }?.let { return it.second }
        }
        val title = titleCase(en)
        translation(title)?.let { return MenuText.upper(it, turkish) }
        missing.add(title)
        return null
    }

    /** Büyük harfli yazının çevirisi, yine büyük harfle. Tek harf ve araç modeli ("'69 …") olduğu gibi kalır. */
    private fun capsTranslation(en: String, missing: MutableList<String>): String? {
        if (MenuText.letterCount(en) < 2 || MODEL_NAME.containsMatchIn(en)) return en
        val translated = translation(en) ?: translation(titleCase(en))
        if (translated != null) return upper(translated, en)
        missing.add(titleCase(en))
        return null
    }

    /**
     * Çeviriyi büyük harfe çevirir. İngilizcede de geçen sözcükler (adlar) değişmeden büyütülür (Türkçe "İ" olmaz);
     * kesmeden sonraki Türkçe ek kültüre göre büyütülür.
     */
    internal fun upper(translated: String, en: String): String {
        fun core(word: String) = word.filter { MenuText.isLetterOrDigit(it) }

        val names = en.split(' ', '-', '\'', '’').filter { it.isNotEmpty() }.map { MenuText.upperInvariant(core(it)) }.filter { it.length > 1 }.toSet()
        val turkish = turkish
        return translated.split(' ').joinToString(" ") { word ->
            val apostrophe = word.indexOfFirst { it == '\'' || it == '’' }
            val stem = if (apostrophe > 0) word.substring(0, apostrophe) else word
            if (MenuText.upperInvariant(core(stem)) !in names) MenuText.upper(word, turkish)
            else MenuText.upperInvariant(stem) + MenuText.upper(word.substring(stem.length), turkish)
        }
    }

    /** Satırın değerindeki sözcükler çevrilir; sayılar ve birimler yerinde kalır. */
    private fun valueTranslation(value: String, missing: MutableList<String>): String {
        val words = MenuText.spaceWords(value).filter { word -> word.any { MenuText.isLetter(it) } && !MenuText.hasAsciiDigit(word) }
        if (words.isEmpty()) return value
        val text = words.joinToString(" ")
        val at = value.indexOf(text)
        val translated = capsTranslation(if (at < 0) value else text, missing) ?: return value
        return if (at >= 0) value.substring(0, at) + translated + value.substring(at + text.length) else translated
    }

    /** Düğme ipucunun çevirisi: önce bilinen arayüz komutları, sonra paket ya da motor. */
    private fun promptTranslation(en: String, missing: MutableList<String>): String? {
        val known = if (useTurkishLabels) UiPrompts.translate(en) else null
        val translated = known ?: translation(titleCase(en))
        if (translated != null) return upper(MenuText.trim(MenuText.trimEnd(MenuText.trim(translated), "!.")), en)
        missing.add(titleCase(en))
        return null
    }

    /** Sekmelerin ve kartların örtü yükü; çevirisi eksik metinler çeviriye istenir. */
    private fun menuPayload(frame: PixelImage, tabs: List<MenuTab>, cards: List<Pair<String, MenuCard>>, full: Boolean): MenuOverlay {
        val missing = ArrayList<String>()
        val cardItems = ArrayList<MenuOverlayCard>()
        for ((key, card) in cards) cardItem(frame, key, card, missing)?.let { cardItems.add(it) }
        val tabItems = ArrayList<MenuOverlayItem>()
        for (tab in tabs) {
            val text = tabTranslation(tab.en, missing) ?: continue
            tabItems.add(MenuOverlayItem(placedAt("tab:" + tab.en, tab.rect, frame), tab.bg.hex, tab.fg.hex, text, tab.selected,
                NetMath.round(tab.text.h.toDouble() / frame.height, 4)))
        }
        want(missing)
        return MenuOverlay(tabItems, cardItems, null, full)
    }

    /**
     * Kartın örtü yükü: başlık, satırlar (simge ve değerleriyle), kenar rengi, resim ve düğme ipuçları. Başlık ya da uzun
     * bir satır henüz çevrilmediyse kart hiç gösterilmez (yarı İngilizce kart çıkmasın).
     */
    private fun cardItem(frame: PixelImage, key: String, card: MenuCard, missing: MutableList<String>): MenuOverlayCard? {
        var complete = true
        val name = card.title.ifEmpty { card.rows.firstOrNull()?.text ?: "" }
        var title = ""
        if (card.title.isNotEmpty()) {
            val translatedTitle = capsTranslation(card.title, missing)
            if (translatedTitle != null) title = translatedTitle else complete = false
        }
        val rows = ArrayList<MenuOverlayRow>()
        val texts = ArrayList<String>()
        for (row in card.rows) {
            val text: String
            if (row.caps) {
                text = capsTranslation(row.text, missing) ?: row.text
            } else if (row.text.isEmpty()) {
                text = ""
            } else {
                val translated = translation(row.text)
                if (translated != null) {
                    text = translated
                } else {
                    missing.add(row.text)
                    text = row.text
                    // Simgeli kısa satır İngilizce kalabilir; uzun ya da simgesiz satır kartı bekletir.
                    if (row.icon == null || row.text.split(' ').size > 4) complete = false
                }
            }
            if (!row.caps && text.isNotEmpty()) texts.add(text)
            var icon: String? = null
            var iconH: Double? = null
            if (row.icon != null) {
                val pic = picture(frame, row.icon, 48, "icon:" + key + ":" + name + ":" + row.text + ":" + iconState(frame, row.icon))
                if (pic != null) {
                    icon = pic
                    iconH = NetMath.round(row.icon.h.toDouble() / frame.height, 4)
                }
            }
            var value: String? = null
            var valueFg: String? = null
            var valuePic: String? = null
            var valueH: Double? = null
            if (row.value.isNotEmpty()) {
                value = valueTranslation(row.value, missing)
                // Renkli değer okunaklı kalsın diye parlatılır.
                val color = row.valueColor
                if (color != null && color.high - color.low >= 40) valueFg = bright(color).hex
            } else if (row.valueRect != null) {
                val pic = picture(frame, row.valueRect, 48, "value:" + key + ":" + name + ":" + row.text)
                if (pic != null) {
                    valuePic = pic
                    valueH = NetMath.round(row.valueRect.h.toDouble() / frame.height, 4)
                }
            }
            rows.add(MenuOverlayRow(text, if (row.caps) true else null, icon, iconH, value, valueFg, valuePic, valueH))
        }
        if (!complete) return null
        val head = if (card.head.isNotEmpty()) capsTranslation(card.head, missing) ?: card.head else null
        val pic = card.picture?.let { picture(frame, it, 56, "card:" + card.title) }
        val area = if (card.below > card.rect.bottom) {
            placedAt("area:$key:$name", PixelRect(card.rect.x, card.rect.y, card.rect.w, card.below - card.rect.y), frame)
        } else {
            null
        }
        val prompts = ArrayList<MenuOverlayPrompt>()
        for (prompt in card.prompts) {
            val text = promptTranslation(prompt.text, missing) ?: continue
            prompts.add(MenuOverlayPrompt(placedAt("prompt:" + name + ":" + prompt.text, prompt.rect, frame), text))
        }
        return MenuOverlayCard(
            rect = placedAt("$key:$name", card.rect, frame), rows = rows, title = title, titleH = CARD_TITLE_HEIGHT,
            text = texts.joinToString(" "), textH = CARD_TEXT_HEIGHT, bg = card.bg.hex, head = head,
            label = if (card.label) true else null, border = card.border?.hex,
            borderH = card.border?.let { NetMath.round(card.borderHeight.toDouble() / frame.height, 4) }, pic = pic, area = area,
            prompts = prompts.ifEmpty { null },
        )
    }

    companion object {
        /** C#'taki DateTime.MinValue: hiç olmamış an (çıkarmada taşmaz). */
        private const val NEVER = Long.MIN_VALUE / 4

        /** Yeri bu kadar (kare oranı) oynayan öğe yerinde sayılır; yazı tanımanın titremesi örtüyü oynatmasın. */
        const val JITTER = 0.006

        private const val HUB_MEMO_MS = 2000L
        /** Okuyucu bu kadar süre menüyü doğrulamazsa (takıldıysa) örtü kaldırılır. */
        private const val STALE_MS = 2500L
        /** Menü açılıp kapanırken ya da kart değişirken kareler bu aralıkla, beklemeden okunur. */
        private const val HURRY_MS = 90L
        private const val CARD_EVERY_MS = 900L
        private const val PROMPTS_EVERY_MS = 1500L
        /** Kartın ipuçları henüz bulunamadıysa daha sık denenir. */
        private const val PROMPTS_RETRY_MS = 350L

        /** Kart başlığının ve satır yazısının yüksekliği (kare oranı). */
        private const val CARD_TITLE_HEIGHT = 0.0267
        private const val CARD_TEXT_HEIGHT = 0.0244

        /** Ana listenin satırları; okunan yazı bu adlardan biriyle bitmelidir (önündeki simge harfe dönüşebilir). */
        private val HUB_NAMES = listOf(
            "PHOTOSTUDIO" to "Fotoğraf Stüdyosu",
            "SETTINGS" to "Ayarlar",
            "STORE" to "Mağaza",
            "HELP" to "Yardım",
            "GAME" to "Oyun",
            "MAP" to "Harita",
            "ONLINE" to "Çevrimiçi",
            "QUIT" to "Çıkış",
        )

        /** Üst sekmelerin bilinen çevirileri (harfleri bitişik, büyük harfle); sıra benzer ad aramasında önemlidir. */
        private val TAB_NAMES = listOf(
            "JASONLUCIA" to "JASON VE LUCIA",
            "MAP" to "HARİTA",
            "BRIEF" to "ÖZET",
            "PROGRESS" to "İLERLEME",
            "BASICS" to "TEMEL BİLGİLER",
            "INVENTORY" to "ENVANTER",
            "VEHICLES" to "ARAÇLAR",
            "WANTEDHEAT" to "ARANMA VE TAKİP",
            "COMBATMOVEMENT" to "DÖVÜŞ VE HAREKET",
            "MONEY" to "PARA",
            "EXPLORATION" to "KEŞİF",
            "CONTROLSCHEME" to "KONTROL ŞEMASI",
            "CONTROLLER" to "KUMANDA",
            "GAMEPLAY" to "OYNANIŞ",
            "DISPLAY" to "EKRAN",
            "UI" to "ARAYÜZ",
            "CAMERA" to "KAMERA",
            "AUDIO" to "SES",
            "ACCOUNT" to "HESAP",
            "GENERAL" to "GENEL",
            "SETTINGS" to "AYARLAR",
            "GALLERY" to "GALERİ",
            "STATS" to "İSTATİSTİKLER",
            "HELP" to "YARDIM",
            "STORE" to "MAĞAZA",
        )

        /** Ad olan sekmeler çevrilmez, oyundaki hali kalır. */
        private val TAB_KEEP_NAMES = setOf("JASON", "LUCIA")

        /** Yıllı araç modeli ("'69 ", "’87 "): ad olduğu için çevrilmez (.NET'te \d her ondalık rakamı tutar). */
        private val MODEL_NAME = Regex("^['’‘`]\\p{Nd}\\p{Nd} ")

        /** Sekme çubuğunun iki ucundaki omuz düğmesi ("L1", "R1"; "Rl", "LI" gibi okunabilir). */
        private val SHOULDER_BUTTON = Regex("^[LR][1Il|]$", RegexOption.IGNORE_CASE)

        private fun daemon(name: String): ExecutorService = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, name).apply { isDaemon = true }
        }

        /**
         * Çeviriye gidecek metin ve kesik olup olmadığı. Kart yazısı "..." ile kesilmişse son (yarım kalmış) sözcük de
         * atılır, böylece çeviri yarım sözcüğe takılmaz.
         */
        internal fun prepare(en: String): Pair<String, Boolean> {
            var text = MenuText.trim(en)
            if (!text.endsWith("...") && !text.endsWith('…')) return text to false
            text = MenuText.trimEnd(text, ".… ")
            val words = MenuText.spaceWords(text)
            if (words.size >= 3) text = words.dropLast(1).joinToString(" ")
            return MenuText.trimEnd(text, ",;: ") to true
        }

        /** "WANTED HEAT" → "Wanted Heat": büyük harfli menü yazısı paket ve motor için cümle düzenine getirilir. */
        internal fun titleCase(words: String): String =
            MenuText.spaceWords(words).joinToString(" ") { MenuText.upper(it[0]).toString() + MenuText.lowerInvariant(it.substring(1)) }

        private fun letters(text: String): String = MenuText.upperInvariant(text).filter { MenuText.isLetter(it) }

        /**
         * Ana listenin bir satırı: yazı bilinen bir adla bitiyorsa çevirisi, önündeki simge dışarıda kalacak şekilde
         * daraltılmış kutusu ve renkleri. Açık renk zemin seçili satırdır (yazısı koyu).
         */
        private fun hubItem(frame: PixelImage, area: PixelRect, line: PhoneOcrLine, useTurkishLabels: Boolean): Pair<MenuOverlayItem, TextBox>? {
            val text = MenuText.trim(line.text)
            val letters = MenuText.upperInvariant(text.filter { MenuText.isLetter(it) })
            for ((key, turkish) in HUB_NAMES) {
                // Sonu anahtarla bitiyor mu (sıralı karşılaştırma) ve önünde en çok iki fazla harf var mı.
                if (!letters.endsWith(key) || letters.length - key.length > 2) continue
                // Adın ilk harfinin yazıdaki yeri: önündeki fazla harfler (simge) atlanır.
                val skip = letters.length - key.length
                var start = 0
                var seen = 0
                while (start < text.length) {
                    if (MenuText.isLetter(text[start])) {
                        if (seen == skip) break
                        seen++
                    }
                    start++
                }
                val whole = line.rect.moved(area.x, area.y)
                val x = whole.x + menuRound(whole.w.toDouble() * start / max(1, text.length))
                val rect = PixelRect(x, whole.y, max(1, whole.right - x), whole.h)
                val bg = GtaPhoneVision.px(frame, min(frame.width - 1, rect.right + max(4, rect.h / 2)), rect.midY)
                val selected = bg.low >= 140
                val w = frame.width.toDouble()
                val h = frame.height.toDouble()
                val payload = MenuOverlayItem(
                    listOf(NetMath.round(rect.x / w, 4), NetMath.round(rect.y / h, 4), NetMath.round(rect.w / w, 4), NetMath.round(rect.h / h, 4)),
                    bg.hex, if (selected) "#1c1c26" else "#ffffff",
                    if (useTurkishLabels) turkish else text.substring(start), selected, NetMath.round(rect.h / h, 4),
                )
                return payload to rect.textBox(frame.width, frame.height)
            }
            return null
        }

        /**
         * Alanın sağ kenarına yakın dikey bir çizgi çoğunlukla menü panelinin koyu mavimsi ya da gri zemini mi; oyun
         * sahnesindeki rastgele yazılar ana liste sanılmasın.
         */
        private fun looksLikePanel(frame: PixelImage, area: PixelRect): Boolean {
            val x = area.x + area.w * 9 / 10
            var panel = 0
            var total = 0
            val step = max(1, area.h / 40)
            var y = area.y
            while (y < area.bottom) {
                val p = GtaPhoneVision.px(frame, x, y)
                total++
                if ((p.high < 90 && p.b - p.g >= 6 && p.b >= p.r) || (p.low >= 100 && p.high - p.low <= 14)) panel++
                y += step
            }
            return total > 0 && panel * 10 >= total * 8
        }

        /** Kartı kutunun yeni yerine taşır (harita kayınca kart da kayar; yeniden okumaya gerek yok). */
        private fun at(card: MenuCard, box: MenuBox): MenuCard {
            val dx = box.rect.x - card.rect.x
            val dy = box.rect.y - card.rect.y
            if (dx == 0 && dy == 0) return card
            return card.copy(
                rect = card.rect.moved(dx, dy),
                picture = card.picture?.moved(dx, dy),
                below = card.below + dy,
                rows = card.rows.map { it.copy(icon = it.icon?.moved(dx, dy), valueRect = it.valueRect?.moved(dx, dy)) },
            )
        }

        /** Kartın üst çizgisinin altındaki yazı izi (1080p'de 12 piksellik hücreler); başta hücre sayıları. */
        private fun cardMask(frame: PixelImage, box: MenuBox): IntArray {
            val cell = max(6, frame.height * 12 / 1080)
            val top = box.lineHeight + 2
            val area = PixelRect(box.rect.x + cell / 2, box.rect.y + top, box.rect.w - cell, max(cell, box.rect.h - top - 2))
            val cols = max(1, area.w / cell)
            val rows = max(1, menuRound(area.h.toDouble() / cell))
            return intArrayOf(min(255, cols), min(255, rows)) + textMask(frame, area, cols, rows, GtaMenuVision::ink)
        }

        /** İki iz aynı mı: hiçbir hücre çok, en çok iki hücre belirgin farklı değil ve ortalama fark küçük. */
        private fun sameMask(a: IntArray, b: IntArray): Boolean {
            if (a.size != b.size || a.size < 3 || a[0] != b[0] || a[1] != b[1]) return false
            var sum = 0
            var changed = 0
            for (i in 2 until a.size) {
                val d = abs(a[i] - b[i])
                if (d > 110) return false
                if (d > 48) changed++
                sum += d
            }
            return changed <= 2 && sum / (a.size - 2) < 5
        }

        /** İki iz yakın mı (aynı kartın biraz farklı görünüşü); uzaksa eski kart bırakılır. */
        private fun nearMask(a: IntArray, b: IntArray): Boolean {
            if (a.size != b.size || a.size < 3 || a[0] != b[0] || a[1] != b[1]) return false
            var sum = 0
            for (i in 2 until a.size) sum += abs(a[i] - b[i])
            return sum / (a.size - 2) < 7
        }

        /** Alanı `cols` × `rows` hücreye böler; her hücrede yazı pikseli oranı (0–255). */
        private fun textMask(frame: PixelImage, area: PixelRect, cols: Int, rows: Int, ink: (Rgb) -> Boolean): IntArray {
            val mask = IntArray(cols * rows)
            for (row in 0 until rows) {
                for (col in 0 until cols) {
                    val x0 = area.x + col * area.w / cols
                    val x1 = area.x + (col + 1) * area.w / cols
                    val y0 = area.y + row * area.h / rows
                    val y1 = area.y + (row + 1) * area.h / rows
                    var hits = 0
                    var total = 0
                    for (y in y0 until y1) {
                        for (x in x0 until x1) {
                            total++
                            if (ink(GtaPhoneVision.px(frame, x, y))) hits++
                        }
                    }
                    mask[row * cols + col] = (if (total == 0) 0 else hits * 255 / total) and 0xFF
                }
            }
            return mask
        }

        /** Rengi en parlak kanalı 215 olacak şekilde açar (tonu korunur). */
        private fun bright(c: Rgb): Rgb =
            if (c.high < 215 && c.high != 0) Rgb(c.r * 215 / c.high, c.g * 215 / c.high, c.b * 215 / c.high) else c

        /**
         * Simgenin dolu / boş hali (yazı pikseli oranı, 0–10). Aynı satırın simgesi değişince resim yeniden üretilsin diye
         * anahtara katılır.
         */
        private fun iconState(frame: PixelImage, icon: PixelRect): Int {
            var hits = 0
            var total = 0
            var y = icon.y
            while (y < icon.bottom) {
                var x = icon.x
                while (x < icon.right) {
                    total++
                    if (GtaMenuVision.ink(GtaPhoneVision.px(frame, x, y))) hits++
                    x += 2
                }
                y += 2
            }
            return if (total == 0) 0 else hits * 10 / total
        }
    }
}

/**
 * Menü resimlerinin PNG kodlaması (Windows: PhonePng.Encode): bölge kareye kırpılır, `height` boyuna iki doğrusal
 * ölçeklenir; 4 pikselden küçük kalırsa null. Sıkıştırmasız DEFLATE blokları kullanılır (resimler küçüktür).
 */
internal object MenuPng {
    fun encode(frame: PixelImage, rect: PixelRect, height: Int): ByteArray? {
        val x0 = max(0, rect.x)
        val y0 = max(0, rect.y)
        val sourceWidth = min(rect.w, frame.width - x0)
        val sourceHeight = min(rect.h, frame.height - y0)
        if (sourceWidth < 4 || sourceHeight < 4 || height < 1) return null
        val width = max(1, sourceWidth * height / sourceHeight)
        val stride = width * 3 + 1
        val raw = ByteArray(height * stride)
        for (ty in 0 until height) {
            val at = ty * stride
            val sy = ((ty + 0.5) * sourceHeight / height - 0.5).coerceIn(0.0, (sourceHeight - 1).toDouble())
            val top = sy.toInt()
            val y1 = min(top + 1, sourceHeight - 1)
            val fy = sy - top
            for (tx in 0 until width) {
                val sx = ((tx + 0.5) * sourceWidth / width - 0.5).coerceIn(0.0, (sourceWidth - 1).toDouble())
                val left = sx.toInt()
                val x1 = min(left + 1, sourceWidth - 1)
                val fx = sx - left
                for (k in 0 until 3) {
                    val shift = 16 - 8 * k
                    fun p(x: Int, y: Int): Double = ((frame.pixels[(y0 + y) * frame.width + x0 + x] shr shift) and 0xFF).toDouble()
                    val upper = p(left, top) + (p(x1, top) - p(left, top)) * fx
                    val lower = p(left, y1) + (p(x1, y1) - p(left, y1)) * fx
                    raw[at + 1 + tx * 3 + k] = Math.rint(upper + (lower - upper) * fy).coerceIn(0.0, 255.0).toInt().toByte()
                }
            }
        }
        val png = java.io.ByteArrayOutputStream()
        png.write(byteArrayOf(137.toByte(), 80, 78, 71, 13, 10, 26, 10))
        val header = bigEndian(width) + bigEndian(height) + byteArrayOf(8, 2, 0, 0, 0)
        chunk(png, "IHDR", header)
        chunk(png, "IDAT", zlibStored(raw))
        chunk(png, "IEND", ByteArray(0))
        return png.toByteArray()
    }

    internal fun bigEndian(value: Int): ByteArray =
        byteArrayOf((value ushr 24).toByte(), (value ushr 16).toByte(), (value ushr 8).toByte(), value.toByte())

    internal fun chunk(output: java.io.ByteArrayOutputStream, type: String, data: ByteArray) {
        output.write(bigEndian(data.size))
        val body = type.toByteArray(Charsets.US_ASCII) + data
        output.write(body)
        val crc = CRC32()
        crc.update(body)
        output.write(bigEndian(crc.value.toInt()))
    }

    /** zlib akışı, sıkıştırmasız bloklarla. */
    private fun zlibStored(data: ByteArray): ByteArray {
        val out = java.io.ByteArrayOutputStream()
        out.write(0x78)
        out.write(0x01)
        var offset = 0
        do {
            val count = min(65535, data.size - offset)
            val final = if (offset + count >= data.size) 1 else 0
            out.write(final)
            out.write(count and 0xFF)
            out.write((count shr 8) and 0xFF)
            out.write(count.inv() and 0xFF)
            out.write((count.inv() shr 8) and 0xFF)
            out.write(data, offset, count)
            offset += count
        } while (offset < data.size)
        var a = 1
        var b = 0
        for (byte in data) {
            a = (a + (byte.toInt() and 0xFF)) % 65521
            b = (b + a) % 65521
        }
        out.write(bigEndian((b shl 16) or a))
        return out.toByteArray()
    }
}
