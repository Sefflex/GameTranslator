# GitLab'dan GitHub'a geçiş: güncellemeler

Kurulu uygulamalar güncellemeyi uygulamanın içine gömülü adresten alır. 1.9.4'e kadarki bütün sürümler GitLab'a bakar:

| Uygulama | Eski adres (1.9.4 ve öncesi) | Yeni adres (geçiş sürümünden sonra) |
|---|---|---|
| Windows (Velopack) | `gitlab.com/api/v4/projects/88821849/packages/generic/gametranslator-update/win` | `github.com/Sefflex/GameTranslator/releases/download/updates` |
| Mac (Sparkle) | `gitlab.com/sefflex/GameTranslator/-/releases/permalink/latest/downloads/appcast.xml` | `github.com/Sefflex/GameTranslator/releases/download/updates/appcast.xml` |
| Telefon | Uygulama içi güncelleme yok (Android: siteden APK, iPhone: App Store) | — |
| TV | Masaüstü / telefon uygulamasının içindeki paketle kurulur | — |
| Oyun paketleri | Cloudflare (`gametranslator-packs...workers.dev`) | değişmez |

Bu yüzden GitLab hemen kapatılamaz: önce adresi GitHub olan bir sürüm, son kez GitLab'dan da dağıtılmalıdır.

## "updates" kanalı

GitHub'da `updates` etiketli, ön sürüm (pre-release) işaretli bir sürüm. Uygulamalar yalnız bunu okur:
`releases.win.json`, `GameTranslator-x.y.z-full.nupkg` ve `appcast.xml`. "En son sürüm" adresine bağlanmaz: yalnız TV ya
da telefon için açılan bir sürüm Windows dosyası taşımaz, güncelleme bozulurdu. Kanalı elle silmeyin ya da değiştirmeyin;
`scripts/publish-github-release.py` günceller.

## Geçiş adımları

1. **1.9.4'ün kaynak kodu GitHub'a gönderilir.** 1.8.52–1.9.4 sürümlerinin kodu GitHub'da da GitLab'da da yok; bu
   sürümlerin etiketleri 16 Kasım'daki README commit'ini (`70e12ef`) gösteriyor. Kod kimin bilgisayarındaysa `main`'e
   gönderilir, etiketler doğru commit'e taşınır.
2. **Bu daldaki değişiklikler 1.9.4'ün üstüne alınır:** oyun profilleri, TV'nin yeniden bağlanması, site, GitHub güncelleme
   adresleri. Sürüm 1.9.5 olur (TV 1.0.34).
3. **Derleme:**
   - Windows: Windows bilgisayarda `Surum-Cikar-Windows.bat`.
   - Mac: `scripts/package-mac.sh` (tam yayın; notarytool profili gerekir, bkz. `docs/mac-yayin.md`).
   - Android: `flutter build apk --release`.
   - TV: `scripts/package-tv.sh`, `scripts/package-tizen.sh`.
4. **Geçiş sürümü iki yere birden yayımlanır:**
   - GitHub: `python3 scripts/publish-github-release.py --version 1.9.5 --windows <vpk çıktısı> --mac dist/mac --file ... --yes`
   - GitLab (son kez, eski uygulamalar görsün diye): `scripts/publish-gitlab-release.py` ve `scripts/publish-gitlab-mac.py`.
   - Site indirmeleri: `server/packs/tools/publish-downloads.mjs` (Cloudflare).
5. **GitLab birkaç ay açık kalır.** Uygulamayı uzun süre açmayan kullanıcılar geçiş sürümünü ancak açınca alır. Sonraki
   sürümler yalnız GitHub'a yayımlanır.

## Denetim

- Windows: kurulu kopyada `GameTranslator.exe --update-check`.
- Mac: Sparkle "Güncellemeleri denetle".
- GitHub kanalının ne gösterdiği:
  `curl -sL https://github.com/Sefflex/GameTranslator/releases/download/updates/releases.win.json`
