// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>
/// GTA 6'daki telefonun sohbet ekranını okur ve mesajları balon balon ayırır (Mac/iPhone: core GamePhone.swift ile aynı
/// kurallar; tasarım: docs/superpowers/specs/2026-11-22-oyun-ici-ekran-yazilari-tasarim.md). Telefonun piksel çerçevesi
/// aranmaz; ekran yazılardan tanınır: sağ altta "SCROLL"/"SEND" ile "EXIT" ipuçları ya da "New message(s)" ayracı, üstte
/// ortalanmış kişi adı ve altında aynı sol kenara yaslı satırlar. Duraklatma menüsü (üstte "JASON &amp; LUCIA · MAP ·
/// BRIEF · PROGRESS") aynı ipuçlarını gösterir; o ekran sohbet sayılmaz.
/// </summary>
public static class GamePhone
{
    public enum Side { Incoming, Outgoing }

    /// <param name="IsPlace">Konum kartı ("Pelican Valley"): yer adıdır, çevrilmez.</param>
    public sealed record Bubble(string Text, TextBox Box, Side Side, bool IsPlace, double LineHeight);

    /// <param name="Angle">Telefonun eğikliği, derece (16:9 ekranda; eksi: yazılar aşağı indikçe sola kayıyor).</param>
    public sealed record ChatScreen(string Contact, double Angle, IReadOnlyList<Bubble> Bubbles);

    public static ChatScreen? Chat(Reading reading)
    {
        var lines = reading.Lines.Where(l => l.Box is not null).ToList();
        if (IsPauseMenu(lines) || !HasChatEvidence(lines)) return null;

        // Göstergeler (para, pusula, harita) ve alttaki altyazı/yorum yazısı sohbetin parçası değildir.
        var candidates = lines.Where(l =>
        {
            var b = l.Box!.Value;
            return b.Top > 0.12 && b.Top < 0.81 && b.Left < 0.85 && b.Right > 0.15 && !IsSeparator(l.Text) && ScreenTranslation.IsWords(l.Text);
        }).OrderBy(l => l.Box!.Value.Top).ToList();
        if (candidates.Count == 0 || !IsName(candidates[0].Text)) return null;
        var header = candidates[0];
        var center = (header.Box!.Value.Left + header.Box!.Value.Right) / 2;
        candidates = candidates.Skip(1).Where(l => l.Box!.Value.Left >= center - 0.17 && l.Box!.Value.Right <= center + 0.17).ToList();
        if (candidates.Count == 0) return null;

        var (slope, angle) = Tilt(candidates);
        var reference = candidates[0].Box!.Value.Top;
        double AdjustedLeft(TextLine l) => l.Box!.Value.Left - slope * (l.Box!.Value.Top - reference);
        var baseline = candidates.Min(AdjustedLeft);
        var pitches = candidates.Zip(candidates.Skip(1), (a, b) => b.Box!.Value.Top - a.Box!.Value.Top).OrderBy(p => p).ToList();
        var pitch = pitches.Count == 0 ? 0.02 : pitches[pitches.Count / 2];

        var groups = new List<(Side Side, List<TextLine> Lines)>();
        foreach (var line in candidates)
        {
            var side = AdjustedLeft(line) - baseline > 0.045 ? Side.Outgoing : Side.Incoming;
            if (groups.Count > 0 && groups[^1].Side == side)
            {
                var previous = groups[^1].Lines[^1].Box!.Value;
                var box = line.Box!.Value;
                var gap = box.Top - previous.Bottom;
                var height = Math.Min(box.Bottom - box.Top, previous.Bottom - previous.Top);
                // Aynı balon: satır aralığı tipik aralık kadar ve arada boşluk yok (eğik telefonda kutular uzar).
                if (box.Top - previous.Top <= pitch * 1.6 && gap <= height * 0.8)
                {
                    groups[^1].Lines.Add(line);
                    continue;
                }
            }
            groups.Add((side, [line]));
        }

        var bubbles = groups.Select(g =>
        {
            var text = string.Join(' ', g.Lines.Select(l => l.Text.Trim()));
            var box = g.Lines.Skip(1).Aggregate(g.Lines[0].Box!.Value, (acc, l) => acc.Union(l.Box!.Value));
            var heights = g.Lines.Select(l => l.Box!.Value.Bottom - l.Box!.Value.Top).OrderBy(h => h).ToList();
            var place = PlaceName(text);
            // Eğik telefonda satır kutuları uzar; yazı boyu satır aralığından daha doğru çıkar.
            return new Bubble(place ?? text, box, g.Side, place is not null, Math.Min(heights[heights.Count / 2], pitch * 0.8));
        }).ToList();
        if (!bubbles.Any(b => !b.IsPlace)) return null;
        // Açı en uzun balonun satırlarından daha doğru çıkar (sola yaslı, aynı kenar; konum kartı karışmaz).
        var longest = groups.MaxBy(g => g.Lines.Count).Lines;
        var refined = longest.Count >= 3 ? Fit(longest.Select(l => (l.Box!.Value.Top, l.Box!.Value.Left)).ToList()) : null;
        return new ChatScreen(header.Text.Trim(), refined?.Angle ?? angle, bubbles);
    }

