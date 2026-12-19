// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// GTA 6 telefon bildirim kartının (MessageNotification, NotificationTracker, FramePng, MessageCard, MessageCardWatch)
/// Windows'la (C#) birebir aynı sonucu verdiğinin denemesi. Vektörler windows/tools/ChatVectors ile Windows kodundan
/// üretilir (Fixtures/chat-vectors.json): sentetik kareler çizim komutlarıyla (PhoneVectors'la aynı komutlar), sahte
/// okumalar elle verilir. PNG'ler çözülüp piksellerinin özetiyle karşılaştırılır.
final class MessageNotificationParityTests: XCTestCase {
    typealias Object = [String: Any]
    typealias P = PhoneParityTests

    static let vectors: Object = try! JSONDecoder().decode(P.JSONValue.self, from: PackFixtures.data("chat-vectors.json")).any as! Object

    static let frames: [String: PixelImage] = {
        var frames: [String: PixelImage] = [:]
        for frame in vectors["frames"] as! [Object] { frames[frame["id"] as! String] = P.render(frame) }
        return frames
    }()

    static func frame(_ value: Any?) -> PixelImage? { (value as? String).map { frames[$0]! } }

    static func describe(_ rect: PixelRect?) -> String {
        guard let rect else { return "nil" }
        return "[\(rect.x), \(rect.y), \(rect.w), \(rect.h)]"
    }

    static func rect(_ value: Any?) -> String {
        guard let r = value as? [Int] else { return "nil" }
        return "[\(r[0]), \(r[1]), \(r[2]), \(r[3])]"
    }

    static func fnv(_ bytes: [UInt8]) -> String {
        var h: UInt64 = 14_695_981_039_346_656_037
        for b in bytes {
            h ^= UInt64(b)
            h = h &* 1_099_511_628_211
        }
        return String(format: "%016llx", h)
    }

    /// PNG'yi çözer (imza, parça CRC'leri, zlib başlığı ve Adler-32, süzgeç baytları denetlenir): "w×h özet".
    static func png(_ data: Data) throws -> String {
        let png = [UInt8](data)
        XCTAssertEqual(Array(png.prefix(8)), [137, 80, 78, 71, 13, 10, 26, 10])
        var at = 8
        var width = 0, height = 0
        var idat: [UInt8] = []
        var types: [String] = []
        func big(_ i: Int) -> Int { Int(png[i]) << 24 | Int(png[i + 1]) << 16 | Int(png[i + 2]) << 8 | Int(png[i + 3]) }
        while at < png.count {
            let length = big(at)
            let body = Array(png[(at + 4)..<(at + 8 + length)])
            XCTAssertEqual(UInt32(big(at + 8 + length)), Gzip.crc32(body), "CRC")
            let type = String(decoding: body.prefix(4), as: UTF8.self)
            types.append(type)
            if type == "IHDR" {
                width = Int(body[4]) << 24 | Int(body[5]) << 16 | Int(body[6]) << 8 | Int(body[7])
                height = Int(body[8]) << 24 | Int(body[9]) << 16 | Int(body[10]) << 8 | Int(body[11])
                XCTAssertEqual(Array(body[12...]), [8, 2, 0, 0, 0])
            }
            if type == "IDAT" { idat += body[4...] }
            at += 12 + length
        }
        XCTAssertEqual(types, ["IHDR", "IDAT", "IEND"])
        XCTAssertEqual(idat[0], 0x78)
        XCTAssertEqual((Int(idat[0]) << 8 | Int(idat[1])) % 31, 0, "zlib başlığı")
        let raw = [UInt8](try Gzip.inflate(Data(idat[2..<(idat.count - 4)])))
        var a: UInt32 = 1, b: UInt32 = 0
        for byte in raw {
            a = (a + UInt32(byte)) % 65521
            b = (b + a) % 65521
        }
        let n = idat.count
        XCTAssertEqual(UInt32(idat[n - 4]) << 24 | UInt32(idat[n - 3]) << 16 | UInt32(idat[n - 2]) << 8 | UInt32(idat[n - 1]), b << 16 | a, "Adler-32")
        let stride = width * 3 + 1
        XCTAssertEqual(raw.count, height * stride)
        var rgb: [UInt8] = []
        for row in 0..<height {
            XCTAssertEqual(raw[row * stride], 0, "süzgeç")
            rgb += raw[(row * stride + 1)..<((row + 1) * stride)]
        }
        return "\(width)x\(height) \(fnv(rgb))"
    }

