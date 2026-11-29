using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace KhaozEngine.Tests.Physics.Jolt;

[Flags]
public enum ClothFailure
{
    None = 0,
    FrameSequence = 1 << 0,
    Bearing = 1 << 1,
    LateReentry = 1 << 2,
    NonclosingReentry = 1 << 3,
    Seam = 1 << 4,
    Strain = 1 << 5,
    Clearance = 1 << 6,
    Crossing = 1 << 7,
    Containment = 1 << 8,
    Sweep = 1 << 9,
    Withdrawal = 1 << 10,
    Plumb = 1 << 11,
    Bridge = 1 << 12,
    HemAngle = 1 << 13,
    Tangent = 1 << 14,
    Refusal = 1 << 15,
    Recovery = 1 << 16,
    Work = 1 << 17,
}

internal sealed record ClothScore(ClothFailure Failures, double? FirstFailureTime, float[] DeadlineGaps,
    double[] ReentryTimes, float LoadedGap, float Strain, float Seam, float MinimumClearance,
    float WithdrawalGap, float BarePlumb, float Bridge, float HemAngle, float Tangent,
    float RelativeTangentialTravel, int Crossings, int Contained, int SweptContacts)
{
    internal bool Passed => Failures == ClothFailure.None;
}

internal static class ClothReferenceMeasurements
{
    internal static ClothScore Score(in ClothFixtureCase fixture, ReadOnlySpan<ClothFrame> frames)
    {
        var bounds = fixture.Bounds;
        var score = new Measurements();
        var bearing = new BearingHistory(fixture);
        var geometry = new VisibleGeometry(fixture.Surface, fixture.Motion.HalfThickness);
        ReadOnlySpan<Vector3> previous = default;
        ClothSample[] samples = fixture.Samples;
        int index = 0;
        foreach (var sample in samples)
        {
            if (!sample.Measured) continue;
            if (index >= frames.Length || frames[index].Time != sample.Time ||
                frames[index].Visible.Length != fixture.Surface.Source.Length ||
                !Finite(frames[index].Visible.Span))
            {
                score.Fail(ClothFailure.FrameSequence, sample.Time);
                return score.Result;
            }

            ClothFrame frame = frames[index++];
            ReadOnlySpan<Vector3> positions = frame.Visible.Span;
            var current = geometry.Measure(sample.Closing, positions);
            score.MinimumClearance = MathF.Min(score.MinimumClearance, current.Clearance);
            score.Crossings += current.Crossings;
            score.Contained += current.Contained;
            score.Seam = MathF.Max(score.Seam, current.Seam);
            score.Strain = MathF.Max(score.Strain, current.Strain);
            score.Check(current.Clearance >= -ClothBounds.Clearance, ClothFailure.Clearance, sample);
            score.Check(score.Crossings <= bounds.Crossings, ClothFailure.Crossing, sample);
            score.Check(score.Contained <= bounds.Contained, ClothFailure.Containment, sample);
            score.Check(current.Seam <= bounds.Seam, ClothFailure.Seam, sample);
            score.Check(current.Strain <= bounds.Strain, ClothFailure.Strain, sample);
            score.Check(!frame.Refused || ++score.Refusals <= bounds.Refusals, ClothFailure.Refusal, sample);
            score.Check(!frame.Recovered || ++score.Recoveries <= bounds.Recoveries, ClothFailure.Recovery, sample);
            score.Check(frame.BroadVisits >= 0 && frame.BroadVisits <= bounds.BroadVisits &&
                frame.NarrowCandidates >= 0 && frame.NarrowCandidates <= bounds.NarrowCandidates, ClothFailure.Work, sample);
            if (!previous.IsEmpty && geometry.SweptContact(sample, previous, positions))
            {
                score.SweptContacts++;
                score.Fail(ClothFailure.Sweep, sample.Time);
            }
            previous = positions;

            if (sample.Released)
            {
                if (sample.Time == fixture.Motion.WithdrawalStart + bounds.WithdrawalTime)
                {
                    score.WithdrawalGap = current.Gap;
                    score.BarePlumb = current.BarePlumb;
                    score.Check(current.Gap >= ClothBounds.ReleaseGap, ClothFailure.Withdrawal, sample);
                    score.Check(current.BarePlumb <= bounds.Plumb, ClothFailure.Plumb, sample);
                }
                continue;
            }

            score.Fail(bearing.Observe(sample, current, score), sample.Time);
            score.Bridge = MathF.Min(score.Bridge, current.Bridge);
            score.HemAngle = MathF.Max(score.HemAngle, current.HemAngle);
            score.MinSlip = MathF.Min(score.MinSlip, current.Slip);
            score.MaxSlip = MathF.Max(score.MaxSlip, current.Slip);
            score.Check(current.Bridge >= bounds.Bridge, ClothFailure.Bridge, sample);
            score.Check(current.HemAngle <= bounds.HemAngle, ClothFailure.HemAngle, sample);
            if (!fixture.Flat || sample.Closing.Phase == 0)
            {
                score.Tangent = MathF.Max(score.Tangent, current.Tangent);
                score.Check(current.Tangent <= bounds.Tangent, ClothFailure.Tangent, sample);
            }
            if (fixture.Flat && sample.Time == fixture.Motion.WithdrawalStart)
                score.Check(current.LipPlumb <= bounds.Plumb, ClothFailure.Plumb, sample);
        }

        if (bearing.Pending) score.Fail(ClothFailure.LateReentry, samples[^1].Time);
        if (index != frames.Length || index == 0) score.Fail(ClothFailure.FrameSequence, samples[^1].Time);
        return score.Result;

        static bool Finite(ReadOnlySpan<Vector3> points)
        {
            foreach (Vector3 p in points)
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)) return false;
            return true;
        }
    }

    private sealed class BearingHistory(ClothFixtureCase fixture)
    {
        private bool _hasBearing, _unloaded, _lastLoaded;
        private float _lastGap;
        private double _lastTime;
        private double? _deadline;

        internal bool Pending => _deadline.HasValue;

        internal ClothFailure Observe(ClothSample sample, in Observation current, Measurements score)
        {
            var bounds = fixture.Bounds;
            bool loaded = current.Loaded;
            ClothFailure failure = ClothFailure.None;
            if (!fixture.Flat)
            {
                score.LoadedGap = MathF.Max(score.LoadedGap, current.Gap);
                return loaded && current.Gap <= bounds.Bearing ? ClothFailure.None : ClothFailure.Bearing;
            }

            if (loaded && !_lastLoaded && _unloaded)
            {
                double entry = FindEntry(_lastTime, sample.Time, fixture);
                score.Entries.Add(entry);
                _deadline = entry + bounds.ReentryWindow;
                _unloaded = false;
            }
            if (sample.Deadline)
                score.DeadlineGaps.Add(current.Gap);

            if (_deadline is double deadline)
            {
                if (sample.Time > deadline)
                {
                    failure = ClothFailure.LateReentry;
                    _deadline = null;
                }
                else if (loaded && current.Gap <= bounds.Bearing)
                    _deadline = null;
                else if (current.Gap >= _lastGap)
                {
                    failure = ClothFailure.NonclosingReentry;
                    _deadline = null;
                }
                else if (sample.Deadline)
                {
                    failure = ClothFailure.LateReentry;
                    _deadline = null;
                }
            }
            else if (loaded)
            {
                score.LoadedGap = MathF.Max(score.LoadedGap, current.Gap);
                if (current.Gap <= bounds.Bearing)
                    _hasBearing = true;
                else
                    failure = ClothFailure.Bearing;
            }
            else if (_hasBearing && current.Gap > bounds.Bearing && current.LipClearance > ClothBounds.Clearance)
                _unloaded = true;

            if (sample.Deadline && current.Gap > bounds.Bearing && failure == ClothFailure.None)
                failure = ClothFailure.Bearing;
            _lastLoaded = loaded;
            _lastGap = current.Gap;
            _lastTime = sample.Time;
            return failure;
        }

        private static double FindEntry(double before, double after, ClothFixtureCase fixture)
        {
            var motion = fixture.Motion;
            double lo = before - motion.DrivingStart, hi = after - motion.DrivingStart;
            for (int i = 0; i < 64; i++)
            {
                double middle = lo + (hi - lo) * .5;
                if (middle == lo || middle == hi) break;
                if (Eligible(middle, motion, fixture.Samples[0].Closing.Lip.Radius)) hi = middle;
                else lo = middle;
            }
            return motion.DrivingStart + hi;
        }

        private static bool Eligible(double driven, ClothMotion motion, float lipRadius)
        {
            double angle = Math.Tau * (driven % motion.Cycle) / motion.Cycle;
            float sin = (float)Math.Sin(angle), cos = (float)Math.Cos(angle);
            Matrix4x4 chest = Matrix4x4.CreateTranslation(-motion.Pivot) *
                Matrix4x4.CreateRotationX(MathF.PI / 36 * sin) *
                Matrix4x4.CreateTranslation(motion.Pivot + new Vector3(0, 0, .008f * sin));
            Vector3 lip = new(0, .83f + .005f * cos, (.025f + .006f * cos) - .061f);
            return ClothGeometry.TryTangent(Vector3.Transform(motion.Seam, chest), lip, lipRadius + motion.HalfThickness, out _);
        }
    }

    private sealed class Measurements
    {
        internal ClothFailure Failures;
        internal double? FirstFailure;
        internal List<float> DeadlineGaps { get; } = [];
        internal List<double> Entries { get; } = [];
        internal float LoadedGap, Strain, Seam, WithdrawalGap, BarePlumb, HemAngle, Tangent;
        internal float MinimumClearance = float.PositiveInfinity, Bridge = float.PositiveInfinity;
        internal float MinSlip = float.PositiveInfinity, MaxSlip = float.NegativeInfinity;
        internal int Crossings, Contained, SweptContacts, Refusals, Recoveries;

        internal void Check(bool pass, ClothFailure failure, ClothSample sample)
        {
            if (!pass) Fail(failure, sample.Time);
        }

        internal void Fail(ClothFailure failure, double time)
        {
            if (failure == ClothFailure.None) return;
            Failures |= failure;
            FirstFailure ??= time;
        }

        internal ClothScore Result => new(Failures, FirstFailure, DeadlineGaps.ToArray(), Entries.ToArray(), LoadedGap,
            Strain, Seam, MinimumClearance, WithdrawalGap, BarePlumb, Bridge, HemAngle, Tangent,
            MathF.Max(0, MaxSlip - MinSlip), Crossings, Contained, SweptContacts);
    }

    private readonly record struct Observation(float Clearance, float LipClearance, int Crossings, int Contained,
        float Gap, bool Loaded, float Seam, float Strain, float Bridge, float HemAngle, float Tangent, float BarePlumb,
        float LipPlumb, float Slip);

    private sealed class VisibleGeometry
    {
        private readonly ClothSurface _surface;
        private readonly RestMetric[] _rest;
        private readonly float _halfThickness;

        internal VisibleGeometry(ClothSurface surface, float halfThickness)
        {
            _surface = surface;
            _halfThickness = halfThickness;
            _rest = surface.MaterialTriangles.Select(face => new RestMetric(face, surface.Pattern)).ToArray();
        }

        internal Observation Measure(in ClothPose pose, ReadOnlySpan<Vector3> positions)
        {
            float gap = float.PositiveInfinity, lip = float.PositiveInfinity, recess = float.PositiveInfinity;
            int crossing = 0, contained = 0;
            Vector3 marker = Vector3.Transform(pose.Marker, pose.Wearer);
            foreach (var face in _surface.Faces)
            {
                Vector3 a = Vector3.Transform(positions[face.A], pose.Wearer);
                Vector3 b = Vector3.Transform(positions[face.B], pose.Wearer);
                Vector3 c = Vector3.Transform(positions[face.C], pose.Wearer);
                if (face.Face == ClothFace.Lining)
                    gap = MathF.Min(gap, Vector3.Distance(marker, ClothGeometry.ClosestTriangle(marker, a, b, c)));
                lip = MathF.Min(lip, ClothGeometry.Contact(pose.Lip, a, b, c, ref crossing, ref contained));
                recess = MathF.Min(recess, ClothGeometry.Contact(pose.Recess, a, b, c, ref crossing, ref contained));
            }

            var probes = _surface.Probes;
            Matrix4x4 model = pose.Wearer;
            Matrix4x4 chest = pose.Chest * model;
            Vector3 seamLeft = Expected(probes.LeftSeam);
            Vector3 pin = Expected(probes.Clasp);
            Vector3 seamRight = Expected(probes.RightSeam);
            float seam = MathF.Max(Miss(seamLeft, probes.LeftSeam, positions), MathF.Max(Miss(pin, probes.Clasp, positions),
                Miss(seamRight, probes.RightSeam, positions)));
            Vector3 bridge = Vector3.Transform(probes.Bridge.Read(positions), model);
            Vector3 hem = Vector3.Transform(probes.Hem.Read(positions), model);
            Vector3 tail = hem - Vector3.Transform(probes.Quarter.Read(positions), model);
            Vector3 patch = Vector3.Transform(positions[probes.MarkedPatch], model);
            Vector3 support = Vector3.Transform(pose.Support.Translation, model);
            bool loaded = ClothGeometry.TryTangent(pin, support, pose.Lip.Radius + _halfThickness, out Vector3 endpoint);
            float tangent = loaded ? TangentError(positions, probes.Centerline, model, pin, endpoint) : float.PositiveInfinity;
            float strain = 0;
            foreach (var rest in _rest) strain = MathF.Max(strain, rest.Strain(positions));
            return new(MathF.Min(lip, recess), lip, crossing, contained, gap, loaded, seam, strain,
                Vector3.Distance(bridge, ClothGeometry.ClosestSegment(bridge, pose.Recess.A, pose.Recess.B)) - pose.Recess.Radius,
                MathF.Atan2(Horizontal(tail), -tail.Y) * (180 / MathF.PI), tangent, Horizontal(hem - pin),
                Horizontal(hem - marker), patch.Y - marker.Y);

            Vector3 Expected(ClothPoint point) => Vector3.Transform(point.Read(_surface.Pattern), chest);
            float Miss(Vector3 expected, ClothPoint point, ReadOnlySpan<Vector3> vertices) =>
                Vector3.Distance(expected, Vector3.Transform(point.Read(vertices), model));
        }

        internal bool SweptContact(in ClothSample sample, ReadOnlySpan<Vector3> previous, ReadOnlySpan<Vector3> current)
        {
            foreach (var face in _surface.Faces)
            {
                var from = new ClothWorldTriangle(previous, face, sample.Opening.Wearer);
                var to = new ClothWorldTriangle(current, face, sample.Closing.Wearer);
                if (ClothGeometry.SweptContact(from, to, sample.Opening.Lip, sample.Closing.Lip) ||
                    ClothGeometry.SweptContact(from, to, sample.Opening.Recess, sample.Closing.Recess))
                    return true;
            }
            return false;
        }

        private static float Horizontal(Vector3 value) => new Vector2(value.X, value.Z).Length();

        private static float TangentError(ReadOnlySpan<Vector3> positions, ReadOnlySpan<ClothCenterlinePoint> line,
            Matrix4x4 model, Vector3 pin, Vector3 endpoint)
        {
            float length = Vector3.Distance(pin, endpoint);
            var prior = line[0];
            Vector3 start = Vector3.Transform(prior.Point.Read(positions), model);
            float error = Vector3.Distance(start, pin);
            foreach (var point in line[1..])
            {
                Vector3 end = Vector3.Transform(point.Point.Read(positions), model);
                if (point.Length >= length)
                    return MathF.Max(error, Vector3.Distance(Vector3.Lerp(start, end,
                        (length - prior.Length) / (point.Length - prior.Length)), endpoint));
                error = MathF.Max(error, Vector3.Distance(end, ClothGeometry.ClosestSegment(end, pin, endpoint)));
                (prior, start) = (point, end);
            }
            return float.PositiveInfinity;
        }
    }

    private readonly record struct RestMetric
    {
        private readonly ClothMaterialTriangle _face;
        private readonly double _uu, _uv, _vv, _determinant;

        internal RestMetric(ClothMaterialTriangle face, ReadOnlySpan<Vector3> rest)
        {
            _face = face;
            Vector3 first = face.A.Read(rest);
            Vector3 u = face.B.Read(rest) - first, v = face.C.Read(rest) - first;
            (_uu, _uv, _vv) = (Dot(u, u), Dot(u, v), Dot(v, v));
            _determinant = _uu * _vv - _uv * _uv;
        }

        internal float Strain(ReadOnlySpan<Vector3> positions)
        {
            Vector3 first = _face.A.Read(positions);
            Vector3 u = _face.B.Read(positions) - first, v = _face.C.Read(positions) - first;
            double uu = Dot(u, u), uv = Dot(u, v), vv = Dot(v, v);
            double trace = (_vv * uu + _uu * vv - 2 * _uv * uv) / _determinant;
            double determinant = (uu * vv - uv * uv) / _determinant;
            // The larger eigenvalue of the relative Gram matrix is the squared principal stretch.
            return (float)Math.Max(0, Math.Sqrt((trace + Math.Sqrt(Math.Max(0, trace * trace - 4 * determinant))) * .5) - 1);
        }

        private static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
    }
}

