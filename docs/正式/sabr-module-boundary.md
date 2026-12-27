# YouTube SABR Module Boundary & Removal Guide

Because upstream `yt-dlp` SABR support is still under review, all experimental SABR workarounds in `FluentYTDL` are isolated behind dedicated backend and frontend adapter boundaries so they can be disabled, adapted to upstream changes, or removed cleanly without affecting permanent features.

> **注意（2026-12-27）**：`YouTubeSabrPolicy.Enabled` 同时控制“使用自建 SABR 版 yt-dlp”和“识别 SABR 格式”。官方版支持 SABR 后，直接按本文关闭会让软件不认识官方版的 SABR 格式。届时要先把两件事拆成两个开关。

## 1. Permanent Capabilities vs Experimental SABR Module

| Capability | Classification | Owners / Entry Points |
| :--- | :--- | :--- |
| Cookie-less guest mode, identity lock, `ResolvedAsGuest`, `ForceGuestMode` | **Permanent** | `AuthService`, `CanonicalMediaMapper`, `ExtractionCoordinator`, `DownloadEngine`, `AppHostController` |
| PO Token readiness (`PotReady`), `HasMissingPotStreams`, `MissingPotVideoTier`, `enable_pot` | **Permanent** | `PotSupervisor`, `CanonicalMediaMapper`, `MissingPotStreams`, `QualityRestriction` |
| Stream DRM (`has_drm === true` drop, `"maybe"` retain) & `DAMAGED`/`BROKEN` token checks | **Permanent** | `CanonicalMediaMapper` |
| Effective proxy detection & guest bot-wall notes (`guest_proxy_bot_wall`, `exit_guest_mode`) | **Permanent** | `EffectiveProxyDetector`, `DiagnosticsEngine`, `ContractCodeCatalog` |
| Fork repository `SakuraForgot/yt-dlp-sabr-fix` (`YtDlpChannelKind.Sabr`) | **Experimental SABR** | `Core/Sabr/YouTubeSabrPolicy.cs`, `Core/Sabr/SabrReleaseFinder.cs` → `ToolReleaseChecker` |
| `1: ` multi-stream stdout prefix stripping (`StripOutputLinePrefix`) | **Experimental SABR** | `Core/Sabr/YouTubeSabrPolicy.cs` → `ExtractionCoordinator`, `DownloadCommandBuilder` |
| `player_client=default,web_safari` fallback & `SabrOnly` persistence | **Experimental SABR** | `Core/Sabr/YouTubeSabrPolicy.cs`, `Core/Sabr/SabrSessionTracker.cs` → `AuthService`, `ExtractionCoordinator`, `YouTubeExtractorArgs`, `TaskPlanPreparer`, `YtDlpDownloadRun` |
| `<= 360p` `"forcing SABR streaming"` / `"SABR-only streaming experiment"` retry + quality-gain gate | **Experimental SABR** | `YouTubeSabrModule.ShouldAttemptFallbackRetry` / `DidRetryImproveQuality` → `ExtractionCoordinator` |
| Clip non-`sabr` protocol sort bonus (`PreferNonSabrProtocolOnClips`) | **Experimental SABR** | `YouTubeSabrModule.GetClipProtocolSortBonus` → `PlanResolver` |
| SABR quality-restriction signal & `sabr_formats_skipped` symptom promotion | **Experimental SABR** | `YouTubeSabrModule.WasForcedToSabr` / `TryPromoteSabrSymptom` → `QualityRestriction`, `DiagnosticsEngine` |
| Channel selector option `'sabr'` & DevTools SABR simulation toggle | **Experimental SABR** | `Frontend/src/domain/sabrAdapter.ts` → `SettingsYtDlpCores.tsx`, `SettingsDevSection.tsx` |

## 2. How to Disable or Adapt Without Removing Files

### Backend (`YouTubeSabrPolicy`)

- Pass `YouTubeSabrPolicy.Disabled` to `AuthService`, `ToolchainManager`, `DiagnosticsEngine`, `ExtractionCoordinator`, `DownloadCommandBuilder.BuildDownloadArguments`, and `PlanResolver.ResolvePlan` (or flip the default flags inside `src/FluentYTDL.Core/Sabr/YouTubeSabrPolicy.cs`).
- When disabled:
  - `YouTubeSabrModule.ResolveYtDlpRepository(YtDlpChannelKind.Sabr)` falls back to official `yt-dlp/yt-dlp`.
  - `AuthService.Sabr` / `SabrSessionTracker` always resolves `EffectiveSabrOnly = false`, even if an existing profile row has `sabr_only = 1` or `SetGuestSessionSabrOnly(true)` is called.
  - `ExtractionCoordinator` stops stripping `1: ` prefixes, stops retrying on `"forcing SABR streaming"`, and `YouTubeExtractorArgs` omits `player_client=default,web_safari`.
  - `DownloadCommandBuilder` omits `web_safari` client args and stops stripping `1: ` progress prefixes.
  - `PlanResolver` drops `sabr` protocol tie-breaking and `QualityRestriction` ignores SABR warnings, while formats that lack a token still count as a restriction.
  - `DiagnosticsEngine` skips promoting `format_unavailable` / `no_formats_found` to `sabr_formats_skipped`.

### Frontend (`sabrAdapter.ts`)

- Set `SABR_WORKAROUND_ENABLED = false` in `src/FluentYTDL.Frontend/src/domain/sabrAdapter.ts`.
- `'sabr'` is removed from the core dropdowns and the core list (`YTDLP_CORES`), and the DevTools SABR account simulation toggle is hidden (`SHOW_DEV_SABR_SIMULATION`). A route already set to `'sabr'` keeps it until the user picks another core.

## 3. Full Removal & Backward-Compatibility Checklist

When replacing or deleting the experimental SABR chain permanently:

1. **Backend Core**: Delete `src/FluentYTDL.Core/Sabr/` and remove its call sites in `ToolchainManager`, `ToolReleaseChecker`, `AuthService`, `ExtractionCoordinator`, `DownloadCommandBuilder`, `YouTubeExtractorArgs`, `TaskPlanPreparer`, `YtDlpDownloadRun`, `PlanResolver`, `QualityRestriction`, and `DiagnosticsEngine` (plus `SabrModuleIsolationTests.cs` / `ContractCodeCatalogTests.cs` Sabr source path).
2. **Error Rules**: Update or remove the `sabr_formats_skipped` pattern in `error_rules.json` (and keep or deprecate catalog codes per IPC compatibility).
3. **Frontend Adapter**: Delete `src/FluentYTDL.Frontend/src/domain/sabrAdapter.ts`, replace `resolveEffectiveYtDlpChannel` with `s.ytDlpChannel` (migrating `'sabr'` on load if needed), and remove the DevTools SABR switch if the backend RPC `auth.set_sabr` is retired.
4. **Compatibility Preservation**: Keep `YtDlpChannelKind.Sabr` in `AppSettingsContracts.cs`, the SQLite `sabr_only` column in `SqliteDatabase.cs`, and enum translations (`enum.YtDlpChannelKind.sabr` / `settings.components.channelDesc.sabr`) in `zh-CN.ts` / `en-US.ts` until a dedicated settings + DB migration removes old user configs, because `lint-frontend.mjs` checks coverage for every generated enum member.
