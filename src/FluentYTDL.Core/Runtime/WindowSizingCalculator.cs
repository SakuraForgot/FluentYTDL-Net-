namespace FluentYTDL.Core.Runtime;

public readonly record struct WindowSizingResult(
    int MinWidth,
    int MinHeight,
    int Width,
    int Height,
    int Left,
    int Top,
    double Scale);

/// <summary>
/// Computes resolution- and DPI-aware initial window bounds in physical pixels from DIP targets.
/// </summary>
public static class WindowSizingCalculator
{
    public const int StandardDpi = 96;

    public static WindowSizingResult ComputePrimaryWindow(
        int workLeft,
        int workTop,
        int workWidth,
        int workHeight,
        int dpi,
        double? savedLogicalWidth = null,
        double? savedLogicalHeight = null)
    {
        int safeWorkW = workWidth > 0 ? workWidth : 1920;
        int safeWorkH = workHeight > 0 ? workHeight : 1080;
        double scale = NormalizeScale(dpi);

        double logicalW = safeWorkW / scale;
        double logicalH = safeWorkH / scale;

        double minLogicalW = Math.Min(1120.0, Math.Floor(logicalW * 0.90));
        double minLogicalH = Math.Min(700.0, Math.Floor(logicalH * 0.88));
        double maxLogicalW = Math.Max(minLogicalW, Math.Floor(logicalW * 0.95));
        double maxLogicalH = Math.Max(minLogicalH, Math.Floor(logicalH * 0.94));

        double targetLogicalW = Math.Clamp(Math.Round(logicalW * 0.84), minLogicalW, Math.Min(1680.0, maxLogicalW));
        double targetLogicalH = Math.Clamp(Math.Round(logicalH * 0.86), minLogicalH, Math.Min(1040.0, maxLogicalH));

        if (savedLogicalWidth is >= 640.0 and var sw && savedLogicalHeight is >= 480.0 and var sh)
        {
            targetLogicalW = Math.Clamp(sw, minLogicalW, maxLogicalW);
            targetLogicalH = Math.Clamp(sh, minLogicalH, maxLogicalH);
        }

        return FinalizeBounds(workLeft, workTop, safeWorkW, safeWorkH, minLogicalW, minLogicalH, targetLogicalW, targetLogicalH, scale);
    }

    public static WindowSizingResult ComputeDetachedWindow(
        int workLeft,
        int workTop,
        int workWidth,
        int workHeight,
        int dpi)
    {
        int safeWorkW = workWidth > 0 ? workWidth : 1920;
        int safeWorkH = workHeight > 0 ? workHeight : 1080;
        double scale = NormalizeScale(dpi);

        double logicalW = safeWorkW / scale;
        double logicalH = safeWorkH / scale;

        double minLogicalW = Math.Min(560.0, Math.Floor(logicalW * 0.90));
        double minLogicalH = Math.Min(440.0, Math.Floor(logicalH * 0.88));
        double maxLogicalW = Math.Max(minLogicalW, Math.Floor(logicalW * 0.92));
        double maxLogicalH = Math.Max(minLogicalH, Math.Floor(logicalH * 0.92));

        double targetLogicalW = Math.Clamp(840.0, minLogicalW, maxLogicalW);
        double targetLogicalH = Math.Clamp(620.0, minLogicalH, maxLogicalH);

        return FinalizeBounds(workLeft, workTop, safeWorkW, safeWorkH, minLogicalW, minLogicalH, targetLogicalW, targetLogicalH, scale);
    }

    private static double NormalizeScale(int dpi) =>
        Math.Clamp((dpi > 0 ? dpi : StandardDpi) / (double)StandardDpi, 1.0, 4.0);

    private static WindowSizingResult FinalizeBounds(
        int workLeft,
        int workTop,
        int safeWorkW,
        int safeWorkH,
        double minLogicalW,
        double minLogicalH,
        double targetLogicalW,
        double targetLogicalH,
        double scale)
    {
        int minWidth = Math.Clamp((int)Math.Round(minLogicalW * scale), 1, safeWorkW);
        int minHeight = Math.Clamp((int)Math.Round(minLogicalH * scale), 1, safeWorkH);
        int width = Math.Clamp((int)Math.Round(targetLogicalW * scale), minWidth, safeWorkW);
        int height = Math.Clamp((int)Math.Round(targetLogicalH * scale), minHeight, safeWorkH);

        int left = workLeft + Math.Max(0, (safeWorkW - width) / 2);
        int top = workTop + Math.Max(0, (safeWorkH - height) / 2);

        return new WindowSizingResult(minWidth, minHeight, width, height, left, top, scale);
    }
}
