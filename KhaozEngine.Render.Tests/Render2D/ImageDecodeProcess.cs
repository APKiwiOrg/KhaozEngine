using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using KhaozEngine.Game;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using KhaozEngine.Tests.MapDoc;
using KhaozEngine.Tests.Native;
using KhaozEngine.Tests.Render3D;
using static KhaozEngine.Tests.Native.ImageCodecTestProcess;
using Xunit;

namespace KhaozEngine.Tests.Render2D;

internal static class ImageDecodeProcess
{
    internal static Task<string> Run(string? provider, string scenario, string? format = null) =>
        ImageCodecTestProcess.Run(typeof(ImageDecodeProcess).Assembly, provider, scenario == "stale-abi",
            format is null ? [scenario] : [scenario, format]);

    public static int Main(string[] args)
    {
        string? provider = Environment.GetEnvironmentVariable(CodecVariable);
        switch (args[0])
        {
            case "window-platform": return KhaozEngine.Tests.Windowing.PlatformReplayProcess.MainScenario(args[1]);
            case "metal-window-frame": return KhaozEngine.Tests.Gpu.MetalCandidateWindowFrameGpuTests.MainScenario(args[1]);
            case "metal-validation-report":
                return KhaozEngine.Tests.Gpu.MetalCandidateRefusalTests.VerifyValidationReport(args[1] == "armed");
            case "metal-missing-library": return KhaozEngine.Tests.Gpu.MetalCreationRefusalTests.VerifyMissingLibrary();
            case "gpu-qualification": return KhaozEngine.Tests.Gpu.QualificationStartupTests.RunScenario(args[1]);
            case "gpu-cache-home": return KhaozEngine.Tests.Gpu.GpuCacheHomeTests.RunScenario(args[1]);

            case "stale-abi": VerifyStaleAbi(provider); break;
            case "missing-model-library":
                var missing = new NativeImageBackendFailure(NativeImageBackendStatus.LoadFailed,
                    RuntimeInformation.RuntimeIdentifier, KhaozNative.KHAOZ_NATIVE_ABI_VERSION, null);
                VerifyStaleComposedLoads(missing, NativeProbeStatus.LoadFailed);
                break;
            case "startup-icon": VerifyStartupIcon(); break;
            case "header-refusal": VerifyHeaderRefusal(); break;
            case "facade-native-refusal": VerifyNativeFacadeRefusal(VisualImageFixtures.Encode(args[1])); break;
            case "flat-hdr-refusal": VerifyManagedFlatHdrRefusal(args[1]); break;
            case "bounded-expansion": VerifySurplus(VisualImageFixtures.Encode(args[1])); break;
            case "native-prefix": VerifyInvalidTail(VisualImageFixtures.Encode(args[1])); break;
            case "unsupported": VerifyUnsupported(args[1]); break;
            case "invalid-envelope": VerifyInvalidEnvelope(VisualImageFixtures.Encode(args[1])); break;
            case "after-iend": VerifyBytesAfterEnd(VisualImageFixtures.Encode(args[1])); break;
            case "composed-boundary": VerifyComposedBoundary(VisualImageFixtures.Encode(args[1])); break;
            case "budget-release": VerifyCountAfterRelease(NativeRenderAssetFixtures.Glb(args[1])); break;
            case "invalid-document":
                int models = GltfDecodeAdmission.ModelDecodeEntries;
                int images = ImageDecodeAdmission.PixelDecodeEntries;
                Assert.Equal(GltfDecodeStatus.Invalid, Assert.Throws<GltfDecodeRefusal>(() =>
                    GltfLoader.LoadPartsWithMaterialsStrict(NativeRenderAssetFixtures.Glb(args[1]), args[1], new(new()))).Status);
                Assert.Equal(models, GltfDecodeAdmission.ModelDecodeEntries);
                Assert.Equal(images, ImageDecodeAdmission.PixelDecodeEntries);
                break;
            case "texture-override":
                var fallback = GltfLoader.LoadPartsWithMaterialsStrict(NativeRenderAssetFixtures.Glb(args[1]), args[1], new(new()));
                Assert.Equal(new byte[] { 220, 20, 20, 255 }, fallback[0].Maps.Albedo!.Value.Rgba);
                break;
            case "composed-count": VerifyMapCounts(args[1]); break;
            case "absent-map":
                Assert.Contains(GltfLoader.LoadPartsWithMaterials(NativeRenderAssetFixtures.Glb(), "valid"),
                    part => part.Maps.Albedo is not null);
                var untextured = GltfLoader.LoadPartsWithMaterials(NativeRenderAssetFixtures.Glb(args[1]), args[1]);
                Assert.NotEmpty(untextured);
                Assert.All(untextured, part => Assert.Null(part.Maps.Albedo));
                break;
            case "measure": Measure(args[1], args.Length > 2 && args[2] == "bounded"); break;
            default: PrintRaster(provider, args[1], args[0] == "bounded"); break;
        }

        return 0;
    }

