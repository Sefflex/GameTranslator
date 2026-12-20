// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using System.Text.RegularExpressions;
using GameTranslator.Core.Dubbing;

namespace GameTranslator.Core;

/// <summary>
/// Çeviride sayıların (fiyat, uzaklık, saat, yüzde) değerini korur (Mac/iPhone: core NumberGuard.swift ile aynı kurallar).
/// Önce normal çeviri yapılır; motorlar sayıları çoğunlukla doğru yerelleştirir ("$1,250" → "1.250 dolar"). İngilizcedeki
/// bir değer çeviride kaybolmuş ya da değişmişse (Google, 2026-11-22: "124 ft" → "120 metre") bir kez daha, sayılar yer
/// tutucuyla korunarak çevrilir; o da tutmazsa kaybolan sayılar sona parantezle eklenir. Baştan korumak dilbilgisini
/// bozduğu için ("3:45'e kadar" yerine "⟦1⟧ tarihine kadar") yalnız gerektiğinde yapılır.
/// </summary>
public static partial class NumberGuard
{
    public sealed record Protected(string Text, IReadOnlyList<string> Tokens);

    [GeneratedRegex(@"\b\d{1,2}:\d{2}\b|[$€£]\d[\d,]*(?:\.\d+)?[KMB]?\b|%\d+(?:\.\d+)?|\b\d[\d,]*(?:\.\d+)?(?:%|(?:\s?(?:ft|mi|km|m|mph|km/h|kg|lbs?|yd|in)\b))?")]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"\d{1,2}[:.]\d{2}(?!\d)|\d+(?:[.,]\d+)*")]
    private static partial Regex LiteralPattern();

    [GeneratedRegex(@"⟦\s*(\d+)\s*⟧")]
    private static partial Regex PlaceholderPattern();

    public static IReadOnlyList<string> Tokens(string english) => TokenPattern().Matches(english).Select(m => m.Value).ToList();

    /// <summary>İngilizcedeki sayılardan çeviride aynı değerle bulunmayanlar (yerelleştirilmiş yazım kabul edilir).</summary>
    public static IReadOnlyList<string> Missing(string translated, string english)
    {
        var available = LiteralPattern().Matches(translated).Select(m => Candidates(m.Value)).ToList();
        var lost = new List<string>();
        foreach (var token in Tokens(english))
        {
            if (IsSmallBareNumber(token)) continue;
            var wanted = Values(token);
            var index = available.FindIndex(c => c.Overlaps(wanted));
            if (index >= 0) available.RemoveAt(index);
            else lost.Add(token);
        }
        return lost;
    }

    public static Protected Protect(string english)
    {
        var tokens = new List<string>();
        var text = TokenPattern().Replace(english, m => { tokens.Add(m.Value); return $"⟦{tokens.Count - 1}⟧"; });
        return new Protected(text, tokens);
    }

    /// <summary>Yer tutucuları İngilizce parçalarla değiştirir; biri bile eksikse null.</summary>
    public static string? Restore(string translated, Protected protectedText)
    {
        var matches = PlaceholderPattern().Matches(translated);
        var indices = matches.Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();
        if (!indices.SetEquals(Enumerable.Range(0, protectedText.Tokens.Count))) return null;
        return PlaceholderPattern().Replace(translated, m => protectedText.Tokens[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)]);
    }

    /// <summary>Çeviriyi yapar ve sayıları denetler.</summary>
    public static async Task<string> TranslateAsync(string english, Func<string, Task<string>> engine)
    {
        var first = await engine(english).ConfigureAwait(false);
        var lost = Missing(first, english);
        if (lost.Count == 0) return first;
        var protectedText = Protect(english);
        try
        {
            var second = await engine(protectedText.Text).ConfigureAwait(false);
            if (Restore(second, protectedText) is { } restored && Missing(restored, english).Count == 0) return restored;
        }
        catch (TranslatorException) { }
        return first + " (" + string.Join(", ", lost) + ")";
    }

    /// <summary>0–12 arası birimsiz sayı: Türkçede çoğu zaman yazıyla çevrilir ("3 guys" → "üç adam"); denetlenmez.</summary>
    private static bool IsSmallBareNumber(string token) => token.All(char.IsDigit) && int.TryParse(token, out var value) && value <= 12;

    private static HashSet<string> Values(string token)
    {
        var colon = token.IndexOf(':');
        if (colon > 0 && int.TryParse(token[..colon], out var hour))
        {
            var minutes = token[(colon + 1)..];
            return [$"{hour}:{minutes}", $"{hour + 12}:{minutes}"];
        }
        var digits = new string(token.Where(c => char.IsDigit(c) || c is '.' or ',').ToArray()).Replace(",", "");
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? [Key(value)] : [];
    }

    private static HashSet<string> Candidates(string literal)
    {
        var result = new HashSet<string>();
        var sep = literal.IndexOfAny([':', '.']);
        if (literal.Length <= 5 && sep > 0 && literal.Length - sep - 1 == 2 && int.TryParse(literal[..sep], out var hour) && hour < 24)
            result.Add($"{hour}:{literal[(sep + 1)..]}");
        if (double.TryParse(literal.Replace(".", "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var turkish)) result.Add(Key(turkish));
        if (double.TryParse(literal.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var english)) result.Add(Key(english));
        return result;
    }

    private static string Key(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
}

/// <summary>Çeviri motorunu sarar: sayıların değeri çeviride değiştiyse bir kez daha korunarak çevirir.</summary>
public sealed class NumberGuardTranslator(ITextTranslator inner) : ITextTranslator
{
    public Task<string> TranslateAsync(string text, CancellationToken cancellationToken = default) =>
        NumberGuard.TranslateAsync(text, t => inner.TranslateAsync(t, cancellationToken));

    public bool Prefetches => inner.Prefetches;
    public void Prefetch(string text) => inner.Prefetch(text);
    public IReadOnlyList<SpokenLine> SpokenLines(string text) => inner.SpokenLines(text);
    public bool TranslatesTogether => inner.TranslatesTogether;
    public Task<IReadOnlyList<string>> TranslateAllAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        inner.TranslateAllAsync(texts, cancellationToken);
}
