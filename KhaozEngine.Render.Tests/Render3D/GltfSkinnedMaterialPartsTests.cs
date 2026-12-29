using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using KhaozEngine.Attachments;
using KhaozEngine.Imaging;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Attachments;
using KhaozEngine.Tests.Render3D.Animation;
using KhaozEngine.Tests.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class GltfSkinnedMaterialPartsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Memory_import_preserves_skin_order_and_material_order(bool slice)
    {
        byte[] glb = Fixture().Build();
        byte[] originalBytes = (byte[])glb.Clone();
        AttachmentGlb.ValidateSkinnedEmbedded(glb, "garment");
        string path = Path.Combine(Path.GetTempPath(), $"ke_skinned_{Guid.NewGuid():N}.glb");
        File.WriteAllBytes(path, glb);
        try
        {
            SkinnedGltfMesh pathMesh = GltfLoader.LoadSkinned(path);
            var pathParts = GltfLoader.LoadSkinnedPartsWithMaterials(path);
            var legacy = GltfLoader.LoadSkinnedWithMaterial(path);
            File.Delete(path);
            ReadOnlyMemory<byte> bytes = glb;
            if (slice)
            {
                var padded = new byte[glb.Length + 9];
                Array.Fill(padded, (byte)0xff);
                glb.CopyTo(padded, 4);
                bytes = padded.AsMemory(4, glb.Length);
            }

            SkinnedGltfMesh memoryMesh = GltfLoader.LoadSkinned(bytes, path);
            var skinnedParts = GltfLoader.LoadSkinnedPartsWithMaterials(bytes, path);
            Assert.Equal(originalBytes, bytes.ToArray());
            Assert.False(File.Exists(path));
            Assert.Equal(2, skinnedParts.Count); // first-use material order
            Skeleton skeleton = Assert.IsType<Skeleton>(memoryMesh.Skeleton);
            string[] skinBoneNames = skeleton.JointToNode.Select(i => skeleton.NodeNames[i]).ToArray();
            Assert.Equal(new[] { "knee", "hip" }, skinBoneNames);
            Assert.Equal(pathMesh.InverseBind, memoryMesh.InverseBind);
            Assert.Equal(pathMesh.RestPose, memoryMesh.RestPose);
            AssertMesh(pathMesh, memoryMesh);
            AssertMesh(pathMesh, legacy.Mesh);
            AssertMaps(pathParts[0].Maps, legacy.Maps);
            Assert.Same(skinnedParts[0].Mesh.Skeleton, skinnedParts[1].Mesh.Skeleton);
            for (int material = 0; material < skinnedParts.Count; material++)
            {
                AssertMesh(pathParts[material].Mesh, skinnedParts[material].Mesh);
                AssertMaps(pathParts[material].Maps, skinnedParts[material].Maps);
                Assert.Equal(memoryMesh.InverseBind, skinnedParts[material].Mesh.InverseBind);
                Assert.Equal(memoryMesh.RestPose, skinnedParts[material].Mesh.RestPose);
            }
            Assert.Equal(new[] { 0f, 4f }, skinnedParts[0].Mesh.Vertices.Chunk(3).Select(v => v[0].Position.X));
            Assert.Equal(2f, skinnedParts[1].Mesh.Vertices[0].Position.X);
            Assert.Equal(new uint[] { 0, 1, 2, 3, 4, 5 }, skinnedParts[0].Mesh.Indices32);
            Assert.Equal(new uint[] { 0, 1, 2 }, skinnedParts[1].Mesh.Indices32);
            foreach (var part in skinnedParts)
                foreach (SkinnedVertex vertex in part.Mesh.Vertices)
                {
                    SkinnedVertex original = Assert.Single(memoryMesh.Vertices, v => v.Position == vertex.Position);
                    Assert.Equal(original, vertex);
                    Assert.Equal(new Vector4(0, 1, 0, 0), vertex.BoneIndices);
                    Assert.Equal(1f, vertex.BoneWeights.X + vertex.BoneWeights.Y);
                    Assert.Equal(part == skinnedParts[0] ? new Vector4(1, 0, 0, 1) : new Vector4(0, 1, 0, -1), vertex.Tangent);
                }

            // The translated mesh node is ignored by skinning. Inverse binds carry the authored rig space.
            Assert.Equal(Vector3.Zero, skinnedParts[0].Mesh.Vertices[0].Position);
            Assert.Equal(Matrix4x4.CreateTranslation(-3, -6, -5), memoryMesh.InverseBind[0]);
            Assert.Equal(Matrix4x4.CreateTranslation(3, 6, 5), memoryMesh.RestPose[0]);
            var palette = memoryMesh.RestPose.Zip(memoryMesh.InverseBind, SkinningMath.Compose).ToArray();
            foreach (SkinnedVertex vertex in memoryMesh.Vertices)
                Assert.Equal(vertex.Position, SkinningMath.SkinVertex(vertex, palette).Position);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("VEC4", 5126)]
    [InlineData("VEC3", 5126)]
    [InlineData("VEC4", 5121)]
    [InlineData("VEC3", 5121)]
    [InlineData("VEC4", 5123)]
    [InlineData("VEC3", 5123)]
    [InlineData(null, 5126)]
    public void Same_gltf_material_has_identical_rigid_and_skinned_vertex_colour(string? colorType, int componentType)
    {
        byte[] glb = Fixture(colorType, componentType).Build();
        var rigidParts = GltfLoader.LoadPartsWithMaterials(glb, "rigid-colour-control");
        var skinnedParts = GltfLoader.LoadSkinnedPartsWithMaterials(glb, "skinned-colour");
        Assert.Equal(rigidParts.Count, skinnedParts.Count);
        for (int material = 0; material < skinnedParts.Count; material++)
        {
            Assert.Equal(rigidParts[material].Maps.AlphaCutoff, skinnedParts[material].Maps.AlphaCutoff);
            AssertMaps(rigidParts[material].Maps, skinnedParts[material].Maps);
            Assert.Equal(rigidParts[material].Mesh.Vertices.Length, skinnedParts[material].Mesh.Vertices.Length);
            for (int i = 0; i < skinnedParts[material].Mesh.Vertices.Length; i++)
            {
                ModelVertex rigidVertex = rigidParts[material].Mesh.Vertices[i];
                SkinnedVertex skinnedVertex = skinnedParts[material].Mesh.Vertices[i];
                Assert.Equal(rigidVertex.Color, skinnedVertex.Color);
                if (material == 0 && colorType == "VEC4" && componentType == 5126)
                    Assert.Equal(new Vector4(.2f, .15f, .2f, .4f), skinnedVertex.Color);
                Vector4 factor = material == 0 ? new(.4f, .6f, .8f, .5f) : new(.8f, .25f, .5f, 1);
                Vector4 color = colorType == null ? Vector4.One : new(.5f, .25f, .25f, colorType == "VEC3" ? 1 : .8f);
                if (componentType != 5126)
                {
                    float max = componentType == 5121 ? 255 : 65535;
                    color = new Vector4(MathF.Round(color.X * max), MathF.Round(color.Y * max),
                        MathF.Round(color.Z * max), MathF.Round(color.W * max)) / max;
                }
                Assert.Equal(factor * color, skinnedVertex.Color);
            }
        }
        Assert.Equal(.37f, skinnedParts[0].Maps.AlphaCutoff);
        Assert.Equal(new byte[] { 220, 20, 30, 255, 40, 50, 60, 128 }, skinnedParts[0].Maps.Albedo!.Value.Rgba);
        Assert.Equal(new byte[] { 128, 128, 255, 255, 100, 120, 240, 255 }, skinnedParts[0].Maps.Normal!.Value.Rgba);
        Assert.Equal(new byte[] { 0, 180, 40, 255, 10, 90, 30, 255 }, skinnedParts[0].Maps.Roughness!.Value.Rgba);
        Assert.True(skinnedParts[1].Maps.IsEmpty);
    }

    [Fact]
    public void Null_material_forms_its_own_untextured_group()
    {
        var fixture = Fixture(null);
        JsonObject primitive = fixture.Primitives[0]!.DeepClone().AsObject();
        primitive.Remove("material");
        fixture.Primitives.Add(primitive);
        byte[] glb = fixture.Build();
        var rigidParts = GltfLoader.LoadPartsWithMaterials(glb, "rigid-null-control");
        var skinnedParts = GltfLoader.LoadSkinnedPartsWithMaterials(glb, "null-material");
        Assert.Equal(3, skinnedParts.Count);
        Assert.Same(skinnedParts[0].Mesh.Skeleton, skinnedParts[2].Mesh.Skeleton);
        Assert.True(skinnedParts[2].Maps.IsEmpty);
        AssertMaps(rigidParts[2].Maps, skinnedParts[2].Maps);
        Assert.All(skinnedParts[2].Mesh.Vertices, v => Assert.Equal(new Vector4(.8f, .8f, .8f, 1), v.Color));
    }

    [Fact]
    public void Attachment_joint_cap_matches_renderer()
    {
        Assert.Equal(128, SkinningMath.MaxBonesPerDraw);
        byte[] atCap = new SkinnedAttachmentGlbFixture(SkinningMath.MaxBonesPerDraw).Build();
        AttachmentGlb.ValidateSkinnedEmbedded(atCap, "at-cap");
        Assert.Equal(128, GltfLoader.LoadSkinned(atCap, "at-cap").BoneCount);
        Assert.NotEmpty(GltfLoader.LoadSkinnedPartsWithMaterials(atCap, "at-cap"));
        byte[] overCap = new SkinnedAttachmentGlbFixture(SkinningMath.MaxBonesPerDraw + 1).Build();
        var policy = Assert.Throws<AttachmentSkinnedGeometryDataException>(() => AttachmentGlb.ValidateSkinnedEmbedded(overCap, "over-cap"));
        Assert.Equal(AttachmentSkinnedGeometryRefusal.JointCountOutsideRange, policy.Reason);
        Assert.Equal("over-cap", policy.SourceName);
        Assert.Equal("$.skins[0].joints", policy.JsonPath);
        Assert.Equal(SkinningMath.MaxBonesPerDraw + 1, policy.JointCount);
        Assert.Equal(SkinningMath.MaxBonesPerDraw, policy.MaximumJointCount);
        var error = Assert.Throws<GltfImportStateException>(() => GltfLoader.LoadSkinnedPartsWithMaterials(overCap, "over-cap"));
        Assert.Equal(GltfImportRefusal.SkinJointLimitExceeded, error.Reason);
        Assert.Equal("over-cap", error.Identity);
        Assert.Equal(SkinningMath.MaxBonesPerDraw + 1, error.JointCount);
        Assert.Equal(SkinningMath.MaxBonesPerDraw, error.MaximumJointCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Flattened_skinned_mesh_and_maps_match_path_import(bool dataUri)
    {
        var fixture = Fixture(dataUri: dataUri);
        var materials = fixture.Root["materials"]!.AsArray();
        var firstMaterial = materials[1]!.DeepClone();
        firstMaterial["pbrMetallicRoughness"]!["baseColorTexture"]!["index"] = 2;
        firstMaterial["emissiveFactor"] = new JsonArray(0.5f, 0.25f, 1f);
        firstMaterial["emissiveTexture"] = new JsonObject { ["index"] = 1 };
        materials[0] = firstMaterial;

        using var dir = new TempDir();
        string path = dir.Sub("body.glb");
        byte[] glb = fixture.Build();
        File.WriteAllBytes(path, glb);
        var expected = GltfLoader.LoadSkinnedWithMaterial(path);
        File.Delete(path);

        var actual = GltfLoader.LoadSkinnedWithMaterial(glb, path);

        AssertMesh(expected.Mesh, actual.Mesh);
        Assert.NotNull(actual.Maps.Albedo);
        Assert.Equal(new byte[] { 0, 180, 40, 255, 10, 90, 30, 255 }, actual.Maps.Albedo.Value.Rgba);
        AssertMaps(expected.Maps, actual.Maps);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Byte_import_refuses_external_images_by_logical_index(bool usedByMaterial, bool repeatedImages)
    {
        var fixture = Fixture();
        byte[] pixels = [0, 180, 40, 255, 10, 90, 30, 255];
        var images = fixture.Root["images"]!.AsArray();
        int materialImageCount = images.Count;
        int imageIndex = usedByMaterial ? 2 : materialImageCount;
        if (!usedByMaterial)
            images.Add(new JsonObject { ["bufferView"] = fixture.AddView(PngWriter.Encode(pixels, 2, 1)), ["mimeType"] = "image/png" });
        if (repeatedImages)
            images.Add(images[0]!.DeepClone());
        const string identity = " body.glb ";
        byte[] embedded = BuildGlb();
        if (repeatedImages)
        {
            AssertDuplicateMember(() => GltfLoader.LoadSkinnedWithMaterial(embedded, identity), identity);
            AssertDuplicateMember(() => GltfLoader.LoadAnimations(embedded, identity), identity);
        }
        else
        {
            Assert.NotNull(GltfLoader.LoadSkinnedWithMaterial(embedded, identity).Maps.Roughness);
            Assert.Empty(GltfLoader.LoadAnimations(embedded, identity));
        }

        const string imageName = "surface.png";
        images[imageIndex] = new JsonObject { ["uri"] = imageName };
        byte[] external = BuildGlb();
        using var dir = new TempDir();
        string path = dir.Sub("body.glb");
        File.WriteAllBytes(path, external);
        File.WriteAllBytes(dir.Sub(imageName), PngWriter.Encode(pixels, 2, 1));
        if (repeatedImages)
        {
            AssertDuplicateMember(() => GltfLoader.LoadSkinnedWithMaterial(path), path);
            AssertDuplicateMember(() => GltfLoader.LoadAnimations(path), path);
        }
        else
        {
            Assert.Equal(pixels, GltfLoader.LoadSkinnedWithMaterial(path).Maps.Roughness!.Value.Rgba);
            Assert.Empty(GltfLoader.LoadAnimations(path));
        }

        AssertExternalImageRefusal(
            Assert.Throws<GltfImportDataException>(() => GltfLoader.LoadSkinnedWithMaterial(external, identity)));
        AssertExternalImageRefusal(
            Assert.Throws<GltfImportDataException>(() => GltfLoader.LoadAnimations(external, identity)));

        byte[] BuildGlb()
        {
            if (!repeatedImages) return fixture.Build();

            // The byte image policy counts both occurrences before the reader validates the document.
            string first = string.Join(",", images.Take(materialImageCount).Select(image => image!.ToJsonString()));
            string second = string.Join(",", images.Skip(materialImageCount).Select(image => image!.ToJsonString()));
            return fixture.Build(json => json.Replace($"\"images\":{images.ToJsonString()}",
                $"\"images\":[{first}],\"images\":[{second}]", StringComparison.Ordinal));
        }

        static void AssertDuplicateMember(Action load, string model)
        {
            var error = Assert.Throws<GltfImportDataException>(load);
            Assert.Equal(GltfImportRefusal.MalformedModel, error.Reason);
            Assert.Equal(model, error.Identity);
        }

        void AssertExternalImageRefusal(GltfImportDataException error)
        {
            Assert.Equal(GltfImportRefusal.ExternalImageInByteImport, error.Reason);
            Assert.Equal(identity, error.Identity);
            Assert.Equal(imageIndex, error.ImageIndex);
        }
    }

    [Theory]
    [InlineData("rigid-parts")]
    [InlineData("skinned-parts")]
    [InlineData("skinned")]
    [InlineData("flattened-albedo")] // #1415
    [InlineData("skinned-material")]
    [InlineData("animations")]
    public void Malformed_accessor_through_a_byte_overload_carries_its_reason_and_identity(string overload)
    {
        var fixture = new SkinnedAttachmentGlbFixture();
        int normals = fixture.Accessors.Count;
        fixture.Accessors.Add(new JsonObject
        {
            ["bufferView"] = fixture.AddView(new byte[3 * sizeof(float)]),
            ["componentType"] = 5126,
            ["count"] = 1,
            ["type"] = "VEC3",
        });
        fixture.SetElement(normals, 0, 0, 0, 1);
        fixture.Primitives[0]!["attributes"]!["NORMAL"] = normals;
        byte[] glb = fixture.Build();
        const string identity = "malformed-normal.glb";
        GltfImportDataException error = Assert.Throws<GltfImportDataException>(() => LoadBytes(overload, glb, identity));

        Assert.IsAssignableFrom<MalformedDataException>(error);
        Assert.Equal(GltfImportRefusal.MalformedModel, error.Reason);
        Assert.Equal(identity, error.Identity);
        Assert.NotNull(error.InnerException);
    }

    public static IEnumerable<object[]> MalformedByteInputs =>
        from overload in new[] { "rigid-parts", "skinned-parts", "skinned", "flattened-albedo", "coverage-source",
            "covered-skinned-parts", "skinned-material", "animations" }
        from input in new[] { "empty", "header-cut-short", "chunk-header-cut-short", "chunk-past-end", "binary-cut-short", "invalid-json", "invalid-magic", "wrong-number-type" }
        select new object[] { overload, input };

    [Theory]
    [MemberData(nameof(MalformedByteInputs))]
    [InlineData("skinned-material", "image-data-uri-without-base64")]
    [InlineData("animations", "image-data-uri-without-base64")]
    [InlineData("skinned-material", "unsupported-image-data-uri")]
    [InlineData("animations", "unsupported-image-data-uri")]
    [InlineData("skinned-material", "invalid-utf8-clip-name")]
    [InlineData("animations", "invalid-utf8-clip-name")]
    [InlineData("skinned-material", "invalid-utf8-node-name")]
    [InlineData("animations", "invalid-utf8-node-name")]
    [InlineData("skinned-material", "partial-chunk-header")]
    [InlineData("animations", "partial-chunk-header")]
    public void Malformed_bytes_carry_their_reason_identity_and_original_failure(string overload, string input)
    {
        const string identity = " caller-owned-malformed.glb ";
        byte[] glb;
        if (input is "invalid-utf8-clip-name" or "invalid-utf8-node-name")
        {
            using var stream = new MemoryStream();
            GltfLoadAnimationsTests.CreateAnimatedRiggedModel().WriteGLB(stream);
            glb = stream.ToArray();
            LoadBytes(overload, glb, identity);

            // #1876: a UTF-8 replacement fallback must not turn this malformed name into an accepted name.
            int jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12));
            Span<byte> json = glb.AsSpan(20, jsonLength);
            ReadOnlySpan<byte> name = input == "invalid-utf8-clip-name" ? "\"walk\""u8 : "\"bone1\""u8;
            int nameOffset = json.IndexOf(name);
            Assert.True(nameOffset >= 0);
            json[nameOffset + 1] = 0xff;
        }
        else if (input == "partial-chunk-header")
        {
            byte[] valid = new SkinnedAttachmentGlbFixture().Build();
            LoadBytes(overload, valid, identity);

            // #1876: the model reader accepts a declared length that ends inside a chunk header, so the image policy
            // must refuse it rather than skip its scan.
            glb = new byte[valid.Length + 3];
            valid.CopyTo(glb, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(8), (uint)glb.Length);
        }
        else
        {
            glb = MalformedGlb(input);
        }

        var error = Assert.Throws<GltfImportDataException>(() => LoadBytes(overload, glb, identity));
        Assert.Equal(GltfImportRefusal.MalformedModel, error.Reason);
        Assert.Equal(identity, error.Identity);
        Assert.NotNull(error.InnerException);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("header-cut-short")]
    [InlineData("chunk-header-cut-short")]
    [InlineData("chunk-past-end")]
    [InlineData("binary-cut-short")]
    [InlineData("invalid-json")]
    [InlineData("invalid-magic")]
    [InlineData("wrong-number-type")]
    public void Malformed_bytes_keep_the_strict_admission_refusal(string input)
    {
        // #1791: the strict overload's earlier admission contract still owns invalid GLB metadata.
        var error = Assert.Throws<GltfDecodeRefusal>(() => GltfLoader.LoadPartsWithMaterialsStrict(
            MalformedGlb(input), "strict-malformed.glb", new GltfDecodeBudget(new())));
        Assert.Equal(GltfDecodeStatus.Invalid, error.Status);
    }

    public static IEnumerable<object?[]> BlankIdentities =>
        from overload in new[] { "rigid-parts", "skinned-parts", "skinned", "flattened-albedo" }
        from identity in new[] { null, "", " \t\r\n" }
        select new object?[] { overload, identity };

    [Theory]
    [MemberData(nameof(BlankIdentities))]
    public void Byte_import_requires_a_nonblank_identity(string overload, string? identity)
    {
        // #1791: each byte overload must reject a missing diagnostic identity before decoding.
        byte[] glb = Fixture().Build();
        var error = Assert.ThrowsAny<ArgumentException>(() => LoadBytes(overload, glb, identity!));
        Assert.Equal("identity", error.ParamName);
    }

    static void LoadBytes(string overload, byte[] glb, string identity)
    {
        switch (overload)
        {
            case "rigid-parts": GltfLoader.LoadPartsWithMaterials(glb, identity); break;
            case "skinned-parts": GltfLoader.LoadSkinnedPartsWithMaterials(glb, identity); break;
            case "skinned": GltfLoader.LoadSkinned(glb, identity); break;
            case "skinned-material": GltfLoader.LoadSkinnedWithMaterial(glb, identity); break;
            case "animations": GltfLoader.LoadAnimations(glb, identity); break;
            case "flattened-albedo": GltfLoader.LoadFlattenedAlbedo(glb, identity); break;
            case "coverage-source": GltfLoader.LoadCoverageSource(glb, identity); break;
            case "covered-skinned-parts": GltfLoader.LoadSkinnedPartsWithMaterials(glb, identity, CoverageImportTests.Map(glb)); break;
            default: throw new ArgumentOutOfRangeException(nameof(overload), overload, null);
        }
    }

    static byte[] MalformedGlb(string input)
    {
        var fixture = new SkinnedAttachmentGlbFixture();
        if (input is "image-data-uri-without-base64" or "unsupported-image-data-uri")
        {
            string uri = input == "image-data-uri-without-base64"
                ? "data:image/png,invalid"
                : "data:image/unknown;base64,AA==";
            fixture.Root["images"] = new JsonArray(new JsonObject { ["uri"] = uri });
            return fixture.Build();
        }
        if (input == "wrong-number-type")
        {
            fixture.Accessors[0]!["count"] = "three";
            return fixture.Build();
        }
        byte[] glb = fixture.Build();
        switch (input)
        {
            case "empty": return Array.Empty<byte>();
            case "header-cut-short": return glb[..8];
            case "chunk-header-cut-short": return glb[..17];
            case "chunk-past-end": BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(12), (uint)glb.Length); break;
            case "binary-cut-short": return glb[..^1];
            case "invalid-json": glb[20] = (byte)'!'; break;
            case "invalid-magic": glb[0] = 0; break;
            default: throw new ArgumentOutOfRangeException(nameof(input), input, null);
        }
        return glb;
    }

    [Fact]
    public void Strict_validation_failure_keeps_the_asset_identity_and_importer_error()
    {
        var fixture = new SkinnedAttachmentGlbFixture();
        Assert.NotEmpty(GltfLoader.LoadSkinnedPartsWithMaterials(fixture.Build(), "valid-bounds"));
        fixture.Accessors[0]!["max"] = new JsonArray(0, 0, 0);
        var error = Assert.Throws<GltfImportStateException>(
            () => GltfLoader.LoadSkinnedPartsWithMaterials(fixture.Build(), "invalid-bounds"));
        Assert.Equal(GltfImportRefusal.ValidationFailed, error.Reason);
        Assert.Equal("invalid-bounds", error.Identity);
        Assert.NotNull(error.InnerException);
        Assert.IsAssignableFrom<InvalidOperationException>(error);
    }

    [Fact]
    public void Skin_joint_refusal_names_the_vertex_and_material_part()
    {
        var fixture = new SkinnedAttachmentGlbFixture();
        fixture.SetIndexedMaterialParts([0, 1, 2], 2);
        fixture.SetUniformSkinning(1, 3, new Vector4(0, 1, 2, 3), new Vector4(.25f));
        var nodes = fixture.Nodes;
        int extraJoint = nodes.Count;
        nodes.Add(new JsonObject());
        nodes[0]!["children"]!.AsArray().Add(extraJoint);
        var skins = fixture.Root["skins"]!.AsArray();
        skins.Add(new JsonObject { ["joints"] = new JsonArray(0, 1, 2, 3, extraJoint) });
        fixture.Root["scenes"]![0]!["nodes"]!.AsArray().Add(nodes.Count);
        nodes.Add(new JsonObject { ["mesh"] = 0, ["skin"] = 1 });
        Assert.Equal(2, GltfLoader.LoadSkinnedPartsWithMaterials(fixture.Build(), "joint-control").Count);

        int joints = fixture.Primitives[1]!["attributes"]!["JOINTS_0"]!.GetValue<int>();
        fixture.SetElement(joints, 1, 0, 1, 2, 4);
        var error = Assert.Throws<GltfImportStateException>(() =>
            GltfLoader.LoadSkinnedPartsWithMaterials(fixture.Build(), "bad-joint"));
        Assert.Equal(GltfImportRefusal.SkinJointIndexOutsideRange, error.Reason);
        Assert.Equal("bad-joint", error.Identity);
        Assert.Equal(4, error.JointCount);
        Assert.Equal(new Vector4(0, 1, 2, 4), error.BoneIndices);
        Assert.Equal(1, error.VertexIndex);
        Assert.Equal(1, error.PartIndex);
    }

    static SkinnedAttachmentGlbFixture Fixture(string? colorType = "VEC4", int colorComponentType = 5126, bool dataUri = false)
    {
        var fixture = new SkinnedAttachmentGlbFixture(2);
        fixture.Nodes[0]!["name"] = "hip";
        fixture.Nodes[0]!["translation"] = new JsonArray(3, 4, 5);
        fixture.Nodes[1]!["name"] = "knee";
        fixture.Nodes[1]!["translation"] = new JsonArray(0, 2, 0);
        fixture.MeshNode["translation"] = new JsonArray(17, 19, 23);
        fixture.Skin["joints"] = new JsonArray(1, 0);
        fixture.SetInverseBind(0, Matrix4x4.CreateTranslation(-3, -6, -5));
        fixture.SetInverseBind(1, Matrix4x4.CreateTranslation(-3, -4, -5));
        fixture.Root["materials"] = JsonNode.Parse("""
            [{"pbrMetallicRoughness":{"baseColorFactor":[0.8,0.25,0.5,1]}},
             {"pbrMetallicRoughness":{"baseColorFactor":[0.4,0.6,0.8,0.5],"baseColorTexture":{"index":0},
              "metallicRoughnessTexture":{"index":2}},"normalTexture":{"index":1},"alphaMode":"MASK","alphaCutoff":0.37}]
            """);
        fixture.Root["images"] = new JsonArray();
        fixture.Root["textures"] = new JsonArray();
        AddImage(fixture, new byte[] { 220, 20, 30, 255, 40, 50, 60, 128 }, dataUri);
        AddImage(fixture, new byte[] { 128, 128, 255, 255, 100, 120, 240, 255 }, dataUri);
        AddImage(fixture, new byte[] { 0, 180, 40, 255, 10, 90, 30, 255 }, dataUri);
        for (int vertex = 0; vertex < 3; vertex++)
        {
            fixture.SetElement(1, vertex, 0, 1, 0, 0);
            fixture.SetElement(2, vertex, vertex == 0 ? .75f : .25f, vertex == 0 ? .25f : .75f, 0, 0);
        }
        JsonObject first = fixture.Primitives[0]!.AsObject();
        Attribute(fixture, first, "NORMAL", "VEC3", new[] { new[] { 0f, 0, 1 }, new[] { 0f, 0, 1 }, new[] { 0f, 0, 1 } });
        Attribute(fixture, first, "TEXCOORD_0", "VEC2", new[] { new[] { 0f, 0 }, new[] { 1f, 0 }, new[] { 0f, 1 } });
        if (colorType != null)
        {
            float[] color = colorType == "VEC3" ? new[] { .5f, .25f, .25f } : new[] { .5f, .25f, .25f, .8f };
            Attribute(fixture, first, "COLOR_0", colorType, new[] { color, color, color }, colorComponentType);
        }
        first["material"] = 1;
        for (int ordinal = 1; ordinal < 3; ordinal++)
        {
            JsonObject primitive = first.DeepClone().AsObject();
            primitive["material"] = ordinal == 1 ? 0 : 1;
            float x = ordinal * 2;
            int position = Attribute(fixture, primitive, "POSITION", "VEC3",
                new[] { new[] { x, 0, 0 }, new[] { x + 1, 0, 0 }, new[] { x, 1, 0 } });
            fixture.Accessors[position]!["min"] = new JsonArray(x, 0, 0);
            fixture.Accessors[position]!["max"] = new JsonArray(x + 1, 1, 0);
            if (ordinal == 1)
                Attribute(fixture, primitive, "TANGENT", "VEC4", Enumerable.Repeat(new[] { 0f, 1, 0, -1 }, 3).ToArray());
            fixture.Primitives.Add(primitive);
        }
        return fixture;
    }

    static int Attribute(SkinnedAttachmentGlbFixture fixture, JsonObject primitive, string semantic,
        string type, float[][] values, int componentType = 5126)
    {
        int size = componentType == 5121 ? 1 : componentType == 5123 ? 2 : 4;
        int accessor = fixture.Accessors.Count;
        var definition = new JsonObject
        {
            ["bufferView"] = fixture.AddView(new byte[values.Length * values[0].Length * size]),
            ["componentType"] = componentType,
            ["count"] = values.Length,
            ["type"] = type,
        };
        if (componentType != 5126) definition["normalized"] = true;
        fixture.Accessors.Add(definition);
        primitive["attributes"]![semantic] = accessor;
        for (int i = 0; i < values.Length; i++) fixture.SetElement(accessor, i, values[i]);
        return accessor;
    }

    static void AddImage(SkinnedAttachmentGlbFixture fixture, byte[] rgba, bool dataUri)
    {
        JsonArray images = fixture.Root["images"]!.AsArray();
        byte[] png = PngWriter.Encode(rgba, 2, 1);
        images.Add(dataUri
            ? new JsonObject { ["uri"] = "data:image/png;base64," + Convert.ToBase64String(png) }
            : new JsonObject { ["bufferView"] = fixture.AddView(png), ["mimeType"] = "image/png" });
        fixture.Root["textures"]!.AsArray().Add(new JsonObject { ["source"] = images.Count - 1 });
    }

    static void AssertMesh(SkinnedGltfMesh expected, SkinnedGltfMesh actual)
    {
        Assert.Equal(expected.Vertices, actual.Vertices);
        Assert.Equal(expected.Indices32, actual.Indices32);
        Assert.Equal(expected.IndexFormat, actual.IndexFormat);
        Assert.Equal(expected.InverseBind, actual.InverseBind);
        Assert.Equal(expected.RestPose, actual.RestPose);
        Assert.Equal(expected.Skeleton!.JointToNode, actual.Skeleton!.JointToNode);
        Assert.Equal(expected.Skeleton.NodeNames, actual.Skeleton.NodeNames);
        Assert.Equal(expected.Skeleton.ParentIndices, actual.Skeleton.ParentIndices);
        Assert.Equal(expected.Skeleton.NodeLogicalIndex, actual.Skeleton.NodeLogicalIndex);
        Assert.Equal(expected.Skeleton.RestLocal, actual.Skeleton.RestLocal);
    }

    static void AssertMaps(GltfMaterialMaps expected, GltfMaterialMaps actual)
    {
        Assert.Equal(expected.AlphaCutoff, actual.AlphaCutoff);
        AssertMap(expected.Albedo, actual.Albedo);
        AssertMap(expected.Normal, actual.Normal);
        AssertMap(expected.Roughness, actual.Roughness);
        AssertMap(expected.Emissive, actual.Emissive);
        Assert.Equal(expected.EmissiveFactor, actual.EmissiveFactor);
    }

    static void AssertMap(DecodedImage? expected, DecodedImage? actual)
    {
        Assert.Equal(expected.HasValue, actual.HasValue);
        if (expected is not DecodedImage image) return;
        Assert.NotNull(actual);
        Assert.Equal(image.Width, actual.Value.Width);
        Assert.Equal(image.Height, actual.Value.Height);
        Assert.Equal(image.Rgba, actual.Value.Rgba);
        Assert.Equal(image.Identity, actual.Value.Identity);
    }
}
