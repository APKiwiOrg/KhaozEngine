using System;
using System.Numerics;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Physics.Jolt;

internal sealed partial class WearableClothSession(JoltPhysicsWorld world) : IDisposable
{
    internal const int TickHz = 120;
    internal const uint SolverIterations = 16;
    private const int MaxTicksPerFrame = 8;
    private const int MaxSupports = 64;

    private readonly JoltPhysicsWorld _world = world;
    private readonly WearableClothSession[] _single = new WearableClothSession[1];
    private readonly WearableClothFrame[] _singleFrame = new WearableClothFrame[1];
    private readonly WearableClothSupport[] _lastSupports = new WearableClothSupport[MaxSupports];
    private WearableClothBind _bind;
    private ClothVisibleSurfaceOracle? _presentation;
    private ClothVisibleSurfaceOracle? _fixedProof;
    private Vector3[] _previousNodes = [];
    private Vector3[] _nodes = [];
    private Vector3[] _displayNodes = [];
    private Vector3[] _lastSkin = [];
    private int _lastSupportCount;
    private ulong _token, _epoch, _generation, _nativeGeneration;
    private int _tick;
    private int _refusedSince;
    private bool _recoveredEndpoint;
    private bool _validatedAfterRefusal;
    private double _time;
    private bool _disposed;

    internal IWearableClothEvidence? Evidence { private get; init; }
    internal WearableClothSurface Surface { get; private set; }
    internal WearableClothStatus RawContact { get; private set; }
    internal WearableClothStatus FirstFixedRefusal { get; private set; }
    internal int RefusedSinceTick => _refusedSince;
    internal ReadOnlySpan<Vector3> CurrentMaterial => _nodes;
    internal ReadOnlySpan<khaoz_cloth_vertex> NativeContactEvidence => _nativeNodes.AsSpan(0, _nodes.Length);

    internal bool TryRebind(in WearableClothBind bind, in WearableClothPose pose, out WearableClothStatus status)
    {
        using var write = _world.EnterClothMutation();
        RequireLive();
        status = new(WearableClothRefusal.InvalidInput, bind.Source, pose.Epoch);
        if (pose.Epoch <= _epoch)
        {
            status = status with { Reason = WearableClothRefusal.StaleEpoch };
            return false;
        }
        if (!ClothVisibleSurfaceOracle.Valid(bind) || !_world.ValidateClothSupports(pose.Supports.Span))
            return false;

        var owned = bind with
        {
            Nodes = (WearableClothNode[])bind.Nodes.Clone(),
            Faces = (WearableClothTriangle[])bind.Faces.Clone(),
            Edges = (WearableClothEdge[])bind.Edges.Clone(),
            Bends = (WearableClothBend[])bind.Bends.Clone(),
            Detail = (WearableClothDetail[])bind.Detail.Clone(),
            VisibleFaces = (WearableClothTriangle[])bind.VisibleFaces.Clone(),
        };
        bool retain = _token != 0 && Compatible(owned) && pose.Skin.Span.SequenceEqual(_lastSkin);
        Vector3[] fitted = retain ? (Vector3[])_nodes.Clone() : Array.ConvertAll(owned.Nodes, static node => node.Fitted);
        bool clear = StageReplacement(owned, pose, fitted, allowFit: !retain, out var presentation, out var fixedProof,
            out status, out var raw, Evidence is not null);
        RawContact = raw;
        if (Evidence is { } recorder && raw.Reason != WearableClothRefusal.None)
            recorder.RecordBind(pose, raw, status, Array.ConvertAll(owned.Nodes, static node => node.Fitted), fitted,
                presentation.RawVisible, presentation.StagedVertices);
        if (!clear)
            return false;

        ulong candidate = _token;
        if (!retain && BindNative(owned, fitted, pose.Epoch, out candidate) != 0)
        {
            status = status with { Reason = WearableClothRefusal.NativeStep };
            return false;
        }
        if (ResetNative(candidate, pose, khaoz_cloth_reset_kind.KHAOZ_CLOTH_RETAIN, Vector3.Zero) != 0)
        {
            if (!retain)
                ReleaseNative(candidate);
            status = status with { Reason = WearableClothRefusal.NativeStep };
            return false;
        }

        if (!retain)
        {
            if (_token != 0)
                ReleaseNative(_token);
            _token = candidate;
            _nativeGeneration = 0;
            _nodes = fitted;
            _previousNodes = (Vector3[])fitted.Clone();
            _displayNodes = new Vector3[fitted.Length];
            _lastSkin = new Vector3[fitted.Length];
        }

        _bind = owned;
        _epoch = pose.Epoch;
        _presentation = presentation;
        _fixedProof = fixedProof;
        ClearRefusedInterval();
        RememberPose(pose);
        Publish(presentation.Surface, retain ? Surface.Previous : presentation.Surface.Previous);
        return true;
    }

    internal WearableClothStatus Advance(in WearableClothFrame frame)
    {
        using var write = _world.EnterClothMutation();
        _single[0] = this;
        _singleFrame[0] = frame;
        Span<WearableClothStatus> status = stackalloc WearableClothStatus[1];
        AdvanceBatch(_single, _singleFrame, status);
        _singleFrame[0] = default;
        return status[0];
    }

