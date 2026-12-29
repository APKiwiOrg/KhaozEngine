using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Native.Interop.khaoz_gltf_kind;

namespace KhaozEngine.Render3D
{
    /// <summary>One welded material part of a glTF mesh and its decoded maps.</summary>
    public readonly struct GltfMeshPart
    {
        /// <summary>The welded geometry of one material's primitives.</summary>
        public GltfMesh Mesh { get; }
        /// <summary>That material's decoded baseColor/normal/roughness textures (all-absent when it has none).</summary>
        public GltfMaterialMaps Maps { get; }
        public GltfMeshPart(GltfMesh mesh, GltfMaterialMaps maps) { Mesh = mesh; Maps = maps; }
    }

    /// <summary>Loads glTF geometry, materials, skeletal animations and node transforms.</summary>
    public static partial class GltfLoader
    {
        public static GltfMesh Load(string path) => Load(path, allow: null);

        internal static GltfMesh Load(string path, Func<GltfExternalFileRequest, string?>? allow)
        {
            using var document = NativeGltfDocument.OpenPath(path, allow: allow);
            return new NativeGltfGeometry(document, KHAOZ_GLTF_SCENE, releaseDocument: true).Rigid(0);
        }

        /// <summary>Load a welded group per mesh node in logical order, then unplaced meshes at identity.</summary>
        public static IReadOnlyList<GltfMesh> LoadGroups(string path)
        {
            using var document = NativeGltfDocument.OpenPath(path);
            var geometry = new NativeGltfGeometry(document, KHAOZ_GLTF_GROUPS, releaseDocument: true);
            var groups = new GltfMesh[geometry.Parts.Length];
            for (int i = 0; i < groups.Length; i++) groups[i] = geometry.Rigid(i);
            return groups;
        }

        /// <summary>Read named nodes in logical order, including duplicate names and nodes without geometry.</summary>
        public static unsafe IReadOnlyList<GltfNamedNode> LoadNamedNodes(string path)
        {
            using var document = NativeGltfDocument.OpenPath(path);
            var counts = document.Build(KHAOZ_GLTF_NAMED_NODES, default);
            var rows = new khaoz_gltf_named_node[counts.named_nodes];
            var text = new byte[counts.text_bytes];
            fixed (khaoz_gltf_named_node* row = rows)
            fixed (byte* bytes = text)
                document.Read(new() { capacity = counts, named_nodes = row, text_bytes = bytes });
            document.Dispose();
            var nodes = new GltfNamedNode[rows.Length];
            for (int i = 0; i < nodes.Length; i++)
            {
                var row = rows[i];
                nodes[i] = new(NativeGltfDocument.DecodeText(text, row.name),
                    MemoryMarshal.Cast<float, Matrix4x4>(row.world.values)[0]);
            }
            return nodes;
        }

        /// <summary>Load a single mesh with maps from the first textured material.</summary>
        public static (GltfMesh Mesh, GltfMaterialMaps Maps) LoadWithMaterial(string path) =>
            LoadWithMaterial(path, null);

        internal static (GltfMesh Mesh, GltfMaterialMaps Maps) LoadWithMaterial(string path, string? entryId)
        {
            using var document = NativeGltfDocument.OpenPath(path, entryId);
            var mesh = new NativeGltfGeometry(document, KHAOZ_GLTF_SCENE).Rigid(0);
            var surfaces = document.ReadSurfaces();
            surfaces.AdmitMaps(surfaces.SingleMaterial);
            return (mesh, surfaces.Maps(surfaces.SingleMaterial));
        }

        /// <summary>Load a welded mesh with each material's average albedo multiplied into its base color.</summary>
        public static GltfMesh LoadFlattenedAlbedo(string path) => LoadFlattenedAlbedo(path, null);

        internal static GltfMesh LoadFlattenedAlbedo(string path, string? entryId)
        {
            using var document = NativeGltfDocument.OpenPath(path, entryId);
            return FlattenedAlbedo(document);
        }

        /// <summary>Load flattened albedo from a binary glTF with embedded resources.</summary>
        public static GltfMesh LoadFlattenedAlbedo(ReadOnlyMemory<byte> glb, string identity)
        {
            using var document = NativeGltfDocument.OpenBytes(glb, identity);
            return FlattenedAlbedo(document);
        }

        static GltfMesh FlattenedAlbedo(NativeGltfDocument document) =>
            new NativeGltfGeometry(document, KHAOZ_GLTF_SCENE, document.ReadSurfaces().FlattenedColors(), releaseDocument: true).Rigid(0);

        /// <summary>Average the RGB of albedo texels with at least half alpha, or of all texels if none qualify.</summary>
        public static Vector3 AverageAlbedo(DecodedImage image)
        {
            byte[] px = image.Rgba;
            int texels = image.Width * image.Height;
            if (px == null || texels <= 0 || px.Length < texels * 4) return Vector3.One;

            long r = 0, g = 0, b = 0, opaque = 0;      // texels with alpha >= 0.5
            long ra = 0, ga = 0, ba = 0;               // all texels (fallback)
            for (int i = 0; i < texels; i++)
            {
                byte pr = px[i * 4], pg = px[i * 4 + 1], pb = px[i * 4 + 2], pa = px[i * 4 + 3];
                ra += pr; ga += pg; ba += pb;
                if (pa / 255f >= 0.5f) { r += pr; g += pg; b += pb; opaque++; }
            }
            if (opaque > 0) return new Vector3(r / (float)opaque, g / (float)opaque, b / (float)opaque) / 255f;
            return new Vector3(ra / (float)texels, ga / (float)texels, ba / (float)texels) / 255f;
        }

    }
}
