// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// Telefon alt sisteminin Windows'la (C#) birebir aynı sonucu verdiğinin denemesi. Vektörler
/// windows/tools/PhoneVectors ile Windows kodundan üretilir (Fixtures/phone-vectors.json): sentetik kareler çizim
/// komutlarıyla, sahte yazı tanımanın okumaları betikle verilir; kareler, okuyucuya giden görüntüler (boy ve özet) ve
/// bütün çıktılar karşılaştırılır.
final class PhoneParityTests: XCTestCase {
    typealias Object = [String: Any]

    /// JSONSerialization ondalık sayıları son basamakta yanlış okuyabiliyor; JSONDecoder sayıyı tam okur.
    static let vectors: Object = try! JSONDecoder().decode(JSONValue.self, from: PackFixtures.data("phone-vectors.json")).any as! Object

    /// JSON değeri; sayılar Int (tamsayı yazılmışsa) ya da Double olarak tam okunur.
    enum JSONValue: Decodable {
        case null, bool(Bool), int(Int), double(Double), string(String), array([JSONValue]), object([String: JSONValue])

        init(from decoder: Decoder) throws {
            let c = try decoder.singleValueContainer()
            if c.decodeNil() { self = .null } else if let b = try? c.decode(Bool.self) { self = .bool(b) } else if let i = try? c.decode(Int.self) {
                self = .int(i)
            } else if let d = try? c.decode(Double.self) { self = .double(d) } else if let s = try? c.decode(String.self) { self = .string(s) } else if let a = try? c.decode([JSONValue].self) {
                self = .array(a)
            } else { self = .object(try c.decode([String: JSONValue].self)) }
        }

        var any: Any {
            switch self {
            case .null: return NSNull()
            case let .bool(b): return b
            case let .int(i): return i
            case let .double(d): return d
            case let .string(s): return s
            case let .array(a): return a.map(\.any)
            case let .object(o): return o.mapValues(\.any)
            }
        }
    }

    static let frames: [String: PixelImage] = {
        var frames: [String: PixelImage] = [:]
        for frame in vectors["frames"] as! [Object] { frames[frame["id"] as! String] = render(frame) }
        return frames
    }()

    // MARK: - Kareler

    /// C# üreticisindeki Canvas'ın aynısı (yalnız tamsayı işlemleri).
    static func render(_ frame: Object) -> PixelImage {
        let w = frame["w"] as! Int, h = frame["h"] as! Int
        var channels = [[Int]](repeating: [Int](repeating: 0, count: w * h), count: 3)
        func set(_ x: Int, _ y: Int, _ r: Int, _ g: Int, _ b: Int) {
            if x < 0 || y < 0 || x >= w || y >= h { return }
            channels[0][y * w + x] = r
            channels[1][y * w + x] = g
            channels[2][y * w + x] = b
        }
        func off(_ uy: Int, _ shear: Int, _ pivot: Int) -> Int { (uy - pivot) * shear / 1000 }
        func inRound(_ ux: Int, _ uy: Int, _ x: Int, _ y: Int, _ w: Int, _ h: Int, _ radius: Int) -> Bool {
            if radius <= 0 { return true }
            let cx = ux < x + radius ? x + radius : ux >= x + w - radius ? x + w - radius - 1 : ux
            let cy = uy < y + radius ? y + radius : uy >= y + h - radius ? y + h - radius - 1 : uy
            let dx = ux - cx, dy = uy - cy
            return dx * dx + dy * dy <= radius * radius
        }
        for op in frame["ops"] as! [[Any]] {
            let v = op.dropFirst().map { $0 as! Int }
            switch op[0] as! String {
            case "fill":
                for y in 0..<h { for x in 0..<w { set(x, y, v[0], v[1], v[2]) } }
            case "vgrad":
                let d = max(1, h - 1)
                for y in 0..<h {
                    let r = v[0] + (v[3] - v[0]) * y / d, g = v[1] + (v[4] - v[1]) * y / d, b = v[2] + (v[5] - v[2]) * y / d
                    for x in 0..<w { set(x, y, r, g, b) }
                }
            case "noise":
                var s = UInt32(truncatingIfNeeded: v[0])
                let amp = v[1]
                for i in 0..<(w * h) {
                    for ch in 0..<3 {
                        s ^= s << 13
                        s ^= s >> 17
                        s ^= s << 5
                        let d = Int(s % UInt32(2 * amp + 1)) - amp
                        channels[ch][i] = min(max(channels[ch][i] + d, 0), 255)
                    }
                }
            case "rrect":
                let (x, y, rw, rh, radius, shear, pivot) = (v[0], v[1], v[2], v[3], v[4], v[8], v[9])
                for uy in y..<(y + rh) {
                    let o = off(uy, shear, pivot)
                    for ux in x..<(x + rw) where inRound(ux, uy, x, y, rw, rh, radius) { set(ux + o, uy, v[5], v[6], v[7]) }
                }
            case "ink":
                let (x, y, iw, ih, seed, shear, pivot) = (v[0], v[1], v[2], v[3], v[7], v[8], v[9])
                for uy in y..<(y + ih) {
                    let o = off(uy, shear, pivot)
                    let row = uy - y
                    for ux in x..<(x + iw) {
                        let col = ux - x
                        let ch = col / 6
                        var hash = UInt32(truncatingIfNeeded: seed) &* 2_654_435_761 &+ UInt32(truncatingIfNeeded: ch) &* 40503
                        hash ^= hash >> 15
                        let space = ch > 0 && hash % 6 == 0
                        let top = (hash >> 8) & 1 == 0 ? ih / 3 : 0
                        if col % 6 < 4 && !space && row >= top && ((row + col) & 1 == 0 || col % 6 == 0) { set(ux + o, uy, v[4], v[5], v[6]) }
                    }
                }
            default:
                XCTFail("bilinmeyen çizim komutu \(op[0])")
            }
        }
        var pixels = [UInt32](repeating: 0, count: w * h)
        for i in 0..<(w * h) { pixels[i] = PixelImage.opaque(channels[0][i], channels[1][i], channels[2][i]) }
        return PixelImage(width: w, height: h, pixels: pixels)
    }

