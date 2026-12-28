using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>A LayeredAnimator's native side. It projects the stack into the tables of one step, and after an advance
/// writes the times, fades and retirements back.</summary>
internal sealed unsafe class NativeStack
{
    const uint Locals = (uint)khaoz_animation_output.KHAOZ_ANIMATION_OUTPUT_LOCALS;
    const uint Palette = (uint)khaoz_animation_output.KHAOZ_ANIMATION_OUTPUT_PALETTE;

    readonly Skeleton _skeleton;
    readonly JointPose[] _locals;
    Matrix4x4[]? _palette;
    NativeAnimator? _animator;

    // The tables of the step being built: each layer once, the places it holds in composition order, the live actions.
    readonly List<AnimationLayer> _rows = new();
    khaoz_animation_layer[] _layers = [];
    bool[] _acting = [];
    long[] _clipStamps = [], _maskStamps = [], _referenceStamps = [];
    uint[] _order = [];
    khaoz_animation_action[] _actions = [];
    ActionSlot[] _actionSlots = [];
    int _orderCount, _actionCount;
    JointPose[] _poses = [];

    // What the kept pose was made from, and what the current tables would make one from.
    long[] _posed = [], _key = [];
    int _posedLength, _keyLength;
    bool _hasLocals, _hasPalette;

    uint _wanted = Locals | Palette;

    internal NativeStack(Skeleton skeleton)
    {
        _skeleton = skeleton;
        _locals = new JointPose[skeleton.NodeCount];
    }

    internal int Crossings => _animator?.Crossings ?? 0;
    internal ReadOnlySpan<JointPose> PosedLocals => _locals;
    internal Matrix4x4[]? PosedPalette => _hasPalette ? _palette : null;

    /// <summary>Advances the layers and actions, and returns how many actions retired.</summary>
    internal int Advance(List<AnimationLayer> layers, List<ActionSlot> slots, JointPose[]? baseLocals, long baseStamp, float dt)
    {
        NativeSkeletonUpload skeleton = NativeSkeletonUpload.Of(_skeleton);
        BuildLayers(layers);
        BuildActions(slots);
        uint outputs = _wanted;
        if (outputs != 0 && (AwaitsReference() || !TryResources())) outputs = 0;
        if (!skeleton.Composable) outputs &= ~Palette;

        Run(khaoz_animation_operation.KHAOZ_ANIMATION_ADVANCE, skeleton, baseLocals, outputs, dt);
        _wanted = 0;

        for (int i = 0; i < _rows.Count; i++) _rows[i].Time = _layers[i].time;
        int retired = 0;
        for (int i = 0; i < _actionCount; i++)
        {
            ActionSlot slot = _actionSlots[i];
            ref readonly khaoz_animation_action row = ref _actions[i];
            slot.Phase = (ActionPhase)row.phase;
            slot.Elapsed = row.elapsed;
            slot.CancelElapsed = row.cancel_elapsed;
            slot.Cancelling = (row.flags & (uint)khaoz_animation_action_flags.KHAOZ_ANIMATION_ACTION_CANCELLING) != 0;
            slot.Generation = unchecked((int)row.generation);
            slot.Layer.Weight = row.weight;
            if (slot.Phase == ActionPhase.Idle) retired++;
        }

        if (outputs != 0) Keep(skeleton, baseStamp, outputs);
        return retired;
    }

    /// <summary>Makes the kept pose that of the stack as it stands, crossing only when something changed. False when
    /// only the C# loops can pose these inputs.</summary>
    internal bool TryPose(List<AnimationLayer> layers, JointPose[]? baseLocals, long baseStamp, bool palette)
    {
        _wanted |= palette ? Locals | Palette : Locals;
        NativeSkeletonUpload skeleton = NativeSkeletonUpload.Of(_skeleton);
        BuildLayers(layers);
        if (!TryResources()) return false;

        bool composed = palette && skeleton.Composable;
        BuildKey(skeleton, baseStamp);
        if (_hasLocals && (!composed || _hasPalette) && _key.AsSpan(0, _keyLength).SequenceEqual(_posed.AsSpan(0, _posedLength)))
            return true;

        uint outputs = composed ? Locals | Palette : Locals;
        Run(khaoz_animation_operation.KHAOZ_ANIMATION_EVALUATE, skeleton, baseLocals, outputs, 0f);
        Keep(skeleton, baseStamp, outputs);
        return true;
    }

