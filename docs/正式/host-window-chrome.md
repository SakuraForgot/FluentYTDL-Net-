# 宿主窗口自绘外框（ModernChromeForm）约束

适用文件：`src/FluentYTDL.Host/Win32WindowChrome.cs`、`src/FluentYTDL.Host/MainForm.cs`。修改窗口消息处理、窗口样式、DWM 属性或 WebView 裁剪区域之前必须读完本文。

## 结构

- `WM_NCCALCSIZE` 只去掉顶部标题栏，左、右、下保留系统的不可见缩放边框（最大化时补回顶部 frame 高度）。
- `DwmExtendFrameIntoClientArea(-1)` + `DWMWA_SYSTEMBACKDROP_TYPE` 让 Mica 透到客户区；客户区用 `BLACK_BRUSH` 填充（alpha 0）。
- WebView2 `Dock=Fill`，用 `Region` 抠掉顶部缩放带和右上角按钮区；按钮区由宿主用 32bpp PARGB 位图自绘，`WM_NCHITTEST` 返回 `HTMINBUTTON` / `HTMAXBUTTON` / `HTCLOSE`（`HTMAXBUTTON` 用于 Windows 11 贴靠布局浮层）。

## 硬性规则

1. **不得吞掉 `WM_NCPAINT`**（不得直接 `m.Result = 0; return;`），必须交给 `base.WndProc`。
   吞掉它会让 DWM 在窗口首次显示后关闭该窗口的非客户区渲染（`DWMWA_NCRENDERING_ENABLED` 变为 0），后果：左/右/下出现约 9px 可见的老式厚边框；原生图标和标题从 WebView 标题栏后面透出（“双层边框”“标题重影”）；`GetWindowRect` 与 `DWMWA_EXTENDED_FRAME_BOUNDS` 相等。2026-11-19 修复，见提交说明。
2. **窗口样式不得带 `WS_SYSMENU`**（`CreateParams` 中已去掉）。DWM 正常渲染且框架扩展到客户区时，系统会在顶部画自己的最小化/最大化/关闭按钮，透过半透明的自绘按钮区和我们的按钮叠成两层。保留 `WS_CAPTION`、`WS_THICKFRAME`、`WS_MINIMIZEBOX`、`WS_MAXIMIZEBOX`（贴靠、缩放、阴影、任务栏最小化依赖它们）。期望样式值 `0x16C70000`（未最大化、可见），与 VS Code、Claude 桌面版等无边框 Electron 窗口一致。代价：没有 Alt+空格系统菜单。
3. 不得对顶层窗口调用 `SetWindowRgn` / 设置 `Form.Region`、`Opacity`、`TransparencyKey`，不得设置 `DWMWA_NCRENDERING_POLICY`，这些同样会关闭或破坏 DWM 框架。需要裁剪只裁 WebView 子窗口。
4. 不要凭“看起来对”判断外框是否正常，按下面的检查验证。

## 改动后必须做的检查

在开发实例（`scripts/run-dev.ps1 -Restart`）上：

| 检查 | 期望 |
|---|---|
| `DwmGetWindowAttribute(hwnd, DWMWA_NCRENDERING_ENABLED=1)` | `1`（显示后、改标题后、切换主题后都要是 1） |
| `GetWindowLongPtr(hwnd, GWL_STYLE)` | 不含 `0x00080000`（`WS_SYSMENU`） |
| `GetWindowRect` vs `DWMWA_EXTENDED_FRAME_BOUNDS=9` | 未最大化时左右下各内缩约 8px（不相等） |
| 截图：左上角、右上角 | 只有一个图标+标题，只有一组按钮，无外圈厚边框 |
| 悬停最大化按钮约 2 秒 | 出现贴靠布局浮层 |
| 最大化 | 标题栏不被屏幕顶部裁掉，按钮显示“还原”图标 |

PowerShell 查询示例：

```powershell
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Nc {
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int s);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
}
'@
$h = (Get-Process FluentYTDL | Select-Object -First 1).MainWindowHandle
$v = 0; [void][Nc]::DwmGetWindowAttribute($h, 1, [ref]$v, 4)
"nc=$v style=0x{0:X}" -f [int64][Nc]::GetWindowLongPtr($h, -16)
```

对照：任意其他正常应用窗口的 `nc` 都是 1。若只有 FluentYTDL 是 0，问题一定在本进程的窗口消息处理里；排查方法是做一个只编译 `Win32WindowChrome.cs` 的最小 WinForms 程序，逐条让被拦截的消息直接走 `base.WndProc`，看哪一条让 `nc` 保持 1。

## 宿主自绘区与页面保持一致

右上角按钮区和顶部缩放带由宿主画，页面盖不到，所以页面背景变了宿主也要跟着变：

- 液态玻璃背景色写在两处：`StudioBackdrop.tsx` 和 `RenderLiquidBackdropBitmap`，改一处必须改另一处，否则按钮区会露出一个色块。
- 弹窗压暗页面时，`AppDialog` 发 `chrome:pageDim`，宿主用 `SetPageDim` 同步变暗。新增带遮罩的界面要用 `AppDialog`，或自己调用 `dimHostChrome`。
- 切换主题或皮肤时页面整页淡变（`presentation/crossFade.ts`），开始时发 `chrome:appearanceFade`，宿主用同样的延迟和时长淡变。两边的数值要一起改：`styles.css` 的 `::view-transition-*` 和 `AppearanceFadeMs` / `AppearanceFadeDelayMs`。
- `OnPaintBackground` 不清空按钮区和顶部缩放带，由 `OnPaint` 整块覆盖；先清空会闪一帧。
- 以上几处在浏览器里看不出来，必须在桌面程序里截图核对。
