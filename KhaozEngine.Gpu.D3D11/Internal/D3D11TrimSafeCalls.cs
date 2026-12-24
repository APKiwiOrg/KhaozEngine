using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SharpGen.Runtime;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;
using Vortice.Direct3D11.Shader;
using Vortice.DXGI;

namespace KhaozEngine.Gpu.D3D11.Internal;

/// <summary>The native calls whose generic Vortice wrapper does not survive trimming, made without it.</summary>
// Vortice 2.3.0 creates those results by reflection on an unannotated type parameter, so NativeAOT can drop the constructor.
[SupportedOSPlatform("windows")]
internal static unsafe class D3D11TrimSafeCalls
{
    const int DxgiObjectGetParentSlot = 6;
    const int DxgiSwapChainGetBufferSlot = 9;
    const int DxgiFactory6EnumAdapterByGpuPreferenceSlot = 29;

    /// <summary>A new DXGI factory the caller releases.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static IDXGIFactory1 CreateDxgiFactory1()
    {
        Guid iid = typeof(IDXGIFactory1).GUID;
        IntPtr factory = IntPtr.Zero;
        new Result(CreateDXGIFactory1(&iid, &factory)).CheckError();
        return (IDXGIFactory1)factory;
    }

    /// <summary>The factory that enumerated the adapter, as a reference the caller releases.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static IDXGIFactory GetParentFactory(IDXGIAdapter adapter)
    {
        Guid iid = typeof(IDXGIFactory).GUID;
        IntPtr self = adapter.NativePointer, factory = IntPtr.Zero;
        int hresult = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(self, DxgiObjectGetParentSlot))(
            self, &iid, &factory);
        GC.KeepAlive(adapter);
        new Result(hresult).CheckError();
        return (IDXGIFactory)factory;
    }

    /// <summary>One backbuffer, as a reference the caller releases before the next resize.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static ID3D11Texture2D GetBuffer(IDXGISwapChain swapchain, uint index)
    {
        Guid iid = typeof(ID3D11Texture2D).GUID;
        IntPtr self = swapchain.NativePointer, buffer = IntPtr.Zero;
        int hresult = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)Slot(self, DxgiSwapChainGetBufferSlot))(
            self, index, &iid, &buffer);
        GC.KeepAlive(swapchain);
        new Result(hresult).CheckError();
        return (ID3D11Texture2D)buffer;
    }

    /// <summary>The adapter at one index of the preference's ranking, which the caller releases, or null with the failure returned.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Result EnumAdapterByGpuPreference(IDXGIFactory6 factory, uint index, GpuPreference preference,
        out IDXGIAdapter1? adapter)
    {
        Guid iid = typeof(IDXGIAdapter1).GUID;
        IntPtr self = factory.NativePointer, created = IntPtr.Zero;
        Result result = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, Guid*, IntPtr*, int>)
            Slot(self, DxgiFactory6EnumAdapterByGpuPreferenceSlot))(self, index, (int)preference, &iid, &created);
        GC.KeepAlive(factory);
        adapter = result.Success ? (IDXGIAdapter1)created : null;
        return result;
    }

    /// <summary>The reflection of a compiled module, which the caller releases.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static ID3D11ShaderReflection Reflect(ReadOnlySpan<byte> dxbc)
    {
        fixed (byte* code = dxbc)
        {
            Compiler.Reflect(code, dxbc.Length, typeof(ID3D11ShaderReflection).GUID, out IntPtr reflection).CheckError();
            return (ID3D11ShaderReflection)reflection;
        }
    }

    static void* Slot(IntPtr self, int slot) => (*(void***)self)[slot];

    [DllImport("dxgi.dll", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    static extern int CreateDXGIFactory1(Guid* riid, IntPtr* factory);
}
