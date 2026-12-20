# SPDX-License-Identifier: AGPL-3.0-only
# libgtnative.so: libchiaki (chiaki-ng) + MediaCodec çözücü + JNI köprüsü.
# chiaki-ng'nin kök CMakeLists'i Android'de kendi uygulamasını (android/app) da derlemek ister; burada yalnız
# kütüphanesi (third-party + lib) eklenir ve kök dosyanın yaptığı hazırlık elle yapılır.
cmake_minimum_required(VERSION 3.22)
project(gtnative C CXX)

set(CHIAKI_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../../../../../third-party/chiaki-ng" CACHE PATH "chiaki-ng kaynakları")
get_filename_component(CHIAKI_DIR "${CHIAKI_DIR}" ABSOLUTE)
if(NOT EXISTS "${CHIAKI_DIR}/lib/CMakeLists.txt")
	message(FATAL_ERROR "chiaki-ng bulunamadı: ${CHIAKI_DIR} (git clone --recurse-submodules https://github.com/streetpea/chiaki-ng third-party/chiaki-ng)")
endif()

# Kök CMakeLists'teki seçenekler: yalnız bağlantı, kayıt ve görüntü akışı.
set(CHIAKI_ENABLE_ANDROID ON)
set(CHIAKI_IS_SWITCH OFF)
set(CHIAKI_ENABLE_TESTS OFF)
set(CHIAKI_ENABLE_FFMPEG_DECODER OFF)
set(CHIAKI_ENABLE_PI_DECODER OFF)
set(CHIAKI_ENABLE_STEAM_SHORTCUT OFF)
set(CHIAKI_LIB_ENABLE_OPUS OFF)
set(CHIAKI_LIB_ENABLE_MBEDTLS OFF)
set(CHIAKI_LIB_OPENSSL_EXTERNAL_PROJECT OFF)
set(CHIAKI_USE_SYSTEM_JERASURE OFF)
set(CHIAKI_USE_SYSTEM_NANOPB OFF)
set(CHIAKI_USE_SYSTEM_CURL OFF)
set(CHIAKI_LIB_JSONC_EXTERNAL_PROJECT ON)
set(CHIAKI_LIB_MINIUPNPC_EXTERNAL_PROJECT ON)
set(CHIAKI_VERSION_MAJOR 1)
set(CHIAKI_VERSION_MINOR 10)
set(CHIAKI_VERSION_PATCH 1)
set(CHIAKI_VERSION ${CHIAKI_VERSION_MAJOR}.${CHIAKI_VERSION_MINOR}.${CHIAKI_VERSION_PATCH})

list(APPEND CMAKE_MODULE_PATH "${CHIAKI_DIR}/cmake")
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_POLICY_VERSION_MINIMUM 3.5)

# nanopb üreteci Python ister (protobuf ve grpcio-tools paketleriyle).
if(PYTHON_EXECUTABLE)
	set(Python_EXECUTABLE "${PYTHON_EXECUTABLE}" CACHE FILEPATH "" FORCE)
	set(Python3_EXECUTABLE "${PYTHON_EXECUTABLE}" CACHE FILEPATH "" FORCE)
endif()
find_package(PythonInterp 3 REQUIRED)

# OpenSSL: scripts/build-openssl-android.sh'in statik derlediği kütüphaneler libgtnative'in içine girer. Google'ın hazır
# paketi (prefab, com.android.ndk.thirdparty:openssl 1.1.1q) yalnız 4 KB hizalı libcrypto.so/libssl.so verir; Google Play
# 16 KB bellek sayfasını desteklemeyen paketi yayına almaz. Statik derleme yoksa (ör. Windows'ta; betik make ister) hazır
# pakete dönülür: o paket geliştirme içindir, mağazaya gönderilemez.
set(GT_STATIC_OPENSSL "${CMAKE_CURRENT_SOURCE_DIR}/../../../../../../third-party/build/android-openssl/${ANDROID_ABI}")
get_filename_component(GT_STATIC_OPENSSL "${GT_STATIC_OPENSSL}" ABSOLUTE)
if(EXISTS "${GT_STATIC_OPENSSL}/lib/libcrypto.a" AND EXISTS "${GT_STATIC_OPENSSL}/lib/libssl.a")
	set(GT_OPENSSL_INCLUDE "${GT_STATIC_OPENSSL}/include")
	set(GT_CRYPTO_LIB "${GT_STATIC_OPENSSL}/lib/libcrypto.a")
	set(GT_SSL_LIB "${GT_STATIC_OPENSSL}/lib/libssl.a")
	set(OPENSSL_USE_STATIC_LIBS TRUE)
