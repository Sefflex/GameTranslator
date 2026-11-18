# GameTranslator altyazı havuzu

Windows uygulaması pakette bulunmayan İngilizce altyazı satırlarını CouchSubs'ın havuzuna ve buraya birlikte gönderir
(`LinePool.Mirror`). Cloudflare Workers + D1 üzerinde çalışır; adres:
`https://gametranslator-pool.gametranslator-pool.workers.dev`.

| Uç | Ne yapar |
|---|---|
| `POST /v1/lines` | Uygulamanın gönderdiği satırlar (CouchSubs havuzuyla aynı biçim; en çok 200 satır, kurulum başına saatte 60 gönderim) |
| `GET /v1/stats` | Gelen satır (tekrarlar dahil), gönderim ve kurulum sayısı (10 dakikada bir yenilenir) |
| `GET /v1/active` | Son 15 dakikada (`now`) ve son 24 saatte (`today`) satır gönderen kurulum sayısı; uygulamanın ana ekranında görünür (5 dakikada bir yenilenir) |
| `GET /v1/batches?after=<id>&limit=<n>` | Ham gönderimler, sırayla (`Authorization: Bearer <ADMIN_TOKEN>`) |

Ücretsiz plana sığmak için (D1: günde 100.000 satır yazma) sunucu satırları birleştirmez: her gönderim olduğu gibi
tek satır olarak saklanır, gönderim başına 2 yazma tutar. Tekrarları ayıklamak, doğrulamak (en az iki kurulumdan gelen
satır) ve oyunlara ayırmak yerelde yapılır:

```sh
node tools/pool.mjs pull                                  # yeni gönderimleri data/pool.sqlite'a çeker
node tools/pool.mjs games                                 # oyunlara göre satır / doğrulanmış satır
node tools/pool.mjs export "Grand Theft Auto VI" --min 2  # oyunun satırları (JSON)
node tools/pool.mjs export "Grand Theft Auto VI" --min 2 --clean > gta6.json
#   aynı cümlenin farklı hâlleri (konuşmacı adı, noktalama, 1–2 harflik okuma hatası, yarım ya da birleşik okuma)
#   birleşir, İngilizce olmayan ve tek kelimelik satırlar atılır; özet standart hataya yazılır
```

Anahtar `POOL_ADMIN_TOKEN` ortam değişkeninden ya da ev klasöründeki `gametranslator-pool-admin.txt`'den okunur.

Kurulum ve güncelleme (`C:\dev\node` ya da PATH'teki Node.js ile):

```sh
npm install
npx wrangler login
npx wrangler d1 execute gametranslator-pool --remote --file schema.sql   # yalnız ilk kurulumda
npx wrangler secret put ADMIN_TOKEN                                       # yalnız ilk kurulumda
npx wrangler deploy
```

Yerelde denemek: `.dev.vars` dosyasına `ADMIN_TOKEN=...` yazıp
`npx wrangler d1 execute gametranslator-pool --local --file schema.sql` ve `npx wrangler dev --local`.

Kişisel veri saklanmaz: kurulum kimliği uygulamanın ürettiği rastgele bir UUID'dir, IP adresi veritabanına yazılmaz.
