// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>
/// GTA 6'daki telefonun ekranını yazılardan değil pikselden bulur (Mac: GamePhone.swift'in yeni karşılığı yazılacak).
/// Telefon ekranı oyun görüntüsünde açık renkli (beyaz/kırık beyaz), az doygun, dik duran bir dikdörtgendir; çevresinde
/// koyu telefon gövdesi vardır. Kare <see cref="Cell"/> piksellik hücrelere bölünür (1080p'ye göre ölçeklenir), her
/// hücrenin açıklığı ölçülür ve açık hücrelerin bağlı kümeleri (blob) aranır. Küme önce en sıkı eşikle (175) aranır;
/// bulunamazsa eşik adım adım düşürülür (gölgede ya da gece sahnesinde ekran daha koyu görünür).
/// Bir kümenin telefon sayılması için: dik dikdörtgen biçimi, satırlarının çoğunun dolu olması, karenin kenarına
/// değmemesi, düşük eşikte çevresinden belirgin açık olması, telefon boyu/yeri (<see cref="PhoneShaped"/>), iki yanında
/// koyu gövde (<see cref="Framed"/>) ve içinin bir arayüz gibi görünmesi (düz zemin üstünde koyu yazı satırları).
/// </summary>
public static class PhoneScreen
{
    /// <summary>Hücre boyu, 1080p karede piksel.</summary>
    private const int Cell = 6;

    /// <summary>Açık hücre eşikleri, sıkıdan gevşeğe; ilk tutan eşiğin sonucu alınır.</summary>
    private static readonly int[] Levels = [175, 130, 100, 75];

    [ThreadStatic] private static string? lastRejection;

    /// <summary>
    /// Mavi (giden mesaj) balon hücreleri. Mavi balonlar açık hücre sayılmaz; ekranı bölmesinler diye küme bunların
    /// üstünden uzatılır (<see cref="ExtendThroughBubbles"/>).
    /// </summary>
    [ThreadStatic] private static bool[]? bubble;

    /// <summary>Son aramada telefona en çok benzeyip elenen adayın nedeni (tanılama: günlük ve ayar ekranı için).</summary>
    public static string? LastRejection => lastRejection;

    /// <summary>Elenen her adayı nedeniyle yazar (tanılama; boşken hiçbir şey hesaplanmaz).</summary>
    public static Action<string>? Trace { get; set; }

    /// <summary>Hücre birimindeki bir adayı eleme nedeniyle izlemeye yazar; çok küçük kümeler (200 hücreden az) yazılmaz.</summary>
    private static void Why(string reason, int threshold, int left, int top, int right, int bottom, int count, int cell, Frame frame)
    {
        if (Trace is null || count < 200) return;
        Trace(FormattableString.Invariant(
            $"  eşik {threshold}: {reason} x%{left * cell * 100.0 / frame.Width:0}-{(right + 1) * cell * 100.0 / frame.Width:0} y%{top * cell * 100.0 / frame.Height:0}-{(bottom + 1) * cell * 100.0 / frame.Height:0} dolu {count * 100.0 / ((right - left + 1) * (bottom - top + 1)):0}%"));
    }

    /// <summary>Telefon ekranının karedeki yeri (oranlarla) ya da telefon yoksa null.</summary>
    public static CropRegion? Find(Frame frame)
    {
        var cell = Math.Max(2, Cell * frame.Height / 1080);
        var columns = frame.Width / cell;
        var rows = frame.Height / cell;
        if (columns < 16 || rows < 16) return null;
        var level = CellLevels(frame, cell, columns, rows);
        bubble = BubbleCells(frame, cell, columns, rows);
        lastRejection = null;
        foreach (var threshold in Levels)
        {
            if (FindAt(frame, level, columns, rows, cell, threshold) is { } screen) return screen;
        }
        return null;
    }

