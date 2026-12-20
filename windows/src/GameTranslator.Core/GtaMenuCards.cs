// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>Menü kartındaki bir satır: yazısı, büyük harfle mi, solundaki simge ve sağa yaslı değeri (fiyat, sayı).</summary>
public sealed record MenuCardRow(string Text, bool Caps, PixelRect? Icon = null, string Value = "", PixelRect? ValueRect = null, Rgb? ValueColor = null);

/// <summary>Kartın altında duran düğme ipucu (büyük harfli eylem) ve yeri.</summary>
public sealed record MenuPrompt(string Text, PixelRect Rect);

/// <summary>
/// Okunmuş menü kartı: çerçeve, üstteki renkli çizgi ve kalınlığı, başlık resmi, başlığın üstündeki küçük satır
/// (<paramref name="Head"/>), büyük harfli başlık ve satırlar. <paramref name="Label"/>: tek satırlık etiket.
/// </summary>
public sealed record MenuCard(PixelRect Rect, Rgb? Border, int BorderHeight, PixelRect? Picture, string Head, string Title, IReadOnlyList<MenuCardRow> Rows, bool Label)
{
    /// <summary>Kartın zemin rengi; çeviri bu renkle boyanır.</summary>
    public Rgb Bg { get; init; } = new(30, 30, 40);

    public IReadOnlyList<MenuPrompt> Prompts { get; init; } = [];

    /// <summary>Kartın (ve altındaki ipuçlarının) bittiği satır.</summary>
    public int Below { get; init; } = Rect.Bottom;
}

/// <summary>
/// GTA 6 menü kartlarının okunması (<see cref="GtaMenuVision"/> kartın yerini bulduktan sonra): kart yazı bantlarına
/// bölünür, resim / simge / sağdaki değer ayrılır, kart siyah-üstü-beyaza çevrilip yazı tanımaya verilir ve satırlar
/// başlık, satır ve değer olarak toplanır.
/// </summary>
public static class GtaMenuCards
{
    /// <summary>Kartta yatay bir yazı bandı: üst-alt satırı ve içindeki sözcük kutuları.</summary>
    internal sealed record InkBand(int Top, int Bottom, List<PixelRect> Words)
    {
        public int Mid => (Top + Bottom) / 2;
    }

    /// <summary>Bir bandın parçaları: yazı sözcükleri, sağdaki değer, soldaki resim ya da simge ve okunan yazı.</summary>
    private sealed class Part(InkBand band, List<PixelRect> text)
    {
        public InkBand Band = band;
        public List<PixelRect> Text = text;
        public List<PixelRect> Value = [];
        public PixelRect? Picture;
        public PixelRect? Icon;
        /// <summary>Yazı simgeye yer bırakacak kadar içeriden başlıyor.</summary>
        public bool Indented;
        public string Read = "";
        public bool Caps;

        /// <summary>Sözcük yüksekliklerinin ortancası (başlık satırını ayırmak için).</summary>
        public int Cap => Text.Count == 0 ? 0 : Text.Select(w => w.H).Order().ElementAt(Text.Count / 2);
    }

    /// <summary>1920 genişliğindeki karede verilen piksel ölçüsünü bu kareye ölçekler.</summary>
    private static int Scale(Frame frame, double pixels1920) => (int)Math.Round(frame.Width * pixels1920 / 1920);

