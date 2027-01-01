// SPDX-License-Identifier: AGPL-3.0-only

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameTranslator.Core;

/// <summary>
/// GTA 6'nın duraklatma menüsünü izler: ana liste (Harita, Ayarlar, Mağaza…), üst sekme çubuğu ve
/// haritadaki kartlar (sabit kart ile imlecin gösterdiği kart). Okuduğunu çevirip ekranın üstüne konacak bir yük olarak
/// <c>send</c>'e verir; menü kalkınca <c>clear</c> çağrılır. Okuma ve çeviri arka planda yürür, <see cref="Feed"/> beklemez.
/// </summary>
public sealed partial class GtaMenuWatcher : IDisposable
{
    /// <summary>
    /// Bir kart yerinin (sabit kart ya da imleç kartı) hafızası: son görülen ve son okunan iz, okunan kart ve altındaki
    /// düğme ipuçları. İz değişmedikçe kart yeniden okunmaz.
    /// </summary>
    private sealed class CardSlot
    {
        public byte[]? Seen;
        public byte[]? Mask;
        public MenuCard? Card;
        public DateTime ReadAt = DateTime.MinValue;
        public int Misses;
        public List<MenuPrompt> Prompts = [];
        /// <summary>İpuçlarının ait olduğu kart (başlığı ya da ilk satırı); kart değişince ipuçları sıfırlanır.</summary>
        public string PromptsOf = "";
        public DateTime PromptsAt = DateTime.MinValue;
        public int PromptMisses;

        public void Clear()
        {
            Seen = null;
            Mask = null;
            Card = null;
            ReadAt = DateTime.MinValue;
            Misses = 0;
            Prompts = [];
            PromptsOf = "";
            PromptsAt = DateTime.MinValue;
            PromptMisses = 0;
        }
    }

    /// <summary>Ana listenin satırları; okunan yazı bu adlardan biriyle bitmelidir (önündeki simge harfe dönüşebilir).</summary>
    private static readonly (string Key, string Turkish)[] HubNames =
    [
        ("PHOTOSTUDIO", "Fotoğraf Stüdyosu"),
        ("SETTINGS", "Ayarlar"),
        ("STORE", "Mağaza"),
        ("HELP", "Yardım"),
        ("GAME", "Oyun"),
        ("MAP", "Harita"),
        ("ONLINE", "Çevrimiçi"),
        ("QUIT", "Çıkış"),
    ];

    /// <summary>Ana listenin son okuması: iz aynı kaldıkça <see cref="HubMemoMs"/> boyunca yeniden okunmaz.</summary>
    private (byte[] Mask, List<object> Items, List<TextBox> Covers, DateTime Read)? hubMemo;
    private const double HubMemoMs = 2000;

    /// <summary>Yeri bu kadar (kare oranı) oynayan öğe yerinde sayılır; yazı tanımanın titremesi örtüyü oynatmasın.</summary>
    public const double Jitter = 0.006;

    private readonly Func<ITextReader?> makeReader;
    private readonly Func<ITextTranslator?> makeTranslator;
    private readonly Func<string, string?> pack;
    private readonly Action<SortedDictionary<string, object>> send;
    private readonly Action clear;
    private readonly Func<byte[], string>? publishImage;
    private readonly Func<DateTime> now;
    private readonly object gate = new();
    private readonly Dictionary<string, string> translations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> failed = new(StringComparer.Ordinal);
    private readonly List<string> wanted = [];
    private readonly HashSet<string> inFlight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> pictures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double[]> placed = new(StringComparer.Ordinal);
    private readonly AutoResetEvent wake = new(false);
    private Thread? worker;
    private Frame? pendingFrame;
    private Frame? lastFrame;
    private volatile bool disposed;
    private GtaPhoneReader? reader;
    private ITextTranslator? translator;
    private int translating;
    private DateTime lastFeed = DateTime.MinValue;
    private string? lastSent;
    private bool shown;
    private DateTime lastConfirmed = DateTime.MinValue;

    /// <summary>Okuyucu bu kadar süre menüyü doğrulamazsa (takıldıysa) örtü kaldırılır.</summary>
    private const double StaleMs = 2500;
    private volatile bool staleClosed;
    private IReadOnlyList<TextBox> covered = Array.Empty<TextBox>();

    /// <summary>Menü açılıp kapanırken ya da kart değişirken kareler bu aralıkla, beklemeden okunur.</summary>
    private const int HurryMs = 90;
    private volatile bool hurry;
    private bool readerMissingLogged;

    /// <summary>Üst sekmelerin bilinen çevirileri (harfleri bitişik, büyük harfle).</summary>
    private static readonly Dictionary<string, string> TabNames = new(StringComparer.Ordinal)
    {
        ["JASONLUCIA"] = "JASON VE LUCIA",
        ["MAP"] = "HARİTA",
        ["BRIEF"] = "ÖZET",
        ["PROGRESS"] = "İLERLEME",
        ["BASICS"] = "TEMEL BİLGİLER",
        ["INVENTORY"] = "ENVANTER",
        ["VEHICLES"] = "ARAÇLAR",
        ["WANTEDHEAT"] = "ARANMA VE TAKİP",
        ["COMBATMOVEMENT"] = "DÖVÜŞ VE HAREKET",
        ["MONEY"] = "PARA",
        ["EXPLORATION"] = "KEŞİF",
        ["CONTROLSCHEME"] = "KONTROL ŞEMASI",
        ["CONTROLLER"] = "KUMANDA",
        ["GAMEPLAY"] = "OYNANIŞ",
        ["DISPLAY"] = "EKRAN",
        ["UI"] = "ARAYÜZ",
        ["CAMERA"] = "KAMERA",
        ["AUDIO"] = "SES",
        ["ACCOUNT"] = "HESAP",
        ["GENERAL"] = "GENEL",
        ["SETTINGS"] = "AYARLAR",
        ["GALLERY"] = "GALERİ",
        ["STATS"] = "İSTATİSTİKLER",
        ["HELP"] = "YARDIM",
        ["STORE"] = "MAĞAZA",
    };

    /// <summary>Ad olan sekmeler çevrilmez, oyundaki hali kalır.</summary>
    private static readonly HashSet<string> TabKeepNames = new(StringComparer.Ordinal) { "JASON", "LUCIA" };

