# SkyPaste — macOS 与 Windows 双平台剪贴板管理器

<p align="center">
  <img src="skypaste/Assets.xcassets/AppIcon.appiconset/icon_512x512@2x.png" alt="SkyPaste 应用图标" width="120">
</p>

<p align="center">
  <strong>轻量的 Mac / Windows 剪贴板历史管理器。</strong><br>
  保存、搜索、预览和分类管理复制过的文本、链接、图片、文件、目录、代码与邮箱地址。
</p>

<p align="center">
  中文 | <a href="README.md">English</a>
</p>

<p align="center">
  <a href="https://apps.apple.com/us/app/skypaste-clipboard-manager/id6760884520?mt=12">Mac App Store</a> ·
  <a href="https://github.com/skyzizhu/SkyPaste/releases/latest">Windows 下载（x64）</a>
</p>

SkyPaste 会记录剪贴板历史，支持按类型分组和搜索，可从 macOS 菜单栏或 Windows 系统托盘快速打开。

## 下载

| 平台 | 安装方式 | 说明 |
|---|---|---|
| macOS 13+ | [Mac App Store](https://apps.apple.com/us/app/skypaste-clipboard-manager/id6760884520?mt=12) 或 Releases 中的 `SkyPaste-macOS.zip` | 上架版本 |
| Windows 10/11（x64） | Releases 中的 `SkyPaste-windows-portable.zip` 或 `SkyPaste-Setup-*-x64.exe` | 便携包或安装器 |

## 功能特性（双平台）

- 剪贴板历史：文本、链接、图片、文件、目录、代码、邮箱地址，带来源应用标识与按天分组。
- 分类筛选：全部 / 文本 / 图片 / 文件 / 目录 / 代码 / URL / 邮箱 / 收藏，支持拖拽排序并持久化。
- 强大的搜索：大小写不敏感子串匹配、`type:` / `source:` / `fav` / `today` 等搜索语法，Windows 端还支持**拼音首字母搜索**（输入 `jtgj` 命中"截图工具"）。
- 快速访问：菜单栏弹窗（macOS）/ 托盘弹出层（Windows）。
- 全局快捷键（macOS 默认 ⌘⇧V，Windows 默认 Ctrl+Shift+V）、粘贴回原应用、`Cmd/Ctrl+1...9` 快捷复制。
- 图片预览：缩放平移、画笔标注、按原始分辨率导出 PNG。
- 文件/目录详情：内容列表、图片文件双视图、缺失路径提示。
- 剪贴板统计：复制趋势、类型分布、来源应用统计（五种时间范围）。
- 收藏不受历史上限清理；批量选择/删除/收藏；删除当天记录带确认。
- 隐私内容过滤（密码管理器、验证码、银行卡号 Luhn 校验、API Token/JWT/私钥）与忽略应用列表。
- 外观：跟随系统 / 浅色 / 深色；六语言界面：英文、简体中文、繁体中文、日语、韩语、法语。
- 本地 SQLite 存储，损坏自动备份恢复。

### 同步方式

- **Mac ↔ Mac**：iCloud（CloudKit）文本同步；可接收 iPhone 通用剪贴板。
- **Windows ↔ Mac**：在同一局域网内，两端打开「同步与隐私 → 电脑间同步」，核对设备标识后在两端信任对方。在线时新复制的文本会加密传到对方的 SkyPaste 历史，选择记录即可复制或粘贴。
- **手机 → Windows**：SkyPaste 会记录 Windows「手机连接」同步到系统剪贴板的内容。设置步骤见 [Windows 手机剪贴板说明](SkyPasteWindows/README.md#手机剪贴板)。

### 局域网文件传输

Mac 和 Windows 可互传文件和文件夹，也支持同平台互传。两端在同一局域网内开启「电脑间同步」和文件同步，确认设备标识并互相信任。发送端复制文件后，接收端先看到名称和来源，默认不会自动下载。

- 点击菜单栏或托盘的传输图标，或打开待接收记录。可排队、暂停、继续、取消和重试。关闭窗口不影响下载。正常退出时可暂停任务，下次启动后在「文件传输」中点击「继续」。
- 「同步与隐私」中可设置保存位置、接收前询问、完成通知和并发数（1 或 2）。自动接收仅适用于已信任的设备，默认关闭，和接收前询问互斥。
- 默认保存在应用内。自选目录出现重名时保留两份，无法移入时保留应用内副本。传输记录独立于剪贴板历史；移除记录不删除用户目录中的文件。
- 发送条目最多保留 24 小时，最多 256 批。源设备需要在线，源文件需保持可访问。若已失效，请重新复制。新版之间可在暂停或正常退出后续传。旧版、临时文件丢失或源文件变化时可能需要从头接收。

## 截图（macOS）

### 菜单栏剪贴板历史

![SkyPaste 菜单栏剪贴板历史](docs/screen/screen_2.png)

### 主面板

![SkyPaste 主面板](docs/screen/screen_3.png)

### 偏好设置

![SkyPaste 偏好设置](docs/screen/screen_4.png)

### 概览

![SkyPaste 概览](docs/screen/screen_1.png)

## 本地数据位置

| 平台 | 路径 |
|---|---|
| macOS | `~/Library/Application Support/SkyPaste/history.sqlite` |
| Windows | `%APPDATA%\SkyPaste\history.sqlite` |

剪贴板历史默认保存在本机。macOS 可选择通过 iCloud 同步文本。

## 构建

| 平台 | 环境要求 | 方式 |
|---|---|---|
| macOS | Xcode 16+ | `open skypaste.xcodeproj` → Run / Archive |
| Windows（或跨平台编译） | .NET 8 SDK | `cd SkyPasteWindows && dotnet build SkyPaste.sln && dotnet test tests/SkyPaste.Tests/SkyPaste.Tests.csproj` |

Windows 发布（自包含单文件 exe）：

```bash
cd SkyPasteWindows
dotnet publish src/SkyPaste/SkyPaste.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

CI（GitHub Actions）在每次推送时自动于 `windows-latest` 构建 + 测试；打 tag 发布 Release 时会额外生成 Inno Setup 安装器，并将全部安装包附加到 Release 页面。

## 仓库结构

```
skypaste/            macOS 应用（Swift / SwiftUI，App Store 上架）
SkyPasteWindows/     Windows 应用（WPF + .NET 8），详见其 README
docs/                隐私政策、发布清单、截图
website/             官网
```

## 系统权限

### macOS

粘贴回前台应用可能需要辅助功能权限（`系统设置 -> 隐私与安全性 -> 辅助功能`）。App Sandbox 含 iCloud 与本地网络权限。

### Windows

Windows 使用 SendInput 粘贴回之前的应用。

## 发布与上架文档

- 发布清单：[docs/RELEASING.md](docs/RELEASING.md)
- App Store 清单：[docs/APP_STORE.md](docs/APP_STORE.md)
- 元数据清单：[docs/APP_STORE_CHECKLIST.md](docs/APP_STORE_CHECKLIST.md)
- 隐私政策模板：[docs/PRIVACY_POLICY.md](docs/PRIVACY_POLICY.md)
- Windows：打 tag 后创建 GitHub Release，CI 自动附加 x64 便携包与安装器

## 协议

[MIT](LICENSE)
