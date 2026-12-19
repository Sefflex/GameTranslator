// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;

namespace GameTranslator.Core.Profiles;

/// <summary>GTA 6 ekranındaki yazılara özel kurallar: navigasyon yönergeleri, telefon kartları, ipucu kutusu.</summary>
public static class Gta6Text
{
    private static readonly Regex Directions = new(
        @"^\s*((make\s+a\s+)?u-?turn|(turn|keep|bear|exit)\s+(left|right)|(in\s+)?\d+([.,]\d+)?\s*(ft|mi|yd|km|m)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Navigasyonun sesli yönergesi ("Turn left", "In 500 ft keep right", "Make a U-turn"): yönerge kalıbıyla başlar ve
    /// yön, mesafe, "then" dışında en çok iki harf kalır.
    /// </summary>
    public static bool IsDirections(string line)
    {
        var match = Directions.Match(line);
        if (!match.Success) return false;
        var rest = Regex.Replace(line[match.Length..], @"(?i)\b(left|right|then|in|\d+([.,]\d+)?\s*(ft|mi|yd|km|m))\b", "", RegexOptions.CultureInvariant);
        return rest.Count(char.IsLetter) <= 2;
    }

    /// <summary>Mesaj kartında küçük harf içermeyen satır (saat, büyük harfli başlık, simge) konuşma değildir.</summary>
    public static bool IsMessageCardNoise(string line)
    {
        var letters = line.Where(char.IsLetter).ToList();
        return letters.Count == 0 || letters.All(c => !char.IsLower(c));
    }

    /// <summary>
    /// Satırın başında simgeden okunmuş tek küçük harf ya da iki karakterlik işaret varsa ("e Jason", "@ Lucia") atılır;
    /// ardından büyük harfle başlayan bir sözcük gelmelidir. "$" simge sayılmaz.
    /// </summary>
    public static string WithoutLeadingIcon(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2 || !char.IsUpper(words[1][0])) return line;
        var icon = words[0];
        if (!(icon.Length == 1 && char.IsLower(icon[0]) || icon.Length <= 2 && !icon.Any(char.IsLetterOrDigit) && icon != "$"))
            return line;
        return string.Join(' ', words[1..]);
    }

    /// <summary>
    /// Telefon arama kartı: en çok iki satır; ya kısa bir yazının yanında süre ("Lucia 0:42") ya da arama durumu
    /// ("Calling", "Call ended") taşır.
    /// </summary>
    public static bool IsCallCard(Reading reading)
    {
        if (reading.Lines.Count is > 2 or 0) return false;
        var text = string.Join(' ', reading.Lines.Select(line => line.Text));
        return Regex.IsMatch(text, @"(?<!\d)\d{1,2}:\d{2}(?!\d)") && text.Count(char.IsLetter) <= 24 ||
               Regex.IsMatch(text, @"\b(Calling|Incoming call|Call ended|Missed call)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// Mesajı gönderenin adı: 2–30 karakter, noktalamasız, bir ile dört sözcük; her sözcük büyük harfle başlar ("&amp;"
    /// olabilir) ve tamamı büyük harf değildir.
    /// </summary>
    public static bool IsSenderName(string paragraph)
    {
        var text = paragraph.Trim();
        if (text.Length is < 2 or > 30 || text.IndexOfAny(['.', ',', '!', '?', ':', ';', '…', '"', '$']) >= 0) return false;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is >= 1 and <= 4 && words.All(word => word == "&" || char.IsUpper(word[0])) && text.Any(char.IsLower);
    }

    /// <summary>
    /// Yardım kutusunun asıl metni: üç harften kısa satırlar atılır, satırlar aralarındaki boşluğa göre (ortanca satır
    /// yüksekliğinin 1,8 katı) bloklara ayrılır ve en çok sözcüklü blok alınır. Yeterince sözcük yoksa boş okuma döner.
    /// </summary>
    public static Reading TipBlock(Reading reading)
    {
        reading = JoinedRows(reading);
        var lines = reading.Lines.Where(line => line.Text.Count(char.IsLetter) >= 3).ToList();
        if (lines.Any(line => line.Box is null)) return Words(lines) >= 4 ? new Reading(lines) : new Reading([]);
        var heights = lines.Select(line => line.Box!.Value.Bottom - line.Box!.Value.Top).Order().ToList();
        if (heights.Count == 0) return new Reading([]);
        var height = heights[heights.Count / 2];
        var blocks = new List<List<TextLine>>();
        foreach (var line in lines.OrderBy(line => line.Box!.Value.Top))
        {
            var last = blocks.LastOrDefault();
            if (last != null && line.Box!.Value.Top - last.Max(l => l.Box!.Value.Bottom) <= height * 1.8)
            {
                last.Add(line);
                continue;
            }
            blocks.Add([line]);
        }
        var best = blocks.MaxBy(Words);
        if (best == null || Words(best) < 4 || !best.Any(line => Words([line]) >= 3)) return new Reading([]);
        return best.Count == reading.Lines.Count ? reading : new Reading(best);
    }

    /// <summary>
    /// Yazı tanımanın parçaladığı satırları birleştirir: dikey ortası aynı satır yüksekliği içinde kalan parçalar soldan
    /// sağa tek satır olur.
    /// </summary>
    internal static Reading JoinedRows(Reading reading)
    {
        if (reading.Lines.Count < 2 || reading.Lines.Any(line => line.Box is null)) return reading;
        var rows = new List<List<TextLine>>();
        foreach (var line in reading.Lines.OrderBy(line => line.Box!.Value.Top))
        {
            var box = line.Box!.Value;
            var middle = (box.Top + box.Bottom) / 2;
            var row = rows.FirstOrDefault(r => r[0].Box is { } first &&
                Math.Abs((first.Top + first.Bottom) / 2 - middle) < (first.Bottom - first.Top) / 2);
            if (row == null) rows.Add([line]);
            else row.Add(line);
        }
        if (rows.Count == reading.Lines.Count) return reading;
        return new Reading([.. rows.Select(row =>
        {
            var parts = row.OrderBy(line => line.Box!.Value.Left).ToList();
            var box = parts.Skip(1).Aggregate(parts[0].Box!.Value, (a, b) => a.Union(b.Box!.Value));
            return new TextLine(string.Join(' ', parts.Select(line => line.Text.Trim())), box);
        })]);
    }

    /// <summary>En az iki harfli sözcüklerin sayısı.</summary>
    private static int Words(IEnumerable<TextLine> lines) =>
        lines.Sum(line => line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(word => word.Count(char.IsLetter) >= 2));
}
