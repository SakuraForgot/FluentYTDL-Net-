using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Routes;

/// <summary>Gets the core of a route ready, and turns "cannot be had" into a failure the user can act on.</summary>
internal static class RouteCore
{
    public static async Task<YtDlpChannelKind> EnsureAsync(
        YtDlpCores cores,
        YtDlpCoreChoice choice,
        DiagnosticsEngine diagnostics,
        string phase,
        DiagnosticRuntimeContext context,
        CancellationToken ct)
    {
        try
        {
            return await cores.EnsureAsync(choice, ct).ConfigureAwait(false);
        }
        catch (ToolchainException ex)
        {
            throw new ExtractionException(diagnostics.Diagnose(1, $"ERROR: {ex.Message}", phase: phase, runtimeContext: context), ex.Code);
        }
    }
}
