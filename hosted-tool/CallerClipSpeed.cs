using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal.Animation;

const int Characters = 200, Pairs = 10, Frames = 100, WarmFrames = 80;


if (args.Length != 1)
    throw new ArgumentException("Pass the repository rig path.");

Skeleton skeleton = GltfLoader.LoadSkinned(args[0]).Skeleton!;
IReadOnlyList<AnimationClip> clips = GltfLoader.LoadAnimations(args[0]);
if (skeleton.BoneCount != 65 || new AnimationPlayer(skeleton).Engine != AnimationEngine.Native)
    throw new InvalidOperationException("The 65-joint rig and native default are required.");

AnimationClip source = clips.Where(clip => clip.Duration > 0f).MaxBy(clip => clip.Tracks.Count)!;
NativeClipUpload.VerifyLoadedTracks = false;
Console.WriteLine($"{RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, logical CPUs {Environment.ProcessorCount}, load {Load()}");
Compare("a", rewrite: true, blend: false);
Compare("b", rewrite: false, blend: false);
Compare("c", rewrite: true, blend: true);
Compare("multi", rewrite: false, blend: false, multi: true);
Compare("equal", rewrite: true, blend: false, right: AnimationEngine.Managed);

void Compare(string name, bool rewrite, bool blend, bool multi = false, AnimationEngine right = AnimationEngine.Native)
{
    var managed = new Crowd(skeleton, source, Characters, AnimationEngine.Managed, blend, multi);
    var native = new Crowd(skeleton, source, Characters, right, blend, multi);
    for (int frame = 0; frame < WarmFrames; frame++)
    {
        if (rewrite)
        {
            managed.Rewrite();
            native.Rewrite();
        }
        managed.Update();
        native.Update();
    }

    var managedTimes = new double[Pairs];
    var nativeTimes = new double[Pairs];
    int before = native.Crossings;
    string rightName = right == AnimationEngine.Native ? "native" : "csharp-again";
    Console.WriteLine($"case {name}, {Characters} characters, {source.Tracks.Count} tracks each, {Frames} frames per sample, {Pairs} pairs");
    for (int pair = 0; pair < Pairs; pair++)
    {
        if (pair % 2 == 0)
        {
            managedTimes[pair] = Time(pair, "csharp", managed, rewrite);
            nativeTimes[pair] = Time(pair, rightName, native, rewrite);
        }
        else
        {
            nativeTimes[pair] = Time(pair, rightName, native, rewrite);
            managedTimes[pair] = Time(pair, "csharp", managed, rewrite);
        }
    }
    Summary("csharp", managedTimes);
    Summary(rightName, nativeTimes);
    Summary($"case {name} {rightName}/csharp per pair", nativeTimes.Zip(managedTimes, (n, m) => n / m).ToArray());
    Console.WriteLine($"step calls per character {(double)(native.Crossings - before) / (Pairs * Frames * Characters):F3}");
    if (blend && (!native.IsBlending || !managed.IsBlending))
        throw new InvalidOperationException("Crossfade ended during the sample.");
}

double Time(int pair, string side, Crowd crowd, bool rewrite)
{
    string load = Load();
    long ticks = 0;
    for (int frame = 0; frame < Frames; frame++)
    {
        if (rewrite) crowd.Rewrite();
        long start = Stopwatch.GetTimestamp();
        crowd.Update();
        ticks += Stopwatch.GetTimestamp() - start;
    }
    double ms = ticks * 1000.0 / Stopwatch.Frequency / Frames;
    Console.WriteLine($"pair {pair} {side} {ms:F6} ms/frame load {load}");
    return ms;
}

static string Load()
{
    if (OperatingSystem.IsLinux()) return File.ReadAllText("/proc/loadavg").Split(' ')[0];
    if (!OperatingSystem.IsMacOS()) return "n/a";
    var loads = new double[3];
    return MacAllocator.GetLoadAverage(loads, 3) > 0 ? loads[0].ToString("F1") : "n/a";
}

static void Summary(string label, double[] values)
{
    Array.Sort(values);
    Console.WriteLine($"{label}: median {(values[(values.Length - 1) / 2] + values[values.Length / 2]) * 0.5:F6}, range {values[0]:F6} to {values[^1]:F6}");
}

sealed class Crowd
{
    readonly Skeleton _skeleton;
    readonly AnimationClip _source;
    readonly AnimationPlayer[] _players;
    readonly AnimationClip[] _built;
    readonly JointPose[] _sample;
    readonly Matrix4x4[][] _palettes;
    int _frame;

    public Crowd(Skeleton skeleton, AnimationClip source, int characters, AnimationEngine engine, bool blend, bool multi)
    {
        _skeleton = skeleton;
        _source = source;
        _sample = new JointPose[skeleton.NodeCount];
        _players = new AnimationPlayer[characters];
        _built = new AnimationClip[characters];
        _palettes = new Matrix4x4[characters][];
        for (int i = 0; i < characters; i++)
        {
            AnimationClip clip = new("scrubbed", source.Duration, source.Tracks.Select(track => new JointTrack(track.TargetNode)
            {
                Translation = VectorKeys(track.Translation, Vector3.Zero, source.Duration, multi),
                Rotation = RotationKeys(track.Rotation, source.Duration, multi),
                Scale = VectorKeys(track.Scale, Vector3.One, source.Duration, multi),
            }).ToArray());
            var player = new AnimationPlayer(skeleton, engine);
            if (blend) player.Play(source, crossfade: 0f);
            player.Play(clip, crossfade: blend ? 60f : 0f);
            _players[i] = player;
            _built[i] = clip;
            _palettes[i] = new Matrix4x4[skeleton.BoneCount];
        }
        if (!multi) Rewrite();
    }

    static Vector3Track? VectorKeys(Vector3Track? source, Vector3 initial, float duration, bool multi)
    {
        if (source is null) return null;
        return multi
            ? new([0f, duration], [source.Values[0], source.Values[source.Values.Length / 2]], source.Mode)
            : new([0f], [initial], source.Mode);
    }

    static QuaternionTrack? RotationKeys(QuaternionTrack? source, float duration, bool multi)
    {
        if (source is null) return null;
        return multi
            ? new([0f, duration], [source.Values[0], source.Values[source.Values.Length / 2]], source.Mode)
            : new([0f], [Quaternion.Identity], source.Mode);
    }


    public bool IsBlending => _players[0].IsBlending;
    public int Crossings => _players.Sum(player => player.NativeCrossings);

    public void Rewrite()
    {
        float time = (++_frame & 1) == 0 ? 0f : _source.Duration * 0.25f;
        AnimationSampler.SampleIntoWith(_source, _skeleton, time, _sample, AnimationEngine.Managed);
        foreach (AnimationClip clip in _built)
            foreach (JointTrack track in clip.Tracks)
            {
                ref JointPose pose = ref _sample[_skeleton.NodeForLogicalIndex(track.TargetNode)];
                if (track.Translation is { } translation) translation.Values[0] = pose.Translation;
                if (track.Rotation is { } rotation) rotation.Values[0] = pose.Rotation;
                if (track.Scale is { } scale) scale.Values[0] = pose.Scale;
            }
    }

    public void Update()
    {
        for (int i = 0; i < _players.Length; i++)
        {
            _players[i].Update(1f / 60f);
            _players[i].GetBonePalette(_palettes[i]);
        }
    }


}

static class MacAllocator
{
    [DllImport("libSystem.dylib", EntryPoint = "getloadavg")]
    public static extern int GetLoadAverage([Out] double[] loads, int count);
}
