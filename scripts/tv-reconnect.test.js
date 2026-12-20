// SPDX-License-Identifier: AGPL-3.0-only
// TV uygulamasının bağlantısı: kopunca artan aralıkla yeniden kurulur, bağlanınca aralık sıfırlanır, ping gören akış
// sessiz kalırsa (yarı açık bağlantı) kapatılıp yeniden kurulur. node --test scripts/tv-reconnect.test.js
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', 'tv/webos/app.js'), 'utf8');

/** app.js'ten [from] ile [to] arasındaki bölüm. */
function slice(from, to) {
  const start = source.indexOf(from);
  const end = source.indexOf(to, start);
  assert.ok(start > 0 && end > start, `bölüm bulunamadı: ${from}`);
  return source.slice(start, end);
}

/** Sahte saat: setTimeout / setInterval / Date.now, elle ilerletilir. */
function clock() {
  let now = 1_000_000;
  let id = 0;
  const timers = new Map();
  return {
    Date: { now: () => now },
    setTimeout(fn, ms) { timers.set(++id, { fn, at: now + ms }); return id; },
    setInterval(fn, ms) { timers.set(++id, { fn, at: now + ms, every: ms }); return id; },
    clearTimeout(handle) { timers.delete(handle); },
    clearInterval(handle) { timers.delete(handle); },
    /** Saati [ms] ilerletir, zamanı gelen sayaçları sırayla çalıştırır. */
    advance(ms) {
      const until = now + ms;
      for (;;) {
        let next = null;
        for (const [key, timer] of timers) if (timer.at <= until && (!next || timer.at < next[1].at)) next = [key, timer];
        if (!next) break;
        const [key, timer] = next;
        now = timer.at;
        if (timer.every) timer.at += timer.every;
        else timers.delete(key);
        timer.fn();
      }
      now = until;
    },
    pending: () => [...timers.values()].filter(timer => !timer.every).map(timer => timer.at - now),
  };
}

/** Bağlantı bölümü sahte EventSource ve sahte saatle çalıştırılır. */
function harness({ random = 0.5 } = {}) {
  const time = clock();
  const sources = [];
  class FakeEventSource {
    constructor(url) {
      this.url = url;
      this.readyState = 0;
      this.listeners = {};
      sources.push(this);
    }
    addEventListener(name, fn) { (this.listeners[name] = this.listeners[name] || []).push(fn); }
    close() { this.readyState = 2; }
    open() { this.readyState = 1; this.onopen && this.onopen(); }
    fail() { this.onerror && this.onerror(); }
    emit(name, data = '{}') { (this.listeners[name] || []).forEach(fn => fn({ data })); }
  }
  const calls = { failures: 0, hidden: 0 };
  const context = {
    window: { EventSource: FakeEventSource },
    EventSource: FakeEventSource,
    Math: Object.assign(Object.create(Math), { random: () => random }),
    Date: time.Date,
    setTimeout: time.setTimeout,
    setInterval: time.setInterval,
    clearTimeout: time.clearTimeout,
    clearInterval: time.clearInterval,
  };
  const prelude = `
    var server = null, eventSource = null, failures = 0, serverActive = false, lastSubtitleAt = 0, dropTimer = null;
    var DROP_HIDE_MS = 6000;
    var diag = { drops: 0, retries: 0, stalls: 0, subtitles: 0 };
    var status = '';
    function renderDiag() {}
    function noteError() {}
    function setStatus(id, text) { if (id === 'st-conn') status = text; }
    function t(key) { return key; }
    function $() { return { className: '' }; }
    function hideSubtitle() { calls.hidden++; }
    function hideScreen() {}
    function noteFailure() { calls.failures++; }
    function cancelScan() {}
    function watchIdle() {}
    function demoRunning() { return false; }
    // TV 1.0.33: sürüm bildirimi, menü/telefon/sohbet/ipucu çizimleri ve oyun profili.
    var APP_VERSION = 'test';
    var activeProfile = null;
    var menuView = { show: function () {}, hide: function () {}, noteRegion: function () {}, forgetRegions: function () {},
      watchDrop: function () {} };
    function hideChat() {}
    function hidePhone() {}
    function hideHints() {}
    function setGameSpeakerColors() {}
    function showChat() {}
    function showPhone() {}
    function showHints() {}
    function stopDemo() {}
    function showSubtitle() {}
    function onClear() {}
    function showScreen() {}
    function showRegion() {}
    function hideRegions() {}
    function applyStyle() {}
    function playSpeech() {}
    function stopSpeech() {}
    function isOpen() { return !!eventSource && eventSource.readyState === 1; }
  `;
  context.calls = calls;
  vm.runInNewContext(prelude + slice('  function onEvent(name, handler)', '  // --- Türkçe dublaj ---') +
    '\nthis.api = { connect: connect, reconnectNow: reconnectNow, backoffDelay: backoffDelay, isStalled: isStalled,' +
    ' state: function () { return { diag: diag, status: status, attempt: reconnectAttempt }; } };', context);
  return { api: context.api, time, sources, calls, last: () => sources[sources.length - 1] };
}

