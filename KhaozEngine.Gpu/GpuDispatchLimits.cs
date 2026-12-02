using System;

namespace KhaozEngine.Gpu;

internal readonly record struct GpuDispatchLimits(uint X, uint Y, uint Z)
{
    internal static readonly GpuDispatchLimits FullUIntRange = new(uint.MaxValue, uint.MaxValue, uint.MaxValue);

    internal void Validate(uint groupCountX, uint groupCountY, uint groupCountZ)
    {
        RequireAxis(groupCountX, X, 0);
        RequireAxis(groupCountY, Y, 1);
        RequireAxis(groupCountZ, Z, 2);
    }

    static void RequireAxis(uint count, uint limit, uint axis)
    {
        if (count > limit)
            throw CreateRefusal(axis, count, "The dispatch group count exceeds the axis limit.");
    }

    internal static ArgumentOutOfRangeException CreateRefusal(uint axis, uint count, string message)
        => new(axis switch
        {
            0 => "groupCountX",
            1 => "groupCountY",
            2 => "groupCountZ",
            _ => null,
        }, count, message);
}
