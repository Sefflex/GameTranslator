// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

/**
 * Okumanın (satır listesi) konuşmacı satırı ve başlık kuralları (Windows: Reading.WithSpeakerLine / WithoutHeadings, aynı
 * kurallar; Swift: Reading.withSpeakerLine / withoutHeadings).
 */
object ReadingLines {
    /**
     * Bazı oyunlar konuşmacı adını sözün üstünde ayrı bir satırda, büyük harflerle ve iki noktasız gösterir ("MARKOS" /
     * "We have no option but to try!"). Ad ilk söz satırının başına "MARKOS: …" olarak taşınır; böylece adı satır içinde
     * gösteren oyunlarla aynı biçim olur (ad cümlenin öznesi sanılmaz, bölünen cümleler birleşir).
     */
    fun withSpeakerLine(lines: List<TextLine>): List<TextLine> {
        if (lines.size < 2 || isHeading(lines[1].text)) return lines
        // Ad büyük harfle ("MARKOS") ya da baş harfi büyük tek sözcükle ("Sojiro", "Manager") yazılır. İkincisi yalnız ad
        // kutusu sözün sol üstündeyse sayılır (ortalı "Yeah / I know." iki satırlık altyazıdır) ve alttaki satır yeni bir
        // cümle başlatmalı ("Sojiro / will be taking care of me." sarılmış tek cümledir).
        if (!isSpeakerLine(lines[0].text) &&
            !(isTitleName(lines[0].text) && startsSentence(lines[1].text) && nameBoxAbove(lines[0], lines[1]))) return lines
        val name = NetText.trimEnd(NetText.trim(lines[0].text), ".")
        val first = lines[1]
        val a = lines[0].box
        val b = first.box
        val box = if (a != null && b != null) {
            TextBox(minOf(a.left, b.left), minOf(a.top, b.top), maxOf(a.right, b.right), maxOf(a.bottom, b.bottom))
        } else {
            b ?: a
        }
        return listOf(TextLine("${NetText.trim(name)}: ${NetText.trim(first.text)}", box)) + lines.drop(2)
    }

    /**
     * Başlık, menü ya da ekran yazısı gibi duran satırlardan oluşan okuma boş sayılır ("Engraving Challenges", "SORT BY:
     * CATEGORY", "LEVEL 2", tek başına konuşmacı adı). Konuşma içeren okumaya dokunulmaz.
     */
    fun withoutHeadings(lines: List<TextLine>): List<TextLine> =
        if (lines.isNotEmpty() && lines.all { isHeading(it.text) }) emptyList() else lines

    /** Konuşmada tek başına satır olabilen sözcükler; ad sayılmaz. */
    private val interjections = setOf(
        "yeah", "yes", "no", "okay", "ok", "wait", "hey", "look", "listen", "well", "sorry", "thanks", "please", "hello",
        "right", "fine", "sure", "come", "run", "stop", "go", "now", "then", "hmm", "huh", "oh", "ah", "uh", "um", "what",
        "why", "how", "who", "where", "really", "maybe", "never", "help", "quiet", "enough", "again", "here", "there",
    )

    private val smallWords = setOf("a", "an", "the", "of", "and", "or", "to", "in", "on", "for", "by", "at", "with", "&")

    /** Baş harfi büyük, gerisi küçük bir iki sözcük: "Sojiro", "Manager", "Tifa's Dad". Sonda okunan nokta ("Barret.") sayılmaz. */
    internal fun isTitleName(text: String): Boolean {
        val name = NetText.trimEnd(NetText.trim(text), ".")
        val words = NetText.words(name)
        if ((words.size != 1 && words.size != 2) || name.length !in 3..20 || NetText.lower(words[0]) in interjections) return false
        return words.all { word ->
            word.length >= 2 && NetChar.isUpper(word[0]) && word.drop(1).all { NetChar.isLower(it) || it == '-' || it == '\'' || it == '’' }
        }
    }

    /** Ad kutusu sözün sol üstünde mi: sol kenarı sözünkinden sağda değil, ortası belirgin biçimde solda. */
    private fun nameBoxAbove(name: TextLine, speech: TextLine): Boolean {
        val a = name.box ?: return false
        val b = speech.box ?: return false
        return a.left <= b.left + 0.02 && (a.left + a.right) / 2 < (b.left + b.right) / 2 - 0.05
    }

    /** Satır yeni bir cümle başlatıyor mu: ilk harfi büyük (önündeki "..." ya da tırnak sayılmaz). */
    private fun startsSentence(text: String): Boolean {
        val first = text.firstOrNull(NetChar::isLetterOrDigit) ?: return false
        return NetChar.isUpper(first) || NetChar.isDigit(first)
    }

    /** En çok üç sözcüklü, tümü büyük harf, noktalamasız satır: konuşmacı adı ("MARKOS", "YOUNG ALEXIOS"). */
    internal fun isSpeakerLine(text: String): Boolean {
        val trimmed = NetText.trim(text)
        val letters = NetText.letters(trimmed)
        return letters.size >= 2 && letters.all(NetChar::isUpper) && NetText.whitespaceWords(trimmed).size <= 3 &&
            trimmed.all { NetChar.isLetter(it) || it == ' ' || it == '-' || it == '.' || it == '\'' || it == '’' }
    }

    /**
     * Cümle gibi bitmeyen, virgülsüz, en çok beş sözcüklü ve ya tümü büyük harf ya da her sözcüğü büyük harfle başlayan
     * satır ("Gear Visual Customization", "ACHAIA"). "Thank you" ya da "Hold the gate" başlık değildir.
     */
    internal fun isHeading(text: String): Boolean {
        val trimmed = NetText.trim(text)
        if (trimmed.isEmpty()) return true
        if (SubtitleStabilizer.endsSentence(trimmed) || trimmed.contains(',') || trimmed.endsWith("--")) return false
        val words = NetText.whitespaceWords(trimmed).filter { word -> word.any(NetChar::isLetter) }
        if (words.isEmpty() || words.size > 5) return words.isEmpty()
        val letters = NetText.letters(trimmed)
        if (letters.all(NetChar::isUpper)) return true
        // Mesafe ve sayaç göstergeleri ("19m", "12 m", "x3"): rakam ve en çok iki harf.
        if (letters.size <= 2 && trimmed.any(NetChar::isDigit)) return true
        if (words.size < 2) return false
        return words.all { word -> NetText.lower(word) in smallWords || NetChar.isUpper(word.first(NetChar::isLetter)) }
    }
}
