"""Check the Vulkan loader's instance, device and messenger lifetime events."""

SUITE, SUPPORT_PROBE, VALIDATION_FIXTURE, EXPECTED_VALIDATION_ERROR, EXPECTED_CREATION_REFUSAL = range(5)
PURPOSES = (SUITE, SUPPORT_PROBE, VALIDATION_FIXTURE, EXPECTED_VALIDATION_ERROR, EXPECTED_CREATION_REFUSAL)
OFF = 0
MODES = {"off": OFF, "strict": 2, "sync": 3}
VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT = 0x1000
VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT = 0x2


def valid_session(session):
    return type(session) is int and session > 0


class Lifecycle:
    def __init__(self, validation):
        self.mode = MODES[validation]
        self.instances = []
        self.live_instances = {}
        self.physicals = {}
        self.devices = {}
        self.messengers = {}
        self.teardowns = {}
        self.suite_messenger_sessions = set()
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
            if instance["purpose"] == SUITE:
                session = row["session"]
                if not valid_session(session) or session in self.suite_messenger_sessions:
                    raise ValueError("Invalid Vulkan messenger session")
                self.suite_messenger_sessions.add(session)
            self.attach(row, instance, self.messengers, "messengers")
        elif kind == "invalid_device_lookup":
            self.issues.add("INVALID_VULKAN_DEVICE_LOOKUP")
        elif kind in ("instance_refused", "pipeline_cache"):
            return
        elif kind.startswith("destroy_"):
            self.retire(kind, row)
        elif kind == "destroyed":
            self.teardowns.pop(row["teardown"])["closed"] = True
        else:
            raise ValueError("Unknown Vulkan event")

    def open_instance(self, row):
        handle, purpose = row["instance"], row["purpose"]
        if handle in self.live_instances or purpose not in PURPOSES:
            raise ValueError("Invalid instance identity or purpose")
        instance = {**row, "devices": [], "messengers": [], "closed": False}
        self.instances.append(instance)
        self.live_instances[handle] = instance
        if purpose == SUITE and (row["layer"] != (self.mode != OFF) or row["sync"] != (self.mode == MODES["sync"]) or row["disabled"]):
            self.issues.add("VALIDATION_TIER_MISMATCH")
        if purpose == SUPPORT_PROBE and (row["layer"] or row["sync"]):
            self.issues.add("SUPPORT_PROBE_VALIDATION_UNEXPECTED")

    def open_device(self, row):
        instance = self.physicals[row["physical"]]
        if row["purpose"] != instance["purpose"]:
            raise ValueError("Device purpose differs from its instance")
        if instance["purpose"] == EXPECTED_CREATION_REFUSAL:
            self.issues.add("EXPECTED_REFUSAL_DEVICE_CREATED")
        if instance["purpose"] == SUITE and self.mode != OFF:
            session = row["session"]
            if not valid_session(session):
                self.issues.add("VALIDATION_SESSION_MISMATCH")
                return
            if not self.has_validation(instance, session):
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

    def has_validation(self, instance, session):
        return any(parent is instance and messenger["session"] == session and messenger["mode"] == self.mode
                   and messenger["message_severity"] & VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT
                   and messenger["message_types"] & VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT
                   for parent, messenger in self.messengers.values())

    def check_sessions(self, pumps):
        if self.mode == OFF:
            if pumps or self.suite_messenger_sessions:
                self.issues.add("VALIDATION_TIER_MISMATCH")
            return
        sessions = [pump.get("Session") for pump in pumps]
        if any(not valid_session(session) for session in sessions):
            self.issues.add("VALIDATION_SESSION_MISMATCH")
            return
        unique_sessions = set(sessions)
        device_sessions = {device["session"] for instance in self.instances if instance["purpose"] == SUITE
                           for device in instance["devices"]}
        if (len(unique_sessions) != len(sessions)
                or unique_sessions != self.suite_messenger_sessions or unique_sessions != device_sessions):
            self.issues.add("VALIDATION_SESSION_MISMATCH")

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
            if instance["purpose"] == SUITE and any(
                    device["session"] == item["session"] and not device["closed"] for device in instance["devices"]):
                self.issues.add("VALIDATION_TIER_MISMATCH")
        else:
            raise ValueError("Unknown Vulkan teardown kind")
        self.teardowns[token] = item


def check_lifecycle(trace, validation, suite_pumps):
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
    audit.check_sessions(suite_pumps)
    return audit.instances, sorted(audit.issues)
