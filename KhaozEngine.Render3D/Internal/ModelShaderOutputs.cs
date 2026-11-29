using System.Globalization;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal readonly record struct ModelShaderOutputs(bool Motion, int VisibilitySlot, int AmbientSlot, string Variant)
{
    internal static ModelShaderOutputs From(in GpuOutputDescription outputs)
    {
        bool motion = MotionMath.IsTemporal(outputs);
        int visibility = ShadowVisibilityTargets.HasVisibility(outputs) ? ShadowVisibilityTargets.Attachment(motion) : -1;
        int ambient = AmbientDiffuseTarget.IsAttached(outputs) ? outputs.Colour.Length - 1 : -1;
        var culture = CultureInfo.InvariantCulture;
        string variant = (visibility, ambient) switch
        {
            (>= 0, >= 0) => string.Create(culture, $"visibility{visibility}-ambient{ambient}"),
            (>= 0, _) => string.Create(culture, $"visibility{visibility}"),
            (_, >= 0) => string.Create(culture, $"ambient{ambient}"),
            _ => "",
        };
        return new(motion, visibility, ambient, variant);
    }
}
