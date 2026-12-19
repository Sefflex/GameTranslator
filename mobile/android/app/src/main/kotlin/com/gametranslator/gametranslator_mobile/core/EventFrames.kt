// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import java.math.BigDecimal
import java.math.MathContext
import java.math.RoundingMode
import java.security.MessageDigest

/**
 * TV'ye giden yeni olayların JSON değeri (Windows'taki SubtitleServer'ın SortedDictionary + System.Text.Json çıktısıyla
 * birebir; Swift: FrameValue). Anahtarlar sıralı yazılır (UTF-16 kod birimi sırası), Türkçe ve Arapça harfler kaçışsız
 * gider; denetim karakterleri, özel kullanım ve BMP dışı karakterler büyük harfli "\u" ile yazılır.
 */
sealed class FrameValue {
    data class Text(val value: String) : FrameValue()
    data class Integer(val value: Long) : FrameValue()
    data class Bool(val value: Boolean) : FrameValue()
    /** 0–1 arasına kısılır, dört basamağa yuvarlanır (Windows'taki SubtitleServer.Round: decimal, banker's yuvarlama). */
    data class Ratio(val value: Double) : FrameValue()
    /** Olduğu gibi yazılan sayı (Windows'ta JSON'a double olarak giden değer: 0.925, 1, 1E-05); kısılmaz, yuvarlanmaz. */
    data class Number(val value: Double) : FrameValue()
    data class Array(val items: List<FrameValue>) : FrameValue()
    data class Object(val members: Map<String, FrameValue>) : FrameValue()

    val json: String get() = StringBuilder().also { write(it) }.toString()

    private fun write(out: StringBuilder) {
        when (this) {
            is Text -> quote(value, out)
            is Integer -> out.append(value)
            is Bool -> out.append(if (value) "true" else "false")
            is Ratio -> out.append(ratioText(value))
            is Number -> out.append(numberText(value))
            is Array -> {
                out.append('[')
                items.forEachIndexed { index, item ->
                    if (index > 0) out.append(',')
                    item.write(out)
                }
                out.append(']')
            }
            is Object -> {
                out.append('{')
                // Sıra: UTF-16 kod birimi sırası (.NET'in sıralı sözlüğü; Kotlin'in String.compareTo'su da böyle).
                members.keys.sorted().forEachIndexed { index, key ->
                    if (index > 0) out.append(',')
                    quote(key, out)
                    out.append(':')
                    members.getValue(key).write(out)
                }
                out.append('}')
            }
        }
    }

