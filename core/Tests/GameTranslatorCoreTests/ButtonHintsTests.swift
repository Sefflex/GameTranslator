// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// Tuş çubuğu ipuçları Windows'taki ButtonHints ile aynı kararı verir (vektörler: Fixtures/profile-vectors.json).
final class ButtonHintsTests: XCTestCase {
    func testCommandsMatchWindows() throws {
        for vector in try GtaFixtures.list(GtaFixtures.rules, "commands") {
            let text = vector["text"] as! String
            XCTAssertEqual(ButtonHints.command(text), vector["command"] as? String, text)
            let expected = (vector["commands"] as? [[String: Any]] ?? []).map { "\($0["turkish"] as! String)@\($0["start"] as! Int)" }
            XCTAssertEqual(ButtonHints.commands(text).map { "\($0.turkish)@\($0.start)" }, expected, text)
        }
    }

    func testLookupIsUppercaseOnly() throws {
        for vector in try GtaFixtures.list(GtaFixtures.rules, "lookup") {
            XCTAssertEqual(UiPrompts.lookup(vector["words"] as! String), vector["turkish"] as? String, "\(vector)")
        }
    }

    func testFindMatchesWindows() throws {
        for vector in try GtaFixtures.list(GtaFixtures.rules, "hintsFind") {
            let hints = ButtonHints.find(GtaFixtures.reading(vector["reading"]))
            let expected = (vector["hints"] as? [[String: Any]] ?? []).map { json in
                ButtonHint(text: json["text"] as! String, box: GtaFixtures.box(json["box"])!, above: json["above"] as! Bool,
                           english: json["english"] as? String)
            }
            XCTAssertEqual(hints, expected, "\(vector["reading"] ?? "")")
        }
    }

    func testSameBar() throws {
        func hints(_ value: Any?) -> [ButtonHint] {
            (value as? [[String: Any]] ?? []).map { ButtonHint(text: $0["text"] as! String, box: GtaFixtures.box($0["box"])!) }
        }
        for vector in try GtaFixtures.list(GtaFixtures.rules, "hintsSame") {
            XCTAssertEqual(ButtonHints.same(hints(vector["a"]), hints(vector["b"])), vector["same"] as? Bool, "\(vector)")
        }
    }

    func testAreaIsTheLowerRightCorner() {
        XCTAssertEqual(ButtonHints.area, TextBox(left: 0.66, top: 0.45, right: 1, bottom: 1))
    }
}
