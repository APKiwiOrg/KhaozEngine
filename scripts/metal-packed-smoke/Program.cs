using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Primitives;

if (!OperatingSystem.IsMacOS() || RuntimeInformation.RuntimeIdentifier != "osx-arm64")
    throw new PlatformNotSupportedException("Run the arm64 publish on macOS.");
if (args.Length != 2)
    throw new ArgumentException("Pass the qualification and the receipt paths.");

using var qualification = JsonDocument.Parse(File.ReadAllText(args[0]));
MetalDeviceOpen? opened = null;
using var observation = MetalDeviceObservation.Use((_, identity) => opened = identity);
using IGpuDevice device = new CppMetalProvider().CreateHeadless().Device;
if (opened is not { Device: nameof(CppMetalDevice), ValidationClass: "Debug", ApiValidationRequested: true,
        CaptureRequested: false, ShaderValidationRequested: false, Fault: null, AppleFamily: > 0 })
    throw new InvalidOperationException($"Unexpected device identity: {opened}");

var image = ReadLoadedImage(qualification.RootElement);
int pixels = DrawAndReadback(device);
device.Dispose();
File.WriteAllText(args[1], JsonSerializer.Serialize(new
{
    os = Environment.OSVersion.VersionString,
    rid = RuntimeInformation.RuntimeIdentifier,
    device = opened,
    image,
    readback = new { pixels, rgba8 = new[] { 0, 255, 0, 255 } },
    disposed = true,
}, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);

static int DrawAndReadback(IGpuDevice device)
{
    var factory = device.Factory;
    const int size = 4;
    using var target = factory.CreateTexture(GpuTextureDescription.Texture2D(size, size,
        GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget));
    using var framebuffer = factory.CreateFramebuffer(null, target);
    var program = new GpuShaderProgram("packed-metal-smoke", "", false,
        new GpuShaderStageCode("triangle", ReadOnlyMemory<byte>.Empty, """
            #include <metal_stdlib>
            using namespace metal;
            vertex float4 triangle(uint id [[vertex_id]]) {
                const float2 p[] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
                return float4(p[id], 0, 1);
            }
            """, ""),
        new GpuShaderStageCode("shade", ReadOnlyMemory<byte>.Empty,
            "fragment float4 shade() { return float4(0, 1, 0, 1); }", ""), []);
    using var shaders = factory.CreateShaders(program);
    using var pipeline = factory.CreateGraphicsPipeline(new GpuPipelineDescription
    {
        BlendFactor = Vector4.Zero,
        BlendAttachments = [GpuBlendAttachment.OverrideBlend],
        DepthStencil = GpuDepthStencilState.Disabled,
        Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, false),
        Topology = GpuPrimitiveTopology.TriangleList,
        ResourceLayouts = [],
        VertexLayouts = [],
        ShaderSet = shaders,
        Outputs = framebuffer.Outputs,
    });
    using var commands = factory.CreateCommandList();
    using var completion = factory.CreateFence();
    commands.Begin();
    commands.SetFramebuffer(framebuffer);
    commands.ClearColorTarget(0, Color.Black);
    commands.SetPipeline(pipeline);
    commands.Draw(3);
    commands.End();
    device.Submit(commands, completion);
    device.WaitForIdle();

    byte[] pixels = GpuReadback.ToRgba(device, target, size, size);
    if (pixels.Length != size * size * 4 || device.Diagnostics.DeviceLossReason is not null)
        throw new InvalidOperationException("Frame readback or device status differs from the contract.");
    ReadOnlySpan<byte> green = [0, 255, 0, 255];
    for (int i = 0; i < pixels.Length; i += 4)
        if (!pixels.AsSpan(i, 4).SequenceEqual(green))
            throw new InvalidOperationException($"Unexpected packed output at pixel {i / 4}");
    return pixels.Length / 4;
}

static LoadedImage ReadLoadedImage(JsonElement qualified)
{
    string path = Path.Combine(AppContext.BaseDirectory, "libkhaoz_native.dylib");
    const int noLoadLazy = 0x11;
    nint handle = DlOpen(path, noLoadLazy);
    if (handle == 0)
        throw new InvalidOperationException("The candidate did not load the published dylib.");
    try
    {
        nint address = NativeLibrary.GetExport(handle, "khaoz_native_abi_version");
        if (DlAddr(address, out ImageInfo image) == 0 || Marshal.PtrToStringUTF8(image.FileName) is not string loaded)
            throw new InvalidOperationException("The candidate dylib path could not be identified.");
        uint abi = Marshal.GetDelegateForFunctionPointer<ReadAbi>(address)();
        using var stream = File.OpenRead(loaded);
        string digest = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (Path.GetFullPath(loaded) != path || digest != qualified.GetProperty("sha256").GetString()
            || abi != qualified.GetProperty("abi").GetUInt32())
            throw new InvalidOperationException($"Loaded {loaded}, digest {digest}, ABI {abi}");
        return new(loaded, digest, abi);
    }
    finally { NativeLibrary.Free(handle); }
}

[DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dlopen")]
static extern nint DlOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

[DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "dladdr")]
static extern int DlAddr(nint address, out ImageInfo information);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate uint ReadAbi();

[StructLayout(LayoutKind.Sequential)]
readonly struct ImageInfo
{
    internal readonly nint FileName;
    readonly nint _baseAddress;
    readonly nint _symbol;
    readonly nint _symbolAddress;
}

sealed record LoadedImage(string Path, string Sha256, uint Abi);
