// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.util.Base64
import java.util.Locale
import java.util.TreeMap
import java.util.concurrent.Executor
import java.util.zip.GZIPInputStream
import java.util.zip.Inflater

/**
 * GTA 6 menü okumasının Windows'la birebir aynı olduğunu sınar (Mac'teki GtaMenuParityTests.swift'in aynısı):
 * menu-vectors.json, windows/tools/MenuVectors ile Windows çekirdeğinden üretilir (sentetik kareler, sahte yazı
 * tanıyıcının kayıtlı okumaları ve beklenen çıktılar). Yazı tanımaya giden her görüntünün boyutu ve özeti de
 * karşılaştırılır: kırpma, büyütme ve siyah-üstü-beyaz çevirme aynı pikselleri üretmelidir.
 */
class GtaMenuParityTest {
    private val root: JSONObject get() = loaded.first
    private val frames: List<PixelImage> get() = loaded.second

    // Yardımcılar

    /** Sahte tanıyıcının kayıtlı okumalarını sırayla verir; gelen görüntünün boyutu ve özeti kayıttakiyle aynı olmalı. */
    private class ReplayReader(val calls: JSONArray) : RegionReader {
        var index = 0
        val failures = ArrayList<String>()

        override fun read(image: PixelImage): RegionReading {
            if (index >= calls.length()) {
                failures.add("fazladan okuma #$index (${image.width}×${image.height})")
                index++
                return RegionReading(emptyList())
            }
            val call = calls.getJSONObject(index)
            index++
            val expected = "${call.getInt("w")}×${call.getInt("h")} ${call.getString("hash")}"
            val actual = "${image.width}×${image.height} ${hash(image)}"
            if (expected != actual) failures.add("okuma #${index - 1}: beklenen $expected, gelen $actual")
            val lines = call.getJSONArray("lines")
            return RegionReading((0 until lines.length()).map { i ->
                val line = lines.getJSONObject(i)
                val box = line.getJSONArray("box")
                TextLine(line.getString("text"), TextBox(box.getDouble(0), box.getDouble(1), box.getDouble(2), box.getDouble(3)))
            })
        }
    }

    private fun rect(r: PixelRect?): Any? = r?.let { listOf(it.x, it.y, it.w, it.h).map(Int::toDouble) }

    private fun color(c: Rgb?): Any? = c?.let { listOf(it.r, it.g, it.b).map(Int::toDouble) }

    private fun box(b: MenuBox?): Any? = b?.let {
        mapOf("rect" to rect(it.rect), "line" to color(it.line), "lineHeight" to it.lineHeight.toDouble(), "bg" to color(it.bg), "label" to it.label)
    }

    private fun card(c: MenuCard?): Any? = c?.let {
        mapOf(
            "rect" to rect(it.rect), "border" to color(it.border), "borderHeight" to it.borderHeight.toDouble(), "picture" to rect(it.picture),
            "head" to it.head, "title" to it.title, "label" to it.label, "bg" to color(it.bg), "below" to it.below.toDouble(),
            "rows" to it.rows.map { r ->
                mapOf("text" to r.text, "caps" to r.caps, "icon" to rect(r.icon), "value" to r.value, "valueRect" to rect(r.valueRect),
                    "valueColor" to color(r.valueColor))
            },
        )
    }

    /** Beklenen ve gelen yapılar karşılaştırılır (sayılar Double olarak). */
    private fun same(actual: Any?, expected: Any?, message: String) {
        val a = normalize(actual)
        val e = normalize(expected)
        if (a != e) fail("$message\n  beklenen: $e\n  gelen:    $a")
    }

    // Denemeler

