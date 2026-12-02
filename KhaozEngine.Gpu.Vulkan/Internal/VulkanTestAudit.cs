using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal enum VulkanTestPurpose
{
    Suite,
    SupportProbe,
    ValidationFixture,
    ExpectedValidationError,
    ExpectedCreationRefusal,
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void VulkanAuditSetContext(int purpose, int mode, long session);

internal static class VulkanTestAudit
{
    [ThreadStatic]
    static Context _context;

    static readonly AsyncLocal<string?> CurrentTest = new();

    internal static string? TestMethod
    {
        get => CurrentTest.Value;
        set => CurrentTest.Value = value;
    }

    internal static VulkanAuditSetContext? SetContext { get; set; }
    internal static VulkanTestPurpose Purpose => _context.Purpose;

    internal static Scope Enter(VulkanTestPurpose purpose) => Change(_context with { Purpose = purpose });

    internal static Scope WithPump(VulkanValidationPump? pump) => Change(_context with
    {
        Mode = pump?.Mode ?? VulkanValidationMode.Off,
        Session = pump?.TestSession ?? 0,
    });

    static Scope Change(Context context)
    {
        if (SetContext == null) return default;
        var previous = _context;
        Apply(context);
        return new Scope(previous);
    }

    static void Apply(Context context)
    {
        _context = context;
        SetContext?.Invoke((int)context.Purpose, (int)context.Mode, context.Session);
    }

    internal readonly record struct Context(VulkanTestPurpose Purpose, VulkanValidationMode Mode, long Session);

    internal readonly struct Scope(Context previous) : IDisposable
    {
        readonly bool _active = true;

        public void Dispose()
        {
            if (_active) Apply(previous);
        }
    }
}
