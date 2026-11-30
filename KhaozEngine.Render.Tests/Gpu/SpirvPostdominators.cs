using System.Collections.Generic;
using System.Linq;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvPostdominators
{
    const uint Exit = 0;

    /// <summary>Finds the first block every path reaches by computing dominators on the reversed graph.</summary>
    internal static Dictionary<uint, uint> Find(Dictionary<uint, uint[]> successors)
    {
        var graph = successors.ToDictionary(pair => pair.Key, pair => pair.Value.Length == 0 ? [Exit] : pair.Value);
        graph.Add(Exit, []);
        var predecessors = graph.Keys.ToDictionary(id => id, _ => new List<uint>());
        foreach (var (from, targets) in graph)
            foreach (uint target in targets)
                predecessors[target].Add(from);

        var order = ReversePostorder(predecessors);
        var reachesExit = order.ToHashSet();
        // An arm that cannot reach a return must not make the other arm appear to reconverge.
        foreach (uint id in graph.Keys.Where(id => !reachesExit.Contains(id)).ToArray())
        {
            graph[id] = [.. graph[id], Exit];
            predecessors[Exit].Add(id);
        }
        if (order.Count != graph.Count)
            order = ReversePostorder(predecessors);

        var rank = order.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var joins = new Dictionary<uint, uint> { [Exit] = Exit };
        bool changed;
        do
        {
            changed = false;
            foreach (uint id in order.Skip(1))
            {
                uint join = graph[id].Where(joins.ContainsKey).Aggregate((left, right) => Intersect(left, right, joins, rank));
                if (joins.TryGetValue(id, out uint previous) && previous == join) continue;
                joins[id] = join;
                changed = true;
            }
        } while (changed);
        return joins;
    }

    static List<uint> ReversePostorder(Dictionary<uint, List<uint>> predecessors)
    {
        var seen = new HashSet<uint>();
        var order = new List<uint>();
        Visit(Exit);
        order.Reverse();
        return order;

        void Visit(uint id)
        {
            if (!seen.Add(id)) return;
            foreach (uint predecessor in predecessors[id])
                Visit(predecessor);
            order.Add(id);
        }
    }

    static uint Intersect(uint left, uint right, Dictionary<uint, uint> joins, Dictionary<uint, int> rank)
    {
        while (left != right)
        {
            if (rank[left] > rank[right]) left = joins[left];
            else right = joins[right];
        }
        return left;
    }
}
