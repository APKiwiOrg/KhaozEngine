using System;
using System.Text.Json;

namespace KhaozEngine.ShaderBuild;

/// <summary>The stages a manifest program compiles.</summary>
public abstract record ManifestProgramStages
{
    internal static ManifestProgramStages Read(JsonElement element)
    {
        if (element.TryGetProperty("computePreciseMath", out _))
            throw new FormatException("'computePreciseMath' is unsupported.");

        if (element.TryGetProperty("compute", out _))
        {
            if (element.TryGetProperty("vertex", out _) || element.TryGetProperty("fragment", out _)
                || element.TryGetProperty("vertexPreciseMath", out _))
                throw new FormatException("'compute' cannot be combined with graphics stage fields.");
            return new ManifestComputeStage(ShaderManifest.RequiredIdentifier(element, "compute"));
        }

        var vertex = ShaderManifest.RequiredIdentifier(element, "vertex");
        var fragment = ShaderManifest.RequiredIdentifier(element, "fragment");
        bool precise = element.TryGetProperty("vertexPreciseMath", out var value) && value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new FormatException("'vertexPreciseMath' must be true or false."),
        };
        return new ManifestGraphicsStages(vertex, fragment, precise);
    }
}

/// <summary>A manifest graphics pair and its vertex arithmetic policy.</summary>
public sealed record ManifestGraphicsStages(string Vertex, string Fragment, bool VertexPreciseMath) : ManifestProgramStages;

/// <summary>A manifest compute entry.</summary>
public sealed record ManifestComputeStage(string Compute) : ManifestProgramStages;
