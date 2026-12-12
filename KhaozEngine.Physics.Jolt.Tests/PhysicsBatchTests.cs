using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using Xunit;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class PhysicsBatchTests
{
    [NativeFact]
    public unsafe void PhysicsRecordsMatchC11SizeAndFieldOffsets()
    {
        const string name = "khaoz_native_abi_layout_fixture";
        string file = OperatingSystem.IsWindows() ? name + ".dll"
            : OperatingSystem.IsMacOS() ? "lib" + name + ".dylib" : "lib" + name + ".so";
        nint fixture = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "NativeTestAssets", file));
        try
        {
            var layout = (delegate* unmanaged[Cdecl]<uint, uint, uint>)NativeLibrary.GetExport(fixture, "khaoz_test_world_layout");
            CheckLayout<khaoz_vec3>(layout, 0);
            CheckLayout<khaoz_quat>(layout, 1);
            CheckLayout<khaoz_pose>(layout, 2);
            CheckLayout<khaoz_world_desc>(layout, 3);
            CheckLayout<khaoz_operation>(layout, 4);
            CheckLayout<khaoz_reference>(layout, 5);
            CheckLayout<khaoz_static_box>(layout, 6);
            CheckLayout<khaoz_remove_static>(layout, 7);
            CheckLayout<khaoz_operation_result>(layout, 8);
            CheckLayout<khaoz_batch_view>(layout, 9);
            CheckLayout<khaoz_operation_error>(layout, 10);
            CheckLayout<khaoz_counts>(layout, 11);
            CheckLayout<khaoz_body_record>(layout, 12);
            CheckLayout<khaoz_contact_record>(layout, 13);

            layout = (delegate* unmanaged[Cdecl]<uint, uint, uint>)NativeLibrary.GetExport(fixture, "khaoz_test_shapes_layout");
            CheckLayout<khaoz_shape_leaf_desc>(layout, 0);
            CheckLayout<khaoz_shape_desc>(layout, 1);
            CheckLayout<khaoz_body_install>(layout, 2);
            CheckLayout<khaoz_installed_shape>(layout, 3);
            CheckLayout<khaoz_geometry_leaf>(layout, 4);
            CheckLayout<khaoz_geometry_face>(layout, 5);
            CheckLayout<khaoz_geometry_vertex>(layout, 6);
            CheckLayout<khaoz_geometry_triangle>(layout, 7);
            CheckLayout<khaoz_leaf_bounds>(layout, 8);
            CheckLayout<khaoz_selection>(layout, 9);
            CheckLayout<khaoz_query>(layout, 10);
            CheckLayout<khaoz_query_result>(layout, 11);
            CheckLayout<khaoz_geometry_manifest>(layout, 12);
            CheckLayout<khaoz_leaf_evidence>(layout, 13);
            CheckLayout<khaoz_rebase_evidence>(layout, 14);

            layout = (delegate* unmanaged[Cdecl]<uint, uint, uint>)NativeLibrary.GetExport(fixture, "khaoz_test_dynamics_layout");
            CheckLayout<khaoz_rigid_motion>(layout, 0);
            CheckLayout<khaoz_set_dynamic_velocity>(layout, 1);
            CheckLayout<khaoz_set_body_material>(layout, 2);
            CheckLayout<khaoz_constraint_end>(layout, 3);
            CheckLayout<khaoz_constraint_desc>(layout, 4);
            CheckLayout<khaoz_constraint_target>(layout, 5);

            layout = (delegate* unmanaged[Cdecl]<uint, uint, uint>)NativeLibrary.GetExport(fixture, "khaoz_test_checkpoint_layout");
            CheckLayout<khaoz_trace_scalar_header>(layout, 0);
            CheckLayout<khaoz_checkpoint_body_binding>(layout, 1);
        }
        finally
        {
            NativeLibrary.Free(fixture);
        }
    }

    private static unsafe void CheckLayout<T>(delegate* unmanaged[Cdecl]<uint, uint, uint> layout, uint record)
        where T : unmanaged
    {
        Assert.Equal((uint)Unsafe.SizeOf<T>(), layout(record, 1));
        FieldInfo[] fields = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance);
        Assert.Equal((uint)fields.Length, layout(record, 0));
        Array.Sort(fields, static (a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
        for (int i = 0; i < fields.Length; i++)
        {
            uint expected = layout(record, (uint)i + 2);
            Assert.True(expected == (uint)Marshal.OffsetOf<T>(fields[i].Name),
                $"{typeof(T).Name}.{fields[i].Name} has a different C11 field offset.");
        }
    }

    [Fact, Trait("Category", "Native")]
    public unsafe void UndersizedResultReportsRequiredCountsAndRereadsSameTick()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(Vector3.One);
        StaticHandle first = world.AddStatic(box, Pose.Identity);
        StaticHandle second = world.AddStatic(box, Pose.At(Vector3.UnitY));
        world.Step(1f / 60);
        ulong tick = world.CompletedTick;
        khaoz_counts counts = default;
        var untouched = new khaoz_body_record { logical_id = ulong.MaxValue };
        uint kind = (uint)khaoz_record_kind.KHAOZ_RECORD_BODY;

        Assert.Equal((int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY,
            KhaozNative.khaoz_physics_read(world.NativeTokenForTests, tick, kind, &untouched, 1, &counts));
        Assert.Equal(0u, counts.written);
        Assert.Equal(2u, counts.required);
        Assert.Equal(ulong.MaxValue, untouched.logical_id);

        var records = new khaoz_body_record[counts.required];
        fixed (khaoz_body_record* destination = records)
        {
            Assert.Equal((int)khaoz_status_code.KHAOZ_OK,
                KhaozNative.khaoz_physics_read(world.NativeTokenForTests, tick, kind, destination,
                    (uint)records.Length, &counts));
        }
        Assert.Equal(2u, counts.written);
        Assert.Equal(2u, counts.required);
        Assert.Equal((ulong)first.Value, records[0].logical_id);
        Assert.Equal((ulong)second.Value, records[1].logical_id);
        Assert.Equal(tick, world.CompletedTick);

        world.Step(1f / 60);
        Assert.NotEqual(tick, world.CompletedTick);
    }

    [Fact, Trait("Category", "Native")]
    public void RejectedStaticCapacityLeavesTheWorldUsable()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default with { BodyCapacity = 1 });
        var box = new BoxShape(Vector3.One);
        StaticHandle first = world.AddStatic(box, Pose.Identity);
        long revision = world.StaticGeometryGeneration;
        var failure = Assert.Throws<PhysicsWorldException>(() => world.AddStatic(box, Pose.Identity));
        Assert.Equal(PhysicsWorldFailureReason.InsufficientCapacity, failure.Reason);
        Assert.Equal(0u, failure.OperationIndex);
        Assert.Equal(revision, world.StaticGeometryGeneration);

        world.RemoveStatic(first);
        StaticHandle second = world.AddStatic(box, Pose.Identity);
        Assert.NotEqual(first, second);
        world.RemoveStatic(first);
        world.Step(1f / 60);
        khaoz_body_record installed = Assert.Single(world.ReadCompletedBodies().ToArray());
        Assert.Equal((ulong)second.Value, installed.logical_id);
    }

    [Fact, Trait("Category", "Native")]
    public void StaticBoxRevisionAndTickFollowSuccessfulWrites()
    {
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        StaticHandle box;
        using (IPhysicsStaticMutationLease mutation = world.AcquireStaticMutationLease())
        {
            long start = mutation.StaticGeometryGeneration;
            Assert.Same(world, mutation.SourceWorld);
            box = world.AddStatic(new BoxShape(Vector3.One), new Pose(Vector3.UnitY, Quaternion.Identity));
            Assert.Equal(start + 1, mutation.StaticGeometryGeneration);
        }

        world.Step(1f / 60);
        Assert.NotEqual(0UL, world.CompletedTick);
        khaoz_body_record body = Assert.Single(world.ReadCompletedBodies().ToArray());
        Assert.Equal(Vector3.UnitY.Y, body.pose.position.y);

        world.RemoveStatic(box);
        long revision = world.StaticGeometryGeneration;
        world.RemoveStatic(box);
        Assert.Equal(revision, world.StaticGeometryGeneration);
        world.Step(1f / 60);
        Assert.Empty(world.ReadCompletedBodies().ToArray());
    }
}
