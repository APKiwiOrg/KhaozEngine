using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuUtilities;
using BepuUtilities.Memory;
using KhaozEngine.Physics;

namespace KhaozEngine.Physics.Bepu;

/// <summary>Accumulates source convex leaves without final nonconvex manifold reduction.</summary>
internal sealed class CapsuleContactCollector
{
    const int MaximumChildren = 4096;
    readonly List<Pair> _pairs = new();
    internal CapsuleContactProof Proof { get; } = new();
    readonly List<(Pair Owner, int ChildIndex)> _leaves = new();

    internal sealed class Pair
    {
        public TypedIndex Shape;
        public RigidPose Pose;
        public int Handle;
        public bool Dynamic;
        public readonly List<Child> Children = new();
        public readonly List<int> MeshTriangles = new();
        public BoundingBox MeshBounds;
    }

    internal readonly record struct Child(int Index, ConvexContactManifold Manifold);

    public int PairCount { get; private set; }
    public bool Valid { get; private set; }
    public float Margin { get; set; }
    public Pair PairAt(int index) => _pairs[index];

    public void Reset()
    {
        PairCount = 0;
        _leaves.Clear();
        Proof.Reset();
        Valid = true;
    }

    public void AddPair(TypedIndex shape, RigidPose pose, int handle, bool dynamic)
    {
        if (_pairs.Count == PairCount) _pairs.Add(new Pair());
        Pair pair = _pairs[PairCount++];
        pair.Shape = shape;
        pair.Pose = pose;
        pair.Handle = handle;
        pair.Dynamic = dynamic;
        pair.Children.Clear();
        pair.MeshTriangles.Clear();
    }

    public int AddLeaf(Pair owner, int childIndex)
    {
        if (_leaves.Count == MaximumChildren)
        {
            Valid = false;
            return -1;
        }
        int id = _leaves.Count;
        _leaves.Add((owner, childIndex));
        return id;
    }

    void AddManifold<TManifold>(Pair pair, int childIndex, ref TManifold manifold)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        for (int i = 0; i < manifold.Count && Valid; i++)
        {
            manifold.GetContact(i, out _, out Vector3 normal, out float depth, out int feature);
            Valid = Proof.Add(pair.Handle, pair.Dynamic, childIndex, new(-normal, depth, feature), Margin);
        }
    }

    public void FinishChildren(Shapes shapes, BufferPool pool)
    {
        for (int i = 0; i < PairCount && Valid; i++)
        {
            Pair pair = _pairs[i];
            if (pair.Shape.Type == default(Mesh).TypeId)
            {
                if (!CapsuleMeshContacts.Smooth(shapes, pool, pair))
                {
                    Valid = false;
                    return;
                }
            }
            foreach (Child child in pair.Children)
            {
                ConvexContactManifold manifold = child.Manifold;
                AddManifold(pair, child.Index, ref manifold);
            }
        }
    }

    public readonly struct Callbacks(CapsuleContactCollector owner) : ICollisionCallbacks
    {
        // All submitted pairs are convex leaves. Receiving a nested child would break provenance and
        // completeness, so fail closed rather than accepting an unaccounted reduction path.
        public bool AllowCollisionTesting(int pairId, int childA, int childB)
        {
            owner.Valid = false;
            return false;
        }

        public void OnChildPairCompleted(int pairId, int childA, int childB, ref ConvexContactManifold manifold)
            => owner.Valid = false;

        public void OnPairCompleted<TManifold>(int pairId, ref TManifold manifold)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            var leaf = owner._leaves[pairId];
            if (leaf.Owner.Shape.Type == default(Mesh).TypeId)
            {
                if (typeof(TManifold) != typeof(ConvexContactManifold))
                {
                    owner.Valid = false;
                    return;
                }
                leaf.Owner.Children.Add(new Child(leaf.ChildIndex,
                    Unsafe.As<TManifold, ConvexContactManifold>(ref manifold)));
            }
            else owner.AddManifold(leaf.Owner, leaf.ChildIndex, ref manifold);
        }
    }
}