internal readonly record struct ClothWorldTriangle(Vector3 A, Vector3 B, Vector3 C)
{
    internal ClothWorldTriangle(ReadOnlySpan<Vector3> positions, ClothTriangle face, Matrix4x4 model)
        : this(Vector3.Transform(positions[face.A], model), Vector3.Transform(positions[face.B], model),
            Vector3.Transform(positions[face.C], model)) { }

    internal Vector3 Min => Vector3.Min(A, Vector3.Min(B, C));
    internal Vector3 Max => Vector3.Max(A, Vector3.Max(B, C));

    internal ClothWorldTriangle At(ClothWorldTriangle to, float t) =>
        new(Vector3.Lerp(A, to.A, t), Vector3.Lerp(B, to.B, t), Vector3.Lerp(C, to.C, t));
}

internal static class ClothGeometry
{
    private const float Roundoff = .000001f;

    internal static bool TryTangent(Vector3 pin, Vector3 support, float radius, out Vector3 tangent)
    {
        Vector3 delta = pin - support;
        delta.X = 0;
        float squared = delta.LengthSquared();
        if (delta.Y <= 0 || MathF.Abs(delta.Z) >= radius || squared <= radius * radius)
        {
            tangent = default;
            return false;
        }
        var normal = (radius * delta + MathF.Sqrt(squared - radius * radius) * new Vector3(0, -delta.Z, delta.Y)) / squared;
        tangent = support + radius * normal;
        return true;
    }

