using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;
using Op = KhaozEngine.Tests.Gpu.SpirvOpcode;

namespace KhaozEngine.Tests.Gpu;

internal static partial class TemporalBundledSpirv
{
    sealed record LockArm(uint Head, uint Merge, uint Condition, HashSet<uint> Blocks);

    sealed class SpirvLockGate
    {
        readonly SpirvFragmentModule.Function _function;
        readonly HashSet<uint> _shifts;
        readonly Dictionary<uint, Instruction> _bitcasts;
        readonly Dictionary<uint, Instruction> _floats;
        readonly Dictionary<uint, Instruction> _predicates;
        readonly Dictionary<uint, Instruction> _ands;
        readonly Dictionary<uint, Instruction> _products;
        readonly Dictionary<uint, Instruction> _surfaceValues;
        readonly HashSet<uint> _zero;
        readonly HashSet<uint> _ownFlag;
        readonly HashSet<uint> _masks;
        readonly HashSet<uint> _true;
        readonly HashSet<uint> _false;
        readonly HashSet<uint> _zeroFloat;
        readonly HashSet<uint> _oneFloat;
        readonly HashSet<uint> _reactiveGain;
        readonly HashSet<uint> _half;
        readonly HashSet<uint> _dilationReach;
        readonly HashSet<uint> _depthScale;
        readonly HashSet<uint> _preparedSurface;
        readonly HashSet<uint> _preparedEdge;
        readonly Dictionary<uint, SpirvFragmentModule.Block[]> _selections;

        internal SpirvLockGate(GpuShaderProgram program, SpirvFragmentModule.Function function, Instruction[] code, HashSet<uint> shifts,
            Dictionary<uint, Instruction> bitcasts)
        {
            _function = function;
            _shifts = shifts;
            _bitcasts = bitcasts;
            var types = code.Where(i => i.Op == Op.TypeFloat && i.Words[2] == 32).Select(i => i.Words[1]).ToHashSet();
            _floats = code.Where(i => i.Block != 0 && i.Words.Length > 2 && types.Contains(i.Words[1]))
                .ToDictionary(i => i.Words[2]);
            _predicates = code.Where(i => i.Op is Op.LogicalAnd or Op.LogicalOr or Op.Phi or Op.IEqual or Op.INotEqual)
                .ToDictionary(i => i.Words[2]);
            _ands = Definitions(code, Op.BitwiseAnd);
            _products = Definitions(code, Op.FMul);
            _surfaceValues = code.Where(i => i.Op is Op.Load or Op.ImageFetch or Op.CompositeExtract or Op.ConvertFToS
                or Op.FAdd or Op.LogicalNot or Op.FOrdGreaterThan).ToDictionary(i => i.Words[2]);
            _zero = Constants(code, 0);
            _ownFlag = Constants(code, 32);
            _masks = Constants(code, 0x7f800000);
            _true = code.Where(i => i.Op == Op.ConstantTrue).Select(i => i.Words[2]).ToHashSet();
            _false = code.Where(i => i.Op == Op.ConstantFalse).Select(i => i.Words[2]).ToHashSet();
            _zeroFloat = Floats(0f);
            _oneFloat = Floats(1f);
            _reactiveGain = Floats(TemporalResolveTuning.ReactiveGain);
            _half = Floats(0.5f);
            _dilationReach = Floats(TemporalResolveTuning.DilationReachInternalPixels);
            _depthScale = Floats(1f + TemporalResolveTuning.DisocclusionTolerance);
            var sets = Decorations(code, 34);
            var bindings = Decorations(code, 33);
            _preparedSurface = BoundImages("PreparedSurface");
            _preparedEdge = BoundImages("PreparedEdge");
            _selections = function.Blocks.Values.Where(block => block.Merge is { Kind: Op.SelectionMerge }
                && block.Successors.Length == 2).GroupBy(block => block.Merge!.Value.Target)
                .ToDictionary(group => group.Key, group => group.ToArray());

            HashSet<uint> Floats(float value) => code.Where(i => i.Op == Op.Constant && types.Contains(i.Words[1])
                && i.Words[3] == BitConverter.SingleToUInt32Bits(value)).Select(i => i.Words[2]).ToHashSet();

            HashSet<uint> BoundImages(string name)
            {
                var binding = program.Bindings.FirstOrDefault(entry => entry.Name == name);
                return binding.Name == null ? [] : bindings.Where(pair => pair.Value == binding.Binding
                    && sets.TryGetValue(pair.Key, out uint set) && set == binding.Set).Select(pair => pair.Key).ToHashSet();
            }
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
            if (lockRoots is not [var lockValue]
                || !UsesReleaseInputs(lockValue, roots.Values.Where(id => id != lockValue).ToArray())
                || !MergesRelease(arm, lockValue, barriers[^1].Words[2])) return false;

            var nonzero = new List<uint>();
            var finite = new List<uint>();
            return ReadPredicate(arm.Condition, nonzero, finite) && nonzero.SequenceEqual(lockRoots)
                && finite.Count == 3 && finite.ToHashSet().SetEquals(roots.Values.Except(lockRoots));
        }

