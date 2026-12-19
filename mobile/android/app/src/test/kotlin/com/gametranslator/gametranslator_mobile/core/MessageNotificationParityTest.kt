// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.util.Locale
import java.util.zip.CRC32
import java.util.zip.Inflater

/**
 * GTA 6 telefon bildirim kartının (MessageNotification, NotificationTracker, FramePng, MessageCard, MessageCardWatch)
 * Windows'la (C#) birebir aynı sonucu verdiğinin denemesi (Swift: MessageNotificationParityTests). Vektörler
 * windows/tools/ChatVectors ile Windows kodundan üretilir (chat-vectors.json): sentetik kareler çizim komutlarıyla
 * (PhoneParityTest'in çizeriyle), sahte okumalar elle verilir. PNG'ler çözülüp piksellerinin özetiyle karşılaştırılır.
 */
class MessageNotificationParityTest {
    @Test
    fun framesAreRebuiltExactly() {
        for (frame in P.objects(vectors.getJSONArray("frames"))) {
            assertEquals(frame.getString("id"), frame.getString("hash"), P.hash(frames.getValue(frame.getString("id"))))
        }
        assertTrue(frames.size > 60)
    }

    @Test
    fun bubbleLightOnEveryColor() {
        val grid = vectors.getJSONObject("lightGrid")
        var h = FNV_OFFSET
        var count = 0
        for (r in 0 until 256) for (g in 0 until 256) for (b in 0 until 256) {
            val light = MessageNotification.isBubbleLight(r, g, b)
            if (light) count++
            h = h xor (if (light) 1L else 0L)
            h *= FNV_PRIME
        }
        assertEquals(grid.getInt("count"), count)
        assertEquals(grid.getString("hash"), String.format(Locale.ROOT, "%016x", h))
    }

    /** Kartın yeri, renkleri, işaretleri ve işaretlerin PNG'si. */
    @Test
    fun findColorsAndBadges() {
        var found = 0
        var badges = 0
        for (item in P.objects(vectors.getJSONArray("finds"))) {
            val id = item.getString("frame")
            val image = frames.getValue(id)
            val box = MessageNotification.find(image)
            assertEquals("$id kart", P.describe(P.box(item.get("box"))), P.describe(box))
            if (box != null) found++
            for (check in P.objects(item.getJSONArray("checks"))) {
                val region = P.box(check.get("box"))!!
                val colors = MessageNotification.colors(image, region)
                assertEquals("$id zemin", check.getString("background"), colors.background)
                assertEquals("$id yazı", check.getString("foreground"), colors.foreground)
                for (expected in P.objects(check.getJSONArray("badges"))) {
                    val nameBottom = P.double(expected.get("nameBottom"))
                    val badge = MessageNotification.badge(image, region, nameBottom)
                    assertEquals("$id işaret $nameBottom", rect(expected.get("rect")), describe(badge))
                    if (badge != null) {
                        badges++
                        assertEquals("$id işaret PNG", png(expected.get("png")), png(FramePng.encode(image, badge)))
                    }
                }
            }
        }
        assertTrue(found > 20)
        assertTrue(badges > 300)
    }

    @Test
    fun neighbourColorThreshold() {
        val original = MessageNotification.similar
        try {
            for (item in P.objects(vectors.getJSONArray("similar"))) {
                MessageNotification.similar = item.getInt("similar")
                val id = item.getString("frame")
                assertEquals("$id eşik ${item.getInt("similar")}", P.describe(P.box(item.get("box"))), P.describe(MessageNotification.find(frames.getValue(id))))
            }
        } finally {
            MessageNotification.similar = original
        }
    }

    @Test
    fun pngRegions() {
        for (item in P.objects(vectors.getJSONArray("pngs"))) {
            val image = frames.getValue(item.getString("frame"))
            val data = FramePng.encode(image, item.getInt("x"), item.getInt("y"), item.getInt("w"), item.getInt("h"))
            assertEquals("$item", png(item.get("png")), png(data))
        }
        val image = frames.getValue("card-360")
        assertTrue(FramePng.dataUrl(image, 0, 0, 4, 4).startsWith("data:image/png;base64,iVBORw0KGgo"))
        assertArrayEquals(ByteArray(0), FramePng.encode(PixelImage(0, 0), 0, 0, 1, 1))
    }

