#!/usr/bin/env python3
"""Qualify the startup boundary on the target host, using a fresh process per probe."""

import argparse
import json
import os
from pathlib import Path
import subprocess


VULKAN = {"KE_GRAPHICS_BACKEND": "vulkan-native", "KE_VULKAN_VALIDATION": "off"}
MACHINE_FAMILY = "VulkanBackendCreationUnsupportedException"
STATE_FAMILY = "VulkanBackendCreationStateException"
PRESENTATION_REASONS = {
    "WindowSwapchainExtensionMissing": "VK_KHR_swapchain",
    "WindowPresentQueueMissing": None,
    "WindowPresentCompletionUnavailable": None,
}


def require(condition, failure):
    if not condition:
        raise ValueError(failure)


def launch(args, filename, mode, environment, expected_exit):
    report_path = args.receipts / filename
    result = subprocess.run([*args.consumer, mode, str(report_path)], env=os.environ | environment,
                            check=False, timeout=120)
    require(result.returncode == expected_exit, f"{filename} exited {result.returncode}, expected {expected_exit}")
    return json.loads(report_path.read_text(encoding="utf-8"))


def vulkan_report(report, outcome):
    require(report["schema"] == 1 and report["pin"] == "vulkan-native" and report["backend"] == "VulkanNative",
            "The report did not come from the pinned Vulkan startup")
    other = "refusal" if outcome == "started" else "started"
    require(report[other] is None and isinstance(report[outcome], dict), f"Expected Vulkan startup outcome {outcome}")
    return report[outcome]


def refusal(report, family, reason):
    result = vulkan_report(report, "refusal")
    require(result["family"] == family and result["reason"] == reason,
            f"Expected {family}/{reason}, observed {result['family']}/{result['reason']}")
    return result


def unsupported_rid(args):
    report = launch(args, "unsupported-rid.json", "headless", VULKAN, 2)
    outer = refusal(report, MACHINE_FAMILY, "NativeLibraryUnavailable")
    cause = outer["cause"]
    evidence = ("linux-musl-x64", args.abi, None)
    require((outer["runtimeIdentifier"], outer["expectedAbi"], outer["actualAbi"]) == evidence,
            "The Vulkan wrapper did not preserve the unsupported RID and ABI identifiers")
    require(cause["family"] == "NativeLibraryUnavailableException" and cause["reason"] == "UnsupportedRid"
            and (cause["runtimeIdentifier"], cause["expectedAbi"], cause["actualAbi"]) == evidence,
            "The underlying native admission did not report the real musl RID")


def valid_rejected_candidates(result):
    count = result.get("candidateCount")
    names, rejections = result.get("candidateNames"), result.get("candidateRejections")
    return (type(count) is int and count > 0 and isinstance(names, list) and isinstance(rejections, list)
            and len(names) == len(rejections) == count
            and all(isinstance(value, str) and value.strip() for values in (names, rejections) for value in values))


def d3d11_only(args):
    overrides = ("KHAOZ_NATIVE_VULKAN_LOADER", "VK_DRIVER_FILES", "VK_ICD_FILENAMES", "VK_ADD_DRIVER_FILES")
    require(not any(os.environ.get(name) for name in overrides), "The D3D11-only session requires system Vulkan discovery")
    control = launch(args, "warp.json", "d3d11-warp",
                     {"KE_GRAPHICS_BACKEND": "direct3d11-native", "KE_D3D11_ADAPTER": "warp"}, 0)
    require(control["software"] is True and bool(control["adapter"]), "The WARP control lacks adapter evidence")
    report = launch(args, "d3d11-only-vulkan.json", "headless", VULKAN, 2)
    if args.missing_requirement is not None:
        result = refusal(report, MACHINE_FAMILY, "MachineUnsupported")
        require(result["probe"] == "GpuBackendSelector.IsBackendSupported"
                and result["missingRequirement"] == args.missing_requirement
                and result["driverPackage"] is None and result["loaderExceptionType"] is None,
                "The Windows Vulkan refusal did not preserve the expected loader or driver requirement")
    elif args.no_physical_devices:
        result = refusal(report, STATE_FAMILY, "PhysicalDevicesMissing")
        require(result["physicalDeviceCount"] == 0, "The Windows session did not enumerate zero Vulkan devices")
    else:
        result = refusal(report, STATE_FAMILY, "EligibleDeviceMissing")
        require(valid_rejected_candidates(result) and sorted(result["candidateNames"]) == sorted(args.rejected_adapter),
                "The Windows refusal lost the rejected Vulkan adapters")