        uint Input(Instruction barrier) => barrier.Words[_shifts.Contains(barrier.Words[3]) ? 4 : 3];

        bool UsesReleaseInputs(uint lockValue, uint[] inputs)
        {
            if (FloatChoice(lockValue) is not { } ridge || !_oneFloat.Contains(ridge.Yes)
                || FloatChoice(ridge.No) is not { } initial || !_zeroFloat.Contains(initial.No)
                || Conjuncts(initial.Condition) is not { } historyGate)
                return false;

            uint[] motion = inputs.Where(IsScreenMotion).ToArray();
            uint[] reactive = inputs.Where(IsReactive).ToArray();
            if (motion.Length != 1 || reactive.Length != 1 || motion[0] == reactive[0]) return false;
            uint edge = inputs.Single(id => id != motion[0] && id != reactive[0]);
            uint history = SurfaceValue(historyGate.Right, Op.LogicalNot) is not null ? historyGate.Left
                : SurfaceValue(historyGate.Left, Op.LogicalNot) is not null ? historyGate.Right : 0;
            if (history == 0 || FloatChoice(edge) is not { } gated || !_zeroFloat.Contains(gated.Yes)
                || Conjuncts(gated.Condition) is not { } gate) return false;
            uint own = gate.Left == history ? gate.Right : gate.Right == history ? gate.Left : 0;
            return _preparedSurface.Count > 0
                ? StoredOwnReprojected(own) && IsTextureComponent(gated.No, _preparedEdge, 0)
                : ComputedOwnReprojected(own, gated.No);
        }

        bool StoredOwnReprojected(uint condition)
            => _predicates.TryGetValue(condition, out var test) && test.Op == Op.INotEqual
                && ComparedInput(test, _zero) is { } masked && _ands.TryGetValue(masked, out var bits)
                && ComparedInput(bits, _ownFlag) is { } flag && SurfaceValue(flag, Op.ConvertFToS) is { } convert
                && SurfaceValue(convert.Words[3], Op.FAdd) is { } round && ComparedInput(round, _half) is { } packed
                && IsTextureComponent(packed, _preparedSurface, 2);

        bool IsTextureComponent(uint value, HashSet<uint> images, uint component)
            => SurfaceValue(value, Op.CompositeExtract) is { } extract && extract.Words[4] == component
                && SurfaceValue(extract.Words[3], Op.ImageFetch) is { } fetch
                && SurfaceValue(fetch.Words[3], Op.Load) is { } load && images.Contains(load.Words[3]);

        bool ComputedOwnReprojected(uint condition, uint edge)
        {
            if (FloatChoice(edge) is not { } edgeChoice || !_zeroFloat.Contains(edgeChoice.No)
                || ExtInst(edgeChoice.Yes, 66) is null) return false;
            uint[] terms = Leaves(condition).ToArray();
            return terms.Length == 3 && terms.Count(term => SurfaceValue(term, Op.LogicalNot) is { } untested
                    && SurfaceValue(untested.Words[3], Op.Load) is not null) == 1
                && terms.Count(term => SurfaceValue(term, Op.FOrdGreaterThan) is { } reach && reach.Words[3] == edge
                    && _dilationReach.Contains(reach.Words[4])) == 1
                && terms.Count(term => SurfaceValue(term, Op.FOrdGreaterThan) is { } farther
                    && SurfaceValue(farther.Words[3], Op.Load) is not null
                    && _products.TryGetValue(farther.Words[4], out var scaled)
                    && ComparedInput(scaled, _depthScale) is { } closest && SurfaceValue(closest, Op.Load) is not null) == 1;
        }

