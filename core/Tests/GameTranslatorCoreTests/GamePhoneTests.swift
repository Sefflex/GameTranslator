// SPDX-License-Identifier: AGPL-3.0-only

import XCTest
@testable import GameTranslatorCore

/// GTA 6'daki telefonun sohbet ekranı okunur, mesajlar balon balon ayrılır. Deneme verisi bizim kendi kaydımızdan:
/// oynanış videolarından çıkarılan karelerin Vision okuması (Fixtures/gta6-phone-frames.json; kareler depoda yok).
final class GamePhoneTests: XCTestCase {
    struct Frame: Decodable {
        struct Line: Decodable { let text: String; let box: [Double] }
        let frame: String
        let kind: String
        let lines: [Line]
        var reading: Reading {
            Reading(lines: lines.map { TextLine($0.text, box: TextBox(left: $0.box[0], top: $0.box[1], right: $0.box[2], bottom: $0.box[3])) })
        }
    }

    static let frames: [Frame] = {
        let url = PackFixtures.directory.appendingPathComponent("gta6-phone-frames.json")
        return try! JSONDecoder().decode([Frame].self, from: Data(contentsOf: url))
    }()

    func frame(_ id: String) -> Reading { Self.frames.first { $0.frame == id }!.reading }

    func testEveryChatFrameIsRecognized() {
        for f in Self.frames where f.kind == "phone" {
            XCTAssertNotNil(GamePhone.chat(in: f.reading), f.frame)
        }
    }

    func testMenusMapsHomeScreenAndGameplayAreNotChats() {
        for f in Self.frames where f.kind != "phone" {
            XCTAssertNil(GamePhone.chat(in: f.reading), "\(f.frame) (\(f.kind))")
        }
    }

    func testBubblesOfAStraightPhone() throws {
        let chat = try XCTUnwrap(GamePhone.chat(in: frame("A01336")))
        XCTAssertEqual(chat.contact, "Donnie")
        XCTAssertEqual(chat.bubbles.filter { !$0.isPlace }.map(\.text), [
            "As we disgust. Our rendezvous willb here",
            "Good work covering with Brian b4. Were in this 2gether remember that! Left a taste of the profits 4u in yr mailbox. And fck the king fishers. Well be fine.",
            "I mean. That shit was wild huh????",
            "Serisly tho fuk those Kingfishers!",
        ])
        XCTAssertEqual(chat.bubbles.filter(\.isPlace).map(\.text), ["Pelican Valley"])
    }

    func testBubblesOfATiltedPhone() throws {
        let chat = try XCTUnwrap(GamePhone.chat(in: frame("B00058")))
        XCTAssertEqual(chat.contact, "Brian")
        XCTAssertEqual(chat.bubbles.filter { !$0.isPlace }.map(\.text), [
            "Left the Phoenix at your place",
            "Ok. There's some cash in the back. You can take it for your trouble. And you should go to a store or something to get a change of clothes so the cops aren't all over you.",
            "Meet here. Bring a piece.",
        ])
        XCTAssertEqual(chat.bubbles.filter(\.isPlace).map(\.text), ["Crastenburg Hotel"])
        // Telefon eğik tutuluyor: satırların sol kenarı aşağı indikçe sola kayıyor.
        XCTAssertLessThan(chat.angle, -5)
        // Eğik satırların kutusu uzun (~0,045); yazı boyu satır aralığından (~0,03) hesaplanır, çeviri taşmaz.
        XCTAssertLessThan(chat.bubbles[1].lineHeight, 0.03)
    }

    func testOutgoingRepliesAreOnTheRight() throws {
        let chat = try XCTUnwrap(GamePhone.chat(in: frame("B00070")))
        let replies = chat.bubbles.filter { $0.side == .outgoing }.map(\.text)
        XCTAssertEqual(replies, ["See you there"])
        XCTAssertTrue(chat.bubbles.filter { $0.side == .incoming }.contains { $0.text.hasPrefix("Actually It's late") })
    }

    func testCaptionsBelowThePhoneAreIgnored() throws {
        let chat = try XCTUnwrap(GamePhone.chat(in: frame("B00086")))
        XCTAssertFalse(chat.bubbles.contains { $0.text.contains("pIn") })
        XCTAssertFalse(chat.bubbles.contains { $0.text.lowercased().contains("new message") })
    }

    func testPlaceNames() {
        XCTAssertEqual(GamePhone.placeName("9 Pelican Valley"), "Pelican Valley")
        XCTAssertEqual(GamePhone.placeName(")Crastenburg Hotel"), "Crastenburg Hotel")
        XCTAssertEqual(GamePhone.placeName("Casa De Donnie"), "Casa De Donnie")
        XCTAssertNil(GamePhone.placeName("Got it"))
        XCTAssertNil(GamePhone.placeName("Donnie."))
        XCTAssertNil(GamePhone.placeName("TO MY TRAILER!"))
        XCTAssertNil(GamePhone.placeName("Go get em"))
    }
}

/// Sohbet iki okumada tutarlı görülünce gösterilir; telefon iki okumada görünmezse kalkar (bulanık tek kare
/// gösterilmez, tek kare kaçırınca çeviriler yanıp sönmez).
final class PhoneWatcherTests: XCTestCase {
    func reading(_ id: String) -> Reading { GamePhoneTests.frames.first { $0.frame == id }!.reading }

    func testAChatIsShownOnlyAfterTwoConsistentReads() {
        let watcher = PhoneWatcher()
        XCTAssertEqual(watcher.next(reading("A01336")), .none)
        guard case .show(let chat) = watcher.next(reading("A01336")) else { return XCTFail("gösterilmedi") }
        XCTAssertEqual(chat.contact, "Donnie")
    }

    func testTheSameChatIsNotSentAgainUnlessItMoved() {
        let watcher = PhoneWatcher()
        _ = watcher.next(reading("A01336"))
        _ = watcher.next(reading("A01336"))
        XCTAssertEqual(watcher.next(reading("A01336")), .none)
    }

    func testANewMessageIsShownAfterItIsReadTwice() {
        let watcher = PhoneWatcher()
        _ = watcher.next(reading("B00086"))
        _ = watcher.next(reading("B00086"))
        XCTAssertEqual(watcher.next(reading("B00058")), .none)
        guard case .show(let chat) = watcher.next(reading("B00058")) else { return XCTFail("yeni sohbet gösterilmedi") }
        XCTAssertEqual(chat.contact, "Brian")
    }

    func testThePhoneIsClearedAfterTwoReadsWithoutIt() {
        let watcher = PhoneWatcher()
        _ = watcher.next(reading("A01336"))
        _ = watcher.next(reading("A01336"))
        XCTAssertEqual(watcher.next(reading("A00008")), .none)
        XCTAssertEqual(watcher.next(reading("A00008")), .clear)
        XCTAssertEqual(watcher.next(reading("A00008")), .none)
    }
}
