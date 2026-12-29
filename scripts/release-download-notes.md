## 下载哪个

- **第一次使用**：下载 `FluentYTDL-{version}-win-x64-full.zip`，解压到有写入权限的文件夹（不要使用 `C:\Program Files`），运行 `FluentYTDL.exe`。
- `…-update.zip`、`update-manifest.json` 供应用自动更新使用，无需手动下载。

系统要求：64 位 Windows 10 或 11。

## 提示“Windows 已保护你的电脑”

应用未使用代码签名，首次运行时 Windows 会显示“未知发布者”。确认文件来自本页面后，选择“更多信息”→“仍要运行”。

如需校验文件，请在 PowerShell 中运行以下命令，并与 `SHA256SUMS.txt` 对比：

```powershell
Get-FileHash .\FluentYTDL-{version}-win-x64-full.zip
```

## 从 3.x 迁移

3.x 无法自动升级到 4.0。请将新版解压到新文件夹，再通过“设置 → 组件与更新 → 导入旧版数据”迁移设置和下载记录。