    @Test
    fun regionSignatures() {
        for (item in P.objects(vectors.getJSONArray("signatures"))) {
            val signature = RegionSignature.of(frames.getValue(item.getString("frame")), P.box(item.get("box"))!!)
            assertEquals("$item", item.getString("hash"), fnv(signature.map { it.toByte() }.toByteArray()))
        }
    }

    @Test
    fun trackerScripts() {
        for ((index, script) in P.objectsOrArrays(vectors.getJSONArray("trackers")).withIndex()) {
            val tracker = NotificationTracker()
            for (step in P.objects(script as JSONArray)) {
                val now = step.getLong("now")
                val shown = tracker.next(P.box(step.get("found")), now, frame(step.get("frame")))
                assertEquals("betik $index, $now ms", P.describe(P.box(step.get("shown"))), P.describe(shown))
            }
        }
    }

    @Test
    fun cardWatch() {
        for ((index, script) in P.objectsOrArrays(vectors.getJSONArray("watch")).withIndex()) {
            val watch = MessageCardWatch()
            for (step in P.objects(script as JSONArray)) {
                val now = step.getLong("now")
                val card = watch.update(frame(step.get("frame"))!!, now, step.getBoolean("phone"))
                assertEquals("betik $index, $now ms", P.describe(P.box(step.get("card"))), P.describe(card))
                assertEquals(card, watch.card)
                assertEquals("betik $index, $now ms zemin", P.string(step.opt("background")), watch.colors?.background)
                assertEquals("betik $index, $now ms yazı", P.string(step.opt("foreground")), watch.colors?.foreground)
                assertSame("betik $index, $now ms kare", frame(step.opt("kept")), watch.frame)
            }
        }
    }

    @Test
    fun cardReadings() {
        for (item in P.objects(vectors.getJSONArray("cards"))) {
            val reading = P.lines(item.get("lines"))
            val shaped = MessageCard.shape(reading)
            val label = reading.joinToString("\n") { it.text }
            assertEquals(label, P.lines(item.get("shaped")), shaped)
            assertEquals(label, item.getBoolean("call"), Gta6Text.isCallCard(reading))
            assertEquals(label, P.describe(P.box(item.get("retry"))), P.describe(MessageCard.retryStrip(reading)))
            assertEquals(label, P.describe(P.box(item.get("retryShaped"))), P.describe(MessageCard.retryStrip(shaped)))
            val keep = item.getJSONArray("keep")
            assertEquals(label, (0 until keep.length()).map { keep.getBoolean(it) }, reading.map { MessageCard.keepsAsIs(it.text) })
            // İzleyici: arama kartında saklanan satırlar değişmez.
            val watch = MessageCardWatch()
            val before = listOf(TextLine("Önceki", null))
            watch.note(before)
            assertEquals(label, shaped, watch.note(reading))
            assertEquals(label, if (item.getBoolean("call")) before else shaped, watch.cardLines)
        }
    }

    @Test
    fun chatBubbles() {
        for (item in P.objects(vectors.getJSONArray("chats"))) {
            val text = item.getString("text")
            val background = P.string(item.opt("background"))
            val colors = background?.let { MessageNotification.Colors(it, item.getString("foreground")) }
            val image = frame(item.opt("frame"))
            val cardLines = (item.opt("cardLines") as? JSONArray)?.let { P.lines(it) }
            val chat = MessageCard.chat(text, P.box(item.get("card")), colors, image, cardLines)
            val expected = item.opt("chat") as? JSONObject
            if (expected == null) {
                assertNull(text, chat)
                continue
            }
            val label = "$text / ${P.string(item.opt("frame")) ?: "-"}"
            if (chat == null) fail("balon yok: $label")
            chat!!
            assertEquals(label, P.string(expected.opt("sender")), chat.sender)
            assertEquals(label, expected.getString("message"), chat.message)
            assertEquals(label, P.describe(P.box(expected.get("box"))), P.describe(chat.box))
            assertEquals(label, P.string(expected.opt("background")), chat.background)
            assertEquals(label, P.string(expected.opt("foreground")), chat.foreground)
            assertEquals(label, rect(expected.opt("badge")), describe(chat.badge))
            assertEquals(label, expected.getBoolean("senderLine"), chat.senderLineFound)
            val badge = chat.badge
            if (badge != null && image != null) assertEquals(label, png(expected.get("png")), png(FramePng.encode(image, badge)))
        }
    }

