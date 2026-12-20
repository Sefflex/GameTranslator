// SPDX-License-Identifier: AGPL-3.0-only

// Swift çekirdeğinin (core/) GTA 6 olaylarını ve oyun profili kurallarını Windows'takiyle karşılaştırmak için deneme
// vektörleri üretir: SubtitleServer'ın TV'ye yazdığı SSE çerçeveleri gerçek bir bağlantıdan okunur, ButtonHints,
// SceneText, Gta6Text, GameProfiles, Reading ve SubtitleStabilizer.Known doğrudan çağrılır.
//
// Kültür tr-TR'ye sabitlenir (Windows uygulaması çoğunlukla Türkçe sistemde çalışır): çıktı sistemin diline bağlı
// olmamalı (speakers sırası Ordinal, Gta6Text'in desenleri CultureInvariant; "MISSED CALL" Türkçe sistemde de tanınır).
//
// Kullanım (Mac'te): dotnet run -p:EnableWindowsTargeting=true -- <çıktı klasörü>
// Çıktı: event-vectors.json ve profile-vectors.json (core/Tests/GameTranslatorCoreTests/Fixtures altına konur).

using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameTranslator.Core;
using GameTranslator.Core.Profiles;

// Windows uygulaması Türkçe sistemde çalışır: SortedDictionary'nin ad sırası (speakers olayı) kültüre bağlıdır.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");

var output = args.Length > 0 ? args[0] : ".";
var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

File.WriteAllText(Path.Combine(output, "event-vectors.json"), Events.Build().ToJsonString(json) + "\n");
File.WriteAllText(Path.Combine(output, "profile-vectors.json"), Rules.Build().ToJsonString(json) + "\n");
Console.WriteLine("yazıldı: " + Path.GetFullPath(output));

static class Json
{
    public static JsonArray Box(TextBox b) => [b.Left, b.Top, b.Right, b.Bottom];
    public static JsonNode? Box(TextBox? b) => b is { } box ? Box(box) : null;
    public static TextBox Box(double[] v) => new(v[0], v[1], v[2], v[3]);

    public static JsonArray Reading(Reading reading) =>
        [.. reading.Lines.Select(line => (JsonNode)new JsonObject { ["text"] = line.Text, ["box"] = Box(line.Box) })];

    public static Reading Lines(params (string Text, double[]? Box)[] lines) =>
        new(lines.Select(l => new TextLine(l.Text, l.Box is null ? null : Box(l.Box))));

    public static JsonArray Strings(IEnumerable<string> values) => [.. values.Select(v => (JsonNode)v)];
}

/// <summary>SubtitleServer'ın yayınladığı çerçeveler: her vektör için yeni sunucu ve tek TV bağlantısı.</summary>
static class Events
{
    /// <summary>Sunucuyu başlatır, /events'e bağlanır, <paramref name="act"/>'tan sonra gelen <paramref name="count"/> çerçeveyi döner.</summary>
    public static List<string> Capture(Action<SubtitleServer> act, int count = 1)
    {
        using var server = new SubtitleServer(0, TimeSpan.FromHours(1));
        var port = server.StartAsync().Result;
        using var tcp = new TcpClient();
        tcp.Connect("127.0.0.1", port);
        var stream = tcp.GetStream();
        stream.ReadTimeout = 5000;
        stream.Write(Encoding.ASCII.GetBytes("GET /events?app=1.0.40 HTTP/1.1\r\nHost: localhost\r\n\r\n"));
        var buffer = new List<byte>();
        ReadUntil(stream, buffer, text => text.EndsWith("retry: 2000\n\n: ping\n\n", StringComparison.Ordinal));
        buffer.Clear();
        act(server);
        var frames = new List<string>();
        while (frames.Count < count)
        {
            ReadUntil(stream, buffer, text => text.Contains("\n\n", StringComparison.Ordinal));
            var text = Encoding.UTF8.GetString([.. buffer]);
            var end = text.IndexOf("\n\n", StringComparison.Ordinal) + 2;
            frames.Add(text[..end]);
            buffer.Clear();
            buffer.AddRange(Encoding.UTF8.GetBytes(text[end..]));
        }
        server.Stop();
        return frames;
    }

    private static void ReadUntil(NetworkStream stream, List<byte> buffer, Func<string, bool> done)
    {
        var chunk = new byte[65536];
        while (!done(Encoding.UTF8.GetString([.. buffer])))
        {
            var read = stream.Read(chunk);
            if (read <= 0) throw new IOException("bağlantı kapandı");
            buffer.AddRange(chunk.AsSpan(0, read).ToArray());
        }
    }

    private static readonly MethodInfo RoundMethod =
        typeof(SubtitleServer).GetMethod("Round", BindingFlags.NonPublic | BindingFlags.Static)!;

