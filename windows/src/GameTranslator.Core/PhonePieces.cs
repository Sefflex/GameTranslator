// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>Telefon ekranındaki bir parçanın türü.</summary>
public enum PhonePieceKind
{
    /// <summary>Üstteki başlık: kişi ya da grup adı, uygulama adı ("Messages").</summary>
    Title,

    /// <summary>Gelen mesaj balonu (sola yaslı).</summary>
    Incoming,

    /// <summary>Giden mesaj balonu (sağa yaslı, mavi).</summary>
    Outgoing,

    /// <summary>Ortalanmış kısa etiket: "New messages", "Today", "Typing..." gibi.</summary>
    Label,

    /// <summary>Mesaj listesinde bir sohbet satırı: kişi adı (<see cref="PhonePiece.Name"/>) ve son mesajın başı.</summary>
    ListRow,

    /// <summary>Konum kartı: yer adı, çevrilmez.</summary>
    Place,

    /// <summary>Liste bölüm başlığı ("Pinned", "Recent") ya da grup sohbetinde virgüllü üye listesi.</summary>
    Section,
}

/// <summary>
/// Telefon ekranının bir parçası; kutu ekrana göre oranlardır (<see cref="PhoneSession"/> gösterirken kareye taşır).
/// </summary>
/// <param name="Name">Liste satırında kişi adı, grup sohbetinde balonun üstündeki gönderen adı; yoksa null.</param>
public sealed record PhonePiece(PhonePieceKind Kind, string Text, TextBox Box, string? Name = null);

/// <summary>
/// Telefon ekranının okumasını parçalara ayırır. Satırlar yukarıdan aşağı sıralanır; en üstteki kısa satır başlık
/// olur, altındaki küçük harfli durum satırı ("online", "typing") ve "3 members" atlanır. Kalan satırlar sol kenarı ve
/// satır aralığı tutan gruplara (balon ya da liste satırı) toplanır. Ekran bir mesaj listesine benziyorsa (alt alta,
/// aynı sol kenara yaslı, adla başlayan iki satırlık gruplar) her grup bir liste satırıdır; değilse sohbettir ve her grup
/// bir balondur. Balonun gelen mi giden mi olduğu, ekranın sol ve sağ yazı zarfına (eğik telefonda eğik doğru) olan
/// uzaklığından anlaşılır.
/// </summary>
public static class PhonePieces
{
    /// <summary>Mesaj listesi bölüm başlıkları (küçük harf, sondaki nokta atılmış).</summary>
    private static readonly string[] ListHeaders = ["messages", "suggested", "contacts", "pinned", "recent"];

    /// <summary>Sohbet içindeki ortalanmış etiketler; tek satır ve ekranın ortasına yakınsa etiket sayılır.</summary>
    private static readonly string[] Labels = ["new message", "new messages", "suggested", "today", "yesterday", "messages encrypted", "typing", "typing..."];

