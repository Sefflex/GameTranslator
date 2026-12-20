// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

// GTA 6 ve oyun profili olayları (Windows'taki SubtitleServer.SendChat, SendMenu, SendHints, SendSpeakerColors,
// SendProfile ile aynı JSON). Yalnız metin üretir; ağ işi SubtitleServer'dadır.

extension SubtitleFrames {
    /// C#'taki `Math.Round(value, digits)` (double; yarımlar çifte): değer 10^digits ile çarpılır, yuvarlanır, bölünür.
    /// Menü yükünün sayıları ve `chat` olayının `line` alanı böyle yuvarlanır.
    public static func round(_ value: Double, digits: Int) -> Double {
        guard abs(value) < 1e16, digits > 0 else { return digits == 0 ? value.rounded(.toNearestOrEven) : value }
        var power = 1.0
        for _ in 0..<digits { power *= 10 }
        return (value * power).rounded(.toNearestOrEven) / power
    }

    // MARK: - chat

    /// Telefon bildirimi balonu (`chat` olayı): gönderen (`sender`; yoksa boş), çeviri, bildirimin yeri, oyundaki zemin ve
    /// yazı rengi, satır yüksekliği (dört basamağa yuvarlanır, kısılmaz), gönderenin resmi (`avatar`) ve bildirimin
    /// işareti (`badge`; görüntü adresi). Boş metin balonu kaldırır.
    public static func chat(sender: String?, text: String, box: TextBox?, background: String?, foreground: String?,
                            lineHeight: Double? = nil, avatar: String? = nil, badge: String? = nil) -> String {
        var json: [String: FrameValue] = ["text": .string(text), "sender": .string(sender ?? "")]
        if let box { json["box"] = Self.box(box) }
        if let background { json["bg"] = .string(background) }
        if let foreground { json["fg"] = .string(foreground) }
        if let lineHeight { json["line"] = .number(round(lineHeight, digits: 4)) }
        if let avatar { json["avatar"] = .string(avatar) }
        if let badge { json["badge"] = .string(badge) }
        return frame("chat", json)
    }

    // MARK: - hints

    /// Tuş ipuçlarının çevirileri (`hints` olayı): metin, yer ve `above` (`ButtonHint.above`).
    public static func hints(_ hints: [ButtonHint]) -> String {
        frame("hints", ["items": .array(hints.map { hint in
            .object(["text": .string(hint.text), "box": box(hint.box), "above": .bool(hint.above)])
        })])
    }

    // MARK: - speakers

    /// Konuşmacıların oyundaki renkleri (`speakers` olayı: ad → "rgb(…)", `SpeakerColor.measure`). Adlar sıralı yazılır
    /// (UTF-16 kod birimi sırası; Windows'ta StringComparer.Ordinal: sistemin diline bağlı değil).
    public static func speakers(_ colors: [String: String]) -> String {
        let names = colors.keys.sorted { Array($0.utf16).lexicographicallyPrecedes(Array($1.utf16)) }
        var data = "{\"colors\":{"
        for (index, name) in names.enumerated() {
            if index > 0 { data += "," }
            FrameValue.quote(name, into: &data)
            data += ":"
            FrameValue.quote(colors[name]!, into: &data)
        }
        data += "}}"
        return "event: speakers\ndata: \(data)\n\n"
    }


    // MARK: - profile

    /// `profile` olayındaki bir alan: profil alanının kimliği, türü ("objective", "help", "phone_message"; profilde yoksa
    /// boş) ve ekrandaki yeri (karenin kenarlarına oranla).
    public struct ProfileFrameArea: Equatable, Sendable {
        public var id: String
        public var kind: String
        public var box: TextBox

        public init(id: String, kind: String, box: TextBox) {
            self.id = id
            self.kind = kind
            self.box = box
        }
    }