    static func png(_ value: Any?) -> String {
        guard let o = value as? Object else { return "nil" }
        return "\(o["w"] as! Int)x\(o["h"] as! Int) \(o["hash"] as! String)"
    }

    // MARK: - Denemeler

    func testFramesAreRebuiltExactly() {
        for frame in Self.vectors["frames"] as! [Object] {
            XCTAssertEqual(P.hash(Self.frames[frame["id"] as! String]!), frame["hash"] as! String, frame["id"] as! String)
        }
        XCTAssertGreaterThan(Self.frames.count, 60)
    }

    func testBubbleLightOnEveryColor() {
        let grid = Self.vectors["lightGrid"] as! Object
        var h: UInt64 = 14_695_981_039_346_656_037
        var count = 0
        for r in 0..<256 {
            for g in 0..<256 {
                for b in 0..<256 {
                    let light = MessageNotification.isBubbleLight(r, g, b)
                    if light { count += 1 }
                    h ^= light ? 1 : 0
                    h = h &* 1_099_511_628_211
                }
            }
        }
        XCTAssertEqual(count, grid["count"] as! Int)
        XCTAssertEqual(String(format: "%016llx", h), grid["hash"] as! String)
    }

    /// Kartın yeri, renkleri, işaretleri ve işaretlerin PNG'si.
    func testFindColorsAndBadges() throws {
        var found = 0, badges = 0
        for item in Self.vectors["finds"] as! [Object] {
            let id = item["frame"] as! String
            let image = Self.frames[id]!
            let box = MessageNotification.find(image)
            XCTAssertEqual(P.describe(box), P.describe(P.box(item["box"])), "\(id) kart")
            if box != nil { found += 1 }
            for check in item["checks"] as! [Object] {
                let region = P.box(check["box"])!
                let colors = MessageNotification.colors(image, region)
                XCTAssertEqual(colors.background, check["background"] as! String, "\(id) zemin")
                XCTAssertEqual(colors.foreground, check["foreground"] as! String, "\(id) yazı")
                for expected in check["badges"] as! [Object] {
                    let nameBottom = P.double(expected["nameBottom"])
                    let badge = MessageNotification.badge(image, region, nameBottom: nameBottom)
                    XCTAssertEqual(Self.describe(badge), Self.rect(expected["rect"]), "\(id) işaret \(nameBottom)")
                    if let badge {
                        badges += 1
                        XCTAssertEqual(try Self.png(FramePng.encode(image, badge)), Self.png(expected["png"]), "\(id) işaret PNG")
                    }
                }
            }
        }
        XCTAssertGreaterThan(found, 20)
        XCTAssertGreaterThan(badges, 300)
    }

    func testNeighbourColorThreshold() {
        let original = MessageNotification.similar
        defer { MessageNotification.similar = original }
        for item in Self.vectors["similar"] as! [Object] {
            MessageNotification.similar = item["similar"] as! Int
            let id = item["frame"] as! String
            XCTAssertEqual(P.describe(MessageNotification.find(Self.frames[id]!)), P.describe(P.box(item["box"])), "\(id) eşik \(item["similar"]!)")
        }
    }

    func testPngRegions() throws {
        for item in Self.vectors["pngs"] as! [Object] {
            let image = Self.frames[item["frame"] as! String]!
            let data = FramePng.encode(image, x: item["x"] as! Int, y: item["y"] as! Int, width: item["w"] as! Int, height: item["h"] as! Int)
            XCTAssertEqual(try Self.png(data), Self.png(item["png"]), "\(item)")
        }
        let image = Self.frames["card-360"]!
        XCTAssertTrue(FramePng.dataUrl(image, x: 0, y: 0, width: 4, height: 4).hasPrefix("data:image/png;base64,iVBORw0KGgo"))
        XCTAssertEqual(FramePng.encode(PixelImage(width: 0, height: 0), x: 0, y: 0, width: 1, height: 1), Data())
    }

    func testRegionSignatures() {
        for item in Self.vectors["signatures"] as! [Object] {
            let signature = RegionSignature.of(Self.frames[item["frame"] as! String]!, P.box(item["box"])!)
            XCTAssertEqual(Self.fnv(signature), item["hash"] as! String, "\(item)")
        }
    }

