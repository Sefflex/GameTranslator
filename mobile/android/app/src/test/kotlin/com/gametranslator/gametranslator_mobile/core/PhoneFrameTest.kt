// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** `phone` olayı Windows'taki SendPhone'la aynı JSON'u üretir (TV 1.0.21+ bunu yan panel olarak çizer). */
class PhoneFrameTest {
    @Test
    fun panelBesideAPhoneOnTheRightOpensOnTheLeft() {
        val piece = EventFrames.PhonePanelPiece(kind = "incoming", text = "Neredesin?", name = "Lucia",
            box = TextBox(0.7, 0.4, 0.9, 0.45), background = "#2c2c2e", foreground = "#ffffff")
        val frame = EventFrames.phone(TextBox(0.65, 0.2, 0.95, 0.9), listOf(piece), background = "#000000", foreground = "#ffffff", column = true)
        assertEquals("event: phone\ndata: {\"bg\":\"#000000\",\"fg\":\"#ffffff\",\"pieces\":[{\"avatar\":\"\",\"bg\":\"#2c2c2e\"," +
            "\"box\":{\"bottom\":0.45,\"left\":0.7,\"right\":0.9,\"top\":0.4},\"fg\":\"#ffffff\",\"kind\":\"incoming\",\"name\":\"Lucia\"," +
            "\"text\":\"Neredesin?\"}],\"screen\":{\"bottom\":0.9,\"left\":0.65,\"right\":0.95,\"top\":0.2},\"side\":\"left\",\"style\":\"column\"}\n\n", frame)
    }

    @Test
    fun noScreenRemovesThePanel() {
        assertEquals("event: phone\ndata: {}\n\n", EventFrames.phone(null, emptyList()))
    }

    @Test
    fun tvAppVersionComesFromTheEventsAddress() {
        assertEquals("1.0.33", EventFrames.appVersion("/events?app=1.0.33"))
        assertEquals("1.0.21", EventFrames.appVersion("/events?viewer=obs&app=1.0.21"))
        assertNull(EventFrames.appVersion("/events"))
        assertTrue(EventFrames.version("1.0.33", EventFrames.PHONE_TV_VERSION))
        assertTrue(EventFrames.version("1.0.21", EventFrames.PHONE_TV_VERSION))
        assertFalse(EventFrames.version("1.0.20", EventFrames.PHONE_TV_VERSION))
        assertFalse(EventFrames.version(null, EventFrames.PHONE_TV_VERSION))
        assertFalse(EventFrames.version("test", EventFrames.PHONE_TV_VERSION))
    }

    /** "Ekranı çevir" sonuçları (Windows: SendScreen). */
    @Test
    fun screenCarriesBoxLineAndParagraphs() {
        val screen = EventFrames.screen(listOf(
            EventFrames.ScreenItem("Map\nSettings", "Harita\nAyarlar", TextBox(0.05, 0.3, 0.2, 0.4), 0.03),
            EventFrames.ScreenItem("Map", "Harita", TextBox(0.5, 0.3, 0.6, 0.35), 0.033333),
        ), 12000)
        assertEquals("event: screen\ndata: {\"duration\":12000,\"items\":[{\"box\":{\"bottom\":0.4,\"left\":0.05,\"right\":0.2,\"top\":0.3}," +
            "\"line\":0.03,\"paragraphs\":true,\"text\":\"Harita\\nAyarlar\"},{\"box\":{\"bottom\":0.35,\"left\":0.5,\"right\":0.6,\"top\":0.3}," +
            "\"line\":0.0333,\"text\":\"Harita\"}]}\n\n", screen)
        assertEquals("event: screen-clear\ndata: {}\n\n", EventFrames.SCREEN_CLEAR)
    }
}
