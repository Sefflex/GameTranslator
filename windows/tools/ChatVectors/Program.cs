// SPDX-License-Identifier: AGPL-3.0-only
//
// ChatVectors: GTA 6 telefon bildirim kartının (MessageNotification, NotificationTracker, FramePng ve AppController'daki
// "phone_message" kuralları: ShapeReading / RetryStrip / SendChat / OfferedAreas) Swift çekirdekle
// (core/Sources/GameTranslatorCore/MessageNotification.swift, FramePng.swift) eşdeğerlik test vektörlerini üretir.
// Kareler sentetiktir: koyu ya da açık sahne üstünde sağ altta açık renkli, yuvarlak köşeli bildirim kartı; solunda
// yuvarlak kişi resmi, gönderen adı ve mesaj satırları (yazıya benzeyen çizgiler), sağ üstünde renkli uygulama işareti.
// Kart olmayan, sınırları aşan ve rastgele kareler de vardır. Kareler JSON'a çizim komutları olarak yazılır (PhoneVectors'la
// aynı komutlar; Swift testi aynı kareyi kurar). Yazı tanıma sahtedir: kartın okumaları vektörde verilir.
// PNG'ler çözülmüş piksellerinin özetiyle karşılaştırılır (sıkıştırılmış baytlar platforma göre değişir).
// AppController (Shell) bu projeden görülmediğinden onun kart kuralları aşağıda birebir kopyalanmıştır (AppRules).
//
// README — yeniden üretmek (depo kökünden; Windows çözümüne eklenmez, Mac'te de çalışır):
//   dotnet run --project windows/tools/ChatVectors -p:EnableWindowsTargeting=true -- \
//     core/Tests/GameTranslatorCoreTests/Fixtures/chat-vectors.json
// Sonra: cd core && swift test --filter MessageNotificationParityTests

using System.IO.Compression;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameTranslator.Core;
using GameTranslator.Core.Profiles;

var output = args.Length > 0 ? args[0] : "chat-vectors.json";
var vectors = new Vectors();
vectors.Build();
var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };
File.WriteAllText(output, vectors.Root.ToJsonString(options) + "\n");
Console.WriteLine($"yazıldı: {output} ({new FileInfo(output).Length / 1024} KB) — {vectors.Summary()}");

/// <summary>Sentetik kare: BGRA baytlar ve onu kuran çizim komutları (PhoneVectors'taki Canvas'ın aynısı).</summary>
sealed class Canvas
{
    public readonly int W, H;
    public readonly byte[] Px;
    public readonly JsonArray Ops = [];

    public Canvas(int w, int h)
    {
        W = w;
        H = h;
        Px = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++) Px[(i * 4) + 3] = 255;
    }

    private void Set(int x, int y, int r, int g, int b)
    {
        if (x < 0 || y < 0 || x >= W || y >= H) return;
        var i = ((y * W) + x) * 4;
        Px[i] = (byte)b;
        Px[i + 1] = (byte)g;
        Px[i + 2] = (byte)r;
    }

    private void Op(params object[] values)
    {
        var op = new JsonArray();
        foreach (var v in values) op.Add(v is string s ? JsonValue.Create(s) : JsonValue.Create((int)v));
        Ops.Add(op);
    }

    public Canvas Fill(int r, int g, int b)
    {
        Op("fill", r, g, b);
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++) Set(x, y, r, g, b);
        return this;
    }

    public Canvas VGrad(int r1, int g1, int b1, int r2, int g2, int b2)
    {
        Op("vgrad", r1, g1, b1, r2, g2, b2);
        for (var y = 0; y < H; y++)
        {
            var d = Math.Max(1, H - 1);
            int r = r1 + ((r2 - r1) * y / d), g = g1 + ((g2 - g1) * y / d), b = b1 + ((b2 - b1) * y / d);
            for (var x = 0; x < W; x++) Set(x, y, r, g, b);
        }
        return this;
    }

    public Canvas Noise(int seed, int amp)
    {
        Op("noise", seed, amp);
        var s = (uint)seed;
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var i = ((y * W) + x) * 4;
                foreach (var ch in (int[])[2, 1, 0])
                {
                    s ^= s << 13;
                    s ^= s >> 17;
                    s ^= s << 5;
                    var d = (int)(s % (uint)((2 * amp) + 1)) - amp;
                    Px[i + ch] = (byte)Math.Clamp(Px[i + ch] + d, 0, 255);
                }
            }
        }
        return this;
    }

    private static bool InRound(int ux, int uy, int x, int y, int w, int h, int radius)
    {
        if (radius <= 0) return true;
        var cx = ux < x + radius ? x + radius : ux >= x + w - radius ? x + w - radius - 1 : ux;
        var cy = uy < y + radius ? y + radius : uy >= y + h - radius ? y + h - radius - 1 : uy;
        int dx = ux - cx, dy = uy - cy;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }

    public Canvas RRect(int x, int y, int w, int h, int radius, int r, int g, int b)
    {
        Op("rrect", x, y, w, h, radius, r, g, b, 0, 0);
        for (var uy = y; uy < y + h; uy++)
            for (var ux = x; ux < x + w; ux++)
                if (InRound(ux, uy, x, y, w, h, radius)) Set(ux, uy, r, g, b);
        return this;
    }

    public Canvas Ink(int x, int y, int w, int h, int r, int g, int b, int seed)
    {
        Op("ink", x, y, w, h, r, g, b, seed, 0, 0);
        for (var uy = y; uy < y + h; uy++)
        {
            var row = uy - y;
            for (var ux = x; ux < x + w; ux++)
            {
                var col = ux - x;
                var ch = col / 6;
                var hash = unchecked(((uint)seed * 2654435761u) + ((uint)ch * 40503u));
                hash ^= hash >> 15;
                var space = ch > 0 && hash % 6 == 0;
                var top = ((hash >> 8) & 1) == 0 ? h / 3 : 0;
                var dark = col % 6 < 4 && !space && row >= top && (((row + col) & 1) == 0 || col % 6 == 0);
                if (dark) Set(ux, uy, r, g, b);
            }
        }
        return this;
    }

    public Frame ToFrame() => new((byte[])Px.Clone(), W, H, W * 4);
}

