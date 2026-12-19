#!/usr/bin/env bash
# Builds the Linux AppImage for one architecture.
#
#   ./Install/Build-Linux-AppImage.sh            # host architecture
#   ./Install/Build-Linux-AppImage.sh linux-arm64
#
# Must run on Linux: NativeAOT cannot cross-compile from Windows. On an x64
# machine the ARM64 build additionally needs aarch64 binutils
# (aarch64-linux-gnu-objcopy, override with OBJCOPY=...).
#
# No appimagetool is needed: an AppImage is the official AppImage runtime
# followed by a SquashFS image. The runtimes are vendored under
# ThirdParty/AppImage (MIT), so the build works offline; override the runtime
# with APPIMAGE_RUNTIME=/path/to/runtime-<arch>.
#
# Output: bin/Release/GKME-v<version>-<rid>.AppImage
#
# The AppImage bundles libusb-1.0.so.0 for the AOA (USB without adb) transport
# from ThirdParty/libusb (x64 / arm64 builds), so the build does not depend on
# a matching libusb on the build host. Override the bundled library with
# GKME_LIBUSB_SO=/path.
set -euo pipefail

if [[ $# -ge 1 ]]; then
    RID="$1"
else
    case "$(uname -m)" in
        aarch64|arm64) RID="linux-arm64" ;;
        *)             RID="linux-x64" ;;
    esac
fi
CONFIG="${2:-Release}"

case "$RID" in
    linux-x64)   APPIMAGE_ARCH="x86_64";  LIBUSB_ARCH="x64" ;;
    linux-arm64) APPIMAGE_ARCH="aarch64"; LIBUSB_ARCH="arm64" ;;
    *) echo "usage: $0 [linux-x64|linux-arm64] [Release|Debug]" >&2; exit 2 ;;
esac

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CSPROJ="$REPO_ROOT/GKME.csproj"
PUBLISH_DIR="$REPO_ROOT/bin/$CONFIG/net10.0/$RID/publish"
RUNTIME="${APPIMAGE_RUNTIME:-$REPO_ROOT/ThirdParty/AppImage/runtime-$APPIMAGE_ARCH}"
BUILD_DIR="$REPO_ROOT/obj/appimage"
APPDIR="$BUILD_DIR/GKME.AppDir"
PAYLOAD="$BUILD_DIR/GKME-$RID.squashfs"

for tool in dotnet mksquashfs; do
    command -v "$tool" >/dev/null 2>&1 || {
        echo "missing required tool: $tool (install squashfs-tools)" >&2
        exit 1
    }
done
[[ -x "$RUNTIME" ]] || { echo "AppImage runtime not found or not executable: $RUNTIME" >&2; exit 1; }

VERSION="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$CSPROJ" | head -n1)"
VERSION="${VERSION:-0.0.0}"
SHORT_VERSION="$(echo "$VERSION" | cut -d. -f1-3)"
OUTPUT="$REPO_ROOT/bin/$CONFIG/GKME-v$SHORT_VERSION-$RID.AppImage"

# Locate a libusb-1.0.so.0 for the target architecture. The ELF e_machine
# field is checked with od (always present) so a cross build can never pack a
# host-architecture library by mistake.
find_libusb() {
    local machine
    case "$APPIMAGE_ARCH" in
        x86_64)  machine="3e00" ;;   # EM_X86_64, little endian
        aarch64) machine="b700" ;;   # EM_AARCH64, little endian
    esac

    is_matching_elf() {
        local file="$1" magic bytes
        [[ -f "$file" ]] || return 1
        magic="$(od -An -tx1 -N4 "$file" | tr -d ' \t\n')"
        [[ "$magic" == "7f454c46" ]] || return 1
        bytes="$(od -An -tx1 -j18 -N2 "$file" | tr -d ' \t\n')"
        [[ "$bytes" == "$machine" ]]
    }

    if [[ -n "${GKME_LIBUSB_SO:-}" ]]; then
        if is_matching_elf "$GKME_LIBUSB_SO"; then
            printf '%s\n' "$GKME_LIBUSB_SO"
            return 0
        fi
        echo "GKME_LIBUSB_SO does not point to a $APPIMAGE_ARCH ELF: $GKME_LIBUSB_SO" >&2
        return 2
    fi

    local bundled="$REPO_ROOT/ThirdParty/libusb/$LIBUSB_ARCH/libusb-1.0.so.0"
    if is_matching_elf "$bundled"; then
        printf '%s\n' "$bundled"
        return 0
    fi

    local triple
    case "$APPIMAGE_ARCH" in
        x86_64)  triple="x86_64-linux-gnu" ;;
        aarch64) triple="aarch64-linux-gnu" ;;
    esac

    local candidate
    for candidate in \
        "/usr/lib/$triple/libusb-1.0.so.0" \
        "/lib/$triple/libusb-1.0.so.0" \
        "/usr/lib64/libusb-1.0.so.0" \
        "/usr/lib/libusb-1.0.so.0"; do
        if is_matching_elf "$candidate"; then
            printf '%s\n' "$candidate"
            return 0
        fi
    done
    return 1
}

PUBLISH_ARGS=(publish "$CSPROJ" -c "$CONFIG" -r "$RID" -o "$PUBLISH_DIR")
if [[ "$RID" == "linux-arm64" && "$(uname -m)" != "aarch64" ]]; then
    PUBLISH_ARGS+=(-p:ObjCopyName="${OBJCOPY:-aarch64-linux-gnu-objcopy}")
