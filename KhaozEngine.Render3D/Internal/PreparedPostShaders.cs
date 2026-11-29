using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Owns the scene's required post shader sets until its passes take them.</summary>
internal sealed class PreparedPostShaders : IDisposable
{
    readonly Dictionary<string, IGpuShaderSet> _pending = new(StringComparer.Ordinal);

    internal static PreparedPostShaders Create(IGpuResourceFactory factory)
    {
        var prepared = new PreparedPostShaders();
        try
        {
            foreach (string id in RequiredPrograms)
                prepared._pending.Add(id, factory.CreateShaders(Render3DShaderBundle.Get(id)));
            return prepared;
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    static readonly string[] RequiredPrograms =
    [
        PostProgramIds.Palette, PostProgramIds.Edge, PostProgramIds.Blit, PostProgramIds.Fxaa,
        PostProgramIds.BloomBright, PostProgramIds.BloomBlur, PostProgramIds.BloomComposite,
        PostProgramIds.Tonemap, PostProgramIds.DistortionApply,
        PostProgramIds.TransitionSolid, PostProgramIds.TransitionCrossfade,
    ];

    internal IGpuShaderSet Take(string id) => _pending.Remove(id, out var shaders)
        ? shaders : throw new InvalidOperationException($"Post shader program '{id}' was not prepared or was already taken.");

    public void Dispose()
    {
        foreach (var shaders in _pending.Values) shaders.Dispose();
        _pending.Clear();
    }
}
