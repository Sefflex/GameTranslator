// SPDX-License-Identifier: AGPL-3.0-only

namespace GameTranslator.Core;

/// <summary>Telefon oturumunun bir karedeki kararı.</summary>
public enum PhoneChange
{
    None,

    /// <summary>Telefon (yeni ya da değişen içerikle) gösterilir.</summary>
    Show,

    /// <summary>Telefon kapandı; panel kaldırılır.</summary>
    Close,
}

/// <summary>Gösterilen telefon: ekranın karedeki yeri ve parçaları (kutular kareye göre oranlar).</summary>
public sealed record PhoneView(CropRegion Screen, IReadOnlyList<PhonePiece> Pieces);

/// <summary>
/// Telefonu kare kare izler ve çeviri panelinin (yan panel/sütun) ne zaman açılıp değişeceğine karar verir. Her karede
/// ekran <see cref="PhoneScreen.Find"/> ile aranır; bulunan ekran kırpılıp iki kez okunur (olduğu gibi ve kontrastı
/// gerilmiş: <see cref="PhoneTilt.Stretched"/>), sözcüğe daha çok benzeyen okuma <see cref="PhonePieces.Split"/> ile
/// parçalara ayrılır. Panel ancak telefon iki karede tutarlı görülünce açılır; ekran iki karede bulunamazsa ya da iki
/// karede mesaj dışı bir uygulamaya geçilirse kapanır. Ekran yerinden oynamadıkça ve pikseli değişmedikçe yeniden okunmaz.
/// </summary>
public sealed class PhoneSession(ITextReader reader)
{
    /// <summary>Telefon açıkken sağ altta görünen tuş ipuçları.</summary>
    private static readonly string[] Buttons = ["SCROLL", "SEND", "BACK", "SELECT", "EXIT", "OPTIONS", "REPLY"];

    /// <summary>Duraklatma menüsünün sekmeleri: ikisi birden okunursa açık alan telefon değil menüdür.</summary>
    private static readonly string[] MenuTabs = ["MAP", "BRIEF", "PROGRESS", "SETTINGS", "JASON & LUCIA", "GAME"];

    private PhoneView? shown;

    /// <summary>Son okunan ekranın piksel imzası: değişmediyse yeniden okunmaz.</summary>
    private byte[]? signature;

    private int confirmations, misses, offScreens;

    /// <summary>Gösterilenden farklı okunan içerik; bir kare daha aynı okununca gösterilir (kaydırma sırasındaki bulanık kare çevrilmez).</summary>
    private IReadOnlyList<PhonePiece>? pendingContent;

    /// <summary>Panelin boyu: ekran ölçümü kareden kareye biraz oynar, panel titremesin diye ilk boy tutulur.</summary>
    private double lockedWidth, lockedHeight;

    private int bigChanges;

    public bool IsOpen => shown is not null;

    public PhoneView? Shown => shown;

    /// <summary>Son karede bulunan telefon adayı (doğrulanmamış olabilir; önizlemede çerçeve çizmek için).</summary>
    public CropRegion? Candidate { get; private set; }

    /// <summary>Son karede telefonun neden gösterilmediği (tanılama); gösterildiyse null.</summary>
    public string? Note { get; private set; }

    /// <summary>
    /// Çevirisi hazır mı (paket ya da önbellek). Değişen içeriğin tümü biliniyorsa ikinci kare beklenmeden gösterilir.
    /// </summary>
    public Func<string, bool>? Known { get; set; }

    public (PhoneChange Change, PhoneView? View) Step(Frame frame) => Step(frame, PhoneScreen.Find(frame));

