// SPDX-License-Identifier: AGPL-3.0-only

using System.Text.RegularExpressions;

namespace GameTranslator.Core;

/// <summary>
/// Altyazı bölgesine düşen sahne yazıları (tabela, plaka, dükkân adı): ortadan uzak, büyük harfli, kısa ve cümle gibi
/// bitmeyen yazılar puan toplar; eşiği geçen satır altyazı sayılmaz.
/// </summary>
public static partial class SceneText
{
    /// <summary>Sahne yazısı sayılmak için gereken en az puan.</summary>
    public const int Threshold = 3;

    /// <summary>Plaka: "ABC 123", "12-XYZ".</summary>
    [GeneratedRegex(@"^(?:[A-Z]{1,4}[ -]?\d{2,4}[A-Z]?|\d{1,4}[ -]?[A-Z]{2,4})$")]
    private static partial Regex Plate();

    /// <summary>Konuşmacı etiketiyle başlayan satır ("Lucia: ...") her zaman altyazıdır.</summary>
    [GeneratedRegex(@"^\s*[A-Z][\w&.' -]{0,29}:\s")]
    private static partial Regex SpeakerLabel();

    /// <summary>
    /// Sahne yazısı puanı: yatay ortası ekran ortasından %12'den uzaksa +2, tamamı büyük harf ve en çok üç sözcükse +2,
    /// plakaysa +2, en çok iki sözcük ve cümle gibi bitmiyorsa +1.
    /// </summary>
    public static int Score(string text, double? centerX)
    {
        var trimmed = text.Trim();
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var letters = trimmed.Where(char.IsLetter).ToList();
        var score = 0;
        if (centerX is { } x && Math.Abs(x - 0.5) > 0.12) score += 2;
        if (letters.Count >= 2 && letters.All(char.IsUpper) && words.Length <= 3) score += 2;
        if (Plate().IsMatch(trimmed)) score += 2;
        if (words.Length <= 2 && !SubtitleStabilizer.EndsSentence(trimmed)) score++;
        return score;
    }

    /// <summary>Satır sahne yazısı mı; konuşmacı etiketli ya da beş ve daha çok sözcüklü küçük harfli satır asla değildir.</summary>
    public static bool IsScene(string text, double? centerX)
    {
        var trimmed = text.Trim();
        if (SpeakerLabel().IsMatch(trimmed)) return false;
        if (trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 5 && trimmed.Any(char.IsLower)) return false;
        return Score(trimmed, centerX) >= Threshold;
    }

    /// <summary>Okumadan sahne yazılarını atar; satırın yatay ortası <paramref name="area"/> içindeki yerinden hesaplanır.</summary>
    public static Reading Without(Reading reading, TextBox area)
    {
        var kept = reading.Lines.Where(line =>
        {
            double? centerX = line.Box is { } box ? (box.PlacedIn(area).Left + box.PlacedIn(area).Right) / 2 : null;
            return !IsScene(line.Text, centerX);
        }).ToList();
        return kept.Count == reading.Lines.Count ? reading : new Reading(kept);
    }
}
