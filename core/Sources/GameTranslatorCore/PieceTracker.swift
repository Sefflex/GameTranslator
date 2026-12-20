// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// Ekranda izlenen bir yazı parçası ve karedeki yeri (Windows: Piece).
public struct Piece: Hashable, Sendable {
    public var text: String
    public var box: TextBox

    public init(_ text: String, box: TextBox) {
        self.text = text
        self.box = box
    }
}

/// Kareden kareye okunan parçaları eşleştirir (Windows: PieceTracker.cs; aynı kurallar). Bir dayanak noktasına (ör.
/// telefon ekranının köşesi) göre yatay yeri tutan (0,016 içinde) ve yazısı benzeyen parça aynı parçadır; dikeyde en
/// yakını seçilir. Parça bir karede okunamazsa `keepMs` boyunca dayanakla birlikte taşınarak gösterilmeye devam eder
/// (titreşme olmaz); dört katı süre görülmezse unutulur. Daha temiz okunan yazı (`OcrNoise.score`) eskisinin yerine geçer.
public final class PieceTracker {
    private let keepMs: Int64
    private var pieces: [Tracked] = []

    public init(keepMs: Int64 = 600) {
        self.keepMs = keepMs
    }

    /// `anchor`: parçaların göreli yerinin ölçüldüğü nokta (kareye göre oran).
    public func track(_ read: [Piece], anchor: (x: Double, y: Double), nowMs: Int64) -> [Piece] {
        var matched = Set<ObjectIdentifier>()
        var result: [Piece] = []
        for piece in read {
            let x = piece.box.left - anchor.x
            let y = piece.box.top - anchor.y
            let candidates = pieces.filter { !matched.contains(ObjectIdentifier($0)) && abs($0.x - x) <= 0.016 && Self.sameText($0.piece.text, piece.text) }
            // OrderBy(...).FirstOrDefault(): eşit uzaklıkta ilk sıradaki.
            var tracked = candidates.min { abs($0.y - y) < abs($1.y - y) }
            if tracked == nil {
                let fresh = Tracked(piece, x, y, nowMs)
                pieces.append(fresh)
                tracked = fresh
            } else if OcrNoise.score(piece.text) > OcrNoise.score(tracked!.piece.text) + 1 {
                tracked!.piece = piece
            } else {
                tracked!.piece.box = piece.box
            }
            let current = tracked!
            current.x = x
            current.y = y
            current.seen = nowMs
            matched.insert(ObjectIdentifier(current))
            result.append(current.piece)
        }
        pieces.removeAll { nowMs - $0.seen > 4 * keepMs }
        // Bu karede okunmayan ama yakında görülmüş parçalar, yerlerine başka parça okunmadıysa dayanakla taşınıp eklenir.
        for missed in pieces where !matched.contains(ObjectIdentifier(missed)) && nowMs - missed.seen <= keepMs {
            let height = missed.piece.box.bottom - missed.piece.box.top
            if result.contains(where: { abs($0.box.top - anchor.y - missed.y) < height }) { continue }
            let box = missed.piece.box
            let dx = anchor.x + missed.x - box.left
            let dy = anchor.y + missed.y - box.top
            var moved = missed.piece
            moved.box = TextBox(left: box.left + dx, top: box.top + dy, right: box.right + dx, bottom: box.bottom + dy)
            result.append(moved)
        }
        return result
    }

    public func reset() { pieces.removeAll() }

    /// Yalnız harf ve rakamlarıyla, düzenleme uzaklığı uzun olanın %40'ını geçmiyorsa aynı yazı.
    public static func sameText(_ a: String, _ b: String) -> Bool {
        let x = Array(a.lettersAndDigitsLowered)
        let y = Array(b.lettersAndDigitsLowered)
        if x.isEmpty || y.isEmpty { return x == y }
        return Double(distance(x, y)) <= Double(max(x.count, y.count)) * 0.4
    }

    /// Levenshtein uzaklığı (iki satırlık tablo).
    private static func distance(_ a: [Character], _ b: [Character]) -> Int {
        var previous = Array(0...b.count)
        var current = [Int](repeating: 0, count: b.count + 1)
        if a.isEmpty { return previous[b.count] }
        for i in 1...a.count {
            current[0] = i
            if !b.isEmpty {
                for j in 1...b.count {
                    current[j] = min(min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1))
                }
            }
            swap(&previous, &current)
        }
        return previous[b.count]
    }

    /// İzlenen parça: yeri dayanağa göre, en son görüldüğü an.
    private final class Tracked {
        var piece: Piece
        var x: Double
        var y: Double
        var seen: Int64

        init(_ piece: Piece, _ x: Double, _ y: Double, _ seen: Int64) {
            self.piece = piece
            self.x = x
            self.y = y
            self.seen = seen
        }
    }
}
