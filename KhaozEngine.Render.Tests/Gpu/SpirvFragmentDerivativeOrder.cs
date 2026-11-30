using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Xunit;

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

            foreach (uint blockId in function.Reachable)
            {
                var header = function.Blocks[blockId];
                if (header.Merge is not { Kind: SpirvOp.OpLoopMerge, Target: var merge }) continue;
                if (ReachableUntil(function, header.Successors, merge).Contains(blockId))
                    header.UnprovedLoop = $"OpLoopMerge at block %{blockId} has no proved exit";
                AssignLoopCondition(function, header, merge);
            }

            bool canReturn = function.Reachable.Any(blockId => function.Blocks[blockId].Returns);
            string? incomplete = function.Reachable.Select(blockId => function.Blocks[blockId].ProgressFailure)
                .FirstOrDefault(failure => failure is not null);
            if (!canReturn) incomplete ??= $"function %{id} has no reachable OpReturn or OpReturnValue";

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
                if (operation.Kind != SpirvOp.OpFunctionCall || Prepare(operation.Callee).CanReturn) continue;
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
                SpirvOp.OpKill or SpirvOp.OpTerminateInvocation or SpirvOp.OpDemoteToHelperInvocation
                    => operation.Kind.ToString(),
                SpirvOp.OpFunctionCall when Prepare(operation.Callee).Incomplete is { } reason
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

        void Check(uint id, string? missingLanes)
        {
            if (!_checked.Add((id, missingLanes is not null))) return;
            var function = module.Functions[id];
            var divergent = function.Divergence ??= FindDivergence(function);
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
                    if (operation.Kind.UsesDerivatives())
                        Assert.True(reason is null,
                            $"{label}: fragment function %{id}, block %{block.Id} uses {operation.Kind} under divergent control flow ({reason}).");
                    if (operation.Kind == SpirvOp.OpFunctionCall)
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

        Dictionary<uint, string> FindDivergence(SpirvFragmentModule.Function function)
        {
            var divergent = new Dictionary<uint, string>();
            foreach (uint id in function.Reachable)
            {
                var block = function.Blocks[id];
                if (block.Successors.Length < 2 || module.IsUniform(block.Condition)) continue;

                uint merge = block.Merge?.Target ?? block.LoopConditionMerge;
                string construct = $"{block.Terminator} at block %{id}";
                var region = ReachableUntil(function, block.Successors, merge);
                string? escape = merge == 0
                    ? "no proved OpSelectionMerge or OpLoopMerge"
                    : region.Select(target => EscapeBeforeMerge(function.Blocks[target])).FirstOrDefault(reason => reason is not null);
                if (escape is not null) region = ReachableUntil(function, block.Successors, stop: 0);

                foreach (uint target in region)
                    divergent.TryAdd(target, escape is null
                        ? $"{construct} before declared merge %{merge}"
                        : $"{construct} cannot reconverge: {escape}");
            }
            return divergent;
        }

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
