// SPDX-License-Identifier: AGPL-3.0-only
// GameTranslator altyazı havuzu: CouchSubs havuzuyla aynı istek biçimi (POST /v1/lines, GET /v1/stats), ayrıca
// yerel araç için anahtarla korunan gönderim dökümü (GET /v1/batches). Ayıklama ve oyunlara ayırma tools/pool.mjs'te.

const MAX_BODY = 512 * 1024;
const MAX_LINES = 200;
const MAX_TEXT = 300;
const MAX_KEY = 300;
const MAX_GAME = 120;
const BATCHES_PER_HOUR = 60;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const TITLE_ID = /^[A-Z0-9_]{4,16}$/;
// Uygulama adı sürümüyle gelir ("GameTranslator 1.8.2"), platform "windows" / "android" / "macos"
const NAME = /^[a-z0-9 ._()+-]{1,40}$/i;

const json = (body, status = 200, headers = {}) =>
  new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json; charset=utf-8', ...headers } });

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    try {
      if (url.pathname === '/' && request.method === 'GET') return new Response('GameTranslator subtitle pool');
      if (url.pathname === '/v1/lines' && request.method === 'POST') return await receive(request, env);
      if (url.pathname === '/v1/stats' && request.method === 'GET') return await stats(env);
      if (url.pathname === '/v1/active' && request.method === 'GET') return await active(env);
      if (url.pathname === '/v1/batches' && request.method === 'GET') return authorized(request, env) ? await batches(url, env) : json({ error: 'unauthorized' }, 401);
      return json({ error: 'not_found' }, 404);
    } catch (error) {
      console.error(error);
      return json({ error: 'server_error' }, 500);
    }
  },
};

function authorized(request, env) {
  const token = env.ADMIN_TOKEN;
  return typeof token === 'string' && token.length >= 24 && request.headers.get('authorization') === `Bearer ${token}`;
}

const clean = (value, max) => (typeof value === 'string' ? value.trim() : '').slice(0, max);

async function receive(request, env) {
  const length = Number(request.headers.get('content-length') || 0);
  if (length > MAX_BODY) return json({ error: 'too_large' }, 413);
  const raw = await request.text();
  if (raw.length > MAX_BODY) return json({ error: 'too_large' }, 413);
  let body;
  try { body = JSON.parse(raw); } catch { return json({ error: 'bad_json' }, 400); }

  const install = clean(body.install, 36).toLowerCase();
  const app = clean(body.app, 40);
  const platform = clean(body.platform, 40);
  if (!UUID.test(install) || !NAME.test(app) || !NAME.test(platform)) return json({ error: 'bad_request' }, 400);
  if (!Array.isArray(body.lines) || body.lines.length === 0 || body.lines.length > MAX_LINES) return json({ error: 'bad_lines' }, 400);

  const lines = [];
  const seen = new Set();
  for (const line of body.lines) {
    if (!line || typeof line !== 'object') continue;
    const text = clean(line.text, MAX_TEXT + 1);
    const key = clean(line.key, MAX_KEY + 1);
    if (!text || !key || text.length > MAX_TEXT || key.length > MAX_KEY || seen.has(key)) continue;
    seen.add(key);
    const game = clean(line.game, MAX_GAME) || null;
    const titleId = clean(line.titleId, 16).toUpperCase();
    lines.push({ key, text, game, titleId: TITLE_ID.test(titleId) ? titleId : null });
  }
  if (lines.length === 0) return json({ accepted: 0 });

  const now = new Date();
  const iso = now.toISOString();
  const hour = Math.floor(now.getTime() / 3_600_000);

  // Hız sınırı: kurulum başına saatte en çok BATCHES_PER_HOUR gönderim
  const limit = await env.DB.prepare(
    `INSERT INTO installs (install, app, platform, first_seen, last_seen, window_start, window_count)
     VALUES (?1, ?2, ?3, ?4, ?4, ?5, 1)
     ON CONFLICT (install) DO UPDATE SET
       app = excluded.app, platform = excluded.platform, last_seen = excluded.last_seen,
       window_count = CASE WHEN installs.window_start = excluded.window_start THEN installs.window_count + 1 ELSE 1 END,
       window_start = excluded.window_start
     RETURNING window_count`).bind(install, app, platform, iso, hour).first();
  if (limit && limit.window_count > BATCHES_PER_HOUR) {
    const retry = (hour + 1) * 3600 - Math.floor(now.getTime() / 1000);
    return json({ error: 'rate_limited' }, 429, { 'retry-after': String(Math.max(60, retry)) });
  }

  // Gönderim olduğu gibi tek satır olarak saklanır: ücretsiz planda günde 100.000 satır yazılabilir, satır satır
  // birleştirmek (satır, kurulum, oyun tabloları ve indeksleri) satır başına ~10 yazma tutuyordu. Ayıklama yerelde.
  await env.DB.prepare(`INSERT INTO batches (install, app, received_at, lines) VALUES (?1, ?2, ?3, ?4)`)
    .bind(install, app, iso, JSON.stringify(lines)).run();
  return json({ accepted: lines.length });
}

// Sayım bütün gönderimleri okur; okuma sınırı (günde 5 milyon satır) için isolate başına 10 dakika saklanır
let statsCache = null;

async function stats(env) {
  if (!statsCache || Date.now() - statsCache.at > 600_000) {
    const row = await env.DB.prepare(
      `SELECT (SELECT COUNT(*) FROM batches) AS batches,
              (SELECT COALESCE(SUM(json_array_length(lines)), 0) FROM batches) AS received,
              (SELECT COUNT(*) FROM installs) AS installs`).first();
    statsCache = { at: Date.now(), body: { received: row.received, batches: row.batches, installs: row.installs } };
  }
  return json(statsCache.body, 200, { 'cache-control': 'public, max-age=600' });
}

// Uygulamanın ana ekranı için: son 15 dakikada ve son 24 saatte satır gönderen kurulum sayısı (gönderim 5 dakikada
// bir). Her açık uygulama arada bir sorar; isolate başına 1 dakika saklanır (5 dakikada farklı isolate'ler eski
// sayıyı uzun süre veriyordu), yazma yok.
let activeCache = null;

async function active(env) {
  if (!activeCache || Date.now() - activeCache.at > 60_000) {
    const now = Date.now();
    const row = await env.DB.prepare(
      `SELECT COALESCE(SUM(last_seen > ?1), 0) AS now, COALESCE(SUM(last_seen > ?2), 0) AS today FROM installs`)
      .bind(new Date(now - 15 * 60_000).toISOString(), new Date(now - 24 * 3_600_000).toISOString()).first();
    activeCache = { at: now, body: { now: row.now, today: row.today } };
  }
  return json(activeCache.body, 200, { 'cache-control': 'public, max-age=60' });
}

// Yerel araç (tools/pool.mjs) için: id'si after'dan büyük gönderimler, sırayla
async function batches(url, env) {
  const after = Math.max(0, Math.floor(Number(url.searchParams.get('after')) || 0));
  const limit = Math.max(1, Math.min(200, Math.floor(Number(url.searchParams.get('limit')) || 100)));
  const { results } = await env.DB.prepare(
    `SELECT id, install, app, received_at AS receivedAt, lines FROM batches WHERE id > ?1 ORDER BY id LIMIT ?2`)
    .bind(after, limit).all();
  const list = results.map(row => ({ ...row, lines: JSON.parse(row.lines) }));
  return json({ batches: list, next: list.length === limit ? list[list.length - 1].id : null });
}
