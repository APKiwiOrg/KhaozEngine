using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>Checks the archived atmosphere shader source.</summary>
    public sealed class ShaderSourceValidationTests
    {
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
