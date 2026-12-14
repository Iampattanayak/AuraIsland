using AuraIsland.Core.Models;
using AuraIsland.Core.Physics;
using AuraIsland.Rendering;
using SkiaSharp;
using Xunit;

namespace AuraIsland.Tests;

public sealed class PolishPass1Tests
{
    [Fact]
    public void FerrofluidProximity_PullsWithin60PxMax4PxAndSettlesToIdle()
    {
        var pill = new SKRect(180, 8, 394, 42);

        // Outside 60px -> zero pull
        var far = LiquidGlassRenderer.ComputeFerrofluidPull(pill, cursorX: 394 + 65, cursorY: 25);
        Assert.False(far.IsNearby);
        Assert.Equal(0.0, far.StretchX);
        Assert.Equal(0.0, far.StretchY);

        // Within 60px -> non-zero pull capped at 4px
        var near = LiquidGlassRenderer.ComputeFerrofluidPull(pill, cursorX: 394 + 20, cursorY: 36);
        Assert.True(near.IsNearby);
        Assert.InRange(near.StretchX, 0.1, 4.0);
        Assert.InRange(near.StretchY, 0.0, 4.0);

        // Spring engine settles to IsAnimating == false (0fps sleep) after leaving 60px
        var engine = new SpringPhysicsEngine(new PillTarget(214, 34, 17, 0.96));
        Assert.True(engine.SetFerrofluidPull(near.OffsetX, near.OffsetY, near.StretchX, near.StretchY));
        Assert.False(engine.SetFerrofluidPull(near.OffsetX, near.OffsetY, near.StretchX, near.StretchY));

        Assert.True(engine.SetFerrofluidPull(0.0, 0.0, 0.0, 0.0));
        for (int i = 0; i < 360; i++)
        {
            if (!engine.Step(1.0 / 120.0))
            {
                break;
            }
        }

        Assert.False(engine.IsAnimating);
        Assert.Equal(0.0, engine.Current.StretchX);
        Assert.Equal(0.0, engine.Current.StretchY);
    }

    [Fact]
    public void FerrofluidBezierPath_BuildsValidClosedSilhouetteWithinMaxBulge()
    {
        var rect = new SKRect(100, 10, 320, 44);
        var snap = new PillSnapshot(220, 34, 17, 0.98, 1.2, 0.8, 3.8, 2.5);

        using SKPath path = LiquidGlassRenderer.CreateFerrofluidPillPath(rect, 17f, snap);
        SKRect tightBounds = path.TightBounds;

        Assert.False(path.IsEmpty);
        Assert.True(tightBounds.Right > rect.Right);
        Assert.True(tightBounds.Right <= rect.Right + 4.1f);
        Assert.True(tightBounds.Bottom > rect.Bottom);
        Assert.True(tightBounds.Bottom <= rect.Bottom + 4.1f);
    }

    [Fact]
    public void ColorLerp_AndStaggerReveal_ReachExactEndpoints()
    {
        var from = new RgbColor(20, 40, 200);
        var to = new RgbColor(240, 100, 40);

        RgbColor mid = LiquidGlassRenderer.LerpColor(from, to, 0.5);
        RgbColor end = LiquidGlassRenderer.LerpColor(from, to, 1.0);

        Assert.InRange(mid.R, 100, 239);
        Assert.Equal(to, end);

        var (alpha0, offset0) = SkiaMicroInteractionHelper.ComputeStaggerLayer(0f, 1, 3);
        var (alpha1, offset1) = SkiaMicroInteractionHelper.ComputeStaggerLayer(1f, 1, 3);
        Assert.Equal(0f, alpha0);
        Assert.Equal(6f, offset0);
        Assert.Equal(1f, alpha1);
        Assert.Equal(0f, offset1);
    }
}
