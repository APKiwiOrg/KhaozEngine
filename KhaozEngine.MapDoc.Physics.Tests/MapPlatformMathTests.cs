using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Physics;
using KhaozEngine.MapDoc.Render3D;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

public sealed class MapPlatformMathTests
{
    [Fact]
    public void MapTerrainAndPropAssemblies_UsePortableMathExceptForDeclaredMembers()
    {
        var allowed = new HashSet<(string Assembly, string Type, string Method)>
        {
            ("KhaozEngine.MapDoc.Physics", "System.Math", "Atan2"), // Portable math has no atan2 yet.
            ("KhaozEngine.MapDoc.Render3D", "System.Numerics.Matrix4x4", "CreatePerspectiveFieldOfView"), // Snapshot camera projection is outside portable map geometry.
            ("KhaozEngine.TileWorld.Render3D", "System.MathF", "Atan2"), // The direction a snapshot camera looks, no prop.
            ("KhaozEngine.TileWorld.Render3D", "System.MathF", "Asin"), // As above.
        };
        var violations = new List<string>();
        foreach (Assembly assembly in new[] { typeof(MapResolver).Assembly, typeof(MapCaptureDependencies).Assembly, typeof(MapBackendPoseAdapter).Assembly,
            typeof(KhaozEngine.Terrain.GroundCoverDistribution).Assembly, typeof(KhaozEngine.Terrain.PropRenderer).Assembly,
            typeof(KhaozEngine.TileWorld.TileWorldView).Assembly })
        {
            using var stream = File.OpenRead(assembly.Location);
            using var pe = new PEReader(stream);
            MetadataReader metadata = pe.GetMetadataReader();
            string assemblyName = metadata.GetString(metadata.GetAssemblyDefinition().Name);
            foreach (MemberReferenceHandle handle in metadata.MemberReferences)
            {
                MemberReference member = metadata.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference || member.GetKind() != MemberReferenceKind.Method)
                    continue;

                TypeReference declaringType = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                string type = metadata.GetString(declaringType.Namespace) + "." + metadata.GetString(declaringType.Name);
                string method = metadata.GetString(member.Name);
                if (IsPlatformMath(type, method) && !allowed.Remove((assemblyName, type, method)))
                    violations.Add($"{assemblyName} references {type}.{method}");
            }
        }

        foreach (var (assembly, type, method) in allowed)
            violations.Add($"{assembly} has an unused allowance for {type}.{method}");
        Assert.True(violations.Count == 0, "Use portable math and remove unused allowances:\n" + string.Join("\n", violations));
    }

    static bool IsPlatformMath(string type, string method) => type switch
    {
        "System.Math" or "System.MathF" or "System.Double" or "System.Single" => IsRestrictedMathMethod(method),
        "System.Numerics.Vector" or "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4" => IsRestrictedMathMethod(method),
        "System.Numerics.Complex" => IsRestrictedMathMethod(method) || method is "FromPolarCoordinates" or "get_Phase",
        "System.Numerics.BigInteger" => method is "Log" or "Log10",
        "System.Numerics.Quaternion" => method is "CreateFromAxisAngle" or "CreateFromYawPitchRoll" or "Slerp",
        "System.Numerics.Matrix3x2" => method is "CreateRotation" or "CreateSkew",
        "System.Numerics.Matrix4x4" => method.StartsWith("CreateRotation", StringComparison.Ordinal)
            || method is "CreateFromAxisAngle" or "CreateFromYawPitchRoll" or "CreatePerspectiveFieldOfView" or "CreatePerspectiveFieldOfViewLeftHanded",
        _ => false,
    };

    static bool IsRestrictedMathMethod(string method) => method is
        "Acos" or "AcosPi" or "Acosh" or "Asin" or "AsinPi" or "Asinh" or "Atan" or "AtanPi" or "Atan2" or "Atan2Pi" or "Atanh"
        or "Cos" or "CosPi" or "Cosh" or "Sin" or "SinPi" or "SinCos" or "SinCosPi" or "Sinh" or "Tan" or "TanPi" or "Tanh"
        or "Exp" or "ExpM1" or "Exp2" or "Exp2M1" or "Exp10" or "Exp10M1" or "Log" or "LogP1" or "Log2" or "Log2P1" or "Log10" or "Log10P1"
        or "Pow" or "Cbrt" or "RootN";
}
