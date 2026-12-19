#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only
"""GameTranslator LG (webOS) TV paketini üretir.

Paket, LG'nin resmi aracı ares-package'ın (@webos-tools/cli 3.2.6, lib/package.js) ürettiğiyle aynı yapıdadır:
- data.tar.gz: usr/palm/applications/<id>/... ve usr/palm/packages/<id>/packageinfo.json
- control: Installed-Size ve webOS-Package-Format-Version: 2 satırlarıyla
- tar girdileri "./" önekisiz, ustar biçiminde

Eskiden packageinfo.json ve webOS-Package-Format-Version yoktu; webOS 5 ve sonrası (ör. LG CX) paketi
"ipk verified failed (errorCode -5)" diye reddediyordu.

Seçeneksiz çalıştırıldığında dosya adı eskisi gibidir (bilgisayar uygulaması tv/packages/..._1.0.0_all.ipk'yı bekler),
ama paketin içindeki sürüm her zaman appinfo.json'dakidir. Mobil uygulama paketi gerçek sürümlü adla üretir:
  python scripts/package-ipk.py --version auto --out-dir mobile/android/app/src/main/assets/tv-app
"""
import argparse
import io
import json
import os
import tarfile
import time

parser = argparse.ArgumentParser(description="GameTranslator LG (webOS) TV paketini üretir.")
parser.add_argument("--app-dir", default="tv/webos", help="webOS uygulama klasörü")
parser.add_argument("--out-dir", default="tv/packages", help="paketin yazılacağı klasör")
parser.add_argument("--version", default="1.0.0", help="dosya adındaki sürüm; 'auto' appinfo.json'daki sürümü kullanır")
args = parser.parse_args()

app_dir = args.app_dir
with open(os.path.join(app_dir, "appinfo.json"), encoding="utf-8") as f:
    appinfo = json.load(f)
package_id = appinfo["id"]
version = appinfo["version"]
file_version = version if args.version == "auto" else args.version

# Aynı kaynaktan aynı paket çıksın diye zaman damgası SOURCE_DATE_EPOCH'tan alınabilir.
mtime = int(os.environ.get("SOURCE_DATE_EPOCH", time.time()))


def tar_bytes(entries):
    """entries: (ad, içerik ya da None=klasör) listesi → gzip'li ustar."""
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w:gz", format=tarfile.USTAR_FORMAT) as tar:
        for name, content in entries:
            info = tarfile.TarInfo(name=name)
            info.mtime = mtime
            info.uid = info.gid = 0
            info.uname = info.gname = ""
            if content is None:
                info.type = tarfile.DIRTYPE
                info.mode = 0o755
                tar.addfile(info)
            else:
                info.size = len(content)
                info.mode = 0o644
                tar.addfile(info, io.BytesIO(content))
    return buffer.getvalue()


# --- data.tar.gz ---
app_prefix = f"usr/palm/applications/{package_id}"
pkg_prefix = f"usr/palm/packages/{package_id}"
app_files = []
for name in sorted(os.listdir(app_dir)):
    path = os.path.join(app_dir, name)
    if not os.path.isfile(path) or name.startswith("."):
        continue
    if len(name) != len(name.encode("utf-8")):
        raise SystemExit(f"Dosya adı yalnız İngilizce harf içermeli (opkg sınırı): {name}")
    with open(path, "rb") as f:
        app_files.append((f"{app_prefix}/{name}", f.read()))

packageinfo = (json.dumps({"id": package_id, "version": version, "app": package_id}, indent=2) + "\n").encode("utf-8")

data_entries = [
    ("usr/", None),
    ("usr/palm/", None),
    ("usr/palm/applications/", None),
    (f"{app_prefix}/", None),
    *app_files,
    ("usr/palm/packages/", None),
    (f"{pkg_prefix}/", None),
    (f"{pkg_prefix}/packageinfo.json", packageinfo),
]
data_tar = tar_bytes(data_entries)
installed_size = sum(len(content) for _, content in data_entries if content is not None)

# --- control.tar.gz ---
control = "\n".join([
    f"Package: {package_id}",
    f"Version: {version}",
    "Section: misc",
    "Priority: optional",
    "Architecture: all",
    f"Installed-Size: {installed_size}",
    "Maintainer: N/A <nobody@example.com>",
    "Description: This is a webOS application.",
    "webOS-Package-Format-Version: 2",
    "webOS-Packager-Version: x.y.x",
]) + "\n"
control_tar = tar_bytes([("control", control.encode("utf-8"))])


# --- ar ---
def ar_header(name, size):
    return (f"{name:<16}{mtime:<12}{0:<6}{0:<6}{'100644':<8}{size:<10}`\n").encode("ascii")


os.makedirs(args.out_dir, exist_ok=True)
out_path = os.path.join(args.out_dir, f"{package_id}_{file_version}_all.ipk").replace(os.sep, "/")
with open(out_path, "wb") as f:
    f.write(b"!<arch>\n")
    for name, content in [("debian-binary", b"2.0\n"), ("control.tar.gz", control_tar), ("data.tar.gz", data_tar)]:
        f.write(ar_header(name, len(content)))
        f.write(content)
        if len(content) % 2:
            f.write(b"\n")
print(f"Created {out_path} ({os.path.getsize(out_path)} bytes, version {version})")
