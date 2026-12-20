// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Telefon alt sisteminin okunur denemeleri (Mac: PhoneSessionTests.swift; birebir eşdeğerlik: [PhoneParityTest]). */
class PhoneSessionTest {
    private fun line(text: String, left: Double, top: Double, right: Double, bottom: Double) = TextLine(text, TextBox(left, top, right, bottom))

    /**
     * iPad'deki hata: "Messages" listesinde kişi adları ve önizlemeler tek balona birleşip sohbet sanılıyordu. Liste
     * satır satır ayrılmalı; kişi adı `name`'de, önizleme `text`'te.
     */
    @Test
    fun messageListIsNotTakenForAChat() {
        val pieces = PhonePieces.split(
            listOf(
                line("Messages", 0.29, 0.05, 0.71, 0.085),
                line("Jason", 0.28, 0.17, 0.5, 0.2), line("Where are you? Call me…", 0.28, 0.21, 0.92, 0.235),
                line("Brian", 0.28, 0.3, 0.48, 0.33), line("Meet here. Bring a piece.", 0.28, 0.34, 0.92, 0.365),
                line("Donnie", 0.28, 0.43, 0.52, 0.46), line("Dropped that stuff off for…", 0.28, 0.47, 0.92, 0.495),
                line("Suggested", 0.07, 0.56, 0.4, 0.585),
                line("Boobie Ike", 0.28, 0.62, 0.75, 0.65), line("Yo, got a job for you", 0.28, 0.66, 0.86, 0.685),
            ),
        )
        assertFalse("liste sohbet sanıldı: $pieces", pieces.any { it.kind == PhonePieceKind.INCOMING || it.kind == PhonePieceKind.OUTGOING })
        assertEquals(
            listOf(PhonePieceKind.TITLE, PhonePieceKind.LIST_ROW, PhonePieceKind.LIST_ROW, PhonePieceKind.LIST_ROW, PhonePieceKind.SECTION, PhonePieceKind.LIST_ROW),
            pieces.map { it.kind },
        )
        val rows = pieces.filter { it.kind == PhonePieceKind.LIST_ROW }
        assertEquals(listOf("Jason", "Brian", "Donnie", "Boobie Ike"), rows.map { it.name })
        assertEquals(
            listOf("Where are you? Call me…", "Meet here. Bring a piece.", "Dropped that stuff off for…", "Yo, got a job for you"),
            rows.map { it.text },
        )
        assertTrue(PhoneSession.isMessaging(pieces))
    }

    /** Başlıksız açılmış liste de (en az üç, aynı sol kenara yaslı, adla başlayan iki satırlık grup) liste sayılır; üste kayan ilk kişi adı başlık sanılmaz. */
    @Test
    fun untitledListIsStillAList() {
        val pieces = PhonePieces.split(
            listOf(
                line("Jason", 0.28, 0.06, 0.5, 0.09), line("Where are you? Call me…", 0.28, 0.1, 0.92, 0.125),
                line("Brian", 0.28, 0.2, 0.48, 0.23), line("Meet here. Bring a piece.", 0.28, 0.24, 0.92, 0.265),
                line("Donnie", 0.28, 0.34, 0.52, 0.37), line("Dropped that stuff off for…", 0.28, 0.38, 0.92, 0.405),
                line("Cal Hampton", 0.28, 0.48, 0.75, 0.51), line("You seen the news?", 0.28, 0.52, 0.85, 0.545),
            ),
        )
        assertEquals(List(4) { PhonePieceKind.LIST_ROW }, pieces.map { it.kind })
        assertEquals(listOf("Jason", "Brian", "Donnie", "Cal Hampton"), pieces.map { it.name })
    }

    /** Sohbet: başlık, durum satırı atlanır; sola yaslı balon gelen, sağa yaslı balon giden; konum kartı ve etiket ayrı. */
    @Test
    fun chatBubblesAreSplitIntoIncomingAndOutgoing() {
        val pieces = PhonePieces.split(
            listOf(
                line("Lucia", 0.4, 0.04, 0.6, 0.075), line("online", 0.42, 0.085, 0.58, 0.105),
                line("Hey, where are you right now?", 0.07, 0.18, 0.66, 0.21), line("We need to talk.", 0.07, 0.23, 0.44, 0.26),
                line("On my way.", 0.5, 0.34, 0.9, 0.37),
                line("Meet me at the marina", 0.07, 0.44, 0.7, 0.47), line("and bring the cash.", 0.07, 0.49, 0.57, 0.52),
                line("Pelican Bay Marina", 0.07, 0.6, 0.55, 0.63),
                line("Today", 0.4, 0.7, 0.6, 0.725),
                line("Got it. Ten minutes.", 0.46, 0.8, 0.92, 0.83),
            ),
        )
        assertEquals(
            listOf(
                PhonePieceKind.TITLE, PhonePieceKind.INCOMING, PhonePieceKind.OUTGOING, PhonePieceKind.INCOMING, PhonePieceKind.PLACE,
                PhonePieceKind.LABEL, PhonePieceKind.OUTGOING,
            ),
            pieces.map { it.kind },
        )
        assertEquals("Lucia", pieces[0].text)
        assertEquals("Hey, where are you right now? We need to talk.", pieces[1].text)
        assertEquals("Meet me at the marina and bring the cash.", pieces[3].text)
        assertEquals("Pelican Bay Marina", pieces[4].text)
    }

