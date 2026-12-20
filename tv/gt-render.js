// SPDX-License-Identifier: AGPL-3.0-only
// Ortak çizim kodu (Faz 3): TV uygulaması, OBS katmanı ve ikinci ekran bu bölümü aynen taşır. Yalnız burada
// düzenleyin, sonra: node scripts/sync-gt-render.js (testler kopyaların bu dosyayla aynı olduğunu denetler). ES5.
var BUTTON = /(✕|×|✖|○|◯|△|□|✜|▦|⧉|☰|[↑↓←→]|[Ⓐ-Ⓩ]|\b(?:L[123]|R[123]|[LR][BTS]|OPTIONS|TOUCHPAD)\b)/g;
var FACE = { '✕': 'cross', '×': 'cross', '✖': 'cross', '○': 'circle', '◯': 'circle', '△': 'triangle', '□': 'square' };
var XBOX = { 'Ⓐ': 'a', 'Ⓑ': 'b', 'Ⓧ': 'x', 'Ⓨ': 'y' };

function buttonIcon(token) {
  var icon = document.createElement('span');
  var face = FACE[token];
  if (face) {
    icon.className = 'btn btn-face btn-' + face;
    // ○ ve □ yazı tipinde dairenin içinde çok küçük kalıyor: CSS ile çizilir (style.css .btn-circle::after).
    icon.textContent = { cross: '✕', circle: '', triangle: '△', square: '' }[face];
  } else if (XBOX[token]) {
    icon.className = 'btn btn-face btn-xbox btn-xbox-' + XBOX[token];
    icon.textContent = XBOX[token].toUpperCase();
  } else if (token === '⧉' || token === '☰') {
    // View ve Menu işaretleri her yazı tipinde yok: CSS ile çizilir (.btn-view, .btn-menu).
    icon.className = 'btn btn-face btn-xbox ' + (token === '⧉' ? 'btn-view' : 'btn-menu');
    icon.textContent = '';
  } else if (/^[LR](?:[123]|[BTS])$/.test(token)) {
    icon.className = 'btn btn-shoulder';
    icon.textContent = token;
  } else if (token === 'OPTIONS' || token === 'TOUCHPAD') {
    icon.className = 'btn btn-wide';
    icon.textContent = token === 'OPTIONS' ? 'OPTIONS' : '▦';
  } else {
    // Yön tuşu, dokunmatik yüzey, harita işareti
    icon.className = 'btn btn-face btn-plain';
    icon.textContent = token;
  }
  return icon;
}

// Metni tuş simgeleriyle birlikte ekler (yalnız textContent ve öğe kullanılır; metin HTML olarak yorumlanmaz).
function appendWithButtons(el, text) {
  var last = 0, match;
  BUTTON.lastIndex = 0;
  while ((match = BUTTON.exec(text)) !== null) {
    if (match.index > last) el.appendChild(document.createTextNode(text.slice(last, match.index)));
    el.appendChild(buttonIcon(match[0]));
    last = BUTTON.lastIndex;
  }
  if (last < text.length) el.appendChild(document.createTextNode(text.slice(last)));
}

function setTextWithButtons(el, text) {
  el.textContent = '';
  appendWithButtons(el, text);
}

// --- Ortak: kutu doğrulama, yazı yönü, örtme ölçüsü, renkli yazı ---
function validBox(box) {
  if (!box || typeof box !== 'object') return null;
  var left = Number(box.left), top = Number(box.top), right = Number(box.right), bottom = Number(box.bottom);
  if (isNaN(left) || isNaN(top) || isNaN(right) || isNaN(bottom)) return null;
  left = Math.max(0, Math.min(0.98, left));
  right = Math.max(left + 0.01, Math.min(1.0, right));
  top = Math.max(0, Math.min(0.98, top));
  bottom = Math.max(top + 0.01, Math.min(1.0, bottom));
  return { left: left, top: top, right: right, bottom: bottom };
}

