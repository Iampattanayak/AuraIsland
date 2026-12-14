using AuraIsland.Core.Events;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;

namespace AuraIsland.Core.State;

/// <summary>
/// Deterministic state machine governing Aura Island transitions:
/// Hidden <-> Idle <-> HoverPeek <-> Expanded <-> LiveActivity.
/// </summary>
public sealed class IslandStateMachine
{
    private readonly IEventBus _eventBus;
    private readonly object _sync = new();

    private IslandState _state = IslandState.Idle;
    private IslandState _preFullscreenState = IslandState.Idle;
    private string? _activeModuleId;
    private DateTimeOffset? _liveActivityExpiresAt;
    private DateTimeOffset _suppressHoverUntilUtc = DateTimeOffset.MinValue;
    private bool _isFullscreenSuppressed;
    private bool _isPointerInside;
    private bool _isPointerNearby;

    public IslandStateMachine(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    public IslandState CurrentState
    {
        get { lock (_sync) return _state; }
    }

    public string? ActiveModuleId
    {
        get { lock (_sync) return _activeModuleId; }
    }

    public bool IsFullscreenSuppressed
    {
        get { lock (_sync) return _isFullscreenSuppressed; }
    }

    public bool IsPointerInside
    {
        get { lock (_sync) return _isPointerInside; }
    }

    /// <summary>
    /// Computes default pill geometry for a given state when no module overrides it.
    /// </summary>
    public static PillTarget GetDefaultTarget(
        IslandState state,
        FullscreenBehavior fullscreenBehavior = FullscreenBehavior.TranslucentStrip,
        bool showGameHudInFullscreen = false) => state switch
    {
        IslandState.Hidden => fullscreenBehavior == FullscreenBehavior.TranslucentStrip
            ? (showGameHudInFullscreen ? new PillTarget(252, 24, 12, 0.74) : new PillTarget(132, 2, 1, 0.22))
            : new PillTarget(132, 2, 1, 0.0),
        IslandState.Idle => new PillTarget(214, 34, 17, 0.96),
        IslandState.HoverPeek => new PillTarget(244, 40, 20, 0.98),
        IslandState.Expanded => new PillTarget(440, 172, 28, 0.99),
        IslandState.LiveActivity => new PillTarget(356, 66, 24, 0.99),
        _ => new PillTarget(214, 34, 17, 0.96)
    };

    public void SetActiveModule(string? moduleId)
    {
        lock (_sync)
        {
            _activeModuleId = moduleId;
        }
    }

    public void SetFullscreenSuppressed(bool suppressed, string? processName = null)
    {
        IslandState? changedFrom = null;
        IslandState changedTo = IslandState.Idle;
        string? moduleId = null;

        lock (_sync)
        {
            if (_isFullscreenSuppressed == suppressed)
            {
                return;
            }

            _isFullscreenSuppressed = suppressed;

            if (suppressed)
            {
                _preFullscreenState = _state == IslandState.Hidden ? IslandState.Idle : _state;
                if (_state != IslandState.Hidden)
                {
                    changedFrom = _state;
                    _state = IslandState.Hidden;
                    changedTo = _state;
                    moduleId = _activeModuleId;
                }
            }
            else if (_state == IslandState.Hidden)
            {
                changedFrom = _state;
                _state = _isPointerInside ? IslandState.HoverPeek :
                    (_preFullscreenState == IslandState.Expanded ? IslandState.Idle : _preFullscreenState);
                changedTo = _state;
                moduleId = _activeModuleId;
            }
        }

        if (changedFrom is { } prev)
        {
            _eventBus.Publish(new IslandStateChangedEvent(prev, changedTo, moduleId, DateTimeOffset.UtcNow));
        }
    }

    public void OnPointerProximityChanged(bool isInside, bool isNearby)
    {
        IslandState? changedFrom = null;
        IslandState changedTo = IslandState.Idle;
        string? moduleId = null;

        lock (_sync)
        {
            _isPointerInside = isInside;
            _isPointerNearby = isNearby;

            if (_isFullscreenSuppressed)
            {
                return;
            }

            if (_state == IslandState.Idle && (isInside || isNearby))
            {
                if (DateTimeOffset.UtcNow >= _suppressHoverUntilUtc)
                {
                    changedFrom = _state;
                    _state = IslandState.HoverPeek;
                    changedTo = _state;
                    moduleId = _activeModuleId;
                }
            }
            else if (_state == IslandState.HoverPeek && !isInside && !isNearby)
            {
                changedFrom = _state;
                _state = IslandState.Idle;
                changedTo = _state;
                moduleId = _activeModuleId;
            }
        }

        if (changedFrom is { } prev)
        {
            _eventBus.Publish(new IslandStateChangedEvent(prev, changedTo, moduleId, DateTimeOffset.UtcNow));
        }
    }

    public void ToggleExpanded()
    {
        IslandState? changedFrom = null;
        IslandState changedTo = IslandState.Idle;
        string? moduleId = null;

        lock (_sync)
        {
            if (_isFullscreenSuppressed)
            {
                return;
            }

            changedFrom = _state;
            _liveActivityExpiresAt = null;
            _state = _state == IslandState.Expanded
                ? (_isPointerInside || _isPointerNearby ? IslandState.HoverPeek : IslandState.Idle)
                : IslandState.Expanded;
            changedTo = _state;
            moduleId = _activeModuleId;
        }

        if (changedFrom is { } prev && prev != changedTo)
        {
            _eventBus.Publish(new IslandStateChangedEvent(prev, changedTo, moduleId, DateTimeOffset.UtcNow));
        }
    }

    public void Expand(string? moduleId = null)
    {
        TransitionTo(IslandState.Expanded, moduleId, clearLiveActivity: true);
    }

    public void Collapse(bool forceIdle = false)
    {
        IslandState target;
        lock (_sync)
        {
            if (_isFullscreenSuppressed)
            {
                return;
            }
            if (forceIdle)
            {
                _suppressHoverUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(450);
            }
            target = (!forceIdle && (_isPointerInside || _isPointerNearby))
                ? IslandState.HoverPeek
                : IslandState.Idle;
        }
        TransitionTo(target, clearLiveActivity: true);
    }

    public void TriggerLiveActivity(string moduleId, TimeSpan duration, DateTimeOffset? now = null)
    {
        DateTimeOffset currentTime = now ?? DateTimeOffset.UtcNow;
        IslandState? changedFrom = null;
        IslandState changedTo = IslandState.LiveActivity;
        bool moduleChanged = false;

        lock (_sync)
        {
            if (_isFullscreenSuppressed || _state == IslandState.Expanded)
            {
                return;
            }

            moduleChanged = !string.Equals(_activeModuleId, moduleId, StringComparison.OrdinalIgnoreCase);
            _activeModuleId = moduleId;
            _liveActivityExpiresAt = currentTime + duration;
            if (_state != IslandState.LiveActivity)
            {
                changedFrom = _state;
                _state = IslandState.LiveActivity;
                changedTo = _state;
            }
        }

        if (changedFrom is { } prev)
        {
            _eventBus.Publish(new IslandStateChangedEvent(prev, changedTo, moduleId, currentTime));
        }
        else if (moduleChanged)
        {
            _eventBus.Publish(new IslandStateChangedEvent(IslandState.LiveActivity, IslandState.LiveActivity, moduleId, currentTime));
        }
    }

    /// <summary>
    /// Evaluates whether an active LiveActivity card has expired and should return to Idle/HoverPeek.
    /// </summary>
    public bool Tick(DateTimeOffset now)
    {
        IslandState? changedFrom = null;
        IslandState changedTo = IslandState.Idle;
        string? moduleId = null;

        lock (_sync)
        {
            if (_state == IslandState.LiveActivity &&
                _liveActivityExpiresAt is { } expires &&
                now >= expires &&
                !_isPointerInside)
            {
                _liveActivityExpiresAt = null;
                changedFrom = _state;
                _state = _isPointerNearby ? IslandState.HoverPeek : IslandState.Idle;
                changedTo = _state;
                moduleId = _activeModuleId;
            }
        }

        if (changedFrom is { } prev)
        {
            _eventBus.Publish(new IslandStateChangedEvent(prev, changedTo, moduleId, now));
            return true;
        }

        return false;
    }

    private void TransitionTo(IslandState target, string? moduleId = null, bool clearLiveActivity = false)
    {
        IslandState? changedFrom = null;
        string? activeModule;

        lock (_sync)
        {
            if (_isFullscreenSuppressed && target != IslandState.Hidden)
            {
                return;
            }

            if (moduleId is not null)
            {
                _activeModuleId = moduleId;
            }
            if (clearLiveActivity)
            {
                _liveActivityExpiresAt = null;
            }

            if (_state != target)
            {
                changedFrom = _state;
                _state = target;
            }
            activeModule = _activeModuleId;
        }

        if (changedFrom is { } prev)
        {
            _eventBus.Publish(new IslandStateChangedEvent(prev, target, activeModule, DateTimeOffset.UtcNow));
        }
    }
}
