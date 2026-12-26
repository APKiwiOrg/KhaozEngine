"""Run both providers on both window hosts, each in a fresh process inside the provisioned session."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import sys
import uuid

from app_process import application_env, run_app
from compare_receipts import HOSTS, qualify
from scene_receipts import RENDERERS, compare as compare_scenes

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(REPO / "scripts"))
from gpu_suite_stage import check_qualification
from native_host_stage import host_rid
from native_source import source_identity
from native_stage import LIBRARIES, abi_version
from packed_gpu_window import WINDOW_HOSTS, host_suffix

SCENE_SECONDS = {"win32-swiftshader": 300}


def hash_file(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def run_provider(binary, root, profile, kind, host, provider, provenance):
    name = f"profile-{profile}{host_suffix(host)}-{provider}"
    return run_app(binary, root / f"{name}.json", [provider, kind], application_env(WINDOW_HOSTS[host]), provenance)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", choices=("X11", "Wayland", "Win32"))
    parser.add_argument("profile")
    parser.add_argument("root", type=Path)
    parser.add_argument("--smoke", type=Path)
    parser.add_argument("--scene", action="store_true")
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
    prefix = f"profile-{'scene-' if args.scene else ''}{args.profile}"
    (root / f"{prefix}-expected.json").write_text(json.dumps(expected, indent=2) + "\n", encoding="utf-8")

    if args.scene:
        for host in HOSTS:
            for renderer in RENDERERS:
                run_app(binary, root / f"{prefix}-{host}-{renderer}.json",
                        ["cpp", args.kind, "--scene", renderer], application_env(WINDOW_HOSTS[host]),
                        provenance, timeout=SCENE_SECONDS.get(args.profile, 90))
        result = compare_scenes(root, args.profile, args.kind, expected)
        (root / f"{prefix}-comparison.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        for entry in result["comparisons"]:
            print(f"profile={args.profile} {entry['pair']} frame={entry['index']} "
                  f"max={entry['maxChannelDifference']}/255 pixels-above-one={entry['pixelsAboveOne']}", flush=True)
        for failure in result["failures"]:
            print(f"profile={args.profile} scene={failure}", flush=True)
        return int(bool(result["failures"]))

    def run(host, provider):
        return run_provider(binary, root, args.profile, args.kind, host, provider, provenance)

    results = qualify(run, args.profile, args.kind, expected)
    for host, failures in results.items():
        print(f"profile={args.profile} host={host} comparison={' '.join(failures) if failures else 'qualified'}", flush=True)
    return int(any(results.values()))


if __name__ == "__main__":
    raise SystemExit(main())
