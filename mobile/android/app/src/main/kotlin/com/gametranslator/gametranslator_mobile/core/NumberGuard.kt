// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.util.Locale

/**
 * Çeviride sayıların (fiyat, uzaklık, saat, yüzde) değerini korur (Mac/iPhone: core NumberGuard.swift, Windows:
 * NumberGuard.cs ile aynı kurallar). Önce normal çeviri yapılır; motorlar sayıları çoğunlukla doğru yerelleştirir
 * ("$1,250" → "1.250 dolar"). İngilizcedeki bir değer çeviride kaybolmuş ya da değişmişse (Google, 2026-11-22:
 * "124 ft" → "120 metre") bir kez daha, sayılar yer tutucuyla korunarak çevrilir; o da tutmazsa kaybolan sayılar sona
 * parantezle eklenir. Baştan korumak dilbilgisini bozduğu için yalnız gerektiğinde yapılır.
 */
object NumberGuard {
    data class Protected(val text: String, val tokens: List<String>)

    private val tokenPattern = Regex(
        """\b\d{1,2}:\d{2}\b|[$€£]\d[\d,]*(?:\.\d+)?[KMB]?\b|%\d+(?:\.\d+)?|\b\d[\d,]*(?:\.\d+)?(?:%|(?:\s?(?:ft|mi|km|m|mph|km/h|kg|lbs?|yd|in)\b))?""")
    private val literalPattern = Regex("""\d{1,2}[:.]\d{2}(?!\d)|\d+(?:[.,]\d+)*""")
    private val placeholderPattern = Regex("""⟦\s*(\d+)\s*⟧""")

    fun tokens(english: String): List<String> = tokenPattern.findAll(english).map { it.value }.toList()

    /** İngilizcedeki sayılardan çeviride aynı değerle bulunmayanlar (yerelleştirilmiş yazım kabul edilir). */
    fun missing(translated: String, english: String): List<String> {
        val available = literalPattern.findAll(translated).map { candidates(it.value) }.toMutableList()
        val lost = mutableListOf<String>()
        for (token in tokens(english)) {
            if (isSmallBareNumber(token)) continue
            val wanted = values(token)
            val index = available.indexOfFirst { it.any(wanted::contains) }
            if (index >= 0) available.removeAt(index) else lost += token
        }
        return lost
    }

    fun protect(english: String): Protected {
        val tokens = mutableListOf<String>()
        val text = tokenPattern.replace(english) { tokens += it.value; "⟦${tokens.size - 1}⟧" }
        return Protected(text, tokens)
    }

    /** Yer tutucuları İngilizce parçalarla değiştirir; biri bile eksikse null. */
    fun restore(translated: String, protected: Protected): String? {
        val indices = placeholderPattern.findAll(translated).map { it.groupValues[1].toInt() }.toSet()
        if (indices != protected.tokens.indices.toSet()) return null
        return placeholderPattern.replace(translated) { protected.tokens[it.groupValues[1].toInt()] }
    }

    /** Çeviriyi yapar ve sayıları denetler; motor çeviremezse null. */
    fun translate(english: String, engine: (String) -> String?): String? {
        val first = engine(english) ?: return null
        val lost = missing(first, english)
        if (lost.isEmpty()) return first
        val protected = protect(english)
        val restored = engine(protected.text)?.let { restore(it, protected) }
        if (restored != null && missing(restored, english).isEmpty()) return restored
        return first + " (" + lost.joinToString(", ") + ")"
    }

    /** 0–12 arası birimsiz sayı: Türkçede çoğu zaman yazıyla çevrilir ("3 guys" → "üç adam"); denetlenmez. */
    private fun isSmallBareNumber(token: String) = token.all(Char::isDigit) && (token.toIntOrNull() ?: 99) <= 12

    private fun values(token: String): Set<String> {
        val colon = token.indexOf(':')
        if (colon > 0) {
            val hour = token.substring(0, colon).toIntOrNull()
            if (hour != null) {
                val minutes = token.substring(colon + 1)
                return setOf("$hour:$minutes", "${hour + 12}:$minutes")
            }
        }
        val digits = token.filter { it.isDigit() || it == '.' || it == ',' }.replace(",", "")
        return digits.toDoubleOrNull()?.let { setOf(key(it)) } ?: emptySet()
    }

    private fun candidates(literal: String): Set<String> {
        val out = mutableSetOf<String>()
        val sep = literal.indexOfFirst { it == ':' || it == '.' }
        if (literal.length <= 5 && sep > 0 && literal.length - sep - 1 == 2) {
            val hour = literal.substring(0, sep).toIntOrNull()
            if (hour != null && hour < 24) out += "$hour:${literal.substring(sep + 1)}"
        }
        literal.replace(".", "").replace(',', '.').toDoubleOrNull()?.let { out += key(it) }
        literal.replace(",", "").toDoubleOrNull()?.let { out += key(it) }
        return out
    }

    private fun key(value: Double) = String.format(Locale.ROOT, "%.6g", value).let { java.math.BigDecimal(it).stripTrailingZeros().toPlainString() }
}

/** Çeviri motorunu sarar: sayıların değeri çeviride değiştiyse bir kez daha korunarak çevirir. */
class NumberGuardTranslator(private val inner: TextTranslator) : TextTranslator {
    override fun translate(text: String): String? = NumberGuard.translate(text) { inner.translate(it) }
}