    private static bool IsPauseMenu(List<TextLine> lines) => lines.Any(l =>
    {
        var t = l.Text.ToUpperInvariant();
        return l.Box!.Value.Top < 0.1 && (t.Contains("BRIEF") || t.Contains("PROGRESS") || t.Contains("JASON & LUCIA"));
    });

    private static bool HasChatEvidence(List<TextLine> lines)
    {
        var hints = lines.Where(l => l.Box!.Value.Left > 0.8 && l.Box!.Value.Top > 0.75)
            .SelectMany(l => System.Text.RegularExpressions.Regex.Split(l.Text.ToUpperInvariant(), "[^A-Z]+")).ToHashSet();
        if (hints.Contains("EXIT") && (hints.Contains("SCROLL") || hints.Contains("SEND"))) return true;
        return lines.Any(l => IsSeparator(l.Text));
    }

    /// <summary>
    /// Telefon ekranının kaba yeri, tam karenin okumasından: telefon ekranı ortaya yakın, dar bir yazı sütunudur. Ortası
    /// yatayda %30–80 arasında kalan dar (karenin dörtte birinden kısa) satırların ortanca ortası bulunur; ortası buna
    /// 0,06'dan yakın ve iki yanı 0,15 içinde kalan en az dört satırın kutusu, en az karenin dörtte biri yüksekse ekrandır.
    /// </summary>
    public static TextBox? ScreenArea(Reading reading)
    {
        var boxes = reading.Lines
            .Where(l => l.Box is { } b && b.Right - b.Left <= 0.25 && l.Text.Count(char.IsLetterOrDigit) >= 2)
            .Select(l => l.Box!.Value)
            .Where(b => (b.Left + b.Right) / 2 is >= 0.3 and <= 0.8)
            .ToList();
        if (boxes.Count < 4) return null;
        var centers = boxes.Select(b => (b.Left + b.Right) / 2).Order().ToList();
        var middle = centers[centers.Count / 2];
        var column = boxes.Where(b => Math.Abs(((b.Left + b.Right) / 2) - middle) <= 0.06 && b.Left >= middle - 0.15 && b.Right <= middle + 0.15).ToList();
        if (column.Count < 4) return null;
        var area = column.Skip(1).Aggregate(column[0], (a, b) => a.Union(b));
        return area.Bottom - area.Top >= 0.25 ? area : null;
    }

    /// <summary>Okunmamış mesajların üstündeki ayraç ve konum kartı yüklenirken çıkan "Locating...".</summary>
    internal static bool IsSeparator(string text)
    {
        var t = text.Trim().ToLowerInvariant();
        return t is "new message" or "new messages" || t.StartsWith("locating", StringComparison.Ordinal);
    }

    /// <summary>Kişi adı: bir ya da iki sözcük, yalnız harf (ör. "Donnie", "Brian").</summary>
    private static bool IsName(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length is 1 or 2 && words.All(w => w.All(char.IsLetter) && char.IsUpper(w[0]));
    }