    func testTrackerScripts() {
        for (index, script) in (Self.vectors["trackers"] as! [[Object]]).enumerated() {
            let tracker = NotificationTracker()
            for step in script {
                let now = Int64(step["now"] as! Int)
                let shown = tracker.next(P.box(step["found"]), nowMs: now, frame: Self.frame(step["frame"]))
                XCTAssertEqual(P.describe(shown), P.describe(P.box(step["shown"])), "betik \(index), \(now) ms")
            }
        }
    }

    func testCardWatch() {
        for (index, script) in (Self.vectors["watch"] as! [[Object]]).enumerated() {
            let watch = MessageCardWatch()
            for step in script {
                let now = Int64(step["now"] as! Int)
                let card = watch.update(Self.frame(step["frame"])!, nowMs: now, phoneOpen: step["phone"] as! Bool)
                XCTAssertEqual(P.describe(card), P.describe(P.box(step["card"])), "betik \(index), \(now) ms")
                XCTAssertEqual(watch.card, card)
                XCTAssertEqual(watch.colors?.background, step["background"] as? String, "betik \(index), \(now) ms zemin")
                XCTAssertEqual(watch.colors?.foreground, step["foreground"] as? String, "betik \(index), \(now) ms yazı")
                XCTAssertTrue(watch.frame === Self.frame(step["kept"]), "betik \(index), \(now) ms kare")
            }
        }
    }

    func testCardReadings() {
        for item in Self.vectors["cards"] as! [Object] {
            let reading = Reading(lines: P.lines(item["lines"]))
            let shaped = MessageCard.shape(reading)
            let label = reading.text
            XCTAssertEqual(shaped.lines, P.lines(item["shaped"]), label)
            XCTAssertEqual(Gta6Text.isCallCard(reading), item["call"] as! Bool, label)
            XCTAssertEqual(P.describe(MessageCard.retryStrip(reading)), P.describe(P.box(item["retry"])), label)
            XCTAssertEqual(P.describe(MessageCard.retryStrip(shaped)), P.describe(P.box(item["retryShaped"])), label)
            XCTAssertEqual(P.lines(item["lines"]).map { MessageCard.keepsAsIs($0.text) }, item["keep"] as! [Bool], label)
            // İzleyici: arama kartında saklanan satırlar değişmez.
            let watch = MessageCardWatch()
            let before = Reading(lines: [TextLine("Önceki")])
            _ = watch.note(before)
            XCTAssertEqual(watch.note(reading), shaped, label)
            XCTAssertEqual(watch.cardLines, item["call"] as! Bool ? before : shaped, label)
        }
    }

    func testChatBubbles() throws {
        for item in Self.vectors["chats"] as! [Object] {
            let text = item["text"] as! String
            let colors = (item["background"] as? String).map { ($0, item["foreground"] as! String) }
            let frame = Self.frame(item["frame"])
            let cardLines = (item["cardLines"] as? [Object]).map { Reading(lines: P.lines($0)) }
            let chat = MessageCard.chat(text: text, card: P.box(item["card"]), colors: colors.map { (background: $0.0, foreground: $0.1) },
                                        frame: frame, cardLines: cardLines)
            guard let expected = item["chat"] as? Object else {
                XCTAssertNil(chat, text)
                continue
            }
            let label = "\(text) / \(item["frame"] ?? "-")"
            guard let chat else { return XCTFail("balon yok: \(label)") }
            XCTAssertEqual(chat.sender, expected["sender"] as? String, label)
            XCTAssertEqual(chat.message, expected["message"] as! String, label)
            XCTAssertEqual(P.describe(chat.box), P.describe(P.box(expected["box"])), label)
            XCTAssertEqual(chat.background, expected["background"] as? String, label)
            XCTAssertEqual(chat.foreground, expected["foreground"] as? String, label)
            XCTAssertEqual(Self.describe(chat.badge), Self.rect(expected["badge"]), label)
            XCTAssertEqual(chat.senderLineFound, expected["senderLine"] as! Bool, label)
            if let badge = chat.badge, let frame { XCTAssertEqual(try Self.png(FramePng.encode(frame, badge)), Self.png(expected["png"]), label) }
        }
    }
}