    /// <summary>Ekran kırpıntısının okumasını parçalara ayırır (kutular kırpıntıya göre oranlardır).</summary>
    public static IReadOnlyList<PhonePiece> Split(Reading reading)
    {
        // Ekranın en üst ve en alt kenarına yapışık satırlar (saat, pil, yarım kalmış satır) ve tek harflik kırıntılar atılır.
        var lines = reading.Lines.Select(WithoutIcon)
            .Where(line => line.Box is { } box && box.Top > 0.008 && box.Bottom < 0.992 && line.Text.Count(char.IsLetterOrDigit) >= 2)
            .OrderBy(line => line.Box!.Value.Top)
            .ToList();
        if (lines.Count == 0) return [];
        var heights = lines.Select(line => line.Box!.Value.Bottom - line.Box!.Value.Top).Order().ToList();
        var lineHeight = heights[heights.Count / 2];
        // Tipik satırın 2,2 katından yüksek kutular (resim, duvar kağıdı okuması) atılır; başlık kalır.
        if (lines.Count >= 3) lines = lines.Where((line, i) => i == 0 || line.Box!.Value.Bottom - line.Box!.Value.Top <= lineHeight * 2.2).ToList();

        var pieces = new List<PhonePiece>();
        var start = 0;
        // Başlık: ekranın üst %12'sinde, en çok sekiz sözcük, cümle noktalaması yok.
        if (lines[0].Box is { } first && first.Top < 0.12 && Words(lines[0].Text) <= 8 && lines[0].Text.IndexOfAny(['.', '!', '?']) < 0)
        {
            pieces.Add(new PhonePiece(PhonePieceKind.Title, lines[0].Text.Trim(), first));
            start = 1;
        }
        // Grup sohbetinde başlığın altındaki "3 members".
        if (start == 1 && start < lines.Count && lines[start].Box!.Value.Top < 0.16 && IsMemberCount(lines[start].Text)) start++;
        // Başlığın altındaki küçük harfli durum satırı ("online", "typing…"): üst %22'de en çok üç sözcükse ya da üst
        // %14'te ve altındaki satırdan ayrık duruyorsa atlanır. Başlık yoksa yalnız üst %14'te.
        if (start < lines.Count && lines[start].Text.TrimStart() is { Length: > 0 } status && char.IsLower(status[0]) &&
            (start == 0
                ? lines[start].Box!.Value.Top < 0.14
                : (lines[start].Box!.Value.Top < 0.22 && Words(status) <= 3) ||
                  (lines[start].Box!.Value.Top < 0.14 && (start + 1 >= lines.Count || !(lines[start + 1].Box!.Value.Top - lines[start].Box!.Value.Bottom <= lineHeight * 0.9)))))
            start++;

        var groups = Group(lines.Skip(start), lineHeight);
        var isList = !lines.Take(3).Any(line => IsMemberCount(line.Text)) && !HasOutgoing(groups) && IsList(groups, pieces.FirstOrDefault()?.Text);
        // Listede, sola kaymış "başlık" aslında ilk satırın kişi adıdır (liste başlıksız açılmış): başlık geri alınır.
        if (isList && start == 1 && pieces.Count > 0 && pieces[0].Kind == PhonePieceKind.Title && lines[0].Box!.Value.Left > 0.15 &&
            !ListHeaders.Contains(pieces[0].Text.Trim().TrimEnd('.').ToLowerInvariant()))
        {
            pieces.Clear();
            groups = Group(lines, lineHeight);
        }
        var boxes = groups.Select(Union).ToList();
        var leftEdge = Envelope(boxes.Select(b => ((b.Top + b.Bottom) / 2, b.Left)).ToList(), lower: true);
        var rightEdge = Envelope(boxes.Select(b => ((b.Top + b.Bottom) / 2, b.Right)).ToList(), lower: false);
        foreach (var group in groups)
        {
            var box = Union(group);
            var middle = (box.Top + box.Bottom) / 2;
            pieces.Add(isList ? ListRow(group) : Piece(group, leftEdge(middle), rightEdge(middle)));
        }
        return pieces;
    }

    /// <summary>
    /// Grupların sol (<paramref name="lower"/>) ya da sağ kenarlarının zarfı: yüksekliğe göre kenar konumu. Eğik telefonda
    /// kenar bir doğrudur; kenar noktalarına doğru uydurulur (eğim ±0,15 ile sınırlı), doğrudan içeri kalan noktalar
    /// (karşı taraftaki balonlar) atılıp üç kez yinelenir, sonra doğru en dıştaki noktaya kaydırılır. Üçten az grupta
    /// düz kenar.
    /// </summary>
    private static Func<double, double> Envelope(List<(double Y, double X)> points, bool lower)
    {
        if (points.Count == 0) return _ => lower ? 0.05 : 0.95;
        var flat = lower ? points.Min(p => p.X) : points.Max(p => p.X);
        if (points.Count < 3) return _ => flat;
        var fit = points;
        var a = flat;
        var slope = 0.0;
        for (var round = 0; round < 3; round++)
        {
            if (fit.Count < 2) break;
            var my = fit.Average(p => p.Y);
            var mx = fit.Average(p => p.X);
            var syy = fit.Sum(p => (p.Y - my) * (p.Y - my));
            slope = syy <= 1e-6 ? 0 : Math.Clamp(fit.Sum(p => (p.Y - my) * (p.X - mx)) / syy, -0.15, 0.15);
            a = mx - (slope * my);
            var (ca, cs) = (a, slope);
            var edge = points.Where(p => lower ? p.X <= ca + (cs * p.Y) + 0.02 : p.X >= ca + (cs * p.Y) - 0.02).ToList();
            if (edge.Count < 2) break;
            fit = edge;
        }
        var offset = lower ? points.Min(p => p.X - (a + (slope * p.Y))) : points.Max(p => p.X - (a + (slope * p.Y)));
        var (fa, fs) = (a + offset, slope);
        return y => fa + (fs * y);
    }

