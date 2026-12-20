// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// GTA 6 ve oyun profili olaylarının SSE çerçeveleri, Windows'taki SubtitleServer'ın bir TV bağlantısına yazdığıyla
/// birebir aynı (vektörler: Fixtures/event-vectors.json, windows/tools/EventVectors).
final class GtaEventFramesTests: XCTestCase {
    private var events: [String: Any]!

    override func setUpWithError() throws {
        events = try GtaFixtures.events
    }

    func testNumbersAndTextAreWrittenLikeWindows() throws {
        for vector in try GtaFixtures.list(events, "ratios") {
            XCTAssertEqual(FrameValue.ratioText(Double(vector["value"] as! String)!), vector["text"] as? String, "\(vector)")
        }
        for vector in try GtaFixtures.list(events, "numbers") {
            XCTAssertEqual(FrameValue.numberText(Double(vector["value"] as! String)!), vector["text"] as? String, "\(vector)")
        }
        for vector in try GtaFixtures.list(events, "strings") {
            XCTAssertEqual(FrameValue.string(vector["value"] as! String).json, vector["text"] as? String)
        }
        for vector in try GtaFixtures.list(events, "round4") {
            let rounded = SubtitleFrames.round(Double(vector["value"] as! String)!, digits: 4)
            XCTAssertEqual(FrameValue.numberText(rounded), vector["text"] as? String, "\(vector)")
        }
    }

    func testChat() throws {
        for vector in try GtaFixtures.list(events, "chat") {
            let frame = SubtitleFrames.chat(sender: vector["sender"] as? String, text: vector["text"] as! String, box: GtaFixtures.box(vector["box"]),
                                            background: vector["bg"] as? String, foreground: vector["fg"] as? String,
                                            lineHeight: GtaFixtures.number(vector["line"]), avatar: vector["avatar"] as? String,
                                            badge: vector["badge"] as? String)
            XCTAssertEqual(frame, vector["frame"] as? String)
        }
    }

    func testHints() throws {
        for vector in try GtaFixtures.list(events, "hints") {
            let hints = (vector["items"] as? [[String: Any]] ?? []).map {
                ButtonHint(text: $0["text"] as! String, box: GtaFixtures.box($0["box"])!, above: $0["above"] as! Bool)
            }
            XCTAssertEqual(SubtitleFrames.hints(hints), vector["frame"] as? String)
        }
    }

    func testSpeakers() throws {
        for vector in try GtaFixtures.list(events, "speakers") {
            XCTAssertEqual(SubtitleFrames.speakers(vector["colors"] as? [String: String] ?? [:]), vector["frame"] as? String)
        }
    }

    func testProfile() throws {
        for vector in try GtaFixtures.list(events, "profile") {
            let areas = (vector["areas"] as? [[String: Any]] ?? []).map {
                SubtitleFrames.ProfileFrameArea(id: $0["id"] as! String, kind: $0["kind"] as! String, box: GtaFixtures.box($0["box"])!)
            }
            XCTAssertEqual(SubtitleFrames.profile(id: vector["id"] as? String, areas: areas), vector["frame"] as? String)
        }
        // Profili gösteren bölgeler gömülü profille aynı.
        let gta6 = try XCTUnwrap(GameProfiles.find("gta6"))
        let first = try XCTUnwrap(GtaFixtures.list(events, "profile").first)
        XCTAssertEqual(SubtitleFrames.profile(id: gta6.id, areas: gta6.areas.map { .init(id: $0.id, kind: $0.kind, box: $0.region) }),
                       first["frame"] as? String)
        XCTAssertTrue(SubtitleFrames.supportsProfile("1.0.33"))
        XCTAssertFalse(SubtitleFrames.supportsProfile("1.0.32"))
        XCTAssertFalse(SubtitleFrames.supportsProfile(nil))
    }

