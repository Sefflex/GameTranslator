// SPDX-License-Identifier: AGPL-3.0-only

// GTA 6 menü okumasının (GtaMenuVision, GtaMenuCards, GtaMenuWatcher, LineTemplate) Swift eşdeğerlik vektörleri.
// Sentetik kareler (sekme çubuğu, harita şeridi, kartlar, ana liste; menü olmayan kareler) çizilir, sahte bir yazı
// tanıyıcı yazıları çizim sözlüğünden "okur"; girdiler, yazı tanımaya giden her görüntünün özeti ve çıktılar JSON'a yazılır.
// Kullanım (bu klasörde): dotnet run -p:EnableWindowsTargeting=true -- ../../../core/Tests/GameTranslatorCoreTests/Fixtures/menu-vectors.json
// Derleme adı GameTranslator.Core.Tests'tir: çekirdeğin InternalsVisibleTo izniyle iç işlevlerine (Step, Read…) erişir.

using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameTranslator.Core;

namespace MenuVectors;

/// <summary>Çizim tuvali (BGRA).</summary>
internal sealed class Canvas(int width, int height)
{
    public readonly int Width = width;
    public readonly int Height = height;
    public readonly byte[] Pixels = new byte[width * height * 4];

    public void Set(int x, int y, Rgb c)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) return;
        var o = (y * Width + x) * 4;
        Pixels[o] = (byte)c.B;
        Pixels[o + 1] = (byte)c.G;
        Pixels[o + 2] = (byte)c.R;
        Pixels[o + 3] = 255;
    }

    public Rgb Get(int x, int y)
    {
        var o = (y * Width + x) * 4;
        return new Rgb(Pixels[o + 2], Pixels[o + 1], Pixels[o]);
    }

    public void Fill(int x, int y, int w, int h, Rgb c)
    {
        for (var j = y; j < y + h; j++)
            for (var i = x; i < x + w; i++)
                Set(i, j, c);
    }

    public void Fill(Func<int, int, Rgb> color)
    {
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width; x++)
                Set(x, y, color(x, y));
    }

    public Frame ToFrame() => new((byte[])Pixels.Clone(), Width, Height, Width * 4);
}

/// <summary>Kareye çizilen yazıların sözlüğü: boyutundan (genişlik, yükseklik) yazıya. Sahte tanıyıcı bundan okur.</summary>
internal static class Ink
{
    public static readonly List<(int W, int H, string Text)> Items = [];

    /// <summary>Yazıyı yapay harflerle çizer: harf 3 piksel, harf arası 1, sözcük arası 4 piksel. Kutusunu döner.</summary>
    public static PixelRect Text(Canvas c, int x, int y, string text, int h, Rgb color, string? read = null, Rgb? outline = null)
    {
        var cx = x;
        var right = x;
        var k = 0;
        var pixels = new List<(int X, int Y)>();
        foreach (var ch in text)
        {
            if (ch == ' ')
            {
                cx += 3;
                continue;
            }
            k = ch + k * 7;
            for (var j = 0; j < h; j++)
            {
                pixels.Add((cx, y + j));
                if (j == 0 || j == h - 1 || (k % 2 == 0 && j == h / 2)) pixels.Add((cx + 1, y + j));
                if (k % 3 != 1 || j <= h / 2 || j == h - 1) pixels.Add((cx + 2, y + j));
            }
            right = cx + 3;
            cx += 4;
        }
        if (outline is { } o)
        {
            var set = pixels.ToHashSet();
            foreach (var (px, py) in pixels)
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                        if (!set.Contains((px + dx, py + dy))) c.Set(px + dx, py + dy, o);
        }
        foreach (var (px, py) in pixels) c.Set(px, py, color);
        var rect = new PixelRect(x, y, right - x, h);
        Register(rect.W, rect.H, read ?? text);
        return rect;
    }

    public static void Register(int w, int h, string text)
    {
        foreach (var item in Items)
        {
            if (item.W == w && item.H == h && item.Text != text)
                throw new InvalidOperationException($"boyut çakışması: '{text}' ({w}×{h}) ile '{item.Text}' ({item.W}×{item.H})");
        }
        if (!Items.Any(i => i.W == w && i.H == h)) Items.Add((w, h, text));
    }

