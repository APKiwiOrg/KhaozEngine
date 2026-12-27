using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    void RefuseNestedUpload(string attempted)
    {
        if (GpuRecording.OpenOwner(_gd) is { } owner)
            throw new GpuNestedRecordingException(GpuNestedRecordingRefusal.RecordingAlreadyOpen,
                GpuNestedRecordingException.BuildMessage(owner, attempted))
            { Owner = owner, Attempted = attempted };
    }
}