    void BuildLayers(List<AnimationLayer> layers)
    {
        _rows.Clear();
        Grow(ref _order, layers.Count);
        Grow(ref _layers, layers.Count);
        Grow(ref _acting, layers.Count);
        Grow(ref _clipStamps, layers.Count);
        Grow(ref _maskStamps, layers.Count);
        Grow(ref _referenceStamps, layers.Count);
        for (int place = 0; place < layers.Count; place++)
        {
            AnimationLayer layer = layers[place];
            int row = _rows.IndexOf(layer);
            if (row < 0)
            {
                row = _rows.Count;
                _rows.Add(layer);
                _acting[row] = false;
                _layers[row] = new khaoz_animation_layer
                {
                    duration = layer.Clip.Duration,
                    time = layer.Time,
                    speed = layer.Speed,
                    weight = layer.Weight,
                    mode = layer.Mode == LayerMode.Override
                        ? (uint)khaoz_animation_layer_mode.KHAOZ_ANIMATION_LAYER_OVERRIDE
                        : (uint)khaoz_animation_layer_mode.KHAOZ_ANIMATION_LAYER_ADDITIVE,
                    first_reference = KhaozNative.KHAOZ_ANIMATION_NONE,
                };
            }
            _order[place] = (uint)row;
        }
        _orderCount = layers.Count;
        _actionCount = 0;
    }

    void BuildActions(List<ActionSlot> slots)
    {
        Grow(ref _actions, slots.Count);
        Grow(ref _actionSlots, slots.Count);
        foreach (ActionSlot slot in slots)
        {
            if (slot.Phase == ActionPhase.Idle) continue;
            int row = _rows.IndexOf(slot.Layer);
            if (row >= 0) _acting[row] = true;
            uint flags = slot.Hold ? (uint)khaoz_animation_action_flags.KHAOZ_ANIMATION_ACTION_HOLD : 0;
            if (slot.Cancelling) flags |= (uint)khaoz_animation_action_flags.KHAOZ_ANIMATION_ACTION_CANCELLING;
            _actionSlots[_actionCount] = slot;
            _actions[_actionCount++] = new khaoz_animation_action
            {
                layer = row < 0 ? KhaozNative.KHAOZ_ANIMATION_NONE : (uint)row,
                phase = (uint)slot.Phase,
                flags = flags,
                generation = unchecked((uint)slot.Generation),
                elapsed = slot.Elapsed,
                play_duration = slot.PlayDuration,
                fade_in = slot.FadeIn,
                fade_out = slot.FadeOut,
                fade_out_start = slot.FadeOutStart,
                cancel_from_weight = slot.CancelFromWeight,
                cancel_elapsed = slot.CancelElapsed,
                cancel_duration = slot.CancelDuration,
                weight = slot.Layer.Weight,
            };
        }
    }

    // The first read takes an additive reference. Until then the caller may still edit the clip, so no update poses ahead.
    bool AwaitsReference()
    {
        for (int i = 0; i < _rows.Count; i++)
            if ((_acting[i] || Contributes(i)) && _rows[i].Mode != LayerMode.Override && !_rows[i].HasReference(_skeleton))
                return true;
        return false;
    }

    // The clips, masks and references of every layer that poses now or may after its action moves.
    bool TryResources()
    {
        int nodes = _skeleton.NodeCount;
        for (int i = 0; i < _rows.Count; i++)
        {
            if (!(_acting[i] || Contributes(i))) continue;
            AnimationLayer layer = _rows[i];
            NativeClipUpload? clip = NativeClipUpload.Of(layer.Clip, _skeleton);
            if (clip is null || (layer.Mask is { } shorter && shorter.NodeCount < nodes)) return false;
            _layers[i].clip = clip.Token;
            _clipStamps[i] = clip.Stamp;
            NativeMaskUpload? mask = layer.Mask is { } gate ? NativeMaskUpload.Of(gate) : null;
            _layers[i].mask = mask?.Token ?? 0;
            _maskStamps[i] = mask?.Stamp ?? 0;
            _referenceStamps[i] = 0;
            if (layer.Mode != LayerMode.Override)
            {
                layer.ReferencePose(_skeleton, AnimationEngine.Native);
                _referenceStamps[i] = layer.ReferenceStamp;
            }
        }
        return true;
    }