    /// <summary>
    /// Satırları balonlara/liste satırlarına toplar: önceki satıra satır yüksekliğinin 0,9 katından yakın ve sol kenarı
    /// tutan (0,06'dan az kayan) satır aynı gruba girer. Gönderen adının altındaki ilk satır biraz sola taşabilir; iki
    /// satırı geçmiş grupta bir önceki satırın kenarı yeter.
    /// </summary>
    private static List<List<TextLine>> Group(IEnumerable<TextLine> lines, double lineHeight)
    {
        var groups = new List<List<TextLine>>();
        foreach (var line in lines)
        {
            var box = line.Box!.Value;
            if (groups.Count > 0)
            {
                var group = groups[^1];
                var previous = group[^1].Box!.Value;
                var shift = box.Left - group[0].Box!.Value.Left;
                var underSender = group.Count == 1 && IsSenderText(group[0].Text) && shift > -0.14 && shift <= 0.02;
                var sameEdge = group.Count >= 2 && Math.Abs(box.Left - previous.Left) < 0.06;
                if (box.Top - previous.Bottom <= lineHeight * 0.9 && (Math.Abs(shift) < 0.06 || underSender || sameEdge))
                {
                    group.Add(line);
                    continue;
                }
            }
            groups.Add([line]);
        }
        return groups;
    }

    /// <summary>
    /// Ekran mesaj listesi mi: başlık "Messages" ya da bir bölüm başlığı ve en az iki çok satırlı grup var; yoksa en az üç
    /// çok satırlı grubun üçte ikisi adla başlıyor, başlangıçları (eğik telefonda eğik) tek bir sol kenarda hizalı ve bu
    /// kenar ekranın sol %12'sinden içeride.
    /// </summary>
    private static bool IsList(List<List<TextLine>> groups, string? title)
    {
        if (title is not null && title.Trim().TrimEnd('.').Equals("Messages", StringComparison.OrdinalIgnoreCase)) return true;
        var rows = groups.Where(group => group.Count >= 2).ToList();
        if (groups.Any(group => group.Count == 1 && ListHeaders.Contains(group[0].Text.Trim().TrimEnd('.').ToLowerInvariant())) && rows.Count >= 2) return true;
        if (rows.Count < 3) return false;
        if (rows.Count(group => NameLike(group[0].Text)) * 3 < rows.Count * 2) return false;
        var starts = rows.Select(group => (Y: group[0].Box!.Value.Top, X: group[0].Box!.Value.Left)).ToList();
        var my = starts.Average(p => p.Y);
        var mx = starts.Average(p => p.X);
        var syy = starts.Sum(p => (p.Y - my) * (p.Y - my));
        var slope = syy <= 1e-9 ? 0 : Math.Clamp(starts.Sum(p => (p.Y - my) * (p.X - mx)) / syy, -0.25, 0.25);
        var aligned = starts.Count(p => Math.Abs(p.X - (mx + (slope * (p.Y - my)))) < 0.04);
        return mx > 0.12 && aligned * 3 >= rows.Count * 2;
    }

    /// <summary>Ad gibi: bir-dört sözcük, cümle noktalaması yok, her sözcük (baştaki parantez/tırnak atlanınca) büyük harfle başlar.</summary>
    private static bool NameLike(string value)
    {
        var text = value.Trim();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 1 and <= 4 && text.IndexOfAny(['.', '!', '?', '…']) < 0 &&
               words.All(w => w == "&" || char.IsUpper(w.TrimStart('(', '"', '\'').Substring(0, Math.Min(1, w.TrimStart('(', '"', '\'').Length)).FirstOrDefault()));
    }