    /// <param name="found">Bu karede bulunan ekran (<see cref="PhoneScreen.Find"/>); bulunamadıysa null.</param>
    public (PhoneChange Change, PhoneView? View) Step(Frame frame, CropRegion? found)
    {
        Note = null;
        Candidate = found;
        if (Candidate is not { } screen)
        {
            confirmations = 0;
            if (shown is not null && ++misses >= 2) return Close();
            return (PhoneChange.None, null);
        }
        misses = 0;
        var print = RegionSignature.Of(frame, screen);
        if (shown is not null && pendingContent is null && signature is not null && Near(shown.Screen, screen) && !RegionSignature.Changed(signature, print))
            return (PhoneChange.None, null);

        var image = RegionCropper.Crop(frame, screen);
        var reading = reader.ReadLines(image, deep: false);
        var stretched = reader.ReadLines(PhoneTilt.Stretched(image), deep: false);
        if (OcrNoise.Score(stretched.Text) > OcrNoise.Score(reading.Text)) reading = stretched;
        var pieces = ByBubbleColor(frame, screen, PhonePieces.Split(reading));
        if (pieces.Count == 0 || !Confirmed(frame, pieces))
        {
            Note = pieces.Count == 0
                ? "telefon adayında yazı okunmadı"
                : $"telefon adayı doğrulanmadı ({pieces.Count} parça: {string.Join(" / ", pieces.Take(3).Select(p => p.Text))})";
            confirmations = 0;
            if (shown is not null && ++misses >= 2) return Close();
            return (PhoneChange.None, null);
        }
        // Mesaj dışı bir uygulama (harita, kamera…): panel açılmaz; açıksa başlık değişince ya da başlıksız ekranda kapanır.
        if (!IsMessaging(pieces) && (shown is null || TitleChanged(shown.Pieces, pieces) || !pieces.Any(p => p.Kind == PhonePieceKind.Title)))
        {
            Note = "telefon mesaj ekranında değil; panel açılmaz";
            confirmations = 0;
            if (shown is not null && ++offScreens >= 2) return Close();
            return (PhoneChange.None, null);
        }
        offScreens = 0;
        signature = print;
        if (shown is null && ++confirmations < 2) return (PhoneChange.None, null);
        if (shown is not null)
        {
            if (SameContent(pieces, shown.Pieces))
            {
                if (Near(shown.Screen, screen, 0.05)) return (PhoneChange.None, null);
            }
            else if ((pendingContent is null || !SameContent(pieces, pendingContent)) && !TitleChanged(shown.Pieces, pieces) && !AllKnown(pieces))
            {
                pendingContent = pieces;
                return (PhoneChange.None, null);
            }
            pieces = KeepFirstReadings(pieces, shown.Pieces);
        }
        pendingContent = null;
        if (shown is not null && Near(shown.Screen, screen, 0.05)) screen = shown.Screen;
        screen = Steady(screen);
        shown = new PhoneView(screen, [.. pieces.Select(piece => piece with { Box = Placed(piece.Box, screen) })]);
        return (PhoneChange.Show, shown);
    }

    /// <summary>
    /// Mesajlaşma ekranı mı: en az iki liste satırı, "Messages" başlığı ya da cümleye benzeyen (en az üç sözcük ya da
    /// noktalamayla biten) bir balon.
    /// </summary>
    internal static bool IsMessaging(IReadOnlyList<PhonePiece> pieces)
    {
        if (pieces.Count(p => p.Kind == PhonePieceKind.ListRow) >= 2) return true;
        if (pieces.Any(p => p.Kind == PhonePieceKind.Title && p.Text.Trim().TrimEnd('.').Equals("Messages", StringComparison.OrdinalIgnoreCase))) return true;
        return pieces.Any(p => p.Kind is PhonePieceKind.Incoming or PhonePieceKind.Outgoing &&
                               (p.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 || p.Text.TrimEnd().IndexOfAny(['.', '!', '?']) == p.Text.TrimEnd().Length - 1));
    }

