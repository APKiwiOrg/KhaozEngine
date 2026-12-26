"""Run one AppWindow smoke process and keep the receipt it wrote."""

import json
import os
import subprocess


def application_env(window_provider, **values):
    env = dict(os.environ, KE_GRAPHICS_BACKEND="vulkan-native", KE_VULKAN_VALIDATION="sync",
               KE_WINDOW_PROVIDER=window_provider, KE_VULKAN_PIPELINE_CACHE="off", KE_VULKAN_SPIRV_CACHE="off")
    for key in ("KE_MAX_FRAMES", "KE_VULKAN_DEVICE", "KE_VULKAN_ACQUIRE", "KE_WINDOW_MONITOR"):
        env.pop(key, None)
    return dict(env, **values)


def run_app(binary, path, arguments, env, provenance, *, timeout=45):
    """Run `binary` with a provider, a window kind and any flags, and complete the receipt it leaves at `path`."""
    provider, kind, *flags = arguments
    log = path.with_name(f"{path.stem}-app.txt")
    path.unlink(missing_ok=True)
    status = "timeout"
    with log.open("wb") as stream:
        try:
            status = subprocess.run(["dotnet", str(binary), provider, kind, str(path), *flags], env=env, stdout=stream,
                                    stderr=subprocess.STDOUT, check=False, timeout=timeout).returncode
        except subprocess.TimeoutExpired:
            pass
        except OSError as error:
            status = "launch-error"
            stream.write(str(error).encode("utf-8"))
    read_receipt = True
    try:
        receipt = json.loads(path.read_text(encoding="utf-8"))
        if not isinstance(receipt, dict):
            raise ValueError("Expected an object receipt.")
    except (OSError, ValueError):
        receipt = {"provider": provider}
        read_receipt = False
    if (status != 0 or not read_receipt) and not receipt.get("error"):
        launches = [line.removeprefix("operation=") for line in log.read_text(errors="replace").splitlines()
                    if line.startswith("operation=")]
        receipt["error"] = {"operation": launches[-1] if launches else "open",
                            "type": "process-exit" if read_receipt else "missing-receipt"}
    receipt.update(provenance, processExit=status)
    path.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    return receipt
