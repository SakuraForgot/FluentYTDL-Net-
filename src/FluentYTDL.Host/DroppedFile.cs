using System.Text.Json;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Serialization;
using Microsoft.Web.WebView2.Core;

namespace FluentYTDL.Host;

/// <summary>
/// Tells the page where a file dropped on it is stored. A page only sees the name; WebView2 hands the path to the host
/// when the page passes the file along with its request.
/// </summary>
internal static class DroppedFile
{
    public const string Command = "window.dropped_file";

    /// <param name="passedObjects">Only readable while the message is being handled, on the window's thread.</param>
    public static IpcResponseEnvelope Answer(IpcRequestEnvelope request, IReadOnlyList<object> passedObjects)
    {
        string? path = passedObjects.OfType<CoreWebView2File>().Select(f => f.Path).FirstOrDefault(p => !string.IsNullOrEmpty(p));
        return new IpcResponseEnvelope(
            request.RequestId,
            Ok: true,
            Data: JsonSerializer.SerializeToElement(new DroppedFileResponse(path), AppJsonContext.Default.DroppedFileResponse),
            ErrorCode: null,
            ErrorParameters: null,
            StateSeq: 0);
    }
}
