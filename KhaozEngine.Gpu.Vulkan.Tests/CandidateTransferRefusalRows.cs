using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    static TransferRow[] TransferRows(IGpuDevice device)
    {
        const GpuTextureUsage staging = GpuTextureUsage.Staging;
        const GpuTextureUsage sampled = GpuTextureUsage.Sampled;
        const GpuTextureUsage target = GpuTextureUsage.RenderTarget;
        const GpuTextureUsage depth = GpuTextureUsage.DepthStencil;
        const GpuTextureUsage cube = sampled | GpuTextureUsage.Cubemap;
        const GpuTextureUsage chain = sampled | GpuTextureUsage.GenerateMipmaps;
        const GpuPixelFormat depthFloat = GpuPixelFormat.R32Float;
        const GpuPixelFormat depthStencil = GpuPixelFormat.D32FloatS8UInt;
        ListState[] closed = [ListState.Unbegun, ListState.Sealed, ListState.Disposed];
        var readback = (IGpuFencedReadback)device;
        var rows = new List<TransferRow>();

        void Row(string name, Func<TransferStage, Action> arrange, TransferExpect expected)
            => rows.Add(new(name, arrange, expected));
        void Released(string name, Func<TransferStage, Action> arrange, string kind = "texture")
            => Row(name, arrange, OperandReleased(kind));
        // A map answers with the first subresource's row pitch and size. R109 covers the D32S8 stride of #2028.
        void MapLayout(string name, Func<TransferStage, IGpuTexture> make, (uint Row, uint Size) layout)
        {
            MappedData seen = default;
            Row(name, s => { var a = make(s); return () => { seen = device.Map(a, GpuMapMode.Write); device.Unmap(a); }; },
                new(TransferOutcome.Returns, act =>
                {
                    act();
                    Assert.Equal(layout, (seen.RowPitch, seen.SizeInBytes));
                }));
        }
        TransferExpect Closed(ListState state) => state == ListState.Disposed ? ListReleased : NotRecording;
        void ClosedList(string name, Func<TransferStage, ListState, Action> arrange)
        {
            foreach (var state in closed) Row($"{name}, {state}", s => arrange(s, state), Closed(state));
        }

        Row("copy image to staging", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Records);
        Row("copy staging to image", s => { var l = s.List(); var a = s.Texture(staging); var b = s.Texture(sampled); return () => l.CopyTexture(a, b); }, Records);
        Row("copy image to image", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(sampled); return () => l.CopyTexture(a, b); }, Records);
        Row("copy staging to staging", s => { var l = s.List(); var a = s.Texture(staging); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Records);
        Row("copy depth to staging", s => { var l = s.List(); var a = s.Texture(depth, format: depthStencil); var b = s.Texture(staging, format: depthStencil); return () => l.CopyTexture(a, b); }, Records);
        ClosedList("copy", (s, state) => { var l = s.List(state); var a = s.Texture(target); var b = s.Texture(staging); return () => l.CopyTexture(a, b); });
        ClosedList("copy multisampled image to staging", (s, state) => { var l = s.List(state); var a = s.Texture(target, samples: 4); var b = s.Texture(staging, samples: 4); return () => l.CopyTexture(a, b); });
        foreach (var state in closed)
        {
            Row($"copy shape mismatch, {state}", s => { var l = s.List(state); var a = s.Texture(target); var b = s.Texture(staging, width: 4); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationWidth: 4));
            Row($"copy null source, {state}", s => { var l = s.List(state); var b = s.Texture(staging); return () => l.CopyTexture(null!, b); }, Missing(CopyContext));
        }
        Row("copy null source", s => { var l = s.List(); var b = s.Texture(staging); return () => l.CopyTexture(null!, b); }, Missing(CopyContext));
        Row("copy null destination", s => { var l = s.List(); var a = s.Texture(target); return () => l.CopyTexture(a, null!); }, Missing(CopyContext));
        Row("copy foreign source", s => { var l = s.List(); var b = s.Texture(staging); return () => l.CopyTexture(new ForeignTexture(), b); }, Foreign(CopyContext));
        Row("copy foreign destination", s => { var l = s.List(); var a = s.Texture(target); return () => l.CopyTexture(a, new ForeignTexture()); }, Foreign(CopyContext));
        Row("copy width mismatch", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(staging, width: 4); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationWidth: 4));
        Row("copy mip mismatch", s => { var l = s.List(); var a = s.Texture(sampled, mips: 2); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, ShapeMismatch(sourceMips: 2));
        Row("copy layer mismatch", s => { var l = s.List(); var a = s.Texture(sampled, layers: 2); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, ShapeMismatch(sourceLayers: 2));
        Row("copy format mismatch", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(staging, format: GpuPixelFormat.B8G8R8A8UNorm); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationFormat: GpuPixelFormat.B8G8R8A8UNorm));
        Row("copy multisampled shape mismatch", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(staging, width: 4, samples: 4); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationWidth: 4));
        Row("copy multisampled image to staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(staging, samples: 4); return () => l.CopyTexture(a, b); }, Multisampled("src", 4, 4));
        Row("copy multisampled image to single-sample staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Multisampled("src", 4, 1));
        Row("copy staging to multisampled image", s => { var l = s.List(); var a = s.Texture(staging, samples: 4); var b = s.Texture(target, samples: 4); return () => l.CopyTexture(a, b); }, Multisampled("dst", 4, 4));
        Row("copy multisampled image to mapped staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Mapped(samples: 4); return () => l.CopyTexture(a, b); }, Multisampled("src", 4, 4));
        Row("copy multisampled image to multisampled image", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(target, samples: 4); return () => l.CopyTexture(a, b); }, Records);
        Row("copy multisampled image to single-sample image", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(sampled); return () => l.CopyTexture(a, b); }, Argument("dst"));
        Row("copy a texture onto itself", s => { var l = s.List(); var a = s.Texture(target); return () => l.CopyTexture(a, a); }, Argument("dst"));
        Row("copy depth image to color image", s => { var l = s.List(); var a = s.Texture(depth, format: depthFloat); var b = s.Texture(sampled, format: depthFloat); return () => l.CopyTexture(a, b); }, Argument("dst"));
        Row("copy image to mapped staging", s => { var l = s.List(); var a = s.Texture(target); var b = s.Mapped(); return () => l.CopyTexture(a, b); }, MapState(GpuStagingMapRefusal.UsedWhileMapped, GpuMapMode.Write, command: nameof(IGpuCommandList.CopyTexture)));
        Released("copy released source image", s => { var l = s.List(); var b = s.Texture(staging); var a = s.Released(target); return () => l.CopyTexture(a, b); });
        Released("copy released destination staging", s => { var l = s.List(); var a = s.Texture(target); var b = s.Released(staging); return () => l.CopyTexture(a, b); });
        Released("copy multisampled image to released staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Released(staging, 4); return () => l.CopyTexture(a, b); });

        Row("copy single-sample staging to multisampled staging", s => { var l = s.List(); var a = s.Texture(staging); var b = s.Texture(staging, samples: 4); return () => l.CopyTexture(a, b); }, Records);
        Row("copy multisampled staging to single-sample staging", s => { var l = s.List(); var a = s.Texture(staging, samples: 4); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Records);
        foreach (bool six in new[] { false, true })
        {
            string form = six ? "six-argument" : "eight-argument";
            Func<TransferStage, Action> Sub(Func<TransferStage, ListState, (IGpuTexture Source, uint Mip, uint Layer, IGpuTexture Destination, uint ToMip, uint ToLayer, uint Width, uint Height)> make,
                ListState state = ListState.Open) => s =>
            {
                var l = s.List(state);
                var c = make(s, state);
                return six ? () => l.CopyTextureSubresource(c.Source, c.Mip, c.Layer, c.Destination, c.Width, c.Height)
                    : () => l.CopyTextureSubresource(c.Source, c.Mip, c.Layer, c.Destination, c.ToMip, c.ToLayer, c.Width, c.Height);
            };
            void SubRow(string name, Func<TransferStage, (IGpuTexture, uint, uint, IGpuTexture, uint, uint, uint, uint)> make, TransferExpect expected)
                => Row($"{form} {name}", Sub((s, _) => make(s)), expected);
            void SubClosed(string name, Func<TransferStage, (IGpuTexture, uint, uint, IGpuTexture, uint, uint, uint, uint)> make)
                => ClosedList($"{form} {name}", (s, state) => Sub((stage, _) => make(stage), state)(s));

            SubRow("image to staging", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 0, 2, 2), Records);
            SubRow("staging to image", s => (s.Texture(staging), 0, 0, s.Texture(sampled), 0, 0, 2, 2), Records);
            SubRow("image to image", s => (s.Texture(target), 0, 0, s.Texture(sampled), 0, 0, 2, 2), Records);
            SubRow("staging to staging", s => (s.Texture(staging), 0, 0, s.Texture(staging), 0, 0, 2, 2), Records);
            SubRow("last cube face to staging", s => (s.Texture(cube), 0, 5, s.Texture(staging), 0, 0, 2, 2), Records);
            SubClosed("copy", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 0, 2, 2));
            SubClosed("multisampled image to staging", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2));
            SubClosed("missing staging source mip", s => (s.Texture(staging), 1, 0, s.Texture(sampled), 0, 0, 2, 2));
            SubClosed("missing image source mip", s => (s.Texture(target), 1, 0, s.Texture(staging), 0, 0, 2, 2));
            foreach (var state in closed)
                Row($"{form} null source, {state}", Sub((s, _) => (null!, 0, 0, s.Texture(staging), 0, 0, 2, 2), state), Missing(SubresourceContext));
            SubRow("null source", s => (null!, 0, 0, s.Texture(staging), 0, 0, 2, 2), Missing(SubresourceContext));
            SubRow("null destination", s => (s.Texture(target), 0, 0, null!, 0, 0, 2, 2), Missing(SubresourceContext));
            SubRow("foreign source", s => (new ForeignTexture(), 0, 0, s.Texture(staging), 0, 0, 2, 2), Foreign(SubresourceContext));
            SubRow("foreign destination", s => (s.Texture(target), 0, 0, new ForeignTexture(), 0, 0, 2, 2), Foreign(SubresourceContext));
            SubRow("missing staging source mip", s => (s.Texture(staging), 1, 0, s.Texture(sampled), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("missing staging source layer", s => (s.Texture(staging), 0, 1, s.Texture(sampled), 0, 0, 2, 2), Plane("source", 0, 1));
            SubRow("missing staging source mip and layer", s => (s.Texture(staging), 1, 1, s.Texture(sampled), 0, 0, 2, 2), Plane("source", 1, 1));
            SubRow("missing staging source mip to staging", s => (s.Texture(staging), 1, 0, s.Texture(staging), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("missing mip on mapped staging source", s => (s.Mapped(), 1, 0, s.Texture(sampled), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("multisampled image with missing staging source mip", s => (s.Texture(staging, samples: 4), 1, 0, s.Texture(target, samples: 4), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("missing image source mip to staging", s => (s.Texture(target), 1, 0, s.Texture(staging), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("missing image source layer to staging", s => (s.Texture(target), 0, 1, s.Texture(staging), 0, 0, 2, 2), Plane("source", 0, 1));
            SubRow("missing image source mip to image", s => (s.Texture(target), 1, 0, s.Texture(sampled), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("multisampled image with missing source mip", s => (s.Texture(target, samples: 4), 1, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2), Plane("source", 1, 0));
            SubRow("multisampled image with missing source layer", s => (s.Texture(target, samples: 4), 0, 1, s.Texture(staging, samples: 4), 0, 0, 2, 2), Plane("source", 0, 1));
            SubRow("multisampled image to staging", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2), Multisampled("src", 4, 4));
            SubRow("staging to multisampled image", s => (s.Texture(staging, samples: 4), 0, 0, s.Texture(target, samples: 4), 0, 0, 2, 2), Multisampled("dst", 4, 4));
            SubRow("multisampled image to mapped staging", s => (s.Texture(target, samples: 4), 0, 0, s.Mapped(samples: 4), 0, 0, 2, 2), Multisampled("src", 4, 4));
            SubRow("multisampled image with an empty region", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 0, 0, 2), Multisampled("src", 4, 4));
            SubRow("multisampled image to multisampled image", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(target, samples: 4), 0, 0, 2, 2), Records);
            SubRow("multisampled image to single-sample image", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(sampled), 0, 0, 2, 2), Argument("dst"));
            SubRow("empty region", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 0, 0, 2), Argument("src"));
            SubRow("region beyond the image", s => (s.Texture(staging), 0, 0, s.Texture(sampled), 0, 0, 4, 4), Argument("src"));
            SubRow("texel size mismatch", s => (s.Texture(staging), 0, 0, s.Texture(staging, format: GpuPixelFormat.R8UNorm), 0, 0, 2, 2), Argument("dst"));
            SubRow("one plane onto itself", s => { var a = s.Texture(target); return (a, 0, 0, a, 0, 0, 2, 2); }, Argument("dst"));
            SubRow("depth image to color image", s => (s.Texture(depth, format: depthFloat), 0, 0, s.Texture(sampled, format: depthFloat), 0, 0, 2, 2), Argument("dst"));
            SubRow("mapped staging source", s => (s.Mapped(), 0, 0, s.Texture(sampled), 0, 0, 2, 2), MapState(GpuStagingMapRefusal.UsedWhileMapped, GpuMapMode.Write, command: nameof(IGpuCommandList.CopyTextureSubresource)));
            Released($"{form} released source image", Sub((s, _) => (s.Released(target), 0, 0, s.Texture(staging), 0, 0, 2, 2)));
            Released($"{form} released destination staging", Sub((s, _) => (s.Texture(target), 0, 0, s.Released(staging), 0, 0, 2, 2)));
            SubRow("single-sample staging to multisampled staging", s => (s.Texture(staging), 0, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2), Records);
            SubRow("multisampled staging to single-sample staging", s => (s.Texture(staging, samples: 4), 0, 0, s.Texture(staging), 0, 0, 2, 2), Records);
            SubRow("last staging subresource", s => (s.Texture(sampled, mips: 2), 1, 0, s.Texture(staging, mips: 2, layers: 2), six ? 0u : 1u, six ? 0u : 1u, 1, 1), Records);
            if (six) continue;
            SubRow("missing staging destination mip", s => (s.Texture(target), 0, 0, s.Texture(staging), 1, 0, 2, 2), Plane("destination", 1, 0));
            SubRow("missing staging destination layer", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 1, 2, 2), Plane("destination", 0, 1));
            SubRow("missing staging source mip and destination layer", s => (s.Texture(staging), 1, 0, s.Texture(staging), 0, 1, 2, 2), Plane("source", 1, 0));
            SubRow("missing image source layer and staging destination mip", s => (s.Texture(target), 0, 1, s.Texture(staging), 1, 0, 2, 2), Plane("destination", 1, 0));
            SubRow("multisampled image with missing staging destination mip", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 1, 0, 2, 2), Plane("destination", 1, 0));
            SubRow("multisampled image with missing staging destination layer", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 1, 2, 2), Plane("destination", 0, 1));
            SubRow("missing image destination mip", s => (s.Texture(staging), 0, 0, s.Texture(sampled), 1, 0, 2, 2), Plane("destination", 1, 0));
            SubRow("missing image destination layer", s => (s.Texture(target), 0, 0, s.Texture(sampled), 0, 1, 2, 2), Plane("destination", 0, 1));
            SubRow("missing multisampled image destination mip", s => (s.Texture(staging, samples: 4), 0, 0, s.Texture(target, samples: 4), 1, 0, 2, 2), Plane("destination", 1, 0));
            SubRow("cube face past the last", s => (s.Texture(cube), 0, 6, s.Texture(staging), 0, 0, 2, 2), Plane("source", 0, 6, 1, 6));
        }

        foreach (bool? preserve in new bool?[] { null, true, false })
        {
            string form = preserve is null ? "resolve" : $"resolve preserving {preserve}";
            Func<TransferStage, Action> Resolve(Func<TransferStage, (IGpuTexture Source, IGpuTexture Destination)> make,
                ListState state = ListState.Open) => s =>
            {
                var l = s.List(state);
                var (a, b) = make(s);
                return preserve is bool keep ? () => l.ResolveTexture(a, b, keep) : () => l.ResolveTexture(a, b);
            };
            Row(form, Resolve(s => (s.Texture(target, samples: 4), s.Texture(target | sampled))), Records);
            ClosedList(form, (s, state) => Resolve(stage => (stage.Texture(target, samples: 4), stage.Texture(target | sampled)), state)(s));
            foreach (var state in closed)
            {
                Row($"{form} single-sample source, {state}", Resolve(s => (s.Texture(target), s.Texture(target | sampled)), state), state == ListState.Disposed ? ListReleased : ResolveMismatch(1, 1));
                Row($"{form} null source, {state}", Resolve(s => (null!, s.Texture(target | sampled)), state), Missing(ResolveContext));
            }
            Row($"{form} null source", Resolve(s => (null!, s.Texture(target | sampled))), Missing(ResolveContext));
            Row($"{form} null destination", Resolve(s => (s.Texture(target, samples: 4), null!)), Missing(ResolveContext));
            Row($"{form} foreign source", Resolve(s => (new ForeignTexture(), s.Texture(target | sampled))), Foreign(ResolveContext));
            Row($"{form} foreign destination", Resolve(s => (s.Texture(target, samples: 4), new ForeignTexture())), Foreign(ResolveContext));
            Row($"{form} single-sample source", Resolve(s => (s.Texture(target), s.Texture(target | sampled))), ResolveMismatch(1, 1));
            Row($"{form} multisampled destination", Resolve(s => (s.Texture(target, samples: 4), s.Texture(target, samples: 4))), ResolveMismatch(4, 4));
            Row($"{form} staging source", Resolve(s => (s.Texture(staging, samples: 4), s.Texture(target | sampled))), ResolveMismatch(4, 1, sourceStaging: true));
            Row($"{form} staging destination", Resolve(s => (s.Texture(target, samples: 4), s.Texture(staging))), ResolveMismatch(4, 1, destinationStaging: true));
            Row($"{form} size mismatch", Resolve(s => (s.Texture(target, samples: 4), s.Texture(target | sampled, 1, 1))), ResolveMismatch(4, 1, destinationSize: 1));
            Row($"{form} format mismatch", Resolve(s => (s.Texture(target, samples: 4), s.Texture(target | sampled, format: GpuPixelFormat.B8G8R8A8UNorm))), ResolveMismatch(4, 1, destinationFormat: GpuPixelFormat.B8G8R8A8UNorm));
            Row($"{form} onto itself", Resolve(s => { var a = s.Texture(target, samples: 4); return (a, a); }), ResolveMismatch(4, 4));
            Row($"{form} depth", Resolve(s => (s.Texture(depth, samples: 4, format: depthStencil), s.Texture(depth, format: depthStencil))),
                ResolveMismatch(4, 1, sourceFormat: depthStencil));
            Released($"{form} released source", Resolve(s => { var b = s.Texture(target | sampled); return (s.Released(target, 4), b); }));
        }

        Row("mip generation", s => { var l = s.List(); var a = s.Texture(chain, mips: 2); return () => l.GenerateMipmaps(a); }, Records);
        Row("mip generation over layers", s => { var l = s.List(); var a = s.Texture(chain, mips: 2, layers: 2); return () => l.GenerateMipmaps(a); }, Records);
        Row("mip generation over cube faces", s => { var l = s.List(); var a = s.Texture(chain | GpuTextureUsage.Cubemap, mips: 2); return () => l.GenerateMipmaps(a); }, Records);
        ClosedList("mip generation", (s, state) => { var l = s.List(state); var a = s.Texture(chain, mips: 2); return () => l.GenerateMipmaps(a); });
        foreach (var state in closed)
        {
            Row($"mip generation on one mip, {state}", s => { var l = s.List(state); var a = s.Texture(chain); return () => l.GenerateMipmaps(a); }, state == ListState.Disposed ? ListReleased : MipChain(1, false));
            Row($"mip generation null texture, {state}", s => { var l = s.List(state); return () => l.GenerateMipmaps(null!); }, Missing(MipContext));
        }
        Row("mip generation null texture", s => { var l = s.List(); return () => l.GenerateMipmaps(null!); }, Missing(MipContext));
        Row("mip generation foreign texture", s => { var l = s.List(); return () => l.GenerateMipmaps(new ForeignTexture()); }, Foreign(MipContext));
        Row("mip generation on one mip", s => { var l = s.List(); var a = s.Texture(chain); return () => l.GenerateMipmaps(a); }, MipChain(1, false));
        Row("mip generation on staging", s => { var l = s.List(); var a = s.Texture(staging, mips: 2); return () => l.GenerateMipmaps(a); }, MipChain(2, true));
        Row("mip generation on a depth chain", s => { var l = s.List(); var a = s.Texture(depth, mips: 2, format: depthStencil); return () => l.GenerateMipmaps(a); }, Unavailable);
        Released("mip generation on a released texture", s => { var l = s.List(); var a = s.Texture(chain, mips: 2); a.Dispose(); return () => l.GenerateMipmaps(a); });

        ClosedList("buffer copy", (s, state) => { var l = s.List(state); var a = s.Buffer(GpuBufferUsage.VertexBuffer); var b = s.Buffer(GpuBufferUsage.Staging); return () => l.CopyBuffer(a, 0, b, 0, 4); });

        Row("map for write", s => { var a = s.Texture(staging); return () => { device.Map(a, GpuMapMode.Write); device.Unmap(a); }; }, Returns);
        Row("map for read", s => { var a = s.Texture(staging); return () => { device.Map(a, GpuMapMode.Read); device.Unmap(a); }; }, Returns);
        Row("map multisampled staging", s => { var a = s.Texture(staging, samples: 4); return () => { device.Map(a, GpuMapMode.Write); device.Unmap(a); }; }, Returns);
        Row("map layered mip chain", s => { var a = s.Texture(staging, mips: 2, layers: 2); return () => { device.Map(a, GpuMapMode.Write); device.Unmap(a); }; }, Returns);
        Row("map null texture", _ => () => device.Map((IGpuTexture)null!, GpuMapMode.Read), Null("texture"));
        Row("map foreign texture", _ => () => device.Map(new ForeignTexture(), GpuMapMode.Read), Foreign(AccessContext));
        Row("map image", s => { var a = s.Texture(sampled); return () => device.Map(a, GpuMapMode.Read); }, StagingRequired);
        Row("map released image", s => { var a = s.Released(sampled); return () => device.Map(a, GpuMapMode.Read); }, StagingRequired);
        Row("map image with unknown mode", s => { var a = s.Texture(sampled); return () => device.Map(a, (GpuMapMode)99); }, StagingRequired);
        Row("map mapped texture", s => { var a = s.Mapped(GpuMapMode.Read); return () => device.Map(a, GpuMapMode.Read); }, MapState(GpuStagingMapRefusal.AlreadyMapped, GpuMapMode.Read, GpuMapMode.Read));
        Row("map mapped texture in another mode", s => { var a = s.Mapped(GpuMapMode.Write); return () => device.Map(a, GpuMapMode.Read); }, MapState(GpuStagingMapRefusal.AlreadyMapped, GpuMapMode.Write, GpuMapMode.Read));
        Row("map with unknown mode", s => { var a = s.Texture(staging); return () => { device.Map(a, (GpuMapMode)99); device.Unmap(a); }; }, Argument("staging"));
        Released("map released staging", s => { var a = s.Released(staging); return () => device.Map(a, GpuMapMode.Read); });
        Row("unmap unmapped texture", s => { var a = s.Texture(staging); return () => device.Unmap(a); }, MapState(GpuStagingMapRefusal.NotMapped));
        Row("unmap twice", s => { var a = s.Texture(staging); device.Map(a, GpuMapMode.Write); device.Unmap(a); return () => device.Unmap(a); }, MapState(GpuStagingMapRefusal.NotMapped));
        Row("unmap null texture", _ => () => device.Unmap((IGpuTexture)null!), Null("texture"));
        Row("unmap foreign texture", _ => () => device.Unmap(new ForeignTexture()), Foreign(AccessContext));
        Row("unmap image", s => { var a = s.Texture(sampled); return () => device.Unmap(a); }, StagingRequired);
        Released("unmap released staging", s => { var a = s.Released(staging); return () => device.Unmap(a); });
        Row("fenced map after completion", s =>
        {
            var a = s.Texture(target); var b = s.Texture(staging); var fence = s.Fence();
            using (var l = device.Factory.CreateCommandList())
            {
                l.Begin();
                l.CopyTexture(a, b);
                l.End();
                device.Submit(l, fence);
            }
            device.WaitForIdle();
            return () => { readback.MapForRead(b, fence); device.Unmap(b); };
        }, Returns);
        Row("fenced map before completion", s => { var a = s.Texture(staging); var f = s.Fence(); return () => readback.MapForRead(a, f); }, MapState(GpuStagingMapRefusal.CompletionNotSignaled));
        Row("fenced map of a mapped texture before completion", s => { var a = s.Mapped(GpuMapMode.Read); var f = s.Fence(); return () => readback.MapForRead(a, f); },
            MapState(GpuStagingMapRefusal.AlreadyMapped, GpuMapMode.Read, GpuMapMode.Read));
        Row("fenced map null fence", s => { var a = s.Texture(staging); return () => readback.MapForRead(a, null!); }, Null("fence"));
        Row("fenced map null texture and fence", _ => () => readback.MapForRead(null!, null!), Null("fence"));
        Row("fenced map null texture", s => { var f = s.Fence(); return () => readback.MapForRead(null!, f); }, Null("texture"));
        Row("fenced map null texture with foreign fence", _ => () => readback.MapForRead(null!, new ForeignFence()), Null("texture"));
        Row("fenced map foreign texture", s => { var f = s.Fence(); return () => readback.MapForRead(new ForeignTexture(), f); }, Foreign(AccessContext));
        Row("fenced map foreign fence", s => { var a = s.Texture(staging); return () => readback.MapForRead(a, new ForeignFence()); }, Operand(GpuResourceOwnershipRefusal.ForeignBackend, nameof(IGpuFencedReadback.MapForRead), typeof(ForeignFence), "fence", "fence"));
        Row("fenced map image", s => { var a = s.Texture(sampled); var f = s.Fence(); return () => readback.MapForRead(a, f); }, StagingRequired);
        Released("fenced map released staging", s => { var a = s.Released(staging); var f = s.Fence(); return () => readback.MapForRead(a, f); });
        Released("fenced map released fence", s => { var a = s.Texture(staging); var f = s.Fence(released: true); return () => readback.MapForRead(a, f); }, "fence");

        MapLayout("map reports the first subresource of a layered R8 chain", s => s.Texture(staging, 3, 3, 2, 2, format: GpuPixelFormat.R8UNorm), (3, 9));
        MapLayout("map reports the depth stride of D32S8 staging", s => s.Texture(staging, format: depthStencil), (8, 16));
        Row("fenced map of an image with a foreign fence", s => { var a = s.Texture(sampled); return () => readback.MapForRead(a, new ForeignFence()); }, StagingRequired);
        Row("fenced map of an image with a released fence", s => { var a = s.Texture(sampled); var f = s.Fence(released: true); return () => readback.MapForRead(a, f); }, StagingRequired);

        byte[] full = new byte[16];
        byte[] half = new byte[8];
        foreach (bool six in new[] { false, true })
        {
            string form = six ? "six-argument update" : "eight-argument update";
            Func<TransferStage, Action> Update(Func<TransferStage, IGpuTexture> make, byte[] data, uint x = 0, uint y = 0,
                uint width = 2, uint height = 2, uint mip = 0, uint layer = 0) => s =>
            {
                var a = make(s);
                return six ? () => device.UpdateTexture(a, data, x, y, width, height)
                    : () => device.UpdateTexture(a, data, x, y, width, height, mip, layer);
            };
            foreach (var (kind, usage) in new[] { ("image", sampled), ("staging", staging) })
            {
                string name = $"{form} of {kind}";
                var accepted = usage == staging ? Returns : Records;
                Row(name, Update(s => s.Texture(usage), full), accepted);
                Row($"{name} with spare payload", Update(s => s.Texture(usage), new byte[32]), accepted);
                Row($"{name} null payload", Update(s => s.Texture(usage), null!), Null("data"));
                Row($"{name} past the right edge", Update(s => s.Texture(usage), full, x: 1), Region("x", 1));
                Row($"{name} past the bottom edge", Update(s => s.Texture(usage), full, y: 1), Region("y", 1));
                Row($"{name} past both edges", Update(s => s.Texture(usage), full, 1, 1), Region("x", 1));
                Row($"{name} short payload", Update(s => s.Texture(usage), half), Argument("data"));
                Row($"{name} empty payload", Update(s => s.Texture(usage), []), Argument("data"));
                Row($"{name} past the edge with short payload", Update(s => s.Texture(usage), half, x: 1), Region("x", 1));
                Row($"{name} released with short payload", Update(s => s.Released(usage), half), Argument("data"));
                Row($"{name} empty region", Update(s => s.Texture(usage), full, width: 0), Argument("texture"));
                Released($"{name} released", Update(s => s.Released(usage), full));
                Row($"{name} at the last texel", Update(s => s.Texture(usage), new byte[4], 1, 1, 1, 1), accepted);
                if (six) continue;
                Row($"{name} at the last subresource", Update(s => s.Texture(usage, mips: 2, layers: usage == staging ? 2u : 1u), new byte[4], 0, 0, 1, 1, 1, usage == staging ? 1u : 0u), accepted);
                Row($"{name} missing mip", Update(s => s.Texture(usage), full, mip: 1), UploadPlane("mipLevel", 1, 1));
                Row($"{name} missing layer", Update(s => s.Texture(usage), full, layer: 1), UploadPlane("arrayLayer", 1, 1));
                Row($"{name} missing mip and layer", Update(s => s.Texture(usage), full, mip: 1, layer: 1), UploadPlane("arrayLayer", 1, 1));
                Row($"{name} missing mip past the edge", Update(s => s.Texture(usage), full, x: 9, mip: 1), UploadPlane("mipLevel", 1, 1));
                Row($"{name} missing layer with null payload", Update(s => s.Texture(usage), null!, layer: 1), Null("data"));
                Row($"{name} missing layer with short payload", Update(s => s.Texture(usage), half, layer: 1), UploadPlane("arrayLayer", 1, 1));
            }
            Row($"{form} null texture", Update(_ => null!, full), Null("texture"));
            Row($"{form} null texture and payload", Update(_ => null!, null!), Null("data"));
            Row($"{form} foreign texture", Update(_ => new ForeignTexture(), full), Foreign(AccessContext));
            Row($"{form} of multisampled staging", Update(s => s.Texture(staging, samples: 4), full), Returns);
            Row($"{form} of multisampled image", Update(s => s.Texture(target, samples: 4), full), Multisampled("texture", 1, 4));
            Row($"{form} of multisampled image with spare payload", Update(s => s.Texture(target, samples: 4), new byte[32]), Multisampled("texture", 1, 4));
            Row($"{form} of multisampled image short payload", Update(s => s.Texture(target, samples: 4), half), Argument("data"));
            Row($"{form} of multisampled image empty payload", Update(s => s.Texture(target, samples: 4), []), Argument("data"));
            Row($"{form} of multisampled image null payload", Update(s => s.Texture(target, samples: 4), null!), Null("data"));
            Row($"{form} of multisampled image past the edge", Update(s => s.Texture(target, samples: 4), full, x: 1), Region("x", 1));
            Row($"{form} of multisampled image empty region", Update(s => s.Texture(target, samples: 4), full, width: 0), Argument("texture"));
            Row($"{form} of mapped staging", Update(s => s.Mapped(), full), MapState(GpuStagingMapRefusal.UsedWhileMapped, GpuMapMode.Write, command: nameof(IGpuDevice.UpdateTexture)));
            // R109: the corrected four-byte depth stride of #2028 accepts the payload the five-byte stride refused.
            Row($"{form} of D32S8 image at the depth stride", Update(s => s.Texture(depth, format: depthStencil), full), Records);
            Row($"{form} of D32S8 staging at the depth stride", Update(s => s.Texture(staging, format: depthStencil), full), Returns);
            Row($"{form} of D32S8 image below the depth stride", Update(s => s.Texture(depth, format: depthStencil), new byte[15]), Argument("data"));
            if (six) continue;
            Row($"{form} of multisampled image missing layer", Update(s => s.Texture(target, samples: 4), full, layer: 1), UploadPlane("arrayLayer", 1, 1));
            Row($"{form} of multisampled image missing mip", Update(s => s.Texture(target, samples: 4), full, mip: 1), UploadPlane("mipLevel", 1, 1));
            Row($"{form} of the last cube face", Update(s => s.Texture(cube), full, layer: 5), Records);
            Row($"{form} past the last cube face", Update(s => s.Texture(cube), full, layer: 6), UploadPlane("arrayLayer", 6, 6));
        }

        return [.. rows];
    }
}
