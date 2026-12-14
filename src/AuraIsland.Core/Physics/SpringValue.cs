namespace AuraIsland.Core.Physics;

/// <summary>
/// Configuration parameters for a second-order spring-damper system.
/// Critical damping occurs when Damping == 2 * Sqrt(Stiffness * Mass).
/// </summary>
public readonly record struct SpringConfig(double Stiffness, double Damping, double Mass = 1.0)
{
    /// <summary>
    /// Computes the damping ratio (zeta). zeta == 1 is critically damped.
    /// </summary>
    public double DampingRatio => Damping / (2.0 * Math.Sqrt(Stiffness * Mass));

    /// <summary>
    /// Creates a critically damped spring from stiffness and mass.
    /// </summary>
    public static SpringConfig CriticallyDamped(double stiffness, double mass = 1.0) =>
        new(stiffness, 2.0 * Math.Sqrt(stiffness * mass), mass);

    /// <summary>
    /// Snappy, critically damped preset for responsive pill size transitions.
    /// </summary>
    public static SpringConfig Snappy => CriticallyDamped(360.0, 1.0);

    /// <summary>
    /// Fluid, slightly underdamped preset for organic Dynamic Island bounce.
    /// </summary>
    public static SpringConfig Fluid => new(280.0, 28.0, 1.0);

    /// <summary>
    /// Soft, compliant spring for cursor-proximity ferrofluid edge stretching.
    /// </summary>
    public static SpringConfig Ferrofluid => CriticallyDamped(210.0, 1.0);

    /// <summary>
    /// Fast opacity fade preset.
    /// </summary>
    public static SpringConfig FastFade => CriticallyDamped(480.0, 1.0);
}

/// <summary>
/// Numerically stable, sub-stepped second-order spring-damper scalar value.
/// Automatically settles to target so the host can drop to 0fps when idle.
/// </summary>
public sealed class SpringValue
{
    private const double MaxSubStepSeconds = 1.0 / 240.0;

    public double Value { get; private set; }
    public double Target { get; set; }
    public double Velocity { get; private set; }
    public SpringConfig Config { get; set; }

    public SpringValue(double initialValue, SpringConfig? config = null)
    {
        Value = initialValue;
        Target = initialValue;
        Velocity = 0.0;
        Config = config ?? SpringConfig.Fluid;
    }

    /// <summary>
    /// Immediately snaps the spring to the specified value with zero velocity.
    /// </summary>
    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0.0;
    }

    /// <summary>
    /// Advances the spring simulation by <paramref name="dtSeconds"/>.
    /// Returns true if the spring is still moving; false once settled.
    /// </summary>
    public bool Step(double dtSeconds, double positionEpsilon = 0.05, double velocityEpsilon = 0.05)
    {
        if (dtSeconds <= 0.0)
        {
            return !IsSettled(positionEpsilon, velocityEpsilon);
        }

        // Clamp large frame spikes (e.g., monitor wake or debugger break) to avoid instability.
        double remaining = Math.Min(dtSeconds, 0.1);
        double stiffness = Math.Max(1.0, Config.Stiffness);
        double damping = Math.Max(0.1, Config.Damping);
        double mass = Math.Max(0.01, Config.Mass);

        while (remaining > 0.0)
        {
            double h = Math.Min(remaining, MaxSubStepSeconds);
            double displacement = Value - Target;
            double springForce = -stiffness * displacement;
            double dampingForce = -damping * Velocity;
            double acceleration = (springForce + dampingForce) / mass;

            // Semi-implicit Euler integration (symplectic) preserves energy stability.
            Velocity += acceleration * h;
            Value += Velocity * h;
            remaining -= h;
        }

        if (IsSettled(positionEpsilon, velocityEpsilon))
        {
            Value = Target;
            Velocity = 0.0;
            return false;
        }

        return true;
    }

    public bool IsSettled(double positionEpsilon = 0.05, double velocityEpsilon = 0.05) =>
        Math.Abs(Value - Target) <= positionEpsilon && Math.Abs(Velocity) <= velocityEpsilon;
}