    internal static float Contact(ClothCapsule capsule, Vector3 a, Vector3 b, Vector3 c, ref int crossings, ref int contained)
    {
        float nearest = MathF.Sqrt(AxisDistanceSquared(capsule, new(a, b, c))) - capsule.Radius;
        if (nearest < -Roundoff)
        {
            float farthest = MathF.Max(Far(a), MathF.Max(Far(b), Far(c))) - capsule.Radius;
            if (farthest > Roundoff) crossings++;
            if (farthest < -Roundoff) contained++;
        }
        return nearest;

        float Far(Vector3 point) => Vector3.Distance(point, ClosestSegment(point, capsule.A, capsule.B));
    }

    internal static bool SweptContact(ClothWorldTriangle from, ClothWorldTriangle to, ClothCapsule opening, ClothCapsule closing)
    {
        float radius = MathF.Max(opening.Radius, closing.Radius);
        Vector3 expand = new(radius);
        Vector3 min = Vector3.Min(Vector3.Min(opening.A, opening.B), Vector3.Min(closing.A, closing.B)) - expand;
        Vector3 max = Vector3.Max(Vector3.Max(opening.A, opening.B), Vector3.Max(closing.A, closing.B)) + expand;
        Vector3 triangleMin = Vector3.Min(from.Min, to.Min), triangleMax = Vector3.Max(from.Max, to.Max);
        if (triangleMin.X > max.X || triangleMin.Y > max.Y || triangleMin.Z > max.Z ||
            min.X > triangleMax.X || min.Y > triangleMax.Y || min.Z > triangleMax.Z)
            return false;

        // The distance between the two moving convex sets is Lipschitz in their relative vertex motion.
        Vector3 da = closing.A - opening.A, db = closing.B - opening.B;
        float motion = MathF.Max(Speed(to.A - from.A), MathF.Max(Speed(to.B - from.B), Speed(to.C - from.C))) +
            MathF.Abs(closing.Radius - opening.Radius);
        return !Clear(0, 1, Distance(0), Distance(1), 0);

        float Speed(Vector3 delta) => MathF.Max(Vector3.Distance(delta, da), Vector3.Distance(delta, db));

        float Distance(float fraction)
        {
            var axis = new ClothCapsule(Vector3.Lerp(opening.A, closing.A, fraction), Vector3.Lerp(opening.B, closing.B, fraction),
                float.Lerp(opening.Radius, closing.Radius, fraction));
            return MathF.Sqrt(AxisDistanceSquared(axis, from.At(to, fraction))) - axis.Radius;
        }

        bool Clear(float lo, float hi, float start, float end, int depth)
        {
            if (start < -Roundoff || end < -Roundoff) return false;
            if (MathF.Min(start, end) + Roundoff >= (hi - lo) * motion * .5f) return true;
            if (depth == 16) return false;
            float mid = (lo + hi) * .5f;
            float middle = Distance(mid);
            return Clear(lo, mid, start, middle, depth + 1) && Clear(mid, hi, middle, end, depth + 1);
        }
    }

