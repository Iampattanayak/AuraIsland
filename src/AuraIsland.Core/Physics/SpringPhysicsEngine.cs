namespace AuraIsland.Core.Physics;

/// <summary>
/// Target dimensions and visual parameters for the pill geometry.
/// </summary>
public readonly record struct PillTarget(
    double Width,
    double Height,
    double CornerRadius,
    double Opacity,
    double OffsetX = 0.0,
    double OffsetY = 0.0,
    double StretchX = 0.0,
    double StretchY = 0.0);

/// <summary>
/// Snapshot of the current interpolated pill geometry for rendering and hit-testing.
/// </summary>
public readonly record struct PillSnapshot(
    double Width,
    double Height,
    double CornerRadius,
    double Opacity,
    double OffsetX,
    double OffsetY,
    double StretchX,
    double StretchY);

/// <summary>
/// Coupled multi-axis spring-damper engine driving the Aura Island pill geometry at up to 120fps.
/// Reports whether any axis is active so the renderer can sleep at 0fps when settled.
/// </summary>
public sealed class SpringPhysicsEngine
{
    private readonly SpringValue _width;
    private readonly SpringValue _height;
    private readonly SpringValue _cornerRadius;
    private readonly SpringValue _opacity;
    private readonly SpringValue _offsetX;
    private readonly SpringValue _offsetY;
    private readonly SpringValue _stretchX;
    private readonly SpringValue _stretchY;

    public SpringPhysicsEngine(PillTarget initialTarget)
    {
        _width = new SpringValue(initialTarget.Width, SpringConfig.Fluid);
        _height = new SpringValue(initialTarget.Height, SpringConfig.Fluid);
        _cornerRadius = new SpringValue(initialTarget.CornerRadius, SpringConfig.Snappy);
        _opacity = new SpringValue(initialTarget.Opacity, SpringConfig.FastFade);
        _offsetX = new SpringValue(initialTarget.OffsetX, SpringConfig.Ferrofluid);
        _offsetY = new SpringValue(initialTarget.OffsetY, SpringConfig.Ferrofluid);
        _stretchX = new SpringValue(initialTarget.StretchX, SpringConfig.Ferrofluid);
        _stretchY = new SpringValue(initialTarget.StretchY, SpringConfig.Ferrofluid);
    }

    public bool IsAnimating { get; private set; }

    public PillSnapshot Current => new(
        Math.Max(1.0, _width.Value),
        Math.Max(1.0, _height.Value),
        Math.Max(0.5, _cornerRadius.Value),
        Math.Clamp(_opacity.Value, 0.0, 1.0),
        _offsetX.Value,
        _offsetY.Value,
        _stretchX.Value,
        _stretchY.Value);

    public void SetTarget(PillTarget target)
    {
        _width.Target = target.Width;
        _height.Target = target.Height;
        _cornerRadius.Target = target.CornerRadius;
        _opacity.Target = target.Opacity;
        _offsetX.Target = target.OffsetX;
        _offsetY.Target = target.OffsetY;
        _stretchX.Target = target.StretchX;
        _stretchY.Target = target.StretchY;
        IsAnimating = true;
    }

    public bool SetFerrofluidPull(double offsetX, double offsetY, double stretchX, double stretchY)
    {
        bool changed =
            Math.Abs(_offsetX.Target - offsetX) > 0.01 ||
            Math.Abs(_offsetY.Target - offsetY) > 0.01 ||
            Math.Abs(_stretchX.Target - stretchX) > 0.01 ||
            Math.Abs(_stretchY.Target - stretchY) > 0.01;

        if (!changed)
        {
            return false;
        }

        _offsetX.Target = offsetX;
        _offsetY.Target = offsetY;
        _stretchX.Target = stretchX;
        _stretchY.Target = stretchY;
        IsAnimating = true;
        return true;
    }

    public void Snap(PillTarget target)
    {
        _width.Snap(target.Width);
        _height.Snap(target.Height);
        _cornerRadius.Snap(target.CornerRadius);
        _opacity.Snap(target.Opacity);
        _offsetX.Snap(target.OffsetX);
        _offsetY.Snap(target.OffsetY);
        _stretchX.Snap(target.StretchX);
        _stretchY.Snap(target.StretchY);
        IsAnimating = false;
    }

    public void ConfigureMotion(SpringConfig sizeConfig, SpringConfig? ferrofluidConfig = null)
    {
        _width.Config = sizeConfig;
        _height.Config = sizeConfig;
        if (ferrofluidConfig is { } ferro)
        {
            _offsetX.Config = ferro;
            _offsetY.Config = ferro;
            _stretchX.Config = ferro;
            _stretchY.Config = ferro;
        }
    }

    /// <summary>
    /// Steps all geometry springs by <paramref name="dtSeconds"/>.
    /// Returns true if further animation frames are needed; false when all springs have settled.
    /// </summary>
    public bool Step(double dtSeconds)
    {
        bool active = false;
        active |= _width.Step(dtSeconds, 0.05, 0.05);
        active |= _height.Step(dtSeconds, 0.05, 0.05);
        active |= _cornerRadius.Step(dtSeconds, 0.05, 0.05);
        active |= _opacity.Step(dtSeconds, 0.003, 0.005);
        active |= _offsetX.Step(dtSeconds, 0.03, 0.03);
        active |= _offsetY.Step(dtSeconds, 0.03, 0.03);
        active |= _stretchX.Step(dtSeconds, 0.03, 0.03);
        active |= _stretchY.Step(dtSeconds, 0.03, 0.03);

        IsAnimating = active;
        return active;
    }
}