    companion object {
        /**
         * Dört basamağa yuvarlanır, sondaki sıfırlar atılır. Windows'taki gibi önce 15 anlamlı basamaklı decimal'e
         * çevrilir, sonra yarımlar çifte yuvarlanır (0.12345 → 0.1234, 0.00005 → 0).
         */
        fun ratioText(value: Double): String {
            val clamped = if (value.isNaN()) 0.0 else minOf(1.0, maxOf(0.0, value))
            val scaled = decimalScaled(clamped, 4)
            if (scaled >= 10000) return "1"
            if (scaled <= 0) return "0"
            return "0." + scaled.toString().padStart(4, '0').trimEnd('0')
        }

        /**
         * C#'taki `Math.Round((decimal)value, digits)` × 10^digits: double, ikili değerinden 15 anlamlı basamağa yuvarlanır
         * (C#'ın double → decimal dönüşümü), sonra yarımlar çifte yuvarlanır (MidpointRounding.ToEven).
         */
        internal fun decimalScaled(value: Double, digits: Int): Long {
            if (value == 0.0 || !value.isFinite()) return 0
            val decimal = BigDecimal(value).round(MathContext(15, RoundingMode.HALF_EVEN))
            return decimal.setScale(digits, RoundingMode.HALF_EVEN).unscaledValue().toLong()
        }

        /**
         * C#'taki System.Text.Json'un double yazışı: en kısa geri dönüşlü basamaklar; 1E-05'ten küçükte ve 1E+17'den
         * itibaren bilimsel gösterim, tam sayıda ".0" yok ("1", "0.925", "-0").
         */
        fun numberText(value: Double): String {
            if (!value.isFinite()) return "0"
            val negative = value.toRawBits() < 0
            val sign = if (negative) "-" else ""
            if (value == 0.0) return sign + "0"
            // En kısa geri dönüşlü basamaklar: ikili değere en yakın 1..17 basamaklı ondalıklardan ilki (platformun
            // Double.toString'ine bağlı değil).
            val exact = BigDecimal(kotlin.math.abs(value))
            var shortest = exact.round(MathContext(17, RoundingMode.HALF_EVEN))
            for (precision in 1..17) {
                val candidate = exact.round(MathContext(precision, RoundingMode.HALF_EVEN))
                if (candidate.toDouble() == kotlin.math.abs(value)) {
                    shortest = candidate
                    break
                }
            }
            val stripped = shortest.stripTrailingZeros()
            val digits = stripped.unscaledValue().toString()
            // Değer = 0.digits × 10^scale.
            val scale = digits.length - stripped.scale()
            if (scale > 17 || scale < -3) {
                val power = scale - 1
                val magnitude = kotlin.math.abs(power).toString().padStart(2, '0')
                return sign + digits[0] + (if (digits.length > 1) "." + digits.substring(1) else "") + "E" + (if (power < 0) "-" else "+") + magnitude
            }
            if (scale <= 0) return sign + "0." + "0".repeat(-scale) + digits
            if (scale >= digits.length) return sign + digits + "0".repeat(scale - digits.length)
            return sign + digits.substring(0, scale) + "." + digits.substring(scale)
        }

        /** Dizeyi Windows'taki System.Text.Json (UnsafeRelaxedJsonEscaping) gibi tırnaklar. */
        fun quote(text: String, out: StringBuilder) {
            out.append('"')
            var i = 0
            while (i < text.length) {
                val code = text.codePointAt(i)
                val count = Character.charCount(code)
                when (code) {
                    '"'.code -> out.append("\\\"")
                    '\\'.code -> out.append("\\\\")
                    '\n'.code -> out.append("\\n")
                    '\r'.code -> out.append("\\r")
                    '\t'.code -> out.append("\\t")
                    0x08 -> out.append("\\b")
                    0x0C -> out.append("\\f")
                    else -> if (escaped(code)) {
                        // BMP dışındaki karakter (emoji) iki UTF-16 yarısıyla yazılır: "😀".
                        for (k in i until i + count) out.append("\\u").append(String.format(java.util.Locale.ROOT, "%04X", text[k].code))
                    } else {
                        out.append(text, i, i + count)
                    }
                }
                i += count
            }
            out.append('"')
        }

        fun quote(text: String): String = StringBuilder().also { quote(text, it) }.toString()

        /**
         * System.Text.Json'un "\u" ile yazdığı karakterler: denetim karakterleri, boşluk dışındaki aralıklar ve satır /
         * paragraf ayırıcıları, özel kullanım ve tanımsız karakterler, BOM ve BMP dışı karakterler.
         */
        private fun escaped(code: Int): Boolean {
            if (code < 0x20 || code > 0xFFFF || code == 0xFEFF) return true
            return when (Character.getType(code)) {
                Character.CONTROL.toInt(), Character.LINE_SEPARATOR.toInt(), Character.PARAGRAPH_SEPARATOR.toInt(),
                Character.PRIVATE_USE.toInt(), Character.UNASSIGNED.toInt(), Character.SURROGATE.toInt() -> true
                Character.SPACE_SEPARATOR.toInt() -> code != 0x20
                else -> false
            }
        }
    }
}

