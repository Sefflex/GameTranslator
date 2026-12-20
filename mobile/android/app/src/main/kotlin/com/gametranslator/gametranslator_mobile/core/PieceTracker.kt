// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** Ekranda izlenen bir yazı parçası ve karedeki yeri (Windows: Piece). */
data class Piece(val text: String, val box: TextBox)

/**
 * Kareden kareye okunan parçaları eşleştirir (Windows: PieceTracker.cs; aynı kurallar). Bir dayanak noktasına (ör.
 * telefon ekranının köşesi) göre yatay yeri tutan (0,016 içinde) ve yazısı benzeyen parça aynı parçadır; dikeyde en
 * yakını seçilir. Parça bir karede okunamazsa [keepMs] boyunca dayanakla birlikte taşınarak gösterilmeye devam eder
 * (titreşme olmaz); dört katı süre görülmezse unutulur. Daha temiz okunan yazı ([OcrNoise.score]) eskisinin yerine geçer.
 */
class PieceTracker(private val keepMs: Long = 600) {
    private val pieces = ArrayList<Tracked>()

    /** [anchorX], [anchorY]: parçaların göreli yerinin ölçüldüğü nokta (kareye göre oran). */
    fun track(read: List<Piece>, anchorX: Double, anchorY: Double, nowMs: Long): List<Piece> {
        val matched = HashSet<Tracked>()
        val result = ArrayList<Piece>()
        for (piece in read) {
            val x = piece.box.left - anchorX
            val y = piece.box.top - anchorY
            val candidates = pieces.filter { it !in matched && abs(it.x - x) <= 0.016 && sameText(it.piece.text, piece.text) }
            // OrderBy(...).FirstOrDefault(): eşit uzaklıkta ilk sıradaki.
            var tracked = candidates.minByOrNull { abs(it.y - y) }
            if (tracked == null) {
                tracked = Tracked(piece, x, y, nowMs)
                pieces.add(tracked)
            } else if (OcrNoise.score(piece.text) > OcrNoise.score(tracked.piece.text) + 1) {
                tracked.piece = piece
            } else {
                tracked.piece = tracked.piece.copy(box = piece.box)
            }
            tracked.x = x
            tracked.y = y
            tracked.seen = nowMs
            matched.add(tracked)
            result.add(tracked.piece)
        }
        pieces.removeAll { nowMs - it.seen > 4 * keepMs }
        // Bu karede okunmayan ama yakında görülmüş parçalar, yerlerine başka parça okunmadıysa dayanakla taşınıp eklenir.
        for (missed in pieces) {
            if (missed in matched || nowMs - missed.seen > keepMs) continue
            val height = missed.piece.box.bottom - missed.piece.box.top
            if (result.any { abs(it.box.top - anchorY - missed.y) < height }) continue
            val box = missed.piece.box
            val dx = anchorX + missed.x - box.left
            val dy = anchorY + missed.y - box.top
            result.add(missed.piece.copy(box = TextBox(box.left + dx, box.top + dy, box.right + dx, box.bottom + dy)))
        }
        return result
    }

    fun reset() = pieces.clear()

    /** İzlenen parça: yeri dayanağa göre, en son görüldüğü an (kimliğiyle eşleşir). */
    private class Tracked(var piece: Piece, var x: Double, var y: Double, var seen: Long)

    companion object {
        /** Yalnız harf ve rakamlarıyla, düzenleme uzaklığı uzun olanın %40'ını geçmiyorsa aynı yazı. */
        fun sameText(a: String, b: String): Boolean {
            val x = a.lettersAndDigitsLowered
            val y = b.lettersAndDigitsLowered
            if (x.isEmpty() || y.isEmpty()) return x == y
            return distance(x, y).toDouble() <= max(x.length, y.length).toDouble() * 0.4
        }

        /** Levenshtein uzaklığı (iki satırlık tablo). */
        private fun distance(a: String, b: String): Int {
            var previous = IntArray(b.length + 1) { it }
            var current = IntArray(b.length + 1)
            if (a.isEmpty()) return previous[b.length]
            for (i in 1..a.length) {
                current[0] = i
                for (j in 1..b.length) {
                    current[j] = min(min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + if (a[i - 1] == b[j - 1]) 0 else 1)
                }
                val swap = previous
                previous = current
                current = swap
            }
            return previous[b.length]
        }
    }
}
