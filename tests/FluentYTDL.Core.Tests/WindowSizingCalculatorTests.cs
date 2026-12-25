using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Tests;

public sealed class WindowSizingCalculatorTests
{
    [Theory]
    [InlineData(0, 0, 1920, 1040, 96, 1613, 894, 1120, 700, 1.0)]
    [InlineData(0, 0, 1920, 1040, 144, 1680, 915, 1680, 915, 1.5)]
    [InlineData(0, 0, 2560, 1400, 120, 2100, 1204, 1400, 875, 1.25)]
    [InlineData(0, 0, 2560, 1400, 144, 2151, 1204, 1680, 1050, 1.5)]
    [InlineData(0, 0, 3840, 2112, 192, 3226, 1816, 2240, 1400, 2.0)]
    public void ComputePrimaryWindow_ScalesWithDisplayResolutionAndDpi(
        int workLeft,
        int workTop,
        int workWidth,
        int workHeight,
        int dpi,
        int expectedWidth,
        int expectedHeight,
        int expectedMinWidth,
        int expectedMinHeight,
        double expectedScale)
    {
        WindowSizingResult result = WindowSizingCalculator.ComputePrimaryWindow(
            workLeft,
            workTop,
            workWidth,
            workHeight,
            dpi);

        Assert.Equal(expectedScale, result.Scale, precision: 3);
        Assert.Equal(expectedWidth, result.Width);
        Assert.Equal(expectedHeight, result.Height);
        Assert.Equal(expectedMinWidth, result.MinWidth);
        Assert.Equal(expectedMinHeight, result.MinHeight);
        Assert.InRange(result.Width, result.MinWidth, workWidth);
        Assert.InRange(result.Height, result.MinHeight, workHeight);
        Assert.Equal(workLeft + (workWidth - result.Width) / 2, result.Left);
        Assert.Equal(workTop + (workHeight - result.Height) / 2, result.Top);
    }

    [Fact]
    public void ComputePrimaryWindow_RestoresSavedLogicalDimensionsAndClampsToWorkArea()
    {
        // Saved 1520x920 logical restored cleanly at 125% DPI on 2560x1400 work area.
        WindowSizingResult restored = WindowSizingCalculator.ComputePrimaryWindow(
            0, 0, 2560, 1400, 120, savedLogicalWidth: 1520, savedLogicalHeight: 920);
        Assert.Equal(1900, restored.Width);
        Assert.Equal(1150, restored.Height);

        // Oversized saved state clamps inside 95% / 94% of logical work area on a smaller 1080p@150% screen.
        WindowSizingResult clampedLarge = WindowSizingCalculator.ComputePrimaryWindow(
            100, 40, 1920, 1040, 144, savedLogicalWidth: 2200, savedLogicalHeight: 1400);
        Assert.InRange(clampedLarge.Width, clampedLarge.MinWidth, 1920);
        Assert.InRange(clampedLarge.Height, clampedLarge.MinHeight, 1040);
        Assert.True(clampedLarge.Left >= 100);
        Assert.True(clampedLarge.Top >= 40);

        // Below-minimum saved state clamps up to minimum dimensions.
        WindowSizingResult clampedSmall = WindowSizingCalculator.ComputePrimaryWindow(
            0, 0, 2560, 1400, 96, savedLogicalWidth: 700, savedLogicalHeight: 500);
        Assert.Equal(1120, clampedSmall.Width);
        Assert.Equal(700, clampedSmall.Height);
    }

    [Fact]
    public void ComputeDetachedWindow_StaysWithinWorkAreaAcrossDpi()
    {
        WindowSizingResult r = WindowSizingCalculator.ComputeDetachedWindow(50, 20, 2560, 1400, 120);
        Assert.Equal(1050, r.Width);
        Assert.Equal(775, r.Height);
        Assert.True(r.MinWidth <= r.Width);
        Assert.True(r.MinHeight <= r.Height);
        Assert.True(r.Left >= 50 && r.Top >= 20);
    }
}