/// <summary>Bildirim kartının çizimi; kartın kare içindeki yeri ve ad satırının karta göre altı saklanır.</summary>
sealed record CardSpec(int X, int Y, int W, int H, (int R, int G, int B) Color, int Seed, bool Avatar = true, bool Badge = true,
    int Lines = 2, (int R, int G, int B)? BadgeColor = null, int BadgeW = 0, int BadgeH = 0, (int R, int G, int B)? InkColor = null, int Radius = -1)
{
    /// <summary>Ad satırının altı, karta göre oran.</summary>
    public double NameBottom { get; set; }

    public void Draw(Canvas c)
    {
        var radius = Radius >= 0 ? Radius : Math.Max(2, H / 9);
        c.RRect(X, Y, W, H, radius, Color.R, Color.G, Color.B);
        var ink = InkColor ?? (28, 28, 30);
        var size = Math.Max(5, H / 9);
        var avatar = Math.Min(H / 2, 44);
        var textX = X + 8;
        if (Avatar)
        {
            c.RRect(X + 8, Y + 8, avatar, avatar, avatar / 2, 196, 138, 104);
            textX = X + 16 + avatar;
        }
        var nameY = Y + Math.Max(4, H / 10);
        c.Ink(textX, nameY, Math.Max(12, W * 3 / 10), size, ink.R, ink.G, ink.B, Seed);
        NameBottom = (double)(nameY + size - Y) / H;
        for (var k = 0; k < Lines; k++)
        {
            var y = nameY + size + 6 + (k * (size + 4));
            if (y + size > Y + H - 3) break;
            c.Ink(textX, y, Math.Max(12, (X + W - 12 - textX) * (k % 2 == 0 ? 9 : 6) / 10), size, ink.R, ink.G, ink.B, Seed + 1 + k);
        }
        if (Badge)
        {
            var bw = BadgeW > 0 ? BadgeW : Math.Max(10, H / 8);
            var bh = BadgeH > 0 ? BadgeH : bw;
            var color = BadgeColor ?? (40, 190, 90);
            c.RRect(X + W - bw - 8, Y + 8, bw, bh, 2, color.R, color.G, color.B);
        }
    }
}

sealed class Vectors
{
    public readonly JsonObject Root = [];
    private readonly JsonArray frames = [];
    private readonly Dictionary<string, Frame> built = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CardSpec?> cards = new(StringComparer.Ordinal);

    public string Summary() =>
        string.Join(", ", Root.Select(pair => $"{pair.Key} {(pair.Value is JsonArray a ? a.Count : pair.Value is JsonObject o ? o.Count : 1)}"));

    // ---------------------------------------------------------------- yardımcılar

    /// <summary>R, G, B baytlarının FNV-1a 64 özeti (Swift'te PhoneParityTests.hash).</summary>
    public static string Hash(Frame frame)
    {
        var h = 14695981039346656037UL;
        for (var y = 0; y < frame.Height; y++)
        {
            for (var x = 0; x < frame.Width; x++)
            {
                var i = (y * frame.Stride) + (x * 4);
                foreach (var ch in (int[])[2, 1, 0])
                {
                    h ^= frame.Pixels[i + ch];
                    h = unchecked(h * 1099511628211UL);
                }
            }
        }
        return h.ToString("x16");
    }

    private static string Fnv(IEnumerable<byte> bytes)
    {
        var h = 14695981039346656037UL;
        foreach (var b in bytes)
        {
            h ^= b;
            h = unchecked(h * 1099511628211UL);
        }
        return h.ToString("x16");
    }

