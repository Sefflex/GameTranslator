// SPDX-License-Identifier: AGPL-3.0-only
// Havuzdaki gönderimleri yerel bir SQLite dosyasına çeker; tekrarları ayıklar, doğrular ve oyunlara ayırır.
// Sunucu ücretsiz plana sığmak için yalnız ham gönderimleri saklar (server/pool/schema.sql).
//
//   node tools/pool.mjs pull                         yeni gönderimleri çek (kaldığı yerden)
//   node tools/pool.mjs games                        oyunlara göre satır ve doğrulanmış satır sayısı
//   node tools/pool.mjs export "<oyun>" [--min 2]    oyunun satırları (JSON, standart çıktıya)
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

function exportGame(game, min) {
  const db = open();
  const rows = db.prepare(`
    SELECT l.key, l.text, COUNT(li.install) AS installs, l.first_seen AS firstSeen, g.count AS seen
    FROM line_games g JOIN lines l ON l.key = g.key JOIN line_installs li ON li.key = l.key
    WHERE g.game = ? GROUP BY l.key HAVING COUNT(li.install) >= ? ORDER BY l.key`).all(game, min);
  process.stdout.write(JSON.stringify({ game, lines: rows }, null, 1) + '\n');
}

const [command, ...rest] = process.argv.slice(2);
if (command === 'pull') await pull();
else if (command === 'games') games();
else if (command === 'export' && rest[0]) {
  const at = rest.indexOf('--min');
  exportGame(rest[0], at >= 0 ? Math.max(1, Number(rest[at + 1]) || 1) : 1);
} else {
  console.error('kullanım: node tools/pool.mjs pull | games | export "<oyun>" [--min 2]');
  process.exit(2);
}
