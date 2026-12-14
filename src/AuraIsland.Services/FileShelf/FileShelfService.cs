using System.IO;
using System.IO.Compression;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.FileShelf;

/// <summary>
/// Holds temporary file and folder references on the island File Shelf without moving or deleting originals.
/// Supports zipping shelf items on demand.
/// </summary>
public sealed class FileShelfService
{
    private readonly IEventBus _eventBus;
    private readonly List<FileShelfItem> _items = [];
    private readonly object _sync = new();

    public FileShelfService(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    public IReadOnlyList<FileShelfItem> Items
    {
        get
        {
            lock (_sync)
            {
                return _items.ToArray();
            }
        }
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        bool changed = false;
        lock (_sync)
        {
            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(rawPath);
                }
                catch
                {
                    continue;
                }

                bool isDir = Directory.Exists(fullPath);
                bool isFile = !isDir && File.Exists(fullPath);
                if (!isDir && !isFile)
                {
                    continue;
                }

                if (_items.Any(i => string.Equals(i.FullPath, fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                long size = isFile ? new FileInfo(fullPath).Length : 0;
                string name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar));
                if (string.IsNullOrEmpty(name))
                {
                    name = fullPath;
                }

                _items.Add(new FileShelfItem(
                    Guid.NewGuid().ToString("N")[..12],
                    name,
                    fullPath,
                    size,
                    isDir,
                    DateTimeOffset.UtcNow));
                changed = true;
            }
        }

        if (changed)
        {
            _eventBus.Publish(new FileShelfChangedEvent(Items, DateTimeOffset.UtcNow));
        }
    }

    public void RemoveItem(string id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _items.RemoveAll(i => string.Equals(i.Id, id, StringComparison.Ordinal)) > 0;
        }

        if (removed)
        {
            _eventBus.Publish(new FileShelfChangedEvent(Items, DateTimeOffset.UtcNow));
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            if (_items.Count == 0)
            {
                return;
            }
            _items.Clear();
        }

        _eventBus.Publish(new FileShelfChangedEvent([], DateTimeOffset.UtcNow));
    }

    public string? CreateZipArchive(string? outputPath = null)
    {
        IReadOnlyList<FileShelfItem> snapshot = Items;
        if (snapshot.Count == 0)
        {
            return null;
        }

        string targetZip = outputPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            $"AuraIsland_Shelf_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

        Directory.CreateDirectory(Path.GetDirectoryName(targetZip)!);
        if (File.Exists(targetZip))
        {
            File.Delete(targetZip);
        }

        using (ZipArchive archive = ZipFile.Open(targetZip, ZipArchiveMode.Create))
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (FileShelfItem item in snapshot)
            {
                if (!item.IsDirectory && File.Exists(item.FullPath))
                {
                    string entryName = EnsureUniqueEntryName(item.FileName, usedNames);
                    archive.CreateEntryFromFile(item.FullPath, entryName, CompressionLevel.Optimal);
                }
                else if (item.IsDirectory && Directory.Exists(item.FullPath))
                {
                    foreach (string file in Directory.EnumerateFiles(item.FullPath, "*", SearchOption.AllDirectories))
                    {
                        string rel = Path.GetRelativePath(item.FullPath, file);
                        string entryName = EnsureUniqueEntryName(Path.Combine(item.FileName, rel).Replace('\\', '/'), usedNames);
                        archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
                    }
                }
            }
        }

        return targetZip;
    }

    private static string EnsureUniqueEntryName(string name, HashSet<string> used)
    {
        string candidate = name;
        int idx = 1;
        while (!used.Add(candidate))
        {
            string dir = Path.GetDirectoryName(name) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name);
            candidate = string.IsNullOrEmpty(dir)
                ? $"{stem}_{idx}{ext}"
                : Path.Combine(dir, $"{stem}_{idx}{ext}").Replace('\\', '/');
            idx++;
        }
        return candidate;
    }
}
