# 🎮 GameTranslator v1.5 Pro — Sefflex Edition
### Konsol Oyunları İçin Gerçek Zamanlı, Sıfır Gecikmeli Türkçe Altyazı ve Hazır Yama Sistemi

[![Platform: macOS](https://img.shields.io/badge/Platform-macOS%20%7C%20Windows-blue?style=flat-square&logo=apple)](https://gitlab.com/sefflex/GameTranslator)
[![Target: Smart TV](https://img.shields.io/badge/TV-TCL%20Android%20TV%20%7C%20LG%20webOS%20%7C%20Samsung%20Tizen-green?style=flat-square&logo=android)](https://gitlab.com/sefflex/GameTranslator)
[![Zero-Lag](https://img.shields.io/badge/Gecikme-0%20ms%20(Doğrudan%20HDMI)-brightgreen?style=flat-square)](#-temel-mantık-3-cümlede-nasıl-çalışıyor)
[![Version](https://img.shields.io/badge/Sürüm-v1.5.0-brightgreen?style=flat-square)](https://gitlab.com/sefflex/GameTranslator/-/releases/v1.5.0)
[![License: AGPL-3.0](https://img.shields.io/badge/Lisans-AGPL--3.0-red?style=flat-square)](LICENSE)

![GameTranslator Native UI](docs/screenshots/gametranslator-ui.jpg)

**GameTranslator**, başta **GTA V, Red Dead Redemption 2 ve Elden Ring** olmak üzere Türkçe dil desteği bulunmayan PlayStation 5 oyunlarını, televizyonunuzda **sıfır gecikmeyle (0 input lag)**, **4K 120 FPS / HDR görüntü kalitesi zerre bozulmadan** Türkçe altyazıyla oynamanızı sağlayan açık kaynaklı sistemdir.

---

## ⚡ v1.5.0 Yenilikleri

* 🚀 **Tam Gizli (Headless) PS5 Remote Play:** Chiaki penceresini ekranda açmaya gerek kalmadan, doğrudan arka planda ultra düşük gecikmeli (38ms) yerel akış ve otomatik eşleştirme.
* 🧩 **0 ms Hazır Türkçe Oyun Yamaları:** GTA V, Red Dead Redemption 2, Elden Ring, Mafia: The Old Country, Assassin's Creed Shadows, Death Stranding 2 ve CoD Modern Warfare 2019 için gömülü Türkçe oyun yamaları! Oyunu açtığınızda yama kendiliğinden tanınır ve çeviriyi beklemeden anında TV'ye yansıtılır.
* 🎥 **Genişletilmiş Görüntü Kaynağı (Capture Card & OBS):** PS5 Remote Play'in yanı sıra Elgato / USB Capture Card ve doğrudan Masaüstü / OBS canlı akışını seçebilme.
* 🌐 **Dinamik Ağ ve Tak-Çalıştır:** Tüm sabit IP'ler ve geliştirici yolları temizlendi; yerel ağdaki PS5 ve TV'ler otomatik taranıp saniyeler içinde bağlanır.
* 📦 **Modern Velopack Windows Kurulum Sihirbazı:** Tek tıkla otomatik kurulum, masaüstü kısayolu ve arka plan güncelleme desteği.

---

## 🧠 Temel Mantık: 3 Cümlede Nasıl Çalışıyor?

1. **Görüntü TV'de Kalır (0 Lag):** PS5 konsolunuz televizyonunuza doğrudan **HDMI kablosuyla** bağlıdır. Oyunun görüntüsü ve sesi televizyondan doğrudan akar; 4K, 120Hz, HDR kaliteniz aynen korunur, elinizdeki DualSense kumanda sıfır gecikmeyle çalışır.
2. **Bilgisayar Arkada Sessizce Dinler:** Bilgisayarınız (Mac veya Windows PC) evinizdeki yerel ağ üzerinden PS5'e Remote Play ile bağlanır. Kumandanız TV'den kopmasın diye konsola **ücretsiz açtığımız 2. bir hesapla** bağlanır! Bilgisayar sadece görüntüyü okur (OCR) ve İngilizce konuşmaları Türkçeye çevirir.
3. **Televizyona Sadece Altyazı Gider:** Bilgisayar, çevrilen Türkçe metni televizyondaki GameTranslator uygulamasına (TCL/Android TV, LG webOS veya Samsung Tizen) yollar. Televizyon, HDMI'daki oyunun üzerine şeffaf bir katmanla Türkçe altyazıyı orijinal yazının üstüne basar!

---

## 🖥️ Ortak Yerel Masaüstü Tasarımı (Mac & PC)

GameTranslator, hem **macOS (Apple SwiftUI)** hem de **Windows (WPF / .NET 10)** platformlarında aynı sade, şık ve modern koyu arayüzü sunar. Tarayıcı veya harici web sunucusu gerektirmez.

* **Sol Panel (Çeviri Merkezi / Translation Hub):**
  * **▶ Çeviriyi Başlat / ■ Çeviriyi Durdur:** Canlı sistemi tek tıkla başlatan ve durduran yüksek kontrastlı birincil buton.
  * **Connection Status:** PS5 konsolunun ve TV bağlantısının durumunu anlık renkli noktalarla (yeşil/turuncu/gri) bildirir.
  * **🔊 PC Oyun Sesi (Mute / Açık):** Oyunun sesi zaten HDMI kablosuyla televizyonunuzdan geldiği için, bilgisayarınızın hoparlöründen çift ses gelmesini tek tıkla sessize alır (Mute) veya dilediğinizde sesi açar.
  * **Son Altyazı:** Oyunda konuşulan son altyazıyı anlık olarak gösterir ve tek tıkla panoya kopyalama imkanı sunar.

* **Sağ Panel (Entegre Ayarlar & Kalibrasyon Paneli):**
  * **Üst Sekmeler (Segmented Control):** `[ 🖥️ Oyun Okuma Alanı ]`, `[ 📺 TV Görünümü ]`, `[ 🧠 Çeviri & Modeller ]`, `[ 🔗 Bağlantı & Sistem ]`, `[ 📖 Hızlı Rehber ]`.
  * **Oyun Ekranı Altyazı Okuma Alanı:** 16:9 canlı PS5 oyun görüntüsü üzerinde mavi kalibrasyon çerçevesiyle alt yazının okunacağı koordinatları belirleme.
  * **Akıllı TV Örtme & Otomatik Yerleşim:** Oyundaki orijinal İngilizce altyazının boyutunu ve koordinatlarını Vision OCR ile anlık hesaplayarak İngilizce yazıyı kapatır (`İngilizce altyazının üstünü örtsün`), üstüne koyar (`İngilizce altyazının üstünde`) veya altına yerleştirir.
  * **Hassas Kaydırıcılar:** Üst/Alt başlangıç sınırları ve Sol/Sağ sınır ayarları.
  * **Hızlı Seçenekler:** `Alt Orta (Standart)`, `Geniş Alt Bant`, `Tüm Alt Yarı`, `Üst Bölge (Görevler)` ve `Özel Kutu`.
  * **TV Özelleştirme:** Yazı tipi boyutu, alt mesafe oranı, arka plan opaklığı, renk paleti ve Türkçe Dublaj (TTS) desteği.
  * **Kısayol & OBS:** Yayıncılar için yerel OBS Browser Source overlay bağlantısı (`http://localhost:8787/obs`).

---

## 🎯 Platform Kurulum Rehberi (Hiç Kodlama Bilmeyenler İçin Adım Adım)

> ### 📄 Resimli & Adım Adım TV Kurulum Kılavuzu (PDF)
> Televizyonunuza (Android TV, LG webOS, Samsung Tizen) uygulamanın nasıl kurulacağını anlatan, ekran görüntülü ve detaylı Türkçe rehberimizi doğrudan indirebilirsiniz:
> 👉 **[GameTranslator TV Kurulum Rehberi (PDF)](GameTranslator_TV_Kurulum_Rehberi.pdf)** *(Masaüstünüzde ve bu depoda hazır olarak yer almaktadır)*

Aşağıdaki adımları takip ederek 2 dakika içinde oyunu Türkçe altyazıyla oynamaya başlayabilirsiniz.

---

### 1. 🍏 Mac (macOS Kurulumu - Apple Silicon, macOS 26 ve üstü)
> Yerel SwiftUI uygulamasıdır. PS5 Remote Play bağlantısı, PS5 eşleştirmesi, Vision OCR, çeviri, TV sunucusu ve TV
> kurulumu uygulamanın içindedir. **Node.js, Chiaki veya başka bir program kurmanız gerekmez.**
> 💡 **İndirme:** [GitLab Sürümler (Releases)](https://gitlab.com/sefflex/GameTranslator/-/releases) sayfasındaki son sürümden **`GameTranslator-macos.dmg`** dosyasını indirin.

#### 🟢 Kurulum
1. **DMG'yi açın:** İnen `GameTranslator-macos.dmg` dosyasına çift tıklayın.
2. **Uygulamalar'a sürükleyin:** Açılan pencerede **`GameTranslator`** simgesini yanındaki **`Applications`** (Uygulamalar) klasörüne sürükleyin.
3. **Başlatın:** Uygulamalar klasöründen GameTranslator'ı açın. Uygulama Developer ID ile imzalı ve Apple onaylıdır (notarized); "geliştirici doğrulanamadı" uyarısı çıkmaz.
4. **İzinler:**
   * **Yerel Ağ:** PS5'i ve TV'yi bulmak için ilk açılışta sorulan yerel ağ iznine **İzin Ver** deyin.
   * **Ekran Kaydı (yalnız Masaüstü / OBS kaynağında):** `Sistem Ayarları` ➔ `Gizlilik ve Güvenlik` ➔ `Ekran ve Sistem Sesi Kaydı` bölümünden **GameTranslator**'ı açın.
5. **Güncellemeler:** Uygulama yeni sürümleri kendisi bulur ve kurar (Sparkle). Elle denetlemek için menüden **Güncellemeleri Denetle**.

#### 🎮 PS5 eşleştirmesi (uygulamanın içinde)
1. PS5'te `Ayarlar` ➔ `Sistem` ➔ `Uzaktan Oynatma` ➔ **Cihaz Eşleştir**'i açın; ekranda 8 haneli kod görünür.
2. GameTranslator'da PS5 bölümünde konsolu seçin (yerel ağda kendiliğinden bulunur), PS5'te oturum açık olan kullanıcının PSN hesabıyla giriş yapın ve kodu girin.
3. Eşleştirme bir kez yapılır; sonraki açılışlarda uygulama konsola kendisi bağlanır.

#### 🛠️ Kaynak koddan derleme (geliştiriciler)
Gerekenler: Xcode 26 ve üstü, [XcodeGen](https://github.com/yonaskolb/XcodeGen) (`brew install xcodegen`). libchiaki bir kez `scripts/build-chiaki-macos.sh` ile derlenir (`third-party/build/CChiaki.xcframework`).
```bash
cd mac && xcodegen generate
xcodebuild -project GameTranslator.xcodeproj -scheme GameTranslator -configuration Release -destination 'platform=macOS' build
```
İmzalı, Apple onaylı DMG ve Sparkle appcast'i için: [`docs/mac-yayin.md`](docs/mac-yayin.md).

---

### 2. 🪟 PC (Windows Yerel Masaüstü Kurulumu - Windows 10 / 11)
> C# / .NET 10, WPF ve DirectML / Windows Media OCR altyapısıyla çalışan yerel, donanım hızlandırmalı Windows masaüstü uygulamasıdır.  
> 💡 **Hızlı İndirme:** [GitLab Sürümler (Releases)](https://gitlab.com/sefflex/GameTranslator/-/releases/v1.5.0) sayfasından hazır kurulum sihirbazını (**`GameTranslator-1.5.0-Setup.exe`**) veya taşınabilir paketi (**`GameTranslator-win-Portable.zip`**) indirebilirsiniz.

#### 🟢 Yöntem A: Hazır Kurulum Sihirbazı ile Tek Tıkla Kurulum (Önerilen)
1. **Releases'ten İndirin:** [GitLab Releases](https://gitlab.com/sefflex/GameTranslator/-/releases/v1.5.0) bölümünden **`GameTranslator-1.5.0-Setup.exe`** dosyasını indirin.
2. **Kurulum Sihirbazını Çalıştırın:** **`GameTranslator-1.5.0-Setup.exe`** dosyasına çift tıklayın ve kurulum otomatik olarak tamamlanır.
   * *Neler Yapar:* Gerekli tüm bileşenleri, yerel çeviri ve OCR kütüphanelerini hızlıca kurar, Windows güvenlik izinlerini otomatik ayarlar.
   * *Kısayollar:* Masaüstünüze ve Başlat Menünüze şık `GameTranslator` ikonunu bırakır.
   * *Kaldırma (Uninstall):* İstenildiği zaman Windows *Ayarlar › Yüklü Uygulamalar* (Program Ekle/Kaldır) bölümünden tek tıkla sistemden tertemiz kaldırılabilir.
3. **📦 Taşınabilir (Portable / Kurulumsuz) Seçenek:**
   * Bilgisayarına hiçbir şey kurmak istemeyenler [GitLab Releases](https://gitlab.com/sefflex/GameTranslator/-/releases/v1.5.0) sayfasından **`GameTranslator-win-Portable.zip`** arşivini indirip herhangi bir klasöre çıkartabilir ve içindeki **`GameTranslator.exe`** dosyasına çift tıklayarak doğrudan çalıştırabilir!
4. **⚠️ Windows Güvenlik İpuçları (İlk Kez Açarken):**
   * **Windows Defender "Windows kişisel bilgisayarınızı korudu" (SmartScreen) derse:**  
     Mavi penceredeki **`Ek bilgi`** yazısına tıklayın, ardından altta açılan **`Yine de çalıştır`** butonuna basın. (Açık kaynaklı ve dijital imza sertifikası satın alınmamış yeni bağımsız projelerde standarttır, %100 güvenlidir).
   * **Windows Güvenlik Duvarı (Ağ İzni) uyarısı çıkarsa:**  
     PS5 konsolunuzu ve TV uygulamasını yerel ağda otomatik bulabilmesi ve yayını aktarabilmesi için çıkan onay penceresinde **"Özel ağlar (Ev veya iş ağı)"** kutucuğunu işaretleyip **`Erişime izin ver`** butonuna basın.

#### 🛠️ Yöntem B: Kaynak Koddan Tek Tıkla Başlatma veya Derleme (Geliştiriciler)
Eğer GitHub'dan kaynak kodları (`ZIP` veya `git clone`) ile indirdiyseniz:
1. **Tek Tıkla Başlatma:** Proje klasöründeki **`GameTranslator.bat`** dosyasına çift tıklayın. Bilgisayarınızdaki .NET SDK ile proje saniyeler içinde derlenir ve açılır.
2. **Tek Tıkla Bağımsız `.exe` Olarak Derlemek:**
   * Klasördeki **`Derle-Windows.bat`** dosyasına çift tıklayın. Sistem tüm projeyi tek parça bağımsız (Self-Contained) Windows uygulaması olarak derler ve `bin/` klasörüne **`GameTranslator.exe`** olarak kaydeder.
3. **💻 Konsoldan Çalıştırma (PowerShell / CMD):**
   ```cmd
   dotnet run --project "windows/src/GameTranslator.App/GameTranslator.App.csproj" -c Release
   ```

---

### 3. 📺 Akıllı TV (Smart TV Companion Uygulamaları)
> TV'niz HDMI'daki oyun görüntüsünü oynatırken, üzerine şeffaf bir OSD penceresi açarak Türkçe altyazıyı basar. Hazır derlenmiş paketler `tv/packages/` klasöründedir.
> 
> 💡 **Tüm TV Modelleri İçin Kapsamlı Görsel Rehber:**  
> Televizyonunuza yükleme yaparken görsellerle adım adım takip edebileceğiniz **[GameTranslator TV Kurulum Rehberi (PDF)](GameTranslator_TV_Kurulum_Rehberi.pdf)** belgesine göz atabilirsiniz.

* **TCL / Google TV / Android TV (Sony, Philips, Xiaomi vb.):**
  * **Hazır Paket Dosyası:** `tv/packages/gametranslator-androidtv_1.0.0.apk`
  * **Kurulum Yöntemi 1 (USB ile - En Kolayı):**  
    `gametranslator-androidtv_1.0.0.apk` dosyasını herhangi bir USB flash belleğe kopyalayın, TV'nize takın ve televizyondaki "Dosya Yöneticisi" veya "File Commander" ile APK'ya tıklayıp kurun.
  * **Kurulum Yöntemi 2 (Wi-Fi / Ağ Üzerinden):**  
    Bilgisayarınızdan TV'nin IP adresine kablosuz olarak kurabilirsiniz:
    ```bash
    adb connect <TV-IP-ADRESI>
    adb install tv/packages/gametranslator-androidtv_1.0.0.apk
    ```
  * Televizyonda uygulamayı açıp PS5'in bağlı olduğu HDMI portunu (örneğin HDMI 1) seçin.
* **LG TV (webOS):**
  * **Yöntem 1 (Kalıcı Uygulama - Önerilen):**  
    1. LG TV'nizden LG Content Store'u açıp ücretsiz **"Developer Mode"** uygulamasını kurun ve LG hesabınızla giriş yapın.
    2. Bilgisayarınıza ücretsiz **[webOS Dev Manager](https://github.com/webosbrew/dev-manager-desktop/releases)** indirin ve TV'nizin IP adresini girip bağlanın.
    3. GameTranslator'ın TV ekranındaki *"LG IPK Dosyasını Göster"* butonuna basarak çıkan `com.gametranslator.tv_1.0.0_all.ipk` paketini webOS Dev Manager'a sürükleyip TV'ye kurun. TV'de uygulamayı açın.
  * **Yöntem 2 (Sıfır Kurulum - En Hızlı Yol - TV Web Tarayıcısı):**  
    1. LG TV kumandasından **Web Tarayıcısı** uygulamasını açın.
    2. Adres çubuğuna bilgisayarınızın yerel IP adresini yazın:  
       👉 `http://<BILGISAYAR-IP-ADRESI>:8787` *(Örn: `http://192.168.1.50:8787`)*
    3. Tarayıcıyı tam ekran yapın. Çeviri başladığı an altyazılar TV ekranınızda canlı olarak akar!

* **Samsung TV (Tizen):**
  * **Yöntem 1 (Apps2Samsung ile Kurulum):**  
    1. TV'de Geliştirici Modunu açın (Uygulamalar menüsünde kumandadan `1-2-3-4-5` tuşlayarak).
    2. Bilgisayarınızda **Apps2Samsung** programını açıp TV IP'nizi girin.
    3. `GameTranslator-Samsung-Tizen-v1.0.0.wgt` dosyasını seçip **Install** butonuna basın ve TV'de uygulamayı açın.
  * **Yöntem 2 (TV Web Tarayıcısı):**  
    1. Samsung TV'nin dahili web tarayıcısını açıp `http://<BILGISAYAR-IP-ADRESI>:8787` adresini girin ve tam ekran yapın.

---

### 4. 📱 Mobil Cihazlar & Tabletler (iOS / Android) — 🧪 [Test Aşamasında]
> ⚠️ **Test ve Geliştirme Aşaması:** Akıllı telefonlar ve tabletler (iOS & Android) üzerinden canlı altyazı akışı ve ikinci ekran companion deneyimi şu an **test aşamasındadır (Beta)**.
> * **Geçici Test Yöntemi:** Telefonunuz veya tabletiniz bilgisayarınızla aynı Wi-Fi ağına bağlıyken, mobil tarayıcınızdan (Safari / Chrome) `http://<BILGISAYAR-IP-ADRESI>:8787/obs` adresini açarak altyazıları mobil ekranınızda canlı olarak takip edebilirsiniz.
> * Yerel mobil uygulamalar çok yakında testleri tamamlandığında kullanıma sunulacaktır.
> * Mobil uygulamamız geliştiriliyor. Tahmini 2 gün.
---

## 🎮 PlayStation 5 Ayarı (Kumanda Neden Kopmaz?)

PlayStation normalde Remote Play açılınca elinizdeki kumandayı televizyondan koparır. Bunu aşmak son derece basittir:
1. PS5'te `Ayarlar` ➔ `Sistem` ➔ `Uzaktan Oynatma (Remote Play)` ➔ **Uzaktan Oynatmayı Etkinleştir** seçeneğini **AÇIK** yapın.
2. PS5'inizde **ücretsiz ikinci bir kullanıcı / PSN hesabı** ekleyin (örneğin: `oyunceviri@gmail.com`).
3. **Nasıl Oynayacaksınız?**
   - TV karşısında **kendi ana hesabınızı** açıp kumandanızı elinize alın.
   - Bilgisayar ise arka planda bu **ikinci hesapla** konsola bağlanır.
   - Böylece DualSense kumandanız TV'den **asla kopmaz**!

---

## 🧠 Hangi Çeviri Modeli Ne İşe Yarar?

| Model | Nasıl Çalışır? | Ne Zaman Tercih Edilmeli? |
| :--- | :--- | :--- |
| **🎮 Hazır Oyun Yaması & Topluluk Paketi** | Oyunun orijinal Türkçe yama metinlerini (`.json` / `.txt` / `.srt`) doğrudan eşler. | **0 ms gecikme ve %100 profesyonel insan çevirisi kalitesi sağlar.** Topluluk yamaları veya el çevirileri için kullanılır. Yamada olmayan ara cümleleri otomatik yapay zekayla tamamlar. |
| **1. Apple Yerel (NPU)** | Mac'inizin Neural Engine (NPU) yapay zeka çipini kullanır. | **0 ms gecikme sağlar.** Tamamen internetsiz, çevrimdışı, kotasız ve ücretsizdir. |
| **2. Google Gemini 2.5 Flash** | Google Gemini API (AI Studio). | GTA 6 gibi oyunlardaki **sokak argosu, küfürler, şakalar ve hikaye bağlamını** en zeki ve en doğal Türkçeyle çeviren yapay zeka modelidir. |
| **3. DeepL API** | DeepL Free / Pro API. | Dünyanın en bilinen profesyonel çeviri motorudur. Kusursuz dilbilgisi için tercih edilir. |
| **4. Yerel Derin Öğrenme** | Bilgisayarınızın CPU/GPU'sunda yerel çalışan MarianMT / DirectML sinir ağı modeli. | İnternetsiz yerel yapay sinir ağı çevirisi. |

---

## 🎮 Topluluk Oyun Yamaları (Community Game Patches)

GameTranslator, fan çeviri gruplarının veya topluluk üyelerinin hazırladığı hazır yama dosyalarını (`.json`, `.txt`, `.srt`) doğrudan destekler. 

* 📁 Hazır oyun yamaları için GitLab depomuzdaki [`patches/`](patches/) klasörünü ziyaret edebilir ve dilediğiniz oyunu indirip tek tıkla uygulamaya yükleyebilirsiniz.
* 🛠️ Kendi yama dökümlerinizi GameTranslator formatına dönüştürmek için [`scripts/patch_converter.py`](scripts/patch_converter.py) aracını kullanabilirsiniz.

---

## 📁 Proje Klasör Rehberi

```text
GameTranslate/
├── mac/                            # 🍏 macOS Yerel Uygulaması (SwiftUI, Apple Vision OCR, NPU)
│   ├── project.yml                 # XcodeGen proje dosyası (GTNative motoru, Sparkle)
│   ├── GameTranslator/             # Uygulama kaynakları, varlıklar ve Info.plist
│   └── GameTranslatorTests/        # Birim testleri
│
├── mobile/ios/GTNative/            # 📦 Ortak yerel motor (PS5/Xbox oturumu, okuma, çeviri, TV sunucusu ve kurulumu; iPhone ve Mac)
│
├── patches/                        # 🎮 Topluluk Oyun Yamaları Deposu (0ms Hazır Türkçe Altyazılar)
│   ├── README.md                   # Yama ekleme ve katkı rehberi
│   └── ornek_oyun_yamasi.json      # Örnek topluluk yaması
│
├── windows/                        # 🪟 Windows Yerel Uygulaması (.NET 10, C#, WPF, DirectML)
│   ├── GameTranslator.Windows.slnx # Visual Studio / Rider Çözümü
│   ├── src/                        # Modüller (App, Core, RemotePlay, TvInstall)
│   └── native/                     # C/C++ donanım hızlandırma katmanı
│
├── tv/                             # 📺 Akıllı TV Uygulamaları (Companion Apps)
│   ├── android/                    # Android TV & Google TV kaynak kodları (Java/Gradle)
│   ├── webos/                      # LG webOS TV şeffaf altyazı katmanı (HTML5/JS)
│   ├── tizen/                      # Samsung Tizen TV katmanı (Web App)
│   └── packages/                   # Doğrudan TV'ye yüklenebilir hazır derlenmiş paketler:
│       ├── gametranslator-androidtv_1.0.0.apk
│       ├── com.gametranslator.tv_1.0.0_all.ipk
│       └── gametranslator-samsung_1.0.0.wgt
│
├── core/                           # ⚙️ Çekirdek Kütüphane (Ağ, OCR gürültü filtreleme, senkronizasyon)
├── dictionaries/                   # 📚 Oyun sözlükleri (GTA 6 slang & community pack)
├── docs/                           # 📖 Detaylı kurulum rehberleri ve mimari dokümanlar
├── design/                         # 🎨 Vektör logolar, AppIcon ve tasarım bileşenleri
├── scripts/                        # 🛠️ TV paketleme ve derleme otomasyon araçları
│
├── GameTranslator.bat              # 🚀 Windows tek tıkla başlatıcı
├── README.md                       # Açık kaynak proje dokümantasyonu
└── LICENSE                         # AGPL-3.0 Açık Kaynak Lisansı
```

---

## 👨‍💻 Geliştiriciler İçin: Kodları Derleme

```bash
# 🍏 macOS Uygulamasını Derleme (Apple Silicon):
cd mac && xcodegen generate && xcodebuild -project GameTranslator.xcodeproj -scheme GameTranslator -configuration Release -destination 'platform=macOS' build

# 🍏 İmzalı + Apple onaylı DMG ve appcast (docs/mac-yayin.md):
./scripts/package-mac.sh

# 🪟 Windows Projesini Derleme ve Çalıştırma:
dotnet run --project windows/src/GameTranslator.App/GameTranslator.App.csproj

# 📺 Android TV APK'sını Kaynak Kodundan Derleme:
cd tv/android && ./gradlew assembleRelease

# ⚙️ Core Swift Kütüphanesini Derleme:
swift build --package-path core
```

---

## ⚖️ Lisans & Telif Hakkı

Bu proje **[GNU AGPL-3.0](LICENSE)** lisansı altında açık kaynak olarak sunulmaktadır.  
Bu proje Sinan Yorulmaz'ın [CouchSubs](https://github.com/yorulmazsinan/couchsubs) projesinden türetilmiştir, 10 Kasım 2026'dan itibaren geliştirilmiş ve değiştirilmiştir.

* Copyright (C) 2026 Sinan Yorulmaz ([CouchSubs](https://github.com/yorulmazsinan/couchsubs))
* Copyright (C) 2026 Sefflex ([GameTranslator](https://gitlab.com/sefflex/GameTranslator) geliştirmeleri ve değişiklikleri)

Çekirdek ağ ve video yakalama altyapısında açık kaynaklı [chiaki-ng](https://github.com/chiaki-ng/chiaki-ng) projesinin temellerinden de yararlanılmıştır.
