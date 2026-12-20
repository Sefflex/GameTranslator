// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

/** Tuş çubuğu ipuçları Windows'taki ButtonHints ile aynı kararı verir (vektörler: profile-vectors.json). */
class ButtonHintsTest {
    private fun objects(value: Any?): List<JSONObject> {
        val array = value as? JSONArray ?: return emptyList()
        return (0 until array.length()).map { array.getJSONObject(it) }
    }

    @Test
    fun commandsMatchWindows() {
        for (vector in EventFixtures.list(EventFixtures.rules, "commands")) {
            val text = vector.getString("text")
            assertEquals(text, EventFixtures.string(vector, "command"), ButtonHints.command(text))
            val expected = objects(EventFixtures.opt(vector, "commands")).map { "${it.getString("turkish")}@${it.getInt("start")}" }
            assertEquals(text, expected, ButtonHints.commands(text).map { "${it.first}@${it.second}" })
        }
    }

    @Test
    fun lookupIsUppercaseOnly() {
        for (vector in EventFixtures.list(EventFixtures.rules, "lookup")) {
            assertEquals(vector.toString(), EventFixtures.string(vector, "turkish"), UiPrompts.lookup(vector.getString("words")))
        }
    }

    @Test
    fun findMatchesWindows() {
        for (vector in EventFixtures.list(EventFixtures.rules, "hintsFind")) {
            val hints = ButtonHints.find(EventFixtures.reading(vector.get("reading")))
            val expected = objects(EventFixtures.opt(vector, "hints")).map { json ->
                ButtonHint(json.getString("text"), EventFixtures.box(json.get("box"))!!, json.getBoolean("above"), EventFixtures.string(json, "english"))
            }
            assertEquals(vector.get("reading").toString(), expected, hints)
        }
    }

    @Test
    fun sameBar() {
        fun hints(value: Any?) = objects(value).map { ButtonHint(it.getString("text"), EventFixtures.box(it.get("box"))!!) }
        for (vector in EventFixtures.list(EventFixtures.rules, "hintsSame")) {
            assertEquals(vector.toString(), vector.getBoolean("same"), ButtonHints.same(hints(vector.get("a")), hints(vector.get("b"))))
        }
    }

    @Test
    fun areaIsTheLowerRightCorner() {
        assertEquals(TextBox(0.66, 0.45, 1.0, 1.0), ButtonHints.area)
    }
}
