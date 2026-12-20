// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs

/**
 * Altyazı bölgesine düşen sahne yazıları (tabela, plaka, dükkân adı; Windows: SceneText.cs, aynı kurallar): ortadan uzak,
 * büyük harfli, kısa ve cümle gibi bitmeyen yazılar puan toplar; eşiği geçen satır altyazı sayılmaz.
 */
object SceneText {
    /** Sahne yazısı sayılmak için gereken en az puan. */
    const val THRESHOLD = 3

    /** Plaka: "ABC 123", "12-XYZ". */
    private val plate = NetRegex.make("^(?:[A-Z]{1,4}[ -]?\\d{2,4}[A-Z]?|\\d{1,4}[ -]?[A-Z]{2,4})$")

    /** Konuşmacı etiketiyle başlayan satır ("Lucia: ...") her zaman altyazıdır. */
    private val speakerLabel = NetRegex.make("^\\s*[A-Z][\\w&.' -]{0,29}:\\s")

    /**
     * Sahne yazısı puanı: yatay ortası ekran ortasından %12'den uzaksa +2, tamamı büyük harf ve en çok üç sözcükse +2,
     * plakaysa +2, en çok iki sözcük ve cümle gibi bitmiyorsa +1.
     */
    fun score(text: String, centerX: Double?): Int {
        val trimmed = NetText.trim(text)
        val words = NetText.words(trimmed)
        val letters = NetText.letters(trimmed)
        var score = 0
        if (centerX != null && abs(centerX - 0.5) > 0.12) score += 2
        if (letters.size >= 2 && letters.all(NetChar::isUpper) && words.size <= 3) score += 2
        if (plate.containsMatchIn(trimmed)) score += 2
        if (words.size <= 2 && !SubtitleStabilizer.endsSentence(trimmed)) score += 1
        return score
    }

    /** Satır sahne yazısı mı; konuşmacı etiketli ya da beş ve daha çok sözcüklü küçük harfli satır asla değildir. */
    fun isScene(text: String, centerX: Double?): Boolean {
        val trimmed = NetText.trim(text)
        if (speakerLabel.containsMatchIn(trimmed)) return false
        if (NetText.words(trimmed).size >= 5 && NetText.hasLower(trimmed)) return false
        return score(trimmed, centerX) >= THRESHOLD
    }

    /** Okumadan sahne yazılarını atar; satırın yatay ortası [area] içindeki yerinden hesaplanır. */
    fun without(reading: List<TextLine>, area: TextBox): List<TextLine> {
        val kept = reading.filter { line ->
            val centerX = line.box?.let { box ->
                val width = area.right - area.left
                (area.left + box.left * width + area.left + box.right * width) / 2
            }
            !isScene(line.text, centerX)
        }
        return if (kept.size == reading.size) reading else kept
    }
}
