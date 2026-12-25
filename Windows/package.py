import os
import sys
from pathlib import Path, PureWindowsPath
from subprocess import run
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZipFile, ZIP_DEFLATED

arch = sys.argv[1] if len(sys.argv) > 1 else "x64"
if len(sys.argv) > 2 or arch not in ("x64", "x86"):
    raise SystemExit("Usage: Windows/package.sh [x64|x86]")
version = ElementTree.parse("Windows/MyDBConsoleLite.csproj").findtext("PropertyGroup/Version")
name = f"MyDBConsoleLite-{version}-Windows-{arch}"
source = Path(".build/win-publish" if arch == "x64" else ".build/win-publish-x86")
release = Path(".build/release")
app = source / "MyDBConsoleLite.exe"
if not app.is_file():
    raise SystemExit(f"Missing {app}. Publish win-{arch} first.")
with app.open("rb") as exe:
    exe.seek(0x3c)
    exe.seek(int.from_bytes(exe.read(4), "little"))
    machine = {"x64": 0x8664, "x86": 0x014c}[arch]
    if exe.read(6) != b"PE\x00\x00" + machine.to_bytes(2, "little"):
        raise SystemExit(f"{app} is not a win-{arch} executable.")

# Generate both NSIS file lists and the portable archive from the same payload.
def sign(path):
    if os.getenv("WIN_SIGN_SHA1"):
        run(["pwsh", "-NoProfile", "-File", "Windows/sign.ps1", str(path)], check=True)

sign(app)
release.mkdir(parents=True, exist_ok=True)
with TemporaryDirectory(dir=".build", prefix="win-package.") as folder:
    stage = Path(folder)
    setup = stage / f"{name}-Setup.exe"
    portable = stage / f"{name}.zip"
    dirs = set()
    install, uninstall = [], []
    # Allow room for the full relative filename and the terminating NUL in NSIS.
    max_dir = 247
    current = None
    with ZipFile(portable, "w", ZIP_DEFLATED) as archive:
        for file in sorted(source.rglob("*")):
            path = file.relative_to(source)
            if file.is_symlink() or any(c in path.as_posix() for c in '"$:*?<>|\\\r\n'):
                raise SystemExit(f"Unsupported Windows path: {path}")
            if not file.is_file() or file.suffix.lower() == ".pdb" or file.name == ".DS_Store":
                continue
            dest = PureWindowsPath("$INSTDIR", *path.parts)
            relative = dest.relative_to("$INSTDIR")
            max_dir = min(max_dir, 258 - len(str(relative).encode("utf-16-le")) // 2,
                          246 - len(str(relative.parent).encode("utf-16-le")) // 2)
            if current != dest.parent:
                current = dest.parent
                install.append(f'SetOutPath "{current}"')
                dirs.update(dest.parents)
            install.append(f'File "{file}"')
            uninstall.append(f'Delete "{dest}"')
            archive.write(file, path)
    folders = [f'!insertmacro CheckDirectory "{d}"' for d in sorted(dirs)]
    for directory in sorted(dirs, reverse=True):
        if len(directory.parts) > 1:
            uninstall.append(f'RMDir "{directory}"')
    for action, lines in (("install", install), ("uninstall", uninstall), ("folders", folders)):
        (stage / f"{action}.nsh").write_text("\n".join(lines) + "\n", encoding="utf-8")
    options = ["NOCD", "WX", "INPUTCHARSET", "UTF8", f"DVERSION={version}",
               f"DARCH={arch}", f"DOUTPUT={setup}", f"DMAX_DIR={max_dir}"]
    # NSIS on Windows rejects mixed separators in !include arguments.
    for name in ("folders", "install", "uninstall"):
        options.append(f"D{name.upper()}_SCRIPT={stage / (name + '.nsh')}")
    if os.getenv("WIN_SIGN_SHA1"):
        options.append("DSIGN_UNINSTALLER")
    flag = "/" if os.name == "nt" else "-"
    run(["makensis", *(flag + v if v != "UTF8" else v for v in options), "Windows/Installer.nsi"], check=True)
    sign(setup)
    for artifact in (setup, portable):
        print(artifact.replace(release / artifact.name))