    /// <summary>
    /// Konum kartıysa yer adı: en çok üç sözcük, her biri büyük harfle başlar, noktalama yok. Başındaki tek karakterlik
    /// simge okuması ("9 Pelican Valley") ve sözcüğe yapışık simge kırıntısı (")Crastenburg") atılır.
    /// </summary>
    public static string? PlaceName(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 0 && words[0].Length == 1 && !(char.IsLetter(words[0][0]) && char.IsUpper(words[0][0]))) words.RemoveAt(0);
        if (words.Count > 0) words[0] = new string(words[0].SkipWhile(c => !char.IsLetter(c)).ToArray());
        words.RemoveAll(w => w.Length == 0);
        if (words.Count is < 1 or > 3 || (words.Count == 1 && words[0].Length < 5)) return null;
        var ok = words.All(w => w.All(char.IsLetter) && char.IsUpper(w[0]) && !(w.Length > 1 && w == w.ToUpperInvariant()));
        return ok ? string.Join(' ', words) : null;
    }

    private static (double Slope, double Angle) Tilt(List<TextLine> lines)
    {
        var minLeft = lines.Min(l => l.Box!.Value.Left);
        var points = lines.Where(l => l.Box!.Value.Left <= minLeft + 0.04).Select(l => (l.Box!.Value.Top, l.Box!.Value.Left)).ToList();
        return points.Count >= 3 && Fit(points) is { } fit ? fit : (0, 0);
    }

    /// <summary>(üst, sol) noktalarına en küçük kareler doğrusu: eğim ve 16:9 ekrandaki açı.</summary>
    private static (double Slope, double Angle)? Fit(List<(double Top, double Left)> points)
    {
        var my = points.Average(p => p.Top);
        var mx = points.Average(p => p.Left);
        var sxy = points.Sum(p => (p.Top - my) * (p.Left - mx));
        var syy = points.Sum(p => (p.Top - my) * (p.Top - my));
        if (syy <= 0) return null;
        var slope = sxy / syy;
        if (Math.Abs(slope) < 0.02) slope = 0;
        return (slope, Math.Atan(slope * 16.0 / 9.0) * 180 / Math.PI);
    }
}

/// <summary>
/// Telefonu kare kare izler: sohbet iki okumada tutarlı görülünce gösterilir (bulanık tek kare çevrilmez), telefon iki
/// okumada görünmezse kaldırılır. Aynı sohbet, telefon yerinden oynamadıkça yeniden gönderilmez (Mac: PhoneWatcher).
/// </summary>
public sealed class PhoneWatcher
{
    public enum Kind { None, Show, Clear }

    public readonly record struct Change(Kind Kind, GamePhone.ChatScreen? Chat = null);

    private GamePhone.ChatScreen? pending, shown;
    private int misses;

    public Change Next(Reading reading)
    {
        var chat = GamePhone.Chat(reading);
        if (chat is null)
        {
            pending = null;
            misses++;
            if (shown is not null && misses >= 2)
            {
                shown = null;
                return new Change(Kind.Clear);
            }
            return new Change(Kind.None);
        }
        misses = 0;
        var previous = pending;
        pending = chat;
        if (previous is null || !Same(previous, chat)) return new Change(Kind.None);
        if (shown is not null && Same(shown, chat) && !Moved(shown, chat)) return new Change(Kind.None);
        shown = chat;
        return new Change(Kind.Show, chat);
    }

    public void Reset()
    {
        pending = shown = null;
        misses = 0;
    }

    private static bool Same(GamePhone.ChatScreen a, GamePhone.ChatScreen b)
    {
        var x = a.Bubbles.Where(m => !m.IsPlace).ToList();
        var y = b.Bubbles.Where(m => !m.IsPlace).ToList();
        return a.Contact == b.Contact && x.Count == y.Count &&
               x.Zip(y).All(p => TextMatch.IsSimilar(TextMatch.Normalize(p.First.Text), TextMatch.Normalize(p.Second.Text), 0.85));
    }

    private static bool Moved(GamePhone.ChatScreen a, GamePhone.ChatScreen b) =>
        a.Bubbles.Zip(b.Bubbles).Any(p => Math.Abs(p.First.Box.Top - p.Second.Box.Top) > 0.015 || Math.Abs(p.First.Box.Left - p.Second.Box.Left) > 0.015);
}
