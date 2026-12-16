// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>GTA 6 duraklatma menüsünün üstündeki sekme çubuğu: sözcük kutuları ve renkli (seçili) olanın sırası.</summary>
public sealed record MenuBar(IReadOnlyList<PixelRect> Words, int Selected);

/// <summary>
/// Görüntüden bulunan menü kartı: dış çerçeve, üstteki renkli çizgi (yoksa <c>null</c>) ve kalınlığı, kartın düz zemin
/// rengi. <paramref name="Label"/>: çizgisiz, tek satırlık kısa etiket (kart değil).
/// </summary>
public sealed record MenuBox(PixelRect Rect, Rgb? Line, int LineHeight, Rgb Bg, bool Label);

/// <summary>Menü sekmesi: kutusu, yazısının kutusu, zemin ve yazı rengi, seçili mi ve İngilizce adı.</summary>
public sealed record MenuTab(PixelRect Rect, PixelRect Text, Rgb Bg, Rgb Fg, bool Selected, string En);

/// <summary>
/// GTA 6 menülerinin piksel düzeyinde tanınması: sekme çubuğu, harita kenarındaki simge şeridi ve bilgi kartları.
/// Ölçüler 1920×1080 kareye göre verilir ve karenin boyutuna ölçeklenir; yazı tanıma burada çalışmaz.
/// </summary>
public static class GtaMenuVision
{
    /// <summary>Solda sabit duran kartın (harita, ayarlar) kenarları, kare genişliğine oranla.</summary>
    private const double FixedLeft = 159.0 / 1920.0;
    private const double FixedRight = 663.0 / 1920.0;

    /// <summary>İmlecin yanında açılan kartın kenarları; dikeyde ekranın ortasına hizalıdır.</summary>
    private const double CursorLeft = 1031.0 / 1920.0;
    private const double CursorRight = 1566.0 / 1920.0;

    /// <summary>Kartın sol kenarından yazının başladığı yere kadar olan boşluk (1920'de 20 piksel).</summary>
    internal const double TextInset = 20.0 / 1920.0;

    /// <summary>Kareye oranla verilen alanı piksel dikdörtgenine çevirir (en az 1×1).</summary>
    internal static PixelRect Area(Frame frame, double x, double y, double w, double h) =>
        new((int)(x * frame.Width), (int)(y * frame.Height), Math.Max(1, (int)(w * frame.Width)), Math.Max(1, (int)(h * frame.Height)));

    private static int Round(double value) => (int)Math.Round(value);

    /// <summary>Beyaza yakın, renksiz açık piksel (seçili olmayan sekme yazısı).</summary>
    internal static bool White(Rgb p) => p.Low >= 140 && p.High - p.Low <= 45;

    /// <summary>Parlak ve belirgin renkli piksel (seçili sekmenin vurgu rengi).</summary>
    internal static bool Tinted(Rgb p) => p.High >= 130 && p.High - p.Low >= 50;

    /// <summary>Koyu kart zemininde yazı sayılacak kadar parlak piksel.</summary>
    internal static bool Ink(Rgb p) => p.High >= 130;

