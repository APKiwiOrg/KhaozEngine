using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal.Animation;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Render3D.Animation;

public sealed class SingleKeyPoseParityTests(ITestOutputHelper output)
{
    public enum PoseCase { Finite, NegativeZero, Denormals, NaNTranslation, NaNRotation, NaNScale, MixedNaNs }

    public static TheoryData<PoseCase> PoseCases =>
        [PoseCase.Finite, PoseCase.NegativeZero, PoseCase.Denormals, PoseCase.NaNTranslation,
            PoseCase.NaNRotation, PoseCase.NaNScale, PoseCase.MixedNaNs];

    [NativeTheory]
    [MemberData(nameof(PoseCases))]
    public void SingleKeySamplingAndPaletteMatchTheManagedPlayer(PoseCase kind)
    {
        var (skeleton, clip, managed) = ManagedPose(kind);
        var shortcut = new AnimationPlayer(skeleton, AnimationEngine.Native);
        shortcut.Play(clip);
        shortcut.Update(0.25f);

        var managedLocals = new JointPose[skeleton.NodeCount];
        var shortcutLocals = new JointPose[skeleton.NodeCount];
        managed.GetLocalPoses(managedLocals);
        shortcut.GetLocalPoses(shortcutLocals);
        AnimationBytes.AssertSame<JointPose>(managedLocals, shortcutLocals, $"{kind} shortcut locals");
        AnimationBytes.AssertSame<Matrix4x4>(managed.BonePalette(), shortcut.BonePalette(), $"{kind} shortcut palette");
        Assert.Equal(0, shortcut.NativeCrossings);
    }

    [NativeTheory]
    [MemberData(nameof(PoseCases))]
    public void NativeSingleKeySamplingAndPaletteMatchTheManagedPlayer(PoseCase kind)
    {
        var (skeleton, clip, managed) = ManagedPose(kind);
        var native = new NativePlayer(skeleton);
        var state = new PlayerState { To = clip, Blend = 1f };
        native.Advance(ref state, 0.25f, 1f);
        Assert.True(native.TryPose(state, palette: true));
        Matrix4x4[] palette = Assert.IsType<Matrix4x4[]>(native.PosedPalette);
        AssertNativePaletteBits(kind, managed.BonePalette(), palette);

        var managedLocals = new JointPose[skeleton.NodeCount];
        var nativeSample = new JointPose[skeleton.NodeCount];
        managed.GetLocalPoses(managedLocals);
        Assert.True(NativeSampler.TrySample(clip, skeleton, managed.Time, nativeSample));
        AnimationBytes.AssertSame<JointPose>(managedLocals, nativeSample, $"{kind} sample");
        AnimationBytes.AssertSame<JointPose>(managedLocals, native.PosedLocals, $"{kind} step locals");
    }

    void AssertNativePaletteBits(PoseCase kind, ReadOnlySpan<Matrix4x4> managed, ReadOnlySpan<Matrix4x4> native)
    {
        Assert.Equal(managed.Length, native.Length);
        ReadOnlySpan<int> expected = MemoryMarshal.Cast<Matrix4x4, int>(managed);
        ReadOnlySpan<int> actual = MemoryMarshal.Cast<Matrix4x4, int>(native);
        int differences = 0, unexpected = 0;
        for (int lane = 0; lane < expected.Length; lane++)
        {
            if (expected[lane] == actual[lane]) continue;
            // When two NaNs meet in a matrix product, operand order can select either payload.
            bool allowed = kind == PoseCase.MixedNaNs && float.IsNaN(BitConverter.Int32BitsToSingle(expected[lane]))
                && float.IsNaN(BitConverter.Int32BitsToSingle(actual[lane]));
            differences++;
            if (!allowed) unexpected++;
            output.WriteLine($"Native palette {kind}, joint {lane / 16}, M{lane % 16 / 4 + 1}{lane % 4 + 1}: "
                + $"C# {expected[lane]:X8}, native {actual[lane]:X8}, allowed {allowed}");
        }
        output.WriteLine($"Native palette {kind}: {differences} strict lane differences, {unexpected} unexpected");
        Assert.Equal(0, unexpected);
    }

