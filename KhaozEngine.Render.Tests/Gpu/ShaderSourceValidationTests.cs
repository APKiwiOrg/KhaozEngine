using System.IO;
using System.Text.RegularExpressions;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks shader source contracts.</summary>
    public sealed class ShaderSourceValidationTests
    {
        [Fact]
        public void WaterFootprintsDoNotUseScreenDerivatives()
        {
            string path = Path.Combine(RuntimePackageProject.RepoRoot(), "KhaozEngine.Render3D", "Shaders", "khaoz", "waterfragment.slang");
            string source = Regex.Replace(File.ReadAllText(path), @"//[^\r\n]*|/\*[\s\S]*?\*/", " ");
            Assert.DoesNotMatch(@"\b(?:fwidth|ddx|ddy)(?:_fine|_coarse)?\s*\(", source);
        }

        [Fact]
        public void LegacyAtmosphereSolarClippingMirrorsCpuHorizonCosine()
        {
            Assert.Contains("float planetRatio = Atmo.Planet.x / cameraRadius;", ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.Contains("float horizonCosine = -sqrt(max(0.0, 1.0 - planetRatio * planetRatio));",
                ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.Contains("edge <= 0.0 || d.y <= horizonCosine", ShaderSources.AtmosphereSkyConsumersGlsl);
            Assert.DoesNotContain("AtmoPlanetOccludes", ShaderSources.AtmosphereSkyConsumersGlsl);
        }
    }
}
