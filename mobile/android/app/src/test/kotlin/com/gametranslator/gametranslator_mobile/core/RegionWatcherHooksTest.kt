// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Ek alan okuyucusunun oyun profili kancaları (Windows: RegionWatcher.ShapeReading / RetryStrip / KeepAsIs; iOS:
 * RegionWatcherHooksTests; GTA 6 telefon mesajı kartı bunlarla okunur). Kanca verilmezse davranış değişmez (bkz.
 * RegionWatcherTest).
 */
class RegionWatcherHooksTest {
    /** Tam alanda [lines], şerit gibi küçük kesitte ([stripWidth] genişlikte) [strip] okur. */
    private class Reader : RegionReader {
        var lines: List<TextLine> = emptyList()
        var strip: List<TextLine> = emptyList()
        var stripWidth = -1
        val sizes = mutableListOf<Int>()
        override fun read(image: PixelImage): RegionReading {
            sizes.add(image.width)
            return RegionReading(if (image.width == stripWidth) strip else lines)
        }
    }

    private class Translator : TextTranslator {
        val calls = mutableListOf<String>()
        override fun translate(text: String): String {
            calls.add(text)
            return "TR: $text"
        }
    }

    private class Sent(val id: String, val text: String, val box: TextBox?)

    private class Server : RegionSender {
        val sent = mutableListOf<Sent>()
        override fun sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) {
            sent.add(Sent(id, text, box))
        }
        override fun clearRegions() {}
    }

    private fun frame(): PixelImage {
        val image = PixelImage(320, 180)
        image.pixels.fill((0xFF shl 24) or (10 shl 16) or (10 shl 8) or 10)
        return image
    }

    /** Kare 320×180: alanın kesiti 160×90. */
    private val card = WatchedArea("phone_message", "Message", TextBox(0.5, 0.5, 1.0, 1.0))
    private val quest = WatchedArea("q", "Quest", TextBox(0.0, 0.0, 0.5, 0.5))

    private fun line(text: String, top: Double, height: Double = 0.1) = TextLine(text, TextBox(0.1, top, 0.9, top + height))

    private fun watcher(reader: Reader, translator: Translator, server: Server) = RegionWatcher(reader, translator, server, clock = { 0L })

    @Test
    fun shapeReadingRewritesTheReadingOfItsAreaOnly() {
        val reader = Reader().apply { lines = listOf(line("Call me when you get this.", 0.3)) }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        watcher.shapeReading = { area, reading -> if (area.id == "phone_message") reading.map { TextLine("Meet me", it.box) } else reading }
        watcher.pass(frame(), listOf(card, quest))
        watcher.pass(frame(), listOf(card, quest))
        assertEquals(listOf("phone_message", "q"), server.sent.map { it.id })
        assertEquals(listOf("TR: Meet me", "TR: Call me when you get this."), server.sent.map { it.text })
    }

    /** Arama kartı gibi boşaltılan okuma alanı boş sayar: kutu gösterilmez. */
    @Test
    fun shapeReadingCanEmptyTheArea() {
        val reader = Reader().apply { lines = listOf(line("Call me when you get this.", 0.3)) }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        watcher.shapeReading = { _, _ -> emptyList() }
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertTrue(server.sent.isEmpty())
        assertTrue(translator.calls.isEmpty())
    }

    /** Gönderen adı olduğu gibi kalır, çevirmene ve pakete gitmez; mesaj çevrilir. */
    @Test
    fun keptParagraphIsShownAsIsAndNotTranslated() {
        val reader = Reader().apply { lines = listOf(line("Lucia", 0.1), line("Call me when you get this.", 0.3)) }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        val looked = mutableListOf<String>()
        watcher.packLookup = { looked.add(it); null }
        watcher.keepAsIs = { area, paragraph -> area.id == "phone_message" && paragraph == "Lucia" }
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf("Lucia\nTR: Call me when you get this."), server.sent.map { it.text })
        assertEquals(listOf("Call me when you get this."), translator.calls)
        assertEquals(listOf("Call me when you get this."), looked)
    }

    /** Tek parçalı okumada hiçbir parça olduğu gibi bırakılmaz. */
    @Test
    fun singleParagraphIsAlwaysTranslated() {
        val reader = Reader().apply { lines = listOf(line("Lucia", 0.1)) }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        watcher.keepAsIs = { _, _ -> true }
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf("Lucia"), translator.calls)
        assertEquals(listOf("TR: Lucia"), server.sent.map { it.text })
    }

    /** Şeritte bulunan ilk satır okumanın başına eklenir; kutusu alana oranla yeniden hesaplanır. */
    @Test
    fun retryStripAddsTheMissedLineOnTop() {
        val reader = Reader().apply {
            lines = listOf(line("Call me when you get this.", 0.4))
            // Şerit: x %12,5–62,5, y 0–38 → 160×90 kesitte 80×34.
            stripWidth = 80
            strip = listOf(TextLine("·", TextBox(0.0, 0.0, 0.1, 0.1)), TextLine("Lucia", TextBox(0.1, 0.2, 0.5, 0.6)))
        }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        val asked = mutableListOf<List<String>>()
        val shaped = mutableListOf<List<String>>()
        watcher.retryStrip = { _, reading ->
            asked.add(reading.map { it.text })
            val first = reading.firstOrNull()?.box
            if (first == null || first.top <= 0.25) null else TextBox(0.125, 0.0, 0.625, first.top - 0.02)
        }
        watcher.shapeReading = { _, reading ->
            shaped.add(reading.map { it.text })
            reading
        }
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf(listOf("Lucia", "Call me when you get this.")), shaped)
        assertEquals(listOf(160, 80), reader.sizes)
        assertEquals(listOf(listOf("Call me when you get this.")), asked)
        assertEquals(listOf("Lucia", "Call me when you get this."), translator.calls)
        // Şeritteki satırın alana göre üstü 0,2 × 0,38 = 0,076; alan karenin alt yarısı.
        val box = server.sent.firstOrNull()?.box
        assertNotNull(box)
        assertEquals(0.5 + 0.076 * 0.5, box!!.top, 0.0001)
    }

    @Test
    fun retryStripWithoutAPlaceReadsOnce() {
        val reader = Reader().apply {
            lines = listOf(line("Call me when you get this.", 0.1))
            stripWidth = 80
            strip = listOf(line("Lucia", 0.2))
        }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        watcher.retryStrip = { _, _ -> null }
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf(160), reader.sizes)
        assertEquals(listOf("TR: Call me when you get this."), server.sent.map { it.text })
    }

    /** Çok küçük şerit okunmaz. */
    @Test
    fun tinyRetryStripIsNotRead() {
        val reader = Reader().apply { lines = listOf(line("Call me when you get this.", 0.4)) }
        val watcher = watcher(reader, Translator(), Server())
        watcher.retryStrip = { _, _ -> TextBox(0.0, 0.0, 0.04, 0.3) }
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf(160), reader.sizes)
    }

    /** Kanca verilmeyen okuyucuda gönderen adı da çevrilir (davranış değişmez). */
    @Test
    fun withoutHooksEveryParagraphIsTranslated() {
        val reader = Reader().apply { lines = listOf(line("Lucia", 0.1), line("Call me when you get this.", 0.3)) }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf("Lucia", "Call me when you get this."), translator.calls)
        assertEquals(listOf("TR: Lucia\nTR: Call me when you get this."), server.sent.map { it.text })
    }

    /** Telefon mesajı kartının kuralları (MessageCard) kancalara bağlanınca: gönderen adı çevrilmez, süsler atılır. */
    @Test
    fun messageCardRulesThroughTheHooks() {
        val reader = Reader().apply { lines = listOf(line("Lucia", 0.1), line("Call me when you get this.", 0.3)) }
        val translator = Translator()
        val server = Server()
        val watcher = watcher(reader, translator, server)
        val cardWatch = MessageCardWatch()
        watcher.shapeReading = { area, reading -> if (area.id == "phone_message") cardWatch.note(reading) else reading }
        watcher.retryStrip = { area, reading -> if (area.id == "phone_message") MessageCard.retryStrip(reading) else null }
        watcher.keepAsIs = { area, paragraph -> area.id == "phone_message" && MessageCard.keepsAsIs(paragraph) }
        watcher.pass(frame(), listOf(card))
        watcher.pass(frame(), listOf(card))
        assertEquals(listOf("Lucia\nTR: Call me when you get this."), server.sent.map { it.text })
        assertEquals(listOf("Lucia", "Call me when you get this."), cardWatch.cardLines?.map { it.text })
    }
}
