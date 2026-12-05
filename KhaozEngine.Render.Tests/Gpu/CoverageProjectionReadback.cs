using System;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Tests.Gpu;

internal enum CoverageProjectionRoute { Cascade, CascadeDissolve, Model, Motion, Outline, Point, PointDissolve }

internal static class CoverageProjectionReadback
{
    internal static GpuShaderStageCode Fragment(CoverageProjectionRoute route)
    {
        int[] widths = route switch
        {
            CoverageProjectionRoute.Cascade => [1],
            CoverageProjectionRoute.CascadeDissolve => [1, 3, 2, 1],
            CoverageProjectionRoute.Model => [3, 4, 3, 2, 4, 4, 4, 4, 1, 3],
            CoverageProjectionRoute.Motion => [3, 4, 3, 2, 4, 4, 4, 4, 1, 3, 4, 4],
            CoverageProjectionRoute.Outline => [2, 3],
            CoverageProjectionRoute.Point => [3],
            CoverageProjectionRoute.PointDissolve => [3, 3, 2, 1],
            _ => throw new ArgumentOutOfRangeException(nameof(route)),
        };
        bool cascade = route is CoverageProjectionRoute.Cascade or CoverageProjectionRoute.CascadeDissolve;
        bool motion = route is CoverageProjectionRoute.Motion;
        var slots = widths.Select((width, slot) => (Width: width, Slot: slot)).ToArray();
        string glslFields = string.Join("\n", slots.Select(s =>
            $"layout(location = {s.Slot}) flat in {Type(s.Width, "vec")} v{s.Slot};"));
        string hlslFields = string.Join("\n", slots.Select(s =>
            $"nointerpolation {Type(s.Width, "float")} v{s.Slot} : TEXCOORD{s.Slot};"));
        string mslFields = string.Join("\n", slots.Select(s =>
            $"[[flat]] {Type(s.Width, "float")} v{s.Slot} [[user({MetalSemantic(s.Slot)})]];"));
        // FXC links by the live input prefix, so every user varying contributes to the draw witness.
        string glslWitness = string.Join(" && ", slots.Select(s => $"!isnan({Scalar(s.Width, $"v{s.Slot}")})"));
        string nativeWitness = string.Join(" && ", slots.Select(s => $"isfinite({Scalar(s.Width, $"input.v{s.Slot}")})"));
        string glsl = $$"""
            #version 450
            {{glslFields}}
            layout(location = 0) out vec4 colour;
            void main() {
                colour = vec4({{Channels("gl_FragCoord.z", "", glslWitness)}});
            }
            """;
        string hlsl = $$"""
            struct ProbeInput {
                {{hlslFields}}
                float4 position : SV_Position;
            };
            float4 fragmentMain(ProbeInput input) : SV_Target0 {
                return float4({{Channels("input.position.z", "input.", nativeWitness)}});
            }
            """;
        string msl = $$"""
            #include <metal_stdlib>
            using namespace metal;
            struct ProbeInput {
                {{mslFields}}
                float4 position [[position]];
            };
            fragment float4 fragmentMain(ProbeInput input [[stage_in]]) {
                return float4({{Channels("input.position.z", "input.", nativeWitness)}});
            }
            """;
        return new("fragmentMain", SpirvFrontEnd.ToSpirv(glsl, GpuShaderStages.Fragment, "coverage depth readback"), msl, hlsl);

        string Channels(string depth, string input, string witness)
        {
            string other = cascade ? input + "v0" : motion ? input + "v10.z" : "0.0";
            string previous = motion ? input + "v11.z" : "0.0";
            string drawn = motion ? input + "v11.x" : "1.0";
            return $"{depth}, {other}, {previous}, ({witness}) ? {drawn} : -2.0";
        }
    }

    static string Type(int width, string vector) => width == 1 ? "float" : vector + width;

    static string Scalar(int width, string field) => width == 1 ? field : field + ".x";

    static string MetalSemantic(int slot) => slot == 0 ? "TEXCOORD" : $"TEXCOORD_{slot}";
}
