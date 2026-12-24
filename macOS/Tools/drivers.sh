#!/bin/bash
# Build pinned, dynamically replaceable libraries. No system/Homebrew clients.
set -euo pipefail
cd "$(dirname "$0")/../.."
[[ $(uname -m) == arm64 ]] || { echo "An Apple Silicon build host is required" >&2; exit 1; }
cache="$PWD/.build/mac-drivers"
downloads="$PWD/.build/sdk-src"
mkdir -p "$cache" "$downloads"
stamp=$(shasum -a 256 macOS/Tools/drivers.sh | cut -d' ' -f1)
if [[ -f "$cache/.ready" && $(cat "$cache/.ready") == "$stamp" ]]; then exit 0; fi
command -v cmake >/dev/null || { echo "Install CMake 3.31 to build the drivers" >&2; exit 1; }
cmake_dir=$(dirname "$(command -v cmake)")
stage=$(mktemp -d /private/tmp/mydbconsole-drivers.XXXXXXXX)
echo "Compiling drivers, log: $stage/build.log"
exec 3>&2 > "$stage/build.log" 2>&1
trap 'if (( $? )); then tail -40 "$stage/build.log" >&3; fi' EXIT
cd "$stage"
export MACOSX_DEPLOYMENT_TARGET=13.0 CMAKE_POLICY_VERSION_MINIMUM=3.5
export PATH="$cmake_dir:$stage/buildtools/bin:/usr/bin:/bin:/usr/sbin:/sbin"
prefix="$stage/install/usr/local"
mkdir -p include Frameworks licenses
fetch() {
  local dir="$1" url="$2" sha="$3" file="$downloads/${2##*/}"
  if [[ ! -f "$file" ]]; then
    /usr/bin/curl --proto '=https' --proto-redir '=https' -fsSL --retry 3 "$url" -o "$file.part"
    mv "$file.part" "$file"
  fi
  echo "$sha  $file" | shasum -a 256 -c -
  mkdir "$dir"
  tar -xf "$file" -C "$dir" --strip-components=1
  echo "$sha  $url" >> licenses/SOURCES
}

fetch mariadb-connector-c https://archive.mariadb.org/connector-c-3.4.12/mariadb-connector-c-3.4.12-src.tar.gz 212f15c99175e4b167c765576bec69f893809099957f78fca29b4f1b921c09d7
fetch libpq https://ftp.postgresql.org/pub/source/v19.0/postgresql-19.0.tar.bz2 a89fd70efbad6a08c7dbed8d4872e3af30170d9e5ca9dc7906523be95b4e692d
fetch openssl https://github.com/openssl/openssl/releases/download/openssl-3.5.10/openssl-3.5.10.tar.gz 809c73022dfbda5dc7c6c6908cb838d59cbbace61c02f4e6b5cbf0b3c456ca03
fetch bison https://ftpmirror.gnu.org/bison/bison-3.8.2.tar.xz 9bba0214ccf7f1079c5d59210045227bcf619519840ebfa80cd3849cff5a5bf2

# Avoid embedding local build paths in OpenSSL configuration or load commands.
(
  cd openssl
  perl ./Configure darwin64-arm64-cc shared no-tests no-module --prefix=/usr/local \
    --libdir=lib --openssldir=/etc/ssl -mmacosx-version-min=13.0 -Wl,-headerpad_max_install_names
  make -j6 build_sw
  make DESTDIR="$stage/install" install_sw
) &
tls_build=$!
(
  cd bison
  ./configure --prefix="$stage/buildtools"
  make -j4
  make install
)
wait "$tls_build"
# configure executes probes before the final app layout is available.
for lib in "$prefix"/lib/lib{crypto,ssl}.3.dylib; do
  install_name_tool -id "$lib" -change /usr/local/lib/libcrypto.3.dylib "$prefix/lib/libcrypto.3.dylib" "$lib"
  codesign --force --sign - "$lib"
done

cmake -S mariadb-connector-c -B connector -DCMAKE_BUILD_TYPE=Release -DCMAKE_INSTALL_PREFIX=/usr/local \
  -DCMAKE_OSX_DEPLOYMENT_TARGET=13.0 -DWITH_CURL=OFF -DWITH_UNIT_TESTS=OFF -DWITH_EXTERNAL_ZLIB=ON \
  -DWITH_SSL=OPENSSL -DOPENSSL_ROOT_DIR="$prefix" -DCLIENT_PLUGIN_CACHING_SHA2_PASSWORD=STATIC \
  -DCLIENT_PLUGIN_SHA256_PASSWORD=STATIC -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-headerpad_max_install_names" \
  -DCMAKE_C_FLAGS="-ffile-prefix-map=$stage=."
cmake --build connector -j 6 --target libmariadb
for auth in mysql_native_password caching_sha2_password sha256_password; do
  grep -q "&${auth}_client_plugin" connector/libmariadb/ma_client_plugin.c
done

(
  cd libpq
  CPPFLAGS="-I$prefix/include" LDFLAGS="-L$prefix/lib -Wl,-headerpad_max_install_names" \
    ./configure --without-readline --without-icu --with-ssl=openssl --without-ldap --without-zstd --without-lz4 --disable-nls
  make -C src/interfaces/libpq -j6
)

cp -R mariadb-connector-c/include/. include/
cp connector/include/*.h libpq/src/interfaces/libpq/libpq-fe.h libpq/src/include/postgres_ext.h include/
cp mariadb-connector-c/COPYING.LIB licenses/MariaDB-LGPL-2.1
cp "$downloads/mariadb-connector-c-3.4.12-src.tar.gz" licenses/
cp libpq/COPYRIGHT licenses/PostgreSQL
cp openssl/LICENSE.txt licenses/OpenSSL
cp "$prefix"/lib/lib{crypto,ssl}.3.dylib connector/libmariadb/libmariadb.3.dylib \
  libpq/src/interfaces/libpq/libpq.5.dylib Frameworks/
for lib in Frameworks/*.dylib; do
  chmod u+w "$lib"
  install_name_tool -id "@rpath/${lib##*/}" \
    -change "$prefix/lib/libssl.3.dylib" @loader_path/libssl.3.dylib \
    -change "$prefix/lib/libcrypto.3.dylib" @loader_path/libcrypto.3.dylib "$lib"
  lipo "$lib" -verify_arch arm64
  otool -L "$lib" | tail -n +3 | awk '$1 !~ /^(@loader_path\/|\/usr\/lib\/|\/System\/Library\/)/ {print; exit 1}'
  codesign --force --sign - "$lib"
done
for dir in Frameworks include licenses; do
  if [[ -d "$cache/$dir" ]]; then mv "$cache/$dir" "old-$dir"; fi
  mv "$dir" "$cache/"
done
echo "$stamp" > "$cache/.ready"
cd "$cache"
rm -rf "$stage"