    private static TextBox Union(List<TextLine> lines) => lines.Skip(1).Aggregate(lines[0].Box!.Value, (a, b) => a.Union(b.Box!.Value));

    /// <summary>
    /// Liste satırı: ilk satır kişi adı, kalanı son mesajın başı. Tek satırlık grup bir bölüm başlığı, yalnız ad ya da
    /// (cümleye benziyorsa) adı okunmamış bir mesaj başıdır.
    /// </summary>
    private static PhonePiece ListRow(List<TextLine> lines)
    {
        var box = Union(lines);
        if (lines.Count == 1)
        {
            var text = lines[0].Text.Trim();
            if (Words(text) > 3 || text.IndexOfAny(['.', '!', '?', ',']) >= 0 || (text.Length > 0 && char.IsLower(text[0])))
                return new PhonePiece(PhonePieceKind.ListRow, text, box, "");
            if (ListHeaders.Contains(text.TrimEnd('.').ToLowerInvariant())) return new PhonePiece(PhonePieceKind.Section, text, box);
            return new PhonePiece(PhonePieceKind.ListRow, "", box, WithoutTrailingIcon(text));
        }
        return new PhonePiece(PhonePieceKind.ListRow, string.Join(' ', lines.Skip(1).Select(line => line.Text.Trim())), box, WithoutTrailingIcon(lines[0].Text.Trim()));
    }

    /// <summary>
    /// Sohbet parçası. Ortadaki tek satırlık bilinen yazı etikettir; virgüllü ad listesi bölüm; büyük harfli kısa ad
    /// konum kartıdır. Balonun sol zarftan uzaklığı 0,08'den çok ve sağ zarfa uzaklığı bunun %60'ından azsa giden mesaj,
    /// değilse gelen mesajdır. Gelen balonun ilk satırı gönderen adıysa (grup sohbeti) ad ayrı tutulur.
    /// </summary>
    private static PhonePiece Piece(List<TextLine> lines, double edgeLeft = 0.05, double edgeRight = 0.95)
    {
        var box = Union(lines);
        var text = string.Join(' ', lines.Select(line => line.Text.Trim()));
        var middle = (box.Left + box.Right) / 2;
        if (lines.Count == 1 && Labels.Contains(text.Trim().TrimEnd('.', ':').ToLowerInvariant()) && Math.Abs(middle - 0.5) < 0.15)
            return new PhonePiece(PhonePieceKind.Label, text, box);
        if (lines.Count == 1 && IsNameList(text)) return new PhonePiece(PhonePieceKind.Section, text.Trim(), box);
        if (IsPlace(text)) return new PhonePiece(PhonePieceKind.Place, text, box);
        var left = box.Left - edgeLeft;
        var right = edgeRight - box.Right;
        var kind = left > 0.08 && right < left * 0.6 ? PhonePieceKind.Outgoing : PhonePieceKind.Incoming;
        if (kind == PhonePieceKind.Incoming && lines.Count >= 2 && IsSender(lines[0], lines[1]))
            return new PhonePiece(kind, string.Join(' ', lines.Skip(1).Select(line => line.Text.Trim())), box, lines[0].Text.Trim());
        return new PhonePiece(kind, text, box);
    }

    /// <summary>Balonun ilk satırı gönderen adı mı: ada benzer ve altındaki satırdan (en az 12 karakter sayılarak) uzun değil.</summary>
    private static bool IsSender(TextLine name, TextLine next) =>
        IsSenderText(name.Text) && name.Text.Trim().Length <= Math.Max(next.Text.Trim().Length, 12);

    /// <summary>Gönderen adı gibi: bir-üç sözcük, noktalama yok, her sözcük büyük harfle başlar ve yalnız harftir.</summary>
    private static bool IsSenderText(string value)
    {
        var text = value.Trim();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 1 and <= 3 && text.IndexOfAny(['.', ',', '!', '?', ':', '…']) < 0 && words.All(w => char.IsUpper(w[0]) && w.All(char.IsLetter));
    }