    @Test
    fun visionMatchesWindows() {
        val vectors = root.getJSONArray("vision")
        assertEquals(frames.size, vectors.length())
        for (v in objects(vectors)) {
            val i = v.getInt("frame")
            val frame = frames[i]
            val bar = GtaMenuVision.hubBar(frame)?.let { mapOf("words" to it.words.map { w -> rect(w) }, "selected" to it.selected.toDouble()) }
            same(bar, v.get("hubBar"), "kare $i sekme çubuğu")
            assertEquals("kare $i harita simgeleri", v.getInt("mapIcons"), GtaMenuVision.mapIcons(frame))
            same(box(GtaMenuVision.fixedCard(frame)), v.get("fixedCard"), "kare $i sabit kart")
            same(box(GtaMenuVision.cursorCard(frame)), v.get("cursorCard"), "kare $i imleç kartı")
        }
    }

    @Test
    fun cardReadingMatchesWindows() {
        val vectors = root.getJSONArray("cards")
        assertTrue(vectors.length() > 0)
        for (v in objects(vectors)) {
            val i = v.getInt("frame")
            val kind = v.getString("kind")
            val frame = frames[i]
            val found = (if (kind == "fixed") GtaMenuVision.fixedCard(frame) else GtaMenuVision.cursorCard(frame))
            if (found == null) {
                fail("kare $i $kind: kart bulunamadı")
                continue
            }
            same(box(found), v.get("box"), "kare $i $kind kutu")
            val replay = ReplayReader(v.getJSONArray("reader"))
            val reader = GtaPhoneReader(replay)
            same(card(GtaMenuCards.read(frame, reader, found)), v.get("card"), "kare $i $kind kart")
            assertEquals("kare $i $kind ipucu yeri", v.getBoolean("hasPrompts"), GtaMenuCards.hasPrompts(frame, found.rect))
            if (!v.isNull("prompts")) {
                val prompts = GtaMenuCards.readPrompts(frame, reader, found).map { mapOf("text" to it.text, "rect" to rect(it.rect)) }
                same(prompts, v.get("prompts"), "kare $i $kind ipuçları")
            }
            assertEquals("kare $i $kind okumalar", emptyList<String>(), replay.failures)
            assertEquals("kare $i $kind okuma sayısı", replay.calls.length(), replay.index)
        }
    }

    @Test
    fun textHelpersMatchWindows() {
        for (v in objects(root.getJSONArray("texts"))) {
            val text = v.getString("text")
            assertEquals("değer: $text", v.getString("valueText"), GtaMenuCards.valueText(text))
            assertEquals("büyük harf: $text", v.getBoolean("isCaps"), GtaMenuCards.isCaps(text))
            val (request, cut) = GtaMenuWatcher.prepare(text)
            assertEquals("istek: $text", v.getString("prepare"), request)
            assertEquals("kesik: $text", v.getBoolean("cut"), cut)
        }
        val watcher = GtaMenuWatcher(reader = { null }, translator = { null }, pack = { null }, send = {}, clear = {})
        watcher.culture = { TURKISH }
        for (v in objects(root.getJSONArray("uppers"))) {
            assertEquals(v.getString("upper"), watcher.upper(v.getString("translated"), v.getString("en")))
        }
        for (v in objects(root.getJSONArray("templates"))) {
            val template = LineTemplate.strip(v.getString("line"))
            assertEquals(v.getString("plain"), template.plain)
            assertEquals(strings(v.getJSONArray("icons")), template.icons)
            assertEquals(strings(v.getJSONArray("colors")), template.colors)
            assertEquals(v.getString("key"), template.key)
            assertEquals(v.getString("fill"), template.fill(v.getString("translated")))
        }
    }