    /// R, G, B baytlarının FNV-1a 64 özeti (üreticideki Vectors.Hash).
    static func hash(_ image: PixelImage) -> String {
        var h: UInt64 = 14_695_981_039_346_656_037
        for p in image.pixels.prefix(image.width * image.height) {
            for shift: UInt32 in [16, 8, 0] {
                h ^= UInt64((p >> shift) & 0xFF)
                h = h &* 1_099_511_628_211
            }
        }
        return String(format: "%016llx", h)
    }

    /// Sahte yazı tanıma: betikteki okumaları sırayla verir, gelen görüntülerin boyunu ve özetini yazar.
    final class ScriptReader: RegionReader {
        var script: [[TextLine]] = []
        var next = 0
        var calls: [String] = []

        func begin(_ script: [[TextLine]]) {
            self.script = script
            next = 0
            calls = []
        }

        func read(_ image: PixelImage) throws -> RegionReading {
            calls.append("\(image.width)x\(image.height) \(PhoneParityTests.hash(image))")
            let lines = next < script.count ? script[next] : []
            next += 1
            return RegionReading(lines: lines)
        }
    }

    // MARK: - JSON yardımcıları

    static func double(_ value: Any?) -> Double { (value as? Double) ?? Double(value as! Int) }

    static func box(_ value: Any?) -> TextBox? {
        guard let array = value as? [Any] else { return nil }
        return TextBox(left: double(array[0]), top: double(array[1]), right: double(array[2]), bottom: double(array[3]))
    }

    static func lines(_ value: Any?) -> [TextLine] {
        (value as! [Object]).map { TextLine($0["t"] as! String, box: box($0["b"])) }
    }

    static func string(_ value: Any?) -> String? { value as? String }

    static func calls(_ value: Any?) -> [String] {
        (value as! [Object]).map { "\($0["w"] as! Int)x\($0["h"] as! Int) \($0["hash"] as! String)" }
    }

    static func describe(_ box: TextBox?) -> String {
        guard let box else { return "nil" }
        return "[\(box.left), \(box.top), \(box.right), \(box.bottom)]"
    }

    static func describe(_ pieces: [PhonePiece]) -> [String] {
        pieces.map { "\($0.kind.rawValue)|\($0.text)|\($0.name ?? "<nil>")|\(describe($0.box))" }
    }

    static func pieces(_ value: Any?) -> [String] {
        (value as! [Object]).map { "\($0["k"] as! String)|\($0["t"] as! String)|\(string($0["n"]) ?? "<nil>")|\(describe(box($0["b"])))" }
    }

    static func describe(_ lines: [PhoneOcrLine]) -> [String] {
        lines.map { "\($0.text)|\($0.rect.x),\($0.rect.y),\($0.rect.w),\($0.rect.h)" }
    }

