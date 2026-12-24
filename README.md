# MyDBConsole Lite

中文桌面数据库客户端，支持 MySQL / MariaDB、PostgreSQL 和 SQLite。在左侧找表，中间查看数据或写 SQL，右侧查看表信息和 DDL。macOS 使用 Swift / AppKit，Windows 使用 C# / WinForms，Linux 使用 C# / Avalonia。

| 平台 | 下载安装包 | 免安装 |
| --- | --- | --- |
| Windows 10 / 11 · 64 位 | **[x64 安装程序](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/MyDBConsoleLite-Windows-x64-Setup.exe)** | [x64 ZIP](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/MyDBConsoleLite-Windows-x64.zip) |
| Windows 10 · 32 位 | **[x86 安装程序](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/MyDBConsoleLite-Windows-x86-Setup.exe)** | [x86 ZIP](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/MyDBConsoleLite-Windows-x86.zip) |
| Linux · x86_64 | **[通用 tar.gz](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/MyDBConsoleLite-Linux-x64.tar.gz)** | 解压后可直接运行 |
| macOS 13+ · Apple Silicon | **[arm64 DMG](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/MyDBConsoleLite-macOS-arm64.dmg)** | 拖入应用程序 |

[查看最新版本](https://github.com/pyh233/MyDBConsoleLite/releases/latest)　·　[历史版本与发布说明](https://github.com/pyh233/MyDBConsoleLite/releases)

![macOS 版使用示例数据查看表字段、索引和统计信息](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-macOS.png)

*macOS 版界面，使用本地示例数据。Windows 与 Linux 的布局会略有不同。*

## 安装最新版

| 平台 | 操作 |
| --- | --- |
| Windows | 根据系统位数选择 x64 或 x86。运行 `Setup.exe` 结尾的文件。默认安装到当前用户目录，并添加桌面和开始菜单快捷方式。包内已含 .NET 10 桌面运行时与数据库驱动。 |
| Windows 免安装 | 将 ZIP **完整解压**到一个新目录，运行 `MyDBConsoleLite.exe`。配置和安装版共用。 |
| Linux x86_64 | 选用下方的通用包，已包含 .NET 10 运行时和三种数据库驱动。 |
| macOS 13 或更新版本，Apple Silicon | 打开 DMG，将 **MyDBConsole Lite** 拖到 **Applications**。应用内置 MariaDB Connector/C、libpq 和 OpenSSL，SQLite 使用系统库。连接远程数据库无需 Homebrew 或本机数据库服务。 |

**检查更新**　macOS 在应用菜单里选择「检查更新」，Windows 和 Linux 在工具栏点击「检查更新」。客户端只在点击时访问 GitHub 的公开发布页，不会上传连接信息或下载执行安装程序。发现新版本后，可确认打开下载页。

**核验下载**　签名和公证状态见对应版本的 Release 说明。下载后可在 macOS 用 `shasum -a 256 文件名`，Linux 用 `sha256sum 文件名`，Windows 用 `Get-FileHash 文件名 -Algorithm SHA256`，将结果与 [SHA256SUMS.txt](https://github.com/pyh233/MyDBConsoleLite/releases/latest/download/SHA256SUMS.txt) 逐字核对。对于附带 GitHub 构建证明的版本，也可运行 `gh attestation verify 文件名 --repo pyh233/MyDBConsoleLite`。临时签名或未签名的包可能触发系统安全提示。

### 在 Linux 上启动

适用于使用 glibc 的 x86_64 桌面发行版。需要 X11 或 XWayland、Fontconfig、ICU、OpenSSL 等系统库和中文字体。依赖清单可参考 [Avalonia Linux 部署说明](https://docs.avaloniaui.net/docs/deployment/linux) 和 [.NET Linux 系统依赖](https://learn.microsoft.com/en-us/dotnet/core/install/linux-scripted-manual)。

```sh
mkdir -p MyDBConsoleLite-Linux
cd MyDBConsoleLite-Linux
tar -xzf ../MyDBConsoleLite-Linux-x64.tar.gz --strip-components=1
./MyDBConsoleLite
```

要加入应用菜单，请在解压目录运行 `./install.sh`，无需 sudo。应用安装到 `~/.local/opt/mydbconsolelite/`。运行该目录的 `./uninstall.sh` 可移除应用，个人配置会保留。

## 第一次使用

1. 打开「本地示例」，双击 `orders` 查看订单。拖动左侧分隔线可以看清长表名。
2. 将鼠标停在字段标题上可查看数据库返回的字段注释。点「查看」切换右侧的信息与 DDL。
3. 选中数据库，点「新建查询」，试着运行下面的 SQL。要使用自己的数据库，点「连接」添加配置，再选择库或架构。

```sql
SELECT status, COUNT(*) AS order_count, ROUND(SUM(amount), 2) AS total
FROM orders
GROUP BY status
ORDER BY total DESC;
```

4. 点「保存」为查询取名。左侧的「查询」列出当前连接、当前库下保存在本机的语句，双击即可重新打开。要在其他电脑使用，请另存为 SQL 文件。

Windows 和 Linux 的示例库位于内存，断开后重置。保存的查询会保留在本机。

## 管理标签页

右键点击标签标题，菜单作用于点击的标签。可以关闭当前页、其他页、右侧所有页或当前窗口的全部标签。有未保存的 SQL 或仍在运行的任务时会先提示。

- **将选项卡移动到新窗口** 适合把两张表放在不同屏幕上。点「移回主窗口」或关闭独立窗口即可返回，原编辑器和查询结果会保留。
- **添加到收藏夹** 可快速重开常用表、视图和已保存查询。收藏只记录对象位置，新的查询草稿需先手动保存。再次右键可取消收藏。
- **在导航窗格中显示** 会在左侧展开对应连接，定位到表、视图或查询。macOS 也可以用 ⌥⌘L 定位，用 ⌘D 收藏。

## 功能对照

| 功能 | Windows x64 / x86 与 Linux x86_64 | macOS arm64 |
| --- | --- | --- |
| 连接、表和视图、分页浏览、字段类型与注释 | 支持 | 支持 |
| SQL 高亮、多标签、停止查询、保存与打开 SQL | 支持 | 支持 |
| 表结构、索引、信息和 DDL | 支持 | 支持 |
| 导出 | CSV、JSON、SQL，当前页或当前结果集 | CSV、JSON |
| 可视化设计表、直接编辑记录、CSV 导入 | 支持 | 支持 |
| 查询历史、格式化、执行计划、手动检查更新 | 支持 | 支持 |
| MySQL 建表选择引擎、字符集、排序规则 | 支持 | 支持 |

新建或设计表时，先在查询窗口检查生成的 SQL，再执行。已有主键、生成列和特殊属性等复杂修改可能需要手写 SQL。编辑或删除记录需要能唯一定位原记录。导入数据库时，CSV 中未加引号的 `\N` 代表 NULL，空字段代表空字符串。

Windows 和 Linux 查询页执行选中内容，未选中时执行全文。输出行数可调，过大的值可能显示为占位符，导出前请检查页面提示。PostgreSQL 表 DDL 根据元数据生成，用于查看结构，可能缺少部分属性。MySQL 表列表中的行数可能是估算值。

| 快捷操作 | Windows / Linux | macOS |
| --- | --- | --- |
| 新建查询 | Ctrl + N | ⌘ T |
| 运行选中内容 | Ctrl + Enter | ⌘ Enter |
| 保存查询 / 另存文件 | Ctrl + S / Ctrl + Shift + S | ⌘ S / ⇧ ⌘ S |
| 停止运行 | Esc | ⌘ . |
| 刷新 | F5 | ⌘ R |
| 关闭标签页 | Ctrl + W | ⌘ W |

## 本地数据与连接

- **Windows** 在 `%LOCALAPPDATA%\MyDBConsoleLite\workspace.json` 存储连接和保存的查询。勾选保存密码后，以当前 Windows 用户的 DPAPI 加密密码。卸载程序保留该目录。
- **Linux** 保存连接配置和查询到 `$XDG_CONFIG_HOME/MyDBConsoleLite/workspace.json`，通常位于 `~/.config/MyDBConsoleLite/`。可同时保留多个连接。可选的密码保存需要桌面 Secret Service 与 `/usr/bin/secret-tool`，没有密钥环时可以手动输入密码。
- **macOS** 的连接和保存的查询位于 `~/Library/Application Support/MyDBConsole Lite/`。勾选保存密码后使用系统钥匙串。
- 保存的 SQL 和导出的文件可能包含敏感内容。分享前请检查。只需要查数据时，建议使用数据库授予只读权限的账号。Windows 和 Linux 新建网络连接默认要求验证 TLS 证书和主机名，关闭该选项可能允许明文连接。

## 从源码构建

`macOS/` 放 Swift 界面、C 数据库桥接和 DMG 工具。`Windows/` 放 WinForms 和 NSIS 安装程序。`Linux/` 放 Avalonia 与用户级安装脚本。`Shared/` 包含 Windows 与 Linux 共用的数据库访问、表设计、数据传输和更新逻辑，以及发布工具。

### Windows 与 Linux

安装 .NET SDK 10.0.405，在仓库根目录按目标平台选择一条命令。

```sh
dotnet publish Windows/MyDBConsoleLite.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o .build/win-publish
dotnet publish Windows/MyDBConsoleLite.csproj -c Release -r win-x86 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o .build/win-publish-x86
dotnet publish Linux/MyDBConsoleLite.csproj -c Release -r linux-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o .build/linux-publish-x64
```

打包脚本自动生成第三方许可清单，需要 Bash、Python 3.10+ 和联网下载固定版本的许可文件。Windows 安装程序还需要 NSIS 3。Windows 本机也可用 PowerShell 7 运行 `./Windows/package.ps1 -Arch x64` 或将参数换成 `x86`。

```sh
bash Windows/package.sh x64
bash Windows/package.sh x86
bash Linux/package.sh
```

### macOS arm64

在 Apple Silicon 上安装 Xcode 命令行工具和 CMake。首次构建会下载并校验客户端源码，在本机编译通用依赖。之后会复用驱动缓存。使用发布包无需这些工具。

```sh
bash macOS/build.sh release
bash macOS/Tools/package-macos.sh
```

三个平台的打包脚本均将带版本号的文件写到 `.build/release/`。准备好所有平台后，运行 `python3 Shared/release.py` 核对版本、架构和文件内容，生成 `.build/verified/` 下供固定下载链接使用的文件和 SHA-256 清单。驱动许可证和 MariaDB Connector/C 对应源码位于应用包的 `Contents/Resources/licenses/`。

## 自动发布

主分支推送、Pull Request 和手动运行会构建并检查三个平台的安装包。正式发布前统一更新两个项目文件和 `macOS/Info.plist` 的版本。推送匹配的 `v主版本.次版本.修订号` 标签后，GitHub Actions 会生成 SHA-256 清单与构建证明，核对上传文件的摘要，再公开 Release。

签名凭据只通过 GitHub Actions Secrets 配置，勿提交证书或密码。macOS 使用 `MAC_CERT_P12`（Base64）、`MAC_CERT_PASSWORD`，公证另需 `APPLE_ID`、`APPLE_TEAM_ID`、`APPLE_APP_PASSWORD`。Windows 使用 `WIN_CERT_PFX`（Base64）、`WIN_CERT_PASSWORD`。未配置证书时，macOS 使用临时签名，Windows 保留未签名状态。配置不完整或验签失败时终止发布。
