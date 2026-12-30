using System;
using System.Collections.Generic;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.MapDoc.Spaces;

internal sealed class MapMembershipSpaceTree
{
    internal const int None = -1;
    internal const int Broken = -2;

    readonly Dictionary<string, int> _indices;
    internal readonly string[] Ids;
    internal readonly int[] Parents, Roots, Owners, Starts, Ends, Order;
    internal readonly bool[] BrokenCuts;
    internal int Count { get; }

    internal MapMembershipSpaceTree(IReadOnlyList<MapSpaceDoc> spaces, Func<MapRecordRef, bool>? hasSpace = null)
    {
        int count = spaces.Count;
        Ids = new string[count];
        _indices = new(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            Ids[i] = spaces[i].Id;
            _indices.Add(Ids[i], i);
        }
        Parents = new int[count];
        var aliases = new int[count];
        for (int i = 0; i < count; i++)
        {
            Parents[i] = Link(spaces[i].Parent);
            aliases[i] = Link(spaces[i].AliasOf);
        }
        Roots = Resolve(Parents);
        Owners = Resolve(aliases);

        Starts = new int[count];
        Array.Fill(Starts, None);
        Ends = new int[count];
        Order = new int[count];
        BrokenCuts = new bool[count];
        var child = new int[count];
        Array.Fill(child, None);
        var next = new int[count];
        int firstRoot = None;
        for (int i = count - 1; i >= 0; i--)
        {
            if (Roots[i] == Broken || Owners[i] == Broken) continue;
            int parent = Parents[i];
            if (parent == None || Owners[parent] == Broken)
            {
                BrokenCuts[i] = parent != None;
                next[i] = firstRoot;
                firstRoot = i;
            }
            else
            {
                next[i] = child[parent];
                child[parent] = i;
            }
        }

        int visited = 0;
        for (int current = firstRoot; current != None;)
        {
            Starts[current] = visited;
            Order[visited++] = current;
            if (child[current] != None)
            {
                BrokenCuts[child[current]] = BrokenCuts[current];
                current = child[current];
                continue;
            }
            while (current != None)
            {
                Ends[current] = visited;
                int sibling = next[current];
                int parent = Parents[current];
                if (sibling != None)
                {
                    BrokenCuts[sibling] |= parent >= 0 && Owners[parent] != Broken && BrokenCuts[current];
                    current = sibling;
                    break;
                }
                current = parent >= 0 && Owners[parent] != Broken ? parent : None;
            }
        }
        Count = visited;

        int Link(MapRecordRef? reference) => reference is null ? None :
            (hasSpace is null || hasSpace(reference)) && _indices.TryGetValue(reference.Id, out int index) ? index : Broken;
    }

    internal int Find(string id) => _indices.TryGetValue(id, out int index) ? index : Broken;
    internal int CutParent(int row) => Parents[row] >= 0 && Owners[Parents[row]] != Broken ? Parents[row] : None;

    internal static MapMembershipSpaceTree Read(MapScopedSurfaces view)
    {
        var spaces = new List<MapSpaceDoc>();
        var anchors = new Dictionary<string, MapPatchKey>(StringComparer.Ordinal);
        foreach (var read in view.Witness.Present)
        {
            if (!view.TryAcquiredPatch(read.Key, out var patch, out _) || patch is null) continue;
            foreach (var record in patch.Records)
            {
                if (record is not MapSpaceDoc space) continue;
                anchors.Add(space.Id, read.Key);
                spaces.Add(space);
            }
        }
        return new(spaces, reference => anchors.TryGetValue(reference.Id, out var anchor) && anchor == reference.Anchor);
    }

    static int[] Resolve(int[] next)
    {
        const int unvisited = -3, visiting = -4;
        var result = new int[next.Length];
        Array.Fill(result, unvisited);
        for (int i = 0; i < next.Length; i++)
        {
            int current = i;
            while (current >= 0 && result[current] == unvisited)
            {
                result[current] = visiting;
                if (next[current] == None)
                {
                    result[current] = current;
                    break;
                }
                current = next[current];
            }
            int root = current == Broken || result[current] == visiting ? Broken : result[current];
            for (current = i; current >= 0 && result[current] == visiting; current = next[current])
                result[current] = root;
        }
        return result;
    }
}
