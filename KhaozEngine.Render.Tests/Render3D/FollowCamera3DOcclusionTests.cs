using KhaozEngine.Tests.Physics;
using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    /// <summary>Covers the default camera eye and the boom sweep used when occlusion is enabled.</summary>
    public class FollowCamera3DOcclusionTests
    {
        [Fact]
        public void Occlusion_is_null_by_default_and_the_eye_is_unchanged()
        {
            var cam = new FollowCamera3D { Target = Vector3.Zero, Yaw = 0f, HeightOffset = 0f, MinPitch = 0f };
            cam.Pitch = 0f;
            cam.Distance = 10f;
            Assert.Null(cam.Occlusion);
            Assert.True(Vector3.Distance(cam.Eye, new Vector3(0, 0, 10)) < 1e-4f, cam.Eye.ToString());
        }

        [Fact]
        public void No_occluder_in_the_world_leaves_the_eye_at_full_distance()
        {
            using IPhysicsWorld world = PhysicsBackendWorlds.CreateDefault();   // empty world: nothing along the boom to hit
            var cam = new FollowCamera3D
            {
                Target = Vector3.Zero,
                Yaw = 0f,
                HeightOffset = 0f,
                MinPitch = 0f,
                Occlusion = world,
            };
            cam.Pitch = 0f;
            cam.Distance = 10f;
            Assert.True(Vector3.Distance(cam.Eye, new Vector3(0, 0, 10)) < 1e-4f, cam.Eye.ToString());
        }

        [Fact]
        public void A_wall_between_target_and_eye_pulls_the_eye_in_without_penetrating_it()
        {
            using IPhysicsWorld world = PhysicsBackendWorlds.CreateDefault();
            // A wall spanning the boom path (yaw 0, pitch 0: the boom runs straight down +Z), its near face at
            // z = 4.8, between the target at the origin and the geometric eye at z = 10.
            Vector3 wallHalfExtents = new(2f, 2f, 0.2f);
            Vector3 wallCentre = new(0f, 0f, 5f);
            world.AddStatic(new BoxShape(wallHalfExtents), Pose.At(wallCentre));
            world.Step(1f / 60f);

            var cam = new FollowCamera3D
            {
                Target = Vector3.Zero,
                Yaw = 0f,
                HeightOffset = 0f,
                MinPitch = 0f,
                Occlusion = world,
            };
            cam.Pitch = 0f;
            cam.Distance = 10f;

            Vector3 eye = cam.Eye;
            float distFromTarget = Vector3.Distance(eye, cam.Target);
            Assert.True(distFromTarget < cam.Distance - 1e-3f, $"eye should be pulled in, dist={distFromTarget}");

            float wallNearFaceZ = wallCentre.Z - wallHalfExtents.Z;
            Assert.True(eye.Z < wallNearFaceZ, $"eye should stay on the target side of the wall, eye={eye}");
        }

        [Fact]
        public void A_static_at_the_target_floors_the_boom_at_min_distance_without_a_degenerate_eye()
        {
            using IPhysicsWorld world = PhysicsBackendWorlds.CreateDefault();
            // A box straddling the target itself: the boom sweep contacts within a skin of the target centre, which
            // without a floor would collapse the eye onto the target and leave Forward/View with a zero-length look
            // direction (NaN). The MinOcclusionDistance floor must keep the eye finite and off the target.
            world.AddStatic(new BoxShape(new Vector3(0.5f, 0.5f, 0.5f)), Pose.At(Vector3.Zero));
            world.Step(1f / 60f);

            var cam = new FollowCamera3D
            {
                Target = Vector3.Zero,
                Yaw = 0f,
                HeightOffset = 0f,
                MinPitch = 0f,
                Occlusion = world,
            };
            cam.Pitch = 0f;
            cam.Distance = 10f;

            Vector3 eye = cam.Eye;
            Assert.False(float.IsNaN(eye.X) || float.IsNaN(eye.Y) || float.IsNaN(eye.Z), $"eye is NaN: {eye}");
            float distFromTarget = Vector3.Distance(eye, cam.Target);
            Assert.True(distFromTarget >= cam.MinOcclusionDistance - 1e-4f,
                $"eye should sit at least MinOcclusionDistance from the target, dist={distFromTarget}");
            // And the look direction is a real unit vector (not NaN), so View is well-formed.
            Assert.False(float.IsNaN(cam.Forward.X) || float.IsNaN(cam.Forward.Y) || float.IsNaN(cam.Forward.Z),
                $"Forward is NaN: {cam.Forward}");
        }
    }
}
