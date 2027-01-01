// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// GTA 6 menü okumasının Windows'la birebir aynı olduğunu sınar: Fixtures/menu-vectors.json, windows/tools/MenuVectors
/// ile Windows çekirdeğinden üretilir (sentetik kareler, sahte yazı tanıyıcının kayıtlı okumaları ve beklenen çıktılar).
/// Yazı tanımaya giden her görüntünün boyutu ve özeti de karşılaştırılır: kırpma, büyütme ve siyah-üstü-beyaz çevirme
/// aynı pikselleri üretmelidir.
final class GtaMenuParityTests: XCTestCase {
    /// Vektörler ve kareler bir kez yüklenir (kareleri açmak hata ayıklama derlemesinde birkaç saniye sürer).
    private static let loaded: Result<(root: [String: Any], frames: [PixelImage]), Error> = Result {
        let root = try XCTUnwrap(PackFixtures.json("menu-vectors.json") as? [String: Any])
        let frames = try (root["frames"] as! [[String: Any]]).map { frame in
            let width = frame["w"] as! Int, height = frame["h"] as! Int
            let raw = [UInt8](try Gzip.decompress(Data(base64Encoded: frame["rgb"] as! String)!))
            XCTAssertEqual(raw.count, width * height * 3)
            var pixels = [UInt32](repeating: 0, count: width * height)
            for i in 0..<(width * height) { pixels[i] = PixelImage.opaque(Int(raw[i * 3]), Int(raw[i * 3 + 1]), Int(raw[i * 3 + 2])) }
            return PixelImage(width: width, height: height, pixels: pixels)
        }
        return (root, frames)
    }

    private var root: [String: Any] = [:]
    private var frames: [PixelImage] = []

    override func setUpWithError() throws {
        (root, frames) = try Self.loaded.get()
    }

    // MARK: Yardımcılar

    /// Sahte tanıyıcının kayıtlı okumalarını sırayla verir; gelen görüntünün boyutu ve özeti kayıttakiyle aynı olmalı.
    private final class ReplayReader: RegionReader {
        let calls: [[String: Any]]
        var index = 0
        var failures: [String] = []

        init(_ calls: [[String: Any]]) { self.calls = calls }

        func read(_ image: PixelImage) throws -> RegionReading {
            guard index < calls.count else {
                failures.append("fazladan okuma #\(index) (\(image.width)×\(image.height))")
                index += 1
                return RegionReading(lines: [])
            }
            let call = calls[index]
            index += 1
            let expected = "\(call["w"] as! Int)×\(call["h"] as! Int) \(call["hash"] as! String)"
            let actual = "\(image.width)×\(image.height) \(GtaMenuParityTests.hash(image))"
            if expected != actual { failures.append("okuma #\(index - 1): beklenen \(expected), gelen \(actual)") }
            let lines = (call["lines"] as! [[String: Any]]).map { line -> TextLine in
                let box = line["box"] as! [Double]
                return TextLine(line["text"] as! String, box: TextBox(left: box[0], top: box[1], right: box[2], bottom: box[3]))
            }
            return RegionReading(lines: lines)
        }
    }

    static func hash(_ image: PixelImage) -> String {
        var hash: UInt32 = 2_166_136_261
        for p in image.pixels.prefix(image.width * image.height) {
            for shift: UInt32 in [16, 8, 0] {
                hash ^= (p >> shift) & 0xFF
                hash = hash &* 16_777_619
            }
        }
        return String(format: "%08x", hash)
    }

    /// PNG'nin boyutu ve açılmış piksel baytlarının özeti (Windows'taki üreticiyle aynı; sıkıştırmadan bağımsız).
    static func pngToken(_ png: Data) -> String {
        let bytes = [UInt8](png)
        func be(_ at: Int) -> Int { Int(bytes[at]) << 24 | Int(bytes[at + 1]) << 16 | Int(bytes[at + 2]) << 8 | Int(bytes[at + 3]) }
        var idat: [UInt8] = []
        var at = 8
        while at < bytes.count {
            let length = be(at)
            if String(bytes: bytes[(at + 4)..<(at + 8)], encoding: .ascii) == "IDAT" { idat += bytes[(at + 8)..<(at + 8 + length)] }
            at += 12 + length
        }
        let raw = (try? Gzip.inflate(Data(idat[2..<(idat.count - 4)]))) ?? Data()
        var hash: UInt32 = 2_166_136_261
        for b in raw {
            hash ^= UInt32(b)
            hash = hash &* 16_777_619
        }
        return "png:\(be(16))x\(be(20)):" + String(format: "%08x", hash)
    }

