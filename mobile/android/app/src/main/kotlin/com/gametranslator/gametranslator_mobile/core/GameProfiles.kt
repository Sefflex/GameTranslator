// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

/**
 * Bir oyuna özel ayarlar (Windows'taki Resources/profiles altındaki json; GameProfile): oyunu nasıl tanıyacağımız, ekranın
 * hangi bölgelerinin okunacağı, altyazı bölgesi, zamanlama ve konuşmacı adlarının Türkçesi.
 */
data class GameProfile(
    val id: String,
    val name: String,
    val detect: ProfileDetect,
    val areas: List<ProfileArea>,
    val timing: ProfileTiming,
    val subtitle: ProfileSubtitle? = null,
    /** İngilizce konuşmacı etiketi → Türkçesi ("Cop" → "Polis"), JSON'daki sırayla; profilde yoksa null. */
    val speakerRoles: Map<String, String>? = null,
) {
    /**
     * Konuşmacı etiketinin profildeki karşılığı (büyük / küçük harf ayrımı yok). Etiket ekranda tamamen büyük harfle
     * yazılmışsa karşılığı da Türkçe kurallarla büyük harfe çevrilir ("COP" → "POLİS"); profilde yoksa null.
     */
    fun speakerRole(label: String): String? {
        val roles = speakerRoles ?: return null
        val trimmed = NetText.trim(label)
        // Windows'taki gibi JSON'daki sırayla: ilk eşleşen etiket.
        for ((english, turkish) in roles) {
            if (!NetText.equalsIgnoringCase(english, trimmed)) continue
            val letters = NetText.letters(trimmed)
            return if (letters.isNotEmpty() && letters.all(NetChar::isUpper) && trimmed.length > 1) NetText.upper(turkish, turkish = true) else turkish
        }
        return null
    }
}

/** Oyunu tanıma ipuçları: oyun adında ya da pencere başlığında geçen sözcükler (küçük harfle) ve oyunun çeviri paketleri. */
data class ProfileDetect(val names: List<String>, val windowTitles: List<String>, val packs: List<String>? = null)

/**
 * Ekranda ayrıca okunan bir bölge (görev yazısı, yardım kutusu, telefon mesajı); [kind] ne olduğunu söyler. [region]
 * karenin kenarlarına oranla (Windows'taki CropRegion).
 */
data class ProfileArea(val id: String, val kind: String, val region: TextBox)

/** Altyazı bölgesi: [auto] açıksa otomatik bulunur, değilse [region] kullanılır. */
data class ProfileSubtitle(val auto: Boolean, val region: TextBox?)

/** Bölge okumalarının zamanlaması (milisaniye): yazının sabit kalma ve kaybolup temizlenme süreleri. */
data class ProfileTiming(val stableMs: Int, val clearMs: Int)

/**
 * Uygulamaya gömülü oyun profilleri (Windows: GameProfiles). Dosyalar bilgisayar uygulamasındakilerle aynıdır; derlemede
 * assets/profiles altına kopyalanır (build.gradle.kts: copyGameProfiles) ve uygulama açılırken [load] ile verilir.
 */
object GameProfiles {
    /** Gömülü profiller, dosya adına göre sıralı ([load] çağrılmadıysa boş). */
    @Volatile var builtin: List<GameProfile> = emptyList()
        private set

    /** assets içindeki profil klasörü. */
    const val ASSET_DIRECTORY = "profiles"

    /**
     * Profilleri yükler: dosya adı ve içeriği (assets/profiles/\*.json). Dosyalar adlarına göre sıralanır (Windows'taki
     * kaynak adı sırası); okunamayan dosya atlanır.
     */
    fun load(files: List<Pair<String, ByteArray>>) {
        builtin = files.filter { it.first.endsWith(".json") }.sortedBy { it.first }.mapNotNull { parse(it.second) }
    }

    /** Kimliğiyle profil ("gta6"); büyük / küçük harf ayrımı yok. */
    fun find(id: String?): GameProfile? {
        if (id == null) return null
        return builtin.firstOrNull { NetText.equalsIgnoringCase(it.id, id) }
    }

