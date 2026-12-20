// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import kotlin.math.abs

/** GTA 6'daki telefonun tam kare okumasından çıkarılan bilgiler (Windows: GamePhone.cs; burada yalnız ekranın kaba yeri). */
object GamePhone {
    /**
     * Telefon ekranının kaba yeri, tam karenin okumasından (Windows: GamePhone.ScreenArea): telefon ekranı ortaya yakın,
     * dar bir yazı sütunudur. Ortası yatayda %30–80 arasında kalan dar (karenin dörtte birinden kısa) satırların ortanca
     * ortası bulunur; ortası buna 0,06'dan yakın ve iki yanı 0,15 içinde kalan en az dört satırın kutusu, en az karenin
     * dörtte biri yüksekse ekrandır.
     */
    fun screenArea(lines: List<TextLine>): TextBox? {
        fun center(b: TextBox): Double = (b.left + b.right) / 2
        val boxes = ArrayList<TextBox>()
        for (line in lines) {
            val b = line.box ?: continue
            if (b.right - b.left > 0.25 || line.text.count { it.isNetLetterOrDigit } < 2) continue
            val c = center(b)
            if (c >= 0.3 && c <= 0.8) boxes.add(b)
        }
        if (boxes.size < 4) return null
        val centers = boxes.map(::center).sorted()
        val middle = centers[centers.size / 2]
        val column = boxes.filter { b -> abs(center(b) - middle) <= 0.06 && b.left >= middle - 0.15 && b.right <= middle + 0.15 }
        if (column.size < 4) return null
        val area = column.drop(1).fold(column[0], ::boxUnion)
        return if (area.bottom - area.top >= 0.25) area else null
    }
}
