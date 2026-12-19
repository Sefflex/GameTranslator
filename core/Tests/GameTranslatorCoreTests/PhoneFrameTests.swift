// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// `phone` olayı Windows'taki SendPhone'la aynı JSON'u üretir (TV 1.0.21+ bunu yan panel olarak çizer).
final class PhoneFrameTests: XCTestCase {
    func testPanelBesideAPhoneOnTheRightOpensOnTheLeft() {
        let piece = SubtitleFrames.PhonePanelPiece(kind: "incoming", text: "Neredesin?", name: "Lucia",
                                                   box: TextBox(left: 0.7, top: 0.4, right: 0.9, bottom: 0.45), background: "#2c2c2e", foreground: "#ffffff")
        let frame = SubtitleFrames.phone(screen: TextBox(left: 0.65, top: 0.2, right: 0.95, bottom: 0.9), pieces: [piece],
                                         background: "#000000", foreground: "#ffffff", column: true)
        XCTAssertEqual(frame, "event: phone\ndata: {\"bg\":\"#000000\",\"fg\":\"#ffffff\",\"pieces\":[{\"avatar\":\"\",\"bg\":\"#2c2c2e\","
            + "\"box\":{\"bottom\":0.45,\"left\":0.7,\"right\":0.9,\"top\":0.4},\"fg\":\"#ffffff\",\"kind\":\"incoming\",\"name\":\"Lucia\","
            + "\"text\":\"Neredesin?\"}],\"screen\":{\"bottom\":0.9,\"left\":0.65,\"right\":0.95,\"top\":0.2},\"side\":\"left\",\"style\":\"column\"}\n\n")
    }

    func testNoScreenRemovesThePanel() {
        XCTAssertEqual(SubtitleFrames.phone(screen: nil, pieces: []), "event: phone\ndata: {}\n\n")
    }

    func testTvAppVersionComesFromTheEventsAddress() {
        XCTAssertEqual(SubtitleFrames.appVersion(fromTarget: "/events?app=1.0.33"), "1.0.33")
        XCTAssertEqual(SubtitleFrames.appVersion(fromTarget: "/events?viewer=obs&app=1.0.21"), "1.0.21")
        XCTAssertNil(SubtitleFrames.appVersion(fromTarget: "/events"))
        XCTAssertTrue(SubtitleFrames.version("1.0.33", atLeast: SubtitleFrames.phoneTvVersion))
        XCTAssertTrue(SubtitleFrames.version("1.0.21", atLeast: SubtitleFrames.phoneTvVersion))
        XCTAssertFalse(SubtitleFrames.version("1.0.20", atLeast: SubtitleFrames.phoneTvVersion))
        XCTAssertFalse(SubtitleFrames.version(nil, atLeast: SubtitleFrames.phoneTvVersion))
        XCTAssertFalse(SubtitleFrames.version("test", atLeast: SubtitleFrames.phoneTvVersion))
    }
}

/// Kesik kaynağın çevirisi de "…" ile biter (Windows: RegionWatcher.KeepCut).
final class KeepCutTests: XCTestCase {
    func testCutSourceKeepsTheCutInTheTranslation() {
        XCTAssertEqual(RegionWatcher.keepCut("Meet me at the…", "Benimle buluş."), "Benimle buluş…")
        XCTAssertEqual(RegionWatcher.keepCut("Meet me at the... ", "Benimle buluş... "), "Benimle buluş... ")
        XCTAssertEqual(RegionWatcher.keepCut("Meet me.", "Benimle buluş."), "Benimle buluş.")
    }
}
