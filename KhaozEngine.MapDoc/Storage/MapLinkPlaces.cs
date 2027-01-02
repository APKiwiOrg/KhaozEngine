using System.Collections.Generic;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>The records that tell the place of a link, one of them twice when two links on the way name it. It asks each link once, because in a damaged map links can stand on links, in a circle, in a long row, or many on the same.</summary>
internal sealed class MapLinkPlaces(MapSurfaceSet set)
{
    readonly Dictionary<MapVerticalLink, Node> _nodes = new(ReferenceEqualityComparer.Instance);
    readonly Stack<Node> _open = new();
    int _round;

    internal IReadOnlyList<MapTopologyRecord> Of(MapVerticalLink link)
    {
        _round++;
        var places = new List<MapTopologyRecord>();
        Open(NodeOf(link));
        while (_open.TryPop(out Node? node))
        {
            places.AddRange(node.Places ?? Read(node));
            foreach (Node next in node.Links) Open(next);
        }
        return places;
    }

    void Open(Node node)
    {
        if (node.Round == _round) return;
        node.Round = _round;
        _open.Push(node);
    }

    List<MapTopologyRecord> Read(Node node)
    {
        node.Places = [];
        foreach (MapRecordRef carrier in MapSurfaceReferences.Carriers(node.Link))
        {
            if (!set.TryGetRecord(carrier, out MapTopologyRecord? record)) continue;
            if (record is MapVerticalLink link) node.Links.Add(NodeOf(link));
            else node.Places.Add(record!);
        }
        return node.Places;
    }

    Node NodeOf(MapVerticalLink link)
    {
        if (!_nodes.TryGetValue(link, out Node? node)) _nodes.Add(link, node = new(link));
        return node;
    }

    sealed class Node(MapVerticalLink link)
    {
        internal MapVerticalLink Link { get; } = link;
        internal List<Node> Links { get; } = [];
        internal List<MapTopologyRecord>? Places { get; set; }
        internal int Round { get; set; }
    }
}