    /// <summary>PNG'yi çözer (imza, parça CRC'leri, zlib, süzgeç baytları denetlenir); boyu ve RGB baytlarının özeti.</summary>
    public static JsonObject Png(byte[] png)
    {
        byte[] signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (!png.AsSpan(0, 8).SequenceEqual(signature)) throw new InvalidDataException("PNG imzası yok");
        var at = 8;
        int width = 0, height = 0;
        using var idat = new MemoryStream();
        while (at < png.Length)
        {
            var length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var body = png.AsSpan(at + 4, 4 + length).ToArray();
            var crc = (uint)((png[at + 8 + length] << 24) | (png[at + 9 + length] << 16) | (png[at + 10 + length] << 8) | png[at + 11 + length]);
            if (Crc(body) != crc) throw new InvalidDataException("CRC");
            if (type == "IHDR")
            {
                width = (body[4] << 24) | (body[5] << 16) | (body[6] << 8) | body[7];
                height = (body[8] << 24) | (body[9] << 16) | (body[10] << 8) | body[11];
                if (body[12] != 8 || body[13] != 2) throw new InvalidDataException("RGB8 değil");
            }
            if (type == "IDAT") idat.Write(body, 4, length);
            at += 12 + length;
        }
        idat.Position = 0;
        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(idat, CompressionMode.Decompress)) zlib.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = (width * 3) + 1;
        if (bytes.Length != height * stride) throw new InvalidDataException("boy");
        var rgb = new List<byte>(width * height * 3);
        for (var row = 0; row < height; row++)
        {
            if (bytes[row * stride] != 0) throw new InvalidDataException("süzgeç");
            rgb.AddRange(bytes.AsSpan((row * stride) + 1, width * 3).ToArray());
        }
        return new JsonObject { ["w"] = width, ["h"] = height, ["hash"] = Fnv(rgb) };
    }

    private static uint Crc(byte[] data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    private static JsonNode? Box(CropRegion? region) =>
        region is null ? null : new JsonArray(region.Left, region.Top, region.Right, region.Bottom);

    private static JsonNode? Box(TextBox? box) =>
        box is not { } b ? null : new JsonArray(b.Left, b.Top, b.Right, b.Bottom);

    private static CropRegion? Region(JsonNode? node) =>
        node is JsonArray a ? new CropRegion((double)a[1]!, (double)a[3]!, (double)a[0]!, (double)a[2]!) : null;

    private static JsonNode? Rect((int X, int Y, int W, int H)? rect) =>
        rect is not { } r ? null : new JsonArray(r.X, r.Y, r.W, r.H);

    private static JsonArray Lines(IEnumerable<TextLine> lines)
    {
        var array = new JsonArray();
        foreach (var line in lines) array.Add(new JsonObject { ["t"] = line.Text, ["b"] = Box(line.Box) });
        return array;
    }

    private static TextLine L(string text, double left, double top, double right, double bottom) => new(text, new TextBox(left, top, right, bottom));

    private static TextLine L(string text) => new(text);

    private static CropRegion RegionOf(CardSpec card, Canvas c) =>
        new((double)card.Y / c.H, (double)(card.Y + card.H) / c.H, (double)card.X / c.W, (double)(card.X + card.W) / c.W);

    private void Add(string id, Canvas c, CardSpec? card)
    {
        built[id] = c.ToFrame();
        frames.Add(new JsonObject { ["id"] = id, ["w"] = c.W, ["h"] = c.H, ["hash"] = Hash(built[id]), ["ops"] = c.Ops.DeepClone() });
        cards[id] = card;
    }

    /// <summary>Koyu sahne, isteğe bağlı kart(lar), en sonda gürültü.</summary>
    private void Scene(string id, int w, int h, int noise, params CardSpec[] specs) => Scene(id, w, h, noise, null, specs);

    private void Scene(string id, int w, int h, int noise, Action<Canvas>? background, params CardSpec[] specs)
    {
        var c = new Canvas(w, h);
        if (background is null) c.VGrad(18, 22, 30, 46, 40, 52);
        else background(c);
        foreach (var spec in specs) spec.Draw(c);
        if (noise > 0) c.Noise(id.Length * 7919 + w, noise);
        Add(id, c, specs.Length > 0 ? specs[0] : null);
    }

    // ---------------------------------------------------------------- vektörler

    public void Build()
    {
        Root["lightGrid"] = LightGrid();
        BuildFrames();
        Root["frames"] = frames;
        Root["finds"] = Finds();
        Root["similar"] = SimilarFinds();
        Root["pngs"] = Pngs();
        Root["trackers"] = Trackers();
        Root["watch"] = Watch();
        Root["cards"] = Cards();
        Root["chats"] = Chats();
        Root["signatures"] = Signatures();
    }

    /// <summary>IsBubbleLight bütün renklerde: sonuç bitlerinin özeti ve doğru sayısı.</summary>
    private static JsonObject LightGrid()
    {
        var h = 14695981039346656037UL;
        var count = 0;
        for (var r = 0; r < 256; r++)
        {
            for (var g = 0; g < 256; g++)
            {
                for (var b = 0; b < 256; b++)
                {
                    var light = MessageNotification.IsBubbleLight(r, g, b);
                    if (light) count++;
                    h ^= light ? 1UL : 0UL;
                    h = unchecked(h * 1099511628211UL);
                }
            }
        }
        return new JsonObject { ["hash"] = h.ToString("x16"), ["count"] = count };
    }

    private void BuildFrames()
    {
        (int, int, int) grey = (226, 226, 229), blue = (135, 145, 160), cream = (242, 236, 214), pale = (200, 200, 204);
        Scene("card-720", 1280, 720, 4, new CardSpec(976, 520, 260, 110, grey, 11));
        Scene("card-1080-blue", 1920, 1080, 2, new CardSpec(1470, 760, 400, 160, blue, 23, Lines: 3));
        Scene("card-540-cream", 960, 540, 3, new CardSpec(735, 400, 200, 80, cream, 31));
        Scene("card-360", 640, 360, 2, new CardSpec(490, 270, 130, 60, grey, 41, Badge: false));
        Scene("card-1080-pale", 1920, 1080, 3, new CardSpec(1500, 820, 380, 150, pale, 47, BadgeColor: (230, 60, 50)));
        Scene("card-sky", 1280, 720, 3, c => { c.VGrad(18, 22, 30, 46, 40, 52); c.RRect(900, 380, 380, 340, 0, 212, 216, 222); },
            new CardSpec(976, 520, 260, 110, (236, 236, 239), 53));
        Scene("card-dark", 1280, 720, 3, new CardSpec(976, 520, 260, 110, (40, 40, 46), 59, InkColor: (240, 240, 240)));
        Scene("card-edge", 1280, 720, 3, new CardSpec(1020, 520, 260, 110, grey, 61, Radius: 0));
        Scene("card-small", 1280, 720, 3, new CardSpec(1150, 560, 90, 60, grey, 67, Avatar: false, Badge: false, Lines: 1));
        Scene("card-blank", 1280, 720, 3, new CardSpec(976, 520, 260, 110, grey, 71, Avatar: false, Badge: false, Lines: 0, InkColor: grey));
        Scene("card-inked", 1280, 720, 3, new CardSpec(976, 520, 260, 110, grey, 73, Lines: 12, InkColor: (10, 10, 10)));
        Scene("two-cards", 1280, 720, 3, new CardSpec(946, 375, 280, 120, grey, 79), new CardSpec(1026, 560, 200, 80, grey, 83));
        Scene("card-wide-badge", 1280, 720, 3, new CardSpec(976, 520, 260, 110, grey, 89, BadgeW: 34, BadgeH: 10));
        Scene("card-tall", 1280, 720, 3, new CardSpec(976, 380, 260, 330, grey, 97, Lines: 6));
        Scene("card-left", 1280, 720, 3, new CardSpec(947, 520, 300, 110, grey, 101));
        Scene("card-blue-off", 1280, 720, 3, new CardSpec(976, 520, 260, 110, (120, 140, 165), 103));
        Scene("tiny-frame", 60, 30, 0, new CardSpec(44, 18, 14, 8, grey, 107, Avatar: false, Badge: false));
        Scene("narrow-frame", 100, 40, 1, new CardSpec(76, 24, 22, 12, grey, 109, Avatar: false, Badge: false));
        Scene("no-card", 1280, 720, 4);
        // İzleyici kareleri: aynı kart, içeriği değişmiş kart, kartsız sahne, yukarı kaymış kart.
        Scene("trk-a", 640, 360, 2, new CardSpec(490, 270, 130, 60, grey, 113));
        Scene("trk-a2", 640, 360, 2, new CardSpec(490, 270, 130, 60, grey, 127, Lines: 1, Avatar: false));
        Scene("trk-bg", 640, 360, 2);
        Scene("trk-up", 640, 360, 2, new CardSpec(490, 220, 130, 60, grey, 113));
        // Sınır kareleri (640×360, adım 1, gürültüsüz): her eşiğin iki yanı. Kart 100×40, x 516–615, y 280–319.
        void Edge(string id, int x, int y, int w, int h, Action<Canvas, int, int, int, int> extra, (int, int, int)? color = null)
        {
            var c = new Canvas(640, 360);
            c.VGrad(18, 22, 30, 46, 40, 52);
            var spec = new CardSpec(x, y, w, h, color ?? grey, 300, Avatar: false, Badge: false, Lines: 0, InkColor: color ?? grey, Radius: 0);
            spec.Draw(c);
            extra(c, x, y, w, h);
            Add(id, c, spec);
        }
        void Block(Canvas c, int x, int y, int w, int h, (int R, int G, int B) k) => c.RRect(x, y, w, h, 0, k.R, k.G, k.B);
        (int, int, int) ink = (24, 24, 26), mid = (100, 100, 100), strip = (180, 180, 180);
        Edge("b-base", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, ink));
        Edge("b-ink-245", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 49, 20, ink));
        Edge("b-ink-255", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 51, 20, ink));
        Edge("b-ink-40", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 40, 1, ink));
        Edge("b-ink-39", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 39, 1, ink));
        Edge("b-count-2800", 516, 280, 100, 40, (c, x, y, w, h) => { Block(c, x + 10, y + 10, 58, 20, mid); Block(c, x + 80, y + 10, 2, 20, ink); });
        Edge("b-count-2780", 516, 280, 100, 40, (c, x, y, w, h) => { Block(c, x + 10, y + 10, 59, 20, mid); Block(c, x + 80, y + 10, 2, 20, ink); });
        Edge("b-w58", 558, 280, 58, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 7, 6, ink));
        Edge("b-w57", 559, 280, 57, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 7, 6, ink));
        Edge("b-h18", 516, 280, 100, 18, (c, x, y, w, h) => Block(c, x + 10, y + 5, 20, 6, ink));
        Edge("b-h17", 516, 280, 100, 17, (c, x, y, w, h) => Block(c, x + 10, y + 5, 20, 6, ink));
        Edge("b-h100", 516, 220, 100, 100, (c, x, y, w, h) => Block(c, x + 10, y + 10, 30, 30, ink));
        Edge("b-h101", 516, 220, 100, 101, (c, x, y, w, h) => Block(c, x + 10, y + 10, 30, 30, ink));
        Edge("b-right-608", 508, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, ink));
        Edge("b-right-607", 507, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, ink));
        Edge("b-left-480", 480, 280, 130, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, ink));
        Edge("b-left-479", 479, 280, 131, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, ink));
        Edge("b-ring-200", 516, 280, 100, 40, (c, x, y, w, h) => { Block(c, x + 10, y + 10, 20, 20, ink); Block(c, x - 2, y - 2, 100, 2, strip); });
        Edge("b-ring-204", 516, 280, 100, 40, (c, x, y, w, h) => { Block(c, x + 10, y + 10, 20, 20, ink); Block(c, x - 2, y - 2, 102, 2, strip); });
        foreach (var (name, other) in (ValueTuple<string, (int, int, int)>[])[("b-similar-18", (208, 208, 211)), ("b-similar-19", (207, 207, 210))])
            Edge(name, 516, 280, 100, 40, (c, x, y, w, h) =>
            {
                for (var k = 1; k < w; k += 2) Block(c, x + k, y, 1, h, other);
                Block(c, x + 10, y + 10, 20, 20, ink);
            }, (226, 226, 229));
        // İşaret sınırları (kartın sağ beşte birinde, üstten 4 piksel aşağıda).
        foreach (var (name, bw, bh, color) in (ValueTuple<string, int, int, (int R, int G, int B)>[])[
            ("b-badge-sat61", 10, 10, (120, 181, 120)), ("b-badge-sat60", 10, 10, (120, 180, 120)), ("b-badge-8", 8, 8, (40, 190, 90)),
            ("b-badge-7", 7, 7, (40, 190, 90)), ("b-badge-12x8", 12, 8, (40, 190, 90)), ("b-badge-13x8", 13, 8, (40, 190, 90)),
            ("b-badge-5x4", 5, 4, (40, 190, 90))])
            Edge(name, 516, 280, 100, 40, (c, x, y, w, h) => { Block(c, x + 10, y + 10, 20, 20, ink); Block(c, x + 83, y + 4, bw, bh, color); });
        // Renk sınırı: yazı rengi en parlak kanalı 109 / 110.
        Edge("b-fg-109", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, (109, 50, 50)));
        Edge("b-fg-110", 516, 280, 100, 40, (c, x, y, w, h) => Block(c, x + 10, y + 10, 20, 20, (110, 50, 50)));
        // Rastgele kareler (eşik sınırlarını yoklar).
        var random = new Random(20261217);
        for (var n = 0; n < 60; n++)
        {
            var w = 640;
            var h = 360;
            // Çiftler kartın sınırlarına yakın (çoğu bulunur), tekler gelişigüzel.
            var plausible = n % 2 == 0;
            var cw = plausible ? random.Next(52, 172) : random.Next(40, 180);
            var ch = plausible ? random.Next(16, 105) : random.Next(12, 110);
            var x = plausible ? random.Next(604, 638) - cw : random.Next(430, Math.Max(431, w - cw + 1));
            var y = plausible ? random.Next(184, Math.Max(185, h - ch - 2)) : random.Next(175, Math.Max(176, h - ch + 1));
            (int, int, int)[] palette = [grey, blue, cream, pale, (150, 150, 150), (139, 150, 160), (250, 250, 250), (180, 170, 140), (128, 134, 148)];
            var color = palette[random.Next(palette.Length)];
            var bright = random.Next(5) == 0;
            var spec = new CardSpec(x, y, cw, ch, color, 200 + n, Avatar: random.Next(3) > 0, Badge: random.Next(3) > 0, Lines: random.Next(0, 5),
                BadgeColor: random.Next(2) == 0 ? null : (random.Next(256), random.Next(256), random.Next(256)));
            var noise = random.Next(0, 7);
            Scene($"rand-{n:00}", w, h, noise, bright ? c => c.VGrad(170, 175, 180, 205, 210, 215) : null, spec);
        }
    }

    private static readonly double[] NameBottoms = [1.0 / 3, 0.25, 0.6, 0, 1.0, -0.5];

    /// <summary>Kartın yeri, renkleri ve işaretleri (bulunan kutuda ve çizilen kartın kutusunda).</summary>
    private JsonArray Finds()
    {
        var list = new JsonArray();
        foreach (var (id, frame) in built)
        {
            var found = MessageNotification.Find(frame);
            var item = new JsonObject { ["frame"] = id, ["box"] = Box(found) };
            var boxes = new JsonArray();
            var candidates = new List<CropRegion>();
            if (found is not null) candidates.Add(found);
            if (cards[id] is { } card && frame.Width >= 64)
            {
                var c = new Canvas(frame.Width, frame.Height);
                candidates.Add(RegionOf(card, c));
                candidates.Add(new CropRegion(RegionOf(card, c).Top, RegionOf(card, c).Bottom, RegionOf(card, c).Left, 1.0));
            }
            foreach (var box in candidates)
            {
                var colors = MessageNotification.Colors(frame, box);
                var badges = new JsonArray();
                var bottoms = NameBottoms.ToList();
                if (cards[id] is { } spec) bottoms.Add(spec.NameBottom);
                foreach (var nameBottom in bottoms)
                {
                    var badge = MessageNotification.Badge(frame, box, nameBottom);
                    badges.Add(new JsonObject
                    {
                        ["nameBottom"] = nameBottom,
                        ["rect"] = Rect(badge),
                        ["png"] = badge is { } b ? Png(FramePng.Encode(frame, b.X, b.Y, b.W, b.H)) : null,
                    });
                }
                boxes.Add(new JsonObject { ["box"] = Box(box), ["background"] = colors.Background, ["foreground"] = colors.Foreground, ["badges"] = badges });
            }
            item["checks"] = boxes;
            list.Add(item);
        }
        return list;
    }

    private static readonly FieldInfo SimilarField = typeof(MessageNotification).GetField("Similar", BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>Komşu renk eşiği değişince bulunan kart.</summary>
    private JsonArray SimilarFinds()
    {
        var list = new JsonArray();
        var original = (int)SimilarField.GetValue(null)!;
        foreach (var similar in (int[])[4, 6, 10, 30, 60])
        {
            SimilarField.SetValue(null, similar);
            foreach (var id in (string[])["card-720", "card-1080-blue", "card-sky", "card-360", "rand-03", "rand-07", "rand-11"])
                list.Add(new JsonObject { ["similar"] = similar, ["frame"] = id, ["box"] = Box(MessageNotification.Find(built[id])) });
        }
        SimilarField.SetValue(null, original);
        return list;
    }

    /// <summary>FramePng: bölgeler (kare dışına taşanlar kırpılır).</summary>
    private JsonArray Pngs()
    {
        var list = new JsonArray();
        (string, int, int, int, int)[] cases =
        [
            ("card-360", 0, 0, 640, 360), ("card-360", 490, 270, 130, 60), ("card-360", -5, -5, 20, 20), ("card-360", 630, 350, 50, 50),
            ("card-360", 10, 10, 0, 0), ("card-360", 700, 400, 10, 10), ("card-720", 1200, 528, 22, 22), ("tiny-frame", 0, 0, 60, 30),
            ("card-1080-blue", 1440, 740, 460, 200), ("narrow-frame", 99, 39, 1, 1), ("narrow-frame", -100, 0, 1000, 1000),
        ];
        foreach (var (id, x, y, w, h) in cases)
        {
            var png = FramePng.Encode(built[id], x, y, w, h);
            list.Add(new JsonObject { ["frame"] = id, ["x"] = x, ["y"] = y, ["w"] = w, ["h"] = h, ["png"] = Png(png) });
        }
        return list;
    }

    /// <summary>NotificationTracker betikleri: her adımda verilen kutu (ya da yok), zaman, kare (ya da yok); çıktı gösterilen.</summary>
    private JsonArray Trackers()
    {
        var a = MessageNotification.Find(built["trk-a"])!;
        var up = MessageNotification.Find(built["trk-up"])!;
        var inner = new CropRegion(a.Top + 0.04, a.Bottom - 0.035, a.Left + 0.04, a.Right - 0.035);
        var shifted = a with { Top = a.Top + 0.01, Left = a.Left - 0.02 };
        var bigger = new CropRegion(a.Top - 0.05, a.Bottom, a.Left - 0.05, a.Right);
        (CropRegion?, long, string?)[][] scripts =
        [
            // Kare verilmeden: HoldMs.
            [(a, 0, null), (null, 300, null), (null, 599, null), (null, 600, null), (a, 700, null), (null, 1299, null), (null, 1300, null)],
            // Piksel değişmedi: StillHoldMs.
            [(a, 0, "trk-a"), (null, 1000, "trk-a"), (null, 2400, "trk-a"), (null, 2499, "trk-a"), (null, 2500, "trk-a"), (null, 2600, "trk-a")],
            // Piksel değişti, canlandırma bitti: GoneMs.
            [(a, 0, "trk-a"), (a, 1500, "trk-a"), (null, 1700, "trk-bg"), (null, 1799, "trk-bg"), (null, 1800, "trk-bg")],
            // Canlandırma sürerken piksel değişse de StillHoldMs; sonra GoneMs.
            [(a, 0, "trk-a"), (null, 500, "trk-bg"), (null, 1199, "trk-bg"), (null, 1300, "trk-bg")],
            // İçteki küçük aday: piksel değişmediyse gösterilen korunur; değiştiyse küçüğe geçilir.
            [(a, 0, "trk-a"), (inner, 100, "trk-a"), (inner, 200, "trk-a2"), (a, 300, "trk-a"), (up, 400, "trk-up"), (shifted, 500, "trk-up")],
            // Yakın kutu gösterileni değiştirmez; büyük aday değiştirir; kare yokken küçük aday da değiştirir.
            [(a, 0, "trk-a"), (shifted, 100, "trk-a"), (bigger, 200, "trk-a"), (inner, 300, null), (a, 400, null), (inner, 500, "trk-bg")],
            // Yakınlık sınırı (0,03) çevresi.
            [(a, 0, "trk-a"), (a with { Top = a.Top + 0.03 }, 100, "trk-a"), (a with { Left = a.Left - 0.03 }, 200, "trk-a"),
             (a with { Bottom = a.Bottom + 0.031 }, 300, null), (a with { Right = a.Right - 0.029 }, 400, null)],
            [(a, 0, "trk-a"), (a with { Bottom = a.Bottom + 0.0305 }, 100, null), (a with { Left = a.Left + 0.0295 }, 200, null)],
            // Karesiz başlayıp kareli sürme (imza yok).
            [(a, 0, null), (null, 100, "trk-bg"), (null, 700, "trk-bg"), (a, 800, "trk-a"), (null, 2000, "trk-a2"), (null, 2299, "trk-a2"), (null, 2300, "trk-a2")],
        ];
        var list = new JsonArray();
        foreach (var script in scripts)
        {
            var tracker = new NotificationTracker();
            var steps = new JsonArray();
            foreach (var (found, now, frame) in script)
            {
                var shown = tracker.Next(found, now, frame is null ? null : built[frame]);
                steps.Add(new JsonObject { ["found"] = Box(found), ["now"] = now, ["frame"] = frame, ["shown"] = Box(shown) });
            }
            list.Add(steps);
        }
        return list;
    }

    /// <summary>OfferedAreas'ın kart kısmı (AppRules.Watch): kare, zaman, telefon açık mı → kart, renkler, saklanan kare.</summary>
    private JsonArray Watch()
    {
        (string, long, bool)[][] scripts =
        [
            [("trk-a", 0, false), ("trk-a", 100, false), ("trk-bg", 200, false), ("trk-a2", 300, false), ("trk-a", 400, true), ("trk-a", 500, false),
             ("trk-bg", 2000, false), ("trk-bg", 2400, false), ("trk-up", 2500, false), ("card-360", 2600, false)],
            [("card-720", 0, false), ("no-card", 100, false), ("no-card", 1300, false), ("no-card", 1600, false), ("card-720", 1700, false), ("card-sky", 1800, true)],
        ];
        var list = new JsonArray();
        foreach (var script in scripts)
        {
            var watch = new AppRules.CardWatch();
            var steps = new JsonArray();
            foreach (var (frame, now, phone) in script)
            {
                var found = watch.Offered(built[frame], now, phone);
                steps.Add(new JsonObject
                {
                    ["frame"] = frame, ["now"] = now, ["phone"] = phone, ["card"] = Box(found),
                    ["background"] = watch.Colors?.Background, ["foreground"] = watch.Colors?.Foreground,
                    ["kept"] = watch.Frame is null ? null : built.First(pair => ReferenceEquals(pair.Value, watch.Frame)).Key,
                });
            }
            list.Add(steps);
        }
        return list;
    }

    private static readonly List<TextLine>[] Readings =
    [
        [L("Lucia", 0.2, 0.1, 0.45, 0.28), L("Meet me at the docks.", 0.2, 0.36, 0.9, 0.54), L("10:42", 0.8, 0.1, 0.95, 0.24)],
        [L("e Jason", 0.15, 0.08, 0.5, 0.25), L("Where are you?", 0.2, 0.35, 0.8, 0.5)],
        [L("@ Lucia", 0.15, 0.3, 0.5, 0.45), L("On my way", 0.2, 0.55, 0.7, 0.7)],
        [L("Lucia 0:42", 0.2, 0.3, 0.6, 0.5)],
        [L("Calling", 0.2, 0.2, 0.5, 0.35), L("Jason", 0.2, 0.4, 0.5, 0.55)],
        [L("Missed call"), L("Lucia")],
        [L("MISSED CALL")],
        [L("NEW MESSAGE", 0.1, 0.05, 0.5, 0.15), L("Cal", 0.2, 0.2, 0.35, 0.32), L("Bring the car around.", 0.2, 0.4, 0.9, 0.55)],
        [L("$ 500"), L("Pay me back")],
        [L("Jason", 0.2, 0.4, 0.4, 0.52), L("Got it", 0.2, 0.6, 0.5, 0.72)],
        [L("Jason", 0.2, 0.3, 0.4, 0.4), L("ok", 0.2, 0.6, 0.3, 0.7)],
        [L("Jason"), L("No boxes here")],
        [L("Jason", 0.2, 0.26, 0.4, 0.4), L("   "), L("Hey")],
        [L("Jason 12:05", 0.2, 0.1, 0.6, 0.3), L("See you soon, ok?", 0.2, 0.4, 0.8, 0.55), L("And bring cash", 0.2, 0.6, 0.8, 0.75)],
        [L("• Brian", 0.1, 0.1, 0.4, 0.2), L("x Mia", 0.1, 0.3, 0.4, 0.4), L("ab Cole")],
        [],
    ];

    /// <summary>Kartın okumaları: ShapeReading ve RetryStrip (ham ve süzülmüş okumada).</summary>
    private static JsonArray Cards()
    {
        var list = new JsonArray();
        foreach (var lines in Readings)
        {
            var reading = new Reading(lines);
            var shaped = AppRules.Shape(reading);
            list.Add(new JsonObject
            {
                ["lines"] = Lines(lines), ["shaped"] = Lines(shaped.Lines), ["call"] = Gta6Text.IsCallCard(reading),
                ["retry"] = Box(AppRules.RetryStrip(reading)), ["retryShaped"] = Box(AppRules.RetryStrip(shaped)),
                ["keep"] = new JsonArray(lines.Select(line => (JsonNode)JsonValue.Create(Gta6Text.IsSenderName(line.Text))).ToArray()),
            });
        }
        return list;
    }

    /// <summary>SendChat (AppRules.Chat): metin, kart, renkler, kare, kartın okuması → sohbet balonu.</summary>
    private JsonArray Chats()
    {
        var a720 = MessageNotification.Find(built["card-720"]);
        var blue = MessageNotification.Find(built["card-1080-blue"]);
        var pale = MessageNotification.Find(built["card-1080-pale"]);
        var colors = MessageNotification.Colors(built["card-720"], a720!);
        var luciaLines = new Reading([L("Lucia", 0.2, 0.1, 0.45, 0.22), L("Buluşalım", 0.2, 0.36, 0.9, 0.54)]);
        (string, CropRegion?, (string, string)?, string?, Reading?)[] cases =
        [
            ("Lucia\nRıhtımda buluşalım.", a720, colors, "card-720", luciaLines),
            ("Lucia\nRıhtımda buluşalım.", a720, colors, "card-720", new Reading([L("Lucia", 0.2, 0.1, 0.45, 0.6)])),
            ("Lucia\nRıhtımda buluşalım.", a720, colors, "card-720", new Reading([L("Lucia", 0.2, 0.1, 0.45, 0.02)])),
            ("Lucia\nRıhtımda buluşalım.", a720, colors, "card-720", new Reading([L(" Lucia ", 0.2, 0.1, 0.45, 0.15)])),
            ("Lucia\nRıhtımda buluşalım.", a720, colors, "card-720", new Reading([L("Lucia")])),
            ("Lucia\nRıhtımda buluşalım.", a720, colors, "card-720", null),
            ("Lucia\nRıhtımda buluşalım.", a720, null, null, luciaLines),
            ("Lucia", a720, colors, "card-720", luciaLines),
            ("lucia\nmesaj", a720, colors, "card-720", luciaLines),
            ("Jason & Lucia\nİlk satır\nİkinci satır", blue, ("rgb(1, 2, 3)", "rgb(4, 5, 6)"), "card-1080-blue", new Reading([L("Jason & Lucia", 0.1, 0.1, 0.5, 0.3)])),
            ("Brian\nTamam", pale, null, "card-1080-pale", new Reading([L("Brian", 0.1, 0.1, 0.5, 0.25)])),
            ("Brian\nTamam", pale, null, "card-1080-pale", new Reading([L("Brian", 0.1, 0.1, 0.5, 0.95)])),
            ("BRIAN\nTamam", pale, null, "card-1080-pale", null),
            ("Saat 5'te.\nGeliyorum", a720, colors, "card-720", null),
            ("", a720, colors, "card-720", luciaLines),
            ("Lucia\nRıhtımda", null, colors, "card-720", luciaLines),
            ("Lucia\n", a720, colors, "card-720", luciaLines),
            ("Lucia\nRıhtımda", a720, colors, "card-360", luciaLines),
            ("Lucia\nRıhtımda", a720, colors, "card-dark", luciaLines),
        ];
        var list = new JsonArray();
        foreach (var (text, card, cardColors, frame, cardLines) in cases)
        {
            var chat = AppRules.Chat(text, card, cardColors, frame is null ? null : built[frame], cardLines);
            list.Add(new JsonObject
            {
                ["text"] = text, ["card"] = Box(card), ["background"] = cardColors?.Item1, ["foreground"] = cardColors?.Item2, ["frame"] = frame,
                ["cardLines"] = cardLines is null ? null : Lines(cardLines.Lines),
                ["chat"] = chat is not { } c ? null : new JsonObject
                {
                    ["sender"] = c.Sender, ["message"] = c.Message, ["box"] = Box(c.Box), ["background"] = c.Background, ["foreground"] = c.Foreground,
                    ["badge"] = Rect(c.Badge), ["senderLine"] = c.SenderLineFound,
                    ["png"] = c.Badge is { } b ? Png(FramePng.Encode(built[frame!], b.X, b.Y, b.W, b.H)) : null,
                },
            });
        }
        return list;
    }

    /// <summary>RegionSignature (izleyicinin kullandığı) birkaç karede ve kutuda.</summary>
    private JsonArray Signatures()
    {
        var list = new JsonArray();
        foreach (var id in (string[])["trk-a", "trk-a2", "trk-bg", "card-720"])
        {
            var frame = built[id];
            foreach (var region in (CropRegion[])[new(0.75, 0.92, 0.76, 0.97), new(0.0, 1.0, 0.0, 1.0), new(0.5, 0.5, 0.2, 0.3), new(0.9, 1.0, 0.95, 1.0)])
            {
                var signature = RegionSignature.Of(frame, region);
                list.Add(new JsonObject { ["frame"] = id, ["box"] = Box(region), ["hash"] = Fnv(signature) });
            }
        }
        return list;
    }
}

