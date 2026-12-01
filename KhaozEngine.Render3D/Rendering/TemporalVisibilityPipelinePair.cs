using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

/// <summary>The checked and certified pipelines and the layout choice that accompanies each draw.</summary>
internal sealed class TemporalVisibilityPipelinePair : IDisposable
{
    internal readonly record struct Selection(IGpuPipeline Pipeline, GpuShaderProgram? Program, bool UsesVisibility);

    readonly IGpuShaderSet _checkedShaders, _certifiedShaders;
    readonly Selection _checked, _certified;

    internal TemporalVisibilityPipelinePair(IGpuResourceFactory factory, TemporalProgramChoice checkedChoice,
        TemporalProgramChoice certifiedChoice, IGpuResourceLayout[] checkedLayouts, IGpuResourceLayout[] certifiedLayouts,
        GpuOutputDescription outputs)
        : this(factory, new Input(checkedChoice.Program, null, checkedChoice.UsesVisibility),
            new Input(certifiedChoice.Program, null, certifiedChoice.UsesVisibility), checkedLayouts, certifiedLayouts, outputs)
    { }

    internal static TemporalVisibilityPipelinePair CreateLegacy(IGpuDevice device, string source, Func<string, string> rewrite,
        IGpuResourceLayout[] checkedLayouts, IGpuResourceLayout[] certifiedLayouts, GpuOutputDescription outputs)
    {
        Input Fragment(string text)
        {
            var fragment = TemporalVisibilityGatherPolicy.ForBackend(rewrite(text), device.Backend);
            return new(null, fragment, !fragment.Contains("bool visibilityReleased = false;", StringComparison.Ordinal));
        }
        return new TemporalVisibilityPipelinePair(device.Factory, Fragment(source),
            Fragment(TemporalVisibilityPrograms.WithoutDecision(source)), checkedLayouts, certifiedLayouts, outputs);
    }

    readonly record struct Input(GpuShaderProgram? Program, string? Legacy, bool UsesVisibility);

    TemporalVisibilityPipelinePair(IGpuResourceFactory factory, Input checkedInput, Input certifiedInput,
        IGpuResourceLayout[] checkedLayouts, IGpuResourceLayout[] certifiedLayouts, GpuOutputDescription outputs)
    {
        using var construction = new ResourceConstruction();
        (_checked, _checkedShaders) = Build(checkedInput);
        (_certified, _certifiedShaders) = Build(certifiedInput);
        construction.Commit();

        (Selection, IGpuShaderSet) Build(Input input)
        {
            var shaders = construction.Own(input.Program is { } program
                ? factory.CreateShaders(program)
                : factory.CreateShadersFromSpirv(ShaderSources.FullscreenVert, input.Legacy!));
            var pipeline = construction.Own(TemporalResolveRenderer.Fullscreen(factory, shaders,
                input.UsesVisibility ? checkedLayouts : certifiedLayouts, outputs));
            return (new Selection(pipeline, input.Program, input.UsesVisibility), shaders);
        }
    }

    internal Selection Select(bool certified) => certified ? _certified : _checked;

    public void Dispose()
    {
        _certified.Pipeline.Dispose();
        _checked.Pipeline.Dispose();
        _certifiedShaders.Dispose();
        _checkedShaders.Dispose();
    }
}