    /// <summary>
    /// Her hücrenin açıklığı: dört köşesinden ve ortasından beş örnek alınır; az doygun (gri/beyaz) ya da sıcak beyaz
    /// örneklerin en koyu kanalı sayılır. En az üç böyle örnek yoksa hücre -1 (renkli: ekran değil). Değer, örneklerin
    /// üçüncü en açığıdır: hücreye düşen tek bir yazı pikseli hücreyi koyu göstermez.
    /// </summary>
    private static int[] CellLevels(Frame frame, int cell, int columns, int rows)
    {
        var level = new int[columns * rows];
        var samples = new[] { (1, 1), (cell - 2, 1), (1, cell - 2), (cell - 2, cell - 2), (cell / 2, cell / 2) };
        Span<int> values = stackalloc int[5];
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var count = 0;
                foreach (var (dx, dy) in samples)
                {
                    var i = (((row * cell) + dy) * frame.Stride) + (((column * cell) + dx) * 4);
                    int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                    var low = Math.Min(r, Math.Min(g, b));
                    if (Math.Max(r, Math.Max(g, b)) - low <= 30 || WarmWhite(r, g, b)) values[count++] = low;
                }
                if (count < 3)
                {
                    level[(row * columns) + column] = -1;
                    continue;
                }
                values[..count].Sort();
                level[(row * columns) + column] = values[count - 3];
            }
        }
        return level;
    }

    /// <summary>Sıcak (sarımsı) beyaz: oyun ekranı sarı ışıkta ya da gece filtresinde bu tonu alır.</summary>
    internal static bool WarmWhite(int r, int g, int b) => r >= g && g >= b && r - b <= 50 && b >= 120;

    /// <summary>Mavi balon hücreleri: beş örnekten en az üçü belirgin mavi (B ≥ 110, B − R ≥ 25, B ≥ G).</summary>
    private static bool[] BubbleCells(Frame frame, int cell, int columns, int rows)
    {
        var blue = new bool[columns * rows];
        var samples = new[] { (1, 1), (cell - 2, 1), (1, cell - 2), (cell - 2, cell - 2), (cell / 2, cell / 2) };
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var count = 0;
                foreach (var (dx, dy) in samples)
                {
                    var i = (((row * cell) + dy) * frame.Stride) + (((column * cell) + dx) * 4);
                    int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                    if (b >= 110 && b - r >= 25 && b >= g) count++;
                }
                blue[(row * columns) + column] = count >= 3;
            }
        }
        return blue;
    }

    /// <summary>
    /// Mavi balonlar açık hücre sayılmadığından ekran kümesi balonda kesilebilir. Küme, satırlarının en az %60'ı açık ya
    /// da mavi olduğu sürece aşağı ve yukarı (en çok kendi boyu kadar) uzatılır.
    /// </summary>
    private static void ExtendThroughBubbles(Blob blob, bool[] light, int columns, int rows)
    {
        var blue = bubble;
        if (blue is null || blue.Length != light.Length) return;
        var left = blob.Left;
        var right = blob.Right;
        var width = right - left + 1;
        var height = blob.Bottom - blob.Top + 1;
        for (var step = 0; step < height; step++)
        {
            if (blob.Bottom + 1 >= rows - 1 || !RowFits(blob.Bottom + 1)) break;
            blob.Add(blob.Bottom + 1, left, right);
        }
        for (var step = 0; step < height; step++)
        {
            if (blob.Top - 1 <= 0 || !RowFits(blob.Top - 1)) break;
            blob.Add(blob.Top - 1, left, right);
        }

        bool RowFits(int r)
        {
            var filled = 0;
            for (var c = left; c <= right; c++)
            {
                if (light[(r * columns) + c] || blue[(r * columns) + c]) filled++;
            }
            return filled * 10 >= width * 6;
        }
    }

    /// <summary>
    /// Bir eşikte telefonu arar: açık hücrelerin dört komşulu kümeleri bulunur, alt alta duran ve genişlikleri tutan
    /// kümeler birleştirilir (ekrandaki yatay bir şerit, ör. başlık çubuğu ya da balon, ekranı ikiye bölebilir), sonra
    /// en büyük uygun küme seçilir.
    /// </summary>
    private static CropRegion? FindAt(Frame frame, int[] level, int columns, int rows, int cell, int threshold)
    {
        var light = new bool[level.Length];
        for (var i = 0; i < level.Length; i++) light[i] = level[i] >= threshold;

        var visited = new bool[level.Length];
        var queue = new Queue<int>();
        var blobs = new List<Blob>();
        for (var start = 0; start < light.Length; start++)
        {
            if (!light[start] || visited[start]) continue;
            var blob = new Blob(rows);
            visited[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var i = queue.Dequeue();
                var r = i / columns;
                var c = i % columns;
                blob.Add(r, c);
                if (c > 0 && !visited[i - 1] && light[i - 1])
                {
                    visited[i - 1] = true;
                    queue.Enqueue(i - 1);
                }
                if (c < columns - 1 && !visited[i + 1] && light[i + 1])
                {
                    visited[i + 1] = true;
                    queue.Enqueue(i + 1);
                }
                if (r > 0 && !visited[i - columns] && light[i - columns])
                {
                    visited[i - columns] = true;
                    queue.Enqueue(i - columns);
                }
                if (r < rows - 1 && !visited[i + columns] && light[i + columns])
                {
                    visited[i + columns] = true;
                    queue.Enqueue(i + columns);
                }
            }
            if (blob.Count >= 20) blobs.Add(blob);
        }

        // Birleştirme: alttaki küme üsttekiyle en az %80 yatay örtüşür, aradaki boşluk ekran boyunun %15'ini aşmaz,
        // dar olan genişin en az %60'ı kadardır ve üstteki küme karenin en üst yirmide birinde değildir (oyun göstergeleri).
        var gap = Math.Max(2, rows * 15 / 100);
        var merged = true;
        while (merged)
        {
            merged = false;
            for (var i = 0; i < blobs.Count && !merged; i++)
            {
                for (var j = 0; j < blobs.Count && !merged; j++)
                {
                    if (i == j) continue;
                    var upper = blobs[i];
                    var lower = blobs[j];
                    if (lower.Top < upper.Top) continue;
                    var overlap = Math.Min(upper.Right, lower.Right) - Math.Max(upper.Left, lower.Left) + 1;
                    var narrow = Math.Min(upper.Right - upper.Left, lower.Right - lower.Left) + 1;
                    if (overlap < narrow * 0.8 || lower.Top - upper.Bottom > gap) continue;
                    var wide = Math.Max(upper.Right - upper.Left, lower.Right - lower.Left) + 1;
                    if (narrow < wide * 0.6 || upper.Top <= rows / 20) continue;
                    upper.Merge(lower);
                    blobs.RemoveAt(j);
                    merged = true;
                }
            }
        }

        CropRegion? best = null;
        var bestCount = 0;
        foreach (var blob in blobs)
        {
            if (blob.Count >= 60) ExtendThroughBubbles(blob, light, columns, rows);
            var left = blob.Left;
            var right = blob.Right;
            var top = blob.Top;
            var bottom = blob.Bottom;
            var count = blob.Count;
            if (count <= bestCount) continue;
            var widthPx = (right - left + 1) * cell;
            var heightPx = (bottom - top + 1) * cell;
            // Dik olmalı; genişliği karenin %12'sinden az ya da yüksekliğinin %52'sinden çok olamaz.
            if (heightPx <= widthPx || widthPx < frame.Width * 12 / 100 || widthPx > frame.Height * 52 / 100)
            {
                Why("biçim", threshold, left, top, right, bottom, count, cell, frame);
                continue;
            }
            // Satırların en az %60'ı dolu, dolu satırlar da kutu genişliğinin ortalama %60'ını kaplamalı (dağınık ışık değil).
            var filledCells = 0;
            var filledRows = 0;
            for (var r = top; r <= bottom; r++)
            {
                if (blob.RowMax[r] < 0) continue;
                filledRows++;
                filledCells += blob.RowMax[r] - blob.RowMin[r] + 1;
            }
            var height = bottom - top + 1;
            if (filledRows < height * 0.6 || filledCells < (right - left + 1) * filledRows * 0.6)
            {
                Why("az dolu", threshold, left, top, right, bottom, count, cell, frame);
                continue;
            }
            // Karenin kenarına değen küme gökyüzü ya da duvardır; telefon her yanından gövdeyle çevrilidir.
            if (left == 0 || top == 0 || right == columns - 1 || bottom == rows - 1)
            {
                Why("kenar", threshold, left, top, right, bottom, count, cell, frame);
                continue;
            }
            // Gevşek eşiklerde ekran çevresinden en az 15 birim açık olmalı (soluk sahne bütünüyle tek küme olmasın).
            if (threshold < Levels[0] && Contrast(level, columns, rows, left, top, right, bottom) < 15)
            {
                Why("karşıtlık", threshold, left, top, right, bottom, count, cell, frame);
                continue;
            }
            var region = new CropRegion(
                (double)(top * cell) / frame.Height,
                Math.Min(1, (double)((bottom + 1) * cell) / frame.Height),
                (double)(left * cell) / frame.Width,
                Math.Min(1, (double)((right + 1) * cell) / frame.Width));
            var shaped = PhoneShaped(region, widthPx, heightPx);
            if (!shaped || !Framed(frame, level, cell, columns, left, top, right, bottom, blob.RowMin, blob.RowMax))
            {
                Why(shaped ? "çerçeve" : "boy/yer", threshold, left, top, right, bottom, count, cell, frame);
                lastRejection = FormattableString.Invariant(
                    $"{(shaped ? "çerçeve yok" : "boyu/yeri tutmadı")} (x %{region.Left * 100:0}–{region.Right * 100:0}, y %{region.Top * 100:0}–{region.Bottom * 100:0}, eşik {threshold})");
            }
            else if (!LooksLikeUi(frame, region) || TextRowShare(frame, region) < 0.06)
            {
                var (median, background, ink) = UiStats(frame, region);
                Why(FormattableString.Invariant($"arayüz değil (yazı satırı {TextRowShare(frame, region):0.00}, ortanca {median}, zemin {background:0.00}, mürekkep {ink:0.000})"),
                    threshold, left, top, right, bottom, count, cell, frame);
            }
            else
            {
                best = region;
                bestCount = count;
            }
        }
        return best;
    }

    /// <summary>
    /// Telefon boyu ve yeri: yüksekliği karenin %36–86'sı, en/boy oranı 1,4–2,6 (dik telefon), ortası yatayda %30–80
    /// arasında (telefon ekranın ortasına yakın tutulur; kenardaki açık alanlar telefon değildir).
    /// </summary>
    internal static bool PhoneShaped(CropRegion box, int widthPx, int heightPx)
    {
        var height = box.Bottom - box.Top;
        var ratio = (double)heightPx / Math.Max(1, widthPx);
        var middle = (box.Left + box.Right) / 2;
        return height is >= 0.36 and <= 0.86 && ratio is >= 1.4 and <= 2.6 && middle is >= 0.3 and <= 0.8;
    }

    /// <summary>
    /// Ekranın iki yanında koyu gövde var mı: dolu satırların en az %70'inde hem solda hem sağda, satır ucundan ya da
    /// kutu kenarından dört hücre içinde koyu (ya da ekrandan belirgin koyu) bir piksel bulunmalı.
    /// </summary>
    private static bool Framed(Frame frame, int[] level, int cell, int columns, int left, int top, int right, int bottom, int[] rowMin, int[] rowMax)
    {
        var rows = 0;
        var framed = 0;
        for (var r = top; r <= bottom; r++)
        {
            if (rowMax[r] < 0) continue;
            rows++;
            var y = (r * cell) + (cell / 2);
            var screen = RowLevel(level, columns, r, rowMin[r], rowMax[r]);
            var leftDark = DarkNear(frame, cell, y, rowMin[r] - 1, -1, columns, screen) || DarkNear(frame, cell, y, left - 1, -1, columns, screen);
            var rightDark = DarkNear(frame, cell, y, rowMax[r] + 1, 1, columns, screen) || DarkNear(frame, cell, y, right + 1, 1, columns, screen);
            if (leftDark && rightDark) framed++;
        }
        return rows > 0 && framed * 10 >= rows * 7;
    }

    /// <summary>Bir satırın ekran içindeki ortanca açıklığı (renkli hücreler sayılmaz).</summary>
    private static int RowLevel(int[] level, int columns, int r, int from, int to)
    {
        var values = new List<int>();
        for (var c = from; c <= to; c++)
        {
            if (level[(r * columns) + c] >= 0) values.Add(level[(r * columns) + c]);
        }
        if (values.Count == 0) return 255;
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>
    /// <paramref name="from"/> hücresinden <paramref name="step"/> yönünde dört hücre içinde koyu piksel: en parlak
    /// kanalı 90'dan az ya da ekranın açıklığından 45 birim koyu.
    /// </summary>
    private static bool DarkNear(Frame frame, int cell, int y, int from, int step, int columns, int screen)
    {
        for (var k = 0; k < 4; k++)
        {
            var c = from + (k * step);
            if (c < 0 || c >= columns) return false;
            var i = (y * frame.Stride) + (((c * cell) + (cell / 2)) * 4);
            var high = Math.Max(frame.Pixels[i], Math.Max(frame.Pixels[i + 1], frame.Pixels[i + 2]));
            if (high < 90 || high < screen - 45) return true;
        }
        return false;
    }

    /// <summary>Kutunun ortanca açıklığı ile iki hücrelik çevresinin ortanca açıklığı arasındaki fark.</summary>
    private static int Contrast(int[] level, int columns, int rows, int left, int top, int right, int bottom)
    {
        var inside = new List<int>();
        var around = new List<int>();
        for (var r = Math.Max(0, top - 2); r <= Math.Min(rows - 1, bottom + 2); r++)
        {
            for (var c = Math.Max(0, left - 2); c <= Math.Min(columns - 1, right + 2); c++)
            {
                var value = Math.Max(0, level[(r * columns) + c]);
                if (r >= top && r <= bottom && c >= left && c <= right) inside.Add(value);
                else around.Add(value);
            }
        }
        if (inside.Count == 0 || around.Count == 0) return 0;
        return inside.Order().ElementAt(inside.Count / 2) - around.Order().ElementAt(around.Count / 2);
    }

    /// <summary>Kutunun ortanca parlaklığı (dört pikselde bir örnek).</summary>
    public static int MedianLuma(Frame frame, CropRegion box)
    {
        var x0 = (int)(box.Left * frame.Width);
        var x1 = (int)(box.Right * frame.Width);
        var y0 = (int)(box.Top * frame.Height);
        var y1 = (int)(box.Bottom * frame.Height);
        var lumas = new List<int>();
        for (var y = y0; y < y1; y += 4)
        {
            for (var x = x0; x < x1; x += 4)
            {
                var i = (y * frame.Stride) + (x * 4);
                lumas.Add(((frame.Pixels[i + 2] * 3) + (frame.Pixels[i + 1] * 6) + frame.Pixels[i]) / 10);
            }
        }
        return lumas.Count == 0 ? 0 : lumas.Order().ElementAt(lumas.Count / 2);
    }

    /// <summary>Gösterilen telefon hâlâ yerinde mi: kutunun en az %45'i açık ekran rengi.</summary>
    public static bool StillThere(Frame frame, CropRegion box) => ScreenShare(frame, box) >= 0.45;

    /// <summary>Kutu üstüne 7×14 ızgarada düşen örneklerden açık, az doygun (ya da sıcak beyaz) olanların payı.</summary>
    public static double ScreenShare(Frame frame, CropRegion box)
    {
        var screen = 0;
        var total = 0;
        for (var row = 0; row < 14; row++)
        {
            for (var column = 0; column < 7; column++)
            {
                var x = (int)((box.Left + ((box.Right - box.Left) * (column + 0.5) / 7)) * frame.Width);
                var y = (int)((box.Top + ((box.Bottom - box.Top) * (row + 0.5) / 14)) * frame.Height);
                if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) continue;
                var i = (y * frame.Stride) + (x * 4);
                int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                var low = Math.Min(r, Math.Min(g, b));
                var high = Math.Max(r, Math.Max(g, b));
                total++;
                if (low >= 118 && (high - low <= 45 || WarmWhite(r, g, b))) screen++;
            }
        }
        return total == 0 ? 0 : (double)screen / total;
    }

    /// <summary>
    /// Satır açık zemin üstünde koyu yazı mı (telefon ekranındaki yazı gibi): satırın parlaklık dağılımında koyu uç
    /// ortancadan en az 25 birim ve açık ucun iki katından çok uzak, en açık uç ortancaya yakın (zemin düz).
    /// </summary>
    public static bool DarkOnLight(Frame frame, TextBox line)
    {
        var lumas = new List<int>(7 * 33);
        for (var row = 0; row < 7; row++)
        {
            for (var column = 0; column < 33; column++)
            {
                var x = (int)((line.Left + ((line.Right - line.Left) * (column + 0.5) / 33)) * frame.Width);
                var y = (int)((line.Top + ((line.Bottom - line.Top) * (row + 0.5) / 7)) * frame.Height);
                if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) continue;
                var i = (y * frame.Stride) + (x * 4);
                lumas.Add(((frame.Pixels[i + 2] * 3) + (frame.Pixels[i + 1] * 6) + frame.Pixels[i]) / 10);
            }
        }
        if (lumas.Count < 50) return false;
        lumas.Sort();
        var dark = lumas[lumas.Count * 5 / 100];
        var median = lumas[lumas.Count / 2];
        var bright = lumas[lumas.Count * 95 / 100];
        var brightest = lumas[lumas.Count * 99 / 100];
        return median - dark >= 25 && median - dark > 2 * (bright - median) && brightest - median < 30;
    }

    /// <summary>
    /// Kutudaki piksel satırlarından yazı satırı olanların payı: satırda ortancadan 70 birim koyu en az iki piksel var ama
    /// satırın %90'ı koyu değil (koyu bir çizgi ya da gölge yazı sayılmaz).
    /// </summary>
    public static double TextRowShare(Frame frame, CropRegion box)
    {
        var x0 = (int)(box.Left * frame.Width);
        var x1 = (int)(box.Right * frame.Width);
        var y0 = (int)(box.Top * frame.Height);
        var y1 = (int)(box.Bottom * frame.Height);
        var median = MedianLuma(frame, box);
        var rows = 0;
        var textRows = 0;
        for (var y = y0; y < y1; y += 3)
        {
            var dark = 0;
            var total = 0;
            for (var x = x0; x < x1; x += 2)
            {
                var i = (y * frame.Stride) + (x * 4);
                total++;
                if (((frame.Pixels[i + 2] * 3) + (frame.Pixels[i + 1] * 6) + frame.Pixels[i]) / 10 < median - 70) dark++;
            }
            rows++;
            if (dark >= 2 && dark * 10 < total * 9) textRows++;
        }
        return rows == 0 ? 0 : (double)textRows / rows;
    }

    /// <summary>
    /// Kutunun (kenarlardan %5 içeride) ortanca parlaklığı, ortancaya yakın zemin pikselleri payı ve belirgin koyu
    /// (mürekkep) piksel payı. Tanılama için; karar <see cref="LooksLikeUi"/>'de.
    /// </summary>
    public static (int Median, double Background, double Ink) UiStats(Frame frame, CropRegion box)
    {
        var x0 = (int)(box.Left * frame.Width);
        var x1 = (int)(box.Right * frame.Width);
        var y0 = (int)(box.Top * frame.Height);
        var y1 = (int)(box.Bottom * frame.Height);
        var marginX = (x1 - x0) / 20;
        var marginY = (y1 - y0) / 20;
        var lumas = new List<int>();
        for (var y = y0 + marginY; y < y1 - marginY; y += 3)
        {
            for (var x = x0 + marginX; x < x1 - marginX; x += 3)
            {
                var i = (y * frame.Stride) + (x * 4);
                lumas.Add(((frame.Pixels[i + 2] * 3) + (frame.Pixels[i + 1] * 6) + frame.Pixels[i]) / 10);
            }
        }
        if (lumas.Count == 0) return (0, 0, 0);
        var median = lumas.Order().ElementAt(lumas.Count / 2);
        return (median,
            (double)lumas.Count(l => Math.Abs(l - median) <= 25) / lumas.Count,
            (double)lumas.Count(l => l < median - Math.Max(35, median * 2 / 5)) / lumas.Count);
    }

    /// <summary>
    /// Kutu bir arayüze benziyor mu: düz bir zemin (piksellerin en az %45'i ortancaya 25 birim yakın) ve üstünde yazı
    /// kadar koyu mürekkep (%0,5–45). Mavi balon pikselleri zemin hesabına katılmaz; ama kutunun %70'inden çoğu maviyse
    /// (balonlarla dolu sohbet) hepsi sayılır.
    /// </summary>
    public static bool LooksLikeUi(Frame frame, CropRegion box)
    {
        var x0 = (int)(box.Left * frame.Width);
        var x1 = (int)(box.Right * frame.Width);
        var y0 = (int)(box.Top * frame.Height);
        var y1 = (int)(box.Bottom * frame.Height);
        var marginX = (x1 - x0) / 20;
        var marginY = (y1 - y0) / 20;
        var lumas = new List<int>();
        var all = new List<int>();
        for (var y = y0 + marginY; y < y1 - marginY; y += 3)
        {
            for (var x = x0 + marginX; x < x1 - marginX; x += 3)
            {
                var i = (y * frame.Stride) + (x * 4);
                int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
                var luma = ((r * 3) + (g * 6) + b) / 10;
                all.Add(luma);
                if (b < 110 || b - r < 25 || b < g) lumas.Add(luma);
            }
        }
        if (lumas.Count * 10 < all.Count * 3) lumas = all;
        if (lumas.Count < 100) return false;
        var median = lumas.Order().ElementAt(lumas.Count / 2);
        var background = lumas.Count(l => Math.Abs(l - median) <= 25);
        var ink = lumas.Count(l => l < median - Math.Max(35, median * 2 / 5));
        return background * 100 >= lumas.Count * 45 && ink * 1000 >= lumas.Count * 5 && ink * 100 <= lumas.Count * 45;
    }

    /// <summary>Açık hücrelerin bağlı kümesi (hücre birimi); her satırın en sol ve en sağ hücresi tutulur.</summary>
    private sealed class Blob(int rows)
    {
        public int Left = int.MaxValue;
        public int Right = -1;
        public int Top = int.MaxValue;
        public int Bottom = -1;
        public int Count;

        /// <summary>Satır başına en sol hücre; boş satırda int.MaxValue.</summary>
        public readonly int[] RowMin = Fill(rows, int.MaxValue);

        /// <summary>Satır başına en sağ hücre; boş satırda -1.</summary>
        public readonly int[] RowMax = Fill(rows, -1);

        private static int[] Fill(int n, int v)
        {
            var values = new int[n];
            Array.Fill(values, v);
            return values;
        }

        /// <summary><paramref name="r"/> satırının <paramref name="c0"/>–<paramref name="c1"/> hücrelerini ekler.</summary>
        public void Add(int r, int c0, int c1)
        {
            Count += c1 - c0 + 1;
            Left = Math.Min(Left, c0);
            Right = Math.Max(Right, c1);
            Top = Math.Min(Top, r);
            Bottom = Math.Max(Bottom, r);
            RowMin[r] = Math.Min(RowMin[r], c0);
            RowMax[r] = Math.Max(RowMax[r], c1);
        }

        public void Add(int r, int c)
        {
            Count++;
            Left = Math.Min(Left, c);
            Right = Math.Max(Right, c);
            Top = Math.Min(Top, r);
            Bottom = Math.Max(Bottom, r);
            RowMin[r] = Math.Min(RowMin[r], c);
            RowMax[r] = Math.Max(RowMax[r], c);
        }

        public void Merge(Blob other)
        {
            Count += other.Count;
            Left = Math.Min(Left, other.Left);
            Right = Math.Max(Right, other.Right);
            Top = Math.Min(Top, other.Top);
            Bottom = Math.Max(Bottom, other.Bottom);
            for (var r = other.Top; r <= other.Bottom; r++)
            {
                if (other.RowMax[r] < 0) continue;
                RowMin[r] = Math.Min(RowMin[r], other.RowMin[r]);
                RowMax[r] = Math.Max(RowMax[r], other.RowMax[r]);
            }
        }
    }
}

