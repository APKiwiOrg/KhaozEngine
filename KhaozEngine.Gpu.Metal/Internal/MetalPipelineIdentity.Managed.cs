using System;

namespace KhaozEngine.Gpu.Metal.Internal;

internal static partial class MetalPipelineIdentity
{
    internal static string Layout(MetalResourceLayout[] layouts)
        => LayoutDescriptions(Array.ConvertAll(layouts, layout => layout.Description));

    internal static string Graphics(MetalGraphicsPipelinePlan plan, string layout)
        => Graphics(plan.Shaders.Evidence, layout, new(plan.Streams, plan.Attributes, plan.State,
            plan.ColourAttachments, plan.DepthFormat, plan.StencilFormat, plan.SampleCount));
}