test('bekleme süresi 1 sn\'den başlayıp ikiye katlanır, 30 sn\'de durur, ±%20 oynar', () => {
  const { api } = harness();
  assert.deepEqual([0, 1, 2, 3, 4, 5, 6, 10].map(n => api.backoffDelay(n, 0.5)), [1000, 2000, 4000, 8000, 16000, 30000, 30000, 30000]);
  assert.equal(api.backoffDelay(0, 0), 800);
  assert.equal(api.backoffDelay(0, 1), 1200);
  assert.equal(api.backoffDelay(9, 1), 36000);
});

test('yarı açık sayılmak için ping görülmüş ve 45 sn sessiz kalınmış olmalı', () => {
  const { api } = harness();
  assert.equal(api.isStalled(100_000, 50_000, true), true);
  assert.equal(api.isStalled(100_000, 60_000, true), false);
  assert.equal(api.isStalled(100_000, 0, false), false, 'ping göndermeyen eski sunucu');
});

test('kopan bağlantı kapatılır ve artan aralıkla yeniden kurulur; bağlanınca aralık sıfırlanır', () => {
  const h = harness();
  h.api.connect('http://192.168.1.20:8787');
  assert.equal(h.sources.length, 1);
  assert.equal(h.last().url, 'http://192.168.1.20:8787/events?app=test');

  h.last().fail();
  assert.equal(h.sources[0].readyState, 2, 'tarayıcının kendi denemesine bırakılmaz');
  assert.equal(h.api.state().status, 'reconnecting');
  assert.equal(h.calls.failures, 1, 'ağ taraması için hata sayılır');
  assert.deepEqual(h.time.pending().filter(ms => ms !== 6000), [1000]);

  h.time.advance(999);
  assert.equal(h.sources.length, 1);
  h.time.advance(1);
  assert.equal(h.sources.length, 2, '1 sn sonra yeniden');

  h.last().fail();
  h.time.advance(1999);
  assert.equal(h.sources.length, 2);
  h.time.advance(1);
  assert.equal(h.sources.length, 3, 'sonra 2 sn');

  h.last().fail();
  h.time.advance(4000);
  assert.equal(h.sources.length, 4, 'sonra 4 sn');

  h.last().open();
  assert.equal(h.api.state().attempt, 0);
  assert.equal(h.api.state().status, 'connected');
  assert.equal(h.calls.hidden, 1, 'uzun kopmada ekrandaki yazı silinmişti');

  h.last().fail();
  h.time.advance(1000);
  assert.equal(h.sources.length, 5, 'bağlandıktan sonra yine 1 sn\'den başlar');
  assert.equal(h.api.state().diag.retries, 4);
});

test('eski akışın geç gelen hatası yeni akışı kapatmaz', () => {
  const h = harness();
  h.api.connect('http://192.168.1.20:8787');
  const old = h.last();
  h.api.connect('http://192.168.1.21:8787');
  h.last().open();
  old.fail();
  assert.equal(h.last().readyState, 1);
  assert.equal(h.api.state().diag.drops, 0);
});

test('ping gören akış 45 sn sessiz kalırsa yeniden kurulur', () => {
  const h = harness();
  h.api.connect('http://192.168.1.20:8787');
  h.last().open();
  h.last().emit('ping');
  h.time.advance(30_000);
  h.last().emit('ping');
  h.time.advance(40_000);
  assert.equal(h.sources.length, 1, 'ping geldikçe bağlantı sağlam sayılır');

  h.time.advance(10_000);
  assert.equal(h.api.state().diag.stalls, 1);
  assert.equal(h.sources[0].readyState, 2);
  h.time.advance(1000);
  assert.equal(h.sources.length, 2);
});

test('ping göndermeyen sunucuda sessizlik bağlantıyı koparmaz', () => {
  const h = harness();
  h.api.connect('http://192.168.1.20:8787');
  h.last().open();
  h.time.advance(10 * 60_000);
  assert.equal(h.sources.length, 1);
  assert.equal(h.api.state().diag.stalls, 0);
});

test('ağ geri gelince beklemeden bağlanılır', () => {
  const h = harness();
  h.api.connect('http://192.168.1.20:8787');
  for (let i = 0; i < 5; i++) {
    h.last().fail();
    h.time.advance(h.api.backoffDelay(i, 0.5));
  }
  h.last().fail();
  const before = h.sources.length;
  h.api.reconnectNow();
  assert.equal(h.sources.length, before + 1);
  assert.equal(h.api.state().attempt, 0);
  h.last().open();
  h.api.reconnectNow();
  assert.equal(h.sources.length, before + 1, 'açık bağlantıya dokunulmaz');
});
