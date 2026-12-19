// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile

import com.gametranslator.gametranslator_mobile.core.ButtonHint
import com.gametranslator.gametranslator_mobile.core.ButtonHints
import com.gametranslator.gametranslator_mobile.core.TextBox
import com.gametranslator.gametranslator_mobile.core.TextLine
import java.util.Locale

/**
 * Motorun GTA 6 kararları (iOS GTNative Engine.swift ve Windows AppController ile aynı kurallar); Android'e bağlı
 * olmadıkları için ayrı durur ve birim testinde denenir.
 */
object Gta6Rules {
    /** GTA VI paketleri: "gta-6" (Türkçe) ve dillerin kendi paketleri ("gta-6-ar"). */
    fun isGta6Pack(id: String?): Boolean = id != null && (id == "gta-6" || id.startsWith("gta-6-"))

    fun isGta6Name(name: String?): Boolean {
        val lower = (name ?: "").lowercase(Locale.ROOT)
        return lower.contains("grand theft auto vi") || lower.contains("gta vi") || lower.contains("gta 6")
    }

    /** Oynanan oyun GTA VI mı: PS5'in bildirdiği oyun, PS5'e göre seçilen paket ya da son paket eşleşmesi. */
    fun isGta6(runningGame: String?, detectedPack: String?, lastPackId: String?): Boolean =
        isGta6Name(runningGame) || isGta6Pack(detectedPack) || isGta6Pack(lastPackId)

    /** GTA menüsü aranır mı: oynanan oyun bilinmiyor ya da bir GTA oyunu. */
    fun menuAllowed(runningGame: String?): Boolean {
        val name = runningGame ?: ""
        return name.isEmpty() || name.contains("Grand Theft Auto", ignoreCase = true) || name.contains("GTA", ignoreCase = true)
    }

    // --- Tuş ipuçları ---

    private val turkish = Locale("tr", "TR")

    /** Cevap seçeneği oyunda büyük harfle yazılı; paket ve motor için cümle biçimine çevrilir ("GET IN" → "Get in"). */
    fun choiceSentence(english: String): String =
        if (english.length <= 1) english else english.take(1) + english.drop(1).lowercase(Locale.ROOT)

    /** Seçeneğin çevirisi oyundaki gibi büyük harfle (Türkçe kuralıyla: "i" → "İ"). */
    fun choiceShown(translation: String): String = translation.uppercase(turkish)

    // --- Telefon ---

    /** Telefonda görülen yazının karşılaştırma anahtarı: küçük harf, yalnız harf ve rakam. */
    fun phoneKey(text: String): String = text.lowercase(Locale.ROOT).filter { it.isLetterOrDigit() }

    /** Satır konuşmacı etiketiyle mi başlıyor ("Lucia: …"): telefonun önüne düşse de altyazıdır. */
    fun hasSpeakerLabel(text: String): Boolean {
        val line = text.trimStart()
        val colon = line.indexOf(": ")
        if (colon < 0 || line.isEmpty() || !line[0].isUpperCase()) return false
        val label = line.substring(0, colon)
        if (label.length !in 2..30) return false
        return label.split(' ').filter { it != "&" }.size <= 3 && label.all { it.isLetter() || it in " -.'’&" }
    }

    /**
     * Altyazı okumasından telefonun içine düşen ve son 30 sn'de telefonda görülen satırlar çıkarılır (Windows:
     * WithoutPhoneCandidate, IsPhoneText). Konuşmacı adlı satır altyazıdır; satır telefonun kenarından biraz taşabilir.
     * [texts]: telefonda görülen yazıların anahtarı → görüldüğü an (sn); [now] aynı saatle.
     */
    fun withoutPhone(lines: List<TextLine>, area: TextBox?, texts: Map<String, Double>, now: Double): List<TextLine> {
        if (lines.isEmpty() || (area == null && texts.isEmpty())) return lines
        return lines.filter { line ->
            val key = phoneKey(line.text)
            if (key.length >= 8 && texts.any { (seen, at) -> now - at < 30 && (seen.contains(key) || key.contains(seen)) }) return@filter false
            val c = area
            val box = line.box
            if (c == null || box == null || hasSpeakerLabel(line.text)) return@filter true
            val slack = (c.right - c.left) * 0.12
            val cx = (box.left + box.right) / 2
            val cy = (box.top + box.bottom) / 2
            !(cx >= c.left && cx <= c.right && cy >= c.top && cy <= c.bottom && box.left >= c.left - slack && box.right <= c.right + slack)
        }
    }

    /** Kutuyu her yandan [margin] kadar büyütür (karenin içinde kalır). */
    fun grown(box: TextBox, margin: Double): TextBox =
        TextBox(maxOf(0.0, box.left - margin), maxOf(0.0, box.top - margin), minOf(1.0, box.right + margin), minOf(1.0, box.bottom + margin))
}

/**
 * Tuş ipuçlarının TV'ye ne zaman gideceği (iOS Engine.offerHints ile aynı): ipuçları iki okumada üst üste bulunamazsa
 * kalkar (tek kötü okuma onları silmesin); aynı liste yeniden gönderilmez; kısalan liste ancak iki okuma aynı gelirse
 * gösterilir. Tek iş parçacığından kullanılır.
 */
class HintGate {
    var shown: List<ButtonHint> = emptyList()
        private set
    private var pending: List<ButtonHint>? = null
    private var misses = 0

    /** Yeni okumanın ipuçları; gönderilecek liste (boş: kaldır) ya da gönderilecek bir şey yoksa null. */
    fun offer(hints: List<ButtonHint>): List<ButtonHint>? {
        if (hints.isEmpty()) {
            pending = null
            misses++
            return if (shown.isNotEmpty() && misses >= 2) published(emptyList()) else null
        }
        misses = 0
        if (ButtonHints.same(hints, shown)) return null
        if (hints.size < shown.size && pending?.let { !ButtonHints.same(hints, it) } != false) {
            pending = hints
            return null
        }
        return published(hints)
    }

    /** Liste gönderildi (ya da dışarıdan kaldırıldı). */
    fun published(hints: List<ButtonHint>): List<ButtonHint> {
        shown = hints
        pending = null
        return hints
    }

    fun reset() {
        shown = emptyList()
        pending = null
        misses = 0
    }
}
