using System.IO;
using System.Text.Json;
using AuraIsland.Core.Models;
using Microsoft.Data.Sqlite;

namespace AuraIsland.Services.Storage;

/// <summary>
/// Offline-first local SQLite persistence layer in %APPDATA%\AuraIsland\auraisland.db.
/// Zero telemetry; stores settings now and clipboard/caches in subsequent phases.
/// </summary>
public sealed class AppDatabase
{
    private readonly string _connectionString;

    public AppDatabase(string? appDataRoot = null)
    {
        string root = appDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AuraIsland");
        Directory.CreateDirectory(root);
        DatabasePath = Path.Combine(root, "auraisland.db");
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
            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public AuraSettings LoadSettings()
    {
        try
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value_json FROM settings WHERE key = 'app_settings' LIMIT 1;";
            object? result = cmd.ExecuteScalar();
            if (result is string json && !string.IsNullOrWhiteSpace(json))
            {
                return JsonSerializer.Deserialize<AuraSettings>(json) ?? new AuraSettings();
            }
        }
        catch
        {
        }

        return new AuraSettings();
    }

    public void SaveSettings(AuraSettings settings)
    {
        string json = JsonSerializer.Serialize(settings);
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value_json, updated_utc)
            VALUES ('app_settings', $json, $ts)
            ON CONFLICT(key) DO UPDATE SET
                value_json = excluded.value_json,
                updated_utc = excluded.updated_utc;
            """;
        cmd.Parameters.AddWithValue("$json", json);
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }
}
