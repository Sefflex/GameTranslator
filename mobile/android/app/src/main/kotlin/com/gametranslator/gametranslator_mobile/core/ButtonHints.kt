// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * Tuş çubuğundaki bir komutun Türkçesi ve ekrandaki yeri (0–1; Windows: ButtonHint). [above]: aynı satırdaki birden çok
 * komuttan biri. [english]: sözlükte olmayan seçenek yazısı, olduğu gibi (çevirisi uygulamada yapılır).
 */
data class ButtonHint(val text: String, val box: TextBox, val above: Boolean = false, val english: String? = null)

/**
 * Ekranın sağ altındaki tuş çubuğu ("SET DESTINATION ✕  BACK ○"; Windows: ButtonHints.cs, aynı kurallar): büyük harfli
 * komutlar [UiPrompts] sözlüğünden Türkçeleştirilip yerlerinde gösterilir.
 */
object ButtonHints {
    /** Tuş çubuğunun okunduğu bölge: ekranın sağ alt köşesi (karenin kenarlarına oranla). */
    val area = TextBox(0.66, 0.45, 1.0, 1.0)

    private val capitalWords = NetRegex.make("[A-Z][A-Z0-9]*(?:\\s+[A-Z][A-Z0-9]*)*")
    private val nonSpace = NetRegex.make("\\S+")

    /**
     * [area] okumasındaki komutlar, yukarıdan aşağı. Yalnız bölgenin sağ kısmındaki (0,7'den sağa uzanan) ve harflerinin
     * en az %80'i büyük olan satırlara bakılır. Sözlükte olmayan seçenek yazıları yalnız içlerinden biri soru soruyorsa
     * ("?") eklenir. Okumanın kutuları [area]ya göredir; ipuçlarının kutuları karenin tamamına göre döner.
     */
    fun find(reading: List<TextLine>): List<ButtonHint> {
        val hints = ArrayList<ButtonHint>()
        val choices = ArrayList<ButtonHint>()
        val width = area.right - area.left
        val height = area.bottom - area.top
        for (line in reading) {
            val box = line.box ?: continue
            if (box.right < 0.7) continue
            val text = line.text
            val letters = NetText.letters(text)
            if (letters.isEmpty() || letters.count(NetChar::isUpper) * 10 < letters.size * 8) continue
            val found = commands(text)
            if (found.size <= 1) {
                val placed = TextBox(area.left + box.left * width, area.top + box.top * height,
                    area.left + box.right * width, area.top + box.bottom * height)
                val command = command(text)
                if (command != null) {
                    hints.add(ButtonHint(NetText.upper(command, turkish = true), placed))
                    continue
                }
                choiceText(text)?.let { choices.add(ButtonHint(it, placed, english = it)) }
                continue
            }
            // Aynı satırda birden çok komut: her biri satırdaki yerinden başlar.
            for ((turkish, start) in found) {
                val at = start.toDouble() / max(1, text.length)
                val left = box.left + (box.right - box.left) * at
                hints.add(ButtonHint(NetText.upper(turkish, turkish = true),
                    TextBox(area.left + left * width, area.top + box.top * height, area.left + box.right * width, area.top + box.bottom * height),
                    above = true))
            }
        }
        if (choices.any { it.english!!.contains('?') }) hints.addAll(choices)
        return hints.sortedBy { it.box.top }
    }

    /**
     * Seçenek yazısı: sondaki ve baştaki tek harfli parçalar (simgeden okunmuş) atılır; sondaki "?" kalır, baştaki rakam
     * kalır. Üç harfli bir sözcük kalmazsa null.
     */
    internal fun choiceText(text: String): String? {
        val words = NetText.words(text).toMutableList()
        while (words.isNotEmpty() && NetText.letterCount(words.last()) <= 1 && !words.last().contains('?')) words.removeAt(words.size - 1)
        while (words.isNotEmpty() && NetText.letterCount(words.first()) <= 1 && !NetChar.isDigit(words.first()[0])) words.removeAt(0)
        val choice = words.joinToString(" ")
        return if (choice.split(' ').any { NetText.letterCount(it) >= 3 }) choice else null
    }

    /**
     * Satırdaki ilk tanınan komutun Türkçesi. Büyük harfli sözcük öbeği olduğu gibi, sonundaki tek harf (simgeden
     * okunmuş) atılarak ya da son karakteri kırpılarak sözlükte aranır.
     */
    fun command(text: String): String? {
        for (match in capitalWords.findAll(text)) {
            val words = NetText.trim(match.value)
            UiPrompts.lookup(words)?.let { return it }
            val space = words.lastIndexOf(' ')
            if (space > 0 && words.length - space - 1 <= 1) UiPrompts.lookup(words.substring(0, space))?.let { return it }
            if (words.length > 3) UiPrompts.lookup(words.substring(0, words.length - 1))?.let { return it }
        }
        return null
    }

    /**
     * Satırdaki bütün komutlar ve başladıkları karakter (UTF-16 sırası, C#'taki gibi): büyük harfli sözcükler soldan
     * sağa, en uzun (en çok üç sözcük) eşleşme önce denenerek sözlükte aranır.
     */
    fun commands(text: String): List<Pair<String, Int>> {
        val words = ArrayList<Pair<String, Int>>()
        for (match in capitalWords.findAll(text)) {
            for (word in nonSpace.findAll(match.value)) words.add(word.value to match.range.first + word.range.first)
        }
        val found = ArrayList<Pair<String, Int>>()
        var i = 0
        while (i < words.size) {
            var matched = false
            var count = min(3, words.size - i)
            while (count >= 1 && !matched) {
                val turkish = UiPrompts.lookup(words.subList(i, i + count).joinToString(" ") { it.first })
                if (turkish != null) {
                    found.add(turkish to words[i].second)
                    i += count
                    matched = true
                }
                count--
            }
            if (!matched) i++
        }
        return found
    }

    /** İki çubuk aynı mı: aynı komutlar, yerleri %2'den az oynamış. */
    fun same(a: List<ButtonHint>, b: List<ButtonHint>): Boolean =
        a.size == b.size && a.zip(b).all { (first, second) ->
            first.text == second.text && abs(first.box.top - second.box.top) < 0.02 && abs(first.box.left - second.box.left) < 0.02
        }
}