    private bool menuShown;
    private int menuHits;
    private int menuMisses;
    private (byte[] Signature, List<MenuTab> Tabs)? tabsMemo;

    /// <summary>Okunmuş sekme adları, sözcüğün yerine göre; aynı sekme bir daha yazı tanımaya verilmez.</summary>
    private readonly List<(PixelRect Word, string En)> tabNamesRead = [];
    private readonly CardSlot fixedCard = new();
    private readonly CardSlot cursorCard = new();

    /// <summary>Daha önce okunmuş kartlar izleriyle; imleç bir karta geri dönünce yeniden okunmaz.</summary>
    private readonly List<(byte[] Mask, MenuCard Card)> knownCards = [];

    private const int CardEveryMs = 900;
    private const int PromptsEveryMs = 1500;
    /// <summary>Kartın ipuçları henüz bulunamadıysa daha sık denenir.</summary>
    private const int PromptsRetryMs = 350;

    /// <summary>Kart başlığının ve satır yazısının yüksekliği (kare oranı).</summary>
    private const double CardTitleHeight = 0.0267;
    private const double CardTextHeight = 0.0244;

    /// <summary>Kapalıyken kareler okunmaz, örtü kaldırılır.</summary>
    public Func<bool> Enabled { get; set; } = () => true;

    public Action<string>? Log { get; set; }

    /// <summary>İki okuma arasındaki en kısa süre.</summary>
    public int IntervalMs { get; set; } = 250;

    /// <summary>Çevirinin büyük harfe çevrileceği kültür (Türkçe "i" → "İ").</summary>
    public Func<CultureInfo> Culture { get; set; } = () => CultureInfo.InvariantCulture;

    private bool UseTurkishLabels => Culture().TwoLetterISOLanguageName == "tr";

    /// <summary>OCR sonucunu sakla, bekleyen çevirileri her yayında yeniden denetle.</summary>
    private List<object> LocalizedHub(List<object> rows)
    {
        if (UseTurkishLabels) return rows;
        var missing = new List<string>();
        var result = new List<object>(rows.Count);
        foreach (SortedDictionary<string, object> row in rows)
        {
            var title = TitleCase((string)row["text"]);
            if (Translation(title) is { } translated)
                result.Add(new SortedDictionary<string, object>(row) { ["text"] = translated.ToUpper(Culture()) });
            else
            {
                missing.Add(title);
                result.Add(row);
            }
        }
        Want(missing);
        return result;
    }

    /// <summary>
    /// Sol üstteki ana liste (oyun duraklatılınca açılan ilk menü). Panel gibi görünmüyorsa ya da üçten az satır
    /// tanınırsa liste yok sayılır. <paramref name="covers"/> çevirinin örttüğü yerlerdir.
    /// </summary>
    private List<object>? HubList(Frame frame, GtaPhoneReader phoneReader, DateTime time, out List<TextBox> covers)
    {
        covers = [];
        var area = GtaMenuVision.Area(frame, 0.015, 0.17, 0.27, 0.48);
        if (!LooksLikePanel(frame, area)) return null;
        byte[] mask = [1, 1, .. TextMask(frame, area, 32, 24, p => GtaMenuVision.White(p))];
        if (hubMemo is { } memo && (time - memo.Read).TotalMilliseconds < HubMemoMs && SameMask(memo.Mask, mask))
        {
            covers = memo.Covers;
            return memo.Items;
        }
        var items = new List<object>();
        var boxes = new List<TextBox>();
        foreach (var line in phoneReader.ReadLines(frame, area))
        {
            if (HubItem(frame, area, line, UseTurkishLabels) is { } item)
            {
                items.Add(item.Payload);
                boxes.Add(item.Box);
            }
        }
        if (items.Count < 3)
        {
            hubMemo = null;
            return null;
        }
        hubMemo = (mask, items, boxes, time);
        covers = boxes;
        return items;
    }

    /// <summary>
    /// Ana listenin bir satırı: yazı bilinen bir adla bitiyorsa çevirisi, önündeki simge dışarıda kalacak şekilde
    /// daraltılmış kutusu ve renkleri. Açık renk zemin seçili satırdır (yazısı koyu).
    /// </summary>
    private static (SortedDictionary<string, object> Payload, TextBox Box)? HubItem(Frame frame, PixelRect area, PhoneOcrLine line, bool useTurkishLabels)
    {
        var text = line.Text.Trim();
        var letters = new string(text.Where(char.IsLetter).ToArray()).ToUpperInvariant();
        foreach (var (key, turkish) in HubNames)
        {
            if (!letters.EndsWith(key, StringComparison.Ordinal) || letters.Length - key.Length > 2) continue;
            // Adın ilk harfinin yazıdaki yeri: önündeki fazla harfler (simge) atlanır.
            var skip = letters.Length - key.Length;
            int start = 0, seen = 0;
            for (; start < text.Length; start++)
            {
                if (!char.IsLetter(text[start])) continue;
                if (seen == skip) break;
                seen++;
            }
            var whole = line.Rect.Move(area.X, area.Y);
            var x = whole.X + (int)Math.Round((double)whole.W * start / Math.Max(1, text.Length));
            var rect = new PixelRect(x, whole.Y, Math.Max(1, whole.Right - x), whole.H);
            var bg = Pixel(frame, Math.Min(frame.Width - 1, rect.Right + Math.Max(4, rect.H / 2)), rect.MidY);
            var selected = bg.Low >= 140;
            var payload = new SortedDictionary<string, object>();
            payload["rect"] = new[]
            {
                Round4((double)rect.X / frame.Width), Round4((double)rect.Y / frame.Height),
                Round4((double)rect.W / frame.Width), Round4((double)rect.H / frame.Height),
            };
            payload["bg"] = bg.Hex;
            payload["fg"] = selected ? "#1c1c26" : "#ffffff";
            payload["text"] = useTurkishLabels ? turkish : text[start..];
            payload["sel"] = selected;
            payload["cap"] = Round4((double)rect.H / frame.Height);
            return (payload, rect.ToTextBox(frame.Width, frame.Height));
        }
        return null;
    }

