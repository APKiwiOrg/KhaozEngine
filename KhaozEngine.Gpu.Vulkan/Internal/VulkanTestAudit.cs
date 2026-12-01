using System;
using System.Runtime.InteropServices;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal enum VulkanTestPurpose
{
    Suite,
    SupportProbe,
    ValidationFixture,
    ExpectedValidationError,
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void VulkanAuditSetContext(int purpose, int mode);

internal static class VulkanTestAudit
{
    [ThreadStatic]
    static Context _context;

    internal static VulkanAuditSetContext? SetContext { get; set; }
    internal static VulkanTestPurpose Purpose => _context.Purpose;

    internal static Scope Enter(VulkanTestPurpose purpose) => Change(_context with { Purpose = purpose });

    internal static Scope WithPump(VulkanValidationMode mode) => Change(_context with { Mode = mode });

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
        SetContext?.Invoke((int)context.Purpose, (int)context.Mode);
    }

    internal readonly record struct Context(VulkanTestPurpose Purpose, VulkanValidationMode Mode);

    internal readonly struct Scope(Context previous) : IDisposable
    {
        readonly bool _active = true;

        public void Dispose()
        {
            if (_active) Apply(previous);
        }
    }
}
