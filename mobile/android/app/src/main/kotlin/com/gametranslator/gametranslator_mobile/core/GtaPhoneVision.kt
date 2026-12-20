// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.math.BigDecimal
import java.math.MathContext
import java.math.RoundingMode
import java.util.Locale
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** Bir pikselin rengi (0–255), R, G, B sırasıyla (Windows: GtaPhoneVision.cs Rgb). */
data class Rgb(val r: Int, val g: Int, val b: Int) {
    /** En koyu kanal: gri/beyaz zemin ayrımında doygunluğun alt ucu. */
    val low: Int get() = min(r, min(g, b))

    /** En parlak kanal. */
    val high: Int get() = max(r, max(g, b))

    val sum: Int get() = r + g + b

    val hex: String get() = String.format(Locale.ROOT, "#%02x%02x%02x", r, g, b)

    companion object {
        /** İki renk arasındaki en büyük kanal farkı (Chebyshev uzaklığı). */
        fun distance(a: Rgb, b: Rgb): Int = max(abs(a.r - b.r), max(abs(a.g - b.g), abs(a.b - b.b)))
    }
}

/** Piksel cinsinden dikdörtgen (sol üst köşe, genişlik, yükseklik) (Windows: PixelRect). */
data class PixelRect(val x: Int, val y: Int, val w: Int, val h: Int) {
    val right: Int get() = x + w
    val bottom: Int get() = y + h
    val midY: Int get() = y + h / 2

    fun moved(dx: Int, dy: Int): PixelRect = PixelRect(x + dx, y + dy, w, h)

    fun overlaps(other: PixelRect): Boolean = x < other.right && other.x < right && y < other.bottom && other.y < bottom

    /**
     * Karenin boyuna oranla [x, y, genişlik, yükseklik], dört basamak (ekran sayfasına gönderilir; C# Math.Round gibi
     * çifte yuvarlanır).
     */
    fun fraction(width: Int, height: Int): List<Double> = listOf(
        NetMath.round(x.toDouble() / width, 4), NetMath.round(y.toDouble() / height, 4),
        NetMath.round(w.toDouble() / width, 4), NetMath.round(h.toDouble() / height, 4),
    )

    fun textBox(width: Int, height: Int): TextBox =
        TextBox(x.toDouble() / width, y.toDouble() / height, right.toDouble() / width, bottom.toDouble() / height)

    companion object {
        fun union(a: PixelRect, b: PixelRect): PixelRect {
            val x = min(a.x, b.x)
            val y = min(a.y, b.y)
            return PixelRect(x, y, max(a.right, b.right) - x, max(a.bottom, b.bottom) - y)
        }
    }
}

/** Yazı tanımanın okuduğu bir satır; yeri, okunan alanın sol üstüne göre piksel. */
data class PhoneOcrLine(val text: String, val rect: PixelRect)

/** GTA 6 telefonu ve menüsünün piksel ölçümlerinde ortak yardımcılar (Windows: GtaPhoneVision). */
object GtaPhoneVision {
    /** (x, y) pikselinin rengi; kare dışı koordinatlar kenara çekilir. */
    fun px(image: PixelImage, x: Int, y: Int): Rgb {
        val cx = min(max(x, 0), image.width - 1)
        val cy = min(max(y, 0), image.height - 1)
        return Rgb(image.red(cx, cy), image.green(cx, cy), image.blue(cx, cy))
    }

    /** Kanal kanal ortanca renk: yazı ve simge pikselleri zemin rengini kaydırmaz. */
    fun median(colors: List<Rgb>): Rgb {
        if (colors.isEmpty()) return Rgb(0, 0, 0)
        fun pick(channel: (Rgb) -> Int): Int {
            val values = colors.map(channel).sorted()
            return values[values.size / 2]
        }
        return Rgb(pick { it.r }, pick { it.g }, pick { it.b })
    }
}

/**
 * Karenin bir bölgesini yazı tanımayla okur ve satırları piksel konumlarıyla verir. Küçük bölgeler büyütülerek okunur
 * (yazı tanıma kısa, ince satırları küçük boyda kaçırır) (Windows: GtaPhoneReader).
 */
