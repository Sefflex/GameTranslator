// SPDX-License-Identifier: AGPL-3.0-only

import CoreGraphics
import XCTest
import GameTranslatorCore
@testable import GTNative

private final class RecordingSink: SubtitleSink, @unchecked Sendable {
    let lock = NSLock()
    var shown: [(text: String, replaces: Bool)] = []
    var clears = 0
    func show(_ text: String, durationMs: Int, box: TextBox?, replaces: Bool) { lock.withLock { shown.append((text, replaces)) } }
    func clear() { lock.withLock { clears += 1 } }
}

final class PipelineTests: XCTestCase {
    private func wait(_ sink: RecordingSink, count: Int) {
        let deadline = Date().addingTimeInterval(3)
        while sink.lock.withLock({ sink.shown.count }) < count && Date() < deadline { RunLoop.current.run(until: Date().addingTimeInterval(0.01)) }
    }

    func testStableLineIsTranslatedOnceAndCleared() {
        let sink = RecordingSink()
        let pipeline = SubtitlePipeline(translator: ClosureTranslator { _ in "Gün doğmadan ayrılmalıyız." }, sink: sink)
        var pairs: [String] = []
        pipeline.onPair = { source, _ in pairs.append(source) }
        for _ in 0..<4 { pipeline.onRead(["We have to leave before sunrise."], box: nil) }
        wait(sink, count: 1)
        XCTAssertEqual(sink.shown.map(\.text), ["Gün doğmadan ayrılmalıyız."])
        for _ in 0..<4 { pipeline.onRead([], box: nil) }
        XCTAssertGreaterThanOrEqual(sink.clears, 1)
        XCTAssertEqual(pairs.count, 1)
    }

    func testPackHitSkipsEngine() {
        let sink = RecordingSink()
        let pipeline = SubtitlePipeline(translator: ClosureTranslator { _ in XCTFail("motora gitmemeli"); return nil }, sink: sink)
        pipeline.packLookup = { _ in PackMatch("Paketten", packId: "gta-vi") }
        var hits = 0
        pipeline.onPackHit = { _, _ in hits += 1 }
        for _ in 0..<4 { pipeline.onRead(["Hello there, friend."], box: nil) }
        wait(sink, count: 1)
        XCTAssertEqual(sink.shown.first?.text, "Paketten")
        XCTAssertEqual(hits, 1)
    }

    func testGrowingLineReplacesPrevious() {
        let sink = RecordingSink()
        // Çeviri kaynağına çok benzerse metin zaten hedef dilde sayılır; sahte çeviri belirgin biçimde farklı olmalı.
        let pipeline = SubtitlePipeline(translator: ClosureTranslator { "Çeviri " + String($0.reversed()) }, sink: sink)
        for _ in 0..<4 { pipeline.onRead(["We do not have"], box: nil) }
        wait(sink, count: 1)
        for _ in 0..<4 { pipeline.onRead(["We do not have time to waste."], box: nil) }
        wait(sink, count: 2)
        XCTAssertEqual(sink.shown.count, 2)
        XCTAssertTrue(sink.shown.count == 2 && sink.shown[1].replaces)
    }
}

final class FramesTests: XCTestCase {
    func testPixelRoundTripKeepsColors() throws {
        let source = PixelImage(width: 20, height: 18)
        for y in 0..<18 { for x in 0..<20 { source.set(x, y, x < 10 ? 250 : 10, 120, y < 9 ? 30 : 200) } }
        let image = try XCTUnwrap(Frames.cgImage(source))
        let back = try XCTUnwrap(Frames.pixels(image, region: TextBox(left: 0, top: 0, right: 1, bottom: 1)))
        XCTAssertEqual(back.width, 20)
        XCTAssertEqual(back.red(2, 2), 250, accuracy: 2)
        XCTAssertEqual(back.blue(2, 15), 200, accuracy: 2)
        XCTAssertEqual(back.red(15, 2), 10, accuracy: 2)
        XCTAssertNil(Frames.pixels(image, region: TextBox(left: 0, top: 0, right: 0.5, bottom: 0.5)))
    }

    func testJpegAndCrop() throws {
        let source = PixelImage(width: 64, height: 32)
        let image = try XCTUnwrap(Frames.cgImage(source))
        XCTAssertNotNil(Frames.jpeg(image, maxWidth: 32))
        XCTAssertEqual(Frames.crop(image, to: TextBox(left: 0.5, top: 0.5, right: 1, bottom: 1))?.width, 32)
        XCTAssertEqual(Frames.signature(of: image).count, 64 * 12)
    }
}

final class EngineRulesTests: XCTestCase {
    func testGta6Names() {
        XCTAssertTrue(Engine.isGta6(name: "Grand Theft Auto VI"))
        XCTAssertTrue(Engine.isGta6(name: "GTA 6"))
        XCTAssertFalse(Engine.isGta6(name: "Grand Theft Auto V"))
        XCTAssertFalse(Engine.isGta6(name: ""))
    }

    func testObjectiveLineIsInsideExclusionZone() {
        let subtitle = TextLine("Cal: I've been sitting here all day.", box: TextBox(left: 0.3, top: 0.86, right: 0.7, bottom: 0.9))
        let objective = TextLine("Drive the boat", box: TextBox(left: 0.44, top: 0.94, right: 0.56, bottom: 0.97))
        let zone = [WatchedArea(id: "objective", name: "Görev", region: ExtraAreaPreset.bottomObjective.region)]
        XCTAssertEqual(ExtraAreas.withoutWatchedAreas([subtitle, objective], zone).map(\.text), [subtitle.text])
    }
}
