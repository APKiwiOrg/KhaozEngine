using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe class CppValidationDelivery : IDisposable
{
    readonly VulkanValidationPump _pump;
    GCHandle _context;

    internal CppValidationDelivery(VulkanValidationMode mode)
    {
        _pump = new VulkanValidationPump(mode);
        _context = GCHandle.Alloc(_pump);
        _pump.ObserveForTests(managed: false);
    }

    internal void Attach(ref khaoz_gpu_device_desc description)
    {
        description.validation_sink = &Report;
        description.validation_context = (void*)GCHandle.ToIntPtr(_context);
    }

    internal void ThrowIfLatched(string site) => _pump.ThrowIfLatched(site);

    internal VulkanTestAudit.Scope AuditScope() => VulkanTestAudit.WithPump(_pump);

    internal int ErrorCount => _pump.ErrorCount;

    public void Dispose()
    {
        if (_context.IsAllocated) _context.Free();
        _pump.CloseForTests();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Report(void* context, uint isError, int messageId, sbyte* messageName, sbyte* diagnostic)
    {
        try
        {
            var pump = (VulkanValidationPump)GCHandle.FromIntPtr((nint)context).Target!;
            pump.Report(new VulkanValidationMessage(
                isError != 0 ? VulkanValidationSeverity.Error : VulkanValidationSeverity.Warning,
                messageId, Marshal.PtrToStringUTF8((nint)messageName) ?? string.Empty,
                Marshal.PtrToStringUTF8((nint)diagnostic) ?? string.Empty));
        }
        catch (Exception)
        {
            // Managed code cannot unwind through a native validation callback.
        }
    }
}