    func testMenu() throws {
        for vector in try GtaFixtures.list(events, "menu") {
            let json = try XCTUnwrap(vector["menu"] as? [String: Any])
            let menu = SubtitleFrames.MenuFrame(tabs: items(json["tabs"]) ?? [], cards: (json["cards"] as? [[String: Any]] ?? []).map(card),
                                                list: items(json["list"]), full: json["full"] as! Bool)
            XCTAssertEqual(SubtitleFrames.menu(menu), vector["frame"] as? String)
        }
        XCTAssertEqual(SubtitleFrames.menuClear, events["menuClear"] as? String)
        XCTAssertEqual(SubtitleFrames.menuImagePath(Data("png".utf8)), "/menu/" + Digest.hex(Array(Digest.sha256(Data("png".utf8)).prefix(10))) + ".png")
    }

    func testStyleCarriesTheArabicFont() throws {
        let arabic = try XCTUnwrap(SubtitleFonts.embedded(SubtitleFonts.arabicFamily))
        let quicksand = try XCTUnwrap(SubtitleFonts.embedded("Quicksand"))
        for vector in try GtaFixtures.list(events, "style") {
            let style = SubtitleStyle(fontSize: vector["fontSize"] as! Int, placement: SubtitlePlacement(rawValue: vector["placement"] as! String)!,
                                      textColor: SubtitleTextColor(rawValue: vector["textColor"] as! String)!,
                                      speakerColor: vector["speakerColor"] as! Bool, font: vector["font"] as! String)
            let fontUrl = SubtitleFonts.family(style.font) == nil ? nil : SubtitleFrames.fontPath(quicksand)
            XCTAssertEqual(SubtitleFrames.style(style, fontUrl: fontUrl, arabicFontUrl: SubtitleFrames.fontPath(arabic)), vector["frame"] as? String)
        }
        XCTAssertEqual(SubtitleFonts.embeddedFileName(SubtitleFonts.arabicFamily), "NotoNaskhArabic.ttf")
    }

    private func numbers(_ value: Any?) -> [Double]? { (value as? [Any])?.map { GtaFixtures.number($0)! } }

    private func items(_ value: Any?) -> [SubtitleFrames.MenuFrameItem]? {
        (value as? [[String: Any]])?.map {
            SubtitleFrames.MenuFrameItem(rect: numbers($0["rect"])!, background: $0["bg"] as! String, foreground: $0["fg"] as! String,
                                         text: $0["text"] as! String, selected: $0["sel"] as! Bool, cap: GtaFixtures.number($0["cap"])!)
        }
    }

    private func card(_ json: [String: Any]) -> SubtitleFrames.MenuFrameCard {
        let rows = (json["rows"] as? [[String: Any]] ?? []).map { row in
            SubtitleFrames.MenuFrameRow(text: row["text"] as! String, caps: row["caps"] as? Bool ?? false, icon: row["icon"] as? String,
                                        iconHeight: GtaFixtures.number(row["iconH"]), value: row["value"] as? String,
                                        valueForeground: row["valueFg"] as? String, valuePicture: row["valuePic"] as? String,
                                        valueHeight: GtaFixtures.number(row["valueH"]))
        }
        let prompts = (json["prompts"] as? [[String: Any]] ?? []).map {
            SubtitleFrames.MenuFramePrompt(rect: numbers($0["rect"])!, text: $0["text"] as! String)
        }
        return SubtitleFrames.MenuFrameCard(rect: numbers(json["rect"])!, rows: rows, title: json["title"] as! String,
                                            titleHeight: GtaFixtures.number(json["titleH"])!, text: json["text"] as! String,
                                            textHeight: GtaFixtures.number(json["textH"])!, background: json["bg"] as! String,
                                            head: json["head"] as? String, label: json["label"] as? Bool ?? false, border: json["border"] as? String,
                                            borderHeight: GtaFixtures.number(json["borderH"]), picture: json["pic"] as? String,
                                            area: numbers(json["area"]), prompts: prompts)
    }
}