function isRtl(text) {
  var rtl = (text.match(/[֐-ࣿיִ-﷿ﹰ-﻿]/g) || []).length;
  if (!rtl) return false;
  var letters = (text.match(/[A-Za-zÀ-ɏͰ-ԯ぀-ヿ一-鿿가-힯]/g) || []).length;
  return rtl >= letters;
}

function coverSpan(left, right) {
  var center = (left + right) / 2;
  if (Math.abs(center - 0.5) > 0.12) return { left: left, right: right };
  var l = Math.min(left, 1 - right);
  return { left: l, right: 1 - l };
}

function coverFontSize(base, textHeightAt, maxHeight) {
  var high = Math.round(base), low = Math.max(1, Math.round(base * 0.55));
  if (textHeightAt(high) <= maxHeight) return high;
  if (textHeightAt(low) > maxHeight) return low;
  var a = low, b = high;
  while (b - a > 1) {
    var mid = Math.floor((a + b) / 2);
    if (textHeightAt(mid) <= maxHeight) a = mid; else b = mid;
  }
  return a;
}

// Oyunun renkli yazdığı sözcük: ⁅#rrggbb|metin⁆ (bilgisayar ek alanlarda ölçer).
var COLORED = /⁅(#[0-9a-fA-F]{6})\|([^⁆]*)⁆/g;
function setColoredText(el, text) {
  el.textContent = '';
  var last = 0, match;
  COLORED.lastIndex = 0;
  while ((match = COLORED.exec(text)) !== null) {
    if (match.index > last) appendWithButtons(el, text.slice(last, match.index));
    var part = document.createElement('span');
    part.style.color = match[1];
    appendWithButtons(part, match[2]);
    el.appendChild(part);
    last = COLORED.lastIndex;
  }
  if (last < text.length) appendWithButtons(el, text.slice(last));
}

var regionBoxes = {};
// Ek alan görünümü (bilgisayardaki Okuma Alanı ayarları): zemin koyuluğu (0–100), yazı boyu (%), yazı rengi ("" altyazınınki).
var regionBackground = 100, regionScale = 100, regionColor = '';
var REGION_PAD = 0.004;
var REGION_MIN_FONT = 14;
var REGION_MAX_FONT = 56;

function showRegion(data) {
  var id = data && typeof data.id === 'string' ? data.id : '';
  if (!id) return;
  var box = validBox(data.box);
  if (!data.text || !box) return hideRegion(id);
  var el = regionBoxes[id];
  if (!el) {
    el = document.createElement('div');
    el.className = 'region';
    $('regions').appendChild(el);
    regionBoxes[id] = el;
  }
  $('regions').className = '';
  var width = window.innerWidth || 1920;
  var height = window.innerHeight || 1080;
  // Altyazının görünüşü: yazı tipi, renk, kalınlık (Ayarlar'daki Altyazı Görünümü).
  var subtitle = $('subtitle-text');
  el.style.fontFamily = subtitle.style.fontFamily || '';
  el.style.color = regionColor || subtitle.style.color || '#fff';
  el.style.background = 'rgba(28, 28, 32, ' + (regionBackground / 100).toFixed(2) + ')';
  // Saydam zeminde yazı oyunun üstünde de okunsun diye gölge güçlenir.
  el.style.textShadow = regionBackground < 70 ? '0 1px 3px #000, 0 0 6px rgba(0, 0, 0, 0.9)' : '';
  el.style.fontWeight = subtitle.style.fontWeight || '600';
  setColoredText(el, data.text);
  el.dir = isRtl(data.text) ? 'rtl' : 'ltr';
  // Ortalı yazı (alttaki görev satırı) ortalı, köşedeki yazı sola yaslı kalır.
  var center = (box.left + box.right) / 2;
  el.style.textAlign = Math.abs(center - 0.5) < 0.12 ? 'center' : (el.dir === 'rtl' ? 'right' : 'left');
  var left = Math.max(0, box.left - REGION_PAD);
  var top = Math.max(0, box.top - REGION_PAD);
  var boxWidth = (Math.min(1, box.right + REGION_PAD) - left) * width;
  var boxHeight = (Math.min(1, box.bottom + REGION_PAD) - top) * height;
  var line = typeof data.line === 'number' && data.line > 0 ? data.line * height : boxHeight;
  var size = Math.max(REGION_MIN_FONT, Math.min(REGION_MAX_FONT * 1.5, Math.round(line * 0.95 * regionScale / 100)));
  el.style.top = (top * 100) + '%';
  el.style.minHeight = Math.round(boxHeight) + 'px';
  if (id === 'help') return placeBeside(el, box, line, size, width, height);
  // Oyundaki yazı tek satırsa çeviri de tek satır kalır (görev yazısı, tuş çubuğu): alt satıra geçmez; kutu en çok
  // %35 genişler (ortalı yazı iki yana, sağdaki yazı sola doğru), o da yetmezse yazı küçülür.
  var single = data.text.indexOf('\n') < 0 && (box.bottom - box.top) * height < line * 1.6;
  var boxLeft = left * width;
  if (single) {
    var grown = Math.min(width - 4, boxWidth * 1.35);
    var start = Math.abs(center - 0.5) < 0.12 ? boxLeft - (grown - boxWidth) / 2
      : center > 0.5 ? boxLeft - (grown - boxWidth) : boxLeft;
    start = Math.max(2, Math.min(width - grown - 2, start));
    el.style.whiteSpace = 'nowrap';
    el.style.left = (start / width * 100) + '%';
    el.style.width = Math.round(grown) + 'px';
    el.style.fontSize = size + 'px';
    while (el.scrollWidth > el.clientWidth + 1 && size > REGION_MIN_FONT) {
      size -= 1;
      el.style.fontSize = size + 'px';
    }
    return;
  }
  el.style.whiteSpace = '';
  el.style.left = (left * 100) + '%';
  el.style.width = Math.max(60, Math.round(boxWidth)) + 'px';
  el.style.fontSize = size + 'px';
  // Çok satırlı yazı: Türkçe çoğu zaman İngilizceden uzundur; kutu biraz uzayabilir, daha fazlası için yazı küçülür.
  var limit = Math.max(boxHeight * 1.35, line * 2.4);
  while (el.scrollHeight > limit && size > REGION_MIN_FONT) {
    size -= 2;
    el.style.fontSize = size + 'px';
  }
}

// Sol üstteki oyun ipucu kutusunun çevirisi: İngilizce kutu yerinde kalır, Türkçesi hemen sağında oyunun kutusuna benzeyen
// (koyu gri, hafif yuvarlak köşe, sola yaslı beyaz yazı, geniş iç boşluk) ayrı kutuda; üst kenarları hizalı.
function placeBeside(el, box, line, size, width, height) {
  var gap = 0.012;
  var left = (box.right + REGION_PAD + gap) * width;
  var boxWidth = (box.right - box.left + REGION_PAD * 2) * width;
  var boxHeight = (box.bottom - box.top + REGION_PAD * 2) * height;
  var room = width - left - width * 0.01;
  el.style.background = 'rgba(38, 38, 42, 0.88)';
  el.style.borderRadius = '4px';
  el.style.fontWeight = '500';
  el.style.textShadow = '';
  el.style.textAlign = 'left';
  el.style.whiteSpace = '';
  el.style.padding = Math.round(line * 0.45) + 'px ' + Math.round(line * 0.6) + 'px';
  el.style.left = Math.round(left) + 'px';
  el.style.top = Math.round((box.top - REGION_PAD) * height - line * 0.45) + 'px';
  el.style.minHeight = '';
  el.style.width = Math.round(Math.max(120, Math.min(room, boxWidth * 1.1))) + 'px';
  el.style.fontSize = size + 'px';
  var limit = Math.max(boxHeight * 1.5, line * 2.6) + line * 0.9;
  while (el.scrollHeight > limit && size > REGION_MIN_FONT) {
    size -= 2;
    el.style.fontSize = size + 'px';
  }
}

function hideRegion(id) {
  var el = regionBoxes[id];
  if (!el) return;
  delete regionBoxes[id];
  $('regions').removeChild(el);
}

function hideRegions() {
  for (var id in regionBoxes) {
    if (Object.prototype.hasOwnProperty.call(regionBoxes, id)) $('regions').removeChild(regionBoxes[id]);
  }
  regionBoxes = {};
  $('regions').className = 'hidden';
}

// --- Mesaj bildirimi (oyun profili, "chat" olayı; TV 1.0.17+) ---
// Çeviri oyunun balonuyla aynı genişlikte, hemen üstünde ve balonun renklerinde çizilir: gönderenin adı kalın ilk satır
// (çevrilmez), altında mesajın çevirisi. Aynı bildirimin düz kutusu ("phone_message" ek alanı) kalkar. Boş metin balonu
// kaldırır. Eski TV uygulamaları bu olayı tanımaz, düz kutuyu göstermeye devam eder.
var chatBox = null;

function showChat(data) {
  var box = data ? validBox(data.box) : null;
  if (!data || !data.text || !box) return hideChat();
  if (!chatBox) {
    chatBox = document.createElement('div');
    chatBox.className = 'region chat';
    $('regions').appendChild(chatBox);
  }
  hideRegion('phone_message');
  $('regions').className = '';
  var width = window.innerWidth || 1920;
  var height = window.innerHeight || 1080;
  var s = chatBox.style;
  var line = (typeof data.line === 'number' && data.line > 0 ? data.line : 0.022) * height;
  s.fontFamily = $('subtitle-text').style.fontFamily || '';
  s.background = data.bg || 'rgb(220, 220, 222)';
  s.color = data.fg || 'rgb(28, 28, 30)';
  s.textShadow = 'none';
  s.fontWeight = '500';
  s.whiteSpace = '';
  s.borderRadius = Math.round(height * 0.012) + 'px';
  s.padding = Math.round(line * 0.35) + 'px ' + Math.round(line * 0.55) + 'px';
  s.boxSizing = 'border-box';
  s.left = (box.left * 100) + '%';
  s.width = Math.max(60, Math.round((box.right - box.left) * width)) + 'px';
  s.minHeight = '';
  s.fontSize = Math.max(REGION_MIN_FONT, Math.min(REGION_MAX_FONT, Math.round(line * 0.95 * regionScale / 100))) + 'px';
  chatBox.textContent = '';
  var icon = Math.round(line * 1.6);
  if (data.badge) {
    // Sağ üstteki işaret (harita iğnesi, kamera): oyundaki gibi köşede.
    var badge = document.createElement('img');
    badge.src = chatImageUrl(data.badge);
    badge.style.cssFloat = chatBox.dir === 'rtl' ? 'left' : 'right';
    badge.style.height = Math.round(line * 1.1) + 'px';
    badge.style.marginLeft = Math.round(line * 0.3) + 'px';
    chatBox.appendChild(badge);
  }
  if (data.sender) {
    var name = document.createElement('div');
    name.style.fontWeight = '700';
    // Kişi resmi yerine adın baş harfi, yuvarlak içinde (telefon paneliyle aynı).
    var avatar = initialBadge(data.sender, icon);
    avatar.style.position = 'relative';
    avatar.style.display = 'inline-block';
    avatar.style.verticalAlign = 'middle';
    avatar.style.marginRight = Math.round(line * 0.35) + 'px';
    name.appendChild(avatar);
    name.appendChild(document.createTextNode(data.sender));
    chatBox.appendChild(name);
  }
  var body = document.createElement('div');
  setColoredText(body, data.text);
  chatBox.appendChild(body);
  chatBox.dir = isRtl(data.text) ? 'rtl' : 'ltr';
  s.textAlign = chatBox.dir === 'rtl' ? 'right' : 'left';
  // Balonun üstüne: yüksekliği çizildikten sonra bilinir; ekranın üstüne taşmaz.
  var gap = Math.round(height * 0.008);
  s.top = Math.max(2, Math.round(box.top * height - (chatBox.offsetHeight || line * 2.6) - gap)) + 'px';
}

// Resim adresi: sunucudaki yol ("/chat/3.png") TV'de bilgisayarın adresine, OBS'te aynı sayfaya göre çözülür.
function chatImageUrl(path) {
  if (/^(data:|https?:)/.test(path)) return path;
  return (typeof server === 'string' && server ? server : '') + path;
}

function hideChat() {
  if (!chatBox) return;
  if (chatBox.parentNode) chatBox.parentNode.removeChild(chatBox);
  chatBox = null;
}

// --- Oyun telefonu: yan panel (oyun profili, "phone" olayı; TV 1.0.21+) ---
// Telefonun yanında (ekranda daha çok yer olan tarafta) telefon boyunda bir panel; her parçanın çevirisi kendi
// İngilizcesinin hizasında ve ölçülen renklerde: başlık ortada kalın (çevrilmez), gelen solda, giden sağda, etiket
// ortada, sohbet listesi satırı adıyla. Telefon ekranının üstündeki eski "ekranı çevir" kutuları bu sırada gizlenir.
var phonePanel = null;

// Kişi resmi yerine adın baş harfi, addan türetilen sabit renkte yuvarlak içinde (resim kesmek güvenilir değildi).
var INITIAL_COLORS = ['#5b8def', '#e0794c', '#4caf7a', '#b06bd6', '#d6577a', '#3fa7b5', '#c9a227', '#7a86a0'];
function initialBadge(name, side) {
  var text = (name || '').replace(/^[^A-Za-z0-9\u00C0-\u024F\u0400-\u04FF\u0600-\u06FF]+/, '');
  var badge = document.createElement('div');
  var hash = 0;
  for (var i = 0; i < text.length; i++) hash = (hash * 31 + text.charCodeAt(i)) % 9973;
  var b = badge.style;
  b.position = 'absolute';
  b.width = side + 'px';
  b.height = side + 'px';
  b.borderRadius = '50%';
  b.background = INITIAL_COLORS[hash % INITIAL_COLORS.length];
  b.color = '#fff';
  b.fontWeight = '700';
  b.fontSize = Math.round(side * 0.48) + 'px';
  b.lineHeight = side + 'px';
  b.textAlign = 'center';
  badge.textContent = text ? text.charAt(0).toUpperCase() : '';
  return badge;
}
var LIST_HEADERS = ['messages', 'suggested', 'contacts', 'pinned', 'recent', 'mesajlar', 'önerilen'];

function showPhone(data) {
  var screen = data ? validBox(data.screen) : null;
  if (!screen || !data.pieces || !data.pieces.length) return hidePhone();
  if (typeof hideScreen === 'function') hideScreen();
  if (!phonePanel) {
    phonePanel = document.createElement('div');
    phonePanel.className = 'region phone-panel';
    $('regions').appendChild(phonePanel);
  }
  $('regions').className = '';
  var width = window.innerWidth || 1920;
  var height = window.innerHeight || 1080;
  var w = (screen.right - screen.left) * width, h = (screen.bottom - screen.top) * height;
  var bezel = Math.max(4, Math.round(w * 0.035));
  var gap = Math.round(width * 0.012);
  var left = data.side === 'left' ? screen.left * width - gap - w - bezel * 2 : screen.right * width + gap;
  left = Math.max(2, Math.min(width - w - bezel * 2 - 2, left));
  var column = data.style === 'column';
  var screenBg = column ? 'rgba(12, 12, 16, 0.62)' : data.bg || 'rgb(238, 238, 240)';
  var screenFg = column ? 'rgb(245, 245, 247)' : data.fg || 'rgb(28, 28, 30)';
  var p = phonePanel.style;
  // Telefonun kopyası: koyu çerçeve, telefonun kendi zemin rengi, yuvarlak köşeler.
  p.left = Math.round(left) + 'px';
  p.top = Math.round(screen.top * height - bezel) + 'px';
  p.width = Math.round(w) + 'px';
  p.height = Math.round(h) + 'px';
  p.minHeight = '';
  p.padding = '0';
  p.background = screenBg;
  p.color = screenFg;
  // Sade sütun: çerçevesiz, hafif saydam koyu zemin; balonlar oyunun kendi renginde kalır.
  p.border = column ? bezel + 'px solid transparent' : bezel + 'px solid rgb(14, 14, 18)';
  p.borderRadius = column ? Math.round(w * 0.04) + 'px' : Math.round(w * 0.1) + 'px';
  p.boxShadow = column ? 'none' : '0 6px 24px rgba(0, 0, 0, 0.55)';
  p.textShadow = 'none';
  p.overflow = 'hidden';
  p.whiteSpace = '';
  p.boxSizing = 'content-box';
  phonePanel.textContent = '';
  // Yazı boyu telefonun kendi yazısına yakın: ekran yüksekliğinin %4'ü kadar.
  var font = Math.max(REGION_MIN_FONT, Math.min(REGION_MAX_FONT, Math.round(h * 0.042 * regionScale / 100)));
  var family = $('subtitle-text').style.fontFamily || '';
  // Türkçe çoğu zaman İngilizceden uzundur ve panel telefon ekranı kadardır: parçalar sığmazsa alttakiler kesiliyordu
  // (PC'de liste ve grup sohbeti). Sığana kadar yazı adım adım küçülür (en çok %60'ına).
  var fontMin = Math.max(REGION_MIN_FONT - 4, Math.round(font * 0.6));
  for (;;) {
    phonePanel.textContent = '';
    // Baş harf yuvarlağı dar telefonda ada değmesin: en çok panel eninin %12'si.
    var badgeSide = Math.round(Math.min(font * 2.1, w * 0.12));
    // Çeviri İngilizcesinden uzun olabilir: her parça ölçülen yerinden, ama bir öncekinin altından başlar.
    var nextTop = 0;
    for (var i = 0; i < data.pieces.length; i++) {
      var piece = data.pieces[i];
      var box = validBox(piece.box);
      if (!box || !piece.text) continue;
      var rel = (box.left - screen.left) / (screen.right - screen.left);
      var el = document.createElement('div');
      var s = el.style;
      s.position = 'absolute';
      s.top = Math.round((box.top - screen.top) * height) + 'px';
      s.fontSize = font + 'px';
      s.fontFamily = family;
      s.lineHeight = '1.25';
      s.boxSizing = 'border-box';
      el.dir = isRtl(piece.text) ? 'rtl' : 'ltr';
      if (piece.kind === 'title') {
        // Üst çubuk: sohbette kişinin adı ortada, listede uygulamanın adı solda; kalın ve büyük.
        s.left = rel > 0.3 ? '0' : Math.round(w * 0.05) + 'px';
        s.right = '0';
        s.textAlign = rel > 0.3 ? 'center' : 'left';
        s.fontWeight = '700';
        s.fontSize = Math.round(font * 1.25) + 'px';
        s.color = screenFg;
        el.textContent = piece.text;
      } else if (piece.kind === 'section') {
        // Liste bölümü ("Mesajlar") solda; önizlemesi görünmeyen ad öteki adlarla aynı hizada, baş harfiyle. Hizalar
        // sabittir: eğik telefonda ölçülen yer satırları yamuk dizerdi.
        var header = LIST_HEADERS.indexOf(String(piece.text).toLowerCase().replace(/[^a-zçğıöşü]/g, '')) >= 0;
        s.left = Math.round(header ? w * 0.05 : w * 0.19) + 'px';
        s.right = Math.round(w * 0.04) + 'px';
        s.fontWeight = '700';
        s.color = screenFg;
        s.opacity = header ? '0.75' : '1';
        el.textContent = piece.text;
        if (!header) {
          var sectionBadge = initialBadge(piece.text, badgeSide);
          sectionBadge.style.left = -Math.round(w * 0.19 - w * 0.05) + 'px';
          sectionBadge.style.top = Math.round(-font * 0.4) + 'px';
          el.appendChild(sectionBadge);
        }
      } else if (piece.kind === 'label') {
        s.left = '0'; s.right = '0'; s.textAlign = 'center';
        s.color = screenFg; s.opacity = '0.6'; s.fontSize = Math.round(font * 0.85) + 'px';
        setColoredText(el, piece.text);
      } else if (piece.kind === 'listrow') {
        // Sohbet listesi satırı: baş harf yuvarlağı, kalın ad, altında soluk mesaj başı; hepsi sabit hizada.
        var textLeft = Math.round(w * 0.19);
        s.left = '0'; s.right = '0';
        s.paddingLeft = textLeft + 'px';
        s.paddingRight = Math.round(w * 0.04) + 'px';
        if (piece.name) {
          var rowBadge = initialBadge(piece.name, badgeSide);
          rowBadge.style.left = Math.round(w * 0.05) + 'px';
          rowBadge.style.top = '0';
          el.appendChild(rowBadge);
        }
        var name = document.createElement('div');
        name.style.fontWeight = '700';
        name.style.color = screenFg;
        name.style.whiteSpace = 'nowrap';
        name.style.overflow = 'hidden';
        name.style.textOverflow = 'ellipsis';
        name.textContent = piece.name || '';
        el.appendChild(name);
        var preview = document.createElement('div');
        preview.style.color = screenFg;
        preview.style.opacity = '0.72';
        setColoredText(preview, piece.text);
        el.appendChild(preview);
      } else {
        // Sohbet balonu: gelen solda, giden sağda; telefondaki renklerde.
        s.padding = Math.round(font * 0.35) + 'px ' + Math.round(font * 0.6) + 'px';
        s.borderRadius = Math.round(font * 0.8) + 'px';
        s.background = piece.bg || 'rgb(225, 225, 230)';
        s.color = piece.fg || screenFg;
        s.maxWidth = '78%';
        // Hizalar sabit: gelen soldan, giden sağdan (eğik telefonda ölçülen yer balonları yamuk dizerdi).
        var faceSide = Math.round(font * 1.8);
        if (piece.kind === 'outgoing') s.right = Math.round(w * 0.04) + 'px';
        else s.left = Math.round(w * 0.04 + (piece.name ? faceSide + font * 0.4 : 0)) + 'px';
        if (piece.name) {
          // Grup sohbeti: gönderenin adı balonun üstünde kalın (çevrilmez), baş harf yuvarlağı balonun solunda.
          var sender = document.createElement('div');
          sender.style.fontWeight = '700';
          sender.style.fontSize = Math.round(font * 0.85) + 'px';
          sender.textContent = piece.name;
          el.appendChild(sender);
          var face = initialBadge(piece.name, faceSide);
          face.style.left = -(faceSide + Math.round(font * 0.4)) + 'px';
          face.style.top = '0';
          el.appendChild(face);
        }
        var message = document.createElement('div');
        setColoredText(message, piece.text);
        el.appendChild(message);
      }
      phonePanel.appendChild(el);
      var placedTop = Math.max(parseInt(s.top, 10) || 0, nextTop);
      s.top = placedTop + 'px';
      var height = el.offsetHeight || 0;
      if (piece.kind === 'listrow' || piece.kind === 'section') height = Math.max(height, badgeSide);
      nextTop = placedTop + height + Math.round(font * 0.35);
    }
    if (nextTop <= h || font <= fontMin) break;
    font = Math.max(fontMin, Math.floor(font * 0.9));
  }
}

// Sağ alttaki tuş ipuçlarının Türkçesi: kutusuz, gölgeli beyaz, oyunun ipucu yazısı gibi dar kalın büyük harf. Alt alta
// ipuçlarında etiketler tek sütunda (sağ kenarları en soldaki İngilizce yazının hemen solunda hizalı), hepsi aynı boyda;
// yan yana ipuçlarında (duraklatma menüsü) her biri kendi yazısının üstünde.
var hintLayer = null;
function showHints(data) {
  var items = (data && data.items) || [];
  if (!items.length) return hideHints();
  if (!hintLayer) {
    hintLayer = document.createElement('div');
    hintLayer.className = 'hint-layer';
    // OBS katmanı ve ikinci ekranda TV'nin stil dosyası yok: zeminsiz tam ekran katman burada da kurulur.
    var ls = hintLayer.style;
    ls.position = 'absolute'; ls.left = '0'; ls.top = '0'; ls.right = '0'; ls.bottom = '0';
    ls.background = 'transparent'; ls.pointerEvents = 'none';
    $('regions').appendChild(hintLayer);
  }
  $('regions').className = '';
  hintLayer.textContent = '';
  var width = window.innerWidth || 1920, height = window.innerHeight || 1080;
  var valid = [], heights = [], columnLeft = 1;
  for (var i = 0; i < items.length; i++) {
    var box = validBox(items[i].box);
    if (!box || !items[i].text) continue;
    valid.push({ text: items[i].text, box: box, above: !!items[i].above });
    heights.push(box.bottom - box.top);
    if (!items[i].above) columnLeft = Math.min(columnLeft, box.left);
  }
  if (!valid.length) return hideHints();
  heights.sort(function (x, y) { return x - y; });
  var h = heights[Math.floor(heights.length / 2)] * height;
  var above = [];
  for (var j = 0; j < valid.length; j++) {
    var item = valid[j];
    var rowHeight = (item.box.bottom - item.box.top) * height;
    var el = document.createElement('div');
    var s = el.style;
    s.position = 'absolute';
    if (item.above) {
      s.left = Math.round(item.box.left * width) + 'px';
      s.top = Math.round(item.box.top * height - h * 1.05) + 'px';
    } else {
      s.right = Math.round(width - columnLeft * width + h * 0.7) + 'px';
      s.top = Math.round(item.box.top * height + (rowHeight - h) / 2) + 'px';
    }
    s.height = Math.round(h) + 'px';
    s.lineHeight = Math.round(h) + 'px';
    // Okunan kutu tuş simgesini de içerir (yazıdan ~%25 uzun): yazı boyu oyunun ipucu yazısıyla aynı kalsın.
    s.fontSize = Math.round(h * 0.8) + 'px';
    s.fontFamily = '"GT Hint", "Oswald", "Arial Narrow", Arial, sans-serif';
    s.fontWeight = '700';
    s.letterSpacing = '0.02em';
    s.color = '#ffffff';
    s.whiteSpace = 'nowrap';
    s.textShadow = '0 0 4px rgba(0,0,0,0.9), 0 0 2px rgba(0,0,0,0.9)';
    el.textContent = item.text;
    hintLayer.appendChild(el);
    if (item.above) above.push({ el: el, left: item.box.left * width });
  }
  // Yan yana etiketler birbirine binmesin: Türkçe uzunsa ("FOTOĞRAF STÜDYOSU") hepsi aynı oranda küçülür.
  above.sort(function (x, y) { return x.left - y.left; });
  var scale = 1;
  for (var k = 0; k + 1 < above.length; k++) {
    var room = above[k + 1].left - above[k].left - h * 0.4, used = above[k].el.offsetWidth;
    if (used > 0 && room > 0) scale = Math.min(scale, room / used);
  }
  if (scale < 1) {
    for (var m = 0; m < above.length; m++) above[m].el.style.fontSize = Math.max(10, Math.floor(h * 0.8 * scale)) + 'px';
  }
}

function hideHints() {
  if (!hintLayer) return;
  if (hintLayer.parentNode) hintLayer.parentNode.removeChild(hintLayer);
  hintLayer = null;
}

function hidePhone() {
  if (!phonePanel) return;
  if (phonePanel.parentNode) phonePanel.parentNode.removeChild(phonePanel);
  phonePanel = null;
}

