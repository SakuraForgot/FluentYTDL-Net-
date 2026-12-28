using System.Globalization;
using System.Text.Json;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Runtime;
using Microsoft.Data.Sqlite;

namespace FluentYTDL.Core.Storage;

/// <summary>
/// Thread-safe WAL-backed SQLite store under <c>&lt;AppRoot&gt;\data\db\fluentytdl.db</c>.
/// Creates short-lived pooled connections per operation while serializing writes via <see cref="SemaphoreSlim"/>.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly AppPaths _paths;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SqliteDatabase(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureCreated();
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _paths.DatabaseFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 15,
        };
        _connectionString = builder.ToString();
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand pragma = conn.CreateCommand();
            pragma.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                PRAGMA temp_store=MEMORY;
                """;
            await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            await using SqliteCommand schema = conn.CreateCommand();
            schema.CommandText = """
                CREATE TABLE IF NOT EXISTS schema_migrations (
                    version INTEGER PRIMARY KEY,
                    applied_at_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS tasks (
                    id TEXT PRIMARY KEY,
                    url TEXT NOT NULL,
                    normalized_url TEXT NOT NULL,
                    platform TEXT NOT NULL,
                    video_id TEXT NULL,
                    title TEXT NOT NULL,
                    channel_name TEXT NULL,
                    duration_seconds REAL NULL,
                    status TEXT NOT NULL,
                    status_detail_code TEXT NULL,
                    progress_ratio REAL NOT NULL DEFAULT 0.0,
                    speed_bytes_per_sec REAL NULL,
                    eta_seconds INTEGER NULL,
                    downloaded_bytes INTEGER NULL,
                    total_bytes INTEGER NULL,
                    effective_intent_json TEXT NOT NULL,
                    execution_plan_json TEXT NULL,
                    diagnosis_json TEXT NULL,
                    failure_log_path TEXT NULL,
                    created_at_ms INTEGER NOT NULL,
                    updated_at_ms INTEGER NOT NULL,
                    completed_at_ms INTEGER NULL,
                    thumbnail_url TEXT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_tasks_updated_id ON tasks (updated_at_ms DESC, id DESC);
                CREATE INDEX IF NOT EXISTS idx_tasks_status ON tasks (status);
                CREATE INDEX IF NOT EXISTS idx_tasks_video ON tasks (COALESCE(video_id, normalized_url));

                CREATE TABLE IF NOT EXISTS task_artifacts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    task_id TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    full_path TEXT NOT NULL,
                    size_bytes INTEGER NOT NULL DEFAULT 0,
                    volume_serial INTEGER NULL,
                    file_index_high INTEGER NULL,
                    file_index_low INTEGER NULL,
                    recorded_at_utc TEXT NOT NULL,
                    FOREIGN KEY (task_id) REFERENCES tasks(id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS idx_task_artifacts_task ON task_artifacts (task_id);

                CREATE TABLE IF NOT EXISTS notifications (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    severity TEXT NOT NULL,
                    message_code TEXT NOT NULL,
                    parameters_json TEXT NOT NULL,
                    is_read INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_notifications_unread ON notifications (is_read, id DESC);

                CREATE TABLE IF NOT EXISTS account_profiles (
                    profile_id TEXT PRIMARY KEY,
                    platform TEXT NOT NULL,
                    label TEXT NOT NULL,
                    dpapi_file_name TEXT NOT NULL,
                    sabr_only INTEGER NOT NULL DEFAULT 0,
                    is_active INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL,
                    updated_at_utc TEXT NOT NULL
                );
                """;
            await schema.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            await using SqliteCommand mig = conn.CreateCommand();
            mig.CommandText = "INSERT OR IGNORE INTO schema_migrations (version, applied_at_utc) VALUES (1, $ts);";
            mig.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await mig.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            await EnsureColumnExistsAsync(conn, "tasks", "thumbnail_url", "TEXT NULL", ct).ConfigureAwait(false);

            await using SqliteCommand mig2 = conn.CreateCommand();
            mig2.CommandText = "INSERT OR IGNORE INTO schema_migrations (version, applied_at_utc) VALUES (2, $ts);";
            mig2.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await mig2.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            foreach ((string column, string definition) in AccountColumnsV3)
            {
                await EnsureColumnExistsAsync(conn, "account_profiles", column, definition, ct).ConfigureAwait(false);
            }

            await using SqliteCommand mig3 = conn.CreateCommand();
            mig3.CommandText = "INSERT OR IGNORE INTO schema_migrations (version, applied_at_utc) VALUES (3, $ts);";
            mig3.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            await mig3.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static readonly (string Column, string Definition)[] AccountColumnsV3 =
    [
        ("display_name", "TEXT NULL"),
        ("handle", "TEXT NULL"),
        ("avatar_data_uri", "TEXT NULL"),
        ("external_id_hash", "TEXT NULL"),
        ("source", "TEXT NOT NULL DEFAULT 'imported'"),
        ("browser_profile_name", "TEXT NULL"),
        ("login_generation", "INTEGER NOT NULL DEFAULT 1"),
        ("session_state", "TEXT NOT NULL DEFAULT 'ready'"),
        ("last_renewed_at_utc", "TEXT NULL"),
    ];

    private const string UpsertTaskSql = """
        INSERT INTO tasks (
            id, url, normalized_url, platform, video_id, title, channel_name, duration_seconds,
            status, status_detail_code, progress_ratio, speed_bytes_per_sec, eta_seconds,
            downloaded_bytes, total_bytes, effective_intent_json, execution_plan_json,
            diagnosis_json, failure_log_path, created_at_ms, updated_at_ms, completed_at_ms,
            thumbnail_url
        ) VALUES (
            $id, $url, $norm, $plat, $vid, $title, $chan, $dur,
            $status, $detail, $prog, $spd, $eta,
            $dl, $tot, $intent, $plan, $diag, $log, $created, $updated, $completed,
            $thumb
        )
        ON CONFLICT(id) DO UPDATE SET
            url = excluded.url,
            normalized_url = excluded.normalized_url,
            platform = excluded.platform,
            video_id = excluded.video_id,
            title = excluded.title,
            channel_name = excluded.channel_name,
            duration_seconds = excluded.duration_seconds,
            status = excluded.status,
            status_detail_code = excluded.status_detail_code,
            progress_ratio = excluded.progress_ratio,
            speed_bytes_per_sec = excluded.speed_bytes_per_sec,
            eta_seconds = excluded.eta_seconds,
            downloaded_bytes = excluded.downloaded_bytes,
            total_bytes = excluded.total_bytes,
            effective_intent_json = excluded.effective_intent_json,
            execution_plan_json = excluded.execution_plan_json,
            diagnosis_json = excluded.diagnosis_json,
            failure_log_path = excluded.failure_log_path,
            updated_at_ms = excluded.updated_at_ms,
            completed_at_ms = excluded.completed_at_ms,
            thumbnail_url = COALESCE(excluded.thumbnail_url, tasks.thumbnail_url);
        """;

    public async Task UpsertTaskAsync(TaskRecord task, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = UpsertTaskSql;
            BindTaskParams(cmd, task);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            if (task.Artifacts.Count > 0)
            {
                await ReplaceArtifactsInternalAsync(conn, tx, task.Id, task.Artifacts, ct).ConfigureAwait(false);
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task UpsertTasksBatchAsync(IReadOnlyList<TaskRecord> tasks, CancellationToken ct = default)
    {
        if (tasks.Count == 0)
        {
            return;
        }

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = UpsertTaskSql;

            foreach (TaskRecord task in tasks)
            {
                cmd.Parameters.Clear();
                BindTaskParams(cmd, task);
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

                if (task.Artifacts.Count > 0)
                {
                    await ReplaceArtifactsInternalAsync(conn, tx, task.Id, task.Artifacts, ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task ReplaceTaskArtifactsAsync(string taskId, IReadOnlyList<ArtifactManifestEntry> artifacts, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await ReplaceArtifactsInternalAsync(conn, tx, taskId, artifacts, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<TaskRecord?> GetTaskAsync(string taskId, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM tasks WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", taskId);

        TaskRecord? task = null;
        await using (SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                task = ReadTaskRow(reader, []);
            }
        }

        if (task is null)
        {
            return null;
        }

        Dictionary<string, List<ArtifactManifestEntry>> artMap = await LoadArtifactsForTasksAsync(conn, [task.Id], ct).ConfigureAwait(false);
        return task with { Artifacts = artMap.TryGetValue(task.Id, out List<ArtifactManifestEntry>? list) ? list : [] };
    }

    public async Task<TaskPageResult> QueryTasksPageAsync(
        int limit = 50,
        long? cursorUpdatedAtMs = null,
        string? cursorId = null,
        TaskStatusKind? statusFilter = null,
        string? searchQuery = null,
        CancellationToken ct = default)
    {
        int clampedLimit = Math.Clamp(limit, 1, 2000);
        await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();

        List<string> clauses = [];
        if (cursorUpdatedAtMs.HasValue && !string.IsNullOrEmpty(cursorId))
        {
            clauses.Add("(updated_at_ms < $cUpd OR (updated_at_ms = $cUpd AND id < $cId))");
            cmd.Parameters.AddWithValue("$cUpd", cursorUpdatedAtMs.Value);
            cmd.Parameters.AddWithValue("$cId", cursorId);
        }

        if (statusFilter.HasValue)
        {
            clauses.Add("status = $st");
            cmd.Parameters.AddWithValue("$st", ToWireStatus(statusFilter.Value));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            clauses.Add("(title LIKE $q OR url LIKE $q OR video_id LIKE $q)");
            cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
        }

        string whereSql = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : string.Empty;
        cmd.CommandText = $"SELECT * FROM tasks {whereSql} ORDER BY updated_at_ms DESC, id DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", clampedLimit + 1);

        List<TaskRecord> rows = [];
        await using (SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(ReadTaskRow(reader, []));
            }
        }

        bool hasMore = rows.Count > clampedLimit;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        Dictionary<string, List<ArtifactManifestEntry>> artMap =
            await LoadArtifactsForTasksAsync(conn, rows.Select(r => r.Id).ToArray(), ct).ConfigureAwait(false);

        List<TaskRecord> hydrated = rows
            .Select(r => r with { Artifacts = artMap.TryGetValue(r.Id, out List<ArtifactManifestEntry>? list) ? list : [] })
            .ToList();

        TaskRecord? last = hydrated.LastOrDefault();
        return new TaskPageResult(
            hydrated,
            hasMore,
            hasMore && last is not null ? last.UpdatedAtMs : null,
            hasMore && last is not null ? last.Id : null);
    }

    /// <summary>
    /// On clean startup after crash or forceful termination, transitions previously active rows into
    /// <see cref="TaskStatusKind.Interrupted"/> with stage-specific recovery detail codes.
    /// </summary>
    public async Task<int> RecoverInterruptedTasksAsync(CancellationToken ct = default)
    {
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE tasks
                SET status_detail_code = CASE status
                        WHEN 'extracting' THEN 'interrupted_during_extract'
                        WHEN 'downloading' THEN 'interrupted_during_download'
                        WHEN 'postprocessing' THEN 'interrupted_during_postprocess'
                        ELSE status_detail_code
                    END,
                    status = 'interrupted',
                    speed_bytes_per_sec = NULL,
                    eta_seconds = NULL,
                    updated_at_ms = $now
                WHERE status IN ('queued', 'extracting', 'downloading', 'postprocessing');
                """;
            cmd.Parameters.AddWithValue("$now", nowMs);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<int> PurgeExpiredFailedTasksAsync(int retentionDays, CancellationToken ct = default)
    {
        if (retentionDays <= 0)
        {
            return 0;
        }

        long cutoffMs = DateTimeOffset.UtcNow.AddDays(-retentionDays).ToUnixTimeMilliseconds();
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM tasks
                WHERE status IN ('failed', 'cancelled') AND updated_at_ms < $cutoff;
                """;
            cmd.Parameters.AddWithValue("$cutoff", cutoffMs);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Removes a task row and optionally deletes ONLY the exact files recorded in its <c>ArtifactManifest</c>.
    /// </summary>
    public async Task<(bool Removed, int DeletedFiles, int MissingOrFailedFiles)> RemoveTaskAsync(
        string taskId,
        bool deleteRecordedArtifacts,
        CancellationToken ct = default)
    {
        List<ArtifactManifestEntry> artifacts = [];
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            if (deleteRecordedArtifacts)
            {
                Dictionary<string, List<ArtifactManifestEntry>> map =
                    await LoadArtifactsForTasksAsync(conn, [taskId], ct).ConfigureAwait(false);
                if (map.TryGetValue(taskId, out List<ArtifactManifestEntry>? list))
                {
                    artifacts = list;
                }
            }

            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM tasks WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", taskId);
            int affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (affected == 0)
            {
                return (false, 0, 0);
            }
        }
        finally
        {
            _writeLock.Release();
        }

        int deleted = 0;
        int failed = 0;
        if (deleteRecordedArtifacts)
        {
            foreach (ArtifactManifestEntry entry in artifacts)
            {
                if (string.IsNullOrWhiteSpace(entry.FullPath) || !File.Exists(entry.FullPath))
                {
                    continue;
                }

                try
                {
                    File.Delete(entry.FullPath);
                    deleted++;
                }
                catch
                {
                    failed++;
                }
            }
        }

        return (true, deleted, failed);
    }

    public async Task<long> AddNotificationAsync(
        string severity,
        string messageCode,
        IReadOnlyDictionary<string, string>? parameters = null,
        CancellationToken ct = default)
    {
        string paramJson = parameters is null
            ? "{}"
            : JsonSerializer.Serialize(parameters, typeof(IReadOnlyDictionary<string, string>), AppJsonContext.Default);
        string ts = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO notifications (severity, message_code, parameters_json, is_read, created_at_utc)
                VALUES ($sev, $code, $params, 0, $ts);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$sev", severity);
            cmd.Parameters.AddWithValue("$code", messageCode);
            cmd.Parameters.AddWithValue("$params", paramJson);
            cmd.Parameters.AddWithValue("$ts", ts);
            object? scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<NotificationRecord>> ListNotificationsAsync(int limit = 100, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, severity, message_code, parameters_json, is_read, created_at_utc FROM notifications ORDER BY id DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 500));

        List<NotificationRecord> list = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string paramJson = reader.GetString(3);
            IReadOnlyDictionary<string, string> dict =
                (IReadOnlyDictionary<string, string>?)JsonSerializer.Deserialize(
                    paramJson,
                    typeof(IReadOnlyDictionary<string, string>),
                    AppJsonContext.Default)
                ?? new Dictionary<string, string>();
            list.Add(new NotificationRecord(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                dict,
                reader.GetInt64(4) != 0,
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));
        }

        return list;
    }

    public async Task MarkAllNotificationsReadAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE notifications SET is_read = 1 WHERE is_read = 0;";
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private const string AccountColumns =
        "profile_id, platform, label, dpapi_file_name, sabr_only, is_active, created_at_utc, updated_at_utc, "
        + "display_name, handle, avatar_data_uri, external_id_hash, source, browser_profile_name, login_generation, "
        + "session_state, last_renewed_at_utc";

    public async Task UpsertAccountProfileAsync(AccountProfileRecord profile, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteTransaction tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            if (profile.IsActive)
            {
                await using SqliteCommand clearCmd = conn.CreateCommand();
                clearCmd.Transaction = tx;
                clearCmd.CommandText = "UPDATE account_profiles SET is_active = 0 WHERE platform = $plat;";
                clearCmd.Parameters.AddWithValue("$plat", ToWirePlatform(profile.Platform));
                await clearCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO account_profiles (profile_id, platform, label, dpapi_file_name, sabr_only, is_active, created_at_utc, updated_at_utc,
                    display_name, handle, avatar_data_uri, external_id_hash, source, browser_profile_name, login_generation,
                    session_state, last_renewed_at_utc)
                VALUES ($pid, $plat, $lbl, $file, $sabr, $act, $cre, $upd,
                    $name, $handle, $avatar, $ext, $src, $browser, $gen, $state, $renewed)
                ON CONFLICT(profile_id) DO UPDATE SET
                    label = excluded.label,
                    dpapi_file_name = excluded.dpapi_file_name,
                    sabr_only = excluded.sabr_only,
                    is_active = excluded.is_active,
                    updated_at_utc = excluded.updated_at_utc,
                    display_name = excluded.display_name,
                    handle = excluded.handle,
                    avatar_data_uri = excluded.avatar_data_uri,
                    external_id_hash = excluded.external_id_hash,
                    source = excluded.source,
                    browser_profile_name = excluded.browser_profile_name,
                    login_generation = excluded.login_generation,
                    session_state = excluded.session_state,
                    last_renewed_at_utc = excluded.last_renewed_at_utc;
                """;
            cmd.Parameters.AddWithValue("$pid", profile.ProfileId);
            cmd.Parameters.AddWithValue("$plat", ToWirePlatform(profile.Platform));
            cmd.Parameters.AddWithValue("$lbl", profile.Label);
            cmd.Parameters.AddWithValue("$file", profile.DpapiFileName);
            cmd.Parameters.AddWithValue("$sabr", profile.SabrOnly ? 1 : 0);
            cmd.Parameters.AddWithValue("$act", profile.IsActive ? 1 : 0);
            cmd.Parameters.AddWithValue("$cre", profile.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$upd", profile.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$name", (object?)profile.DisplayName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$handle", (object?)profile.Handle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$avatar", (object?)profile.AvatarDataUri ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$ext", (object?)profile.ExternalIdHash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$src", profile.Source == AccountSourceKind.Browser ? "browser" : "imported");
            cmd.Parameters.AddWithValue("$browser", (object?)profile.BrowserProfileName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$gen", profile.LoginGeneration);
            cmd.Parameters.AddWithValue("$state", ToText(profile.SessionState));
            cmd.Parameters.AddWithValue("$renewed", ToText(profile.LastRenewedAtUtc));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static string ToText(AccountSessionState state) => state switch
    {
        AccountSessionState.Stale => "stale",
        AccountSessionState.SignInRequired => "sign_in_required",
        _ => "ready",
    };

    private static object ToText(DateTimeOffset? time) =>
        time is null ? DBNull.Value : time.Value.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Stores the result of a renewal. Touches only those columns, so a rename or switch made meanwhile stays.
    /// Null details keep what is stored; a label that still equals the old account name follows the new one.
    /// </summary>
    /// <returns>False when the account is gone or was signed in again since <paramref name="account"/> was read.</returns>
    public async Task<bool> UpdateAccountSessionAsync(
        AccountProfileRecord account,
        AccountSessionState state,
        DateTimeOffset? renewedAt,
        string? displayName,
        string? handle,
        string? avatarDataUri,
        CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE account_profiles SET
                    session_state = $state,
                    last_renewed_at_utc = COALESCE($renewed, last_renewed_at_utc),
                    label = CASE WHEN $name IS NOT NULL AND (label = display_name OR (display_name IS NULL AND label = $label))
                        THEN $name ELSE label END,
                    display_name = COALESCE($name, display_name),
                    handle = COALESCE($handle, handle),
                    avatar_data_uri = COALESCE($avatar, avatar_data_uri)
                WHERE profile_id = $pid AND login_generation = $gen;
                """;
            cmd.Parameters.AddWithValue("$state", ToText(state));
            cmd.Parameters.AddWithValue("$renewed", ToText(renewedAt));
            cmd.Parameters.AddWithValue("$name", (object?)displayName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$handle", (object?)handle ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$avatar", (object?)avatarDataUri ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$label", account.Label);
            cmd.Parameters.AddWithValue("$pid", account.ProfileId);
            cmd.Parameters.AddWithValue("$gen", account.LoginGeneration);
            return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task DeleteAccountProfileAsync(string profileId, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM account_profiles WHERE profile_id = $pid;";
            cmd.Parameters.AddWithValue("$pid", profileId);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<IReadOnlyList<AccountProfileRecord>> ListAccountProfilesAsync(AccountPlatformKind? platform = null, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = platform.HasValue
            ? $"SELECT {AccountColumns} FROM account_profiles WHERE platform = $p ORDER BY is_active DESC, updated_at_utc DESC;"
            : $"SELECT {AccountColumns} FROM account_profiles ORDER BY platform ASC, is_active DESC, updated_at_utc DESC;";
        if (platform.HasValue)
        {
            cmd.Parameters.AddWithValue("$p", ToWirePlatform(platform.Value));
        }

        List<AccountProfileRecord> results = [];
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(new AccountProfileRecord(
                r.GetString(0),
                ParsePlatform(r.GetString(1)),
                r.GetString(2),
                r.GetString(3),
                r.GetInt64(4) != 0,
                r.GetInt64(5) != 0,
                DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture),
                DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture),
                DisplayName: r.IsDBNull(8) ? null : r.GetString(8),
                Handle: r.IsDBNull(9) ? null : r.GetString(9),
                AvatarDataUri: r.IsDBNull(10) ? null : r.GetString(10),
                ExternalIdHash: r.IsDBNull(11) ? null : r.GetString(11),
                Source: r.GetString(12) == "browser" ? AccountSourceKind.Browser : AccountSourceKind.Imported,
                BrowserProfileName: r.IsDBNull(13) ? null : r.GetString(13),
                LoginGeneration: r.GetInt32(14),
                SessionState: r.GetString(15) switch
                {
                    "stale" => AccountSessionState.Stale,
                    "sign_in_required" => AccountSessionState.SignInRequired,
                    _ => AccountSessionState.Ready,
                },
                LastRenewedAtUtc: r.IsDBNull(16) ? null : DateTimeOffset.Parse(r.GetString(16), CultureInfo.InvariantCulture)));
        }

        return results;
    }

    internal async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using SqliteCommand fk = conn.CreateCommand();
        fk.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        await fk.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return conn;
    }

    private static async Task ReplaceArtifactsInternalAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string taskId,
        IReadOnlyList<ArtifactManifestEntry> artifacts,
        CancellationToken ct)
    {
        await using (SqliteCommand del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM task_artifacts WHERE task_id = $tid;";
            del.Parameters.AddWithValue("$tid", taskId);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (ArtifactManifestEntry art in artifacts)
        {
            await using SqliteCommand ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO task_artifacts (task_id, kind, full_path, size_bytes, volume_serial, file_index_high, file_index_low, recorded_at_utc)
                VALUES ($tid, $kind, $path, $sz, $vol, $hi, $lo, $ts);
                """;
            ins.Parameters.AddWithValue("$tid", taskId);
            ins.Parameters.AddWithValue("$kind", ToWireArtifactKind(art.Kind));
            ins.Parameters.AddWithValue("$path", art.FullPath);
            ins.Parameters.AddWithValue("$sz", art.SizeBytes);
            ins.Parameters.AddWithValue("$vol", (object?)art.VolumeSerial ?? DBNull.Value);
            ins.Parameters.AddWithValue("$hi", (object?)art.FileIndexHigh ?? DBNull.Value);
            ins.Parameters.AddWithValue("$lo", (object?)art.FileIndexLow ?? DBNull.Value);
            ins.Parameters.AddWithValue("$ts", art.RecordedAtUtc.ToString("O", CultureInfo.InvariantCulture));
            await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<Dictionary<string, List<ArtifactManifestEntry>>> LoadArtifactsForTasksAsync(
        SqliteConnection conn,
        IReadOnlyList<string> taskIds,
        CancellationToken ct)
    {
        Dictionary<string, List<ArtifactManifestEntry>> result = new(StringComparer.Ordinal);
        if (taskIds.Count == 0)
        {
            return result;
        }

        await using SqliteCommand cmd = conn.CreateCommand();
        List<string> paramNames = [];
        for (int i = 0; i < taskIds.Count; i++)
        {
            string pName = $"$id{i}";
            paramNames.Add(pName);
            cmd.Parameters.AddWithValue(pName, taskIds[i]);
        }

        cmd.CommandText = $"SELECT id, task_id, kind, full_path, size_bytes, volume_serial, file_index_high, file_index_low, recorded_at_utc FROM task_artifacts WHERE task_id IN ({string.Join(',', paramNames)}) ORDER BY id ASC;";
        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            string tid = r.GetString(1);
            string fullPath = r.GetString(3);
            var entry = new ArtifactManifestEntry(
                r.GetInt64(0),
                tid,
                ParseArtifactKind(r.GetString(2)),
                fullPath,
                r.GetInt64(4),
                r.IsDBNull(5) ? null : r.GetInt64(5),
                r.IsDBNull(6) ? null : r.GetInt64(6),
                r.IsDBNull(7) ? null : r.GetInt64(7),
                File.Exists(fullPath),
                DateTimeOffset.Parse(r.GetString(8), CultureInfo.InvariantCulture));

            if (!result.TryGetValue(tid, out List<ArtifactManifestEntry>? list))
            {
                list = [];
                result[tid] = list;
            }

            list.Add(entry);
        }

        return result;
    }

    private static void BindTaskParams(SqliteCommand cmd, TaskRecord task)
    {
        cmd.Parameters.AddWithValue("$id", task.Id);
        cmd.Parameters.AddWithValue("$url", task.Url);
        cmd.Parameters.AddWithValue("$norm", task.NormalizedUrl);
        cmd.Parameters.AddWithValue("$plat", task.Platform);
        cmd.Parameters.AddWithValue("$vid", (object?)task.VideoId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", task.Title);
        cmd.Parameters.AddWithValue("$chan", (object?)task.ChannelName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", (object?)task.DurationSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$status", ToWireStatus(task.Status));
        cmd.Parameters.AddWithValue("$detail", (object?)task.StatusDetailCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$prog", task.ProgressRatio);
        cmd.Parameters.AddWithValue("$spd", (object?)task.SpeedBytesPerSec ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$eta", (object?)task.EtaSeconds ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dl", (object?)task.DownloadedBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tot", (object?)task.TotalBytes ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$intent", task.EffectiveIntentJson);
        cmd.Parameters.AddWithValue("$plan", (object?)task.ExecutionPlanJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$diag", (object?)task.DiagnosisJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$log", (object?)task.FailureLogPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", task.CreatedAtMs);
        cmd.Parameters.AddWithValue("$updated", task.UpdatedAtMs);
        cmd.Parameters.AddWithValue("$completed", (object?)task.CompletedAtMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$thumb", (object?)task.ThumbnailUrl ?? DBNull.Value);
    }

    private static TaskRecord ReadTaskRow(SqliteDataReader r, IReadOnlyList<ArtifactManifestEntry> artifacts)
    {
        string? thumbnailUrl = r.FieldCount > 22 && !r.IsDBNull(22) ? r.GetString(22) : null;
        return new TaskRecord(
            r.GetString(0),
            r.GetString(1),
            r.GetString(2),
            r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4),
            r.GetString(5),
            r.IsDBNull(6) ? null : r.GetString(6),
            r.IsDBNull(7) ? null : r.GetDouble(7),
            ParseStatus(r.GetString(8)),
            r.IsDBNull(9) ? null : r.GetString(9),
            r.GetDouble(10),
            r.IsDBNull(11) ? null : r.GetDouble(11),
            r.IsDBNull(12) ? null : r.GetInt32(12),
            r.IsDBNull(13) ? null : r.GetInt64(13),
            r.IsDBNull(14) ? null : r.GetInt64(14),
            r.GetString(15),
            r.IsDBNull(16) ? null : r.GetString(16),
            r.IsDBNull(17) ? null : r.GetString(17),
            r.IsDBNull(18) ? null : r.GetString(18),
            r.GetInt64(19),
            r.GetInt64(20),
            r.IsDBNull(21) ? null : r.GetInt64(21),
            artifacts,
            ThumbnailUrl: thumbnailUrl);
    }

    private static async Task EnsureColumnExistsAsync(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnDefinition,
        CancellationToken ct)
    {
        await using SqliteCommand check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({tableName});";
        await using (SqliteDataReader r = await check.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (string.Equals(r.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using SqliteCommand alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
        await alter.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string ToWireStatus(TaskStatusKind status) => status switch
    {
        TaskStatusKind.Queued => "queued",
        TaskStatusKind.Extracting => "extracting",
        TaskStatusKind.Downloading => "downloading",
        TaskStatusKind.PostProcessing => "postprocessing",
        TaskStatusKind.Paused => "paused",
        TaskStatusKind.Interrupted => "interrupted",
        TaskStatusKind.AttentionNeeded => "attention_needed",
        TaskStatusKind.Completed => "completed",
        TaskStatusKind.Failed => "failed",
        TaskStatusKind.Cancelled => "cancelled",
        _ => "queued"
    };

    private static TaskStatusKind ParseStatus(string raw) => raw switch
    {
        "queued" => TaskStatusKind.Queued,
        "extracting" => TaskStatusKind.Extracting,
        "downloading" => TaskStatusKind.Downloading,
        "postprocessing" => TaskStatusKind.PostProcessing,
        "paused" => TaskStatusKind.Paused,
        "interrupted" => TaskStatusKind.Interrupted,
        "attention_needed" => TaskStatusKind.AttentionNeeded,
        "completed" => TaskStatusKind.Completed,
        "failed" => TaskStatusKind.Failed,
        "cancelled" => TaskStatusKind.Cancelled,
        _ => TaskStatusKind.Queued
    };

    private static string ToWireArtifactKind(ArtifactKind kind) => kind switch
    {
        ArtifactKind.PrimaryMedia => "primary_media",
        ArtifactKind.Subtitle => "subtitle",
        ArtifactKind.Thumbnail => "thumbnail",
        ArtifactKind.PartialTemp => "partial_temp",
        _ => "primary_media"
    };

    private static ArtifactKind ParseArtifactKind(string raw) => raw switch
    {
        "primary_media" => ArtifactKind.PrimaryMedia,
        "subtitle" => ArtifactKind.Subtitle,
        "thumbnail" => ArtifactKind.Thumbnail,
        "partial_temp" => ArtifactKind.PartialTemp,
        _ => ArtifactKind.PrimaryMedia
    };

    private static string ToWirePlatform(AccountPlatformKind p) =>
        p == AccountPlatformKind.X ? "x" : "youtube";

    private static AccountPlatformKind ParsePlatform(string raw) =>
        string.Equals(raw, "x", StringComparison.OrdinalIgnoreCase)
            ? AccountPlatformKind.X
            : AccountPlatformKind.YouTube;
}
