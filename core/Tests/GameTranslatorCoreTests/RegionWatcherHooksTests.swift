// SPDX-License-Identifier: AGPL-3.0-only

@testable import GameTranslatorCore
import XCTest

/// Ek alan okuyucusunun oyun profili kancaları (Windows: RegionWatcher.ShapeReading / RetryStrip / KeepAsIs; GTA 6
/// telefon mesajı kartı bunlarla okunur). Kanca verilmezse davranış değişmez (bkz. RegionWatcherTests).
final class RegionWatcherHooksTests: XCTestCase {
    /// Tam alanda `lines`, şerit gibi küçük kesitte `strip` okur.
    private final class Reader: RegionReader {
        var lines: [TextLine] = []
        var strip: [TextLine] = []
        var stripWidth = -1
        var sizes: [Int] = []
        func read(_ image: PixelImage) throws -> RegionReading {
            sizes.append(image.width)
            return RegionReading(lines: image.width == stripWidth ? strip : lines)
        }
    }

    private final class Translator {
        var calls: [String] = []
        func translate(_ text: String) -> String? {
            calls.append(text)
            return "TR: \(text)"
        }
    }

    private struct Sent { let id: String; let text: String; let box: TextBox? }

    private final class Server: RegionSender {
        var sent: [Sent] = []
        func sendRegion(id: String, text: String, box: TextBox?, lineHeight: Double?) { sent.append(Sent(id: id, text: text, box: box)) }
        func clearRegions() {}
    }

    private func frame() -> PixelImage {
        let image = PixelImage(width: 320, height: 180)
        image.fill(PixelImage.opaque(10, 10, 10))
        return image
    }

    /// Kare 320×180: alanın kesiti 160×90.
    private let card = WatchedArea(id: "phone_message", name: "Message", region: TextBox(left: 0.5, top: 0.5, right: 1, bottom: 1))
    private let quest = WatchedArea(id: "q", name: "Quest", region: TextBox(left: 0, top: 0, right: 0.5, bottom: 0.5))

    private func line(_ text: String, _ top: Double, _ height: Double = 0.1) -> TextLine {
        TextLine(text, box: TextBox(left: 0.1, top: top, right: 0.9, bottom: top + height))
    }

    private func watcher(_ reader: Reader, _ translator: Translator, _ server: Server) -> RegionWatcher {
        RegionWatcher(reader: reader, translator: { translator.translate($0) }, server: server, clock: { 0 })
    }

