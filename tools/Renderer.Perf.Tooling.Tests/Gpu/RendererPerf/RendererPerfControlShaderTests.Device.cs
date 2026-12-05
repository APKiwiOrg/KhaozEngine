using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu.RendererPerf;

public sealed partial class RendererPerfControlShaderTests
{
    [GpuTheory]
    [InlineData(4, "perf.control-chain")]
    [InlineData(5, "perf.control-chain")]
    [InlineData(6, "perf.control-chain")]
    [InlineData(7, "perf.control-stream")]
    [InlineData(8, "perf.control-stream")]
    [InlineData(9, "perf.control-fma")]
    [InlineData(10, "perf.control-dependent")]
    public void Compiled_compute_control_retains_its_native_output(int id, string programId)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        var program = RendererPerfControlShaders.Compute(id);
        uint invocations = program.ThreadGroupSizeX;
        uint outputWords = id == 9 ? invocations * 8 : invocations;
        using var input = device.Factory.CreateBuffer(new(invocations * 4, GpuBufferUsage.StructuredBufferReadOnly, 4));
        using var output = device.Factory.CreateBuffer(new(outputWords * 4, GpuBufferUsage.StructuredBufferReadWrite, 4));
        var requests = new List<GpuShaderRequest>();
        using var shader = RendererPerfObservedShaderRequests.During(() => device.Factory.CreateComputeShader(program), requests);
        var request = Assert.Single(requests);
        Assert.Equal((GpuShaderRequestRoute.Bundled, programId, ""), (request.Route, request.ProgramId, request.Variant));
        using var layout = device.Factory.CreateResourceLayout(RendererPerfControlShaders.ComputeLayout());
        using var set = device.Factory.CreateResourceSet(new(layout, input, output));
        using var pipeline = device.Factory.CreateComputePipeline(new(shader, layout));
        if (id is 9 or 10)
            device.UpdateBuffer<float>(input, 0, RendererPerfControls.ArithmeticSeeds[..(int)invocations]);
        else
            device.UpdateBuffer(input, 0, Enumerable.Repeat(RendererPerfControls.Seed, (int)invocations).ToArray());

        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, "renderer-compute-control-output-test"))
        {
            commands.SetComputePipeline(pipeline);
            commands.SetComputeResourceSet(0, set);
            commands.Dispatch(1, 1, 1);
        }
        device.Submit(commands);
        device.WaitForIdle();

        if (id is 9 or 10)
        {
            var values = GpuReadback.ReadBuffer<float>(device, output, (int)outputWords);
            Assert.Equal(64, RendererPerfControls.ValidateArithmetic(id, values, (int)invocations).Length);
        }
        else
        {
            var words = GpuReadback.ReadBuffer<uint>(device, output, (int)outputWords);
            uint expected = id <= 6 ? RendererPerfControls.Seed + 1u : RendererPerfControls.Seed ^ 0xa5a5a5a5u;
            Assert.All(words, word => Assert.Equal(expected, word));
        }
    }

    [GpuTheory]
    [InlineData(11)]
    [InlineData(12)]
    public void Compiled_graphics_control_retains_its_native_output(int id)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        var facts = RendererPerfControls.Definition(id);
        using var work = new RendererPerfControlWorkload(device, new(id, "1", facts.WorkSha256, 0, 1), facts);
        work.PrepareCold(0);
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, "renderer-graphics-control-output-test"))
        {
            commands.SetFramebuffer(work.Target);
            commands.SetFullScissorRects();
            commands.ClearColorTarget(0, work.ClearColor);
            work.Record(commands, 0);
        }
        device.Submit(commands);
        device.WaitForIdle();

        work.ValidateOutput();

        Assert.Equal(64, work.ControlStateSha256?.Length);
    }
}