    /// <summary>
    /// Balon yönünü renkle düzeltir. Yazı zarfından çıkan yön, ekranı boydan boya kaplayan balonda belirsizdir. Önce
    /// belirgin mavi (B − R ≥ 60) gelen balonlar gideni yapılır (gönderen adı olanlar hariç). Sonra en az üç balon varsa
    /// geniş (ekranın %62'si ve üstü) balonlar, dar giden ve dar gelen balonların ortalama maviliğinden hangisine
    /// yakınsa o yöne konur (iki ortalama en az 10 birim ayrık olmalı).
    /// </summary>
    private static IReadOnlyList<PhonePiece> ByBubbleColor(Frame frame, CropRegion screen, IReadOnlyList<PhonePiece> pieces)
    {
        var bubbles = pieces.Select((piece, index) => (piece, index)).Where(p => p.piece.Kind is PhonePieceKind.Incoming or PhonePieceKind.Outgoing).ToList();
        var recolored = pieces.ToList();
        var changed = false;
        foreach (var (piece, index) in bubbles)
        {
            if (piece.Kind == PhonePieceKind.Incoming && piece.Name is null && Blueness(frame, Placed(piece.Box, screen)) >= 60)
            {
                recolored[index] = piece with { Kind = PhonePieceKind.Outgoing };
                changed = true;
            }
        }
        if (changed) pieces = recolored;
        if (bubbles.Count < 3) return pieces;
        var wide = bubbles.Where(b => b.piece.Box.Right - b.piece.Box.Left >= 0.62).ToList();
        if (wide.Count == 0) return pieces;
        var narrow = bubbles.Where(b => b.piece.Box.Right - b.piece.Box.Left < 0.62).ToList();
        var outgoing = narrow.Where(b => b.piece.Kind == PhonePieceKind.Outgoing).Select(b => Blueness(frame, Placed(b.piece.Box, screen))).ToList();
        var incoming = narrow.Where(b => b.piece.Kind == PhonePieceKind.Incoming).Select(b => Blueness(frame, Placed(b.piece.Box, screen))).ToList();
        if (outgoing.Count == 0 || incoming.Count == 0) return pieces;
        var outBlue = outgoing.Average();
        var inBlue = incoming.Average();
        if (Math.Abs(outBlue - inBlue) < 10) return pieces;
        var result = pieces.ToList();
        foreach (var (piece, index) in wide)
        {
            var blue = Blueness(frame, Placed(piece.Box, screen));
            var kind = Math.Abs(blue - outBlue) < Math.Abs(blue - inBlue) ? PhonePieceKind.Outgoing : PhonePieceKind.Incoming;
            result[index] = piece with { Kind = kind };
        }
        return result;
    }

    /// <summary>Balon zemininin maviliği: mavi kanal eksi kırmızı kanal.</summary>
    private static double Blueness(Frame frame, TextBox box)
    {
        var parts = PhoneColors.Measure(frame, box).Background.Replace("rgb(", "").Replace(")", "").Split(',');
        return parts.Length == 3 && int.TryParse(parts[0].Trim(), out var r) && int.TryParse(parts[2].Trim(), out var b) ? b - r : 0;
    }

