using System.Globalization;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Host;

/// <summary>Tells why the app cannot start in a folder it may not write to; without this it just would not open.</summary>
internal static class StoragePreflight
{
    public static bool EnsureWritable(AppPaths paths, bool isInteractive)
    {
        if (paths.CanStoreData())
        {
            return true;
        }

        if (isInteractive)
        {
            ApplicationConfiguration.Initialize();
            // The language chosen in the app is stored in the very folder that cannot be used.
            bool chinese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
            MessageBox.Show(
                chinese
                    ? $"无法写入数据文件夹，请将 FluentYTDL 移到其他位置（不要放在 Program Files），或检查磁盘空间。\n\n{paths.DataRoot}"
                    : $"The data folder is not writable. Move FluentYTDL to another location (not Program Files), or check the disk space.\n\n{paths.DataRoot}",
                "FluentYTDL",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        return false;
    }
}
