// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>
/// GTA 6'da telefon kapalıyken sağ altta beliren mesaj bildirimi balonunu pikselden bulur. Arama karenin sağ alt
/// dörtte birinde yapılır (soldan %70, üstten %50 sonrası); kare 1080p'de ~4 piksellik adımlarla örneklenir. Açık
/// (gri/beyaz ya da hafif mavi) ve birbirine renkçe yakın örneklerin bağlı kümeleri aranır; balon sayılması için küme
/// ekranın sağ kenarına yakın bitmeli, boyu sınırlar içinde olmalı, kutusunun en az %70'i dolu olmalı, içinde yazı
/// kadar koyu piksel bulunmalı (%1–25) ve çevresi açık olmamalı (açık bir duvar ya da gökyüzü balon değildir).
/// </summary>
public static class MessageNotification
{
    /// <summary>Arama alanının solu (kare genişliğine oran).</summary>
    public const double SearchLeft = 0.7;

    /// <summary>Arama alanının üstü (kare yüksekliğine oran).</summary>
    public const double SearchTop = 0.5;

    /// <summary>Balon genişliği sınırları (kare genişliğine oran).</summary>
    public const double MinWidth = 0.09;

    public const double MaxWidth = 0.26;

    /// <summary>Balon yüksekliği sınırları (kare yüksekliğine oran).</summary>
    public const double MinHeight = 0.05;

    public const double MaxHeight = 0.28;

    /// <summary>Balonun sağ kenarı en az buraya ulaşmalı: bildirim ekranın sağ kenarına yaslıdır.</summary>
    public const double MinRight = 0.95;

    /// <summary>Aynı kümeye giren komşu örneklerin kanal başına en büyük renk farkı.</summary>
    internal static int Similar = 18;

    /// <summary>
    /// Balon zemini rengi: açık gri (en koyu kanal ≥ 140, doygunluk ≤ 25), çok açık ve hafif renkli (≥ 195, ≤ 60) ya da
    /// hafif mavi (≥ 115, mavi en parlak kanal ve maviden kırmızı farkı 10–30).
    /// </summary>
    public static bool IsBubbleLight(int r, int g, int b)
    {
        var low = Math.Min(r, Math.Min(g, b));
        var high = Math.Max(r, Math.Max(g, b));
        return (low >= 140 && high - low <= 25) || (low >= 195 && high - low <= 60) || (low >= 115 && b == high && b - r is >= 10 and <= 30);
    }