    /**
     * Çalışan oyunun adında ya da pencere başlığında profilin tanıma sözcüklerinden biri tam sözcük olarak geçiyorsa o
     * profil ("Grand Theft Auto VI").
     */
    fun match(game: RunningGame?, windowTitle: String?, profiles: List<GameProfile> = builtin): GameProfile? =
        profiles.firstOrNull { profile ->
            val name = game?.name
            (name != null && profile.detect.names.any { containsWord(name, it) }) ||
                (windowTitle != null && profile.detect.windowTitles.any { containsWord(windowTitle, it) })
        }

    /** Seçili çeviri paketine bağlı profil ("gta-6" → GTA 6 profili). */
    fun matchPack(packId: String?): GameProfile? {
        if (packId == null) return null
        return builtin.firstOrNull { profile -> profile.detect.packs?.any { NetText.equalsIgnoringCase(it, packId) } ?: false }
    }

    /**
     * [word] (küçük harfle yazılmış) metinde iki yanı harf ya da rakam olmadan geçiyor mu: "gta vi" "GTA VI" başlığında
     * bulunur, "gta vice" içinde bulunmaz.
     */
    internal fun containsWord(text: String, word: String): Boolean {
        val lower = NetText.lower(text)
        var at = lower.indexOf(word)
        while (at >= 0) {
            val end = at + word.length
            if ((at == 0 || !NetChar.isLetterOrDigit(lower[at - 1])) && (end == lower.length || !NetChar.isLetterOrDigit(lower[end]))) return true
            if (at + 1 > lower.length) break
            at = lower.indexOf(word, at + 1)
        }
        return false
    }

    // JSON

    /** Windows'taki CropRegion'ın varsayılanları (alan JSON'da yoksa). */
    private val defaultRegion = TextBox(0.14, 0.62, 0.86, 0.97)

    /**
     * Profil JSON'unu çözer (alan adlarında büyük / küçük harf ayrımı yok; Windows'taki System.Text.Json ayarıyla aynı).
     * Eksik bölge kenarları Windows'taki CropRegion varsayılanlarını alır; zorunlu alanı olmayan ya da bozuk JSON null döner.
     */
    fun parse(data: ByteArray): GameProfile? {
        val root = try { MiniJson(String(data, Charsets.UTF_8)).document() } catch (error: IllegalArgumentException) { return null }
        val json = Fields((root as? Map<*, *>) ?: return null)
        val id = json.string("id") ?: return null
        val name = json.string("name") ?: return null
        val detectJson = json.obj("detect")
        val detect = ProfileDetect(detectJson?.strings("names") ?: emptyList(), detectJson?.strings("windowTitles") ?: emptyList(),
            detectJson?.strings("packs"))
        val areas = (json.array("areas") ?: emptyList<Any?>()).mapNotNull { item ->
            val area = (item as? Map<*, *>)?.let(::Fields) ?: return@mapNotNull null
            ProfileArea(area.string("id") ?: "", area.string("kind") ?: "", region(area.obj("region")) ?: defaultRegion)
        }
        val timingJson = json.obj("timing")
        val timing = ProfileTiming(timingJson?.int("stableMs") ?: 0, timingJson?.int("clearMs") ?: 0)
        val subtitle = json.obj("subtitle")?.let { ProfileSubtitle(it.bool("auto") ?: false, region(it.obj("region"))) }
        val roles = json.obj("speakerRoles")?.let { roles ->
            val map = LinkedHashMap<String, String>()
            for ((key, value) in roles.values) if (key is String && value is String) map[key] = value
            map
        }
        return GameProfile(id, name, detect, areas, timing, subtitle, roles)
    }

    private fun region(json: Fields?): TextBox? {
        json ?: return null
        return TextBox(json.double("left") ?: defaultRegion.left, json.double("top") ?: defaultRegion.top,
            json.double("right") ?: defaultRegion.right, json.double("bottom") ?: defaultRegion.bottom)
    }

    /** Büyük / küçük harf ayrımsız alan okuma. */
    private class Fields(val values: Map<*, *>) {
        fun value(name: String): Any? {
            if (values.containsKey(name)) return values[name]
            return values.entries.firstOrNull { (it.key as? String)?.let { key -> NetText.equalsIgnoringCase(key, name) } == true }?.value
        }