        IEnumerable<uint> Leaves(uint condition)
            => Conjuncts(condition) is { } pair ? Leaves(pair.Left).Concat(Leaves(pair.Right)) : [condition];

        Instruction? SurfaceValue(uint value, Op opcode)
            => _surfaceValues.TryGetValue(value, out var step) && step.Op == opcode ? step : null;

        bool IsScreenMotion(uint id) => FloatChoice(id) is { } screen && _zeroFloat.Contains(screen.No)
            && Conjuncts(screen.Condition) is not null && ExtInst(screen.Yes, 66) is not null;

        bool IsReactive(uint id) => ExtInst(id, 43) is { } clamp && _zeroFloat.Contains(clamp.Words[6])
            && _oneFloat.Contains(clamp.Words[7]) && _products.TryGetValue(clamp.Words[5], out var scale)
            && ComparedInput(scale, _reactiveGain) is not null;

        Instruction? ExtInst(uint id, uint opcode)
            => _floats.TryGetValue(id, out var instruction) && instruction.Op == Op.ExtInst
                && instruction.Words[4] == opcode ? instruction : null;

        bool MergesRelease(LockArm arm, uint lockValue, uint orderedBits)
            => _floats.Values.Any(phi => phi.Block == arm.Merge && PhiChoice(phi) is { } result
                && result.Head == arm.Head && result.No == lockValue && _bitcasts.TryGetValue(result.Yes, out var cast)
                && cast.Words[3] == orderedBits);

        Choice? FloatChoice(uint value)
        {
            if (!_floats.TryGetValue(value, out var definition)) return null;
            uint[] w = definition.Words;
            return definition.Op == Op.Select ? new(0, w[3], w[4], w[5]) : PhiChoice(definition);
        }

        (uint Left, uint Right)? Conjuncts(uint condition)
        {
            if (!_predicates.TryGetValue(condition, out var test)) return null;
            if (test.Op == Op.LogicalAnd) return (test.Words[3], test.Words[4]);
            return PhiChoice(test) is { } choice && _false.Contains(choice.No) ? (choice.Condition, choice.Yes) : null;
        }

        bool ReadPredicate(uint condition, List<uint> nonzero, List<uint> finite)
        {
            if (!_predicates.TryGetValue(condition, out var test)) return false;
            var words = test.Words;
            switch (test.Op)
            {
                case Op.LogicalOr:
                    return ReadPredicate(words[3], nonzero, finite) && ReadPredicate(words[4], nonzero, finite);
                case Op.Phi when PhiChoice(test) is { } alternatives && _true.Contains(alternatives.Yes):
                    return ReadPredicate(alternatives.Condition, nonzero, finite) && ReadPredicate(alternatives.No, nonzero, finite);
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

        readonly record struct Choice(uint Head, uint Condition, uint Yes, uint No);

        Choice? PhiChoice(Instruction phi)
        {
            uint[] words = phi.Words;
            if (phi.Op != Op.Phi || words.Length != 7
                || !_selections.TryGetValue(phi.Block, out var branches) || branches is not [var branch]) return null;
            var whenTrue = Reach(_function, branch.Successors[0], phi.Block);
            var whenFalse = Reach(_function, branch.Successors[1], phi.Block);
            if (Owns(whenTrue, whenFalse, words[4]) && Owns(whenFalse, whenTrue, words[6]))
                return new(branch.Id, branch.Condition, words[3], words[5]);
            return Owns(whenTrue, whenFalse, words[6]) && Owns(whenFalse, whenTrue, words[4])
                ? new(branch.Id, branch.Condition, words[5], words[3]) : null;

            bool Owns(HashSet<uint> arm, HashSet<uint> opposite, uint incoming)
                => arm.Contains(incoming) && !opposite.Contains(incoming)
                    || incoming == branch.Id && arm.Count == 0;
        }

        static uint? ComparedInput(Instruction test, HashSet<uint> constants)
            => constants.Contains(test.Words[3]) ? test.Words[4]
                : constants.Contains(test.Words[4]) ? test.Words[3] : null;
    }
}
