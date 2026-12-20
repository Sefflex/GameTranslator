// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Çeviride sayıların değeri korunmalı (Mac/iPhone ve Windows ile aynı kurallar; örnekler Google'ın gerçek çıktıları). */
class NumberGuardTest {
    @Test
    fun localizedNumbersAreAccepted() {
        assertEquals(emptyList<String>(), NumberGuard.missing("Fiyatı 1.250 dolar.", "It costs \$1,250."))
        assertEquals(emptyList<String>(), NumberGuard.missing("Öğleden sonra 3:45'e kadar bana 82 dolar öde.", "Pay me \$82 by 3:45 PM."))
        assertEquals(emptyList<String>(), NumberGuard.missing("%20 indirim kazandın.", "You got 20% off."))
        assertEquals(emptyList<String>(), NumberGuard.missing("1,5 milyon dolar getir ve 11:30'da benimle buluş.", "Bring \$1.5M and meet me at 11:30."))
        assertEquals(emptyList<String>(), NumberGuard.missing("Üç adam getir.", "Bring 3 guys."))
    }

    @Test
    fun changedOrLostValuesAreReported() {
        assertEquals(listOf("124 ft"), NumberGuard.missing("Mağaza 120 metre uzaklıktadır.", "The store is 124 ft away."))
        assertEquals(listOf("\$82"), NumberGuard.missing("Pahalı.", "It costs \$82."))
        assertEquals(listOf("30"), NumberGuard.missing("Otuz adam getir.", "Bring 30 guys."))
    }

    @Test
    fun tokens() = assertEquals(listOf("\$1.5M", "3", "22", "11:30", "20%", "2.3 mi"),
        NumberGuard.tokens("Bring \$1.5M and 3 guys to pier 22 at 11:30 PM, 20% cut, 2.3 mi away"))

    @Test
    fun protectAndRestore() {
        val p = NumberGuard.protect("The store is 124 ft away.")
        assertEquals("The store is ⟦0⟧ away.", p.text)
        assertEquals("Mağaza 124 ft uzaklıkta.", NumberGuard.restore("Mağaza ⟦ 0 ⟧ uzaklıkta.", p))
        assertNull(NumberGuard.restore("Mağaza uzakta.", p))
    }

    @Test
    fun translateRetriesThenAppends() {
        assertEquals("Fiyatı 1.250 dolar.", NumberGuardTranslator { "Fiyatı 1.250 dolar." }.translate("It costs \$1,250."))
        assertEquals("Mağaza 124 ft uzaklıkta.", NumberGuardTranslator { if ("⟦0⟧" in it) "Mağaza ⟦0⟧ uzaklıkta." else "Mağaza 120 metre uzaklıktadır." }
            .translate("The store is 124 ft away."))
        assertEquals("Pahalı. (\$82)", NumberGuardTranslator { "Pahalı." }.translate("It costs \$82."))
        assertNull(NumberGuardTranslator { null }.translate("It costs \$82."))
    }
}