/// <summary>
/// Telefonun eğikliği ve okumaya hazırlık. Oyuncu telefonu tutarken telefon hafifçe yatık durur; ekranın sol ve sağ
/// kenarı (açık ekranın koyu gövdeye geçtiği yer) yirmi satırda bulunur ve her iki kenara doğru uydurulur.
/// </summary>
public static class PhoneTilt
{
    /// <summary>Bunun altındaki açı (radyan) düz sayılır.</summary>
    public const double MinAngle = 0.03;

    /// <summary>
    /// Ekranın eğikliği, radyan (kenar doğrusunun eğiminin ters yönlü açısı). Kenarlardan biri bulunamazsa ötekinin eğimi; ikisi çok
    /// farklıysa (biri balona ya da gölgeye takılmıştır) daha düz olanı alınır. 0,25 radyandan büyük açı yanlış ölçüm sayılır.
    /// </summary>
    public static double Angle(Frame frame, CropRegion box)
    {
        var x0 = (int)(box.Left * frame.Width);
        var x1 = (int)(box.Right * frame.Width) - 1;
        var y0 = (int)(box.Top * frame.Height);
        var y1 = (int)(box.Bottom * frame.Height) - 1;
        if (x1 - x0 < 40 || y1 - y0 < 60) return 0;
        var level = Math.Max(100, PhoneScreen.MedianLuma(frame, box) - 45);
        var leftEdge = new List<(double Y, double X)>();
        var rightEdge = new List<(double Y, double X)>();
        // Kenar, kutunun her iki yanından en çok %30 içeride aranır; üst ve alt %15 (başlık, ipuçları) atlanır.
        var reach = (x1 - x0) * 0.3;
        for (var k = 0; k < 20; k++)
        {
            var y = y0 + (int)((y1 - y0) * (0.15 + (0.7 * k / 19)));
            for (var x = x0; x < x0 + reach; x++)
            {
                if (Light(frame, x, y, level) && Light(frame, x + 2, y, level))
                {
                    leftEdge.Add((y, x));
                    break;
                }
            }
            for (var x = x1; x > x1 - reach; x--)
            {
                if (Light(frame, x, y, level) && Light(frame, x - 2, y, level))
                {
                    rightEdge.Add((y, x));
                    break;
                }
            }
        }
        var leftSlope = Slope(leftEdge);
        var rightSlope = Slope(rightEdge);
        double slope;
        if (leftSlope is { } l && rightSlope is { } r) slope = Math.Abs(l - r) > 0.08 ? (Math.Abs(l) < Math.Abs(r) ? l : r) : (l + r) / 2;
        else if ((leftSlope ?? rightSlope) is { } one) slope = one;
        else return 0;
        var angle = -Math.Atan(slope);
        return Math.Abs(angle) > 0.25 ? 0 : angle;
    }