/**
 * GTA 6, oyun profili, telefon ve "ekranı çevir" olaylarının SSE çerçeveleri (Windows'taki SubtitleServer.SendScreen,
 * SendPhone, SendChat, SendMenu, SendHints, SendSpeakerColors, SendProfile ile aynı JSON; Swift: SubtitleFrames ve
 * GtaEventFrames). Yalnız metin üretir; ağ işi [SubtitleServer]'dadır, böylece JVM'de sınanır. Sunucunun eski olayları
 * (subtitle, style, region) kendi yazıcısıyla kalır.
 */
object EventFrames {
    fun frame(event: String, json: Map<String, FrameValue> = emptyMap()): String = "event: $event\ndata: ${FrameValue.Object(json).json}\n\n"

    fun box(box: TextBox): FrameValue = FrameValue.Object(mapOf(
        "bottom" to FrameValue.Ratio(box.bottom), "left" to FrameValue.Ratio(box.left),
        "right" to FrameValue.Ratio(box.right), "top" to FrameValue.Ratio(box.top),
    ))

    /**
     * C#'taki `Math.Round(value, digits)` (double; yarımlar çifte): değer 10^digits ile çarpılır, yuvarlanır, bölünür.
     * Menü yükünün sayıları ve `chat` olayının `line` alanı böyle yuvarlanır.
     */
    fun round(value: Double, digits: Int): Double {
        if (kotlin.math.abs(value) >= 1e16 || digits <= 0) return if (digits == 0) Math.rint(value) else value
        var power = 1.0
        repeat(digits) { power *= 10 }
        return Math.rint(value * power) / power
    }

    private fun numbers(values: List<Double>): FrameValue = FrameValue.Array(values.map { FrameValue.Number(it) })

    private fun string(text: String) = FrameValue.Text(text)

    // screen

    /**
     * "Ekranı çevir" sonucunun bir yazısı (Windows: ScreenTranslation.Item): kaynağı, çevirisi, yeri ve tipik satır
     * yüksekliği (ekrana oranla). Çeviri birden çok satırsa parça parça (`paragraphs`) gösterilir.
     */
    data class ScreenItem(val source: String, val translation: String, val box: TextBox, val lineHeight: Double) {
        val paragraphs: Boolean get() = translation.contains('\n')
    }

    /**
     * "Ekranı çevir" sonuçları (`screen` olayı): her çeviri yazının yeri (`box`), tipik satır yüksekliği (`line`) ve çok
     * parçalıysa `paragraphs` ile gider. TV öncekinin yerine bunları koyar.
     */
    fun screen(items: List<ScreenItem>, durationMs: Int): String {
        val list = items.map { item ->
            val json = linkedMapOf<String, FrameValue>("box" to box(item.box), "line" to FrameValue.Ratio(item.lineHeight), "text" to string(item.translation))
            if (item.paragraphs) json["paragraphs"] = FrameValue.Bool(true)
            FrameValue.Object(json)
        }
        return frame("screen", mapOf("duration" to FrameValue.Integer(durationMs.toLong()), "items" to FrameValue.Array(list)))
    }

    /** TV'deki "ekranı çevir" çevirilerini kaldırır (altyazıya dokunmaz). */
    val SCREEN_CLEAR: String = frame("screen-clear")

    // phone

    /**
     * Telefon panelinin bir parçası (başlık, bölüm, liste satırı, gelen ya da giden mesaj): türü, çevirisi, gönderen,
     * telefondaki yeri, zemin ve yazı rengi, gönderenin resmi (görüntü adresi; yoksa boş).
     */
    data class PhonePanelPiece(val kind: String, val text: String, val name: String? = null, val box: TextBox, val background: String,
        val foreground: String, val avatar: String? = null)

