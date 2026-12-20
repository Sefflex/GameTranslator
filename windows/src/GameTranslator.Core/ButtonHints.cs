// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using System.Text.RegularExpressions;

namespace GameTranslator.Core;

/// <summary>
/// Tuş çubuğundaki bir komutun Türkçesi ve ekrandaki yeri (0–1). <c>Above</c>: aynı satırdaki birden çok komuttan biri.
/// <c>English</c>: sözlükte olmayan seçenek yazısı, olduğu gibi.
/// </summary>
public sealed record ButtonHint(string Text, TextBox Box, bool Above = false, string? English = null);

/// <summary>
/// Ekranın sağ altındaki tuş çubuğu ("SET DESTINATION ✕  BACK ○"): büyük harfli komutlar <see cref="UiPrompts"/>
/// sözlüğünden Türkçeleştirilip yerlerinde gösterilir.
/// </summary>
public static partial class ButtonHints
{
    /// <summary>Tuş çubuğunun okunduğu bölge: ekranın sağ alt köşesi.</summary>
    public static readonly CropRegion Area = new(Top: 0.45, Bottom: 1.0, Left: 0.66, Right: 1.0);

    [GeneratedRegex(@"[A-Z][A-Z0-9]*(?:\s+[A-Z][A-Z0-9]*)*")]
    private static partial Regex CapitalWords();

    /// <summary>
    /// <see cref="Area"/> okumasındaki komutlar, yukarıdan aşağı. Yalnız bölgenin sağ kısmındaki (0,7'den sağa uzanan) ve
    /// harflerinin en az %80'i büyük olan satırlar bakılır. Sözlükte olmayan seçenek yazıları yalnız içlerinden biri soru
    /// soruyorsa ("?") eklenir.
    /// </summary>
    public static IReadOnlyList<ButtonHint> Find(Reading reading)
    {
        var hints = new List<ButtonHint>();
        var choices = new List<ButtonHint>();
        var turkish = CultureInfo.GetCultureInfo("tr-TR");
        foreach (var line in reading.Lines)
        {
            if (line.Box is not { } box || box.Right < 0.7) continue;
            var width = Area.Right - Area.Left;
            var height = Area.Bottom - Area.Top;
            var text = line.Text;
            var letters = text.Where(char.IsLetter).ToList();
            if (letters.Count == 0 || letters.Count(char.IsUpper) * 10 < letters.Count * 8) continue;
            var commands = Commands(text);
            if (commands.Count <= 1)
            {
                var placed = new TextBox(Area.Left + box.Left * width, Area.Top + box.Top * height,
                    Area.Left + box.Right * width, Area.Top + box.Bottom * height);
                var command = Command(text);
                if (command != null)
                {
                    hints.Add(new ButtonHint(command.ToUpper(turkish), placed));
                    continue;
                }
                var choice = ChoiceText(text);
                if (choice != null) choices.Add(new ButtonHint(choice, placed, English: choice));
                continue;
            }
            // Aynı satırda birden çok komut: her biri satırdaki yerinden başlar.
            foreach (var (command, start) in commands)
            {
                var at = (double)start / Math.Max(1, text.Length);
                var left = box.Left + (box.Right - box.Left) * at;
                hints.Add(new ButtonHint(command.ToUpper(turkish),
                    new TextBox(Area.Left + left * width, Area.Top + box.Top * height, Area.Left + box.Right * width, Area.Top + box.Bottom * height),
                    Above: true));
            }
        }
        if (choices.Any(choice => choice.English!.Contains('?'))) hints.AddRange(choices);
        return [.. hints.OrderBy(hint => hint.Box.Top)];
    }

    /// <summary>
    /// Seçenek yazısı: sondaki ve baştaki tek harfli parçalar (simgeden okunmuş) atılır; sondaki "?" kalır, baştaki rakam
    /// kalır. Üç harfli bir sözcük kalmazsa null.
    /// </summary>
    internal static string? ChoiceText(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 0 && words[^1].Count(char.IsLetter) <= 1 && !words[^1].Contains('?')) words.RemoveAt(words.Count - 1);
        while (words.Count > 0 && words[0].Count(char.IsLetter) <= 1 && !char.IsDigit(words[0][0])) words.RemoveAt(0);
        var choice = string.Join(' ', words);
        return choice.Split(' ').Any(word => word.Count(char.IsLetter) >= 3) ? choice : null;
    }

    /// <summary>
    /// Satırdaki ilk tanınan komutun Türkçesi. Büyük harfli sözcük öbeği olduğu gibi, sonundaki tek harf (simgeden
    /// okunmuş) atılarak ya da son karakteri kırpılarak sözlükte aranır.
    /// </summary>
    public static string? Command(string text)
    {
        foreach (Match match in CapitalWords().Matches(text))
        {
            var words = match.Value.Trim();
            if (UiPrompts.Lookup(words) is { } whole) return whole;
            var space = words.LastIndexOf(' ');
            if (space > 0 && words.Length - space - 1 <= 1 && UiPrompts.Lookup(words[..space]) is { } withoutLetter) return withoutLetter;
            if (words.Length > 3 && UiPrompts.Lookup(words[..^1]) is { } trimmed) return trimmed;
        }
        return null;
    }

    /// <summary>
    /// Satırdaki bütün komutlar ve başladıkları karakter: büyük harfli sözcükler soldan sağa, en uzun (en çok üç
    /// sözcük) eşleşme önce denenerek sözlükte aranır.
    /// </summary>
    public static IReadOnlyList<(string Turkish, int Start)> Commands(string text)
    {
        var found = new List<(string, int)>();
        var words = CapitalWords().Matches(text)
            .SelectMany(m => Regex.Matches(m.Value, @"\S+").Select(w => (Word: w.Value, Start: m.Index + w.Index)))
            .ToList();
        var i = 0;
        while (i < words.Count)
        {
            var matched = false;
            for (var count = Math.Min(3, words.Count - i); count >= 1 && !matched; count--)
            {
                var turkish = UiPrompts.Lookup(string.Join(' ', words.Skip(i).Take(count).Select(x => x.Word)));
                if (turkish == null) continue;
                found.Add((turkish, words[i].Start));
                i += count;
                matched = true;
            }
            if (!matched) i++;
        }
        return found;
    }

    /// <summary>İki çubuk aynı mı: aynı komutlar, yerleri %2'den az oynamış.</summary>
    public static bool Same(IReadOnlyList<ButtonHint> a, IReadOnlyList<ButtonHint> b) =>
        a.Count == b.Count && a.Zip(b).All(pair => pair.First.Text == pair.Second.Text &&
            Math.Abs(pair.First.Box.Top - pair.Second.Box.Top) < 0.02 && Math.Abs(pair.First.Box.Left - pair.Second.Box.Left) < 0.02);
}