class GtaPhoneReader(private val reader: RegionReader) {
    /**
     * [darkest]: her pikselin en koyu kanalı alınır: renkli zemin (mavi balon, renkli sekme) açılır, koyu yazı kalır;
     * renkli zeminde yazı tanıma daha iyi okur. Okuyucu hata verirse boş liste.
     */
    fun readLines(image: PixelImage, area: PixelRect, darkest: Boolean = false): List<PhoneOcrLine> {
        val x = min(max(area.x, 0), image.width - 1)
        val y = min(max(area.y, 0), image.height - 1)
        val width = min(area.w, image.width - x)
        val height = min(area.h, image.height - y)
        if (width < 8 || height < 8) return emptyList()
        var crop = image.crop(x, y, width, height)
        if (darkest) crop = darkest(crop)
        // Kısa bölge üç, orta boy iki kat büyütülür; büyük bölge olduğu gibi okunur.
        val scaled = if (height < 300) crop.scaled(3) else if (height < 700) crop.scaled(2) else crop
        val reading = try {
            reader.read(scaled)
        } catch (e: Exception) {
            return emptyList()
        }
        val lines = ArrayList<PhoneOcrLine>()
        for (line in reading.lines) {
            val box = line.box ?: continue
            if (line.text.netTrim().isEmpty()) continue
            val rect = PixelRect(
                NetMath.round(box.left * width).toInt(),
                NetMath.round(box.top * height).toInt(),
                max(1, NetMath.round((box.right - box.left) * width).toInt()),
                max(1, NetMath.round((box.bottom - box.top) * height).toInt()),
            )
            lines.add(PhoneOcrLine(line.text.netTrim(), rect.moved(x - area.x, y - area.y)))
        }
        return lines
    }

    companion object {
        /** Her pikselin en koyu kanalından gri görüntü. */
        fun darkest(image: PixelImage): PixelImage {
            val source = image.pixels
            val count = image.width * image.height
            val out = IntArray(count)
            for (i in 0 until count) {
                val p = source[i]
                val low = min((p shr 16) and 0xFF, min((p shr 8) and 0xFF, p and 0xFF))
                out[i] = opaquePixel(low, low, low)
            }
            return PixelImage(image.width, image.height, out)
        }

        /**
         * Aynı görsel satıra düşen parçaları birleştirir: yazı tanıma bir satırı boşluklardan bölebilir. Orta yüksekliği
         * tipik satır yüksekliğinin yarısı içinde kalan parçalar soldan sağa tek satır olur.
         */
        fun visualLines(lines: List<PhoneOcrLine>): List<PhoneOcrLine> {
            if (lines.isEmpty()) return emptyList()
            val heights = lines.map { it.rect.h }.sorted()
            val height = max(heights[heights.size / 2], 6)
            val rows = ArrayList<ArrayList<PhoneOcrLine>>()
            for (line in lines.stableSorted { it.rect.midY }) {
                val last = rows.lastOrNull()
                if (last != null && line.rect.midY <= last[0].rect.midY + height / 2) {
                    last.add(line)
                    continue
                }
                rows.add(arrayListOf(line))
            }
            return rows.map { row ->
                val ordered = row.stableSorted { it.rect.x }
                val rect = ordered.drop(1).fold(ordered[0].rect) { acc, l -> PixelRect.union(acc, l.rect) }
                PhoneOcrLine(ordered.joinToString(" ") { it.text }, rect)
            }
        }
    }
}

/** Opak ARGB piksel (Swift: PixelImage.opaque). */
internal fun opaquePixel(r: Int, g: Int, b: Int): Int =
    (0xFF shl 24) or ((r and 0xFF) shl 16) or ((g and 0xFF) shl 8) or (b and 0xFF)

// C# davranışını birebir taşımak için küçük yardımcılar (telefon ve menü dosyalarında ortak).

/** C#'ın Math.Round'u (çifte, yani en yakın çifte yuvarlama) ve sayı biçimleme kuralları. */
internal object NetMath {
    /** Math.Round(value): en yakın tamsayıya, yarıda çifte. */
    fun round(value: Double): Double = Math.rint(value)

    /** Math.Round(value, digits): değer 10^digits ile çarpılıp çifte yuvarlanır, sonra bölünür (.NET'in yaptığı gibi). */
    fun round(value: Double, digits: Int): Double {
        val power = Math.pow(10.0, digits.toDouble())
        return Math.rint(value * power) / power
    }

    /**
     * .NET özel biçimi ("0", "0.00", "0.000"): sayı önce 15 anlamlı basamağa indirilir (tam değerden, yarıda çifte;
     * C printf'in %.14e'si gibi), sonra istenen basamakta yarıda sıfırdan uzağa yuvarlanır (0.145 → "0.15").
     */
    fun fixed(value: Double, decimals: Int): String {
        val negative = value < 0
        var digits: MutableList<Int>
        var whole: Int
        if (value == 0.0) {
            digits = mutableListOf()
            whole = 1
        } else {
            val rounded = BigDecimal(abs(value)).round(MathContext(15, RoundingMode.HALF_EVEN))
            val unscaled = rounded.unscaledValue().toString()
            // Değer = 0.d1d2…dn × 10^whole.
            whole = unscaled.length - rounded.scale()
            digits = unscaled.map { it - '0' }.toMutableList()
            while (digits.size < 15) digits.add(0)
        }
        val keep = whole + decimals
        if (value == 0.0 || keep < 0) {
            digits = mutableListOf()
        } else if (keep < digits.size) {
            val roundUp = digits[keep] >= 5
            digits = digits.subList(0, keep).toMutableList()
            if (roundUp) {
                var i = digits.size - 1
                while (i >= 0) {
                    if (digits[i] == 9) {
                        digits[i] = 0
                        i -= 1
                    } else {
                        digits[i] += 1
                        break
                    }
                }
                if (i < 0) {
                    digits.add(0, 1)
                    whole += 1
                }
            }
        }
        // Basamakları tam ve kesir kısma yerleştir.
        val integerPart = StringBuilder()
        val fractionPart = StringBuilder()
        for (position in 0 until max(whole, 0)) integerPart.append(if (position < digits.size) digits[position].toString() else "0")
        for (position in 0 until decimals) {
            val index = whole + position
            fractionPart.append(if (index >= 0 && index < digits.size) digits[index].toString() else "0")
        }
        if (integerPart.isEmpty()) integerPart.append("0")
        val isZero = (integerPart.toString() + fractionPart).all { it == '0' }
        val body = if (decimals > 0) "$integerPart.$fractionPart" else integerPart.toString()
        return if (negative && !isZero) "-$body" else body
    }
}

