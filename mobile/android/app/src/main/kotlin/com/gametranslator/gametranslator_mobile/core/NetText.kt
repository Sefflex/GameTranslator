// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

// Windows'taki C# kodunun karakter ve düzenli ifade kuralları (char.IsLetter, char.IsUpper, ToUpperInvariant, string.Length,
// .NET'in \d \s \w \b sınıfları): C# UTF-16 kod birimiyle çalışır, büyük / küçük harf için yalnız Lu / Ll sınıfına bakar ve
// harf dönüşümünü birebir (tek karaktere tek karakter) yapar. Kotlin'in String.uppercase() kuralları daha geniştir
// (ß → SS), JVM'in \d'si yalnız ASCII'dir; oyun profili, tuş ipuçları ve GTA 6 yazı kuralları Windows'la aynı kararı versin
// diye bu yardımcılar kullanılır (Swift: NetText.swift). Telefon ajanının GtaPhoneVision.kt'deki uzantılarıyla çakışmasın
// diye uzantı değil nesne işlevleridir.

/** C#'taki char kuralları (UTF-16 kod birimi). */
internal object NetChar {
    private fun type(c: Char): Int = Character.getType(c)

    /** C#: char.IsLetter (Lu, Ll, Lt, Lm, Lo). Vekil (surrogate) yarıları harf değildir. */
    fun isLetter(c: Char): Boolean = when (type(c)) {
        Character.UPPERCASE_LETTER.toInt(), Character.LOWERCASE_LETTER.toInt(), Character.TITLECASE_LETTER.toInt(),
        Character.MODIFIER_LETTER.toInt(), Character.OTHER_LETTER.toInt() -> true
        else -> false
    }

    /** C#: char.IsUpper (yalnız Lu). */
    fun isUpper(c: Char): Boolean = type(c) == Character.UPPERCASE_LETTER.toInt()

    /** C#: char.IsLower (yalnız Ll). */
    fun isLower(c: Char): Boolean = type(c) == Character.LOWERCASE_LETTER.toInt()

    /** C#: char.IsDigit (Nd). */
    fun isDigit(c: Char): Boolean = type(c) == Character.DECIMAL_DIGIT_NUMBER.toInt()

    /** C#: char.IsLetterOrDigit. */
    fun isLetterOrDigit(c: Char): Boolean = isLetter(c) || isDigit(c)

    /** C#: char.IsWhiteSpace. */
    fun isWhiteSpace(c: Char): Boolean = when (c.code) {
        in 0x09..0x0D, 0x20, 0x85, 0xA0 -> true
        else -> when (type(c)) {
            Character.SPACE_SEPARATOR.toInt(), Character.LINE_SEPARATOR.toInt(), Character.PARAGRAPH_SEPARATOR.toInt() -> true
            else -> false
        }
    }

    /** Birebir büyük harf (C#: char.ToUpperInvariant; [turkish] ise tr-TR: i → İ, ı → I). */
    fun upper(c: Char, turkish: Boolean = false): Char {
        if (turkish) {
            if (c == 'i') return 'İ'
            if (c == 'ı') return 'I'
        }
        return Character.toUpperCase(c)
    }

    /** Birebir küçük harf (C#: char.ToLowerInvariant; [turkish] ise tr-TR: I → ı, İ → i). */
    fun lower(c: Char, turkish: Boolean = false): Char {
        if (turkish && c == 'I') return 'ı'
        if (c == 'İ') return 'i'
        return Character.toLowerCase(c)
    }
}

/** C#'taki string kuralları. */
internal object NetText {
    /** C#: Trim() (char.IsWhiteSpace). */
    fun trim(text: String): String {
        var start = 0
        var end = text.length
        while (start < end && NetChar.isWhiteSpace(text[start])) start++
        while (end > start && NetChar.isWhiteSpace(text[end - 1])) end--
        return text.substring(start, end)
    }

    /** C#: TrimEnd(chars). */
    fun trimEnd(text: String, chars: String): String {
        var end = text.length
        while (end > 0 && chars.indexOf(text[end - 1]) >= 0) end--
        return text.substring(0, end)
    }

    /** C#: Split(' ', StringSplitOptions.RemoveEmptyEntries). */
    fun words(text: String): List<String> = text.split(' ').filter { it.isNotEmpty() }

