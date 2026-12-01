"""Check the Vulkan loader's instance, device and messenger lifetime events."""

SUITE, SUPPORT_PROBE, VALIDATION_FIXTURE, EXPECTED_VALIDATION_ERROR = range(4)
MODES = {"strict": 2, "sync": 3}


class Lifecycle:
    def __init__(self, validation):
        self.mode = MODES[validation]
        self.instances = []
        self.live_instances = {}
        self.physicals = {}
        self.devices = {}
        self.messengers = {}
        self.teardowns = {}
        self.issues = set()

    def record(self, row):
        kind = row["kind"]
        if kind == "instance":
            self.open_instance(row)
        elif kind == "physical":
            instance = self.live_instances[row["instance"]]
            physical = row["physical"]
            if physical in self.physicals and self.physicals[physical] is not instance:
                raise ValueError("Ambiguous physical device owner")
            self.physicals[physical] = instance
        elif kind == "device":
            self.open_device(row)
        elif kind == "messenger":
            instance = self.live_instances[row["instance"]]
            self.attach(row, instance, self.messengers, "messengers")
        elif kind.startswith("destroy_"):
            self.retire(kind, row)
        elif kind == "destroyed":
            self.teardowns.pop(row["teardown"])["closed"] = True
        else:
            raise ValueError("Unknown Vulkan event")

    def open_instance(self, row):
        handle, purpose = row["instance"], row["purpose"]
        if handle in self.live_instances or purpose not in (SUITE, SUPPORT_PROBE, VALIDATION_FIXTURE, EXPECTED_VALIDATION_ERROR):
            raise ValueError("Invalid instance identity or purpose")
        instance = {**row, "devices": [], "messengers": [], "closed": False}
        self.instances.append(instance)
        self.live_instances[handle] = instance
        if purpose == SUITE and (not row["layer"] or row["sync"] != (self.mode == MODES["sync"]) or row["disabled"]):
            self.issues.add("VALIDATION_TIER_MISMATCH")
        if purpose == SUPPORT_PROBE and (row["layer"] or row["sync"]):
            self.issues.add("SUPPORT_PROBE_VALIDATION_UNEXPECTED")

    def open_device(self, row):
        instance = self.physicals[row["physical"]]
        if row["purpose"] != instance["purpose"]:
            raise ValueError("Device purpose differs from its instance")
        if instance["purpose"] == SUITE and not self.has_validation(instance):
            self.issues.add("VALIDATION_TIER_MISMATCH")
        self.attach(row, instance, self.devices, "devices")

    @staticmethod
    def attach(row, instance, active, collection):
        handle = row["handle"]
        if handle in active:
            raise ValueError("Duplicate active Vulkan handle")
        item = {**row, "closed": False}
        instance[collection].append(item)
        active[handle] = (instance, item)

    def has_validation(self, instance):
        return any(parent is instance and messenger["errors_enabled"] and messenger["mode"] == self.mode
                   for parent, messenger in self.messengers.values())

    def retire(self, kind, row):
        handle, token = row["handle"], row["teardown"]
        if token in self.teardowns:
            raise ValueError("Duplicate Vulkan teardown")
        if kind == "destroy_instance":
            instance = self.live_instances.pop(handle)
            if any(not item["closed"] for item in instance["devices"] + instance["messengers"]):
                self.issues.add("VALIDATION_TEARDOWN_MISSING")
            self.physicals = {physical: owner for physical, owner in self.physicals.items() if owner is not instance}
            item = instance
        elif kind == "destroy_device":
            _, item = self.devices.pop(handle)
        elif kind == "destroy_messenger":
            instance, item = self.messengers.pop(handle)
            if (instance["purpose"] == SUITE and any(not device["closed"] for device in instance["devices"])
                    and not self.has_validation(instance)):
                self.issues.add("VALIDATION_TIER_MISMATCH")
        else:
            raise ValueError("Unknown Vulkan teardown kind")
        self.teardowns[token] = item


def check_lifecycle(trace, validation):
    audit = Lifecycle(validation)
    if not trace:
        audit.issues.add("VULKAN_LIFECYCLE_MISSING")
    for row in trace:
        try:
            audit.record(row)
        except (KeyError, ValueError, TypeError):
            audit.issues.add("INVALID_VULKAN_LIFECYCLE")
    if audit.live_instances or audit.devices or audit.messengers or audit.teardowns:
        audit.issues.add("VALIDATION_TEARDOWN_MISSING")
    return audit.instances, sorted(audit.issues)
