# 给 AI 编码代理的项目规则

所有代理（Gemini、Claude、Codex 等）在本仓库工作前必须读本文件。规则来自已发生过的问题，违反会被退回。

## 通用

- 构建与测试产物只进 `out/`，不得在 `src/`、`tests/` 下留下 `bin/`、`obj/` 或测试报告（见 `README.md`）。`TreatWarningsAsErrors` 开启。
- 提交前运行 `scripts/run-tests.ps1`，必须全绿（.NET 测试 + tsc --noEmit + `lint-frontend.mjs`）。
- 不推送、不合并到 `main`，除非用户明确要求。

## 宿主窗口外框（`src/FluentYTDL.Host/Win32WindowChrome.cs`）

改窗口消息、窗口样式、DWM 属性、WebView 裁剪前，必须先读 [docs/host-window-chrome.md](docs/host-window-chrome.md)。最关键的两条：

1. **不得吞掉 `WM_NCPAINT`**：吞掉会让 DWM 关闭窗口边框渲染，出现可见的老式厚边框和标题重影（2026-11-19 的“双层边框”问题）。
2. **窗口样式不得带 `WS_SYSMENU`**：否则系统会在自绘按钮下面再画一组最小化/最大化/关闭按钮。

改完必须在开发实例上查 `DWMWA_NCRENDERING_ENABLED == 1` 并截图核对，查法见该文档。不要只凭代码判断外框正常。
