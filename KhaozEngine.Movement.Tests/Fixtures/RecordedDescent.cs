using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Movement;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>What a certificate says about its drop, without the names that a record cannot know.</summary>
internal static class RecordedDescent
{
    /// <summary>One line for each face, then one for the columns beside a steep face.</summary>
    internal static List<string> Of(ContactTerrainDropCertificate certificate)
    {
        var lines = new List<string>();
        var solids = new List<(string, long)>();
        foreach ((DescentFace face, khaoz_nav_face_set sets) in certificate.FaceSets()
                     .OrderByDescending(row => row.Face.Analytic).ThenBy(row => row.Face.Key.Source, StringComparer.Ordinal)
                     .ThenBy(row => row.Face.Key.Address).ThenBy(row => row.Face.Key.Part))
        {
            var solid = (face.Key.Source, face.Key.Address);
            if (!face.Analytic && !solids.Contains(solid)) solids.Add(solid);
            long address = face.Analytic ? face.Key.Address : solids.IndexOf(solid);
            string shape = face.Points.IsEmpty ? $"{face.Pose} {face.Radius:R} {face.HalfLength:R}" : Points(face.Points);
            string installed = face.Installed is { } at
                ? $"{face.Owner} {at.Leaf} {at.Feature} {face.AuthoredDriftMetres:R} {Points(at.Authored)}" : "exact";
            lines.Add($"{face.Kind} {face.Analytic} {address} {face.Key.Part} {face.CanonicalOwner} {sets} {shape} {installed}");
        }
        NavColumnRange way = certificate.Way;
        lines.Add($"{way.Width} by {way.Height}: " + string.Concat(Enumerable.Range(0, way.Width * way.Height).Select(column =>
            certificate.InBand(way.X0 + column % way.Width, way.Z0 + column / way.Width) ? '#' : '.')));
        return lines;

        static string Points(ReadOnlySpan<PhysicsEvidencePoint> points)
        {
            string text = "";
            foreach (PhysicsEvidencePoint point in points) text += $"{point.X:R} {point.Y:R} {point.Z:R}, ";
            return text;
        }
    }

    /// <summary>The certificate that a body makes from the record of the last drop of a route over a path world.</summary>
    internal static ContactTerrainDropCertificate Read(GroundNavigation map, NavPath route)
    {
        int last = route.Waypoints.Count - 1;
        if (map.Map.Routes.Drop(route, last, out NavRouteDrop drop) != NavRouteAnswer.Yes || drop.World?.Descent is not { } descent)
            throw new InvalidOperationException("The route does not end with a drop down a slope.");
        var record = new ContactTerrainDropRecord(descent, drop.Traversal, map.Identity.Tuning, map.Areas);
        return new(record, map.Identity.Tuning, map.MaxDropMetres);
    }
}
