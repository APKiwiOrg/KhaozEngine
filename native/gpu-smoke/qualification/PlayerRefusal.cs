using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.Qualification;

/// <summary>The rule that ended a packed player run.</summary>
public enum PlayerRefusal
{
    Arguments, Manifest, Package, RuntimeFile, ManagedLoad, NativeLoad, WrongProvider, Fallback, TestLoader,
    ForcedIcd, SoftwareAdapter, HostedProfile, Startup, MissingRoom, MissingCapture, CaptureFailed,
    MissingPresent, DisplayTransition, DeviceLoss, Validation, Close, Platform, FeatureFloor, SceneContent, WindowHost,
    WindowVariableSet, WindowVariableMismatch, EngineVariableSet, AdapterKey, DriverUuid, InstanceFeatures, DriverVersion,
}

/// <summary>A packed player run that cannot count.</summary>
public sealed class PlayerException(PlayerRefusal reason, string subject, Exception? cause = null)
    : InvalidOperationException(subject, cause)
{
    /// <summary>The rule that ended the run.</summary>
    public PlayerRefusal Reason { get; } = reason;

    /// <summary>The value that broke the rule.</summary>
    public string Subject { get; } = subject;

    /// <summary>The environment variables that broke the rule.</summary>
    public IReadOnlyList<string> Variables { get; init; } = [];

    /// <summary>The value the rule wanted, when there is exactly one.</summary>
    public string? Expected { get; init; }
}
