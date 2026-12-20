// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * Konuşmacı adının oyundaki rengi (GTA 6'da her konuşmacının kendi rengi var; Windows: SpeakerColor, aynı kurallar): TV,
 * OBS ve ikinci ekran adı aynı renkte yazar ([SubtitleServer.sendSpeakerColors], [EventFrames.speakers]).
 */
object SpeakerColor {
    /**
     * Satırın "Ad:" kısmındaki harf piksellerinin ortanca rengi ("rgb(r, g, b)"). Harf pikseli: parlak ve yanında koyu
     * kenarı olan piksel. Ad kısmının yeri harf sayısına göre tahmin edilir. Ad yoksa, yeterince harf pikseli
     * bulunmazsa ya da renk griye yakınsa (beyaz ad) null.
     * @param line Satırın karedeki yeri (kareye oranla).
     */
    fun measure(frame: PixelImage, line: TextBox, text: String): String? {
        // C#'taki IndexOf(':') ve Length: UTF-16 sırası.
        val colon = text.indexOf(':')
        if (colon < 2) return null
        val share = (colon + 0.5) / max(1, text.length)
        val left = line.left
        val right = line.left + (line.right - line.left) * share
        val x0 = (left * frame.width).toInt()
        val x1 = (right * frame.width).toInt()
        val y0 = (line.top * frame.height).toInt()
        val y1 = (line.bottom * frame.height).toInt()
        if (x1 - x0 < 6 || y1 - y0 < 4) return null
        val reds = ArrayList<Int>()
        val greens = ArrayList<Int>()
        val blues = ArrayList<Int>()
        var total = 0
        for (y in y0 until y1) {
            // Her ikinci sütun yeter.
            var x = x0
            while (x < x1) {
                if (x >= 0 && y >= 0 && x < frame.width && y < frame.height) {
                    total++
                    val r = frame.red(x, y)
                    val g = frame.green(x, y)
                    val b = frame.blue(x, y)
                    if (max(r, max(g, b)) >= 120 && insideStroke(frame, x, y)) {
                        reds.add(r)
                        greens.add(g)
                        blues.add(b)
                    }
                }
                x += 2
            }
        }
        // Harf pikseli bakılanların %3'ünden azsa ölçüm güvenilmez.
        if (total == 0 || reds.size * 100 < total * 3) return null
        reds.sort()
        greens.sort()
        blues.sort()
        val middle = reds.size / 2
        val red = reds[middle]
        val green = greens[middle]
        val blue = blues[middle]
        if (max(red, max(green, blue)) - min(red, min(green, blue)) < 28) return null
        return "rgb($red, $green, $blue)"
    }

    /** Piksel harfin içinde mi: iki yanında (soldan ve sağdan ya da üstten ve alttan) dört piksel içinde koyu kenar var. */
    private fun insideStroke(frame: PixelImage, x: Int, y: Int): Boolean =
        (dark(frame, x, y, -1, 0) && dark(frame, x, y, 1, 0)) || (dark(frame, x, y, 0, -1) && dark(frame, x, y, 0, 1))

    private fun dark(frame: PixelImage, x: Int, y: Int, dx: Int, dy: Int): Boolean {
        for (step in 1..4) {
            val px = x + dx * step
            val py = y + dy * step
            if (px < 0 || py < 0 || px >= frame.width || py >= frame.height) return false
            if (max(frame.red(px, py), max(frame.green(px, py), frame.blue(px, py))) < 80) return true
        }
        return false
    }

    /**
     * İki ölçüm aynı renk mi (her kanalda en çok 40 fark): ad bir kez yanlış ölçülürse renk değişmesin. Okunamayan ölçüm
     * (Windows'ta hata verir) aynı sayılmaz.
     */
    fun similar(a: String, b: String): Boolean {
        val first = parse(a) ?: return false
        val second = parse(b) ?: return false
        return abs(first[0] - second[0]) <= 40 && abs(first[1] - second[1]) <= 40 && abs(first[2] - second[2]) <= 40
    }

    private fun parse(text: String): List<Int>? {
        val parts = text.replace("rgb(", "").replace(")", "").split(',').map { NetText.trim(it).toIntOrNull() }
        if (parts.size != 3 || parts.any { it == null }) return null
        return parts.map { it!! }
    }
}
