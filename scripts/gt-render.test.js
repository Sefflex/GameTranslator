// SPDX-License-Identifier: AGPL-3.0-only
// Ortak çizim kodunun kopyaları tv/gt-render.js ile aynı mı (değiştirdikten sonra: node scripts/sync-gt-render.js).
const test = require('node:test');
const assert = require('node:assert');
const { COPIES, synced } = require('./sync-gt-render.js');

for (const file of COPIES) {
  test(`${file}: ortak çizim bloğu tv/gt-render.js ile aynı`, () => {
    const { text, next } = synced(file);
    assert.ok(text === next, `${file} eski; node scripts/sync-gt-render.js çalıştırın`);
  });
}