    public static string? Lookup(int w, int h)
    {
        return Items.FirstOrDefault(i => i.W == w && i.H == h).Text;
    }
}

/// <summary>
/// Sahte yazı tanıyıcı: görüntüde satırları ve satırdaki kümeleri (6 pikselden geniş boşlukla ayrılmış) bulur, kümenin
/// kaynak boyutundan (görüntü 3 kat büyütülmüş gelir) yazıyı sözlükten alır. Her çağrıyı (boyut, özet, çıktı) kaydeder.
/// </summary>
internal sealed class FakeReader : ITextReader
{
    public readonly List<JsonObject> Calls = [];

    public string Read(Frame image) => string.Join('\n', ReadLines(image, false).Lines.Select(l => l.Text));

    public Reading ReadLines(Frame image, bool deep)
    {
        var lines = Recognize(image);
        var call = new JsonObject
        {
            ["w"] = image.Width,
            ["h"] = image.Height,
            ["hash"] = Program.Hash(image),
            ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)new JsonObject
            {
                ["text"] = l.Text,
                ["box"] = new JsonArray(l.Box!.Value.Left, l.Box.Value.Top, l.Box.Value.Right, l.Box.Value.Bottom),
            })]),
        };
        Calls.Add(call);
        return new Reading(lines);
    }

    private static int Luma(Frame f, int x, int y)
    {
        var o = y * f.Stride + x * 4;
        return (f.Pixels[o + 2] * 3 + f.Pixels[o + 1] * 6 + f.Pixels[o]) / 10;
    }

    private static List<TextLine> Recognize(Frame f)
    {
        const int scale = 3;
        var w = f.Width;
        var h = f.Height;
        var ink = new bool[w * h];
        var rowInk = new int[h];
        for (var y = 0; y < h; y++)
        {
            var bg = Luma(f, 0, y);
            for (var x = 0; x < w; x++)
            {
                if (Math.Abs(Luma(f, x, y) - bg) <= 30) continue;
                ink[y * w + x] = true;
                rowInk[y]++;
            }
        }
        var result = new List<TextLine>();
        var start = -1;
        var last = -1;
        for (var y = 0; y <= h; y++)
        {
            var has = y < h && rowInk[y] >= 2;
            if (has && start >= 0 && y - last > 3)
            {
                Line(start, last);
                start = -1;
            }
            if (has)
            {
                if (start < 0) start = y;
                last = y;
            }
        }
        if (start >= 0) Line(start, last);
        return result;

        void Line(int top, int bottom)
        {
            // Sütun kümeleri.
            var clusters = new List<(int L, int R)>();
            var from = -1;
            var to = -1;
            for (var x = 0; x < w; x++)
            {
                var any = false;
                for (var y = top; y <= bottom && !any; y++) any = ink[y * w + x];
                if (!any) continue;
                if (from >= 0 && x - to > 6 * scale)
                {
                    clusters.Add((from, to));
                    from = -1;
                }
                if (from < 0) from = x;
                to = x;
            }
            if (from >= 0) clusters.Add((from, to));
            // Uzak kümeler (12 pikselden geniş boşluk) ayrı satır olur.
            var groups = new List<List<(int L, int R, int T, int B, string Text)>>();
            (int L, int R)? previous = null;
            foreach (var (l, r) in clusters)
            {
                var t = int.MaxValue;
                var b = -1;
                for (var y = top; y <= bottom; y++)
                    for (var x = l; x <= r; x++)
                        if (ink[y * w + x])
                        {
                            t = Math.Min(t, y);
                            b = Math.Max(b, y);
                        }
                // Büyütmenin yumuşattığı kenarlar her yandan bir piksel ekler: 3·W + 2.
                var text = Ink.Lookup((int)Math.Round((r - l - 1) / (double)scale), (int)Math.Round((b - t - 1) / (double)scale));
                if (previous is null || l - previous.Value.R > 12 * scale) groups.Add([]);
                previous = (l, r);
                if (text is not null) groups[^1].Add((l, r, t, b, text));
            }
            foreach (var g in groups.Where(g => g.Count > 0))
            {
                var l = g.Min(c => c.L);
                var r = g.Max(c => c.R) + 1;
                var t = g.Min(c => c.T);
                var b = g.Max(c => c.B) + 1;
                result.Add(new TextLine(string.Join(' ', g.Select(c => c.Text)),
                    new TextBox((double)l / w, (double)t / h, (double)r / w, (double)b / h)));
            }
        }
    }
}

