// SPDX-License-Identifier: AGPL-3.0-only
//
// PhoneVectors: GTA 6 telefon alt sisteminin (GtaPhoneVision, PhoneScreen, PhoneTilt, PhonePieces, PhoneSession,
// PhoneMemory, PhoneColors, PieceTracker, GamePhone.ScreenArea) Swift çekirdekle (core/Sources/GameTranslatorCore)
// eşdeğerlik test vektörlerini üretir. Gerçek oyun kareleri depoda olmadığından kareler sentetiktir: koyu sahne üstünde
// koyu gövdeli, yuvarlak köşeli, isteğe bağlı eğik telefon; içinde başlık şeridi, gelen/giden balonlar ve yazı
// çizgileri. Kareler JSON'a çizim komutları olarak yazılır (yalnız tamsayı işlemleri; Swift testi aynı komutlardan aynı
// kareyi kurar ve özetini karşılaştırır). Yazı tanıma sahtedir: her adımın okumaları betikte verilir, okuyucuya
// gelen görüntülerin boyu ve özeti de vektöre yazılır (kırpma, büyütme ve kontrast germe de karşılaştırılmış olur).
//
// README — yeniden üretmek (depo kökünden; Windows çözümüne eklenmez, Mac'te de çalışır):
//   dotnet run --project windows/tools/PhoneVectors -p:EnableWindowsTargeting=true -- \
//     core/Tests/GameTranslatorCoreTests/Fixtures/phone-vectors.json \
//     core/Tests/GameTranslatorCoreTests/Fixtures/gta6-phone-frames.json
// Sonra: cd core && swift test --filter PhoneParityTests

using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameTranslator.Core;

var output = args.Length > 0 ? args[0] : "phone-vectors.json";
var realFrames = args.Length > 1 ? args[1] : null;
var vectors = new Vectors(realFrames);
vectors.Build();
var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = false };
File.WriteAllText(output, vectors.Root.ToJsonString(options) + "\n");
Console.WriteLine($"yazıldı: {output} ({new FileInfo(output).Length / 1024} KB) — {vectors.Summary()}");

/// <summary>Sentetik kare: BGRA baytlar ve onu kuran çizim komutları (Swift testi aynı komutları uygular).</summary>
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

    /// <summary>Dikey geçiş: c = c1 + (c2 − c1)·y / (H − 1), tamsayı bölme.</summary>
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

    /// <summary>xorshift32 gürültüsü: her pikselin R, G, B kanalına sırayla ±amp.</summary>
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

    private static int Off(int uy, int shear, int pivot) => (uy - pivot) * shear / 1000;

    private static bool InRound(int ux, int uy, int x, int y, int w, int h, int radius)
    {
        if (radius <= 0) return true;
        var cx = ux < x + radius ? x + radius : ux >= x + w - radius ? x + w - radius - 1 : ux;
        var cy = uy < y + radius ? y + radius : uy >= y + h - radius ? y + h - radius - 1 : uy;
        int dx = ux - cx, dy = uy - cy;
        return (dx * dx) + (dy * dy) <= radius * radius;
    }

    /// <summary>Yuvarlak köşeli dikdörtgen; satırlar (uy − pivot)·shear/1000 piksel kaydırılır (eğik telefon).</summary>
    public Canvas RRect(int x, int y, int w, int h, int radius, int r, int g, int b, int shear = 0, int pivot = 0)
    {
        Op("rrect", x, y, w, h, radius, r, g, b, shear, pivot);
        for (var uy = y; uy < y + h; uy++)
        {
            var off = Off(uy, shear, pivot);
            for (var ux = x; ux < x + w; ux++)
                if (InRound(ux, uy, x, y, w, h, radius)) Set(ux + off, uy, r, g, b);
        }
        return this;
    }

    /// <summary>Yazıya benzeyen çizgiler: 6 piksellik harf hücreleri, ara ara boşluk, yarısı kısa harf.</summary>
    public Canvas Ink(int x, int y, int w, int h, int r, int g, int b, int seed, int shear = 0, int pivot = 0)
    {
        Op("ink", x, y, w, h, r, g, b, seed, shear, pivot);
        for (var uy = y; uy < y + h; uy++)
        {
            var off = Off(uy, shear, pivot);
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
                if (dark) Set(ux + off, uy, r, g, b);
            }
        }
        return this;
    }

    public Frame ToFrame() => new((byte[])Px.Clone(), W, H, W * 4);
}

/// <summary>Sahte yazı tanıma: her çağrıda betikteki sıradaki okumayı verir, gelen görüntünün boyunu ve özetini yazar.</summary>
sealed class ScriptReader : ITextReader
{
    private List<List<TextLine>> script = [];
    private int next;
    public readonly JsonArray Calls = [];

    public void Begin(List<List<TextLine>> lines)
    {
        script = lines;
        next = 0;
        Calls.Clear();
    }

    public string Read(Frame image) => ReadLines(image, false).Text;

    public Reading ReadLines(Frame image, bool deep)
    {
        Calls.Add(new JsonObject { ["w"] = image.Width, ["h"] = image.Height, ["hash"] = Vectors.Hash(image) });
        var lines = next < script.Count ? script[next] : [];
        next++;
        return new Reading(lines);
    }
}

/// <summary>Sentetik telefon sahnesi: yazı parçaları karedeki yerleriyle tutulur, okuma betikleri bunlardan kurulur.</summary>
sealed class Scene(string id, Canvas canvas)
{
    public readonly string Id = id;
    public readonly Canvas Canvas = canvas;
    public readonly Dictionary<string, (int X, int Y, int W, int H)> Texts = new(StringComparer.Ordinal);
    public (int X, int Y, int W, int H) Screen;
    public int Shear, Pivot;

    /// <summary>Ekran içindeki (sol üste göre) yazı; eğikse satırın ortasındaki kaydırma kutuya uygulanır.</summary>
    public Scene Text(string text, int x, int y, int w, int h, (int R, int G, int B) color, int seed)
    {
        Canvas.Ink(Screen.X + x, Screen.Y + y, w, h, color.R, color.G, color.B, seed, Shear, Pivot);
        var off = (Screen.Y + y + (h / 2) - Pivot) * Shear / 1000;
        Texts[text] = (Screen.X + x + off, Screen.Y + y, w, h);
        return this;
    }

    public Scene Bubble(int x, int y, int w, int h, (int R, int G, int B) color, int radius = 6)
    {
        Canvas.RRect(Screen.X + x, Screen.Y + y, w, h, radius, color.R, color.G, color.B, Shear, Pivot);
        return this;
    }

    /// <summary>Kare dışındaki (telefon dışı) yazı, karedeki piksel yeriyle.</summary>
    public Scene FrameText(string text, int x, int y, int w, int h, (int R, int G, int B) color, int seed)
    {
        Canvas.Ink(x, y, w, h, color.R, color.G, color.B, seed);
        Texts[text] = (x, y, w, h);
        return this;
    }

    /// <summary>Verilen yazıların, <paramref name="region"/> kırpıntısına oranla satırları (yazı yoksa kutusu uydurulur).</summary>
    public List<TextLine> Lines(CropRegion region, params string[] texts)
    {
        var lines = new List<TextLine>();
        double fw = Canvas.W, fh = Canvas.H;
        var rw = (region.Right - region.Left) * fw;
        var rh = (region.Bottom - region.Top) * fh;
        var fallbackY = 0.3;
        foreach (var text in texts)
        {
            if (Texts.TryGetValue(text, out var t))
            {
                lines.Add(new TextLine(text, new TextBox(
                    ((t.X - (region.Left * fw)) / rw), ((t.Y - (region.Top * fh)) / rh),
                    ((t.X + t.W - (region.Left * fw)) / rw), ((t.Y + t.H - (region.Top * fh)) / rh))));
            }
            else
            {
                lines.Add(new TextLine(text, new TextBox(0.1, fallbackY, 0.6, fallbackY + 0.03)));
                fallbackY += 0.06;
            }
        }
        return lines;
    }
}

sealed class Vectors(string? realFramesPath)
{
    public readonly JsonObject Root = [];
    private readonly Dictionary<string, Scene> scenes = new(StringComparer.Ordinal);
    private readonly JsonArray frames = [];

