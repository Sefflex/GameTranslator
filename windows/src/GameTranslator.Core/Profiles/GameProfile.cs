// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace GameTranslator.Core.Profiles;

/// <summary>
/// Bir oyuna özel ayarlar (Resources/profiles altındaki json): oyunu nasıl tanıyacağımız, ekranın hangi bölgelerinin
/// okunacağı, altyazı bölgesi, zamanlama ve konuşmacı adlarının Türkçesi.
/// </summary>
public sealed record GameProfile(
    string Id,
    string Name,
    ProfileDetect Detect,
    IReadOnlyList<ProfileArea> Areas,
    ProfileTiming Timing,
    ProfileSubtitle? Subtitle = null,
    IReadOnlyDictionary<string, string>? SpeakerRoles = null)
{
    /// <summary>
    /// Konuşmacı etiketinin profildeki karşılığı (büyük / küçük harf ayrımı yok). Etiket ekranda tamamen büyük harfle
    /// yazılmışsa karşılığı da Türkçe kurallarla büyük harfe çevrilir; profilde yoksa null.
    /// </summary>
    public string? SpeakerRole(string label)
    {
        if (SpeakerRoles is null) return null;
        var trimmed = label.Trim();
        foreach (var (english, turkish) in SpeakerRoles)
        {
            if (!string.Equals(english, trimmed, StringComparison.OrdinalIgnoreCase)) continue;
            return trimmed.Any(char.IsLetter) && trimmed.Where(char.IsLetter).All(char.IsUpper) && trimmed.Length > 1
                ? turkish.ToUpper(CultureInfo.GetCultureInfo("tr-TR"))
                : turkish;
        }
        return null;
    }
}

/// <summary>Oyunu tanıma ipuçları: oyun adında ya da pencere başlığında geçen sözcükler ve oyunun çeviri paketleri.</summary>
public sealed record ProfileDetect(IReadOnlyList<string> Names, IReadOnlyList<string> WindowTitles, IReadOnlyList<string>? Packs = null);

/// <summary>Ekranda ayrıca okunan bir bölge (görev yazısı, yardım kutusu, telefon mesajı); <c>Kind</c> ne olduğunu söyler.</summary>
public sealed record ProfileArea(string Id, string Kind, CropRegion Region);

/// <summary>Altyazı bölgesi: <c>Auto</c> açıksa otomatik bulunur, değilse <c>Region</c> kullanılır.</summary>
public sealed record ProfileSubtitle(bool Auto, CropRegion? Region);

/// <summary>Bölge okumalarının zamanlaması (milisaniye): yazının sabit kalma ve kaybolup temizlenme süreleri.</summary>
public sealed record ProfileTiming(int StableMs, int ClearMs);
