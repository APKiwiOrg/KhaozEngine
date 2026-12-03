namespace KhaozEngine.Tests.Gpu;

/// <summary>A GLSL graphics pair recorded by name in the historical shader corpus.</summary>
public readonly record struct ShippedGraphicsProgram(string Name, string VertexGlsl, string FragmentGlsl);