#if canImport(Network)
/// Sunucunun kendisi: aynı ipucu, renk ve profil ikinci kez gönderilmez; profil ve renkler yeni bağlanan ekrana, açık
/// menü yeni bağlanan TV'ye de gider.
final class GtaEventServerTests: XCTestCase {
    private func waitUntil(timeout: TimeInterval = 3, _ condition: () -> Bool) async throws {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition() {
            if Date() > deadline { XCTFail("Koşul zamanında sağlanmadı"); return }
            try await Task.sleep(nanoseconds: 20_000_000)
        }
    }

    /// Akıştan `count` olay çerçevesi ("event: …\ndata: …\n\n"); ping ve yorum satırları atlanır.
    private func frames(_ bytes: URLSession.AsyncBytes, count: Int) async throws -> [String] {
        var frames: [String] = []
        var event: String?
        for try await line in bytes.lines {
            if line.hasPrefix("event: ") {
                event = line
            } else if line.hasPrefix("data: "), let current = event {
                event = nil
                if current == "event: ping" { continue }
                frames.append(current + "\n" + line + "\n\n")
                if frames.count == count { break }
            }
        }
        return frames
    }

    func testRepeatedEventsAreSentOnce() async throws {
        let server = SubtitleServer(port: 0)
        let port = try await server.start()
        defer { server.stop() }
        let (bytes, _) = try await URLSession.shared.bytes(from: URL(string: "http://127.0.0.1:\(port)/events?app=1.0.40")!)
        try await waitUntil { server.connectedClients == 1 }
        let hints = [ButtonHint(text: "GERİ", box: TextBox(left: 0.8, top: 0.9, right: 0.9, bottom: 0.95))]
        server.sendHints(hints)
        server.sendHints(hints)
        server.sendProfile(id: "gta6", areas: [])
        server.sendProfile(id: "gta6", areas: [])
        server.sendSpeakerColors(["Lucia": "rgb(1, 2, 3)"])
        server.sendSpeakerColors(["Lucia": "rgb(1, 2, 3)"])
        server.sendHints([])
        server.sendHints(hints)
        let received = try await frames(bytes, count: 5)
        XCTAssertEqual(received, try GtaFixtures.events["repeats"] as? [String])
    }

    func testNewClientGetsProfileSpeakersAndOpenMenu() async throws {
        let server = SubtitleServer(port: 0)
        let port = try await server.start()
        defer { server.stop() }
        server.sendProfile(id: "gta6", areas: [])
        server.sendSpeakerColors(["Lucia": "rgb(1, 2, 3)"])
        let menu = SubtitleFrames.MenuFrame(list: [SubtitleFrames.MenuFrameItem(rect: [0.1, 0.2, 0.3, 0.04], background: "#ffffff",
                                                                                 foreground: "#000000", text: "HARİTA", selected: true, cap: 0.04)])
        server.sendMenu(menu)
        let (bytes, _) = try await URLSession.shared.bytes(from: URL(string: "http://127.0.0.1:\(port)/events?app=1.0.40")!)
        let received = try await frames(bytes, count: 3)
        XCTAssertEqual(received, [SubtitleFrames.profile(id: "gta6", areas: []), SubtitleFrames.speakers(["Lucia": "rgb(1, 2, 3)"]),
                                  SubtitleFrames.menu(menu)])
        server.clearMenu()
        let cleared = try await frames(bytes, count: 1)
        XCTAssertEqual(cleared, [SubtitleFrames.menuClear])
    }

    func testPublishedMenuImageIsServed() async throws {
        let server = SubtitleServer(port: 0)
        let port = try await server.start()
        defer { server.stop() }
        let png = Data([0x89, 0x50, 0x4E, 0x47, 1, 2, 3])
        let path = server.publishImage(png)
        XCTAssertEqual(path, SubtitleFrames.menuImagePath(png))
        try await waitUntil { true }
        let (data, response) = try await URLSession.shared.data(from: URL(string: "http://127.0.0.1:\(port)\(path)")!)
        XCTAssertEqual((response as? HTTPURLResponse)?.statusCode, 200)
        XCTAssertEqual(data, png)
    }
}
#endif
