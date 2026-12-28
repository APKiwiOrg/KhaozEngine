using System.Collections.Generic;
using System.IO;
using System.Numerics;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal.Animation;

namespace KhaozEngine.Tests.Render3D.Animation
{
    /// <summary>A fixed list of commands over a player and a layer stack, with what each step left observable.
    /// Every input is a literal, so the bytes do not depend on a platform's math library.</summary>
    internal sealed class AnimationTrace
    {
        readonly List<(string Step, byte[] Bytes)> _steps = new();
        readonly AnimationPlayer _player;
        readonly LayeredAnimator _stack;
        readonly Skeleton _skeleton;
        readonly JointPose[] _locals;
        readonly Matrix4x4[] _playerPalette, _stackPalette;

        AnimationTrace(AnimationEngine engine)
        {
            _skeleton = new Skeleton([-1, 0, 1, 1, 0],
                [Pose(0f, 1f, 0f), Pose(0f, .5f, 0f), Pose(-.4f, .25f, 0f), Pose(.4f, .25f, 0f), Pose(.1f, -.5f, 0f)],
                [10, 11, 12, 13, 14], [0, 1, 2, 3, 4]);
            _player = new AnimationPlayer(_skeleton, engine);
            _stack = new LayeredAnimator(_skeleton, engine);
            _locals = new JointPose[_skeleton.NodeCount];
            _playerPalette = new Matrix4x4[_skeleton.BoneCount];
            _stackPalette = new Matrix4x4[_skeleton.BoneCount];
        }

        public static IReadOnlyList<(string Step, byte[] Bytes)> Run(AnimationEngine engine)
        {
            var trace = new AnimationTrace(engine);
            trace.Script();
            return trace._steps;
        }

        static JointPose Pose(float x, float y, float z) =>
            new() { Translation = new Vector3(x, y, z), Rotation = Quaternion.Identity, Scale = Vector3.One };

        // Turns a node from one unit quaternion to another and back, with a translation beside it.
        static JointTrack Track(int node, Quaternion away, float lift) => new(node)
        {
            Rotation = new QuaternionTrack([0f, .5f, 1f], [Quaternion.Identity, away, Quaternion.Identity],
                InterpolationMode.Linear),
            Translation = new Vector3Track([0f, 1f], [new Vector3(0f, .5f, 0f), new Vector3(lift, .5f, .1f)],
                InterpolationMode.Linear),
        };

        static AnimationClip Clip(string name, float duration, params JointTrack[] tracks) =>
            new(name, duration, tracks);

        void Script()
        {
            var x = new Quaternion(.6f, 0f, 0f, .8f);
            var y = new Quaternion(0f, .28f, 0f, .96f);
            var z = new Quaternion(0f, 0f, -.8f, .6f);
            AnimationClip walk = Clip("walk", 1f, Track(14, x, .2f), Track(11, y, -.3f));
            AnimationClip run = Clip("run", .7f, Track(14, y, -.2f), Track(10, x, .4f));
            AnimationClip die = Clip("die", .9f, Track(11, z, .7f), Track(12, x, .1f));
            AnimationClip swing = Clip("swing", .6f, Track(12, z, .3f), Track(13, y, .2f));
            AnimationClip lean = Clip("lean", .8f, Track(11, z, .05f), Track(13, x, .15f));
            BoneMask arms = BoneMask.Subtree(_skeleton, 1, .8f);

            _player.Update(.1f);
            Player("before play");
            _player.Play(walk);
            Player("first pose");
            for (int i = 0; i < 3; i++) { _player.Update(.13f); Player("walk " + i); }
            Player("read again");
            _player.Play(run, .3f);
            Player("crossfade start");
            _player.Update(.05f, 1.7f);
            Player("crossfade");
            _player.Play(run, 0f);
            _player.Update(.5f);
            Player("blend done");
            _player.PlayOnce(die, .2f);
            _player.Update(.1f, -1f);
            Player("reverse one-shot in its fade");
            _player.Update(3f);
            Player("one-shot held");
            _player.Play(die);
            _player.Update(.4f);
            Player("loop restored");

            AnimationLayer masked = _stack.AddLayer(swing, LayerMode.Override, arms, .5f, 1.3f);
            AnimationLayer additive = _stack.AddLayer(lean, LayerMode.Additive, weight: .75f);
            _stack.AddLayer(masked);
            Frame("two layers and a repeat", .11f);
            masked.Weight = .25f;
            Stack("weight after the update");
            Stack("read again");
            additive.SetClip(lean);
            Stack("same clip again");
            additive.Time = .4f;
            Stack("time set");
            _stack.RemoveLayerAt(2);

            ActionHandle swingOnce = _stack.PlayAction(swing, arms, .1f, .15f);
            ActionHandle held = _stack.PlayAction(die, null, .2f, .25f, 1f, LayerMode.Additive, hold: true);
            Stack("actions before an update");
            for (int i = 0; i < 4; i++) Frame("actions " + i, .07f);
            Cancel("cancel held", held);
            Cancel("cancel held twice", held);
            Frame("held fading", .1f);
            Frame("across every phase", 10f);
            Cancel("stale cancel", swingOnce);
            ActionHandle reused = _stack.PlayAction(run, arms, 0f, 0f, 0f);
            Frame("instant action on a reused slot", .1f);
            _stack.RemoveLayer(_stack.Layers[2]);
            Frame("removed pooled layer", .1f);
            _stack.CancelAllActions(immediate: true);
            Cancel("cancelled at once", reused);
            _stack.PlayAction(swing, null, .05f, .05f, 2f);
            Frame("fading in", .02f);
            _stack.CancelAllActions();
            Frame("fading out", .02f);
            _stack.ClearBase();
            Stack("rest base");
        }

        void Frame(string step, float dt)
        {
            _player.Update(dt);
            _player.GetLocalPoses(_locals);
            _stack.SetBaseLocals(_locals);
            _stack.Update(dt);
            Stack(step);
        }

        void Cancel(string step, ActionHandle handle)
        {
            bool cancelled = _stack.Cancel(handle);
            _steps.Add((step, [(byte)(cancelled ? 1 : 0), (byte)(_stack.HasActiveActions ? 1 : 0)]));
        }

        void Player(string step)
        {
            var bytes = new MemoryStream();
            _player.GetBonePalette(_playerPalette);
            _player.GetLocalPoses(_locals);
            AnimationBytes.Append<Matrix4x4>(bytes, _playerPalette);
            AnimationBytes.Append<JointPose>(bytes, _locals);
            AnimationBytes.Append<float>(bytes, [_player.Time, _player.IsBlending ? 1f : 0f]);
            _steps.Add(("player: " + step, bytes.ToArray()));
        }

        void Stack(string step)
        {
            var bytes = new MemoryStream();
            _stack.GetBonePalette(_stackPalette);
            AnimationBytes.Append<Matrix4x4>(bytes, _stackPalette);
            AnimationBytes.Append<float>(bytes, [_stack.HasActiveActions ? 1f : 0f]);
            foreach (AnimationLayer layer in _stack.Layers)
                AnimationBytes.Append<float>(bytes, [layer.Time, layer.Weight]);
            _steps.Add(("stack: " + step, bytes.ToArray()));
        }
    }
}
