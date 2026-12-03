using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Locomotion.Contacts;

internal sealed class SupportFeatureCorrespondence
{
    readonly Dictionary<int, int> _projection = [];

    internal static SupportFeatureCorrespondence Capture(SupportEquivalenceQueryAnchor question,
        IPhysicsWorld world, IPhysicsQueryLease lease)
    {
        var mapping = new SupportFeatureCorrespondence();
        var queries = (IAuthoredSupportQueries)world;
        var probe = new CapsuleShape(question.Radius, question.Length);
        var addresses = new int[SupportNeighborhoodResult.MaximumElements];
        if (question.TargetId is int owner)
        {
            var faces = new CapsuleIncidentFace[addresses.Length];
            var feature = queries.QueryCapsuleFeature(lease, new(owner), probe, question.Pose, question.Band,
                faces, QueryFilter.StaticsOnly, out int authoredFeature, addresses);
            if (feature.Status == CapsuleFeatureStatus.Complete)
                mapping.Add(authoredFeature, feature.FeatureId);
            for (int i = 0; i < feature.Written; i++)
                mapping.Add(addresses[i], faces[i].FaceId);
        }
        else
        {
            var elements = new SupportElement[addresses.Length];
            var joins = new ulong[elements.Length * SupportNeighborhoodResult.JoinWordsFor(elements.Length)];
            var neighborhood = queries.QuerySupportNeighborhood(lease, probe, question.Pose, question.Band,
                elements, joins, QueryFilter.StaticsOnly, addresses);
            for (int i = 0; i < neighborhood.Elements; i++)
                mapping.Add(addresses[i], elements[i].ElementId);
        }
        return mapping;
    }

    void Add(int authored, int represented)
    {
        if (authored >= 0) _projection.TryAdd(authored, represented);
    }

    internal Entry[] Entries() => _projection.OrderBy(pair => pair.Key)
        .Select(pair => new Entry(pair.Key, pair.Value)).ToArray();

    internal static SupportFeatureCorrespondence FromEntries(IEnumerable<Entry> entries)
    {
        var mapping = new SupportFeatureCorrespondence();
        foreach (Entry entry in entries)
            mapping._projection.Add(entry.Authored, entry.Represented);
        return mapping;
    }

    internal readonly record struct Entry(int Authored, int Represented);

    internal int CompatibilityId(int authored) => _projection.GetValueOrDefault(authored, -1);
}