    /// <summary>
    /// Ekranın üstündeki sekme çubuğunu arar: koyu zeminde aynı hizada 4–10 kısa sözcük, ilk ve son sözcük benzer
    /// genişlikte ve ortaya göre simetrik (kenarlardaki düğme simgeleri), aralarında tam bir tanesi renkli. Bulamazsa
    /// <c>null</c>.
    /// </summary>
    public static MenuBar? HubBar(Frame frame)
    {
        var width = frame.Width;
        var fh = frame.Height;
        if (width < 640 || fh < 360) return null;
        var band = Area(frame, 0.28, 0.024, 0.44, 0.0375);
        // 0: zemin, 1: beyaz yazı, 2: renkli yazı.
        var ink = new byte[band.W * band.H];
        var inked = 0;
        var dark = 0;
        for (var y = 0; y < band.H; y++)
        {
            for (var x = 0; x < band.W; x++)
            {
                var p = GtaPhoneVision.Px(frame, band.X + x, band.Y + y);
                var kind = Tinted(p) ? 2 : White(p) ? 1 : 0;
                ink[y * band.W + x] = (byte)kind;
                if (kind != 0) inked++;
                else if (p.High <= 110) dark++;
            }
        }
        var total = band.W * band.H;
        if (inked * 100 < total * 3 || inked * 100 > total * 35 || dark * 100 < (total - inked) * 80) return null;

        // Sütunları sözcüklere böl: aradaki boşluk bu genişliği aşınca yeni sözcük başlar.
        var gap = Math.Max(4, Round(width * 0.0075));
        var words = new List<(PixelRect Rect, double Tint)>();
        var start = -1;
        var last = -1;

        // Biten sözcüğün kutusunu ve renkli piksel payını ekler.
        void Close()
        {
            if (start < 0) return;
            var top = int.MaxValue;
            var bottom = -1;
            var count = 0;
            var tinted = 0;
            for (var y = 0; y < band.H; y++)
            {
                for (var x = start; x <= last; x++)
                {
                    var kind = ink[y * band.W + x];
                    if (kind == 0) continue;
                    count++;
                    if (kind == 2) tinted++;
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
            if (count > 0)
                words.Add((new PixelRect(band.X + start, band.Y + top, last - start + 1, bottom - top + 1), (double)tinted / count));
            start = -1;
        }

        for (var x = 0; x < band.W; x++)
        {
            var any = false;
            for (var y = 0; y < band.H && !any; y++) any = ink[y * band.W + x] != 0;
            if (!any) continue;
            if (start >= 0 && x - last > gap) Close();
            if (start < 0) start = x;
            last = x;
        }
        Close();

        if (words.Count is < 4 or > 10) return null;
        var tops = words.Select(w => w.Rect.Y).Order().ToList();
        var bottoms = words.Select(w => w.Rect.Bottom).Order().ToList();
        var midTop = tops[tops.Count / 2];
        var midBottom = bottoms[bottoms.Count / 2];
        // Sözcükler aynı satırda ve sekme yazısı boyunda olmalı.
        if (words.Any(w => Math.Abs(w.Rect.Y - midTop) > fh * 0.0038 || Math.Abs(w.Rect.Bottom - midBottom) > fh * 0.0038)) return null;
        if (midBottom - midTop < fh * 0.015 || midBottom - midTop > fh * 0.027) return null;
        // İlk ve son "sözcük" sekme değiştirme düğmeleridir: küçük, eş genişlikte, çubuğu ortalar.
        var first = words[0].Rect;
        var lastWord = words[^1].Rect;
        if (first.W < width * 0.009 || first.W > width * 0.021 || Math.Abs(first.W - lastWord.W) > width * 0.0045) return null;
        if (Math.Abs((first.X + lastWord.Right) / 2.0 - width / 2.0) > width * 0.009) return null;
        // Tam bir sekme renkli (seçili); düğmeler renkli olamaz.
        var colored = words.FindIndex(w => w.Tint >= 0.6);
        if (colored <= 0 || colored == words.Count - 1 || words.Where((_, i) => i != colored).Any(w => w.Tint > 0.3)) return null;
        return new MenuBar([.. words.Select(w => w.Rect)], colored);
    }

    /// <summary>
    /// Haritanın solundaki dikey simge şeridinde kaç simge var: 1080p'de 56 piksel arayla dizilmiş, aralarında ve
    /// sağlarında koyu boşluk olan beyaz simgeler. İlk uymayan simgede sayım durur.
    /// </summary>
    public static int MapIcons(Frame frame)
    {
        var width = frame.Width;
        var height = frame.Height;
        if (width < 640 || height < 360) return 0;
        var x = Round(width * 56 / 1920.0);
        var halfW = Math.Max(5, Round(width * 18 / 1920.0));
        var halfH = Math.Max(5, Round(height * 18 / 1080.0));
        var gapHalf = Math.Max(1, Round(height * 3 / 1080.0));
        var rightFrom = x + Round(width * 28 / 1920.0);
        var rightTo = x + Round(width * 33 / 1920.0);
        var count = 0;
        for (var i = 0; i < 9; i++)
        {
            var y = Round(height * (142 + i * 56) / 1080.0);
            // Simge yerinde biraz beyaz olmalı, ama tamamı beyaz değil.
            if (Share(frame, x - halfW, x + halfW, y - halfH, y + halfH, White) is < 0.05 or > 0.92) break;
            var gapY = Round(height * (142 + i * 56 + 28) / 1080.0);
            if (Share(frame, x - halfW - 2, x + halfW + 2, gapY - gapHalf, gapY + gapHalf, p => p.High <= 95) < 0.85 ||
                Share(frame, rightFrom, rightTo, y - halfH, y + halfH, p => p.High <= 95) < 0.85)
                break;
            count++;
        }
        return count;
    }

    /// <summary>Harita ekranı açık: solda en az dört simgelik şerit var.</summary>
    public static bool MapStrip(Frame frame) => MapIcons(frame) >= 4;

    /// <summary>Alandaki (iki pikselde bir örneklenen) piksellerin kuralı sağlayan payı.</summary>
    private static double Share(Frame frame, int x0, int x1, int y0, int y1, Func<Rgb, bool> rule)
    {
        var total = 0;
        var hits = 0;
        for (var y = y0; y <= y1; y += 2)
        {
            for (var x = x0; x <= x1; x += 2)
            {
                total++;
                if (rule(GtaPhoneVision.Px(frame, x, y))) hits++;
            }
        }
        return total == 0 ? 0 : (double)hits / total;
    }

    /// <summary>Haritada solda sabit duran bilgi kartı (üst kenarı ekranın ~%10'unda).</summary>
    public static MenuBox? FixedCard(Frame frame) => CardAt(frame, FixedLeft, FixedRight, centred: false);

    /// <summary>İmlecin üstündeki yerin bilgi kartı: ekranın sağ yarısında, dikeyde ortalanmış.</summary>
    public static MenuBox? CursorCard(Frame frame) => CardAt(frame, CursorLeft, CursorRight, centred: true);

    /// <summary>
    /// Verilen kenarlar arasında koyu, düz zeminli kartı arar. Kartın içi (sol kenarın hemen sağı) ile dışı (hemen solu)
    /// satır satır karşılaştırılır: içi tek renkte ve dışından farklıysa kart oradadır. Üstteki renkli çizgi varsa üst
    /// kenarı o belirler; ortalanmış kartta görünmeyen kenar ortaya göre simetrik tamamlanır. Çizgisiz ve kısa kart
    /// tek satırlık etikettir; genişliği yazıya göre daraltılır.
    /// </summary>
    private static MenuBox? CardAt(Frame frame, double leftAt, double rightAt, bool centred)
    {
        var width = frame.Width;
        var height = frame.Height;
        if (width < 640 || height < 360) return null;
        var left = Round(leftAt * width);
        var right = Round(rightAt * width);
        // Kartın sol kenarının hemen içi ve hemen dışı.
        var insideFrom = left + Math.Max(2, Round(width * 3 / 1920.0));
        var insideTo = left + Math.Max(5, Round(width * 14 / 1920.0));
        var outsideFrom = left - Math.Max(4, Round(width * 10 / 1920.0));
        var outsideTo = left - Math.Max(2, Round(width * 3 / 1920.0));
        var scanTop = Round(height * (centred ? 0.2 : 0.085));
        var scanBottom = Round(height * (centred ? 0.8 : 0.72));
        // Kartın kesin bulunduğu satırlar: ortalanmış kartta ekranın ortası, sabit kartta üst kısmı.
        var seedTop = Round(height * (centred ? 0.489 : 0.114));
        var seedBottom = Round(height * (centred ? 0.511 : 0.134));
        var rows = scanBottom - scanTop;
        var inside = new (double R, double G, double B)[rows];
        var outside = new (double R, double G, double B)[rows];
        var flat = new bool[rows];
        var seeds = (from i in Enumerable.Range(seedTop - scanTop, seedBottom - seedTop + 1)
                     where i >= 0 && i < rows
                     select i).ToList();
        if (seeds.Count == 0) return null;
        foreach (var i in seeds) (inside[i], flat[i]) = RowMean(frame, insideFrom, insideTo, scanTop + i);
        var pad = (R: Middle(seeds.Select(i => inside[i].R)), G: Middle(seeds.Select(i => inside[i].G)), B: Middle(seeds.Select(i => inside[i].B)));
        // Kart zemini koyu ve renksizdir.
        var brightest = Math.Max(pad.R, Math.Max(pad.G, pad.B));
        if (brightest > 90 || brightest - Math.Min(pad.R, Math.Min(pad.G, pad.B)) > 45) return null;
        if (seeds.Count(i => flat[i] && Far(inside[i], pad) <= 9) * 10 < seeds.Count * 8) return null;
        for (var i = 0; i < rows; i++)
        {
            (inside[i], flat[i]) = RowMean(frame, insideFrom, insideTo, scanTop + i);
            (outside[i], _) = RowMean(frame, outsideFrom, outsideTo, scanTop + i);
        }
        var reach = Math.Max(1, Round(height * 2 / 1080.0));

        // Satırın rengi komşularıyla (±reach satır) ortalanır.
        (double R, double G, double B) Smooth((double R, double G, double B)[] source, int i)
        {
            double r = 0, g = 0, b = 0;
            var n = 0;
            for (var j = Math.Max(0, i - reach); j <= Math.Min(rows - 1, i + reach); j++, n++)
            {
                r += source[j].R;
                g += source[j].G;
                b += source[j].B;
            }
            return (r / n, g / n, b / n);
        }

        // Satır kart zemininde: düz ve (komşularıyla yumuşatılmış) rengi zemine yakın.
        bool Like(int i) => i >= 0 && i < rows && flat[i] && Far(Smooth(inside, i), pad) <= 6.5;

        if (seeds.Count(Like) * 10 < seeds.Count * 8) return null;

        // Zemin rengi sürdükçe yukarı ve aşağı genişlet; birkaç satırlık kesintiler atlanır.
        var step = Math.Max(1, Round(height * 2 / 1080.0));
        var first = seeds[0];
        var end = seeds[^1];
        while (true)
        {
            var grow = Enumerable.Range(1, step).FirstOrDefault(k => Like(first - k));
            if (grow <= 0) break;
            first -= grow;
        }
        while (true)
        {
            var grow = Enumerable.Range(1, step).FirstOrDefault(k => Like(end + k));
            if (grow <= 0) break;
            end += grow;
        }
        var top = scanTop + first;
        var bottom = scanTop + end + 1;
        // Tarama alanının kenarına dayandıysa gerçek kenar görülmedi.
        var topOpen = first <= 2;
        var bottomOpen = end >= rows - 3;
        var accent = AccentLine(frame, left, right, top);
        if (accent is { } line) (top, topOpen) = (line.Y, false);
        if (centred)
        {
            var mid = height / 2;
            var above = mid - top;
            var below = bottom - mid;
            if (above <= 0 || below <= 0) return null;
            if (topOpen && bottomOpen)
            {
                // İki kenar da görünmüyor: yazının kapladığı yerden ortaya göre simetrik kart çıkar.
                if (TextExtent(frame, left, right, mid, scanTop, scanBottom) is not { } text) return null;
                above = below = Math.Max(mid - text.Top, text.Bottom - mid) + Round(height * 22 / 1080.0);
                (top, bottom) = (mid - above, mid + below);
            }
            else
            {
                // Kart ortaya göre simetriktir: güvenilmeyen yarı öbürüne eşitlenir.
                if (bottomOpen || below - above > height * 0.009) below = above;
                else if (topOpen || (accent is null && above - below > height * 0.045)) above = below;
                (top, bottom) = (mid - above, mid + below);
            }
        }
        else
        {
            if (top < height * 0.092 || top > height * 0.113) return null;
            if (bottomOpen)
            {
                if (TextExtent(frame, left, right, seedTop, scanTop, scanBottom) is not { } text) return null;
                bottom = text.Bottom + Round(height * 22 / 1080.0);
            }
        }
        if (bottom - top < height * 0.05 || bottom - top > height * 0.62) return null;

        // Kartın içi dışından ayrışmalı; çizgisiz kartta satırların en az %35'i.
        var counted = 0;
        var differs = 0;
        for (var i = Math.Max(0, top - scanTop + 5); i < Math.Min(rows, bottom - scanTop - 5); i++)
        {
            counted++;
            if (Far(Smooth(inside, i), Smooth(outside, i)) >= 6) differs++;
        }
        if (accent is null && differs * 100 < counted * 35) return null;

        // Yazı kartın sol kenarından belli bir uzaklıkta başlar.
        var inkTop = top + (accent is { } drawn ? drawn.Height + 3 : 3);
        var inkBottom = bottom - 3;
        var textLeft = -1;
        for (var x = left + Round(width * 8 / 1920.0); x < right - Round(width * 8 / 1920.0) && textLeft < 0; x++)
        {
            var hits = 0;
            for (var y = inkTop; y < inkBottom && hits < 3; y++)
                if (Ink(GtaPhoneVision.Px(frame, x, y))) hits++;
            if (hits >= 3) textLeft = x;
        }
        if (textLeft < left + Round(width * 15 / 1920.0) || textLeft > left + Round(width * 29 / 1920.0)) return null;
        var bg = new Rgb(Round(pad.R), Round(pad.G), Round(pad.B));
        if (accent is null && bottom - top <= height * 0.082)
        {
            // Etiket: yazının bittiği yere kadar (büyük boşlukta durur).
            var textRight = textLeft;
            var maxGap = Math.Max(5, Round(width * 16 / 1920.0));
            for (var x = textLeft; x < Math.Min(width, left + Round(width * 0.4)) && x - textRight <= maxGap; x++)
            {
                for (var y = inkTop; y < inkBottom; y++)
                {
                    if (!Ink(GtaPhoneVision.Px(frame, x, y))) continue;
                    textRight = x;
                    break;
                }
            }
            return new MenuBox(new PixelRect(left, top, textRight + Round(width * TextInset) - left, bottom - top), null, 0, bg, Label: true);
        }
        return new MenuBox(new PixelRect(left, top, right - left, bottom - top), accent?.Color, accent?.Height ?? 0, bg, Label: false);
    }

    /// <summary>Satırın [x0, x1] aralığındaki ortalama rengi ve parlaklığının düz (en çok 30 fark) olup olmadığı.</summary>
    private static ((double R, double G, double B) Mean, bool Flat) RowMean(Frame frame, int x0, int x1, int y)
    {
        double r = 0, g = 0, b = 0;
        var min = 255;
        var max = 0;
        var n = 0;
        for (var x = x0; x <= x1; x++, n++)
        {
            var p = GtaPhoneVision.Px(frame, x, y);
            r += p.R;
            g += p.G;
            b += p.B;
            var luma = (p.R * 3 + p.G * 6 + p.B) / 10;
            min = Math.Min(min, luma);
            max = Math.Max(max, luma);
        }
        return ((r / n, g / n, b / n), max - min <= 30);
    }

    private static double Middle(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    /// <summary>İki renk arasındaki en büyük kanal farkı.</summary>
    private static double Far((double R, double G, double B) a, (double R, double G, double B) b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    /// <summary>
    /// Kartın üst kenarındaki renkli vurgu çizgisini aşağıdan yukarı arar: satırın çoğu aynı belirgin renkte olan,
    /// birkaç piksel kalınlığında bir şerit. Satırlar arasında renk çok değişirse (kenar yumuşatması dışında) çizgi
    /// orada biter. Döner: üst satır, kalınlık ve en parlak rengi.
    /// </summary>
    private static (int Y, int Height, Rgb Color)? AccentLine(Frame frame, int left, int right, int top)
    {
        var reach = Math.Max(3, Round(frame.Height * 4 / 1080.0));
        var maxHeight = Math.Max(4, Round(frame.Height * 7 / 1080.0));
        var lineTop = -1;
        var lineBottom = -1;
        var colors = new List<Rgb>();
        for (var y = Math.Min(frame.Height - 1, top + reach); y >= Math.Max(0, top - 4 * reach); y--)
        {
            var row = new List<Rgb>();
            for (var x = left + 4; x < right - 4; x += 4) row.Add(GtaPhoneVision.Px(frame, x, y));
            if (row.Count == 0) return null;
            var median = GtaPhoneVision.Median(row);
            var coloured = median.High >= 100 && median.High - median.Low >= 26 &&
                           row.Count(p => Rgb.Distance(p, median) <= 40) * 100 >= row.Count * 85;
            // İlk iki satır kenar yumuşatması yüzünden daha farklı olabilir.
            var jump = colors.Count switch
            {
                0 => 255,
                1 => median.High > colors[0].High ? 120 : 70,
                _ => 45,
            };
            if (!coloured || (colors.Count > 0 && Rgb.Distance(median, colors[^1]) > jump))
            {
                // Çizgi bitti; henüz başlamadıysa kartın üst kenarından fazla uzaklaşmadan aramayı sürdür.
                if (lineBottom >= 0) break;
                if (y < top - reach) return null;
                continue;
            }
            if (lineBottom < 0) lineBottom = y;
            lineTop = y;
            colors.Add(median);
            if (lineBottom - lineTop + 1 > maxHeight) return null;
        }
        if (lineBottom < 0 || lineBottom - lineTop + 1 < 2) return null;
        return (lineTop, lineBottom - lineTop + 1, colors.OrderByDescending(c => c.High).First());
    }

    /// <summary>
    /// <paramref name="around"/> satırından yukarı ve aşağı yazı satırlarını izler (aralarındaki boşluk 1080p'de 44
    /// pikseli geçene dek). Yazı tarama sınırına dayanırsa <c>null</c>.
    /// </summary>
    private static (int Top, int Bottom)? TextExtent(Frame frame, int left, int right, int around, int limitTop, int limitBottom)
    {
        var x0 = left + Round(frame.Width * 16 / 1920.0);
        var x1 = right - Round(frame.Width * 8 / 1920.0);
        var maxGap = Round(frame.Height * 44 / 1080.0);
        var top = int.MaxValue;
        var bottom = -1;
        var lastInk = around;
        for (var y = around; y >= limitTop && lastInk - y <= maxGap; y--)
        {
            if (!Row(y)) continue;
            top = y;
            lastInk = y;
            bottom = Math.Max(bottom, y + 1);
        }
        lastInk = around;
        for (var y = around; y < limitBottom && y - lastInk <= maxGap; y++)
        {
            if (!Row(y)) continue;
            bottom = y + 1;
            lastInk = y;
            top = Math.Min(top, y);
        }
        if (bottom <= 0 || top <= limitTop + 2 || bottom >= limitBottom - 2) return null;
        return (top, bottom);

        bool Row(int y)
        {
            var hits = 0;
            for (var x = x0; x < x1 && hits < 3; x++)
                if (Ink(GtaPhoneVision.Px(frame, x, y))) hits++;
            return hits >= 3;
        }
    }

    /// <summary>Kutunun yazı dışında kalan piksellerinin (ikide bir örneklenmiş) ortanca rengi.</summary>
    internal static Rgb Background(Frame frame, PixelRect box, PixelRect text)
    {
        var samples = new List<Rgb>();
        for (var y = box.Y; y < box.Bottom; y += 2)
        {
            for (var x = box.X; x < box.Right; x += 2)
            {
                if (x < text.X - 1 || x > text.Right + 1 || y < text.Y - 1 || y > text.Bottom + 1)
                    samples.Add(GtaPhoneVision.Px(frame, x, y));
            }
        }
        return GtaPhoneVision.Median(samples);
    }
}
