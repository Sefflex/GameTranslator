// SPDX-License-Identifier: AGPL-3.0-only

using System.Reflection;
using System.Text.Json;

namespace GameTranslator.Core.Profiles;

/// <summary>Uygulamaya gömülü oyun profilleri ("profiles/*.json") ve çalışan oyuna uyan profili bulma.</summary>
public static class GameProfiles
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    private static readonly Lazy<IReadOnlyList<GameProfile>> Loaded = new(Load);

    /// <summary>Gömülü profiller, kaynak adına göre sıralı; ilk kullanımda bir kez okunur.</summary>
    public static IReadOnlyList<GameProfile> Builtin => Loaded.Value;

    /// <summary>Kimliğiyle profil ("gta6"); büyük / küçük harf ayrımı yok.</summary>
    public static GameProfile? Find(string? id) =>
        id is null ? null : Builtin.FirstOrDefault(profile => string.Equals(profile.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Çalışan oyunun adında ya da pencere başlığında profilin tanıma sözcüklerinden biri tam sözcük olarak geçiyorsa
    /// o profil ("Grand Theft Auto VI").
    /// </summary>
    public static GameProfile? Match(RunningGame? game, string? windowTitle) =>
        Builtin.FirstOrDefault(profile =>
            game?.Name is { } name && profile.Detect.Names.Any(n => ContainsWord(name, n)) ||
            windowTitle is { } title && profile.Detect.WindowTitles.Any(n => ContainsWord(title, n)));

    /// <summary>Seçili çeviri paketine bağlı profil ("gta-6" → GTA 6 profili).</summary>
    public static GameProfile? MatchPack(string? packId) =>
        packId is null ? null : Builtin.FirstOrDefault(profile => profile.Detect.Packs?.Contains(packId, StringComparer.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// <paramref name="word"/> (küçük harfle yazılmış) metinde iki yanı harf ya da rakam olmadan geçiyor mu: "gta vi"
    /// "GTA VI" başlığında bulunur, "gta vice" içinde bulunmaz.
    /// </summary>
    private static bool ContainsWord(string text, string word)
    {
        var lower = text.ToLowerInvariant();
        for (var at = lower.IndexOf(word, StringComparison.Ordinal); at >= 0; at = lower.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            var end = at + word.Length;
            if ((at == 0 || !char.IsLetterOrDigit(lower[at - 1])) && (end == lower.Length || !char.IsLetterOrDigit(lower[end])))
                return true;
        }
        return false;
    }

    private static IReadOnlyList<GameProfile> Load()
    {
        var assembly = typeof(GameProfiles).Assembly;
        var profiles = new List<GameProfile>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("profiles/", StringComparison.Ordinal)).Order())
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            if (JsonSerializer.Deserialize<GameProfile>(stream, Options) is { } profile) profiles.Add(profile);
        }
        return profiles;
    }
}
