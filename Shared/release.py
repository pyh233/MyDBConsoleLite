"""Validate the exact cross-platform release set before publishing it."""
import hashlib
import json
import os
import plistlib
import re
import shutil
import subprocess
import sys
import tarfile
import zipfile
from pathlib import Path
from xml.etree import ElementTree

root = Path(__file__).resolve().parents[1]
out = root / ".build/release"
version = plistlib.loads((root / "macOS/Info.plist").read_bytes())["CFBundleShortVersionString"]
tag = "v" + version
base = "MyDBConsoleLite-" + version
dist = root / ".build/verified"
checksums = dist / "SHA256SUMS.txt"


def require(test, reason):
    if not test:
        raise SystemExit(reason)


def digest(path):
    with path.open("rb") as src:
        h = hashlib.sha256()
        for chunk in iter(lambda: src.read(1024 * 1024), b""):
            h.update(chunk)
        return h.hexdigest()


def packages():
    files = {f"{base}-macOS-arm64.dmg", f"{base}-Linux-x64.tar.gz"}
    for arch in ("x86", "x64"):
        windows = f"{base}-Windows-{arch}"
        files.update({windows + ".zip", windows + "-Setup.exe"})
    return files


def verify_runtime(data, rid):
    deps = json.loads(data)
    require(deps["runtimeTarget"]["name"].endswith("/" + rid), "Wrong architecture: " + rid)
    require("MyDBConsoleLite/" + version in deps["libraries"], "Stale publish directory: " + rid)


def verify():
    require(re.fullmatch(r"\d+\.\d+\.\d+", version), "Invalid version")
    for platform in ("Linux", "Windows"):
        project = ElementTree.parse(root / platform / "MyDBConsoleLite.csproj")
        require(project.findtext("PropertyGroup/Version") == version, f"Version mismatch in {platform}")
    if os.getenv("GITHUB_REF_TYPE") == "tag":
        require(os.environ["GITHUB_REF_NAME"] == tag, "Tag must match all three application versions")
    for name in sorted(packages()):
        path = out / name
        require(not path.is_symlink() and path.is_file() and path.stat().st_size > 1024 * 1024, name)
        if name.endswith(".zip"):
            with zipfile.ZipFile(path) as archive:
                require(not archive.testzip(), name)
                verify_runtime(archive.read("MyDBConsoleLite.deps.json"), "win-" + path.stem[-3:])
                require({"MyDBConsoleLite.exe", "MySqlConnector.dll", "Npgsql.dll", "System.Data.Odbc.dll", "coreclr.dll",
                         "e_sqlite3.dll", "licenses/THIRD-PARTY-NOTICES.txt"} <= set(archive.namelist()), name)
        elif name.endswith(".tar.gz"):
            with tarfile.open(path) as archive:
                prefix = name[:-7] + "/"
                require(all(m.isfile() and m.name.startswith(prefix) and ".." not in Path(m.name).parts
                            for m in archive), name)
                verify_runtime(archive.extractfile(prefix + "MyDBConsoleLite.deps.json").read(), "linux-x64")
                for file in ("MyDBConsoleLite", "install.sh", "uninstall.sh", "libcoreclr.so", "libe_sqlite3.so",
                             "MySqlConnector.dll", "Npgsql.dll", "System.Data.Odbc.dll", "licenses/THIRD-PARTY-NOTICES.txt"):
                    archive.getmember(prefix + file)
        elif name.endswith(".exe"):
            with path.open("rb") as stream:
                require(stream.read(2) == b"MZ", name)
        else:
            with path.open("rb") as stream:
                stream.seek(-512, 2)
                require(stream.read(4) == b"koly", name)
    # GitHub /releases/latest/download/<asset> needs a stable filename.
    # Keep the original versioned artifacts untouched for local distribution.
    dist.mkdir(exist_ok=True)
    assets = {}
    for name in sorted(packages() | {"README.md"}):
        src = root / name if name == "README.md" else out / name
        dest = dist / name.replace(base + "-", "MyDBConsoleLite-")
        if sys.argv[1:] != ["--publish"]:
            shutil.copyfile(src, dest)
        assets[dest.name] = digest(src)
        require(digest(dest) == assets[dest.name], f"Staged artifact differs: {dest.name}")
    manifest = "".join(f"{value}  {name}\n" for name, value in assets.items())
    return assets, manifest