    /// Etkin oyun profili (`profile` olayı): kimliği (boş: profil yok) ve alanları. Kutunun sayıları yuvarlanmadan gider
    /// (Windows'taki gibi).
    public static func profile(id: String?, areas: [ProfileFrameArea]) -> String {
        frame("profile", [
            "id": .string(id ?? ""),
            "areas": .array(areas.map { area in
                .object(["id": .string(area.id), "kind": .string(area.kind),
                         "box": .object(["left": .number(area.box.left), "top": .number(area.box.top),
                                         "right": .number(area.box.right), "bottom": .number(area.box.bottom)])])
            }),
        ])
    }

    /// Oyun profilini (`profile` olayı) tanıyan ilk TV uygulaması sürümü.
    public static let profileTvVersion = [1, 0, 33]

    /// TV uygulaması bu sürümde oyun profilini tanıyor mu (sürüm bildirmeyen eski uygulama: hayır).
    public static func supportsProfile(_ appVersion: String?) -> Bool { version(appVersion, atLeast: profileTvVersion) }

    // MARK: - menu

    /// Menü olayındaki bir sekme ya da ana liste satırı (GtaMenuWatcher'ın sekme ve liste yükü). `rect`: x, y, genişlik,
    /// yükseklik (kareye oranla, yuvarlanmış olarak verilir); `cap`: yazı yüksekliği.
    public struct MenuFrameItem: Equatable, Sendable {
        public var rect: [Double]
        public var background: String
        public var foreground: String
        public var text: String
        public var selected: Bool
        public var cap: Double

        public init(rect: [Double], background: String, foreground: String, text: String, selected: Bool, cap: Double) {
            self.rect = rect
            self.background = background
            self.foreground = foreground
            self.text = text
            self.selected = selected
            self.cap = cap
        }

        var json: FrameValue {
            .object(["rect": SubtitleFrames.numbers(rect), "bg": .string(background), "fg": .string(foreground), "text": .string(text),
                     "sel": .bool(selected), "cap": .number(cap)])
        }
    }

    /// Menü kartının bir satırı: çevirisi, büyük harfli başlık satırı mı (`caps`), simgesi (`icon`, görüntü adresi) ve
    /// yüksekliği, değer yazısı (`value`) ve rengi ya da değerin resmi (`valuePic`) ve yüksekliği.
    public struct MenuFrameRow: Equatable, Sendable {
        public var text: String
        public var caps: Bool
        public var icon: String?
        public var iconHeight: Double?
        public var value: String?
        public var valueForeground: String?
        public var valuePicture: String?
        public var valueHeight: Double?

        public init(text: String, caps: Bool = false, icon: String? = nil, iconHeight: Double? = nil, value: String? = nil,
                    valueForeground: String? = nil, valuePicture: String? = nil, valueHeight: Double? = nil) {
            self.text = text
            self.caps = caps
            self.icon = icon
            self.iconHeight = iconHeight
            self.value = value
            self.valueForeground = valueForeground
            self.valuePicture = valuePicture
            self.valueHeight = valueHeight
        }

        var json: FrameValue {
            var json: [String: FrameValue] = ["text": .string(text)]
            if caps { json["caps"] = .bool(true) }
            if let icon { json["icon"] = .string(icon) }
            if let iconHeight { json["iconH"] = .number(iconHeight) }
            if let value { json["value"] = .string(value) }
            if let valueForeground { json["valueFg"] = .string(valueForeground) }
            if let valuePicture { json["valuePic"] = .string(valuePicture) }
            if let valueHeight { json["valueH"] = .number(valueHeight) }
            return .object(json)
        }
    }

    /// Kartın düğme ipucu: yeri ve çevirisi.
    public struct MenuFramePrompt: Equatable, Sendable {
        public var rect: [Double]
        public var text: String

        public init(rect: [Double], text: String) {
            self.rect = rect
            self.text = text
        }
    }

