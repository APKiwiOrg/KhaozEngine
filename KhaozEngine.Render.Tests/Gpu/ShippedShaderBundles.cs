using System;
using System.Reflection;
using KhaozEngine.Gpu;
using KhaozEngine.Render2D;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>The engine assemblies that embed a shader bundle, written out so a new one is added deliberately.</summary>
    internal static class ShippedShaderBundles
    {
        internal static readonly string[] Names = ["KhaozEngine.Gpu", "KhaozEngine.Render2D"];

        /// <summary>The assembly a roster name stands for, refusing a name the roster does not hold.</summary>
        internal static Assembly For(string name) => name switch
        {
            "KhaozEngine.Gpu" => typeof(GpuScaledCopy).Assembly,
            "KhaozEngine.Render2D" => typeof(SpriteBatch).Assembly,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No shipped bundle has this assembly name."),
        };
    }
}
