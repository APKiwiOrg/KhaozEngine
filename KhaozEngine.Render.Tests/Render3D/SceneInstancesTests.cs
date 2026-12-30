using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    public class SceneInstancesTests
    {
        [Fact]
        public void Begin_Clears_DrawQueues_InOrder()
        {
            var s = new SceneInstances();
            s.Add(new MeshHandle(2), Matrix4x4.CreateTranslation(1, 0, 0), Color.White);
            s.Add(new MeshHandle(5), Matrix4x4.CreateTranslation(0, 0, 3), Color.White);

            Assert.Equal(2, s.Items.Count);
            Assert.Equal(2, s.Items[0].Mesh.Index);
            Assert.Equal(5, s.Items[1].Mesh.Index);
            Assert.Equal(1f, s.Items[0].World.M41, 4);   // translation X of the first instance

            s.Begin();
            Assert.Empty(s.Items);
        }

        [Fact]
        public void A_queue_refuses_every_change_while_its_rows_are_read_and_takes_it_afterwards()
        {
            var rigid = new SceneInstances();
            var mesh = new MeshHandle(1);
            Matrix4x4 at = Matrix4x4.Identity;
            Action[] rigidChanges =
            [
                () => rigid.Add(mesh, at, Color.White),
                () => rigid.Add(mesh, at, Color.White, Material.None),
                () => rigid.Add(new RigidInstanceDraw(mesh, at)),
                () => rigid.Add(new RigidInstanceDraw(mesh, at), relevantCut: true),
                () => rigid.Add(mesh, at, Color.White, Material.None, .5f, .1f, Color.White),
                () => rigid.Add(mesh, at, Color.White, Material.None, .5f, .1f, Color.White, true),
                () => rigid.Add(mesh, at, Color.White, Material.None, .5f, .1f, Color.White, true, true),
                () => rigid.Add(mesh, at, Color.White, Material.None, .5f, .1f, Color.White, true, true, 1f),
                () => rigid.AddShadowOnly(mesh, at),
                () => rigid.SetInteriorCut(0, true),
                rigid.Begin,
            ];
            var skinned = new SkinnedSceneInstances();
            var skin = new SkinnedMeshHandle(1);
            Action[] skinnedChanges =
            [
                () => skinned.Add(skin, at, Color.White, Material.None),
                () => skinned.Add(skin, at, Color.White, Material.None, .5f, .1f, Color.White),
                () => skinned.Add(skin, at, Color.White, Material.None, .5f, .1f, Color.White, false),
                () => skinned.Add(new SkinnedInstanceDraw(skin, at)),
                skinned.Begin,
            ];
            rigidChanges[0]();
            skinnedChanges[0]();

            using (var outer = rigid.Read())
            using (var outerSkins = skinned.Read())
            {
                Assert.Throws<NotSupportedException>(ReadAndFail);
                foreach (Action change in rigidChanges.Concat(skinnedChanges)) Assert.Throws<InvalidOperationException>(change);
                Assert.Equal((1, 1), (outer.Rows.Length, outerSkins.Rows.Length));
            }
            Assert.False(rigid.Items[0].CutInsideInteriors);

            // The last change of each list clears its queue.
            foreach (Action change in rigidChanges[..^1].Concat(skinnedChanges[..^1])) change();
            Assert.Equal((10, 5), (rigid.Items.Count, skinned.Items.Count));
            Assert.True(rigid.Items[0].CutInsideInteriors);
            rigid.Begin();
            skinned.Begin();
            Assert.Empty(rigid.Items);
            Assert.Empty(skinned.Items);

            void ReadAndFail()
            {
                using var inner = rigid.Read();
                using var innerSkins = skinned.Read();
                throw new NotSupportedException();
            }
        }

        [Fact]
        public void Add_Stores_PerInstance_Tint()
        {
            var s = new SceneInstances();
            var red = new Color(1f, 0f, 0f, 1f);
            s.Add(new MeshHandle(0), Matrix4x4.Identity, red);

            Assert.Equal(red, s.Items[0].Tint);
        }

        [Fact]
        public void Add_Without_Material_Defaults_To_None()
        {
            var s = new SceneInstances();
            s.Add(new MeshHandle(0), Matrix4x4.Identity, Color.White);

            Assert.Equal(Color.Transparent, s.Items[0].Material.Emissive);
            Assert.Equal(0f, s.Items[0].Material.Specular);
            Assert.Equal(32f, s.Items[0].Material.Shininess, 4);
        }

        [Fact]
        public void Add_Stores_PerInstance_Material()
        {
            var s = new SceneInstances();
            var glow = new Color(0.8f, 0.2f, 0.1f, 1f);
            s.Add(new MeshHandle(3), Matrix4x4.Identity, Color.White, Material.Glowing(glow));

            Assert.Equal(glow, s.Items[0].Material.Emissive);
            Assert.Equal(0f, s.Items[0].Material.Specular);
        }

        [Fact]
        public void Material_None_Is_Matte()
        {
            var m = Material.None;
            Assert.Equal(Color.Transparent, m.Emissive);
            Assert.Equal(0f, m.Specular);
            Assert.Equal(32f, m.Shininess, 4);
        }

        [Fact]
        public void Material_Emissive_Glows_No_Specular()
        {
            var c = new Color(0.1f, 0.9f, 0.3f, 1f);
            var m = Material.Glowing(c);
            Assert.Equal(c, m.Emissive);
            Assert.Equal(0f, m.Specular);
            Assert.Equal(32f, m.Shininess, 4);
        }

        [Fact]
        public void Material_Shiny_Specular_No_Glow()
        {
            var m = Material.Shiny(0.7f, 64f);
            Assert.Equal(Color.Transparent, m.Emissive);
            Assert.Equal(0.7f, m.Specular, 4);
            Assert.Equal(64f, m.Shininess, 4);
        }

        [Fact]
        public void Material_Shiny_Default_Shininess_Is_48()
        {
            var m = Material.Shiny(0.5f);
            Assert.Equal(48f, m.Shininess, 4);
        }
    }
}
