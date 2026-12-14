using AuraIsland.Core.Physics;
using AuraIsland.Core.State;

namespace AuraIsland.Core.Modules;

/// <summary>
/// Interaction actions emitted by modules when the user clicks or scrolls on the island.
/// </summary>
public readonly record struct ModuleInteractionResult(
    bool Handled,
    bool RequestCollapse = false,
    bool RequestExpand = false,
    bool RequestRedraw = true);

/// <summary>
/// Core plugin contract implemented by every Aura Island pill/widget module.
/// Modules encapsulate both state/interactions and expose a renderer id or adapter.
/// </summary>
public interface IIslandModule
{
    /// <summary>
    /// Unique stable identifier for the module (e.g., "media", "system-hud").
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Human-readable display name.
    /// </summary>
    string DisplayName { get; }

    /// <summary>
    /// Higher priority modules win the Idle/Expanded slot when multiple are active.
    /// </summary>
    int Priority { get; }

    /// <summary>
    /// Whether this module currently has meaningful content to display in the island.
    /// </summary>
    bool HasActiveContent { get; }

    /// <summary>
    /// Whether the module is enabled in user settings.
    /// </summary>
    bool IsEnabled { get; set; }

    /// <summary>
    /// Initializes module subscriptions and background watchers.
    /// </summary>
    Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the preferred pill size for the given island state, or null to use default dimensions.
    /// </summary>
    PillTarget? GetPreferredTarget(IslandState state);

    /// <summary>
    /// Called when the island transitions states.
    /// </summary>
    void OnStateChanged(IslandState previousState, IslandState newState);

    /// <summary>
    /// Handles a pointer click inside pill-local DIP coordinates (0,0 = top-left of current pill).
    /// </summary>
    ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state);

    /// <summary>
    /// Handles a secondary (right) click inside pill-local DIP coordinates.
    /// </summary>
    ModuleInteractionResult OnSecondaryPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    /// <summary>
    /// Handles pointer hover movement inside pill-local DIP coordinates.
    /// </summary>
    ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state);

    /// <summary>
    /// Handles mouse wheel delta inside pill-local DIP coordinates.
    /// </summary>
    ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state);
}
