// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Shell;

/// <summary>Bir monitörün çalışma alanı (görev çubuğu hariç), fiziksel pikselde; Scale o monitörün ölçeği (1.0 = %100).</summary>
public sealed record MonitorArea(int Index, int Left, int Top, int Width, int Height, double Scale, bool IsPrimary);

/// <summary>
/// Görüntü kaynağı bir monitörse (<c>monitor:N</c>) bilgisayardaki altyazı o monitörde çıkar. Seçim ayarda saklıdır ve
/// açılışta da uygulanır (eskiden yalnız listeden seçilince uygulanıyor, açılışta altyazı ana ekranda çıkıyordu).
/// Monitör alanı fiziksel piksel gelir, WPF ise ölçekli birimle (DIP) çalışır: ikisi karışınca ölçekleme %100 değilken
/// altyazı yukarı kayıyordu. Uygulama sistem DPI'ında çalıştığı için bütün değerler sistem ölçeğine bölünür.
/// </summary>
public static class MonitorTarget
{
    private const string Prefix = "monitor:";

    public static bool TryParseIndex(string? target, out int index)
    {
        index = -1;
        return target is not null && target.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(target.AsSpan(Prefix.Length), out index) && index >= 0;
    }

    /// <summary>Hedef bir monitörse o (listede yoksa ana monitör); pencere, kart ya da OBS hedefinde null.</summary>
    public static MonitorArea? Resolve(string? target, IReadOnlyList<MonitorArea> monitors)
    {
        if (!TryParseIndex(target, out var index) || monitors.Count == 0) return null;
        return monitors.FirstOrDefault(m => m.Index == index) ?? monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    public static (double Left, double Top, double Width, double Height) ToDips(MonitorArea monitor, double systemScale)
    {
        var scale = systemScale > 0 ? systemScale : 1.0;
        return (monitor.Left / scale, monitor.Top / scale, monitor.Width / scale, monitor.Height / scale);
    }
}
