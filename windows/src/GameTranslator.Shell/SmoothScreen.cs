// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;

namespace GameTranslator.Shell;

/// <summary>
/// Akıcı Ekran ayarları: capture card görüntüsünün bilgisayar ekranında (ara kare ve büyütmeyle) gösterilmesi.
/// </summary>
public sealed record SmoothScreenSettings
{
    /// <summary>Görüntünün alınacağı capture card; null ise çeviri kaynağındaki kart (bkz. <see cref="SmoothScreenPlan.DeviceFor"/>).</summary>
    public string? Device { get; init; }
    /// <summary>Sesin alınacağı giriş; null ise karta göre kendiliğinden seçilir, <see cref="NoAudio"/> ise ses yok.</summary>
    public string? AudioDevice { get; init; }
    /// <summary>Görüntünün gösterileceği ekranın sırası.</summary>
    public int Monitor { get; init; }
    /// <summary>Kalite seviyesi, 0–2.</summary>
    public int Quality { get; init; } = 1;
    /// <summary>Sesin görüntüye göre kaydırılması, ms (<see cref="MinAudioOffset"/>–<see cref="MaxAudioOffset"/>).</summary>
    public int AudioOffsetMs { get; init; }
    /// <summary>Görüntü ekran boyutuna büyütülmez.</summary>
    public bool NoUpscale { get; init; }

    /// <summary><see cref="AudioDevice"/> bu değerdeyse ses hiç açılmaz.</summary>
    public const string NoAudio = "none";
    public const int MinAudioOffset = -150;
    public const int MaxAudioOffset = 250;

    /// <summary>Elle düzenlenmiş ya da eski ayar dosyasından gelen değerler geçerli aralığa çekilir.</summary>
    public SmoothScreenSettings Normalized() => this with
    {
        Monitor = Math.Max(0, Monitor),
        Quality = Math.Clamp(Quality, 0, 2),
        AudioOffsetMs = Math.Clamp(AudioOffsetMs, MinAudioOffset, MaxAudioOffset),
    };
}

/// <summary>Akıcı Ekran'ın arayüzden bağımsız kararları: hangi kart, hangi ses girişi, videonun ekrandaki yeri.</summary>
public static class SmoothScreenPlan
{
    /// <summary>Aygıt adlarında ayırt edici olmayan sözcükler; ses girişi eşlenirken sayılmaz.</summary>
    private static readonly string[] Generic =
        ["video", "usb", "capture", "camera", "device", "hdmi", "game", "the", "and", "with", "audio", "digital", "interface", "input"];

    /// <summary>Adında bunlardan biri geçen ses girişi büyük olasılıkla capture card'ın sesidir (sırayla denenir).</summary>
    private static readonly string[] CardAudioWords =
        ["digital audio interface", "elgato", "avermedia", "live gamer", "cam link", "game capture", "capture", "hdmi", "usb video"];

    /// <summary>
    /// Görüntü aygıtının sesini taşıyan girişi bulur: önce adı kartın adını içeren, sonra en çok ortak sözcüğü olan,
    /// en son adı capture card'a benzeyen giriş. Bulunamazsa null.
    /// </summary>
    public static string? MatchAudio(string? videoName, IReadOnlyList<(string Id, string Name)> inputs)
    {
        if (inputs.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(videoName))
        {
            var same = inputs.FirstOrDefault(i => i.Name.Contains(videoName, StringComparison.OrdinalIgnoreCase));
            if (same.Id != null) return same.Id;
            var tokens = Tokens(videoName);
            if (tokens.Count > 0)
            {
                var best = inputs.Select(i => (i.Id, Score: tokens.Count(t => Tokens(i.Name).Contains(t))))
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .FirstOrDefault();
                if (best.Id != null) return best.Id;
            }
        }
        foreach (var word in CardAudioWords)
        {
            var card = inputs.FirstOrDefault(i => i.Name.Contains(word, StringComparison.OrdinalIgnoreCase));
            if (card.Id != null) return card.Id;
        }
        return null;
    }

    /// <summary>Aygıt adının ayırt edici sözcükleri (küçük harf; en az üç harfli ya da rakamlı).</summary>
    private static HashSet<string> Tokens(string name) =>
        name.Split(new[] { ' ', '(', ')', '-', '_', ',', '.', '/', '[', ']' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant().TrimEnd('+'))
            .Where(t => (t.Length >= 3 || t.Any(char.IsDigit)) && !Generic.Contains(t))
            .ToHashSet();

    /// <summary>Akıcı Ekran'ın kartı: elle seçilen; yoksa çeviri kaynağı capture card ise onun kartı; o da yoksa null.</summary>
    public static string? DeviceFor(SmoothScreenSettings? smooth, UserSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(smooth?.Device)) return smooth.Device;
        if (settings.VideoSource == VideoSourceType.CaptureCard && !string.IsNullOrWhiteSpace(settings.CaptureCardDeviceName))
            return settings.CaptureCardDeviceName;
        return null;
    }

    /// <summary>
    /// "sol,üst,genişlik,yükseklik" biçimindeki piksel dikdörtgenini (videonun ekrandaki yeri) sistem ölçeğine bölerek
    /// DIP'e çevirir. Biçim bozuksa ya da boyut sıfırsa null.
    /// </summary>
    public static (double Left, double Top, double Width, double Height)? ParseRect(string? text, double systemScale)
    {
        var parts = text?.Split(',');
        if (parts is null || parts.Length != 4) return null;
        var values = new double[4];
        for (var i = 0; i < 4; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])) return null;
        if (values[2] <= 0 || values[3] <= 0) return null;
        var scale = systemScale > 0.1 ? systemScale : 1.0;
        return (values[0] / scale, values[1] / scale, values[2] / scale, values[3] / scale);
    }
}