    /// <summary>
    /// Alandaki yazı bantlarını bulur: yazı pikseli olan satırlar birleşir (küçük boşluklar atlanır), her bant da
    /// sütun boşluklarından sözcüklere bölünür. Çok ince bantlar (çizgi, gürültü) atılır.
    /// </summary>
    internal static List<InkBand> Bands(Frame frame, int x0, int x1, int y0, int y1)
    {
        var w = Math.Max(0, x1 - x0);
        var h = Math.Max(0, y1 - y0);
        var ink = new bool[w * h];
        var perRow = new int[h];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (!GtaMenuVision.Ink(GtaPhoneVision.Px(frame, x0 + x, y0 + y))) continue;
                ink[y * w + x] = true;
                perRow[y]++;
            }
        }
        var rowGap = Math.Max(2, (int)Math.Round(frame.Height * 4 / 1080.0));
        var minHeight = Math.Max(4, (int)Math.Round(frame.Height * 8 / 1080.0));
        var wordGap = Math.Max(3, Scale(frame, 6.5));
        var result = new List<InkBand>();
        var start = -1;
        var last = -1;
        for (var y = 0; y < h; y++)
        {
            if (perRow[y] < 2) continue;
            if (start >= 0 && y - last > rowGap) Close();
            if (start < 0) start = y;
            last = y;
        }
        Close();
        return result;

        void Close()
        {
            if (start < 0) return;
            if (last - start + 1 >= minHeight)
            {
                var words = new List<PixelRect>();
                var from = -1;
                var to = -1;

                // Biten sözcüğün kutusunu ekler.
                void Word()
                {
                    if (from < 0) return;
                    var top = int.MaxValue;
                    var bottom = -1;
                    for (var y = start; y <= last; y++)
                    {
                        for (var x = from; x <= to; x++)
                        {
                            if (!ink[y * w + x]) continue;
                            top = Math.Min(top, y);
                            bottom = Math.Max(bottom, y);
                        }
                    }
                    words.Add(new PixelRect(x0 + from, y0 + top, to - from + 1, bottom - top + 1));
                    from = -1;
                }

                for (var x = 0; x < w; x++)
                {
                    var any = false;
                    for (var y = start; y <= last && !any; y++) any = ink[y * w + x];
                    if (!any) continue;
                    if (from >= 0 && x - to > wordGap) Word();
                    if (from < 0) from = x;
                    to = x;
                }
                Word();
                if (words.Count > 0) result.Add(new InkBand(y0 + start, y0 + last + 1, words));
            }
            start = -1;
        }
    }

    /// <summary>
    /// Kartı okur. Resim, simge ve değerler zemin rengiyle boyanıp kart tek seferde yazı tanımaya verilir; satırlar
    /// bantlara dağıtılır. Kartın başındaki büyük harfli ve iri satırlar başlıktır (üstlerindeki küçük büyük harfli
    /// satır başlık üstüdür); büyük harfsiz ve değersiz art arda satırlar tek paragrafa birleşir. Okunacak yazı
    /// yoksa <c>null</c>.
    /// </summary>
    internal static MenuCard? Read(Frame frame, GtaPhoneReader reader, MenuBox box)
    {
        var height = frame.Height;
        var textLeft = box.Rect.X + (int)Math.Round(frame.Width * GtaMenuVision.TextInset);
        var top = box.Rect.Y + (box.Line is null ? 3 : box.LineHeight + 2);
        var bottom = box.Rect.Bottom - 2;
        var right = box.Rect.Right - Math.Max(2, Scale(frame, 4));
        var parts = (from b in Bands(frame, textLeft - Math.Max(2, Scale(frame, 5)), right, top, bottom)
                     select Split(frame, b, textLeft, box)).ToList();
        if (parts.Count == 0) return null;

        var card = frame.Crop(box.Rect.X, box.Rect.Y, box.Rect.W, box.Rect.H);
        foreach (var part in parts)
        {
            if (part.Picture is { } picture) Paint(card, Grow(picture, 3).Move(-box.Rect.X, -box.Rect.Y), box.Bg);
            if (part.Indented && part.Text.Count > 0)
            {
                // Simge yazı tanımayı şaşırtmasın diye satırın solu silinir.
                var from = textLeft - Scale(frame, 6);
                Paint(card, new PixelRect(from, part.Band.Mid - Scale(frame, 20), part.Text[0].X - Scale(frame, 4) - from, Scale(frame, 40))
                    .Move(-box.Rect.X, -box.Rect.Y), box.Bg);
            }
            if (part.Value.Count > 0)
            {
                // Değer ayrıca okunur; kart okunurken değerden kartın sağ kenarına kadar zeminle boyanır.
                var value = Grow(Union(part.Value), 5);
                Paint(card, (value with { W = box.Rect.Right - value.X }).Move(-box.Rect.X, -box.Rect.Y),
                    GtaPhoneVision.Px(frame, value.X - 6, part.Band.Top - 5));
            }
        }
        BlackOnWhite(card, box.Bg);
        var lines = (from l in reader.ReadLines(card, new PixelRect(0, 0, card.Width, card.Height))
                     select l with { Rect = l.Rect.Move(box.Rect.X, box.Rect.Y) }).ToList();
        var slack = Math.Max(2, (int)Math.Round(height * 5 / 1080.0));
        foreach (var part in parts)
        {
            var own = (from l in lines
                       where l.Rect.MidY >= part.Band.Top - slack && l.Rect.MidY < part.Band.Bottom + slack
                       orderby l.Rect.X
                       select l).ToList();
            part.Read = Tidy(string.Join(' ', own.Select(l => l.Text)));
            // Kart bütün okunurken kaçan satır tek başına yeniden okunur.
            if (part.Read.Length == 0 && part.Text.Count > 0)
                part.Read = Tidy(ReadArea(frame, reader, Grow(Union(part.Text), Math.Max(6, Scale(frame, 10))), box.Bg));
            part.Caps = IsCaps(part.Read);
        }
        parts = parts.Where(p => p.Read.Length > 0 || p.Value.Count > 0).ToList();
        if (parts.Count == 0) return null;

        if (box.Label)
        {
            var text = string.Join(' ', from p in parts select p.Read into t where t.Length > 0 select t);
            if (text.Count(char.IsLetter) < 2) return null;
            return new MenuCard(box.Rect, null, 0, null, "", "", [new MenuCardRow(text, Caps: false)], Label: true) { Bg = box.Bg };
        }

        // Başlık harfleri 1080p'de 21,5 pikselden iridir.
        var titleHeight = height * 21.5 / 1080;
        var i = 0;
        var head = "";
        var title = "";
        PixelRect? titlePicture = null;
        if (parts.Count > 1 && parts[0] is { Caps: true, Value.Count: 0, Picture: null } over && over.Cap < titleHeight &&
            parts[1] is { Caps: true } next && next.Cap >= titleHeight)
        {
            head = over.Read;
            i = 1;
        }
        for (; i < parts.Count && parts[i] is { Caps: true, Value.Count: 0 } part && part.Cap >= titleHeight; i++)
        {
            title = (title + " " + part.Read).Trim();
            titlePicture ??= part.Picture;
        }
        var rows = new List<MenuCardRow>();
        Part? previous = null;
        for (; i < parts.Count; i++)
        {
            var part = parts[i];
            var plain = !part.Caps && part.Value.Count == 0 && part.Read.Length > 0;
            // Bir önceki düz satırın devamı (aynı girintide, simgesiz): paragrafa eklenir.
            var continues = plain && previous != null && rows.Count > 0 && rows[^1] is { Caps: false, ValueRect: null } && part.Icon is null &&
                            part.Indented == previous.Indented;
            if (continues)
            {
                rows[^1] = rows[^1] with { Text = rows[^1].Text + " " + part.Read };
            }
            else
            {
                var (value, valueRect, valueColor) = ReadValue(frame, reader, part, box.Bg);
                rows.Add(new MenuCardRow(part.Read, part.Caps, part.Icon, value, valueRect, valueColor));
            }
            previous = plain ? part : null;
        }
        if (title.Length == 0 && !rows.Any(r => r.Text.Count(char.IsLetter) >= 3)) return null;
        return new MenuCard(box.Rect, box.Line, box.LineHeight, titlePicture, head, title, rows, Label: false) { Bg = box.Bg };
    }

    /// <summary>Kartın altında ipucu olabilir mi: kart ekranın üst yarısında kalıyorsa.</summary>
    internal static bool HasPrompts(Frame frame, PixelRect card) =>
        (card.Y + card.Bottom) / 2.0 < frame.Height / 2.0 - frame.Height * 5 / 1080.0;

    /// <summary>
    /// Kartın hemen altındaki düğme ipuçlarını okur: zeminden bağımsız olsun diye yalnız koyu kenarlı beyaz yazı
    /// bırakılır (<see cref="WhiteOnAnything"/>); her satırdan baştaki ve sondaki büyük harfli olmayan parçalar atılır.
    /// </summary>
    internal static List<MenuPrompt> ReadPrompts(Frame frame, GtaPhoneReader reader, MenuBox box)
    {
        var height = frame.Height;
        var x = box.Rect.X + Scale(frame, 12);
        var area = new PixelRect(x, box.Rect.Bottom + (int)Math.Round(height * 8 / 1080.0), Scale(frame, 420), (int)Math.Round(height * 96 / 1080.0));
        var image = frame.Crop(area.X, area.Y, area.W, area.H);
        if (image.Height < height * 40 / 1080.0 || !WhiteOnAnything(image, height)) return [];
        var prompts = new List<MenuPrompt>();
        foreach (var line in GtaPhoneReader.VisualLines(reader.ReadLines(image, new PixelRect(0, 0, image.Width, image.Height))))
        {
            var words = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            while (words.Count > 0 && !Word(words[0])) words.RemoveAt(0);
            while (words.Count > 0 && !Word(words[^1])) words.RemoveAt(words.Count - 1);
            var text = Tidy(string.Join(' ', words));
            // İpucu yazısı 1080p'de 12–44 piksel boyunda ve kartın sol kenarına yakın başlar.
            if (text.Length < 3 || !IsCaps(text) || line.Rect.H < height * 12 / 1080.0 || line.Rect.H > height * 44 / 1080.0 ||
                line.Rect.X > Scale(frame, 70))
                continue;
            prompts.Add(new MenuPrompt(text, new PixelRect(x, area.Y + line.Rect.Y, Math.Max(line.Rect.Right, Scale(frame, 60)), line.Rect.H)));
        }
        return prompts;

        static bool Word(string t) => t.Count(char.IsLetter) >= 3 && IsCaps(t);
    }

    /// <summary>
    /// Resmi yerinde siyah-üstü-beyaza çevirir: en açık piksellere göre bir beyaz eşiği seçilir ve yalnız yakınında koyu
    /// piksel olan (yani koyu kenarlı) beyaz pikseller siyah yazı olarak kalır. Döner: yazı payı makul mü (%1–%30).
    /// </summary>
    private static bool WhiteOnAnything(Frame image, int frameHeight)
    {
        var width = image.Width;
        var height = image.Height;
        var histogram = new int[256];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                histogram[GtaPhoneVision.Px(image, x, y).Low]++;
        // Piksellerin en açık %0,4'ünün başladığı düzey.
        var level = 255;
        var seen = 0;
        while (level > 120 && (seen += histogram[level]) * 250 < width * height) level--;
        var white = Math.Max(140, level * 84 / 100);
        var reach = Math.Max(2, (int)Math.Round(frameHeight * 4 / 1080.0));
        var text = new bool[width * height];
        var count = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = GtaPhoneVision.Px(image, x, y);
                if (p.Low < white || p.High - p.Low > 45) continue;
                var outlined = false;
                for (var d = 1; d <= reach && !outlined; d++)
                    outlined = (x >= d && GtaPhoneVision.Px(image, x - d, y).High < 70) ||
                               (x + d < width && GtaPhoneVision.Px(image, x + d, y).High < 70) ||
                               (y >= d && GtaPhoneVision.Px(image, x, y - d).High < 70) ||
                               (y + d < height && GtaPhoneVision.Px(image, x, y + d).High < 70);
                text[y * width + x] = outlined;
                if (outlined) count++;
            }
        }
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var o = y * image.Stride + x * 4;
                image.Pixels[o] = image.Pixels[o + 1] = image.Pixels[o + 2] = (byte)(text[y * width + x] ? 0 : 255);
                image.Pixels[o + 3] = 255;
            }
        }
        return count * 100 > width * height && count * 100 < width * height * 30;
    }

    /// <summary>
    /// Bandı parçalarına ayırır: solda kare resim (yazı 1080p'de ~50–63 piksel içeriden başlıyorsa ve kare dolu ise),
    /// yoksa küçük simge (yazı ~36–62 piksel içeride), ve sağ kenara dayanan, aradaki en geniş boşluktan sonraki değer.
    /// </summary>
    private static Part Split(Frame frame, InkBand band, int textLeft, MenuBox box)
    {
        var words = band.Words.OrderBy(w => w.X).ToList();
        var part = new Part(band, words);
        var size = Scale(frame, 48);
        var afterPicture = words.Where(w => w.Right - textLeft > Scale(frame, 51)).ToList();
        if (afterPicture.Count > 0 && afterPicture[0].X - textLeft >= Scale(frame, 50) && afterPicture[0].X - textLeft <= Scale(frame, 63))
        {
            var mid = afterPicture[0].Y + afterPicture[0].H / 2;
            var square = new PixelRect(textLeft - Math.Max(1, Scale(frame, 1)), mid - size / 2, size, size);
            if (Filled(frame, square, box.Bg) >= 0.5)
            {
                part.Picture = square;
                part.Text = afterPicture;
            }
        }
        if (part.Picture is null)
        {
            var lead = words.TakeWhile(w => w.Right - textLeft <= Scale(frame, 33)).ToList();
            var rest = words.Skip(lead.Count).ToList();
            // Soldaki parça yazıya çok yakınsa simge değil yazının kendisidir (iri tek harf hariç).
            if (rest.Count > 0 && rest[0].X - textLeft >= Scale(frame, 36) && rest[0].X - textLeft <= Scale(frame, 62) &&
                (lead.Count == 0 || rest[0].X - lead[^1].Right >= Scale(frame, 13) ||
                 (lead.Count == 1 && lead[0].H >= frame.Height * 25.5 / 1080 && rest[0].X - lead[0].Right >= Scale(frame, 10))))
            {
                part.Indented = true;
                part.Text = rest;
                part.Icon = IconBox(frame, textLeft, rest[0], box);
            }
        }
        var widest = -1;
        for (var i = 1; i < part.Text.Count; i++)
        {
            if (widest < 0 || part.Text[i].X - part.Text[i - 1].Right > part.Text[widest].X - part.Text[widest - 1].Right) widest = i;
        }
        if (widest > 0 && part.Text[widest].X - part.Text[widest - 1].Right >= Scale(frame, 50) &&
            box.Rect.Right - part.Text[^1].Right <= Scale(frame, 64))
        {
            part.Value = part.Text[widest..];
            part.Text = part.Text[..widest];
        }
        return part;
    }

    /// <summary>Alanın (ikide bir örneklenmiş) zeminden belirgin farklı piksel payı.</summary>
    private static double Filled(Frame frame, PixelRect r, Rgb bg)
    {
        var total = 0;
        var hits = 0;
        for (var y = r.Y; y < r.Bottom; y += 2)
        {
            for (var x = r.X; x < r.Right; x += 2)
            {
                total++;
                if (Rgb.Distance(GtaPhoneVision.Px(frame, x, y), bg) >= 18) hits++;
            }
        }
        return total == 0 ? 0 : (double)hits / total;
    }

    /// <summary>Yazının solundaki simgenin kutusu: zeminden farklı piksellerin sınırı; çok küçükse <c>null</c>.</summary>
    private static PixelRect? IconBox(Frame frame, int textLeft, PixelRect text, MenuBox box)
    {
        var x0 = textLeft - Scale(frame, 3);
        var x1 = text.X - Scale(frame, 6);
        var mid = text.Y + Math.Min(text.H, Scale(frame, 20)) / 2;
        var reach = Scale(frame, 18);
        var left = int.MaxValue;
        var top = int.MaxValue;
        var right = -1;
        var bottom = -1;
        for (var y = Math.Max(box.Rect.Y, mid - reach); y <= Math.Min(box.Rect.Bottom - 1, mid + reach); y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (Rgb.Distance(GtaPhoneVision.Px(frame, x, y), box.Bg) < 24) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }
        if (right < 0 || right - left + 1 < Scale(frame, 8) || bottom - top + 1 < Scale(frame, 8)) return null;
        return Grow(new PixelRect(left, top, right - left + 1, bottom - top + 1), 1);
    }

    /// <summary>
    /// Satırın sağdaki değerini okur: satır bütün okunur ve değerin hizasından sonraki yazı alınır (bulunamazsa
    /// satırın kendi sözcükleri atlanır); olmazsa değer tek başına okunur. Rengi parlak piksellerin üst üçte birinden.
    /// </summary>
    private static (string Value, PixelRect? Rect, Rgb? Color) ReadValue(Frame frame, GtaPhoneReader reader, Part part, Rgb bg)
    {
        if (part.Value.Count == 0) return ("", null, null);
        var value = Union(part.Value);
        var text = "";
        if (part.Text.Count > 0)
        {
            var area = Grow(PixelRect.Union(Union(part.Text), value), Math.Max(6, Scale(frame, 10)));
            var from = value.X - area.X - Scale(frame, 24);
            var lines = ReadAreaLines(frame, reader, area, bg);
            var right = lines.Where(l => l.Rect.X >= from).ToList();
            text = right.Count > 0
                ? ValueText(string.Join(' ', right.Select(l => l.Text)))
                : ValueText(string.Join(' ', string.Join(' ', lines.Select(l => l.Text)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Skip(part.Read.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)));
        }
        if (text.Length == 0) text = ValueText(ReadArea(frame, reader, Grow(value, Math.Max(6, Scale(frame, 9))), bg));
        var bright = new List<Rgb>();
        for (var y = value.Y; y < value.Bottom; y++)
        {
            for (var x = value.X; x < value.Right; x++)
            {
                var p = GtaPhoneVision.Px(frame, x, y);
                if (p.High >= 110) bright.Add(p);
            }
        }
        return (text, value, bright.Count > 0
            ? GtaPhoneVision.Median(bright.OrderByDescending(p => p.High).Take(Math.Max(1, bright.Count / 3)).ToList())
            : null);
    }

    /// <summary>
    /// Okunan değerden yalnız değer sayılacak parçaları bırakır: rakam, ayraç ya da büyük harfli sözcük.
    /// Harfsiz sonuçta para birimi ya da ayraç yoksa boş döner.
    /// </summary>
    internal static string ValueText(string read)
    {
        static bool Dash(string t) => t is "/" or "-" or "–" or "—";

        var tokens = (from t in Tidy(read).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                      where t.Any(char.IsAsciiDigit) || Dash(t) || (t.Count(char.IsLetter) >= 3 && IsCaps(t))
                      select t).ToList();
        while (tokens.Count > 0 && Dash(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
        while (tokens.Count > 0 && Dash(tokens[0])) tokens.RemoveAt(0);
        var text = string.Join(' ', tokens);
        if (text.Count(char.IsLetter) < 3 && (!text.Any(char.IsAsciiDigit) || text.IndexOfAny(['$', '€', '£', '/', '%', '-', '–', '+', ':']) < 0)) return "";
        return text;
    }

    /// <summary>Alanı siyah-üstü-beyaza çevirip okur; satırlar soldan sağa.</summary>
    private static List<PhoneOcrLine> ReadAreaLines(Frame frame, GtaPhoneReader reader, PixelRect area, Rgb bg)
    {
        var image = frame.Crop(area.X, area.Y, area.W, area.H);
        BlackOnWhite(image, bg);
        return (from l in reader.ReadLines(image, new PixelRect(0, 0, image.Width, image.Height))
                orderby l.Rect.X
                select l).ToList();
    }

    private static string ReadArea(Frame frame, GtaPhoneReader reader, PixelRect area, Rgb bg) =>
        string.Join(' ', from l in ReadAreaLines(frame, reader, area, bg) select l.Text);

    /// <summary>
    /// Resmi yerinde koyu zeminli açık yazıdan beyaz zeminli siyah yazıya çevirir: parlaklık, zeminin biraz üstü ile
    /// en açık piksellerin düzeyi arasında yeniden ölçeklenir ve tersine çevrilir.
    /// </summary>
    private static void BlackOnWhite(Frame frame, Rgb bg)
    {
        var histogram = new int[256];
        for (var y = 0; y < frame.Height; y++)
            for (var x = 0; x < frame.Width; x++)
                histogram[GtaPhoneVision.Px(frame, x, y).High]++;
        // Piksellerin en açık %0,5'inin başladığı düzey.
        var level = 255;
        var seen = 0;
        var total = frame.Width * frame.Height;
        while (level > 140 && (seen += histogram[level]) * 200 < total) level--;
        var black = Math.Max(bg.High + 25, Math.Min(105, level / 2));
        var range = Math.Max(30, level - black);
        for (var y = 0; y < frame.Height; y++)
        {
            for (var x = 0; x < frame.Width; x++)
            {
                var o = y * frame.Stride + x * 4;
                var bright = Math.Max(frame.Pixels[o], Math.Max(frame.Pixels[o + 1], frame.Pixels[o + 2]));
                var shade = (byte)(255 - Math.Clamp((bright - black) * 255 / range, 0, 255));
                frame.Pixels[o] = frame.Pixels[o + 1] = frame.Pixels[o + 2] = shade;
                frame.Pixels[o + 3] = 255;
            }
        }
    }

    /// <summary>Harflerin en az %90'ı büyük (en az iki harf).</summary>
    internal static bool IsCaps(string text)
    {
        var letters = text.Count(char.IsLetter);
        return letters >= 2 && text.Count(char.IsUpper) * 10 >= letters * 9;
    }

    /// <summary>Baştaki ve sondaki harf ya da rakam içermeyen kırıntıları atar ("&amp;", "$" gibi anlamlılar kalır).</summary>
    private static string Tidy(string text)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (tokens.Count > 0 && Junk(tokens[0])) tokens.RemoveAt(0);
        while (tokens.Count > 0 && Junk(tokens[^1])) tokens.RemoveAt(tokens.Count - 1);
        return string.Join(' ', tokens);

        static bool Junk(string token) => !token.Any(char.IsLetterOrDigit) && token is not ("&" or "/" or "-" or "–" or "+" or "$");
    }

    private static PixelRect Grow(PixelRect r, int by) => new(r.X - by, r.Y - by, r.W + 2 * by, r.H + 2 * by);

    private static PixelRect Union(List<PixelRect> rects) => rects.Skip(1).Aggregate(rects[0], PixelRect.Union);

    /// <summary>Alanı (karenin içinde kalan kısmını) verilen renkle boyar.</summary>
    private static void Paint(Frame frame, PixelRect r, Rgb color)
    {
        for (var y = Math.Max(0, r.Y); y < Math.Min(frame.Height, r.Bottom); y++)
        {
            for (var x = Math.Max(0, r.X); x < Math.Min(frame.Width, r.Right); x++)
            {
                var o = y * frame.Stride + x * 4;
                frame.Pixels[o] = (byte)color.B;
                frame.Pixels[o + 1] = (byte)color.G;
                frame.Pixels[o + 2] = (byte)color.R;
            }
        }
    }
}