    static func ocr(_ value: Any?) -> [PhoneOcrLine] {
        (value as! [Object]).map { item in
            let r = item["r"] as! [Int]
            return PhoneOcrLine(item["t"] as! String, rect: PixelRect(x: r[0], y: r[1], w: r[2], h: r[3]))
        }
    }

    static func rect(_ value: Any?) -> PixelRect {
        let r = value as! [Int]
        return PixelRect(x: r[0], y: r[1], w: r[2], h: r[3])
    }

    // MARK: - Denemeler

    func testFramesAreRebuiltExactly() {
        for frame in Self.vectors["frames"] as! [Object] {
            let id = frame["id"] as! String
            XCTAssertEqual(Self.hash(Self.frames[id]!), frame["hash"] as! String, "kare \(id) aynı çizilmedi")
        }
    }

    func testPhoneScreenSearchAndMeasures() {
        for entry in Self.vectors["screens"] as! [Object] {
            let id = entry["frame"] as! String
            let image = Self.frames[id]!
            let search = PhoneScreen.search(image, trace: true)
            XCTAssertEqual(Self.describe(search.screen), Self.describe(Self.box(entry["screen"])), "\(id): ekran")
            XCTAssertEqual(PhoneScreen.find(image), search.screen, id)
            XCTAssertEqual(search.rejection, Self.string(entry["rejection"]), "\(id): eleme nedeni")
            XCTAssertEqual(search.trace, entry["trace"] as! [String], "\(id): iz")
            for metric in entry["metrics"] as! [Object] {
                let box = Self.box(metric["box"])!
                let label = "\(id) \(Self.describe(box))"
                XCTAssertEqual(PhoneScreen.medianLuma(image, box), metric["medianLuma"] as! Int, label)
                XCTAssertEqual(PhoneScreen.screenShare(image, box), Self.double(metric["screenShare"]), label)
                XCTAssertEqual(PhoneScreen.stillThere(image, box), metric["stillThere"] as! Bool, label)
                XCTAssertEqual(PhoneScreen.textRowShare(image, box), Self.double(metric["textRowShare"]), label)
                let stats = PhoneScreen.uiStats(image, box)
                let expected = metric["uiStats"] as! [Any]
                XCTAssertEqual(stats.median, expected[0] as! Int, label)
                XCTAssertEqual(stats.background, Self.double(expected[1]), label)
                XCTAssertEqual(stats.ink, Self.double(expected[2]), label)
                XCTAssertEqual(PhoneScreen.looksLikeUi(image, box), metric["looksLikeUi"] as! Bool, label)
                XCTAssertEqual(PhoneTilt.angle(image, box), Self.double(metric["angle"]), label)
                let signature = RegionSignature.of(image, box).map { String(format: "%02x", $0) }.joined()
                XCTAssertEqual(signature, metric["signature"] as! String, label)
                XCTAssertEqual(Self.hash(PhoneTilt.stretched(image.area(box)!)), metric["stretchedHash"] as! String, label)
            }
            for item in entry["darkOnLight"] as! [Object] {
                XCTAssertEqual(PhoneScreen.darkOnLight(image, Self.box(item["box"])!), item["value"] as! Bool, "\(id) koyu yazı")
            }
            for item in entry["colors"] as! [Object] {
                let colors = PhoneColors.measure(image, Self.box(item["box"])!)
                XCTAssertEqual(colors.background, item["bg"] as! String, "\(id) zemin rengi")
                XCTAssertEqual(colors.foreground, item["fg"] as! String, "\(id) yazı rengi")
            }
        }
        for item in Self.vectors["phoneShaped"] as! [Object] {
            XCTAssertEqual(PhoneScreen.phoneShaped(Self.box(item["box"])!, widthPx: item["w"] as! Int, heightPx: item["h"] as! Int), item["value"] as! Bool)
        }
        for item in Self.vectors["warmWhite"] as! [Object] {
            let c = item["rgb"] as! [Int]
            XCTAssertEqual(PhoneScreen.warmWhite(c[0], c[1], c[2]), item["value"] as! Bool, "\(c)")
        }
    }

