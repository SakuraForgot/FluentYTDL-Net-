<div align="center">

<img src="src/FluentYTDL.Frontend/src/assets/logo.png" width="112" alt="FluentYTDL 图标">

# FluentYTDL

**一款漂亮、好用的 Windows 视频下载器**

支持 YouTube 与 X，由 yt-dlp 驱动，Fluent 与液态玻璃两套界面随时切换

**简体中文** · [English](README.en.md)

[![最新版本](https://img.shields.io/github/v/release/SakuraForgot/FluentYTDL-Net-?include_prereleases&style=flat-square&label=release&color=0078D4)](https://github.com/SakuraForgot/FluentYTDL-Net-/releases)
[![检查状态](https://img.shields.io/github/actions/workflow/status/SakuraForgot/FluentYTDL-Net-/checks.yml?branch=main&style=flat-square&label=checks)](https://github.com/SakuraForgot/FluentYTDL-Net-/actions/workflows/checks.yml)
[![GPL-3.0 许可证](https://img.shields.io/badge/license-GPL--3.0-2563EB?style=flat-square)](LICENSE)
![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-149ECA?style=flat-square&logo=react&logoColor=white)

[下载安装](#下载安装) · [功能](#功能) · [界面](#界面) · [开发](#开发) · [架构](#架构)

<img src=".github/images/workbench-glass.zh.webp" width="860" alt="液态玻璃皮肤下的下载页，正在选择 4K HDR 视频的画质">

</div>

## 下载安装

> [!NOTE]
> 4.0 目前是公开预览版。遇到问题请在 [Issues](https://github.com/SakuraForgot/FluentYTDL-Net-/issues) 反馈。

1. 打开 [Releases](https://github.com/SakuraForgot/FluentYTDL-Net-/releases)，下载名称以 `-win-x64-full.zip` 结尾的文件。
2. 解压到有写入权限的文件夹，不要放在 `C:\Program Files`。
3. 运行 `FluentYTDL.exe`。所需组件已包含在内。

支持 64 位 Windows 10 和 11。应用没有代码签名，首次运行时 Windows 可能提示“未知发布者”；确认文件来自本仓库的 Releases 页面后，选择“更多信息”→“仍要运行”。

**从 3.x 迁移**：3.x 无法自动升级到 4.0。请把新版解压到新文件夹，再通过“设置 → 组件与更新 → 导入旧版数据”迁移设置和下载记录。

## 功能

| 功能 | 说明 |
|---|---|
| 🔗 **粘贴即下载** | 支持 YouTube 视频、播放列表、频道和 X 帖子；可一次粘贴多条链接，也可开启粘贴后自动下载 |
| 🎞️ **画质随你选** | 标准模式按清晰度选择；专业模式直接挑选视频流和音频流，支持 HDR 与多音轨 |
| 🎧 **单独提取** | 可只下载音频、字幕、封面或无声视频；音频可转为 MP3、M4A、Opus、FLAC、WAV |
| 💬 **字幕与配音** | 支持人工、自动生成和自动翻译字幕，可内嵌或另存；按语言顺序优先选择原声或配音 |
| 🗂️ **多套预设** | 保存多套下载设置并随时切换；设置可备份和恢复 |
| 📋 **批量下载** | 列表中每个视频都是独立任务，可跳过已下载的视频；支持暂停、继续、自动重试和批量操作 |
| 🔀 **访客与账号** | 不登录也能下载；一种方式失败时，可自动切换到另一种 |
| 🏷️ **元数据** | 自动写入标题、作者、日期、章节和封面，简介等内容可单独关闭 |
| 🔍 **媒体检查** | 查看本地文件的编码、音轨、字幕和封面，并检查文件是否完整 |
| 🔄 **应用内更新** | 应用和 yt-dlp、FFmpeg 等组件都可在应用内更新；应用更新失败时自动恢复原版本 |
| 🔒 **数据留在本地** | 设置、记录和日志都在程序旁的 `data\` 文件夹；登录信息由 Windows DPAPI 加密 |

暂不支持录制正在进行的直播。每个版本的变化见[更新记录](CHANGELOG.md)。

## 界面

两套皮肤都支持浅色、深色和跟随系统，界面语言可选简体中文或 English。

<table>
<tr>
<th width="50%">Fluent（默认）</th>
<th width="50%">液态玻璃</th>
</tr>
<tr>
<td><img src=".github/images/workbench-fluent.zh.webp" alt="Fluent 皮肤，浅色，下载页"></td>
<td><img src=".github/images/workbench-glass.zh.webp" alt="液态玻璃皮肤，深色，下载页"></td>
</tr>
<tr>
<td><img src=".github/images/tasks-fluent.zh.webp" alt="Fluent 皮肤，深色，任务页"></td>
<td><img src=".github/images/tasks-glass.zh.webp" alt="液态玻璃皮肤，浅色，任务页"></td>
</tr>
</table>

<sub>截图使用内置示例数据。</sub>

## 开发

### 从源码运行

需要 Windows、[.NET SDK 11](https://dotnet.microsoft.com/download) 和 [Node.js](https://nodejs.org/) 22.12 或更高版本。双击 `run-dev.cmd`，或在终端运行：

```powershell
.\run-dev.cmd
```

首次运行会自动安装前端依赖，并下载 yt-dlp、FFmpeg 等组件。应用已在运行时，代码有改动会重新构建并重启，没有改动则唤醒现有窗口。

| 选项 | 作用 |
|---|---|
| `-Hmr` | 启用前端热更新；会先关闭正在运行的开发实例 |
| `-Fast` | 已有构建产物时跳过构建 |
| `-Restart` | 关闭正在运行的开发实例后重新启动 |
| `-CleanData` | 清空开发沙盒数据后启动 |
| `-ResetTools` | 重新同步外部组件 |
| `-SelfCheck` | 只运行无界面自检 |

应用正在运行时，`-CleanData` 和 `-ResetTools` 需要与 `-Restart` 一起使用。

### 脚本

脚本都在 `scripts\` 下，推荐用 PowerShell 7 运行，例如：

```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\run-tests.ps1
```

| 脚本 | 作用 |
|---|---|
| `run-tests.ps1` | 运行全部 .NET 测试、前端类型检查和静态检查 |
| `gen-contracts.ps1` | 由 C# 契约生成前端 TypeScript 类型与 JSON Schema |
| `get-tools.ps1` | 下载随包组件到 `out\bundled-tools\`；加 `-Update` 会先把清单换成最新版本 |
| `pack-portable.ps1` | 构建并打包到 `out\release\`：完整包、更新包、校验值和更新清单 |
| `test-package.ps1` | 解压打好的完整包并启动一次，确认可用 |
| `test-update.ps1` | 演练应用更新，包括中断和损坏的版本；会反复打开应用窗口 |

发布新版本的步骤见[应用更新与分发](docs/规划/应用更新与分发.md#怎么发布)。

### 参与贡献

欢迎反馈问题、改进翻译和提交代码。开始前请阅读[贡献指南](CONTRIBUTING.md)、[行为准则](CODE_OF_CONDUCT.md)和[安全政策](SECURITY.md)。

- 提交前运行 `run-tests.ps1`，必须全部通过。
- 修改契约后运行 `gen-contracts.ps1`，不要手改 `generated.ts`。
- 修改窗口外框前，先读[宿主窗口外框约束](docs/正式/host-window-chrome.md)。
- 使用 AI 编码代理时，先让它读 [AGENTS.md](AGENTS.md)。

## 架构

业务规则都在 C# 核心库中，界面只负责显示和收集选择。两端共用一份由 C# 定义的契约。

```mermaid
flowchart LR
    UI["React 19 前端<br/>Fluent / 液态玻璃"]
    Host["WinForms 宿主<br/>WebView2 + 云母窗口"]
    Core["核心库<br/>解析 · 规划 · 下载"]
    Tools["外部组件<br/>yt-dlp · FFmpeg · Deno"]
    Data[("本地 data 文件夹<br/>SQLite · 设置 · 日志")]

    UI <-->|IPC| Host
    Host --> Core
    Core --> Tools
    Core --> Data
```

| 目录 | 内容 |
|---|---|
| `src/FluentYTDL.Contracts/` | 跨语言契约的唯一来源：设置、任务、IPC 等数据类型，以及代码生成 |
| `src/FluentYTDL.Core/` | 不依赖界面的业务核心：链接识别、解析、下载规划、后处理、账号和更新 |
| `src/FluentYTDL.Host/` | WinForms 桌面宿主：窗口外框、WebView2、登录窗口 |
| `src/FluentYTDL.Frontend/` | React + TypeScript + Tailwind CSS + Zustand 前端；其中 `src/components/liquid-glass/` 是上游代码（4.0.3），不要修改 |
| `src/FluentYTDL.Updater/` | 独立更新程序：替换程序文件，新版本 90 秒内未就绪则自动恢复原版本 |
| `src/FluentYTDL.ToolBundler/` | 只在打包时使用：按 `scripts/bundled-tools.json` 下载并核对固定版本的组件 |
| `tests/` | xUnit 测试、测试用启动器和脱敏的回归样本 |
| `scripts/` | 开发、测试、契约生成与发布脚本 |
| `docs/` | 项目文档，分类和目录见[文档目录](docs/README.md) |
| `out/` | 所有构建、沙盒、测试与发布产物（Git 忽略） |

> [!IMPORTANT]
> 构建与测试产物只能写入 `out/`，不要在 `src/` 或 `tests/` 下留下 `bin/`、`obj/` 或测试报告。

更详细的设计见[架构文档](docs/正式/架构.md)。

## 致谢

- [yt-dlp](https://github.com/yt-dlp/yt-dlp)：媒体解析与下载
- [FFmpeg](https://ffmpeg.org/)：音视频处理
- [Deno](https://deno.com/)：JavaScript 运行时
- [AtomicParsley](https://github.com/wez/atomicparsley)：MP4 标签与封面写入
- [bgutil-ytdlp-pot-provider](https://github.com/Brainicism/bgutil-ytdlp-pot-provider)：YouTube 验证组件
- [liquid-glass](https://github.com/bilalgursen/liquid-glass)：液态玻璃组件

## 许可证

源代码使用 [GPL-3.0](LICENSE)。[商标政策](TRADEMARK.md)保护项目身份，但不减少 GPL 授予的权利；[学术诚信说明](ACADEMIC_HONESTY.md)解释署名要求，不附加许可证限制。第三方许可证见 [licenses/](licenses/README.md)。

请只下载你有权保存的内容，并遵守所在地法律及相关平台的服务条款。本项目与 YouTube、X 及其关联公司无关。
