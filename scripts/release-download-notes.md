## 下载哪个

- **第一次使用**：下载 `FluentYTDL-{version}-win-x64-full.zip`，解压到一个自己能写入的文件夹（不要放在 `C:\Program Files`），打开里面的 `FluentYTDL.exe`。
- `…-update.zip`、`update-manifest.json` 是给软件自动更新用的，不用手动下载。

需要 64 位 Windows 10 或 11。

## 提示“Windows 已保护你的电脑”

软件没有购买代码签名，第一次打开时 Windows 会显示“未知发布者”。确认是从这个页面下载的，再点“更多信息”→“仍要运行”。想核对文件，可以在 PowerShell 里运行下面的命令，和 `SHA256SUMS.txt` 里的值比较：

```powershell
Get-FileHash .\FluentYTDL-{version}-win-x64-full.zip
```

## 从 3.x 过来

4.0 是重写的版本，不会从 3.x 自动升级。请解压到新文件夹，再到“设置 → 组件与更新 → 导入旧版数据”导入设置和下载记录。