    func testPhoneVisionHelpers() {
        let reader = ScriptReader()
        let phone = GtaPhoneReader(reader: reader)
        for item in Self.vectors["readers"] as! [Object] {
            reader.begin([Self.lines(item["lines"])])
            let result = phone.readLines(Self.frames[item["frame"] as! String]!, area: Self.rect(item["area"]), darkest: item["darkest"] as! Bool)
            XCTAssertEqual(reader.calls, Self.calls(item["calls"]), "okuyucuya giden görüntü \(item["area"]!)")
            XCTAssertEqual(Self.describe(result), Self.describe(Self.ocr(item["result"])), "\(item["area"]!)")
        }
        for item in Self.vectors["visualLines"] as! [Object] {
            XCTAssertEqual(Self.describe(GtaPhoneReader.visualLines(Self.ocr(item["lines"]))), Self.describe(Self.ocr(item["result"])))
        }
        for item in Self.vectors["pixelRects"] as! [Object] {
            let a = Self.rect(item["a"]), b = Self.rect(item["b"])
            XCTAssertEqual(PixelRect.union(a, b), Self.rect(item["union"]))
            XCTAssertEqual(a.overlaps(b), item["overlaps"] as! Bool)
            XCTAssertEqual(a.midY, item["midY"] as! Int)
            XCTAssertEqual(a.fraction(width: 1920, height: 1080), (item["fraction"] as! [Any]).map(Self.double))
            XCTAssertEqual(b.fraction(width: 333, height: 777), (item["fraction2"] as! [Any]).map(Self.double))
            XCTAssertEqual(a.textBox(width: 640, height: 360), Self.box(item["textBox"]))
        }
        for item in Self.vectors["rgb"] as! [Object] {
            let c = item["rgb"] as! [Int]
            let color = Rgb(c[0], c[1], c[2])
            XCTAssertEqual(color.low, item["low"] as! Int)
            XCTAssertEqual(color.high, item["high"] as! Int)
            XCTAssertEqual(color.sum, item["sum"] as! Int)
            XCTAssertEqual(color.hex, item["hex"] as! String)
            XCTAssertEqual(Rgb.distance(color, Rgb(100, 100, 100)), item["distance"] as! Int)
        }
        let median = GtaPhoneVision.median([Rgb(1, 200, 30), Rgb(5, 100, 31), Rgb(3, 150, 2), Rgb(9, 9, 9)])
        XCTAssertEqual([median.r, median.g, median.b], Self.vectors["rgbMedian"] as! [Int])
        for item in Self.vectors["px"] as! [Object] {
            let p = GtaPhoneVision.px(Self.frames["chat"]!, item["x"] as! Int, item["y"] as! Int)
            XCTAssertEqual([p.r, p.g, p.b], item["rgb"] as! [Int])
        }
    }

    func testPhonePiecesSplit() {
        let splits = Self.vectors["splits"] as! [Object]
        XCTAssertGreaterThan(splits.count, 20)
        for item in splits {
            let pieces = PhonePieces.split(Reading(lines: Self.lines(item["lines"])))
            XCTAssertEqual(Self.describe(pieces), Self.pieces(item["pieces"]), item["name"] as! String)
        }
        for item in Self.vectors["screenAreas"] as! [Object] {
            XCTAssertEqual(Self.describe(GamePhone.screenArea(Reading(lines: Self.lines(item["lines"])))), Self.describe(Self.box(item["area"])),
                           item["name"] as! String)
        }
        for item in Self.vectors["nameLists"] as! [Object] {
            XCTAssertEqual(PhonePieces.isNameList(item["t"] as! String), item["value"] as! Bool, item["t"] as! String)
        }
        for item in Self.vectors["places"] as! [Object] {
            XCTAssertEqual(PhonePieces.isPlace(item["t"] as! String), item["value"] as! Bool, item["t"] as! String)
        }
        for item in Self.vectors["trailingIcons"] as! [Object] {
            XCTAssertEqual(PhonePieces.withoutTrailingIcon(item["t"] as! String), item["value"] as! String, item["t"] as! String)
        }
        for item in Self.vectors["withoutIcon"] as! [Object] {
            let line = Self.lines(item["in"])[0], expected = Self.lines(item["out"])[0]
            let result = PhonePieces.withoutIcon(line)
            XCTAssertEqual(result.text, expected.text, line.text)
            XCTAssertEqual(Self.describe(result.box), Self.describe(expected.box), line.text)
        }
    }

