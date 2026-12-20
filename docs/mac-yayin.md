# Mac sürümünü yayınlama

Bu belge Mac uygulamasının (mac/project.yml) imzalı, Apple onaylı (notarized) DMG olarak nasıl çıkarıldığını ve
Sparkle güncelleme kanalına nasıl konduğunu anlatır. İşi yapan betikler:

| Betik | Ne yapar |
| :--- | :--- |
| `scripts/package-mac.sh` | XcodeGen, `xcodebuild archive`, iç parçaların imzası, Apple onayı, DMG, `appcast.xml` |
| `scripts/publish-gitlab-mac.py` | DMG ve `appcast.xml`'i GitLab'a yükler, sürüm sayfasına bağlantı ekler |
| `scripts/release-mac.sh` | İkisini sırayla çalıştırır |

Bir kez yapılacaklar: §1 sertifika, §2 notarytool profili, §3 Sparkle anahtarı, §4 GitLab anahtarı.
Her sürümde: §5.

İmza bilgileri:

- Hesap: **Rahmi Çnar SAR**, bireysel Apple Developer hesabı, takım kodu **Q7WKXJ8S3C**
- Sertifika türü: **Developer ID Application** (App Store dışında dağıtım için; Apple Distribution değil)
- Paket kimliği: `com.gametranslator.mac`

## 1. Developer ID Application sertifikası

Bireysel hesapta Developer ID sertifikasını **yalnız hesap sahibi** (Account Holder, yani Rahmi) oluşturabilir. Akış
iOS dağıtım sertifikasındakiyle aynıdır: özel anahtar bu Mac'te kalır, Rahmi'ye yalnız CSR gider, Rahmi de geriye
yalnız `.cer` dosyasını gönderir.

### 1a. CSR (bu Mac'te, hazır)

CSR ve özel anahtar üretildi:

```
~/Desktop/GameTranslator-iOS-imza/developer-id.key                           özel anahtar (chmod 600, kimseye gönderilmez)
~/Desktop/GameTranslator-iOS-imza/GameTranslator-DeveloperID.certSigningRequest   Rahmi'ye gönderilecek CSR
```

Yeniden üretmek gerekirse:

```bash
cd ~/Desktop/GameTranslator-iOS-imza
openssl genrsa -out developer-id.key 2048 && chmod 600 developer-id.key
openssl req -new -key developer-id.key -out GameTranslator-DeveloperID.certSigningRequest \
  -subj "/emailAddress=emir14ka@icloud.com/CN=Emir Kaya/C=TR"
```

### 1b. Rahmi'nin yapacakları

