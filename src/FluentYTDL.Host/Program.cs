using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentYTDL.Contracts.CodeGen;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Host;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 3 && string.Equals(args[0], "--export-contracts", StringComparison.Ordinal))
        {
            ContractExportRunner.WriteContracts(args[1], args[2]);
            return 0;
        }

        if (args.Length >= 3 && string.Equals(args[0], "--verify-pot-live", StringComparison.Ordinal))
        {
            return RunPotLiveVerificationAsync(args[1], args[2]).GetAwaiter().GetResult();
        }

        string? appRootOverride = GetArgValue(args, "--app-root");
        string? dataRootOverride = GetArgValue(args, "--data-root");
        string? headlessReportPath = GetArgValue(args, "--headless-selfcheck");
        bool isHeadlessSelfCheck = !string.IsNullOrWhiteSpace(headlessReportPath);

        // Enforce self-contained temp/cache isolation BEFORE initializing WinForms or WebView2.
        string effectiveAppRoot = string.IsNullOrWhiteSpace(appRootOverride) ? AppContext.BaseDirectory : appRootOverride;
        AppPaths paths = new(effectiveAppRoot, dataRootOverride);
        paths.LockProcessEnvironment();

        ApplicationConfiguration.Initialize();

        using SingleInstanceCoordinator? singleInstance = isHeadlessSelfCheck
            ? null
            : SingleInstanceCoordinator.Acquire(paths);

        if (singleInstance is not null && !singleInstance.IsPrimaryInstance)
        {
            singleInstance.ForwardArgumentsToPrimaryAsync(args).GetAwaiter().GetResult();
            return 0;
        }

        if (!WebView2RuntimePreflight.EnsureAvailableAsync(paths, isInteractive: !isHeadlessSelfCheck).GetAwaiter().GetResult())
        {
            return 3;
        }

        AppHostController controller = new(paths, headlessMode: isHeadlessSelfCheck);
        try
        {
            controller.InitializeAsync().GetAwaiter().GetResult();

            if (singleInstance is not null)
            {
                singleInstance.SecondaryActivationReceived += controller.HandleSecondaryActivation;
                singleInstance.StartListening();
            }

            if (isHeadlessSelfCheck)
            {
                controller.Settings.Update(s => s with { WelcomeGuideShownForVersion = controller.AppVersion });
            }

            using var mainForm = new MainForm(controller, "main");
            if (isHeadlessSelfCheck)
            {
                return RunHeadlessSelfCheck(controller, mainForm, headlessReportPath!);
            }

            if (args.Length > 0)
            {
                mainForm.Shown += async (_, _) =>
                {
                    try
                    {
                        await mainForm.WaitReadyAsync().ConfigureAwait(true);
                        controller.HandleSecondaryActivation(args);
                    }
                    catch
                    {
                        // Ignore early window close before WebView2 finishes mounting.
                    }
                };
            }

            Application.Run(mainForm);
            return 0;
        }
        finally
        {
            controller.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static int RunHeadlessSelfCheck(AppHostController controller, MainForm mainForm, string reportPath)
    {
        int exitCode = 0;
        Exception? failure = null;

        mainForm.Shown += async (_, _) =>
        {
            try
            {
                await mainForm.WaitReadyAsync().WaitAsync(TimeSpan.FromSeconds(25)).ConfigureAwait(true);
                await Task.Delay(600).ConfigureAwait(true);

                IpcResponseEnvelope bootstrapResp = await controller.HandleIpcRequestAsync(
                    new IpcRequestEnvelope("sc_boot", "app.bootstrap", null, null, null),
                    mainForm).ConfigureAwait(true);

                IpcResponseEnvelope parseResp = await controller.HandleIpcRequestAsync(
                    new IpcRequestEnvelope(
                        "sc_parse",
                        "url.parse",
                        null,
                        null,
                        JsonSerializer.SerializeToElement(
                            new ParseInputRequest("https://www.youtube.com/watch?v=WhWc3b3KhnY&list=PLtest123"),
                            AppJsonContext.Default.ParseInputRequest)),
                    mainForm).ConfigureAwait(true);

                IpcResponseEnvelope customArgsResp = await controller.HandleIpcRequestAsync(
                    new IpcRequestEnvelope(
                        "sc_args",
                        "settings.validate_custom_args",
                        null,
                        null,
                        JsonSerializer.SerializeToElement(
                            new ValidateCustomArgsRequest("--sleep-requests 1 --cache-dir C:\\bad", "--no-mtime --exec calc"),
                            AppJsonContext.Default.ValidateCustomArgsRequest)),
                    mainForm).ConfigureAwait(true);

                string domTextLenJson = await mainForm.CoreWebView!.ExecuteScriptAsync("document.body.innerText.trim().length").ConfigureAwait(true);
                string rootMountedJson = await mainForm.CoreWebView.ExecuteScriptAsync("!!document.querySelector('[data-fluent-shell]')").ConfigureAwait(true);

                AppSettings initial = controller.Settings.GetSnapshot();
                bool webViewIpcOk = await RunWebViewPolymorphicIpcProbeAsync(mainForm.CoreWebView, initial).ConfigureAwait(true);

                string? reportDir = Path.GetDirectoryName(Path.GetFullPath(reportPath));
                string darkShot = Path.Combine(reportDir ?? controller.Paths.TempDir, "selfcheck_dark.png");
                string lightShot = Path.Combine(reportDir ?? controller.Paths.TempDir, "selfcheck_light.png");

                controller.Settings.Save(initial with { Theme = AppThemeMode.Dark, Backdrop = AppBackdropKind.Mica });
                controller.ApplyThemeToAllWindows(controller.Settings.GetSnapshot());
                await mainForm.CoreWebView.ExecuteScriptAsync("document.documentElement.classList.add('dark')").ConfigureAwait(true);
                await Task.Delay(350).ConfigureAwait(true);
                bool darkShotOk = mainForm.CaptureWindowPng(darkShot);

                controller.Settings.Save(initial with { Theme = AppThemeMode.Light, Backdrop = AppBackdropKind.Mica });
                controller.ApplyThemeToAllWindows(controller.Settings.GetSnapshot());
                await mainForm.CoreWebView.ExecuteScriptAsync("document.documentElement.classList.remove('dark')").ConfigureAwait(true);
                await Task.Delay(350).ConfigureAwait(true);
                bool lightShotOk = mainForm.CaptureWindowPng(lightShot);

                bool sentinelExists = File.Exists(Path.Combine(controller.Paths.DataRoot, ".update_ready"));
                IReadOnlyList<ToolStatusRecord> tools = await controller.Toolchain.InspectAllToolsAsync().ConfigureAwait(true);

                var toolsArr = new JsonArray();
                foreach (ToolStatusRecord t in tools)
                {
                    toolsArr.Add(new JsonObject
                    {
                        ["kind"] = t.Kind.ToString(),
                        ["exists"] = t.Exists,
                        ["compatible"] = t.Compatible,
                        ["version"] = t.Version,
                        ["statusCode"] = t.StatusCode,
                    });
                }

                var report = new JsonObject
                {
                    ["passed"] = bootstrapResp.Ok && parseResp.Ok && customArgsResp.Ok && webViewIpcOk && sentinelExists && rootMountedJson == "true",
                    ["appRoot"] = controller.Paths.AppRoot,
                    ["dataRoot"] = controller.Paths.DataRoot,
                    ["bootstrapOk"] = bootstrapResp.Ok,
                    ["parseOk"] = parseResp.Ok,
                    ["customArgsOk"] = customArgsResp.Ok,
                    ["webViewPolymorphicIpcOk"] = webViewIpcOk,
                    ["sentinelExists"] = sentinelExists,
                    ["domTextLength"] = int.TryParse(domTextLenJson, out int len) ? len : 0,
                    ["shellMounted"] = rootMountedJson == "true",
                    ["darkScreenshotPath"] = darkShotOk ? darkShot : null,
                    ["lightScreenshotPath"] = lightShotOk ? lightShot : null,
                    ["tools"] = toolsArr,
                };

                if (!string.IsNullOrEmpty(reportDir))
                {
                    Directory.CreateDirectory(reportDir);
                }

                File.WriteAllText(
                    reportPath,
                    report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                    new UTF8Encoding(false));

                bool overallOk = report["passed"]?.GetValue<bool>() == true;
                exitCode = overallOk ? 0 : 1;
            }
            catch (Exception ex)
            {
                failure = ex;
                exitCode = 1;
            }
            finally
            {
                mainForm.ForceExitApplication();
            }
        };

        Application.Run(mainForm);
        if (failure is not null)
        {
            Console.Error.WriteLine(failure.ToString());
        }

        return exitCode;
    }

    private static async Task<bool> RunWebViewPolymorphicIpcProbeAsync(Microsoft.Web.WebView2.Core.CoreWebView2 coreWebView, AppSettings currentSettings)
    {
        string settingsJson = JsonSerializer.Serialize(currentSettings, AppJsonContext.Default.AppSettings);
        string probeScript = $$"""
            (() => {
              const state = (window.__scIpcProbe = { done: false, rawOk: false, strOk: false, error: null });
              const wv = window.chrome && window.chrome.webview;
              if (!wv) {
                state.done = true;
                state.error = 'no_webview';
                return false;
              }

              const ids = { raw: 'sc_probe_raw_' + Date.now(), str: 'sc_probe_str_' + Date.now() };
              const pending = new Set([ids.raw, ids.str]);

              const onMsg = (ev) => {
                let msg = ev.data;
                if (typeof msg === 'string') {
                  try { msg = JSON.parse(msg); } catch { return; }
                }
                if (!msg || msg.type !== 'ipc:response' || !msg.payload) return;
                const resp = msg.payload;
                if (!pending.has(resp.requestId)) return;
                pending.delete(resp.requestId);
                if (resp.requestId === ids.raw) state.rawOk = Boolean(resp.ok);
                if (resp.requestId === ids.str) state.strOk = Boolean(resp.ok);
                if (!resp.ok && !state.error) state.error = resp.errorCode || 'ipc_error';
                if (pending.size === 0) {
                  wv.removeEventListener('message', onMsg);
                  state.done = true;
                }
              };

              wv.addEventListener('message', onMsg);

              // 1. Raw JS object postMessage (Chromium sorts object keys alphabetically)
              wv.postMessage({
                type: 'ipc:request',
                payload: {
                  requestId: ids.raw,
                  command: 'plan.resolve',
                  idempotencyKey: null,
                  workspaceId: null,
                  payload: {
                    media: null,
                    baseConfig: null,
                    presetOverride: {
                      deliveryMode: { mode: 'video_with_audio', state: 'explicit' },
                      video: { maxNominalTier: 1080, preferHdr: false, preferredCodec: null, state: 'auto' },
                      audio: { allowDescriptive: false, enableMultistreams: false, preferredLangs: ['en'], quality: 'best', state: 'auto', strategy: 'original_first' },
                      subtitles: { state: 'disabled' },
                      cover: { embed: true, outputFormat: 'jpg', saveExternal: false, state: 'auto' },
                      clipSection: { endSeconds: 15, mode: 'coarse', startSeconds: 5, state: 'explicit' },
                      preferredContainer: { state: 'explicit', value: 'mkv' },
                      audioExtract: { preset: 'mp3_320', state: 'explicit' },
                      outputDirectory: { state: 'inherit' },
                      filenameTemplate: { state: 'inherit' },
                      rateLimitKiBps: { state: 'inherit' },
                      minAcceptableNominalTier: { state: 'inherit' },
                      embedMetadata: { state: 'explicit', value: true },
                      embedChapters: { state: 'explicit', value: true },
                      loudnessNormalize: { state: 'explicit', value: false }
                    },
                    batchOverride: null,
                    itemOverride: null
                  }
                }
              });

              // 2. JSON string wire path matching hostBridge.ts
              wv.postMessage(JSON.stringify({
                type: 'ipc:request',
                payload: {
                  requestId: ids.str,
                  command: 'settings.update',
                  idempotencyKey: null,
                  workspaceId: null,
                  payload: {
                    settings: {{settingsJson}},
                    desktopShortcutEnabled: null,
                    startMenuShortcutEnabled: null,
                    toolsInUserPath: null
                  }
                }
              }));

              return true;
            })();
            """;

        await coreWebView.ExecuteScriptAsync(probeScript).ConfigureAwait(true);

        for (int attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(50).ConfigureAwait(true);
            string probeResultWrapped = await coreWebView.ExecuteScriptAsync("JSON.stringify(window.__scIpcProbe)").ConfigureAwait(true);
            string? probeJson = JsonSerializer.Deserialize<string>(probeResultWrapped);
            if (string.IsNullOrEmpty(probeJson))
            {
                continue;
            }

            using JsonDocument doc = JsonDocument.Parse(probeJson);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("done", out JsonElement doneEl) && doneEl.GetBoolean())
            {
                bool rawOk = root.TryGetProperty("rawOk", out JsonElement r) && r.GetBoolean();
                bool strOk = root.TryGetProperty("strOk", out JsonElement s) && s.GetBoolean();
                return rawOk && strOk;
            }
        }

        return false;
    }

    private static string? GetArgValue(string[] args, string flagName)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flagName, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static async Task<int> RunPotLiveVerificationAsync(string sandboxAppRoot, string reportLogPath)
    {
        AppPaths paths = new(Path.GetFullPath(sandboxAppRoot));
        paths.EnsureCreated();
        paths.LockProcessEnvironment();

        SettingsService settings = new(paths);
        using ObservabilityService obs = new(paths, "potlive");
        ComponentActivityCoordinator activity = new();
        ToolchainManager toolchain = new(paths, settings: settings, observability: obs);
        using PotSupervisor pot = new(paths, toolchain, obs, settings);
        toolchain.AttachPotRuntime(pot, activity);

        ConcurrentQueue<string> logs = new();
        obs.EntryLogged += e => logs.Enqueue($"[{e.TimestampUtc:O}] [{e.Level}] [{e.Category}] {e.Message}");

        using HttpClient loopbackHttp = new(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(4),
        };

        string brokenStageDir = Path.Combine(paths.TempDir, $"pot_live_broken_{Guid.NewGuid():N}");
        string brokenZipPath = Path.Combine(paths.TempDir, $"broken-pot-{Guid.NewGuid():N}.zip");

        bool passed = false;
        var report = new JsonObject();

        try
        {
            // Scenario A: Real GitHub online update + offline pre-acceptance + 3-target commit + /ping + 5-step diagnostic
            ToolReleaseCheckResult check = await toolchain
                .CheckToolUpdateAsync(ExternalToolKind.PotProvider, YtDlpChannelKind.Sabr, forceRefresh: true)
                .ConfigureAwait(false);

            ToolStatusRecord updated = await toolchain
                .DownloadAndApplyToolUpdateAsync(ExternalToolKind.PotProvider, YtDlpChannelKind.Sabr, null)
                .ConfigureAwait(false);

            bool started = await pot.EnsureStartedAsync().ConfigureAwait(false);
            int? pidBefore = pot.ProcessId;
            int portBefore = pot.Port;
            string pingRawBefore = started
                ? await loopbackHttp.GetStringAsync($"http://127.0.0.1:{pot.Port}/ping").ConfigureAwait(false)
                : string.Empty;

            PotDiagnosticStatus diagAfterUpdate = await pot.RunDiagnosticProbeAsync().ConfigureAwait(false);
            bool usableAfterUpdate = toolchain.IsPotUsable(pot.RunningVersion);
            bool scenarioAOk = started
                && pidBefore is not null
                && diagAfterUpdate.DenoReady
                && diagAfterUpdate.ServerRunning
                && diagAfterUpdate.ProbeSteps.Count == 5
                && diagAfterUpdate.ProbeSteps.All(s => s.Passed)
                && usableAfterUpdate;

            // Scenario B: Intentional pre-acceptance failure while old version serves live requests
            await Task.Delay(1200).ConfigureAwait(false);

            string installedServerDir = AppPaths.StripExtendedLengthPrefix(toolchain.GetPotServerDir());
            string installedLicense = Path.Combine(AppPaths.StripExtendedLengthPrefix(toolchain.GetPotRootDir()), "LICENSE");
            string installedPluginZip = AppPaths.StripExtendedLengthPrefix(toolchain.GetPotPluginPath());

            CopyTreeForVerification(installedServerDir, Path.Combine(brokenStageDir, "server"));
            if (File.Exists(installedLicense))
            {
                File.Copy(installedLicense, Path.Combine(brokenStageDir, "LICENSE"), overwrite: true);
            }

            File.Copy(installedPluginZip, Path.Combine(brokenStageDir, PotBundleManager.PluginArchiveFileName), overwrite: true);
            await File.WriteAllTextAsync(
                Path.Combine(brokenStageDir, "server", "src", "main.ts"),
                "Deno.exit(42);\n",
                new UTF8Encoding(false)).ConfigureAwait(false);

            CreateZipFromTree(brokenStageDir, brokenZipPath);

            string? candidateErrorCode = null;
            string? candidateErrorMessage = null;
            try
            {
                await toolchain.ImportLocalToolAsync(ExternalToolKind.PotProvider, brokenZipPath).ConfigureAwait(false);
            }
            catch (ToolchainException ex)
            {
                candidateErrorCode = ex.Code;
                candidateErrorMessage = ex.Message;
            }

            int? pidAfter = pot.ProcessId;
            int portAfter = pot.Port;
            string pingRawAfter = await loopbackHttp.GetStringAsync($"http://127.0.0.1:{pot.Port}/ping").ConfigureAwait(false);
            PotDiagnosticStatus diagAfterFail = await pot.RunDiagnosticProbeAsync().ConfigureAwait(false);
            bool usableAfterFail = toolchain.IsPotUsable(pot.RunningVersion);

            bool scenarioBOk = string.Equals(candidateErrorCode, ContractCodeCatalog.IpcErrors.PotHealthCheckFailed, StringComparison.Ordinal)
                && pidAfter == pidBefore
                && portAfter == portBefore
                && diagAfterFail.ServerRunning
                && diagAfterFail.ProbeSteps.Count == 5
                && diagAfterFail.ProbeSteps.All(s => s.Passed)
                && usableAfterFail;

            passed = scenarioAOk && scenarioBOk;

            report["passed"] = passed;
            report["sandboxAppRoot"] = paths.AppRoot;
            report["scenarioA"] = new JsonObject
            {
                ["passed"] = scenarioAOk,
                ["latestVersion"] = check.LatestVersion,
                ["downloadUrl"] = check.DownloadUrl,
                ["expectedSha256"] = check.ExpectedSha256,
                ["installedVersion"] = updated.Version,
                ["installedStatusCode"] = updated.StatusCode,
                ["pid"] = pidBefore,
                ["port"] = portBefore,
                ["pingResponse"] = pingRawBefore,
                ["usableAfterUpdate"] = usableAfterUpdate,
                ["diagnosticStatusCode"] = diagAfterUpdate.StatusCode,
                ["probeSteps"] = ToJsonSteps(diagAfterUpdate.ProbeSteps),
            };
            report["scenarioB"] = new JsonObject
            {
                ["passed"] = scenarioBOk,
                ["candidateErrorCode"] = candidateErrorCode,
                ["candidateErrorMessage"] = candidateErrorMessage,
                ["pidBefore"] = pidBefore,
                ["pidAfter"] = pidAfter,
                ["portBefore"] = portBefore,
                ["portAfter"] = portAfter,
                ["pingResponseAfter"] = pingRawAfter,
                ["usableAfterFailure"] = usableAfterFail,
                ["diagnosticStatusCode"] = diagAfterFail.StatusCode,
                ["probeSteps"] = ToJsonSteps(diagAfterFail.ProbeSteps),
            };
        }
        catch (Exception ex)
        {
            report["passed"] = false;
            report["fatalError"] = ex.ToString();
        }
        finally
        {
            pot.Stop();
            if (Directory.Exists(AppPaths.EnsureExtendedLengthPrefix(brokenStageDir)))
            {
                try { Directory.Delete(AppPaths.EnsureExtendedLengthPrefix(brokenStageDir), recursive: true); } catch { }
            }
            if (File.Exists(brokenZipPath))
            {
                try { File.Delete(brokenZipPath); } catch { }
            }

            var logsArr = new JsonArray();
            foreach (string line in logs)
            {
                logsArr.Add(line);
            }

            report["logs"] = logsArr;
            string? outDir = Path.GetDirectoryName(Path.GetFullPath(reportLogPath));
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            await File.WriteAllTextAsync(
                reportLogPath,
                report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false)).ConfigureAwait(false);
        }

        return passed ? 0 : 1;
    }

    private static JsonArray ToJsonSteps(IReadOnlyList<PotProbeStepRecord> steps)
    {
        var arr = new JsonArray();
        foreach (PotProbeStepRecord step in steps)
        {
            arr.Add(new JsonObject
            {
                ["stepKey"] = step.StepKey,
                ["passed"] = step.Passed,
                ["detail"] = step.Detail,
            });
        }

        return arr;
    }

    private static void CopyTreeForVerification(string sourceDir, string destDir)
    {
        string extSrc = AppPaths.EnsureExtendedLengthPrefix(Path.GetFullPath(sourceDir));
        string extDst = AppPaths.EnsureExtendedLengthPrefix(Path.GetFullPath(destDir));
        Directory.CreateDirectory(extDst);

        foreach (string dir in Directory.EnumerateDirectories(extSrc, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(extSrc, dir);
            Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(Path.Combine(destDir, rel)));
        }

        foreach (string file in Directory.EnumerateFiles(extSrc, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(extSrc, file);
            File.Copy(file, AppPaths.EnsureExtendedLengthPrefix(Path.Combine(destDir, rel)), overwrite: true);
        }
    }

    private static void CreateZipFromTree(string sourceDir, string destZipPath)
    {
        string fullRoot = Path.GetFullPath(sourceDir);
        string extRoot = AppPaths.EnsureExtendedLengthPrefix(fullRoot);
        using FileStream fs = new(destZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(extRoot, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(extRoot, file).Replace('\\', '/');
            ZipArchiveEntry entry = archive.CreateEntry(rel, CompressionLevel.Optimal);
            using Stream outStream = entry.Open();
            using FileStream inStream = File.OpenRead(file);
            inStream.CopyTo(outStream);
        }
    }
}
