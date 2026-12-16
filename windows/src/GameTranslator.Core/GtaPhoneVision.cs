// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>Bir pikselin rengi (0–255). Kare BGRA tutulur; burada R, G, B sırasıyla.</summary>
public readonly record struct Rgb(int R, int G, int B)
{
    /// <summary>En koyu kanal: gri/beyaz zemin ayrımında doygunluğun alt ucu.</summary>
    public int Low => Math.Min(R, Math.Min(G, B));

    /// <summary>En parlak kanal.</summary>
    public int High => Math.Max(R, Math.Max(G, B));

    public int Sum => R + G + B;

    public string Hex => $"#{R:x2}{G:x2}{B:x2}";

    /// <summary>İki renk arasındaki en büyük kanal farkı (Chebyshev uzaklığı).</summary>
    public static int Distance(Rgb a, Rgb b) => Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
}

/// <summary>Piksel cinsinden dikdörtgen (sol üst köşe, genişlik, yükseklik).</summary>
public readonly record struct PixelRect(int X, int Y, int W, int H)
{
    public int Right => X + W;
    public int Bottom => Y + H;
    public int MidY => Y + (H / 2);

    public PixelRect Move(int dx, int dy) => this with { X = X + dx, Y = Y + dy };

    public bool Overlaps(PixelRect other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    public static PixelRect Union(PixelRect a, PixelRect b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new PixelRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    /// <summary>Karenin boyuna oranla [x, y, genişlik, yükseklik], dört basamak (ekran sayfasına gönderilir).</summary>
    public double[] Fraction(int width, int height) =>
    [
        Math.Round((double)X / width, 4),
        Math.Round((double)Y / height, 4),
        Math.Round((double)W / width, 4),
        Math.Round((double)H / height, 4),
    ];

    public TextBox ToTextBox(int width, int height) => new((double)X / width, (double)Y / height, (double)Right / width, (double)Bottom / height);
}

/// <summary>Yazı tanımanın okuduğu bir satır; yeri, okunan alanın sol üstüne göre piksel.</summary>
public sealed record PhoneOcrLine(string Text, PixelRect Rect);

/// <summary>GTA 6 telefonu ve menüsünün piksel ölçümlerinde ortak yardımcılar.</summary>
public static class GtaPhoneVision
{
    /// <summary>(x, y) pikselinin rengi; kare dışı koordinatlar kenara çekilir.</summary>
    internal static Rgb Px(Frame frame, int x, int y)
    {
        x = Math.Clamp(x, 0, frame.Width - 1);
        y = Math.Clamp(y, 0, frame.Height - 1);
        var i = (y * frame.Stride) + (x * 4);
        return new Rgb(frame.Pixels[i + 2], frame.Pixels[i + 1], frame.Pixels[i]);
    }

    /// <summary>Kanal kanal ortanca renk: yazı ve simge pikselleri zemin rengini kaydırmaz.</summary>
    internal static Rgb Median(List<Rgb> colors)
    {
        if (colors.Count == 0) return new Rgb(0, 0, 0);
        return new Rgb(Pick(c => c.R), Pick(c => c.G), Pick(c => c.B));

        int Pick(Func<Rgb, int> channel)
        {
            var values = colors.Select(channel).ToArray();
            Array.Sort(values);
            return values[values.Length / 2];
        }
    }
}

/// <summary>
/// Karenin bir bölgesini yazı tanımayla okur ve satırları piksel konumlarıyla verir. Küçük bölgeler büyütülerek okunur
/// (yazı tanıma kısa, ince satırları küçük boyda kaçırır).
/// </summary>
public sealed class GtaPhoneReader(ITextReader reader)
{
    /// <param name="darkest">
    /// Her pikselin en koyu kanalı alınır: renkli zemin (mavi balon, renkli sekme) açılır, koyu yazı kalır; renkli zeminde
    /// yazı tanıma daha iyi okur.
    /// </param>
    internal List<PhoneOcrLine> ReadLines(Frame frame, PixelRect area, bool darkest = false)
    {
        var x = Math.Clamp(area.X, 0, frame.Width - 1);
        var y = Math.Clamp(area.Y, 0, frame.Height - 1);
        var width = Math.Min(area.W, frame.Width - x);
        var height = Math.Min(area.H, frame.Height - y);
        if (width < 8 || height < 8) return [];
        var crop = frame.Crop(x, y, width, height);
        if (darkest) crop = Darkest(crop);
        // Kısa bölge üç, orta boy iki kat büyütülür; büyük bölge olduğu gibi okunur.
        var image = height < 300 ? crop.Scaled(3) : height < 700 ? crop.Scaled(2) : crop;
        Reading reading;
        try
        {
            reading = reader.ReadLines(image, deep: false);
        }
        catch
        {
            return [];
        }
        var lines = new List<PhoneOcrLine>();
        foreach (var line in reading.Lines)
        {
            if (line.Box is not { } box || string.IsNullOrWhiteSpace(line.Text)) continue;
            var rect = new PixelRect(
                (int)Math.Round(box.Left * width),
                (int)Math.Round(box.Top * height),
                Math.Max(1, (int)Math.Round((box.Right - box.Left) * width)),
                Math.Max(1, (int)Math.Round((box.Bottom - box.Top) * height)));
            lines.Add(new PhoneOcrLine(line.Text.Trim(), rect.Move(x - area.X, y - area.Y)));
        }
        return lines;
    }

    /// <summary>Her pikselin en koyu kanalından gri görüntü.</summary>
    private static Frame Darkest(Frame image)
    {
        var result = Frame.Blank(image.Width, image.Height);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var source = (y * image.Stride) + (x * 4);
                var target = (y * result.Stride) + (x * 4);
                var low = Math.Min(image.Pixels[source], Math.Min(image.Pixels[source + 1], image.Pixels[source + 2]));
                result.Pixels[target] = result.Pixels[target + 1] = result.Pixels[target + 2] = low;
                result.Pixels[target + 3] = 255;
            }
        }
        return result;
    }

    /// <summary>
    /// Aynı görsel satıra düşen parçaları birleştirir: yazı tanıma bir satırı boşluklardan bölebilir. Orta yüksekliği
    /// tipik satır yüksekliğinin yarısı içinde kalan parçalar soldan sağa tek satır olur.
    /// </summary>
    internal static List<PhoneOcrLine> VisualLines(List<PhoneOcrLine> lines)
    {
        if (lines.Count == 0) return [];
        var heights = lines.Select(l => l.Rect.H).Order().ToList();
        var height = Math.Max(heights[heights.Count / 2], 6);
        var rows = new List<List<PhoneOcrLine>>();
        foreach (var line in lines.OrderBy(l => l.Rect.MidY))
        {
            if (rows.Count > 0 && line.Rect.MidY <= rows[^1][0].Rect.MidY + (height / 2))
            {
                rows[^1].Add(line);
                continue;
            }
            rows.Add([line]);
        }
        return rows.Select(row =>
        {
            var ordered = row.OrderBy(l => l.Rect.X).ToList();
            return new PhoneOcrLine(string.Join(' ', ordered.Select(l => l.Text)), ordered.Skip(1).Aggregate(ordered[0].Rect, (a, b) => PixelRect.Union(a, b.Rect)));
        }).ToList();
    }
}
