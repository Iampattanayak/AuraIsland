using AuraIsland.Core.Physics;
using Xunit;

namespace AuraIsland.Tests;

public sealed class SpringPhysicsTests
{
    [Fact]
    public void CriticallyDampedSpring_ConvergesWithoutOvershootAndSettles()
    {
        var spring = new SpringValue(200.0, SpringConfig.CriticallyDamped(360.0))
        {
            Target = 440.0
        };

        bool stillMoving = true;
        for (int i = 0; i < 240; i++)
        {
            stillMoving = spring.Step(1.0 / 120.0);
            Assert.True(spring.Value <= 440.05, $"Critically damped spring overshot to {spring.Value}");
            if (!stillMoving)
            {
                break;
            }
        }

        Assert.False(stillMoving);
        Assert.Equal(440.0, spring.Value);
        Assert.Equal(0.0, spring.Velocity);
    }

    [Fact]
    public void SpringPhysicsEngine_RemainsStableOnLargeFrameSpike()
    {
        var engine = new SpringPhysicsEngine(new PillTarget(200, 34, 17, 0.96));
        engine.SetTarget(new PillTarget(446, 178, 28, 0.99));

        // Simulate a 250ms stall (clamped internally and sub-stepped at 240Hz)
        bool active = engine.Step(0.25);
        Assert.True(active);
        Assert.False(double.IsNaN(engine.Current.Width));
        Assert.InRange(engine.Current.Width, 180.0, 500.0);

        for (int i = 0; i < 300; i++)
        {
            if (!engine.Step(1.0 / 120.0))
            {
                break;
            }
        }

        Assert.False(engine.IsAnimating);
        Assert.Equal(446.0, engine.Current.Width, precision: 2);
        Assert.Equal(178.0, engine.Current.Height, precision: 2);
    }
}