    /**
     * `phone` olayı (TV 1.0.21+; Windows'taki SendPhone ile aynı alanlar): telefon ekranının yeri (`screen`), panelin
     * açılacağı yan (telefon sağdaysa sol), ekranın zemin ve yazı rengi, `style: "column"` (panel ekranın kenarında tam boy
     * sütun) ve parçalar. [screen] null ise panel kalkar.
     */
    fun phone(screen: TextBox?, pieces: List<PhonePanelPiece>, background: String? = null, foreground: String? = null,
        column: Boolean = false): String {
        val json = LinkedHashMap<String, FrameValue>()
        if (screen != null) {
            json["screen"] = box(screen)
            json["side"] = string(if (screen.left + screen.right > 1) "left" else "right")
            if (background != null) json["bg"] = string(background)
            if (foreground != null) json["fg"] = string(foreground)
            if (column) json["style"] = string("column")
            json["pieces"] = FrameValue.Array(pieces.map { piece ->
                FrameValue.Object(mapOf("kind" to string(piece.kind), "text" to string(piece.text), "name" to string(piece.name ?: ""),
                    "box" to box(piece.box), "bg" to string(piece.background), "fg" to string(piece.foreground),
                    "avatar" to string(piece.avatar ?: "")))
            })
        }
        return frame("phone", json)
    }

    /** Telefon panelini (`phone` olayı) çizen ilk TV uygulaması sürümü. */
    val PHONE_TV_VERSION: List<Int> = listOf(1, 0, 21)

    // chat

    /**
     * Telefon bildirimi balonu (`chat` olayı): gönderen (`sender`; yoksa boş), çeviri, bildirimin yeri, oyundaki zemin ve
     * yazı rengi, satır yüksekliği (dört basamağa yuvarlanır, kısılmaz), gönderenin resmi (`avatar`) ve bildirimin işareti
     * (`badge`; görüntü adresi). Boş metin balonu kaldırır.
     */
    fun chat(sender: String?, text: String, box: TextBox?, background: String?, foreground: String?, lineHeight: Double? = null,
        avatar: String? = null, badge: String? = null): String {
        val json = linkedMapOf<String, FrameValue>("text" to string(text), "sender" to string(sender ?: ""))
        if (box != null) json["box"] = EventFrames.box(box)
        if (background != null) json["bg"] = string(background)
        if (foreground != null) json["fg"] = string(foreground)
        if (lineHeight != null) json["line"] = FrameValue.Number(round(lineHeight, 4))
        if (avatar != null) json["avatar"] = string(avatar)
        if (badge != null) json["badge"] = string(badge)
        return frame("chat", json)
    }

    // hints

    /** Tuş ipuçlarının çevirileri (`hints` olayı): metin, yer ve `above` ([ButtonHint.above]). */
    fun hints(hints: List<ButtonHint>): String = frame("hints", mapOf("items" to FrameValue.Array(hints.map { hint ->
        FrameValue.Object(mapOf("text" to string(hint.text), "box" to box(hint.box), "above" to FrameValue.Bool(hint.above)))
    })))

    // speakers

    /**
     * Konuşmacıların oyundaki renkleri (`speakers` olayı: ad → "rgb(…)", [SpeakerColor.measure]). Adlar sıralı yazılır
     * (UTF-16 kod birimi sırası; Windows'ta StringComparer.Ordinal: sistemin diline bağlı değil).
     */
    fun speakers(colors: Map<String, String>): String {
        val data = StringBuilder("{\"colors\":{")
        colors.keys.sorted().forEachIndexed { index, name ->
            if (index > 0) data.append(',')
            FrameValue.quote(name, data)
            data.append(':')
            FrameValue.quote(colors.getValue(name), data)
        }
        data.append("}}")
        return "event: speakers\ndata: $data\n\n"
    }

    // profile

    /**
     * `profile` olayındaki bir alan: profil alanının kimliği, türü ("objective", "help", "phone_message"; profilde yoksa
     * boş) ve ekrandaki yeri (karenin kenarlarına oranla).
     */
    data class ProfileFrameArea(val id: String, val kind: String, val box: TextBox)

