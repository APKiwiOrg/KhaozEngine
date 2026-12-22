"""Check pinned C++ Vulkan startup reports and the refusals they carry."""

MACHINE_FAMILY = "VulkanBackendCreationUnsupportedException"
STATE_FAMILY = "VulkanBackendCreationStateException"
PRESENT_QUEUE = "WindowPresentQueueMissing"


def require(condition, failure):
    if not condition:
        raise ValueError(failure)


def vulkan_report(report, outcome):
    require(report["schema"] == 1 and report["pin"] == "vulkan-native" and report["backend"] == "VulkanNative",
            "The report did not come from the pinned Vulkan startup")
    other = "refusal" if outcome == "started" else "started"
    require(report[other] is None and isinstance(report[outcome], dict), f"Expected Vulkan startup outcome {outcome}")
    return report[outcome]


def valid_rejected_candidates(result):
    count = result.get("candidateCount")
    names, rejections = result.get("candidateNames"), result.get("candidateRejections")
    return (type(count) is int and count > 0 and isinstance(names, list) and isinstance(rejections, list)
            and len(names) == len(rejections) == count
            and all(isinstance(value, str) and value.strip() for values in (names, rejections) for value in values))


def missing_present_queue(headless, window, adapter):
    started = vulkan_report(headless, "started")
    require(started["selectionSource"] == "EnvironmentOverride" and started["windowKind"] is None
            and started["adapter"]["name"] == adapter, "The headless witness did not open the expected adapter")

    result = vulkan_report(window, "refusal")
    require(result["family"] == STATE_FAMILY and result["reason"] == PRESENT_QUEUE,
            f"Expected {STATE_FAMILY}/{PRESENT_QUEUE}, observed {result['family']}/{result['reason']}")
    names = result.get("candidateNames")
    reasons = result.get("candidateWindowRefusals")
    require(result["windowKind"] == "X11" and result["requiredExtension"] is None,
            "The refusal did not preserve the window kind and extension identifiers")
    require(valid_rejected_candidates(result) and isinstance(reasons, list) and len(reasons) == len(names)
            and names.count(adapter) == 1, "The refusal did not preserve aligned per-adapter identifiers")
    # The selector folds distinct window causes into WindowAdaptersRejected, so one cause covers every admitted adapter.
    require(all(reason is None or reason == PRESENT_QUEUE for reason in reasons),
            "Another adapter refused the surface for a different reason than the single refusal")
    require(reasons[names.index(adapter)] == PRESENT_QUEUE,
            "The headless adapter did not refuse the specified presentation requirement")
    return result
