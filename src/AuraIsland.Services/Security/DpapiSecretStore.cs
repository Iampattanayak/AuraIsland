using System.IO;
using System.Security.Cryptography;
using System.Text;
using AuraIsland.Core.Models;
using Microsoft.Data.Sqlite;

namespace AuraIsland.Services.Security;

/// <summary>
/// Encrypts and persists user API keys locally using Windows DPAPI (CurrentUser scope)
/// inside %APPDATA%\AuraIsland\auraisland.db. Zero cloud sync or plaintext key storage.
/// </summary>
public sealed class DpapiSecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AuraIsland.DPAPI.v1");
    private readonly string _connectionString;
    private readonly object _sync = new();

    public DpapiSecretStore(string? appDataRoot = null)
    {
        string root = appDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AuraIsland");
        Directory.CreateDirectory(root);
        string dbPath = Path.Combine(root, "auraisland.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        EnsureTable();
    }

    private void EnsureTable()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS secrets (
                provider_id TEXT PRIMARY KEY,
                cipher_base64 TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public static string EncryptString(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] cipherBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(cipherBytes);
    }

    public static string DecryptString(string cipherBase64)
    {
        if (string.IsNullOrWhiteSpace(cipherBase64))
        {
            return string.Empty;
        }

        byte[] cipherBytes = Convert.FromBase64String(cipherBase64);
        byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plainBytes);
    }

    public void SaveApiKey(AiProviderKind provider, string apiKey)
    {
        string key = provider.ToString();
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                using var del = conn.CreateCommand();
                del.CommandText = "DELETE FROM secrets WHERE provider_id = $id;";
                del.Parameters.AddWithValue("$id", key);
                del.ExecuteNonQuery();
                return;
            }

            string encrypted = EncryptString(apiKey.Trim());
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO secrets (provider_id, cipher_base64, updated_utc)
                VALUES ($id, $cipher, $ts)
                ON CONFLICT(provider_id) DO UPDATE SET
                    cipher_base64 = excluded.cipher_base64,
                    updated_utc = excluded.updated_utc;
                """;
            cmd.Parameters.AddWithValue("$id", key);
            cmd.Parameters.AddWithValue("$cipher", encrypted);
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public string GetApiKey(AiProviderKind provider)
    {
        string key = provider.ToString();
        lock (_sync)
        {
            try
            {
                using var conn = new SqliteConnection(_connectionString);
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT cipher_base64 FROM secrets WHERE provider_id = $id LIMIT 1;";
                cmd.Parameters.AddWithValue("$id", key);
                if (cmd.ExecuteScalar() is string cipher && !string.IsNullOrWhiteSpace(cipher))
                {
                    return DecryptString(cipher);
                }
            }
            catch
            {
            }
        }

        return string.Empty;
    }

    public bool HasApiKey(AiProviderKind provider) => !string.IsNullOrWhiteSpace(GetApiKey(provider));

    /// <summary>
    /// Returns the persistent per-user DPAPI-encrypted shared secret for the local Agent Hub (127.0.0.1:47890),
    /// generating a new 16-byte cryptographic token on first run.
    /// </summary>
    public string GetOrCreateAgentIpcToken()
    {
        const string keyId = "agent_hub_ipc_token";
        lock (_sync)
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using (var readCmd = conn.CreateCommand())
            {
                readCmd.CommandText = "SELECT cipher_base64 FROM secrets WHERE provider_id = $id LIMIT 1;";
                readCmd.Parameters.AddWithValue("$id", keyId);
                try
                {
                    if (readCmd.ExecuteScalar() is string cipher && !string.IsNullOrWhiteSpace(cipher))
                    {
                        string existing = DecryptString(cipher);
                        if (!string.IsNullOrWhiteSpace(existing))
                        {
                            return existing;
                        }
                    }
                }
                catch
                {
                }
            }

            string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            string encrypted = EncryptString(token);
            using var writeCmd = conn.CreateCommand();
            writeCmd.CommandText = """
                INSERT INTO secrets (provider_id, cipher_base64, updated_utc)
                VALUES ($id, $cipher, $ts)
                ON CONFLICT(provider_id) DO UPDATE SET
                    cipher_base64 = excluded.cipher_base64,
                    updated_utc = excluded.updated_utc;
                """;
            writeCmd.Parameters.AddWithValue("$id", keyId);
            writeCmd.Parameters.AddWithValue("$cipher", encrypted);
            writeCmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O"));
            writeCmd.ExecuteNonQuery();
            return token;
        }
    }
}