else()
	message(WARNING "Statik OpenSSL yok (${GT_STATIC_OPENSSL}); hazır paketin 4 KB hizalı .so'ları kullanılıyor. "
		"Bu derleme Google Play'e gönderilemez: önce scripts/build-openssl-android.sh çalıştırın.")
	find_package(openssl REQUIRED CONFIG)
	get_target_property(GT_OPENSSL_INCLUDE openssl::crypto INTERFACE_INCLUDE_DIRECTORIES)
	get_target_property(GT_CRYPTO_LIB openssl::crypto IMPORTED_LOCATION)
	get_target_property(GT_SSL_LIB openssl::ssl IMPORTED_LOCATION)
endif()
set(OPENSSL_INCLUDE_DIR "${GT_OPENSSL_INCLUDE}" CACHE PATH "" FORCE)
set(OPENSSL_CRYPTO_LIBRARY "${GT_CRYPTO_LIB}" CACHE FILEPATH "" FORCE)
set(OPENSSL_SSL_LIBRARY "${GT_SSL_LIB}" CACHE FILEPATH "" FORCE)
find_package(OpenSSL REQUIRED)

add_subdirectory("${CHIAKI_DIR}/third-party" chiaki-third-party EXCLUDE_FROM_ALL)

add_definitions(-DCHIAKI_VERSION_MAJOR=${CHIAKI_VERSION_MAJOR} -DCHIAKI_VERSION_MINOR=${CHIAKI_VERSION_MINOR}
		-DCHIAKI_VERSION_PATCH=${CHIAKI_VERSION_PATCH} -DCHIAKI_VERSION=\"${CHIAKI_VERSION}\")

# json-c: chiaki-ng'nin JsoncExternalProject'i başlıklar için sembolik bağ kurar; Windows'ta yetki ister.
# Aynı iş burada başlıklar kopyalanarak yapılır.
include(FetchContent)
set(BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)
set(BUILD_TESTING OFF CACHE BOOL "" FORCE)
set(BUILD_APPS OFF CACHE BOOL "" FORCE)
set(DISABLE_EXTRA_LIBS ON CACHE BOOL "" FORCE)
set(DISABLE_BSON_OUTPUT ON CACHE BOOL "" FORCE)
FetchContent_Declare(json-c
	URL https://github.com/json-c/json-c/archive/refs/tags/json-c-0.17-20230812.tar.gz
)
FetchContent_MakeAvailable(json-c)
set(JSONC_PREFIX_INCLUDE_DIR "${CMAKE_BINARY_DIR}/_deps/json-c-prefix-include")
file(GLOB GT_JSONC_HEADERS "${json-c_SOURCE_DIR}/*.h")
file(COPY ${GT_JSONC_HEADERS} DESTINATION "${JSONC_PREFIX_INCLUDE_DIR}/json-c")

# miniupnpc: aynı nedenle (sembolik bağ) MiniupnpcExternalProject yerine burada.
set(UPNPC_BUILD_STATIC ON CACHE BOOL "" FORCE)
set(UPNPC_BUILD_SHARED OFF CACHE BOOL "" FORCE)
set(UPNPC_BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(UPNPC_BUILD_SAMPLE OFF CACHE BOOL "" FORCE)
set(UPNPC_NO_INSTALL ON CACHE BOOL "" FORCE)
FetchContent_Declare(miniupnpc
	URL https://github.com/miniupnp/miniupnp/archive/refs/tags/miniupnpc_2_2_8.tar.gz
	SOURCE_SUBDIR miniupnpc
)
FetchContent_MakeAvailable(miniupnpc)
set(MINIUPNPC_PREFIX_INCLUDE_DIR "${CMAKE_BINARY_DIR}/_deps/miniupnpc-prefix-include")
file(GLOB GT_UPNPC_HEADERS "${miniupnpc_SOURCE_DIR}/miniupnpc/include/*.h")
file(COPY ${GT_UPNPC_HEADERS} DESTINATION "${MINIUPNPC_PREFIX_INCLUDE_DIR}/miniupnpc")

add_subdirectory("${CHIAKI_DIR}/lib" chiaki-lib EXCLUDE_FROM_ALL)

add_library(gtnative SHARED gt_native.c gt_jni.c)
target_compile_options(gtnative PRIVATE -Wall)
target_link_libraries(gtnative chiaki-lib mediandk log android)
