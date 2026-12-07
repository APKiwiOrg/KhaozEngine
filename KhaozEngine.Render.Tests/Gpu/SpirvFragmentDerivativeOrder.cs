using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal static class SpirvFragmentDerivativeOrder
{
    /// <summary>Requires fragment derivatives and implicit samples to execute in provably uniform control flow.</summary>
    internal static void RequireBeforeDiscardOrReturn(GpuShaderProgram program)
    {
        string label = program.Variant.Length == 0 ? program.Id : $"{program.Id}/{program.Variant}";
        new Analysis(SpirvFragmentModule.Read(program.Fragment.Spirv.Span, label), label).Require();
    }

    sealed class Analysis(SpirvFragmentModule module, string label)
    {
        readonly Dictionary<uint, Completion> _completions = [];
        readonly HashSet<uint> _preparing = [];
        readonly HashSet<(uint Function, bool MissingLanes)> _checked = [];

        internal void Require()
        {
            Assert.NotEmpty(module.Entries);
            foreach (uint entry in module.Entries)
            {
                Prepare(entry);
                Check(entry, missingLanes: null);
            }
        }

        Completion Prepare(uint id)
        {
            if (_completions.TryGetValue(id, out var prepared)) return prepared;
            Assert.True(module.Functions.TryGetValue(id, out var function) && function.Entry != 0,
                $"{label}: OpFunctionCall or OpEntryPoint names function %{id} without a body.");
            Assert.True(_preparing.Add(id), $"{label}: OpFunctionCall recursion at function %{id} has no proved return.");

            var pending = new Queue<uint>();
            pending.Enqueue(function.Entry);
            while (pending.TryDequeue(out uint blockId))
            {
                if (!function.Reachable.Add(blockId)) continue;
                var block = function.Blocks[blockId];
                PrepareBlock(block);
                foreach (uint target in block.Successors)
                    pending.Enqueue(target);
            }

            var counted = new List<SpirvCountedLoops.Loop>();
            foreach (uint blockId in function.Reachable)
            {
                var header = function.Blocks[blockId];
                if (header.Merge is not { Kind: Op.LoopMerge, Target: var merge, BackEdge: var backEdge }) continue;
                var region = ReachableUntil(function, header.Successors, merge);
                if (region.Contains(blockId))
                {
                    function.LoopRegions.Add(blockId, region);
                    var loop = module.CountedLoops.Find(function, header, merge, backEdge, region);
                    if (loop is null) header.UnprovedLoop = $"OpLoopMerge at block %{blockId} has no proved exit";
                    else counted.Add(loop);
                }
                AssignLoopCondition(function, header, merge);
            }
            FindLocalSelections(function);

            bool canReturn = function.Reachable.Any(blockId => function.Blocks[blockId].Returns);
            string? incomplete = function.Reachable.Select(blockId => function.Blocks[blockId].ProgressFailure)
                .FirstOrDefault(failure => failure is not null);
            if (!canReturn) incomplete ??= $"function %{id} has no reachable OpReturn or OpReturnValue";

            function.Divergence = ProveUniformControl(function, counted);
            foreach (uint blockId in function.Reachable)
            {
                var block = function.Blocks[blockId];
                if (block.Returns && (blockId != function.LastBlock || function.Divergence.ContainsKey(blockId)))
                    incomplete ??= $"Op{block.Terminator} in %{blockId} is not a single converged final return";
            }

            var completion = new Completion(canReturn, incomplete);
            _completions.Add(id, completion);
            _preparing.Remove(id);
            return completion;
        }

        void PrepareBlock(SpirvFragmentModule.Block block)
        {
            foreach (var operation in block.Operations)
            {
                string? failure = OperationFailure(operation);
                block.OperationFailure ??= failure;
                if (operation.Kind != Op.FunctionCall || Prepare(operation.Callee).CanReturn) continue;
                block.Successors = [];
                block.Returns = false;
                return;
            }

            if (block.Successors.Length == 0 && !block.Returns)
                block.OperationFailure ??= $"{block.Terminator} at block %{block.Id} has no proved continuation";
        }

        string? OperationFailure(SpirvFragmentModule.Operation operation)
        {
            return operation.Kind switch
            {
                Op.Kill or Op.TerminateInvocation or Op.DemoteToHelperInvocation
                    => operation.Kind.ToString(),
                Op.FunctionCall when Prepare(operation.Callee).Incomplete is { } reason
                    => $"OpFunctionCall to %{operation.Callee}: {reason}",
                _ => null,
            };
        }

        static void AssignLoopCondition(SpirvFragmentModule.Function function, SpirvFragmentModule.Block header, uint merge)
        {
            var seen = new HashSet<uint> { header.Id, merge };
            var block = header;
            while (block.Successors is [uint target] && seen.Add(target))
            {
                block = function.Blocks[target];
                if (block.Merge is not null) return;
                if (block.Successors.Length < 2) continue;
                block.LoopConditionMerge = merge;
                return;
            }
        }

        static void FindLocalSelections(SpirvFragmentModule.Function function)
        {
            foreach (uint id in function.Reachable)
            {
                var header = function.Blocks[id];
                if (!header.ConstantDefaultSwitch || header.Merge is not { Kind: Op.SelectionMerge, Target: var merge }) continue;
                var region = ReachableUntil(function, header.Successors, merge);
                if (region.Count == 0 || region.Contains(id) || CrossesIteration(function, id, merge, region) ||
                    region.Any(target => EscapeBeforeMerge(function.Blocks[target]) is not null)) continue;
                if (function.Reachable.Any(predecessor => predecessor != id && !region.Contains(predecessor) &&
                    function.Blocks[predecessor].Successors.Any(region.Contains))) continue;
                function.LocalSelections.Add((merge, region));
            }
        }

        void Check(uint id, string? missingLanes)
        {
            if (!_checked.Add((id, missingLanes is not null))) return;
            var function = module.Functions[id];
            var divergent = function.Divergence!;
            var pending = new Queue<(uint Block, string? MissingLanes)>();
            var visited = new HashSet<(uint Block, bool MissingLanes)>();
            pending.Enqueue((function.Entry, missingLanes));
            while (pending.TryDequeue(out var path))
            {
                if (!visited.Add((path.Block, path.MissingLanes is not null))) continue;
                var block = function.Blocks[path.Block];
                string? incomplete = path.MissingLanes ?? block.UnprovedLoop;
                foreach (var operation in block.Operations)
                {
                    string? reason = incomplete ?? divergent.GetValueOrDefault(block.Id);
                    if (operation.Derivative)
                        Assert.True(reason is null,
                            $"{label}: fragment function %{id}, block %{block.Id} uses Op{operation.Kind} under divergent control flow ({reason}).");
                    if (operation.Kind == Op.FunctionCall)
                    {
                        Check(operation.Callee, reason);
                        if (!_completions[operation.Callee].CanReturn) break;
                    }
                    incomplete ??= OperationFailure(operation);
                }
                foreach (uint target in block.Successors)
                    pending.Enqueue((target, incomplete));
            }
        }

        Dictionary<uint, string> ProveUniformControl(SpirvFragmentModule.Function function, List<SpirvCountedLoops.Loop> counted)
        {
            var phis = function.Reachable.SelectMany(id => function.Blocks[id].Phis).ToArray();
            var incomplete = ReachableUntil(function, function.Reachable
                .Where(id => function.Blocks[id].ProgressFailure is not null).ToArray(), stop: 0);
            while (true)
            {
                var divergent = FindDivergence(function);
                bool UniformEdge(uint predecessor)
                {
                    var block = function.Blocks[predecessor];
                    return !divergent.ContainsKey(predecessor) && !incomplete.Contains(predecessor) &&
                        (block.Condition == 0 || module.Values.IsUniform(block.Condition));
                }
                bool changed = false;
                foreach (var phi in phis)
                    changed |= module.Values.ProvePhi(phi.Result, phi.Incoming, UniformEdge);
                for (int i = counted.Count - 1; i >= 0; i--)
                {
                    if (!TryProveCounter(function, counted[i])) continue;
                    counted.RemoveAt(i);
                    changed = true;
                }
                if (!changed) return divergent;
            }
        }

        bool TryProveCounter(SpirvFragmentModule.Function function, SpirvCountedLoops.Loop loop)
        {
            if (loop.Region.Any(id => EscapeBeforeMerge(function.Blocks[id]) is not null)) return false;

            // The zero seed and unit step prove the next counter only if this iteration's exits stay uniform.
            var divergent = FindDivergence(function, loop.Region, loop.Counter);
            foreach (uint id in loop.Edges)
            {
                if (divergent.ContainsKey(id)) return false;
                uint condition = function.Blocks[id].Condition;
                if (condition != 0 && !module.Values.IsUniform(condition, loop.Counter)) return false;
            }

            module.Values.AcceptCounter(loop.Counter);
            return true;
        }

        Dictionary<uint, string> FindDivergence(SpirvFragmentModule.Function function,
            IEnumerable<uint>? blocks = null, uint assumedCounter = 0)
        {
            var divergent = new Dictionary<uint, string>();
            foreach (uint id in blocks ?? function.Reachable)
            {
                var block = function.Blocks[id];
                if (block.Condition == 0 || module.Values.IsUniform(block.Condition, assumedCounter)) continue;

                uint merge = block.Merge?.Target ?? block.LoopConditionMerge;
                string construct = $"{block.Terminator} at block %{id}";
                var region = ReachableUntil(function, block.Successors, merge);
                string? escape = merge == 0
                    ? "no proved OpSelectionMerge or OpLoopMerge"
                    : region.Select(target => EscapeBeforeMerge(function.Blocks[target])).FirstOrDefault(reason => reason is not null);
                if (CrossesIteration(function, id, merge, region)) escape ??= "a path enters the next loop iteration";
                if (escape is not null && merge != 0)
                {
                    // Slang inlines local returns as branches to the merge of a constant, default-only switch.
                    var enclosing = function.LocalSelections.Where(scope => scope.Region.Contains(id))
                        .OrderBy(scope => scope.Region.Count).FirstOrDefault();
                    if (enclosing.Merge != 0)
                    {
                        merge = enclosing.Merge;
                        region = ReachableUntil(function, block.Successors, merge);
                        escape = null;
                    }
                }
                if (escape is not null) region = ReachableUntil(function, block.Successors, stop: 0);

                foreach (uint target in region)
                    divergent.TryAdd(target, escape is null
                        ? $"{construct} before declared merge %{merge}"
                        : $"{construct} cannot reconverge: {escape}");
            }
            return divergent;
        }

        static bool CrossesIteration(SpirvFragmentModule.Function function, uint start, uint merge, HashSet<uint> region) =>
            function.LoopRegions.Any(loop => region.Contains(loop.Key) && loop.Value.Contains(start) && loop.Value.Contains(merge));

        static string? EscapeBeforeMerge(SpirvFragmentModule.Block block)
        {
            if (block.ProgressFailure is { } failure) return failure;
            return block.Successors.Length == 0 ? $"{block.Terminator} at block %{block.Id} bypasses the merge" : null;
        }

        static HashSet<uint> ReachableUntil(SpirvFragmentModule.Function function, uint[] starts, uint stop)
        {
            var visited = new HashSet<uint>();
            var pending = new Queue<uint>(starts);
            while (pending.TryDequeue(out uint id))
            {
                if (id == stop || !visited.Add(id)) continue;
                foreach (uint next in function.Blocks[id].Successors)
                    pending.Enqueue(next);
            }
            return visited;
        }
    }

    readonly record struct Completion(bool CanReturn, string? Incomplete);
}
