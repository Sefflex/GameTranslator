// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.BufferedReader
import java.io.File
import java.io.InputStreamReader
import java.net.HttpURLConnection
import java.net.Socket
import java.net.URL

/**
 * GTA 6 ve oyun profili olaylarının SSE çerçeveleri, Windows'taki SubtitleServer'ın bir TV bağlantısına yazdığıyla birebir
 * aynı (vektörler: event-vectors.json, windows/tools/EventVectors).
 */
class GtaEventFramesTest {
    private val events = EventFixtures.events

    private fun objects(value: Any?): List<JSONObject> {
        val array = value as? JSONArray ?: return emptyList()
        return (0 until array.length()).map { array.getJSONObject(it) }
    }

    @Test
    fun numbersAndTextAreWrittenLikeWindows() {
        for (vector in EventFixtures.list(events, "ratios")) {
            assertEquals(vector.toString(), vector.getString("text"), FrameValue.ratioText(vector.getString("value").toDouble()))
        }
        for (vector in EventFixtures.list(events, "numbers")) {
            assertEquals(vector.toString(), vector.getString("text"), FrameValue.numberText(vector.getString("value").toDouble()))
        }
        for (vector in EventFixtures.list(events, "strings")) {
            assertEquals(vector.toString(), vector.getString("text"), FrameValue.Text(vector.getString("value")).json)
        }
        for (vector in EventFixtures.list(events, "round4")) {
            val rounded = EventFrames.round(vector.getString("value").toDouble(), 4)
            assertEquals(vector.toString(), vector.getString("text"), FrameValue.numberText(rounded))
        }
    }

    @Test
    fun chat() {
        for (vector in EventFixtures.list(events, "chat")) {
            val frame = EventFrames.chat(EventFixtures.string(vector, "sender"), vector.getString("text"), EventFixtures.box(EventFixtures.opt(vector, "box")),
                EventFixtures.string(vector, "bg"), EventFixtures.string(vector, "fg"), EventFixtures.number(EventFixtures.opt(vector, "line")),
                EventFixtures.string(vector, "avatar"), EventFixtures.string(vector, "badge"))
            assertEquals(vector.getString("frame"), frame)
        }
    }

    @Test
    fun hints() {
        for (vector in EventFixtures.list(events, "hints")) {
            val hints = objects(EventFixtures.opt(vector, "items")).map {
                ButtonHint(it.getString("text"), EventFixtures.box(it.get("box"))!!, it.getBoolean("above"))
            }
            assertEquals(vector.getString("frame"), EventFrames.hints(hints))
        }
    }

    @Test
    fun speakers() {
        for (vector in EventFixtures.list(events, "speakers")) {
            assertEquals(vector.getString("frame"), EventFrames.speakers(EventFixtures.stringMap(EventFixtures.opt(vector, "colors")) ?: emptyMap()))
        }
    }

    @Test
    fun profile() {
        for (vector in EventFixtures.list(events, "profile")) {
            val areas = objects(EventFixtures.opt(vector, "areas")).map {
                EventFrames.ProfileFrameArea(it.getString("id"), it.getString("kind"), EventFixtures.box(it.get("box"))!!)
            }
            assertEquals(vector.getString("frame"), EventFrames.profile(EventFixtures.string(vector, "id"), areas))
        }
        // Profili gösteren bölgeler gömülü profille aynı.
        EventFixtures.loadBuiltinProfiles()
        val gta6 = GameProfiles.find("gta6")!!
        val first = EventFixtures.list(events, "profile").first()
        assertEquals(first.getString("frame"), EventFrames.profile(gta6.id, EventFrames.profileAreas(gta6)))
        assertTrue(EventFrames.supportsProfile("1.0.33"))
        assertFalse(EventFrames.supportsProfile("1.0.32"))
        assertFalse(EventFrames.supportsProfile(null))
    }

    @Test
    fun menu() {
        for (vector in EventFixtures.list(events, "menu")) {
            val json = vector.getJSONObject("menu")
            val menu = EventFrames.MenuFrame(items(EventFixtures.opt(json, "tabs")) ?: emptyList(), objects(EventFixtures.opt(json, "cards")).map(::card),
                items(EventFixtures.opt(json, "list")), json.getBoolean("full"))
            assertEquals(vector.getString("frame"), EventFrames.menu(menu))
        }
        assertEquals(events.getString("menuClear"), EventFrames.MENU_CLEAR)
        val digest = java.security.MessageDigest.getInstance("SHA-256").digest("png".toByteArray())
        assertEquals("/menu/" + digest.take(10).joinToString("") { "%02x".format(it) } + ".png", EventFrames.menuImagePath("png".toByteArray()))
    }

