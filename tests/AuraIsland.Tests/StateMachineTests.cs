using AuraIsland.Core.Events;
using AuraIsland.Core.State;
using Xunit;

namespace AuraIsland.Tests;

public sealed class StateMachineTests
{
    [Fact]
    public void PointerProximity_TransitionsIdleToHoverPeekAndBack()
    {
        var bus = new EventBus();
        var sm = new IslandStateMachine(bus);
        var observed = new List<IslandState>();
        using var sub = bus.Subscribe<IslandStateChangedEvent>(e => observed.Add(e.NewState));

        Assert.Equal(IslandState.Idle, sm.CurrentState);

        sm.OnPointerProximityChanged(isInside: false, isNearby: true);
        Assert.Equal(IslandState.HoverPeek, sm.CurrentState);

        sm.OnPointerProximityChanged(isInside: false, isNearby: false);
        Assert.Equal(IslandState.Idle, sm.CurrentState);

        Assert.Equal([IslandState.HoverPeek, IslandState.Idle], observed);
    }

    [Fact]
    public void LiveActivity_AutoExpiresWhenPointerNotInside()
    {
        var bus = new EventBus();
        var sm = new IslandStateMachine(bus);
        var start = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

        sm.TriggerLiveActivity("media", TimeSpan.FromSeconds(3), start);
        Assert.Equal(IslandState.LiveActivity, sm.CurrentState);

        Assert.False(sm.Tick(start.AddSeconds(2)));
        Assert.Equal(IslandState.LiveActivity, sm.CurrentState);

        Assert.True(sm.Tick(start.AddSeconds(3.1)));
        Assert.Equal(IslandState.Idle, sm.CurrentState);
    }

    [Fact]
    public void FullscreenSuppression_HidesAndRestoresIdle()
    {
        var bus = new EventBus();
        var sm = new IslandStateMachine(bus);

        sm.Expand("media");
        Assert.Equal(IslandState.Expanded, sm.CurrentState);

        sm.SetFullscreenSuppressed(true, "Cyberpunk2077");
        Assert.Equal(IslandState.Hidden, sm.CurrentState);

        sm.SetFullscreenSuppressed(false);
        Assert.Equal(IslandState.Idle, sm.CurrentState);
    }

    [Fact]
    public void ForceIdleCollapse_SkipsHoverPeekAndSuppressesImmediateBounce()
    {
        var bus = new EventBus();
        var sm = new IslandStateMachine(bus);

        sm.OnPointerProximityChanged(isInside: true, isNearby: true);
        sm.Expand("file-shelf");
        Assert.Equal(IslandState.Expanded, sm.CurrentState);

        sm.Collapse(forceIdle: true);
        Assert.Equal(IslandState.Idle, sm.CurrentState);

        // Immediate proximity tick while collapsing animation shrinks should stay Idle
        sm.OnPointerProximityChanged(isInside: true, isNearby: true);
        Assert.Equal(IslandState.Idle, sm.CurrentState);
    }
}