    /// <summary>Ekran rengi: en az <paramref name="level"/> parlak ve az doygun.</summary>
    private static bool Light(Frame frame, int x, int y, int level)
    {
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return false;
        var i = (y * frame.Stride) + (x * 4);
        int b = frame.Pixels[i], g = frame.Pixels[i + 1], r = frame.Pixels[i + 2];
        return ((r * 3) + (g * 6) + b) / 10 >= level && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 45;
    }

    /// <summary>
    /// Kenar noktalarına doğru (x = a + eğim·y). En az sekiz nokta gerekir; ilk uydurmadan sonra uzak noktalar (dörtte üç
    /// diliminin 1,5 katından ya da 4 pikselden uzak) atılıp yeniden uydurulur. Kalanlar ortalama 6 pikselden çok
    /// sapıyorsa kenar düz değildir: null.
    /// </summary>
    private static double? Slope(List<(double Y, double X)> points)
    {
        if (points.Count < 8) return null;
        var my = points.Average(p => p.Y);
        var mx = points.Average(p => p.X);
        var sxy = points.Sum(p => (p.Y - my) * (p.X - mx));
        var syy = points.Sum(p => (p.Y - my) * (p.Y - my));
        if (syy <= 0) return null;
        var s = sxy / syy;
        var residual = points.Select(p => Math.Abs(p.X - (mx + (s * (p.Y - my))))).Order().ToList();
        var kept = points.Where(p => Math.Abs(p.X - (mx + (s * (p.Y - my)))) <= Math.Max(4, residual[residual.Count * 3 / 4] * 1.5)).ToList();
        if (kept.Count < 8) return null;
        my = kept.Average(p => p.Y);
        mx = kept.Average(p => p.X);
        sxy = kept.Sum(p => (p.Y - my) * (p.X - mx));
        syy = kept.Sum(p => (p.Y - my) * (p.Y - my));
        if (syy <= 0) return null;
        s = sxy / syy;
        return kept.Average(p => Math.Abs(p.X - (mx + (s * (p.Y - my))))) > 6 ? null : s;
    }

