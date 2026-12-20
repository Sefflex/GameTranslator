// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs

/**
 * GTA 6 ekranındaki yazılara özel kurallar (Windows: Profiles/Gta6Text.cs, aynı kurallar): navigasyon yönergeleri, telefon
 * kartları, ipucu kutusu. Okuma, satırların listesidir (Windows'taki Reading.Lines).
 */
object Gta6Text {
    // Windows'ta desenler büyük / küçük harfe bakmadan, kültürden bağımsız (IgnoreCase | CultureInvariant) eşleşir: "I" ile
    // "i" aynı harftir, Türkçenin "İ" ve "ı"sı değildir. Aynı karar için metin önce [invariantFolded] ile küçültülür
    // (birebir dönüşüm: yerler değişmez), sonra küçük harfli desenle aranır.
    private val directions = NetRegex.make(
        "^\\s*((make\\s+a\\s+)?u-?turn|(turn|keep|bear|exit)\\s+(left|right)|(in\\s+)?\\d+([.,]\\d+)?\\s*(ft|mi|yd|km|m)\\b)")
    private val directionWords = NetRegex.make("\\b(left|right|then|in|\\d+([.,]\\d+)?\\s*(ft|mi|yd|km|m))\\b")
    private val duration = NetRegex.make("(?<!\\d)\\d{1,2}:\\d{2}(?!\\d)")
    /** "Calling|Incoming call|Call ended|Missed call" (büyük / küçük harf duyarsız, kültürden bağımsız). */
    private val callState = NetRegex.make("\\b(calling|incoming call|call ended|missed call)\\b")

    /**
     * .NET'in `IgnoreCase | CultureInvariant` eşleşmesi gibi küçültür: "I" ile "i" aynı harftir, Türkçenin "İ" ve "ı"sı
     * ise "i" sayılmaz (eşleşmesinler diye harf olmayan bir işarete çevrilir; uzunluk değişmez).
     */
    internal fun invariantFolded(text: String): String {
        val out = CharArray(text.length) { i ->
            val c = text[i]
            if (c == 'İ' || c == 'ı') '�' else NetChar.lower(c)
        }
        return String(out)
    }

    /**
     * Navigasyonun sesli yönergesi ("Turn left", "In 500 ft keep right", "Make a U-turn"): yönerge kalıbıyla başlar ve
     * yön, mesafe, "then" dışında en çok iki harf kalır.
     */
    fun isDirections(line: String): Boolean {
        val match = directions.find(invariantFolded(line)) ?: return false
        val rest = line.substring(match.value.length)
        val folded = invariantFolded(rest)
        val kept = StringBuilder()
        var at = 0
        for (found in directionWords.findAll(folded)) {
            kept.append(rest, at, found.range.first)
            at = found.range.last + 1
        }
        kept.append(rest, at, rest.length)
        return NetText.letterCount(kept.toString()) <= 2
    }

    /** Mesaj kartında küçük harf içermeyen satır (saat, büyük harfli başlık, simge) konuşma değildir. */
    fun isMessageCardNoise(line: String): Boolean {
        val letters = NetText.letters(line)
        return letters.isEmpty() || letters.all { !NetChar.isLower(it) }
    }

    /**
     * Satırın başında simgeden okunmuş tek küçük harf ya da iki karakterlik işaret varsa ("e Jason", "@ Lucia") atılır;
     * ardından büyük harfle başlayan bir sözcük gelmelidir. "$" simge sayılmaz.
     */
    fun withoutLeadingIcon(line: String): String {
        val words = NetText.words(line)
        if (words.size < 2 || !NetChar.isUpper(words[1][0])) return line
        val icon = words[0]
        val single = icon.length == 1 && NetChar.isLower(icon[0])
        val mark = icon.length <= 2 && icon.none(NetChar::isLetterOrDigit) && icon != "$"
        if (!single && !mark) return line
        return words.drop(1).joinToString(" ")
    }