    @Test
    fun watcherScenariosMatchWindows() {
        val packJson = root.getJSONObject("pack")
        val pack = packJson.keys().asSequence().toList().associateWith { key -> packJson.getString(key) }
        for (scenario in objects(root.getJSONArray("scenarios"))) {
            val name = scenario.getString("name")
            val replay = ReplayReader(scenario.getJSONArray("reader"))
            var time = 0L
            var events = ArrayList<Any?>()
            var notes = ArrayList<String>()
            val watcher = GtaMenuWatcher(
                reader = { replay }, translator = { null }, pack = { pack[it] },
                send = { overlay -> events.add(mapOf("send" to JSONObject(overlay.json()))) },
                clear = { events.add(mapOf("clear" to true)) },
                clock = { time }, publishImage = { pngToken(it) },
                executor = Executor { it.run() }, translationExecutor = Executor { },
            )
            watcher.culture = { TURKISH }
            watcher.note = { notes.add(it) }
            val probes = listOf(
                TextBox(0.45, 0.03, 0.5, 0.05), TextBox(0.1, 0.1, 0.2, 0.15),
                TextBox(0.55, 0.47, 0.6, 0.53), TextBox(0.56, 0.6, 0.6, 0.66),
                TextBox(0.02, 0.2, 0.2, 0.22), TextBox(0.4, 0.9, 0.6, 0.92),
                TextBox(0.8, 0.8, 0.9, 0.9), TextBox(0.05, 0.3, 0.25, 0.32),
            )
            for ((n, step) in objects(scenario.getJSONArray("steps")).withIndex()) {
                time = step.getLong("time")
                events = ArrayList()
                notes = ArrayList()
                val before = replay.index
                watcher.step(frames[step.getInt("frame")])
                val label = "$name adım $n (t=$time)"
                same(events, step.get("events"), "$label olaylar")
                assertEquals("$label kayıt", strings(step.getJSONArray("notes")), notes)
                val covers = step.getJSONArray("covers")
                assertEquals("$label örtü", (0 until covers.length()).map { covers.getBoolean(it) }, probes.map { watcher.covers(it) })
                assertEquals("$label okuma sayısı", step.getInt("readerCalls"), replay.index - before)
            }
            assertEquals("$name okumalar", emptyList<String>(), replay.failures)
            assertEquals("$name okuma sayısı", replay.calls.length(), replay.index)
        }
    }

    @Test
    fun hubRespectsTargetLanguage() {
        val scenario = objects(root.getJSONArray("scenarios")).first { it.getString("name") == "hub" }
        for (language in listOf("ar", "az", "tr-TR")) {
            val replay = ReplayReader(scenario.getJSONArray("reader"))
            var output = emptyList<String>()
            val watcher = GtaMenuWatcher(
                reader = { replay }, translator = { null }, pack = { "اختبار" },
                send = { menu -> output = menu.list.orEmpty().map { it.text } }, clear = {},
                clock = { 0L }, executor = Executor { it.run() }, translationExecutor = Executor { },
            )
            watcher.culture = { Locale.forLanguageTag(language) }
            watcher.feed(frames[8])
            assertEquals(6, output.size)
            assertTrue(language, output.all { (it == "اختبار") == (language != "tr-TR") })
        }
    }

    @Test
    fun hubUsesEngineOnceWithoutPack() {
        val scenario = objects(root.getJSONArray("scenarios")).first { it.getString("name") == "hub" }
        val replay = ReplayReader(scenario.getJSONArray("reader"))
        var output = emptyList<String>()
        val requests = ArrayList<String>()
        var time = 0L
        val engine = MenuTranslator(6) { lines ->
            requests.addAll(lines)
            lines.map { "ترجمة" }
        }
        val watcher = GtaMenuWatcher(
            reader = { replay }, translator = { engine }, pack = { null },
            send = { menu -> output = menu.list.orEmpty().map { it.text } }, clear = {},
            clock = { time }, executor = Executor { it.run() }, translationExecutor = Executor { it.run() },
        )
        watcher.culture = { Locale.forLanguageTag("ar") }
        watcher.feed(frames[8])
        time = 500
        watcher.feed(frames[8])
        assertEquals(List(6) { "ترجمة" }, output)
        assertEquals(6, requests.toSet().size)
        assertEquals(6, requests.size)
        assertEquals(1, replay.index)
    }

