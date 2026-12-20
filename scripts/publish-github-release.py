#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""Yeni sürümü GitHub'a yükler: indirme sürümü (vX.Y.Z) ve uygulamaların baktığı sabit güncelleme kanalı (updates).

Kullanım:
    python3 scripts/publish-github-release.py --version 1.9.5 --windows <vpk çıktısı> --mac dist/mac \\
        --file <telefon apk> --file <tv paketi> ... --notes notlar.md            # yalnız ne yapılacağını yazar
    ... aynı komut --yes                                                        # gerçekten yükler

Gerekenler: GitHub CLI (`gh`), Sefflex/GameTranslator'a yazma yetkisiyle oturum açılmış (`gh auth status`).

Ne yüklenir, nereye:
  vX.Y.Z sürümü ("en son" işaretlenir; site ve "son sürüm" bağlantıları bunu gösterir)
      GameTranslator-win-Setup.exe, GameTranslator-macos.dmg ve --file ile verilenler (telefon APK'sı, TV paketleri)
  updates sürümü (ön sürüm işaretli, hiçbir zaman "en son" sayılmaz; yalnız uygulamalar okur)
      GameTranslator-x.y.z-full.nupkg  (önce: Windows güncelleme dosyası)
      appcast.xml                      (Mac, Sparkle; içindeki DMG bağlantısı vX.Y.Z sürümüne gider)
      releases.win.json                (en son: Windows listesi, dosyası hazır olmayan bir sürümü hiç göstermesin)

Uygulamalardaki adresler: windows/src/GameTranslator.App/GameTranslator.App.csproj (GameTranslatorUpdateUrl) ve
mac/project.yml (SUFeedURL). GitLab'dan geçiş: docs/github-gecis.md.
"""
import argparse
import hashlib
import json
import pathlib
import re
import subprocess
import sys
import urllib.request

REPO = "Sefflex/GameTranslator"
CHANNEL_TAG = "updates"
CHANNEL = f"https://github.com/{REPO}/releases/download/{CHANNEL_TAG}"
SETUP = "GameTranslator-win-Setup.exe"
DMG = "GameTranslator-macos.dmg"
CHANNEL_NOTES = ("Uygulamaların otomatik güncelleme kanalı (Windows: releases.win.json, Mac: appcast.xml). "
                 "Kullanıcılar için değildir; indirmeler için en son sürüme bakın. Elle silmeyin ya da değiştirmeyin.")


def sha256(path: pathlib.Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def windows_files(directory: pathlib.Path, version: str):
    """Kurulum dosyası, kanal dosyaları (paketler önce, liste en son); liste ile dosyalar tutarsızsa hata."""
    listing = directory / "releases.win.json"
    if not listing.is_file():
        raise SystemExit(f"releases.win.json yok: {directory}")
    assets = json.loads(listing.read_text(encoding="utf-8")).get("Assets") or []
    if not any(asset.get("Version") == version and asset.get("Type") == "Full" for asset in assets):
        raise SystemExit(f"releases.win.json'da {version} için tam paket yok")
    packages = []
    for asset in assets:
        path = directory / asset["FileName"]
        if not path.is_file():
            raise SystemExit(f"listede var, klasörde yok: {asset['FileName']}")
        if path.stat().st_size != asset["Size"] or sha256(path) != asset["SHA256"].upper():
            raise SystemExit(f"dosya listeyle uyuşmuyor (boyut ya da SHA-256): {asset['FileName']}")
        packages.append(path)
    setup = directory / SETUP
    if not setup.is_file():
        raise SystemExit(f"{SETUP} yok: {directory}")
    return setup, packages, listing


def mac_files(directory: pathlib.Path, version: str):
    """DMG ve appcast; appcast bu sürümü ve vX.Y.Z'deki DMG'yi göstermeli (yoksa Mac güncellemesi kırılır)."""
    dmg, appcast = directory / DMG, directory / "appcast.xml"
    if not dmg.is_file() or not appcast.is_file():
        raise SystemExit(f"{DMG} ya da appcast.xml yok: {directory} (scripts/package-mac.sh tam yayın modunda çalışmalı)")
    text = appcast.read_text(encoding="utf-8")
    shown = re.search(r"<sparkle:shortVersionString>([^<]+)<", text)
    if not shown or shown.group(1).strip() != version:
        raise SystemExit(f"appcast.xml başka sürümü gösteriyor: {shown.group(1) if shown else '?'}")
    expected = f"https://github.com/{REPO}/releases/download/v{version}/{DMG}"
    if f'url="{expected}"' not in text:
        raise SystemExit(f"appcast.xml'deki DMG bağlantısı {expected} değil")
    length = re.search(r'length="(\d+)"', text)
    if not length or int(length.group(1)) != dmg.stat().st_size:
        raise SystemExit("appcast.xml'deki boyut DMG ile uyuşmuyor")
    return dmg, appcast


def gh(*args: str, check: bool = True) -> subprocess.CompletedProcess:
    return subprocess.run(["gh", *args], text=True, capture_output=True, check=check)


def release_exists(tag: str) -> bool:
    return gh("release", "view", tag, "--repo", REPO, check=False).returncode == 0


def upload(tag: str, paths: list[pathlib.Path]) -> None:
    for path in paths:
        print(f"  yükleniyor → {tag}: {path.name} ({path.stat().st_size / 1e6:.1f} MB)", flush=True)
        result = gh("release", "upload", tag, str(path), "--clobber", "--repo", REPO, check=False)
        if result.returncode:
            raise SystemExit(f"yüklenemedi: {path.name}: {result.stderr.strip()[:300]}")


def fetch(url: str) -> str:
    request = urllib.request.Request(url, headers={"User-Agent": "GameTranslator"})
    with urllib.request.urlopen(request, timeout=60) as response:
        return response.read().decode("utf-8")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--version", required=True, help="sürüm, ör. 1.9.5 (etiket v1.9.5 olur)")
    parser.add_argument("--windows", type=pathlib.Path, help="vpk çıktı klasörü (Setup.exe, releases.win.json, nupkg)")
    parser.add_argument("--mac", type=pathlib.Path, help="scripts/package-mac.sh çıktısı (dist/mac)")
    parser.add_argument("--file", type=pathlib.Path, action="append", default=[], help="ek indirme dosyası (APK, TV paketi)")
    parser.add_argument("--notes", type=pathlib.Path, help="sürüm notları (Markdown); yoksa kısa bir not yazılır")
    parser.add_argument("--yes", action="store_true", help="gerçekten yükle (verilmezse yalnız plan yazılır)")
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")

    version = args.version.removeprefix("v")
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise SystemExit("sürüm x.y.z biçiminde olmalı")
    if not args.windows and not args.mac:
        raise SystemExit("--windows ya da --mac verilmeli: kanal güncellenmeden yayımlanan sürüm uygulamalara ulaşmaz")
    tag = f"v{version}"
    downloads: list[pathlib.Path] = []
    channel: list[pathlib.Path] = []
    if args.windows:
        setup, packages, listing = windows_files(args.windows, version)
        downloads.append(setup)
    if args.mac:
        dmg, appcast = mac_files(args.mac, version)
        downloads.append(dmg)
    for extra in args.file:
        if not extra.is_file():
            raise SystemExit(f"dosya yok: {extra}")
        downloads.append(extra)
    # Sıra önemli: önce paketler, sonra appcast, en son Windows listesi.
    if args.windows:
        channel += packages
    if args.mac:
        channel.append(appcast)
    if args.windows:
        channel.append(listing)
    if len({path.name for path in downloads}) != len(downloads) or len({path.name for path in channel}) != len(channel):
        raise SystemExit("aynı adlı iki dosya var")

    print(f"Sürüm: {tag} ({'var, dosyaları güncellenir' if release_exists(tag) else 'yeni açılır'}; \"en son\" işaretlenir)")
    for path in downloads:
        print(f"  {path.name}  ({path.stat().st_size / 1e6:.1f} MB)")
    print(f"Güncelleme kanalı: {CHANNEL}/")
    for path in channel:
        print(f"  {path.name}  ({path.stat().st_size / 1e6:.1f} MB)")
    if not args.yes:
        print("Hiçbir şey yüklenmedi. Yüklemek için --yes ekle.")
        return 0

    if gh("auth", "status", check=False).returncode:
        raise SystemExit("gh oturumu yok: gh auth login")
    # 1. İndirme sürümü. Önce taslak açılır, dosyalar yüklenince yayımlanır: yarım sürüm "en son" görünmesin.
    if not release_exists(tag):
        notes = ["--notes-file", str(args.notes)] if args.notes else ["--notes", f"GameTranslator {version}"]
        result = gh("release", "create", tag, "--repo", REPO, "--title", f"GameTranslator {version}", "--draft",
                    "--target", "main", *notes, check=False)
        if result.returncode:
            raise SystemExit(f"sürüm açılamadı: {result.stderr.strip()[:300]}")
    upload(tag, downloads)
    result = gh("release", "edit", tag, "--repo", REPO, "--draft=false", "--latest", check=False)
    if result.returncode:
        raise SystemExit(f"sürüm yayımlanamadı: {result.stderr.strip()[:300]}")

    # 2. Güncelleme kanalı: kurulu uygulamalar bundan sonra yeni sürümü görür.
    if not release_exists(CHANNEL_TAG):
        result = gh("release", "create", CHANNEL_TAG, "--repo", REPO, "--title", "Güncelleme kanalı (uygulamalar için)",
                    "--prerelease", "--latest=false", "--target", "main", "--notes", CHANNEL_NOTES, check=False)
        if result.returncode:
            raise SystemExit(f"kanal açılamadı: {result.stderr.strip()[:300]}")
    upload(CHANNEL_TAG, channel)

    # 3. Uygulamaların yapacağı gibi anahtarsız okunup doğrulanır.
    if args.windows:
        seen = {asset["Version"] for asset in json.loads(fetch(f"{CHANNEL}/releases.win.json")).get("Assets", [])}
        if version not in seen:
            raise SystemExit("Windows listesinde yeni sürüm görünmüyor")
        print(f"Windows kanalı: {', '.join(sorted(seen))}")
    if args.mac:
        if f"<sparkle:shortVersionString>{version}<" not in fetch(f"{CHANNEL}/appcast.xml"):
            raise SystemExit("Mac appcast'te yeni sürüm görünmüyor")
        print(f"Mac kanalı: {version}")
    print("Tamam: kurulu uygulamalar açılışta bu sürümü görecek.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
