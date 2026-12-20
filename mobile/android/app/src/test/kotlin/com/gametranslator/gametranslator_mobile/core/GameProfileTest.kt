// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/**
 * Windows'taki C# kodunun ürettiği deneme vektörleri (windows/tools/EventVectors): event-vectors.json ve
 * profile-vectors.json, test sınıf yolunun kökünde (Swift çekirdeğiyle ortak dosyalar).
 */
internal object EventFixtures {
    private fun load(name: String): JSONObject {
        val stream = EventFixtures::class.java.getResourceAsStream(name) ?: error("$name bulunamadı")
        return JSONObject(stream.use { String(it.readBytes(), Charsets.UTF_8) })
    }

    val events: JSONObject by lazy { load("/event-vectors.json") }
    val rules: JSONObject by lazy { load("/profile-vectors.json") }

    fun list(json: JSONObject, key: String): List<JSONObject> {
        val array = json.getJSONArray(key)
        return (0 until array.length()).map { array.getJSONObject(it) }
    }

    /** Alan yoksa ya da null ise null. */
    fun opt(json: JSONObject, key: String): Any? = if (json.isNull(key)) null else json.get(key)

    fun string(json: JSONObject, key: String): String? = opt(json, key) as? String

    /** Vektördeki sayı (C# "R" biçimli metin ya da JSON sayısı). */
    fun number(value: Any?): Double? = when (value) {
        is String -> value.toDouble()
        is Number -> value.toDouble()
        else -> null
    }

    fun box(value: Any?): TextBox? {
        val array = value as? JSONArray ?: return null
        if (array.length() != 4) return null
        val v = (0 until 4).map { number(array.get(it)) ?: Double.NaN }
        return TextBox(v[0], v[1], v[2], v[3])
    }

    fun reading(value: Any?): List<TextLine> {
        val array = value as? JSONArray ?: return emptyList()
        return (0 until array.length()).map { i ->
            val line = array.getJSONObject(i)
            TextLine(string(line, "text") ?: "", box(opt(line, "box")))
        }
    }

    /** Okumanın karşılaştırma biçimi. */
    fun lines(reading: List<TextLine>): List<String> = reading.map { line ->
        "${line.text} @ " + (line.box?.let { "${it.left},${it.top},${it.right},${it.bottom}" } ?: "nil")
    }

    fun lines(value: Any?): List<String> = lines(reading(value))

    fun strings(value: Any?): List<String>? {
        val array = value as? JSONArray ?: return null
        return (0 until array.length()).map { array.getString(it) }
    }

    fun stringMap(value: Any?): Map<String, String>? {
        val json = value as? JSONObject ?: return null
        val map = LinkedHashMap<String, String>()
        for (key in json.keys()) map[key] = json.getString(key)
        return map
    }

    /** Windows'taki gömülü profiller (bilgisayar uygulamasının dosyaları). */
    fun loadBuiltinProfiles() {
        val directory = File(System.getProperty("gametranslator.profiles") ?: "../../../windows/src/GameTranslator.Core/Resources/profiles")
        val files = directory.listFiles { f -> f.name.endsWith(".json") }!!.map { it.name to it.readBytes() }
        GameProfiles.load(files)
    }
}

/** Oyun profilleri, sahne yazısı, GTA 6 yazı kuralları ve konuşmacı rengi Windows'la aynı kararı verir. */
class GameProfileTest {
    init {
        EventFixtures.loadBuiltinProfiles()
    }

    private fun region(json: Any?): TextBox? {
        val o = json as? JSONObject ?: return null
        return TextBox(o.getDouble("left"), o.getDouble("top"), o.getDouble("right"), o.getDouble("bottom"))
    }

    private fun check(profile: GameProfile, expected: JSONObject) {
        val message = expected.toString()
        assertEquals(message, expected.getString("id"), profile.id)
        assertEquals(message, expected.getString("name"), profile.name)
        val detect = expected.optJSONObject("detect") ?: expected
        assertEquals(message, EventFixtures.strings(detect.opt("names")), profile.detect.names)
        assertEquals(message, EventFixtures.strings(detect.opt("windowTitles")), profile.detect.windowTitles)
        assertEquals(message, EventFixtures.strings(EventFixtures.opt(detect, "packs")), profile.detect.packs)
        val areas = expected.optJSONArray("areas") ?: JSONArray()
        assertEquals(message, areas.length(), profile.areas.size)
        profile.areas.forEachIndexed { i, area ->
            val json = areas.getJSONObject(i)
            assertEquals(message, json.getString("id"), area.id)
            assertEquals(message, json.getString("kind"), area.kind)
            assertEquals(message, region(json.get("region")), area.region)
        }
        val timing = expected.optJSONObject("timing") ?: expected
        assertEquals(message, timing.getInt("stableMs"), profile.timing.stableMs)
        assertEquals(message, timing.getInt("clearMs"), profile.timing.clearMs)
        val subtitle = EventFixtures.opt(expected, "subtitle") as? JSONObject
        if (subtitle != null) {
            assertEquals(message, subtitle.getBoolean("auto"), profile.subtitle?.auto)
            assertEquals(message, region(EventFixtures.opt(subtitle, "region")), profile.subtitle?.region)
        } else {
            assertNull(message, profile.subtitle)
        }
        assertEquals(message, EventFixtures.stringMap(EventFixtures.opt(expected, "speakerRoles")), profile.speakerRoles)
    }

