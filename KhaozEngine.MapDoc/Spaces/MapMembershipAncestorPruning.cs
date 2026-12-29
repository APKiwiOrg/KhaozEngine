using System;

namespace KhaozEngine.MapDoc.Spaces;

internal static class MapMembershipAncestorPruning
{
    internal static void Mark(IMapMembershipPointInput input, MapMembershipSpaceTree tree, MapMembershipPointScratch scratch)
    {
        var visited = scratch.VisitedAncestors;
        var removed = scratch.RemovedOwners;
        Array.Clear(visited);
        Array.Clear(removed);
        for (int i = 0; i < scratch.IncludedCount; i++)
        {
            var space = scratch.Included[i].Space;
            if (space is null) continue;
            int row = tree.Find(space.Id);
            if (row < 0 || tree.Roots[row] < 0)
            {
                Replay(input, space);
                continue;
            }
            for (int parent = tree.Parents[row]; parent >= 0 && !visited[parent]; parent = tree.Parents[parent])
            {
                int owner = tree.Owners[parent];
                if (owner < 0)
                {
                    Replay(input, space);
                    break;
                }
                visited[parent] = true;
                removed[owner] = true;
            }
        }
        for (int i = 0; i < scratch.IncludedCount; i++)
            if (scratch.Included[i].Space is not null && tree.Find(scratch.Included[i].Owner) is >= 0 and var owner)
                scratch.Removed[i] = removed[owner];
    }

    static void Replay(IMapMembershipPointInput input, MapSpaceDoc space)
    {
        var path = input.Ancestors(space);
        for (int i = 1; i < path.Count; i++) _ = input.Owner(path[i]);
    }
}