    func testPhoneSessions() {
        let reader = ScriptReader()
        for session in Self.vectors["sessions"] as! [Object] {
            let name = session["name"] as! String
            let phone = PhoneSession(reader: reader)
            for (index, step) in (session["steps"] as! [Object]).enumerated() {
                let label = "\(name) #\(index + 1) (\(step["frame"] as! String))"
                let image = Self.frames[step["frame"] as! String]!
                reader.begin((step["script"] as! [Any]).map(Self.lines))
                if let known = step["known"] as? [String] {
                    let set = Set(known)
                    phone.known = { set.contains($0) }
                } else {
                    phone.known = nil
                }
                let result: (change: PhoneChange, view: PhoneView?)
                if step["found"] as? String == "find" {
                    result = try! phone.step(image)
                } else {
                    result = try! phone.step(image, found: Self.box(step["found"]))
                }
                XCTAssertEqual(result.change.rawValue, step["change"] as! String, label)
                XCTAssertEqual(reader.calls, Self.calls(step["calls"]), "\(label): okuyucuya giden görüntüler")
                XCTAssertEqual(phone.note, Self.string(step["note"]), label)
                XCTAssertEqual(Self.describe(phone.candidate), Self.describe(Self.box(step["candidate"])), label)
                XCTAssertEqual(phone.isOpen, step["isOpen"] as! Bool, label)
                if let view = step["view"] as? Object {
                    XCTAssertEqual(Self.describe(result.view?.screen), Self.describe(Self.box(view["screen"])), label)
                    XCTAssertEqual(Self.describe(result.view?.pieces ?? []), Self.pieces(view["pieces"]), label)
                } else {
                    XCTAssertNil(result.view, label)
                }
            }
        }
        func pieces(_ value: Any?) -> [PhonePiece] {
            (value as? [Object] ?? []).map {
                PhonePiece(kind: PhonePieceKind(rawValue: $0["k"] as! String)!, text: $0["t"] as! String, box: Self.box($0["b"])!, name: Self.string($0["n"]))
            }
        }
        for item in Self.vectors["sessionPredicates"] as! [Object] {
            let a = pieces(item["a"]), b = pieces(item["b"])
            XCTAssertEqual(PhoneSession.isMessaging(a), item["isMessagingA"] as! Bool, "\(a.map(\.text))")
            if let expected = item["isMessagingB"] as? Bool { XCTAssertEqual(PhoneSession.isMessaging(b), expected) }
            if let expected = item["sameContent"] as? Bool { XCTAssertEqual(PhoneSession.sameContent(a, b), expected, "\(a.map(\.text)) / \(b.map(\.text))") }
            if let expected = item["samePiece"] as? Bool { XCTAssertEqual(PhoneSession.samePiece(a[0], b[0]), expected) }
        }
    }

    func testPhoneMemoryAndTracker() {
        let memory = PhoneMemory()
        let vectors = Self.vectors["memory"] as! Object
        for op in vectors["ops"] as! [Object] {
            if op["op"] as! String == "remember" {
                memory.remember(op["source"] as! String, op["translation"] as! String)
            } else {
                XCTAssertEqual(memory.complete(op["cut"] as! String), Self.string(op["result"]), op["cut"] as! String)
            }
        }
        for item in vectors["texts"] as! [Object] {
            let text = item["t"] as! String
            XCTAssertEqual(PhoneMemory.isCut(text), item["isCut"] as! Bool, text)
            XCTAssertEqual(PhoneMemory.uncut(text), item["uncut"] as! String, text)
            XCTAssertEqual(PhoneMemory.visibleHead(text), item["visibleHead"] as! String, text)
        }
        for tracker in Self.vectors["trackers"] as! [Object] {
            let pieces = PieceTracker(keepMs: Int64(tracker["keepMs"] as! Int))
            for step in tracker["steps"] as! [Object] {
                let anchor = (step["anchor"] as! [Any]).map(Self.double)
                let read = (step["read"] as! [Object]).map { Piece($0["t"] as! String, box: Self.box($0["b"])!) }
                let result = pieces.track(read, anchor: (anchor[0], anchor[1]), nowMs: Int64(step["now"] as! Int))
                let expected = (step["result"] as! [Object]).map { "\($0["t"] as! String) \(Self.describe(Self.box($0["b"])))" }
                XCTAssertEqual(result.map { "\($0.text) \(Self.describe($0.box))" }, expected, "an \(step["now"]!)")
            }
        }
        for item in Self.vectors["sameText"] as! [Object] {
            XCTAssertEqual(PieceTracker.sameText(item["a"] as! String, item["b"] as! String), item["value"] as! Bool)
        }
    }

    func testNumberFormatsMatchDotNet() {
        for item in Self.vectors["formats"] as! [Object] {
            let v = Self.double(item["v"])
            XCTAssertEqual(NetMath.fixed(v, 0), item["f0"] as! String, "\(v)")
            XCTAssertEqual(NetMath.fixed(v, 2), item["f2"] as! String, "\(v)")
            XCTAssertEqual(NetMath.fixed(v, 3), item["f3"] as! String, "\(v)")
            XCTAssertEqual(NetMath.round(v, 4), Self.double(item["round4"]), "\(v)")
        }
    }
}