    internal static void AdvanceBatch(ReadOnlySpan<WearableClothSession> sessions, ReadOnlySpan<WearableClothFrame> frames,
        Span<WearableClothStatus> status)
    {
        if (sessions.IsEmpty || sessions.Length != frames.Length || sessions.Length != status.Length)
            throw new ArgumentException("Cloth batch spans must contain one row per session.", nameof(frames));

        JoltPhysicsWorld world = sessions[0]._world;
        using var write = world.EnterClothMutation();
        int ticks = frames[0].Ticks.Length;
        bool valid = true;
        for (int i = 0; i < sessions.Length; i++)
        {
            var session = sessions[i];
            session.RequireLive();
            if (session._world != world || frames[i].Ticks.Length != ticks || frames[i].Time != frames[0].Time ||
                sessions[..i].Contains(session))
                throw new ArgumentException("Cloth sessions must share a world and a frame schedule.", nameof(sessions));
            status[i] = session.ValidateFrame(frames[i]);
            valid &= status[i].Reason == WearableClothRefusal.None;
        }
        if (!valid)
        {
            for (int i = 0; i < sessions.Length; i++)
                if (status[i].Reason == WearableClothRefusal.None)
                    status[i] = status[i] with { Reason = WearableClothRefusal.InvalidInput };
            return;
        }

        for (int tick = 0; tick < ticks; tick++)
        {
            int staged = 0;
            try
            {
                for (; staged < sessions.Length; staged++)
                    PhysicsBatch.Check(sessions[staged].StageTick(frames[staged].Ticks.Span[tick]));
                world.Step(1f / TickHz);
            }
            catch (PhysicsWorldException)
            {
                for (int i = 0; i < sessions.Length; i++)
                {
                    if (i < staged)
                        sessions[i].CancelTick();
                    status[i] = status[i] with { Reason = WearableClothRefusal.NativeStep };
                }
                return;
            }

            for (int i = 0; i < sessions.Length; i++)
            {
                var result = sessions[i].ReadTick(frames[i].Ticks.Span[tick]);
                if (status[i].Reason == WearableClothRefusal.None)
                    status[i] = result;
            }
        }

        for (int i = 0; i < sessions.Length; i++)
        {
            WearableClothSession session = sessions[i];
            session._time = frames[i].Time;
            if (status[i].Reason == WearableClothRefusal.None)
                status[i] = session.Present(frames[i]);
        }
    }

    internal WearableClothStatus Rebase(Vector3 translation, in WearableClothPose pose) =>
        Reset(pose, translation, khaoz_cloth_reset_kind.KHAOZ_CLOTH_REBASE);

    internal WearableClothStatus Teleport(in WearableClothPose pose) =>
        Reset(pose, Vector3.Zero, khaoz_cloth_reset_kind.KHAOZ_CLOTH_TELEPORT);

    private WearableClothStatus Reset(in WearableClothPose pose, Vector3 translation, khaoz_cloth_reset_kind kind)
    {
        using var write = _world.EnterClothMutation();
        RequireLive();
        if (_token == 0 || !ClothVisibleSurfaceOracle.Finite(translation) ||
            !_world.ValidateClothSupports(pose.Supports.Span))
            return new(WearableClothRefusal.InvalidInput, _bind.Source, pose.Epoch);
        if (pose.Epoch <= _epoch)
            return new(WearableClothRefusal.StaleEpoch, _bind.Source, pose.Epoch);

        bool rebase = kind == khaoz_cloth_reset_kind.KHAOZ_CLOTH_REBASE;
        Vector3[] current = rebase ? Translated(_nodes, translation) : pose.Skin.ToArray();
        Vector3[] previous = rebase ? Translated(_previousNodes, translation) : (Vector3[])current.Clone();
        Vector3[] visiblePrevious = rebase ? Translated(Surface.Previous.Span, translation) : [];
        if (!StageReplacement(_bind, pose, current, allowFit: !rebase, out var presentation, out var fixedProof,
            out var status, out var raw))
            return status;
        RawContact = raw;
        if (!rebase)
            current.CopyTo(previous, 0);
        if (ResetNative(_token, pose, kind, translation, rebase ? default : current) != 0)
            return status with { Reason = WearableClothRefusal.NativeStep };

        _epoch = pose.Epoch;
        _nodes = current;
        _previousNodes = previous;
        _presentation = presentation;
        _fixedProof = fixedProof;
        ClearRefusedInterval();
        RememberPose(pose);
        Publish(presentation.Surface, rebase ? visiblePrevious : presentation.Surface.Previous);
        return status;
    }

    private static Vector3[] Translated(ReadOnlySpan<Vector3> positions, Vector3 translation)
    {
        var result = new Vector3[positions.Length];
        for (int i = 0; i < positions.Length; i++)
            result[i] = positions[i] + translation;
        return result;
    }

