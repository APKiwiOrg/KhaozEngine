using System;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.Render3D;

/// <summary>The scope that ends the rows of a native producer call.</summary>
public sealed unsafe class NativeProducerResultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_rows_end_with_the_scope_that_copies_them(bool copyThrows)
    {
        khaoz_producers_prop_cluster_result result = MergeTriangle();

        if (copyThrows) Assert.Throws<CopyFault>(Copy);
        else Copy();

        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE, khaoz_producers_release(result.token));

        void Copy()
        {
            using var owner = new NativeProducerResult(result.token);
            Assert.Equal(1f, owner.Rows((ModelVertex*)result.vertices, result.vertex_count)[1].Position.X);
            if (copyThrows) throw new CopyFault();
        }
    }

    sealed class CopyFault : Exception;

    static khaoz_producers_prop_cluster_result MergeTriangle()
    {
        var vertices = stackalloc khaoz_producers_model_vertex[3];
        new Span<khaoz_producers_model_vertex>(vertices, 3).Clear();
        vertices[1].position[0] = vertices[2].position[1] = 1f;
        var indices = stackalloc uint[] { 0, 1, 2 };
        var mesh = new khaoz_producers_prop_mesh
        {
            vertices = vertices,
            indices = indices,
            vertex_count = 3,
            index_count = 3,
        };
        var placement = new khaoz_producers_prop_placement { scale = 1f };
        var desc = new khaoz_producers_prop_cluster_desc
        {
            byte_size = (uint)sizeof(khaoz_producers_prop_cluster_desc),
            abi_version = khaoz_native_abi_version(),
            placements = &placement,
            meshes = &mesh,
            placement_count = 1,
            mesh_count = 1,
            placement_stride = (uint)sizeof(khaoz_producers_prop_placement),
            mesh_stride = (uint)sizeof(khaoz_producers_prop_mesh),
            vertex_stride = (uint)sizeof(khaoz_producers_model_vertex),
        };
        khaoz_producers_prop_cluster_result result = default;
        Assert.Equal((int)khaoz_status_code.KHAOZ_OK, khaoz_producers_prop_cluster(&desc, &result));
        return result;
    }
}
