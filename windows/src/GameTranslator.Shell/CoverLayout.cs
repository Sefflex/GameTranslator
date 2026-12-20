// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Shell;

/// <summary>
/// "İngilizcenin üstüne" (örtme) yerleşiminin kuralları; TV ve OBS sayfasındaki coverSpan / coverFontSize ile aynı.
/// </summary>
public static class CoverLayout
{
    /// <summary>
    /// Satırın ortası ekran ortasına yakınsa örtü ekran ortasına göre simetrik genişler: İngilizce yine örtülür, çeviri
    /// ortada çıkar. İlk okumada satırın yalnız bir kısmı yakalandığında çeviri sola kayıp sonra ortaya atlamaz.
    /// Kenardaki yazı (konuşma balonu, köşe yazısı) olduğu yerde kalır.
    /// </summary>
    public static (double Left, double Right) Span(double left, double right)
    {
        var center = (left + right) / 2;
        if (Math.Abs(center - 0.5) > 0.12) return (left, right);
        var l = Math.Min(left, 1 - right);
        return (l, 1 - l);
    }

    /// <summary>
    /// Yazı boyu ayardaki boydur; satır uzunluğuna göre büyüyüp küçülmez (uzun çeviride bar büyür). Yalnız sarılmış yazı
    /// <paramref name="maxHeight"/>'ı aşarsa küçülür; alt sınır ayardaki boyun 0,55 katı. Boylar tam sayıdır (1.8.41'de
    /// ondalık sınırlarda arama bitmiyordu).
    /// </summary>
    public static int FontSize(double baseSize, Func<double, double> textHeightAt, double maxHeight)
    {
        int high = (int)Math.Round(baseSize), low = Math.Max(1, (int)Math.Round(baseSize * 0.55));
        if (textHeightAt(high) <= maxHeight) return high;
        if (textHeightAt(low) > maxHeight) return low;
        int a = low, b = high;
        while (b - a > 1)
        {
            var mid = a + (b - a) / 2;
            if (textHeightAt(mid) <= maxHeight) a = mid; else b = mid;
        }
        return a;
    }
}
