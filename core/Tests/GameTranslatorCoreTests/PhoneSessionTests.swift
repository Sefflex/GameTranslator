// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// Telefon alt sisteminin okunur denemeleri (birebir eşdeğerlik: PhoneParityTests).
final class PhoneSessionTests: XCTestCase {
    private func line(_ text: String, _ left: Double, _ top: Double, _ right: Double, _ bottom: Double) -> TextLine {
        TextLine(text, box: TextBox(left: left, top: top, right: right, bottom: bottom))
    }

    /// iPad'deki hata: "Messages" listesinde kişi adları ve önizlemeler tek balona birleşip sohbet sanılıyordu. Liste
    /// satır satır ayrılmalı; kişi adı `name`'de, önizleme `text`'te.
    func testMessageListIsNotTakenForAChat() {
        let pieces = PhonePieces.split(Reading(lines: [
            line("Messages", 0.29, 0.05, 0.71, 0.085),
            line("Jason", 0.28, 0.17, 0.5, 0.2), line("Where are you? Call me…", 0.28, 0.21, 0.92, 0.235),
            line("Brian", 0.28, 0.3, 0.48, 0.33), line("Meet here. Bring a piece.", 0.28, 0.34, 0.92, 0.365),
            line("Donnie", 0.28, 0.43, 0.52, 0.46), line("Dropped that stuff off for…", 0.28, 0.47, 0.92, 0.495),
            line("Suggested", 0.07, 0.56, 0.4, 0.585),
            line("Boobie Ike", 0.28, 0.62, 0.75, 0.65), line("Yo, got a job for you", 0.28, 0.66, 0.86, 0.685),
        ]))
        XCTAssertFalse(pieces.contains { $0.kind == .incoming || $0.kind == .outgoing }, "liste sohbet sanıldı: \(pieces)")
        XCTAssertEqual(pieces.map(\.kind), [.title, .listRow, .listRow, .listRow, .section, .listRow])
        let rows = pieces.filter { $0.kind == .listRow }
        XCTAssertEqual(rows.map(\.name), ["Jason", "Brian", "Donnie", "Boobie Ike"])
        XCTAssertEqual(rows.map(\.text), ["Where are you? Call me…", "Meet here. Bring a piece.", "Dropped that stuff off for…", "Yo, got a job for you"])
        XCTAssertTrue(PhoneSession.isMessaging(pieces))
    }

    /// Başlıksız açılmış liste de (en az üç, aynı sol kenara yaslı, adla başlayan iki satırlık grup) liste sayılır; üste
    /// kayan ilk kişi adı başlık sanılmaz.
    func testUntitledListIsStillAList() {
        let pieces = PhonePieces.split(Reading(lines: [
            line("Jason", 0.28, 0.06, 0.5, 0.09), line("Where are you? Call me…", 0.28, 0.1, 0.92, 0.125),
            line("Brian", 0.28, 0.2, 0.48, 0.23), line("Meet here. Bring a piece.", 0.28, 0.24, 0.92, 0.265),
            line("Donnie", 0.28, 0.34, 0.52, 0.37), line("Dropped that stuff off for…", 0.28, 0.38, 0.92, 0.405),
            line("Cal Hampton", 0.28, 0.48, 0.75, 0.51), line("You seen the news?", 0.28, 0.52, 0.85, 0.545),
        ]))
        XCTAssertEqual(pieces.map(\.kind), [.listRow, .listRow, .listRow, .listRow])
        XCTAssertEqual(pieces.map(\.name), ["Jason", "Brian", "Donnie", "Cal Hampton"])
    }

    /// Sohbet: başlık, durum satırı atlanır; sola yaslı balon gelen, sağa yaslı balon giden; konum kartı ve etiket ayrı.
    func testChatBubblesAreSplitIntoIncomingAndOutgoing() {
        let pieces = PhonePieces.split(Reading(lines: [
            line("Lucia", 0.4, 0.04, 0.6, 0.075), line("online", 0.42, 0.085, 0.58, 0.105),
            line("Hey, where are you right now?", 0.07, 0.18, 0.66, 0.21), line("We need to talk.", 0.07, 0.23, 0.44, 0.26),
            line("On my way.", 0.5, 0.34, 0.9, 0.37),
            line("Meet me at the marina", 0.07, 0.44, 0.7, 0.47), line("and bring the cash.", 0.07, 0.49, 0.57, 0.52),
            line("Pelican Bay Marina", 0.07, 0.6, 0.55, 0.63),
            line("Today", 0.4, 0.7, 0.6, 0.725),
            line("Got it. Ten minutes.", 0.46, 0.8, 0.92, 0.83),
        ]))
        XCTAssertEqual(pieces.map(\.kind), [.title, .incoming, .outgoing, .incoming, .place, .label, .outgoing])
        XCTAssertEqual(pieces[0].text, "Lucia")
        XCTAssertEqual(pieces[1].text, "Hey, where are you right now? We need to talk.")
        XCTAssertEqual(pieces[3].text, "Meet me at the marina and bring the cash.")
        XCTAssertEqual(pieces[4].text, "Pelican Bay Marina")
    }