    public static JsonObject Build()
    {
        var root = new JsonObject();

        // Sayılar: SubtitleServer.Round (kutular), System.Text.Json'un double yazışı ve Math.Round(x, 4).
        var ratios = new JsonArray();
        foreach (var v in new[] { 0.8, 0.875, 0.87499, 1.4, -1, 0.00005, 0.00015, 0.00025, 0.12345, 0.12355, 0.33335, 0.0123, 0.1 + 0.2, 0.99995, 0.99994, 1.0, 0.0, 0.28 + 0.44, 0.123449999999 })
            ratios.Add(new JsonObject { ["value"] = v.ToString("R", CultureInfo.InvariantCulture), ["text"] = JsonSerializer.Serialize(RoundMethod.Invoke(null, [v])) });
        root["ratios"] = ratios;
        var numbers = new JsonArray();
        foreach (var v in new[] { 1.0, 0.0001, 0.00001, 0.000012345, 1e14, 1e15, 1e16, 1e17, 123456789012345680.0, -0.0, 0.1 + 0.2, 0.925, 1.5, -2.25, 12345.678, 0.0267, 0.0244, 5e-324, 1.7976931348623157E+308, 0.012, 100, 2.5e-5 })
            numbers.Add(new JsonObject { ["value"] = v.ToString("R", CultureInfo.InvariantCulture), ["text"] = JsonSerializer.Serialize(v) });
        root["numbers"] = numbers;
        var rounds = new JsonArray();
        foreach (var v in new[] { 0.12345, 0.03125, 0.00005, 0.00015, 1.23456789, -0.33335, 0.0444449, 2.00005, 0.1 + 0.2 })
            rounds.Add(new JsonObject { ["value"] = v.ToString("R", CultureInfo.InvariantCulture), ["text"] = JsonSerializer.Serialize(Math.Round(v, 4)) });
        root["round4"] = rounds;
        // Metin kaçışları (UnsafeRelaxedJsonEscaping): Türkçe ve Arapça harfler olduğu gibi, denetim karakterleri, görünmez
        // boşluklar ve BMP dışı karakterler (emoji) \u ile.
        var strings = new JsonArray();
        foreach (var v in new[]
        {
            "Merhaba \"dünya\"\n\t\\ İıŞşĞğÜüÖöÇç", "مرحبا", "a\u0001b\u001fc\u007fd\u0085e\u009f", "emoji 😀👍🏽", "nbsp\u00a0x\u2028y\u2029z",
            "zw\u200bj\u200dk\ufeffl\u00adm", "<>&'`+=", "\u2009thin\u3000ideo", "€£¥©®™…–—“”‘’«»", "\ue000private", "\u0378undefined", "ﬁ ß ẞ",
            "\u0300combining e\u0301", "\ufffd\ufffe\uffff", "日本語 한국어 中文", "\u061c\u200e\u200f\u202a\u2066",
        })
            strings.Add(new JsonObject { ["value"] = v, ["text"] = JsonSerializer.Serialize(v, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) });
        root["strings"] = strings;

        // chat
        var chats = new JsonArray();
        void Chat(string? sender, string text, double[]? box, string? bg, string? fg, double? line = null, string? avatar = null, string? badge = null)
        {
            var frame = Capture(s => s.SendChat(sender, text, box is null ? null : Json.Box(box), bg, fg, line, avatar, badge))[0];
            chats.Add(new JsonObject
            {
                ["sender"] = sender, ["text"] = text, ["box"] = box is null ? null : new JsonArray([.. box.Select(v => (JsonNode)v)]),
                ["bg"] = bg, ["fg"] = fg, ["line"] = line, ["avatar"] = avatar, ["badge"] = badge, ["frame"] = frame,
            });
        }
        Chat("Lucia", "Neredesin? \"Hemen\" gel.\nBekliyorum…", [0.7, 0.8, 0.99, 0.95], "#1c1c26", "#ffffff", 0.0312, "/chat/1.png?v=1", "/chat/2.png?v=2");
        Chat(null, "", null, null, null);
        Chat(null, "Paket geldi", [0.70004999, 0.00005, 1.2, -0.1], "#2a2a33", null, 0.12345);
        Chat("Cal & Jason", "Tamam", [0.123449999999, 0.5, 0.75, 0.875], null, "#eeeeee", 0.03125, null, "/chat/3.png?v=3");
        Chat("Boss", "مرحبا بك", [0.1, 0.2, 0.3, 0.4], "#000000", "#ffffff", 0.0444449);
        root["chat"] = chats;

        // hints
        var hints = new JsonArray();
        void Hints(params ButtonHint[] items)
        {
            var frame = Capture(s => s.SendHints(items))[0];
            hints.Add(new JsonObject
            {
                ["items"] = new JsonArray([.. items.Select(h => (JsonNode)new JsonObject { ["text"] = h.Text, ["box"] = Json.Box(h.Box), ["above"] = h.Above })]),
                ["frame"] = frame,
            });
        }
        Hints(new ButtonHint("HEDEF BELİRLE", new TextBox(0.8, 0.9, 0.95, 0.93)), new ButtonHint("GERİ", new TextBox(0.85, 0.94, 0.95, 0.97), Above: true));
        Hints();
        Hints(new ButtonHint("ŞİMDİ ÖDE", new TextBox(0.70005, 0.12345, 1.01, 0.99995)));
        root["hints"] = hints;

        // speakers
        var speakers = new JsonArray();
        void Speakers(params (string Name, string Color)[] colors)
        {
            var map = colors.ToDictionary(c => c.Name, c => c.Color);
            var frame = Capture(s => s.SendSpeakerColors(map))[0];
            var input = new JsonObject();
            foreach (var (name, color) in colors) input[name] = color;
            speakers.Add(new JsonObject { ["colors"] = input, ["frame"] = frame });
        }
        Speakers(("Lucia", "rgb(255, 120, 200)"), ("Jason", "rgb(100, 200, 255)"));
        Speakers();
        Speakers(("boss", "rgb(1, 2, 3)"), ("Brian", "rgb(4, 5, 6)"), ("Cal", "rgb(7, 8, 9)"), ("Zed", "rgb(9, 9, 9)"), ("Oscar", "rgb(1, 1, 1)"),
            ("Ömer", "rgb(2, 2, 2)"), ("Ivan", "rgb(3, 3, 3)"), ("İbrahim", "rgb(4, 4, 4)"), ("ırmak", "rgb(5, 5, 5)"), ("Jason Duval", "rgb(6, 6, 6)"),
            ("jason", "rgb(7, 7, 7)"), ("Çetin", "rgb(8, 8, 8)"), ("Cem", "rgb(9, 9, 9)"), ("Şule", "rgb(1, 9, 9)"), ("Sam", "rgb(2, 9, 9)"),
            ("Dr. Hale", "rgb(3, 9, 9)"), ("DJ", "rgb(4, 9, 9)"), ("Lucia", "rgb(5, 9, 9)"));
        Speakers(("lucia", "rgb(1, 2, 3)"), ("Lucia", "rgb(4, 5, 6)"), ("LUCIA", "rgb(7, 8, 9)"), ("Mike", "rgb(1, 1, 1)"), ("mike", "rgb(2, 2, 2)"));
        root["speakers"] = speakers;

        // profile
        var profiles = new JsonArray();
        void Profile(string? id, params (string Id, string Kind, double[] Box)[] areas)
        {
            var frame = Capture(s => s.SendProfile(id, [.. areas.Select(a => (a.Id, a.Kind, Json.Box(a.Box)))]))[0];
            profiles.Add(new JsonObject
            {
                ["id"] = id,
                ["areas"] = new JsonArray([.. areas.Select(a => (JsonNode)new JsonObject
                {
                    ["id"] = a.Id, ["kind"] = a.Kind, ["box"] = new JsonArray([.. a.Box.Select(v => (JsonNode)v.ToString("R", CultureInfo.InvariantCulture))]),
                })]),
                ["frame"] = frame,
            });
        }
        var gta6 = GameProfiles.Find("gta6")!;
        Profile(gta6.Id, [.. gta6.Areas.Select(a => (a.Id, a.Kind, new[] { a.Region.Left, a.Region.Top, a.Region.Right, a.Region.Bottom }))]);
        Profile(null);
        Profile("gta6", ("extra1", "", new[] { 0.1 + 0.2, 0.00001, 1.0, 0.5 }), ("help", "help", new[] { 0.01, 0.22, 0.27, 0.53 }));
        root["profile"] = profiles;

        // menu
        var menus = new JsonArray();
        void Menu(JsonObject input, SortedDictionary<string, object> payload)
        {
            var frame = Capture(s => s.SendMenu(payload))[0];
            menus.Add(new JsonObject { ["menu"] = input, ["frame"] = frame });
        }
        foreach (var (input, payload) in MenuSamples()) Menu(input, payload);
        root["menu"] = menus;
        root["menuClear"] = Capture(s => s.ClearMenu())[0];

        // style: arabicFontUrl (gömülü Noto Naskh Arabic) ve fontUrl (gömülü Quicksand)
        var styles = new JsonArray();
        void Style(SubtitleStyle style)
        {
            var frame = Capture(s => s.SendStyle(style))[0];
            styles.Add(new JsonObject
            {
                ["fontSize"] = style.FontSize, ["placement"] = style.Placement.ToString().ToLowerInvariant(),
                ["textColor"] = style.TextColor.ToString().ToLowerInvariant(), ["speakerColor"] = style.SpeakerColor, ["font"] = style.Font,
                ["frame"] = frame,
            });
        }
        Style(new SubtitleStyle());
        Style(new SubtitleStyle(FontSize: 58, Placement: SubtitlePlacement.Above, TextColor: SubtitleTextColor.Yellow, SpeakerColor: true, Font: "quicksand"));
        root["style"] = styles;

        // Tekrar gönderilmeyenler: aynı ipuçları / renkler / profil ikinci kez gelmez (araya farklısı girince yeniden gelir).
        var repeats = Capture(s =>
        {
            ButtonHint[] a = [new("GERİ", new TextBox(0.8, 0.9, 0.9, 0.95))];
            s.SendHints(a);
            s.SendHints(a);
            s.SendProfile("gta6", []);
            s.SendProfile("gta6", []);
            s.SendSpeakerColors(new Dictionary<string, string> { ["Lucia"] = "rgb(1, 2, 3)" });
            s.SendSpeakerColors(new Dictionary<string, string> { ["Lucia"] = "rgb(1, 2, 3)" });
            s.SendHints([]);
            s.SendHints(a);
        }, count: 5);
        root["repeats"] = Json.Strings(repeats);
        return root;
    }

