using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.AppUpdate;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Tests;

/// <summary>A page of releases on this computer, with real packages, and an update center that looks there.</summary>
internal sealed class AppUpdateRig : IAsyncDisposable
{
    private readonly TestSandbox _sandbox = new();
    private readonly HttpListener _server = new();
    private readonly Dictionary<string, byte[]> _files = [];
    private readonly JsonArray _releases = [];
    private readonly string _url;

    public AppUpdateRig()
    {
        int port;
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        _url = $"http://127.0.0.1:{port}/";
        _server.Prefixes.Add(_url);
        _server.Start();
        _ = ServeAsync();
        Settings = new SettingsService(_sandbox.Paths);
        Settings.Update(s => s with { ProxyMode = ProxyModeKind.Off });
        Center = NewCenter();
    }

    public SettingsService Settings { get; }
    public AppUpdateCenter Center { get; private set; }
    public List<string> Requests { get; } = [];
    public List<(string Code, IReadOnlyDictionary<string, string> Parameters)> Messages { get; } = [];
    public List<string> UpdatersStarted { get; } = [];
    public HttpStatusCode ListAnswer { get; set; } = HttpStatusCode.OK;
    public bool Busy { get; set; }
    public TaskCompletionSource? HoldDownloads { get; set; }
    public string Folder => Path.Combine(_sandbox.Paths.TempDir, "app-update");
    public int PackageDownloads => Requests.Where(r => r.EndsWith(".zip", StringComparison.Ordinal)).Count();

    /// <summary>The program was closed and is started again, perhaps as another version.</summary>
    public async Task RestartProgramAsync(string version = "4.0.0")
    {
        await Center.DisposeAsync();
        Center = NewCenter(version);
        Center.Start();
    }

    public void WriteReport(string reason) => File.WriteAllText(
        Path.Combine(_sandbox.Paths.LogsDir, "update_rollback_report.json"),
        new JsonObject { ["rolledBackAtUtc"] = DateTimeOffset.UtcNow.ToString("O"), ["reason"] = reason, ["restoredFilesCount"] = 3 }.ToJsonString());

    /// <param name="packedVersion">Another version than the release says, for a package that was mixed up.</param>
    public void Publish(string version, bool prerelease = false, bool draft = false, int? format = 1, string? packedVersion = null, bool damaged = false)
    {
        byte[] zip = Pack(packedVersion ?? version);
        string name = $"FluentYTDL-{version}-win-x64-update.zip";
        var assets = new JsonArray(Asset(version, name, zip));
        if (format is not null)
        {
            var manifest = new JsonObject
            {
                ["format"] = format,
                ["version"] = version,
                ["package"] = new JsonObject { ["file"] = name, ["size"] = zip.Length, ["sha256"] = damaged ? new string('0', 64) : Convert.ToHexString(SHA256.HashData(zip)) },
            };
            assets.Add(Asset(version, AppReleaseFinder.ManifestFileName, Encoding.UTF8.GetBytes(manifest.ToJsonString())));
        }

        _releases.Add(new JsonObject
        {
            ["tag_name"] = "v" + version,
            ["body"] = $"What is new in {version}\r\n\r\n<!-- download -->\r\nHow to install",
            ["html_url"] = "https://github.com/example/releases/" + version,
            ["published_at"] = "2026-12-29T00:00:00Z",
            ["draft"] = draft,
            ["prerelease"] = prerelease,
            ["assets"] = assets,
        });
    }

    public async Task<AppUpdateState> CheckAsync(bool force = true, bool announce = true) => await Center.CheckAsync(force, announce);

    public async Task<AppUpdateState> PrepareAsync()
    {
        Center.Prepare();
        await UntilAsync(() => Center.State.Phase is AppUpdatePhase.Ready or AppUpdatePhase.Failed);
        return Center.State;
    }

    public static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; !condition(); i++)
        {
            Assert.True(i < 1000, "This did not happen within 10 seconds.");
            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        HoldDownloads?.TrySetResult();
        await Center.DisposeAsync();
        _server.Close();
        _sandbox.Dispose();
    }

    private AppUpdateCenter NewCenter(string version = "4.0.0") => new(
        _sandbox.Paths,
        Settings,
        new AppUpdateHooks(version, CanInstall: true, FirstCheckAfter: TimeSpan.FromHours(1), () => Busy, UpdatersStarted.Add, (_, code, parameters) => Messages.Add((code, parameters))),
        observability: null,
        AppUpdateSource.Choose(_url + "releases"));

    private JsonObject Asset(string version, string name, byte[] content)
    {
        string path = $"{version}/{name}";
        _files["/" + path] = content;
        return new JsonObject { ["name"] = name, ["size"] = content.Length, ["browser_download_url"] = _url + path };
    }

    private static byte[] Pack(string version)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "FluentYTDL.exe", version);
            Add(zip, "wwwroot/index.html", "page");
            Add(zip, "app-files.manifest.json", new JsonObject { ["version"] = version, ["files"] = new JsonArray("FluentYTDL.exe", "wwwroot/index.html") }.ToJsonString());
        }

        return memory.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                HttpListenerContext request = await _server.GetContextAsync();
                string path = request.Request.Url!.AbsolutePath;
                lock (Requests)
                {
                    Requests.Add(path);
                }

                _ = AnswerAsync(request.Response, path);
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
        {
            // Closed.
        }
    }

    private async Task AnswerAsync(HttpListenerResponse response, string path)
    {
        if (path.EndsWith(".zip", StringComparison.Ordinal) && HoldDownloads is { } hold)
        {
            await hold.Task;
        }

        byte[]? content = path == "/releases" ? Encoding.UTF8.GetBytes(_releases.ToJsonString()) : _files.GetValueOrDefault(path);
        response.StatusCode = path == "/releases" ? (int)ListAnswer : content is null ? 404 : 200;
        response.Close(content ?? [], willBlock: false);
    }
}
