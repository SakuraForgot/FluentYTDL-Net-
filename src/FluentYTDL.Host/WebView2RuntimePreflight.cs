using System.Diagnostics;
using FluentYTDL.Core.Runtime;
using Microsoft.Web.WebView2.Core;

namespace FluentYTDL.Host;

internal static class WebView2RuntimePreflight
{
    private const string EvergreenBootstrapperUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    public static async Task<bool> EnsureAvailableAsync(AppPaths paths, bool isInteractive)
    {
        if (HasAvailableRuntime(out string? version))
        {
            return true;
        }

        if (!isInteractive)
        {
            return false;
        }

        DialogResult choice = MessageBox.Show(
            "未检测到 Microsoft Edge WebView2 运行时，FluentYTDL 需要此组件才能渲染桌面界面。\n\n" +
            "点击“是”将自动下载官方离线引导安装程序并启动安装（临时文件存放在软件 data\\temp 目录）。\n\n" +
            "Microsoft Edge WebView2 Runtime is not installed. Click Yes to download and launch the official installer.",
            "FluentYTDL - 需要 WebView2 运行时",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (choice != DialogResult.Yes)
        {
            return false;
        }

        paths.EnsureCreated();
        string installerPath = Path.Combine(paths.TempDir, "MicrosoftEdgeWebview2Setup.exe");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            using HttpResponseMessage resp = await http.GetAsync(EvergreenBootstrapperUrl).ConfigureAwait(true);
            resp.EnsureSuccessStatusCode();
            await using (FileStream fs = new(installerPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await resp.Content.CopyToAsync(fs).ConfigureAwait(true);
            }

            using Process? proc = Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = "/install",
                UseShellExecute = true,
            });
            if (proc is not null)
            {
                await proc.WaitForExitAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"WebView2 运行时安装失败：{ex.Message}\n\n请手动安装 Microsoft Edge WebView2 Evergreen Runtime 后重试。",
                "FluentYTDL",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(installerPath))
                {
                    File.Delete(installerPath);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        return HasAvailableRuntime(out version);
    }

    public static bool HasAvailableRuntime(out string? version)
    {
        try
        {
            string available = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (!string.IsNullOrWhiteSpace(available))
            {
                version = available;
                return true;
            }
        }
        catch
        {
            // Missing or unreadable WebView2 runtime.
        }

        version = null;
        return false;
    }
}