    /// <summary>İki okumada da başlık var ve farklı: başka bir sohbete geçildi.</summary>
    private static bool TitleChanged(IReadOnlyList<PhonePiece> before, IReadOnlyList<PhonePiece> now)
    {
        var old = before.FirstOrDefault(p => p.Kind == PhonePieceKind.Title)?.Text;
        var current = now.FirstOrDefault(p => p.Kind == PhonePieceKind.Title)?.Text;
        return old is not null && current is not null && !string.Equals(old, current, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Tüm balonların ve liste satırlarının çevirisi hazır.</summary>
    private bool AllKnown(IReadOnlyList<PhonePiece> pieces) =>
        Known is { } known &&
        pieces.Where(p => p.Kind is PhonePieceKind.Incoming or PhonePieceKind.Outgoing or PhonePieceKind.ListRow).ToList() is { Count: > 0 } texts &&
        texts.All(p => known(p.Text));

    /// <summary>
    /// Panelin boyunu sabit tutar: ilk ölçülen boy kilitlenir, ekran yalnız ortasına göre taşınır. Boy üç kare üst üste
    /// %25'ten çok farklı ölçülürse (telefon yaklaştı/uzaklaştı) yeni boy kilitlenir.
    /// </summary>
    private CropRegion Steady(CropRegion screen)
    {
        var width = screen.Right - screen.Left;
        var height = screen.Bottom - screen.Top;
        if (lockedWidth <= 0)
        {
            (lockedWidth, lockedHeight) = (width, height);
            return screen;
        }
        if (!(Math.Abs(height - lockedHeight) > lockedHeight * 0.25 || Math.Abs(width - lockedWidth) > lockedWidth * 0.25))
        {
            bigChanges = 0;
        }
        else if (++bigChanges >= 3)
        {
            bigChanges = 0;
            (lockedWidth, lockedHeight) = (width, height);
            return screen;
        }
        return Sized(screen, lockedWidth, lockedHeight);
    }

    /// <summary>Ekranın ortasında, verilen boyda ve karenin içinde kalan kutu.</summary>
    private static CropRegion Sized(CropRegion screen, double width, double height)
    {
        var middleX = (screen.Left + screen.Right) / 2;
        var middleY = (screen.Top + screen.Bottom) / 2;
        var left = Math.Clamp(middleX - (width / 2), 0, 1 - width);
        var top = Math.Clamp(middleY - (height / 2), 0, 1 - height);
        return new CropRegion(top, top + height, left, left + width);
    }

    public void Reset()
    {
        shown = null;
        signature = null;
        pendingContent = null;
        confirmations = misses = offScreens = 0;
    }

    /// <summary>
    /// İki okuma aynı içerik mi (etiketler sayılmaz). Parça sayısı en çok bir farklı olabilir: kaydırırken en üstteki ya
    /// da en alttaki balon yarım kalıp okunmayabilir; kalanlar sırayla aynı olmalı.
    /// </summary>
    internal static bool SameContent(IReadOnlyList<PhonePiece> a, IReadOnlyList<PhonePiece> b)
    {
        var x = a.Where(p => p.Kind != PhonePieceKind.Label).ToList();
        var y = b.Where(p => p.Kind != PhonePieceKind.Label).ToList();
        if (Math.Abs(x.Count - y.Count) > 1) return false;
        if (x.Count == y.Count && Aligned(x, y, 0, 0, x.Count)) return true;
        if (x.Count == y.Count + 1) return Aligned(x, y, 1, 0, y.Count) || Aligned(x, y, 0, 0, y.Count);
        if (y.Count == x.Count + 1) return Aligned(x, y, 0, 1, x.Count) || Aligned(x, y, 0, 0, x.Count);
        return false;
    }

    private static bool Aligned(List<PhonePiece> x, List<PhonePiece> y, int xs, int ys, int count)
    {
        if (count == 0) return x.Count == y.Count;
        for (var i = 0; i < count; i++)
        {
            if (!SamePiece(x[xs + i], y[ys + i])) return false;
        }
        return true;
    }

    /// <summary>
    /// Aynı parça mı: ikisi de başlık ya da ikisi de başlık değil, ad ve yazı benzer; ya da kısa olan (en az 8 harf)
    /// uzun olanın içinde (yarım okunan balon).
    /// </summary>
    internal static bool SamePiece(PhonePiece a, PhonePiece b)
    {
        if ((a.Kind == PhonePieceKind.Title) != (b.Kind == PhonePieceKind.Title)) return false;
        var x = TextMatch.Normalize(a.Name + " " + a.Text);
        var y = TextMatch.Normalize(b.Name + " " + b.Text);
        if (TextMatch.IsSimilar(x, y)) return true;
        var (longer, shorter) = x.Length > y.Length ? (x, y) : (y, x);
        return shorter.Length >= 8 && longer.Contains(shorter, StringComparison.Ordinal);
    }

    /// <summary>
    /// Gösterilen parçaların ilk okumaları korunur: aynı balon yeniden okununca yazı tanıma birkaç harfi farklı okuyabilir,
    /// çeviri boşuna yenilenmesin. Yeni okuma eskisinden belirgin uzunsa (eski yarım kalmıştı) yenisi alınır.
    /// </summary>
    private static IReadOnlyList<PhonePiece> KeepFirstReadings(IReadOnlyList<PhonePiece> fresh, IReadOnlyList<PhonePiece> old)
    {
        var used = new bool[old.Count];
        var result = new List<PhonePiece>(fresh.Count);
        foreach (var piece in fresh)
        {
            var match = -1;
            for (var i = 0; i < old.Count; i++)
            {
                if (!used[i] && old[i].Kind != PhonePieceKind.Label && SamePiece(piece, old[i]))
                {
                    match = i;
                    break;
                }
            }
            if (match < 0)
            {
                result.Add(piece);
                continue;
            }
            used[match] = true;
            var kept = old[match].Text.Length >= piece.Text.Length * 0.8 ? old[match] : piece;
            result.Add(piece with { Text = kept.Text, Name = kept.Name ?? piece.Name });
        }
        return result;
    }

    /// <summary>Parçaların türü ve harfleriyle karşılaştırma anahtarı.</summary>
    private static string Content(IEnumerable<PhonePiece> pieces) =>
        string.Join("|", pieces.Select(p => p.Kind + ":" + new string([.. (p.Name + p.Text).ToLowerInvariant().Where(char.IsLetterOrDigit)])));

    private (PhoneChange, PhoneView?) Close()
    {
        Reset();
        return (PhoneChange.Close, null);
    }

    /// <summary>
    /// Bulunan açık alan gerçekten telefon mu: duraklatma menüsünün iki sekmesi okunursa değil; başlık, etiket ya da liste
    /// satırı varsa evet; yoksa sağ alt köşede telefonun tuş ipuçlarından biri okunmalı.
    /// </summary>
    private bool Confirmed(Frame frame, IReadOnlyList<PhonePiece> pieces)
    {
        var all = string.Join(' ', pieces.Select(p => p.Text)).ToUpperInvariant();
        if (MenuTabs.Count(tab => all.Contains(tab, StringComparison.Ordinal)) >= 2) return false;
        if (pieces.Any(p => p.Kind is PhonePieceKind.Title or PhonePieceKind.Label or PhonePieceKind.ListRow)) return true;
        var corner = reader.ReadLines(RegionCropper.Crop(frame, new CropRegion(0.75, 1, 0.78, 1)), deep: false).Text.ToUpperInvariant();
        return Buttons.Count(word => corner.Contains(word, StringComparison.Ordinal)) >= 1;
    }

    /// <summary>Ekrana göre kutuyu kareye göre kutuya çevirir.</summary>
    private static TextBox Placed(TextBox box, CropRegion screen)
    {
        var width = screen.Right - screen.Left;
        var height = screen.Bottom - screen.Top;
        return new TextBox(screen.Left + (box.Left * width), screen.Top + (box.Top * height), screen.Left + (box.Right * width), screen.Top + (box.Bottom * height));
    }

    private static bool Near(CropRegion a, CropRegion b, double tolerance = 0.03) =>
        Math.Abs(a.Top - b.Top) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance && Math.Abs(a.Left - b.Left) <= tolerance && Math.Abs(a.Right - b.Right) <= tolerance;
}

/// <summary>
/// Telefonda yarım görünen mesajların ("Meet me at the…") tam çevirisini hatırlar. Balon bir kez tam okunup çevrildiyse,
/// sonra listede kesik görününce çevirinin baştan aynı oranı gösterilir.
/// </summary>
public sealed class PhoneMemory
{
    private readonly Dictionary<string, (string Source, string Translation)> full = new(StringComparer.Ordinal);

    /// <summary>Tam (kesik olmayan, en az 8 karakterlik) bir mesajı ve çevirisini saklar; 400'ü geçince bellek boşaltılır.</summary>
    public void Remember(string source, string translation)
    {
        if (IsCut(source) || source.Length < 8) return;
        if (full.Count > 400) full.Clear();
        full[Key(source)] = (source, translation);
    }

    /// <summary>
    /// Kesik yazının çevirisi: aynı başla başlayan saklı mesajın çevirisi, görünen kısmın oranında (en az %20) bir
    /// sözcük sınırında kesilip "…" eklenir. Görünen kısım neredeyse tamsa çevirinin tamamı.
    /// </summary>
    public string? Complete(string cut)
    {
        var head = Key(Uncut(cut));
        if (head.Length < 6) return null;
        foreach (var (key, (source, translation)) in full)
        {
            if (!key.StartsWith(head, StringComparison.Ordinal)) continue;
            var share = Math.Clamp((double)Uncut(cut).Length / Math.Max(1, source.Length), 0.2, 1);
            var length = (int)Math.Round(translation.Length * share);
            var space = translation.LastIndexOf(' ', Math.Min(translation.Length - 1, Math.Max(1, length)));
            var part = (space > 3 ? translation[..space] : translation[..Math.Min(translation.Length, length)]).TrimEnd(',', ' ', '.');
            return share >= 0.98 ? translation : part + "…";
        }
        return null;
    }

    /// <summary>Yazı "…" ya da "..." ile bitiyor: ekranda kesilmiş.</summary>
    public static bool IsCut(string text) => text.TrimEnd().EndsWith('…') || text.TrimEnd().EndsWith("...", StringComparison.Ordinal);

    public static string Uncut(string text) => text.TrimEnd().TrimEnd('…', '.', ' ', ',');

    /// <summary>Kesik yazının güvenilir kısmı: son (yarım olabilecek) sözcük atılır; üç sözcükten kısaysa olduğu gibi.</summary>
    public static string VisibleHead(string text)
    {
        var head = Uncut(text);
        var space = head.LastIndexOf(' ');
        if (head.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3 || space <= 0) return head;
        return head[..space].TrimEnd(',', ' ');
    }

    private static string Key(string text) => new([.. text.ToLowerInvariant().Where(char.IsLetterOrDigit)]);
}

/// <summary>Telefon balonunun zemin ve yazı rengi: panelde çeviri aynı renklerle gösterilir.</summary>
public static class PhoneColors
{
    /// <summary>
    /// Kutudaki piksellerin parlaklık ortancası zemindir; ona yakın (45 birim) pikseller zemin rengini, ondan uzak (120
    /// birimden çok), az doygun ve zeminin karşıtı (açık zeminde koyu, koyu zeminde açık) pikseller yazı rengini verir.
    /// Ölçülemezse açık gri zemin, zemine göre koyu ya da beyaz yazı.
    /// </summary>
    public static (string Background, string Foreground) Measure(Frame frame, TextBox box)
    {
        var x0 = Math.Max(0, (int)(box.Left * frame.Width));
        var x1 = Math.Min(frame.Width, (int)(box.Right * frame.Width));
        var y0 = Math.Max(0, (int)(box.Top * frame.Height));
        var y1 = Math.Min(frame.Height, (int)(box.Bottom * frame.Height));
        var pixels = new List<(int R, int G, int B)>();
        for (var y = y0; y < y1; y += 2)
        {
            for (var x = x0; x < x1; x += 2)
            {
                var i = (y * frame.Stride) + (x * 4);
                pixels.Add((frame.Pixels[i + 2], frame.Pixels[i + 1], frame.Pixels[i]));
            }
        }
        if (pixels.Count == 0) return ("rgb(235, 235, 237)", "rgb(28, 28, 30)");
        var median = pixels.OrderBy(Luma).ElementAt(pixels.Count / 2);
        var background = pixels.Where(c => Distance(c, median) <= 45).ToList();
        var light = Luma(median) > 140;
        var ink = pixels.Where(c => Distance(c, median) > 120 && Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) <= 60 &&
                                    (light ? Luma(c) < Luma(median) : Luma(c) > Luma(median))).ToList();
        var back = Rgb(background, "rgb(235, 235, 237)");
        var fallback = Luma(median) > 140 ? "rgb(28, 28, 30)" : "rgb(255, 255, 255)";
        return (back, Rgb(ink, fallback));

        static int Distance((int R, int G, int B) a, (int R, int G, int B) b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        static int Luma((int R, int G, int B) c) => ((c.R * 3) + (c.G * 6) + c.B) / 10;
        static string Rgb(List<(int R, int G, int B)> list, string fallback) =>
            list.Count == 0 ? fallback : $"rgb({(int)list.Average(c => c.R)}, {(int)list.Average(c => c.G)}, {(int)list.Average(c => c.B)})";
    }
}