1. [developer.apple.com/account/resources/certificates/add](https://developer.apple.com/account/resources/certificates/add)
   sayfasını hesap sahibi olarak açar.
2. **Software** başlığının altındaki **Developer ID** bölümünden **Developer ID Application**'ı seçer, **Continue**.
3. Profile Type olarak **G2 Sub-CA (Xcode 11.4.1 or later)** seçili kalır.
4. `GameTranslator-DeveloperID.certSigningRequest` dosyasını yükler, **Continue**, ardından **Download**.
5. İnen `developerID_application.cer` dosyasını gönderir. Bu dosya tek başına işe yaramaz (özel anahtar bu Mac'te),
   e-postayla gönderilebilir.

Not: Developer ID sertifikaları sayıca sınırlıdır ve 5 yıl geçerlidir. İptal edilirse o sertifikayla imzalanmış bütün
sürümler açılmaz hale gelir, bu yüzden "Revoke" yalnız anahtar çalındıysa kullanılmalıdır.

### 1c. Sertifikayı bu Mac'e kurma

Anahtar Anahtar Zinciri Erişimi'yle değil `openssl` ile üretildiği için `.cer`'e çift tıklamak yetmez: sertifika ile
anahtar bir `.p12`'de birleştirilip içe aktarılır (iOS dağıtım sertifikasında yapılanın aynısı).

```bash
cd ~/Desktop/GameTranslator-iOS-imza
openssl x509 -inform DER -in developerID_application.cer -out developer-id.pem
# Sertifika ile özel anahtarın eşleştiğini denetle: iki satır aynı olmalı.
openssl x509 -in developer-id.pem -noout -modulus | shasum
openssl rsa -in developer-id.key -noout -modulus | shasum
# macOS'un içe aktarabildiği şifrelemeyle .p12 (OpenSSL 3/4'ün varsayılanını eski macOS sürümleri okuyamıyor).
openssl pkcs12 -export -inkey developer-id.key -in developer-id.pem -out developer-id.p12 \
  -name "Developer ID Application: Rahmi Çnar SAR (Q7WKXJ8S3C)" \
  -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1
security import developer-id.p12 -k ~/Library/Keychains/login.keychain-db -T /usr/bin/codesign
```

Apple'ın Developer ID ara sertifikası (G2) yoksa zincir eksik kalır:

```bash
curl -fsSLO https://www.apple.com/certificateauthority/DeveloperIDG2CA.cer && open DeveloperIDG2CA.cer
```

Denetim:

```bash
security find-identity -v -p codesigning | grep "Developer ID Application"
# 1) <SHA-1> "Developer ID Application: Rahmi Çnar SAR (Q7WKXJ8S3C)"
```

`developer-id.p12`'yi (parolasıyla) parola yöneticisinde saklayın; bu Mac kaybolursa başka Mac'e bununla kurulur.

## 2. notarytool profili

Apple onayı `xcrun notarytool` ile yapılır; kimlik bilgileri bir kez anahtar zincirine **profil** olarak kaydedilir.
Betiklerin varsayılan profil adı `GameTranslator-notary` (başka ad için `NOTARY_PROFILE=...`). İki yol var:

### 2a. App Store Connect API anahtarı (önerilen)

Rahmi'nin Apple ID parolası gerekmez, istenince iptal edilebilir.

1. Rahmi [App Store Connect › Users and Access › Integrations › App Store Connect API](https://appstoreconnect.apple.com/access/integrations/api)
   sayfasında (ilk kez ise **Request Access** ile) **Team Keys** altında **Generate API Key** der.
2. Ad: `GameTranslator notary`, erişim: **Developer**.
3. `AuthKey_<KEY_ID>.p8` dosyası **yalnız bir kez** indirilebilir. Dosyayı, **Key ID**'yi ve sayfanın üstündeki
   **Issuer ID**'yi gönderir.
4. Bu Mac'te:

```bash
mkdir -p ~/.appstoreconnect/private_keys && mv AuthKey_XXXXXXXXXX.p8 ~/.appstoreconnect/private_keys/
chmod 600 ~/.appstoreconnect/private_keys/AuthKey_XXXXXXXXXX.p8
xcrun notarytool store-credentials GameTranslator-notary \
  --key ~/.appstoreconnect/private_keys/AuthKey_XXXXXXXXXX.p8 --key-id XXXXXXXXXX --issuer <issuer-uuid>
```

### 2b. Uygulamaya özel parola

Takımdaki bir Apple ID ile (bireysel hesapta bu Rahmi'nin Apple ID'sidir; App Store Connect'e Developer ya da üstü
rolle eklenmiş bir kullanıcı da olur):

1. [account.apple.com](https://account.apple.com) › **Giriş ve Güvenlik** › **Uygulamaya Özel Parolalar** › yeni parola
   (ad: `GameTranslator notary`).
2. Bu Mac'te (parola sorulduğunda girilir, komut satırına yazılmaz):

```bash
xcrun notarytool store-credentials GameTranslator-notary --apple-id <apple-id-e-postası> --team-id Q7WKXJ8S3C
```

Denetim (iki yolda da):

```bash
xcrun notarytool history --keychain-profile GameTranslator-notary
```

## 3. Sparkle anahtarı

Uygulama güncellemeleri Sparkle ile gelir. Her güncelleme dosyası EdDSA (Ed25519) özel anahtarıyla imzalanır;
uygulama imzayı `mac/project.yml`'deki `SUPublicEDKey` ile doğrular:

```
SUPublicEDKey: DNirrGdrv4TKJbTVRaZ2pbZAihELgIOuifDeolvDBas=
```

Özel anahtarın yedeği bu Mac'te `~/Desktop/GameTranslator-iOS-imza/sparkle-private-key.txt` (chmod 600). Anahtar
zincirinde değil; sürüm şöyle hazırlanır:
`SPARKLE_KEY_FILE=~/Desktop/GameTranslator-iOS-imza/sparkle-private-key.txt scripts/package-mac.sh`.
`package-mac.sh` imzayı `SUPublicEDKey` ile doğrulamadan appcast yazmaz. (1.8.49'a kadar depodaki `project.yml`
eski bir açık anahtarı gösteriyordu; yayımlanan 1.8.49 bu anahtarla çıktı, 1.8.50'de depo düzeltildi.)

Sparkle araçları ilk derlemeden sonra burada olur:
`build/mac/DerivedData/SourcePackages/artifacts/sparkle/Sparkle/bin/` (`generate_keys`, `sign_update`).

**Anahtar bulunursa:**

- `generate_keys -x` ile dışa aktarılmış dosyaysa anahtar zincirine alın:
  `.../bin/generate_keys -f sparkle-private-key.txt`
- Eski düzende Ed25519 PEM ise (`-----BEGIN PRIVATE KEY-----`) içe aktarmadan da kullanılır:
  `SPARKLE_KEY_FILE=/yol/sparkle-ed25519.pem scripts/package-mac.sh`

**Anahtar bulunamazsa** yeni anahtar üretilir ve `SUPublicEDKey` değiştirilir:

```bash
B=build/mac/DerivedData/SourcePackages/artifacts/sparkle/Sparkle/bin
$B/generate_keys          # anahtarı anahtar zincirine yazar, açık anahtarı basar
$B/generate_keys -p       # açık anahtarı yeniden göster
# mac/project.yml › SUPublicEDKey: <yeni açık anahtar>
$B/generate_keys -x ~/sparkle-private-key.txt   # yedek: parola yöneticisine koyup dosyayı silin
```

Sonucu: eski anahtarla çıkmış bir uygulama yeni anahtarla imzalanmış güncellemeyi kabul etmez; o kullanıcılar DMG'yi
bir kez elle indirir. Eski uygulama zaten eski GitHub adresini (`Sefflex/GameTranslate`) dinlediği için GitLab
kanalını hiç görmez; yeni anahtara geçmenin bedeli bu yüzden düşüktür.

## 4. GitLab erişim anahtarı

Yükleme için `api` yetkili bir erişim anahtarı gerekir (proje erişim anahtarı ya da kişisel anahtar; rol en az
Developer, etiketler korumalıysa Maintainer). Anahtar komut satırına yazılmaz, dosyada durur:

```bash
umask 077; pbpaste > ~/.config/gametranslator-gitlab-token   # anahtarı panoya kopyaladıktan sonra
export GITLAB_TOKEN_FILE=~/.config/gametranslator-gitlab-token
```

Windows güncellemesini yükleyen `scripts/publish-gitlab-release.py` de aynı anahtarla çalışır.

## 5. Her sürümde

1. **Sürüm numarası:** `mac/project.yml` › `MARKETING_VERSION` (ör. `1.8.50`) ve `CURRENT_PROJECT_VERSION`
   (ör. `18050`; Sparkle bunu karşılaştırır, her sürümde büyümeli). Windows (`GameTranslator.App.csproj`) ve mobil
   (`mobile/pubspec.yaml`) ile aynı sürüm kullanılır. İstenirse derlemede `APP_VERSION=... BUILD_NUMBER=...` verilir.
2. **Etiket:** commit, `git tag v1.8.50`, `git push origin v1.8.50`. Sürüm sayfası bu etikete bağlanır.
3. **Ön denetim:** `scripts/package-mac.sh --check` (sertifika, notarytool profili, Sparkle anahtarı). Eksik olan
   her şeyi ne yapılacağıyla birlikte listeler.
4. **Paket:** `scripts/release-mac.sh`. Derler, imzalar, Apple'a iki kez onaya gönderir (önce uygulama, sonra DMG;
   genelde birkaç dakika), ikisine de bileti zımbalar, appcast'i yazar ve GitLab'a ne yükleneceğini gösterir
   (yüklemez). Çıktı: `dist/mac/GameTranslator-macos.dmg`, `dist/mac/appcast.xml`, `dist/mac/release.env`.
5. **Dene:** DMG'yi açıp uygulamayı Uygulamalar'a sürükleyin, açın. Denetim:
   `spctl -a -vvv -t install dist/mac/GameTranslator-macos.dmg` ve `xcrun stapler validate dist/mac/GameTranslator-macos.dmg`.
6. **Yükle:** `GITLAB_TOKEN_FILE=... scripts/release-mac.sh --upload-only`. Yükleme sırası DMG, appcast, sürüm sayfası
   bağlantıları; sonunda kalıcı adres anahtarsız okunup denetlenir.
7. **Sürüm notu:** `docs/surum-notlari.md` ve sürüm sayfasının açıklaması.

### Adresler

| Ne | Adres |
| :--- | :--- |
| Güncelleme kanalı (`SUFeedURL`) | `https://gitlab.com/sefflex/GameTranslator/-/releases/permalink/latest/downloads/appcast.xml` |
| Her zaman son DMG | `https://gitlab.com/sefflex/GameTranslator/-/releases/permalink/latest/downloads/GameTranslator-macos.dmg` |
| Sürüme bağlı DMG (appcast'teki) | `https://gitlab.com/api/v4/projects/88821849/packages/generic/gametranslator-mac/<sürüm>/GameTranslator-macos.dmg` |

`permalink/latest` her zaman **en son yayımlanan sürüm sayfasına** gider ve platformdan bağımsızdır. Windows ya da
Android için daha yeni bir sürüm sayfası açılır ve onda Mac bağlantıları yoksa Mac'in güncelleme kanalı 404 verir
(uygulama hata göstermez, yalnız güncelleme görmez). O durumda son Mac paketi o sayfaya da bağlanır:

```bash
python3 scripts/publish-gitlab-mac.py --dir dist/mac --attach-to v1.9.0 --yes --token-file "$GITLAB_TOKEN_FILE"
```

### Betik seçenekleri

```bash
scripts/package-mac.sh --check         # yalnız ön denetim
scripts/package-mac.sh                 # tam yayın paketi
scripts/package-mac.sh --no-notarize   # Developer ID imzalı DMG; Apple'a gönderilmez, appcast yok
scripts/package-mac.sh --adhoc         # sertifikasız yerel deneme (ad-hoc imza), DMG; dağıtılmaz
```

Ortam değişkenleri: `TEAM_ID` (varsayılan `Q7WKXJ8S3C`), `SIGN_IDENTITY` (varsayılan anahtar zincirindeki
"Developer ID Application: … (TEAM_ID)"), `NOTARY_PROFILE` (varsayılan `GameTranslator-notary`), `NOTARY_KEYCHAIN`,
`SPARKLE_KEY_FILE`, `APP_VERSION`, `BUILD_NUMBER`, `XCODE_JOBS`.

## 6. İmza nasıl yapılıyor

- `xcodebuild archive` Release, yalnız arm64; `CODE_SIGN_IDENTITY="Developer ID Application"`,
  `DEVELOPMENT_TEAM=Q7WKXJ8S3C`, el ile imza, hardened runtime, `--timestamp`, `get-task-allow` eklenmez.
  `project.yml`'deki `CODE_SIGN_IDENTITY "-"` yerel Debug derlemeleri için olduğu gibi kalır; yayın ayarları komut
  satırından verilir.
- Xcode'un imzalamadığı ya da Sparkle'ın kendi kimliğiyle gelen parçalar içten dışa yeniden imzalanır:
  `Contents/MacOS/pocket-tts` (ve varsa TV yardımcısı), Sparkle'ın `Installer.xpc`, `Downloader.xpc` (yetkileri
  korunarak), `Autoupdate`, `Updater.app`, `Sparkle.framework`, ardından `WebRTC.framework` ve diğer çerçeveler, en son
  uygulama (`mac/GameTranslator/GameTranslator.entitlements` ile).
- `codesign --verify --deep --strict`, hardened runtime, takım kodu ve `get-task-allow` denetlenir; onaydan sonra
  `spctl` ile Gatekeeper sınanır.

## 7. Sorun giderme

- **`The binary is not signed with a valid Developer ID certificate`**: anahtar zincirinde yanlış sertifika seçildi.
  `SIGN_IDENTITY="<SHA-1>"` ile parmak izini verin.
- **`The signature does not include a secure timestamp`**: imza sırasında Apple'ın zaman sunucusuna ulaşılamadı;
  internet bağlantısını denetleyip yeniden çalıştırın.
- **`The executable does not have the hardened runtime enabled`**: hangi dosya olduğu
  `build/mac/notary-*-details.json` içinde yazar; betiğe yeni bir gömülü ikili eklendiyse imza döngüsü onu da içermeli.
- **Onay reddi ayrıntısı**: `xcrun notarytool log <id> --keychain-profile GameTranslator-notary`.
- **Sparkle "güncelleme imzası geçersiz"**: appcast'i imzalayan anahtar `SUPublicEDKey`'in eşi değil (§3).
  `package-mac.sh` bunu yayından önce yakalar.
- **Kamera / yakalama kartı**: hardened runtime altında kamera erişimi için uygulamaya
  `com.apple.security.device.camera` yetkisi ve `NSCameraUsageDescription` gerekir. Yakalama kartı kaynağı
  eklendiğinde ikisi de `project.yml`'e eklenmeli.
