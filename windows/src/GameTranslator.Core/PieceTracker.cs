// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>Ekranda izlenen bir yazı parçası ve karedeki yeri.</summary>
public sealed record Piece(string Text, CropRegion Box);

/// <summary>
/// Kareden kareye okunan parçaları eşleştirir. Bir dayanak noktasına (ör. telefon ekranının köşesi) göre yatay yeri
/// tutan (0,016 içinde) ve yazısı benzeyen parça aynı parçadır; dikeyde en yakını seçilir. Parça bir karede
/// okunamazsa <paramref name="keepMs"/> boyunca dayanakla birlikte taşınarak gösterilmeye devam eder (titreşme olmaz);
/// dört katı süre görülmezse unutulur. Daha temiz okunan yazı (<see cref="OcrNoise.Score"/>) eskisinin yerine geçer.
/// </summary>
public sealed class PieceTracker(int keepMs = 600)
{
    private readonly List<Tracked> pieces = [];

    /// <param name="anchor">Parçaların göreli yerinin ölçüldüğü nokta (kareye göre oran).</param>
    public IReadOnlyList<Piece> Track(IReadOnlyList<Piece> read, (double X, double Y) anchor, long nowMs)
    {
        var matched = new HashSet<Tracked>();
        var result = new List<Piece>();
        foreach (var piece in read)
        {
            var x = piece.Box.Left - anchor.X;
            var y = piece.Box.Top - anchor.Y;
            var tracked = pieces.Where(t => !matched.Contains(t) && Math.Abs(t.X - x) <= 0.016 && SameText(t.Piece.Text, piece.Text)).ToList()
                .OrderBy(t => Math.Abs(t.Y - y)).FirstOrDefault();
            if (tracked is null)
            {
                tracked = new Tracked(piece, x, y, nowMs);
                pieces.Add(tracked);
            }
            else if (OcrNoise.Score(piece.Text) > OcrNoise.Score(tracked.Piece.Text) + 1)
            {
                tracked.Piece = piece;
            }
            else
            {
                tracked.Piece = tracked.Piece with { Box = piece.Box };
            }
            tracked.X = x;
            tracked.Y = y;
            tracked.Seen = nowMs;
            matched.Add(tracked);
            result.Add(tracked.Piece);
        }
        pieces.RemoveAll(t => nowMs - t.Seen > 4L * keepMs);
        // Bu karede okunmayan ama yakında görülmüş parçalar, yerlerine başka parça okunmadıysa dayanakla taşınıp eklenir.
        foreach (var missed in pieces.Where(t => !matched.Contains(t) && nowMs - t.Seen <= keepMs))
        {
            var height = missed.Piece.Box.Bottom - missed.Piece.Box.Top;
            if (result.Any(p => Math.Abs(p.Box.Top - anchor.Y - missed.Y) < height)) continue;
            var box = missed.Piece.Box;
            var dx = anchor.X + missed.X - box.Left;
            var dy = anchor.Y + missed.Y - box.Top;
            result.Add(missed.Piece with { Box = new CropRegion(box.Top + dy, box.Bottom + dy, box.Left + dx, box.Right + dx) });
        }
        return result;
    }

    public void Reset() => pieces.Clear();

    /// <summary>Yalnız harf ve rakamlarıyla, düzenleme uzaklığı uzun olanın %40'ını geçmiyorsa aynı yazı.</summary>
    internal static bool SameText(string a, string b)
    {
        var x = Plain(a);
        var y = Plain(b);
        if (x.Length == 0 || y.Length == 0) return x == y;
        return Distance(x, y) <= Math.Max(x.Length, y.Length) * 0.4;

        static string Plain(string text) => new([.. text.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
    }

    /// <summary>Levenshtein uzaklığı (iki satırlık tablo).</summary>
    private static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    /// <summary>İzlenen parça: yeri dayanağa göre, en son görüldüğü an.</summary>
    private sealed class Tracked(Piece piece, double x, double y, long seen)
    {
        public Piece Piece = piece;
        public double X = x;
        public double Y = y;
        public long Seen = seen;
    }
}