    private static bool StageReplacement(in WearableClothBind bind, in WearableClothPose pose, Vector3[] fitted,
        bool allowFit, out ClothVisibleSurfaceOracle presentation, out ClothVisibleSurfaceOracle fixedProof,
        out WearableClothStatus status, out WearableClothStatus raw, bool captureRaw = false)
    {
        presentation = new(bind);
        fixedProof = new(bind);
        var frame = new WearableClothFrame(0, default, pose);
        raw = default;
        bool clear = allowFit ? presentation.TryFit(frame, fitted, out var next, out raw, captureRaw) :
            presentation.TryStage(frame, fitted, out next);
        if (!allowFit)
            raw = next.Status;
        status = next.Status;
        if (!clear)
            return false;

        presentation.Accept(next, pose.Supports.Span);
        fixedProof.OpenFrom(presentation);
        return true;
    }

    private void ClearRefusedInterval()
    {
        _refusedSince = 0;
        _recoveredEndpoint = false;
        _validatedAfterRefusal = false;
    }

    private bool Compatible(in WearableClothBind bind) =>
        bind.HalfThickness == _bind.HalfThickness && bind.StaticFriction == _bind.StaticFriction &&
        bind.KineticFriction == _bind.KineticFriction && bind.Damping == _bind.Damping &&
        bind.Nodes.AsSpan().SequenceEqual(_bind.Nodes) && bind.Faces.AsSpan().SequenceEqual(_bind.Faces) &&
        bind.Edges.AsSpan().SequenceEqual(_bind.Edges) && bind.Bends.AsSpan().SequenceEqual(_bind.Bends) &&
        bind.Detail.AsSpan().SequenceEqual(_bind.Detail) && bind.VisibleFaces.AsSpan().SequenceEqual(_bind.VisibleFaces) &&
        bind.Material.AsSpan().SequenceEqual(_bind.Material.AsSpan());

    private WearableClothStatus ValidateFrame(in WearableClothFrame frame)
    {
        if (frame.Pose.Epoch != _epoch)
            return new(WearableClothRefusal.StaleEpoch, _bind.Source, frame.Pose.Epoch);
        if (_token == 0 || !(frame.ClothWeight is >= 0 and <= 1) || !double.IsFinite(frame.Time) || frame.Time < _time || frame.Ticks.Length > MaxTicksPerFrame ||
            Math.Floor(frame.Time * TickHz + 1e-9) != _tick + frame.Ticks.Length || !_presentation!.Valid(frame.Pose) || !_world.ValidateClothSupports(frame.Pose.Supports.Span))
            return new(WearableClothRefusal.InvalidInput, _bind.Source, _epoch);
        foreach (var pose in frame.Ticks.Span)
        {
            if (pose.Epoch != _epoch)
                return new(WearableClothRefusal.StaleEpoch, _bind.Source, pose.Epoch);
            if (!_fixedProof!.Valid(pose) || !_world.ValidateClothSupports(pose.Supports.Span))
                return new(WearableClothRefusal.InvalidInput, _bind.Source, _epoch);
        }
        return new(WearableClothRefusal.None, _bind.Source, _epoch);
    }

    private WearableClothStatus Present(in WearableClothFrame frame)
    {
        float fraction = (float)Math.Clamp(frame.Time * TickHz - _tick, 0, 1);
        for (int i = 0; i < _nodes.Length; i++)
            _displayNodes[i] = _bind.Nodes[i].MaxDistance == 0 ? frame.Pose.Skin.Span[i] :
                _nodes[i] + fraction * (_nodes[i] - _previousNodes[i]);

        bool recovering = _refusedSince != 0;
        if (recovering && !_validatedAfterRefusal)
            return new(WearableClothRefusal.RefusedInterval, _bind.Source, _epoch, Tick: _tick);
        var presentation = recovering ? new ClothVisibleSurfaceOracle(_bind) : _presentation!;
        if (recovering)
            presentation.OpenFrom(_fixedProof!);

        if (presentation.TryFit(frame, _displayNodes, out var candidate, out var raw))
        {
            candidate = candidate with { Status = candidate.Status with { Recovered = recovering, Tick = _tick } };
            presentation.Accept(candidate, frame.Pose.Supports.Span);
            _presentation = presentation;
            Publish(presentation.Surface, recovering ? presentation.Surface.Current : presentation.Surface.Previous);
            ClearRefusedInterval();
        }
        if (raw.Reason != WearableClothRefusal.None)
            RawContact = raw with { Tick = _tick };
        return candidate.Status with { Tick = _tick };
    }

    private void Publish(in WearableClothSurface surface, ReadOnlyMemory<Vector3> previous) =>
        Surface = surface with { Generation = ++_generation, Previous = previous };

    private void RememberPose(in WearableClothPose pose)
    {
        pose.Skin.Span.CopyTo(_lastSkin);
        pose.Supports.Span.CopyTo(_lastSupports);
        _lastSupportCount = pose.Supports.Length;
    }

    private void RequireLive() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        using var write = _world.EnterClothRelease();
        if (_disposed)
            return;
        if (_token != 0 && !_world.IsClothWorldDisposed)
            ReleaseNative(_token);
        _disposed = true;
    }
}
