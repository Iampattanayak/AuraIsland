using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AuraIsland.Services.AgentHub;

/// <summary>
/// Safely backs up ~/.claude/settings.json to settings.json.auraisland-backup and
/// injects or restores Aura Island local HTTP hooks (127.0.0.1:47890).
/// </summary>
public static class ClaudeHookInstaller
{
    public const string HookUrl = "http://127.0.0.1:47890/event";

    public static string GetDefaultSettingsPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");

    public static string GetBackupPath(string? settingsPath = null) =>
        $"{settingsPath ?? GetDefaultSettingsPath()}.auraisland-backup";

    public static bool IsConnected(string? settingsPath = null)
    {
        string path = settingsPath ?? GetDefaultSettingsPath();
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return File.ReadAllText(path).Contains(HookUrl, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool Connect(string? settingsPath = null, string? ipcToken = null)
    {
        string path = settingsPath ?? GetDefaultSettingsPath();
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);

        string backupPath = GetBackupPath(path);
        if (File.Exists(path) && !File.Exists(backupPath))
        {
            File.Copy(path, backupPath, overwrite: false);
        }

        JsonObject root;
        if (File.Exists(path))
        {
            string raw = File.ReadAllText(path);
            root = string.IsNullOrWhiteSpace(raw)
                ? new JsonObject()
                : JsonNode.Parse(raw)?.AsObject() ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        JsonObject hooks = root["hooks"]?.AsObject() ?? new JsonObject();
        root["hooks"] = hooks;

        InjectEventHook(hooks, "PreToolUse", ipcToken);
        InjectEventHook(hooks, "PostToolUse", ipcToken);
        InjectEventHook(hooks, "Stop", ipcToken);

        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, root.ToJsonString(options));
        return true;
    }

    public static bool DisconnectAndRestore(string? settingsPath = null)
    {
        string path = settingsPath ?? GetDefaultSettingsPath();
        string backupPath = GetBackupPath(path);

        if (File.Exists(backupPath))
        {
            File.Copy(backupPath, path, overwrite: true);
            File.Delete(backupPath);
            return true;
        }

        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            JsonObject? root = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            if (root?["hooks"] is JsonObject hooks)
            {
                RemoveAuraHooks(hooks, "PreToolUse");
                RemoveAuraHooks(hooks, "PostToolUse");
                RemoveAuraHooks(hooks, "Stop");
                var options = new JsonSerializerOptions { WriteIndented = true };
                File.WriteAllText(path, root.ToJsonString(options));
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void InjectEventHook(JsonObject hooks, string eventName, string? ipcToken)
    {
        JsonArray arr = hooks[eventName]?.AsArray() ?? new JsonArray();
        hooks[eventName] = arr;

        bool alreadyPresent = arr.Any(n => n?.ToJsonString().Contains(HookUrl, StringComparison.OrdinalIgnoreCase) == true);
        if (alreadyPresent)
        {
            return;
        }

        var httpHook = new JsonObject
        {
            ["type"] = "http",
            ["url"] = HookUrl
        };
        if (!string.IsNullOrWhiteSpace(ipcToken))
        {
            httpHook["headers"] = new JsonObject
            {
                ["X-Aura-Token"] = ipcToken
            };
        }

        var hookEntry = new JsonObject
        {
            ["matcher"] = "*",
            ["hooks"] = new JsonArray { httpHook }
        };
        arr.Add(hookEntry);
    }

    private static void RemoveAuraHooks(JsonObject hooks, string eventName)
    {
        if (hooks[eventName] is not JsonArray arr)
        {
            return;
        }

        for (int i = arr.Count - 1; i >= 0; i--)
        {
            if (arr[i]?.ToJsonString().Contains(HookUrl, StringComparison.OrdinalIgnoreCase) == true)
            {
                arr.RemoveAt(i);
            }
        }
    }
}
