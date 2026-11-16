// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>
/// Sürekli okunan ek alanların (görev paneli, bilgi kutusu...) zamanlaması ve "yeni yazı mı" kararı. Altyazı hattından
/// ayrıdır: alan aralıklı okunur, yazı iki okumada aynı kalınca (panel açılırken yarım okunmasın) ve gösterilenden
/// farklıysa bir kez çevrilir. Alan boşalıp aynı yazı yeniden gelirse yeniden çevrilir.
/// Her okuma ayrı bir yazı tanıma turudur; bu yüzden alanlar sırayla, turda bir tanesi okunur.
/// </summary>
public sealed class LiveAreaWatcher(int slots = 3)
{
    /// <summary>Bir alanın iki okuması arasındaki en kısa süre (ms).</summary>
    public const int EveryMs = 1200;
    /// <summary>İki farklı alanın okuması arasındaki en kısa süre (ms): altyazı okumasına yer kalsın.</summary>
    public const int GapMs = 400;

    private readonly long[] checkedAt = new long[slots + 1];
    private readonly string[] lastRead = [.. Enumerable.Repeat("", slots + 1)];
    private readonly string[] shown = [.. Enumerable.Repeat("", slots + 1)];
    private readonly int[] emptyReads = new int[slots + 1];
    private long anyCheckedAt = long.MinValue / 2;
    private bool started;

    /// <summary>
    /// Şimdi okunacak alan (1..n) ya da 0. <paramref name="live"/> alanın sürekli okunup okunmadığını söyler. En uzun
    /// süredir okunmamış alan seçilir; seçilen alan okunmuş sayılır.
    /// </summary>
    public int NextDue(Func<int, bool> live, long now)
    {
        if (!started)
        {
            started = true;
            Array.Fill(checkedAt, now - EveryMs);
        }
        if (now - anyCheckedAt < GapMs) return 0;
        var best = 0;
        for (var slot = 1; slot < checkedAt.Length; slot++)
        {
            if (!live(slot) || now - checkedAt[slot] < EveryMs) continue;
            if (best == 0 || checkedAt[slot] < checkedAt[best]) best = slot;
        }
        if (best == 0) return 0;
        checkedAt[best] = now;
        anyCheckedAt = now;
        return best;
    }

    /// <summary>Alanın yeni okuması: çevrilip gösterilmeli mi. true dönerse yazı "gösterildi" sayılır.</summary>
    public bool ShouldTranslate(int slot, string? text)
    {
        var key = Normalize(text);
        if (key.Length < 2)
        {
            // Tek boş okuma (geçiş karesi) sayılmaz; iki kez boşsa alan boşalmıştır, aynı yazı yeniden gelirse çevrilir.
            if (++emptyReads[slot] >= 2) shown[slot] = "";
            lastRead[slot] = "";
            return false;
        }
        emptyReads[slot] = 0;
        var stable = Same(key, lastRead[slot]);
        lastRead[slot] = key;
        if (!stable || Same(key, shown[slot])) return false;
        shown[slot] = key;
        return true;
    }

    /// <summary>Çeviri gösterilemedi (çevirmen meşgul, hata): sonraki okumada yeniden denensin.</summary>
    public void Forget(int slot) => shown[slot] = "";

    public void Reset()
    {
        started = false;
        anyCheckedAt = long.MinValue / 2;
        Array.Fill(lastRead, "");
        Array.Fill(shown, "");
        Array.Clear(emptyReads);
    }

    /// <summary>
    /// Karşılaştırma için: yalnız harfler, küçük harfle. Noktalama oynamaları sayılmaz; rakamlar da sayılmaz, yoksa alandaki
    /// bir sayaç ya da süre ("3/5", "120 m") her değiştiğinde aynı yazı yeniden çevrilirdi.
    /// </summary>
    internal static string Normalize(string? text) =>
        string.IsNullOrEmpty(text) ? "" : string.Concat(text.Where(char.IsLetter).Select(char.ToLowerInvariant));

    /// <summary>İki okuma aynı yazı mı: birkaç harflik okuma farkı (uzunluğun %8'i, en az 1) aynı sayılır.</summary>
    internal static bool Same(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        if (a == b) return true;
        var allowed = Math.Max(1, Math.Max(a.Length, b.Length) * 8 / 100);
        if (Math.Abs(a.Length - b.Length) > allowed) return false;
        return Distance(a, b, allowed) <= allowed;
    }

    /// <summary>Düzenleme uzaklığı; <paramref name="limit"/> aşılınca erken çıkar.</summary>
    private static int Distance(string a, string b, int limit)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            var rowBest = current[0];
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                rowBest = Math.Min(rowBest, current[j]);
            }
            if (rowBest > limit) return rowBest;
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