        fun string(name: String): String? = value(name) as? String
        fun obj(name: String): Fields? = (value(name) as? Map<*, *>)?.let(::Fields)
        fun array(name: String): List<*>? = value(name) as? List<*>
        fun strings(name: String): List<String>? = array(name)?.mapNotNull { it as? String }
        fun double(name: String): Double? = value(name) as? Double
        fun int(name: String): Int? = (value(name) as? Double)?.toInt()
        fun bool(name: String): Boolean? = value(name) as? Boolean
    }

    /**
     * Küçük JSON okuyucu: nesneler alan sırasını korur (LinkedHashMap; konuşmacı etiketleri Windows'taki gibi JSON sırasıyla
     * aranır), sayılar Double olur. Bozuk girdide IllegalArgumentException.
     */
    private class MiniJson(private val text: String) {
        private var at = 0

        fun document(): Any? {
            val value = value()
            space()
            require(at == text.length) { "JSON sonrası fazla yazı" }
            return value
        }

        private fun space() {
            while (at < text.length && (text[at] == ' ' || text[at] == '\t' || text[at] == '\n' || text[at] == '\r' || text[at] == '﻿')) at++
        }

        private fun value(): Any? {
            space()
            require(at < text.length) { "JSON eksik" }
            return when (val c = text[at]) {
                '{' -> obj()
                '[' -> array()
                '"' -> string()
                't' -> literal("true", true)
                'f' -> literal("false", false)
                'n' -> literal("null", null)
                else -> if (c == '-' || c in '0'..'9') number() else throw IllegalArgumentException("JSON değil")
            }
        }

        private fun obj(): Map<String, Any?> {
            val map = LinkedHashMap<String, Any?>()
            at++
            space()
            if (peek() == '}') { at++; return map }
            while (true) {
                space()
                require(peek() == '"') { "Alan adı bekleniyordu" }
                val key = string()
                space()
                require(peek() == ':') { "':' bekleniyordu" }
                at++
                map[key] = value()
                space()
                when (peek()) {
                    ',' -> at++
                    '}' -> { at++; return map }
                    else -> throw IllegalArgumentException("',' ya da '}' bekleniyordu")
                }
            }
        }

        private fun array(): List<Any?> {
            val list = ArrayList<Any?>()
            at++
            space()
            if (peek() == ']') { at++; return list }
            while (true) {
                list.add(value())
                space()
                when (peek()) {
                    ',' -> at++
                    ']' -> { at++; return list }
                    else -> throw IllegalArgumentException("',' ya da ']' bekleniyordu")
                }
            }
        }

        private fun string(): String {
            at++
            val out = StringBuilder()
            while (true) {
                require(at < text.length) { "Dize bitmedi" }
                val c = text[at++]
                when (c) {
                    '"' -> return out.toString()
                    '\\' -> {
                        require(at < text.length) { "Dize bitmedi" }
                        when (val e = text[at++]) {
                            '"', '\\', '/' -> out.append(e)
                            'b' -> out.append('\b')
                            'f' -> out.append('\u000C')
                            'n' -> out.append('\n')
                            'r' -> out.append('\r')
                            't' -> out.append('\t')
                            'u' -> {
                                require(at + 4 <= text.length) { "Kaçış eksik" }
                                out.append(text.substring(at, at + 4).toInt(16).toChar())
                                at += 4
                            }
                            else -> throw IllegalArgumentException("Bilinmeyen kaçış")
                        }
                    }
                    else -> out.append(c)
                }
            }
        }

        private fun number(): Double {
            val start = at
            while (at < text.length && (text[at] in '0'..'9' || text[at] in "+-.eE")) at++
            return text.substring(start, at).toDoubleOrNull() ?: throw IllegalArgumentException("Sayı değil")
        }

        private fun literal(word: String, result: Any?): Any? {
            require(text.startsWith(word, at)) { "JSON değil" }
            at += word.length
            return result
        }

        private fun peek(): Char = if (at < text.length) text[at] else '\u0000'
    }
}
