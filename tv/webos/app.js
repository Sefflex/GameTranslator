// SPDX-License-Identifier: AGPL-3.0-only
// GameTranslator TV uygulaması (webOS ve Tizen ortak).
// HDMI girişini tam ekran gösterir, üstüne GameTranslator uygulamasından gelen altyazıyı basar.
// TV'ye özgü işler platform.js'tedir. Eski TV tarayıcıları için ES5 ile yazıldı.
(function () {
  'use strict';

  // TV uygulamasının sürümü: appinfo.json, tv-tizen/config.xml ve tv-android/app/build.gradle ile aynı tutulur.
  var APP_VERSION = '1.0.34';
  // Bilgisayarın bildirdiği etkin oyun profili ("profile" olayı); profil kapalıyken null.
  var activeProfile = null;
  // Arapça yedek font bir kez yüklenir (style olayındaki arabicFontUrl).
  var arabicFontLoaded = false;
  var t = window.t;
  var config = window.GAMETRANSLATOR_CONFIG || window.GAMETRANSLATOR_CONFIG || {};
  var platform = window.GAMETRANSLATOR_PLATFORM || window.GAMETRANSLATOR_PLATFORM;
  var KEY = { RED: 403, GREEN: 404, BLUE: 406, LEFT: 37, UP: 38, RIGHT: 39, DOWN: 40, OK: 13, BACK: platform.backKey };

  var server = null;
  var eventSource = null;
  // Kumandayla seçilen port kayıtlıysa o kullanılır, yoksa PS5 otomatik aranır.
  var savedPort = Number(load('hdmi'));
  var hdmiPort = savedPort || 1;

  var bottomPercent = 7;
  // Çevirinin yeri: oyundaki İngilizce altyazının üstünü örterek (cover), üstünde (above), altında (below)
  // ya da sabit yükseklikte (fixed). Yeri bildirmeyen eski GameTranslator sürümlerinde sabit kalır.
  var PLACEMENTS = { cover: 1, above: 1, below: 1, fixed: 1 };
  var placement = 'fixed';
  // Gösterilen satırın oyundaki İngilizce altyazının yeri (ekrana oranla), bilinmiyorsa null.
  var currentBox = null;
  // Oyunun altyazısının gerçek yeri (örtme yerleşiminde çeviri buraya sığdırılır), ayarlardaki yazı boyu ve
  // yazının şu an sığdırılmış olup olmadığı.
  var currentSource = null;
  var baseFontSize = 0;
  var fitted = false;
  // Oyunun altyazısının satır yüksekliği (ekran yüksekliğine oranla); bilinmiyorsa 0.
  var coverBackground = '';
  // Konuşmacı adının rengi; boşsa ad ayrı renkte yazılmaz.
  var speakerColor = '';

  // Önceki satır bu süreden kısa göründüyse okunamamış olabilir; yeni satırın üstünde bir süre daha kalır.
  var shownAt = 0;
  var previousTimer = null;

  var hideTimer = null;
  var panelTimer = null;

  // Bilgisayarın "temizle" olayı satırı bundan erken kaldırmaz: oyundaki satır çeviri gelirken kalkmışsa yazı TV'de
  // bir an görünüp kayboluyordu. Süre, bilgisayarın okuma süresi kuralıyla aynıdır; üst sınırı daha kısadır.
  var HOLD_MAX_MS = 5000;
  var holdUntil = 0;
  // Bağlantı bir an koptuğunda yazı silinmez; ancak bu süre içinde geri gelmezse silinir.
  var DROP_HIDE_MS = 6000;
  var dropTimer = null;

  // Panelde görünen tanı bilgisi: "yazı TV'ye gelmiyor" bildirimlerinde sebebi buradan okuruz.
  var diag = { subtitles: 0, clears: 0, drops: 0, retries: 0, stalls: 0, backgrounded: 0, lastHide: '-', place: '-', error: '' };

  function $(id) { return document.getElementById(id); }

  function renderDiag() {
    var el = $('st-diag');
    if (!el) return;
    el.textContent = 'sub ' + diag.subtitles + ' · clear ' + diag.clears + ' · drop ' + diag.drops +
      ' · retry ' + diag.retries + ' · stall ' + diag.stalls + ' · bg ' + diag.backgrounded + ' · hide ' + diag.lastHide + ' · ' + diag.place +
      (window.__screenSaverStatus ? ' · saver ' + window.__screenSaverStatus : '') +
      (fontStatus ? ' · ' + fontStatus : '') +
      (diag.error ? ' · err ' + diag.error : '');
  }

  function noteError(message) {
    diag.error = String(message).slice(0, 120);
    renderDiag();
  }

  window.onerror = function (message, source, line) {
    noteError(message + ' @' + line);
    return false;
  };

  document.addEventListener('visibilitychange', function () {
    if (document.hidden) diag.backgrounded++;
    renderDiag();
    // Arka plandan dönünce bağlantı kopmuşsa beklemeden yeniden kurulur.
    if (!document.hidden) reconnectNow();
  });

  // Wi-Fi geri gelince (TV uykudan uyandı, modem yeniden başladı) beklemeden yeniden bağlanılır.
  window.addEventListener('online', function () { reconnectNow(); });

  function load(key) {
    try { return window.localStorage.getItem('gametranslator.' + key) || window.localStorage.getItem('gametranslator.' + key); } catch (e) { return null; }
  }

  function save(key, value) {
    try { window.localStorage.setItem('gametranslator.' + key, String(value)); } catch (e) {}
  }

  function remove(key) {
    try { window.localStorage.removeItem('gametranslator.' + key); } catch (e) {}
  }

  function setStatus(id, text, cls) {
    var el = $(id);
    el.textContent = text;
    el.className = cls || '';
  }

  // --- Başlatma parametreleri ---

  function parseParams(raw) {
    if (!raw) return {};
    if (typeof raw === 'object') return raw;
    try {
      return JSON.parse(raw) || {};
    } catch (e) {
      try {
        var unescaped = raw.replace(/\\"/g, '"');
        return JSON.parse(unescaped) || {};
      } catch (e2) {
        var m = /"server"\s*:\s*"([^"]+)"/.exec(raw) || /server[:=]\s*(\S+)/.exec(raw);
        if (m) return { server: m[1] };
        return {};
      }
    }
  }

  // Parametrelerdeki sunucu ve HDMI tercihini uygular; sunucu değiştiyse yeniden bağlanır.
  function applyParams(params) {
    if (params.hdmi >= 1 && params.hdmi <= 4) {
      hdmiPort = Number(params.hdmi);
      save('hdmi', hdmiPort);
      showHdmi(hdmiPort);
    }
    if (params.server && params.server !== server) {
      save('server', params.server);
      connect(params.server);
    }
  }

  // --- HDMI görüntüsü ---

  function showHdmi(port) {
    setStatus('st-hdmi', String(port));
    var statuses = {
      loading: ['loading', 'muted'],
      ready: ['videoReady', 'ok'],
      playing: ['playing', 'ok'],
      inputError: ['inputError', 'bad'],
      sourceError: ['sourceError', 'bad']
    };
    platform.showHdmi(port, $('video-host'), function (kind) {
      setStatus('st-video', t(statuses[kind][0]), statuses[kind][1]);
    });
  }

  function autoSelectConsole(onNotFound) {
    platform.findConsolePort(function (port, label) {
      if (!port) return onNotFound && onNotFound();
      if (port !== hdmiPort) {
        hdmiPort = port;
        showHdmi(port);
      }
      setStatus('st-hdmi', port + ' — ' + label + ' (' + t('auto') + ')');
    });
  }

  // --- Altyazı ---

  // Kutunun sayıları geçerli mi (0–1 arası, sağ soldan, alt üstten büyük).

  // paragraphs: görev paneli gibi başlık ve maddeli yazılar satır satır, sola yaslı gösterilir.
  function showSubtitle(text, duration, box, paragraphs, source, line) {
    // source: oyunun altyazısının gerçek yeri (örtme yerleşiminde çeviri tam bu alana sığdırılır).
    currentSource = paragraphs ? null : validBox(source);
    // Önceki satır artık ayrıca gösterilmez: iki kutu üst üste binmiş gibi görünüyor, aynı cümlenin iki okunuşu
    // da ikinci çeviri gibi duruyordu. Yeni satır eskisinin yerine geçer.
    hidePrevious();
    shownAt = Date.now();
    holdUntil = shownAt + Math.min(HOLD_MAX_MS, 2000 + text.length * 60);
    currentBox = validBox(box);
    setSubtitleText($('subtitle-text'), text, paragraphs);
    $('subtitle-text').style.whiteSpace = paragraphs ? 'pre-line' : '';
    // Maddeli yazılar satır başına yaslanır: soldan sağa dillerde sola, sağdan sola dillerde sağa
    $('subtitle-text').style.textAlign = paragraphs ? (isRtl(text) ? 'right' : 'left') : '';
    $('subtitle').className = '';
    layout();
    setStatus('st-last', text.length > 40 ? text.slice(0, 40) + '…' : text);
    notePlace();
    clearTimeout(hideTimer);
    // Geçersiz ya da çok kısa süre yazıyı gösterir göstermez kaldırmasın.
    var ms = duration > 0 ? Math.max(1000, duration) : Math.min(8000, 2000 + text.length * 60);
    hideTimer = setTimeout(function () { hideSubtitle('timer'); }, ms);
  }

  // Konuşmacı adları ("MARKOS: …", cümle ortasında başlayan ikinci konuşmacı dahil) ayarlarda açıksa ayrı renkte
  // yazılır. Ad büyük harfle başlayan en çok üç sözcüktür ve satır başında ya da bir cümlenin bitiminde durur.
  var SPEAKER = /(^|[.!?…”"]\s+|\n)([A-ZÇĞİÖŞÜÂÎÛ][^\s:.!?]*(?: [A-ZÇĞİÖŞÜÂÎÛ][^\s:.!?]*){0,2}):(?=\s)/g;
  // Metin sağdan sola mı okunur (Arapça, Farsça, İbranice): harflerin çoğunluğuna bakılır; satır "MARKOS:" gibi Latin bir
  // adla başlasa da Arapça söz sağdan sola dizilir. Bilgisayardaki Languages.IsRtlText ve ikinci ekran sayfasıyla aynı kural.

  // Her konuşmacının kendi rengi (bilgisayar speakerColors listesini gönderir; eski sürüm yalnız speakerColor gönderir).
  // Renk ilk görülme sırasıyla verilir, aynı ad hep aynı renkte kalır; renkler biterse en uzun süredir konuşmayanınki alınır.
  var speakerColors = [], speakerMap = {}, speakerRecent = [];
  function setSpeakerColors(list) {
    list = list || [];
    if (list.join(',') === speakerColors.join(',')) return;
    speakerColors = list;
    speakerMap = {};
    speakerRecent = [];
  }
  // Oyunun kendi konuşmacı renkleri (bilgisayar altyazıdaki adın rengini ölçer; "speakers" olayı, Faz 2).
  var gameSpeakerColors = {};
  function setGameSpeakerColors(data) {
    gameSpeakerColors = {};
    var colors = (data && data.colors) || {};
    for (var k in colors) if (colors.hasOwnProperty(k)) gameSpeakerColors[String(k).toUpperCase()] = colors[k];
  }
  function colorForSpeaker(name) {
    if (!speakerColors.length) return speakerColor;
    var key = String(name).toUpperCase();
    if (gameSpeakerColors[key]) return gameSpeakerColors[key];
    var at = speakerRecent.indexOf(key);
    if (at >= 0) speakerRecent.splice(at, 1);
    else {
      var used = {}, free = null, k, i;
      for (k in speakerMap) used[speakerMap[k]] = true;
      for (i = 0; i < speakerColors.length; i++) if (!used[speakerColors[i]]) { free = speakerColors[i]; break; }
      if (free === null) { var oldest = speakerRecent.shift(); free = speakerMap[oldest]; delete speakerMap[oldest]; }
      speakerMap[key] = free;
    }
    speakerRecent.push(key);
    return speakerMap[key];
  }

  // --- Kumanda tuşları ---
  // Bilgisayar tuş simgesini görüntüden tanıyıp metne koyar ("Tırmanmak için ✕ basılı tut", "R2"); TV bunları
  // PlayStation tuşu gibi çizer: yüz tuşları kendi renginde dairede, omuz tuşları yuvarlak köşeli kutuda.
  // Xbox: Ⓐ Ⓑ Ⓧ Ⓨ koyu dairede kendi renginde harf; LB / RT / LS gibi tuşlar L1 gibi kutuda; ⧉ (View) ve ☰ (Menu)
  // koyu dairede çizilir. Sözcük sınırı büyük-küçük harfe duyarlıdır: "BLT", "LBS", "lb", "Alt" tuş sayılmaz.
  // <gt-render>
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

  // </gt-render>

  // Ek alanda oyunun renkli yazdığı sözcük aynı renkte gösterilir: bilgisayar onu "⁅#rrggbb|metin⁆" diye işaretler.

  function setSubtitleText(el, text, paragraphs) {
    el.dir = isRtl(text) ? 'rtl' : 'ltr';
    if (!speakerColor || paragraphs) {
      setTextWithButtons(el, text);
      return;
    }
    el.textContent = '';
    var last = 0, match;
    SPEAKER.lastIndex = 0;
    while ((match = SPEAKER.exec(text)) !== null) {
      var nameStart = match.index + match[1].length;
      if (nameStart > last) appendWithButtons(el, text.slice(last, nameStart));
      var name = document.createElement('span');
      name.style.color = colorForSpeaker(match[2]);
      name.textContent = match[2] + ':';
      el.appendChild(name);
      last = SPEAKER.lastIndex;
    }
    if (last < text.length) appendWithButtons(el, text.slice(last));
  }

  // Konuşmacı adları ("MARKOS: …", cümle ortasında başlayan ikinci konuşmacı dahil) ayarlarda açıksa ayrı renkte
  // yazılır. Ad büyük harfle başlayan en çok üç sözcüktür ve satır başında ya da bir cümlenin bitiminde durur.
  var SPEAKER = /(^|[.!?…”"]\s+|\n)([A-ZÇĞİÖŞÜÂÎÛ][^\s:.!?]*(?: [A-ZÇĞİÖŞÜÂÎÛ][^\s:.!?]*){0,2}):(?=\s)/g;
  function setSubtitleText(el, text, paragraphs) {
    if (!speakerColor || paragraphs) {
      el.textContent = text;
      return;
    }
    el.textContent = '';
    var last = 0, match;
    SPEAKER.lastIndex = 0;
    while ((match = SPEAKER.exec(text)) !== null) {
      var nameStart = match.index + match[1].length;
      if (nameStart > last) el.appendChild(document.createTextNode(text.slice(last, nameStart)));
      var name = document.createElement('span');
      name.style.color = speakerColor;
      name.textContent = match[2] + ':';
      el.appendChild(name);
      last = SPEAKER.lastIndex;
    }
    if (last < text.length) el.appendChild(document.createTextNode(text.slice(last)));
  }

  // Yazının ekrandaki gerçek yeri ve görünürlüğü (tanı için).
  function notePlace() {
    var el = $('subtitle-text');
    var rect = el.getBoundingClientRect();
    var height = document.documentElement.clientHeight || window.innerHeight || 0;
    diag.place = 'y ' + Math.round(rect.top) + '-' + Math.round(rect.bottom) + '/' + height + ' ' +
      window.getComputedStyle($('subtitle')).visibility + ' f' + window.getComputedStyle(el).fontSize;
    renderDiag();
  }

  // reason: yazıyı neyin kaldırdığı; panelde görünen süreyle birlikte sebebi gösterir.
  function hideSubtitle(reason) {
    clearTimeout(hideTimer);
    if ($('subtitle').className !== 'hidden') {
      diag.lastHide = (reason || '?') + ' ' + (Date.now() - shownAt) + 'ms';
      renderDiag();
    }
    $('subtitle').className = 'hidden';
    $('subtitle-cover').className = 'hidden';
    hidePrevious();
  }

  // Bilgisayardan gelen "temizle": yazı okunacak kadar görünmediyse kalan süre dolunca kaldırılır.
  function onClear() {
    diag.clears++;
    renderDiag();
    var left = holdUntil - Date.now();
    if (left <= 0 || $('subtitle').className === 'hidden') return hideSubtitle('clear');
    clearTimeout(hideTimer);
    hideTimer = setTimeout(function () { hideSubtitle('clear-held'); }, left);
  }

  function hidePrevious() {
    clearTimeout(previousTimer);
    $('subtitle-prev').className = 'hidden';
  }

  // --- Ekranı çevir ---
  // Bilgisayar ekranın tamamını okuyup her yazı grubunun çevirisini yeriyle gönderir. Her çeviri kendi İngilizce
  // yazısını örter; yazı boyu o yazının satır yüksekliğinden seçilir, Türkçe uzun gelirse sığana kadar küçülür.

  var screenTimer = null;
  var SCREEN_PAD = 0.004;
  var SCREEN_MIN_FONT = 14;

  function showScreen(items, duration) {
    // Telefonun yan paneli açıkken telefonun üstüne eski kutular çizilmez (aynı çeviri iki kez görünüyordu).
    if (phonePanel) return;
    var host = $('screen');
    // "Ekran çevriliyor…" yazısı sonuçların üstünde kalmasın.
    hideSubtitle('screen');
    host.innerHTML = '';
    host.className = '';
    var width = window.innerWidth || 1920;
    var height = window.innerHeight || 1080;
    for (var i = 0; i < (items || []).length; i++) {
      var item = items[i];
      var box = validBox(item && item.box);
      if (!box || !item.text) continue;
      var el = document.createElement('div');
      el.className = item.paragraphs === true ? 'item paragraphs' : 'item';
      setTextWithButtons(el, item.text);
      var left = Math.max(0, box.left - SCREEN_PAD);
      var top = Math.max(0, box.top - SCREEN_PAD);
      var boxHeight = (box.bottom - box.top + 2 * SCREEN_PAD) * height;
      el.style.left = (left * 100) + '%';
      el.style.top = (top * 100) + '%';
      el.style.width = Math.max(80, (Math.min(1, box.right + SCREEN_PAD) - left) * width) + 'px';
      el.style.minHeight = Math.round(boxHeight) + 'px';
      var line = typeof item.line === 'number' && item.line > 0 ? item.line * height : box.bottom * height - box.top * height;
      var size = Math.max(SCREEN_MIN_FONT, Math.min(96, Math.round(line * 0.95)));
      el.style.fontSize = size + 'px';
      host.appendChild(el);
      // Türkçe çoğu zaman İngilizceden uzundur: kutu biraz uzayabilir, daha fazlası için yazı küçülür.
      var limit = Math.max(boxHeight * 1.5, line * 2.6);
      while (el.scrollHeight > limit && size > SCREEN_MIN_FONT) {
        size -= 2;
        el.style.fontSize = size + 'px';
      }
    }
    clearTimeout(screenTimer);
    screenTimer = setTimeout(hideScreen, duration || 20000);
  }

  function hideScreen() {
    clearTimeout(screenTimer);
    $('screen').className = 'hidden';
    $('screen').innerHTML = '';
  }

  // --- Ek alanlar ---
  // Bilgisayar altyazının yanında ekranın başka yazılarını da (görev yazısı, ipucu kutusu, telefon mesajı) sürekli okur ve
  // her alanın çevirisini "region" olayıyla gönderir: {id, text, box, line}. Çeviri İngilizce yazının tam üstünü örter;
  // altyazının yazı tipi, rengi ve kalınlığıyla yazılır, Türkçe uzun gelirse sığana kadar küçülür. Zemini altyazınınkinden
  // bir ton açık gridir. Boş "text" o alanın kutusunu, "region-clear" hepsini kaldırır. Ana altyazıya dokunulmaz.


  // Konum hem GameTranslator uygulamasından hem kumandanın oklarıyla ayarlanır. Kumandayla
  // seçilen konum, uygulamadaki ayar değişene kadar korunur (son değiştiren geçerlidir).
  function setBottom(percent) {
    bottomPercent = clampBottom(percent);
    layout();
  }

  // Yükseklik sınırı her yerde aynı: ekranın %2'si ile %88'i arası.
  function clampBottom(percent) {
    return Math.max(2, Math.min(88, Number(percent) || 0));
  }

  // Telefon/PC her bağlanışta aynı yüksekliği yeniden yollar. Gelen değer en son görülen sunucu değeriyle aynıysa
  // (ya da ilk kez geliyorsa) kumandayla seçilen yerel değer korunur; farklıysa ayar uygulamada değiştirilmiştir,
  // sunucu kazanır ve yerel değer silinir.
  function resolveBottom(server, lastServer, local) {
    var clamp = function (v) { return Math.max(2, Math.min(88, Number(v) || 0)); };
    var changed = lastServer !== null && lastServer !== undefined && Number(server) !== Number(lastServer);
    if (changed || local === null || local === undefined) return { bottom: clamp(server), lastServer: Number(server), local: null };
    return { bottom: clamp(local), lastServer: Number(server), local: Number(local) };
  }

  // Katman modu (Android TV; CouchSubs #473): HDMI'yı uygulama değil TV'nin kendi giriş ekranı çizer ve resmi çoğu TV'de
  // kenar taşmasıyla (overscan) %5'e kadar büyütür. İngilizce satırın yeri bilgisayarın gördüğü karedeki yeridir; ekranda
  // daha geniş ve kenara doğru kaymış durur. Örtü kareye göre çizilince İngilizce satırdan dar kalıyor, yazı yanlardan
  // görünüyordu. Katmanda kutu ekran ortasına göre büyütülür ve örtüye biraz ek pay verilir; uygulama içinde değişmez.
  var OVERLAY_ZOOM = 1.05;
  var OVERLAY_PAD = 0.01;

  function isOverlay() {
    return !!(document.body && document.body.classList && document.body.classList.contains('overlay'));
  }

  // Karedeki kutunun ekrandaki yeri: katmanda ekran ortasına göre büyütülmüş, uygulama içinde aynı.
  function screenBox(box, overlay) {
    if (!box || !overlay) return box;
    function at(value) { return Math.max(0, Math.min(1, 0.5 + (value - 0.5) * OVERLAY_ZOOM)); }
    return { left: at(box.left), top: at(box.top), right: at(box.right), bottom: at(box.bottom) };
  }

  // Altyazıyı seçilen yerleşime göre konumlar. İngilizce altyazının yeri bilinmiyorsa sabit yükseklik kullanılır.
  function layout() {
    var el = $('subtitle');
    var cover = $('subtitle-cover');
    var overlay = isOverlay();
    var box = placement === 'fixed' || !currentBox ? null : screenBox(currentBox, overlay);

    el.style.left = '4%';
    el.style.right = '4%';
    el.style.top = 'auto';
    el.style.bottom = Math.max(2, Math.min(88, bottomPercent)) + '%';
    el.style.transform = 'none';
    el.style.webkitTransform = 'none';
    cover.className = 'hidden';
    unfit();

    // Altyazı yokken veya kutu tanımlı değilken örtü tek başına kalmasın
    if (!box || el.className === 'hidden') return;

    var mode = placement;
    // Ekranın kenarında yer yoksa öbür yana geçilir.
    if (mode === 'below' && box.bottom > 0.88) mode = 'above';
    if (mode === 'above' && box.top < 0.12) mode = 'below';

    if (mode === 'cover' && currentSource) {
      fitToSource(el, cover, screenBox(currentSource, overlay));
    } else if (mode === 'cover') {
      // İngilizce altyazının tam üstünü örten koyu zemin
      var padX = 0.02 + (overlay ? OVERLAY_PAD : 0); // Yatayda %2 pay (katmanda %3)
      var padY = 0.015 + (overlay ? OVERLAY_PAD : 0); // Dikeyde %1.5 pay (katmanda %2.5)
      var cLeft = Math.max(0.01, box.left - padX);
      var cTop = Math.max(0.01, box.top - padY);
      var cRight = Math.min(0.99, box.right + padX);
      var cBottom = Math.min(0.99, box.bottom + padY);

      cover.style.left = (cLeft * 100).toFixed(2) + '%';
      cover.style.top = (cTop * 100).toFixed(2) + '%';
      cover.style.width = ((cRight - cLeft) * 100).toFixed(2) + '%';
      cover.style.height = ((cBottom - cTop) * 100).toFixed(2) + '%';
      cover.className = '';

      // Türkçe çeviri bu örtünün tam ortasına dikeyde oturur
      var centerBottom = (1.0 - (box.top + box.bottom) / 2.0) * 100.0;
      el.style.top = 'auto';
      el.style.bottom = Math.max(2, Math.min(92, centerBottom)).toFixed(2) + '%';
      el.style.transform = 'translateY(50%)';
      el.style.webkitTransform = 'translateY(50%)';
    } else if (mode === 'above') {
      // İngilizce yazının hemen üstünde (İngilizce yazıyı kapatmaz)
      cover.className = 'hidden';
      var aboveBottom = (1.0 - box.top) * 100.0 + 1.5;
      el.style.top = 'auto';
      el.style.bottom = Math.max(5, Math.min(94, aboveBottom)).toFixed(2) + '%';
      el.style.transform = 'none';
      el.style.webkitTransform = 'none';
    } else if (mode === 'below') {
      // İngilizce yazının hemen altında
      cover.className = 'hidden';
      var belowTop = box.bottom * 100.0 + 1.5;
      el.style.bottom = 'auto';
      el.style.top = Math.max(5, Math.min(94, belowTop)).toFixed(2) + '%';
      el.style.transform = 'none';
      el.style.webkitTransform = 'none';
    }
  }

  // Satırın ortası ekran ortasına yakınsa örtü ekran ortasına göre simetrik genişler: İngilizce yine tamamen örtülür,
  // çeviri ortada çıkar. İlk karede satırın yalnız bir kısmı okunduğunda çeviri sola kayıp sonra ortaya atlamaz.
  // Kenardaki yazı (konuşma balonu, köşe yazısı) olduğu yerde kalır.

  // Örtme modunda yazı boyu ayardaki boydur; satır uzunluğuna göre büyüyüp küçülmez (uzun çeviride zemin büyür).
  // Yalnız sarılmış yazı maxHeight'ı aşarsa küçülür; alt sınır ayardaki boyun 0,55 katı. Boylar tam sayıdır
  // (1.8.41'de ondalık sınırlarda arama bitmiyordu).

  // Çeviriyi oyunun altyazısının kapladığı alana sığdırır: aynı genişlikte sarılır, yazı boyu alana sığan en büyük
  // boydur (ayarlardaki boyun 0,6–1,6 katı arasında). Böylece çeviri oyunun altyazısıyla aynı yerde, aynı satır
  // düzeninde ve hemen hemen aynı boyda durur; zemin tek parçadır. En küçük boyda da sığmıyorsa zemin yazıya göre büyür.
  function fitToSource(el, cover, box) {
    // Katmanda örtüye ek pay (TV resmi hiç büyütmese de büyütülmüş kutu ile bu pay İngilizce satırı kaplar).
    var extra = isOverlay() ? OVERLAY_PAD : 0;
    var padX = 0.008 + extra, padY = 0.006 + extra;
    var left = Math.max(0, box.left - padX), right = Math.min(1, box.right + padX);
    var top = Math.max(0, box.top - padY), bottom = Math.min(1, box.bottom + padY);
    var span = coverSpan(left, right);
    left = span.left; right = span.right;
    // Çok dar altyazıda (tek sözcük) çeviri en az bu kadar yer bulur.
    var minWidth = 0.16;
    if (right - left < minWidth) {
      var center = (left + right) / 2;
      left = Math.max(0, center - minWidth / 2);
      right = Math.min(1, center + minWidth / 2);
    }
    // Zemin önce oyunun altyazısının yerine konur; ölçüler ondan alınır (yüzde ve piksel karışmasın).
    var place = function (l, t, r, b) {
      cover.style.left = (l * 100).toFixed(3) + '%';
      cover.style.top = (t * 100).toFixed(3) + '%';
      cover.style.width = ((r - l) * 100).toFixed(3) + '%';
      cover.style.height = ((b - t) * 100).toFixed(3) + '%';
    };
    place(left, top, right, bottom);
    // Oyunun altyazısı alttan hiç görünmesin: zemin tam opaktır.
    if (!fitted) coverBackground = cover.style.background;
    cover.style.background = 'rgb(10, 10, 12)';
    cover.className = '';
    var area = cover.getBoundingClientRect();
    var perX = area.width / (right - left), perY = area.height / (bottom - top);

    var text = $('subtitle-text');
    el.style.left = (left * 100).toFixed(3) + '%';
    el.style.right = ((1 - right) * 100).toFixed(3) + '%';
    el.style.bottom = 'auto';
    el.style.top = (((top + bottom) / 2) * 100).toFixed(3) + '%';
    el.style.transform = 'translateY(-50%)';
    el.style.webkitTransform = 'translateY(-50%)';
    text.style.padding = '0 6px';
    text.style.lineHeight = '1.2';

    // Boy sabittir (ayardaki boy); yazı sığmazsa aşağıda zemin büyür. Çok uzun paragraf ekranın %40'ını aşarsa küçülür.
    var base = baseFontSize || 46;
    var maxHeight = (window.innerHeight || document.documentElement.clientHeight || 1080) * 0.4;
    text.style.fontSize = coverFontSize(base, function (size) {
      text.style.fontSize = size + 'px';
      return text.getBoundingClientRect().height;
    }, maxHeight) + 'px';

    // Yazı en küçük boyda da taşıyorsa zemin onu da içine alacak kadar büyür (tek parça kalır).
    var rect = text.getBoundingClientRect();
    var growTop = Math.max(0, area.top - rect.top + 2) / perY, growBottom = Math.max(0, rect.bottom - area.bottom + 2) / perY;
    var growLeft = Math.max(0, area.left - rect.left + 2) / perX, growRight = Math.max(0, rect.right - area.right + 2) / perX;
    if (growTop || growBottom || growLeft || growRight)
      place(Math.max(0, left - growLeft), Math.max(0, top - growTop), Math.min(1, right + growRight), Math.min(1, bottom + growBottom));
    fitted = true;
  }

  // Sığdırma yerleşiminden çıkınca yazının ayarlardaki boyu ve boşlukları geri gelir.
  function unfit() {
    if (!fitted) return;
    fitted = false;
    var text = $('subtitle-text');
    $('subtitle-cover').style.background = coverBackground;
    text.style.padding = '';
    text.style.lineHeight = '';
    if (baseFontSize) text.style.fontSize = baseFontSize + 'px';
  }


  function applyStyle(style) {
    if (typeof style.regionBackground === 'number') regionBackground = Math.max(0, Math.min(100, style.regionBackground));
    if (typeof style.regionScale === 'number') regionScale = Math.max(70, Math.min(150, style.regionScale));
    if (typeof style.regionColor === 'string') regionColor = /^#[0-9A-Fa-f]{6}$/.test(style.regionColor) ? style.regionColor : '';
    if (style.fontSize) {
      baseFontSize = style.fontSize;
      $('subtitle-text').style.fontSize = style.fontSize + 'px';
      $('subtitle-prev-text').style.fontSize = Math.round(style.fontSize * 0.8) + 'px';
    }
    if (style.color) {
      $('subtitle-text').style.color = style.color;
      $('subtitle-prev-text').style.color = style.color;
    }
    if (PLACEMENTS[style.placement]) placement = style.placement;
    if (typeof style.speakerColor === 'string') speakerColor = style.speakerColor;
    setSpeakerColors(speakerColor && style.speakerColors instanceof Array ? style.speakerColors : []);
    if (typeof style.background === 'number') {
      var alpha = Math.max(0, Math.min(100, style.background)) / 100;
      $('subtitle-text').style.background = 'rgba(0, 0, 0, ' + alpha + ')';
      $('subtitle-prev-text').style.background = 'rgba(0, 0, 0, ' + (alpha * 0.83).toFixed(2) + ')';
      var coverEl = $('subtitle-cover');
      // Örtü İngilizce altyazıyı tamamen kapatmalı: %92 koyulukta beyaz yazı soluk da olsa seçiliyordu.
      if (coverEl) coverEl.style.background = 'rgb(10, 10, 12)';
    }
    if (typeof style.bold === 'boolean') {
      $('subtitle-text').style.fontWeight = style.bold ? '700' : '600';
      $('subtitle-prev-text').style.fontWeight = style.bold ? '700' : '600';
    }
    if (style.bottomPercent >= 0) {
      var stored = load('bottom'), storedServer = load('bottomServer');
      var resolved = resolveBottom(Number(style.bottomPercent), storedServer === null ? null : Number(storedServer),
        stored === null || stored === '' ? null : Number(stored));
      bottomPercent = resolved.bottom;
      save('bottomServer', resolved.lastServer);
      if (resolved.local === null) remove('bottom');
    }
    if (style.arabicFontUrl && server && !arabicFontLoaded && window.FontFace && document.fonts && document.fonts.add) {
      // Arapça yedek font: altyazı fontunda olmayan Arapça harfler bundan çizilir (Latin harfler etkilenmez).
      arabicFontLoaded = true;
      loadFont('GTArabic', "url('" + server + style.arabicFontUrl + "')");
    }
    if (typeof style.fontFamily === 'string') applyFont(style.fontFamily, style.fontUrl);
    layout();
  }

  // Altyazı fontu: bilgisayar kurulu fontun dosyasını fontUrl'den verir; dosya yoksa ad denenir, o da yoksa standart yazı.
  var fontKey = '';
  var standardFont = null;
  function applyFont(family, url) {
    var key = family + '|' + (url || '');
    if (key === fontKey) return;
    fontKey = key;
    var text = $('subtitle-text');
    var prev = $('subtitle-prev-text');
    if (standardFont === null) standardFont = window.getComputedStyle(text).fontFamily || 'sans-serif';
    var tag = document.getElementById('subtitle-font-face');
    if (!tag) {
      tag = document.createElement('style');
      tag.id = 'subtitle-font-face';
      document.head.appendChild(tag);
    }
    var name = '';
    if (url && server) {
      name = 'GTFont' + url.replace(/[^a-z0-9]/gi, '');
      var source = "url('" + server + url + "')";
      // Samsung (Tizen) varsayılan güvenlik politikası sayfaya eklenen <style> kuralını uygulamıyor (style-src 'self'):
      // font bu yüzden TV'de hiç değişmiyordu. FontFace bu kurala takılmaz; yoksa eski yola dönülür.
      if (window.FontFace && document.fonts && document.fonts.add) {
        tag.textContent = '';
        loadFont(name, source);
      } else {
        tag.textContent = "@font-face { font-family: '" + name + "'; src: " + source + "; font-weight: 100 900; }";
      }
    } else {
      tag.textContent = '';
      name = family.replace(/['"\\]/g, '');
    }
    var value = name ? "'" + name + "', 'GTArabic', " + standardFont : '';
    text.style.fontFamily = value;
    prev.style.fontFamily = value;
  }

  // Font indirilip sayfaya eklenir; inince yazı yeniden yerleştirilir (genişliği değişir). Hata tanı satırında görünür.
  function loadFont(name, source) {
    var face;
    try {
      face = new FontFace(name, source, { weight: '100 900' });
    } catch (err) {
      // Eski tarayıcılar kalınlık aralığını tanımaz
      try { face = new FontFace(name, source); } catch (err2) { noteError('font: ' + err2.message); return; }
    }
    face.load().then(function (loaded) {
      document.fonts.add(loaded);
      fontStatus = 'font ok';
      layout();
    }, function (err) {
      fontStatus = 'font hata';
      noteError('font: ' + (err && err.message ? err.message : err));
    });
  }
  var fontStatus = '';

  function nudgeSubtitle(step) {
    // Yer oyundaki altyazıya bağlıysa kumandayla taşınmaz.
    if (placement !== 'fixed') return;
    setBottom(bottomPercent + step);
    save('bottom', bottomPercent);
    // Nereye gittiği görülsün diye yazı yoksa örnek gösterilir.
    if ($('subtitle').className === 'hidden') showSubtitle(t('positionPreview'), 2500);
  }

  // --- GTA 6 duraklatma menüsü (1.0.32; kullanıcı katkısı, 2026-11-25) ---
  // Bilgisayar duraklatma menüsünü tanıyınca "menu" olayıyla üstteki sekmelerin ve haritanın kartlarının Türkçesini
  // gönderir, menü kapanınca "menu-clear". Çizim 1.0.23'tekinin aynısıdır (drawMenu ve yardımcıları); kendi katmanında
  // (#menu) ve bu bölümün içinde durur: telefonun, bildirimin ve öteki çizimlerin koduna dokunmaz. Menü açıkken
  // örttüğü yerdeki ek alan kutuları gizlenir (telefonun mesaj alanı hariç).
  var menuView = (function () {
    var PROMPT_CAP = 0.70;

    function hexAlpha(hex, alpha) {
      if (typeof hex !== 'string' || !/^#[0-9a-fA-F]{6}$/.test(hex)) return 'rgba(28, 28, 32, ' + alpha + ')';
      return 'rgba(' + parseInt(hex.substr(1, 2), 16) + ', ' + parseInt(hex.substr(3, 2), 16) + ', ' + parseInt(hex.substr(5, 2), 16) + ', ' + alpha + ')';
    }

    // Menünün örttüğü yerler (0..1): oradaki ek alan kutuları menü açıkken gizlenir.
    var phoneBlocks = [];

    function phoneRect(rect) {
      if (!rect || rect.length !== 4) return null;
      var x = Number(rect[0]), y = Number(rect[1]), w = Number(rect[2]), h = Number(rect[3]);
      if (isNaN(x) || isNaN(y) || isNaN(w) || isNaN(h) || w <= 0 || h <= 0) return null;
      var box = screenBox({ left: x, top: y, right: x + w, bottom: y + h }, isOverlay());
      return { x: box.left, y: box.top, w: box.right - box.left, h: box.bottom - box.top };
    }

    function phoneColor(value, fallback) {
      return typeof value === 'string' && /^#[0-9a-fA-F]{6}$/.test(value) ? value : fallback;
    }

    function phoneDiv(css) {
      var d = document.createElement('div');
      if (css) d.style.cssText = css;
      return d;
    }

    // Kişi resimleri bilgisayarın sunucusundan gelir ("/phone/<özet>.png"; eski sürüm data: adresi gönderirdi). Aynı

    // Kartın resimleri bilgisayarın sunucusundan gelir ("/menu/<özet>.png"). Aynı adresin <img>'i yeniden kullanılır:
    // her güncellemede yeniden yüklenip boş görünmesin (titreme).
    var phoneImages = {};
    var phoneImagesUsed = {};

    function phoneSrc(src) {
      if (typeof src !== 'string') return null;
      if (src.indexOf('data:image/png;base64,') === 0) return src;
      if (src.charAt(0) === '/' && src.indexOf('/menu/') === 0 && server) return server + src;
      return null;
    }

    function phoneImage(src, css) {
      var url = phoneSrc(src);
      if (!url) return null;
      var img = phoneImages[url];
      if (!img || phoneImagesUsed[url]) {
        img = document.createElement('img');
        img.src = url;
        if (!phoneImages[url]) phoneImages[url] = img;
      }
      phoneImagesUsed[url] = true;
      img.style.cssText = 'display:block;flex:none;' + (css || '');
      return img;
    }

    function phoneText(css, text) {
      var d = phoneDiv(css);
      d.textContent = text || '';
      return d;
    }

    var lastMenu = '';

    function showMenu(data) {
      if (!data) return hideMenu();
      // Aynı olay yeniden çizilmez.
      var json = JSON.stringify(data);
      if (json === lastMenu) return;
      lastMenu = json;
      var layer = $('menu');
      // Çizerken katman görünür olmalı: gizli (display: none) katmanda kartların genişliği ve yüksekliği sıfır ölçülür.
      layer.className = '';
      phoneBlocks = [];
      phoneImagesUsed = {};
      layer.innerHTML = '';
      drawMenu(layer, data);
      if (!layer.firstChild) layer.className = 'hidden';
      blockUnderMenuAll();
    }

    function hideMenu() {
      var layer = $('menu');
      layer.innerHTML = '';
      layer.className = 'hidden';
      phoneBlocks = [];
      lastMenu = '';
      phoneImages = {};
      phoneImagesUsed = {};
      blockUnderMenuAll();
    }

    // Ek alanların oyundaki yerleri (region olayının kutusu, kareye oranla): menünün örttüğü yerle bununla karşılaştırılır.
    var regionPlaces = {};

    function noteRegion(data) {
      var id = data && typeof data.id === 'string' ? data.id : '';
      if (!id) return;
      var box = data.text ? validBox(data.box) : null;
      if (box) regionPlaces[id] = box;
      else delete regionPlaces[id];
      blockUnderMenuAll();
    }

    function forgetRegions() {
      regionPlaces = {};
    }

    // Ek alan kutusu menünün örttüğü yerdeyse o sırada gizlenir. Telefonun mesaj alanına (phone_message) dokunulmaz.
    function blockUnderMenu(id, el) {
      if (id === 'phone_message') return;
      var box = regionPlaces[id];
      var hidden = false;
      for (var i = 0; box && i < phoneBlocks.length; i++) {
        var b = phoneBlocks[i];
        if (box.left < b.x + b.w && b.x < box.right && box.top < b.y + b.h && b.y < box.bottom) hidden = true;
      }
      el.style.visibility = hidden ? 'hidden' : '';
    }

    function blockUnderMenuAll() {
      for (var id in regionBoxes) {
        if (Object.prototype.hasOwnProperty.call(regionBoxes, id)) blockUnderMenu(id, regionBoxes[id]);
      }
    }

    // Bağlantı kısa süre içinde geri gelmezse menünün çevirisi de kalkar (altyazıyla aynı sürede).
    var dropTimer = null;

    function watchDrop(source) {
      source.addEventListener('error', function () {
        if (dropTimer === null) {
          dropTimer = setTimeout(function () {
            dropTimer = null;
            hideMenu();
          }, DROP_HIDE_MS);
        }
      });
      source.addEventListener('open', function () {
        clearTimeout(dropTimer);
        dropTimer = null;
      });
    }

    // --- GTA 6 duraklatma menüsü ---
    // Bilgisayar duraklatma menüsünü tanıyınca "phone" olayıyla kind "menu" gönderir: üstteki sekmelerin yeri, zemini, yazı
    // rengi ve Türkçesi (tabs) ve haritanın kartları (cards): sol üstteki görev kartı, imlecin yanındaki yer kartı ya da
    // etiketi (label). Sekmelerin Türkçesi İngilizcenin yerine, kendi zemin renginde bir kutuyla aynı yere yazılır; kartın
    // Türkçesi oyununkiyle aynı görünüşte (zemini bg, üst çizgisi border, üst başlığı head, resmi pic, adı title, satırları
    // rows: simgeli satır, büyük harfli satır ve sağa dayalı değeri) bir kart olarak hemen altına çizilir; altta yer yoksa
    // üstüne, o da olmazsa yanına. Kartın altındaki tuşların (prompts) Türkçesi İngilizcenin sağına yazılır. full: sekmeler
    // görünüyor (liste ve işaret görünümünde false).
    // Ana liste (sol panel: Map, Game, Store …): her satırın Türkçesi İngilizcenin yerinde, sola yaslı, aynı zeminde
    // (seçili satır açık zemin, koyu yazı). Kutu en az İngilizce yazı kadar geniştir; altındaki yazı görünmez.
    function menuList(layer, items, W, H) {
      // Satırların hepsi aynı boyda: okunan kutunun yüksekliği harflere göre değişir ("Game" kısa, "Help" uzun); ortancası alınır.
      var caps = [];
      for (var j = 0; j < items.length; j++) {
        var rj = phoneRect(items[j] && items[j].rect);
        if (rj) caps.push((Number(items[j].cap) || rj.h) * H);
      }
      caps.sort(function (a, b) { return a - b; });
      var cap = caps.length ? caps[Math.floor(caps.length / 2)] : 24;
      var pad = Math.round(cap * 0.35);
      for (var i = 0; i < items.length; i++) {
        var item = items[i];
        var r = phoneRect(item && item.rect);
        if (!r || !item.text) continue;
        var mid = (r.y + r.h / 2) * H;
        var d = phoneText('', item.text);
        d.className = 'menu-list';
        d.style.left = Math.round(r.x * W) + 'px';
        d.style.top = Math.round(mid - cap / 2 - pad) + 'px';
        d.style.height = Math.round(cap + pad * 2) + 'px';
        d.style.lineHeight = Math.round(cap + pad * 2) + 'px';
        d.style.minWidth = Math.round(r.w * W + pad) + 'px';
        d.style.paddingRight = Math.round(pad * 0.6) + 'px';
        d.style.background = phoneColor(item.bg, '#2b2939');
        d.style.color = phoneColor(item.fg, '#ffffff');
        d.style.fontSize = Math.max(12, Math.round(cap / 0.72)) + 'px';
        layer.appendChild(d);
      }
    }

    function drawMenu(layer, data) {
      var W = window.innerWidth || 1920;
      var H = window.innerHeight || 1080;
      // Menü açıkken ekranın sol ve orta bölümündeki ek alan kutuları gizlenir (bildirim alanı kartın satırlarını
      // çevirip kartın içine kutu koyuyordu); sağ alttaki yan yazı kalır. Sekmesiz görünümde yalnız kartların yeri gizlenir.
      var full = data.full !== false;
      if (full) phoneBlocks.push({ x: 0, y: 0, w: 0.75, h: 0.88 });
      menuTabs(layer, data.tabs || [], W, H);
      menuList(layer, data.list || [], W, H);
      // Oyunun kartlarının yeri önce ayrılır: bir kartın Türkçesi öteki kartın üstüne gelmesin.
      var cards = data.cards || [];
      var taken = [];
      var places = [];
      for (var c = 0; c < cards.length; c++) {
        var card = cards[c];
        var rect = phoneRect(card && card.rect);
        if (!rect || !(card.title || card.text || (card.rows && card.rows.length))) continue;
        var area = phoneRect(card.area) || rect;
        places.push({ card: card, rect: rect, area: area });
        taken.push(area);
      }
      for (var k = 0; k < places.length; k++) {
        var copy = placeMenuCard(layer, places[k], taken, full, W, H);
        taken.push(copy);
        if (!full) phoneBlocks.push(places[k].area, copy);
        menuPrompts(layer, places[k].card.prompts || [], W, H);
      }
    }

    // Sekmeler: oyununki gibi dar ve kalın yazıyla, İngilizcenin yerinde ve boyunda. Türkçe uzunsa kutu iki yana, komşu
    // sekmeye kadar olan boşluğun yarısı kadar genişler (ortası aynı kalır); yine sığmazsa yazı bütün sekmelerde birlikte
    // küçülür (sekmeler ayrı boylarda görünmesin).
    function menuTabs(layer, tabs, W, H) {
      var drawn = [];
      var shrink = 1;
      for (var i = 0; i < tabs.length; i++) {
        var tab = tabs[i];
        var r = phoneRect(tab && tab.rect);
        if (!r || !tab.text) continue;
        var before = phoneRect(tabs[i - 1] && tabs[i - 1].rect), after = phoneRect(tabs[i + 1] && tabs[i + 1].rect);
        // (en baştaki ve sondaki sekmenin yanında L1 / R1 simgesi var)
        var spare = Math.min(before ? (r.x - before.x - before.w) / 2 : 0.006, after ? (after.x - r.x - r.w) / 2 : 0.006);
        var room = (r.w + 2 * Math.max(0, spare)) * W;
        var cap = (Number(tab.cap) || r.h * 0.5) * H;
        var d = phoneText('', tab.text);
        d.className = 'menu-tab';
        d.style.left = Math.round((r.x + r.w / 2) * W) + 'px';
        d.style.top = Math.round(r.y * H) + 'px';
        d.style.height = Math.round(r.h * H) + 'px';
        d.style.lineHeight = Math.round(r.h * H) + 'px';
        d.style.background = phoneColor(tab.bg, '#0e1220');
        d.style.color = phoneColor(tab.fg, '#ffffff');
        var size = Math.max(12, Math.round(cap / PROMPT_CAP));
        d.style.fontSize = size + 'px';
        layer.appendChild(d);
        if (d.offsetWidth > room) shrink = Math.min(shrink, room / d.offsetWidth);
        drawn.push({ el: d, size: size, width: Math.round(r.w * W) });
      }
      for (var k = 0; k < drawn.length; k++) {
        // En az İngilizcenin kutusu kadar geniş: altındaki yazı görünmesin.
        drawn[k].el.style.minWidth = drawn[k].width + 'px';
        if (shrink < 1) drawn[k].el.style.fontSize = Math.max(12, Math.floor(drawn[k].size * Math.max(0.72, shrink))) + 'px';
      }
    }

    // Kartın altındaki tuşun Türkçesi: İngilizcenin sağında (yanındaki kişi simgesinden sonra), aynı satırda, oyununki gibi
    // beyaz ve koyu kenarlı.
    function menuPrompts(layer, prompts, W, H) {
      for (var i = 0; i < prompts.length; i++) {
        var r = phoneRect(prompts[i] && prompts[i].rect);
        if (!r || !prompts[i].text) continue;
        var d = phoneText('', prompts[i].text);
        d.className = 'menu-prompt';
        d.style.left = Math.round((r.x + r.w) * W + 0.0285 * W) + 'px';
        d.style.top = Math.round((r.y + r.h / 2) * H) + 'px';
        d.style.fontSize = Math.round(0.0172 * H / PROMPT_CAP) + 'px';
        layer.appendChild(d);
      }
    }

    // Kartın kopyası sırayla denenen yerlerden ilk sığana konur: altı, altı (onay kutuları iki sütun, yazısı biraz küçük),
    // üstü, imlecin öbür yanı (liste açıkken değil), kartın sağı. Kapladığı yer (0..1) döner.
    function placeMenuCard(layer, place, taken, full, W, H) {
      var rect = place.rect, area = place.area, card = place.card;
      var gap = 0.0083 * H;
      var cursor = rect.x > 0.4;
      var x = rect.x * W, w = rect.w * W;
      // (alt sınır: sağ alttaki tuş listesinin soluna yazılan Türkçe imlecin kartının altına kadar uzanır; alttaki hedef yazısı)
      var top = (full ? 0.0875 : 0.008) * H, bottom = (cursor ? 0.897 : 0.94) * H;
      var below = (area.y + area.h) * H + gap, above = rect.y * H - gap;
      var tries = [
        { x: x, w: w, at: below }, { x: x, w: w, at: below, columns: 2 }, { x: x, w: w, at: below, columns: 2, scale: 0.9 },
        { x: x, w: w, to: above }, { x: x, w: w, to: above, columns: 2, scale: 0.9 }
      ];
      if (card.label) tries = [{ x: x, w: w, at: below }, { x: x, w: w, to: above }];
      else if (cursor) {
        if (full) tries.push({ x: W - x - w, w: w, at: rect.y * H, slide: true }, { x: W - x - w, w: w, at: rect.y * H, slide: true, columns: 2, scale: 0.9 });
        var side = x + w + gap;
        tries.push({ x: side, w: W - side - 0.008 * W, at: rect.y * H, slide: true, from: 0.19 * H, until: 0.745 * H, columns: 1, scale: 0.9 });
      } else tries.push({ x: x + w + gap, w: w, at: rect.y * H, slide: true });
      var box = null, spot = null;
      for (var i = 0; i < tries.length; i++) {
        var t = tries[i];
        box = menuCard(card, t.w, W, H, t.scale || 1, t.columns || 1);
        box.style.left = Math.round(t.x) + 'px';
        layer.appendChild(box);
        var bw = box.offsetWidth, bh = box.offsetHeight;
        var from = Math.max(top, t.from || 0), until = Math.min(bottom, t.until || bottom);
        var y = t.to !== undefined ? t.to - bh : t.at;
        if (t.slide) {
          // Yandaki kopya kartla aynı hizada başlar; sığmazsa ya da dolu yere gelirse aşağı yukarı kayar.
          y = Math.max(from, Math.min(y, until - bh));
          for (var n = 0; n < taken.length; n++) {
            if (menuOverlaps(t.x, y, bw, bh, taken[n], W, H)) y = (taken[n].y + taken[n].h) * H + gap;
          }
        }
        spot = { x: t.x / W, y: y / H, w: bw / W, h: bh / H };
        var fits = y >= from - 1 && y + bh <= until + 1;
        for (var m = 0; m < taken.length && fits; m++) {
          if (menuOverlaps(t.x, y, bw, bh, taken[m], W, H)) fits = false;
        }
        if (fits) {
          box.style.top = Math.round(y) + 'px';
          return spot;
        }
        layer.removeChild(box);
      }
      // Hiçbir yere sığmadı: altına, ekranda kalacak kadar yukarıdan.
      box = menuCard(card, w, W, H, 0.85, 2);
      box.style.left = Math.round(x) + 'px';
      layer.appendChild(box);
      var last = Math.max(0, Math.min(below, 0.985 * H - box.offsetHeight));
      box.style.top = Math.round(last) + 'px';
      return { x: x / W, y: last / H, w: box.offsetWidth / W, h: box.offsetHeight / H };
    }

    function menuOverlaps(x, y, w, h, r, W, H) {
      return x < (r.x + r.w) * W - 1 && r.x * W < x + w - 1 && y < (r.y + r.h) * H - 1 && r.y * H < y + h - 1;
    }

    // Kartın kopyası, oyunun kartının ölçüleriyle (1080 satırda: kenar payı 20, resim 48, başlığın harfi 26, büyük harfli
    // satırın harfi 18, simgeli satırın yazısı 42 içeride).
    function menuCard(card, width, W, H, scale, columns) {
      var unit = H / 1080;
      var titleH = (Number(card.titleH) || 0.0267) * H * scale;
      var textSize = Math.max(12, Math.round((Number(card.textH) || 0.0244) * H * 0.93 * scale));
      var capsSize = Math.max(12, Math.round(17.5 * unit * scale / PROMPT_CAP));
      var box = phoneDiv('');
      box.className = 'menu-card';
      box.style.background = card.bg ? hexAlpha(card.bg, 0.95) : '';
      if (card.label) {
        box.style.minWidth = Math.round(width) + 'px';
        box.style.padding = Math.round(13 * unit) + 'px ' + Math.round(20 * unit) + 'px';
        var label = phoneText('', (card.rows && card.rows[0] && card.rows[0].text) || card.text);
        label.className = 'menu-card-text';
        label.style.whiteSpace = 'nowrap';
        label.style.fontSize = textSize + 'px';
        box.appendChild(label);
        return box;
      }
      box.style.width = Math.round(width) + 'px';
      box.style.padding = Math.round(12 * unit) + 'px ' + Math.round(20 * unit) + 'px ' + Math.round(16 * unit) + 'px';
      // Eski bilgisayar sürümünde çizginin rengi hep gelirdi; yenisinde çizgisiz kart (dükkân) çizgisizdir.
      if (card.border || !card.rows) box.style.borderTop = Math.max(2, Math.round((Number(card.borderH) || 0.0037) * H)) + 'px solid ' + phoneColor(card.border, '#fd87b0');
      if (card.head) {
        var head = phoneText('', card.head);
        head.className = 'menu-card-caps';
        head.style.fontSize = capsSize + 'px';
        head.style.margin = Math.round(4 * unit) + 'px 0 ' + Math.round(8 * unit) + 'px';
        box.appendChild(head);
      }
      if (card.title) {
        var bar = phoneDiv('display:flex;align-items:center;margin-bottom:' + Math.round(7 * unit * scale) + 'px;');
        var size = Math.round(48 * unit * scale);
        var pic = phoneImage(card.pic, 'width:' + size + 'px;height:' + size + 'px;object-fit:cover;margin-right:' + Math.round(10 * unit) + 'px;');
        if (pic) bar.appendChild(pic);
        else bar.style.marginTop = Math.round(4 * unit) + 'px';
        var title = phoneText('', card.title);
        title.className = 'menu-card-title';
        title.style.fontSize = Math.round(titleH * 0.9 / PROMPT_CAP) + 'px';
        bar.appendChild(title);
        box.appendChild(bar);
      }
      var rows = card.rows || (card.text ? [{ text: card.text }] : []);
      // Kısa onay satırları (alışveriş listesi) iki sütuna bölünür: kopya kısalır.
      var group = null;
      for (var i = 0; i < rows.length; i++) {
        var row = rows[i];
        var short = columns > 1 && row.icon && !row.caps && !row.value && String(row.text || '').length <= 22;
        var line = menuRow(row, textSize, capsSize, unit, scale, i > 0 && rows[i - 1].caps && row.caps && (row.value || row.valuePic));
        if (!short) {
          group = null;
          box.appendChild(line);
          continue;
        }
        if (!group) {
          group = phoneDiv('display:flex;flex-wrap:wrap;');
          box.appendChild(group);
        }
        line.style.width = '50%';
        line.style.boxSizing = 'border-box';
        group.appendChild(line);
      }
      return box;
    }

    // Kartın bir satırı: solunda simgesi (varsa), yazısı ve sağa dayalı değeri (yazı ya da oyundaki simgelerin resmi).
    function menuRow(row, textSize, capsSize, unit, scale, ruled) {
      var line = phoneDiv('display:flex;align-items:' + (row.caps ? 'center' : 'flex-start') + ';margin:' + Math.round((row.caps ? 5 : 3) * unit) + 'px 0;');
      if (ruled) {
        line.style.borderTop = '1px solid rgba(255,255,255,0.13)';
        line.style.paddingTop = Math.round(7 * unit) + 'px';
      }
      if (row.icon) {
        var tall = Math.round(Math.min((Number(row.iconH) || 0.027) * 1080, 34) * unit * scale);
        var holder = phoneDiv('flex:none;display:flex;align-items:center;justify-content:center;width:' + Math.round(34 * unit * scale) +
          'px;margin-right:' + Math.round(9 * unit) + 'px;height:' + Math.round((row.caps ? capsSize * 1.15 : textSize * 1.3)) + 'px;');
        var icon = phoneImage(row.icon, 'height:' + tall + 'px;width:auto;max-width:none;');
        if (icon) holder.appendChild(icon);
        line.appendChild(holder);
      }
      var text = phoneText('min-width:0;font-size:' + (row.caps ? capsSize : textSize) + 'px;', row.text);
      text.className = row.caps ? 'menu-card-caps' : 'menu-card-text';
      line.appendChild(text);
      if (row.value) {
        var value = phoneText('font-size:' + capsSize + 'px;color:' + phoneColor(row.valueFg, '#ffffff') + ';', row.value);
        value.className = 'menu-card-caps menu-card-value';
        line.appendChild(value);
      } else if (row.valuePic) {
        var picture = phoneImage(row.valuePic, 'margin-left:auto;height:' + Math.round((Number(row.valueH) || 0.02) * 1080 * unit * scale) + 'px;width:auto;');
        if (picture) line.appendChild(picture);
      }
      return line;
    }

    return { show: showMenu, hide: hideMenu, noteRegion: noteRegion, forgetRegions: forgetRegions, watchDrop: watchDrop };
  })();

  // --- Sunucu bağlantısı (Server-Sent Events) ---

  function onEvent(name, handler) {
    eventSource.addEventListener(name, function (e) {
      lastEventAt = Date.now();
      var data;
      try {
        data = JSON.parse(e.data);
      } catch (err) {
        noteError(name + ': bad json');
        return;
      }
      try {
        handler(data);
      } catch (err) {
        noteError(name + ': ' + err.message);
      }
    });
  }

  // --- Bağlantının sağlığı ---
  // Yeniden bağlanma EventSource'un kendi denemesine bırakılmaz: webOS'un eski tarayıcısı hatadan sonra akışı kapatıp
  // (CLOSED) bir daha denemeyebiliyor, deneyince de sabit aralıkla deniyor. Her hatada akış kapatılır ve artan aralıkla
  // (1, 2, 4, 8, 16, en çok 30 sn; ağ yüklenmesin diye ±%20 oynar) yeniden kurulur; bağlanınca aralık sıfırlanır.
  // Sunucu 15 sn'de bir "ping" olayı gönderir (SubtitleFrames.ping): ping görülen bağlantıda STALL_MS boyunca hiçbir olay
  // gelmezse bağlantı yarı açık sayılır (TV'nin Wi-Fi'ı uyudu, modem yeniden başladı; akış "açık" görünür ama veri
  // gelmez) ve yeniden kurulur. Ping göndermeyen eski sunucuda bu denetim kapalı kalır.
  var RECONNECT_MIN_MS = 1000;
  var RECONNECT_MAX_MS = 30000;
  var STALL_MS = 45000;

  /** [attempt]. denemeden önce beklenecek süre (ms); [random] 0–1 arası (Math.random). */
  function backoffDelay(attempt, random) {
    var base = Math.min(RECONNECT_MAX_MS, RECONNECT_MIN_MS * Math.pow(2, Math.max(0, attempt)));
    return Math.round(base * (0.8 + 0.4 * random));
  }

  /** Bağlantı yarı açık mı: ping görülmüş ve son olaydan beri STALL_MS geçmiş. */
  function isStalled(now, lastEvent, pingSeen) {
    return pingSeen === true && now - lastEvent > STALL_MS;
  }

  var reconnectAttempt = 0;
  var reconnectTimer = null;
  var lastEventAt = 0;
  var pingSeen = false;
  var stallWatch = null;

  function scheduleReconnect() {
    if (reconnectTimer !== null || !server) return;
    var delay = backoffDelay(reconnectAttempt, Math.random());
    reconnectAttempt++;
    diag.retries++;
    renderDiag();
    reconnectTimer = setTimeout(function () {
      reconnectTimer = null;
      if (!isOpen() && server) connect(server);
    }, delay);
  }

  /** Bağlantı yoksa beklemeden (aralık sıfırlanarak) yeniden kurar. */
  function reconnectNow() {
    if (!server || isOpen() || demoRunning()) return;
    clearTimeout(reconnectTimer);
    reconnectTimer = null;
    reconnectAttempt = 0;
    connect(server);
  }

  function watchStall() {
    if (stallWatch !== null) return;
    stallWatch = setInterval(function () {
      if (!isOpen() || !isStalled(Date.now(), lastEventAt, pingSeen)) return;
      diag.stalls++;
      dropped();
    }, 5000);
  }

  // Akış koptu (hata ya da yarı açık): kapatılır, kısa sürede geri gelmezse ekrandaki yazı silinir, yeniden kurulur.
  function dropped() {
    if (eventSource) eventSource.close();
    diag.drops++;
    renderDiag();
    // Bağlantı kısa süre içinde geri gelmezse eski altyazı ekranda asılı kalmasın. Bir anlık kopma yazıyı silmez.
    if (dropTimer === null) {
      dropTimer = setTimeout(function () {
        dropTimer = null;
        hideSubtitle('drop');
        hideScreen();
      }, DROP_HIDE_MS);
    }
    setStatus('st-conn', t('reconnecting'), 'bad');
    scheduleReconnect();
    // Bilgisayarın adresi değişmiş olabilir.
    noteFailure();
  }

  function connect(address) {
    if (demoRunning()) stopDemo();
    if (eventSource) eventSource.close();
    clearTimeout(reconnectTimer);
    reconnectTimer = null;
    if (address !== server) {
      failures = 0;
      serverActive = false;
    }
    lastSubtitleAt = Date.now();
    server = address;
    $('waiting').className = 'hidden';
    setStatus('st-server', address);
    if (!window.EventSource) {
      setStatus('st-conn', t('noEventSource'), 'bad');
      return;
    }
    setStatus('st-conn', t('connecting'), 'muted');
    // Sürüm bildirilir: bilgisayar uygulaması profilin yeni çizimlerini tanımayan eski TV uygulamasını uyarır (1.0.17+).
    eventSource = new EventSource(address + '/events?app=' + encodeURIComponent(APP_VERSION));
    pingSeen = false;
    lastEventAt = Date.now();
    var source = eventSource;
    eventSource.onopen = function () {
      failures = 0;
      reconnectAttempt = 0;
      lastEventAt = Date.now();
      watchStall();
      cancelScan();
      watchIdle();
      clearTimeout(dropTimer);
      dropTimer = null;
      setStatus('st-conn', t('connected'), 'ok');
    };
    eventSource.onerror = function () {
      // Eski akışın geç gelen hatası yenisini kapatmasın.
      if (source !== eventSource) return;
      dropped();
    };
    onEvent('ping', function () { pingSeen = true; });
    onEvent('subtitle', function (data) {
      diag.subtitles++;
      lastSubtitleAt = Date.now();
      renderDiag();
      if (data.text) showSubtitle(data.text, data.duration, data.box, data.paragraphs === true, data.source, data.line);
    });
    onEvent('clear', onClear);
    onEvent('screen', function (data) { showScreen(data.items, data.duration); });
    onEvent('screen-clear', hideScreen);
    onEvent('region', showRegion);
    onEvent('region-clear', function () { hideRegions(); hideChat(); hidePhone(); hideHints(); });
    onEvent('chat', showChat);
    onEvent('phone', showPhone);
    onEvent('hints', showHints);
    // GTA 6 duraklatma menüsü (1.0.32): sekmelerin ve haritanın kartlarının Türkçesi; menünün altındaki ek alan kutuları gizlenir.
    onEvent('menu', menuView.show);
    onEvent('menu-clear', menuView.hide);
    onEvent('region', menuView.noteRegion);
    onEvent('region-clear', menuView.forgetRegions);
    menuView.watchDrop(eventSource);
    // Oyun profili (Faz 3): etkin profil ve alanları; profilin yeni çizimleri (telefon, bildirim, sayfa) buna göre açılır.
    onEvent('profile', function (data) { activeProfile = data && data.id ? data : null; });
    onEvent('style', applyStyle);
    onEvent('speakers', setGameSpeakerColors);
    onEvent('speech', function (data) { if (data.url) playSpeech(server + data.url); });
    onEvent('speech-stop', stopSpeech);
  }

  // --- Türkçe dublaj ---
  // Bilgisayar her cümleyi seslendirip adresini gönderir; TV oyunun sesiyle birlikte çalar. Bilgisayar sıradakini
  // bu ses bitince gönderir; yine de üst üste gelirse eskisi kesilir.

  var speech = null;

  function playSpeech(url) {
    stopSpeech();
    try {
      speech = new Audio(url);
      var played = speech.play();
      if (played && played.catch) played.catch(function () { speech = null; });
    } catch (e) {
      speech = null;
    }
  }

  function stopSpeech() {
    if (!speech) return;
    try { speech.pause(); } catch (e) { /* yok */ }
    speech = null;
  }

  // --- Bilgisayarı ağda bulma ---
  // Bilgisayar TV uygulamasını açamıyorsa adres gelmez; kayıtlı adres de eskiyebilir (bilgisayarın IP'si değişti).
  // Uygulama o zaman ağı tarar: TV'nin kendi ağını (adresini söyleyebiliyorsa) ve kayıtlı adresin ağını. Kayıtlı adres
  // art arda FAILS_BEFORE_SCAN kez yanıt vermezse tarama kısa süre içinde başlar (CouchSubs aff58ea). LG webOS'ta
  // platform.localAddress yoktu; tarama hiç başlamıyor, TV eski adreste sonsuza dek bekliyordu.

  var SERVER_PORT = 8787;
  var SCAN_PARALLEL = 24;
  var SCAN_TIMEOUT_MS = 1200;
  var SCAN_PAUSE_MS = 30000;
  var SCAN_SOON_MS = 3000;
  var FAILS_BEFORE_SCAN = 3;
  var scanTimer = null;
  var scanDue = 0;
  var scanning = false;
  var failures = 0;
  // Ağda birden çok GameTranslator olabilir (bilgisayardaki uygulama açık dururken telefonla çeviri): TV ilk bulduğuna
  // bağlanıp altyazısız kalıyordu. Sunucu /hello yanıtında "active" (çeviri çalışıyor) bildirir; bağlı sunucu çeviri
  // yapmıyor ve bir süredir altyazı gelmiyorsa ağ yeniden taranır, çeviri yapan başka sunucuya geçilir.
  var IDLE_RESCAN_MS = 30000;
  var serverActive = false;
  var lastSubtitleAt = 0;
  var idleTimer = null;

  function isOpen() { return !!eventSource && eventSource.readyState === 1; }

  function watchIdle() {
    if (idleTimer !== null) return;
    idleTimer = setInterval(function () {
      if (!isOpen() || scanning || Date.now() - lastSubtitleAt < IDLE_RESCAN_MS) return;
      var current = server;
      probe(current, function (ok, active) {
        if (current !== server) return;
        serverActive = ok && active;
        if (!serverActive && isOpen()) scanForServer();
      });
    }, IDLE_RESCAN_MS);
  }

  // Bekleyen tarama daha erken başlayacaksa korunur; EventSource birkaç saniyede bir yeniden denediği için sayaç
  // baştan kurulursa tarama hiç başlamazdı.
  function scheduleScan(delay) {
    if (scanning) return;
    if (delay === undefined) delay = SCAN_PAUSE_MS;
    var due = Date.now() + delay;
    if (scanTimer !== null && scanDue <= due) return;
    clearTimeout(scanTimer);
    scanDue = due;
    scanTimer = setTimeout(function () {
      scanTimer = null;
      scanForServer();
    }, delay);
  }

  function cancelScan() {
    clearTimeout(scanTimer);
    scanTimer = null;
  }

  // Bağlantı hatası: kayıtlı adres art arda birkaç kez yanıt vermediyse ağ hemen taranır, yoksa bir süre beklenir.
  function noteFailure() {
    failures++;
    scheduleScan(failures >= FAILS_BEFORE_SCAN ? SCAN_SOON_MS : SCAN_PAUSE_MS);
  }

  function subnetOf(address) {
    var match = /^(?:https?:\/\/)?(\d+\.\d+\.\d+)\.\d+(?::\d+)?\/?$/.exec(address || '');
    // Bağlı olmayan ağ arabirimi 0.0.0.0 bildirir; kendi kendine atanmış (169.254) ve yerel (127) adresler de taranmaz.
    if (!match || /^(0\.0\.0|127\.|169\.254\.)/.test(match[1] + '.')) return null;
    return match[1];
  }

  // Taranacak ağlar: TV'nin kendi ağı, sonra kayıtlı adresin ağı (aynıysa bir kez); ikisi de yoksa 192.168.1.
  function scanSubnets(done) {
    var fromServer = subnetOf(server || load('server'));
    function finish(ip) {
      var list = [];
      var own = subnetOf(ip);
      if (own) list.push(own);
      if (fromServer && fromServer !== own) list.push(fromServer);
      if (!list.length) list.push('192.168.1');
      done(list);
    }
    if (!platform.localAddress) return finish(null);
    var answered = false;
    function once(ip) {
      if (answered) return;
      answered = true;
      finish(ip);
    }
    // Adresi soran servis yanıt vermezse tarama kayıtlı adresin ağıyla sürer.
    setTimeout(function () { once(null); }, 3000);
    try {
      platform.localAddress(once);
    } catch (e) {
      once(null);
    }
  }

  function probe(address, done) {
    var request = new XMLHttpRequest();
    var finished = false;
    function finish(ok, active) {
      if (finished) return;
      finished = true;
      done(ok, ok && active === true);
    }
    request.onload = function () {
      var body = (request.responseText || '').toLowerCase();
      finish(request.status === 200 && (body.indexOf('gametranslator') >= 0 || body.indexOf('gametrans') >= 0 || body.indexOf('couchsubs') >= 0),
        /"active"\s*:\s*true/.test(body));
    };
    request.onerror = function () { finish(false); };
    request.ontimeout = function () { finish(false); };
    try {
      request.open('GET', address + '/hello');
      request.timeout = SCAN_TIMEOUT_MS;
      request.send();
    } catch (e) {
      finish(false);
    }
  }

  function scanForServer() {
    if (scanning) return;
    cancelScan();
    scanning = true;
    scanSubnets(function (subnets) {
      var addresses = [];
      for (var s = 0; s < subnets.length; s++) {
        for (var host = 1; host <= 254; host++) addresses.push('http://' + subnets[s] + '.' + host + ':' + SERVER_PORT);
      }
      var next = 0, pending = 0, found = false, fallback = null;
      function use(address, active) {
        // Bulunan adres kaydedilir: TV bir sonraki açılışta eski adrese takılmasın.
        save('server', address);
        // Aynı bilgisayara bağlıysa dokunulmaz; akış kapalıysa (koptu, yeniden kurulmayı bekliyor) hemen kurulur.
        if (address !== server || !isOpen()) connect(address);
        serverActive = active;
      }
      function pump() {
        while (!found && pending < SCAN_PARALLEL && next < addresses.length) {
          pending++;
          tryAddress(addresses[next++]);
        }
        if (!found && !pending && next >= addresses.length) {
          scanning = false;
          // Çeviri yapan yok: bağlı değilsek bulunan (bekleyen) sunucuya bağlanılır; o da yoksa bir süre sonra yeniden.
          if (fallback && !isOpen()) use(fallback, false);
          else if (!isOpen()) scheduleScan();
        }
      }
      function tryAddress(address) {
        probe(address, function (ok, active) {
          pending--;
          if (found) return;
          if (!ok) return pump();
          // Çeviri yapmayan sunucu (ör. açık duran bilgisayar uygulaması) yedekte bekler; tarama çeviri yapanı arar.
          if (!active) {
            if (!fallback || address === server) fallback = address;
            return pump();
          }
          found = true;
          scanning = false;
          use(address, true);
        });
      }
      pump();
    });
  }

  // --- Demo ---
  // Mağaza incelemesi ve ilk kez açanlar için: PS5 ve bilgisayar olmadan örnek altyazılar gösterilir.

  var DEMO_LINES = [
    'Buraya ayıracak vaktimiz yok.',
    'MİRA: Kapı daha fazla dayanmayacak!',
    'Yakın dur. İlerideki yol tehlikeli.',
    'Bekle! Sen de kimsin?',
    'Bu iş henüz bitmedi.'
  ];
  var DEMO_LINE_MS = 3200;
  var DEMO_GAP_MS = 700;
  var demoTimer = null;
  var demoIndex = 0;

  function demoRunning() { return demoTimer !== null; }

  function nextDemoLine() {
    showSubtitle(DEMO_LINES[demoIndex], DEMO_LINE_MS);
    demoIndex = (demoIndex + 1) % DEMO_LINES.length;
    demoTimer = setTimeout(nextDemoLine, DEMO_LINE_MS + DEMO_GAP_MS);
  }

  function startDemo() {
    if (demoRunning()) return;
    hidePanel();
    $('waiting').className = 'hidden';
    $('demo-badge').className = '';
    demoIndex = 0;
    nextDemoLine();
  }

  function stopDemo() {
    clearTimeout(demoTimer);
    demoTimer = null;
    hideSubtitle('demo');
    $('demo-badge').className = 'hidden';
    // Uygulamaya bağlı değilse bekleme ekranına dönülür.
    if (!server) $('waiting').className = '';
  }

  // Geri tuşu: önce demo ya da panel kapanır; giriş ekranında TV'nin ana ekranına dönülür.
  function goBack() {
    if (demoRunning()) return stopDemo();
    if ($('panel').className !== 'hidden') return hidePanel();
    platform.exit();
  }

  // --- Panel ve kumanda ---

  // "1–4: HDMI girişi · 0: …" satırını tuş başına bir satıra böler; tuş adı vurgu renginde.
  function formatKeys() {
    var el = $('keys');
    var parts = el.textContent.split(' · ');
    el.innerHTML = '';
    for (var i = 0; i < parts.length; i++) {
      var colon = parts[i].indexOf(':');
      var row = document.createElement('div');
      row.className = 'key';
      var key = document.createElement('b');
      key.textContent = colon > 0 ? parts[i].slice(0, colon) : '';
      row.appendChild(key);
      row.appendChild(document.createTextNode(colon > 0 ? parts[i].slice(colon + 1).trim() : parts[i]));
      el.appendChild(row);
    }
  }

  // Panel açıkken bekleme kutusu kapanır: ikisi üst üste binince yazılar okunmuyor.
  function showPanel(autoHide) {
    $('waiting').className = 'hidden';
    $('panel').className = '';
    clearTimeout(panelTimer);
    if (autoHide) panelTimer = setTimeout(hidePanel, 8000);
  }

  function hidePanel() {
    $('panel').className = 'hidden';
    if (!server && !demoRunning()) $('waiting').className = '';
  }

  function togglePanel() {
    if ($('panel').className === 'hidden') showPanel(false); else hidePanel();
  }

  // Sayı tuşu olmayan kumandalar için: panel açıkken sol ve sağ HDMI girişini değiştirir.
  function stepHdmi(step) {
    hdmiPort = (hdmiPort + step + 3) % 4 + 1;
    save('hdmi', hdmiPort);
    showHdmi(hdmiPort);
    showPanel(true);
  }

  document.addEventListener('keydown', function (e) {
    var code = e.keyCode;
    if (code === 48) { // 0: elle seçimi unut, konsolu yeniden ara
      save('hdmi', '');
      autoSelectConsole(function () {
        setStatus('st-hdmi', hdmiPort + ' (' + t('consoleNotFound') + ')', 'bad');
      });
      showPanel(true);
    } else if (code >= 49 && code <= 52) { // 1–4
      hdmiPort = code - 48;
      save('hdmi', hdmiPort);
      showHdmi(hdmiPort);
      showPanel(true);
    } else if (code === KEY.RED) {
      showSubtitle(t('localTest'), 4000);
    } else if (code === KEY.GREEN) {
      togglePanel();
    } else if (code === KEY.BLUE) {
      if (demoRunning()) stopDemo(); else startDemo();
    } else if (code === KEY.OK && $('waiting').className !== 'hidden') {
      startDemo();
    } else if (code === KEY.OK && !demoRunning()) {
      togglePanel();
    } else if ((code === KEY.LEFT || code === KEY.RIGHT) && $('panel').className !== 'hidden') {
      stepHdmi(code === KEY.RIGHT ? 1 : -1);
    } else if (code === KEY.BACK) {
      goBack();
      e.preventDefault();
    } else if (code === KEY.UP || code === KEY.DOWN) {
      nudgeSubtitle(code === KEY.UP ? 3 : -3);
      e.preventDefault();
    }
  });

  // Uygulama zaten açıkken yeniden başlatılırsa (ör. GameTranslator onu öne getirdiğinde) parametreler burada gelir.
  platform.onRelaunch(function (raw) { applyParams(parseParams(raw)); });

  platform.init();
  window.applyI18n();
  formatKeys();
  var savedBottom = load('bottom') || load('appBottom');
  if (savedBottom) setBottom(Number(savedBottom));
  showHdmi(hdmiPort);
  // Konsol bulunamazsa panel açık kalır: kullanıcı 1–4 (ya da sol/sağ) ile girişi seçer, seçim kaydedilir.
  if (!savedPort) autoSelectConsole(function () {
    setStatus('st-hdmi', hdmiPort + ' (' + t('consoleNotFound') + ')', 'bad');
    showPanel(true);
  });

  $('app-version').textContent = APP_VERSION;
  renderDiag();
  var initial = parseParams(platform.launchParams());
  var address = initial.server || load('server') || config.server;
  applyParams(initial);
  if (!server) {
    if (address) connect(address); else $('waiting').className = '';
  }
  if (!server) scanForServer();
  // Bekleme ekranı açıksa panel kendiliğinden açılmaz; yeşil tuşla açılabilir.
  if (server) showPanel(true); else hidePanel();
})();
