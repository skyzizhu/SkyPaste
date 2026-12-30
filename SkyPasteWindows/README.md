# SkyPaste for Windows（Windows 10 / Windows 11，64 位）

> Windows 发布版为 **64 位（x64）**，适用于兼容 x64 的 Windows 10 和 Windows 11。

SkyPaste 的 Windows 版支持保存、搜索、预览和收藏文本、链接、图片、文件、文件夹、代码和邮箱。

## 功能一览

- **剪贴板历史**：文本、链接、图片、文件、文件夹、代码、邮箱自动分类；来源应用徽标；按天分组
- **筛选器**：全部 / 文本 / 图片 / 文件 / 目录 / 代码 / URL / 邮箱 / 收藏，支持右键移动与拖拽排序，顺序持久化
- **搜索**：大小写不敏感子串匹配 + 中文关键词索引 + 搜索语法：
  - `type:text / type:image / type:file / type:folder / type:code / type:url / type:email`
  - `source:local / source:device`
  - `fav|收藏`（仅收藏）、`today|今天`、`yesterday|昨天`
  - 多词 AND 匹配
- **快捷键**：`Ctrl+Shift+V`（可配置 A–Z + Ctrl/Shift/Alt/Win）呼出主面板
  - `Enter` 粘贴（或复制，取决于设置）、`Ctrl+C` 复制、`Ctrl+1...9` 快捷复制第 N 项
  - `↑/↓` 导航、`Esc` 关闭面板
- **粘贴回原应用**：复制后自动切回之前的窗口并注入 `Ctrl+V`（可在设置关闭，改为"选中即复制"）
- **图片预览**：0.4–5× 缩放平移、双击 3×、按 Ctrl+滚轮缩放、画笔标注（5 色、2–12 宽、撤销/清除）、标注后按原始分辨率导出 PNG
- **文件详情**：信息（名称/类型/大小/修改时间/路径）、目录内容列表、图片文件双视图（信息 ↔ 预览）、缺失路径提示
- **批量操作**：全选 / 收藏 / 取消收藏 / 删除
- **剪贴板统计**：今日 / 7 天 / 30 天 / 6 个月 / 1 年五档，复制趋势、类型分布、来源应用统计
- **隐私过滤**：忽略密码管理器内容、验证码、银行卡号（Luhn 校验）、API Token/JWT/私钥类敏感文本
- **忽略应用**：按进程名或应用名忽略（如 `1password.exe`）
- **主题**：跟随系统 / 浅色 / 深色；**6 语言**：English / 简体中文 / 繁體中文 / 日本語 / 한국어 / Français
- **托盘图标**：左键弹出轻量剪贴板列表（80 条以内），右键菜单打开面板/统计/设置/退出
- **手机剪贴板**：记录 Windows「手机连接」同步到系统剪贴板的内容
- **本地存储**：`%APPDATA%\SkyPaste\`（`history.sqlite` + `statistics.sqlite` + `settings.json`），损坏自动备份恢复

## 手机剪贴板

将支持跨设备复制粘贴的手机连接到 Windows「手机连接」，在「设置 → 功能」中启用「跨设备复制和粘贴」。手机上的内容同步到 Windows 剪贴板后，SkyPaste 会把它记录在历史里，可用「手机端内容」筛选。

## Windows 与 Mac 剪贴板同步

1. 两台电脑连接同一局域网，并运行支持「电脑间同步」的 SkyPaste。
2. 在两端打开「同步与隐私 → 电脑间同步」。如系统询问，请允许 SkyPaste 访问本地网络。
3. 等待另一台电脑出现，对照其设置页显示的本机标识，然后在两端各点击一次「信任」。
4. 在任一端复制文字，另一端的 SkyPaste 历史会显示这条记录，可按需粘贴。

同步范围为双方在线时新复制的文本，每条最多 256 KiB（UTF-8）。已信任的设备可在设置中取消信任。

## 从源码构建

要求：.NET 8 SDK（Windows / macOS / Linux 均可构建）。目标系统为兼容 x64 的 Windows 10 2004（Build 19041）及以上和 Windows 11。

在 Windows 上安装 Inno Setup 6.5 或更新版本（包含日语、韩语、法语语言文件）后，从 `SkyPasteWindows` 运行以下命令生成 x64 安装器和便携包。产物默认位于 `output/`，也可以通过 `-OutputDirectory` 指定其他目录。

- 在线安装包使用系统的 .NET 8 桌面运行时，适合日常分发。仅在缺少运行时时联网下载，并在执行前校验签名。
- 离线安装包内置运行时。由 Inno Setup 对整个单文件程序统一压缩，减少重复压缩带来的下载开销，安装后的主程序占用空间会增加。
- 本地脚本单独生成内部压缩的便携程序，ZIP 中仅保留可执行文件和许可证。
- 运行 `SkyPaste.exe --verify-package` 会加载界面资源、六种语言和内存 SQLite 数据库后退出。退出码 0 表示自检通过。此模式不会启动剪贴板监听或访问历史库。

```powershell
.\scripts\Build-Windows.ps1
# 精简安装包，缺少 .NET 8 Desktop Runtime 时在安装过程中联网下载。
# 系统可能要求管理员授权安装微软运行时。
.\scripts\Build-Windows.ps1 -DownloadRuntime
```

```bash
cd SkyPasteWindows
dotnet build SkyPaste.sln
dotnet test tests/SkyPaste.Tests/SkyPaste.Tests.csproj

