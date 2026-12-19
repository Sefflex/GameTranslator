// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// Windows'taki C# kodunun ürettiği deneme vektörleri (windows/tools/EventVectors): event-vectors.json ve
/// profile-vectors.json.
enum GtaFixtures {
    static let directory = URL(fileURLWithPath: #filePath).deletingLastPathComponent().appendingPathComponent("Fixtures")

    static func load(_ name: String) throws -> [String: Any] {
        let data = try Data(contentsOf: directory.appendingPathComponent(name))
        return try XCTUnwrap(try JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    static var events: [String: Any] { get throws { try load("event-vectors.json") } }
    static var rules: [String: Any] { get throws { try load("profile-vectors.json") } }

    static func list(_ json: [String: Any], _ key: String) throws -> [[String: Any]] {
        try XCTUnwrap(json[key] as? [[String: Any]], key)
    }

    /// Vektördeki sayı (C# "R" biçimli metin ya da JSON sayısı).
    static func number(_ value: Any?) -> Double? {
        if let text = value as? String { return Double(text) }
        return (value as? NSNumber)?.doubleValue
    }

    static func box(_ value: Any?) -> TextBox? {
        guard let values = value as? [Any], values.count == 4 else { return nil }
        let v = values.map { number($0) ?? .nan }
        return TextBox(left: v[0], top: v[1], right: v[2], bottom: v[3])
    }

    static func reading(_ value: Any?) -> Reading {
        let lines = (value as? [[String: Any]]) ?? []
        return Reading(lines: lines.map { TextLine($0["text"] as? String ?? "", box: box($0["box"])) })
    }

    /// Okumanın vektördeki biçimi (karşılaştırma için).
    static func lines(_ reading: Reading) -> [String] {
        reading.lines.map { line in
            let box = line.box.map { "\($0.left),\($0.top),\($0.right),\($0.bottom)" } ?? "nil"
            return "\(line.text) @ \(box)"
        }
    }

    static func lines(_ value: Any?) -> [String] { lines(reading(value)) }

    static func string(_ value: Any?) -> String? { value as? String }
}

final class GameProfileTests: XCTestCase {
    private func region(_ json: Any?) -> TextBox? {
        guard let json = json as? [String: Any] else { return nil }
        return TextBox(left: GtaFixtures.number(json["left"])!, top: GtaFixtures.number(json["top"])!,
                       right: GtaFixtures.number(json["right"])!, bottom: GtaFixtures.number(json["bottom"])!)
    }

    private func check(_ profile: GameProfile, _ expected: [String: Any], file: StaticString = #filePath, line: UInt = #line) {
        XCTAssertEqual(profile.id, expected["id"] as? String, file: file, line: line)
        XCTAssertEqual(profile.name, expected["name"] as? String, file: file, line: line)
        let detect = expected["detect"] as? [String: Any] ?? expected
        XCTAssertEqual(profile.detect.names, detect["names"] as? [String], file: file, line: line)
        XCTAssertEqual(profile.detect.windowTitles, detect["windowTitles"] as? [String], file: file, line: line)
        XCTAssertEqual(profile.detect.packs, detect["packs"] as? [String], file: file, line: line)
        let areas = expected["areas"] as? [[String: Any]] ?? []
        XCTAssertEqual(profile.areas.count, areas.count, file: file, line: line)
        for (area, json) in zip(profile.areas, areas) {
            XCTAssertEqual(area.id, json["id"] as? String, file: file, line: line)
            XCTAssertEqual(area.kind, json["kind"] as? String, file: file, line: line)
            XCTAssertEqual(area.region, region(json["region"]), file: file, line: line)
        }
        let timing = expected["timing"] as? [String: Any] ?? expected
        XCTAssertEqual(profile.timing.stableMs, timing["stableMs"] as? Int, file: file, line: line)
        XCTAssertEqual(profile.timing.clearMs, timing["clearMs"] as? Int, file: file, line: line)
        if let subtitle = expected["subtitle"] as? [String: Any] {
            XCTAssertEqual(profile.subtitle?.auto, subtitle["auto"] as? Bool, file: file, line: line)
            XCTAssertEqual(profile.subtitle?.region, region(subtitle["region"]), file: file, line: line)
        } else {
            XCTAssertNil(profile.subtitle, file: file, line: line)
        }
        XCTAssertEqual(profile.speakerRoles, expected["speakerRoles"] as? [String: String], file: file, line: line)
    }

    func testBuiltinProfilesMatchWindows() throws {
        let expected = try GtaFixtures.list(GtaFixtures.rules, "profiles")
        XCTAssertEqual(GameProfiles.builtin.count, expected.count)
        for (profile, json) in zip(GameProfiles.builtin, expected) { check(profile, json) }
        // Windows'taki dosya da aynı profili verir (depo tam değilse atlanır).
        let windows = GtaFixtures.directory.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("windows/src/GameTranslator.Core/Resources/profiles/gta6.json")
        if let original = try? Data(contentsOf: windows) {
            XCTAssertEqual(GameProfiles.find("gta6"), GameProfiles.parse(original))
        }
    }

    func testParseIgnoresCaseAndFillsDefaults() throws {
        for vector in try GtaFixtures.list(GtaFixtures.rules, "parse") {
            let profile = try XCTUnwrap(GameProfiles.parse(Data((vector["json"] as! String).utf8)))
            check(profile, vector)
        }
    }

    func testDetection() throws {
        let rules = try GtaFixtures.rules
        for vector in try GtaFixtures.list(rules, "match") {
            let game = (vector["name"] as? String).map { RunningGame(titleId: "PPSA01234", name: $0) }
            XCTAssertEqual(GameProfiles.match(game: game, windowTitle: vector["title"] as? String)?.id, vector["id"] as? String, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "matchPack") {
            XCTAssertEqual(GameProfiles.matchPack(vector["pack"] as? String)?.id, vector["id"] as? String, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "find") {
            XCTAssertEqual(GameProfiles.find(vector["key"] as? String)?.id, vector["id"] as? String, "\(vector)")
        }
    }

    func testSpeakerRoles() throws {
        let gta6 = try XCTUnwrap(GameProfiles.find("gta6"))
        for vector in try GtaFixtures.list(GtaFixtures.rules, "speakerRole") {
            XCTAssertEqual(gta6.speakerRole(vector["label"] as! String), vector["role"] as? String, "\(vector)")
        }
    }

    func testSceneText() throws {
        let rules = try GtaFixtures.rules
        for vector in try GtaFixtures.list(rules, "sceneScore") {
            let text = vector["text"] as! String, x = GtaFixtures.number(vector["x"])
            XCTAssertEqual(SceneText.score(text, centerX: x), vector["score"] as? Int, "\(vector)")
            XCTAssertEqual(SceneText.isScene(text, centerX: x), vector["scene"] as? Bool, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "sceneWithout") {
            let result = SceneText.without(GtaFixtures.reading(vector["reading"]), in: GtaFixtures.box(vector["area"])!)
            XCTAssertEqual(GtaFixtures.lines(result), GtaFixtures.lines(vector["result"]), "\(vector)")
        }
    }

    func testGta6Text() throws {
        let rules = try GtaFixtures.rules
        for vector in try GtaFixtures.list(rules, "directions") {
            XCTAssertEqual(Gta6Text.isDirections(vector["text"] as! String), vector["result"] as? Bool, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "cardNoise") {
            XCTAssertEqual(Gta6Text.isMessageCardNoise(vector["text"] as! String), vector["result"] as? Bool, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "leadingIcon") {
            XCTAssertEqual(Gta6Text.withoutLeadingIcon(vector["text"] as! String), vector["result"] as? String, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "callCard") {
            XCTAssertEqual(Gta6Text.isCallCard(GtaFixtures.reading(vector["reading"])), vector["result"] as? Bool, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "senderName") {
            XCTAssertEqual(Gta6Text.isSenderName(vector["text"] as! String), vector["result"] as? Bool, "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "tipBlock") {
            let result = Gta6Text.tipBlock(GtaFixtures.reading(vector["reading"]))
            XCTAssertEqual(GtaFixtures.lines(result), GtaFixtures.lines(vector["result"]), "\(vector)")
        }
    }

    func testSpeakerLineAndHeadings() throws {
        let rules = try GtaFixtures.rules
        for vector in try GtaFixtures.list(rules, "speakerLine") {
            let result = GtaFixtures.reading(vector["reading"]).withSpeakerLine()
            XCTAssertEqual(GtaFixtures.lines(result), GtaFixtures.lines(vector["result"]), "\(vector)")
        }
        for vector in try GtaFixtures.list(rules, "headings") {
            let result = GtaFixtures.reading(vector["reading"]).withoutHeadings()
            XCTAssertEqual(GtaFixtures.lines(result), GtaFixtures.lines(vector["result"]), "\(vector)")
        }
    }

    /// Paketteki satır noktalamayla bitmese de ilk karede çevrilir (Windows: SubtitlePipeline.KnownLine).
    func testKnownLineGoesOnTheFirstFrame() throws {
        for vector in try GtaFixtures.list(GtaFixtures.rules, "knownLine") {
            let pack = Set(vector["pack"] as? [String] ?? [])
            var stabilizer = SubtitleStabilizer()
            stabilizer.known = { pack.contains($0) }
            let action = stabilizer.feed(vector["text"] as! String)
            switch vector["action"] as? String {
            case "translate": XCTAssertEqual(action, .translate(vector["sent"] as! String), "\(vector)")
            default: XCTAssertEqual(action, StabilizerAction.none, "\(vector)")
            }
        }
    }

    func testSpeakerColorMeasure() throws {
        let rules = try GtaFixtures.rules
        for vector in try GtaFixtures.list(rules, "speakerColor") {
            let frame = try XCTUnwrap(vector["frame"] as? [String: Any])
            let color = SpeakerColor.measure(draw(frame), line: GtaFixtures.box(vector["line"])!, text: vector["text"] as! String)
            XCTAssertEqual(color, vector["color"] as? String, "\(vector["text"] ?? "")")
        }
        for vector in try GtaFixtures.list(rules, "speakerColorSimilar") {
            XCTAssertEqual(SpeakerColor.similar(vector["a"] as! String, vector["b"] as! String), vector["similar"] as? Bool, "\(vector)")
        }
    }

    /// Vektördeki kare tarifi: genişlik, yükseklik, zemin ve sırayla boyanan dikdörtgenler [x, y, w, h, r, g, b].
    private func draw(_ json: [String: Any]) -> PixelImage {
        let width = json["width"] as! Int, height = json["height"] as! Int
        let background = json["background"] as! [Int]
        let image = PixelImage(width: width, height: height)
        func fill(_ x0: Int, _ y0: Int, _ w: Int, _ h: Int, _ r: Int, _ g: Int, _ b: Int) {
            for y in max(0, y0)..<max(max(0, y0), min(height, y0 + h)) {
                for x in max(0, x0)..<max(max(0, x0), min(width, x0 + w)) { image.set(x, y, r, g, b) }
            }
        }
        fill(0, 0, width, height, background[0], background[1], background[2])
        for rect in json["rects"] as! [[Int]] { fill(rect[0], rect[1], rect[2], rect[3], rect[4], rect[5], rect[6]) }
        return image
    }
}
