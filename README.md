# FluentYTDL (.NET 11 + WinForms + WebView2 + React 19 双皮肤正式工程)

本仓库为 **FluentYTDL 正式工程目录**（`.NET 11` C# 业务核心 + WinForms DWM Mica 无边框宿主 + WebView2 + React 19 双皮肤前端），支持在 **`Fluent 默认`（WinUI 3 / Fluent Design 2）** 与 **`液态玻璃`（Apple Liquid Glass，MIT `bilalgursen/liquid-glass`）** 之间实时无缝切换并持久化配置。

历史研究文档与试验原型留在旧项目 `YouTube(electron)` 的 `_research_archive/` 中，不在本仓库；构建、运行沙盒与发布产物严格物理隔离于 `out/`。AI 编码代理请先读 [AGENTS.md](AGENTS.md)；修改宿主窗口外框前请先读 [docs/正式/host-window-chrome.md](docs/正式/host-window-chrome.md)。项目文档的分类与目录见 [docs/README.md](docs/README.md)。

## 目录与构建/测试物理隔离规范

| 目录 | 用途与边界 |
|---|---|
| `src/FluentYTDL.Contracts/` | 跨语言唯一契约真相源（C08 / C12 / D13–D15 / Settings / IPC DTO、`AppJsonContext` 源生成、C#→TS 多态代码生成与 JSON Schema 导出） |
| `src/FluentYTDL.Core/` | 纯业务核心库（无任何 UI 依赖）：URL 权威识别、BCP-47 匹配、无损 `CanonicalMedia` 清洗、音轨评分、容器兼容与纯函数规划器 `PlanResolver.ResolvePlan` |
| `src/FluentYTDL.Host/` | WinForms + DWM Mica/自绘标题栏 + WebView2 正式桌面宿主壳 |
| `src/FluentYTDL.Updater/` | 独立自更新器与 `.update_ready` 90s 看门狗回滚程序 |
| `src/FluentYTDL.ToolBundler/` | 只在打包时用：按 `scripts/bundled-tools.json` 下载固定版本的外部组件并核对，不随软件发布 |
| `src/FluentYTDL.Frontend/` | React 19 + TypeScript + Tailwind CSS v4 + Zustand v5 正式双皮肤前端工程（严禁修改 `src/components/liquid-glass/` 上游 44 文件，当前为 4.0.3） |
| `tests/FluentYTDL.Core.Tests/` | xUnit 自动化单元测试 |
| `tests/Fixtures/` | 脱敏真实形态黄金回归语料 |
| `scripts/` | 契约生成、测试运行与正式发布脚本 |
| `out/`（Git 忽略） | 唯一编译、沙盒、测试与正式发布产物目录（`dev-build/`、`dev-sandbox/`、`test-runs/`、`bundled-tools/`、`release/`） |

## 常用命令

```powershell
# 0. 启动桌面开发实例（支持 -Hmr Vite 热更新、-Restart、-CleanData、-ResetTools、-SelfCheck）
#    可直接双击。程序已在运行时：代码有改动会重新构建并重启，没有改动则唤醒现有窗口；-Hmr 总会先关掉正在运行的开发实例
.\run-dev.cmd
.\run-dev.cmd -Hmr
.\run-dev.cmd -ResetTools -SelfCheck

# 1. 从 C# 契约生成前端 TypeScript 类型与 JSON Schema 快照
powershell -ExecutionPolicy Bypass -File .\scripts\gen-contracts.ps1

# 2. 运行全部 .NET 单元测试、React 严格类型检查与前端静检
powershell -ExecutionPolicy Bypass -File .\scripts\run-tests.ps1

# 3. 下载随包组件到 out/bundled-tools/；加 -Update 先把清单换成最新版本
powershell -ExecutionPolicy Bypass -File .\scripts\get-tools.ps1

# 4. 构建并打包到 out/release/：完整包、更新包（不带组件）、SHA256SUMS.txt 和更新清单
powershell -ExecutionPolicy Bypass -File .\scripts\pack-portable.ps1

# 5. 解压打好的完整包并启动一次，确认能用
powershell -ExecutionPolicy Bypass -File .\scripts\test-package.ps1

# 6. 演练软件更新：随机中断、坏版本、正常更新（会反复打开软件窗口）
powershell -ExecutionPolicy Bypass -File .\scripts\test-update.ps1
```

发布新版本的步骤见[应用更新与分发](docs/规划/应用更新与分发.md#怎么发布)，每个版本的变化写在 [CHANGELOG.md](CHANGELOG.md)。

## 许可证

源代码使用 [GPL-3.0](LICENSE)。[商标政策](TRADEMARK.md)保护项目身份但不减少 GPL 授予的权利；[学术诚信说明](ACADEMIC_HONESTY.md)解释署名要求，不附加许可证限制。第三方许可证见 [licenses/](licenses/README.md)。

另见[贡献指南](CONTRIBUTING.md)、[行为准则](CODE_OF_CONDUCT.md)和[安全政策](SECURITY.md)。