    @Test
    fun builtinProfilesMatchWindows() {
        val expected = EventFixtures.list(EventFixtures.rules, "profiles")
        assertEquals(expected.size, GameProfiles.builtin.size)
        GameProfiles.builtin.zip(expected).forEach { (profile, json) -> check(profile, json) }
        // Konuşmacı rolleri JSON'daki sırayla tutulur (Windows'taki gibi).
        val gta6 = GameProfiles.find("gta6")!!
        assertEquals("Local", gta6.speakerRoles!!.keys.first())
    }

    @Test
    fun parseIgnoresCaseAndFillsDefaults() {
        for (vector in EventFixtures.list(EventFixtures.rules, "parse")) {
            val profile = GameProfiles.parse(vector.getString("json").toByteArray())
            assertNotNull(vector.toString(), profile)
            check(profile!!, vector)
        }
        assertNull(GameProfiles.parse("{\"name\":\"x\"}".toByteArray()))
        assertNull(GameProfiles.parse("bozuk".toByteArray()))
    }

    @Test
    fun detection() {
        val rules = EventFixtures.rules
        for (vector in EventFixtures.list(rules, "match")) {
            val game = EventFixtures.string(vector, "name")?.let { RunningGame("PPSA01234", it) }
            assertEquals(vector.toString(), EventFixtures.string(vector, "id"), GameProfiles.match(game, EventFixtures.string(vector, "title"))?.id)
        }
        for (vector in EventFixtures.list(rules, "matchPack")) {
            assertEquals(vector.toString(), EventFixtures.string(vector, "id"), GameProfiles.matchPack(EventFixtures.string(vector, "pack"))?.id)
        }
        for (vector in EventFixtures.list(rules, "find")) {
            assertEquals(vector.toString(), EventFixtures.string(vector, "id"), GameProfiles.find(EventFixtures.string(vector, "key"))?.id)
        }
    }

    @Test
    fun speakerRoles() {
        val gta6 = GameProfiles.find("gta6")!!
        for (vector in EventFixtures.list(EventFixtures.rules, "speakerRole")) {
            assertEquals(vector.toString(), EventFixtures.string(vector, "role"), gta6.speakerRole(vector.getString("label")))
        }
    }

    @Test
    fun continuationTranslatorUsesTheSpeakerRole() {
        val gta6 = GameProfiles.find("gta6")!!
        val translator = ContinuationTranslator(object : TextTranslator {
            override fun translate(text: String): String = "[$text]"
        })
        translator.speakerRole = gta6::speakerRole
        assertEquals("POLİS: [Stop right there.]", translator.translate("COP: Stop right there."))
        assertEquals("Lucia: [Let's go.]", translator.translate("Lucia: Let's go."))
    }

    @Test
    fun sceneText() {
        val rules = EventFixtures.rules
        for (vector in EventFixtures.list(rules, "sceneScore")) {
            val text = vector.getString("text")
            val x = EventFixtures.number(EventFixtures.opt(vector, "x"))
            assertEquals(vector.toString(), vector.getInt("score"), SceneText.score(text, x))
            assertEquals(vector.toString(), vector.getBoolean("scene"), SceneText.isScene(text, x))
        }
        for (vector in EventFixtures.list(rules, "sceneWithout")) {
            val result = SceneText.without(EventFixtures.reading(vector.get("reading")), EventFixtures.box(vector.get("area"))!!)
            assertEquals(vector.toString(), EventFixtures.lines(vector.get("result")), EventFixtures.lines(result))
        }
    }