internal static class Program
{
    private static readonly List<Frame> Frames = [];
    private static readonly Dictionary<string, int> FrameIds = [];

    // Renkler.
    private static readonly Rgb TopDark = new(15, 15, 20);
    private static readonly Rgb White = new(235, 235, 235);
    private static readonly Rgb Pink = new(235, 90, 170);
    private static readonly Rgb CardBg = new(28, 28, 36);
    private static readonly Rgb Accent = new(230, 70, 150);
    private static readonly Rgb Accent2 = new(80, 170, 230);
    private static readonly Rgb Green = new(90, 200, 90);
    private static readonly Rgb Strip = new(12, 12, 16);
    private static readonly Rgb Panel = new(20, 24, 40);
    private static readonly Rgb Highlight = new(225, 225, 230);
    private static readonly Rgb DarkText = new(28, 28, 38);
    private static readonly Rgb Black = new(0, 0, 0);

    public static string Hash(Frame f)
    {
        uint hash = 2166136261;
        for (var y = 0; y < f.Height; y++)
        {
            for (var x = 0; x < f.Width; x++)
            {
                var o = y * f.Stride + x * 4;
                foreach (var k in new[] { 2, 1, 0 })
                {
                    hash ^= f.Pixels[o + k];
                    hash *= 16777619;
                }
            }
        }
        return hash.ToString("x8");
    }

    private static int AddFrame(string name, Frame frame)
    {
        FrameIds[name] = Frames.Count;
        Frames.Add(frame);
        return Frames.Count - 1;
    }

    private static Frame F(string name) => Frames[FrameIds[name]];

    // ---------- Sahne parçaları (640×360) ----------

    private static void MapBase(Canvas c) => c.Fill((x, y) =>
        y < 28 ? TopDark : new Rgb(50 + (x / 16 + y / 16) % 3 * 12, 66 + x / 16 % 2 * 10, 58 + y / 16 % 2 * 14));

    private static void GameplayBase(Canvas c) => c.Fill((x, y) =>
        y < 200 ? new Rgb(110 + y / 4, 150 + y / 5, 200 + y / 10) : new Rgb(90 + (x * 13 + y * 7) % 20, 80 + (x * 5 + y) % 15, 60 + (x + y * 3) % 10));

    private static void MapStrip(Canvas c)
    {
        c.Fill(0, 28, 41, c.Height - 28, Strip);
        for (var i = 0; i < 5; i++)
        {
            var cy = (int)Math.Round(c.Height * (142 + i * 56) / 1080.0);
            for (var j = 0; j < 8; j++)
                for (var k = 0; k < 8; k++)
                    if (j == 0 || j == 7 || k == 0 || k == 7 || (i % 2 == 0 && j == 3 && k == 3)) c.Set(19 - 4 + k, cy - 4 + j, White);
        }
    }

    /// <summary>Sekme çubuğu: omuz düğmeleri ve sekmeler; <paramref name="selected"/> renkli.</summary>
    private static void TabBar(Canvas c, string[] tabs, int selected, string[]? reads = null)
    {
        c.Fill(170, 4, 300, 22, TopDark);
        Ink.Text(c, 190, 12, "LL", 8, White, "L1");
        Ink.Text(c, 443, 12, "RR", 8, White, "L1");
        var x = 210;
        for (var i = 0; i < tabs.Length; i++)
        {
            var rect = Ink.Text(c, x, 12, tabs[i], 8, i == selected ? Pink : White, reads?[i]);
            x = rect.Right + 12;
        }
    }

