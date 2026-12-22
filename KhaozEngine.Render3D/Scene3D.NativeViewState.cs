using System;
using System.Numerics;
using KhaozEngine.Diagnostics;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    /// <summary>What capturing or recording a native view writes on the scene and its camera, so a view that fails leaves both untouched.</summary>
    readonly struct NativeViewState
    {
        readonly IRenderOriginAware? _originCamera, _lastOriginCamera;
        readonly Vector3 _origin;
        readonly float _aspect, _displayOverInternal;
        readonly FrameView _view;
        readonly bool _latched, _temporalActive, _resolves, _resolveThisRender, _internalChainKept, _hasDisplayArea;
        readonly int _phaseCount, _displayWidth, _displayHeight;
        readonly SceneDebugView _debugView;

        internal NativeViewState(Scene3D scene, IIsoCamera3D? camera)
        {
            _originCamera = camera as IRenderOriginAware;
            _origin = _originCamera?.RenderOrigin ?? default;
            _lastOriginCamera = scene._lastOriginCamera;
            _aspect = scene.Camera.AspectRatio;
            _view = scene._currentFrameView;
            _latched = scene._frameViewLatchedThisFrame;
            _temporalActive = scene._frameTemporalActive;
            _phaseCount = scene._framePhaseCount;
            _displayOverInternal = scene._frameDisplayOverInternal;
            _debugView = scene._frameDebugView;
            _resolves = scene._frameResolves;
            _resolveThisRender = scene._resolveThisRender;
            _internalChainKept = scene._internalChainKept;
            _displayWidth = scene._latchedDisplayWidth;
            _displayHeight = scene._latchedDisplayHeight;
            _hasDisplayArea = scene._frameHasDisplayArea;
        }

        internal void ReturnOrigin(Scene3D scene)
        {
            scene._lastOriginCamera = _lastOriginCamera;
            if (_originCamera is not null) _originCamera.RenderOrigin = _origin;
        }

        internal void Restore(Scene3D scene)
        {
            scene.Camera.AspectRatio = _aspect;
            scene._currentFrameView = _view;
            scene._frameViewLatchedThisFrame = _latched;
            scene._frameTemporalActive = _temporalActive;
            scene._framePhaseCount = _phaseCount;
            scene._frameDisplayOverInternal = _displayOverInternal;
            scene._frameDebugView = _debugView;
            scene._frameResolves = _resolves;
            scene._resolveThisRender = _resolveThisRender;
            scene._internalChainKept = _internalChainKept;
            scene._latchedDisplayWidth = _displayWidth;
            scene._latchedDisplayHeight = _displayHeight;
            scene._frameHasDisplayArea = _hasDisplayArea;
            scene._lastOriginCamera = _lastOriginCamera;
            if (_originCamera is null) return;
            try
            {
                _originCamera.RenderOrigin = _origin;
            }
            catch (Exception failure)
            {
                // The caller must see the failure that started this rollback, not the camera's second one.
                ReportOriginRestore(failure);
            }
        }

        static void ReportOriginRestore(Exception failure)
        {
            try
            {
                Log.For<Scene3D>().Error("Could not restore a camera's render origin after a failed native view.", failure);
            }
            catch
            {
                // A caller-supplied clock can throw while reporting.
            }
        }
    }
}
