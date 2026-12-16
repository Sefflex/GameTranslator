// SPDX-License-Identifier: AGPL-3.0-only

using System.Text;
using System.Text.RegularExpressions;

namespace GameTranslator.Core;

/// <summary>
/// Düğme simgeleri ve renkli parçalar çıkarılmış satır: simgeler "{1}", renkli parçalar "&lt;c1&gt;…&lt;/c1&gt;" yer
/// tutucusuyla çeviriye gider, çeviriden sonra <see cref="Fill"/> ile yerlerine geri konur.
/// </summary>
public sealed partial record LineTemplate(string Plain, IReadOnlyList<string> Icons, IReadOnlyList<string> Colors)
{
    /// <summary>Yer tutucular atılmış düz yazı: önbellek ve karşılaştırma anahtarı.</summary>
    public string Key
    {
        get
        {
            var text = ColorSpan().Replace(Plain, match => match.Groups[2].Value);
            var key = new StringBuilder();
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                // Yalnız yer tutucudan oluşan sözcük atlanır.
                if (!IconSlot().IsMatch(word) || IconSlot().Replace(word, "").Length > 0)
                    key.Append(key.Length > 0 ? " " : "").Append(IconSlot().Replace(word, ""));
            }
            return key.ToString();
        }
    }

    /// <summary>Okumadaki renkli parça: "⁅#rrggbb|yazı⁆".</summary>
    [GeneratedRegex(@"⁅(#[0-9a-fA-F]{6})\|([^⁆]*)⁆")]
    private static partial Regex ColoredPart();

    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex IconSlot();

    [GeneratedRegex(@"<c(\d+)>(.*?)</c\1>")]
    private static partial Regex ColorSpan();

    /// <summary>Satırdaki renkli parçaları ve düğme simgelerini numaralı yer tutuculara çevirir ("O" / "X" harf kalır).</summary>
    public static LineTemplate Strip(string text)
    {
        var colors = new List<string>();
        var plain = ColoredPart().Replace(text, match =>
        {
            colors.Add(match.Groups[1].Value);
            return $"<c{colors.Count}>{match.Groups[2].Value}</c{colors.Count}>";
        });
        var icons = new List<string>();
        return new LineTemplate(string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(token =>
        {
            if (!ButtonPrompts.IsIcon(token) || token is "O" or "X") return token;
            icons.Add(token);
            return "{" + icons.Count + "}";
        })), icons, colors);
    }

    /// <summary>
    /// Çevrilmiş kalıba simgeleri ve renkleri geri koyar; çevirinin bozduğu ya da uydurduğu numaralar atılır, renkli
    /// parçanın rengi kaybolursa yazısı kalır.
    /// </summary>
    public string Fill(string translatedTemplate)
    {
        var withIcons = IconSlot().Replace(translatedTemplate, match =>
            int.TryParse(match.Groups[1].Value, out var n) && n >= 1 && n <= Icons.Count ? Icons[n - 1] : "");
        var withColors = ColorSpan().Replace(withIcons, match =>
            int.TryParse(match.Groups[1].Value, out var n) && n >= 1 && n <= Colors.Count
                ? $"⁅{Colors[n - 1]}|{match.Groups[2].Value}⁆"
                : match.Groups[2].Value);
        return Regex.Replace(withColors, " {2,}", " ").Trim();
    }
}
