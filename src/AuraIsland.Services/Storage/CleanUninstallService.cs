using System.IO;
using AuraIsland.Services.AgentHub;
using Microsoft.Data.Sqlite;

namespace AuraIsland.Services.Storage;

public sealed record CleanUninstallResult(
    bool AutostartRemoved,
    bool ClaudeBackupRestored,
    bool AppDataDeleted,
    bool LocalDataDeleted);

/// <summary>
/// Performs a clean uninstall/reset: removes autostart registry entry, restores Claude Code backup,
/// and optionally deletes %APPDATA%\AuraIsland and %LOCALAPPDATA%\AuraIsland.
/// </summary>
public static class CleanUninstallService
{
    public static CleanUninstallResult ExecuteCleanReset(
        bool deleteUserData,
        Action? removeAutostartAction = null,
        string? claudeSettingsPath = null,
        string? appDataRoot = null,
        string? localAppDataRoot = null)
    {
        bool autostartRemoved = false;
        try
        {
            removeAutostartAction?.Invoke();
            autostartRemoved = true;
        }
        catch
        {
        }

        bool claudeRestored = ClaudeHookInstaller.DisconnectAndRestore(claudeSettingsPath);

        bool appDeleted = false;
        bool localDeleted = false;
        if (deleteUserData)
        {
            SqliteConnection.ClearAllPools();

            string roaming = appDataRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "AuraIsland");
            string local = localAppDataRoot ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuraIsland");

            appDeleted = TryDeleteDirectory(roaming);
            localDeleted = TryDeleteDirectory(local);
        }

        return new CleanUninstallResult(autostartRemoved, claudeRestored, appDeleted, localDeleted);
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return true;
            }

            Directory.Delete(path, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
