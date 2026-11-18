-- SPDX-License-Identifier: AGPL-3.0-only
-- GameTranslator altyazı havuzu (Cloudflare D1). Uygulamalar pakette bulunmayan İngilizce satırları gönderir;
-- paketler buradan hazırlanır. Kişisel veri yok: kurulum kimliği uygulamanın ürettiği rastgele bir UUID'dir.
--
-- Ücretsiz plana sığmak için (günde 100.000 satır yazma) sunucu satırları saymaz, birleştirmez: her gönderim olduğu
-- gibi tek satır olarak saklanır (gönderim başına 2 yazma). Tekrarları ayıklamak, doğrulamak ve oyunlara ayırmak
-- tools/pool.mjs ile yerelde yapılır.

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

-- Bir gönderim: lines = [{"key","text","game","titleId"}] (JSON). id yalnız artar; yerel araç kaldığı yerden çeker.
CREATE TABLE IF NOT EXISTS batches (
  id INTEGER PRIMARY KEY,
  install TEXT NOT NULL,
  app TEXT NOT NULL,
  received_at TEXT NOT NULL,
  lines TEXT NOT NULL
);