    private func rect(_ r: PixelRect?) -> Any { r.map { [$0.x, $0.y, $0.w, $0.h] as Any } ?? NSNull() }

    private func color(_ c: Rgb?) -> Any { c.map { [$0.r, $0.g, $0.b] as Any } ?? NSNull() }

    private func box(_ b: MenuBox?) -> Any {
        guard let b else { return NSNull() }
        return ["rect": rect(b.rect), "line": color(b.line), "lineHeight": b.lineHeight, "bg": color(b.bg), "label": b.label] as [String: Any]
    }

    private func card(_ c: MenuCard?) -> Any {
        guard let c else { return NSNull() }
        return [
            "rect": rect(c.rect), "border": color(c.border), "borderHeight": c.borderHeight, "picture": rect(c.picture), "head": c.head,
            "title": c.title, "label": c.label, "bg": color(c.bg), "below": c.below,
            "rows": c.rows.map { r -> [String: Any] in
                ["text": r.text, "caps": r.caps, "icon": rect(r.icon), "value": r.value, "valueRect": rect(r.valueRect), "valueColor": color(r.valueColor)]
            },
        ] as [String: Any]
    }

    private func same(_ actual: Any, _ expected: Any?, _ message: String, file: StaticString = #filePath, line: UInt = #line) {
        let a = actual as AnyObject, e = (expected ?? NSNull()) as AnyObject
        if !a.isEqual(e) { XCTFail("\(message)\n  beklenen: \(e)\n  gelen:    \(a)", file: file, line: line) }
    }

    // MARK: Denemeler

    func testVisionMatchesWindows() {
        let vectors = root["vision"] as! [[String: Any]]
        XCTAssertEqual(vectors.count, frames.count)
        for v in vectors {
            let i = v["frame"] as! Int
            let frame = frames[i]
            let bar: Any = GtaMenuVision.hubBar(frame).map { ["words": $0.words.map { rect($0) }, "selected": $0.selected] as [String: Any] } ?? NSNull()
            same(bar, v["hubBar"], "kare \(i) sekme çubuğu")
            XCTAssertEqual(GtaMenuVision.mapIcons(frame), v["mapIcons"] as? Int, "kare \(i) harita simgeleri")
            same(box(GtaMenuVision.fixedCard(frame)), v["fixedCard"], "kare \(i) sabit kart")
            same(box(GtaMenuVision.cursorCard(frame)), v["cursorCard"], "kare \(i) imleç kartı")
        }
    }

    func testCardReadingMatchesWindows() {
        let vectors = root["cards"] as! [[String: Any]]
        XCTAssertFalse(vectors.isEmpty)
        for v in vectors {
            let i = v["frame"] as! Int
            let kind = v["kind"] as! String
            let frame = frames[i]
            guard let found = kind == "fixed" ? GtaMenuVision.fixedCard(frame) : GtaMenuVision.cursorCard(frame) else {
                XCTFail("kare \(i) \(kind): kart bulunamadı")
                continue
            }
            same(box(found), v["box"], "kare \(i) \(kind) kutu")
            let replay = ReplayReader(v["reader"] as! [[String: Any]])
            let reader = GtaPhoneReader(reader: replay)
            same(card(GtaMenuCards.read(frame, reader: reader, box: found)), v["card"], "kare \(i) \(kind) kart")
            XCTAssertEqual(GtaMenuCards.hasPrompts(frame, found.rect), v["hasPrompts"] as? Bool, "kare \(i) \(kind) ipucu yeri")
            if !(v["prompts"] is NSNull) {
                let prompts = GtaMenuCards.readPrompts(frame, reader: reader, box: found).map { ["text": $0.text, "rect": rect($0.rect)] as [String: Any] }
                same(prompts, v["prompts"], "kare \(i) \(kind) ipuçları")
            }
            XCTAssertEqual(replay.failures, [], "kare \(i) \(kind) okumalar")
            XCTAssertEqual(replay.index, replay.calls.count, "kare \(i) \(kind) okuma sayısı")
        }
    }