/// <summary>
/// AppController'daki (GameTranslator.Shell) "phone_message" kurallarının birebir kopyası: ShapeReading / RetryStrip /
/// SendChat'in sunucuya gitmeyen kısmı / OfferedAreas'ın kart kısmı (günlük ve kare kaydı hariç).
/// </summary>
static class AppRules
{
    public static Reading Shape(Reading reading) =>
        Gta6Text.IsCallCard(reading) ? Reading.Empty : new Reading([
            .. reading.Lines.Where(line => !Gta6Text.IsMessageCardNoise(line.Text))
                .Select(line => line with { Text = Gta6Text.WithoutLeadingIcon(line.Text) }),
        ]);

    public static CropRegion? RetryStrip(Reading reading) =>
        reading.Lines.Count > 0 && reading.Lines[0].Box is { } first && first.Top > 0.25 && first.Top > 0.08
            ? new CropRegion(0, first.Top - 0.02, 0.125, 0.625)
            : null;

    public sealed record ChatResult(string? Sender, string Message, TextBox Box, string? Background, string? Foreground, (int X, int Y, int W, int H)? Badge, bool SenderLineFound);

    public static ChatResult? Chat(string text, CropRegion? lastNotification, (string Background, string Foreground)? notificationColors, Frame? notificationFrame, Reading? cardLines)
    {
        if (text.Length == 0 || lastNotification is not { } card) return null;
        var lines = text.Split('\n');
        var sender = lines.Length > 1 && Gta6Text.IsSenderName(lines[0]) ? lines[0] : null;
        var message = sender is null ? text : string.Join('\n', lines.Skip(1));
        var colors = notificationColors;
        (int X, int Y, int W, int H)? badge = null;
        TextBox? senderBox = null;
        if (notificationFrame is { } frame)
        {
            senderBox = sender is null ? null : cardLines?.Lines.FirstOrDefault(line => line.Text.Trim() == sender)?.Box;
            if (MessageNotification.Badge(frame, card, senderBox?.Bottom ?? 1.0 / 3) is { } mark) badge = mark;
        }
        var box = new TextBox(card.Left, card.Top, card.Right, card.Bottom);
        return new ChatResult(sender, message, box, colors?.Background, colors?.Foreground, badge, senderBox is not null);
    }

    public sealed class CardWatch
    {
        private readonly NotificationTracker notification = new();
        private CropRegion? lastNotification;
        public (string Background, string Foreground)? Colors;
        public Frame? Frame;

        public CropRegion? Offered(Frame frame, long now, bool phoneOpen)
        {
            if (phoneOpen) notification.Reset();
            var found = !phoneOpen ? notification.Next(MessageNotification.Find(frame), now, frame) : null;
            if (found is { } box && (found != lastNotification || Colors is null))
                Colors = MessageNotification.Colors(frame, box);
            if (found is not null) Frame = frame;
            if (found != lastNotification) lastNotification = found;
            return found;
        }
    }
}