    bool Contributes(int row) => !(_layers[row].weight <= 0f);

    void BuildKey(NativeSkeletonUpload skeleton, long baseStamp)
    {
        Grow(ref _key, 2 + _orderCount * 5);
        _key[0] = skeleton.Stamp;
        _key[1] = baseStamp;
        int length = 2;
        for (int place = 0; place < _orderCount; place++)
        {
            int row = (int)_order[place];
            if (!Contributes(row)) continue;
            _key[length++] = _clipStamps[row];
            _key[length++] = _maskStamps[row];
            _key[length++] = _referenceStamps[row];
            _key[length++] = _layers[row].mode;
            _key[length++] = ((long)BitConverter.SingleToInt32Bits(_layers[row].time) << 32)
                | (uint)BitConverter.SingleToInt32Bits(_layers[row].weight);
        }
        _keyLength = length;
    }

    void Keep(NativeSkeletonUpload skeleton, long baseStamp, uint outputs)
    {
        BuildKey(skeleton, baseStamp);
        (_posed, _key) = (_key, _posed);
        _posedLength = _keyLength;
        _hasLocals = true;
        _hasPalette = (outputs & Palette) != 0;
    }

    void Run(khaoz_animation_operation operation, NativeSkeletonUpload skeleton, JointPose[]? baseLocals, uint outputs, float dt)
    {
        _animator ??= new NativeAnimator(skeleton);
        if ((outputs & Palette) != 0) _palette ??= new Matrix4x4[_skeleton.BoneCount];

        int nodes = _skeleton.NodeCount;
        int poses = 0;
        uint firstBase = KhaozNative.KHAOZ_ANIMATION_NONE;
        if (outputs != 0)
        {
            int additive = 0;
            for (int i = 0; i < _rows.Count; i++) if (_referenceStamps[i] != 0 && (_acting[i] || Contributes(i))) additive++;
            Grow(ref _poses, (additive + 1) * nodes);
            if (baseLocals is not null)
            {
                firstBase = 0;
                baseLocals.CopyTo(_poses, 0);
                poses = nodes;
            }
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_referenceStamps[i] == 0 || !(_acting[i] || Contributes(i))) continue;
                _layers[i].first_reference = (uint)poses;
                _rows[i].ReferencePose(_skeleton, AnimationEngine.Native).CopyTo(_poses, poses);
                poses += nodes;
            }
        }

        var step = new khaoz_animation_step
        {
            operation = (uint)operation,
            outputs = outputs,
            source = (uint)khaoz_animation_source.KHAOZ_ANIMATION_SOURCE_STACK,
            dt = dt,
            speed_multiplier = 1f,
            layer_count = (uint)_rows.Count,
            order_count = (uint)_orderCount,
            action_count = (uint)_actionCount,
            first_base = firstBase,
        };

        _hasLocals = _hasPalette = false;
        fixed (khaoz_animation_layer* layers = _layers)
        fixed (uint* order = _order)
        fixed (khaoz_animation_action* actions = _actions)
        fixed (JointPose* input = _poses)
        fixed (JointPose* locals = _locals)
        fixed (Matrix4x4* palette = _palette)
        {
            var batch = new khaoz_animation_batch
            {
                layers = layers,
                layer_count = (uint)_rows.Count,
                order = order,
                order_count = (uint)_orderCount,
                actions = actions,
                action_count = (uint)_actionCount,
                poses = (khaoz_animation_pose*)input,
                pose_count = (uint)poses,
                locals = (khaoz_animation_pose*)locals,
                palette = (float*)palette,
                local_capacity = (uint)_locals.Length,
                joint_capacity = (uint)(_palette?.Length ?? 0),
            };
            _animator.Run(&step, &batch);
        }
    }

    static void Grow<T>(ref T[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, array.Length * 2));
    }
}
