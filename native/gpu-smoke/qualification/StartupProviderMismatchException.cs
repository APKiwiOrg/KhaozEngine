using System;

namespace KhaozEngine.Gpu.Qualification;

internal sealed class StartupProviderMismatchException(string pin, Type expectedType, Type actualType)
    : InvalidOperationException("Qualification did not start with its registered provider object.")
{
    internal string Pin { get; } = pin;
    internal string ExpectedProvider { get; } = expectedType.FullName!;
    internal string ActualProvider { get; } = actualType.FullName!;
}
