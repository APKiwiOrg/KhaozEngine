using System;
using System.Runtime;
using System.Text;

namespace KhaozEngine.Tests;

/// <summary>Splits a measured run of frames into named steps, so a failed zero says where the bytes fell.</summary>
internal sealed class FrameStepReadout(params string[] steps)
{
    readonly long[] _bytes = new long[steps.Length];
    long _frameStart, _stepStart, _threadMethodsAtStart, _processMethodsAtStart, _threadMethods, _processMethods;
    int _frames, _step, _allocatingStep, _firstFrame = -1, _firstStep;

    internal void Restart()
    {
        Array.Clear(_bytes);
        _frames = 0;
        _firstFrame = -1;
    }

    internal void BeginFrame()
    {
        _step = 0;
        _allocatingStep = -1;
        _threadMethodsAtStart = JitInfo.GetCompiledMethodCount(currentThread: true);
        _processMethodsAtStart = JitInfo.GetCompiledMethodCount();
        _frameStart = _stepStart = GC.GetAllocatedBytesForCurrentThread();
    }

    internal void EndStep()
    {
        long now = GC.GetAllocatedBytesForCurrentThread();
        if (now != _stepStart)
        {
            _bytes[_step] += now - _stepStart;
            if (_allocatingStep < 0) _allocatingStep = _step;
        }
        _stepStart = now;
        _step++;
    }

    internal void EndFrame()
    {
        if (_firstFrame < 0 && GC.GetAllocatedBytesForCurrentThread() != _frameStart)
        {
            _firstFrame = _frames;
            _firstStep = _allocatingStep;
            _threadMethods = JitInfo.GetCompiledMethodCount(currentThread: true) - _threadMethodsAtStart;
            _processMethods = JitInfo.GetCompiledMethodCount() - _processMethodsAtStart;
        }
        _frames++;
    }

    internal string Describe(long windowBytes)
    {
        var text = new StringBuilder("bytes per step:");
        long inSteps = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            inSteps += _bytes[i];
            text.Append(' ').Append(steps[i]).Append(' ').Append(_bytes[i]).Append(',');
        }
        text.Append(" outside the steps ").Append(windowBytes - inSteps).Append(". ");
        if (_firstFrame < 0) return text.Append("No frame allocated.").ToString();
        return text.Append("First allocating frame: ").Append(_firstFrame + 1).Append(" of ").Append(_frames)
            .Append(", in ").Append(_firstStep < 0 ? "no step" : steps[_firstStep])
            .Append(". Methods compiled during it: ").Append(_threadMethods).Append(" on this thread, ")
            .Append(_processMethods).Append(" in the process.").ToString();
    }
}