    /// <summary>Sabit harita kartı (sol üst): vurgu çizgisi, başlık üstü, başlık, simgeli satır, değer, paragraf.</summary>
    private static void FixedCard(Canvas c, int dy = 0, bool garage = true)
    {
        c.Fill(53, 36 + dy, 168, 3, Accent);
        c.Fill(53, 39 + dy, 168, 101, CardBg);
        Ink.Text(c, 60, 44 + dy, "SAFEHOUSE", 6, White);
        Ink.Text(c, 60, 54 + dy, "VICE BEACH", 9, White);
        // Simge (dolu kare) ve yazısı.
        c.Fill(61, 69 + dy, 8, 8, new Rgb(240, 200, 60));
        Ink.Text(c, 74, 70 + dy, "Fuel station nearby", 6, White);
        Ink.Text(c, 60, 84 + dy, "Money", 6, White);
        Ink.Text(c, 194, 84 + dy, "$1,250", 6, Green);
        Ink.Text(c, 60, 100 + dy, "Purchase property to", 6, White);
        Ink.Text(c, 60, 110 + dy, "unlock missions", 6, White);
        if (garage)
        {
            c.Fill(61, 122 + dy, 7, 7, new Rgb(120, 200, 240));
            Ink.Text(c, 74, 123 + dy, "Garages", 6, White);
        }
    }

    /// <summary>İmleç etiketi (ortada, çizgisiz, kısa).</summary>
    private static void CursorLabel(Canvas c, string text)
    {
        var w = text.Length * 4 + 20;
        c.Fill(344, 170, w, 20, CardBg);
        Ink.Text(c, 351, 177, text, 6, White);
    }

    /// <summary>İmleç kartı (ortada, vurgu çizgili): başlık, satır, değer; isteğe bağlı başlık resmi.</summary>
    private static void CursorCard(Canvas c, int top = 140, int bottom = 220, bool picture = false)
    {
        c.Fill(344, top, 178, 3, Accent2);
        c.Fill(344, top + 3, 178, bottom - top - 3, CardBg);
        if (picture)
        {
            c.Fill(351, top + 8, 16, 16, new Rgb(200, 120, 40));
            Ink.Text(c, 370, top + 12, "LUCKY PLUCKER", 9, White);
        }
        else
        {
            Ink.Text(c, 351, top + 12, "LUCKY PLUCKER", 9, White);
        }
        Ink.Text(c, 351, top + 30, "Restaurant", 6, White);
        Ink.Text(c, 351, top + 44, "Opening hours", 6, White);
        Ink.Text(c, 495, top + 44, "24/7", 6, new Rgb(230, 200, 80));
        Ink.Text(c, 351, top + 58, "OWNED BY JASON", 6, White);
    }

    /// <summary>Kartın altındaki düğme ipuçları (koyu kenarlı beyaz yazı).</summary>
    private static void Prompts(Canvas c, int y)
    {
        Ink.Text(c, 352, y + 7, "SET WAYPOINT", 6, White, outline: Black);
        Ink.Text(c, 352, y + 21, "VIEW MORE DETAILS", 6, White, outline: Black);
    }

    /// <summary>Ana liste: koyu mavi panel, satırlar, seçili satır açık zeminli.</summary>
    private static void HubList(Canvas c, int selected)
    {
        c.Fill(0, 50, 200, 200, Panel);
        string[] names = ["STORE", "MAP", "SETTINGS", "HELP", "ONLINE", "PHOTO STUDIO"];
        for (var i = 0; i < names.Length; i++)
        {
            var y = 70 + i * 24;
            var sel = i == selected;
            if (sel) c.Fill(0, y - 6, 200, 19, Highlight);
            var color = sel ? DarkText : White;
            if (i == 0)
            {
                // Önündeki simge harf ("e") okunur.
                c.Fill(12, y, 6, 7, color);
                Ink.Register(6, 7, "e");
            }
            Ink.Text(c, 26, y, names[i], 7, color);
        }
    }

    private static void Subtitle(Canvas c) => Ink.Text(c, 250, 320, "Where are you going", 7, White, outline: Black);

    private static Frame Draw(Action<Canvas> draw)
    {
        var c = new Canvas(640, 360);
        draw(c);
        return c.ToFrame();
    }

    // ---------- JSON yardımcıları ----------

    private static JsonNode? Rect(PixelRect? r) => r is { } v ? new JsonArray(v.X, v.Y, v.W, v.H) : null;

    private static JsonNode? Color(Rgb? c) => c is { } v ? new JsonArray(v.R, v.G, v.B) : null;