    /// <summary>Bildirim balonunun karedeki yeri ya da yoksa null; birden çok aday varsa en büyüğü.</summary>
    public static CropRegion? Find(Frame frame)
    {
        if (frame.Width < 64 || frame.Height < 36) return null;
        var step = Math.Max(1, frame.Width / 480);
        var x0 = (int)(frame.Width * SearchLeft);
        var y0 = (int)(frame.Height * SearchTop);
        var columns = (frame.Width - x0) / step;
        var rows = (frame.Height - y0) / step;
        if (columns < 4 || rows < 4) return null;
        var light = new bool[columns * rows];
        var dark = new bool[columns * rows];
        var color = new int[columns * rows];
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var i = ((y0 + (row * step)) * frame.Stride) + ((x0 + (column * step)) * 4);
                int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                light[(row * columns) + column] = IsBubbleLight(r, g, b);
                color[(row * columns) + column] = (r << 16) | (g << 8) | b;
                dark[(row * columns) + column] = ((r * 3) + (g * 6) + b) / 10 < 90;
            }
        }

        CropRegion? best = null;
        var bestArea = 0;
        var visited = new bool[columns * rows];
        var queue = new Queue<int>();
        for (var start = 0; start < light.Length; start++)
        {
            if (!light[start] || visited[start]) continue;
            int left = columns, right = -1, top = rows, bottom = -1, count = 0;
            visited[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var i = queue.Dequeue();
                var r = i / columns;
                var c = i % columns;
                count++;
                left = Math.Min(left, c);
                right = Math.Max(right, c);
                top = Math.Min(top, r);
                bottom = Math.Max(bottom, r);
                foreach (var next in new[] { i - 1, i + 1, i - columns, i + columns })
                {
                    // Satır sonundan bir sonraki satırın başına geçilmez.
                    if (next >= 0 && next < light.Length && !visited[next] && light[next] && Close(color[i], color[next]) &&
                        (next != i - 1 || c != 0) && (next != i + 1 || c != columns - 1))
                    {
                        visited[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }
            var width = right - left + 1;
            var height = bottom - top + 1;
            var widthShare = (double)(width * step) / frame.Width;
            var heightShare = (double)(height * step) / frame.Height;
            var rightEdge = (double)(x0 + ((right + 1) * step)) / frame.Width;
            // Arama alanının kenarına değen küme (alan dışına taşan açık yüzey) balon değildir.
            if ((double)(x0 + (left * step)) / frame.Width < 0.75 || top == 0 || right == columns - 1 || bottom == rows - 1 ||
                widthShare < MinWidth || widthShare > MaxWidth || heightShare < MinHeight || heightShare > MaxHeight || rightEdge < MinRight)
                continue;
            var area = width * height;
            if (count < area * 0.7) continue;
            var ink = 0;
            for (var r = top; r <= bottom; r++)
            {
                for (var c = left; c <= right; c++)
                {
                    if (dark[(r * columns) + c]) ink++;
                }
            }
            if (ink < area * 0.01 || ink > area * 0.25 || RingLightShare(light, columns, rows, left, top, right, bottom) > 0.35 || area <= bestArea) continue;
            bestArea = area;
            best = new CropRegion(
                (double)(y0 + (top * step)) / frame.Height,
                Math.Min(1, (double)(y0 + ((bottom + 1) * step)) / frame.Height),
                (double)(x0 + (left * step)) / frame.Width,
                Math.Min(1, rightEdge));
        }
        return best;
    }

    /// <summary>İki paketli rengin (0xRRGGBB) her kanalı <see cref="Similar"/> içinde.</summary>
    private static bool Close(int a, int b) =>
        Math.Abs((a >> 16) - (b >> 16)) <= Similar && Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) <= Similar && Math.Abs((a & 0xFF) - (b & 0xFF)) <= Similar;

    /// <summary>
    /// Balonun zemin ve yazı rengi: balon rengindeki piksellerin ortalaması zemin, koyu (en parlak kanalı 110'dan az)
    /// piksellerin ortalaması yazı. Panel çeviriyi bu renklerle çizer.
    /// </summary>
    public static (string Background, string Foreground) Colors(Frame frame, CropRegion box)
    {
        long lightR = 0, lightG = 0, lightB = 0, lightCount = 0;
        long darkR = 0, darkG = 0, darkB = 0, darkCount = 0;
        var x0 = (int)(box.Left * frame.Width);
        var x1 = Math.Min(frame.Width, (int)(box.Right * frame.Width));
        var y0 = (int)(box.Top * frame.Height);
        var y1 = Math.Min(frame.Height, (int)(box.Bottom * frame.Height));
        for (var y = y0; y < y1; y += 2)
        {
            for (var x = x0; x < x1; x += 2)
            {
                var i = (y * frame.Stride) + (x * 4);
                int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                if (IsBubbleLight(r, g, b))
                {
                    lightR += r;
                    lightG += g;
                    lightB += b;
                    lightCount++;
                }
                else if (Math.Max(r, Math.Max(g, b)) < 110)
                {
                    darkR += r;
                    darkG += g;
                    darkB += b;
                    darkCount++;
                }
            }
        }
        return (Rgb(lightR, lightG, lightB, lightCount, "rgb(220, 220, 222)"), Rgb(darkR, darkG, darkB, darkCount, "rgb(28, 28, 30)"));

        static string Rgb(long r, long g, long b, long n, string fallback) => n == 0 ? fallback : $"rgb({r / n}, {g / n}, {b / n})";
    }

    /// <summary>
    /// Balonun sağ üstündeki uygulama simgesi (renkli kare işaret), piksel olarak: balonun sağ beşte birinde, ad satırının
    /// altına kadar belirgin doygun (en parlak − en koyu kanal &gt; 60) piksellerin kutusu. En az 20 piksel ve aşağı yukarı
    /// kare (en/boy 1,5'i geçmez) olmalı; çevresine bir piksel pay eklenir.
    /// </summary>
    /// <param name="nameBottom">Gönderen adı satırının altı, balona göre oran (bilinmiyorsa üçte bir).</param>
    public static (int X, int Y, int W, int H)? Badge(Frame frame, CropRegion box, double nameBottom)
    {
        var left = (int)(box.Left * frame.Width);
        var top = (int)(box.Top * frame.Height);
        var width = (int)((box.Right - box.Left) * frame.Width);
        var height = (int)((box.Bottom - box.Top) * frame.Height);
        var x0 = left + (width * 4 / 5);
        var y0 = top + 2;
        var searchWidth = (width / 5) - 2;
        var searchHeight = Math.Max((int)(nameBottom * height), 12) + 4;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0, count = 0;
        for (var y = y0; y < Math.Min(y0 + searchHeight, frame.Height); y++)
        {
            for (var x = x0; x < Math.Min(x0 + searchWidth, frame.Width); x++)
            {
                var i = (y * frame.Stride) + (x * 4);
                int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 60) continue;
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
                count++;
            }
        }
        if (count < 20) return null;
        var w = maxX - minX + 1;
        var h = maxY - minY + 1;
        if (w < 8 || h < 8 || w * 10 > h * 15 || h * 10 > w * 15) return null;
        return (Math.Max(0, minX - 1), Math.Max(0, minY - 1), w + 2, h + 2);
    }

    /// <summary>Kutunun iki örneklik çevresinde açık örneklerin payı.</summary>
    private static double RingLightShare(bool[] light, int columns, int rows, int left, int top, int right, int bottom)
    {
        var total = 0;
        var lit = 0;
        for (var r = top - 2; r <= bottom + 2; r++)
        {
            for (var c = left - 2; c <= right + 2; c++)
            {
                if ((r >= top && r <= bottom && c >= left && c <= right) || r < 0 || r >= rows || c < 0 || c >= columns) continue;
                total++;
                if (light[(r * columns) + c]) lit++;
            }
        }
        return total == 0 ? 0 : (double)lit / total;
    }
}