    @Test
    fun gta6Text() {
        val rules = EventFixtures.rules
        for (vector in EventFixtures.list(rules, "directions")) {
            assertEquals(vector.toString(), vector.getBoolean("result"), Gta6Text.isDirections(vector.getString("text")))
        }
        for (vector in EventFixtures.list(rules, "cardNoise")) {
            assertEquals(vector.toString(), vector.getBoolean("result"), Gta6Text.isMessageCardNoise(vector.getString("text")))
        }
        for (vector in EventFixtures.list(rules, "leadingIcon")) {
            assertEquals(vector.toString(), vector.getString("result"), Gta6Text.withoutLeadingIcon(vector.getString("text")))
        }
        for (vector in EventFixtures.list(rules, "callCard")) {
            assertEquals(vector.toString(), vector.getBoolean("result"), Gta6Text.isCallCard(EventFixtures.reading(vector.get("reading"))))
        }
        for (vector in EventFixtures.list(rules, "senderName")) {
            assertEquals(vector.toString(), vector.getBoolean("result"), Gta6Text.isSenderName(vector.getString("text")))
        }
        for (vector in EventFixtures.list(rules, "tipBlock")) {
            val result = Gta6Text.tipBlock(EventFixtures.reading(vector.get("reading")))
            assertEquals(vector.toString(), EventFixtures.lines(vector.get("result")), EventFixtures.lines(result))
        }
    }

    @Test
    fun speakerLineAndHeadings() {
        val rules = EventFixtures.rules
        for (vector in EventFixtures.list(rules, "speakerLine")) {
            val result = ReadingLines.withSpeakerLine(EventFixtures.reading(vector.get("reading")))
            assertEquals(vector.toString(), EventFixtures.lines(vector.get("result")), EventFixtures.lines(result))
        }
        for (vector in EventFixtures.list(rules, "headings")) {
            val result = ReadingLines.withoutHeadings(EventFixtures.reading(vector.get("reading")))
            assertEquals(vector.toString(), EventFixtures.lines(vector.get("result")), EventFixtures.lines(result))
        }
    }

    /** Paketteki satır noktalamayla bitmese de ilk karede çevrilir (Windows: SubtitleStabilizer.Known). */
    @Test
    fun knownLineGoesOnTheFirstFrame() {
        for (vector in EventFixtures.list(EventFixtures.rules, "knownLine")) {
            val pack = EventFixtures.strings(vector.get("pack"))!!.toSet()
            val stabilizer = SubtitleStabilizer(clock = { 1000L })
            stabilizer.known = { it in pack }
            val action = stabilizer.feed(vector.getString("text"))
            when (EventFixtures.string(vector, "action")) {
                "translate" -> assertEquals(vector.toString(), StabilizerAction.translate(vector.getString("sent")), action)
                else -> assertEquals(vector.toString(), StabilizerAction.None, action)
            }
        }
        // Paket araması hata verirse satır pakette sayılmaz.
        val failing = SubtitleStabilizer(clock = { 1000L })
        failing.known = { error("paket") }
        assertEquals(StabilizerAction.None, failing.feed("We need to talk about Jason"))
    }

    @Test
    fun speakerColorMeasure() {
        val rules = EventFixtures.rules
        for (vector in EventFixtures.list(rules, "speakerColor")) {
            val color = SpeakerColor.measure(draw(vector.getJSONObject("frame")), EventFixtures.box(vector.get("line"))!!, vector.getString("text"))
            assertEquals(vector.getString("text"), EventFixtures.string(vector, "color"), color)
        }
        for (vector in EventFixtures.list(rules, "speakerColorSimilar")) {
            assertEquals(vector.toString(), vector.getBoolean("similar"), SpeakerColor.similar(vector.getString("a"), vector.getString("b")))
        }
        assertFalse(SpeakerColor.similar("rgb(1, 2)", "rgb(1, 2, 3)"))
        assertTrue(SpeakerColor.similar("rgb(1, 2, 3)", "rgb(41, 2, 3)"))
    }

    /** Vektördeki kare tarifi: genişlik, yükseklik, zemin ve sırayla boyanan dikdörtgenler [x, y, w, h, r, g, b]. */
    private fun draw(json: JSONObject): PixelImage {
        val width = json.getInt("width")
        val height = json.getInt("height")
        val background = json.getJSONArray("background")
        val image = PixelImage(width, height)
        fun fill(x0: Int, y0: Int, w: Int, h: Int, r: Int, g: Int, b: Int) {
            for (y in maxOf(0, y0) until minOf(height, y0 + h)) for (x in maxOf(0, x0) until minOf(width, x0 + w)) image.set(x, y, r, g, b)
        }
        fill(0, 0, width, height, background.getInt(0), background.getInt(1), background.getInt(2))
        val rects = json.getJSONArray("rects")
        for (i in 0 until rects.length()) {
            val r = rects.getJSONArray(i)
            fill(r.getInt(0), r.getInt(1), r.getInt(2), r.getInt(3), r.getInt(4), r.getInt(5), r.getInt(6))
        }
        return image
    }
}