fi

echo "=== Publishing GKME $SHORT_VERSION for $RID ==="
dotnet "${PUBLISH_ARGS[@]}"

# Strip repository metadata a stale checkout may have copied into web/.
WEB_PUBLISH="$PUBLISH_DIR/web"
if [[ -d "$WEB_PUBLISH" ]]; then
    rm -rf "$WEB_PUBLISH/.git" "$WEB_PUBLISH/.github" "$WEB_PUBLISH/.vscode" \
           "$WEB_PUBLISH/.idea" "$WEB_PUBLISH/.gitignore" "$WEB_PUBLISH/.gitattributes"
fi

echo "=== Assembling AppDir ==="
rm -rf "$APPDIR"
install -d "$APPDIR/usr/bin" \
           "$APPDIR/usr/share/applications" \
           "$APPDIR/usr/share/icons/hicolor/256x256/apps"

# Executable and every runtime file it needs next to it; skip symbols and
# logs a previous local run may have left in the publish folder.
find "$PUBLISH_DIR" -maxdepth 1 -type f \
    ! -name '*.dbg' ! -name '*.pdb' ! -name '*.log' ! -name 'icon.ico' ! -name 'Thumbs.db' \
    -exec cp -a {} "$APPDIR/usr/bin/" \;

for dir in web licenses; do
    if [[ -d "$PUBLISH_DIR/$dir" ]]; then cp -a "$PUBLISH_DIR/$dir" "$APPDIR/usr/bin/$dir"; fi
done

# AOA runtime (libusb-1.0.so.0): GKME's DllImport resolver looks next to the
# executable first, so packing it here makes USB AOA work even when the target
# distribution does not ship libusb. -L dereferences the soname symlink.
if LIBUSB_SO="$(find_libusb)"; then
    echo "=== Bundling libusb: $LIBUSB_SO ==="
    cp -aL "$LIBUSB_SO" "$APPDIR/usr/bin/libusb-1.0.so.0"
    chmod 644 "$APPDIR/usr/bin/libusb-1.0.so.0"
else
    LIBUSB_STATUS=$?
    if [[ $LIBUSB_STATUS -eq 2 ]]; then exit 2; fi
    echo "WARNING: no $APPIMAGE_ARCH libusb-1.0.so.0 found (missing ThirdParty/libusb/$LIBUSB_ARCH/libusb-1.0.so.0?); the AppImage will use the system libusb (set GKME_LIBUSB_SO=...)." >&2
fi

# platform-tools holds one subfolder per OS; the AppImage ships only the Linux
# adb (the Windows build would be dead weight). The executable bit is restored
# here because a checkout made on Windows cannot record it.
LINUX_ADB_DIR="$PUBLISH_DIR/platform-tools/linux"
if [[ -f "$LINUX_ADB_DIR/adb" ]]; then
    install -d "$APPDIR/usr/bin/platform-tools/linux"
    cp -a "$LINUX_ADB_DIR/." "$APPDIR/usr/bin/platform-tools/linux/"
    chmod 755 "$APPDIR/usr/bin/platform-tools/linux/adb"
    if [[ -f "$PUBLISH_DIR/platform-tools/NOTICE.txt" ]]; then
        install -m 644 "$PUBLISH_DIR/platform-tools/NOTICE.txt" "$APPDIR/usr/bin/platform-tools/NOTICE.txt"
    fi
fi

cp "$REPO_ROOT/ThirdParty/AppImage/LICENSE" "$APPDIR/usr/bin/licenses/APPIMAGE-RUNTIME-LICENSE.txt"

install -m 755 "$REPO_ROOT/Install/linux/AppRun" "$APPDIR/AppRun"
install -m 644 "$REPO_ROOT/Install/linux/gkme.desktop" "$APPDIR/gkme.desktop"
install -m 644 "$REPO_ROOT/Install/linux/gkme.desktop" "$APPDIR/usr/share/applications/gkme.desktop"
install -m 644 "$PUBLISH_DIR/icon.png" "$APPDIR/gkme.png"
install -m 644 "$PUBLISH_DIR/icon.png" "$APPDIR/usr/share/icons/hicolor/256x256/apps/gkme.png"
ln -sf gkme.png "$APPDIR/.DirIcon"

# The build's umask may be 077; AppImage tools and the FUSE mount expect
# world-readable files and traversable directories.
chmod -R a+rX "$APPDIR"

echo "=== Compressing SquashFS ==="
rm -f "$PAYLOAD"
mksquashfs "$APPDIR" "$PAYLOAD" \
    -comp zstd -Xcompression-level 19 \
    -root-owned -noappend -no-progress >/dev/null

echo "=== Concatenating runtime and payload ==="
install -d "$(dirname "$OUTPUT")"
cat "$RUNTIME" "$PAYLOAD" > "$OUTPUT.tmp"
chmod +x "$OUTPUT.tmp"
# Atomic replace: a running AppImage must not block a rebuild with ETXTBSY.
mv -f "$OUTPUT.tmp" "$OUTPUT"

echo "=== Done ==="
echo "AppImage: $OUTPUT ($(du -h "$OUTPUT" | cut -f1))"