    /// Grup sohbetinde balonun üstündeki gönderen adı ayrı tutulur; virgüllü üye listesi bölümdür.
    func testGroupChatKeepsSenderNames() {
        let pieces = PhonePieces.split(Reading(lines: [
            line("Crew", 0.42, 0.04, 0.58, 0.075), line("3 members", 0.4, 0.085, 0.6, 0.105),
            line("Lucia, Jason, Cal Hampton", 0.2, 0.15, 0.8, 0.175),
            line("Cal Hampton", 0.07, 0.22, 0.36, 0.245), line("Did you see that?", 0.07, 0.25, 0.5, 0.28),
            line("Keep it quiet, both of you.", 0.42, 0.5, 0.93, 0.53),
        ]))
        XCTAssertEqual(pieces.map(\.kind), [.title, .section, .incoming, .outgoing])
        XCTAssertEqual(pieces[2].name, "Cal Hampton")
        XCTAssertEqual(pieces[2].text, "Did you see that?")
    }

    /// Telefon iki karede tutarlı görülünce açılır, aynı karede yeniden okunmaz, iki karede bulunamayınca kapanır.
    func testPanelOpensAfterTwoFramesAndClosesWhenThePhoneIsGone() throws {
        final class Reader: RegionReader {
            var reads = 0
            func read(_ image: PixelImage) throws -> RegionReading {
                reads += 1
                return RegionReading(lines: [
                    TextLine("Lucia", box: TextBox(left: 0.4, top: 0.04, right: 0.6, bottom: 0.075)),
                    TextLine("Hey, where are you right now?", box: TextBox(left: 0.07, top: 0.18, right: 0.66, bottom: 0.21)),
                    TextLine("On my way.", box: TextBox(left: 0.5, top: 0.34, right: 0.9, bottom: 0.37)),
                ])
            }
        }
        let reader = Reader()
        let session = PhoneSession(reader: reader)
        let image = PixelImage(width: 64, height: 36, pixels: [UInt32](repeating: PixelImage.opaque(200, 200, 200), count: 64 * 36))
        let screen = TextBox(left: 0.4, top: 0.15, right: 0.6, bottom: 0.85)

        XCTAssertEqual(try session.step(image, found: screen).change, .none, "tek kare yetmez")
        let shown = try session.step(image, found: screen)
        XCTAssertEqual(shown.change, .show)
        XCTAssertTrue(session.isOpen)
        let view = try XCTUnwrap(shown.view)
        XCTAssertEqual(view.screen, screen)
        XCTAssertEqual(view.pieces.map(\.kind), [.title, .incoming, .outgoing])
        // Kutular kareye taşınır: ekranın solu 0,4, genişliği 0,2.
        XCTAssertEqual(view.pieces[0].box.left, 0.4 + 0.4 * 0.2, accuracy: 1e-12)

        let readsBefore = reader.reads
        XCTAssertEqual(try session.step(image, found: screen).change, .none)
        XCTAssertEqual(reader.reads, readsBefore, "aynı ekran yeniden okunmaz")

        XCTAssertEqual(try session.step(image, found: nil).change, .none, "bir kare kaçınca panel kalır")
        XCTAssertTrue(session.isOpen)
        XCTAssertEqual(try session.step(image, found: nil).change, .close)
        XCTAssertFalse(session.isOpen)
        XCTAssertNil(session.shown)
    }

    /// Duraklatma menüsünün sekmeleri okunan açık alan telefon sayılmaz.
    func testPauseMenuIsNotConfirmed() throws {
        struct Menu: RegionReader {
            func read(_ image: PixelImage) throws -> RegionReading {
                RegionReading(lines: [
                    TextLine("MAP", box: TextBox(left: 0.1, top: 0.04, right: 0.3, bottom: 0.08)),
                    TextLine("BRIEF", box: TextBox(left: 0.4, top: 0.04, right: 0.6, bottom: 0.08)),
                    TextLine("PROGRESS", box: TextBox(left: 0.7, top: 0.04, right: 0.9, bottom: 0.08)),
                ])
            }
        }
        let session = PhoneSession(reader: Menu())
        let image = PixelImage(width: 64, height: 36)
        let screen = TextBox(left: 0.4, top: 0.15, right: 0.6, bottom: 0.85)
        for _ in 0..<3 { XCTAssertEqual(try session.step(image, found: screen).change, .none) }
        XCTAssertFalse(session.isOpen)
        XCTAssertNotNil(session.note)
    }

    /// Listede kesik görünen önizleme, daha önce tam çevrilmiş mesajdan tamamlanır.
    func testMemoryCompletesCutPreviews() {
        let memory = PhoneMemory()
        memory.remember("Where are you? Call me when you can.", "Neredesin? Fırsat bulunca beni ara.")
        XCTAssertTrue(PhoneMemory.isCut("Where are you? Call me…"))
        XCTAssertEqual(memory.complete("Where are you? Call me…"), "Neredesin? Fırsat…")
        XCTAssertNil(memory.complete("Something else entirely…"))
        XCTAssertEqual(PhoneMemory.visibleHead("Dropped that stuff off for…"), "Dropped that stuff off")
    }
}
