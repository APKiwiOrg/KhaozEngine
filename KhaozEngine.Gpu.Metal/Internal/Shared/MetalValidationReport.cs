using KhaozEngine.Diagnostics;

namespace KhaozEngine.Gpu.Metal.Internal;

/// <summary>Logs what KE_METAL_VALIDATION asked for and what the process really armed.</summary>
internal static class MetalValidationReport
{
    internal static void ReportRequest(ILogger log, in MetalValidationArming arming)
    {
        if (arming.UnrecognizedValue is not null)
            log.Warn(MetalValidation.UnrecognizedWarning(arming.UnrecognizedValue));
        if (arming.DebugLayerSetInProcessOnly)
            log.Warn(MetalValidation.SetInProcessWarning(MetalValidation.DebugLayerVar));
        if (arming.ShaderValidationSetInProcessOnly)
            log.Warn(MetalValidation.SetInProcessWarning(MetalValidation.ShaderValidationVar));
        if (arming.RequestedRequirementsMissing)
        {
            log.Warn(MetalValidation.NotArmedWarning(
                arming.Requested, arming.DebugLayerArmed, arming.ShaderValidationArmed));
        }
    }

    internal static void ReportDeviceClass(ILogger log, in MetalValidationArming arming, string className)
    {
        if (arming.Armed == MetalValidationMode.Off) return;

        log.Info(MetalValidation.ActiveDescription(
            arming.DebugLayerArmed, arming.ShaderValidationArmed, className));
        if (MetalValidation.DisagreesWithArming(arming.DebugLayerArmed, arming.ShaderValidationArmed, className))
        {
            log.Warn(MetalValidation.ArmedButWrongDeviceClassWarning(
                arming.DebugLayerArmed, arming.ShaderValidationArmed, className));
        }
    }
}
