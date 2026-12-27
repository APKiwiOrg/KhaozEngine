using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace KhaozEngine.Tests.MapDoc;

public sealed class MapPlatformMathSourceTests
{
    [Fact]
    public void MapSources_UsePortableMathExceptForFourAtan2Calls()
    {
        const string trig = @"Sin|Cos|SinCos|Tan|Atan|Atan2|Acos|Asin|Exp|Log|Log2|Log10|Pow|Cbrt";
        const string mathTypes = @"MathF?|Double|Single|double|float|Vector[234]";
        const string numericsTypes = @"Quaternion|Matrix4x4";
        var platformMath = new Regex(
            $@"\b(?:(?:{mathTypes})\s*\.\s*(?:{trig})|Quaternion\s*\.\s*CreateFrom(?:AxisAngle|YawPitchRoll)|Matrix4x4\s*\.\s*CreateRotation\w*|Matrix4x4\s*\.\s*CreateFrom(?:AxisAngle|YawPitchRoll))\s*\(");
        var indirectImports = new Regex(
            $@"\busing\s+(?:static\s+|\w+\s*=\s*)(?:(?:global::)?System\s*\.\s*(?:Numerics\s*\.\s*)?)?(?:{mathTypes}|{numericsTypes})\s*;");

        const string physics = "KhaozEngine.MapDoc.Physics/";
        var remainingExceptions = new HashSet<(string File, string Call)>
        {
            (physics + "MapBackendPoseAdapter.cs", "Math.Atan2(q.Y, q.W)"),
            (physics + "MapShapeQueries.cs", "Math.Atan2(pose.Qy, pose.Qw)"),
            (physics + "MapStanceCandidates.cs", "Math.Atan2(before.Z, before.X)"),
            (physics + "MapStanceCandidates.cs", "Math.Atan2(before.X * after.Z - before.Z * after.X, before.X * after.X + before.Z * after.Z)"),
        };
        string root = RepositoryRoot();
        var violations = new List<string>();
        foreach (string project in new[] { "KhaozEngine.MapDoc", "KhaozEngine.MapDoc.Render3D", "KhaozEngine.MapDoc.Physics" })
        {
            var files = Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path))
                .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(segment => segment is "bin" or "obj"))
                .ToArray();
            Assert.NotEmpty(files);
            foreach (string file in files)
            {
                string source = File.ReadAllText(Path.Combine(root, file));
                string relative = file.Replace(Path.DirectorySeparatorChar, '/');
                foreach (Match match in platformMath.Matches(source))
                {
                    int end = source.IndexOf(')', match.Index);
                    string call = end >= 0 ? source[match.Index..(end + 1)] : match.Value;
                    if (!remainingExceptions.Remove((relative, call))) violations.Add(relative + ": " + call);
                }
                foreach (Match match in indirectImports.Matches(source))
                    violations.Add(relative + ": " + match.Value);
            }
        }

        Assert.True(violations.Count == 0, "Use portable map math:\n" + string.Join("\n", violations));
        Assert.Empty(remainingExceptions);
    }

    static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetDirectoryName(Path.GetDirectoryName(path))!;
}
