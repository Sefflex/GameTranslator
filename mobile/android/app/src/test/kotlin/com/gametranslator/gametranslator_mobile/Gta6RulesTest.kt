// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile

import com.gametranslator.gametranslator_mobile.core.ButtonHint
import com.gametranslator.gametranslator_mobile.core.ExtraAreaPreset
import com.gametranslator.gametranslator_mobile.core.RegionWatcher
import com.gametranslator.gametranslator_mobile.core.TextBox
import com.gametranslator.gametranslator_mobile.core.TextLine
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class Gta6RulesTest {
    private fun hint(text: String, top: Double = 0.9) = ButtonHint(text, TextBox(0.8, top, 0.95, top + 0.03))

    @Test
    fun isGta6FromNamePackOrLastMatch() {
        assertTrue(Gta6Rules.isGta6("Grand Theft Auto VI", null, null))
        assertTrue(Gta6Rules.isGta6("", "gta-6", null))
        assertTrue(Gta6Rules.isGta6("", null, "gta-6-ar"))
        assertFalse(Gta6Rules.isGta6("Grand Theft Auto V", "gta-5", "gta-5"))
        assertFalse(Gta6Rules.isGta6("", null, null))
        assertFalse(Gta6Rules.isGta6Pack("gta-60"))
    }

    @Test
    fun menuOnlyForUnknownOrGtaGames() {
        assertTrue(Gta6Rules.menuAllowed(""))
        assertTrue(Gta6Rules.menuAllowed("Grand Theft Auto V"))
        assertTrue(Gta6Rules.menuAllowed("gta vi"))
        assertFalse(Gta6Rules.menuAllowed("Red Dead Redemption 2"))
    }

    @Test
    fun hintsClearOnlyAfterTwoEmptyReadings() {
        val gate = HintGate()
        val shown = listOf(hint("BİN"))
        assertEquals(shown, gate.offer(shown))
        assertNull(gate.offer(shown))
        assertNull(gate.offer(emptyList()))
        assertEquals(emptyList<ButtonHint>(), gate.offer(emptyList()))
        assertNull(gate.offer(emptyList()))
    }

    @Test
    fun shorterListNeedsTwoEqualReadings() {
        val gate = HintGate()
        val two = listOf(hint("BİN"), hint("GERİ", 0.94))
        val one = listOf(hint("BİN"))
        gate.offer(two)
        assertNull(gate.offer(one))
        assertEquals(one, gate.offer(one))
        // Uzayan liste hemen gösterilir.
        assertEquals(two, gate.offer(two))
    }

    @Test
    fun missResetsPendingShorterList() {
        val gate = HintGate()
        val two = listOf(hint("BİN"), hint("GERİ", 0.94))
        val one = listOf(hint("BİN"))
        gate.offer(two)
        assertNull(gate.offer(one))
        assertNull(gate.offer(emptyList()))
        assertNull(gate.offer(one))
    }

    @Test
    fun choicesAreSentenceCasedAndShownInTurkishCapitals() {
        assertEquals("Get in", Gta6Rules.choiceSentence("GET IN"))
        assertEquals("İYİ Mİ", Gta6Rules.choiceShown("iyi mi"))
    }

    @Test
    fun phoneLinesAreDroppedButSpeakerLinesStay() {
        val phone = TextBox(0.4, 0.2, 0.6, 0.8)
        val inside = TextLine("Meet me at the docks", TextBox(0.42, 0.5, 0.58, 0.53))
        val speaker = TextLine("Lucia: Where are you?", TextBox(0.42, 0.6, 0.58, 0.63))
        val outside = TextLine("Hello there", TextBox(0.1, 0.85, 0.3, 0.88))
        assertEquals(listOf(speaker, outside), Gta6Rules.withoutPhone(listOf(inside, speaker, outside), phone, emptyMap(), 100.0))
        // Telefonda yakın zamanda görülen yazı telefon kapandıktan sonra da altyazı sayılmaz; 30 sn sonra sayılır.
        val texts = mapOf(Gta6Rules.phoneKey("Meet me at the docks tonight") to 90.0)
        assertEquals(listOf(outside), Gta6Rules.withoutPhone(listOf(inside, outside), null, texts, 100.0))
        assertEquals(listOf(inside, outside), Gta6Rules.withoutPhone(listOf(inside, outside), null, texts, 121.0))
    }

    @Test
    fun speakerLabel() {
        assertTrue(Gta6Rules.hasSpeakerLabel("Lucia: Hey"))
        assertTrue(Gta6Rules.hasSpeakerLabel("Cal & Jason: Go"))
        assertFalse(Gta6Rules.hasSpeakerLabel("lucia: hey"))
        assertFalse(Gta6Rules.hasSpeakerLabel("Note 2: hey"))
        assertFalse(Gta6Rules.hasSpeakerLabel("One two three four: hey"))
    }

    @Test
    fun profileAreaOfPresets() {
        assertEquals("objective", ExtraAreaPreset.matching(ExtraAreaPreset.BOTTOM_OBJECTIVE.region)?.profileAreaId)
        assertEquals("help", ExtraAreaPreset.matching(ExtraAreaPreset.HELP_BOX.region)?.profileAreaId)
        assertEquals("phone_message", ExtraAreaPreset.matching(ExtraAreaPreset.PHONE_MESSAGE.region)?.profileAreaId)
        assertNull(ExtraAreaPreset.matching(TextBox(0.1, 0.1, 0.2, 0.2))?.profileAreaId)
    }

    @Test
    fun cutTranslationStaysCut() {
        assertEquals("Seninle limanda…", RegionWatcher.keepCut("Meet me at the…", "Seninle limanda."))
        assertEquals("Seninle...", RegionWatcher.keepCut("Meet me...", "Seninle..."))
        assertEquals("Seninle…", RegionWatcher.keepCut("Meet me...", "Seninle . "))
        assertEquals("Merhaba.", RegionWatcher.keepCut("Hello.", "Merhaba."))
    }

    @Test
    fun gta6SettingsRoundTrip() {
        val defaults = Settings.fromJson(JSONObject())
        assertTrue(defaults.gta6Phone && defaults.gta6Hud && defaults.gta6MessageCard && defaults.gta6SpeakerNames && defaults.gta6SceneFilter)
        assertFalse(defaults.gta6PhoneColumn)
        val changed = defaults.copy(gta6Hud = false, gta6PhoneColumn = true, gta6SceneFilter = false)
        val json = changed.toJson()
        for (key in listOf("gta6Phone", "gta6PhoneColumn", "gta6SpeakerNames", "gta6Hud", "gta6MessageCard", "gta6SceneFilter")) assertTrue(key, json.has(key))
        assertEquals(changed, Settings.fromJson(JSONObject(json.toString())))
    }
}
