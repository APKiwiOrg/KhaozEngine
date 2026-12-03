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
    {
        using var construction = new ResourceConstruction();
        (_checked, _checkedShaders) = Build(checkedChoice);
        (_certified, _certifiedShaders) = Build(certifiedChoice);
        construction.Commit();

        (Selection, IGpuShaderSet) Build(TemporalProgramChoice input)
        {
            var shaders = construction.Own(factory.CreateShaders(input.Program));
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
