using System;
using System.Numerics;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Construction-only rational forward-error proof for the ordered binary32 sampler.</summary>
internal static class WaterOpticsTriangleError
{
    internal static float Validate(ReadOnlySpan<WaterOpticsExactTriangle> triangles, Vector2 size,
        WaterOpticsExact discontinuity)
    {
        try
        {
            return Proof<WaterOpticsErrorInterval>.Validate(triangles, size, discontinuity);
        }
        catch (WaterOpticsErrorInterval.UndecidedException)
        {
            return Proof<WaterOpticsExact>.Validate(triangles, size, discontinuity);
        }
    }

    private static class Proof<T> where T : struct, IWaterOpticsErrorNumber<T>
    {
        // |fl(x)-x| <= 2^-24 |x| + 2^-126 also covers flushing a subnormal operation result to zero.
        // The interval evaluation encloses the same rational bound used by the exact fallback.
        private static T Round(T magnitude) => magnitude * T.From(1f / 16777216) + T.From(1.17549435E-38f);

        internal static float Validate(ReadOnlySpan<WaterOpticsExactTriangle> triangles, Vector2 size, WaterOpticsExact discontinuity)
        {
            T maximumArithmetic = T.From(0), maximumMapping = T.From(0);
            T roundX = Round(T.From(size.X)), roundZ = Round(T.From(size.Y));
            foreach (WaterOpticsExactTriangle triangle in triangles)
            {
                T arithmetic = Arithmetic(triangle);
                T mapping = T.Abs(T.Convert(triangle.SlopeX)) * roundX + T.Abs(T.Convert(triangle.SlopeZ)) * roundZ;
                maximumArithmetic = T.Max(maximumArithmetic, arithmetic);
                maximumMapping = T.Max(maximumMapping, mapping);
            }
            T sampler = maximumArithmetic + maximumMapping;
            T ceiling = T.From(1) / T.From(10000);
            if (sampler.CompareTo(ceiling) > 0)
                Refuse("The slope-amplified coordinate and interpolation error exceeds 0.0001 metres.");
            // A coincident-boundary discontinuity is certified within the same ceiling, never forgiven.
            T consumed = sampler + T.Convert(discontinuity);
            if (consumed.CompareTo(ceiling) > 0)
                throw new WaterOpticsSurfaceException(WaterOpticsSurfaceFailure.AmbiguousSurface,
                    "The shared-boundary depth discontinuity with sampler error exceeds 0.0001 metres.");
            // Return the least binary32 upper bound. Later producers must charge this consumed budget
            // before adding source conversion and render-origin error, rather than spending it twice.
            return consumed.UpperSingle();
        }

        private static T Arithmetic(WaterOpticsExactTriangle t)
        {
            Vector3 a = t.Source.A, b = t.Source.B, c = t.Source.C;
            if (a.Y == b.Y && a.Y == c.Y) return T.From(0);
            float dx = b.X - a.X, dz = b.Z - a.Z, ex = c.X - a.X, ez = c.Z - a.Z;
            float left = dx * ez, right = dz * ex;
            float det = left - right;
            float db = b.Y - a.Y, dc = c.Y - a.Y;
            if (!float.IsFinite(det) || !float.IsFinite(db) || !float.IsFinite(dc)
                || MathF.Abs(det) < 1.17549435E-38f)
                Refuse("A binary32 interpolation intermediate is not representable.");
            ReadOnlySpan<float> constants = [dx, dz, ex, ez, left, right, db, dc];
            foreach (float constant in constants)
            {
                if (constant != 0 && MathF.Abs(constant) < 1.17549435E-38f)
                    Refuse("A nonzero interpolation constant is subnormal.");
            }

            T exactDx = T.Convert(t.B.X - t.A.X), exactDz = T.Convert(t.B.Z - t.A.Z);
            T exactEx = T.Convert(t.C.X - t.A.X), exactEz = T.Convert(t.C.Z - t.A.Z);
            T boundX = T.Max(T.Abs(exactDx), T.Abs(exactEx));
            T boundZ = T.Max(T.Abs(exactDz), T.Abs(exactEz));
            T pxError = Round(boundX), pzError = Round(boundZ);
            T dxError = T.Abs(T.From(dx) - exactDx);
            T dzError = T.Abs(T.From(dz) - exactDz);
            T exError = T.Abs(T.From(ex) - exactEx);
            T ezError = T.Abs(T.From(ez) - exactEz);
            T bError = NumeratorError(boundX, pxError, ez, ezError, boundZ, pzError, ex, exError);
            T cError = NumeratorError(boundZ, pzError, dx, dxError, boundX, pxError, dz, dzError);
            T exactDet = T.Convert(t.Determinant);
            T detMagnitude = T.Abs(exactDet);
            T roundedDet = T.Abs(T.From(det));
            T detError = T.Abs(T.From(det) - exactDet);
            if (((detMagnitude + T.Max(bError, cError)) / roundedDet).CompareTo(T.From(float.MaxValue) / T.From(2)) > 0)
                Refuse("A binary32 barycentric division may overflow.");
            // For an exactly contained point, both exact barycentric numerators have magnitude <= |D|.
            T wbError = (bError + detError) / roundedDet + Round((detMagnitude + bError) / roundedDet);
            T wcError = (cError + detError) / roundedDet + Round((detMagnitude + cError) / roundedDet);
            T qa = T.From(a.Y);
            (T bTermError, T bTermBound) = Term(wbError, db, T.From(b.Y) - qa);
            (T cTermError, T cTermBound) = Term(wcError, dc, T.From(c.Y) - qa);
            T nearBound = T.Abs(qa) + bTermBound;
            T nearRound = Round(nearBound);
            T resultBound = nearBound + nearRound + cTermBound;
            if (resultBound.CompareTo(T.From(float.MaxValue)) > 0)
                Refuse("A binary32 interpolation sum may overflow.");
            return bTermError + nearRound + cTermError + Round(resultBound);
        }

        private static T NumeratorError(T p, T pError, float k, T kError, T q, T qError, float l, T lError)
        {
            T leftBound = (p + pError) * T.Abs(T.From(k));
            T rightBound = (q + qError) * T.Abs(T.From(l));
            T leftRound = Round(leftBound), rightRound = Round(rightBound);
            if ((leftBound + leftRound + rightBound + rightRound).CompareTo(T.From(float.MaxValue)) > 0)
                Refuse("A binary32 barycentric numerator may overflow.");
            return pError * T.Abs(T.From(k)) + p * kError + leftRound
                + qError * T.Abs(T.From(l)) + q * lError + rightRound
                + Round(leftBound + leftRound + rightBound + rightRound);
        }

        private static (T Error, T Bound) Term(T weightError, float roundedDelta, T exactDelta)
        {
            T delta = T.From(roundedDelta);
            T bound = (T.From(1) + weightError) * T.Abs(delta);
            T rounding = Round(bound);
            return (weightError * T.Abs(delta) + T.Abs(delta - exactDelta) + rounding, bound + rounding);
        }

        private static void Refuse(string detail) => throw new WaterOpticsSurfaceException(
            WaterOpticsSurfaceFailure.UnrepresentableSurface, detail);
    }
}