    private companion object {
        val P = PhoneParityTest.Companion

        const val FNV_OFFSET = -3750763034362895579L // 14695981039346656037
        const val FNV_PRIME = 1_099_511_628_211L

        val vectors: JSONObject by lazy {
            JSONObject(MessageNotificationParityTest::class.java.getResourceAsStream("/chat-vectors.json")!!.use { String(it.readBytes(), Charsets.UTF_8) })
        }

        val frames: Map<String, PixelImage> by lazy { P.objects(vectors.getJSONArray("frames")).associate { it.getString("id") to P.render(it) } }

        fun frame(value: Any?): PixelImage? = (value as? String)?.let { frames.getValue(it) }

        fun describe(rect: PixelRect?): String = if (rect == null) "nil" else "[${rect.x}, ${rect.y}, ${rect.w}, ${rect.h}]"

        fun rect(value: Any?): String {
            val r = value as? JSONArray ?: return "nil"
            return "[${r.getInt(0)}, ${r.getInt(1)}, ${r.getInt(2)}, ${r.getInt(3)}]"
        }

        fun fnv(bytes: ByteArray): String {
            var h = FNV_OFFSET
            for (b in bytes) {
                h = h xor (b.toLong() and 0xFF)
                h *= FNV_PRIME
            }
            return String.format(Locale.ROOT, "%016x", h)
        }

        fun png(value: Any?): String {
            val o = value as? JSONObject ?: return "nil"
            return "${o.getInt("w")}x${o.getInt("h")} ${o.getString("hash")}"
        }

        /** PNG'yi çözer (imza, parça CRC'leri, zlib başlığı ve Adler-32, süzgeç baytları denetlenir): "w×h özet". */
        fun png(png: ByteArray): String {
            fun u(i: Int): Int = png[i].toInt() and 0xFF
            fun big(i: Int): Int = (u(i) shl 24) or (u(i + 1) shl 16) or (u(i + 2) shl 8) or u(i + 3)
            assertArrayEquals(byteArrayOf(137.toByte(), 80, 78, 71, 13, 10, 26, 10), png.copyOfRange(0, 8))
            var at = 8
            var width = 0
            var height = 0
            val idat = ByteArrayOutputStream()
            val types = ArrayList<String>()
            while (at < png.size) {
                val length = big(at)
                val body = png.copyOfRange(at + 4, at + 8 + length)
                val crc = CRC32()
                crc.update(body)
                assertEquals("CRC", crc.value.toInt(), big(at + 8 + length))
                val type = String(body, 0, 4, Charsets.US_ASCII)
                types.add(type)
                if (type == "IHDR") {
                    width = big(at + 8)
                    height = big(at + 12)
                    assertArrayEquals(byteArrayOf(8, 2, 0, 0, 0), body.copyOfRange(12, body.size))
                }
                if (type == "IDAT") idat.write(body, 4, body.size - 4)
                at += 12 + length
            }
            assertEquals(listOf("IHDR", "IDAT", "IEND"), types)
            val stream = idat.toByteArray()
            val n = stream.size
            assertEquals(0x78, stream[0].toInt() and 0xFF)
            assertEquals("zlib başlığı", 0, ((stream[0].toInt() and 0xFF) shl 8 or (stream[1].toInt() and 0xFF)) % 31)
            val inflater = Inflater(true)
            inflater.setInput(stream, 2, n - 6)
            val out = ByteArrayOutputStream()
            val buffer = ByteArray(8192)
            while (!inflater.finished()) {
                val count = inflater.inflate(buffer)
                if (count == 0 && (inflater.needsInput() || inflater.needsDictionary())) break
                out.write(buffer, 0, count)
            }
            assertTrue("DEFLATE sonu", inflater.finished())
            inflater.end()
            val raw = out.toByteArray()
            var a = 1L
            var b = 0L
            for (byte in raw) {
                a = (a + (byte.toLong() and 0xFF)) % 65521
                b = (b + a) % 65521
            }
            val adler = ((stream[n - 4].toLong() and 0xFF) shl 24) or ((stream[n - 3].toLong() and 0xFF) shl 16) or
                ((stream[n - 2].toLong() and 0xFF) shl 8) or (stream[n - 1].toLong() and 0xFF)
            assertEquals("Adler-32", (b shl 16) or a, adler)
            val stride = width * 3 + 1
            assertEquals(height * stride, raw.size)
            val rgb = ByteArrayOutputStream()
            for (row in 0 until height) {
                assertEquals("süzgeç", 0, raw[row * stride].toInt())
                rgb.write(raw, row * stride + 1, stride - 1)
            }
            return "${width}x$height ${fnv(rgb.toByteArray())}"
        }
    }
}
