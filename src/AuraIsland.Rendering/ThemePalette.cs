using AuraIsland.Core.Models;
using AuraIsland.Core.State;
using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Theme-aware semantic color palette ensuring crisp contrast across Liquid Glass,
/// Pitch Black OLED, Frosted Light, Cyber Neon, Warm Mocha, and custom aura-theme codes.
/// </summary>
public readonly record struct ThemePalette(
    bool IsLight,
    SKColor PrimaryText,
    SKColor SecondaryText,
    SKColor CardBackground,
    SKColor SubtleSurface,
    SKColor TrackBackground,
    SKColor ButtonBackground,
    SKColor Divider,
    SKColor Accent)
{
    public static ThemePalette Resolve(IslandThemeMode mode, IslandThemeProfile? profile, RgbColor accent)
    {
        bool isLight = mode == IslandThemeMode.FrostedLight;
        if (profile is not null && IslandThemeProfile.TryParseHexRgb(profile.BackgroundHex, out RgbColor bg))
        {
            double lum = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) / 255.0;
            isLight = lum > 0.56;
        }

        var skAccent = new SKColor(accent.R, accent.G, accent.B);
        if (isLight)
        {
            return new ThemePalette(
                IsLight: true,
                PrimaryText: new SKColor(15, 23, 42),
                SecondaryText: new SKColor(71, 85, 105),
                CardBackground: new SKColor(15, 23, 42, 16),
                SubtleSurface: new SKColor(15, 23, 42, 24),
                TrackBackground: new SKColor(15, 23, 42, 32),
                ButtonBackground: new SKColor(15, 23, 42, 22),
                Divider: new SKColor(15, 23, 42, 22),
                Accent: skAccent);
        }

        return new ThemePalette(
            IsLight: false,
            PrimaryText: new SKColor(246, 248, 255),
            SecondaryText: new SKColor(164, 172, 192),
            CardBackground: new SKColor(255, 255, 255, 16),
            SubtleSurface: new SKColor(255, 255, 255, 24),
            TrackBackground: new SKColor(255, 255, 255, 38),
            ButtonBackground: new SKColor(255, 255, 255, 28),
            Divider: new SKColor(255, 255, 255, 20),
            Accent: skAccent);
    }
}