    /** Etkin oyun profili (`profile` olayı): kimliği (boş: profil yok) ve alanları. Kutunun sayıları yuvarlanmadan gider. */
    fun profile(id: String?, areas: List<ProfileFrameArea>): String = frame("profile", mapOf(
        "id" to string(id ?: ""),
        "areas" to FrameValue.Array(areas.map { area ->
            FrameValue.Object(mapOf("id" to string(area.id), "kind" to string(area.kind), "box" to FrameValue.Object(mapOf(
                "left" to FrameValue.Number(area.box.left), "top" to FrameValue.Number(area.box.top),
                "right" to FrameValue.Number(area.box.right), "bottom" to FrameValue.Number(area.box.bottom)))))
        }),
    ))

    /** Profilin alanları `profile` olayı için. */
    fun profileAreas(profile: GameProfile?): List<ProfileFrameArea> =
        profile?.areas?.map { ProfileFrameArea(it.id, it.kind, it.region) } ?: emptyList()

    /** Oyun profilini (`profile` olayı) tanıyan ilk TV uygulaması sürümü. */
    val PROFILE_TV_VERSION: List<Int> = listOf(1, 0, 33)

    /** TV uygulaması bu sürümde oyun profilini tanıyor mu (sürüm bildirmeyen eski uygulama: hayır). */
    fun supportsProfile(appVersion: String?): Boolean = version(appVersion, PROFILE_TV_VERSION)

    // menu

    /**
     * Menü olayındaki bir sekme ya da ana liste satırı (GtaMenuWatcher'ın sekme ve liste yükü). [rect]: x, y, genişlik,
     * yükseklik (kareye oranla, yuvarlanmış olarak verilir); [cap]: yazı yüksekliği.
     */
    data class MenuFrameItem(val rect: List<Double>, val background: String, val foreground: String, val text: String,
        val selected: Boolean, val cap: Double) {
        internal val json: FrameValue get() = FrameValue.Object(mapOf("rect" to numbers(rect), "bg" to string(background),
            "fg" to string(foreground), "text" to string(text), "sel" to FrameValue.Bool(selected), "cap" to FrameValue.Number(cap)))
    }

    /**
     * Menü kartının bir satırı: çevirisi, büyük harfli başlık satırı mı (`caps`), simgesi (`icon`, görüntü adresi) ve
     * yüksekliği, değer yazısı (`value`) ve rengi ya da değerin resmi (`valuePic`) ve yüksekliği.
     */
    data class MenuFrameRow(val text: String, val caps: Boolean = false, val icon: String? = null, val iconHeight: Double? = null,
        val value: String? = null, val valueForeground: String? = null, val valuePicture: String? = null, val valueHeight: Double? = null) {
        internal val json: FrameValue get() {
            val json = linkedMapOf<String, FrameValue>("text" to string(text))
            if (caps) json["caps"] = FrameValue.Bool(true)
            if (icon != null) json["icon"] = string(icon)
            if (iconHeight != null) json["iconH"] = FrameValue.Number(iconHeight)
            if (value != null) json["value"] = string(value)
            if (valueForeground != null) json["valueFg"] = string(valueForeground)
            if (valuePicture != null) json["valuePic"] = string(valuePicture)
            if (valueHeight != null) json["valueH"] = FrameValue.Number(valueHeight)
            return FrameValue.Object(json)
        }
    }

    /** Kartın düğme ipucu: yeri ve çevirisi. */
    data class MenuFramePrompt(val rect: List<Double>, val text: String)

