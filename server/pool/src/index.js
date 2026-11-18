// SPDX-License-Identifier: AGPL-3.0-only
// GameTranslator altyazı havuzu: CouchSubs havuzuyla aynı istek biçimi (POST /v1/lines, GET /v1/stats), ayrıca
// paket hazırlamak için anahtarla korunan oyun dökümü (GET /v1/games, GET /v1/export).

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
      if (url.pathname === '/v1/games' && request.method === 'GET') return authorized(request, env) ? await games(env) : json({ error: 'unauthorized' }, 401);
      if (url.pathname === '/v1/export' && request.method === 'GET') return authorized(request, env) ? await exportLines(url, env) : json({ error: 'unauthorized' }, 401);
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

  // Bütün satırlar tek JSON parametresiyle gider (D1'de bağlı parametre sayısı sınırlı)
  const payload = JSON.stringify(lines);
  await env.DB.batch([
    env.DB.prepare(
      `INSERT INTO lines (key, text, first_seen, received_at, installs)
       SELECT j.value ->> 'key', j.value ->> 'text', ?2, ?2, 0 FROM json_each(?1) j WHERE true
       ON CONFLICT (key) DO NOTHING`).bind(payload, iso),
    env.DB.prepare(
      `INSERT OR IGNORE INTO line_installs (key, install)
       SELECT j.value ->> 'key', ?2 FROM json_each(?1) j`).bind(payload, install),
    env.DB.prepare(
      `UPDATE lines SET installs = (SELECT COUNT(*) FROM line_installs li WHERE li.key = lines.key)
       WHERE key IN (SELECT j.value ->> 'key' FROM json_each(?1) j)`).bind(payload),
    env.DB.prepare(
      `INSERT INTO line_games (key, game, title_id, count)
       SELECT j.value ->> 'key', j.value ->> 'game', j.value ->> 'titleId', 1 FROM json_each(?1) j
       WHERE j.value ->> 'game' IS NOT NULL
       ON CONFLICT (key, game) DO UPDATE SET count = line_games.count + 1,
         title_id = COALESCE(excluded.title_id, line_games.title_id)`).bind(payload),
  ]);
  return json({ accepted: lines.length });
}

async function stats(env) {
  const row = await env.DB.prepare(
    `SELECT (SELECT COUNT(*) FROM lines) AS lines,
            (SELECT COUNT(*) FROM lines WHERE installs >= 2) AS confirmed,
            (SELECT COUNT(*) FROM installs) AS installs`).first();
  return json({ lines: row.lines, confirmed: row.confirmed, installs: row.installs }, 200, { 'cache-control': 'public, max-age=60' });
}

async function games(env) {
  const { results } = await env.DB.prepare(
    `SELECT g.game, MAX(g.title_id) AS titleId, COUNT(*) AS lines, SUM(CASE WHEN l.installs >= 2 THEN 1 ELSE 0 END) AS confirmed
     FROM line_games g JOIN lines l ON l.key = g.key
     GROUP BY g.game ORDER BY lines DESC LIMIT 500`).all();
  return json({ games: results });
}

async function exportLines(url, env) {
  const game = clean(url.searchParams.get('game'), MAX_GAME);
  if (!game) return json({ error: 'game_required' }, 400);
  const min = Math.max(1, Math.min(100, Number(url.searchParams.get('min')) || 1));
  const after = clean(url.searchParams.get('after'), MAX_KEY);
  const { results } = await env.DB.prepare(
    `SELECT l.key, l.text, l.installs, l.first_seen AS firstSeen, g.count AS seen
     FROM line_games g JOIN lines l ON l.key = g.key
     WHERE g.game = ?1 AND l.installs >= ?2 AND l.key > ?3
     ORDER BY l.key LIMIT 5000`).bind(game, min, after).all();
  return json({ game, lines: results, next: results.length === 5000 ? results[results.length - 1].key : null });
}