    func testTextHelpersMatchWindows() {
        for v in root["texts"] as! [[String: Any]] {
            let text = v["text"] as! String
            XCTAssertEqual(GtaMenuCards.valueText(text), v["valueText"] as? String, "değer: \(text)")
            XCTAssertEqual(GtaMenuCards.isCaps(text), v["isCaps"] as? Bool, "büyük harf: \(text)")
            let prepared = GtaMenuWatcher.prepare(text)
            XCTAssertEqual(prepared.request, v["prepare"] as? String, "istek: \(text)")
            XCTAssertEqual(prepared.cut, v["cut"] as? Bool, "kesik: \(text)")
        }
        let watcher = GtaMenuWatcher(reader: { nil }, translator: { nil }, pack: { _ in nil }, send: { _ in }, clear: {})
        watcher.culture = { Locale(identifier: "tr_TR") }
        for v in root["uppers"] as! [[String: Any]] {
            XCTAssertEqual(watcher.upper(v["translated"] as! String, v["en"] as! String), v["upper"] as? String)
        }
        for v in root["templates"] as! [[String: Any]] {
            let template = LineTemplate.strip(v["line"] as! String)
            XCTAssertEqual(template.plain, v["plain"] as? String)
            XCTAssertEqual(template.icons, v["icons"] as? [String])
            XCTAssertEqual(template.colors, v["colors"] as? [String])
            XCTAssertEqual(template.key, v["key"] as? String)
            XCTAssertEqual(template.fill(v["translated"] as! String), v["fill"] as? String)
        }
    }

    func testWatcherScenariosMatchWindows() throws {
        let pack = root["pack"] as! [String: String]
        for scenario in root["scenarios"] as! [[String: Any]] {
            let name = scenario["name"] as! String
            let replay = ReplayReader(scenario["reader"] as! [[String: Any]])
            var time: Int64 = 0
            var events: [Any] = []
            var notes: [String] = []
            let watcher = GtaMenuWatcher(
                reader: { replay }, translator: { nil }, pack: { pack[$0] },
                send: { overlay in
                    let payload = try! JSONSerialization.jsonObject(with: overlay.json())
                    // TV'ye giden `menu` olayı (MenuFrame'e çevrilmiş) izleyicinin yüküyle aynı JSON'u taşır.
                    let frame = SubtitleFrames.menu(SubtitleFrames.MenuFrame(overlay))
                    let data = frame.components(separatedBy: "\ndata: ")[1].trimmingCharacters(in: .whitespacesAndNewlines)
                    let sent = try! JSONSerialization.jsonObject(with: Data(data.utf8))
                    XCTAssertEqual(sent as? NSDictionary, payload as? NSDictionary, "menu olayı")
                    events.append(["send": payload])
                },
                clear: { events.append(["clear": true]) },
                clock: { time }, publishImage: { GtaMenuParityTests.pngToken($0) },
                executor: { $0() }, translationExecutor: { _ in })
            watcher.culture = { Locale(identifier: "tr_TR") }
            watcher.note = { notes.append($0) }
            let probes: [TextBox] = [
                TextBox(left: 0.45, top: 0.03, right: 0.5, bottom: 0.05), TextBox(left: 0.1, top: 0.1, right: 0.2, bottom: 0.15),
                TextBox(left: 0.55, top: 0.47, right: 0.6, bottom: 0.53), TextBox(left: 0.56, top: 0.6, right: 0.6, bottom: 0.66),
                TextBox(left: 0.02, top: 0.2, right: 0.2, bottom: 0.22), TextBox(left: 0.4, top: 0.9, right: 0.6, bottom: 0.92),
                TextBox(left: 0.8, top: 0.8, right: 0.9, bottom: 0.9), TextBox(left: 0.05, top: 0.3, right: 0.25, bottom: 0.32),
            ]
            for (n, step) in (scenario["steps"] as! [[String: Any]]).enumerated() {
                time = Int64(step["time"] as! Int)
                events = []
                notes = []
                let before = replay.index
                watcher.step(frames[step["frame"] as! Int])
                let label = "\(name) adım \(n) (t=\(time))"
                same(events, step["events"], "\(label) olaylar")
                XCTAssertEqual(notes, step["notes"] as? [String], "\(label) kayıt")
                XCTAssertEqual(probes.map(watcher.covers), step["covers"] as? [Bool], "\(label) örtü")
                XCTAssertEqual(replay.index - before, step["readerCalls"] as? Int, "\(label) okuma sayısı")
            }
            XCTAssertEqual(replay.failures, [], "\(name) okumalar")
            XCTAssertEqual(replay.index, replay.calls.count, "\(name) okuma sayısı")
        }
    }