/// <summary>
/// Bildirim balonunun gösterimini kareden kareye sürdürür. Bulunan balon kısa bir an bulunamazsa hemen kaldırılmaz:
/// balonun pikseli değişmediyse (balon hâlâ orada, yalnız bu karede tanınmadı) ya da balon yeni belirdiyse
/// <see cref="StillHoldMs"/>, piksel değiştiyse (balon kayıp gitti) <see cref="GoneMs"/> sonra kalkar. Gösterilen
/// balonun içinde daha küçük bir aday bulunursa (balonun bir parçası) ve piksel değişmediyse gösterilen korunur.
/// </summary>
public sealed class NotificationTracker
{
    /// <summary>Kare verilmediğinde balonun görülmeden tutulduğu süre.</summary>
    public const long HoldMs = 600;

    /// <summary>Piksel değişmediğinde ya da balon yeni belirdiğinde tutma süresi.</summary>
    public const long StillHoldMs = 2500;

    /// <summary>Piksel değiştiğinde tutma süresi.</summary>
    public const long GoneMs = 300;

    /// <summary>Balon belirdikten sonra kayma/açılma canlandırmasının sürdüğü kabul edilen süre.</summary>
    public const long SettleMs = 1200;

    private CropRegion? shown;
    private long lastSeen, firstSeen;

    /// <summary>Gösterilen balonun piksel imzası.</summary>
    private byte[]? print;

