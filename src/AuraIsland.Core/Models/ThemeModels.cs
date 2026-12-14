using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AuraIsland.Core.State;

namespace AuraIsland.Core.Models;

public sealed record IslandThemeProfile(
    string Name,
    IslandThemeMode BaseMode,
    string BackgroundHex,
    string AccentHex,
    string BorderHex,
    double GlassOpacity,
    double CornerRadiusScale,
    bool UseDynamicAlbumAccent)
{
    public static bool TryParseHexRgb(string? hex, out RgbColor color)
    {
        color = RgbColor.DefaultAccent;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        string trimmed = hex.Trim();
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Length != 6 ||
            !byte.TryParse(trimmed[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) ||
            !byte.TryParse(trimmed.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) ||
            !byte.TryParse(trimmed.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return false;
        }

        color = new RgbColor(r, g, b);
        return true;
    }

    public IslandThemeProfile Sanitize() => this with
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Custom Theme" : Name.Trim(),
        BackgroundHex = TryParseHexRgb(BackgroundHex, out RgbColor bg) ? bg.ToHex() : "#0C0E16",
        AccentHex = TryParseHexRgb(AccentHex, out RgbColor ac) ? ac.ToHex() : "#6366F1",
        BorderHex = TryParseHexRgb(BorderHex, out RgbColor bd) ? bd.ToHex() : "#FFFFFF",
        GlassOpacity = Math.Clamp(GlassOpacity, 0.45, 1.0),
        CornerRadiusScale = Math.Clamp(CornerRadiusScale, 0.60, 1.35)
    };
}

public static class ThemePresets
{
    public static IslandThemeProfile LiquidGlass { get; } = new(
        "Liquid Glass",
        IslandThemeMode.LiquidGlass,
        "#0D0F14",
        "#38BDF8",
        "#FFFFFF",
        0.93,
        1.0,
        UseDynamicAlbumAccent: true);

    public static IslandThemeProfile PitchBlackOled { get; } = new(
        "Pitch Black OLED",
        IslandThemeMode.PitchBlack,
        "#040406",
        "#60A5FA",
        "#FFFFFF",
        0.97,
        1.0,
        UseDynamicAlbumAccent: true);

    public static IslandThemeProfile FrostedLight { get; } = new(
        "Frosted Light",
        IslandThemeMode.FrostedLight,
        "#F5F7FA",
        "#0A66C2",
        "#FFFFFF",
        0.92,
        1.0,
        UseDynamicAlbumAccent: true);

    public static IslandThemeProfile CyberNeon { get; } = new(
        "Cyber Neon",
        IslandThemeMode.LiquidGlass,
        "#090814",
        "#00F5D4",
        "#00F5D4",
        0.86,
        0.88,
        UseDynamicAlbumAccent: false);

    public static IslandThemeProfile WarmMocha { get; } = new(
        "Warm Mocha",
        IslandThemeMode.LiquidGlass,
        "#1B1410",
        "#E09F67",
        "#F5D0A9",
        0.91,
        1.08,
        UseDynamicAlbumAccent: false);

    public static IReadOnlyList<IslandThemeProfile> All { get; } =
    [
        LiquidGlass,
        PitchBlackOled,
        FrostedLight,
        CyberNeon,
        WarmMocha
    ];

    public static IslandThemeProfile FromMode(IslandThemeMode mode) => mode switch
    {
        IslandThemeMode.PitchBlack => PitchBlackOled,
        IslandThemeMode.FrostedLight => FrostedLight,
        _ => LiquidGlass
    };
}

/// <summary>
/// Serializes and deserializes shareable 1-line theme codes prefixed with "aura-theme:".
/// </summary>
public static class ThemeCodeSerializer
{
    public const string Prefix = "aura-theme:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Export(IslandThemeProfile profile)
    {
        IslandThemeProfile clean = profile.Sanitize();
        string json = JsonSerializer.Serialize(clean, JsonOptions);
        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return $"{Prefix}{b64}";
    }

    public static bool TryImport(string? code, out IslandThemeProfile? profile, out string? error)
    {
        profile = null;
        error = null;

        if (string.IsNullOrWhiteSpace(code))
        {
            error = "Theme code is empty.";
            return false;
        }

        string trimmed = code.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Theme code must start with '{Prefix}'.";
            return false;
        }

        string payload = trimmed[Prefix.Length..].Trim()
            .Replace('-', '+')
            .Replace('_', '/');
        int mod = payload.Length % 4;
        if (mod == 2) payload += "==";
        else if (mod == 3) payload += "=";
        else if (mod == 1)
        {
            error = "Malformed Base64 theme payload.";
            return false;
        }

        try
        {
            byte[] bytes = Convert.FromBase64String(payload);
            string json = Encoding.UTF8.GetString(bytes);
            IslandThemeProfile? parsed = JsonSerializer.Deserialize<IslandThemeProfile>(json, JsonOptions);
            if (parsed is null)
            {
                error = "Could not parse theme JSON.";
                return false;
            }

            profile = parsed.Sanitize();
            return true;
        }
        catch (Exception ex)
        {
            error = $"Invalid theme code: {ex.Message}";
            return false;
        }
    }
}
