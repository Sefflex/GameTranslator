// SPDX-License-Identifier: AGPL-3.0-only
package com.gametranslator.gametranslator_mobile.core

/**
 * GtaMenuWatcher'ın yükü ([MenuOverlay]) TV'ye `menu` olayı olarak gider: sayılar ve yazılar Windows'taki SubtitleServer'ın
 * biçimiyle yazılsın diye olayın kendi tipine ([EventFrames.MenuFrame]) çevrilir (Swift: MenuOverlayFrame.swift).
 */
object MenuOverlayFrame {
    fun from(overlay: MenuOverlay): EventFrames.MenuFrame {
        fun item(i: MenuOverlayItem) = EventFrames.MenuFrameItem(i.rect, i.bg, i.fg, i.text, i.sel, i.cap)
        fun row(r: MenuOverlayRow) = EventFrames.MenuFrameRow(r.text, r.caps ?: false, r.icon, r.iconH, r.value, r.valueFg, r.valuePic, r.valueH)
        fun card(c: MenuOverlayCard) = EventFrames.MenuFrameCard(c.rect, c.rows.map(::row), c.title, c.titleH, c.text, c.textH, c.bg, c.head,
            c.label ?: false, c.border, c.borderH, c.pic, c.area, (c.prompts ?: emptyList()).map { EventFrames.MenuFramePrompt(it.rect, it.text) })
        return EventFrames.MenuFrame(overlay.tabs.map(::item), overlay.cards.map(::card), overlay.list?.map(::item), overlay.full)
    }
}

/** Menü yükünü TV'ye gönderir ([SubtitleServer.sendMenu]). */
fun SubtitleServer.sendMenu(overlay: MenuOverlay) = sendMenu(MenuOverlayFrame.from(overlay))
