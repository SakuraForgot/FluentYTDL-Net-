using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routes;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Download;

internal enum YtDlpDownloadOutcome
{
    Completed,

    /// <summary>The failure is already diagnosed and stored on the task.</summary>
    Failed,

    /// <summary>Failed, but another route may work. Nothing is stored on the task; it starts over.</summary>
    SwitchRoute,

    /// <summary>Stopped by the user or by shutdown. The caller stores the state.</summary>
    Cancelled,
}

/// <param name="Auth">The identity of the last run.</param>
/// <param name="PartsSkipped">yt-dlp left out parts of the video it could not get.</param>
internal sealed record YtDlpDownloadResult(
    YtDlpDownloadOutcome Outcome,
    IReadOnlyList<StagedArtifactCandidate> Candidates,
    ResolvedExecutionAuth Auth,
    bool PartsSkipped = false);

internal delegate Task<ProcessRunResult> YtDlpRunner(
    string executablePath,
    IReadOnlyList<string> args,
    string workingDir,
    Action<string>? onLine,
    Action<ManagedProcessController>? onControllerCreated,
    CancellationToken ct);

/// <summary>
/// Runs yt-dlp for one task until it finishes: borrows the cookies, builds the arguments, renews a dead account
/// session once, and diagnoses a failure.
/// </summary>
internal sealed class YtDlpDownloadRun(
    AppPaths paths,
    AuthService auth,
    ToolchainManager toolchain,
    PotSupervisor pot,
    DiagnosticsEngine diagnostics,
    ObservabilityService observability,
    NetworkGatekeeper gatekeeper,
    TaskStateWriter state)
{
    /// <param name="sessions">Renews dead account sessions. Without it, a dead session is only reported.</param>
    /// <param name="runnerOverride">Replaces the real process in tests.</param>
    public async Task<YtDlpDownloadResult> RunAsync(
        QueuedDownloadWork work,
        ActiveTaskExecution exec,
        RouteAttempts attempts,
        ExecutionPlan plan,
        AppSettings settings,
        StagingTransaction staging,
        StreamDownloadTracker tracker,
        AccountSessionManager? sessions,
        YtDlpRunner? runnerOverride,
        string runId,
        CancellationToken ct)
    {
        AccountPlatformKind platform = TaskPlanPreparer.AccountPlatform(work.Target);

        // Runs twice at most: again after yt-dlp found the account session dead and it was renewed.
        bool sessionRenewed = false;
        while (true)
        {
            bool potReady = work.Target.Platform == PlatformKind.Youtube && settings.PotEnabled
                && await pot.EnsureStartedAsync(ct: ct).ConfigureAwait(false);
            ResolvedExecutionAuth authState = await auth.ResolveExecutionAuthAsync(platform, work.Intent.ForceGuestMode, ct, work.Intent.AccountProfileId).ConfigureAwait(false);
            (CookieRunfileLease? cookieLease, _) = await auth.LeaseWritableCookieRunfileAsync(
                platform,
                ct,
                forceGuest: authState.IsEffectiveGuest,
                boundProfileId: work.Intent.AccountProfileId).ConfigureAwait(false);
            using CookieRunfileLease? leaseGuard = cookieLease;
            YtDlpCoreChoice coreChoice = DownloadRoutePolicy.ChooseCore(work.Intent, settings, authState.IsEffectiveGuest);
            DiagnosticRuntimeContext diagCtx = new(
                IsEffectiveGuest: authState.IsEffectiveGuest,
                IsTemporaryGuestMode: authState.IsTemporaryGuestMode,
                HasSavedAccount: authState.SavedProfile is not null,
                HasEffectiveProxy: EffectiveProxyDetector.HasEffectiveProxy(settings));
            string ytDlpPath = toolchain.Cores.GetPath(runnerOverride is not null
                ? coreChoice.Core
                : await RouteCore.EnsureAsync(toolchain.Cores, coreChoice, diagnostics, "download", diagCtx, ct).ConfigureAwait(false));

            IReadOnlyList<string> args = DownloadCommandBuilder.BuildDownloadArguments(
                work.Target,
                plan,
                settings,
                paths,
                toolchain,
                staging,
                pot.BaseUrl,
                potReady,
                authState.EffectiveSabrOnly,
                cookieLease?.FilePath,
                pot.RunningVersion,
                auth.Sabr.Policy,
                filenameTemplateOverride: work.Intent.FilenameTemplate);

            observability.Log(
                TraceLogLevel.Info,
                "download.start",
                CustomArgsSanitizer.FormatRedactedCommandPreview("yt-dlp.exe", args),
                taskId: work.InitialRecord.Id,
                runId: runId);

            double? expectedClipSec = plan.Clip is { Enabled: true, StartSeconds: not null, EndSeconds: not null }
                ? Math.Max(0.1, plan.Clip.EndSeconds.Value - plan.Clip.StartSeconds.Value)
                : null;

            var progress = new DownloadProgressReporter(exec, tracker, state, expectedClipSec, ct);

            void HandleControllerCreated(ManagedProcessController ctrl)
            {
                lock (exec.StateLock)
                {
                    exec.ProcessController = ctrl;
                    exec.Process = ctrl.Process;
                }
            }

            ProcessRunResult res = runnerOverride is not null
                ? await runnerOverride(
                    ytDlpPath,
                    args,
                    staging.PayloadDir,
                    progress.HandleLine,
                    HandleControllerCreated,
                    ct).ConfigureAwait(false)
                : await ManagedProcessRunner.RunStreamingAsync(
                    ytDlpPath,
                    args,
                    staging.PayloadDir,
                    paths,
                    onLineReceived: progress.HandleLine,
                    onProcessStarted: proc =>
                    {
                        lock (exec.StateLock)
                        {
                            exec.Process = proc;
                        }
                    },
                    ct: ct,
                    onControllerCreated: HandleControllerCreated).ConfigureAwait(false);

            lock (exec.StateLock)
            {
                exec.ProcessController = null;
                exec.Process = null;
            }

            if (res.Cancelled)
            {
                return new YtDlpDownloadResult(YtDlpDownloadOutcome.Cancelled, [], authState);
            }

            List<StagedArtifactCandidate> candidates = staging.DiscoverPayloadArtifacts(progress.ReportedPrimaryPath).ToList();
            if (res.ExitCode != 0)
            {
                bool avLockedPass = StagingTransaction.PassesPartialCompletionHeuristic(
                    candidates,
                    exec.CurrentRecord.TotalBytes,
                    exemptSizeRatio: plan.DeliveryMode == DeliveryMode.AudioOnly || plan.Clip.Enabled);
                if (!avLockedPass)
                {
                    bool sessionDead = AccountSessionManager.IsSessionDead(cookieLease, res.OutputLines);
                    if (sessionDead && !sessionRenewed && sessions is not null)
                    {
                        // Gives the account back first: the renewal needs it.
                        cookieLease!.Dispose();
                        if (await sessions.RecoverAsync(cookieLease, ct).ConfigureAwait(false))
                        {
                            sessionRenewed = true;
                            observability.Log(
                                TraceLogLevel.Info,
                                "download.auth",
                                $"Task {work.InitialRecord.Id}: account session renewed; running once more.",
                                taskId: work.InitialRecord.Id,
                                runId: runId);
                            continue;
                        }
                    }

                    string rawLog = string.Join('\n', res.OutputLines);
                    DiagnosisResult diag = diagnostics.Diagnose(res.ExitCode, rawLog, phase: "download", runtimeContext: diagCtx);
                    if (sessionDead)
                    {
                        diag = diagnostics.DiagnoseDeadSession(diag, diagCtx);
                    }

                    if (diag.Code == "rate_limited_429")
                    {
                        gatekeeper.TripRateLimitPause();
                    }

                    if (attempts.MoveOn(diag))
                    {
                        return new YtDlpDownloadResult(YtDlpDownloadOutcome.SwitchRoute, [], authState);
                    }

                    diag = attempts.Explain();
                    string logPath = observability.PersistFailureTaskLog(work.InitialRecord.Id, runId, rawLog);
                    TaskStatusKind failStatus = diag.Severity == DiagnosticSeverityKind.Recoverable
                        ? TaskStatusKind.AttentionNeeded
                        : TaskStatusKind.Failed;
                    observability.Log(
                        failStatus == TaskStatusKind.AttentionNeeded ? TraceLogLevel.Warning : TraceLogLevel.Error,
                        "download.failed",
                        $"[exit={res.ExitCode}][{diag.Code}] {ObservabilityService.ExtractCompactErrorSummary(rawLog)}",
                        taskId: work.InitialRecord.Id,
                        runId: runId);
                    lock (exec.StateLock)
                    {
                        exec.CurrentRecord = exec.CurrentRecord with
                        {
                            DiagnosisJson = JsonSerializer.Serialize(diag, AppJsonContext.Default.DiagnosisResult),
                            FailureLogPath = logPath,
                        };
                    }

                    await state.PersistAsync(exec, failStatus, diag.Code).ConfigureAwait(false);
                    return new YtDlpDownloadResult(YtDlpDownloadOutcome.Failed, candidates, authState);
                }
            }

            return new YtDlpDownloadResult(YtDlpDownloadOutcome.Completed, candidates, authState, DownloadedFileCheck.SkippedParts(res.OutputLines));
        }
    }
}