    /**
     * Menü kartı (harita işaretinin ya da sekmenin kartı): yeri, satırları, başlık ve satır yazılarının yüksekliği, zemini;
     * varsa üst başlığı (`head`), etiket kartı mı (`label`), kenar rengi ve kalınlığı, resmi (`pic`), kartın altına uzanan
     * alanı (`area`) ve düğme ipuçları (`prompts`; boşsa yazılmaz).
     */
    data class MenuFrameCard(val rect: List<Double>, val rows: List<MenuFrameRow>, val title: String, val titleHeight: Double,
        val text: String, val textHeight: Double, val background: String, val head: String? = null, val label: Boolean = false,
        val border: String? = null, val borderHeight: Double? = null, val picture: String? = null, val area: List<Double>? = null,
        val prompts: List<MenuFramePrompt> = emptyList()) {
        internal val json: FrameValue get() {
            val json = linkedMapOf<String, FrameValue>("rect" to numbers(rect), "rows" to FrameValue.Array(rows.map { it.json }), "title" to string(title),
                "titleH" to FrameValue.Number(titleHeight), "text" to string(text), "textH" to FrameValue.Number(textHeight),
                "bg" to string(background))
            if (head != null) json["head"] = string(head)
            if (label) json["label"] = FrameValue.Bool(true)
            if (border != null) json["border"] = string(border)
            if (borderHeight != null) json["borderH"] = FrameValue.Number(borderHeight)
            if (picture != null) json["pic"] = string(picture)
            if (area != null) json["area"] = numbers(area)
            if (prompts.isNotEmpty()) {
                json["prompts"] = FrameValue.Array(prompts.map { FrameValue.Object(mapOf("rect" to numbers(it.rect), "text" to string(it.text))) })
            }
            return FrameValue.Object(json)
        }
    }

    /**
     * Menü olayının tamamı (Windows'taki GtaMenuWatcher yükü, `kind: "menu"`): sekmeler, kartlar, ana liste (yalnız sekme
     * çubuğu yokken; null ise yazılmaz) ve menünün bütün ekranı kaplayıp kaplamadığı (`full`).
     */
    data class MenuFrame(val tabs: List<MenuFrameItem> = emptyList(), val cards: List<MenuFrameCard> = emptyList(),
        val list: List<MenuFrameItem>? = null, val full: Boolean = false) {
        /** Olayın JSON gövdesi. */
        val members: Map<String, FrameValue> get() {
            val json = linkedMapOf<String, FrameValue>("kind" to string("menu"), "tabs" to FrameValue.Array(tabs.map { it.json }),
                "cards" to FrameValue.Array(cards.map { it.json }), "full" to FrameValue.Bool(full))
            if (list != null) json["list"] = FrameValue.Array(list.map { it.json })
            return json
        }
    }

    /** Oyun menüsünün çevirisi (`menu` olayı; yalnız TV'lere gider). */
    fun menu(menu: MenuFrame): String = frame("menu", menu.members)

    /** TV'deki menü çevirisini kaldırır. */
    val MENU_CLEAR: String = frame("menu-clear")

    /**
     * Menü görüntüsünün sunucudaki adresi: PNG'nin SHA-256'sının ilk 10 baytı ("/menu/<20 hane>.png"); aynı görüntü aynı
     * adreste kalır, TV önbellekten alır.
     */
    fun menuImagePath(png: ByteArray): String =
        "/menu/" + MessageDigest.getInstance("SHA-256").digest(png).take(10).joinToString("") { "%02x".format(it) } + ".png"

    // TV sürümü

    /** TV uygulamasının sürümü (`/events?app=1.0.33`; eski sürümler göndermez: null). */
    fun appVersion(target: String): String? {
        val query = target.split('?', limit = 2).getOrNull(1) ?: return null
        for (pair in query.split('&')) {
            val parts = pair.split('=', limit = 2)
            if (parts.size == 2 && parts[0] == "app") {
                return runCatching { java.net.URLDecoder.decode(parts[1].replace("+", "%2B"), "UTF-8") }.getOrDefault(parts[1])
            }
        }
        return null
    }

    /** Sürüm [minimum]a eşit ya da yeni mi ("1.0.33" ≥ "1.0.21"); okunamayan ya da eksik sürüm eski sayılır. */
    fun version(version: String?, minimum: List<Int>): Boolean {
        version ?: return false
        val parts = version.split('.').filter { it.isNotEmpty() }.map { it.toIntOrNull() }
        if (parts.size < 2 || parts.any { it == null }) return false
        val numbers = parts.map { it!! }
        for (i in 0 until maxOf(numbers.size, minimum.size)) {
            val a = numbers.getOrElse(i) { 0 }
            val b = minimum.getOrElse(i) { 0 }
            if (a != b) return a > b
        }
        return true
    }
}
