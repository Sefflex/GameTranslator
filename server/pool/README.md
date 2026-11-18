# GameTranslator altyazı havuzu

Windows uygulaması pakette bulunmayan İngilizce altyazı satırlarını CouchSubs'ın havuzuna ve buraya birlikte gönderir
(`LinePool.Mirror`). Cloudflare Workers + D1 üzerinde çalışır; adres:
`https://gametranslator-pool.gametranslator-pool.workers.dev`.

| Uç | Ne yapar |
|---|---|
| `POST /v1/lines` | Uygulamanın gönderdiği satırlar (CouchSubs havuzuyla aynı biçim; en çok 200 satır, kurulum başına saatte 60 gönderim) |
| `GET /v1/stats` | Toplam satır, doğrulanmış satır (en az iki kurulumdan gelen) ve kurulum sayısı |
| `GET /v1/games` | Oyunlara göre satır sayıları (`Authorization: Bearer <ADMIN_TOKEN>`) |
| `GET /v1/export?game=<ad>&min=<kurulum>&after=<anahtar>` | Bir oyunun satırları, 5000'lik sayfalarla (anahtar gerekir) |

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
