using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui;

/// <summary>Writes what the test device received for sprites and for uploaded pictures.</summary>
internal static class SpriteRecord
{
    private const int VertexFloats = 16, CornerCount = 6;
    private static readonly int[] Corners = [0, 1, 2, 5];
    private static readonly (string Name, int Start, int Count, bool Always)[] Fields =
        [("places", 0, 2, true), ("uvs", 2, 2, true), ("colors", 4, 4, true), ("locals", 8, 2, false), ("shape", 10, 4, false), ("mode", 14, 2, false)];

    internal static void Draw(StringBuilder output, CanvasRecordNames names, in TreeViewDrawRig.SpriteCall call)
    {
        output.Append("sprite-draw\nsprite-pass\tblend=").Append(Blend(call.Pipeline.Blend));
        foreach (IGpuBindableResource resource in call.Textures.Resources)
            output.Append('\t').Append(resource switch
            {
                TreeViewDrawRig.Texture texture => "texture=" + names.Texture(texture),
                TreeViewDrawRig.Sampler sampler => "sampler=" + sampler.Name,
                _ => throw new InvalidOperationException("A sprite is bound to an unknown resource."),
            });
        output.Append("\tclip=").Append(call.Clip is { } clip ? FormattableString.Invariant($"{clip.X},{clip.Y},{clip.Width},{clip.Height}") : "none");
        output.Append("\tinstances=").Append(call.Instances).Append("\tprojection=");
        var range = (GpuBufferRange)call.Projection.Resources.Single();
        RecordBits.Fields(output, ((TreeViewDrawRig.Buffer)range.Buffer).Floats(range.Offset + call.ProjectionOffset, 16));
        output.Append('\n');

        ReadOnlySpan<float> vertices = call.Vertices.Floats(call.Start * VertexFloats * sizeof(float), (int)call.Count * VertexFloats);
        for (int at = 0; at < vertices.Length; at += CornerCount * VertexFloats)
            Quad(output, vertices.Slice(at, CornerCount * VertexFloats));
    }

    /// <summary>Only the number of sprites and the sum of their corners, for widgets that no theme draws.</summary>
    internal static void Sum(StringBuilder output, in TreeViewDrawRig.SpriteCall call, bool places)
    {
        float[] vertices = call.Vertices.Floats(call.Start * VertexFloats * sizeof(float), (int)call.Count * VertexFloats).ToArray();
        for (int at = 0; !places && at < vertices.Length; at += VertexFloats) vertices.AsSpan(at, Fields[0].Count).Clear();
        output.Append("sprites=").Append(call.Count / CornerCount).Append(places ? "\tsha256=" : "\twithout-places-sha256=")
            .Append(Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes<float>(vertices))).AsSpan(0, 16)).Append('\n');
    }

    private static void Quad(StringBuilder output, ReadOnlySpan<float> quad)
    {
        // Both triangles start at the first corner and share the third one.
        if (!Vertex(quad, 3).SequenceEqual(Vertex(quad, 0)) || !Vertex(quad, 4).SequenceEqual(Vertex(quad, 2)))
            throw new InvalidOperationException("The two triangles of a sprite do not share their corners.");
        output.Append("sprite");
        foreach (var (name, start, count, always) in Fields)
        {
            ReadOnlySpan<float> first = Vertex(quad, 0).Slice(start, count);
            bool same = true, empty = true;
            foreach (int corner in Corners)
            {
                ReadOnlySpan<float> values = Vertex(quad, corner).Slice(start, count);
                same &= values.SequenceEqual(first);
                empty &= RecordBits.AreEmpty(values);
            }
            if (empty && !always) continue;
            output.Append('\t').Append(name).Append('=');
            foreach (int corner in Corners)
            {
                if (corner != 0) output.Append(',');
                RecordBits.Fields(output, Vertex(quad, corner).Slice(start, count));
                if (same) break;
            }
        }
        output.Append('\n');
    }

    private static ReadOnlySpan<float> Vertex(ReadOnlySpan<float> quad, int vertex) => quad.Slice(vertex * VertexFloats, VertexFloats);

    private static string Blend(GpuBlendAttachment blend) => !blend.BlendEnabled ? "none" :
        $"{blend.SourceColorFactor},{blend.DestinationColorFactor},{blend.ColorFunction},{blend.SourceAlphaFactor},{blend.DestinationAlphaFactor},{blend.AlphaFunction}";

    internal static void Upload(StringBuilder output, TreeViewDrawRig.Texture texture, TreeViewDrawRig.GpuTextureRegion region, byte[] data)
    {
        GpuTextureDescription form = texture.Description;
        output.Append("upload\tsize=").Append(form.Width).Append('x').Append(form.Height).Append("\tformat=").Append(form.Format)
            .Append("\tusage=").Append(form.Usage).Append("\tmips=").Append(form.MipLevels).Append("\tlayers=").Append(form.ArrayLayers)
            .Append("\tsamples=").Append(form.SampleCount).Append("\tregion=").Append(region.X).Append(',').Append(region.Y).Append(',')
            .Append(region.Width).Append(',').Append(region.Height).Append("\tbytes=").Append(data.Length)
            .Append("\tsha256=").Append(Convert.ToHexString(SHA256.HashData(data))).Append('\n');
    }
}
