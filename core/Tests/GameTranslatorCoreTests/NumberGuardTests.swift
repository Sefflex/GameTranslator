// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// Çeviride sayılar (fiyat, uzaklık, saat, yüzde) değerini korumalı. Örnekler Google'ın 2026-11-22'deki gerçek
/// çıktılarıdır: yerelleştirme kabul edilir, değerin değişmesi (124 ft → 120 metre) kabul edilmez.
final class NumberGuardTests: XCTestCase {
    func testLocalizedNumbersAreAccepted() {
        XCTAssertEqual(NumberGuard.missing(in: "Fiyatı 1.250 dolar.", from: "It costs $1,250."), [])
        XCTAssertEqual(NumberGuard.missing(in: "Öğleden sonra 3:45'e kadar bana 82 dolar öde.", from: "Pay me $82 by 3:45 PM."), [])
        XCTAssertEqual(NumberGuard.missing(in: "%20 indirim kazandın.", from: "You got 20% off."), [])
        XCTAssertEqual(NumberGuard.missing(in: "1,5 milyon dolar getir ve 11:30'da benimle buluş.", from: "Bring $1.5M and meet me at 11:30."), [])
    }

    func testAChangedValueIsReported() {
        XCTAssertEqual(NumberGuard.missing(in: "Mağaza 120 metre uzaklıktadır.", from: "The store is 124 ft away."), ["124 ft"])
    }

    func testSmallBareNumbersMayBeWrittenAsWords() {
        XCTAssertEqual(NumberGuard.missing(in: "Üç adam getir.", from: "Bring 3 guys."), [])
        XCTAssertEqual(NumberGuard.missing(in: "Otuz adam getir.", from: "Bring 30 guys."), ["30"])
        XCTAssertEqual(NumberGuard.missing(in: "Üç fit uzakta.", from: "It's 3 ft away."), ["3 ft"])
    }

    func testALostNumberIsReported() {
        XCTAssertEqual(NumberGuard.missing(in: "Pahalı.", from: "It costs $82."), ["$82"])
    }

    func testTextWithoutNumbersIsUntouched() {
        XCTAssertEqual(NumberGuard.tokens(in: "Get in the car"), [])
        XCTAssertEqual(NumberGuard.missing(in: "Arabaya bin", from: "Get in the car"), [])
    }

    func testTokens() {
        XCTAssertEqual(NumberGuard.tokens(in: "Bring $1.5M and 3 guys to pier 22 at 11:30 PM, 20% cut, 2.3 mi away"),
                       ["$1.5M", "3", "22", "11:30", "20%", "2.3 mi"])
    }

    func testProtectAndRestore() {
        let p = NumberGuard.protect("The store is 124 ft away.")
        XCTAssertEqual(p.text, "The store is ⟦0⟧ away.")
        XCTAssertEqual(NumberGuard.restore("Mağaza ⟦0⟧ uzaklıkta.", p), "Mağaza 124 ft uzaklıkta.")
        XCTAssertEqual(NumberGuard.restore("Mağaza ⟦ 0 ⟧ uzaklıkta.", p), "Mağaza 124 ft uzaklıkta.")
        XCTAssertNil(NumberGuard.restore("Mağaza uzakta.", p))
    }

    func testTranslateKeepsAGoodFirstTranslation() async {
        var calls: [String] = []
        let out = await NumberGuard.translate("It costs $1,250.") { text in calls.append(text); return "Fiyatı 1.250 dolar." }
        XCTAssertEqual(out, "Fiyatı 1.250 dolar.")
        XCTAssertEqual(calls, ["It costs $1,250."])
    }

    func testTranslateRetriesWithPlaceholdersWhenAValueChanged() async {
        let out = await NumberGuard.translate("The store is 124 ft away.") { text in
            text.contains("⟦0⟧") ? "Mağaza ⟦0⟧ uzaklıkta." : "Mağaza 120 metre uzaklıktadır."
        }
        XCTAssertEqual(out, "Mağaza 124 ft uzaklıkta.")
    }

    func testTranslateAppendsTheNumberWhenEverythingFails() async {
        let out = await NumberGuard.translate("It costs $82.") { _ in "Pahalı." }
        XCTAssertEqual(out, "Pahalı. ($82)")
    }

    func testTranslateReturnsNilWhenTheEngineFails() async {
        let out = await NumberGuard.translate("It costs $82.") { _ in nil }
        XCTAssertNil(out)
    }
}