    static readonly (int, int, int) Dark = (22, 22, 26);
    static readonly (int, int, int) Gray = (120, 120, 126);
    static readonly (int, int, int) White = (250, 250, 255);
    static readonly (int, int, int) BubbleWhite = (255, 255, 255);
    static readonly (int, int, int) Blue = (52, 120, 246);
    static readonly (int, int, int) Card = (226, 226, 232);

    public string Summary() =>
        string.Join(", ", Root.Select(pair => $"{pair.Key} {(pair.Value is JsonArray a ? a.Count : pair.Value is JsonObject o ? o.Count : 1)}"));

    // ---------------------------------------------------------------- yardımcılar

    /// <summary>Karenin R, G, B baytlarının FNV-1a 64 özeti (Swift'te aynı hesap).</summary>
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

    static JsonArray Box(TextBox b) => [b.Left, b.Top, b.Right, b.Bottom];
    static JsonNode? Box(CropRegion? b) => b is null ? null : new JsonArray(b.Left, b.Top, b.Right, b.Bottom);
    static TextBox Tb(CropRegion c) => new(c.Left, c.Top, c.Right, c.Bottom);
    static CropRegion Cr(double left, double top, double right, double bottom) => new(top, bottom, left, right);

    static JsonArray LinesJson(IEnumerable<TextLine> lines) =>
        [.. lines.Select(l => (JsonNode)new JsonObject { ["t"] = l.Text, ["b"] = l.Box is { } b ? Box(b) : null })];