    /** `feed`: aralık dolmadan gelen kare atlanır; ilk kare izleyiciyi başlatır; okuyucu menüyü 2,5 sn doğrulamazsa örtü kalkar. */
    @Test
    fun feedThrottlesAndDropsStaleOverlay() {
        val scenario = objects(root.getJSONArray("scenarios")).first { it.getString("name") == "hub" }
        val replay = ReplayReader(scenario.getJSONArray("reader"))
        var time = 0L
        var sent = 0
        var cleared = 0
        val notes = ArrayList<String>()
        val watcher = GtaMenuWatcher(
            reader = { replay }, translator = { null }, pack = { null }, send = { sent++ }, clear = { cleared++ },
            clock = { time }, executor = Executor { it.run() }, translationExecutor = Executor { },
        )
        watcher.note = { notes.add(it) }
        val hub = frames[8]
        watcher.feed(hub)
        assertEquals(1, sent)
        assertEquals(listOf("menü izleyicisi başladı", "menü: ana liste, 6 satır"), notes)
        time = 100
        watcher.feed(hub)
        assertEquals("aralık dolmadan okunmaz", 1, replay.index)
        time = 3000
        watcher.feed(hub)
        assertEquals("doğrulanmayan örtü kalkar", 1, cleared)
        assertTrue(notes.contains("menü: doğrulanmadı, kalktı"))
        assertEquals("kalkan örtü menü hâlâ ekrandaysa yeniden gönderilir", 2, sent)
        watcher.enabled = { false }
        time = 3400
        watcher.feed(hub)
        assertEquals(2, cleared)
    }

    /** Örtü yükü Windows'taki JSON anahtarlarıyla ve sırasıyla yazılır; boş alanlar yükte bulunmaz. */
    @Test
    fun overlayJsonShape() {
        val overlay = MenuOverlay(
            tabs = listOf(MenuOverlayItem(listOf(0.1, 0.2, 0.3, 0.4), "#000000", "#ffffff", "HARİTA", true, 0.0222)),
            cards = listOf(MenuOverlayCard(listOf(0.0, 0.0, 1.0, 1.0), listOf(MenuOverlayRow("Para", value = "$5")), "", 0.0267, "Para", 0.0244, "#1c1c24")),
            list = null, full = true,
        )
        assertEquals(
            """{"cards":[{"bg":"#1c1c24","rect":[0,0,1,1],"rows":[{"text":"Para","value":"$5"}],"text":"Para","textH":0.0244,"title":"","titleH":0.0267}],"full":true,"kind":"menu","tabs":[{"bg":"#000000","cap":0.0222,"fg":"#ffffff","rect":[0.1,0.2,0.3,0.4],"sel":true,"text":"HARİTA"}]}""",
            overlay.json(),
        )
    }

    /** System.Text.Json'ın sayı ve kaçış yazımı (Windows'taki SubtitleServer, UnsafeRelaxedJsonEscaping). */
    @Test
    fun jsonWritesLikeDotNet() {
        assertEquals("0", MenuJson.number(0.0))
        assertEquals("1", MenuJson.number(1.0))
        assertEquals("0.0222", MenuJson.number(0.0222))
        assertEquals("0.0001", MenuJson.number(0.0001))
        assertEquals("1E-05", MenuJson.number(0.00001))
        assertEquals("-0.5", MenuJson.number(-0.5))
        assertEquals("\"Çık \\\"x\\\" \\\\ / <a&b> \\n\\u001F\\u200B\"", MenuJson.string("Çık \"x\" \\ / <a&b> \n\u001F​"))
        assertFalse(MenuJson.string("İ").contains("\\u"))
    }

