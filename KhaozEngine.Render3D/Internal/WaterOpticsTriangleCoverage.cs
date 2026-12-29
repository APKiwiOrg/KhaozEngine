using System.Collections.Generic;
using System.Numerics;
using P = KhaozEngine.Render3D.Internal.WaterOpticsExactPoint;
using R = KhaozEngine.Render3D.Internal.WaterOpticsExact;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Exact closed convex clipping, surface agreement, shared-boundary discontinuity and certificate
/// union containment.</summary>
internal static class WaterOpticsTriangleCoverage
{
    private readonly record struct Contact(WaterOpticsLineKey? Support, R Jump);

    /// <summary>Refuses positive-area disagreement and uncovered certificates. Returns the exact depth
    /// discontinuity charge of coincident shared boundaries, which the caller adds to the error bound.</summary>
    internal static R Validate(WaterOpticsExactTriangle[] triangles, List<int>?[] bins,
        Vector2 size, int columns, int rows, WaterOpticsRectangle[] certificates)
    {
        // The exact query and its mapped point lie in one closed expanded bin, and so does every triangle
        // between them. Moving each endpoint into the interior of its own triangle, the straight segment
        // avoids every vertex. Each change of containing triangle then crosses one shared segment at an
        // interior point, and the segment crosses each supporting line at most once. Beyond slope times
        // displacement, the depth change is at most the sum over discontinuous lines in the bin of each
        // line's largest jump. Point-only contacts follow in the limit, and their own jump is also charged.
        // A packed long hashes by XOR of its halves, which clusters neighbouring mesh ordinals.
        var contacts = new Dictionary<(int First, int Second), Contact>();
        R charge = 0;
        foreach (List<int>? bin in bins)
        {
            if (bin == null) continue;
            Dictionary<WaterOpticsLineKey, R>? lines = null;
            R point = 0;
            for (int i = 0; i < bin.Count; i++)
                for (int j = i + 1; j < bin.Count; j++)
                {
                    int a = bin[i], b = bin[j];
                    var key = (a, b);
                    if (!contacts.TryGetValue(key, out Contact contact))
                        contacts.Add(key, contact = Measure(triangles[a], triangles[b]));
                    if (contact.Jump.Sign == 0) continue;
                    if (contact.Support is not WaterOpticsLineKey line) point = R.Max(point, contact.Jump);
                    else
                    {
                        lines ??= new();
                        lines[line] = lines.TryGetValue(line, out R largest) ? R.Max(largest, contact.Jump) : contact.Jump;
                    }
                }
            R sum = 0;
            if (lines != null) foreach (R largest in lines.Values) sum += largest;
            charge = R.Max(charge, R.Max(sum, point));
        }

        R[] xEdges = BinEdges(size.X, columns), zEdges = BinEdges(size.Y, rows);
        foreach (WaterOpticsRectangle certificate in certificates)
        {
            R left = R.From(certificate.Minimum.X), right = R.From(certificate.Maximum.X);
            R near = R.From(certificate.Minimum.Y), far = R.From(certificate.Maximum.Y);
            for (int z = 0; z < rows; z++)
            {
                R minZ = R.Max(near, zEdges[z]);
                R maxZ = R.Min(far, zEdges[z + 1]);
                if (minZ.CompareTo(maxZ) >= 0) continue;
                for (int x = 0; x < columns; x++)
                {
                    R minX = R.Max(left, xEdges[x]);
                    R maxX = R.Min(right, xEdges[x + 1]);
                    if (minX.CompareTo(maxX) >= 0) continue;
                    ProveCovered(minX, minZ, maxX, maxZ, bins[z * columns + x], triangles, x, z);
                }
            }
        }
        return charge;
    }

    private static R[] BinEdges(float size, int count)
    {
        R sizeExact = R.From(size);
        var edges = new R[count + 1];
        for (int i = 1; i <= count; i++) edges[i] = sizeExact * i / count;
        return edges;
    }

    // Distinct planes agree at most on one line, so a positive-area overlap always holds two surfaces.
    // Otherwise the closed intersection is a shared segment or a point. Both depths are linear along a
    // segment, so the largest jump is reached at one of its clipped endpoints, which are all compared.
    private static Contact Measure(WaterOpticsExactTriangle a, WaterOpticsExactTriangle b)
    {
        if (a.SamePlane(b) || WaterOpticsTriangleContact.HasNoJump(a, b)) return default;
        List<P> intersection = WaterOpticsTriangleClipper.Intersect(a, b);
        if (intersection.Count == 0) return default;
        if (WaterOpticsTriangleClipper.HasArea(intersection))
            throw new WaterOpticsSurfaceException(WaterOpticsSurfaceFailure.AmbiguousSurface,
                "Projected triangles with distinct planes overlap in positive area.");
        R jump = 0;
        P first = intersection[0], other = first;
        foreach (P point in intersection)
        {
            jump = R.Max(jump, R.Abs(a.Height(point) - b.Height(point)));
            if (point != first) other = point;
        }
        if (jump.Sign == 0) return default;
        return new(other == first ? null : WaterOpticsLineKey.Through(first, other), jump);
    }

    private static void ProveCovered(R minX, R minZ, R maxX, R maxZ, List<int>? bin,
        WaterOpticsExactTriangle[] triangles, int x, int z)
    {
        if (bin != null)
        {
            foreach (int ordinal in bin)
                if (WaterOpticsTriangleClipper.ContainsRectangle(triangles[ordinal], minX, minZ, maxX, maxZ))
                    return;

            // The complement of finitely many closed triangles is open, so if any part of a nonempty
            // rectangle is missing there is a positive-area residual.
            List<List<P>> uncovered = [[new(minX, minZ), new(maxX, minZ), new(maxX, maxZ), new(minX, maxZ)]];
            foreach (int ordinal in bin)
            {
                var next = new List<List<P>>();
                foreach (List<P> polygon in uncovered)
                    WaterOpticsTriangleClipper.Subtract(polygon, triangles[ordinal], next);
                uncovered = next;
                if (uncovered.Count == 0) return;
            }
        }
        throw new WaterOpticsSurfaceException(WaterOpticsSurfaceFailure.IncompleteCoverage,
            $"The certified rectangle has uncovered area in bin ({x}, {z}).") { CoverageBin = (x, z) };
    }
}