    private static JsonNode? Box(MenuBox? b) => b is null ? null : new JsonObject
    {
        ["rect"] = Rect(b.Rect),
        ["line"] = Color(b.Line),
        ["lineHeight"] = b.LineHeight,
        ["bg"] = Color(b.Bg),
        ["label"] = b.Label,
    };

    private static JsonNode? Card(MenuCard? card) => card is null ? null : new JsonObject
    {
        ["rect"] = Rect(card.Rect),
        ["border"] = Color(card.Border),
        ["borderHeight"] = card.BorderHeight,
        ["picture"] = Rect(card.Picture),
        ["head"] = card.Head,
        ["title"] = card.Title,
        ["label"] = card.Label,
        ["bg"] = Color(card.Bg),
        ["below"] = card.Below,
        ["rows"] = new JsonArray([.. card.Rows.Select(r => (JsonNode)new JsonObject
        {
            ["text"] = r.Text,
            ["caps"] = r.Caps,
            ["icon"] = Rect(r.Icon),
            ["value"] = r.Value,
            ["valueRect"] = Rect(r.ValueRect),
            ["valueColor"] = Color(r.ValueColor),
        })]),
    };

    private static string FrameData(Frame f)
    {
        var raw = new byte[f.Width * f.Height * 3];
        for (var y = 0; y < f.Height; y++)
            for (var x = 0; x < f.Width; x++)
            {
                var o = y * f.Stride + x * 4;
                var t = (y * f.Width + x) * 3;
                raw[t] = f.Pixels[o + 2];
                raw[t + 1] = f.Pixels[o + 1];
                raw[t + 2] = f.Pixels[o];
            }
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(raw);
        return Convert.ToBase64String(output.ToArray());
    }

    /// <summary>PNG'nin boyutu ve açılmış piksel baytlarının özeti (sıkıştırmadan bağımsız).</summary>
    private static string PngToken(byte[] png)
    {
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        using var idat = new MemoryStream();
        var at = 8;
        while (at < png.Length)
        {
            var length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            if (type == "IDAT") idat.Write(png, at + 8, length);
            at += 12 + length;
        }
        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        uint hash = 2166136261;
        foreach (var b in raw.ToArray())
        {
            hash ^= b;
            hash *= 16777619;
        }
        return $"png:{width}x{height}:{hash:x8}";
    }

    // ---------- Senaryolar ----------

    private sealed record StepSpec(string Frame, long Time);

    private static readonly Dictionary<string, string> PackTable = new(StringComparer.Ordinal)
    {
        ["Journal"] = "Günlük",
        ["SAFEHOUSE"] = "Güvenli ev",
        ["Vice Beach"] = "Vice Plajı",
        ["Fuel station nearby"] = "Yakında benzin istasyonu",
        ["Money"] = "Para",
        ["Purchase property to unlock missions"] = "Görevleri açmak için mülk satın al",
        ["Pier 52"] = "İskele 52",
        ["Lucky Plucker"] = "Lucky Plucker",
        ["Restaurant"] = "Restoran",
        ["Opening hours"] = "Açılış saatleri",
        ["Owned By Jason"] = "Jason'ın mülkü",
        ["View More Details"] = "Diğer ayrıntıları gör",
        ["Harbor pier"] = "Liman iskelesi",
    };

    private static JsonObject Scenario(string name, StepSpec[] steps, double[][] probes)
    {
        var reader = new FakeReader();
        var time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var events = new List<JsonObject>();
        var notes = new List<string>();
        var watcher = new GtaMenuWatcher(() => reader, () => null,
            text => PackTable.TryGetValue(text, out var t) ? t : null,
            payload => events.Add(new JsonObject { ["send"] = JsonNode.Parse(JsonSerializer.Serialize(payload)) }),
            () => events.Add(new JsonObject { ["clear"] = true }),
            () => time,
            png => PngToken(png))
        {
            Culture = () => CultureInfo.GetCultureInfo("tr-TR"),
            Log = notes.Add,
        };
        var results = new JsonArray();
        foreach (var spec in steps)
        {
            time = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(spec.Time);
            events.Clear();
            notes.Clear();
            var calls = reader.Calls.Count;
            watcher.Step(F(spec.Frame));
            results.Add(new JsonObject
            {
                ["frame"] = FrameIds[spec.Frame],
                ["time"] = spec.Time,
                ["events"] = new JsonArray([.. events.Select(e => (JsonNode)e)]),
                ["notes"] = new JsonArray([.. notes.Select(n => (JsonNode)n)]),
                ["covers"] = new JsonArray([.. probes.Select(p => (JsonNode)watcher.Covers(new TextBox(p[0], p[1], p[2], p[3])))]),
                ["readerCalls"] = reader.Calls.Count - calls,
            });
        }
        return new JsonObject
        {
            ["name"] = name,
            ["steps"] = results,
            ["reader"] = new JsonArray([.. reader.Calls.Select(c => (JsonNode)c.DeepClone())]),
        };
    }