    /// <summary>Bu karede gösterilecek balon ya da null.</summary>
    public CropRegion? Next(CropRegion? found, long nowMs, Frame? frame = null)
    {
        if (found is not null && shown is { } current && !Near(current, found) && Area(found) < Area(current) &&
            frame is not null && print is not null && !RegionSignature.Changed(print, RegionSignature.Of(frame, current)))
        {
            lastSeen = nowMs;
            return shown;
        }
        if (found is not null)
        {
            lastSeen = nowMs;
            if (shown is null) firstSeen = nowMs;
            if (shown is not { } previous || !Near(previous, found)) shown = found;
            if (frame is not null) print = RegionSignature.Of(frame, shown!);
            return shown;
        }
        if (shown is not { } last) return null;
        var unseen = nowMs - lastSeen;
        if (frame is null || print is null)
        {
            if (unseen >= HoldMs) Reset();
            return shown;
        }
        var still = nowMs - firstSeen < SettleMs || !RegionSignature.Changed(print, RegionSignature.Of(frame, last));
        if (unseen >= (still ? StillHoldMs : GoneMs)) Reset();
        return shown;
    }

    public void Reset()
    {
        shown = null;
        print = null;
    }

    private static double Area(CropRegion a) => (a.Right - a.Left) * (a.Bottom - a.Top);

    private static bool Near(CropRegion a, CropRegion b) =>
        Math.Abs(a.Top - b.Top) <= 0.03 && Math.Abs(a.Bottom - b.Bottom) <= 0.03 && Math.Abs(a.Left - b.Left) <= 0.03 && Math.Abs(a.Right - b.Right) <= 0.03;
}

/// <summary>
/// Bir bölgenin kaba piksel imzası: bölge 24×6 hücreye bölünür, her hücrenin ortalama parlaklığı bir bayt. İki imza
/// arasındaki ortalama fark eşiği aşarsa bölgenin içeriği değişmiştir (yeniden okumak gerekir).
/// </summary>
public static class RegionSignature
{
    public static byte[] Of(Frame frame, CropRegion region, int columns = 24, int rows = 6)
    {
        var signature = new byte[columns * rows];
        var x0 = (int)(region.Left * frame.Width);
        var x1 = (int)Math.Ceiling(region.Right * frame.Width);
        var y0 = (int)(region.Top * frame.Height);
        var y1 = (int)Math.Ceiling(region.Bottom * frame.Height);
        x1 = Math.Min(x1, frame.Width);
        y1 = Math.Min(y1, frame.Height);
        if (x1 <= x0 || y1 <= y0) return signature;
        for (var row = 0; row < rows; row++)
        {
            var top = y0 + ((y1 - y0) * row / rows);
            var bottom = Math.Max(top + 1, y0 + ((y1 - y0) * (row + 1) / rows));
            for (var column = 0; column < columns; column++)
            {
                var left = x0 + ((x1 - x0) * column / columns);
                var right = Math.Max(left + 1, x0 + ((x1 - x0) * (column + 1) / columns));
                long sum = 0, count = 0;
                for (var y = top; y < bottom && y < frame.Height; y++)
                {
                    for (var x = left; x < right && x < frame.Width; x++)
                    {
                        var i = (y * frame.Stride) + (x * 4);
                        sum += (frame.Pixels[i] + (frame.Pixels[i + 1] * 2) + frame.Pixels[i + 2]) / 4;
                        count++;
                    }
                }
                signature[(row * columns) + column] = (byte)(count == 0 ? 0 : sum / count);
            }
        }
        return signature;
    }

    /// <summary>Hücre başına ortalama parlaklık farkı en az <paramref name="meanThreshold"/> ise değişmiş; boyu farklı imzalar da değişmiş sayılır.</summary>
    public static bool Changed(byte[] a, byte[] b, int meanThreshold = 6)
    {
        if (a.Length != b.Length) return true;
        if (a.Length == 0) return false;
        long total = 0;
        for (var i = 0; i < a.Length; i++) total += Math.Abs(a[i] - b[i]);
        return total >= (long)meanThreshold * a.Length;
    }
}