def vulkan_window(args):
    environment = {"KE_GRAPHICS_BACKEND": "vulkan-native", "KE_WINDOW_PROVIDER": "silk"}
    if args.validation is not None:
        environment["KE_VULKAN_VALIDATION"] = args.validation
    validation = args.validation or os.environ.get("KE_VULKAN_VALIDATION", "off")
    expects_layer = validation.strip().lower() not in ("", "0", "false", "no", "off")
    started = vulkan_report(launch(args, "vulkan-window.json", "window", environment, 0), "started")
    require(started["selectionSource"] == "EnvironmentOverride" and started["windowKind"] == args.window_kind
            and started["provider"]["type"].endswith(".CppVulkanProvider")
            and started["device"]["type"].endswith(".CppGpuWindowDevice")
            and started["adapter"]["nativeBackend"] == "VulkanNative"
            and started["adapter"]["vulkan"]["presentation"] is not None,
            "The Vulkan window did not open the registered candidate and report its actual presentation device")
    evidence = started.get("validation")
    require(isinstance(evidence, dict) and evidence.get("apiArmed") is expects_layer
            and type(evidence.get("errorCount")) is int and evidence["errorCount"] == 0,
            f"The Vulkan window did not report the {validation} validation profile with zero errors")


def presentation(args):
    environment = VULKAN | {"KE_WINDOW_PROVIDER": "silk"}
    headless = launch(args, "presentation-headless.json", "headless", environment, 0)
    window = launch(args, "presentation-refused.json", "window", environment, 2)
    check_presentation(headless, window, args.adapter, args.window_kind, args.reason)


def check_presentation(headless, window, adapter, kind, expected):
    started = vulkan_report(headless, "started")
    require(started["selectionSource"] == "EnvironmentOverride" and started["windowKind"] is None
            and started["adapter"]["name"] == adapter, "The headless witness did not open the expected adapter")

    result = refusal(window, STATE_FAMILY, expected)
    names = result.get("candidateNames")
    reasons = result.get("candidateWindowRefusals")
    require(result["windowKind"] == kind and result["requiredExtension"] == PRESENTATION_REASONS[expected],
            "The refusal did not preserve the window kind and extension identifiers")
    require(valid_rejected_candidates(result) and isinstance(reasons, list) and len(reasons) == len(names)
            and all(reason is None or (isinstance(reason, str) and reason.strip()) for reason in reasons)
            and names.count(adapter) == 1, "The refusal did not preserve aligned per-adapter identifiers")
    # The selector folds distinct window causes into WindowAdaptersRejected, so one cause covers every admitted adapter.
    require(all(reason is None or reason == expected for reason in reasons),
            "Another adapter refused the surface for a different reason than the single refusal")
    require(reasons[names.index(adapter)] == expected,
            "The headless adapter did not refuse the specified presentation requirement")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    cases = parser.add_subparsers(required=True)
    unsupported = cases.add_parser("unsupported-rid")
    unsupported.add_argument("--abi", type=int, required=True)
    unsupported.set_defaults(check=unsupported_rid)
    warp = cases.add_parser("d3d11-only")
    cause = warp.add_mutually_exclusive_group(required=True)
    cause.add_argument("--missing-requirement")
    cause.add_argument("--no-physical-devices", action="store_true")
    cause.add_argument("--rejected-adapter", action="append")
    warp.set_defaults(check=d3d11_only)
    opened = cases.add_parser("vulkan-window")
    opened.add_argument("--window-kind", choices=("Win32", "X11", "Wayland"), required=True)
    opened.add_argument("--validation", choices=("off", "on", "strict", "sync"), help="Defaults to KE_VULKAN_VALIDATION")
    opened.set_defaults(check=vulkan_window)
    window = cases.add_parser("presentation")
    window.add_argument("--window-kind", choices=("Win32", "X11", "Wayland"), required=True)
    window.add_argument("--reason", choices=PRESENTATION_REASONS, required=True)
    window.add_argument("--adapter", required=True)
    window.set_defaults(check=presentation)
    for case in (unsupported, warp, window, opened):
        case.add_argument("--receipts", type=Path, required=True)
        case.add_argument("consumer", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    if args.consumer[:1] == ["--"]:
        args.consumer.pop(0)
    if not args.consumer:
        parser.error("Supply the consumer command after --")
    try:
        args.receipts.mkdir()
        args.check(args)
    except (ValueError, OSError, KeyError, TypeError, subprocess.TimeoutExpired) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