def publish(assets):
    def gh(*args):
        return subprocess.check_output(["gh", *args], text=True).strip()

    require(os.getenv("GITHUB_REF") == "refs/tags/" + tag, "Publishing requires a matching tag")
    require(os.getenv("GITHUB_REPOSITORY") == "pyh233/MyDBConsoleLite", "Unexpected repository")
    require(os.getenv("GITHUB_EVENT_NAME") == "push", "Only tag pushes can publish")
    repo = "repos/pyh233/MyDBConsoleLite"
    assets[checksums.name] = digest(checksums)
    notes = (f"三平台安装包和使用说明见附件 README.md。下载后可用 SHA256SUMS.txt 或 GitHub 构建证明核验。"
             f"\n\nmacOS {os.environ['MAC_STATUS']}。Windows {os.environ['WINDOWS_STATUS']}。")
    if version == "0.5.2":
        notes = ("本版修复 Windows 右键菜单异常并更新 x64 和 x86 安装向导。macOS、Linux 同步版本号。\n\n"
                 "- 修复右键断开连接、关闭其他选项卡和按单元格筛选时，菜单被提前释放导致的异常。\n"
                 "- 首次安装可选择其他盘符上的新目录或空目录，并可选择是否创建桌面快捷方式。\n"
                 "- 直接运行同架构安装包可原地升级。要更换目录，请先卸载并保留配置，再重新安装。\n"
                 "- 开始菜单的 MyDBConsole Lite 文件夹新增卸载入口，系统的应用列表也可卸载。\n"
                 "- 默认保留个人配置。勾选清除并再次确认后，会删除当前用户所有 Windows 版本共用的连接、"
                 "已保存密码、查询和收藏。数据库文件及另存的 SQL 文件会保留。\n\n" + notes)
    elif version == "0.5.1":
        notes = ("本版更新 Windows 和 Linux 界面，并修复三平台日常查询、编辑与导出中的问题。\n\n"
                 "- Windows 新增分组工具栏、导航图标和标签页关闭按钮，调整编辑器、行号与结果表格。\n"
                 "- Linux 优化工具栏、导航与窄窗口布局，结果列宽随窗口调整，手动调整后保留到下次加载。\n"
                 "- 加强跨连接和过期记录的写入检查，修复 SQLite 混合类型主键可能定位错误记录的问题。\n"
                 "- 改进 SQL 选区处理、二进制字段和导出，避免失败时覆盖已有导出文件。\n\n" + notes)
    elif version == "0.4.2":
        notes = ("本版修复多连接、多标签切换时的几个问题，建议多开工作区的用户更新。\n\n"
                 "- Linux 修复断开确认期间其他窗口关闭可能导致断错连接和丢失草稿的问题。\n"
                 "- Windows 跨库打开同一 SQL 文件时先确认目标，避免误用原连接。\n"
                 "- macOS 修复切库或执行失败后仍能复制旧结果的问题，减少后台表格占用，加快搜索。\n"
                 "- 优化重复刷新、取消任务和大结果处理。结果缓存估算超过 96 MiB 时优先释放闲置表页数据，"
                 "保留页码、筛选、查询结果和草稿。按提示手动刷新即可重新加载。此预算不限制进程总内存。\n\n" + notes)
    elif version == "0.4.1":
        notes = ("右键标签页即可批量关闭、移到新窗口、收藏或在左侧导航树中定位。"
                 "移回主窗口时会保留查询内容和结果。\n\n" + notes)
    # Never replace an already published release. Keep failed uploads as drafts.
    # A manual release may have finished while a platform runner was queued.
    existing = gh("api", f"{repo}/releases", "--paginate", "--jq", ".[].tag_name")
    require(tag not in existing.splitlines(), f"Release or draft already exists for {tag}, leaving it untouched")
    gh("release", "create", tag, "--verify-tag", "--draft", "--title", f"MyDBConsole Lite {version}",
       "--notes", notes, "--generate-notes", *(str(dist / name) for name in assets))
    release = json.loads(gh("release", "view", tag, "--json", "isDraft,databaseId"))
    require(release["isDraft"], "Expected an unpublished draft")
    remote = json.loads(gh("api", f"{repo}/releases/{release['databaseId']}/assets"))
    require({a["name"]: a["digest"] for a in remote} ==
            {name: "sha256:" + value for name, value in assets.items()}, "Uploaded files differ from verified artifacts")
    gh("release", "edit", tag, "--draft=false", "--latest")


if __name__ == "__main__":
    files, text = verify()
    if sys.argv[1:] == ["--publish"]:
        require(checksums.read_text() == text, "Artifacts changed since attestation")
        publish(files)
    else:
        checksums.write_text(text, encoding="utf-8")
        print(text, end="")
