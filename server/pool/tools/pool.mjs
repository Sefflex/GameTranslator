// SPDX-License-Identifier: AGPL-3.0-only
// Havuzdaki gönderimleri yerel bir SQLite dosyasına çeker; tekrarları ayıklar, doğrular ve oyunlara ayırır.
// Sunucu ücretsiz plana sığmak için yalnız ham gönderimleri saklar (server/pool/schema.sql).
//
//   node tools/pool.mjs pull                         yeni gönderimleri çek (kaldığı yerden)
//   node tools/pool.mjs games                        oyunlara göre satır ve doğrulanmış satır sayısı
//   node tools/pool.mjs export "<oyun>" [--min 2]    oyunun satırları (JSON, standart çıktıya)
//        --clean   aynı cümlenin farklı hâllerini (konuşmacı adı, noktalama, 1–2 harflik okuma hatası, yarım ya da
//                  birleşik okuma) birleştirir, İngilizce olmayanı ve tek kelimeyi atar; --min birleşmiş gruba uygulanır
//
// Anahtar: POOL_ADMIN_TOKEN ortam değişkeni ya da ev klasöründeki gametranslator-pool-admin.txt.
// Yerel dosya: server/pool/data/pool.sqlite (POOL_DB ile değiştirilebilir).

import { DatabaseSync } from 'node:sqlite';
import { readFileSync, mkdirSync } from 'node:fs';
import { homedir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const BASE = process.env.POOL_URL || 'https://gametranslator-pool.gametranslator-pool.workers.dev';
const DB_PATH = process.env.POOL_DB || join(dirname(fileURLToPath(import.meta.url)), '..', 'data', 'pool.sqlite');

function open() {
  mkdirSync(dirname(DB_PATH), { recursive: true });
  const db = new DatabaseSync(DB_PATH);
  db.exec(`
    CREATE TABLE IF NOT EXISTS meta (name TEXT PRIMARY KEY, value TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS lines (key TEXT PRIMARY KEY, text TEXT NOT NULL, first_seen TEXT NOT NULL);
    CREATE TABLE IF NOT EXISTS line_installs (key TEXT NOT NULL, install TEXT NOT NULL, PRIMARY KEY (key, install));
    CREATE TABLE IF NOT EXISTS line_games (key TEXT NOT NULL, game TEXT NOT NULL, title_id TEXT,
      count INTEGER NOT NULL DEFAULT 1, PRIMARY KEY (key, game));
    CREATE INDEX IF NOT EXISTS line_games_game ON line_games (game);
    CREATE TABLE IF NOT EXISTS installs (install TEXT PRIMARY KEY, app TEXT NOT NULL, first_seen TEXT NOT NULL,
      last_seen TEXT NOT NULL);
  `);
  return db;
}

function token() {
  if (process.env.POOL_ADMIN_TOKEN) return process.env.POOL_ADMIN_TOKEN.trim();
  return readFileSync(join(homedir(), 'gametranslator-pool-admin.txt'), 'utf8').trim();
}

async function pull() {
  const db = open();
  const auth = { authorization: `Bearer ${token()}` };
  const getLast = db.prepare(`SELECT value FROM meta WHERE name = 'last_batch'`);
  const setLast = db.prepare(`INSERT INTO meta (name, value) VALUES ('last_batch', ?)
    ON CONFLICT (name) DO UPDATE SET value = excluded.value`);
  const addLine = db.prepare(`INSERT INTO lines (key, text, first_seen) VALUES (?, ?, ?) ON CONFLICT (key) DO NOTHING`);
  const addInstall = db.prepare(`INSERT OR IGNORE INTO line_installs (key, install) VALUES (?, ?)`);
  const addGame = db.prepare(`INSERT INTO line_games (key, game, title_id, count) VALUES (?, ?, ?, 1)
    ON CONFLICT (key, game) DO UPDATE SET count = count + 1, title_id = COALESCE(excluded.title_id, title_id)`);
  const seenInstall = db.prepare(`INSERT INTO installs (install, app, first_seen, last_seen) VALUES (?, ?, ?, ?)
    ON CONFLICT (install) DO UPDATE SET app = excluded.app, last_seen = excluded.last_seen`);

  let after = Number(getLast.get()?.value || 0);
  let batches = 0, lines = 0;
  for (;;) {
    const response = await fetch(`${BASE}/v1/batches?after=${after}&limit=200`, { headers: auth });
    if (!response.ok) throw new Error(`havuz ${response.status}: ${await response.text()}`);
    const page = await response.json();
    if (page.batches.length === 0) break;
    db.exec('BEGIN');
    try {
      for (const batch of page.batches) {
        seenInstall.run(batch.install, batch.app, batch.receivedAt, batch.receivedAt);
        for (const line of batch.lines) {
          addLine.run(line.key, line.text, batch.receivedAt);
          addInstall.run(line.key, batch.install);
          if (line.game) addGame.run(line.key, line.game, line.titleId ?? null);
          lines++;
        }
        after = batch.id;
        batches++;
      }
      setLast.run(String(after));
      db.exec('COMMIT');
    } catch (error) {
      db.exec('ROLLBACK');
      throw error;
    }
    if (page.next === null) break;
  }
  const total = db.prepare(`SELECT COUNT(*) AS n FROM lines`).get().n;
  console.log(`${batches} gönderim, ${lines} satır çekildi; yerelde ${total} farklı satır (son gönderim ${after})`);
}

function games() {
  const db = open();
  const rows = db.prepare(`
    WITH counts AS (SELECT key, COUNT(*) AS installs FROM line_installs GROUP BY key)
    SELECT g.game, MAX(g.title_id) AS titleId, COUNT(*) AS lines, SUM(c.installs >= 2) AS confirmed
    FROM line_games g JOIN counts c ON c.key = g.key
    GROUP BY g.game ORDER BY lines DESC`).all();
  const untagged = db.prepare(`SELECT COUNT(*) AS n FROM lines WHERE key NOT IN (SELECT key FROM line_games)`).get().n;
  console.table(rows);
  console.log(`oyunsuz satır: ${untagged}`);
}

function exportGame(game, min, clean) {
  const db = open();
  if (clean) return exportClean(db, game, min);
  const rows = db.prepare(`
    SELECT l.key, l.text, COUNT(li.install) AS installs, l.first_seen AS firstSeen, g.count AS seen
    FROM line_games g JOIN lines l ON l.key = g.key JOIN line_installs li ON li.key = l.key
    WHERE g.game = ? GROUP BY l.key HAVING COUNT(li.install) >= ? ORDER BY l.key`).all(game, min);
  process.stdout.write(JSON.stringify({ game, lines: rows }, null, 1) + '\n');
}

// ---- export --clean: aynı cümlenin farklı okunmuş hâllerini birleştirir, çöpü ayıklar ----

// Satırın başındaki konuşmacı adı ("BROOKS:", "Lucia:", "NM:"); ad en çok 3 kelime
const SPEAKER = /^\s*[\p{L}][\p{L}0-9 .'’-]{0,23}:\s+/u;
const TURKISH_LETTERS = /[ğĞşŞıİçÇöÖüÜ]/;
const EN_WORDS = new Set(('the a an you i me my we us our to of and or is are was were be been it its that this what who why how ' +
  'where when not no yes yeah okay ok oh hey so just get got go going gonna wanna now here there all up out on in for with ' +
  'do does did dont im youre thats its ill id ive he she they them his her their man come lets let know like can cant will ' +
  'would could should have has had if but at from about as one right well good back see look take make want need think').split(' '));
const TR_WORDS = new Set(('ve bir ile icin bu su ne degil var yok mi mu cok daha gibi kadar sonra once ama veya ya da ' +
  'kontrolleri ayarlar ayarlari oyun oyunu yasi siddet ciplaklik aile ebeveyn devam et secenekler kaydet yukleniyor ' +
  'artik mumkun simdi lutfen tamam evet hayir').split(' '));

/** Karşılaştırma biçimi: konuşmacı adı, büyük/küçük harf, noktalama ve kesme işareti yok sayılır ("I'm" = "Im"). */
function comparable(text) {
  return text.replace(SPEAKER, '').normalize('NFKD').replace(/\p{M}/gu, '').toLowerCase()
    .replace(/[’'`]/g, '').replace(/[^a-z0-9]+/g, ' ').trim();
}

/** İngilizce değil (PS5'in Türkçe menü yazıları gibi): Türkçe harf var ya da Türkçe kelime var, İngilizce yok. */
function notEnglish(text, words) {
  if (TURKISH_LETTERS.test(text)) return true;
  const en = words.filter(w => EN_WORDS.has(w)).length;
  const tr = words.filter(w => TR_WORDS.has(w)).length;
  return tr > 0 && en === 0;
}

/** İki metin en çok `max` harf farkıyla aynı mı (sınırı aşınca erken çıkar). */
function withinEdits(a, b, max) {
  if (Math.abs(a.length - b.length) > max) return false;
  let prev = Array.from({ length: b.length + 1 }, (_, i) => i);
  for (let i = 1; i <= a.length; i++) {
    const cur = [i];
    let best = i;
    for (let j = 1; j <= b.length; j++) {
      cur[j] = Math.min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
      if (cur[j] < best) best = cur[j];
    }
    if (best > max) return false;
    prev = cur;
  }
  return prev[b.length] <= max;
}

/** Cümle ortasında büyük harfle başlayan sık kelime sayısı ("walked Out", "DO you Know"): OCR'ın büyük-küçük hatası. */
function oddCapitals(text) {
  const body = text.replace(SPEAKER, '');
  let count = 0;
  for (const match of body.matchAll(/(?<=[a-z,] )([A-Z][A-Za-z']*)/g))
    if (EN_WORDS.has(match[1].toLowerCase().replace(/'/g, '')) && match[1] !== 'I' && !match[1].startsWith("I'")) count++;
  return count;
}

function exportClean(db, game, min) {
  const rows = db.prepare(`
    SELECT l.key, l.text, json_group_array(li.install) AS installs
    FROM line_games g JOIN lines l ON l.key = g.key JOIN line_installs li ON li.key = l.key
    WHERE g.game = ? GROUP BY l.key`).all(game);
  const dropped = { notEnglish: 0, tooShort: 0, sameText: 0, misread: 0, partial: 0, joined: 0, belowMin: 0 };

  // 1) Aynı cümle (konuşmacı adı / noktalama farkı) tek grupta; gönderen kurulumlar birleşir
  const groups = new Map();
  for (const row of rows) {
    const norm = comparable(row.text);
    const words = norm ? norm.split(' ') : [];
    if (notEnglish(row.text, words)) { dropped.notEnglish++; continue; }
    if (words.length < 2) { dropped.tooShort++; continue; }
    const installs = JSON.parse(row.installs);
    let group = groups.get(norm);
    if (!group) groups.set(norm, group = { norm, installs: new Set(), variants: [] });
    else dropped.sameText++;
    installs.forEach(i => group.installs.add(i));
    group.variants.push({ key: row.key, text: row.text, installs: installs.length });
  }

  // Çok görülen önce: okuma hatası ve yarım satır daha az görülen tarafta kalır
  let list = [...groups.values()].sort((a, b) => b.installs.size - a.installs.size || b.norm.length - a.norm.length);
  const merge = (into, from) => { from.installs.forEach(i => into.installs.add(i)); into.variants.push(...from.variants); from.gone = true; };

  // 2) 1–2 harflik okuma hatası: daha az görülen, daha çok görülene katılır (kısa satırda tek harf)
  for (let i = 0; i < list.length; i++) {
    const a = list[i];
    if (a.gone || a.norm.length < 10) continue;
    const max = a.norm.length >= 20 ? 2 : 1;
    for (let j = i + 1; j < list.length; j++) {
      const b = list[j];
      if (!b.gone && b.norm.length >= 10 && withinEdits(a.norm, b.norm, max)) { merge(a, b); dropped.misread++; }
    }
  }
  list = list.filter(g => !g.gone);

  // 3) İki satır birleşmiş okunmuş ("ill pitch ini know you think…"): başı da sonu da başka satır
  const norms = new Set(list.map(g => g.norm));
  for (const g of list) {
    for (const other of list) {
      if (other === g || other.norm.length >= g.norm.length || !g.norm.startsWith(other.norm)) continue;
      const rest = g.norm.slice(other.norm.length).trim();
      // boşluk kaybolunca ilk satırın son harfi ikinciye yapışır ("in" + "i know" → "ini know")
      const tail = rest.replace(/^\S+\s/, '');
      if ((norms.has(rest) && rest.includes(' ')) || (tail !== rest && norms.has(tail) && tail.includes(' '))) {
        g.gone = true; dropped.joined++; break;
      }
    }
  }
  list = list.filter(g => !g.gone);

  // 4) Yarım okunmuş satır: uzun satırın başı ya da sonu, ondan çok görülmüyorsa atılır
  for (const g of list) {
    for (const longer of list) {
      if (longer === g || longer.gone || longer.norm.length <= g.norm.length + 3) continue;
      if ((longer.norm.startsWith(g.norm + ' ') || longer.norm.endsWith(' ' + g.norm)) && g.installs.size <= longer.installs.size) {
        merge(longer, g); dropped.partial++; break;
      }
    }
  }
  list = list.filter(g => !g.gone);

  // 5) Doğrulama: birleşmiş gruplarda kurulumlar birlikte sayılır
  const kept = list.filter(g => g.installs.size >= min);
  dropped.belowMin = list.length - kept.length;

  const lines = kept.map(g => {
    // Gösterilecek metin: en çok görülen hâli; eşitse cümle ortasında yersiz büyük harfi az olan ("walked Out"
    // okuma hatası), o da eşitse konuşmacı adlı ve noktalamalı olan (daha uzun)
    const best = [...g.variants].sort((a, b) =>
      b.installs - a.installs || oddCapitals(a.text) - oddCapitals(b.text) || b.text.length - a.text.length)[0];
    return { key: best.key, text: best.text, installs: g.installs.size, variants: g.variants.length };
  }).sort((a, b) => b.installs - a.installs || a.key.localeCompare(b.key));

  console.error(`${game}: ${rows.length} satır → ${lines.length} temiz satır (en az ${min} kurulum)`);
  console.error(`atılan/birleşen: İngilizce değil ${dropped.notEnglish}, tek kelime ${dropped.tooShort}, ` +
    `aynı cümle ${dropped.sameText}, okuma hatası ${dropped.misread}, birleşik okuma ${dropped.joined}, ` +
    `yarım satır ${dropped.partial}, az kurulum ${dropped.belowMin}`);
  process.stdout.write(JSON.stringify({ game, min, lines }, null, 1) + '\n');
}

const [command, ...rest] = process.argv.slice(2);
if (command === 'pull') await pull();
else if (command === 'games') games();
else if (command === 'export' && rest[0]) {
  const at = rest.indexOf('--min');
  exportGame(rest[0], at >= 0 ? Math.max(1, Number(rest[at + 1]) || 1) : 1, rest.includes('--clean'));
} else {
  console.error('kullanım: node tools/pool.mjs pull | games | export "<oyun>" [--min 2] [--clean]');
  process.exit(2);
}