    /// <summary>
    /// Gri ve kontrastı gerilmiş kopya: en koyu ve en açık %2 kırpılır, arası 0–255'e yayılır. Soluk ya da sarımsı
    /// ekranda yazı tanıma bu kopyayı daha iyi okuyabilir; iki okumadan iyisi seçilir.
    /// </summary>
    public static Frame Stretched(Frame image)
    {
        var count = image.Width * image.Height;
        var luma = new byte[count];
        var histogram = new int[256];
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var i = (y * image.Stride) + (x * 4);
                var value = (byte)(((image.Pixels[i + 2] * 3) + (image.Pixels[i + 1] * 6) + image.Pixels[i]) / 10);
                luma[(y * image.Width) + x] = value;
                histogram[value]++;
            }
        }
        int low = 0, high = 255, seen = 0;
        for (; low < 255; low++)
        {
            if ((seen += histogram[low]) >= count / 50) break;
        }
        seen = 0;
        while (high > 0 && (seen += histogram[high]) < count / 50) high--;
        var range = Math.Max(1, high - low);
        var pixels = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            var value = (byte)Math.Clamp((luma[i] - low) * 255 / range, 0, 255);
            pixels[i * 4] = pixels[(i * 4) + 1] = pixels[(i * 4) + 2] = value;
            pixels[(i * 4) + 3] = 255;
        }
        return new Frame(pixels, image.Width, image.Height, image.Width * 4);
    }
}
