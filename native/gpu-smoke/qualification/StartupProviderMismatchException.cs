using System;

namespace KhaozEngine.Gpu.Qualification;

/// <summary>The reason a provider failed qualification.</summary>
public enum StartupProviderRefusal
{
    /// <summary>The registered provider object differs from the qualification candidate.</summary>
    WrongProvider = 0,
}

/// <summary>The requested backend slot does not contain the expected qualification provider.</summary>
public sealed class StartupProviderMismatchException(StartupProviderRefusal reason, string pin, Type expectedType, Type actualType)
    : InvalidOperationException("Qualification did not start with its registered provider object.")
{
    /// <summary>The rule that refused qualification.</summary>
    public StartupProviderRefusal Reason { get; } = reason;

    /// <summary>The requested backend pin.</summary>
    public string Pin { get; } = pin;

    /// <summary>The expected provider type's full name.</summary>
    public string ExpectedProvider { get; } = expectedType.FullName!;

    /// <summary>The actual provider type's full name.</summary>
    public string ActualProvider { get; } = actualType.FullName!;
}
