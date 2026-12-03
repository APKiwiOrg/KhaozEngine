using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>The engine assemblies that embed a shader bundle, written out so a new one is added deliberately.</summary>
    internal static class ShippedShaderBundles
    {
        internal static readonly string[] Names = ["KhaozEngine.Gpu", "KhaozEngine.Render2D", "KhaozEngine.Render3D"];

        internal static IEnumerable<(string Assembly, GpuShaderProgram Program)> GraphicsEntries()
            => Names.SelectMany(name => GpuShaderBundle.FromAssembly(For(name)).Programs.Select(program => (name, program)));

        internal static IEnumerable<(string Assembly, GpuComputeProgram Program)> ComputeEntries()
            => Names.SelectMany(name => GpuShaderBundle.FromAssembly(For(name)).ComputePrograms.Select(program => (name, program)));

        public static TheoryData<string, string, string> ComputeCases
        {
            get
            {
                var cases = new TheoryData<string, string, string>();
                foreach (var (assembly, program) in ComputeEntries())
                    cases.Add(assembly, program.Id, program.Variant);
                return cases;
            }
        }

        /// <summary>The assembly a roster name stands for, refusing a name the roster does not hold.</summary>
        internal static Assembly For(string name) => name switch
        {
            "KhaozEngine.Gpu" => typeof(GpuScaledCopy).Assembly,
            "KhaozEngine.Render2D" => typeof(SpriteBatch).Assembly,
            "KhaozEngine.Render3D" => typeof(Render3DShaderBundle).Assembly,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No shipped bundle has this assembly name."),
        };
    }
}