    func testShapeReadingRewritesTheReadingOfItsAreaOnly() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Call me when you get this.", 0.3)]
        let watcher = watcher(reader, translator, server)
        watcher.shapeReading = { area, reading in
            area.id == "phone_message" ? Reading(lines: reading.lines.map { TextLine("Meet me", box: $0.box) }) : reading
        }
        watcher.pass(frame(), areas: [card, quest])
        watcher.pass(frame(), areas: [card, quest])
        XCTAssertEqual(server.sent.map(\.id), ["phone_message", "q"])
        XCTAssertEqual(server.sent.map(\.text), ["TR: Meet me", "TR: Call me when you get this."])
    }

    /// Arama kartı gibi boşaltılan okuma alanı boş sayar: kutu gösterilmez.
    func testShapeReadingCanEmptyTheArea() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Call me when you get this.", 0.3)]
        let watcher = watcher(reader, translator, server)
        watcher.shapeReading = { _, _ in .empty }
        watcher.pass(frame(), areas: [card])
        watcher.pass(frame(), areas: [card])
        XCTAssertTrue(server.sent.isEmpty)
        XCTAssertTrue(translator.calls.isEmpty)
    }

    /// Gönderen adı olduğu gibi kalır, çevirmene ve pakete gitmez; mesaj çevrilir.
    func testKeptParagraphIsShownAsIsAndNotTranslated() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Lucia", 0.1), line("Call me when you get this.", 0.3)]
        let watcher = watcher(reader, translator, server)
        var looked: [String] = []
        watcher.packLookup = { looked.append($0); return nil }
        watcher.keepAsIs = { area, paragraph in area.id == "phone_message" && paragraph == "Lucia" }
        watcher.pass(frame(), areas: [card])
        watcher.pass(frame(), areas: [card])
        XCTAssertEqual(server.sent.map(\.text), ["Lucia\nTR: Call me when you get this."])
        XCTAssertEqual(translator.calls, ["Call me when you get this."])
        XCTAssertEqual(looked, ["Call me when you get this."])
    }

    /// Tek parçalı okumada hiçbir parça olduğu gibi bırakılmaz.
    func testSingleParagraphIsAlwaysTranslated() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Lucia", 0.1)]
        let watcher = watcher(reader, translator, server)
        watcher.keepAsIs = { _, _ in true }
        watcher.pass(frame(), areas: [card])
        watcher.pass(frame(), areas: [card])
        XCTAssertEqual(translator.calls, ["Lucia"])
        XCTAssertEqual(server.sent.map(\.text), ["TR: Lucia"])
    }

    /// Şeritte bulunan ilk satır okumanın başına eklenir; kutusu alana oranla yeniden hesaplanır.
    func testRetryStripAddsTheMissedLineOnTop() throws {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Call me when you get this.", 0.4)]
        // Şerit: x %12,5–62,5, y 0–38 → 160×90 kesitte 80×34.
        reader.stripWidth = 80
        reader.strip = [TextLine("·", box: TextBox(left: 0, top: 0, right: 0.1, bottom: 0.1)),
                        TextLine("Lucia", box: TextBox(left: 0.1, top: 0.2, right: 0.5, bottom: 0.6))]
        let watcher = watcher(reader, translator, server)
        var asked: [[String]] = []
        watcher.retryStrip = { _, reading in
            asked.append(reading.lines.map(\.text))
            guard let first = reading.lines.first?.box, first.top > 0.25 else { return nil }
            return TextBox(left: 0.125, top: 0, right: 0.625, bottom: first.top - 0.02)
        }
        watcher.shapeReading = { _, reading in
            XCTAssertEqual(reading.lines.map(\.text), ["Lucia", "Call me when you get this."])
            return reading
        }
        watcher.pass(frame(), areas: [card])
        watcher.pass(frame(), areas: [card])
        XCTAssertEqual(reader.sizes, [160, 80])
        XCTAssertEqual(asked, [["Call me when you get this."]])
        XCTAssertEqual(translator.calls, ["Lucia", "Call me when you get this."])
        // Şeritteki satırın alana göre üstü 0,2 × 0,38 = 0,076; alan karenin alt yarısı.
        let box = try XCTUnwrap(server.sent.first?.box)
        XCTAssertEqual(box.top, 0.5 + 0.076 * 0.5, accuracy: 0.0001)
    }

    func testRetryStripWithoutAPlaceReadsOnce() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Call me when you get this.", 0.1)]
        reader.stripWidth = 80
        reader.strip = [line("Lucia", 0.2)]
        let watcher = watcher(reader, translator, server)
        watcher.retryStrip = { _, _ in nil }
        watcher.pass(frame(), areas: [card])
        watcher.pass(frame(), areas: [card])
        XCTAssertEqual(reader.sizes, [160])
        XCTAssertEqual(server.sent.map(\.text), ["TR: Call me when you get this."])
    }

    /// Çok küçük şerit okunmaz.
    func testTinyRetryStripIsNotRead() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Call me when you get this.", 0.4)]
        let watcher = watcher(reader, translator, server)
        watcher.retryStrip = { _, _ in TextBox(left: 0, top: 0, right: 0.04, bottom: 0.3) }
        watcher.pass(frame(), areas: [card])
        XCTAssertEqual(reader.sizes, [160])
    }

    /// Telefon mesajı kartının kuralları (MessageCard) kancalara bağlanınca: gönderen adı çevrilmez, süsler atılır.
    func testMessageCardRulesThroughTheHooks() {
        let reader = Reader(), translator = Translator(), server = Server()
        reader.lines = [line("Lucia", 0.1), line("Call me when you get this.", 0.3)]
        let watcher = watcher(reader, translator, server)
        let cardWatch = MessageCardWatch()
        watcher.shapeReading = { area, reading in area.id == "phone_message" ? cardWatch.note(reading) : reading }
        watcher.retryStrip = { area, reading in area.id == "phone_message" ? MessageCard.retryStrip(reading) : nil }
        watcher.keepAsIs = { area, paragraph in area.id == "phone_message" && MessageCard.keepsAsIs(paragraph) }
        watcher.pass(frame(), areas: [card])
        watcher.pass(frame(), areas: [card])
        XCTAssertEqual(server.sent.map(\.text), ["Lucia\nTR: Call me when you get this."])
        XCTAssertEqual(cardWatch.cardLines?.lines.map(\.text), ["Lucia", "Call me when you get this."])
    }
}
