// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

/**
 * Düğme simgeleri ve renkli parçalar çıkarılmış satır: simgeler "{1}", renkli parçalar "<c1>…</c1>" yer tutucusuyla
 * çeviriye gider, çeviriden sonra [fill] ile yerlerine geri konur (Windows: LineTemplate.cs).
 */
data class LineTemplate(val plain: String, val icons: List<String>, val colors: List<String>) {
    /** Yer tutucular atılmış düz yazı: önbellek ve karşılaştırma anahtarı. */
    val key: String
        get() {
            val text = COLOR_SPAN.replace(plain) { it.groupValues[2] }
            val key = StringBuilder()
            for (word in text.split(' ').filter { it.isNotEmpty() }) {
                val bare = ICON_SLOT.replace(word, "")
                // Yalnız yer tutucudan oluşan sözcük atlanır.
                if (!ICON_SLOT.containsMatchIn(word) || bare.isNotEmpty()) key.append(if (key.isNotEmpty()) " " else "").append(bare)
            }
            return key.toString()
        }

    /**
     * Çevrilmiş kalıba simgeleri ve renkleri geri koyar; çevirinin bozduğu ya da uydurduğu numaralar atılır, renkli
     * parçanın rengi kaybolursa yazısı kalır.
     */
    fun fill(translatedTemplate: String): String {
        val withIcons = ICON_SLOT.replace(translatedTemplate) { match ->
            val n = MenuText.parseInt(match.groupValues[1])
            if (n != null && n >= 1 && n <= icons.size) icons[n - 1] else ""
        }
        val withColors = COLOR_SPAN.replace(withIcons) { match ->
            val n = MenuText.parseInt(match.groupValues[1])
            if (n != null && n >= 1 && n <= colors.size) "⁅${colors[n - 1]}|${match.groupValues[2]}⁆" else match.groupValues[2]
        }
        return MenuText.trim(SPACES.replace(withColors, " "))
    }

    companion object {
        // .NET'te \d her ondalık rakamı, "." de \n dışındaki her karakteri tutar; Java karşılıkları açıkça yazılır.

        /** Okumadaki renkli parça: "⁅#rrggbb|yazı⁆". */
        private val COLORED_PART = Regex("⁅(#[0-9a-fA-F]{6})\\|([^⁆]*)⁆")
        private val ICON_SLOT = Regex("\\{(\\p{Nd}+)\\}")
        private val COLOR_SPAN = Regex("<c(\\p{Nd}+)>([^\\n]*?)</c\\1>")
        private val SPACES = Regex(" {2,}")

        /** Satırdaki renkli parçaları ve düğme simgelerini numaralı yer tutuculara çevirir ("O" / "X" harf kalır). */
        fun strip(text: String): LineTemplate {
            val colors = ArrayList<String>()
            val plain = COLORED_PART.replace(text) { match ->
                colors.add(match.groupValues[1])
                "<c${colors.size}>${match.groupValues[2]}</c${colors.size}>"
            }
            val icons = ArrayList<String>()
            val tokens = plain.split(' ').filter { it.isNotEmpty() }.map { token ->
                if (!ButtonPrompts.isIcon(token) || token == "O" || token == "X") return@map token
                icons.add(token)
                "{${icons.size}}"
            }
            return LineTemplate(tokens.joinToString(" "), icons, colors)
        }
    }
}
