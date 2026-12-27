using System;
using System.Collections.Generic;
using KhaozEngine.Render3D.Internal.Animation;

namespace KhaozEngine.Render3D
{
    /// <summary>Per-skeleton-node blend weights in [0,1], the spatial gate a <see cref="AnimationLayer"/> composites
    /// through: weight 1 lets a node take the layer fully, 0 leaves it on the base, a fraction blends. A mask is a
    /// skeleton-shaped array (one weight per <see cref="Skeleton.NodeCount"/> node, in node order), reusable and
    /// allocation-free to apply (<see cref="Weight"/> is a plain array read). Build one for an upper-body action with
    /// <see cref="Subtree(Skeleton, int, float)"/> / <see cref="Subtree(Skeleton, string, float)"/>
    /// ("this bone and all its descendants at weight w, the rest at 0"). Pure presentation; GPU-free.</summary>
    public sealed class BoneMask
    {
        readonly float[] _weights;

        internal NativeMaskUpload? NativeUpload;
        internal float[] Weights => _weights;

        /// <summary>Number of skeleton nodes this mask covers (its weight-array length).</summary>
        public int NodeCount => _weights.Length;

        /// <summary>The per-node weight (0..1) at node index <paramref name="node"/>.</summary>
        public float Weight(int node) => _weights[node];

        /// <summary>Wrap an existing per-node weight array (one entry per skeleton node, each clamped to [0,1]). The
        /// array is COPIED, so the caller may reuse its buffer. Prefer <see cref="Full"/> / <see cref="Empty"/> /
        /// <see cref="Subtree(Skeleton, int, float)"/> for the common shapes.</summary>
        public BoneMask(ReadOnlySpan<float> weights)
        {
            _weights = new float[weights.Length];
            for (int i = 0; i < weights.Length; i++) _weights[i] = Math.Clamp(weights[i], 0f, 1f);
        }

        BoneMask(float[] owned) => _weights = owned;   // internal: takes ownership, values already clamped

        /// <summary>A mask that is weight 1 on every node (the layer takes the whole skeleton). Compositing a full
        /// mask is the single-full-layer fast path: it reduces to the layer pose itself.</summary>
        public static BoneMask Full(Skeleton skel)
        {
            if (skel is null) throw new ArgumentNullException(nameof(skel));
            var w = new float[skel.NodeCount];
            for (int i = 0; i < w.Length; i++) w[i] = 1f;
            return new BoneMask(w);
        }

        /// <summary>A mask that is weight 0 on every node (the layer affects nothing). Compositing an empty mask is a
        /// no-op that leaves the base pose unchanged.</summary>
        public static BoneMask Empty(Skeleton skel)
        {
            if (skel is null) throw new ArgumentNullException(nameof(skel));
            return new BoneMask(new float[skel.NodeCount]);   // default 0
        }

        /// <summary>A subtree mask: the node <paramref name="root"/> AND all of its descendants get
        /// <paramref name="weight"/>; every other node gets 0. This is the upper-body-action shape (mask the spine
        /// root so the torso + arms + head follow the action while the legs stay on locomotion). Relies on the
        /// skeleton's topological order (<c>ParentIndices[i] &lt; i</c>): a single forward pass propagates the flag
        /// from a marked parent to its children.</summary>
        public static BoneMask Subtree(Skeleton skel, int root, float weight)
        {
            if (skel is null) throw new ArgumentNullException(nameof(skel));
            if (root < 0 || root >= skel.NodeCount)
                throw new ArgumentOutOfRangeException(nameof(root), root, $"root must be a node index in [0, {skel.NodeCount}).");
            float w = Math.Clamp(weight, 0f, 1f);
            var weights = new float[skel.NodeCount];
            var inSubtree = new bool[skel.NodeCount];
            inSubtree[root] = true;
            weights[root] = w;
            int[] parents = skel.ParentIndices;
            for (int i = root + 1; i < skel.NodeCount; i++)
            {
                int p = parents[i];
                if (p >= 0 && inSubtree[p]) { inSubtree[i] = true; weights[i] = w; }
            }
            return new BoneMask(weights);
        }

        /// <summary>A subtree mask keyed by glTF node name. Resolves <paramref name="rootBoneName"/> through the
        /// names retained by <paramref name="skel"/>, then defers to <see cref="Subtree(Skeleton, int, float)"/>.</summary>
        public static BoneMask Subtree(Skeleton skel, string rootBoneName, float weight)
        {
            if (skel is null) throw new ArgumentNullException(nameof(skel));
            return Subtree(skel, skel.IndexOf(rootBoneName), weight);
        }

        /// <summary>A joint mask: each node named in <paramref name="jointNames"/> gets <paramref name="weight"/> and
        /// every other node gets 0, descendants included. This is the named-group shape a body's layers composite
        /// through, where a group is a list of joints rather than one subtree. A name listed twice is taken once.
        /// </summary>
        /// <param name="skel">The skeleton the mask covers.</param>
        /// <param name="jointNames">The joints the mask takes, each a node name the skeleton carries.</param>
        /// <param name="weight">The weight of a named joint, clamped to [0,1].</param>
        /// <exception cref="BoneMaskArgumentException">A name is not in the skeleton. The reason is
        /// <see cref="BoneMaskRefusal.JointNameMissing"/> and JointName carries the requested name.</exception>
        public static BoneMask ForJoints(Skeleton skel, IReadOnlyList<string> jointNames, float weight = 1f)
        {
            if (skel is null) throw new ArgumentNullException(nameof(skel));
            if (jointNames is null) throw new ArgumentNullException(nameof(jointNames));
            float w = Math.Clamp(weight, 0f, 1f);
            var weights = new float[skel.NodeCount];
            foreach (string name in jointNames)
            {
                if (name is null || !skel.TryIndexOf(name, out int node))
                    throw new BoneMaskArgumentException(BoneMaskRefusal.JointNameMissing,
                        $"The skeleton has no joint named '{name}'.", nameof(jointNames))
                    { JointName = name };
                weights[node] = w;
            }
            return new BoneMask(weights);
        }

        /// <summary>A subtree mask keyed by bone NAME: resolves <paramref name="rootBoneName"/> to a node via
        /// <paramref name="boneNames"/> (one name per skeleton node, in node order) then defers to
        /// <see cref="Subtree(Skeleton, int, float)"/>. Throws if the name is not found. Use the index overload in a
        /// hot path; this is the authoring convenience.</summary>
        public static BoneMask Subtree(Skeleton skel, string rootBoneName, IReadOnlyList<string> boneNames, float weight)
        {
            if (skel is null) throw new ArgumentNullException(nameof(skel));
            if (rootBoneName is null) throw new ArgumentNullException(nameof(rootBoneName));
            if (boneNames is null) throw new ArgumentNullException(nameof(boneNames));
            if (boneNames.Count != skel.NodeCount)
                throw new BoneMaskArgumentException(BoneMaskRefusal.NameCountMismatch,
                    $"boneNames length {boneNames.Count} must equal node count {skel.NodeCount}.", nameof(boneNames))
                { NameCount = boneNames.Count, NodeCount = skel.NodeCount };
            int node = -1;
            for (int i = 0; i < boneNames.Count; i++)
                if (string.Equals(boneNames[i], rootBoneName, StringComparison.Ordinal)) { node = i; break; }
            if (node < 0)
                throw new BoneMaskArgumentException(BoneMaskRefusal.SubtreeRootMissing,
                    $"bone '{rootBoneName}' was not found in the skeleton.", nameof(rootBoneName))
                { JointName = rootBoneName };
            return Subtree(skel, node, weight);
        }
    }
}