    private static void PrintRaster(string? provider, string format, bool bounded)
    {
        byte[] encoded = VisualImageFixtures.Encode(format, bounded);
        ImageRgba image = bounded ? VerifyDeclaredAllowance(encoded) : ImageRgba.Decode(encoded);
        Assert.Equal(provider != "managed", RuntimeImageCodec.IsNative);
        Console.WriteLine($"{image.Width}x{image.Height}:{Convert.ToBase64String(image.Pixels)}");
    }

    private static ImageRgba DecodeAtDeclaredAllowance(byte[] encoded)
    {
        var header = ImageDecodeAdmission.ReadHeader(encoded);
        return ImageRgba.DecodeBounded(encoded, header.PeakBytes - header.WorkspaceBytes,
            checked(header.Info.Width * header.Info.Height));
    }

    private static ImageRgba VerifyDeclaredAllowance(byte[] encoded)
    {
        var header = ImageDecodeAdmission.ReadHeader(encoded);
        var info = header.Info;
        long peak = header.PeakBytes;
        long allowance = peak - header.WorkspaceBytes;
        int pixels = checked(info.Width * info.Height);
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        var refusal = Assert.Throws<ImageDecodeRefusal>(() => ImageRgba.DecodeBounded(encoded, allowance - 1, pixels));
        Assert.Equal(ImageDecodeStatus.CapacityExceeded, refusal.Status);
        Assert.Null(refusal.RequiredPeakBytes);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);

        ImageRgba image = ImageRgba.DecodeBounded(encoded, allowance, pixels);
        if (RuntimeImageCodec.IsNative)
        {
            var replay = new byte[image.Pixels.Length];
            var measured = NativeVisualImageCodec.DecodeInto(encoded, replay, info.Width, info.Height, peak, pixels);
            Assert.InRange(measured.CombinedBytes, (ulong)replay.Length, (ulong)peak);
            Assert.Equal(image.Pixels, replay);
        }
        return image;
    }

    private static void VerifyStartupIcon()
    {
        byte[] encoded = VisualImageFixtures.Encode("png");
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, encoded);
            var icon = Assert.Single(GameApp.ResolveWindowIcons(new GameAppOptions { WindowIconPath = path }));
            Environment.SetEnvironmentVariable(CodecVariable, "managed");
            ImageRgba worker = Task.Run(() =>
            {
                ImageRgba decoded = ImageRgba.Decode(encoded);
                Assert.True(RuntimeImageCodec.IsNative);
                return decoded;
            }).GetAwaiter().GetResult();
            Assert.Equal((icon.Width, icon.Height), (worker.Width, worker.Height));
            Assert.Equal(icon.Pixels, worker.Pixels);
            Assert.False(worker.IsOpaqueAt(2, 1));
            Assert.True(worker.IsOpaqueAt(0, 1, 128));
            Console.WriteLine(Convert.ToBase64String(worker.Pixels));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void VerifyStaleAbi(string? provider)
    {
        byte[] encoded = VisualImageFixtures.Encode("png");
        if (provider == "managed")
        {
            Assert.Equal(VisualImageFixtures.Sample(), ImageRgba.Decode(encoded).Pixels);
            Assert.False(RuntimeImageCodec.IsNative);
            return;
        }

        var unbounded = Assert.Throws<ImageDecodeException>(() => ImageRgba.Decode(encoded));
        Assert.Equal(ImageDecodeStatus.BackendUnavailable, unbounded.Status);
        var failure = Assert.IsType<NativeImageBackendFailure>(unbounded.BackendFailure);
        Assert.Equal(NativeImageBackendStatus.AbiMismatch, failure.Status);
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, failure.RuntimeIdentifier);
        Assert.Equal(NativeTestAbi.Stale, failure.ActualAbi);
        Assert.NotEqual(failure.ExpectedAbi, failure.ActualAbi);

        Environment.SetEnvironmentVariable(CodecVariable, "managed");
        var bounded = Task.Run(() => Assert.Throws<ImageDecodeRefusal>(() =>
            DecodeAtDeclaredAllowance(encoded))).GetAwaiter().GetResult();
        Assert.Equal(ImageDecodeStatus.BackendUnavailable, bounded.Status);
        Assert.Equal(failure, bounded.BackendFailure);
        VerifyStaleComposedLoads(failure, NativeProbeStatus.AbiMismatch);
        VerifyStaleAvatar(failure);
    }

    // The avatar is obsolete and still public.