    func testHubRespectsTargetLanguage() {
        let scenario = (root["scenarios"] as! [[String: Any]]).first { $0["name"] as? String == "hub" }!
        for language in ["ar", "az", "tr_TR"] {
            let replay = ReplayReader(scenario["reader"] as! [[String: Any]])
            var output: [String] = []
            let watcher = GtaMenuWatcher(
                reader: { replay }, translator: { nil }, pack: { _ in "اختبار" },
                send: { output = $0.list?.map { $0.text } ?? [] }, clear: {},
                clock: { 0 }, executor: { $0() }, translationExecutor: { _ in })
            watcher.culture = { Locale(identifier: language) }
            watcher.feed(frames[8])
            XCTAssertEqual(output.count, 6)
            XCTAssertTrue(output.allSatisfy { ($0 == "اختبار") == (language != "tr_TR") }, language)
        }
    }

    func testHubUsesEngineOnceWithoutPack() {
        let scenario = (root["scenarios"] as! [[String: Any]]).first { $0["name"] as? String == "hub" }!
        let replay = ReplayReader(scenario["reader"] as! [[String: Any]])
        var output: [String] = []
        var requests: [String] = []
        var time: Int64 = 0
        let engine = MenuTranslator(batchSize: 6) { lines in
            requests += lines
            return lines.map { _ in "ترجمة" }
        }
        let watcher = GtaMenuWatcher(
            reader: { replay }, translator: { engine }, pack: { _ in nil },
            send: { output = $0.list?.map { $0.text } ?? [] }, clear: {},
            clock: { time }, executor: { $0() }, translationExecutor: { $0() })
        watcher.culture = { Locale(identifier: "ar") }
        watcher.feed(frames[8])
        time = 500
        watcher.feed(frames[8])
        XCTAssertEqual(output, Array(repeating: "ترجمة", count: 6))
        XCTAssertEqual(Set(requests).count, 6)
        XCTAssertEqual(requests.count, 6)
        XCTAssertEqual(replay.index, 1)
    }

    /// `feed`: aralık dolmadan gelen kare atlanır; ilk kare izleyiciyi başlatır; okuyucu menüyü 2,5 sn doğrulamazsa
    /// örtü kalkar.
    func testFeedThrottlesAndDropsStaleOverlay() {
        let scenario = (root["scenarios"] as! [[String: Any]]).first { $0["name"] as? String == "hub" }!
        let replay = ReplayReader(scenario["reader"] as! [[String: Any]])
        var time: Int64 = 0
        var sent = 0
        var cleared = 0
        var notes: [String] = []
        let watcher = GtaMenuWatcher(reader: { replay }, translator: { nil }, pack: { _ in nil }, send: { _ in sent += 1 },
                                     clear: { cleared += 1 }, clock: { time }, executor: { $0() }, translationExecutor: { _ in })
        watcher.note = { notes.append($0) }
        let hub = frames[8]
        watcher.feed(hub)
        XCTAssertEqual(sent, 1)
        XCTAssertEqual(notes, ["menü izleyicisi başladı", "menü: ana liste, 6 satır"])
        time = 100
        watcher.feed(hub)
        XCTAssertEqual(replay.index, 1, "aralık dolmadan okunmaz")
        time = 3000
        watcher.feed(hub)
        XCTAssertEqual(cleared, 1, "doğrulanmayan örtü kalkar")
        XCTAssertTrue(notes.contains("menü: doğrulanmadı, kalktı"))
        XCTAssertEqual(sent, 2, "kalkan örtü menü hâlâ ekrandaysa yeniden gönderilir")
        watcher.enabled = { false }
        time = 3400
        watcher.feed(hub)
        XCTAssertEqual(cleared, 2)
    }

    /// Örtü yükü Windows'taki JSON anahtarlarıyla ve sırasıyla yazılır; boş alanlar yükte bulunmaz.
    func testOverlayJsonShape() throws {
        let overlay = MenuOverlay(tabs: [MenuOverlayItem(rect: [0.1, 0.2, 0.3, 0.4], bg: "#000000", fg: "#ffffff", text: "HARİTA", sel: true, cap: 0.0222)],
                                  cards: [MenuOverlayCard(rect: [0, 0, 1, 1], rows: [MenuOverlayRow(text: "Para", value: "$5")], title: "", titleH: 0.0267,
                                                          text: "Para", textH: 0.0244, bg: "#1c1c24")],
                                  list: nil, full: true)
        let json = String(data: overlay.json(), encoding: .utf8)!
        XCTAssertEqual(json, ##"{"cards":[{"bg":"#1c1c24","rect":[0,0,1,1],"rows":[{"text":"Para","value":"$5"}],"text":"Para","textH":0.0244,"title":"","titleH":0.0267}],"full":true,"kind":"menu","tabs":[{"bg":"#000000","cap":0.0222,"fg":"#ffffff","rect":[0.1,0.2,0.3,0.4],"sel":true,"text":"HARİTA"}]}"##)
    }
}
