// SPDX-License-Identifier: AGPL-3.0-only
// Kumandayla ayarlanan altyazı yüksekliği, telefon/PC yeniden bağlanıp aynı ayarı tekrar yollayınca silinmez;
// ayar uygulamada değiştirilirse o kazanır. node --test scripts/tv-position.test.js
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const app = fs.readFileSync(path.join(__dirname, '..', 'tv', 'webos', 'app.js'), 'utf8');
const start = app.indexOf('  function resolveBottom');
const end = app.indexOf('\n  }\n', start) + 4;
assert.ok(start > 0, 'TV işlevi bulunamadı: resolveBottom');
const resolve = (server, lastServer, local) => {
  const context = { result: null };
  vm.runInNewContext(`${app.slice(start, end)}\nresult = resolveBottom(${server}, ${lastServer}, ${local});`, context);
  return JSON.parse(JSON.stringify(context.result));
};

test('aynı sunucu değeri tekrar gelince kumanda konumu kalır', () => {
  assert.deepEqual(resolve(7, 7, 20), { bottom: 20, lastServer: 7, local: 20 });
});

test('sunucu değeri değişince o kazanır, kumanda konumu silinir', () => {
  assert.deepEqual(resolve(12, 7, 20), { bottom: 12, lastServer: 12, local: null });
});

test('kumanda konumu yoksa sunucu değeri geçerli', () => {
  assert.deepEqual(resolve(7, null, null), { bottom: 7, lastServer: 7, local: null });
});

test('ilk bağlantıda kayıtlı kumanda konumu korunur', () => {
  assert.deepEqual(resolve(7, null, 20), { bottom: 20, lastServer: 7, local: 20 });
});

test('değerler 2–88 arasına sıkıştırılır', () => {
  assert.equal(resolve(95, null, null).bottom, 88);
  assert.equal(resolve(7, 7, 0).bottom, 2);
});
