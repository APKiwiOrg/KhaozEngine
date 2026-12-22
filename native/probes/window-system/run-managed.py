"""Run both providers on both window hosts, each in a fresh process inside the provisioned session."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import uuid

from compare_receipts import qualify

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO / "scripts"))
from gpu_suite_stage import check_qualification
from native_host_stage import host_rid
from native_source import source_identity
from native_stage import LIBRARIES, abi_version


WINDOW_PROVIDERS = {"silk": "silk", "sdl": "native"}


def hash_file(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def run_provider(binary, root, suffix, kind, host, provider, provenance):
    path = root / f"profile-{suffix}-{provider}.json"
    log = root / f"profile-{suffix}-{provider}-app.txt"
    path.unlink(missing_ok=True)
    env = dict(os.environ, KE_GRAPHICS_BACKEND="vulkan-native", KE_VULKAN_VALIDATION="sync",
               KE_WINDOW_PROVIDER=WINDOW_PROVIDERS[host], KE_VULKAN_PIPELINE_CACHE="off", KE_VULKAN_SPIRV_CACHE="off")
    for key in ("KE_MAX_FRAMES", "KE_VULKAN_DEVICE", "KE_VULKAN_ACQUIRE", "KE_WINDOW_MONITOR"):
        env.pop(key, None)
    command = ["dotnet", str(binary), provider, kind, str(path)]
    status = "timeout"
    with log.open("wb") as stream:
        try:
            status = subprocess.run(command, env=env, stdout=stream, stderr=subprocess.STDOUT,
                                    check=False, timeout=45).returncode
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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=("X11", "Wayland", "Win32"))
    parser.add_argument("profile")
    parser.add_argument("root", type=Path)
    parser.add_argument("--smoke", type=Path)
    args = parser.parse_args()
    root = args.root.resolve()
    binary = (args.smoke or root / "wsi-managed/VulkanWindowSmoke.dll").resolve(strict=True)
    rid = host_rid()
    native_name = LIBRARIES[rid]
    staged = binary.parent / "runtimes" / rid / "native" / native_name
    native_digest = hash_file(staged)
    if native_digest != hash_file(binary.parent / native_name):
        parser.error("The staged and flat native assets disagree.")
    if args.kind == "Win32":
        icd = os.environ["KE_WSI_SWIFTSHADER_ICD" if args.profile.endswith("swiftshader") else "KE_WSI_LAVAPIPE_ICD"]
    else:
        icd = os.environ["VK_DRIVER_FILES"]
    loader = Path(os.environ["KHAOZ_NATIVE_VULKAN_LOADER"])
    manifest = Path(icd)
    driver = manifest.parent / json.loads(manifest.read_text(encoding="utf-8-sig"))["ICD"]["library_path"]
    layer = Path(os.environ["KE_WSI_VALIDATION_MANIFEST"] if args.kind == "Win32"
                 else Path(os.environ["VK_LAYER_PATH"]) / "VkLayer_khronos_validation.json")
    layer_library = layer.parent / json.loads(layer.read_text(encoding="utf-8-sig"))["layer"]["library_path"]
    artifacts = {
        "smoke": hash_file(binary), "native": native_digest, "loader": hash_file(loader),
        "icd": hash_file(driver), "icdManifest": hash_file(manifest),
        "validation": hash_file(layer_library), "validationManifest": hash_file(layer),
        "vulkanManaged": hash_file(binary.parent / "KhaozEngine.Gpu.Vulkan.dll"),
        "windowing": hash_file(binary.parent / "KhaozEngine.Windowing.dll"),
    }
    compositor = {"X11": "Xvfb", "Wayland": "Weston nested on Xvfb", "Win32": "Win32 desktop"}[args.kind]
    source = source_identity()
    provenance = {"commit": source["commit"], "nativeInputs": source["native_inputs"], "profile": args.profile,
                  "session": uuid.uuid4().hex, "os": platform.platform(), "compositor": compositor,
                  "artifacts": artifacts}
    qualification = None
    try:
        record = json.loads((root / "profile-stage.json").read_text(encoding="utf-8"))
        check_qualification(record, source, staged, rid)
        qualification = record
    except (OSError, ValueError, KeyError, TypeError) as error:
        print(f"stage unavailable for qualification: {error}", flush=True)
    expected = dict(provenance, abi=abi_version(), stage=qualification)
    (root / f"profile-{args.profile}-expected.json").write_text(json.dumps(expected, indent=2) + "\n", encoding="utf-8")

    def run(host, provider):
        suffix = args.profile if host == "silk" else f"{args.profile}-{host}"
        return run_provider(binary, root, suffix, args.kind, host, provider, provenance)

    results = qualify(run, args.profile, args.kind, expected)
    for host, failures in results.items():
        print(f"profile={args.profile} host={host} comparison={' '.join(failures) if failures else 'qualified'}", flush=True)
    return int(any(results.values()))


if __name__ == "__main__":
    raise SystemExit(main())