    public static void Main(string[] args)
    {
        var output = args.Length > 0 ? args[0] : "menu-vectors.json";

        // Kareler.
        string[] tabs = ["MAP", "BRIEF", "JOURNAL", "INVENTORY", "JASON LUCIA"];
        string[] reads = ["MAP", "BRIEF", "JOURNAL", "INVENTCRY", "JASON LUCIA"];
        AddFrame("map1", Draw(c => { MapBase(c); MapStrip(c); TabBar(c, tabs, 0, reads); FixedCard(c); CursorLabel(c, "Pier 52"); }));
        AddFrame("map2", Draw(c => { MapBase(c); MapStrip(c); TabBar(c, tabs, 0, reads); FixedCard(c); CursorCard(c); }));
        AddFrame("map3", Draw(c => { MapBase(c); MapStrip(c); TabBar(c, tabs, 0, reads); FixedCard(c, dy: 2); CursorLabel(c, "Pier 52"); }));
        AddFrame("map4", Draw(c => { MapBase(c); MapStrip(c); TabBar(c, tabs, 1, reads); FixedCard(c, dy: 2); CursorLabel(c, "Pier 52"); }));
        AddFrame("map5", Draw(c => { MapBase(c); MapStrip(c); TabBar(c, tabs, 1, reads); FixedCard(c, dy: 2); }));
        AddFrame("map6", Draw(c => { MapBase(c); MapStrip(c); TabBar(c, tabs, 1, reads); FixedCard(c, garage: false); CursorLabel(c, "Harbor pier"); }));
        AddFrame("mapPic", Draw(c => { MapBase(c); MapStrip(c); FixedCard(c); CursorCard(c, 150, 210, picture: true); }));
        AddFrame("marker", Draw(c => { GameplayBase(c); CursorCard(c, 120, 200); Prompts(c, 200); Subtitle(c); }));
        AddFrame("hub1", Draw(c => { GameplayBase(c); HubList(c, 1); }));
        AddFrame("hub2", Draw(c => { GameplayBase(c); HubList(c, 2); }));
        AddFrame("brief1", Draw(c =>
        {
            c.Fill((x, y) => new Rgb(18, 18, 24));
            TabBar(c, tabs, 1, reads);
            Ink.Text(c, 60, 80, "MISSION LOG", 9, White);
            Ink.Text(c, 60, 100, "Meet Lucia at the docks", 6, White);
        }));
        AddFrame("brief2", Draw(c =>
        {
            c.Fill((x, y) => new Rgb(18, 18, 24));
            TabBar(c, tabs, 2, reads);
            Ink.Text(c, 60, 80, "MISSION LOG", 9, White);
        }));
        AddFrame("gameplay", Draw(c => { GameplayBase(c); Subtitle(c); }));
        AddFrame("dark", Draw(c => c.Fill((x, y) => new Rgb(5, 5, 8))));
        // Başka boyutlar: ölçekli eşiklerin yuvarlanması (yalnız görüntü işlevleri).
        AddFrame("map1x2", F("map1").Scaled(2));
        AddFrame("marker1280", F("marker").Scaled(2));
        AddFrame("hub1x2", F("hub1").Scaled(2));

        // Görüntü işlevleri.
        var vision = new JsonArray();
        for (var i = 0; i < Frames.Count; i++)
        {
            var f = Frames[i];
            var bar = GtaMenuVision.HubBar(f);
            vision.Add(new JsonObject
            {
                ["frame"] = i,
                ["hubBar"] = bar is null ? null : new JsonObject
                {
                    ["words"] = new JsonArray([.. bar.Words.Select(w => Rect(w))]),
                    ["selected"] = bar.Selected,
                },
                ["mapIcons"] = GtaMenuVision.MapIcons(f),
                ["fixedCard"] = Box(GtaMenuVision.FixedCard(f)),
                ["cursorCard"] = Box(GtaMenuVision.CursorCard(f)),
            });
        }

        // Kart okuma (yalnız 640×360 kareler; sahte tanıyıcı 3 kat büyütülmüş görüntü bekler).
        var cards = new JsonArray();
        for (var i = 0; i < Frames.Count; i++)
        {
            var f = Frames[i];
            if (f.Width != 640) continue;
            foreach (var (kind, box) in new[] { ("fixed", GtaMenuVision.FixedCard(f)), ("cursor", GtaMenuVision.CursorCard(f)) })
            {
                if (box is null) continue;
                var reader = new FakeReader();
                var phone = new GtaPhoneReader(reader);
                var card = GtaMenuCards.Read(f, phone, box);
                var prompts = GtaMenuCards.HasPrompts(f, box.Rect) || kind == "cursor" ? GtaMenuCards.ReadPrompts(f, phone, box) : null;
                cards.Add(new JsonObject
                {
                    ["frame"] = i,
                    ["kind"] = kind,
                    ["box"] = Box(box),
                    ["card"] = Card(card),
                    ["hasPrompts"] = GtaMenuCards.HasPrompts(f, box.Rect),
                    ["prompts"] = prompts is null ? null : new JsonArray([.. prompts.Select(p => (JsonNode)new JsonObject { ["text"] = p.Text, ["rect"] = Rect(p.Rect) })]),
                    ["reader"] = new JsonArray([.. reader.Calls.Select(c => (JsonNode)c.DeepClone())]),
                });
            }
        }

        // Yazı işlevleri.
        var texts = new JsonArray();
        string[] samples =
        [
            "$1,250", "24/7", "- 500 -", "Open", "OPEN 24 HOURS", "~ CASH: $25 ~", "12", "12%", "LVL 3", "—", "/ ", "x 3", "• Fuel •",
            "PRICE $1,000 – $2,000", "€15", "+3", "10:45", "ÇOK İYİ", "Ab", "AB", "ABC def", "& more", "Text...", "One two three four...",
            "Very long line, cut...", "Two words…", "  spaced   text  ",
        ];
        var upperWatcher = new GtaMenuWatcher(() => null, () => null, _ => null, _ => { }, () => { })
        {
            Culture = () => CultureInfo.GetCultureInfo("tr-TR"),
        };
        foreach (var s in samples)
        {
            var (request, cut) = GtaMenuWatcher.Prepare(s);
            texts.Add(new JsonObject
            {
                ["text"] = s,
                ["valueText"] = GtaMenuCards.ValueText(s),
                ["isCaps"] = GtaMenuCards.IsCaps(s),
                ["prepare"] = request,
                ["cut"] = cut,
            });
        }
        var uppers = new JsonArray();
        foreach (var (translated, en) in new[]
                 {
                     ("Vice Plajı", "VICE BEACH"), ("Jason'ın mülkü", "OWNED BY JASON"), ("Güvenli ev", "SAFEHOUSE"),
                     ("Lucia’nın evi", "LUCIA'S HOUSE"), ("istasyon  iki", "STATION"), ("Leonida Anahtarları", "LEONIDA KEYS"),
                     ("ilk-iş", "FIRST-JOB"),
                 })
        {
            uppers.Add(new JsonObject { ["translated"] = translated, ["en"] = en, ["upper"] = upperWatcher.Upper(translated, en) });
        }
        var templates = new JsonArray();
        foreach (var (line, translated) in new[]
                 {
                     ("Press ✕ to ⁅#ff00aa|climb⁆ the ladder", "Merdivene {1} ile <c1>tırman</c1>"),
                     ("Hold R2 and L2 to aim", "Nişan almak için {1} ve {2} basılı tut"),
                     ("Press O to open", "Açmak için O'ya bas"),
                     ("⁅#112233|Lucia⁆ and ⁅#445566|Jason⁆", "<c2>Jason</c2> ve <c1>Lucia</c1> <c3>x</c3> {4}"),
                     ("Use △ {1} literal", "{1}  kullan   {9}"),
                     ("✕", "{1}"),
                 })
        {
            var template = LineTemplate.Strip(line);
            templates.Add(new JsonObject
            {
                ["line"] = line,
                ["plain"] = template.Plain,
                ["icons"] = new JsonArray([.. template.Icons.Select(i => (JsonNode)i)]),
                ["colors"] = new JsonArray([.. template.Colors.Select(i => (JsonNode)i)]),
                ["key"] = template.Key,
                ["translated"] = translated,
                ["fill"] = template.Fill(translated),
            });
        }

        // İzleyici senaryoları.
        double[][] probes =
        [
            [0.45, 0.03, 0.5, 0.05], [0.1, 0.1, 0.2, 0.15], [0.55, 0.47, 0.6, 0.53], [0.56, 0.6, 0.6, 0.66], [0.02, 0.2, 0.2, 0.22],
            [0.4, 0.9, 0.6, 0.92], [0.8, 0.8, 0.9, 0.9], [0.05, 0.3, 0.25, 0.32],
        ];
        var scenarios = new JsonArray
        {
            Scenario("hub", [new("hub1", 0), new("hub1", 100), new("hub1", 200), new("hub2", 300), new("hub2", 2400), new("gameplay", 2500),
                new("gameplay", 2600), new("gameplay", 2700)], probes),
            Scenario("map", [new("map1", 0), new("map1", 100), new("map1", 200), new("map1", 300), new("map2", 400), new("map2", 500),
                new("map2", 600), new("map1", 700), new("map3", 800), new("map4", 900), new("map5", 1000), new("map5", 1100),
                new("map6", 1200), new("map6", 1300), new("map6", 2300), new("gameplay", 2400), new("gameplay", 2500)], probes),
            Scenario("marker", [new("marker", 0), new("marker", 100), new("marker", 200), new("marker", 1700), new("gameplay", 1800),
                new("gameplay", 1900), new("gameplay", 2000), new("hub1", 2100)], probes),
            Scenario("brief", [new("brief1", 0), new("brief1", 100), new("brief1", 200), new("brief2", 300), new("brief2", 400),
                new("dark", 500), new("dark", 600), new("map1", 700), new("map1", 800), new("mapPic", 900), new("mapPic", 1000),
                new("mapPic", 1100), new("dark", 1200), new("dark", 1300)], probes),
        };

        var root = new JsonObject
        {
            ["comment"] = "windows/tools/MenuVectors ile üretildi; değiştirmeyin, yeniden üretin.",
            ["culture"] = "tr-TR",
            ["pack"] = new JsonObject([.. PackTable.Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value))]),
            ["frames"] = new JsonArray([.. Frames.Select(f => (JsonNode)new JsonObject { ["w"] = f.Width, ["h"] = f.Height, ["rgb"] = FrameData(f) })]),
            ["vision"] = vision,
            ["cards"] = cards,
            ["texts"] = texts,
            ["uppers"] = uppers,
            ["templates"] = templates,
            ["scenarios"] = scenarios,
        };
        File.WriteAllText(output, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine($"{output}: {Frames.Count} kare, {vision.Count} görüntü, {cards.Count} kart, {texts.Count + uppers.Count + templates.Count} yazı, {scenarios.Count} senaryo");
        foreach (var s in scenarios)
        {
            var sends = s!["steps"]!.AsArray().Sum(st => st!["events"]!.AsArray().Count(e => e!["send"] is not null));
            Console.WriteLine($"  {s["name"]}: {s["steps"]!.AsArray().Count} adım, {sends} gönderim, {s["reader"]!.AsArray().Count} okuma");
        }
        foreach (var v in vision) Console.WriteLine("  " + v!.ToJsonString());
        foreach (var c in cards) Console.WriteLine("  card " + c!["frame"] + " " + c["kind"] + " " + c["card"]?.ToJsonString() + " P=" + c["prompts"]?.ToJsonString());
    }
}
