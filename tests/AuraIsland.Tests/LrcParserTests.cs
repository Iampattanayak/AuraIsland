using AuraIsland.Core.Models;
using AuraIsland.Services.Lyrics;
using Xunit;

namespace AuraIsland.Tests;

public sealed class LrcParserTests
{
    [Fact]
    public void ParseLrc_ParsesStandardAndMultiTimestampLinesSorted()
    {
        const string lrc = """
            [ti:Midnight City]
            [00:12.50]Waiting in a car
            [00:05.10][00:25.250]Repeated chorus line
            [00:18.00]
            """;

        IReadOnlyList<LyricLine> lines = LrclibLyricsService.ParseLrc(lrc);

        Assert.Equal(3, lines.Count);
        Assert.Equal(TimeSpan.FromSeconds(5.10), lines[0].Timestamp);
        Assert.Equal("Repeated chorus line", lines[0].Text);
        Assert.Equal(TimeSpan.FromSeconds(12.50), lines[1].Timestamp);
        Assert.Equal("Waiting in a car", lines[1].Text);
        Assert.Equal(TimeSpan.FromSeconds(25.25), lines[2].Timestamp);

        LyricLine? active = LrclibLyricsService.GetActiveLine(lines, TimeSpan.FromSeconds(14));
        Assert.NotNull(active);
        Assert.Equal("Waiting in a car", active.Text);
    }
}
