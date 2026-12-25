namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Exception carrying a catalogued machine code (<see cref="FluentYTDL.Contracts.Diagnostics.ContractCodeCatalog.IpcErrors"/>)
/// for toolchain probe, validation, installation, or import failures.
/// </summary>
public sealed class ToolchainException(string code, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
}
