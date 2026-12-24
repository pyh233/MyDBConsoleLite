#!/bin/bash
# Usage: Linux/package.sh [x64] after dotnet publish -r linux-x64 --self-contained.
set -eu
cd "$(dirname "$0")/.."
python3 Shared/notices.py .build/linux-publish-x64
python3 - "$@" <<'PY'
import io
import shlex
import sys
import tarfile
from pathlib import Path
from tempfile import TemporaryDirectory
from xml.etree import ElementTree

if sys.argv[1:] not in ([], ["x64"]):
    raise SystemExit("Usage: Linux/package.sh [x64]")

version = ElementTree.parse("Linux/MyDBConsoleLite.csproj").findtext("PropertyGroup/Version")
name = f"MyDBConsoleLite-{version}-Linux-x64"
source = Path(".build/linux-publish-x64")
app = source / "MyDBConsoleLite"
if not app.is_file():
    raise SystemExit(f"Missing {app}. Publish linux-x64 first.")
with app.open("rb") as stream:
    header = stream.read(20)
if header[:6] != b"\x7fELF\x02\x01" or header[18:20] != b"\x3e\x00":
    raise SystemExit(f"Expected a 64-bit x86 Linux executable in {app}")

files = {"App.png": Path("Linux/App.png")}
for path in sorted(source.rglob("*")):
    if path.is_symlink():
        raise SystemExit(f"Unexpected symbolic link: {path}")
    if path.is_file() and path.suffix.lower() != ".pdb" and path.name != ".DS_Store":
        entry = path.relative_to(source).as_posix()
        if entry in (".installed", "install.sh", "uninstall.sh"):
            raise SystemExit(f"Reserved installer path: {entry}")
        files[entry] = path

# Use the same exact file list for installation and removal. No Python is needed on Linux.
dirs = sorted({str(d) for p in files for d in Path(p).parents if d != Path(".")})
installer = r'''#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")"
app="$HOME/.local/opt/mydbconsolelite"
menu="${XDG_DATA_HOME:-$HOME/.local/share}/applications/mydbconsolelite.desktop"
files=(@files@ install.sh uninstall.sh)
dirs=(@dirs@)
die() { echo "$1" >&2; exit 1; }
[[ $HOME == /* && $menu == /* && ! -L $app && ! -L $menu ]] || die "请检查安装目录和快捷方式路径。"
if [[ -L $app/.installed ]] || { [[ -e $app/.installed ]] && ! grep -Fxq 'MyDBConsoleLite' "$app/.installed"; }; then
    die "无法确认安装记录，未修改 $app"
fi
for dir in "${dirs[@]}"; do
    [[ ! -L $app/$dir ]] || die "安装目录含符号链接，请检查 $app/$dir"
done
if [[ -e $menu ]] && ! grep -Fxq 'X-MyDBConsoleLite-Managed=true' "$menu"; then
    die "已存在其他快捷方式，未修改 $menu"
fi

if [[ ${1:-} == --uninstall ]]; then
    [[ -f $app/.installed ]] || die "未找到当前用户安装的 MyDBConsole Lite。"
    rm -f -- "$menu"
    for file in "${files[@]}"; do rm -f -- "$app/$file"; done
    rm -f -- "$app/.installed"
    for ((i=${#dirs[@]}-1; i>=0; i--)); do
        rmdir -- "$app/${dirs[i]}" 2>/dev/null || true
    done
    rmdir -- "$app" 2>/dev/null || true
    echo "已卸载 MyDBConsole Lite，保留了用户数据。"
    exit 0
fi

[[ $# == 0 ]] || die "Usage: ./install.sh [--uninstall]"
for file in "${files[@]}"; do
    [[ -f $file && ! -L $file && ! -L $app/$file ]] || die "文件缺失或路径无效 $file"
    [[ ! -e $app/$file || -f $app/.installed ]] || die "目标文件已存在，未修改 $app/$file"
done
mkdir -p "$app" "$(dirname "$menu")"
for dir in "${dirs[@]}"; do mkdir -p "$app/$dir"; done
printf 'MyDBConsoleLite\n' > "$app/.installed"
if [[ ! "$PWD" -ef "$app" ]]; then
    for file in "${files[@]}"; do cp -p -- "$file" "$app/$file"; done
fi
executable=$(printf '%s' "$app/MyDBConsoleLite" | sed 's/\\/\\\\\\\\/g; s/["$`]/\\\\&/g; s/%/%%/g')
icon=$(printf '%s' "$app/App.png" | sed 's/\\/\\\\/g')
cat > "$menu" <<DESKTOP
[Desktop Entry]
Type=Application
Name=MyDBConsole Lite
Exec="$executable"
Icon=$icon
Categories=Development;Database;
Terminal=false
X-MyDBConsoleLite-Managed=true
DESKTOP
echo "已安装 MyDBConsole Lite，请从应用菜单启动。"
echo "卸载请运行 $app/uninstall.sh"
'''
installer = installer.replace("@files@", shlex.join(files)).replace("@dirs@", shlex.join(dirs))
scripts = {
    "install.sh": installer,
    "uninstall.sh": '#!/usr/bin/env bash\nexec bash "$(dirname "$0")/install.sh" --uninstall\n',
}

release = Path(".build/release")
release.mkdir(parents=True, exist_ok=True)
with TemporaryDirectory(dir=".build", prefix="linux-package.") as stage:
    output = Path(stage) / f"{name}.tar.gz"
    with tarfile.open(output, "w:gz", compresslevel=6) as archive:
        for entry, path in files.items():
            info = tarfile.TarInfo(f"{name}/{entry}")
            stat = path.stat()
            info.size, info.mtime = stat.st_size, int(stat.st_mtime)
            if path == app or stat.st_mode & 0o111:
                info.mode = 0o755
            with path.open("rb") as stream:
                archive.addfile(info, stream)
        for entry, script in scripts.items():
            data = script.encode("utf-8")
            info = tarfile.TarInfo(f"{name}/{entry}")
            info.size, info.mode = len(data), 0o755
            info.mtime = int(Path("Linux/package.sh").stat().st_mtime)
            archive.addfile(info, io.BytesIO(data))
    print(output.replace(release / output.name))
PY