    internal static Vector3 ClosestSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        Vector3 edge = b - a;
        float squared = edge.LengthSquared();
        return squared == 0 ? a : a + edge * Math.Clamp(Vector3.Dot(point - a, edge) / squared, 0, 1);
    }

    internal static Vector3 ClosestTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 normal = Vector3.Cross(b - a, c - a);
        float squared = normal.LengthSquared();
        if (squared > 0)
        {
            Vector3 projected = point - normal * (Vector3.Dot(point - a, normal) / squared);
            if (Inside(projected, a, b, c, normal)) return projected;
        }
        Vector3 ab = ClosestSegment(point, a, b), bc = ClosestSegment(point, b, c), ca = ClosestSegment(point, c, a);
        Vector3 nearest = Vector3.DistanceSquared(point, ab) <= Vector3.DistanceSquared(point, bc) ? ab : bc;
        return Vector3.DistanceSquared(point, nearest) <= Vector3.DistanceSquared(point, ca) ? nearest : ca;
    }

    private static float AxisDistanceSquared(ClothCapsule axis, ClothWorldTriangle triangle)
    {
        var (a, b, c) = triangle;
        Vector3 normal = Vector3.Cross(b - a, c - a), direction = axis.B - axis.A;
        float slope = Vector3.Dot(direction, normal);
        if (slope != 0)
        {
            float fraction = Vector3.Dot(a - axis.A, normal) / slope;
            if (fraction is >= 0 and <= 1 && Inside(axis.A + fraction * direction, a, b, c, normal))
                return 0;
        }
        float start = Vector3.DistanceSquared(axis.A, ClosestTriangle(axis.A, a, b, c));
        float end = Vector3.DistanceSquared(axis.B, ClosestTriangle(axis.B, a, b, c));
        return MathF.Min(MathF.Min(start, end), MathF.Min(SegmentDistanceSquared(axis.A, axis.B, a, b),
            MathF.Min(SegmentDistanceSquared(axis.A, axis.B, b, c), SegmentDistanceSquared(axis.A, axis.B, c, a))));
    }

    private static bool Inside(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n) =>
        Vector3.Dot(Vector3.Cross(b - a, p - a), n) >= 0 &&
        Vector3.Dot(Vector3.Cross(c - b, p - b), n) >= 0 &&
        Vector3.Dot(Vector3.Cross(a - c, p - c), n) >= 0;

    private static float SegmentDistanceSquared(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Vector3 u = b - a, v = d - c, cross = Vector3.Cross(u, v);
        float squared = cross.LengthSquared();
        if (squared > 0)
        {
            Vector3 delta = c - a;
            float alongU = Vector3.Dot(Vector3.Cross(delta, v), cross) / squared;
            float alongV = Vector3.Dot(Vector3.Cross(delta, u), cross) / squared;
            if (alongU is >= 0 and <= 1 && alongV is >= 0 and <= 1)
                return Vector3.DistanceSquared(a + u * alongU, c + v * alongV);
        }

        return MathF.Min(MathF.Min(Vector3.DistanceSquared(a, ClosestSegment(a, c, d)),
            Vector3.DistanceSquared(b, ClosestSegment(b, c, d))),
            MathF.Min(Vector3.DistanceSquared(c, ClosestSegment(c, a, b)), Vector3.DistanceSquared(d, ClosestSegment(d, a, b))));
    }
}