    /** C#: Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries): her türlü boşlukta bölünür. */
    fun whitespaceWords(text: String): List<String> {
        val words = ArrayList<String>()
        val current = StringBuilder()
        for (c in text) {
            if (NetChar.isWhiteSpace(c)) {
                if (current.isNotEmpty()) words.add(current.toString())
                current.setLength(0)
            } else {
                current.append(c)
            }
        }
        if (current.isNotEmpty()) words.add(current.toString())
        return words
    }

    /** C#: ToUpperInvariant() / ToUpper(tr-TR) (birebir dönüşüm). */
    fun upper(text: String, turkish: Boolean = false): String {
        val out = CharArray(text.length) { NetChar.upper(text[it], turkish) }
        return String(out)
    }

    /** C#: ToLowerInvariant() / ToLower(tr-TR) (birebir dönüşüm). */
    fun lower(text: String, turkish: Boolean = false): String {
        val out = CharArray(text.length) { NetChar.lower(text[it], turkish) }
        return String(out)
    }

    /** C#: string.Equals(a, b, StringComparison.OrdinalIgnoreCase). */
    fun equalsIgnoringCase(a: String, b: String): Boolean = a.length == b.length && upper(a) == upper(b)

    /** Harf sayısı (C#: Count(char.IsLetter)). */
    fun letterCount(text: String): Int = text.count(NetChar::isLetter)

    /** Harfler (C#: Where(char.IsLetter)). */
    fun letters(text: String): List<Char> = text.filter(NetChar::isLetter).toList()

    /** İçinde küçük harf var mı (C#: Any(char.IsLower)). */
    fun hasLower(text: String): Boolean = text.any(NetChar::isLower)
}

/**
 * .NET düzenli ifadelerinin Android'de (ICU) ve JVM'de aynı çalışması için desen çevirisi: `\d` → `\p{Nd}`, `\s` → .NET'in
 * boşluk sınıfı, `\w` → .NET'in sözcük sınıfı (L, Mn, Nd, Pc), `\b` → bu sınıfa göre sözcük sınırı (.NET'te sıfır genişlikli
 * birleştiriciler de sözcük karakteridir). UNICODE_CHARACTER_CLASS bayrağı Android'de yüklenmediği için kullanılmaz (bkz. AndroidRegexTest).
 */
internal object NetRegex {
    private const val SPACE_CHARS = "\\f\\n\\r\\t\\x0B\\x{85}\\p{Z}"
    private const val WORD_CHARS = "\\p{L}\\p{Mn}\\p{Nd}\\p{Pc}"
    private const val BOUNDARY_CHARS = WORD_CHARS + "\\x{200C}\\x{200D}"
    private const val BOUNDARY = "(?:(?<=[$BOUNDARY_CHARS])(?![$BOUNDARY_CHARS])|(?<![$BOUNDARY_CHARS])(?=[$BOUNDARY_CHARS]))"

    /** .NET deseninin JVM / ICU karşılığı (yalnız kaynaktaki sabit desenler için; `\p{..}` gibi kaçışlar olduğu gibi kalır). */
    fun translate(pattern: String): String {
        val out = StringBuilder()
        var inClass = false
        var i = 0
        while (i < pattern.length) {
            val c = pattern[i]
            if (c == '\\' && i + 1 < pattern.length) {
                val next = pattern[i + 1]
                when (next) {
                    'd' -> out.append("\\p{Nd}")
                    'D' -> out.append("\\P{Nd}")
                    's' -> out.append(if (inClass) SPACE_CHARS else "[$SPACE_CHARS]")
                    'S' -> { check(!inClass) { "Karakter sınıfında \\S desteklenmiyor" }; out.append("[^$SPACE_CHARS]") }
                    'w' -> out.append(if (inClass) WORD_CHARS else "[$WORD_CHARS]")
                    'W' -> { check(!inClass) { "Karakter sınıfında \\W desteklenmiyor" }; out.append("[^$WORD_CHARS]") }
                    'b' -> { check(!inClass) { "Karakter sınıfında \\b desteklenmiyor" }; out.append(BOUNDARY) }
                    else -> out.append(c).append(next)
                }
                i += 2
                continue
            }
            if (c == '[' && !inClass) inClass = true
            else if (c == ']' && inClass) inClass = false
            out.append(c)
            i++
        }
        return out.toString()
    }

    /** .NET deseniyle düzenli ifade (büyük / küçük harf duyarlı). */
    fun make(pattern: String): Regex = Regex(translate(pattern))
}