    /// Menü kartı (harita işaretinin ya da sekmenin kartı): yeri, satırları, başlık ve satır yazılarının yüksekliği,
    /// zemini; varsa üst başlığı (`head`), etiket kartı mı (`label`), kenar rengi ve kalınlığı, resmi (`pic`), kartın
    /// altına uzanan alanı (`area`) ve düğme ipuçları (`prompts`; boşsa yazılmaz).
    public struct MenuFrameCard: Equatable, Sendable {
        public var rect: [Double]
        public var rows: [MenuFrameRow]
        public var title: String
        public var titleHeight: Double
        public var text: String
        public var textHeight: Double
        public var background: String
        public var head: String?
        public var label: Bool
        public var border: String?
        public var borderHeight: Double?
        public var picture: String?
        public var area: [Double]?
        public var prompts: [MenuFramePrompt]

        public init(rect: [Double], rows: [MenuFrameRow], title: String, titleHeight: Double, text: String, textHeight: Double,
                    background: String, head: String? = nil, label: Bool = false, border: String? = nil, borderHeight: Double? = nil,
                    picture: String? = nil, area: [Double]? = nil, prompts: [MenuFramePrompt] = []) {
            self.rect = rect
            self.rows = rows
            self.title = title
            self.titleHeight = titleHeight
            self.text = text
            self.textHeight = textHeight
            self.background = background
            self.head = head
            self.label = label
            self.border = border
            self.borderHeight = borderHeight
            self.picture = picture
            self.area = area
            self.prompts = prompts
        }

        var json: FrameValue {
            var json: [String: FrameValue] = [
                "rect": SubtitleFrames.numbers(rect), "rows": .array(rows.map(\.json)), "title": .string(title), "titleH": .number(titleHeight),
                "text": .string(text), "textH": .number(textHeight), "bg": .string(background),
            ]
            if let head { json["head"] = .string(head) }
            if label { json["label"] = .bool(true) }
            if let border { json["border"] = .string(border) }
            if let borderHeight { json["borderH"] = .number(borderHeight) }
            if let picture { json["pic"] = .string(picture) }
            if let area { json["area"] = SubtitleFrames.numbers(area) }
            if !prompts.isEmpty {
                json["prompts"] = .array(prompts.map { .object(["rect": SubtitleFrames.numbers($0.rect), "text": .string($0.text)]) })
            }
            return .object(json)
        }
    }

    /// Menü olayının tamamı (Windows'taki GtaMenuWatcher yükü, `kind: "menu"`): sekmeler, kartlar, ana liste (yalnız
    /// sekme çubuğu yokken; nil ise yazılmaz) ve menünün bütün ekranı kaplayıp kaplamadığı (`full`).
    public struct MenuFrame: Equatable, Sendable {
        public var tabs: [MenuFrameItem]
        public var cards: [MenuFrameCard]
        public var list: [MenuFrameItem]?
        public var full: Bool

        public init(tabs: [MenuFrameItem] = [], cards: [MenuFrameCard] = [], list: [MenuFrameItem]? = nil, full: Bool = false) {
            self.tabs = tabs
            self.cards = cards
            self.list = list
            self.full = full
        }

        /// Olayın JSON gövdesi.
        public var json: FrameValue {
            var json: [String: FrameValue] = [
                "kind": .string("menu"), "tabs": .array(tabs.map(\.json)), "cards": .array(cards.map(\.json)), "full": .bool(full),
            ]
            if let list { json["list"] = .array(list.map(\.json)) }
            return .object(json)
        }
    }

    /// Oyun menüsünün çevirisi (`menu` olayı; yalnız TV'lere gider).
    public static func menu(_ menu: MenuFrame) -> String {
        guard case .object(let json) = menu.json else { return frame("menu") }
        return frame("menu", json)
    }

    /// TV'deki menü çevirisini kaldırır.
    public static let menuClear = frame("menu-clear")

    /// Menü görüntüsünün sunucudaki adresi: PNG'nin SHA-256'sının ilk 10 baytı ("/menu/<20 hane>.png"); aynı görüntü aynı
    /// adreste kalır, TV önbellekten alır.
    public static func menuImagePath(_ png: Data) -> String {
        "/menu/" + Digest.hex(Array(Digest.sha256(png).prefix(10))) + ".png"
    }

    fileprivate static func numbers(_ values: [Double]) -> FrameValue { .array(values.map { .number($0) }) }
}