    /** Menü izleyicisinin yükü (MenuOverlay) olaya çevrilince kendi JSON'uyla aynı gövdeyi verir. */
    @Test
    fun menuOverlayBecomesTheSameMenuEvent() {
        val overlay = MenuOverlay(
            tabs = listOf(MenuOverlayItem(listOf(0.1, 0.02, 0.08, 0.03), "#ffffff", "#000000", "HARİTA", true, 0.0267)),
            cards = listOf(MenuOverlayCard(listOf(0.6, 0.3, 0.25, 0.2), listOf(MenuOverlayRow("Şimdi öde", caps = true, value = "$1E-05", valueH = 0.012)),
                "BAŞLIK \"x\"", 0.03, "Açıklama 😀", 0.02, "#101010", label = true, prompts = listOf(MenuOverlayPrompt(listOf(0.7, 0.5, 0.1, 0.02), "SEÇ")))),
            list = null, full = false)
        assertEquals("event: menu\ndata: ${overlay.json()}\n\n", EventFrames.menu(MenuOverlayFrame.from(overlay)))
    }

    @Test
    fun styleCarriesTheArabicFont() {
        val fonts = File(System.getProperty("gametranslator.fonts") ?: "../../../windows/src/GameTranslator.Core/Resources/fonts")
        val arabic = SubtitleServer.fontPathOf(File(fonts, "NotoNaskhArabic.ttf").readBytes())
        val quicksand = SubtitleServer.fontPathOf(File(fonts, "Quicksand-Bold.ttf").readBytes())
        for (vector in EventFixtures.list(events, "style")) {
            val style = SubtitleStyle(fontSize = vector.getInt("fontSize"), placement = vector.getString("placement"),
                textColor = vector.getString("textColor"), speakerColor = vector.getBoolean("speakerColor"), font = vector.getString("font"))
            val fontUrl = if (SubtitleServer.fontFamily(style.font) == null) "" else quicksand
            assertEquals(vector.getString("frame"), SubtitleServer.styleFrame(style, fontUrl, arabic))
        }
    }

    private fun numbers(value: Any?): List<Double>? {
        val array = value as? JSONArray ?: return null
        return (0 until array.length()).map { EventFixtures.number(array.get(it))!! }
    }

    private fun items(value: Any?): List<EventFrames.MenuFrameItem>? {
        if (value !is JSONArray) return null
        return objects(value).map {
            EventFrames.MenuFrameItem(numbers(it.get("rect"))!!, it.getString("bg"), it.getString("fg"), it.getString("text"),
                it.getBoolean("sel"), EventFixtures.number(it.get("cap"))!!)
        }
    }

    private fun card(json: JSONObject): EventFrames.MenuFrameCard {
        val rows = objects(EventFixtures.opt(json, "rows")).map { row ->
            EventFrames.MenuFrameRow(row.getString("text"), EventFixtures.opt(row, "caps") as? Boolean ?: false, EventFixtures.string(row, "icon"),
                EventFixtures.number(EventFixtures.opt(row, "iconH")), EventFixtures.string(row, "value"), EventFixtures.string(row, "valueFg"),
                EventFixtures.string(row, "valuePic"), EventFixtures.number(EventFixtures.opt(row, "valueH")))
        }
        val prompts = objects(EventFixtures.opt(json, "prompts")).map { EventFrames.MenuFramePrompt(numbers(it.get("rect"))!!, it.getString("text")) }
        return EventFrames.MenuFrameCard(numbers(json.get("rect"))!!, rows, json.getString("title"), EventFixtures.number(json.get("titleH"))!!,
            json.getString("text"), EventFixtures.number(json.get("textH"))!!, json.getString("bg"), EventFixtures.string(json, "head"),
            EventFixtures.opt(json, "label") as? Boolean ?: false, EventFixtures.string(json, "border"),
            EventFixtures.number(EventFixtures.opt(json, "borderH")), EventFixtures.string(json, "pic"), numbers(EventFixtures.opt(json, "area")), prompts)
    }
}

/**
 * Sunucunun kendisi: aynı ipucu, renk ve profil ikinci kez gönderilmez; profil ve renkler yeni bağlanan ekrana, açık menü
 * yeni bağlanan TV'ye de gider; TV sürümü `/events?app=` ile alınır.
 */
class GtaEventServerTest {
    private fun waitUntil(timeoutMs: Long = 3000, condition: () -> Boolean) {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (!condition()) {
            check(System.currentTimeMillis() < deadline) { "Koşul zamanında sağlanmadı" }
            Thread.sleep(20)
        }
    }

    private class Stream(port: Int, target: String) : AutoCloseable {
        private val socket = Socket("127.0.0.1", port).apply { soTimeout = 5000 }
        private val reader: BufferedReader

        init {
            socket.getOutputStream().apply { write("GET $target HTTP/1.1\r\nHost: x\r\n\r\n".toByteArray()); flush() }
            reader = BufferedReader(InputStreamReader(socket.getInputStream(), Charsets.UTF_8))
        }

