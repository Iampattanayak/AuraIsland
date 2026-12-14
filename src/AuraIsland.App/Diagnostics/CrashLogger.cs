using System.IO;
using System.Text;

namespace AuraIsland.App.Diagnostics;

/// <summary>
/// Writes clean timestamped crash diagnostics to %LOCALAPPDATA%\AuraIsland\crash.log.
/// </summary>
public static class CrashLogger
{
    public static string GetDefaultLogPath(string? localAppDataRoot = null)
    {
        string root = localAppDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AuraIsland");
        return Path.Combine(root, "crash.log");
    }

    public static string WriteCrashEntry(string source, Exception? exception, string? localAppDataRoot = null)
    {
        string logPath = GetDefaultLogPath(localAppDataRoot);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{source}]");
            if (exception is not null)
            {
                sb.AppendLine(exception.ToString());
            }
            else
            {
                sb.AppendLine("Unknown non-Exception fatal object.");
            }
            sb.AppendLine(new string('-', 72));
            File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
        }

        return logPath;
    }
}
