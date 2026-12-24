#!/usr/bin/env python3
"""Collect the licenses of the actual self-contained dotnet publish payload."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time
from urllib.error import URLError
from urllib.request import urlopen
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
CACHE = Path(os.getenv("NOTICE_CACHE", ROOT / ".build/notice-cache"))
PLATFORMS = {"win-x64": "Windows x64", "win-x86": "Windows x86", "linux-x64": "Linux x86_64"}

# NuGet stores just an SPDX expression for these packages. Pin the corresponding
# upstream files and fail on a new package version until its license is checked.
AVALONIA = ("AvaloniaUI/Avalonia/33b76110c35c1e5843fecb309f56f995bd4b0c14/licence.md",
            "213814d306090074d234d760239ff0f67eb9b8d20eefb4d5631bb39dbe0b769b")
LICENSES = {
    ("Avalonia", "11.3.24"): AVALONIA,
    ("Avalonia.Controls.DataGrid", "11.3.13"): (
        "AvaloniaUI/Avalonia.Controls.DataGrid/f5a676546cbe80f7ecbf0908336d3f29bd494c75/licence.md", AVALONIA[1]),
    ("Avalonia.AvaloniaEdit", "11.3.0"): (
        "AvaloniaUI/AvaloniaEdit/583f2f8279cf50830eb7fd79c73dec554a232abf/LICENSE",
        "8a13531b616df7e9cd5d58bd8588da2288e14fab9e6785d1aead5c87e0a507d0"),
    ("MicroCom.Runtime", "0.11.0"): (
        "kekekeks/MicroCom/cd2fa3c89525fbe7b46bd13f9ec8c77bd829e815/LICENSE",
        "6ee769c9ac4dac9abb16b98b1341e9528ff9f4ab685481410d3376d14148f3a9"),
    ("MySqlConnector", "2.6.2"): (
        "mysql-net/MySqlConnector/775689bb3e1ab55d16171e0795264fa746e364c4/LICENSE",
        "8b976f3fbc2575d2b3456ae02c8c438e12e39ba31056d26538b1820dffcbce33"),
    ("Npgsql", "10.0.4"): (
        "npgsql/npgsql/a445c040bf90b22e8921c4a079549c6ce154c9e3/LICENSE",
        "2e1d9cc6ed4eb7fe6fa82091846c06b4f58571a2c3b54777db6baeca10dd2d74"),
    ("SQLitePCLRaw", "3.0.5"): (
        "ericsink/SQLitePCL.raw/ed046114d5a30534e13294d94d78eb73de896ad4/LICENSE.TXT",
        "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
    ("Tmds.DBus.Protocol", "0.21.3"): (
        "tmds/Tmds.DBus/8cb04f66c330b64244e996ff68f685f27f7381a0/COPYING",
        "aca3b49277abcc7886ccb2f115603a9f5b15fc3f96019a10c00f2974098b210c"),
}
NSIS = {
    "308": "acabd358796c318ac188e739ba53f2aab30ab9ec06ad4e1cf2dde83c3b55a690",
    "309": "aaea37916164501f5f5ebb93b1bf8b0927255a9f5fa6fb1af3a282e814343069",
    "310": "aaea37916164501f5f5ebb93b1bf8b0927255a9f5fa6fb1af3a282e814343069",
    "311": "dc0f74a312c08ffc900548a67ae9a3670ed28ad25a3afda1fe0504da16f89361",
    "312": "6cc665347be5c84b76bf0fd6f85fbb0c33261e89b3408aa3e3e55dbe95e12d89",
    "313": "6cc665347be5c84b76bf0fd6f85fbb0c33261e89b3408aa3e3e55dbe95e12d89",
}
DESKTOP = {
    "wpf": "d23dba2fee20c6b59d8f7088ee9ed372459c952a319b7ca90f3eec370cc76eb9",
    "winforms": "5a412b38efae0b162dc0893b319023f4cd14a8985a0f9f9ae01ac052b37a36eb",
}


def fetch(path, sha256):
    url = "https://raw.githubusercontent.com/" + path
    target = CACHE / sha256
    if target.is_file():
        data = target.read_bytes()
    else:
        for attempt in range(3):
            try:
                with urlopen(url, timeout=25) as response:
                    data = response.read()
                break
            except (URLError, TimeoutError):
                if attempt == 2:
                    raise
                time.sleep(2 ** attempt)
    if hashlib.sha256(data).hexdigest() != sha256:
        raise SystemExit(f"License checksum mismatch for {url} (cache {target})")
    if not target.is_file():
        CACHE.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
    return data.decode("utf-8-sig").replace("\r\n", "\n").strip()


def nsis_license():
    # NSIS ships COPYING in the Windows installation and in the Homebrew keg.
    local = ROOT / ".build/nsis-tools"
    dirs = []
    if os.getenv("NSISDIR"):
        base = Path(os.environ["NSISDIR"])
        dirs.extend([base, base.parent.parent])
    if (local / "bin/makensis").is_file():
        dirs.append(local)
    tool = shutil.which("makensis")
    if tool:
        base = Path(tool).resolve().parent
        dirs.extend([base, base.parent])
    for variable in ("ProgramFiles(x86)", "ProgramFiles"):
        if os.getenv(variable):
            dirs.append(Path(os.environ[variable]) / "NSIS")
    for directory in dirs:
        for name in ("COPYING", "COPYING.txt", "Docs/COPYING", "Docs/COPYING.txt"):
            path = directory / name
            if path.is_file() and "APPLICABLE LICENSES" in path.read_text(encoding="utf-8-sig"):
                return path.read_text(encoding="utf-8-sig").strip()
        if not tool and (directory / "makensis.exe").is_file():
            tool = directory / "makensis.exe"
    # Some Windows and Debian packages omit COPYING. Match the installed
    # compiler to its exact upstream tag instead of using a moving branch.
    if tool:
        version = subprocess.check_output([tool, "-VERSION"], text=True)
        match = re.search(r"3\.(\d+)\b", version)
        if match:
            tag = f"3{int(match.group(1)):02d}"
            if tag in NSIS:
                return fetch(f"kichik/nsis/v{tag}/COPYING", NSIS[tag])
    raise SystemExit("Missing NSIS COPYING. Set NSISDIR to the NSIS installation.")


def package_dirs():
    if os.getenv("NUGET_PACKAGES"):
        return [Path(os.environ["NUGET_PACKAGES"]).expanduser()]
    return [Path.home() / ".nuget/packages", ROOT / ".build/wintools/packages"]


def generate(publish):
    deps = json.loads((publish / "MyDBConsoleLite.deps.json").read_text(encoding="utf-8-sig"))
    rid = deps["runtimeTarget"]["name"].split("/")[-1]
    if rid not in PLATFORMS:
        raise SystemExit(f"Unsupported publish target {rid}")
    packages = {}
    for key in deps["libraries"]:
        name, version = key.split("/")
        packages[name.removeprefix("runtimepack.")] = version
    app_version = packages.pop("MyDBConsoleLite")
    runtime = "Microsoft.NETCore.App.Runtime." + rid
    host = "Microsoft.NETCore.App.Host." + rid
    packages[host] = packages[runtime]
    licenses, notices = {}, {}
    roots = package_dirs()
    # Read the runtime first. The SDK can provide apphost outside NuGet, with
    # the same .NET license and notices as the corresponding runtime pack.
    for name in sorted(packages, key=lambda n: (n != runtime, n.lower())):
        version = packages[name]
        package = next((p for root in roots if (p := root / name.lower() / version).is_dir()), None)
        if package is None and name == host:
            for groups in (licenses, notices):
                for labels in groups.values():
                    if labels[0].startswith(runtime + " "):
                        labels.append(f"{host} {version}")
            continue
        if package is None:
            raise SystemExit(f"Missing {name} {version}. Set NUGET_PACKAGES to the restore cache.")
        metadata = ElementTree.parse(next(package.glob("*.nuspec"))).find("{*}metadata")
        label = f"{name} {version}   {metadata.findtext('{*}copyright', '')}".rstrip()
        files = {f.name.lower(): f for f in package.iterdir()}
        license_file = files.get("license.txt") or files.get("license")
        if license_file:
            text = license_file.read_text(encoding="utf-8-sig").strip()
        elif name == runtime:
            raise SystemExit(f"Missing runtime license in {package}")
        elif name.startswith(("Microsoft.", "System.")) and metadata.findtext("{*}license") == "MIT":
            text = dotnet_license
        else:
            group = name.split(".")[0] if name.startswith(("Avalonia.", "SQLitePCLRaw.")) else name
            source = LICENSES.get((name, version)) or LICENSES.get((group, version))
            if not source:
                raise SystemExit(f"No license configured for {name} {version}")
            text = fetch(*source)
        if name == runtime:
            dotnet_license = text
        licenses.setdefault(text, []).append(label)
        if "third-party-notices.txt" in files:
            text = files["third-party-notices.txt"].read_text(encoding="utf-8-sig").strip()
            notices.setdefault(text, []).append(f"{name} {version}")
        if name.startswith("Microsoft.WindowsDesktop.App.Runtime."):
            commit = metadata.find("{*}repository").get("commit")
            for project, digest in DESKTOP.items():
                path = f"dotnet/dotnet/{commit}/src/{project}/THIRD-PARTY-NOTICES.TXT"
                notices[fetch(path, digest)] = [f"Windows Desktop {version} ({project})"]
    if rid.startswith("win-"):
        notices[nsis_license()] = ["Nullsoft Scriptable Install System (setup and uninstaller only)"]

    lines = [f"MyDBConsole Lite {app_version} for {PLATFORMS[rid]}", "Third-party licenses and notices"]
    for title, groups in (("License", licenses), ("Third-party notices", notices)):
        for text, labels in groups.items():
            lines.extend(["", "=" * 78, title, *labels, "=" * 78, "", text])
    destination = publish / "licenses/THIRD-PARTY-NOTICES.txt"
    destination.parent.mkdir(exist_ok=True)
    windows = rid.startswith("win-")
    with destination.open("w", encoding="utf-8-sig" if windows else "utf-8",
                          newline="\r\n" if windows else "\n") as stream:
        stream.write("\n".join(lines) + "\n")
    print(destination)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python3 Shared/notices.py PUBLISH_DIRECTORY")
    generate(Path(sys.argv[1]))
