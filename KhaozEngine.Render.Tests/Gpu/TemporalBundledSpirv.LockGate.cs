using System.Collections.Generic;
using System.Linq;
using Silk.NET.SPIRV;

namespace KhaozEngine.Tests.Gpu;

internal static partial class TemporalBundledSpirv
{
    sealed record LockArm(uint Condition, HashSet<uint> Blocks);

    sealed class SpirvLockGate
    {
        readonly SpirvFragmentModule.Function _function;
        readonly HashSet<uint> _shifts;
        readonly Dictionary<uint, Instruction> _bitcasts;
        readonly Dictionary<uint, Instruction> _floats;
        readonly Dictionary<uint, Instruction> _predicates;
        readonly Dictionary<uint, Instruction> _ands;
        readonly HashSet<uint> _zero;
        readonly HashSet<uint> _masks;
        readonly HashSet<uint> _true;

        internal SpirvLockGate(SpirvFragmentModule.Function function, Instruction[] code, HashSet<uint> shifts,
            Dictionary<uint, Instruction> bitcasts)
        {
            _function = function;
            _shifts = shifts;
            _bitcasts = bitcasts;
            var types = code.Where(i => i.Op == Op.TypeFloat && i.Words[2] == 32).Select(i => i.Words[1]).ToHashSet();
            _floats = code.Where(i => i.Block != 0 && i.Words.Length > 2 && types.Contains(i.Words[1]))
                .ToDictionary(i => i.Words[2]);
            _predicates = code.Where(i => i.Op is Op.LogicalOr or Op.Phi or Op.IEqual or Op.INotEqual)
                .ToDictionary(i => i.Words[2]);
            _ands = Definitions(code, Op.BitwiseAnd);
            _zero = Constants(code, 0);
            _masks = Constants(code, 0x7f800000);
            _true = code.Where(i => i.Op == Op.ConstantTrue).Select(i => i.Words[2]).ToHashSet();
        }

        static HashSet<uint> Constants(Instruction[] code, uint value)
            => code.Where(i => i.Op == Op.Constant && i.Words[3] == value).Select(i => i.Words[2]).ToHashSet();

        internal bool Grades(LockArm arm, Instruction[] barriers)
        {
            var roots = new Dictionary<uint, uint>();
            foreach (var barrier in barriers)
            {
                uint raw = Input(barrier);
                if (!_bitcasts.TryGetValue(raw, out var bits)) return false;
                uint value = bits.Words[3];
                if (!_floats.TryGetValue(value, out var producer) || !arm.Blocks.Contains(producer.Block))
                    roots.Add(barrier.Words[2], value);
            }
            if (roots.Count != 4 || roots.Values.Distinct().Count() != 4) return false;
            uint result = _bitcasts[Input(barriers[^1])].Words[3];
            if (!_floats.TryGetValue(result, out var product) || product.Op != Op.FMul) return false;
            uint[] lockRoots = product.Words.Skip(3).Where(_bitcasts.ContainsKey)
                .Select(operand => _bitcasts[operand].Words[3]).Where(roots.ContainsKey).Select(id => roots[id]).ToArray();
            if (lockRoots.Length != 1) return false;

            var nonzero = new List<uint>();
            var finite = new List<uint>();
            return ReadPredicate(arm.Condition, nonzero, finite) && nonzero.SequenceEqual(lockRoots)
                && finite.Count == 3 && finite.ToHashSet().SetEquals(roots.Values.Except(lockRoots));
        }

        uint Input(Instruction barrier) => barrier.Words[_shifts.Contains(barrier.Words[3]) ? 4 : 3];

        bool ReadPredicate(uint condition, List<uint> nonzero, List<uint> finite)
        {
            if (!_predicates.TryGetValue(condition, out var test)) return false;
            var words = test.Words;
            switch (test.Op)
            {
                case Op.LogicalOr:
                    return ReadPredicate(words[3], nonzero, finite) && ReadPredicate(words[4], nonzero, finite);
                case Op.Phi when ShortCircuitOr(test) is { } alternatives:
                    return ReadPredicate(alternatives.Left, nonzero, finite) && ReadPredicate(alternatives.Right, nonzero, finite);
                case Op.INotEqual when ComparedInput(test, _zero) is { } lockBits
                    && _bitcasts.TryGetValue(lockBits, out var lockValue):
                    nonzero.Add(lockValue.Words[3]);
                    return true;
                case Op.IEqual when ComparedInput(test, _masks) is { } mask
                    && _ands.TryGetValue(mask, out var masked) && ComparedInput(masked, _masks) is { } input
                    && _bitcasts.TryGetValue(input, out var operand):
                    finite.Add(operand.Words[3]);
                    return true;
                default:
                    return false;
            }
        }

        (uint Left, uint Right)? ShortCircuitOr(Instruction phi)
        {
            uint[] words = phi.Words;
            if (words.Length != 7 || _true.Contains(words[3]) == _true.Contains(words[5])) return null;
            int trueValue = _true.Contains(words[3]) ? 3 : 5;
            int other = 8 - trueValue;
            var branches = _function.Blocks.Values.Where(b => b.Merge is { Kind: Op.SelectionMerge }
                && b.Merge.Value.Target == phi.Block && b.Successors.Length == 2).ToArray();
            if (branches.Length != 1) return null;
            var branch = branches[0];
            var whenTrue = Reach(_function, branch.Successors[0], phi.Block);
            var whenFalse = Reach(_function, branch.Successors[1], phi.Block);
            uint trueIncoming = words[trueValue + 1], otherIncoming = words[other + 1];
            return whenTrue.Contains(trueIncoming) && !whenFalse.Contains(trueIncoming)
                && whenFalse.Contains(otherIncoming) && !whenTrue.Contains(otherIncoming)
                ? (branch.Condition, words[other]) : null;
        }

        static uint? ComparedInput(Instruction test, HashSet<uint> constants)
            => constants.Contains(test.Words[3]) ? test.Words[4]
                : constants.Contains(test.Words[4]) ? test.Words[3] : null;
    }
}