    /// <summary>GtaMenuWatcher'ın yükleriyle aynı biçimde kurulan menüler (ana liste, sekmeler ve kartlar).</summary>
    private static IEnumerable<(JsonObject Input, SortedDictionary<string, object> Payload)> MenuSamples()
    {
        static double R(double v) => Math.Round(v, 4);
        // Ana liste
        var listItems = new List<object>
        {
            new SortedDictionary<string, object>
            {
                ["rect"] = new[] { R(120.0 / 1920), R(300.0 / 1080), R(400.0 / 1920), R(36.0 / 1080) }, ["bg"] = "#d8d8e0", ["fg"] = "#1c1c26",
                ["text"] = "HARİTA", ["sel"] = true, ["cap"] = R(36.0 / 1080),
            },
            new SortedDictionary<string, object>
            {
                ["rect"] = new[] { R(120.0 / 1920), R(340.0 / 1080), R(400.0 / 1920), R(36.0 / 1080) }, ["bg"] = "#1a1d2b", ["fg"] = "#ffffff",
                ["text"] = "AYARLAR", ["sel"] = false, ["cap"] = R(36.0 / 1080),
            },
        };
        var list = new SortedDictionary<string, object>
        {
            ["kind"] = "menu", ["tabs"] = new List<object>(), ["cards"] = new List<object>(), ["list"] = listItems, ["full"] = false,
        };
        yield return (new JsonObject
        {
            ["tabs"] = new JsonArray(), ["cards"] = new JsonArray(), ["full"] = false,
            ["list"] = new JsonArray([.. listItems.Cast<SortedDictionary<string, object>>().Select(Item)]),
        }, list);

        // Sekmeler ve kartlar
        var tabs = new List<object>
        {
            new SortedDictionary<string, object>
            {
                ["rect"] = new[] { 0.1, 0.05, 0.08, 0.03 }, ["bg"] = "#ffffff", ["fg"] = "#000000", ["text"] = "HARİTA", ["sel"] = true, ["cap"] = 0.0185,
            },
            new SortedDictionary<string, object>
            {
                ["rect"] = new[] { 0.2, 0.05, 0.1, 0.03 }, ["bg"] = "#202020", ["fg"] = "#ffffff", ["text"] = "İSTATİSTİKLER", ["sel"] = false, ["cap"] = 0.0185,
            },
        };
        var rows = new List<object>
        {
            new SortedDictionary<string, object> { ["text"] = "GÖREV", ["caps"] = true },
            new SortedDictionary<string, object> { ["text"] = "Lucia'yı bul", ["icon"] = "/menu/abc.png", ["iconH"] = R(22.0 / 1080) },
            new SortedDictionary<string, object> { ["text"] = "Ödül", ["value"] = "$1.500", ["valueFg"] = "#d7a000" },
            new SortedDictionary<string, object> { ["text"] = "Zorluk", ["valuePic"] = "/menu/def.png", ["valueH"] = 0.02 },
            new SortedDictionary<string, object> { ["text"] = "" },
        };
        var card = new SortedDictionary<string, object>
        {
            ["rect"] = new[] { 0.6, 0.3, 0.25, 0.4 }, ["rows"] = rows, ["title"] = "ESKİ DOSTLAR", ["titleH"] = 0.0267,
            ["text"] = "Lucia'yı bul Ödül Zorluk", ["textH"] = 0.0244, ["bg"] = "#14161f", ["head"] = "GÖREV", ["label"] = true,
            ["border"] = "#ffcc00", ["borderH"] = R(3.0 / 1080), ["pic"] = "/menu/pic.png", ["area"] = new[] { 0.6, 0.3, 0.25, 0.55 },
            ["prompts"] = new List<object> { new SortedDictionary<string, object> { ["rect"] = new[] { 0.62, 0.66, 0.1, 0.02 }, ["text"] = "HEDEF BELİRLE" } },
        };
        var plain = new SortedDictionary<string, object>
        {
            ["rect"] = new[] { 0.1, 0.2, 0.3, 0.4 }, ["rows"] = new List<object>(), ["title"] = "", ["titleH"] = 0.0267, ["text"] = "",
            ["textH"] = 0.0244, ["bg"] = "#000000",
        };
        var full = new SortedDictionary<string, object>
        {
            ["kind"] = "menu", ["tabs"] = tabs, ["cards"] = new List<object> { card, plain }, ["full"] = true,
        };
        yield return (new JsonObject
        {
            ["tabs"] = new JsonArray([.. tabs.Cast<SortedDictionary<string, object>>().Select(Item)]),
            ["cards"] = new JsonArray(Card(card), Card(plain)),
            ["full"] = true,
        }, full);
    }

