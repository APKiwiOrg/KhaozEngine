using System;

namespace KhaozEngine.Physics.Jolt;

internal enum JoltFootprintLoanRefusal { PooledWorkspace, AlreadyBorrowed }

internal sealed class JoltFootprintLoanException(JoltFootprintLoanRefusal reason)
    : InvalidOperationException("The supplied footprint loan cannot be borrowed.")
{
    internal JoltFootprintLoanRefusal Reason { get; } = reason;
}
