"""Synthetic measured draws and close transitions for the private observation boundary."""

import hashlib

ASSEMBLIES = ("MetalWindowSmoke", "KhaozEngine.Diagnostics", "KhaozEngine.Gpu", "KhaozEngine.Gpu.Metal",
              "KhaozEngine.Native", "KhaozEngine.Windowing")


def callback(number, called=True, time=0):
    handler = dict(sampled=int(called), sampledAt=1.1 if called else 0, occlusionState=0, occlusionVisible=0,
                   hasScreen=0, displayId=0, appActive=0, keyWindow=0, windowVisible=0)
    return dict(called=int(called), reportedDrawable=number if called else 0, presentedTime=time,
                handlerObservedAt=1.3 if called else 0, handlerOnMainThread=0, atHandler=handler)


def measured(phase, serial, points, scale, rgba, candidate):
    width, height = (p * scale for p in points)
    host = dict(pointWidth=points[0], pointHeight=points[1], scale=scale, layerWidth=width, layerHeight=height,
                visible=1, viewLive=1, layerAttached=1, closeStarted=0)
    drawable = dict(callback(serial, time=1.2), serial=serial, drawable=serial, width=width, height=height,
                    held=0, completed=0, drainReleased=0, alive=0)
    capture = dict(phase=phase, width=width, height=height, order="BGRA", rgba=rgba, uniform=True, vsync=True,
                   rowPitch=4 * width, digest=hashlib.sha256(bytes.fromhex(rgba) * width * height).hexdigest())
    return dict(phase=phase, acquisitionSequence=serial, candidateFrameSequence=serial if candidate else None,
                framebufferWidth=width, framebufferHeight=height, host=host, drawable=drawable, capture=capture)


def close_events(host, candidate, deferred):
    held = dict(callback(5, False), drawable=5, serial=8, held=1, completed=0, drainReleased=0, alive=1,
                width=host["layerWidth"], height=host["layerHeight"])
    first = dict(attempt="admitted-present", drawable=held, host=host.copy())
    hidden = dict(host, visible=0)
    closed = dict(hidden, closeStarted=1, layerAttached=int(not candidate))
    dispose = dict(attempt="owner-dispose", admissionClosed=True)
    done = dict(held, completed=1, alive=int(deferred)) | callback(5, not deferred)
    if candidate:
        return [first, dict(dispose, outcome="CloseInconclusive", nativeOperation="MTLCommandBuffer.presentCompletion",
                            drawable=held.copy(), host=hidden.copy()),
                dict(attempt="retired", drawable=done, host=hidden),
                dict(attempt="owner-retry", outcome="definitive", attempts=1, host=closed)]
    drain = dict(before=host.copy(), after=host.copy(), outstanding=1, queueCompleted=1, drawable=5, serial=8,
                 atDrainEnd=dict(done, drainReleased=1))
    return [first, dict(dispose, outcome="definitive", host=closed),
            dict(attempt="control-retirement", outcome="unqualified" if deferred else "qualified", drain=drain)]


def observation(scenario, image, provider="cpp", *, host="silk", commit="a" * 40, deferred=False, moved=False):
    resize, candidate = scenario == "retina-resize", provider == "cpp"
    frames = [measured("first-visible" if resize else "before-close", 2, (320, 240), 2, "ff0000ff", candidate)]
    if not deferred:
        frames.append(measured("resized" if resize else "after-reopen", 3 if resize else 2,
                               (512, 352) if resize else (320, 240), 2, "00ff00ff", candidate))
    if moved:
        frames.append(measured("backing-scale-changed", 4, (512, 352), 1, "0000ffff", candidate))
    gate = dict(occlusionVisible=1, windowVisible=1, hasScreen=1, appActive=1, keyWindow=1)
    settles = [dict(phase=row["phase"], visibilityGateSample=gate, handlerWaitExpired=False,
                    drawable=dict(callback(0), serial=1, drawable=0, held=0, completed=0, drainReleased=0, alive=0,
                                  atPresent=dict(sampled=1))) for row in frames[:1 if resize else 2]]
    return dict(os="macOS 15.0", gpu="Apple M2", provider=provider, actualProvider=provider, scenario=scenario,
                windowHost=host, windowRoute="platform-window" if host == "sdl" and candidate else "borrowed-handles",
                passed=not deferred, stage="control-retirement" if deferred else "complete",
                error="late" if deferred else None, diagnosticCloseError=None, debugDevice=True,
                deviceClass="MTLDebugDevice", loadedNative=image,
                assemblies={name: dict(commit=commit, sha256=hashlib.sha256(name.encode()).hexdigest()) for name in ASSEMBLIES},
                frames=frames, settles=settles, lastObservedDrawable=frames[-1]["drawable"].copy(),
                close=[] if resize else close_events(frames[0]["host"], candidate, deferred),
                backingTransition=("observed" if moved else "no-display-with-a-different-backing-scale") if resize else None)
