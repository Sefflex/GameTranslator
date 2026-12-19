#!/bin/zsh
# SPDX-License-Identifier: AGPL-3.0-only
# Android uygulamasının Remote Play kütüphanesi (libgtnative) için OpenSSL'i statik derler.
#
# Neden: Google'ın hazır OpenSSL paketi (com.android.ndk.thirdparty:openssl 1.1.1q) yalnız paylaşımlı kütüphane verir ve
# libcrypto.so / libssl.so 4 KB sayfaya hizalıdır. Google Play 16 KB bellek sayfası desteklemeyen paketi yayına almıyor
# ("Uygulamanız 16 KB'lık bellek sayfası boyutlarını desteklemiyor"). Statik bağlanan OpenSSL libgtnative'in içine girer;
# pakette ayrı .so kalmaz, hizalamayı libgtnative'in bağlayıcısı (16 KB) belirler.
#
# Çıktı: third-party/build/android-openssl/<ABI>/{include,lib/libcrypto.a,lib/libssl.a}. CMakeLists.txt bu klasör varsa
# onu kullanır, yoksa hazır pakete döner (uyarı vererek).
# Kaynak: iOS betiğinin indirdiği OpenSSL ağacı (third-party/build/ios-work/archives/openssl, sürüm aynı) varsa o, yoksa
# indirilir. Gerekenler: Android NDK (ANDROID_NDK_ROOT; yoksa SDK'daki Flutter'ın sürümü), make, perl. Windows'ta çalışmaz.
# Ayarlar: ABIS ("arm64-v8a armeabi-v7a x86_64"), JOBS (paralel iş, varsayılan 4), MIN_SDK (24).
set -e
cd "${0:A:h}/.."

ROOT="$PWD"
OPENSSL_VERSION="3.5.4"
ABIS=(${=ABIS:-arm64-v8a armeabi-v7a x86_64})
JOBS="${JOBS:-4}"
MIN_SDK="${MIN_SDK:-24}"
NDK_VERSION="28.2.13676358"   # Flutter'ın varsayılanı (FlutterExtension.ndkVersion)
OUT="$ROOT/third-party/build/android-openssl"
WORK="$ROOT/third-party/build/android-openssl-work"

if [[ -z "$ANDROID_NDK_ROOT" ]]; then
  SDK="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Library/Android/sdk}}"
  ANDROID_NDK_ROOT="$SDK/ndk/$NDK_VERSION"
fi
[[ -d "$ANDROID_NDK_ROOT" ]] || { echo "HATA: NDK bulunamadı: $ANDROID_NDK_ROOT (ANDROID_NDK_ROOT verin)" >&2; exit 1; }
export ANDROID_NDK_ROOT
HOST_TAG=$(ls "$ANDROID_NDK_ROOT/toolchains/llvm/prebuilt" | head -1)
export PATH="$ANDROID_NDK_ROOT/toolchains/llvm/prebuilt/$HOST_TAG/bin:$PATH"

SRC="$ROOT/third-party/build/ios-work/archives/openssl"
if ! grep -qs "MAJOR=3" "$SRC/VERSION.dat" || ! grep -qs "MINOR=5" "$SRC/VERSION.dat" || ! grep -qs "PATCH=4" "$SRC/VERSION.dat"; then
  SRC="$WORK/openssl-$OPENSSL_VERSION"
  if [[ ! -d "$SRC" ]]; then
    mkdir -p "$WORK"
    curl -fsSL --retry 3 "https://github.com/openssl/openssl/releases/download/openssl-$OPENSSL_VERSION/openssl-$OPENSSL_VERSION.tar.gz" \
      | tar -xz -C "$WORK"
  fi
fi

for abi in $ABIS; do
  case $abi in
    arm64-v8a)   target=android-arm64 ;;
    armeabi-v7a) target=android-arm ;;
    x86_64)      target=android-x86_64 ;;
    x86)         target=android-x86 ;;
    *) echo "HATA: bilinmeyen ABI $abi" >&2; exit 1 ;;
  esac
  prefix="$OUT/$abi"
  if [[ -f "$prefix/lib/libcrypto.a" && -f "$prefix/.done-$OPENSSL_VERSION-$MIN_SDK" ]]; then
    echo "OpenSSL $abi hazır."
    continue
  fi
  echo "OpenSSL $OPENSSL_VERSION derleniyor: $abi"
  rm -rf "$WORK/$abi" "$prefix"
  mkdir -p "$WORK/$abi" "$prefix"
  # Yalnız kütüphaneler: paylaşımlı kütüphane, uygulamalar, testler, yüklenebilir modüller yok. PIC: libgtnative paylaşımlı.
  (cd "$WORK/$abi" && "$SRC/Configure" "$target" -D__ANDROID_API__="$MIN_SDK" no-shared no-tests no-module no-apps \
     no-docs --prefix="$prefix" --libdir=lib >/dev/null \
   && make -s -j"$JOBS" build_libs >/dev/null && make -s install_dev >/dev/null)
  touch "$prefix/.done-$OPENSSL_VERSION-$MIN_SDK"
done
echo "Bitti: $OUT"
