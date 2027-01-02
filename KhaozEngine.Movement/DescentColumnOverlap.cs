namespace KhaozEngine.Movement;

internal static class DescentColumnOverlap
{
    internal static bool IsStrip(DescentFace face, double left, double bottom, double size)
    {
        if (!face.Analytic) return false;
        var points = face.Installed is null ? face.Points : face.Authored;
        if (points.Length != 3) return false;

        if (face.AuthoredDriftMetres == 0)
        {
            DescentGeometry.Cell(points, left, bottom, size, out var area);
            return area.Sign == 0;
        }

        DescentNumber x = new(left), z = new(bottom);
        var a = new DescentPoint(new DescentNumber(points[0].X) - x, new DescentNumber(points[0].Z) - z);
        var b = new DescentPoint(new DescentNumber(points[1].X) - x, new DescentNumber(points[1].Z) - z);
        var c = new DescentPoint(new DescentNumber(points[2].X) - x, new DescentNumber(points[2].Z) - z);
        if (a == b && b == c) return false;

        var width = new DescentNumber(left + size) - x;
        var height = new DescentNumber(bottom + size) - z;
        var drift = new DescentNumber(face.AuthoredDriftMetres);
        var limit = drift * drift;
        DescentNumber one = new(1);
        return Narrow(one, default) || Narrow(default, one) ||
            Narrow(a.Z - b.Z, b.X - a.X) || Narrow(b.Z - c.Z, c.X - b.X) || Narrow(c.Z - a.Z, a.X - c.X);

        bool Narrow(DescentNumber nx, DescentNumber nz)
        {
            var lengthSquared = nx * nx + nz * nz;
            if (lengthSquared.Sign == 0) return false;

            var first = a.X * nx + a.Z * nz;
            var second = b.X * nx + b.Z * nz;
            var third = c.X * nx + c.Z * nz;
            var columnX = width * nx;
            var columnZ = height * nz;
            var columnMin = Min(default, columnX) + Min(default, columnZ);
            var columnMax = Max(default, columnX) + Max(default, columnZ);
            var overlap = Min(columnMax, Max(first, Max(second, third))) - Max(columnMin, Min(first, Min(second, third)));
            return overlap.Sign <= 0 || overlap * overlap <= limit * lengthSquared;
        }
    }

    static DescentNumber Min(DescentNumber a, DescentNumber b) => a < b ? a : b;
    static DescentNumber Max(DescentNumber a, DescentNumber b) => a > b ? a : b;
}