    /// <summary>Grup sohbeti başlığının altındaki üye sayısı ("3 members").</summary>
    private static bool IsMemberCount(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text.Trim(), @"^(\d+\s+)?members?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Sohbette giden balon var mı: sağ kenara yaslı (en sağdan 0,06 içinde), en soldan 0,25'ten çok içeride ve ekranı
    /// boydan boya kaplamayan bir grup. Listede böyle satır olmaz.
    /// </summary>
    private static bool HasOutgoing(List<List<TextLine>> groups)
    {
        if (groups.Count < 2) return false;
        var boxes = groups.Select(Union).ToList();
        var minLeft = boxes.Min(b => b.Left);
        var maxRight = boxes.Max(b => b.Right);
        return boxes.Any(b => b.Left - minLeft > 0.25 && maxRight - b.Right < 0.06 && b.Right - b.Left < 0.6);
    }

    /// <summary>
    /// Satırın başındaki simge okumasını atar ("o Lucia", "@ Pelican Bay"): baştaki en çok üç karakterlik parça tek küçük
    /// harf ya da simgeye benzeyen harf (0, C, G, O, Q) ise ve arkası büyük harfle başlıyorsa, ya da parçada harf az
    /// olup arkasında en az üç harf varsa. Kutunun solu atılan karakter oranında kırpılır.
    /// </summary>
    internal static TextLine WithoutIcon(TextLine line)
    {
        var text = line.Text.TrimStart();
        var space = text.IndexOf(' ');
        if (space is >= 1 and <= 3 && line.Box is { } box)
        {
            var icon = text[..space];
            var rest = text[(space + 1)..].TrimStart();
            var glyph = icon.Length == 1 && (char.IsLower(icon[0]) || icon[0] is '0' or 'C' or 'G' or 'O' or 'Q');
            if ((!glyph || rest.Length <= 0 || !char.IsUpper(rest[0]) || (!char.IsLower(icon[0]) && rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3)) &&
                (icon.Count(char.IsLetter) > 1 || icon.All(char.IsLetter) || rest.Count(char.IsLetter) < 3))
                return line;
            var cut = (box.Right - box.Left) * (text.Length - rest.Length) / Math.Max(1, text.Length);
            return new TextLine(rest, new TextBox(box.Left + cut, box.Top, box.Right, box.Bottom));
        }
        return line;
    }

    /// <summary>
    /// Virgüllü ad listesi ("Lucia, Jason, Cal Hampton"): grup sohbetinde üyeler. Her parça bir-iki büyük harfli sözcük;
    /// son parçada büyük harfli
    /// sözcüklerden sonra gelen yazı kesilir.
    /// </summary>
    public static bool IsNameList(string value)
    {
        var parts = value.Trim().Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;
        for (var i = 0; i < parts.Length; i++)
        {
            var words = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (i == parts.Length - 1) words = words.TakeWhile(w => w.Length > 0 && char.IsUpper(w[0]) && w.Count(char.IsLetter) >= 2).ToList();
            if (words.Count is < 1 or > 2 || !words.All(w => char.IsUpper(w[0]) && w.All(c => char.IsLetter(c) || c is '\'' or '-' or '.'))) return false;
        }
        return true;
    }

    /// <summary>Addan sonraki tek karakterlik simge okumasını atar; rakamsa (sayaç olabilir) kalır.</summary>
    internal static string WithoutTrailingIcon(string name)
    {
        var space = name.LastIndexOf(' ');
        if (space > 0 && name.Length - space - 1 == 1 && !char.IsDigit(name[^1])) return name[..space].TrimEnd();
        return name;
    }

    /// <summary>Konum kartı gibi: iki-dört sözcük, noktalama yok, her sözcük büyük harfle başlar ("Pelican Bay Marina").</summary>
    internal static bool IsPlace(string text)
    {
        var words = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 2 and <= 4 && text.IndexOfAny(['.', ',', '!', '?', ':', '…']) < 0 && words.All(w => char.IsUpper(w[0]) || w == "&");
    }

    private static int Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}
