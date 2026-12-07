using System;

namespace KhaozEngine.Gpu.Vulkan.Internal;

internal sealed class VulkanCloseSequence
{
    internal (string Call, Exception Error)? Failure { get; private set; }

    internal void Record(string call, Exception error) => Failure ??= (call, error);

    internal void Release(string call, Action release)
    {
        try { release(); }
        catch (Exception error) { Record(call, error); }
    }

    internal static bool Release<T>(VulkanCloseSequence? close, string call, Action<T> release, T child)
    {
        try
        {
            release(child);
            return true;
        }
        catch (Exception error) when (close is not null)
        {
            close.Record(call, error);
            return false;
        }
    }

    internal static void BestEffort(Action action)
    {
        try { action(); }
        catch (Exception) { }
    }
}
