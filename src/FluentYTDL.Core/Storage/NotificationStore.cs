using System.Globalization;
using System.Text.Json;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Tasks;
using Microsoft.Data.Sqlite;

namespace FluentYTDL.Core.Storage;

/// <summary>The messages behind the bell: adding, listing, marking as read and deleting.</summary>
public sealed class NotificationStore(SqliteDatabase db)
{
    public Task<long> AddAsync(
        string severity,
        string messageCode,
        IReadOnlyDictionary<string, string>? parameters = null,
        CancellationToken ct = default) =>
        db.WriteAsync(async cmd =>
        {
            cmd.CommandText = """
                INSERT INTO notifications (severity, message_code, parameters_json, is_read, created_at_utc)
                VALUES ($sev, $code, $params, 0, $ts);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$sev", severity);
            cmd.Parameters.AddWithValue("$code", messageCode);
            cmd.Parameters.AddWithValue("$params", parameters is null
                ? "{}"
                : JsonSerializer.Serialize(parameters, typeof(IReadOnlyDictionary<string, string>), AppJsonContext.Default));
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }, ct);

    /// <summary>The newest messages first.</summary>
    public async Task<IReadOnlyList<NotificationRecord>> ListAsync(int limit = 80, CancellationToken ct = default)
    {
        await using SqliteConnection conn = await db.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, severity, message_code, parameters_json, is_read, created_at_utc FROM notifications ORDER BY id DESC LIMIT $lim;";
        cmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 1, 500));

        List<NotificationRecord> list = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var parameters = (IReadOnlyDictionary<string, string>?)JsonSerializer.Deserialize(
                reader.GetString(3), typeof(IReadOnlyDictionary<string, string>), AppJsonContext.Default);
            list.Add(new NotificationRecord(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                parameters ?? new Dictionary<string, string>(),
                reader.GetInt64(4) != 0,
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));
        }

        return list;
    }

    public Task MarkAllReadAsync(CancellationToken ct = default) =>
        db.WriteAsync(cmd =>
        {
            cmd.CommandText = "UPDATE notifications SET is_read = 1 WHERE is_read = 0;";
            return cmd.ExecuteNonQueryAsync(ct);
        }, ct);

    /// <param name="id">Null deletes all of them.</param>
    public Task DeleteAsync(long? id, CancellationToken ct = default) =>
        db.WriteAsync(cmd =>
        {
            cmd.CommandText = "DELETE FROM notifications WHERE $id IS NULL OR id = $id;";
            cmd.Parameters.AddWithValue("$id", (object?)id ?? DBNull.Value);
            return cmd.ExecuteNonQueryAsync(ct);
        }, ct);
}