    /**
     * Telefon arama kartı: en çok iki satır; ya kısa bir yazının yanında süre ("Lucia 0:42") ya da arama durumu
     * ("Calling", "Call ended") taşır.
     */
    fun isCallCard(reading: List<TextLine>): Boolean {
        if (reading.size !in 1..2) return false
        val text = reading.joinToString(" ") { it.text }
        return duration.containsMatchIn(text) && NetText.letterCount(text) <= 24 || callState.containsMatchIn(invariantFolded(text))
    }

    /**
     * Mesajı gönderenin adı: 2–30 karakter, noktalamasız, bir ile dört sözcük; her sözcük büyük harfle başlar ("&"
     * olabilir) ve tamamı büyük harf değildir.
     */
    fun isSenderName(paragraph: String): Boolean {
        val text = NetText.trim(paragraph)
        if (text.length !in 2..30 || text.any { ".,!?:;…\"$".indexOf(it) >= 0 }) return false
        val words = NetText.words(text)
        return words.size in 1..4 && words.all { it == "&" || NetChar.isUpper(it[0]) } && NetText.hasLower(text)
    }

    /**
     * Yardım kutusunun asıl metni: üç harften kısa satırlar atılır, satırlar aralarındaki boşluğa göre (ortanca satır
     * yüksekliğinin 1,8 katı) bloklara ayrılır ve en çok sözcüklü blok alınır. Yeterince sözcük yoksa boş okuma döner.
     */
    fun tipBlock(reading: List<TextLine>): List<TextLine> {
        val joined = joinedRows(reading)
        val lines = joined.filter { NetText.letterCount(it.text) >= 3 }
        if (lines.any { it.box == null }) return if (words(lines) >= 4) lines else emptyList()
        val heights = lines.map { it.box!!.bottom - it.box.top }.sorted()
        if (heights.isEmpty()) return emptyList()
        val height = heights[heights.size / 2]
        val blocks = ArrayList<MutableList<TextLine>>()
        for (line in lines.sortedBy { it.box!!.top }) {
            val last = blocks.lastOrNull()
            if (last != null && line.box!!.top - last.maxOf { it.box!!.bottom } <= height * 1.8) {
                last.add(line)
                continue
            }
            blocks.add(mutableListOf(line))
        }
        // C#'taki MaxBy gibi: eşitlikte ilk blok.
        var best: List<TextLine>? = null
        for (block in blocks) if (best == null || words(block) > words(best)) best = block
        if (best == null || words(best) < 4 || best.none { words(listOf(it)) >= 3 }) return emptyList()
        return if (best.size == joined.size) joined else best.toList()
    }

    /**
     * Yazı tanımanın parçaladığı satırları birleştirir: dikey ortası aynı satır yüksekliği içinde kalan parçalar soldan
     * sağa tek satır olur.
     */
    internal fun joinedRows(reading: List<TextLine>): List<TextLine> {
        if (reading.size < 2 || reading.any { it.box == null }) return reading
        val rows = ArrayList<MutableList<TextLine>>()
        for (line in reading.sortedBy { it.box!!.top }) {
            val box = line.box!!
            val middle = (box.top + box.bottom) / 2
            val row = rows.firstOrNull { r ->
                val first = r[0].box!!
                abs((first.top + first.bottom) / 2 - middle) < (first.bottom - first.top) / 2
            }
            if (row == null) rows.add(mutableListOf(line)) else row.add(line)
        }
        if (rows.size == reading.size) return reading
        return rows.map { row ->
            val parts = row.sortedBy { it.box!!.left }
            val box = parts.drop(1).fold(parts[0].box!!) { a, b ->
                val other = b.box!!
                TextBox(minOf(a.left, other.left), minOf(a.top, other.top), maxOf(a.right, other.right), maxOf(a.bottom, other.bottom))
            }
            TextLine(parts.joinToString(" ") { NetText.trim(it.text) }, box)
        }
    }

    /** En az iki harfli sözcüklerin sayısı. */
    private fun words(lines: List<TextLine>): Int =
        lines.sumOf { line -> NetText.words(line.text).count { NetText.letterCount(it) >= 2 } }
}
