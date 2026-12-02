using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;

namespace KhaozEngine.Tests.Gpu.VulkanCandidate;

public sealed partial class CandidateTests
{
    // Every row's first expectation is what the pre-S4 control at a5bd9d17d did, as the frozen-provider probe replays it.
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
        const TransferWhy recordingFirst = TransferWhy.RecordingStateFirst;
        const TransferWhy singleSample = TransferWhy.SingleSampleTransfer;
        const TransferWhy imagePlane = TransferWhy.ImageSubresource;
        ListState[] closed = [ListState.Unbegun, ListState.Sealed, ListState.Disposed];
        var readback = (IGpuFencedReadback)device;
        var rows = new List<TransferRow>();

        void Same(string name, Func<TransferStage, Action> arrange, TransferExpect prior)
            => rows.Add(new(name, arrange, prior));
        void Changed(string name, Func<TransferStage, Action> arrange, TransferExpect prior, TransferExpect now,
            TransferWhy why) => rows.Add(new(name, arrange, prior, now, why));
        void CandidateOnly(string name, Func<TransferStage, Action> arrange, TransferExpect candidate)
            => rows.Add(new(name, arrange, Accepts, Candidate: candidate, Difference: TransferWhy.CandidateOnlyCheck));
        void Disposal(string name, Func<TransferStage, Action> arrange, TransferExpect? prior = null)
            => rows.Add(new(name, arrange, prior ?? Undefined, Candidate: OperandReleased,
                Difference: TransferWhy.OperandDisposal));
        TransferExpect Closed(ListState state) => state == ListState.Disposed ? ListReleased : NotRecording;
        void ClosedList(string name, Func<TransferStage, ListState, Action> arrange)
        {
            foreach (var state in closed)
            {
                if (state == ListState.Unbegun)
                    Changed($"{name}, {state}", s => arrange(s, state), Faults, NotRecording, recordingFirst);
                else
                    Same($"{name}, {state}", s => arrange(s, state), Closed(state));
            }
        }

