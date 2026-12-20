@echo off
chcp 65001 >nul
rem SPDX-License-Identifier: AGPL-3.0-only
rem GameTranslator Windows sürümü: kurulum dosyası (Setup.exe) ve otomatik güncelleme paketini üretir.
rem Hiçbir şeyi bir yere yüklemez. Yükleme ayrı adımdır (scripts\publish-gitlab-release.py).
rem Gerekenler (bir kez): .NET 10 SDK, Node.js 22, Velopack aracı (dotnet tool install -g vpk --version 1.2.161;
rem uygulamadaki Velopack kütüphanesiyle aynı sürüm).
title GameTranslator Windows sürümü
cd /d "%~dp0"
setlocal

echo ======================================================================
echo   GameTranslator Windows sürümü
echo ======================================================================
echo.

for %%T in (dotnet node npm vpk) do (
    where %%T >nul 2>nul
    if errorlevel 1 (
        echo [HATA] "%%T" bulunamadı.
        echo   dotnet: https://dotnet.microsoft.com/download  ^(.NET 10 SDK^)
        echo   node/npm: https://nodejs.org  ^(Node.js 22 LTS^)
        echo   vpk: dotnet tool install -g vpk --version 1.2.161  ^(sonra bu pencereyi kapatıp yeniden açın^)
        pause
        exit /b 1
    )
)

rem Depoda tutulmayan ama sürüme girmesi gereken parçalar: eksikse proje onları sessizce atlar, uygulama bozuk çıkar.
set "MISSING="
if not exist "chiaki\*" set "MISSING=%MISSING% [chiaki\ - PS5 bağlantısı]"
if not exist "windows\build\ct2\python.exe" set "MISSING=%MISSING% [windows\build\ct2\ - internetsiz çeviri]"
if not exist "scripts\bin\node.exe" set "MISSING=%MISSING% [scripts\bin\node.exe - PS5 eşleştirme]"
if not exist "windows\native\bin\gametranslator_native.dll" set "MISSING=%MISSING% [windows\native\bin\gametranslator_native.dll - PS5 baglantisi (yoksa uygulama eski chiaki penceresine duser)]"
if not exist "windows\native\bin\gametranslator_smooth.dll" set "MISSING=%MISSING% [windows\native\bin\gametranslator_smooth.dll - akici ekran (kurulu 1.9.4 klasorunden)]"
if defined MISSING (
    echo [HATA] Şu parçalar eksik:%MISSING%
    echo   Bunlar depoda yok; Emir'in Windows bilgisayarındaki GameTranslator klasöründen bu klasöre kopyalayın.
    pause
    exit /b 1
)

rem TV uygulaması paketleri: LG ve Android TV tv\packages'tan gelir. Samsung'un güncel paketi yalnız telefon uygulamasının
rem varlıklarında durur; oradan alınır. LG/Android TV kopyalanmaz: aynı adlı iki dosya yayımlamayı durdurur (NETSDK1152).
if not exist "dist\tv-app" mkdir "dist\tv-app"
copy /y "mobile\android\app\src\main\assets\tv-app\*.wgt" "dist\tv-app\" >nul || goto :fail
for %%F in (dist\tv-app\*.ipk dist\tv-app\*.apk dist\tv-app\*.wgt) do if exist "tv\packages\%%~nxF" del "dist\tv-app\%%~nxF"

rem Sürüm projeden okunur (GameTranslator.App.csproj içindeki <Version>).
for /f "usebackq delims=" %%V in (`powershell -NoProfile -Command "$x=[xml](Get-Content 'windows\src\GameTranslator.App\GameTranslator.App.csproj'); ($x.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)"`) do set "VER=%%V"
if "%VER%"=="" (
    echo [HATA] Sürüm okunamadı.
    pause
    exit /b 1
)
echo Sürüm: %VER%
echo.

echo [1/3] Xbox yardımcısı derleniyor...
pushd windows\xbox-bridge
call npm ci || goto :fail
call npm run build || goto :fail
rem Xbox yardımcısı Node 22 ile derlenir ve onun node.exe'si pakete girer (önceki sürümlerle aynı). PATH'te başka sürüm
rem varsa NODE22 ortam değişkeniyle Node 22'nin node.exe yolunu verin.
if defined NODE22 (
    copy /y "%NODE22%" dist\node.exe >nul || goto :fail
    goto :nodecopied
)
for /f "tokens=1 delims=." %%M in ('node -v') do if not "%%M"=="v22" echo [UYARI] PATH'teki Node %%M; önceki sürümler Node 22 ile çıktı. NODE22 değişkeniyle Node 22'yi gösterin.
for /f "delims=" %%N in ('where node') do (
    copy /y "%%N" dist\node.exe >nul || goto :fail
    goto :nodecopied
)
:nodecopied
popd

echo [2/3] Uygulama derleniyor...
if exist publish rmdir /s /q publish
dotnet publish "windows\src\GameTranslator.App\GameTranslator.App.csproj" -c Release -r win-x64 --self-contained -o publish || goto :fail
if not exist "publish\gametranslator_native.dll" (echo HATA: publish icinde gametranslator_native.dll yok & goto :fail)
if not exist "publish\gametranslator_smooth.dll" (echo HATA: publish icinde gametranslator_smooth.dll yok & goto :fail)

echo [3/3] Kurulum dosyası ve güncelleme paketi hazırlanıyor...
rem Paket adı GameTranslator kalmalı: kurulu uygulamalar güncellemeyi bu adla tanır.
rem 1.7.4-1.8.49 yayınlarındaki ayarlar: kanal win (releases.win.json), simge, kısayollar, WebView2 ön koşulu.
vpk pack --packId GameTranslator --packVersion %VER% --packDir publish --mainExe GameTranslator.exe --channel win --packTitle GameTranslator --packAuthors Sefflex --icon "windows\src\GameTranslator.App\Assets\GameTranslator.ico" --shortcuts Desktop,StartMenuRoot --framework webview2 --outputDir releases || goto :fail

echo.
echo ======================================================================
echo   Bitti. releases klasöründe:
echo     GameTranslator-win-Setup.exe        ^(kurulum dosyası^)
echo     GameTranslator-%VER%-full.nupkg  ve  releases.win.json  ^(otomatik güncelleme^)
echo.
echo   Yayınlamadan önce Setup.exe'yi kurup deneyin. Yükleme ayrı adımdır:
echo     python scripts\publish-gitlab-release.py --dir releases
echo ======================================================================
start "" releases
pause
exit /b 0

:fail
echo.
echo [HATA] Bir adım başarısız oldu; yukarıdaki mesaja bakın.
popd 2>nul
pause
exit /b 1