# 发布单文件 exe（自包含，无需安装 .NET）
dotnet publish src/SkyPaste/SkyPaste.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

CI：仓库根目录 `.github/workflows/windows-build.yml` 在 windows-latest 上自动构建 + 测试 + 发布 zip 工件（Actions 页面可下载）。打 tag 并创建 GitHub Release 时会额外构建 Inno Setup 安装器，并将 zip + Setup.exe 附加到 Release：

```bash
git tag v0.1.0 && git push origin v0.1.0
gh release create v0.1.0 --title "SkyPaste v0.1.0" --notes "..." --draft
```

版本号从 Release tag 自动注入到 exe 元数据。

## 目录结构

```
SkyPasteWindows/
├── SkyPaste.sln
├── .github/workflows/windows-build.yml
├── scripts/                 # make_icon.py / make_resx.py（生成资产）
├── src/SkyPaste.Core/       # 可移植核心：模型、分类、搜索、指纹、敏感过滤、
│                            # SQLite 存储、统计、设置、本地化（6 语言 resx）
├── src/SkyPaste/            # WPF 壳：Win32 互操作、剪贴板监听/读写、热键、粘贴回、
│                            # 托盘、主题、拖拽、另存为、预览/主面板/设置/统计/调试窗口
└── tests/SkyPaste.Tests/    # xUnit 单元测试
```

## 与 macOS 版的差异

| macOS | Windows |
|---|---|
| 通用剪贴板（iPhone 系统级） | Windows「手机连接」的跨设备剪贴板 |
| Cmd+Shift+V / Cmd+C / Cmd+1..9 | Ctrl+Shift+V / Ctrl+C / Ctrl+1..9 |
| NSPasteboard 逐格式快照 | CF_HDROP / CF_DIB / CF_UNICODETEXT |
| 分享面板 | 使用 Windows 系统分享面板 |
| 系统翻译 | 从列表或文本详情复制原文并打开 Microsoft Translator，用户粘贴后翻译 |
| 跨设备剪贴板系统设置 | 偏好设置提供 Windows 剪贴板设置入口 |
| 登录自启 SMAppService | 注册表 Run 键 |

## 隐私

SkyPaste 将历史、统计和偏好设置保存在本机 `%APPDATA%\SkyPaste\`。手机和电脑之间的剪贴板传输由 Windows「手机连接」处理。

## License

[MIT](../LICENSE)