    private static JsonNode Item(SortedDictionary<string, object> item) => new JsonObject
    {
        ["rect"] = Numbers((double[])item["rect"]), ["bg"] = (string)item["bg"], ["fg"] = (string)item["fg"], ["text"] = (string)item["text"],
        ["sel"] = (bool)item["sel"], ["cap"] = Number((double)item["cap"]),
    };

    private static JsonNode Card(SortedDictionary<string, object> card)
    {
        var json = new JsonObject();
        foreach (var (key, value) in card)
        {
            json[key] = value switch
            {
                double[] numbers => Numbers(numbers),
                double number => Number(number),
                string text => text,
                bool flag => flag,
                List<object> items => new JsonArray([.. items.Cast<SortedDictionary<string, object>>().Select(item =>
                {
                    var row = new JsonObject();
                    foreach (var (k, v) in item)
                        row[k] = v switch { double[] n => Numbers(n), double n => Number(n), string t => t, bool b => b, _ => throw new InvalidOperationException() };
                    return (JsonNode)row;
                })]),
                _ => throw new InvalidOperationException(key),
            };
        }
        return json;
    }

    /// <summary>Sayılar metin olarak (Swift tarafı Double(String) ile birebir aynı değeri okusun).</summary>
    private static JsonNode Number(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static JsonArray Numbers(double[] values) => [.. values.Select(Number)];
}

/// <summary>Kural vektörleri: profil, tuş ipuçları, sahne yazısı, GTA 6 yazıları, konuşmacı satırı, paket satırı, konuşmacı rengi.</summary>
static class Rules
{
    public static JsonObject Build()
    {
        var root = new JsonObject();

        // Profiller: gömülü profillerin bütün alanları.
        root["profiles"] = new JsonArray([.. GameProfiles.Builtin.Select(p => (JsonNode)new JsonObject
        {
            ["id"] = p.Id, ["name"] = p.Name,
            ["detect"] = new JsonObject
            {
                ["names"] = Json.Strings(p.Detect.Names), ["windowTitles"] = Json.Strings(p.Detect.WindowTitles),
                ["packs"] = p.Detect.Packs is null ? null : Json.Strings(p.Detect.Packs),
            },
            ["areas"] = new JsonArray([.. p.Areas.Select(a => (JsonNode)new JsonObject { ["id"] = a.Id, ["kind"] = a.Kind, ["region"] = Region(a.Region) })]),
            ["timing"] = new JsonObject { ["stableMs"] = p.Timing.StableMs, ["clearMs"] = p.Timing.ClearMs },
            ["subtitle"] = p.Subtitle is null ? null : new JsonObject { ["auto"] = p.Subtitle.Auto, ["region"] = p.Subtitle.Region is null ? null : Region(p.Subtitle.Region) },
            ["speakerRoles"] = p.SpeakerRoles is null ? null : new JsonObject(p.SpeakerRoles.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)r.Value))),
        })]);

        // Ayrıştırma: büyük / küçük harfsiz alan adları, eksik alanlar.
        var parsed = new JsonArray();
        foreach (var text in new[]
        {
            """{"ID":"x","Name":"X","Detect":{"Names":["x game"],"WindowTitles":[]},"Areas":[{"Id":"a","Kind":"help","Region":{"Top":0.1}}],"Timing":{"StableMs":5,"ClearMs":6}}""",
            """{"id":"y","name":"Y","detect":{"names":[],"windowTitles":["y"],"packs":["y-1"]},"areas":[],"timing":{"stableMs":1,"clearMs":2},"subtitle":{"auto":true},"speakerRoles":{"Cop":"Polis"}}""",
        })
        {
            var p = JsonSerializer.Deserialize<GameProfile>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            parsed.Add(new JsonObject
            {
                ["json"] = text, ["id"] = p.Id, ["name"] = p.Name, ["names"] = Json.Strings(p.Detect.Names), ["windowTitles"] = Json.Strings(p.Detect.WindowTitles),
                ["packs"] = p.Detect.Packs is null ? null : Json.Strings(p.Detect.Packs),
                ["areas"] = new JsonArray([.. p.Areas.Select(a => (JsonNode)new JsonObject { ["id"] = a.Id, ["kind"] = a.Kind, ["region"] = Region(a.Region) })]),
                ["stableMs"] = p.Timing.StableMs, ["clearMs"] = p.Timing.ClearMs,
                ["subtitle"] = p.Subtitle is null ? null : new JsonObject { ["auto"] = p.Subtitle.Auto, ["region"] = p.Subtitle.Region is null ? null : Region(p.Subtitle.Region) },
                ["speakerRoles"] = p.SpeakerRoles is null ? null : new JsonObject(p.SpeakerRoles.Select(r => KeyValuePair.Create(r.Key, (JsonNode?)r.Value))),
            });
        }
        root["parse"] = parsed;

        // Algılama
        var match = new JsonArray();
        foreach (var (name, title) in new (string?, string?)[]
        {
            ("Grand Theft Auto VI", null), (null, "GTA VI - PS5 Remote Play"), ("gta vice city", null), (null, "GTA 6"), ("GTA 60", null),
            ("Grand Theft Auto V", "gta v"), (null, null), ("Play GTA-6 now", null), ("İGTA 6", null), ("x gta vi", "y"), ("gta6", null), ("GTA VI", null),
        })
        {
            var game = name is null ? null : new RunningGame("PPSA01234", name);
            match.Add(new JsonObject { ["name"] = name, ["title"] = title, ["id"] = GameProfiles.Match(game, title)?.Id });
        }
        root["match"] = match;
        root["matchPack"] = new JsonArray([.. new[] { "gta-6", "GTA-6", "gta-5", "" }.Select(p => (JsonNode)new JsonObject { ["pack"] = p, ["id"] = GameProfiles.MatchPack(p)?.Id })]);
        root["find"] = new JsonArray([.. new[] { "gta6", "GTA6", "Gta6", "gta 6", "" }.Select(p => (JsonNode)new JsonObject { ["key"] = p, ["id"] = GameProfiles.Find(p)?.Id })]);

        var gta6 = GameProfiles.Find("gta6")!;
        root["speakerRole"] = new JsonArray([.. new[]
        {
            "Cop", "COP", "cop", " Police Officer ", "POLICE OFFICER", "Old Woman", "OLD WOMAN", "In Spanish", "IN SPANISH", "Lucia", "SWAT", "swat",
            "Swat", "Dispatch", "DISPATCH:", "Kid", "KID", "Bystander", "BYSTANDER", "Homeless Man", "HOMELESS MAN", "Clerk", "CLERK", "I", "Inmate", "INMATE",
        }.Select(label => (JsonNode)new JsonObject { ["label"] = label, ["role"] = gta6.SpeakerRole(label) })]);

        // Tuş ipuçları
        var commands = new JsonArray();
        foreach (var text in new[]
        {
            "SET DESTINATION ✕", "SET DESTINATIONX", "BACK O", "BACKX", "PAY NOW PAY LATER", "SET DESTINATION X BACK O", "VIEW COMMENTS SEND", "SEND",
            "Send", "LEGEND R3", "ZOOM IN", "OPEN", "ADD MARKER ADD MARKER", "SET WAYPOINT", "R2 SELECT", "GET IN GET OUT", "2D VIEW", "NOTHING HERE",
            "SELECTED", "BACKS", "TAKE OFF X PUT DOWN", "PICK\tUP",
        })
        {
            commands.Add(new JsonObject
            {
                ["text"] = text, ["command"] = ButtonHints.Command(text),
                ["commands"] = new JsonArray([.. ButtonHints.Commands(text).Select(c => (JsonNode)new JsonObject { ["turkish"] = c.Turkish, ["start"] = c.Start })]),
            });
        }
        root["commands"] = commands;
        root["lookup"] = new JsonArray([.. new[] { "SEND", "send", " BACK ", "VIEW COMMENTS", "LEGEND", "SET WAYPOINT", "", "ZOOM", "zoom" }
            .Select(w => (JsonNode)new JsonObject { ["words"] = w, ["turkish"] = UiPrompts.Lookup(w) })]);

        var find = new JsonArray();
        void Find(Reading reading)
        {
            var hints = ButtonHints.Find(reading);
            find.Add(new JsonObject
            {
                ["reading"] = Json.Reading(reading),
                ["hints"] = new JsonArray([.. hints.Select(h => (JsonNode)new JsonObject { ["text"] = h.Text, ["box"] = Json.Box(h.Box), ["above"] = h.Above, ["english"] = h.English })]),
            });
        }
        Find(Json.Lines(("SET DESTINATION ✕", [0.4, 0.8, 0.9, 0.85]), ("BACK O", [0.6, 0.88, 0.9, 0.93])));
        Find(Json.Lines(("PAY NOW X PAY LATER O", [0.3, 0.7, 0.95, 0.75])));
        Find(Json.Lines(("BACK O", [0.2, 0.7, 0.6, 0.75]), ("Back O", [0.5, 0.8, 0.9, 0.85]), ("BACK", null)));
        Find(Json.Lines(("WHERE ARE YOU GOING? X", [0.4, 0.5, 0.95, 0.55]), ("1 I DON'T KNOW", [0.4, 0.6, 0.95, 0.65]), ("O BACK", [0.4, 0.7, 0.95, 0.75])));
        Find(Json.Lines(("I DON'T KNOW", [0.4, 0.6, 0.95, 0.65]), ("O BACK", [0.4, 0.7, 0.95, 0.75])));
        Find(Json.Lines(("TAKE IT EASY", [0.4, 0.6, 0.95, 0.65]), ("YOU SURE? X", [0.4, 0.5, 0.95, 0.55]), ("A B", [0.4, 0.4, 0.95, 0.45])));
        Find(Json.Lines(("VIEW COMMENTS R3 SEND X", [0.1, 0.9, 0.99, 0.95]), ("SET WAYPOINT", [0.5, 0.2, 0.9, 0.25])));
        Find(Json.Lines(("PICK UP İ", [0.5, 0.3, 0.9, 0.35]), ("DRINK", [0.5, 0.3, 0.9, 0.35]), ("EXIT ✕", [0.5, 0.29, 0.9, 0.34])));
        Find(Json.Lines(("Mostly lowercase BACK", [0.5, 0.3, 0.9, 0.35]), ("ŞİMDİ GERİ", [0.5, 0.4, 0.9, 0.45])));
        Find(Reading.Empty);
        root["hintsFind"] = find;

        var same = new JsonArray();
        ButtonHint H(string t, double l, double top) => new(t, new TextBox(l, top, l + 0.1, top + 0.03));
        foreach (var (a, b) in new (ButtonHint[], ButtonHint[])[]
        {
            ([H("GERİ", 0.8, 0.9)], [H("GERİ", 0.81, 0.91)]), ([H("GERİ", 0.8, 0.9)], [H("GERİ", 0.8, 0.92)]), ([H("GERİ", 0.8, 0.9)], [H("SEÇ", 0.8, 0.9)]),
            ([H("GERİ", 0.8, 0.9)], []), ([], []), ([H("A", 0.8, 0.9), H("B", 0.7, 0.8)], [H("A", 0.8, 0.9), H("B", 0.7199, 0.8)]),
        })
        {
            same.Add(new JsonObject
            {
                ["a"] = new JsonArray([.. a.Select(h => (JsonNode)new JsonObject { ["text"] = h.Text, ["box"] = Json.Box(h.Box) })]),
                ["b"] = new JsonArray([.. b.Select(h => (JsonNode)new JsonObject { ["text"] = h.Text, ["box"] = Json.Box(h.Box) })]),
                ["same"] = ButtonHints.Same(a, b),
            });
        }
        root["hintsSame"] = same;

        // Sahne yazısı
        var scene = new JsonArray();
        foreach (var (text, x) in new (string, double?)[]
        {
            ("PAWN SHOP", 0.8), ("PAWN SHOP", 0.5), ("ABC 123", 0.5), ("12-XYZ", null), ("Lucia: We go now", 0.9), ("Where are you going tonight", 0.9),
            ("WHERE ARE YOU GOING TONIGHT", 0.9), ("Open", 0.2), ("Open.", 0.2), ("Vice City Motors", 0.3), ("ABCD 1234X", 0.5), ("abc 123", 0.9),
            ("Hey", null), ("GO!", 0.5), ("  KEY WEST  ", 0.62), ("KEY WEST", 0.38), ("Jason & Lucia: hi", 0.1), ("ÇARŞI", 0.9), ("DJ:", 0.1),
        })
            scene.Add(new JsonObject { ["text"] = text, ["x"] = x, ["score"] = SceneText.Score(text, x), ["scene"] = SceneText.IsScene(text, x) });
        root["sceneScore"] = scene;
        var sceneWithout = new JsonArray();
        foreach (var (reading, area) in new (Reading, double[])[]
        {
            (Json.Lines(("PAWN SHOP", [0.0, 0.0, 0.2, 0.2]), ("Lucia: Let's go, we're late.", [0.2, 0.5, 0.8, 0.6])), [0.19, 0.75, 0.83, 0.94]),
            (Json.Lines(("Okay then.", [0.4, 0.5, 0.6, 0.6])), [0.19, 0.75, 0.83, 0.94]),
            (Json.Lines(("ABC 123", null), ("I said no", null)), [0.0, 0.0, 1.0, 1.0]),
        })
            sceneWithout.Add(new JsonObject { ["reading"] = Json.Reading(reading), ["area"] = new JsonArray([.. area.Select(v => (JsonNode)v)]), ["result"] = Json.Reading(SceneText.Without(reading, Json.Box(area))) });
        root["sceneWithout"] = sceneWithout;

        // GTA 6 yazıları
        root["directions"] = new JsonArray([.. new[]
        {
            "Turn left", "In 500 ft keep right", "Make a U-turn", "make a uturn then turn right", "In 0.3 mi turn left then keep right", "Turn left at the bank",
            "Keep right, then exit left", "In 200 m", "200m", "Exit right onto the highway", "Bear left", "I turn left all the time", "In 2 km, U-turn", "Turn leftover",
            "TURN LEFT THEN KEEP RIGHT", "TURN LEFT IN 200 FT", "Turn left İn 200 ft", "KEEP RIGHT", "IN 500 FT TURN LEFT",
        }.Select(t => (JsonNode)new JsonObject { ["text"] = t, ["result"] = Gta6Text.IsDirections(t) })]);
        root["cardNoise"] = new JsonArray([.. new[] { "12:45", "MESSAGES", "Lucia", "☆", "", "ÇOK İYİ", "on my way", "LOL ok" }
            .Select(t => (JsonNode)new JsonObject { ["text"] = t, ["result"] = Gta6Text.IsMessageCardNoise(t) })]);
        root["leadingIcon"] = new JsonArray([.. new[] { "e Jason", "@ Lucia", "$ 500", "e jason", "ee Jason", "@@ Lucia", "Jason", "a Ölü", "@1 Cal", "- Boss Man", "é Jason" }
            .Select(t => (JsonNode)new JsonObject { ["text"] = t, ["result"] = Gta6Text.WithoutLeadingIcon(t) })]);
        root["callCard"] = new JsonArray([.. new[]
        {
            Json.Lines(("Lucia", null), ("0:42", null)), Json.Lines(("Calling...", null)), Json.Lines(("Call ended", null)), Json.Lines(("Lucia 10:42", null)),
            Json.Lines(("A very long name with many letters 0:42", null)), Json.Lines(("1", null), ("2", null), ("3", null)), Reading.Empty,
            Json.Lines(("Meet me at 100:42", null)), Json.Lines(("MISSED CALL", null)), Json.Lines(("INCOMING CALL", null)),
            Json.Lines(("incoming call", null)), Json.Lines(("Incoming Call", null)), Json.Lines(("CALLİNG", null)), Json.Lines(("Call Ended", null)),
        }.Select(r => (JsonNode)new JsonObject { ["reading"] = Json.Reading(r), ["result"] = Gta6Text.IsCallCard(r) })]);
        root["senderName"] = new JsonArray([.. new[]
        {
            "Lucia", "Jason & Lucia", "LUCIA", "Lucia.", "Cal Hampton Jr", "Big Mike From Vice City", "L", "Ö", "Ömer", "Boss $", "Mom", "mom", "Dr Hale",
            "A Really Long Sender Name Here", "  Lucia  ", "Ab",
        }.Select(t => (JsonNode)new JsonObject { ["text"] = t, ["result"] = Gta6Text.IsSenderName(t) })]);
        var tips = new JsonArray();
        foreach (var reading in new[]
        {
            Json.Lines(("HELP", [0.1, 0.05, 0.3, 0.1]), ("Press the button to open", [0.1, 0.2, 0.9, 0.26]), ("the map and set a waypoint.", [0.1, 0.27, 0.9, 0.33])),
            Json.Lines(("Tip", [0.1, 0.05, 0.3, 0.1]), ("Hold", [0.1, 0.2, 0.3, 0.26]), ("to sprint faster now", [0.32, 0.205, 0.9, 0.265])),
            Json.Lines(("You can call", null), ("Lucia anytime from the phone", null)),
            Json.Lines(("ok", null), ("go", null)),
            Json.Lines(("Header words here", [0.1, 0.0, 0.9, 0.06]), ("Body line one has words", [0.1, 0.5, 0.9, 0.56]), ("and more words to read", [0.1, 0.57, 0.9, 0.63])),
            Json.Lines(("Short", [0.1, 0.1, 0.9, 0.16]), ("Tiny", [0.1, 0.5, 0.9, 0.56])),
            Json.Lines(("One two three four", [0.1, 0.1, 0.9, 0.16])),
        })
            tips.Add(new JsonObject { ["reading"] = Json.Reading(reading), ["result"] = Json.Reading(Gta6Text.TipBlock(reading)) });
        root["tipBlock"] = tips;

        // Konuşmacı satırı ve başlıklar
        var speakerLines = new JsonArray();
        foreach (var reading in new[]
        {
            Json.Lines(("MARKOS", [0.4, 0.8, 0.6, 0.84]), ("We have no option but to try!", [0.2, 0.85, 0.8, 0.9])),
            Json.Lines(("Sojiro", [0.1, 0.8, 0.2, 0.84]), ("I'll be back.", [0.1, 0.85, 0.8, 0.9])),
            Json.Lines(("Sojiro", [0.1, 0.8, 0.2, 0.84]), ("will be taking care of me.", [0.1, 0.85, 0.8, 0.9])),
            Json.Lines(("Yeah", [0.45, 0.8, 0.55, 0.84]), ("I know.", [0.45, 0.85, 0.55, 0.9])),
            Json.Lines(("Barret.", [0.1, 0.8, 0.2, 0.84]), ("Get going.", [0.1, 0.85, 0.8, 0.9])),
            Json.Lines(("YOUNG ALEXIOS", null), ("Mother!", null)),
            Json.Lines(("MARKOS", null), ("GEAR VISUAL", null)),
            Json.Lines(("Tifa's Dad", [0.1, 0.8, 0.2, 0.84]), ("...Tifa?", [0.1, 0.85, 0.8, 0.9])),
            Json.Lines(("LUCIA.", null), ("Go now", null), ("third line", null)),
            Json.Lines(("Only one line", null)),
        })
            speakerLines.Add(new JsonObject { ["reading"] = Json.Reading(reading), ["result"] = Json.Reading(reading.WithSpeakerLine()) });
        root["speakerLine"] = speakerLines;
        var headings = new JsonArray();
        foreach (var reading in new[]
        {
            Json.Lines(("Engraving Challenges", null)), Json.Lines(("SORT BY: CATEGORY", null)), Json.Lines(("LEVEL 2", null)), Json.Lines(("19m", null)),
            Json.Lines(("Thank you", null)), Json.Lines(("Hold the gate", null)), Json.Lines(("Gear Visual Customization", null), ("ACHAIA", null)),
            Json.Lines(("Gear Visual Customization", null), ("I need this.", null)), Json.Lines(("The Lord of the Rings", null)), Json.Lines(("Wait, Lucia", null)),
            Json.Lines(("One Two Three Four Five Six", null)), Json.Lines(("x3", null)), Json.Lines(("Hello--", null)), Json.Lines(("...", null)),
            Json.Lines(("Çarşı Pazar", null)), Reading.Empty,
        })
            headings.Add(new JsonObject { ["reading"] = Json.Reading(reading), ["result"] = Json.Reading(reading.WithoutHeadings()) });
        root["headings"] = headings;

        // Paketteki satır ilk karede gider (KnownLine): yeni dengeleyicinin ilk karedeki kararı.
        var known = new JsonArray();
        foreach (var (text, pack) in new (string, string[])[]
        {
            ("We need to talk about Jason", ["We need to talk about Jason"]), ("We need to talk about Jason", []),
            ("Short line", ["Short line"]), ("We need to talk.", []), ("  Exactly twelv  ", ["  Exactly twelv  "]), ("Exactly 12 c", ["Exactly 12 c"]),
            ("Lucia: Where is the money", ["Lucia: Where is the money"]), ("Different line here", ["Something else"]),
        })
        {
            var stabilizer = new SubtitleStabilizer(clock: () => 0) { Known = line => pack.Contains(line) };
            var action = stabilizer.Feed(text);
            known.Add(new JsonObject { ["text"] = text, ["pack"] = Json.Strings(pack), ["action"] = action.Kind.ToString().ToLowerInvariant(), ["sent"] = action.Text });
        }
        root["knownLine"] = known;

        // Konuşmacı rengi: yapay kareler (zemin, dikdörtgenler) üstünde ölçüm.
        var colors = new JsonArray();
        foreach (var (frame, line, text) in ColorSamples())
        {
            colors.Add(new JsonObject
            {
                ["frame"] = frame, ["line"] = Json.Box(Json.Box(line)), ["text"] = text,
                ["color"] = SpeakerColor.Measure(Draw(frame), Json.Box(line), text),
            });
        }
        root["speakerColor"] = colors;
        root["speakerColorSimilar"] = new JsonArray([.. new[]
        {
            ("rgb(255, 120, 200)", "rgb(230, 150, 180)"), ("rgb(255, 120, 200)", "rgb(200, 120, 200)"), ("rgb(0, 0, 0)", "rgb(40, 40, 40)"), ("rgb(0, 0, 0)", "rgb(41, 0, 0)"),
            ("rgb(1,2,3)", "rgb( 1 , 2 , 3 )"), ("rgb(1, 2)", "rgb(1, 2)"),
        }.Select(p => (JsonNode)new JsonObject { ["a"] = p.Item1, ["b"] = p.Item2, ["similar"] = SpeakerColor.Similar(p.Item1, p.Item2) })]);
        return root;
    }

    private static JsonObject Region(CropRegion r) => new() { ["top"] = r.Top, ["bottom"] = r.Bottom, ["left"] = r.Left, ["right"] = r.Right };

    /// <summary>Kare tarifi: genişlik, yükseklik, zemin rengi ve sırayla boyanan dikdörtgenler [x, y, w, h, r, g, b].</summary>
    private static IEnumerable<(JsonObject Frame, double[] Line, string Text)> ColorSamples()
    {
        JsonObject Frame(int w, int h, int[] bg, params int[][] rects) => new()
        {
            ["width"] = w, ["height"] = h, ["background"] = new JsonArray([.. bg.Select(v => (JsonNode)v)]),
            ["rects"] = new JsonArray([.. rects.Select(r => (JsonNode)new JsonArray([.. r.Select(v => (JsonNode)v)]))]),
        };
        int[][] Bars(int x0, int x1, int y0, int y1, int r, int g, int b, int every = 6, int width = 3)
        {
            var bars = new List<int[]>();
            for (var x = x0; x < x1; x += every) bars.Add([x, y0, width, y1 - y0, r, g, b]);
            return [.. bars];
        }
        // Pembe ad, beyaz söz: ad kısmı pembe çubuklardan ölçülür.
        yield return (Frame(200, 60, [0, 0, 0], [.. Bars(20, 80, 20, 40, 255, 120, 200), .. Bars(80, 180, 20, 40, 250, 250, 250)]), [0.1, 0.3, 0.9, 0.7], "Lucia: Where are you going?");
        // Beyaz ad: gri sayılır.
        yield return (Frame(200, 60, [0, 0, 0], Bars(20, 180, 20, 40, 240, 240, 240)), [0.1, 0.3, 0.9, 0.7], "Jason: Hey.");
        // İki nokta yok / çok başta.
        yield return (Frame(200, 60, [0, 0, 0], Bars(20, 180, 20, 40, 255, 120, 200)), [0.1, 0.3, 0.9, 0.7], "No colon here");
        yield return (Frame(200, 60, [0, 0, 0], Bars(20, 180, 20, 40, 255, 120, 200)), [0.1, 0.3, 0.9, 0.7], "A: b");
        // Koyu kenarsız düz renk: harf pikseli yok.
        yield return (Frame(200, 60, [255, 120, 200]), [0.1, 0.3, 0.9, 0.7], "Lucia: Hi there");
        // Mavi ad, kareden taşan satır.
        yield return (Frame(160, 50, [10, 10, 30], [.. Bars(0, 60, 10, 45, 80, 180, 255, every: 5, width: 2), .. Bars(60, 160, 10, 45, 255, 255, 255)]), [-0.05, 0.1, 1.1, 0.95], "Cal: Yeah yeah");
        // Çok dar alan.
        yield return (Frame(100, 20, [0, 0, 0], Bars(0, 100, 0, 20, 255, 0, 0)), [0.1, 0.1, 0.15, 0.9], "Ab: cd");
        // Seyrek harf pikseli (%3'ün altı).
        yield return (Frame(300, 60, [0, 0, 0], [30, 20, 2, 20, 255, 0, 0]), [0.1, 0.3, 0.9, 0.7], "Lucia: Hi there friend");
        // Dikey kenarlı yatay çizgiler.
        yield return (Frame(120, 80, [5, 5, 5], [10, 20, 100, 2, 30, 220, 90], [10, 26, 100, 2, 40, 210, 100], [10, 32, 100, 2, 35, 215, 95]), [0.0, 0.2, 1.0, 0.5], "Mike: ok");
    }

    public static Frame Draw(JsonObject frame)
    {
        int w = (int)frame["width"]!, h = (int)frame["height"]!;
        var bg = frame["background"]!.AsArray().Select(v => (int)v!).ToArray();
        var pixels = new byte[w * h * 4];
        void Fill(int x0, int y0, int rw, int rh, int r, int g, int b)
        {
            for (var y = Math.Max(0, y0); y < Math.Min(h, y0 + rh); y++)
                for (var x = Math.Max(0, x0); x < Math.Min(w, x0 + rw); x++)
                {
                    var i = (y * w + x) * 4;
                    pixels[i] = (byte)b;
                    pixels[i + 1] = (byte)g;
                    pixels[i + 2] = (byte)r;
                    pixels[i + 3] = 255;
                }
        }
        Fill(0, 0, w, h, bg[0], bg[1], bg[2]);
        foreach (var rect in frame["rects"]!.AsArray())
        {
            var v = rect!.AsArray().Select(n => (int)n!).ToArray();
            Fill(v[0], v[1], v[2], v[3], v[4], v[5], v[6]);
        }
        return new Frame(pixels, w, h, w * 4);
    }
}
