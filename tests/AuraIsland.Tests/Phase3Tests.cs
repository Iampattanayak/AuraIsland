using System.IO;
using System.IO.Compression;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Services.Clipboard;
using AuraIsland.Services.FileShelf;
using AuraIsland.Services.Network;
using Xunit;

namespace AuraIsland.Tests;

public sealed class Phase3Tests
{
    [Fact]
    public void ClipboardRepository_PersistsAndPrunesTo30UnpinnedWhilePreservingPinned()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Tests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var bus = new EventBus();
            var repo = new ClipboardRepository(bus, tempRoot);

            ClipboardEntry pinnedEntry = repo.AddOrBumpEntry(
                ClipboardEntryKind.Text,
                "Pinned API Key Placeholder",
                null,
                "Pinned API Key Placeholder",
                "WindowsTerminal",
                "hash_pinned_0",
                DateTimeOffset.UtcNow.AddMinutes(-60));
            Assert.True(repo.TogglePin(pinnedEntry.Id));

            // Insert 35 unpinned items
            for (int i = 1; i <= 35; i++)
            {
                repo.AddOrBumpEntry(
                    ClipboardEntryKind.Text,
                    $"Entry {i}",
                    null,
                    $"Entry {i}",
                    "chrome",
                    $"hash_{i}",
                    DateTimeOffset.UtcNow.AddSeconds(i));
            }

            IReadOnlyList<ClipboardEntry> all = repo.GetEntries();
            Assert.Equal(31, all.Count); // 1 pinned + 30 newest unpinned
            Assert.Contains(all, e => e.Id == pinnedEntry.Id && e.IsPinned);
            Assert.DoesNotContain(all, e => e.TextContent == "Entry 1");
            Assert.Contains(all, e => e.TextContent == "Entry 35");

            IReadOnlyList<ClipboardEntry> searched = repo.GetEntries(searchQuery: "Entry 35");
            Assert.Single(searched);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void LanDropServer_Generates16ByteTokenAndValidatesStrictly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Lan_" + Guid.NewGuid().ToString("N"));
        try
        {
            var bus = new EventBus();
            var shelf = new FileShelfService(bus);
            using var server = new LanDropServer(shelf, tempRoot);

            Assert.True(server.Start());
            Assert.Equal(32, server.SessionToken.Length); // 16 bytes = 32 hex chars
            Assert.True(server.ValidateToken(server.SessionToken));
            Assert.False(server.ValidateToken(string.Empty));
            Assert.False(server.ValidateToken("invalid-token"));
            Assert.False(server.ValidateToken(server.SessionToken[..^1] + (server.SessionToken[^1] == 'a' ? 'b' : 'a')));

            bool[,]? qr = server.GenerateQrMatrix();
            Assert.NotNull(qr);
            Assert.Equal(qr.GetLength(0), qr.GetLength(1));
            Assert.True(qr.GetLength(0) >= 21);

            server.Stop();
            Assert.False(server.IsRunning);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void FileShelfService_HoldsReferencesAndCreatesZipWithoutMovingOriginals()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Shelf_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string sampleFile = Path.Combine(tempRoot, "notes.txt");
            File.WriteAllText(sampleFile, "Aura Island File Shelf Test");

            var bus = new EventBus();
            var shelf = new FileShelfService(bus);
            shelf.AddPaths([sampleFile]);

            Assert.Single(shelf.Items);
            string zipOut = Path.Combine(tempRoot, "bundle.zip");
            string? created = shelf.CreateZipArchive(zipOut);

            Assert.Equal(zipOut, created);
            Assert.True(File.Exists(sampleFile)); // Original untouched
            Assert.True(File.Exists(zipOut));

            using ZipArchive archive = ZipFile.OpenRead(zipOut);
            Assert.Single(archive.Entries);
            Assert.Equal("notes.txt", archive.Entries[0].Name);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
