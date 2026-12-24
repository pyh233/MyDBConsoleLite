# MyDBConsole Lite

中文桌面数据库客户端，支持 MySQL / MariaDB、PostgreSQL 和 SQLite。在左侧找表，中间查看数据或写 SQL，右侧查看表信息和 DDL。macOS 使用 Swift / AppKit，Windows 使用 C# / WinForms，Linux 使用 C# / Avalonia。

| 平台 | 下载安装包 | 免安装 |
| --- | --- | --- |
| Windows 10 / 11 · 64 位 | **[x64 安装程序](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-0.3.0-Windows-x64-Setup.exe)** | [x64 ZIP](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-0.3.0-Windows-x64.zip) |
| Windows 10 · 32 位 | **[x86 安装程序](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-0.3.0-Windows-x86-Setup.exe)** | [x86 ZIP](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-0.3.0-Windows-x86.zip) |
| Linux · x86_64 | **[通用 tar.gz](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-0.3.0-Linux-x64.tar.gz)** | 解压后可直接运行 |
| macOS 13+ · Apple Silicon | **[arm64 DMG](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-0.3.0-macOS-arm64.dmg)** | 拖入应用程序 |

[查看最新版本](https://github.com/pyh233/MyDBConsoleLite/releases/latest)　·　[0.3.0 版本说明](https://github.com/pyh233/MyDBConsoleLite/releases/tag/v0.3.0)

![macOS 版使用示例数据查看表字段、索引和统计信息](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/MyDBConsoleLite-macOS.png)

*macOS 版界面，使用本地示例数据。Windows 与 Linux 的布局会略有不同。*

## 安装 0.3.0

| 平台 | 操作 |
| --- | --- |
| Windows | 根据系统位数选择 x64 或 x86。运行 `Setup.exe` 结尾的文件。默认安装到当前用户目录，并添加桌面和开始菜单快捷方式。包内已含 .NET 10 桌面运行时与数据库驱动。 |
| Windows 免安装 | 将 ZIP **完整解压**到一个新目录，运行 `MyDBConsoleLite.exe`。配置和安装版共用。 |
| Linux x86_64 | 选用下方的通用包，已包含 .NET 10 运行时和三种数据库驱动。 |
| macOS 13 或更新版本，Apple Silicon | 打开 DMG，将 **MyDBConsole Lite** 拖到 **Applications**。SQLite 开箱可用。连接 MySQL 或 PostgreSQL 时还需要下面的本地客户端库。 |

Windows、Linux 首版经过交叉编译和包内容校验，Linux 界面还通过了无窗口交互测试。两个平台尚未在对应的桌面系统上实机验证。Windows 安装包没有代码签名，macOS 应用使用临时签名，未经过 Apple 公证。系统可能显示安全提示，请先核对来源和 [SHA-256 校验值](https://github.com/pyh233/MyDBConsoleLite/releases/download/v0.3.0/SHA256SUMS.txt)。

### 在 Linux 上启动

适用于使用 glibc 的 x86_64 桌面发行版。需要 X11 或 XWayland、Fontconfig、ICU、OpenSSL 等系统库和中文字体。依赖清单可参考 [Avalonia Linux 部署说明](https://docs.avaloniaui.net/docs/deployment/linux) 和 [.NET Linux 系统依赖](https://learn.microsoft.com/en-us/dotnet/core/install/linux-scripted-manual)。

```sh
tar -xzf MyDBConsoleLite-0.3.0-Linux-x64.tar.gz
cd MyDBConsoleLite-0.3.0-Linux-x64
./MyDBConsoleLite
```

要加入应用菜单，请在解压目录运行 `./install.sh`，无需 sudo。应用安装到 `~/.local/opt/mydbconsolelite/`。运行该目录的 `./uninstall.sh` 可移除应用，个人配置会保留。

<details>
<summary>macOS 网络数据库依赖</summary>

使用 Apple Silicon 默认的 Homebrew 路径，按需要安装对应的客户端库。

```sh
brew install mysql-client
brew install libpq
```

应用加载 `/opt/homebrew/opt/mysql-client/lib/libmysqlclient.24.dylib` 或 `/opt/homebrew/opt/mysql/lib/libmysqlclient.24.dylib`，PostgreSQL 加载 `/opt/homebrew/opt/libpq/lib/libpq.5.dylib`。如果安装的客户端只提供其他主版本，请先确认库版本匹配。无需为连接远程数据库在本机启动数据库服务器。

</details>

## 第一次使用

1. 打开「本地示例」，双击 `orders` 查看订单。拖动左侧分隔线可以看清长表名。
2. 将鼠标停在字段标题上可查看数据库返回的字段注释。Windows 和 macOS 点「查看」切换右侧的信息与 DDL。Linux 在表页中点「信息」或「DDL」。
3. 选中数据库，点「新建查询」，试着运行下面的 SQL。要使用自己的数据库，点「连接」添加配置，再选择库或架构。

```sql
SELECT status, COUNT(*) AS order_count, ROUND(SUM(amount), 2) AS total
FROM orders
GROUP BY status
ORDER BY total DESC;
```

4. 点「保存」为查询取名。左侧的「查询」列出当前连接、当前库下保存在本机的语句，双击即可重新打开。要在其他电脑使用，请另存为 SQL 文件。

Windows 和 Linux 的示例库位于内存，断开后重置。保存的查询会保留在本机。

## 功能对照

| 功能 | Windows x64 / x86 与 Linux x86_64 | macOS arm64 |
| --- | --- | --- |
| 连接、表和视图、分页浏览、字段类型与注释 | 支持 | 支持 |
| SQL 高亮、多标签、停止查询、保存与打开 SQL | 支持 | 支持 |
| 表结构、索引、信息和 DDL | 支持 | 支持 |
| 导出 | CSV，当前页或当前结果集 | CSV、JSON |
| 可视化设计表、直接编辑记录、CSV 导入 | 暂未提供，可通过 SQL 修改表或数据 | 支持 |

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
- **Linux** 保存连接配置和查询到 `$XDG_CONFIG_HOME/MyDBConsoleLite/workspace.json`，通常位于 `~/.config/MyDBConsoleLite/`。一次使用一个连接，每次连接网络数据库时都需输入密码。
- **macOS** 的连接和保存的查询位于 `~/Library/Application Support/MyDBConsole Lite/`。勾选保存密码后使用系统钥匙串。
- 保存的 SQL 和导出的文件可能包含敏感内容。分享前请检查。只需要查数据时，建议使用数据库授予只读权限的账号。Windows 和 Linux 新建网络连接默认要求验证 TLS 证书和主机名，关闭该选项可能允许明文连接。

## 从源码构建

### Windows 与 Linux

安装 .NET 10 SDK，在仓库根目录按目标平台选择一条命令。

```sh
dotnet publish Windows/MyDBConsoleLite.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o .build/win-publish
dotnet publish Windows/MyDBConsoleLite.csproj -c Release -r win-x86 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o .build/win-publish-x86
dotnet publish Linux/MyDBConsoleLite.csproj -c Release -r linux-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o .build/linux-publish-x64
```

发布时将对应的第三方许可文本放到各发布目录的 `licenses/` 下。打包脚本需要 Bash 和 Python 3.8+，Windows 安装程序还需要 NSIS 3。

```sh
bash Windows/package.sh x64
bash Windows/package.sh x86
bash Linux/package.sh
```

### macOS arm64

需要 Xcode 命令行工具、MySQL 客户端和 libpq 头文件。构建应用或独立生成 DMG 可以分别执行下列命令。

```sh
brew install mysql-client libpq
./build.sh release
./Tools/package-macos.sh
```

三个平台的打包脚本均将发布文件写到 `.build/release/`。
