using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using Microsoft.Data.Sqlite;

namespace AuraIsland.Services.Clipboard;

/// <summary>
/// Local-first SQLite repository storing the last 30 text and image clipboard entries
/// in %APPDATA%\AuraIsland\clipboard.db with pin and search support.
/// </summary>
public sealed class ClipboardRepository
{
    public const int MaxUnpinnedEntries = 30;

    private readonly IEventBus _eventBus;
    private readonly string _connectionString;
    private readonly object _sync = new();

    public ClipboardRepository(IEventBus eventBus, string? appDataRoot = null)
    {
        _eventBus = eventBus;
        string root = appDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AuraIsland");
        Directory.CreateDirectory(root);
        DatabasePath = Path.Combine(root, "clipboard.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        InitializeSchema();
    }

    public string DatabasePath { get; }

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS clipboard_entries (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                kind INTEGER NOT NULL,
                text_content TEXT NULL,
                image_png BLOB NULL,
                preview_text TEXT NOT NULL,
                source_app TEXT NOT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                created_utc TEXT NOT NULL,
                content_hash TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_clipboard_hash ON clipboard_entries(content_hash);
            CREATE INDEX IF NOT EXISTS idx_clipboard_created ON clipboard_entries(is_pinned DESC, created_utc DESC);
            """;
        cmd.ExecuteNonQuery();
    }

    public ClipboardEntry AddOrBumpEntry(
        ClipboardEntryKind kind,
        string? textContent,
        byte[]? imagePngBytes,
        string previewText,
        string sourceApp,
        string contentHash,
        DateTimeOffset? createdAt = null)
    {
        DateTimeOffset ts = createdAt ?? DateTimeOffset.UtcNow;
        ClipboardEntry saved;

        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            // Check duplicate hash -> bump timestamp instead of duplicating
            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT id FROM clipboard_entries WHERE content_hash = $hash LIMIT 1;";
                checkCmd.Parameters.AddWithValue("$hash", contentHash);
                object? existingIdObj = checkCmd.ExecuteScalar();

                if (existingIdObj is long existingId)
                {
                    using var updateCmd = conn.CreateCommand();
                    updateCmd.CommandText = """
                        UPDATE clipboard_entries
                        SET created_utc = $ts, source_app = $app
                        WHERE id = $id;
                        """;
                    updateCmd.Parameters.AddWithValue("$ts", ts.ToString("O"));
                    updateCmd.Parameters.AddWithValue("$app", sourceApp);
                    updateCmd.Parameters.AddWithValue("$id", existingId);
                    updateCmd.ExecuteNonQuery();

                    saved = GetByIdInternal(conn, existingId)!;
                    goto Done;
                }
            }

            using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.CommandText = """
                    INSERT INTO clipboard_entries (kind, text_content, image_png, preview_text, source_app, is_pinned, created_utc, content_hash)
                    VALUES ($kind, $text, $img, $preview, $app, 0, $ts, $hash);
                    SELECT last_insert_rowid();
                    """;
                insertCmd.Parameters.AddWithValue("$kind", (int)kind);
                insertCmd.Parameters.AddWithValue("$text", (object?)textContent ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$img", (object?)imagePngBytes ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$preview", previewText);
                insertCmd.Parameters.AddWithValue("$app", sourceApp);
                insertCmd.Parameters.AddWithValue("$ts", ts.ToString("O"));
                insertCmd.Parameters.AddWithValue("$hash", contentHash);

                long newId = Convert.ToInt64(insertCmd.ExecuteScalar());
                PruneExcessUnpinnedInternal(conn);
                saved = GetByIdInternal(conn, newId)!;
            }
        }

    Done:
        _eventBus.Publish(new ClipboardHistoryChangedEvent(GetEntries(), DateTimeOffset.UtcNow));
        return saved;
    }

    public IReadOnlyList<ClipboardEntry> GetEntries(string? searchQuery = null, bool pinnedOnly = false)
    {
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            var conditions = new List<string>();
            if (pinnedOnly)
            {
                conditions.Add("is_pinned = 1");
            }
            if (!string.IsNullOrWhiteSpace(searchQuery))
            {
                conditions.Add("(preview_text LIKE $q OR source_app LIKE $q)");
                cmd.Parameters.AddWithValue("$q", $"%{searchQuery.Trim()}%");
            }

            string where = conditions.Count > 0 ? $"WHERE {string.Join(" AND ", conditions)}" : string.Empty;
            cmd.CommandText = $"""
                SELECT id, kind, text_content, image_png, preview_text, source_app, is_pinned, created_utc, content_hash
                FROM clipboard_entries
                {where}
                ORDER BY is_pinned DESC, created_utc DESC, id DESC;
                """;

            return ReadEntries(cmd);
        }
    }

    public bool TogglePin(long id)
    {
        bool newState = false;
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE clipboard_entries
                SET is_pinned = CASE WHEN is_pinned = 1 THEN 0 ELSE 1 END
                WHERE id = $id;
                SELECT is_pinned FROM clipboard_entries WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            object? res = cmd.ExecuteScalar();
            if (res is null)
            {
                return false;
            }
            newState = Convert.ToInt32(res) == 1;
            PruneExcessUnpinnedInternal(conn);
        }

        _eventBus.Publish(new ClipboardHistoryChangedEvent(GetEntries(), DateTimeOffset.UtcNow));
        return newState;
    }

    public void Delete(long id)
    {
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clipboard_entries WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        _eventBus.Publish(new ClipboardHistoryChangedEvent(GetEntries(), DateTimeOffset.UtcNow));
    }

    public void ClearUnpinned()
    {
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM clipboard_entries WHERE is_pinned = 0;";
            cmd.ExecuteNonQuery();
        }

        _eventBus.Publish(new ClipboardHistoryChangedEvent(GetEntries(), DateTimeOffset.UtcNow));
    }

    private static void PruneExcessUnpinnedInternal(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            DELETE FROM clipboard_entries
            WHERE is_pinned = 0
              AND id NOT IN (
                  SELECT id FROM clipboard_entries
                  WHERE is_pinned = 0
                  ORDER BY created_utc DESC, id DESC
                  LIMIT $limit
              );
            """;
        cmd.Parameters.AddWithValue("$limit", MaxUnpinnedEntries);
        cmd.ExecuteNonQuery();
    }

    private static ClipboardEntry? GetByIdInternal(SqliteConnection conn, long id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, kind, text_content, image_png, preview_text, source_app, is_pinned, created_utc, content_hash
            FROM clipboard_entries
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        return ReadEntries(cmd).FirstOrDefault();
    }

    private static List<ClipboardEntry> ReadEntries(SqliteCommand cmd)
    {
        var list = new List<ClipboardEntry>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            var kind = (ClipboardEntryKind)reader.GetInt32(1);
            string? text = reader.IsDBNull(2) ? null : reader.GetString(2);
            byte[]? img = reader.IsDBNull(3) ? null : (byte[])reader.GetValue(3);
            string preview = reader.GetString(4);
            string app = reader.GetString(5);
            bool pinned = reader.GetInt32(6) == 1;
            DateTimeOffset created = DateTimeOffset.TryParse(reader.GetString(7), out DateTimeOffset parsed)
                ? parsed
                : DateTimeOffset.UtcNow;
            string hash = reader.GetString(8);

            list.Add(new ClipboardEntry(id, kind, text, img, preview, app, pinned, created, hash));
        }

        return list;
    }
}
