using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using KhaozEngine.Gpu;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    enum DisposalPhase { Drain, ManagedResources, Gpu, Window, Complete }

    readonly int _windowOwner = Environment.CurrentManagedThreadId;
    DisposalPhase _disposalPhase;
    bool _disposing;
    ExceptionDispatchInfo? _disposalFailure;

    internal bool IsDisposed => _disposalPhase == DisposalPhase.Complete;
    bool DisposalStarted => _disposing || _disposalPhase != DisposalPhase.Drain;

    internal void ValidateDisposal()
    {
        if (UsesNativeWindow) RequireNativeOwner();
        else if (Environment.CurrentManagedThreadId != _windowOwner)
            throw new InvalidOperationException("Dispose the window on its UI owner thread.");
        if (_insideFrame)
            throw new InvalidOperationException("Call Close() from the frame callback and dispose the window after Run() returns.");
    }

    internal ExceptionDispatchInfo? PrepareForDisposal()
    {
        if (_disposing) throw new InvalidOperationException("The window is already being disposed.");
        if (IsDisposed) return null;
        // A host callback must pass the native re-entry check before the drain or any teardown.
        if (UsesNativeWindow) ReadNativeMetrics();
        if (_disposalPhase != DisposalPhase.Drain) return _disposalFailure;

        _disposing = true;
        try { _gpu?.DrainForClose(); }
        catch (Exception failure) when (failure is IGpuCloseOutcome { CloseInconclusive: true })
        {
            HideWindowDuringClose();
            throw;
        }
        catch (Exception failure) { _disposalFailure ??= ExceptionDispatchInfo.Capture(failure); }
        finally { _disposing = false; }
        _disposalPhase = DisposalPhase.ManagedResources;
        return _disposalFailure;
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        ValidateDisposal();
        if (_disposing) return;
        PrepareForDisposal();
        if (UsesNativeWindow) BeginNativeDisposal();

        Exception? closeFailure = null;
        _disposing = true;
        try
        {
            if (_disposalPhase == DisposalPhase.ManagedResources)
            {
                ReleaseManagedResources();
                _disposalPhase = DisposalPhase.Gpu;
            }
            if (_disposalPhase == DisposalPhase.Gpu)
            {
                closeFailure = CloseGpu();
                _disposalPhase = DisposalPhase.Window;
            }

            if (UsesNativeWindow) DestroyNativeWindow();
            else _window?.Dispose();
            _disposalPhase = DisposalPhase.Complete;
        }
        catch (NativeWindowException refusal) when (refusal.Reason == WindowPlatformFailureReason.WindowLeased)
        {
            // Only the GPU close returns the lease, so the next call repeats it.
            _disposalPhase = DisposalPhase.Gpu;
            HideWindowDuringClose();
            if (closeFailure is null) throw;
            throw new NativeWindowException(refusal.Reason, refusal.Message, closeFailure);
        }
        finally { _disposing = false; }

        var failure = _disposalFailure;
        _disposalFailure = null;
        failure?.Throw();
    }

    void ReleaseManagedResources()
    {
        try { if (UsesNativeWindow) DetachNativeGestures(); else _nativeGestures?.Dispose(); }
        catch (Exception failure) { _disposalFailure ??= ExceptionDispatchInfo.Capture(failure); }
        try { Interlocked.Exchange(ref _clipboardRegistration, null)?.Dispose(); }
        catch (Exception failure) { _disposalFailure ??= ExceptionDispatchInfo.Capture(failure); }
        try { _rumble?.StopAll(); } catch { }
        try { _input?.Dispose(); } catch { }
        try { _frame.DisposeSubmission(); }
        catch (Exception failure) { _disposalFailure ??= ExceptionDispatchInfo.Capture(failure); }
        try { _captureTaps?.Dispose(); } catch { }
        try { _cl?.Dispose(); } catch { }
    }

    Exception? CloseGpu()
    {
        try { _gpu?.Dispose(); }
        catch (GpuDiagnosticFailureException failure)
        {
            bool surfaceFailure = _gpu?.Backend == GpuBackendKind.VulkanNative;
            foreach (var item in failure.Failures)
            {
                if (item.Error is not IGpuCloseOutcome outcome) continue;
                surfaceFailure = true;
                if (!outcome.CloseInconclusive) continue;
                HideWindowDuringClose();
                ExceptionDispatchInfo.Throw(item.Error);
            }
            if (surfaceFailure)
                _disposalFailure ??= ExceptionDispatchInfo.Capture(failure);
            return failure;
        }
        catch (Exception failure) { return failure; }
        return null;
    }

    void HideWindowDuringClose()
    {
        try
        {
            if (UsesNativeWindow) HideNativeWindow();
            else if (_window is not null) HideSilkWindow();
        }
        catch { }
    }
}