#pragma warning disable CS0618
    private static void VerifyStaleAvatar(NativeImageBackendFailure failure)
    {
        string rig = GltfMaterialAutoReadTests.WriteTexturedRiggedGlb();
        try
        {
            string? reason = null;
            var refused = Assert.Throws<ImageDecodeException>(() => CharacterAvatar.TryLoadGltf(
                CharacterAvatarHandleOwnershipTests.NewScene(out _), rig, new CharacterController3D(), onFailure: text => reason = text));
            Assert.Equal((ImageDecodeStatus.BackendUnavailable, (NativeImageBackendFailure?)failure), (refused.Status, refused.BackendFailure));
            Assert.Null(reason);
        }
        finally { File.Delete(rig); }
    }
#pragma warning restore CS0618

    private static void VerifyStaleComposedLoads(NativeImageBackendFailure failure, NativeProbeStatus probeStatus)
    {
        byte[] glb = NativeRenderAssetFixtures.Glb();
        var strict = Assert.Throws<GltfDecodeRefusal>(() =>
            GltfLoader.LoadPartsWithMaterialsStrict(glb, "stale-abi", new(new())));
        Assert.Equal(GltfDecodeStatus.BackendUnavailable, strict.Status);
        Assert.Equal(failure, strict.BackendFailure);
        var ordinary = Assert.Throws<ImageDecodeException>(() => GltfLoader.LoadPartsWithMaterials(glb, "stale-abi"));
        Assert.Equal(ImageDecodeStatus.BackendUnavailable, ordinary.Status);
        Assert.Equal(failure, ordinary.BackendFailure);

        var clips = Assert.Throws<ImageDecodeException>(() => GltfLoader.LoadAnimations(glb, "backend-unavailable"));
        Assert.Equal((ImageDecodeStatus.BackendUnavailable, (NativeImageBackendFailure?)failure),
            (clips.Status, clips.BackendFailure));

        string model = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(model, glb);
            var geometry = Assert.Throws<ImageDecodeException>(() => GltfLoader.Load(model));
            Assert.Equal((ImageDecodeStatus.BackendUnavailable, (NativeImageBackendFailure?)failure),
                (geometry.Status, geometry.BackendFailure));

            string kit = Path.GetDirectoryName(model)!;
            var archetype = new TileObjectArchetype { Id = "prop", MeshRef = model };
            Action[] tileLoads =
            [
                () => new GltfMeshResolver(kit).Resolve(archetype),
                () => new GltfMeshResolver(kit).ResolveFlatForHlod(archetype),
                () => new GltfTileMeshGeometry(kit).TryLoad(model, out _, out _),
            ];
            Assert.All(tileLoads, load => Assert.Equal(failure, Assert.Throws<ImageDecodeException>(load).BackendFailure));
        }
        finally { File.Delete(model); }

        var closure = NativeRenderAssetFixtures.Create();
        var proofs = MapRenderExtentValidator.Validate(closure, ["prop-a"], new(new())).Proofs!;
        var material = Assert.Throws<MapRenderAssetRefusal>(() => MapRenderMaterials.Load(closure, ["paint"], new(new())));
        var tiers = MapRenderAssets.LoadSelected(closure, ["prop-a"], proofs, new(new()));
        var meshInput = MapPreparedInputLease.LoadSelected(closure, ["prop-a"], [], proofs, new(new()));
        var materialInput = MapPreparedInputLease.LoadSelected(closure, [], ["paint"], proofs, new(new()));
        using var cache = new MapRenderAssetCache();
        var cachedMesh = cache.Acquire(closure, ["prop-a"], [], proofs, new(new()));
        var cachedMaterial = cache.Acquire(closure, [], ["paint"], proofs, new(new()));
        (MapRenderAssetStatus, NativeImageBackendFailure?)[] projections =
        [
            (material.Status, material.BackendFailure), (tiers.Status, tiers.BackendFailure),
            (meshInput.Status, meshInput.BackendFailure), (materialInput.Status, materialInput.BackendFailure),
            (cachedMesh.Status, cachedMesh.BackendFailure), (cachedMaterial.Status, cachedMaterial.BackendFailure),
        ];
        var expected = (MapRenderAssetStatus.BackendUnavailable, (NativeImageBackendFailure?)failure);
        Assert.All(projections, projection => Assert.Equal(expected, projection));

        using var fixture = ResidencyFixture.Placement(closure);
        var scheduler = new ResidencyScheduler();
        using var residency = new MapRenderResidency(fixture.State(ResidencyFixture.Window()), new ResidencyDevice(), null, scheduler);
        residency.Update();
        scheduler.RunAll();
        var transition = residency.Update().Transition;
        Assert.Equal(MapSceneStatus.Invalid, transition.Status);
        Assert.Equal(failure, transition.BackendFailure);

        fixture.Document.Placements[0].Yaw = .5f;
        var turned = Assert.Throws<NativeLibraryUnavailableException>(() => fixture.State(ResidencyFixture.Window()));
        Assert.Equal((probeStatus, failure.ActualAbi), (turned.Reason, turned.ActualAbi));
    }

    private static void VerifyHeaderRefusal()
    {
        byte[] gif = VisualImageFixtures.Encode("gif");
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        var refusal = Assert.Throws<ImageDecodeRefusal>(() => ImageRgba.DecodeBounded(gif, long.MaxValue, int.MaxValue));
        Assert.Equal(ImageDecodeStatus.Unsupported, refusal.Status);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);
        ImageRgba supported = ImageRgba.Decode(gif);
        Assert.Equal((VisualImageFixtures.Width, VisualImageFixtures.Height), (supported.Width, supported.Height));
    }

    private static void VerifyNativeFacadeRefusal(byte[] encoded)
    {
        var header = ImageDecodeAdmission.ReadHeader(encoded);
        var info = header.Info;
        int pixels = checked(info.Width * info.Height);
        var measured = NativeVisualImageCodec.DecodeInto(encoded, new byte[pixels * 4], info.Width, info.Height);
        long allowance = checked((long)measured.CombinedBytes - 1);
        var evaluated = new ImageDecodeDemand(info, header.DecodeBytes, header.WorkspaceBytes, allowance);

        using var probe = new CapacityDemandProbe();
        var refusal = Assert.Throws<ImageDecodeRefusal>(() =>
            ImageRgba.DecodeBounded(encoded, allowance, pixels, null, evaluated));
        Assert.Equal(ImageDecodeStatus.CapacityExceeded, refusal.Status);
        ulong required = Assert.IsType<ulong>(refusal.RequiredPeakBytes);
        Assert.True(required > (ulong)allowance);
        var row = Assert.Single(probe.For("MaxPeakBytes"), e => CapacityDemandProbe.Read<bool>(e, "Refused"));
        Assert.Equal("ImageRgba.MaxPeakBytes.1", CapacityDemandProbe.Read<string>(row, "Site"));
        Assert.Equal((decimal)required, CapacityDemandProbe.Read<decimal>(row, "Requested"));
    }

    private static void VerifySurplus(byte[] encoded)
    {
        var header = ImageDecodeAdmission.ReadHeader(encoded);
        int pixels = checked(header.Info.Width * header.Info.Height);
        long allowance = header.PeakBytes;
        if (!RuntimeImageCodec.IsNative)
        {
            using var probe = new CapacityDemandProbe();
            int before = ImageDecodeAdmission.PixelDecodeEntries;
            var refusal = Assert.Throws<ImageDecodeRefusal>(() => ImageRgba.DecodeBounded(encoded, allowance, pixels));
            Assert.Equal(ImageDecodeStatus.CapacityExceeded, refusal.Status);
            Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);
            var row = Assert.Single(probe.For("MaxPeakBytes"), e => CapacityDemandProbe.Read<bool>(e, "Refused"));
            Assert.Equal("ImageRgba.MaxPeakBytes.1", CapacityDemandProbe.Read<string>(row, "Site"));
            long required = checked((long)CapacityDemandProbe.Read<decimal>(row, "Requested"));
            Assert.True(required > allowance);
            Assert.Equal(ImageDecodeStatus.CapacityExceeded, Assert.Throws<ImageDecodeRefusal>(() =>
                ImageRgba.DecodeBounded(encoded, required - 1, pixels)).Status);
            allowance = required;
        }

        ImageRgba image = ImageRgba.DecodeBounded(encoded, allowance, pixels);
        if (RuntimeImageCodec.IsNative)
        {
            var scratch = new byte[image.Pixels.Length];
            var measured = NativeVisualImageCodec.DecodeInto(encoded, scratch, image.Width, image.Height, allowance, pixels);
            Assert.InRange(measured.CombinedBytes, (ulong)scratch.Length, (ulong)allowance);
            Assert.Equal(image.Pixels, scratch);
        }

        Assert.Equal(VisualImageFixtures.Sample(), image.Pixels);
        Console.WriteLine(Convert.ToBase64String(image.Pixels));
    }

    private static void VerifyInvalidTail(byte[] encoded)
    {
        byte[] expected = VisualImageFixtures.Sample();
        if (RuntimeImageCodec.IsNative)
            Assert.Equal(expected, DecodeAtDeclaredAllowance(encoded).Pixels);
        else
            Assert.Equal(ImageDecodeStatus.Invalid, Assert.Throws<ImageDecodeRefusal>(() =>
                DecodeAtDeclaredAllowance(encoded)).Status);
        Console.WriteLine(Convert.ToBase64String(expected));
    }

    private static void VerifyInvalidEnvelope(byte[] encoded)
    {
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        Assert.Equal(ImageDecodeStatus.Invalid, Assert.Throws<ImageDecodeRefusal>(() =>
            ImageRgba.DecodeBounded(encoded, long.MaxValue, int.MaxValue)).Status);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);
    }

    private static void VerifyBytesAfterEnd(byte[] encoded)
    {
        byte[] original = VisualImageFixtures.Encode("png");
        var header = ImageDecodeAdmission.ReadHeader(original);
        ImageRgba image = ImageRgba.DecodeBounded(encoded, header.PeakBytes, header.Info.Width * header.Info.Height);
        Assert.Equal(VisualImageFixtures.Sample(), image.Pixels);
        Console.WriteLine(Convert.ToBase64String(image.Pixels));
    }

    private static void VerifyUnsupported(string format)
    {
        byte[] encoded = VisualImageFixtures.Encode(format);
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        Assert.Equal(ImageDecodeStatus.Unsupported, Assert.Throws<ImageDecodeRefusal>(() =>
            ImageRgba.DecodeBounded(encoded, long.MaxValue, int.MaxValue)).Status);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);

        if (format == "png-cgbi" && RuntimeImageCodec.IsNative)
            Assert.Equal(ImageDecodeStatus.Unsupported, Assert.Throws<ImageDecodeException>(() =>
                NativeVisualImageCodec.Probe(encoded)).Status);
    }

    private static void VerifyComposedBoundary(byte[] encoded)
    {
        byte[] glb = NativeRenderAssetFixtures.Glb(imageOverride: encoded);
        var budget = new GltfDecodeBudget(new(MaxPeakBytes: 215_200));
        int before = ImageDecodeAdmission.PixelDecodeEntries;
        var refusal = Assert.Throws<GltfDecodeRefusal>(() =>
            GltfLoader.LoadPartsWithMaterialsStrict(glb, "adam7-boundary", budget));
        Assert.Equal(GltfDecodeStatus.CapacityExceeded, refusal.Status);
        Assert.Equal(before, ImageDecodeAdmission.PixelDecodeEntries);
        Assert.Equal(0, budget.OwnedBytes);

        var measured = GltfDecodeAdmission.Measure(glb, new(new()));
        Assert.True(measured.Allowed);
        int counts = ImageDecodeAdmission.ManagedPngCountPasses;
        var asset = GltfLoader.LoadPartsWithMaterialsStrict(glb, "adam7-admitted",
            new(new(MaxPeakBytes: measured.PeakBytes)));
        Assert.Equal(96 * 80 * 4, asset[0].Maps.Albedo!.Value.Rgba.Length);
        Assert.Equal(RuntimeImageCodec.IsNative ? 0 : 1, ImageDecodeAdmission.ManagedPngCountPasses - counts);
    }

    private static void VerifyCountAfterRelease(byte[] glb)
    {
        var budget = new GltfDecodeBudget(new());
        long held = 0;
        using var observer = KhaozEngine.Diagnostics.CapacityDemandDiagnostics.Observe(demand =>
        {
            if (demand.Site == "GltfDecodeAdmission.MaxImages.1")
            {
                if (demand.CurrentDemand == 0)
                {
                    long available = budget.RemainingBytes;
                    if (budget.TryReserve(0, available)) held = available;
                }
                else budget.ReleaseTemporary(held);
            }
        });
        int before = ImageDecodeAdmission.ManagedPngCountPasses;
        var parts = GltfLoader.LoadPartsWithMaterialsStrict(glb, "two-images", budget);
        var first = parts[0].Maps.Albedo!.Value;
        var second = parts[1].Maps.Albedo!.Value;
        Assert.Equal((1, 1), (first.Width, first.Height));
        Assert.Equal((2, 3), (second.Width, second.Height));
        Assert.True(held > 0);
        Assert.Equal(RuntimeImageCodec.IsNative ? 0 : 2, ImageDecodeAdmission.ManagedPngCountPasses - before);
    }

    private static void VerifyMapCounts(string kind)
    {
        var closure = NativeRenderAssetFixtures.Create();
        int expected;
        int before;
        if (kind == "map-material")
        {
            before = ImageDecodeAdmission.ManagedPngCountPasses;
            var materials = MapRenderMaterials.Load(closure, ["paint"], new(new()));
            using var lease = (IDisposable)materials;
            Assert.NotNull(materials["paint"].Maps.Albedo);
            expected = 1;
        }
        else
        {
            var proofs = MapRenderExtentValidator.Validate(closure, ["prop-a"], new(new())).Proofs!;
            before = ImageDecodeAdmission.ManagedPngCountPasses;
            var result = MapRenderAssets.LoadSelected(closure, ["prop-a"], proofs, new(new()));
            Assert.Equal(MapRenderAssetStatus.Complete, result.Status);
            using var assets = result.Assets!;
            expected = 1 + closure.GetAsset("prop-a").LodResourceIds.Count;
            Assert.Equal(expected, assets.ById["prop-a"].Lods.Count);
        }

        Assert.Equal(RuntimeImageCodec.IsNative ? 0 : expected, ImageDecodeAdmission.ManagedPngCountPasses - before);
    }

    private static void VerifyManagedFlatHdrRefusal(string format)
    {
        ImageRgba rle = ImageRgba.Decode(VisualImageFixtures.Encode("hdr"));
        Assert.Equal(8, rle.Width);
        Assert.Equal(2, rle.Height);
        Assert.Equal(255, rle.AlphaAt(0, 1));
        var refusal = Assert.Throws<ImageDecodeException>(() => ImageRgba.Decode(VisualImageFixtures.Encode(format)));
        Assert.Equal(ImageDecodeStatus.Unsupported, refusal.Status);
    }

    private static void Measure(string format, bool bounded)
    {
        byte[] encoded = VisualImageFixtures.Encode(format, bounded);
        var info = NativeVisualImageCodec.Probe(encoded);
        byte[] rgba = new byte[info.RgbaBytes];
        var peak = NativeVisualImageCodec.DecodeInto(encoded, rgba, info.Width, info.Height);
        long allowance = ImageDecodeAdmission.ReadHeader(encoded).PeakBytes;
        Console.WriteLine($"{info.Width}x{info.Height} {encoded.Length} {peak.NativeBytes} {peak.CombinedBytes} " +
            $"{allowance} {Convert.ToHexString(SHA256.HashData(encoded))} {Convert.ToHexString(SHA256.HashData(rgba))}");
    }
}
