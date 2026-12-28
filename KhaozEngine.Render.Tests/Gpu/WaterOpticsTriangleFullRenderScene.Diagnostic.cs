using System;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Imaging;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

public enum WaterOpticsDiagnosticState
{
    Nominal,
    Legacy,
    Opaque,
    PriorBilinearBinding,
    TriangleAtlasInBilinearProgram,
    TriangleAtlasWithBilinearTexels,
    ThirtyTwoCandidates,
    ThirtyTwoAtlasWithTwoCandidates,
    ThirtyTwoAtlas,
    ZeroCandidates,
    ZeroCandidateOrdinals,
    ZeroFirstDepthOfLastCandidate,
    ZeroTriangleDepths,
    UnuploadedAtlas,
    Clipmap
}

public sealed partial class WaterOpticsTriangleFullRenderScene
{
    WaterOpticsDiagnosticState _diagnosticState;
    internal string? DiagnosticRenderer => _scene?.LastFrameRenderer?.ToString();

    internal void WriteFailureAtlas(string label, WaterOpticsFullRenderMode mode)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KE_WATER_OPTICS_OUTPUT"))) return;
        bool thirtyTwo = mode == WaterOpticsFullRenderMode.Triangles32;
        byte[] expected = MemoryMarshal.AsBytes(TriangleField(thirtyTwo ? 16 : 1).AtlasScalars).ToArray();
        File.WriteAllBytes(Path.Combine(DirectoryPath, $"{label}-{mode}-expected.r32"), expected);
        if (_scene is not { LastFrameRenderer: RendererKind.Native } scene) return;

        var actual = new byte[expected.Length];
        scene.ReadNativeWaterOptics(thirtyTwo ? _thirtyTwo : _two, actual);
        File.WriteAllBytes(Path.Combine(DirectoryPath, $"{label}-{mode}-retained.r32"), actual);
    }

    internal WaterOpticsImage CaptureDiagnostic(WaterOpticsFullRenderMode mode, string label,
        WaterOpticsDiagnosticState state = WaterOpticsDiagnosticState.Nominal,
        WaterGridMode? grid = null, bool bilinearControl = false)
    {
        EnsureScene();
        _diagnosticState = state;
        try
        {
            var image = Image(() => Frame(mode, measured: false, grid, bilinearControl: bilinearControl));
            Directory.CreateDirectory(DirectoryPath);
            PngWriter.Save(Path.Combine(DirectoryPath, label + ".png"), image.Rgba, Size, Size);
            return image;
        }
        finally { _diagnosticState = WaterOpticsDiagnosticState.Nominal; }
    }

    WaterOpticsHandle DiagnosticField(WaterOpticsHandle normal)
    {
        return _diagnosticState switch
        {
            WaterOpticsDiagnosticState.Nominal or WaterOpticsDiagnosticState.Clipmap or WaterOpticsDiagnosticState.Opaque => normal,
            WaterOpticsDiagnosticState.Legacy => default,
            WaterOpticsDiagnosticState.PriorBilinearBinding => _bilinear,
            WaterOpticsDiagnosticState.ThirtyTwoAtlas => _thirtyTwo,
            _ => _diagnosticField
        };
    }

    WaterOpticsHandle _diagnosticField;

    internal void PrepareDiagnosticField(WaterOpticsDiagnosticState state)
    {
        EnsureScene();
        if (state is WaterOpticsDiagnosticState.Nominal or WaterOpticsDiagnosticState.Legacy
            or WaterOpticsDiagnosticState.Opaque or WaterOpticsDiagnosticState.PriorBilinearBinding
            or WaterOpticsDiagnosticState.ThirtyTwoAtlas or WaterOpticsDiagnosticState.Clipmap) return;

        const int firstBinOffset = 16;
        bool thirtyTwo = state == WaterOpticsDiagnosticState.ThirtyTwoAtlasWithTwoCandidates;
        var field = TriangleField(thirtyTwo ? 16 : 1);
        ReadOnlySpan<float> source = field.AtlasScalars;
        if (_diagnosticField.IsValid) _scene!.UnloadWaterOpticsField(_diagnosticField);
        if (state == WaterOpticsDiagnosticState.TriangleAtlasInBilinearProgram)
        {
            _diagnosticField = _scene!.LoadWaterOpticsField(new(field.TextureWidth, field.TextureHeight, source));
            return;
        }
        // This object is unique to the diagnostic. Change the bytes before the renderer uploads the texture.
        Span<float> atlas = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(source), source.Length);
        int count = (int)atlas[firstBinOffset + 1];
        int first = (int)atlas[firstBinOffset];
        int triangles = (int)atlas[4];
        switch (state)
        {
            case WaterOpticsDiagnosticState.TriangleAtlasWithBilinearTexels:
                // The 2x2 texture has no triangle count. Keep a valid one-bin header on the larger stand-in.
                atlas.Clear();
                atlas[0] = 4; atlas[1] = 1; atlas[2] = 1; atlas[field.TextureWidth] = 4;
                atlas[field.TextureWidth + 1] = -2;
                break;
            case WaterOpticsDiagnosticState.ThirtyTwoCandidates:
                // Move the index list to a padded row and keep the two original candidate ordinals at its front.
                int paddedRow = field.TextureWidth;
                atlas.Slice(first, count).CopyTo(atlas[paddedRow..]);
                atlas[firstBinOffset] = paddedRow;
                atlas[firstBinOffset + 1] = 32;
                break;
            case WaterOpticsDiagnosticState.ThirtyTwoAtlasWithTwoCandidates:
                atlas[firstBinOffset + 1] = 2;
                break;
            case WaterOpticsDiagnosticState.ZeroCandidates:
                atlas[firstBinOffset + 1] = 0;
                break;
            case WaterOpticsDiagnosticState.ZeroCandidateOrdinals:
                atlas.Slice(first, count).Clear();
                break;
            case WaterOpticsDiagnosticState.ZeroFirstDepthOfLastCandidate:
                int lastTriangle = (int)atlas[first + count - 1];
                atlas[triangles + lastTriangle * 12 + 2] = 0;
                break;
            case WaterOpticsDiagnosticState.ZeroTriangleDepths:
                for (int i = 0; i < field.TriangleCount; i++)
                    for (int vertex = 0; vertex < 3; vertex++)
                        atlas[triangles + i * 12 + vertex * 3 + 2] = 0;
                break;
            case WaterOpticsDiagnosticState.UnuploadedAtlas:
                atlas.Clear();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state));
        }
        _diagnosticField = _scene!.LoadWaterOpticsTriangles(field);
    }
}