        Same("copy image to staging", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Accepts);
        Same("copy staging to image", s => { var l = s.List(); var a = s.Texture(staging); var b = s.Texture(sampled); return () => l.CopyTexture(a, b); }, Accepts);
        Same("copy image to image", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(sampled); return () => l.CopyTexture(a, b); }, Accepts);
        Same("copy staging to staging", s => { var l = s.List(); var a = s.Texture(staging); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Accepts);
        Same("copy depth to staging", s => { var l = s.List(); var a = s.Texture(depth, format: depthStencil); var b = s.Texture(staging, format: depthStencil); return () => l.CopyTexture(a, b); }, Accepts);
        ClosedList("copy", (s, state) => { var l = s.List(state); var a = s.Texture(target); var b = s.Texture(staging); return () => l.CopyTexture(a, b); });
        ClosedList("copy multisampled image to staging", (s, state) => { var l = s.List(state); var a = s.Texture(target, samples: 4); var b = s.Texture(staging, samples: 4); return () => l.CopyTexture(a, b); });
        foreach (var state in closed)
        {
            Same($"copy shape mismatch, {state}", s => { var l = s.List(state); var a = s.Texture(target); var b = s.Texture(staging, width: 4); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationWidth: 4));
            Same($"copy null source, {state}", s => { var l = s.List(state); var b = s.Texture(staging); return () => l.CopyTexture(null!, b); }, Missing);
        }
        Same("copy null source", s => { var l = s.List(); var b = s.Texture(staging); return () => l.CopyTexture(null!, b); }, Missing);
        Same("copy null destination", s => { var l = s.List(); var a = s.Texture(target); return () => l.CopyTexture(a, null!); }, Missing);
        Same("copy foreign source", s => { var l = s.List(); var b = s.Texture(staging); return () => l.CopyTexture(new ForeignTexture(), b); }, Foreign);
        Same("copy foreign destination", s => { var l = s.List(); var a = s.Texture(target); return () => l.CopyTexture(a, new ForeignTexture()); }, Foreign);
        Same("copy width mismatch", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(staging, width: 4); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationWidth: 4));
        Same("copy mip mismatch", s => { var l = s.List(); var a = s.Texture(sampled, mips: 2); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, ShapeMismatch(sourceMips: 2));
        Same("copy layer mismatch", s => { var l = s.List(); var a = s.Texture(sampled, layers: 2); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, ShapeMismatch(sourceLayers: 2));
        Same("copy format mismatch", s => { var l = s.List(); var a = s.Texture(target); var b = s.Texture(staging, format: GpuPixelFormat.B8G8R8A8UNorm); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationFormat: GpuPixelFormat.B8G8R8A8UNorm));
        Same("copy multisampled shape mismatch", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(staging, width: 4, samples: 4); return () => l.CopyTexture(a, b); }, ShapeMismatch(destinationWidth: 4));
        Changed("copy multisampled image to staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(staging, samples: 4); return () => l.CopyTexture(a, b); }, Accepts, Multisampled("src", 4, 4), singleSample);
        Changed("copy multisampled image to single-sample staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(staging); return () => l.CopyTexture(a, b); }, Accepts, Multisampled("src", 4, 1), singleSample);
        Changed("copy staging to multisampled image", s => { var l = s.List(); var a = s.Texture(staging, samples: 4); var b = s.Texture(target, samples: 4); return () => l.CopyTexture(a, b); }, Accepts, Multisampled("dst", 4, 4), singleSample);
        Changed("copy multisampled image to mapped staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Mapped(samples: 4); return () => l.CopyTexture(a, b); }, Accepts, Multisampled("src", 4, 4), singleSample);
        Same("copy multisampled image to multisampled image", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(target, samples: 4); return () => l.CopyTexture(a, b); }, Accepts);
        CandidateOnly("copy multisampled image to single-sample image", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Texture(sampled); return () => l.CopyTexture(a, b); }, Argument("dst"));
        CandidateOnly("copy a texture onto itself", s => { var l = s.List(); var a = s.Texture(target); return () => l.CopyTexture(a, a); }, Argument("dst"));
        CandidateOnly("copy depth image to color image", s => { var l = s.List(); var a = s.Texture(depth, format: depthFloat); var b = s.Texture(sampled, format: depthFloat); return () => l.CopyTexture(a, b); }, Argument("dst"));
        CandidateOnly("copy image to mapped staging", s => { var l = s.List(); var a = s.Texture(target); var b = s.Mapped(); return () => l.CopyTexture(a, b); }, MapState(GpuStagingMapRefusal.UsedWhileMapped, GpuMapMode.Write));
        Disposal("copy released source image", s => { var l = s.List(); var b = s.Texture(staging); var a = s.Released(target); return () => l.CopyTexture(a, b); });
        Disposal("copy released destination staging", s => { var l = s.List(); var a = s.Texture(target); var b = s.Released(staging); return () => l.CopyTexture(a, b); });
        Disposal("copy multisampled image to released staging", s => { var l = s.List(); var a = s.Texture(target, samples: 4); var b = s.Released(staging, 4); return () => l.CopyTexture(a, b); });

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
            void SubSame(string name, Func<TransferStage, (IGpuTexture, uint, uint, IGpuTexture, uint, uint, uint, uint)> make, TransferExpect prior)
                => Same($"{form} {name}", Sub((s, _) => make(s)), prior);
            void SubChanged(string name, Func<TransferStage, (IGpuTexture, uint, uint, IGpuTexture, uint, uint, uint, uint)> make, TransferExpect now, TransferWhy why)
                => Changed($"{form} {name}", Sub((s, _) => make(s)), Accepts, now, why);
            void SubCandidate(string name, Func<TransferStage, (IGpuTexture, uint, uint, IGpuTexture, uint, uint, uint, uint)> make, TransferExpect candidate)
                => CandidateOnly($"{form} {name}", Sub((s, _) => make(s)), candidate);
            void SubClosed(string name, Func<TransferStage, (IGpuTexture, uint, uint, IGpuTexture, uint, uint, uint, uint)> make)
                => ClosedList($"{form} {name}", (s, state) => Sub((stage, _) => make(stage), state)(s));

            SubSame("image to staging", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 0, 2, 2), Accepts);
            SubSame("staging to image", s => (s.Texture(staging), 0, 0, s.Texture(sampled), 0, 0, 2, 2), Accepts);
            SubSame("image to image", s => (s.Texture(target), 0, 0, s.Texture(sampled), 0, 0, 2, 2), Accepts);
            SubSame("staging to staging", s => (s.Texture(staging), 0, 0, s.Texture(staging), 0, 0, 2, 2), Accepts);
            SubSame("last cube face to staging", s => (s.Texture(cube), 0, 5, s.Texture(staging), 0, 0, 2, 2), Accepts);
            SubClosed("copy", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 0, 2, 2));
            SubClosed("multisampled image to staging", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2));
            SubClosed("missing staging source mip", s => (s.Texture(staging), 1, 0, s.Texture(sampled), 0, 0, 2, 2));
            SubClosed("missing image source mip", s => (s.Texture(target), 1, 0, s.Texture(staging), 0, 0, 2, 2));
            foreach (var state in closed)
                Same($"{form} null source, {state}", Sub((s, _) => (null!, 0, 0, s.Texture(staging), 0, 0, 2, 2), state), Missing);
            SubSame("null source", s => (null!, 0, 0, s.Texture(staging), 0, 0, 2, 2), Missing);
            SubSame("null destination", s => (s.Texture(target), 0, 0, null!, 0, 0, 2, 2), Missing);
            SubSame("foreign source", s => (new ForeignTexture(), 0, 0, s.Texture(staging), 0, 0, 2, 2), Foreign);
            SubSame("foreign destination", s => (s.Texture(target), 0, 0, new ForeignTexture(), 0, 0, 2, 2), Foreign);
            SubSame("missing staging source mip", s => (s.Texture(staging), 1, 0, s.Texture(sampled), 0, 0, 2, 2), Plane(1, 0));
            SubSame("missing staging source layer", s => (s.Texture(staging), 0, 1, s.Texture(sampled), 0, 0, 2, 2), Plane(0, 1));
            SubSame("missing staging source mip and layer", s => (s.Texture(staging), 1, 1, s.Texture(sampled), 0, 0, 2, 2), Plane(1, 1));
            SubSame("missing staging source mip to staging", s => (s.Texture(staging), 1, 0, s.Texture(staging), 0, 0, 2, 2), Plane(1, 0));
            SubSame("missing mip on mapped staging source", s => (s.Mapped(), 1, 0, s.Texture(sampled), 0, 0, 2, 2), Plane(1, 0));
            SubSame("multisampled image with missing staging source mip", s => (s.Texture(staging, samples: 4), 1, 0, s.Texture(target, samples: 4), 0, 0, 2, 2), Plane(1, 0));
            SubChanged("missing image source mip to staging", s => (s.Texture(target), 1, 0, s.Texture(staging), 0, 0, 2, 2), Plane(1, 0), imagePlane);
            SubChanged("missing image source layer to staging", s => (s.Texture(target), 0, 1, s.Texture(staging), 0, 0, 2, 2), Plane(0, 1), imagePlane);
            SubChanged("missing image source mip to image", s => (s.Texture(target), 1, 0, s.Texture(sampled), 0, 0, 2, 2), Plane(1, 0), imagePlane);
            SubChanged("multisampled image with missing source mip", s => (s.Texture(target, samples: 4), 1, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2), Plane(1, 0), imagePlane);
            SubChanged("multisampled image with missing source layer", s => (s.Texture(target, samples: 4), 0, 1, s.Texture(staging, samples: 4), 0, 0, 2, 2), Plane(0, 1), imagePlane);
            SubChanged("multisampled image to staging", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 0, 2, 2), Multisampled("src", 4, 4), singleSample);
            SubChanged("staging to multisampled image", s => (s.Texture(staging, samples: 4), 0, 0, s.Texture(target, samples: 4), 0, 0, 2, 2), Multisampled("dst", 4, 4), singleSample);
            SubChanged("multisampled image to mapped staging", s => (s.Texture(target, samples: 4), 0, 0, s.Mapped(samples: 4), 0, 0, 2, 2), Multisampled("src", 4, 4), singleSample);
            SubChanged("multisampled image with an empty region", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 0, 0, 2), Multisampled("src", 4, 4), singleSample);
            SubSame("multisampled image to multisampled image", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(target, samples: 4), 0, 0, 2, 2), Accepts);
            SubCandidate("multisampled image to single-sample image", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(sampled), 0, 0, 2, 2), Argument("dst"));
            SubCandidate("empty region", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 0, 0, 2), Argument("src"));
            SubCandidate("region beyond the image", s => (s.Texture(staging), 0, 0, s.Texture(sampled), 0, 0, 4, 4), Argument("src"));
            SubCandidate("texel size mismatch", s => (s.Texture(staging), 0, 0, s.Texture(staging, format: GpuPixelFormat.R8UNorm), 0, 0, 2, 2), Argument("dst"));
            SubCandidate("one plane onto itself", s => { var a = s.Texture(target); return (a, 0, 0, a, 0, 0, 2, 2); }, Argument("dst"));
            SubCandidate("depth image to color image", s => (s.Texture(depth, format: depthFloat), 0, 0, s.Texture(sampled, format: depthFloat), 0, 0, 2, 2), Argument("dst"));
            SubCandidate("mapped staging source", s => (s.Mapped(), 0, 0, s.Texture(sampled), 0, 0, 2, 2), MapState(GpuStagingMapRefusal.UsedWhileMapped, GpuMapMode.Write));
            Disposal($"{form} released source image", Sub((s, _) => (s.Released(target), 0, 0, s.Texture(staging), 0, 0, 2, 2)));
            Disposal($"{form} released destination staging", Sub((s, _) => (s.Texture(target), 0, 0, s.Released(staging), 0, 0, 2, 2)));
            if (six) continue;
            SubSame("missing staging destination mip", s => (s.Texture(target), 0, 0, s.Texture(staging), 1, 0, 2, 2), Plane(1, 0));
            SubSame("missing staging destination layer", s => (s.Texture(target), 0, 0, s.Texture(staging), 0, 1, 2, 2), Plane(0, 1));
            SubSame("missing staging source mip and destination layer", s => (s.Texture(staging), 1, 0, s.Texture(staging), 0, 1, 2, 2), Plane(1, 0));
            SubSame("missing image source layer and staging destination mip", s => (s.Texture(target), 0, 1, s.Texture(staging), 1, 0, 2, 2), Plane(1, 0));
            SubSame("multisampled image with missing staging destination mip", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 1, 0, 2, 2), Plane(1, 0));
            SubSame("multisampled image with missing staging destination layer", s => (s.Texture(target, samples: 4), 0, 0, s.Texture(staging, samples: 4), 0, 1, 2, 2), Plane(0, 1));
            SubChanged("missing image destination mip", s => (s.Texture(staging), 0, 0, s.Texture(sampled), 1, 0, 2, 2), Plane(1, 0), imagePlane);
            SubChanged("missing image destination layer", s => (s.Texture(target), 0, 0, s.Texture(sampled), 0, 1, 2, 2), Plane(0, 1), imagePlane);
            SubChanged("missing multisampled image destination mip", s => (s.Texture(staging, samples: 4), 0, 0, s.Texture(target, samples: 4), 1, 0, 2, 2), Plane(1, 0), imagePlane);
            SubChanged("cube face past the last", s => (s.Texture(cube), 0, 6, s.Texture(staging), 0, 0, 2, 2), Plane(0, 6, 1, 6), imagePlane);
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
            Same(form, Resolve(s => (s.Texture(target, samples: 4), s.Texture(target | sampled))), Accepts);
            ClosedList(form, (s, state) => Resolve(stage => (stage.Texture(target, samples: 4), stage.Texture(target | sampled)), state)(s));
            foreach (var state in closed)
            {
                Same($"{form} single-sample source, {state}", Resolve(s => (s.Texture(target), s.Texture(target | sampled)), state), state == ListState.Disposed ? ListReleased : ResolveMismatch(1, 1));
                Same($"{form} null source, {state}", Resolve(s => (null!, s.Texture(target | sampled)), state), Missing);
            }
            Same($"{form} null source", Resolve(s => (null!, s.Texture(target | sampled))), Missing);
            Same($"{form} null destination", Resolve(s => (s.Texture(target, samples: 4), null!)), Missing);
            Same($"{form} foreign source", Resolve(s => (new ForeignTexture(), s.Texture(target | sampled))), Foreign);
            Same($"{form} foreign destination", Resolve(s => (s.Texture(target, samples: 4), new ForeignTexture())), Foreign);
            Same($"{form} single-sample source", Resolve(s => (s.Texture(target), s.Texture(target | sampled))), ResolveMismatch(1, 1));
            Same($"{form} multisampled destination", Resolve(s => (s.Texture(target, samples: 4), s.Texture(target, samples: 4))), ResolveMismatch(4, 4));
            Same($"{form} staging source", Resolve(s => (s.Texture(staging, samples: 4), s.Texture(target | sampled))), ResolveMismatch(4, 1, sourceStaging: true));
            Same($"{form} staging destination", Resolve(s => (s.Texture(target, samples: 4), s.Texture(staging))), ResolveMismatch(4, 1, destinationStaging: true));
            Same($"{form} size mismatch", Resolve(s => (s.Texture(target, samples: 4), s.Texture(target | sampled, 1, 1))), ResolveMismatch(4, 1, destinationWidth: 1));
            Same($"{form} format mismatch", Resolve(s => (s.Texture(target, samples: 4), s.Texture(target | sampled, format: GpuPixelFormat.B8G8R8A8UNorm))), ResolveMismatch(4, 1, destinationFormat: GpuPixelFormat.B8G8R8A8UNorm));
            Same($"{form} onto itself", Resolve(s => { var a = s.Texture(target, samples: 4); return (a, a); }), ResolveMismatch(4, 4));
            CandidateOnly($"{form} depth", Resolve(s => (s.Texture(depth, samples: 4, format: depthStencil), s.Texture(depth, format: depthStencil))),
                Transfer(GpuTextureTransferRefusal.ResolveShapeMismatch, "destination", e => (e.SourceSampleCount, e.DestinationSampleCount), ((uint?)4, (uint?)1)));
            Disposal($"{form} released source", Resolve(s => { var b = s.Texture(target | sampled); return (s.Released(target, 4), b); }));
        }

        Same("mip generation", s => { var l = s.List(); var a = s.Texture(chain, mips: 2); return () => l.GenerateMipmaps(a); }, Accepts);
        Same("mip generation over layers", s => { var l = s.List(); var a = s.Texture(chain, mips: 2, layers: 2); return () => l.GenerateMipmaps(a); }, Accepts);
        Same("mip generation over cube faces", s => { var l = s.List(); var a = s.Texture(chain | GpuTextureUsage.Cubemap, mips: 2); return () => l.GenerateMipmaps(a); }, Accepts);
        ClosedList("mip generation", (s, state) => { var l = s.List(state); var a = s.Texture(chain, mips: 2); return () => l.GenerateMipmaps(a); });
        foreach (var state in closed)
        {
            Same($"mip generation on one mip, {state}", s => { var l = s.List(state); var a = s.Texture(chain); return () => l.GenerateMipmaps(a); }, state == ListState.Disposed ? ListReleased : MipChain(1, false));
            Same($"mip generation null texture, {state}", s => { var l = s.List(state); return () => l.GenerateMipmaps(null!); }, Missing);
        }
        Same("mip generation null texture", s => { var l = s.List(); return () => l.GenerateMipmaps(null!); }, Missing);
        Same("mip generation foreign texture", s => { var l = s.List(); return () => l.GenerateMipmaps(new ForeignTexture()); }, Foreign);
        Same("mip generation on one mip", s => { var l = s.List(); var a = s.Texture(chain); return () => l.GenerateMipmaps(a); }, MipChain(1, false));
        Same("mip generation on staging", s => { var l = s.List(); var a = s.Texture(staging, mips: 2); return () => l.GenerateMipmaps(a); }, MipChain(2, true));
        CandidateOnly("mip generation on a depth chain", s => { var l = s.List(); var a = s.Texture(depth, mips: 2, format: depthStencil); return () => l.GenerateMipmaps(a); }, Unavailable);
        Disposal("mip generation on a released texture", s => { var l = s.List(); var a = s.Texture(chain, mips: 2); a.Dispose(); return () => l.GenerateMipmaps(a); });

        ClosedList("buffer copy", (s, state) => { var l = s.List(state); var a = s.Buffer(GpuBufferUsage.VertexBuffer); var b = s.Buffer(GpuBufferUsage.Staging); return () => l.CopyBuffer(a, 0, b, 0, 4); });

        Same("map for write", s => { var a = s.Texture(staging); return () => { device.Map(a, GpuMapMode.Write); device.Unmap(a); }; }, Accepts);
        Same("map for read", s => { var a = s.Texture(staging); return () => { device.Map(a, GpuMapMode.Read); device.Unmap(a); }; }, Accepts);
        Same("map multisampled staging", s => { var a = s.Texture(staging, samples: 4); return () => { device.Map(a, GpuMapMode.Write); device.Unmap(a); }; }, Accepts);
        Same("map layered mip chain", s => { var a = s.Texture(staging, mips: 2, layers: 2); return () => { device.Map(a, GpuMapMode.Write); device.Unmap(a); }; }, Accepts);
        Same("map null texture", _ => () => device.Map((IGpuTexture)null!, GpuMapMode.Read), Null("texture"));
        Same("map foreign texture", _ => () => device.Map(new ForeignTexture(), GpuMapMode.Read), Foreign);
        Same("map image", s => { var a = s.Texture(sampled); return () => device.Map(a, GpuMapMode.Read); }, StagingRequired);
        Same("map released image", s => { var a = s.Released(sampled); return () => device.Map(a, GpuMapMode.Read); }, StagingRequired);
        Same("map image with unknown mode", s => { var a = s.Texture(sampled); return () => device.Map(a, (GpuMapMode)99); }, StagingRequired);
        Same("map mapped texture", s => { var a = s.Mapped(GpuMapMode.Read); return () => device.Map(a, GpuMapMode.Read); }, MapState(GpuStagingMapRefusal.AlreadyMapped, GpuMapMode.Read, GpuMapMode.Read));
        Same("map mapped texture in another mode", s => { var a = s.Mapped(GpuMapMode.Write); return () => device.Map(a, GpuMapMode.Read); }, MapState(GpuStagingMapRefusal.AlreadyMapped, GpuMapMode.Write, GpuMapMode.Read));
        CandidateOnly("map with unknown mode", s => { var a = s.Texture(staging); return () => { device.Map(a, (GpuMapMode)99); device.Unmap(a); }; }, Argument("staging"));
        Disposal("map released staging", s => { var a = s.Released(staging); return () => device.Map(a, GpuMapMode.Read); });
        Same("unmap unmapped texture", s => { var a = s.Texture(staging); return () => device.Unmap(a); }, MapState(GpuStagingMapRefusal.NotMapped));
        Same("unmap twice", s => { var a = s.Texture(staging); device.Map(a, GpuMapMode.Write); device.Unmap(a); return () => device.Unmap(a); }, MapState(GpuStagingMapRefusal.NotMapped));
        Same("unmap null texture", _ => () => device.Unmap((IGpuTexture)null!), Null("texture"));
        Same("unmap foreign texture", _ => () => device.Unmap(new ForeignTexture()), Foreign);
        Same("unmap image", s => { var a = s.Texture(sampled); return () => device.Unmap(a); }, StagingRequired);
        Disposal("unmap released staging", s => { var a = s.Released(staging); return () => device.Unmap(a); }, MapState(GpuStagingMapRefusal.NotMapped));
        Same("fenced map after completion", s =>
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
        }, Accepts);
        Same("fenced map before completion", s => { var a = s.Texture(staging); var f = s.Fence(); return () => readback.MapForRead(a, f); }, MapState(GpuStagingMapRefusal.CompletionNotSignaled));
        // The candidate refuses an open map from registry state, which a fenced map may not take the device lock to outrank.
        rows.Add(new("fenced map of a mapped texture before completion", s => { var a = s.Mapped(GpuMapMode.Read); var f = s.Fence(); return () => readback.MapForRead(a, f); },
            MapState(GpuStagingMapRefusal.CompletionNotSignaled),
            Candidate: MapState(GpuStagingMapRefusal.AlreadyMapped, GpuMapMode.Read, GpuMapMode.Read), Difference: TransferWhy.LockFreeMapState));
        Same("fenced map null fence", s => { var a = s.Texture(staging); return () => readback.MapForRead(a, null!); }, Null("fence"));
        Same("fenced map null texture and fence", _ => () => readback.MapForRead(null!, null!), Null("fence"));
        Same("fenced map null texture", s => { var f = s.Fence(); return () => readback.MapForRead(null!, f); }, Null("texture"));
        Same("fenced map null texture with foreign fence", _ => () => readback.MapForRead(null!, new ForeignFence()), Null("texture"));
        Same("fenced map foreign texture", s => { var f = s.Fence(); return () => readback.MapForRead(new ForeignTexture(), f); }, Foreign);
        Same("fenced map foreign fence", s => { var a = s.Texture(staging); return () => readback.MapForRead(a, new ForeignFence()); }, Operand(GpuResourceOwnershipRefusal.ForeignBackend, "fence"));
        Same("fenced map image", s => { var a = s.Texture(sampled); var f = s.Fence(); return () => readback.MapForRead(a, f); }, StagingRequired);
        Disposal("fenced map released staging", s => { var a = s.Released(staging); var f = s.Fence(); return () => readback.MapForRead(a, f); }, MapState(GpuStagingMapRefusal.CompletionNotSignaled));
        Disposal("fenced map released fence", s => { var a = s.Texture(staging); var f = s.Fence(released: true); return () => readback.MapForRead(a, f); }, MapState(GpuStagingMapRefusal.CompletionNotSignaled));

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
                Same(name, Update(s => s.Texture(usage), full), Accepts);
                Same($"{name} with spare payload", Update(s => s.Texture(usage), new byte[32]), Accepts);
                Same($"{name} null payload", Update(s => s.Texture(usage), null!), Null("data"));
                Same($"{name} past the right edge", Update(s => s.Texture(usage), full, x: 1), Region("x", 1));
                Same($"{name} past the bottom edge", Update(s => s.Texture(usage), full, y: 1), Region("y", 1));
                Same($"{name} past both edges", Update(s => s.Texture(usage), full, 1, 1), Region("x", 1));
                Same($"{name} short payload", Update(s => s.Texture(usage), half), Argument("data"));
                Same($"{name} empty payload", Update(s => s.Texture(usage), []), Argument("data"));
                Same($"{name} past the edge with short payload", Update(s => s.Texture(usage), half, x: 1), Region("x", 1));
                Same($"{name} released with short payload", Update(s => s.Released(usage), half), Argument("data"));
                CandidateOnly($"{name} empty region", Update(s => s.Texture(usage), full, width: 0), Argument("texture"));
                Disposal($"{name} released", Update(s => s.Released(usage), full));
                if (six) continue;
                Same($"{name} missing mip", Update(s => s.Texture(usage), full, mip: 1), UploadPlane("mipLevel", 1, 1));
                Same($"{name} missing layer", Update(s => s.Texture(usage), full, layer: 1), UploadPlane("arrayLayer", 1, 1));
                Same($"{name} missing mip and layer", Update(s => s.Texture(usage), full, mip: 1, layer: 1), UploadPlane("arrayLayer", 1, 1));
                Same($"{name} missing mip past the edge", Update(s => s.Texture(usage), full, x: 9, mip: 1), UploadPlane("mipLevel", 1, 1));
                Same($"{name} missing layer with null payload", Update(s => s.Texture(usage), null!, layer: 1), Null("data"));
                Same($"{name} missing layer with short payload", Update(s => s.Texture(usage), half, layer: 1), UploadPlane("arrayLayer", 1, 1));
            }
            Same($"{form} null texture", Update(_ => null!, full), Null("texture"));
            Same($"{form} null texture and payload", Update(_ => null!, null!), Null("data"));
            Same($"{form} foreign texture", Update(_ => new ForeignTexture(), full), Foreign);
            Same($"{form} of multisampled staging", Update(s => s.Texture(staging, samples: 4), full), Accepts);
            Changed($"{form} of multisampled image", Update(s => s.Texture(target, samples: 4), full), Accepts, Multisampled("texture", 1, 4), singleSample);
            Changed($"{form} of multisampled image with spare payload", Update(s => s.Texture(target, samples: 4), new byte[32]), Accepts, Multisampled("texture", 1, 4), singleSample);
            Same($"{form} of multisampled image short payload", Update(s => s.Texture(target, samples: 4), half), Argument("data"));
            Same($"{form} of multisampled image empty payload", Update(s => s.Texture(target, samples: 4), []), Argument("data"));
            Same($"{form} of multisampled image null payload", Update(s => s.Texture(target, samples: 4), null!), Null("data"));
            Same($"{form} of multisampled image past the edge", Update(s => s.Texture(target, samples: 4), full, x: 1), Region("x", 1));
            CandidateOnly($"{form} of multisampled image empty region", Update(s => s.Texture(target, samples: 4), full, width: 0), Argument("texture"));
            CandidateOnly($"{form} of mapped staging", Update(s => s.Mapped(), full), MapState(GpuStagingMapRefusal.UsedWhileMapped, GpuMapMode.Write));
            // R109: the corrected four-byte depth stride of #2028 accepts the payload the five-byte stride refused.
            Changed($"{form} of D32S8 image at the depth stride", Update(s => s.Texture(depth, format: depthStencil), full), Argument("data"), Accepts, TransferWhy.CorrectedDepthStride);
            Changed($"{form} of D32S8 staging at the depth stride", Update(s => s.Texture(staging, format: depthStencil), full), Argument("data"), Accepts, TransferWhy.CorrectedDepthStride);
            Same($"{form} of D32S8 image below the depth stride", Update(s => s.Texture(depth, format: depthStencil), new byte[15]), Argument("data"));
            if (six) continue;
            Same($"{form} of multisampled image missing layer", Update(s => s.Texture(target, samples: 4), full, layer: 1), UploadPlane("arrayLayer", 1, 1));
            Same($"{form} of multisampled image missing mip", Update(s => s.Texture(target, samples: 4), full, mip: 1), UploadPlane("mipLevel", 1, 1));
            Same($"{form} of the last cube face", Update(s => s.Texture(cube), full, layer: 5), Accepts);
            Same($"{form} past the last cube face", Update(s => s.Texture(cube), full, layer: 6), UploadPlane("arrayLayer", 6, 6));
        }

        return [.. rows];
    }
}
