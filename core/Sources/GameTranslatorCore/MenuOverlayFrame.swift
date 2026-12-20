// SPDX-License-Identifier: AGPL-3.0-only

import Foundation

/// GtaMenuWatcher'ın yükü (`MenuOverlay`) TV'ye `menu` olayı olarak gider: sayılar ve yazılar Windows'taki
/// SubtitleServer'ın biçimiyle yazılsın diye olayın kendi tipine (`SubtitleFrames.MenuFrame`) çevrilir.
extension SubtitleFrames.MenuFrame {
    public init(_ overlay: MenuOverlay) {
        func item(_ i: MenuOverlayItem) -> SubtitleFrames.MenuFrameItem {
            SubtitleFrames.MenuFrameItem(rect: i.rect, background: i.bg, foreground: i.fg, text: i.text, selected: i.sel, cap: i.cap)
        }
        func row(_ r: MenuOverlayRow) -> SubtitleFrames.MenuFrameRow {
            SubtitleFrames.MenuFrameRow(text: r.text, caps: r.caps ?? false, icon: r.icon, iconHeight: r.iconH, value: r.value,
                                        valueForeground: r.valueFg, valuePicture: r.valuePic, valueHeight: r.valueH)
        }
        func card(_ c: MenuOverlayCard) -> SubtitleFrames.MenuFrameCard {
            SubtitleFrames.MenuFrameCard(rect: c.rect, rows: c.rows.map(row), title: c.title, titleHeight: c.titleH, text: c.text,
                                         textHeight: c.textH, background: c.bg, head: c.head, label: c.label ?? false, border: c.border,
                                         borderHeight: c.borderH, picture: c.pic, area: c.area,
                                         prompts: (c.prompts ?? []).map { SubtitleFrames.MenuFramePrompt(rect: $0.rect, text: $0.text) })
        }
        self.init(tabs: overlay.tabs.map(item), cards: overlay.cards.map(card), list: overlay.list.map { $0.map(item) }, full: overlay.full)
    }
}