/** C# char.IsUpper (Lu). */
internal val Char.isNetUpper: Boolean get() = Character.getType(this) == Character.UPPERCASE_LETTER.toInt()

/** C# char.IsLower (Ll). */
internal val Char.isNetLower: Boolean get() = Character.getType(this) == Character.LOWERCASE_LETTER.toInt()

/** C# char.IsLetter (L*); vekil yarıları harf değildir. */
internal val Char.isNetLetter: Boolean
    get() = when (Character.getType(this)) {
        Character.UPPERCASE_LETTER.toInt(), Character.LOWERCASE_LETTER.toInt(), Character.TITLECASE_LETTER.toInt(),
        Character.MODIFIER_LETTER.toInt(), Character.OTHER_LETTER.toInt() -> true
        else -> false
    }

/** C# char.IsDigit (Nd). */
internal val Char.isNetDigit: Boolean get() = Character.getType(this) == Character.DECIMAL_DIGIT_NUMBER.toInt()

/** C# char.IsLetterOrDigit. */
internal val Char.isNetLetterOrDigit: Boolean get() = isNetLetter || isNetDigit

/** C# char.IsWhiteSpace. */
internal val Char.isNetWhiteSpace: Boolean
    get() = when (this.code) {
        in 0x09..0x0D, 0x20, 0x85, 0xA0 -> true
        else -> when (Character.getType(this)) {
            Character.SPACE_SEPARATOR.toInt(), Character.LINE_SEPARATOR.toInt(), Character.PARAGRAPH_SEPARATOR.toInt() -> true
            else -> false
        }
    }

/** C# Trim(): iki uçtaki boşluklar. */
internal fun String.netTrim(): String = netTrimStart().netTrimEnd()

/** C# TrimStart(): baştaki boşluklar. */
internal fun String.netTrimStart(): String {
    var start = 0
    while (start < length && this[start].isNetWhiteSpace) start++
    return substring(start)
}

/** C# TrimEnd(): sondaki boşluklar. */
internal fun String.netTrimEnd(): String {
    var end = length
    while (end > 0 && this[end - 1].isNetWhiteSpace) end--
    return substring(0, end)
}

/** C# Split(' ', StringSplitOptions.RemoveEmptyEntries). */
internal val String.spaceWords: List<String> get() = split(' ').filter { it.isNotEmpty() }

/** C# ToLowerInvariant() (birebir, karakter karakter) ardından yalnız harf ve rakamlar. */
internal val String.lettersAndDigitsLowered: String
    get() {
        val builder = StringBuilder(length)
        for (c in this) {
            val lower = Character.toLowerCase(c)
            if (lower.isNetLetterOrDigit) builder.append(lower)
        }
        return builder.toString()
    }

/** C# ToUpperInvariant(): karakter karakter (birebir) büyük harf; telefon dosyalarına özel. */
internal fun String.phoneUpper(): String {
    val builder = StringBuilder(length)
    for (c in this) builder.append(Character.toUpperCase(c))
    return builder.toString()
}

/** C# ToLowerInvariant(): karakter karakter (birebir) küçük harf; telefon dosyalarına özel. */
internal fun String.phoneLower(): String {
    val builder = StringBuilder(length)
    for (c in this) builder.append(Character.toLowerCase(c))
    return builder.toString()
}

/** C# IndexOfAny: [chars]'tan birinin ilk geçtiği karakter sırası; yoksa -1. */
internal fun String.netIndexOfAny(chars: String): Int {
    for (i in indices) if (chars.indexOf(this[i]) >= 0) return i
    return -1
}

/**
 * C# OrderBy gibi kararlı sıralama: eşit anahtarlılar ilk sıralarını korur. Double anahtarlarda -0,0 ile 0,0 eşit
 * sayılır (.NET'in Double.CompareTo'su gibi).
 */
internal fun <T, K : Comparable<K>> Iterable<T>.stableSorted(key: (T) -> K): List<T> = sortedWith { a, b ->
    val ka = key(a)
    val kb = key(b)
    if (ka is Double && kb is Double) {
        if (ka < kb) -1 else if (ka > kb) 1 else 0
    } else {
        ka.compareTo(kb)
    }
}
