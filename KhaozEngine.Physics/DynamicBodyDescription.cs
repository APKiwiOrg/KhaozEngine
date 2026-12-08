using System.Numerics;

namespace KhaozEngine.Physics;

/// <summary>Mass, sleep policy and initial velocities for an authoritative physics body.</summary>
public readonly record struct DynamicBodyDescription
{
    /// <summary>Body mass in kilograms. The backend computes the inertia tensor from the shape and this
    /// mass. Values &lt;= 0 mean an infinite-mass (kinematic) body: gravity and collisions do not move it,
    /// but it still travels along <see cref="LinearVelocity"/>/<see cref="AngularVelocity"/>. A kinematic body
    /// never sleeps (the backend forces this, ignoring <see cref="SleepThreshold"/> for kinematics), so a body
    /// coasting on a constant velocity through empty space keeps moving instead of falling asleep mid-flight and
    /// silently stopping.</summary>
    public float Mass { get; init; }

    /// <summary>Initial linear velocity in metres/second (world space). Default: zero.</summary>
    public Vector3 LinearVelocity { get; init; }

    /// <summary>Initial angular velocity in radians/second (world space). Default: zero.</summary>
    public Vector3 AngularVelocity { get; init; }

    /// <summary>The velocity-squared magnitude below which the backend may put the body to sleep once it
    /// has settled. Negative keeps the backend default; zero disables sleeping (the body never sleeps).
    /// Ignored for kinematic (<see cref="Mass"/> &lt;= 0) bodies, which the backend forces to never sleep so
    /// they cannot stop coasting mid-flight.</summary>
    public float SleepThreshold { get; init; }

    /// <summary>A dynamic body of the given <paramref name="mass"/> at rest, backend-default sleeping.</summary>
    public DynamicBodyDescription(float mass)
    {
        Mass = mass;
        LinearVelocity = Vector3.Zero;
        AngularVelocity = Vector3.Zero;
        SleepThreshold = -1f;
    }

    /// <summary>A dynamic body of the given <paramref name="mass"/> at rest, backend-default sleeping.</summary>
    public static DynamicBodyDescription WithMass(float mass) => new(mass);
}
