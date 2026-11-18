-- SPDX-License-Identifier: AGPL-3.0-only
-- GameTranslator altyazı havuzu (Cloudflare D1). Uygulamalar pakette bulunmayan İngilizce satırları gönderir;
-- paketler buradan hazırlanır. Kişisel veri yok: kurulum kimliği uygulamanın ürettiği rastgele bir UUID'dir.

CREATE TABLE IF NOT EXISTS installs (
  install TEXT PRIMARY KEY,
  app TEXT NOT NULL,
  platform TEXT NOT NULL,
  first_seen TEXT NOT NULL,
  last_seen TEXT NOT NULL,
  -- Basit hız sınırı: bir saatlik pencerede kaç gönderim yapıldı
  window_start INTEGER NOT NULL DEFAULT 0,
  window_count INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS lines (
  key TEXT PRIMARY KEY,
  text TEXT NOT NULL,
  first_seen TEXT NOT NULL,
  received_at TEXT NOT NULL,
  -- Bu satırı gönderen farklı kurulum sayısı; 2 ve üstü "doğrulanmış"
  installs INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS lines_installs ON lines (installs);

CREATE TABLE IF NOT EXISTS line_installs (
  key TEXT NOT NULL,
  install TEXT NOT NULL,
  PRIMARY KEY (key, install)
);

-- Satır hangi oyunda görüldü (oyun adı PS5'ten ya da seçilen paketten gelir)
CREATE TABLE IF NOT EXISTS line_games (
  key TEXT NOT NULL,
  game TEXT NOT NULL,
  title_id TEXT,
  count INTEGER NOT NULL DEFAULT 1,
  PRIMARY KEY (key, game)
);
CREATE INDEX IF NOT EXISTS line_games_game ON line_games (game);