    static (Skeleton Skeleton, AnimationClip Clip, AnimationPlayer Player) ManagedPose(PoseCase kind)
    {
        Skeleton skeleton = Rig();
        if (kind == PoseCase.MixedNaNs)
        {
            skeleton.RestLocal[1].Scale.Z = BitConverter.Int32BitsToSingle(0x7FC00789);
            skeleton.RestLocal[2].Rotation.X = BitConverter.Int32BitsToSingle(0x7FC00ABC);
        }
        AnimationClip clip = Clip(Input(kind));
        var managed = new AnimationPlayer(skeleton, AnimationEngine.Managed);
        managed.Play(clip);
        managed.Update(0.25f);
        return (skeleton, clip, managed);
    }

    [NativeTheory]
    [InlineData(false, 1.25f)]
    [InlineData(true, 1.25f)]
    [InlineData(false, 0f)]
    [InlineData(true, -0f)]
    public void SingleKeyClocksMatchWhenWrappingAndHolding(bool holds, float duration)
    {
        var (shortcut, native, state) = ClockPlayers(duration, holds);

        float firstNaN = BitConverter.Int32BitsToSingle(0x7FC00123);
        float secondNaN = BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00456));
        (float Step, float Speed)[] finiteUpdates =
        [
            (float.Epsilon, 1f), (-float.Epsilon, 1f), (MathF.BitDecrement(1.25f), 1f),
            (0.63f, 2.4f), (0.19f, -8f), (1.25f, 1f), (0.39f, -5.1f),
            (9f, 3f), (10f, -3f), (-0f, -1f),
        ];
        foreach ((float step, float speed) in finiteUpdates)
            AssertClockStep(shortcut, native, ref state, step, speed);
        Assert.Equal(0, shortcut.NativeCrossings);

        AssertClockStep(shortcut, native, ref state, firstNaN, 1f);
        AssertClockStep(shortcut, native, ref state, secondNaN, -1f);
        AssertClockStep(shortcut, native, ref state, 0.25f, 1f);
    }

    [NativeTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverflowingSingleKeyPlayheadsMatchNative(bool holds)
    {
        var (shortcut, native, state) = ClockPlayers(float.MaxValue, holds);
        float step = MathF.BitDecrement(float.MaxValue);
        AssertClockStep(shortcut, native, ref state, step, 1f);
        AssertClockStep(shortcut, native, ref state, step, 1f);
        Assert.Equal(0, shortcut.NativeCrossings);

        AssertClockStep(shortcut, native, ref state, 0.5f, -1f);
        if (holds) Assert.Equal(0, shortcut.NativeCrossings);
        else Assert.True(shortcut.NativeCrossings > 0);
        AssertNativePalette(shortcut, native, state);
    }

    [NativeTheory]
    [InlineData(false, float.NaN)]
    [InlineData(false, float.PositiveInfinity)]
    [InlineData(false, float.NegativeInfinity)]
    [InlineData(true, float.MaxValue)]
    public void NonfiniteScaledStepsKeepNativeTimeAndPalette(bool holds, float step)
    {
        var (shortcut, native, state) = ClockPlayers(1.25f, holds);
        AssertClockStep(shortcut, native, ref state, step, 2f);
        Assert.True(shortcut.NativeCrossings > 0);
        AssertNativePalette(shortcut, native, state);

        AssertClockStep(shortcut, native, ref state, 0.25f, -1f);
        AssertNativePalette(shortcut, native, state);
    }

    [NativeTheory]
    [InlineData(true, float.NaN)]
    [InlineData(false, float.PositiveInfinity)]
    [InlineData(false, float.NegativeInfinity)]
    public void NonfiniteDurationsKeepNativeTimeAndPalette(bool holds, float duration)
    {
        var (shortcut, native, state) = ClockPlayers(duration, holds);
        AssertClockStep(shortcut, native, ref state, 0.25f, 1f);
        Assert.True(shortcut.NativeCrossings > 0);
        AssertNativePalette(shortcut, native, state);
    }

    [NativeTheory]
    [InlineData(float.MaxValue)]
    [InlineData(-float.MaxValue)]
    public void InfinitePlayheadsKeepNativeTimeAndPaletteOnTheNextFiniteStep(float firstStep)
    {
        var (shortcut, native, state) = ClockPlayers(0.25f, holds: false);
        AssertClockStep(shortcut, native, ref state, firstStep, 1f);
        Assert.Equal(MathF.CopySign(float.PositiveInfinity, -firstStep), shortcut.Time);
        Assert.Equal(0, shortcut.NativeCrossings);

        AssertClockStep(shortcut, native, ref state, 0.25f, 1f);
        Assert.True(shortcut.NativeCrossings > 0);
        AssertNativePalette(shortcut, native, state);
    }

    static (AnimationPlayer Shortcut, NativePlayer Native, PlayerState State) ClockPlayers(float duration, bool holds)
    {
        Skeleton skeleton = Rig();
        AnimationClip clip = Clip(Input(PoseCase.Finite), duration);
        var shortcut = new AnimationPlayer(skeleton, AnimationEngine.Native);
        if (holds) shortcut.PlayOnce(clip);
        else shortcut.Play(clip);
        return (shortcut, new NativePlayer(skeleton), new PlayerState { To = clip, Holds = holds, Blend = 1f });
    }

    static void AssertClockStep(AnimationPlayer shortcut, NativePlayer native, ref PlayerState state,
        float step, float speed)
    {
        shortcut.Update(step, speed);
        native.Advance(ref state, step, speed);
        AnimationBytes.AssertSame<float>([state.ToTime], [shortcut.Time],
            $"holds {state.Holds}, duration {state.To!.Duration}, step {BitConverter.SingleToInt32Bits(step):X8}, speed {speed}");
    }

    static void AssertNativePalette(AnimationPlayer shortcut, NativePlayer native, in PlayerState state)
    {
        Assert.True(native.TryPose(state, palette: true));
        Matrix4x4[] palette = Assert.IsType<Matrix4x4[]>(native.PosedPalette);
        AnimationBytes.AssertSame<Matrix4x4>(palette, shortcut.BonePalette(), "palette after clock step");
    }

    static Skeleton Rig()
    {
        var rest = new JointPose
        {
            Translation = new(0.5f, -2f, 0.25f),
            Scale = new(0.5f, 3f, -2f),
            Rotation = new(0.125f, -0.25f, 0.375f, 0.75f),
        };
        return new Skeleton([-1, 0, 1, -1], [JointPose.Identity, rest, rest, rest],
            [100, 101, 102, 103], [0, 1, 2, 3]);
    }

    static AnimationClip Clip(JointPose pose, float duration = 1.25f) => new("one key", duration,
    [
        new JointTrack(100)
        {
            Translation = new([0f], [pose.Translation], InterpolationMode.Step),
            Rotation = new([0f], [pose.Rotation], InterpolationMode.Linear),
            Scale = new([0f], [pose.Scale], InterpolationMode.Linear),
        },
        new JointTrack(101) { Translation = new([0f], [new Vector3(1f, 3f, 5f)], InterpolationMode.Linear) },
        new JointTrack(101) { Rotation = new([0f], [pose.Rotation], InterpolationMode.Linear) },
    ]);

    static JointPose Input(PoseCase kind)
    {
        var pose = new JointPose
        {
            Translation = new(-0.125f, 4.25f, -2.5f),
            Scale = new(2.3f, -1.0625f, 0.125f),
            Rotation = new(0.15f, -0.08f, 0.3f, 0.5125f),
        };
        float firstNaN = BitConverter.Int32BitsToSingle(0x7FC00123);
        float secondNaN = BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00456));
        switch (kind)
        {
            case PoseCase.NegativeZero:
                pose.Translation = new(-0f, 0f, -0f);
                pose.Scale = new(-0f, -2f, 0.125f);
                pose.Rotation = new(0f, -0f, 0f, 0.5f);
                break;
            case PoseCase.Denormals:
                pose.Translation = new(float.Epsilon, -float.Epsilon, 0f);
                pose.Scale = new(2f * float.Epsilon, -3f * float.Epsilon, 1f);
                pose.Rotation = new(-0.25f, float.Epsilon, 0.75f, 1f);
                break;
            case PoseCase.NaNTranslation:
                pose.Translation = new(firstNaN, secondNaN, 1f);
                break;
            case PoseCase.NaNRotation:
                pose.Rotation = new(firstNaN, secondNaN, 0.125f, 0.5f);
                break;
            case PoseCase.NaNScale:
                pose.Scale = new(firstNaN, secondNaN, 1f);
                break;
            case PoseCase.MixedNaNs:
                pose.Translation = new(float.PositiveInfinity, firstNaN, -0f);
                pose.Rotation = new(secondNaN, firstNaN, 0.125f, 0.5f);
                pose.Scale = new(-0f, secondNaN, float.NegativeInfinity);
                break;
        }
        return pose;
    }
}
