using System.Collections.Concurrent;
using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class DownloadEngineControlTests
{
    [Fact]
    public async Task ManagedProcessController_SuspendsAndResumesParentAndDescendantChildProcessTree()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string script =
            "$i = 0; while ($i -lt 40) { $i++; [Console]::Out.WriteLine(\"TICK:$i\"); [Console]::Out.Flush(); Start-Sleep -Milliseconds 60 }";
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));

        ManagedProcessController? controller = null;
        var controllerReady = new TaskCompletionSource<ManagedProcessController>(TaskCreationOptions.RunContinuationsAsynchronously);
        int tickCount = 0;

        Task<ProcessRunResult> runTask = ManagedProcessRunner.RunStreamingAsync(
            cmdExe,
            ["/c", $"powershell.exe -NoProfile -NonInteractive -EncodedCommand {encoded}"],
            sb.RootDir,
            sb.Paths,
            onLineReceived: line =>
            {
                if (line.StartsWith("TICK:", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref tickCount);
                }
            },
            onControllerCreated: ctrl =>
            {
                controller = ctrl;
                controllerReady.TrySetResult(ctrl);
            });

        ManagedProcessController ctrl = await controllerReady.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Wait until the grandchild PowerShell loop starts emitting ticks.
        await WaitUntilAsync(() => Volatile.Read(ref tickCount) >= 3, TimeSpan.FromSeconds(10));

        Assert.True(ctrl.TrySuspend());
        // Calling TrySuspend twice must remain balanced without throwing or double-counting.
        Assert.True(ctrl.TrySuspend());

        // Allow already-flushed pipe bytes to drain, then verify child emits 0 new lines while suspended.
        await Task.Delay(120);
        int frozenSnapshot = Volatile.Read(ref tickCount);
        await Task.Delay(380);
        Assert.Equal(frozenSnapshot, Volatile.Read(ref tickCount));

        Assert.True(ctrl.TryResume());
        await WaitUntilAsync(() => Volatile.Read(ref tickCount) > frozenSnapshot + 2, TimeSpan.FromSeconds(10));

        ProcessRunResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, result.ExitCode);
        Assert.False(result.Cancelled);
    }

    [Fact]
    public async Task DownloadEngine_PausesQueuedTaskBeforeDispatch_AndResumesWithSameTaskId()
    {
        using var sb = new TestSandbox();
        var (engine, db, _, intent, media, plan) = await CreateEngineAsync(sb, maxConcurrent: 1);
        await using (engine)
        {
            var slot1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var slot1Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int runCount = 0;

            engine.DownloadRunnerOverride = async (_, args, payloadDir, _, _, ct) =>
            {
                int idx = Interlocked.Increment(ref runCount);
                if (idx == 1)
                {
                    slot1Entered.TrySetResult();
                    await slot1Release.Task.WaitAsync(ct);
                }

                string outFile = Path.Combine(payloadDir, $"vid_{idx}.mp4");
                await File.WriteAllBytesAsync(outFile, new byte[12_000], ct);
                return new ProcessRunResult(0, Cancelled: false, [outFile]);
            };

            ParsedUrlTarget t1 = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY");
            ParsedUrlTarget t2 = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=dQw4w9WgXcQ");

            TaskRecord r1 = await engine.EnqueueAsync(t1, intent, media, plan);
            await slot1Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // t2 waits in queue because concurrency = 1.
            TaskRecord r2 = await engine.EnqueueAsync(t2, intent, media, plan);
            (bool pausedOk, TaskRecord? pausedR2) = await engine.PauseTaskAsync(r2.Id);
            Assert.True(pausedOk);
            Assert.NotNull(pausedR2);
            Assert.Equal(TaskStatusKind.Paused, pausedR2!.Status);
            Assert.Equal("paused_by_user", pausedR2.StatusDetailCode);

            // Release slot1 -> t2 MUST NOT run because it was removed from _pendingQueue when paused.
            slot1Release.TrySetResult();
            await WaitUntilAsync(async () => (await db.GetTaskAsync(r1.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(5));
            await Task.Delay(150);

            Assert.Equal(1, runCount);
            Assert.Equal(TaskStatusKind.Paused, (await db.GetTaskAsync(r2.Id))!.Status);

            // Resuming t2 must keep exact same TaskId and complete cleanly.
            (bool resumeOk, TaskRecord? resumedR2, string? err) = await engine.ResumeTaskAsync(r2.Id);
            Assert.True(resumeOk, err);
            Assert.Equal(r2.Id, resumedR2!.Id);

            await WaitUntilAsync(async () => (await db.GetTaskAsync(r2.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(5));
            Assert.Equal(2, runCount);
        }
    }

    [Fact]
    public async Task DownloadEngine_SuspendsActiveProcessTreeReleasesSlot_AndLateProgressLinesDoNotOverwritePause()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var (engine, db, _, intent, media, plan) = await CreateEngineAsync(sb, maxConcurrent: 1);
        await using (engine)
        {
            string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var t1Running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var t2Finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<string>? t1Emit = null;

            engine.DownloadRunnerOverride = async (_, args, payloadDir, onLine, onCtrl, ct) =>
            {
                if (args[^1].Contains("WhWc3b3KhnY", StringComparison.Ordinal))
                {
                    t1Emit = onLine;
                    string script =
                        "$i = 0; while ($i -lt 5) { $i++; [Console]::Out.WriteLine('[FluentYTDL]downloading;1000;10000;NA;1000;9;avc1.640028;none;137;v.mp4.part'); [Console]::Out.Flush(); Start-Sleep -Milliseconds 100 }";
                    string enc = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
                    ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(
                        cmdExe,
                        ["/c", $"powershell.exe -NoProfile -NonInteractive -EncodedCommand {enc}"],
                        payloadDir,
                        sb.Paths,
                        onLineReceived: line =>
                        {
                            if (line.StartsWith("[FluentYTDL]", StringComparison.Ordinal))
                            {
                                t1Running.TrySetResult();
                            }

                            onLine?.Invoke(line);
                        },
                        ct: ct,
                        onControllerCreated: onCtrl);
                    string outFile = Path.Combine(payloadDir, "vid1.mp4");
                    await File.WriteAllBytesAsync(outFile, new byte[12_000], ct);
                    return new ProcessRunResult(res.ExitCode, res.Cancelled, [outFile]);
                }

                string out2 = Path.Combine(payloadDir, "vid2.mp4");
                await File.WriteAllBytesAsync(out2, new byte[12_000], ct);
                t2Finished.TrySetResult();
                return new ProcessRunResult(0, Cancelled: false, [out2]);
            };

            ParsedUrlTarget t1 = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY");
            ParsedUrlTarget t2 = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=dQw4w9WgXcQ");

            TaskRecord r1 = await engine.EnqueueAsync(t1, intent, media, plan);
            await t1Running.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // Queue t2 behind t1 (concurrency = 1).
            TaskRecord r2 = await engine.EnqueueAsync(t2, intent, media, plan);

            // Pause active t1 -> must suspend OS process tree AND free slot for t2!
            (bool pauseOk, TaskRecord? pausedR1) = await engine.PauseTaskAsync(r1.Id);
            Assert.True(pauseOk);
            Assert.Equal(TaskStatusKind.Paused, pausedR1!.Status);

            // Even if a buffered progress line arrives after PauseTaskAsync, status MUST stay Paused.
            t1Emit?.Invoke("[FluentYTDL]downloading;2000;10000;NA;1000;8;avc1.640028;none;137;v.mp4.part");
            Assert.Equal(TaskStatusKind.Paused, (await db.GetTaskAsync(r1.Id))!.Status);

            // Freed concurrency slot allows t2 to start and complete immediately!
            await t2Finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(async () => (await db.GetTaskAsync(r2.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(5));

            // Resume t1 in-place and verify it finishes cleanly.
            (bool resumeOk, TaskRecord? resumedR1, _) = await engine.ResumeTaskAsync(r1.Id);
            Assert.True(resumeOk);
            Assert.Equal(TaskStatusKind.Downloading, resumedR1!.Status);

            await WaitUntilAsync(async () => (await db.GetTaskAsync(r1.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task DownloadEngine_FallbackPausePreservesParts_CancelCleansSandbox_AndAbortForRemovalPreventsZombiePersistence()
    {
        using var sb = new TestSandbox();
        var (engine, db, _, intent, media, plan) = await CreateEngineAsync(sb, maxConcurrent: 2);
        await using (engine)
        {
            var run1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sawPreservedPart = false;
            var removeTargetStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int stageRun = 0;

            engine.DownloadRunnerOverride = async (_, args, payloadDir, onLine, _, ct) =>
            {
                if (args[^1].Contains("WhWc3b3KhnY", StringComparison.Ordinal))
                {
                    int pass = Interlocked.Increment(ref stageRun);
                    string partsDir = Path.GetFullPath(Path.Combine(payloadDir, "..", ".parts"));
                    string partFile = Path.Combine(partsDir, "partial.webm.part");
                    if (pass == 1)
                    {
                        await File.WriteAllBytesAsync(partFile, new byte[4096], CancellationToken.None);
                        onLine?.Invoke("[FluentYTDL]downloading;500000000;1000000000;NA;5000000;100;avc1.640028;none;137;partial.mp4.part");
                        run1Started.TrySetResult();
                        await Task.Delay(Timeout.Infinite, ct);
                        return new ProcessRunResult(-1, Cancelled: true, []);
                    }

                    sawPreservedPart = File.Exists(partFile);
                    string doneFile = Path.Combine(payloadDir, "resumed.mp4");
                    await File.WriteAllBytesAsync(doneFile, new byte[12_000], ct);
                    return new ProcessRunResult(0, Cancelled: false, [doneFile]);
                }

                removeTargetStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return new ProcessRunResult(-1, Cancelled: true, []);
            };

            TaskRecord r1 = await engine.EnqueueAsync(
                UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY"),
                intent,
                media,
                plan);
            await run1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // No OS ProcessController was registered -> hits fallback pause preserving .parts.
            (bool pausedOk, TaskRecord? pausedRec) = await engine.PauseTaskAsync(r1.Id);
            Assert.True(pausedOk);
            Assert.Equal(TaskStatusKind.Paused, pausedRec!.Status);

            string expectedPartPath = Path.Combine(intent.OutputDirectory, ".fluent_temp", $"task_{r1.Id}", "sandbox", ".parts", "partial.webm.part");
            Assert.True(File.Exists(expectedPartPath));

            // Resume keeps exact TaskId, sees preserved .parts, and completes.
            (bool resumedOk, TaskRecord? resumedRec, _) = await engine.ResumeTaskAsync(r1.Id);
            Assert.True(resumedOk);
            Assert.Equal(r1.Id, resumedRec!.Id);
            await WaitUntilAsync(async () => (await db.GetTaskAsync(r1.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(5));
            Assert.True(sawPreservedPart);

            // Second task: start, AbortForRemovalAsync + RemoveTaskAsync -> must NOT resurrect as Cancelled in SQLite!
            TaskRecord r2 = await engine.EnqueueAsync(
                UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=dQw4w9WgXcQ"),
                intent,
                media,
                plan);
            await removeTargetStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await engine.AbortForRemovalAsync(r2.Id, intent.OutputDirectory);
            await db.RemoveTaskAsync(r2.Id, deleteRecordedArtifacts: false);
            await Task.Delay(150);

            Assert.Null(await db.GetTaskAsync(r2.Id));
            Assert.False(Directory.Exists(Path.Combine(intent.OutputDirectory, ".fluent_temp", $"task_{r2.Id}")));
        }
    }

    /// <summary>A paused task is a frozen program that still has the tools open, so a new version would wait for it forever.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ToolWaitingToBeReplaced_StopsPausedTask_LetsNewOnesRun_AndResumeKeepsParts(bool pausedFirst)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var activity = new ComponentActivityCoordinator();
        var (engine, db, _, intent, media, plan) = await CreateEngineAsync(sb, maxConcurrent: 1, activity);
        await using (engine)
        {
            var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int firstRuns = 0;
            bool partWasKept = false;
            engine.DownloadRunnerOverride = async (_, args, payloadDir, onLine, onCtrl, ct) =>
            {
                string part = Path.GetFullPath(Path.Combine(payloadDir, "..", ".parts", "vid.mp4.part"));
                if (args[^1].Contains("WhWc3b3KhnY", StringComparison.Ordinal))
                {
                    if (Interlocked.Increment(ref firstRuns) == 1)
                    {
                        await File.WriteAllBytesAsync(part, new byte[5_000], ct);
                        return await ManagedProcessRunner.RunStreamingAsync(
                            Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                            ["/c", "echo started & ping -n 60 127.0.0.1 > nul"],
                            payloadDir,
                            sb.Paths,
                            onLineReceived: _ => running.TrySetResult(),
                            ct: ct,
                            onControllerCreated: onCtrl);
                    }

                    partWasKept = File.Exists(part);
                }

                string outFile = Path.Combine(payloadDir, "vid.mp4");
                await File.WriteAllBytesAsync(outFile, new byte[12_000], ct);
                return new ProcessRunResult(0, Cancelled: false, [outFile]);
            };

            TaskRecord paused = await engine.EnqueueAsync(UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY"), intent, media, plan);
            await running.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Task idle;
            IDisposable activation;
            if (pausedFirst)
            {
                Assert.True((await engine.PauseTaskAsync(paused.Id)).Accepted);
                activation = activity.BeginExclusiveActivation(out idle);
            }
            else
            {
                activation = activity.BeginExclusiveActivation(out idle);
                Assert.False(idle.IsCompleted);
                Assert.True((await engine.PauseTaskAsync(paused.Id)).Accepted);
            }

            await idle.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(TaskStatusKind.Paused, (await db.GetTaskAsync(paused.Id))!.Status);

            TaskRecord added = await engine.EnqueueAsync(UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), intent, media, plan);
            activation.Dispose();
            await WaitUntilAsync(async () => (await db.GetTaskAsync(added.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(5));

            (bool resumed, _, string? error) = await engine.ResumeTaskAsync(paused.Id);
            Assert.True(resumed, error);
            await WaitUntilAsync(async () => (await db.GetTaskAsync(paused.Id))?.Status == TaskStatusKind.Completed, TimeSpan.FromSeconds(5));
            Assert.True(partWasKept);
        }
    }

    [Fact]
    public async Task DownloadEngine_SetMaxConcurrency_WakesWaitingQueuedTasksDynamically()
    {
        using var sb = new TestSandbox();
        var (engine, _, _, intent, media, plan) = await CreateEngineAsync(sb, maxConcurrent: 1);
        await using (engine)
        {
            var startedTasks = new ConcurrentQueue<string>();
            var tcs1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tcs2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            engine.DownloadRunnerOverride = async (_, args, payloadDir, _, _, ct) =>
            {
                string url = args[^1];
                startedTasks.Enqueue(url);
                if (url.Contains("WhWc3b3KhnY", StringComparison.Ordinal))
                {
                    await tcs1.Task.WaitAsync(ct);
                }
                else
                {
                    await tcs2.Task.WaitAsync(ct);
                }

                string outFile = Path.Combine(payloadDir, "done.mp4");
                await File.WriteAllBytesAsync(outFile, new byte[12_000], ct);
                return new ProcessRunResult(0, Cancelled: false, [outFile]);
            };

            await engine.EnqueueAsync(UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY"), intent, media, plan);
            await WaitUntilAsync(() => startedTasks.Count == 1, TimeSpan.FromSeconds(5));

            await engine.EnqueueAsync(UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), intent, media, plan);
            await Task.Delay(120);
            Assert.Single(startedTasks);

            // Raising concurrency dynamically from 1 -> 2 must immediately admit the 2nd task while task 1 is still active.
            engine.SetMaxConcurrency(2);
            await WaitUntilAsync(() => startedTasks.Count == 2, TimeSpan.FromSeconds(5));

            tcs1.TrySetResult();
            tcs2.TrySetResult();
            await WaitUntilAsync(() => engine.ActiveCount == 0, TimeSpan.FromSeconds(5));
        }
    }

    private static async Task<(
        DownloadEngine Engine,
        SqliteDatabase Db,
        SettingsService Settings,
        EffectiveIntent Intent,
        CanonicalMedia Media,
        ExecutionPlan Plan)> CreateEngineAsync(TestSandbox sb, int maxConcurrent, ComponentActivityCoordinator? activity = null)
    {
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with
        {
            PotEnabled = false,
            MaxConcurrentDownloads = maxConcurrent,
        });
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var auth = new AuthService(sb.Paths, settings, db, pot);
        var gatekeeper = new NetworkGatekeeper(settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault(sb.Paths));
        string fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "yt_ultrawide_hdr_multiaudio.json");
        string fixtureJson = File.ReadAllText(fixturePath);
        string compactFixtureJson = fixtureJson.Replace("\r", "").Replace("\n", " ");

        var extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = (_, _, _, _, onLine, _) =>
            {
                onLine?.Invoke(compactFixtureJson);
                return Task.FromResult(new ProcessRunResult(0, Cancelled: false, [compactFixtureJson]));
            },
        };
        var inspector = new MediaInspector(sb.Paths, toolchain);
        var postProcessor = new PostProcessor(sb.Paths, toolchain, inspector, settings: settings);
        var engine = new DownloadEngine(sb.Paths, settings, db, auth, toolchain, pot, extractor, postProcessor, diag, obs, gatekeeper, activity);

        // Stub yt-dlp binary check for BuildDownloadArguments.
        Directory.CreateDirectory(Path.GetDirectoryName(toolchain.Cores.GetPath(YtDlpChannelKind.Stable))!);
        await File.WriteAllBytesAsync(toolchain.Cores.GetPath(YtDlpChannelKind.Stable), "MZ"u8.ToArray());

        using JsonDocument doc = JsonDocument.Parse(fixtureJson);
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(
            doc.RootElement,
            "anon",
            resolvedAsGuest: true);
        EffectiveIntent intent = IntentCascade.Collapse(settings.GetSnapshot().DefaultPreset) with
        {
            DeliveryMode = DeliveryMode.VideoOnly,
            Video = new VideoSelectionExplicit("137"),
            Audio = new AudioSelectionDisabled(),
            Cover = new CoverSelectionDisabled(),
            Subtitles = new SubtitleSelectionDisabled(),
            EmbedMetadata = false,
            EmbedChapters = false,
            LoudnessNormalize = false,
        };
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(false, true, false, false, PotReady: false));
        Assert.False(plan.RequiresFactsBeforeExecution);
        Assert.True(plan.IsExecutable, plan.BlockedReasonCode);

        return (engine, db, settings, intent, media, plan);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(predicate(), $"Timed out after {timeout.TotalSeconds:0.#}s waiting for condition.");
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> predicate, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await predicate())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(await predicate(), $"Timed out after {timeout.TotalSeconds:0.#}s waiting for async condition.");
    }
}
