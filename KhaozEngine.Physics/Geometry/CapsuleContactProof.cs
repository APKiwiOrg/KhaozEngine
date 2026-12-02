using System;
using System.Collections.Generic;
using System.Numerics;

namespace KhaozEngine.Physics.Geometry;

internal readonly record struct PhysicsContactSample(Vector3 Normal, float Depth, int FeatureId);
internal readonly record struct PhysicsLeafContacts(long Generation, ColliderLeafKey Leaf, ReadOnlyMemory<PhysicsContactSample> Samples);

internal readonly struct PhysicsContactBatch(PhysicsEvidenceRead read,
    ReadOnlyMemory<PhysicsLeafContacts> leaves, float certifiedErrorMetres)
{
    internal ReadOnlySpan<PhysicsLeafContacts> Leaves => leaves.Span;
    internal float CertifiedErrorMetres { get; } = certifiedErrorMetres;

    internal bool Matches(in PhysicsEvidenceRead expectedRead) => read.HasSameBinding(expectedRead);
}

internal sealed class CapsuleContactProof
{
    const int MaximumContacts = 16384;
    internal const int MaximumSourceSamples = 16384;
    internal const float MaximumErrorMetres = 0.001f;
    readonly List<CapsuleContact> _contacts = [];

    internal void Reset() => _contacts.Clear();

    internal bool Add(int body, bool dynamic, int child, in PhysicsContactSample sample, float margin)
    {
        float separation = -sample.Depth;
        Vector3 normal = sample.Normal;
        if (!float.IsFinite(separation) || !float.IsFinite(normal.LengthSquared()) ||
            MathF.Abs(normal.LengthSquared() - 1f) > 0.0001f) return false;
        if (separation > margin) return true;
        if (_contacts.Count == MaximumContacts) return false;
        _contacts.Add(new CapsuleContact(normal, separation, dynamic, body, child, sample.FeatureId));
        return true;
    }

    internal CapsuleContactResult Publish(Span<CapsuleContact> destination, float error)
    {
        if (!float.IsFinite(error) || error < 0 || error > MaximumErrorMetres) return Uncertified();
        SortAndDeduplicate();
        int count = _contacts.Count;
        if (count > destination.Length) return new(false, 0, count, error);
        CopyTo(destination);
        return new(true, count, count, error);
    }

    internal static CapsuleContactResult Uncertified() => new(false, 0, 0, float.PositiveInfinity);

    void SortAndDeduplicate()
    {
        _contacts.Sort(ContactOrder.Instance);
        int written = 0;
        for (int i = 0; i < _contacts.Count; i++)
        {
            CapsuleContact contact = _contacts[i];
            if (written > 0)
            {
                CapsuleContact previous = _contacts[written - 1];
                if ((previous with { FeatureId = contact.FeatureId }) == contact) continue;
            }
            _contacts[written++] = contact;
        }
        if (written < _contacts.Count) _contacts.RemoveRange(written, _contacts.Count - written);
    }

    void CopyTo(Span<CapsuleContact> destination)
    {
        for (int i = 0; i < _contacts.Count; i++) destination[i] = _contacts[i];
    }

    sealed class ContactOrder : IComparer<CapsuleContact>
    {
        public static readonly ContactOrder Instance = new();

        public int Compare(CapsuleContact x, CapsuleContact y)
        {
            int c = x.Normal.X.CompareTo(y.Normal.X);
            if (c == 0) c = x.Normal.Y.CompareTo(y.Normal.Y);
            if (c == 0) c = x.Normal.Z.CompareTo(y.Normal.Z);
            if (c == 0) c = x.Separation.CompareTo(y.Separation);
            if (c == 0) c = x.Dynamic.CompareTo(y.Dynamic);
            if (c == 0) c = x.BodyHandle.CompareTo(y.BodyHandle);
            if (c == 0) c = x.ChildIndex.CompareTo(y.ChildIndex);
            return c != 0 ? c : x.FeatureId.CompareTo(y.FeatureId);
        }
    }

}