    /** Grup sohbetinde balonun üstündeki gönderen adı ayrı tutulur; virgüllü üye listesi bölümdür. */
    @Test
    fun groupChatKeepsSenderNames() {
        val pieces = PhonePieces.split(
            listOf(
                line("Crew", 0.42, 0.04, 0.58, 0.075), line("3 members", 0.4, 0.085, 0.6, 0.105),
                line("Lucia, Jason, Cal Hampton", 0.2, 0.15, 0.8, 0.175),
                line("Cal Hampton", 0.07, 0.22, 0.36, 0.245), line("Did you see that?", 0.07, 0.25, 0.5, 0.28),
                line("Keep it quiet, both of you.", 0.42, 0.5, 0.93, 0.53),
            ),
        )
        assertEquals(listOf(PhonePieceKind.TITLE, PhonePieceKind.SECTION, PhonePieceKind.INCOMING, PhonePieceKind.OUTGOING), pieces.map { it.kind })
        assertEquals("Cal Hampton", pieces[2].name)
        assertEquals("Did you see that?", pieces[2].text)
    }

    /** Telefon iki karede tutarlı görülünce açılır, aynı karede yeniden okunmaz, iki karede bulunamayınca kapanır. */
    @Test
    fun panelOpensAfterTwoFramesAndClosesWhenThePhoneIsGone() {
        var reads = 0
        val reader = RegionReader {
            reads++
            RegionReading(
                listOf(
                    TextLine("Lucia", TextBox(0.4, 0.04, 0.6, 0.075)),
                    TextLine("Hey, where are you right now?", TextBox(0.07, 0.18, 0.66, 0.21)),
                    TextLine("On my way.", TextBox(0.5, 0.34, 0.9, 0.37)),
                ),
            )
        }
        val session = PhoneSession(reader)
        val image = PixelImage(64, 36, IntArray(64 * 36) { opaquePixel(200, 200, 200) })
        val screen = TextBox(0.4, 0.15, 0.6, 0.85)

        assertEquals("tek kare yetmez", PhoneChange.NONE, session.step(image, screen).change)
        val shown = session.step(image, screen)
        assertEquals(PhoneChange.SHOW, shown.change)
        assertTrue(session.isOpen)
        val view = shown.view!!
        assertEquals(screen, view.screen)
        assertEquals(listOf(PhonePieceKind.TITLE, PhonePieceKind.INCOMING, PhonePieceKind.OUTGOING), view.pieces.map { it.kind })
        // Kutular kareye taşınır: ekranın solu 0,4, genişliği 0,2.
        assertEquals(0.4 + 0.4 * 0.2, view.pieces[0].box.left, 1e-12)

        val readsBefore = reads
        assertEquals(PhoneChange.NONE, session.step(image, screen).change)
        assertEquals("aynı ekran yeniden okunmaz", readsBefore, reads)

        assertEquals("bir kare kaçınca panel kalır", PhoneChange.NONE, session.step(image, null).change)
        assertTrue(session.isOpen)
        assertEquals(PhoneChange.CLOSE, session.step(image, null).change)
        assertFalse(session.isOpen)
        assertNull(session.shown)
    }

    /** Duraklatma menüsünün sekmeleri okunan açık alan telefon sayılmaz. */
    @Test
    fun pauseMenuIsNotConfirmed() {
        val menu = RegionReader {
            RegionReading(
                listOf(
                    TextLine("MAP", TextBox(0.1, 0.04, 0.3, 0.08)),
                    TextLine("BRIEF", TextBox(0.4, 0.04, 0.6, 0.08)),
                    TextLine("PROGRESS", TextBox(0.7, 0.04, 0.9, 0.08)),
                ),
            )
        }
        val session = PhoneSession(menu)
        val image = PixelImage(64, 36)
        val screen = TextBox(0.4, 0.15, 0.6, 0.85)
        repeat(3) { assertEquals(PhoneChange.NONE, session.step(image, screen).change) }
        assertFalse(session.isOpen)
        assertNotNull(session.note)
    }

    /** Listede kesik görünen önizleme, daha önce tam çevrilmiş mesajdan tamamlanır. */
    @Test
    fun memoryCompletesCutPreviews() {
        val memory = PhoneMemory()
        memory.remember("Where are you? Call me when you can.", "Neredesin? Fırsat bulunca beni ara.")
        assertTrue(PhoneMemory.isCut("Where are you? Call me…"))
        assertEquals("Neredesin? Fırsat…", memory.complete("Where are you? Call me…"))
        assertNull(memory.complete("Something else entirely…"))
        assertEquals("Dropped that stuff off", PhoneMemory.visibleHead("Dropped that stuff off for…"))
    }
}
