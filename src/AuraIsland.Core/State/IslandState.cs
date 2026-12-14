namespace AuraIsland.Core.State;

/// <summary>
/// Represents the discrete visual and interaction states of the Aura Island pill.
/// </summary>
public enum IslandState
{
    /// <summary>
    /// Suppressed during fullscreen games/videos (hidden or 1px translucent strip).
    /// </summary>
    Hidden = 0,

    /// <summary>
    /// Default compact pill anchored at the top-center of the monitor.
    /// </summary>
    Idle = 1,

    /// <summary>
    /// Cursor proximity state exhibiting subtle ferrofluid edge stretch and quick glance info.
    /// </summary>
    HoverPeek = 2,

    /// <summary>
    /// Full interactive panel showing active module controls, visualizer, and lyrics.
    /// </summary>
    Expanded = 3,

    /// <summary>
    /// Auto-expanding transient notification card (track change, OSD, agent alert).
    /// </summary>
    LiveActivity = 4
}

/// <summary>
/// Behavior when a fullscreen exclusive or borderless application is detected.
/// </summary>
public enum FullscreenBehavior
{
    HideCompletely = 0,
    TranslucentStrip = 1
}

/// <summary>
/// Supported visual themes for the island glass renderer.
/// </summary>
public enum IslandThemeMode
{
    LiquidGlass = 0,
    PitchBlack = 1,
    FrostedLight = 2
}