    /// <summary>
    /// Alanın sağ kenarına yakın dikey bir çizgi çoğunlukla menü panelinin koyu mavimsi ya da gri zemini mi; oyun
    /// sahnesindeki rastgele yazılar ana liste sanılmasın.
    /// </summary>
    private static bool LooksLikePanel(Frame frame, PixelRect area)
    {
        var x = area.X + area.W * 9 / 10;
        var panel = 0;
        var total = 0;
        for (var y = area.Y; y < area.Bottom; y += Math.Max(1, area.H / 40))
        {
            var p = Pixel(frame, x, y);
            total++;
            if ((p.High < 90 && p.B - p.G >= 6 && p.B >= p.R) || (p.Low >= 100 && p.High - p.Low <= 14)) panel++;
        }
        return total > 0 && panel * 10 >= total * 8;
    }

    private static Rgb Pixel(Frame frame, int x, int y)
    {
        x = Math.Clamp(x, 0, frame.Width - 1);
        y = Math.Clamp(y, 0, frame.Height - 1);
        var i = y * frame.Stride + x * 4;
        return new Rgb(frame.Pixels[i + 2], frame.Pixels[i + 1], frame.Pixels[i]);
    }

    private static double Round4(double value) => Math.Round(value, 4);

    /// <param name="makeReader">Yazı tanıma motoru; kurulamazsa menü okunmaz.</param>
    /// <param name="makeTranslator">Paketin bilmediği metinler için çeviri motoru.</param>
    /// <param name="pack">Oyun paketindeki hazır çeviri.</param>
    /// <param name="send">Örtü yükü (değişince gönderilir).</param>
    /// <param name="clear">Menü kalkınca örtüyü siler.</param>
    /// <param name="publishImage">Simge resmini adrese çevirir; yoksa resim data adresi olarak gömülür.</param>
    public GtaMenuWatcher(Func<ITextReader?> makeReader, Func<ITextTranslator?> makeTranslator, Func<string, string?> pack,
        Action<SortedDictionary<string, object>> send, Action clear, Func<DateTime>? clock = null, Func<byte[], string>? publishImage = null)
    {
        this.makeReader = makeReader;
        this.makeTranslator = makeTranslator;
        this.pack = pack;
        this.send = send;
        this.clear = clear;
        this.publishImage = publishImage;
        now = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>Kutunun ortası menü örtüsünün altında mı; orada okunan yazı altyazı sayılmaz.</summary>
    public bool Covers(TextBox box)
    {
        IReadOnlyList<TextBox> boxes;
        lock (gate) boxes = covered;
        var cx = (box.Left + box.Right) / 2;
        var cy = (box.Top + box.Bottom) / 2;
        return boxes.Any(s => cx >= s.Left - 0.01 && cx <= s.Right + 0.01 && cy >= s.Top - 0.01 && cy <= s.Bottom + 0.01);
    }

    /// <summary>Kareyi izleyiciye verir; aralık dolmadıysa atlanır. Okuma arka plandaki iş parçacığında yapılır.</summary>
    public void Feed(Frame frame)
    {
        if (disposed) return;
        if (!Enabled())
        {
            Hide();
            return;
        }
        var time = now();
        bool stale;
        lock (gate) stale = shown && (time - lastConfirmed).TotalMilliseconds > StaleMs;
        if (stale)
        {
            Log?.Invoke("menü: doğrulanmadı, kalktı");
            staleClosed = true;
            Hide();
        }
        if ((time - lastFeed).TotalMilliseconds < (hurry ? Math.Min(IntervalMs, HurryMs) : IntervalMs)) return;
        lastFeed = time;
        Volatile.Write(ref pendingFrame, frame);
        if (worker is null)
        {
            lock (gate)
            {
                if (worker is null)
                {
                    worker = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "GTA 6 menü" };
                    worker.Start();
                    Log?.Invoke("menü izleyicisi başladı");
                }
            }
        }
        wake.Set();
    }