    static string Kind(PhonePieceKind kind) => char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..];

    static JsonArray PiecesJson(IEnumerable<PhonePiece> pieces) =>
        [.. pieces.Select(p => (JsonNode)new JsonObject { ["k"] = Kind(p.Kind), ["t"] = p.Text, ["b"] = Box(p.Box), ["n"] = p.Name })];

    static TextLine L(string text, double left, double top, double right, double bottom) => new(text, new TextBox(left, top, right, bottom));

    static object? Call(Type type, string name, object? target, params object?[] args)
    {
        var method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
            .Single(m => m.Name == name && m.GetParameters().Length == args.Length);
        return method.Invoke(target, args);
    }

    // ---------------------------------------------------------------- kareler

    Scene AddScene(Scene scene)
    {
        scenes[scene.Id] = scene;
        frames.Add(new JsonObject
        {
            ["id"] = scene.Id,
            ["w"] = scene.Canvas.W,
            ["h"] = scene.Canvas.H,
            ["ops"] = scene.Canvas.Ops.DeepClone(),
            ["hash"] = Hash(scene.Canvas.ToFrame()),
        });
        return scene;
    }

    /// <summary>Koyu sahne üstünde telefon: gövde, ekran; içeriği <paramref name="content"/> çizer.</summary>
    static Scene Phone(string id, Action<Scene> content, (int, int, int)? screenColor = null, int shear = 0, (int, int, int)? body = null,
        int sx = 260, int sy = 60, int sw = 120, int sh = 240, int seed = 11, int width = 640, int height = 360, bool hints = true,
        Action<Canvas>? background = null)
    {
        var canvas = new Canvas(width, height);
        if (background is null)
        {
            canvas.VGrad(34, 40, 54, 10, 12, 18).Noise(seed, 5);
            canvas.RRect(40, 150, 120, 180, 0, 58, 54, 50).RRect(470, 120, 140, 200, 0, 44, 52, 60);
        }
        else
        {
            background(canvas);
        }
        var scene = new Scene(id, canvas) { Screen = (sx, sy, sw, sh), Shear = shear, Pivot = sy + (sh / 2) };
        var (br, bg, bb) = body ?? (16, 16, 20);
        canvas.RRect(sx - 12, sy - 16, sw + 24, sh + 32, 16, br, bg, bb, shear, scene.Pivot);
        var (r, g, b) = screenColor ?? (236, 236, 240);
        canvas.RRect(sx, sy, sw, sh, 10, r, g, b, shear, scene.Pivot);
        content(scene);
        if (hints) scene.FrameText("SCROLL", 500, 332, 36, 8, (226, 226, 226), 91).FrameText("EXIT", 556, 332, 24, 8, (226, 226, 226), 92);
        return scene;
    }

    /// <summary>Sohbet ekranı; <paramref name="scroll"/> piksel yukarı kaydırılmış (başlığın altına kalan balonlar çizilmez).</summary>
    static void Chat(Scene s, bool more = false, int scroll = 0)
    {
        Scene B(int x, int y, int w, int h, (int, int, int) color) => y - scroll < 0 ? s : s.Bubble(x, y - scroll, w, h, color);
        Scene T(string text, int x, int y, int w, int h, (int, int, int) color, int seed) => y - scroll < 0 ? s : s.Text(text, x, y - scroll, w, h, color, seed);
        B(6, 38, 84, 30, BubbleWhite);
        T("Hey, where are you right now?", 12, 43, 70, 7, Dark, 3);
        T("We need to talk.", 12, 55, 44, 7, Dark, 4);
        B(40, 76, 74, 18, Blue);
        T("On my way.", 46, 81, 52, 7, White, 5);
        B(6, 100, 92, 42, BubbleWhite);
        T("Meet me at the marina", 12, 105, 76, 7, Dark, 6);
        T("before the boat leaves,", 12, 116, 78, 7, Dark, 7);
        T("and bring the cash.", 12, 127, 60, 7, Dark, 8);
        B(6, 150, 72, 20, Card);
        T("Pelican Bay Marina", 12, 156, 58, 7, Dark, 9);
        T("Today", 48, 177, 24, 6, Gray, 10);
        B(50, 188, 64, 18, Blue);
        T("Got it. Ten minutes.", 55, 193, 54, 7, White, 11);
        if (more)
        {
            B(6, 212, 80, 18, BubbleWhite);
            T("See you there.", 12, 217, 50, 7, Dark, 12);
            B(60, 236, 50, 18, Blue);
            T("On it.", 66, 241, 30, 7, White, 13);
        }
        s.Bubble(0, 0, 120, 30, (250, 250, 252), 10);
        s.Text("Lucia", 45, 10, 30, 8, Dark, 1).Text("online", 50, 21, 20, 5, Gray, 2);
    }

    /// <summary>Renk denemesi: soldaki mavi balon, sağa yaslı geniş beyaz balon, dar gelen ve giden balonlar.</summary>
    static void ColorChat(Scene s)
    {
        s.Bubble(6, 38, 84, 30, Blue).Text("Hey, where are you right now?", 12, 43, 70, 7, White, 3).Text("We need to talk.", 12, 55, 44, 7, White, 4);
        s.Bubble(40, 76, 74, 18, Blue).Text("On my way.", 46, 81, 52, 7, White, 5);
        s.Bubble(6, 100, 92, 42, BubbleWhite).Text("Meet me at the marina", 12, 105, 76, 7, Dark, 6)
            .Text("before the boat leaves,", 12, 116, 78, 7, Dark, 7).Text("and bring the cash.", 12, 127, 60, 7, Dark, 8);
        s.Bubble(28, 148, 90, 30, BubbleWhite).Text("Sure, I'll be there soon enough", 32, 153, 82, 7, Dark, 14).Text("don't worry.", 32, 164, 60, 7, Dark, 15);
        s.Bubble(50, 188, 64, 18, Blue).Text("Got it. Ten minutes.", 55, 193, 54, 7, White, 11);
        s.Bubble(6, 212, 50, 18, BubbleWhite).Text("Okay then.", 12, 217, 36, 7, Dark, 16);
        s.Bubble(0, 0, 120, 30, (250, 250, 252), 10);
        s.Text("Lucia", 45, 10, 30, 8, Dark, 1);
    }

    static readonly string[] ColorTexts =
    [
        "Lucia", "Hey, where are you right now?", "We need to talk.", "On my way.", "Meet me at the marina", "before the boat leaves,",
        "and bring the cash.", "Sure, I'll be there soon enough", "don't worry.", "Got it. Ten minutes.", "Okay then.",
    ];

    static readonly string[] ChatMoreTexts =
    [
        "Lucia", "online", "On my way.", "Meet me at the marina", "before the boat leaves,", "and bring the cash.", "Pelican Bay Marina", "Today",
        "Got it. Ten minutes.", "See you there.", "On it.",
    ];

    static readonly string[] ChatTexts =
    [
        "Lucia", "online", "Hey, where are you right now?", "We need to talk.", "On my way.", "Meet me at the marina",
        "before the boat leaves,", "and bring the cash.", "Pelican Bay Marina", "Today", "Got it. Ten minutes.",
    ];

    static void List(Scene s)
    {
        s.Bubble(0, 0, 120, 30, (250, 250, 252), 10);
        s.Text("Messages", 35, 12, 50, 9, Dark, 21);
        (string Name, string Preview, (int, int, int) Avatar)[] rows =
        [
            ("Jason", "Where are you? Call me…", (200, 80, 80)),
            ("Brian", "Meet here. Bring a piece.", (80, 160, 90)),
            ("Donnie", "Dropped that stuff off for…", (90, 110, 200)),
            ("Cal Hampton", "You seen the news?", (180, 140, 60)),
        ];
        var y = 38;
        var seed = 30;
        foreach (var (name, preview, avatar) in rows)
        {
            s.Bubble(8, y, 20, 20, avatar, 10);
            s.Text(name, 34, y + 2, Math.Min(70, 8 * name.Length), 7, Dark, seed++).Text(preview, 34, y + 12, 76, 6, Gray, seed++);
            y += 32;
        }
        s.Text("Suggested", 8, y + 2, 40, 6, Gray, seed++);
        y += 14;
        s.Bubble(8, y, 20, 20, (150, 90, 160), 10);
        s.Text("Boobie Ike", 34, y + 2, 60, 7, Dark, seed++).Text("Yo, got a job for you", 34, y + 12, 70, 6, Gray, seed++);
    }

    static readonly string[] ListTexts =
    [
        "Messages", "Jason", "Where are you? Call me…", "Brian", "Meet here. Bring a piece.", "Donnie", "Dropped that stuff off for…",
        "Cal Hampton", "You seen the news?", "Suggested", "Boobie Ike", "Yo, got a job for you",
    ];

    void BuildFrames()
    {
        AddScene(Phone("chat", s => Chat(s)));
        AddScene(Phone("chat-more", s => Chat(s, more: true, scroll: 40)));
        AddScene(Phone("chat-colors", ColorChat, seed: 26));
        AddScene(Phone("chat-tilted", s => Chat(s), shear: 60, seed: 12));
        AddScene(Phone("chat-tilted-left", s => Chat(s), shear: -45, sx: 300, seed: 13));
        AddScene(Phone("list", List, seed: 14));
        AddScene(Phone("night", s => Chat(s), screenColor: (150, 150, 156), body: (8, 8, 10), seed: 15,
            background: c => c.VGrad(14, 16, 22, 4, 5, 8).Noise(15, 3)));
        AddScene(Phone("warm", s => Chat(s), screenColor: (240, 226, 196), seed: 16));
        AddScene(Phone("blank", _ => { }, seed: 17));
        AddScene(Phone("small", s => Chat(s), sx: 290, sy: 120, sw: 60, sh: 80, seed: 18));
        AddScene(Phone("no-frame", s => Chat(s), body: (210, 140, 60), seed: 19,
            background: c => c.Fill(205, 140, 62).Noise(19, 4)));
        AddScene(Phone("big", s => Chat(s), sx: 180, sy: 20, sw: 170, sh: 320, seed: 20));
        var flat = new Canvas(640, 360).Fill(128, 128, 128);
        AddScene(new Scene("flat", flat));
        var noisy = new Canvas(640, 360).VGrad(90, 90, 90, 160, 160, 160).Noise(21, 60);
        AddScene(new Scene("noise", noisy));
        var sky = new Canvas(640, 360).VGrad(20, 24, 30, 8, 8, 10).Noise(22, 4).RRect(0, 0, 640, 130, 0, 228, 230, 234)
            .Ink(200, 40, 120, 8, 30, 30, 30, 23).RRect(200, 130, 240, 230, 0, 40, 40, 44);
        AddScene(new Scene("sky-edge", sky));
        var panel = new Canvas(640, 360).VGrad(30, 30, 40, 10, 10, 14).Noise(24, 4).RRect(150, 90, 340, 160, 12, 16, 16, 20)
            .RRect(160, 100, 320, 140, 8, 236, 236, 240).Ink(180, 120, 200, 8, 20, 20, 24, 25).Ink(180, 140, 160, 8, 20, 20, 24, 26)
            .Ink(180, 160, 220, 8, 20, 20, 24, 27);
        AddScene(new Scene("landscape-panel", panel));
        var tall = new Canvas(200, 720).VGrad(20, 20, 30, 200, 200, 210).Noise(28, 20).Ink(20, 300, 120, 10, 0, 0, 0, 29);
        AddScene(new Scene("tall", tall));
        var low = new Canvas(640, 360).Fill(125, 125, 125).RRect(256, 56, 128, 248, 0, 90, 90, 90).RRect(260, 60, 120, 240, 0, 118, 118, 118)
            .Ink(270, 80, 90, 7, 20, 20, 20, 31).Ink(270, 100, 70, 7, 20, 20, 20, 32).Ink(270, 120, 95, 7, 20, 20, 20, 33);
        AddScene(new Scene("low-contrast", low));
        var triangle = new Canvas(640, 360).VGrad(30, 30, 40, 10, 10, 14).Noise(34, 3);
        for (var k = 0; k < 12; k++) triangle.RRect(320 - 6 - (k * 6), 60 + (k * 20), 12 + (k * 12), 20, 0, 236, 236, 240);
        triangle.Ink(300, 200, 40, 7, 20, 20, 20, 35);
        AddScene(new Scene("triangle", triangle));
        var tiny = new Canvas(80, 60).Fill(30, 30, 30).RRect(30, 10, 20, 40, 2, 236, 236, 240);
        AddScene(new Scene("tiny", tiny));
        Root["frames"] = frames;
    }

    // ---------------------------------------------------------------- PhoneScreen, PhoneTilt, PhoneColors

    JsonObject Metrics(Frame frame, CropRegion box)
    {
        var (median, background, ink) = PhoneScreen.UiStats(frame, box);
        return new JsonObject
        {
            ["box"] = Box(box),
            ["medianLuma"] = PhoneScreen.MedianLuma(frame, box),
            ["screenShare"] = PhoneScreen.ScreenShare(frame, box),
            ["stillThere"] = PhoneScreen.StillThere(frame, box),
            ["textRowShare"] = PhoneScreen.TextRowShare(frame, box),
            ["uiStats"] = new JsonArray(median, background, ink),
            ["looksLikeUi"] = PhoneScreen.LooksLikeUi(frame, box),
            ["angle"] = PhoneTilt.Angle(frame, box),
            ["signature"] = Convert.ToHexString(RegionSignature.Of(frame, box)).ToLowerInvariant(),
            ["stretchedHash"] = Hash(PhoneTilt.Stretched(RegionCropper.Crop(frame, box))),
        };
    }

    void BuildScreens()
    {
        var screens = new JsonArray();
        var trace = new List<string>();
        PhoneScreen.Trace = trace.Add;
        foreach (var (id, scene) in scenes)
        {
            var frame = scene.Canvas.ToFrame();
            trace.Clear();
            var found = PhoneScreen.Find(frame);
            var entry = new JsonObject
            {
                ["frame"] = id,
                ["screen"] = Box(found),
                ["rejection"] = PhoneScreen.LastRejection,
                ["trace"] = new JsonArray([.. trace.Select(t => (JsonNode)t)]),
            };
            var metrics = new JsonArray();
            if (found is not null) metrics.Add(Metrics(frame, found));
            if (scene.Screen.W > 0)
            {
                var (x, y, w, h) = scene.Screen;
                metrics.Add(Metrics(frame, Cr((double)x / frame.Width, (double)y / frame.Height, (double)(x + w) / frame.Width, (double)(y + h) / frame.Height)));
            }
            metrics.Add(Metrics(frame, Cr(0.3, 0.1, 0.7, 0.9)));
            metrics.Add(Metrics(frame, Cr(0, 0, 1, 1)));
            entry["metrics"] = metrics;
            var dark = new JsonArray();
            var colors = new JsonArray();
            foreach (var (text, t) in scene.Texts)
            {
                var box = new TextBox((double)t.X / frame.Width, (double)t.Y / frame.Height, (double)(t.X + t.W) / frame.Width, (double)(t.Y + t.H) / frame.Height);
                var padded = new TextBox(box.Left - 0.01, box.Top - 0.01, box.Right + 0.01, box.Bottom + 0.01);
                dark.Add(new JsonObject { ["box"] = Box(padded), ["value"] = PhoneScreen.DarkOnLight(frame, padded) });
                var (bg, fg) = PhoneColors.Measure(frame, padded);
                colors.Add(new JsonObject { ["box"] = Box(padded), ["bg"] = bg, ["fg"] = fg });
            }
            foreach (var box in (TextBox[])[new(0.1, 0.8, 0.9, 0.86), new(-0.1, -0.1, 0.2, 0.2), new(0.5, 0.5, 0.5, 0.5), new(0.95, 0.95, 1.2, 1.2)])
            {
                dark.Add(new JsonObject { ["box"] = Box(box), ["value"] = PhoneScreen.DarkOnLight(frame, box) });
                var (bg, fg) = PhoneColors.Measure(frame, box);
                colors.Add(new JsonObject { ["box"] = Box(box), ["bg"] = bg, ["fg"] = fg });
            }
            entry["darkOnLight"] = dark;
            entry["colors"] = colors;
            screens.Add(entry);
        }
        PhoneScreen.Trace = null;
        var shaped = new JsonArray();
        foreach (var (box, w, h) in ((CropRegion, int, int)[])
                 [(Cr(0.4, 0.2, 0.6, 0.8), 120, 216), (Cr(0.1, 0.2, 0.3, 0.8), 120, 216), (Cr(0.4, 0.1, 0.6, 0.95), 120, 300),
                  (Cr(0.4, 0.2, 0.6, 0.8), 160, 216), (Cr(0.4, 0.2, 0.6, 0.56), 50, 130), (Cr(0.45, 0.3, 0.55, 0.66), 0, 130)])
            shaped.Add(new JsonObject { ["box"] = Box(box), ["w"] = w, ["h"] = h, ["value"] = (bool)Call(typeof(PhoneScreen), "PhoneShaped", null, box, w, h)! });
        var warm = new JsonArray();
        foreach (var (r, g, b) in ((int, int, int)[])[(240, 226, 196), (240, 226, 189), (200, 210, 180), (250, 250, 250), (130, 125, 119), (119, 119, 119)])
            warm.Add(new JsonObject { ["rgb"] = new JsonArray(r, g, b), ["value"] = (bool)Call(typeof(PhoneScreen), "WarmWhite", null, r, g, b)! });
        Root["screens"] = screens;
        Root["phoneShaped"] = shaped;
        Root["warmWhite"] = warm;
    }

    // ---------------------------------------------------------------- GtaPhoneVision

    void BuildReaders()
    {
        var reader = new ScriptReader();
        var phone = new GtaPhoneReader(reader);
        var readers = new JsonArray();
        var cases = new (string Frame, PixelRect Area, bool Darkest, List<TextLine> Lines)[]
        {
            ("chat", new PixelRect(260, 60, 120, 240), false,
                [L("Lucia", 0.375, 0.04, 0.625, 0.075), L("  Hey, where are you  ", 0.05, 0.18, 0.64, 0.21), L("   ", 0.1, 0.3, 0.2, 0.32),
                 new TextLine("no box"), L("right now?", 0.66, 0.181, 0.9, 0.209), L("On my way.", 0.383, 0.3375, 0.8167, 0.3667)]),
            ("chat", new PixelRect(286, 136, 74, 18), true, [L("On my way.", 0.081, 0.278, 0.784, 0.667), L("x", 0.9, 0.2, 0.95, 0.9)]),
            ("chat", new PixelRect(600, 340, 100, 50), false, [L("EXIT", 0.1, 0.1, 0.7, 0.9)]),
            ("chat", new PixelRect(-20, -20, 60, 60), false, [L("corner", 0.25, 0.25, 0.75, 0.5)]),
            ("chat", new PixelRect(100, 100, 7, 40), false, [L("never", 0.1, 0.1, 0.9, 0.9)]),
            ("tall", new PixelRect(10, 100, 180, 500), false, [L("middle", 0.05, 0.4, 0.7, 0.42), L("half", 0.3, 0.5, 0.5, 0.5)]),
            ("tall", new PixelRect(0, 0, 200, 720), true, [L("whole", 0.1, 0.41, 0.6, 0.43)]),
        };
        foreach (var (frameId, area, darkest, lines) in cases)
        {
            reader.Begin([lines]);
            var result = (List<PhoneOcrLine>)Call(typeof(GtaPhoneReader), "ReadLines", phone, scenes[frameId].Canvas.ToFrame(), area, darkest)!;
            readers.Add(new JsonObject
            {
                ["frame"] = frameId,
                ["area"] = new JsonArray(area.X, area.Y, area.W, area.H),
                ["darkest"] = darkest,
                ["lines"] = LinesJson(lines),
                ["calls"] = reader.Calls.DeepClone(),
                ["result"] = OcrJson(result),
            });
        }
        Root["readers"] = readers;

        var visual = new JsonArray();
        List<PhoneOcrLine>[] sets =
        [
            [],
            [Ocr("Hey", 10, 10, 20, 8), Ocr("there", 34, 11, 30, 8), Ocr("next", 10, 24, 25, 8), Ocr("line", 40, 23, 20, 9)],
            [Ocr("b", 50, 100, 10, 4), Ocr("a", 10, 101, 10, 4), Ocr("c", 30, 104, 10, 4), Ocr("d", 30, 110, 10, 4), Ocr("e", 0, 99, 10, 2)],
            [Ocr("SETTINGS", 300, 40, 80, 20), Ocr("MAP", 100, 42, 40, 18), Ocr("BRIEF", 180, 44, 50, 18), Ocr("Help", 100, 90, 40, 16), Ocr("Text", 150, 91, 40, 16)],
            [Ocr("same", 10, 10, 20, 10), Ocr("same2", 10, 10, 20, 10), Ocr("tie", 5, 10, 20, 10)],
        ];
        foreach (var set in sets)
            visual.Add(new JsonObject { ["lines"] = OcrJson(set), ["result"] = OcrJson((List<PhoneOcrLine>)Call(typeof(GtaPhoneReader), "VisualLines", null, set)!) });
        Root["visualLines"] = visual;

        var rects = new JsonArray();
        foreach (var (a, b) in ((PixelRect, PixelRect)[])[(new(10, 20, 30, 40), new(25, 50, 10, 30)), (new(0, 0, 5, 5), new(5, 5, 5, 5)), (new(-3, 7, 13, 1), new(100, -20, 3, 300))])
        {
            rects.Add(new JsonObject
            {
                ["a"] = new JsonArray(a.X, a.Y, a.W, a.H),
                ["b"] = new JsonArray(b.X, b.Y, b.W, b.H),
                ["union"] = new JsonArray(PixelRect.Union(a, b).X, PixelRect.Union(a, b).Y, PixelRect.Union(a, b).W, PixelRect.Union(a, b).H),
                ["overlaps"] = a.Overlaps(b),
                ["midY"] = a.MidY,
                ["fraction"] = new JsonArray([.. a.Fraction(1920, 1080).Select(v => (JsonNode)v)]),
                ["fraction2"] = new JsonArray([.. b.Fraction(333, 777).Select(v => (JsonNode)v)]),
                ["textBox"] = Box(a.ToTextBox(640, 360)),
            });
        }
        Root["pixelRects"] = rects;
        var colors = new JsonArray();
        foreach (var (r, g, b) in ((int, int, int)[])[(0, 0, 0), (255, 128, 7), (12, 200, 99)])
        {
            var c = new Rgb(r, g, b);
            colors.Add(new JsonObject
            {
                ["rgb"] = new JsonArray(r, g, b), ["low"] = c.Low, ["high"] = c.High, ["sum"] = c.Sum, ["hex"] = c.Hex,
                ["distance"] = Rgb.Distance(c, new Rgb(100, 100, 100)),
            });
        }
        var median = (Rgb)Call(typeof(GtaPhoneVision), "Median", null, new List<Rgb> { new(1, 200, 30), new(5, 100, 31), new(3, 150, 2), new(9, 9, 9) })!;
        Root["rgb"] = colors;
        Root["rgbMedian"] = new JsonArray(median.R, median.G, median.B);
        var px = new JsonArray();
        var chatFrame = scenes["chat"].Canvas.ToFrame();
        foreach (var (x, y) in ((int, int)[])[(0, 0), (320, 180), (-5, 400), (700, -1), (290, 143)])
        {
            var p = (Rgb)Call(typeof(GtaPhoneVision), "Px", null, chatFrame, x, y)!;
            px.Add(new JsonObject { ["x"] = x, ["y"] = y, ["rgb"] = new JsonArray(p.R, p.G, p.B) });
        }
        Root["px"] = px;
    }

    static PhoneOcrLine Ocr(string text, int x, int y, int w, int h) => new(text, new PixelRect(x, y, w, h));

    static JsonArray OcrJson(IEnumerable<PhoneOcrLine> lines) =>
        [.. lines.Select(l => (JsonNode)new JsonObject { ["t"] = l.Text, ["r"] = new JsonArray(l.Rect.X, l.Rect.Y, l.Rect.W, l.Rect.H) })];

    // ---------------------------------------------------------------- PhonePieces

    void BuildSplits()
    {
        var splits = new JsonArray();
        void Add(string name, List<TextLine> lines) =>
            splits.Add(new JsonObject { ["name"] = name, ["lines"] = LinesJson(lines), ["pieces"] = PiecesJson(PhonePieces.Split(new Reading(lines))) });

        Add("boş", []);
        Add("sohbet", [
            L("12:41", 0.05, 0.005, 0.2, 0.03), L("Lucia", 0.4, 0.04, 0.6, 0.075), L("online", 0.42, 0.085, 0.58, 0.105),
            L("Hey, where are you right now?", 0.07, 0.18, 0.66, 0.21), L("We need to talk.", 0.07, 0.23, 0.44, 0.26),
            L("On my way.", 0.5, 0.34, 0.9, 0.37), L("Meet me at the marina", 0.07, 0.44, 0.7, 0.47),
            L("before the boat leaves,", 0.07, 0.49, 0.72, 0.52), L("and bring the cash.", 0.07, 0.54, 0.57, 0.57),
            L("Pelican Bay Marina", 0.07, 0.65, 0.55, 0.68), L("Today", 0.4, 0.74, 0.6, 0.765), L("Got it. Ten minutes.", 0.46, 0.8, 0.92, 0.83),
            L("x", 0.1, 0.9, 0.12, 0.92), L("half line", 0.1, 0.98, 0.5, 0.995)]);
        Add("liste", [
            L("Messages", 0.29, 0.05, 0.71, 0.085), L("Jason", 0.28, 0.17, 0.5, 0.2), L("Where are you? Call me…", 0.28, 0.21, 0.92, 0.235),
            L("Brian", 0.28, 0.3, 0.48, 0.33), L("Meet here. Bring a piece.", 0.28, 0.34, 0.92, 0.365),
            L("Donnie", 0.28, 0.43, 0.52, 0.46), L("Dropped that stuff off for…", 0.28, 0.47, 0.92, 0.495),
            L("Cal Hampton", 0.28, 0.56, 0.75, 0.59), L("You seen the news?", 0.28, 0.6, 0.85, 0.625),
            L("Suggested", 0.07, 0.69, 0.4, 0.715), L("Boobie Ike 2", 0.28, 0.75, 0.75, 0.78), L("Yo, got a job for you", 0.28, 0.79, 0.86, 0.815)]);
        Add("liste-sık", [
            L("Messages", 0.29, 0.05, 0.71, 0.085), L("Jason", 0.28, 0.17, 0.5, 0.2), L("Where are you? Call me…", 0.28, 0.205, 0.92, 0.235),
            L("Brian", 0.28, 0.245, 0.48, 0.275), L("Meet here. Bring a piece.", 0.28, 0.28, 0.92, 0.31),
            L("Donnie", 0.28, 0.32, 0.52, 0.35), L("Dropped that stuff off for…", 0.28, 0.355, 0.92, 0.385)]);
        Add("liste-başlıksız", [
            L("Jason", 0.28, 0.06, 0.5, 0.09), L("Where are you? Call me…", 0.28, 0.1, 0.92, 0.125),
            L("Brian", 0.28, 0.2, 0.48, 0.23), L("Meet here. Bring a piece.", 0.28, 0.24, 0.92, 0.265),
            L("Donnie", 0.28, 0.34, 0.52, 0.37), L("Dropped that stuff off for…", 0.28, 0.38, 0.92, 0.405),
            L("Cal Hampton", 0.28, 0.48, 0.75, 0.51), L("You seen the news?", 0.28, 0.52, 0.85, 0.545)]);
        Add("liste-eğik", [
            L("Jason", 0.2, 0.17, 0.42, 0.2), L("Where are you? Call me…", 0.2, 0.21, 0.84, 0.235),
            L("Brian", 0.23, 0.3, 0.43, 0.33), L("Meet here. Bring a piece.", 0.23, 0.34, 0.87, 0.365),
            L("Donnie", 0.26, 0.43, 0.5, 0.46), L("Dropped that stuff off for…", 0.26, 0.47, 0.9, 0.495),
            L("Cal Hampton", 0.29, 0.56, 0.76, 0.59), L("You seen the news?", 0.29, 0.6, 0.86, 0.625)]);
        Add("liste-tek-satır", [
            L("Messages", 0.29, 0.05, 0.71, 0.085), L("Pinned", 0.07, 0.12, 0.3, 0.145), L("Jason", 0.28, 0.17, 0.5, 0.2),
            L("Where are you? Call me…", 0.28, 0.21, 0.92, 0.235), L("Brian ●", 0.28, 0.3, 0.52, 0.33), L("see you at the docks", 0.28, 0.4, 0.9, 0.43),
            L("Recent.", 0.07, 0.5, 0.3, 0.525), L("Donnie 3", 0.28, 0.56, 0.52, 0.59), L("Dropped that stuff off for…", 0.28, 0.6, 0.92, 0.625)]);
        Add("grup", [
            L("Crew", 0.42, 0.04, 0.58, 0.075), L("3 members", 0.4, 0.085, 0.6, 0.105), L("Lucia, Jason, Cal Hampton", 0.2, 0.15, 0.8, 0.175),
            L("Cal Hampton", 0.07, 0.22, 0.36, 0.245), L("Did you see that?", 0.07, 0.25, 0.5, 0.28),
            L("Jason", 0.07, 0.34, 0.25, 0.365), L("Yeah. Crazy stuff.", 0.04, 0.37, 0.5, 0.4), L("Real crazy", 0.04, 0.41, 0.35, 0.44),
            L("Keep it quiet, both of you.", 0.42, 0.5, 0.93, 0.53)]);
        Add("simgeler", [
            L("o Lucia", 0.38, 0.04, 0.62, 0.075), L("@ Pelican Bay", 0.07, 0.2, 0.55, 0.23), L("C Jason Duval", 0.07, 0.3, 0.5, 0.33),
            L("O Vice Beach Pier Area Two", 0.07, 0.4, 0.8, 0.43), L("ab Something here", 0.07, 0.5, 0.6, 0.53),
            L("9 Leonida Keys", 0.07, 0.6, 0.5, 0.63), L("Hi", 0.07, 0.7, 0.2, 0.73)]);
        Add("durum-başlıksız", [L("typing…", 0.4, 0.05, 0.6, 0.07), L("Where are you?", 0.07, 0.2, 0.5, 0.23), L("Here.", 0.6, 0.3, 0.9, 0.33)]);
        Add("durum-ayrık", [
            L("Brian", 0.42, 0.04, 0.58, 0.075), L("last seen today at five", 0.3, 0.09, 0.7, 0.11),
            L("Ok. There's some cash in", 0.07, 0.2, 0.6, 0.23), L("the back.", 0.07, 0.24, 0.3, 0.27)]);
        Add("durum-bitişik", [
            L("Brian", 0.42, 0.04, 0.58, 0.075), L("last seen today at five", 0.3, 0.09, 0.7, 0.11),
            L("ok. There's some cash in", 0.3, 0.115, 0.7, 0.135), L("the back.", 0.07, 0.24, 0.3, 0.27)]);
        Add("başlık-cümle", [L("Hey! Are you there?", 0.07, 0.05, 0.6, 0.08), L("Yes.", 0.6, 0.15, 0.9, 0.18)]);
        Add("resim", [
            L("Lucia", 0.42, 0.04, 0.58, 0.075), L("Look at this", 0.07, 0.15, 0.4, 0.18), L("BIG POSTER TEXT", 0.07, 0.2, 0.9, 0.4),
            L("Nice!", 0.6, 0.45, 0.85, 0.48), L("Right?", 0.07, 0.55, 0.3, 0.58)]);
        Add("geniş-balonlar", [
            L("Brian", 0.42, 0.04, 0.58, 0.075), L("Ok. There's some cash in the back of the car", 0.05, 0.15, 0.95, 0.18),
            L("You can take it, it's yours", 0.05, 0.19, 0.9, 0.22), L("Thanks, man. I owe you one, seriously", 0.06, 0.3, 0.96, 0.33),
            L("Sure.", 0.7, 0.4, 0.95, 0.43), L("No problem at all.", 0.05, 0.5, 0.5, 0.53)]);
        // Eşik sınırları: satır aralığı (0,9 satır boyu), sol kenar kayması (0,06), giden balon uzaklığı (0,08), etiket ortası.
        Add("sınır-aralık", [
            L("Brian", 0.42, 0.04, 0.58, 0.07), L("First line of it", 0.07, 0.2, 0.6, 0.23), L("second line here", 0.07, 0.256, 0.5, 0.286),
            L("third, apart", 0.07, 0.314, 0.5, 0.344), L("shifted left edge", 0.125, 0.37, 0.5, 0.4), L("shifted more edge", 0.19, 0.425, 0.6, 0.455)]);
        Add("sınır-giden", [
            L("Brian", 0.42, 0.04, 0.58, 0.07), L("Left aligned one.", 0.05, 0.2, 0.5, 0.23), L("Barely right one.", 0.135, 0.3, 0.95, 0.33),
            L("Clearly right one.", 0.5, 0.4, 0.95, 0.43), L("Today", 0.29, 0.5, 0.49, 0.53), L("Today", 0.3, 0.6, 0.52, 0.63)]);
        Add("tek-satır", [L("Just one line here", 0.3, 0.5, 0.7, 0.53)]);
        Add("iki-satır", [L("Title", 0.4, 0.05, 0.6, 0.08), L("Body text.", 0.1, 0.3, 0.5, 0.33)]);

        // Gerçek oyun karelerinin okumaları (Fixtures/gta6-phone-frames.json): telefonun kaba yeri bulunup satırlar ona
        // oranlanır.
        if (realFramesPath is not null && File.Exists(realFramesPath))
        {
            var screenAreas = new JsonArray();
            foreach (var item in JsonNode.Parse(File.ReadAllText(realFramesPath))!.AsArray())
            {
                var id = item!["frame"]!.GetValue<string>();
                var lines = item["lines"]!.AsArray().Select(l =>
                {
                    var b = l!["box"]!.AsArray().Select(v => v!.GetValue<double>()).ToArray();
                    return new TextLine(l["text"]!.GetValue<string>(), new TextBox(b[0], b[1], b[2], b[3]));
                }).ToList();
                var area = GamePhone.ScreenArea(new Reading(lines));
                screenAreas.Add(new JsonObject { ["name"] = id, ["lines"] = LinesJson(lines), ["area"] = area is { } a ? Box(a) : null });
                if (area is { } s)
                {
                    var screen = new TextBox(s.Left - 0.02, s.Top - 0.05, s.Right + 0.02, s.Bottom + 0.04);
                    var inside = lines.Where(l => l.Box is { } b && b.Left >= screen.Left && b.Right <= screen.Right && b.Top >= screen.Top && b.Bottom <= screen.Bottom)
                        .Select(l => l with
                        {
                            Box = new TextBox((l.Box!.Value.Left - screen.Left) / (screen.Right - screen.Left), (l.Box.Value.Top - screen.Top) / (screen.Bottom - screen.Top),
                                (l.Box.Value.Right - screen.Left) / (screen.Right - screen.Left), (l.Box.Value.Bottom - screen.Top) / (screen.Bottom - screen.Top)),
                        }).ToList();
                    Add("gerçek-" + id, inside);
                }
            }
            // Yapay okumalar: dar sütun yok, kısa sütun, iki sütun.
            screenAreas.Add(new JsonObject { ["name"] = "kısa", ["lines"] = LinesJson([L("ab", 0.45, 0.3, 0.55, 0.32), L("cd", 0.45, 0.35, 0.55, 0.37), L("ef", 0.45, 0.4, 0.55, 0.42), L("gh", 0.45, 0.45, 0.55, 0.47)]) });
            screenAreas.Add(new JsonObject { ["name"] = "uzun", ["lines"] = LinesJson([L("ab", 0.45, 0.2, 0.55, 0.22), L("cd", 0.45, 0.35, 0.55, 0.37), L("e", 0.45, 0.5, 0.55, 0.52), L("ef", 0.45, 0.4, 0.55, 0.42), L("gh", 0.46, 0.5, 0.56, 0.52), L("wide wide", 0.2, 0.6, 0.8, 0.62)]) });
            foreach (var entry in screenAreas.Skip(screenAreas.Count - 2))
            {
                var lines = entry!["lines"]!.AsArray().Select(l => new TextLine(l!["t"]!.GetValue<string>(),
                    new TextBox(l["b"]![0]!.GetValue<double>(), l["b"]![1]!.GetValue<double>(), l["b"]![2]!.GetValue<double>(), l["b"]![3]!.GetValue<double>()))).ToList();
                entry["area"] = GamePhone.ScreenArea(new Reading(lines)) is { } a ? Box(a) : null;
            }
            Root["screenAreas"] = screenAreas;
        }
        Root["splits"] = splits;

        var names = new JsonArray();
        foreach (var text in (string[])["Lucia, Jason, Cal Hampton", "Lucia, Jason and more", "Lucia,Jason", "Lucia", "lucia, jason", "Lucia, Jason, Cal Hampton Jr",
                     "Lucia, , Jason", "O'Neil, Mary-Jane, St. Clair", "Lucia, Jason, Cal Hampton says hi", "Lucia, Jason 2"])
            names.Add(new JsonObject { ["t"] = text, ["value"] = PhonePieces.IsNameList(text) });
        Root["nameLists"] = names;
        var places = new JsonArray();
        foreach (var text in (string[])["Pelican Bay Marina", "Pelican", "Vice Beach & Pier", "Leonida Keys, FL", "the Keys", "A B C D E", "Grassrivers Hotel"])
            places.Add(new JsonObject { ["t"] = text, ["value"] = (bool)Call(typeof(PhonePieces), "IsPlace", null, text)! });
        Root["places"] = places;
        var trailing = new JsonArray();
        foreach (var text in (string[])["Brian ●", "Donnie 3", "Cal Hampton", "Lucia o", "X", " a", "Jason  b"])
            trailing.Add(new JsonObject { ["t"] = text, ["value"] = (string)Call(typeof(PhonePieces), "WithoutTrailingIcon", null, text)! });
        Root["trailingIcons"] = trailing;
        var icons = new JsonArray();
        foreach (var line in (TextLine[])[L("o Lucia", 0.3, 0.1, 0.7, 0.2), L("@ Pelican Bay", 0.1, 0.1, 0.6, 0.2), L("  G Grove Street", 0.1, 0.1, 0.6, 0.2),
                     L("ab Something", 0.1, 0.1, 0.6, 0.2), L("I am here", 0.1, 0.1, 0.6, 0.2), L("Q Vice City Beach Pier", 0.1, 0.1, 0.6, 0.2),
                     L("q Vice City Beach Pier", 0.1, 0.1, 0.6, 0.2), L("•• ok", 0.1, 0.1, 0.6, 0.2), L("#1 Fan Club", 0.1, 0.1, 0.6, 0.2), new TextLine("o Lucia")])
        {
            var result = (TextLine)Call(typeof(PhonePieces), "WithoutIcon", null, line)!;
            icons.Add(new JsonObject { ["in"] = LinesJson([line]), ["out"] = LinesJson([result]) });
        }
        Root["withoutIcon"] = icons;
    }

    // ---------------------------------------------------------------- PhoneSession

    sealed record Step(string Frame, object? Found, string[][] Script, string[]? Known = null, List<TextLine>[]? Raw = null);

    void BuildSessions()
    {
        var sessions = new JsonArray();
        var reader = new ScriptReader();

        CropRegion? FoundOf(Step step, Frame frame) => step.Found switch
        {
            "find" => PhoneScreen.Find(frame),
            CropRegion c => c,
            _ => null,
        };

        void Run(string name, params Step[] steps)
        {
            var session = new PhoneSession(reader);
            var list = new JsonArray();
            foreach (var step in steps)
            {
                var scene = scenes[step.Frame];
                var frame = scene.Canvas.ToFrame();
                var found = FoundOf(step, frame);
                var script = step.Raw?.ToList() ?? [.. step.Script.Select(texts => found is null ? [] : scene.Lines(found, texts))];
                reader.Begin(script);
                var known = step.Known;
                session.Known = known is null ? null : text => known.Contains(text);
                var (change, view) = step.Found is "find" ? session.Step(frame) : session.Step(frame, found);
                list.Add(new JsonObject
                {
                    ["frame"] = step.Frame,
                    ["found"] = step.Found is "find" ? "find" : Box(found),
                    ["known"] = known is null ? null : new JsonArray([.. known.Select(k => (JsonNode)k)]),
                    ["script"] = new JsonArray([.. script.Select(s => (JsonNode)LinesJson(s))]),
                    ["change"] = change.ToString().ToLowerInvariant(),
                    ["view"] = view is null ? null : new JsonObject { ["screen"] = Box(view.Screen), ["pieces"] = PiecesJson(view.Pieces) },
                    ["note"] = session.Note,
                    ["candidate"] = Box(session.Candidate),
                    ["isOpen"] = session.IsOpen,
                    ["calls"] = reader.Calls.DeepClone(),
                });
            }
            sessions.Add(new JsonObject { ["name"] = name, ["steps"] = list });
        }

        var chat = ChatTexts;
        var chatMore = ChatMoreTexts;
        string[] hints = ["SCROLL", "EXIT"];
        var garbled = (string[])["Lucia", "online", "Hey, whcre arc yov rlght n0w?", "We nccd to ta1k.", "On my way.", "Meet me at the marina",
            "before the boat leaves,", "and bring the cash.", "Pelican Bay Marina", "Today", "Got it. Ten minutes."];

        Run("sohbet: açılır, kaydırılır, kapanır",
            new Step("chat", "find", [chat, chat]),
            new Step("chat", "find", [chat, chat]),
            new Step("chat", "find", [chat, chat]),
            new Step("chat-more", "find", [chatMore, chatMore]),
            new Step("chat-more", "find", [chatMore, chatMore]),
            new Step("chat", "find", [chat, chat]),
            new Step("flat", "find", []),
            new Step("chat", "find", [chat, chat]),
            new Step("flat", "find", []),
            new Step("flat", "find", []));
        Run("liste sonra sohbet: başlık değişince hemen",
            new Step("list", "find", [ListTexts, ListTexts]),
            new Step("list", "find", [ListTexts, ListTexts]),
            new Step("chat", "find", [chat, chat]),
            new Step("chat-tilted", "find", [chat, chat]),
            new Step("chat-tilted-left", "find", [chat, chat]));
        var listScreen = Cr(260 / 640.0, 60 / 360.0, 380 / 640.0, 300 / 360.0);
        List<TextLine> maps = [L("Maps", 0.375, 0.04, 0.625, 0.075), L("Vice Beach", 0.1, 0.3, 0.5, 0.33), L("Leonida Keys", 0.1, 0.4, 0.55, 0.43)];
        List<TextLine> untitled = [L("Vice Beach", 0.1, 0.3, 0.5, 0.33), L("Leonida Keys", 0.1, 0.4, 0.55, 0.43)];
        List<TextLine> corner = [L("SCROLL", 0.2, 0.7, 0.5, 0.8), L("EXIT", 0.6, 0.7, 0.8, 0.8)];
        var listLines = scenes["list"].Lines(listScreen, ListTexts);
        Run("mesaj dışı uygulama",
            new Step("chat", listScreen, [], Raw: [maps, maps]),
            new Step("list", listScreen, [ListTexts, ListTexts]),
            new Step("list", listScreen, [ListTexts, ListTexts]),
            new Step("chat", listScreen, [], Raw: [maps, maps]),
            new Step("chat-more", listScreen, [], Raw: [maps, maps]),
            new Step("list", listScreen, [ListTexts, ListTexts]),
            new Step("warm", listScreen, [], Raw: [listLines, listLines]),
            new Step("chat", listScreen, [], Raw: [untitled, untitled, corner]),
            new Step("chat-more", listScreen, [], Raw: [untitled, untitled, corner]),
            new Step("chat", listScreen, [], Raw: [untitled, untitled, corner]));
        string[] menu = ["MAP", "BRIEF", "PROGRESS", "All", "Dialogue"];
        Run("duraklatma menüsü ve okunmayan aday",
            new Step("chat", "find", [menu, menu]),
            new Step("chat", "find", [[], []]),
            new Step("noise", "find", []),
            new Step("blank", listScreen, [[], []]));
        string[] noTitle = ["On my way.", "Got it. Ten minutes."];
        Run("başlıksız: köşedeki tuş ipuçları",
            new Step("chat", "find", [noTitle, noTitle, hints]),
            new Step("chat", "find", [noTitle, noTitle, ["SCR0LL"]]),
            new Step("chat-more", "find", [noTitle, noTitle, ["select", "Back"]]),
            new Step("chat", "find", [noTitle, noTitle, ["BACK"]]));
        Run("gerilmiş okuma daha temiz",
            new Step("warm", "find", [garbled, chat]),
            new Step("warm", "find", [chat, garbled]),
            new Step("night", "find", [garbled, garbled]),
            new Step("night", "find", [garbled, garbled]));
        Run("bilinen çeviri beklemeden",
            new Step("chat", "find", [chat, chat]),
            new Step("chat", "find", [chat, chat]),
            new Step("chat-more", "find", [chatMore, chatMore], Known: [.. chatMore]),
            new Step("chat", "find", [chat, chat], Known: ["On my way."]),
            new Step("chat-more", "find", [chatMore, chatMore], Known: []),
            new Step("chat", "find", [chat, chat], Known: [.. chat]));
        var fixedLines = scenes["chat"].Lines(listScreen, chat);
        List<TextLine>[] same = [fixedLines, fixedLines];
        Run("panel boyu sabit",
            new Step("chat", Cr(0.40, 0.15, 0.60, 0.85), [], Raw: same),
            new Step("chat", Cr(0.40, 0.15, 0.60, 0.85), [], Raw: same),
            new Step("chat", Cr(0.30, 0.05, 0.70, 0.95), [], Raw: same),
            new Step("chat-more", Cr(0.31, 0.05, 0.71, 0.95), [], Raw: same),
            new Step("chat", Cr(0.30, 0.04, 0.70, 0.96), [], Raw: same),
            new Step("chat-more", Cr(0.32, 0.05, 0.72, 0.95), [], Raw: same),
            new Step("chat", Cr(0.33, 0.06, 0.73, 0.96), [], Raw: same),
            new Step("chat-more", Cr(0.42, 0.15, 0.62, 0.85), [], Raw: same),
            new Step("chat", Cr(0.55, 0.0, 0.75, 0.7), [], Raw: same),
            new Step("chat-more", Cr(0.05, 0.3, 0.25, 1.0), [], Raw: same));
        Run("balon rengi",
            new Step("chat-colors", "find", [ColorTexts, ColorTexts]),
            new Step("chat-colors", "find", [ColorTexts, ColorTexts]));
        Run("telefon hiç yok",
            new Step("flat", "find", []), new Step("noise", "find", []), new Step("sky-edge", "find", []), new Step("landscape-panel", "find", []));
        Root["sessions"] = sessions;

        var predicates = new JsonArray();
        PhonePiece P(PhonePieceKind kind, string text, string? name = null) => new(kind, text, new TextBox(0.1, 0.1, 0.5, 0.2), name);
        (PhonePiece[] A, PhonePiece[] B)[] pairs =
        [
            ([P(PhonePieceKind.Title, "Lucia"), P(PhonePieceKind.Incoming, "Hey, where are you?")], [P(PhonePieceKind.Title, "Lucia"), P(PhonePieceKind.Incoming, "Hey, whcre are you?")]),
            ([P(PhonePieceKind.Incoming, "Hey, where are you?"), P(PhonePieceKind.Outgoing, "Here.")], [P(PhonePieceKind.Outgoing, "Here.")]),
            ([P(PhonePieceKind.Incoming, "A")], [P(PhonePieceKind.Incoming, "A"), P(PhonePieceKind.Incoming, "B"), P(PhonePieceKind.Incoming, "C")]),
            ([P(PhonePieceKind.Label, "Today"), P(PhonePieceKind.Incoming, "Meet me at the marina")], [P(PhonePieceKind.Incoming, "Meet me at the")]),
            ([P(PhonePieceKind.Incoming, "Meet me at the marina before")], [P(PhonePieceKind.Incoming, "me at the marina")]),
            ([P(PhonePieceKind.Title, "Brian")], [P(PhonePieceKind.Incoming, "Brian")]),
            ([P(PhonePieceKind.ListRow, "Where are you?", "Jason")], [P(PhonePieceKind.ListRow, "Where are you?", "Brian")]),
            ([], []),
            ([P(PhonePieceKind.Label, "Today")], []),
        ];
        foreach (var (x, y) in pairs)
        {
            predicates.Add(new JsonObject
            {
                ["a"] = PiecesJson(x), ["b"] = PiecesJson(y),
                ["sameContent"] = (bool)Call(typeof(PhoneSession), "SameContent", null, (IReadOnlyList<PhonePiece>)x, (IReadOnlyList<PhonePiece>)y)!,
                ["samePiece"] = x.Length > 0 && y.Length > 0 ? (bool)Call(typeof(PhoneSession), "SamePiece", null, x[0], y[0])! : null,
                ["isMessagingA"] = (bool)Call(typeof(PhoneSession), "IsMessaging", null, (IReadOnlyList<PhonePiece>)x)!,
                ["isMessagingB"] = (bool)Call(typeof(PhoneSession), "IsMessaging", null, (IReadOnlyList<PhonePiece>)y)!,
            });
        }
        foreach (var x in (PhonePiece[][])[[P(PhonePieceKind.Incoming, "")], [P(PhonePieceKind.Outgoing, "Ok")], [P(PhonePieceKind.Outgoing, "Ok.")],
                     [P(PhonePieceKind.Title, "Messages.")], [P(PhonePieceKind.ListRow, "a"), P(PhonePieceKind.ListRow, "b")], [P(PhonePieceKind.Incoming, "Sure thing  ")]])
            predicates.Add(new JsonObject { ["a"] = PiecesJson(x), ["isMessagingA"] = (bool)Call(typeof(PhoneSession), "IsMessaging", null, (IReadOnlyList<PhonePiece>)x)! });
        Root["sessionPredicates"] = predicates;
    }

    // ---------------------------------------------------------------- PhoneMemory, PieceTracker, biçimler

    void BuildMemory()
    {
        var memory = new PhoneMemory();
        var ops = new JsonArray();
        void Remember(string source, string translation)
        {
            memory.Remember(source, translation);
            ops.Add(new JsonObject { ["op"] = "remember", ["source"] = source, ["translation"] = translation });
        }
        void Complete(string cut) => ops.Add(new JsonObject { ["op"] = "complete", ["cut"] = cut, ["result"] = memory.Complete(cut) });
        Remember("Where are you? Call me when you can.", "Neredesin? Fırsat bulunca beni ara.");
        Remember("Dropped that stuff off for you.", "O malı senin için bıraktım.");
        Remember("Short", "Kısa");
        Remember("Meet me at the…", "Benimle şurada…");
        Remember("Meet here. Bring a piece.", "Burada buluşalım. Silah getir.");
        Remember("Meet here. Bring a piece.", "Burada buluş. Bir silah getir.");
        Remember("You seen the news?", "");
        Remember("Kingfishers are coming", "Yalıçapkınlarıgeliyor");
        Complete("Where are you? Call me…");
        Complete("Where are you? Call me when you can...");
        Complete("Where are you? Call me when you ca…");
        Complete("Where…");
        Complete("Dropped that stuff off for…");
        Complete("Dropped…");
        Complete("Meet here. Bri…");
        Complete("You seen…");
        Complete("Kingfishers are…");
        Complete("Nothing like this…");
        var texts = new JsonArray();
        foreach (var text in (string[])["Meet me at the…", "Meet me at the...", "Meet me at the.. ", "Done.", "Wait, what , …", "a…", "Two words…", "One two three four…", "  ", "Hello, world , ..."])
        {
            texts.Add(new JsonObject
            {
                ["t"] = text, ["isCut"] = PhoneMemory.IsCut(text), ["uncut"] = PhoneMemory.Uncut(text), ["visibleHead"] = PhoneMemory.VisibleHead(text),
            });
        }
        Root["memory"] = new JsonObject { ["ops"] = ops, ["texts"] = texts };
    }

    void BuildTrackers()
    {
        var trackers = new JsonArray();
        var tracker = new PieceTracker();
        var steps = new JsonArray();
        Piece Pc(string text, double left, double top, double width = 0.2, double height = 0.03) => new(text, new CropRegion(top, top + height, left, left + width));
        void T(long now, (double X, double Y) anchor, params Piece[] read)
        {
            var result = tracker.Track(read, anchor, now);
            steps.Add(new JsonObject
            {
                ["now"] = now,
                ["anchor"] = new JsonArray(anchor.X, anchor.Y),
                ["read"] = new JsonArray([.. read.Select(p => (JsonNode)new JsonObject { ["t"] = p.Text, ["b"] = Box(p.Box) })]),
                ["result"] = new JsonArray([.. result.Select(p => (JsonNode)new JsonObject { ["t"] = p.Text, ["b"] = Box(p.Box) })]),
            });
        }
        T(0, (0.4, 0.1), Pc("Hey, where are you?", 0.42, 0.2), Pc("On my way.", 0.5, 0.3), Pc("Got it.", 0.5, 0.5));
        T(100, (0.41, 0.12), Pc("Hey, whcre are you?", 0.43, 0.22), Pc("On my way.", 0.51, 0.32));
        T(300, (0.41, 0.12), Pc("Hey, where are you?", 0.43, 0.22), Pc("Got it!", 0.51, 0.52), Pc("New one here", 0.43, 0.6));
        T(800, (0.42, 0.12), Pc("Hey, where are you?", 0.44, 0.22));
        T(900, (0.42, 0.12), Pc("Hey, where are you?", 0.44, 0.22), Pc("Hey, where are you?", 0.44, 0.4), Pc("??", 0.44, 0.5), Pc("!!", 0.44, 0.55));
        T(1250, (0.42, 0.12), Pc("Something else", 0.44, 0.28));
        T(3500, (0.3, 0.1));
        T(3600, (0.3, 0.1), Pc("Hey, where are you?", 0.32, 0.2));
        trackers.Add(new JsonObject { ["keepMs"] = 600, ["steps"] = steps });

        tracker = new PieceTracker(200);
        steps = [];
        T(0, (0, 0), Pc("Alpha beta", 0.1, 0.1), Pc("Gamma delta", 0.1, 0.2));
        T(150, (0.01, 0), Pc("Alpha beta", 0.11, 0.1));
        T(250, (0.02, 0));
        T(900, (0.02, 0));
        trackers.Add(new JsonObject { ["keepMs"] = 200, ["steps"] = steps });
        Root["trackers"] = trackers;

        var same = new JsonArray();
        foreach (var (x, y) in ((string, string)[])[("Hey there", "hey there!"), ("", "..."), ("abc", ""), ("Kingfishers", "Kingfisher5"), ("short", "longer text"), ("ab", "ba")])
            same.Add(new JsonObject { ["a"] = x, ["b"] = y, ["value"] = (bool)Call(typeof(PieceTracker), "SameText", null, x, y)! });
        Root["sameText"] = same;
    }

    void BuildFormats()
    {
        var formats = new JsonArray();
        foreach (var v in (double[])[0, 0.5, 1.5, 2.5, 0.125, 0.145, 0.0005, 0.0015, 12.345, 99.995, 99.5, 0.004999, 1e-9, 41.66666666666667, 0.375, 1234.5678])
        {
            formats.Add(new JsonObject
            {
                ["v"] = v,
                ["f0"] = v.ToString("0", CultureInfo.InvariantCulture),
                ["f2"] = v.ToString("0.00", CultureInfo.InvariantCulture),
                ["f3"] = v.ToString("0.000", CultureInfo.InvariantCulture),
                ["round4"] = Math.Round(v, 4),
            });
        }
        Root["formats"] = formats;
    }

    public void Build()
    {
        BuildFrames();
        BuildScreens();
        BuildReaders();
        BuildSplits();
        BuildSessions();
        BuildMemory();
        BuildTrackers();
        BuildFormats();
    }
}