    companion object {
        private val TURKISH: Locale = Locale.forLanguageTag("tr-TR")

        /** Vektörler ve kareler bir kez yüklenir. */
        private val loaded: Pair<JSONObject, List<PixelImage>> by lazy {
            val text = GtaMenuParityTest::class.java.getResourceAsStream("/menu-vectors.json")!!.use { it.readBytes().toString(Charsets.UTF_8) }
            val root = JSONObject(text)
            val frames = objects(root.getJSONArray("frames")).map { frame ->
                val width = frame.getInt("w")
                val height = frame.getInt("h")
                val raw = GZIPInputStream(Base64.getDecoder().decode(frame.getString("rgb")).inputStream()).use { it.readBytes() }
                assertEquals(width * height * 3, raw.size)
                val pixels = IntArray(width * height) { i ->
                    (0xFF shl 24) or ((raw[i * 3].toInt() and 0xFF) shl 16) or ((raw[i * 3 + 1].toInt() and 0xFF) shl 8) or (raw[i * 3 + 2].toInt() and 0xFF)
                }
                PixelImage(width, height, pixels)
            }
            root to frames
        }

        private fun objects(array: JSONArray): List<JSONObject> = (0 until array.length()).map { array.getJSONObject(it) }

        private fun strings(array: JSONArray): List<String> = (0 until array.length()).map { array.getString(it) }

        /** JSON ve Kotlin yapıları ortak biçime: nesne → sıralı Map, dizi → List, sayı → Double, JSON null → null. */
        private fun normalize(value: Any?): Any? = when (value) {
            null, JSONObject.NULL -> null
            is JSONObject -> TreeMap<String, Any?>().also { map -> for (key in value.keys()) map[key] = normalize(value.get(key)) }
            is JSONArray -> (0 until value.length()).map { normalize(value.get(it)) }
            is Map<*, *> -> TreeMap<String, Any?>().also { map -> for ((k, v) in value) map[k as String] = normalize(v) }
            is List<*> -> value.map { normalize(it) }
            is Number -> value.toDouble()
            else -> value
        }

        /** FNV-1a özeti, piksel başına R, G, B baytları (Windows'taki üreticiyle aynı). */
        fun hash(image: PixelImage): String {
            var hash = -2128831035 // 2166136261
            for (i in 0 until image.width * image.height) {
                val p = image.pixels[i]
                for (shift in intArrayOf(16, 8, 0)) {
                    hash = hash xor ((p shr shift) and 0xFF)
                    hash *= 16777619
                }
            }
            return String.format(Locale.ROOT, "%08x", hash)
        }

        /** PNG'nin boyutu ve açılmış piksel baytlarının özeti (Windows'taki üreticiyle aynı; sıkıştırmadan bağımsız). */
        fun pngToken(png: ByteArray): String {
            fun be(at: Int): Int = ((png[at].toInt() and 0xFF) shl 24) or ((png[at + 1].toInt() and 0xFF) shl 16) or
                ((png[at + 2].toInt() and 0xFF) shl 8) or (png[at + 3].toInt() and 0xFF)
            val idat = ByteArrayOutputStream()
            var at = 8
            while (at < png.size) {
                val length = be(at)
                if (String(png, at + 4, 4, Charsets.US_ASCII) == "IDAT") idat.write(png, at + 8, length)
                at += 12 + length
            }
            val stream = idat.toByteArray()
            val inflater = Inflater(true)
            inflater.setInput(stream, 2, stream.size - 6)
            val raw = ByteArrayOutputStream()
            val buffer = ByteArray(8192)
            while (!inflater.finished()) {
                val n = inflater.inflate(buffer)
                if (n == 0 && (inflater.needsInput() || inflater.needsDictionary())) break
                raw.write(buffer, 0, n)
            }
            inflater.end()
            var hash = -2128831035
            for (b in raw.toByteArray()) {
                hash = hash xor (b.toInt() and 0xFF)
                hash *= 16777619
            }
            return "png:${be(16)}x${be(20)}:" + String.format(Locale.ROOT, "%08x", hash)
        }
    }
}
