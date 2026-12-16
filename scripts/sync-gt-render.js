#!/usr/bin/env node
// SPDX-License-Identifier: AGPL-3.0-only
// Ortak çizim kodunu (tv/gt-render.js) kopyalarına yazar: TV uygulaması, OBS katmanı (Windows ve Mac kopyası) ve
// ikinci ekran. Her kopyada `// <gt-render>` ile `// </gt-render>` arası, ana dosyanın iki boşluk içeri alınmış hali
// olur. --check verilirse yazmaz, yalnız farklı olan kopyaları söyler (çıkış kodu 1).
//
// Not: 1.9.4'ün asıl kaynağı kaybolduğu için bu betik ve tv/gt-render.js, yayınlanmış paketlerdeki kopyalardan
// yeniden kuruldu (Aralık 2026); üç kopyanın bloğu birebir aynıydı.
'use strict';
const fs = require('fs');
const path = require('path');

const ROOT = path.join(__dirname, '..');
const MASTER = 'tv/gt-render.js';
const COPIES = [
  'tv/webos/app.js',
  'windows/src/GameTranslator.Core/Resources/obs-overlay.html',
  'windows/src/GameTranslator.Core/Resources/second-screen.html',
  'core/Sources/GameTranslatorCore/Resources/obs-overlay.html',
];
const BLOCK = /(\n[ \t]*\/\/ <gt-render>\n)[\s\S]*?(\n[ \t]*\/\/ <\/gt-render>\n)/;

function block() {
  const text = fs.readFileSync(path.join(ROOT, MASTER), 'utf8').replace(/\n$/, '');
  return text.split('\n').map(line => (line ? '  ' + line : line)).join('\n');
}

function synced(file) {
  const text = fs.readFileSync(path.join(ROOT, file), 'utf8');
  if (!BLOCK.test(text)) throw new Error(`${file}: // <gt-render> ... // </gt-render> bloğu yok`);
  return { text, next: text.replace(BLOCK, (_, open, close) => open + block() + close) };
}

module.exports = { COPIES, synced };

if (require.main === module) {
  const check = process.argv.includes('--check');
  let stale = 0;
  for (const file of COPIES) {
    const { text, next } = synced(file);
    if (text === next) continue;
    stale++;
    if (check) console.log(`farklı: ${file}`);
    else { fs.writeFileSync(path.join(ROOT, file), next); console.log(`yazıldı: ${file}`); }
  }
  if (check && stale) process.exit(1);
}