    private void Run()
    {
        while (!disposed)
        {
            wake.WaitOne();
            var frame = Interlocked.Exchange(ref pendingFrame, null);
            if (frame is null) continue;
            try
            {
                Step(frame);
            }
            catch (Exception ex)
            {
                Log?.Invoke("menü okunamadı: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    /// <summary>Çeviri gelince son kare yeniden işlenir; yeni kare beklenmeden örtü güncellenir.</summary>
    private void Nudge()
    {
        if (disposed || worker is null) return;
        if (Volatile.Read(ref lastFrame) is { } frame) Interlocked.CompareExchange(ref pendingFrame, frame, null);
        wake.Set();
    }

    public void Dispose()
    {
        disposed = true;
        wake.Set();
    }

    internal void Step(Frame frame)
    {
        Volatile.Write(ref lastFrame, frame);
        hurry = false;
        var time = now();
        if (staleClosed)
        {
            staleClosed = false;
            CloseMenu();
            hubMemo = null;
        }
        if (Reader() is { } phoneReader) MenuStep(frame, phoneReader, time);
    }

    /// <summary>Motorlar değişince (dil, yazı tanıma, çeviri) hafıza ve örtü sıfırlanır.</summary>
    public void Reset()
    {
        lock (gate)
        {
            reader = null;
            translator = null;
            translations.Clear();
            wanted.Clear();
            failed.Clear();
        }
        hubMemo = null;
        CloseMenu();
        tabNamesRead.Clear();
        knownCards.Clear();
        Hide();
    }

    private GtaPhoneReader? Reader()
    {
        lock (gate)
        {
            if (reader is not null) return reader;
        }
        ITextReader? textReader;
        try
        {
            textReader = makeReader();
        }
        catch (Exception ex)
        {
            textReader = null;
            Log?.Invoke("menü okuyucusu kurulamadı: " + ex.GetType().Name + ": " + ex.Message);
        }
        if (textReader is null)
        {
            if (!readerMissingLogged) Log?.Invoke("menü okuyucusu yok (yazı tanıma kurulamadı)");
            readerMissingLogged = true;
            return null;
        }
        lock (gate) return reader ??= new GtaPhoneReader(textReader);
    }

    /// <summary>Yükü gönderir (öncekiyle aynıysa göndermez) ve menünün hâlâ ekranda olduğunu doğrular.</summary>
    private void Publish(SortedDictionary<string, object> payload, IReadOnlyList<TextBox> boxes)
    {
        var json = JsonSerializer.Serialize(payload);
        lock (gate)
        {
            covered = boxes;
            lastConfirmed = now();
            if (json == lastSent) return;
            lastSent = json;
            shown = true;
        }
        send(payload);
    }

    private void Hide()
    {
        lock (gate)
        {
            covered = Array.Empty<TextBox>();
            if (!shown) return;
            shown = false;
            lastSent = null;
            pictures.Clear();
            placed.Clear();
            wanted.Clear();
        }
        clear();
    }

    /// <summary>Öğenin kare oranındaki yeri; önceki yerinden en çok <see cref="Jitter"/> oynadıysa önceki yer kalır.</summary>
    private double[] Placed(string key, PixelRect rect, Frame frame)
    {
        var fraction = rect.Fraction(frame.Width, frame.Height);
        lock (gate)
        {
            if (placed.TryGetValue(key, out var old) && old.Zip(fraction).All(pair => Math.Abs(pair.First - pair.Second) <= Jitter))
                return old;
            placed[key] = fraction;
            return fraction;
        }
    }

    /// <summary>
    /// Metnin çevirisi: önce hafıza, sonra oyun paketi. Yoksa null (çeviri motoruna <see cref="Want"/> ile istenir).
    /// Kesik ("..." ya da "…" ile biten) metnin çevirisi de "…" ile biter.
    /// </summary>
    private string? Translation(string en)
    {
        var (request, cut) = Prepare(en);
        if (request.Length == 0) return "";
        string? value;
        lock (gate) translations.TryGetValue(request, out value);
        if (value is null)
        {
            try
            {
                value = pack(en) ?? (cut ? pack(request) : null);
            }
            catch
            {
                value = null;
            }
            if (value is { Length: > 0 })
            {
                lock (gate) translations[request] = value;
            }
        }
        if (string.IsNullOrWhiteSpace(value)) return null;
        return cut ? value.Trim().TrimEnd('.', '…', ' ') + "…" : value.Trim();
    }

    /// <summary>
    /// Çeviriye gidecek metin. Kart yazısı "..." ile kesilmişse son (yarım kalmış) sözcük de atılır, böylece çeviri
    /// yarım sözcüğe takılmaz.
    /// </summary>
    internal static (string Request, bool Cut) Prepare(string en)
    {
        var text = en.Trim();
        if (!text.EndsWith("...", StringComparison.Ordinal) && !text.EndsWith('…')) return (text, false);
        text = text.TrimEnd('.', '…', ' ');
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 3) text = string.Join(' ', words[..^1]);
        return (text.TrimEnd(',', ';', ':', ' '), true);
    }

    /// <summary>Ekranda çevirisi eksik metinler; yalnız bunlar çevrilir (menü değişince eski istekler düşer).</summary>
    private void Want(List<string> texts)
    {
        lock (gate)
        {
            wanted.Clear();
            foreach (var text in texts.Select(text => Prepare(text).Request).Where(text => text.Length > 0))
            {
                if (!wanted.Contains(text)) wanted.Add(text);
            }
        }
        if (texts.Count > 0) Pump();
    }

    /// <summary>
    /// İstenen metinleri arka planda çevirir; çevrimiçi motora altışar, yerel motora birer birer verir. Başarısız metin
    /// 20 sn yeniden denenmez. Her çeviriden sonra son kare yeniden işlenir.
    /// </summary>
    private void Pump()
    {
        if (Interlocked.CompareExchange(ref translating, 1, 0) != 0) return;
        Task.Run(async () =>
        {
            try
            {
                while (!disposed)
                {
                    ITextTranslator? engine;
                    lock (gate) engine = translator;
                    if (engine is null)
                    {
                        try
                        {
                            engine = makeTranslator();
                        }
                        catch (Exception ex)
                        {
                            Log?.Invoke("menü çeviri motoru kurulamadı: " + ex.Message);
                        }
                        if (engine is null) break;
                        lock (gate) translator ??= engine;
                    }
                    var online = engine is IOnlineTranslator;
                    List<string> batch;
                    lock (gate)
                    {
                        var time = now();
                        batch = wanted
                            .Where(text => !translations.ContainsKey(text) && !inFlight.Contains(text) &&
                                           !(failed.TryGetValue(text, out var at) && (time - at).TotalSeconds < 20))
                            .Take(online ? 6 : 1)
                            .ToList();
                        foreach (var text in batch) inFlight.Add(text);
                    }
                    if (batch.Count == 0) break;
                    try
                    {
                        IReadOnlyList<string> results = batch.Count == 1
                            ? [await engine.TranslateAsync(batch[0]).ConfigureAwait(false)]
                            : await engine.TranslateAllAsync(batch).ConfigureAwait(false);
                        lock (gate)
                        {
                            // Dil değiştirilirken tamamlanan eski isteği kaydetme.
                            if (!ReferenceEquals(engine, translator)) continue;
                            for (var i = 0; i < batch.Count && i < results.Count; i++)
                            {
                                if (!string.IsNullOrWhiteSpace(results[i])) translations[batch[i]] = results[i].Trim();
                            }
                        }
                        Nudge();
                    }
                    catch (Exception ex)
                    {
                        lock (gate)
                        {
                            if (!ReferenceEquals(engine, translator)) continue;
                            foreach (var text in batch) failed[text] = now();
                        }
                        Log?.Invoke("menü çevrilemedi: " + ex.Message);
                    }
                    finally
                    {
                        lock (gate)
                        {
                            foreach (var text in batch) inFlight.Remove(text);
                        }
                    }
                }
            }
            finally
            {
                Volatile.Write(ref translating, 0);
            }
        });
    }

    /// <summary>"WANTED HEAT" → "Wanted Heat": büyük harfli menü yazısı paket ve motor için cümle düzenine getirilir.</summary>
    private static string TitleCase(string words) =>
        string.Join(' ', words.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));

    /// <summary>Karedeki bir parçanın (simge, kart resmi) resim adresi; anahtar başına bir kez üretilir.</summary>
    private string? Picture(Frame frame, PixelRect rect, int height, string key)
    {
        lock (gate)
        {
            if (pictures.TryGetValue(key, out var known)) return known;
        }
        var png = PhonePng.Encode(frame, rect, height);
        if (png is null) return null;
        var url = publishImage is { } publish ? publish(png) : "data:image/png;base64," + Convert.ToBase64String(png);
        lock (gate)
        {
            pictures[key] = url;
            return url;
        }
    }

    private static string Letters(string text) => new([.. text.ToUpperInvariant().Where(char.IsLetter)]);

    /// <summary>
    /// Bir karede menüyü bulur ve yayınlar. Üstte sekme çubuğu varsa sekmeler ve (haritadaysa) kartlar; çubuk yoksa
    /// imlecin gösterdiği kart ya da ana liste. Menü açılırken iki kare doğrulanır, kapanırken iki kare beklenir.
    /// </summary>
    private bool MenuStep(Frame frame, GtaPhoneReader phoneReader, DateTime time)
    {
        var bar = GtaMenuVision.HubBar(frame);
        var onMap = GtaMenuVision.MapStrip(frame);
        var cursorBox = onMap || bar is null ? GtaMenuVision.CursorCard(frame) : null;
        MenuCard? marker = null;
        if (bar is null && !onMap)
        {
            // Sekme çubuğu yok: harita dışında bir işaretin kartı ya da ana liste.
            if (cursorBox is { Line: not null, Label: false }) marker = Card(cursorCard, cursorBox, frame, phoneReader, time);
            if (marker is not { Title.Length: > 0 })
            {
                var list = HubList(frame, phoneReader, time, out var hubCovers);
                if (list is not null)
                {
                    menuMisses = 0;
                    fixedCard.Clear();
                    cursorCard.Clear();
                    if (!menuShown) Log?.Invoke($"menü: ana liste, {list.Count} satır");
                    menuShown = true;
                    Publish(new SortedDictionary<string, object>
                    {
                        ["kind"] = "menu",
                        ["tabs"] = new List<object>(),
                        ["cards"] = new List<object>(),
                        ["list"] = LocalizedHub(list),
                        ["full"] = false,
                    }, hubCovers);
                    return true;
                }
                menuHits = 0;
                if (!menuShown) return false;
                if (++menuMisses < 2)
                {
                    hurry = true;
                    return true;
                }
                CloseMenu();
                hubMemo = null;
                Log?.Invoke("menü: kalktı");
                Hide();
                return false;
            }
        }
        menuMisses = 0;
        if (!menuShown && marker is null && ++menuHits < 2)
        {
            hurry = true;
            return true;
        }
        var tabs = Tabs(frame, phoneReader, bar);
        var cards = new List<(string Key, MenuCard Card)>();
        if (onMap)
        {
            if (Card(fixedCard, GtaMenuVision.FixedCard(frame), frame, phoneReader, time) is { } card) cards.Add(("card", card));
            if (Card(cursorCard, cursorBox, frame, phoneReader, time) is { } cursor)
                cards.Add(("cursor", WithPrompts(cursor, cursorBox, marker: false, frame, phoneReader, time)));
        }
        else
        {
            fixedCard.Clear();
            if (marker is not null) cards.Add(("cursor", WithPrompts(marker, cursorBox, marker: true, frame, phoneReader, time)));
            else cursorCard.Clear();
        }
        if (!menuShown)
            Log?.Invoke($"menü: {tabs.Count} sekme, {(onMap ? "harita" : marker is null ? "harita değil" : "işaret")}, {cards.Count} kart");
        menuShown = true;
        var covers = tabs.Select(t => t.Rect.ToTextBox(frame.Width, frame.Height)).ToList();
        // Sekme çubuğu varken menü ekranın çoğunu kaplar; altındaki yazılar altyazı değildir.
        if (bar is not null) covers.Add(new TextBox(0, 0, 0.75, 0.88));
        foreach (var (_, card) in cards)
        {
            covers.Add(card.Rect.ToTextBox(frame.Width, frame.Height));
            if (card.Below > card.Rect.Bottom)
                covers.Add((card.Rect with { Y = card.Rect.Bottom, H = card.Below - card.Rect.Bottom }).ToTextBox(frame.Width, frame.Height));
        }
        Publish(MenuPayload(frame, tabs, cards, bar is not null), covers);
        return true;
    }

    /// <summary>
    /// İmleç kartının altındaki düğme ipuçlarını ekler. İpuçları kart değişene dek hatırlanır, belli
    /// aralıkla yeniden okunur; yazı tanıma bir sözcüğü az farklı okuduysa eski yazı kalır (örtü titremesin).
    /// </summary>
    private MenuCard WithPrompts(MenuCard card, MenuBox? box, bool marker, Frame frame, GtaPhoneReader phoneReader, DateTime time)
    {
        var slot = cursorCard;
        if (card.Label || (!marker && !GtaMenuCards.HasPrompts(frame, card.Rect)))
        {
            slot.Prompts = [];
            slot.PromptsOf = "";
            return card;
        }
        var owner = card.Title.Length > 0 ? card.Title : card.Rows[0].Text;
        if (slot.PromptsOf != owner)
        {
            slot.Prompts = [];
            slot.PromptsOf = owner;
            slot.PromptsAt = DateTime.MinValue;
            slot.PromptMisses = 0;
        }
        var every = slot.Prompts.Count == 0 && slot.PromptMisses < 6 ? PromptsRetryMs : PromptsEveryMs;
        if (box is not null && (time - slot.PromptsAt).TotalMilliseconds >= every)
        {
            slot.PromptsAt = time;
            var read = GtaMenuCards.ReadPrompts(frame, phoneReader, box);
            if (read.Count == 0)
            {
                if (++slot.PromptMisses >= 2) slot.Prompts = [];
            }
            else
            {
                slot.PromptMisses = 0;
                slot.Prompts = read.Select(p =>
                {
                    var old = slot.Prompts.FirstOrDefault(o => TextMatch.IsSimilar(o.Text, p.Text, 0.8));
                    return old is not null ? p with { Text = old.Text } : p;
                }).ToList();
            }
        }
        // Kartın altındaki boşluk (1080p'de işaret kartında 92, harita kartında 58 piksel) da örtülür.
        var gap = (int)Math.Round(frame.Height * (marker ? 92 : 58) / 1080.0);
        return card with
        {
            Prompts = slot.Prompts,
            Below = Math.Max(card.Rect.Bottom + gap, slot.Prompts.Select(p => p.Rect.MidY + frame.Height * 20 / 1080).DefaultIfEmpty(0).Max()),
        };
    }

    private void CloseMenu()
    {
        menuShown = false;
        menuHits = 0;
        menuMisses = 0;
        tabsMemo = null;
        fixedCard.Clear();
        cursorCard.Clear();
    }

    /// <summary>Üst sekmeler; çubuğun izi (seçili sekme, sekme sayısı ve yazılar) değişmedikçe yeniden okunmaz.</summary>
    private List<MenuTab> Tabs(Frame frame, GtaPhoneReader phoneReader, MenuBar? bar)
    {
        if (bar is null) return [];
        byte[] signature =
        [
            (byte)bar.Selected, (byte)bar.Words.Count,
            .. TextMask(frame, GtaMenuVision.Area(frame, 0.28, 0.024, 0.44, 0.0375), 64, 4, p => GtaMenuVision.White(p) || GtaMenuVision.Tinted(p)),
        ];
        if (tabsMemo is { } memo && memo.Tabs.Count > 0 && SameMask(memo.Signature, signature)) return memo.Tabs;
        var tabs = ReadTabs(frame, phoneReader, bar);
        tabsMemo = (signature, tabs);
        return tabs;
    }

    /// <summary>
    /// Bir kart yerindeki kart. Kutunun izi aynıysa son okuma (yeni yerine taşınmış olarak) kullanılır; bilinen bir kartın
    /// iziyse o kart. İz değiştiyse iki kare aynı kalması beklenir, sonra kart okunur. Kutu bir kare kaybolursa kart kalır.
    /// </summary>
    private MenuCard? Card(CardSlot slot, MenuBox? box, Frame frame, GtaPhoneReader phoneReader, DateTime time)
    {
        if (box is null)
        {
            if (slot.Card is not null && ++slot.Misses < 2)
            {
                hurry = true;
                return slot.Card;
            }
            slot.Clear();
            return null;
        }
        slot.Misses = 0;
        var mask = CardMask(frame, box);
        var steady = slot.Seen is { } seen && SameMask(seen, mask);
        slot.Seen = mask;
        if (slot.Mask is { } last)
        {
            if (SameMask(last, mask) && (slot.Card is not null || (time - slot.ReadAt).TotalMilliseconds < CardEveryMs))
                return slot.Card is { } card ? At(card, box) : null;
            if (slot.Card is not null && !NearMask(last, mask)) slot.Card = null;
        }
        var known = knownCards.FirstOrDefault(k => SameMask(k.Mask, mask)).Card;
        if (known is not null)
        {
            (slot.Card, slot.Mask, slot.ReadAt) = (At(known, box), mask, time);
            return slot.Card;
        }
        if (!steady)
        {
            hurry = true;
            return slot.Card;
        }
        if (slot.Card is not null && (time - slot.ReadAt).TotalMilliseconds < CardEveryMs) return slot.Card;
        var read = GtaMenuCards.Read(frame, phoneReader, box);
        if (read is not null || slot.Card is null) slot.Card = read;
        (slot.Mask, slot.ReadAt) = (mask, time);
        if (read is not null)
        {
            Log?.Invoke($"harita kartı: {(read.Label ? "etiket" : "kart")}, {read.Rows.Count} satır");
            if (knownCards.Count >= 40) knownCards.RemoveAt(0);
            knownCards.Add((mask, read));
        }
        return slot.Card;
    }

    /// <summary>Kartı kutunun yeni yerine taşır (harita kayınca kart da kayar; yeniden okumaya gerek yok).</summary>
    private static MenuCard At(MenuCard card, MenuBox box)
    {
        var dx = box.Rect.X - card.Rect.X;
        var dy = box.Rect.Y - card.Rect.Y;
        if (dx == 0 && dy == 0) return card;
        return card with
        {
            Rect = card.Rect.Move(dx, dy),
            Picture = card.Picture?.Move(dx, dy),
            Below = card.Below + dy,
            Rows = [.. card.Rows.Select(r => r with { Icon = r.Icon?.Move(dx, dy), ValueRect = r.ValueRect?.Move(dx, dy) })],
        };
    }

    /// <summary>Kartın üst çizgisinin altındaki yazı izi (1080p'de 12 piksellik hücreler); başta hücre sayıları.</summary>
    private static byte[] CardMask(Frame frame, MenuBox box)
    {
        var cell = Math.Max(6, frame.Height * 12 / 1080);
        var top = box.LineHeight + 2;
        var area = new PixelRect(box.Rect.X + cell / 2, box.Rect.Y + top, box.Rect.W - cell, Math.Max(cell, box.Rect.H - top - 2));
        var cols = Math.Max(1, area.W / cell);
        var rows = Math.Max(1, (int)Math.Round((double)area.H / cell));
        return [(byte)Math.Min(255, cols), (byte)Math.Min(255, rows), .. TextMask(frame, area, cols, rows, GtaMenuVision.Ink)];
    }

    /// <summary>İki iz aynı mı: hiçbir hücre çok, en çok iki hücre belirgin farklı değil ve ortalama fark küçük.</summary>
    private static bool SameMask(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length < 3 || a[0] != b[0] || a[1] != b[1]) return false;
        var sum = 0;
        var changed = 0;
        for (var i = 2; i < a.Length; i++)
        {
            var d = Math.Abs(a[i] - b[i]);
            if (d > 110) return false;
            if (d > 48) changed++;
            sum += d;
        }
        return changed <= 2 && sum / (a.Length - 2) < 5;
    }

    /// <summary>İki iz yakın mı (aynı kartın biraz farklı görünüşü); uzaksa eski kart bırakılır.</summary>
    private static bool NearMask(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length < 3 || a[0] != b[0] || a[1] != b[1]) return false;
        var sum = 0;
        for (var i = 2; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / (a.Length - 2) < 7;
    }

    /// <summary>Alanı <paramref name="cols"/> × <paramref name="rows"/> hücreye böler; her hücrede yazı pikseli oranı (0–255).</summary>
    private static byte[] TextMask(Frame frame, PixelRect area, int cols, int rows, Func<Rgb, bool> ink)
    {
        var mask = new byte[cols * rows];
        for (var row = 0; row < rows; row++)
        {
            for (var col = 0; col < cols; col++)
            {
                var x0 = area.X + col * area.W / cols;
                var x1 = area.X + (col + 1) * area.W / cols;
                var y0 = area.Y + row * area.H / rows;
                var y1 = area.Y + (row + 1) * area.H / rows;
                var hits = 0;
                var total = 0;
                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        total++;
                        if (ink(GtaPhoneVision.Px(frame, x, y))) hits++;
                    }
                }
                mask[row * cols + col] = (byte)(total == 0 ? 0 : hits * 255 / total);
            }
        }
        return mask;
    }

    /// <summary>
    /// Çubuktaki sekmeler (baştaki ve sondaki omuz düğmesi hariç). Sekmenin adı bir kez okunur ve yerine göre
    /// hatırlanır; zemin ve yazı rengi her seferinde kareden alınır.
    /// </summary>
    private List<MenuTab> ReadTabs(Frame frame, GtaPhoneReader phoneReader, MenuBar bar)
    {
        var tabs = new List<MenuTab>();
        for (var i = 1; i < bar.Words.Count - 1; i++)
        {
            var word = bar.Words[i];
            var padX = (int)(word.H * 0.6);
            var padY = (int)(word.H * 0.45);
            var box = new PixelRect(word.X - padX, word.Y - padY, word.W + 2 * padX, word.H + 2 * padY);
            var en = tabNamesRead.FirstOrDefault(t => Math.Abs(t.Word.X - word.X) <= 4 && Math.Abs(t.Word.W - word.W) <= 5).En;
            if (en is null)
            {
                var read = string.Join(' ', phoneReader.ReadLines(frame, box).Select(l => l.Text));
                en = string.Join(' ', read.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(token => !ShoulderButton().IsMatch(token))).Trim();
                if (Letters(en).Length < 2) continue;
                tabNamesRead.Add((word, en));
            }
            var bg = GtaMenuVision.Background(frame, box, word);
            // Yazı rengi: önce parlak yazı pikselleri, yoksa tüm yazı pikselleri.
            var ink = new List<Rgb>();
            for (var y = word.Y; y < word.Bottom; y++)
            {
                for (var x = word.X; x < word.Right; x++)
                {
                    var p = GtaPhoneVision.Px(frame, x, y);
                    if (p.High >= 190 && (GtaMenuVision.White(p) || GtaMenuVision.Tinted(p))) ink.Add(p);
                }
            }
            if (ink.Count == 0)
            {
                for (var y = word.Y; y < word.Bottom; y++)
                {
                    for (var x = word.X; x < word.Right; x++)
                    {
                        var p = GtaPhoneVision.Px(frame, x, y);
                        if (GtaMenuVision.White(p) || GtaMenuVision.Tinted(p)) ink.Add(p);
                    }
                }
            }
            tabs.Add(new MenuTab(box, word, bg, ink.Count > 0 ? GtaPhoneVision.Median(ink) : new Rgb(255, 255, 255), i == bar.Selected, en));
        }
        return tabs;
    }

    /// <summary>Sekmenin çevirisi: bilinen ad (yazı tanıma bir harf kaçırsa da), değilse paket ya da motor. Adlar çevrilmez.</summary>
    private string? TabTranslation(string en, List<string> missing)
    {
        var key = Letters(en);
        if (TabKeepNames.Contains(key)) return null;
        if (UseTurkishLabels)
        {
            if (TabNames.TryGetValue(key, out var known)) return known;
            var near = TabNames.Keys.FirstOrDefault(name => name.Length >= 4 && TextMatch.IsSimilar(name, key, 0.8));
            if (near is not null) return TabNames[near];
        }
        var title = TitleCase(en);
        if (Translation(title) is { } translated) return translated.ToUpper(Culture());
        missing.Add(title);
        return null;
    }

    /// <summary>Büyük harfli yazının çevirisi, yine büyük harfle. Tek harf ve araç modeli ("'69 …") olduğu gibi kalır.</summary>
    private string? CapsTranslation(string en, List<string> missing)
    {
        if (en.Count(char.IsLetter) < 2 || ModelName().IsMatch(en)) return en;
        var translated = Translation(en) ?? Translation(TitleCase(en));
        if (translated is not null) return Upper(translated, en);
        missing.Add(TitleCase(en));
        return null;
    }

    /// <summary>
    /// Çeviriyi büyük harfe çevirir. İngilizcede de geçen sözcükler (adlar) değişmeden büyütülür (Türkçe "İ"
    /// olmaz); kesmeden sonraki Türkçe ek kültüre göre büyütülür.
    /// </summary>
    internal string Upper(string translated, string en)
    {
        var names = en.Split([' ', '-', '\'', '’'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Core(w).ToUpperInvariant())
            .Where(w => w.Length > 1)
            .ToHashSet();
        return string.Join(' ', translated.Split(' ').Select(word =>
        {
            var apostrophe = word.IndexOfAny(['\'', '’']);
            var stem = apostrophe > 0 ? word[..apostrophe] : word;
            if (!names.Contains(Core(stem).ToUpperInvariant())) return word.ToUpper(Culture());
            return stem.ToUpperInvariant() + word[stem.Length..].ToUpper(Culture());
        }));

        static string Core(string word) => new([.. word.Where(char.IsLetterOrDigit)]);
    }

    /// <summary>Satırın değerindeki sözcükler çevrilir; sayılar ve birimler yerinde kalır.</summary>
    private string ValueTranslation(string value, List<string> missing)
    {
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Any(char.IsLetter) && !t.Any(char.IsAsciiDigit))
            .ToList();
        if (words.Count == 0) return value;
        var text = string.Join(' ', words);
        var at = value.IndexOf(text, StringComparison.Ordinal);
        var translated = CapsTranslation(at < 0 ? value : text, missing);
        if (translated is null) return value;
        if (at >= 0) return value[..at] + translated + value[(at + text.Length)..];
        return translated;
    }

    /// <summary>Düğme ipucunun çevirisi: önce bilinen arayüz komutları, sonra paket ya da motor.</summary>
    private string? PromptTranslation(string en, List<string> missing)
    {
        var known = UseTurkishLabels ? UiPrompts.Translate(en) : null;
        var translated = known ?? Translation(TitleCase(en));
        if (translated is not null) return Upper(translated.Trim().TrimEnd('!', '.').Trim(), en);
        missing.Add(TitleCase(en));
        return null;
    }

    /// <summary>Sekmelerin ve kartların örtü yükü; çevirisi eksik metinler çeviriye istenir.</summary>
    private SortedDictionary<string, object> MenuPayload(Frame frame, List<MenuTab> tabs, List<(string Key, MenuCard Card)> cards, bool full)
    {
        var width = frame.Width;
        var height = frame.Height;
        var missing = new List<string>();
        var cardItems = new List<object>();
        foreach (var (key, card) in cards)
        {
            if (CardItem(frame, key, card, missing) is { } item) cardItems.Add(item);
        }
        var tabItems = new List<object>();
        foreach (var tab in tabs)
        {
            var text = TabTranslation(tab.En, missing);
            if (text is null) continue;
            tabItems.Add(new SortedDictionary<string, object>
            {
                ["rect"] = Placed("tab:" + tab.En, tab.Rect, frame),
                ["bg"] = tab.Bg.Hex,
                ["fg"] = tab.Fg.Hex,
                ["text"] = text,
                ["sel"] = tab.Selected,
                ["cap"] = Math.Round((double)tab.Text.H / height, 4),
            });
        }
        Want(missing);
        return new SortedDictionary<string, object>
        {
            ["kind"] = "menu",
            ["tabs"] = tabItems,
            ["cards"] = cardItems,
            ["full"] = full,
        };
    }

    /// <summary>
    /// Kartın örtü yükü: başlık, satırlar (simge ve değerleriyle), kenar rengi, resim ve düğme ipuçları. Başlık ya da
    /// uzun bir satır henüz çevrilmediyse kart hiç gösterilmez (yarı İngilizce kart çıkmasın).
    /// </summary>
    private SortedDictionary<string, object>? CardItem(Frame frame, string key, MenuCard card, List<string> missing)
    {
        var complete = true;
        var name = card.Title.Length > 0 ? card.Title : card.Rows[0].Text;
        var title = "";
        if (card.Title.Length > 0)
        {
            if (CapsTranslation(card.Title, missing) is { } translatedTitle) title = translatedTitle;
            else complete = false;
        }
        var rows = new List<object>();
        var texts = new List<string>();
        foreach (var row in card.Rows)
        {
            string text;
            if (row.Caps)
            {
                text = CapsTranslation(row.Text, missing) ?? row.Text;
            }
            else if (row.Text.Length == 0)
            {
                text = "";
            }
            else if (Translation(row.Text) is { } translated)
            {
                text = translated;
            }
            else
            {
                missing.Add(row.Text);
                text = row.Text;
                // Simgeli kısa satır İngilizce kalabilir; uzun ya da simgesiz satır kartı bekletir.
                if (row.Icon is null || row.Text.Split(' ').Length > 4) complete = false;
            }
            var item = new SortedDictionary<string, object> { ["text"] = text };
            if (row.Caps) item["caps"] = true;
            else if (text.Length > 0) texts.Add(text);
            if (row.Icon is { } icon)
            {
                var picture = Picture(frame, icon, 48, "icon:" + key + ":" + name + ":" + row.Text + ":" + IconState(frame, icon));
                if (picture is not null)
                {
                    item["icon"] = picture;
                    item["iconH"] = Math.Round((double)icon.H / frame.Height, 4);
                }
            }
            if (row.Value.Length > 0)
            {
                item["value"] = ValueTranslation(row.Value, missing);
                // Renkli değer okunaklı kalsın diye parlatılır.
                if (row.ValueColor is { } color && color.High - color.Low >= 40) item["valueFg"] = Bright(color).Hex;
            }
            else if (row.ValueRect is { } valueRect)
            {
                var picture = Picture(frame, valueRect, 48, "value:" + key + ":" + name + ":" + row.Text);
                if (picture is not null)
                {
                    item["valuePic"] = picture;
                    item["valueH"] = Math.Round((double)valueRect.H / frame.Height, 4);
                }
            }
            rows.Add(item);
        }
        if (!complete) return null;
        var payload = new SortedDictionary<string, object>
        {
            ["rect"] = Placed(key + ":" + name, card.Rect, frame),
            ["rows"] = rows,
            ["title"] = title,
            ["titleH"] = CardTitleHeight,
            ["text"] = string.Join(' ', texts),
            ["textH"] = CardTextHeight,
            ["bg"] = card.Bg.Hex,
        };
        if (card.Head.Length > 0) payload["head"] = CapsTranslation(card.Head, missing) ?? card.Head;
        if (card.Label) payload["label"] = true;
        if (card.Border is { } border)
        {
            payload["border"] = border.Hex;
            payload["borderH"] = Math.Round((double)card.BorderHeight / frame.Height, 4);
        }
        if (card.Picture is { } cardPicture && Picture(frame, cardPicture, 56, "card:" + card.Title) is { } pic) payload["pic"] = pic;
        if (card.Below > card.Rect.Bottom)
            payload["area"] = Placed("area:" + key + ":" + name, card.Rect with { H = card.Below - card.Rect.Y }, frame);
        var prompts = new List<object>();
        foreach (var prompt in card.Prompts)
        {
            var text = PromptTranslation(prompt.Text, missing);
            if (text is null) continue;
            prompts.Add(new SortedDictionary<string, object>
            {
                ["rect"] = Placed("prompt:" + name + ":" + prompt.Text, prompt.Rect, frame),
                ["text"] = text,
            });
        }
        if (prompts.Count > 0) payload["prompts"] = prompts;
        return payload;
    }

    /// <summary>Rengi en parlak kanalı 215 olacak şekilde açar (tonu korunur).</summary>
    private static Rgb Bright(Rgb c) =>
        c.High is < 215 and not 0 ? new Rgb(c.R * 215 / c.High, c.G * 215 / c.High, c.B * 215 / c.High) : c;

    /// <summary>
    /// Simgenin dolu / boş hali (yazı pikseli oranı, 0–10). Aynı satırın simgesi değişince resim
    /// yeniden üretilsin diye anahtara katılır.
    /// </summary>
    private static int IconState(Frame frame, PixelRect icon)
    {
        var hits = 0;
        var total = 0;
        for (var y = icon.Y; y < icon.Bottom; y += 2)
        {
            for (var x = icon.X; x < icon.Right; x += 2)
            {
                total++;
                if (GtaMenuVision.Ink(GtaPhoneVision.Px(frame, x, y))) hits++;
            }
        }
        return total == 0 ? 0 : hits * 10 / total;
    }

    /// <summary>Yıllı araç modeli ("'69 ", "’87 "): ad olduğu için çevrilmez.</summary>
    [GeneratedRegex("^['’‘`]\\d\\d ")]
    private static partial Regex ModelName();

    /// <summary>Sekme çubuğunun iki ucundaki omuz düğmesi ("L1", "R1"; "Rl", "LI" gibi okunabilir).</summary>
    [GeneratedRegex("^[LR][1Il|]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShoulderButton();
}
