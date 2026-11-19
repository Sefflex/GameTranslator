// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;

namespace GameTranslator.Core;

/// <summary>Yazı tanımanın verdiği bir sözcük ve karedeki yeri (0–1, üstten).</summary>
public sealed record OcrWord(string Text, TextBox Box);

/// <summary>
/// Oyunlar düğmeyi yazının ortasına küçük bir resim olarak koyar ("Hold ⓧ to lock on"). Yazı tanıma o resmi ya hiç
/// okumaz (sözcükler arasında simge genişliğinde boşluk kalır) ya da "•", "(x)", "L", "O" gibi tek bir karakter sanır.
/// İkisinde de o parça görüntüden tanınıp (<see cref="ButtonIcons"/>) doğru düğmeyle değiştirilir ("Hold □ to lock on").
/// Nino Game Translator'ın (AGPL-3.0) VisionReader.withIcons / withEdgeIcons kurallarının uyarlamasıdır.
/// </summary>
public static partial class IconWords
{
    private static readonly HashSet<string> Verbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "press", "hold", "tap", "push", "use", "release", "mash",
    };

    /// <summary>
    /// Satırın sözcüklerinden simgeli metni kurar. <paramref name="classify"/> karedeki bir yerdeki simgeyi tanır
    /// (tanınamazsa null). <paramref name="width"/> / <paramref name="height"/>: karenin piksel boyutu (boşluk satır
    /// yüksekliğiyle piksel cinsinden karşılaştırılır). Değişiklik yoksa <paramref name="text"/> aynen döner.
    /// </summary>
    public static string WithIcons(string text, IReadOnlyList<OcrWord> words, double width, double height, Func<TextBox, string?> classify)
    {
        if (words.Count == 0 || (words.Count == 1 && !MayBeIcon(words[0].Text))) return text;
        var top = words.Min(word => word.Box.Top);
        var bottom = words.Max(word => word.Box.Bottom);
        var lineHeight = (bottom - top) * height;
        // Büyük harfli eylem satırı ("SET DESTINATION e"): son sözcük dışında her şey büyük harf; sondaki tek harf (küçük
        // de olsa) simgenin yanlış okunmuş hâlidir (GTA 6'nın tuş çubuğunda ✕ "e" okunuyor).
        // Tek harfli parçalar (yanlış okunmuş simgeler: "OFFER RIDE e LUCIA") büyük harf denetimine katılmaz.
        var head = string.Join(' ', words.Take(Math.Max(1, words.Count - 1)).Select(word => word.Text).Where(word => word.Length > 1));
        var shouting = head.Any(char.IsLetter) && head == head.ToUpperInvariant();
        var output = new List<string>();
        var changed = false;
        for (var i = 0; i < words.Count; i++)
        {
            var item = words[i];
            if (i > 0)
            {
                var left = words[i - 1].Box;
                var gap = (item.Box.Left - left.Right) * width;
                if (gap > lineHeight * 0.9 && ButtonContext(output.LastOrDefault(), item.Text, shouting) &&
                    classify(new TextBox(left.Right, top, item.Box.Left, bottom)) is { } found)
                {
                    // Boşlukta simge bulunamazsa hiçbir şey eklenmez.
                    output.Add(found);
                    changed = true;
                }
            }
            // Büyük harfli eylem satırının sonundaki tek harf ("MOUNT HORSE A") simgedir (△ "A" okunuyor).
            var trailingLetter = i == words.Count - 1 && i > 0 && shouting &&
                                 (item.Text.Length == 1 || item.Text is "11" or "12" or "13" or "21" or "22" or "23");
            // "Hold A to …": fiilden sonraki tek büyük harf de simge olabilir.
            var afterVerb = i > 0 && item.Text.Length == 1 && item.Text == item.Text.ToUpperInvariant() && Verbs.Contains(words[i - 1].Text);
            // Büyük harfli satırın içindeki tek küçük harf de simgedir ("OFFER RIDE △ e LUCIA": ✕ "e" okunuyor).
            var others = string.Join(' ', words.Where((_, k) => k != i).Select(word => word.Text));
            var lowerInCaps = item.Text.Length == 1 && char.IsLower(item.Text[0]) && others.Any(char.IsLetter) && others == others.ToUpperInvariant();
            var suspicious = MayBeIcon(item.Text) || trailingLetter || afterVerb || lowerInCaps;
            var context = suspicious && ButtonContext(output.LastOrDefault(), i + 1 < words.Count ? words[i + 1].Text : null, shouting);
            if (context && classify(new TextBox(item.Box.Left, top, item.Box.Right, bottom)) is { } icon)
            {
                output.Add(icon);
                changed = true;
            }
            else if (suspicious && item.Text is not ("+" or "/" or "&") &&
                     (!item.Text.Any(char.IsLetterOrDigit) ||
                      // Cümlenin ortasında tek başına duran büyük harf ("Talk to O Brian"): tuşun yeri değilse bozuk okumadır.
                      (!context && !shouting && item.Text.Length == 1 && char.IsUpper(item.Text[0]) && item.Text is not ("A" or "I"))))
            {
                // Tanınmayan resim ("*", "•", "+"): düğme değildir, atılır.
                changed = true;
            }
            else
            {
                output.Add(item.Text);
            }
        }
        return changed ? NormalizedIcons(string.Join(' ', output)) : text;
    }

    /// <summary>
    /// Tuş bu yerde olabilir mi: fiilden sonra ("Press □", "Hold L2"), "or / and / +" ile ("□ or ○"), "to"dan önce
    /// ("□ to aim") ya da büyük harfli tuş çubuğunda ("SELECT ✕"). Sıradan cümlede adın ardındaki simge haritadaki
    /// işarettir ("your personal vehicle ◆ for easy access"; GTA 6'nın ipucu kutusu) ve satıra eklenmez.
    /// </summary>
    private static bool ButtonContext(string? previous, string? next, bool shouting)
    {
        if (shouting) return true;
        static string Word(string? text) => (text ?? "").Trim('.', ',', '!', '?', ':', ';', '(', ')').ToLowerInvariant();
        var before = Word(previous);
        var after = Word(next);
        // Yanındaki simge yalnız gerçek simgeyse sayılır: yazı tanımanın okuduğu "O" / "X" sayılsaydı bozuk parçalar
        // birbirini onaylıyordu ("Talk to □ ○ Brian": renkli adın önündeki iki bozuk parça).
        static bool Glyph(string? token) => token is not null && ButtonPrompts.IsIcon(token) && token.Trim('(', ')', '[', ']') is not ("O" or "X");
        return previous is null || Verbs.Contains(before) || before is "or" or "and" or "+" or "/" || Glyph(previous) ||
               // "or / and" sonrası tek başına yetmez: "your stash ◆ or by depositing" harita işaretidir.
               // Sıradan cümlenin sonu tek başına yetmez ("Follow ◆": renkli adın bozuk okuması); tuş çubuğunu "shouting" kapsar.
               after is "to" or "+" or "/" || Glyph(next);
    }

    /// <summary>
    /// Satırın hemen solunda ve sağında simge genişliğinde bir alan görüntüden tanınır; simge varsa satıra eklenir
    /// (görev ve ipucu satırlarında düğme çoğu zaman satırın başındadır: "□ Pick up").
    /// </summary>
    public static string WithEdgeIcons(string text, TextBox line, double width, double height, Func<TextBox, string?> classifyStrict)
    {
        var lineHeight = (line.Bottom - line.Top) * height;
        if (lineHeight <= 4 || text.Length == 0) return text;
        var span = lineHeight * 1.8 / width;
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = text;
        if (tokens.Length > 0 && !ButtonPrompts.IsIcon(tokens[0]) && line.Left - span > 0 &&
            classifyStrict(new TextBox(line.Left - span, line.Top, line.Left - span * 0.1, line.Bottom)) is { } before)
            result = before + " " + result;
        // Sağ kenarda tuş yalnız büyük harfli tuş çubuğunda ("SELECT ✕") ya da fiilden sonra ("Press ✕") aranır: sıradan
        // cümlenin ardındaki renkli ad (GTA 6: "Find" + pembe "Donnie", ad okunmamış) pembe □ sanılıyordu.
        var letters = string.Concat(tokens.Where(token => token.Length > 1));
        var bar = letters.Any(char.IsLetter) && letters == letters.ToUpperInvariant();
        if (tokens.Length > 0 && !ButtonPrompts.IsIcon(tokens[^1]) && line.Right + span < 1 &&
            (bar || Verbs.Contains(tokens[^1].Trim('.', ',', ':'))) &&
            classifyStrict(new TextBox(line.Right + span * 0.1, line.Top, line.Right + span, line.Bottom)) is { } after)
            result = result + " " + after;
        return result == text ? text : NormalizedIcons(result);
    }

    /// <summary>
    /// Simgenin yanlış okunmuş hali olabilecek parça: harfsiz kısa parça ("•", "(x)", "&amp;") ya da tek büyük harf
    /// ("I" ve "A" gerçek sözcük olabildiği için hariç).
    /// </summary>
    public static bool MayBeIcon(string word)
    {
        // Yazıdaki bağlaç ve noktalama işaretleri simge değildir ("Chuck's Tackle & Shot": "&" ✕ sanılıyordu).
        if (word is "&" or "+" or "/" or "-" or "–" or "—" or "|") return false;
        var core = word.Trim('(', ')', '[', ']', '{', '}', '.', ',');
        // L1/R2 simgesinin yanlış okunmuş hali: "LD", "(C1", "Ll", "RZ".
        if (MisreadShoulder().IsMatch(word)) return true;
        if (word.Length <= 3 && word.StartsWith('(') && word.EndsWith(')')) return true;
        if (core.Length == 0) return word.Length <= 3;
        if (core.Length <= 2 && !core.Any(char.IsLetterOrDigit)) return true;
        if (core.Length == 1 && char.IsUpper(core[0]) && core[0] is not ('I' or 'A')) return true;
        return ButtonPrompts.IsIcon(core) && core.Length <= 2 && core is not ("L1" or "L2" or "L3" or "R1" or "R2" or "R3");
    }

    /// <summary>
    /// Düğme adlarının yanlış okunmuş hallerini düzeltir ("(l2)" → "L2", "(C1" → "L1") ve yan yana yinelenen simgeyi
    /// teke indirir ("Hold ✕ ✕ to …": simge hem yazı içinden hem kenardan bulunabiliyor).
    /// </summary>
    public static string NormalizedIcons(string line)
    {
        var s = line;
        s = Regex.Replace(s, @"(?<![\w])[\(\[]?[1lI|]([123])[\)\]](?=\s|$)", "L$1");
        s = Regex.Replace(s, @"(?<![\w])[\(\[][1lI|]([123])(?=\s|$)", "L$1");
        s = Regex.Replace(s, @"(?<![\w])[\(\[]?([LR])([123])[\)\]](?=\s|$)", "$1$2");
        s = Regex.Replace(s, @"(?<![\w])[\(\[]([LR])([123])(?=\s|$)", "$1$2");
        s = Regex.Replace(s, @"(?<![\w])[\(\[]C([12])[\)\]]?(?=\s|$)", "L$1");
        s = Regex.Replace(s, @"([✕○△□↑↓←→✜▦◆●Ⓐ-Ⓩ])(?:\s+\1)+", "$1");
        s = Regex.Replace(s, @"(?<![\w])([LR][123]|OPTIONS|TOUCHPAD)(?:\s+\1)+(?![\w])", "$1");
        return s;
    }

    [GeneratedRegex(@"^[\(\[]?[LRC][0-9DIlZ|][\)\]]?$")]
    private static partial Regex MisreadShoulder();
}