        /** Akıştan [count] olay çerçevesi ("event: …\ndata: …\n\n"); ping atlanır. */
        fun frames(count: Int): List<String> {
            val frames = ArrayList<String>()
            var event: String? = null
            while (frames.size < count) {
                val line = reader.readLine() ?: break
                if (line.startsWith("event: ")) {
                    event = line
                } else if (line.startsWith("data: ") && event != null) {
                    val current = event
                    event = null
                    if (current == "event: ping") continue
                    frames.add("$current\n$line\n\n")
                }
            }
            return frames
        }

        override fun close() = socket.close()
    }

    @Test
    fun repeatedEventsAreSentOnce() {
        val server = SubtitleServer(port = 0)
        val port = server.start()
        try {
            Stream(port, "/events?app=1.0.40").use { stream ->
                waitUntil { server.connectedClients == 1 }
                assertEquals(listOf<String?>("1.0.40"), server.tvAppVersions)
                val hints = listOf(ButtonHint("GERİ", TextBox(0.8, 0.9, 0.9, 0.95)))
                server.sendHints(hints)
                server.sendHints(hints)
                server.sendProfile("gta6", emptyList())
                server.sendProfile("gta6", emptyList())
                server.sendSpeakerColors(mapOf("Lucia" to "rgb(1, 2, 3)"))
                server.sendSpeakerColors(mapOf("Lucia" to "rgb(1, 2, 3)"))
                server.sendHints(emptyList())
                server.sendHints(hints)
                val expected = EventFixtures.events.getJSONArray("repeats").let { a -> (0 until a.length()).map { a.getString(it) } }
                assertEquals(expected, stream.frames(5))
            }
        } finally {
            server.stop()
        }
    }

    @Test
    fun newClientGetsProfileSpeakersAndOpenMenu() {
        val server = SubtitleServer(port = 0)
        val port = server.start()
        try {
            server.sendProfile("gta6", emptyList())
            server.sendSpeakerColors(mapOf("Lucia" to "rgb(1, 2, 3)"))
            val menu = EventFrames.MenuFrame(list = listOf(EventFrames.MenuFrameItem(listOf(0.1, 0.2, 0.3, 0.04), "#ffffff", "#000000", "HARİTA", true, 0.04)))
            server.sendMenu(menu)
            Stream(port, "/events").use { stream ->
                assertEquals(listOf(EventFrames.profile("gta6", emptyList()), EventFrames.speakers(mapOf("Lucia" to "rgb(1, 2, 3)")), EventFrames.menu(menu)),
                    stream.frames(3))
                waitUntil { server.connectedClients == 1 }
                // Sürüm bildirmeyen eski TV uygulaması.
                assertEquals(listOf<String?>(null), server.tvAppVersions)
                server.clearMenu()
                assertEquals(listOf(EventFrames.MENU_CLEAR), stream.frames(1))
            }
            // İzleyici (OBS, ikinci ekran) menüyü almaz, TV sayılmaz.
            Stream(port, "/events?viewer=obs&app=1.0.40").use { viewer ->
                assertEquals(EventFrames.profile("gta6", emptyList()), viewer.frames(2)[0])
                server.sendMenu(menu)
                server.sendScreen(listOf(EventFrames.ScreenItem("Map", "Harita", TextBox(0.1, 0.1, 0.2, 0.2), 0.03)), 5000)
                val next = viewer.frames(1).single()
                assertTrue(next, next.startsWith("event: screen\n"))
                // İzleyici TV sayılmaz (önceki TV bağlantısı kapandı).
                waitUntil { server.connectedClients == 0 }
                assertTrue(server.tvAppVersions.isEmpty())
            }
        } finally {
            server.stop()
        }
    }

    @Test
    fun publishedMenuImageAndArabicFontAreServed() {
        val server = SubtitleServer(port = 0)
        val port = server.start()
        try {
            val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 1, 2, 3)
            val path = server.publishImage(png)
            assertEquals(EventFrames.menuImagePath(png), path)
            val image = URL("http://127.0.0.1:$port$path").openConnection() as HttpURLConnection
            assertEquals(200, image.responseCode)
            assertEquals("image/png", image.contentType)
            assertTrue(png.contentEquals(image.inputStream.readBytes()))

            val font = byteArrayOf(1, 2, 3, 4)
            server.arabicFontFile = font
            server.sendStyle(SubtitleStyle())
            Stream(port, "/events").use { stream ->
                val style = stream.frames(1).single()
                assertTrue(style, style.contains("\"arabicFontUrl\":\"${SubtitleServer.fontPathOf(font)}\""))
            }
            val served = URL("http://127.0.0.1:$port${SubtitleServer.fontPathOf(font)}").openConnection() as HttpURLConnection
            assertTrue(font.contentEquals(served.inputStream.readBytes()))
        } finally {
            server.stop()
        }
    }
}
