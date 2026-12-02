"""Resolve redistribution notices from the selected domains and qualified RID inventories."""

import json
from pathlib import PurePosixPath

NOTICE_FILE = "THIRD-PARTY-NOTICES.txt"
TITLE = "KhaozEngine.Native Third-Party Notices\n"


class MissingVendorNotice(ValueError):
    def __init__(self, rid, component):
        self.rid = rid
        self.component = component
        super().__init__(f"{rid} compiled {component} without a selected domain's notice")


def required_components(inputs, bundled):
    components = {PurePosixPath(path).parts[1] for path in inputs if path.startswith("third_party/")}
    for component, selectors in bundled.items():
        if any(path == selector or (selector.endswith("/") and path.startswith(selector))
               for path in inputs for selector in selectors):
            components.add(component)
    return sorted(components)


def render_notices(native, domains, entries):
    registered = {line.split()[1] for line in (native / "areas.txt").read_text(encoding="utf-8").splitlines()
                  if line.strip() and not line.lstrip().startswith("#")}
    manifests = []
    for domain in sorted(registered & {"core", *domains}):
        path = native / "notices" / f"{domain}.json"
        if path.is_file():
            manifests.append(json.loads(path.read_text(encoding="utf-8")))

    bundled = json.loads((native / "notices/required-groups.json").read_text(encoding="utf-8"))
    sections = {}
    for rid, entry in sorted(entries.items()):
        for component in required_components(entry["notice_inputs"], bundled):
            paths = set()
            for manifest in manifests:
                variants = manifest.get(component, {})
                paths.update(variants.get("all", []))
                paths.update(variants.get(rid, []))
            if not paths:
                raise MissingVendorNotice(rid, component)
            for path in paths:
                sections.setdefault(path, set()).add(rid)

    result = [TITLE]
    for path, rids in sorted(sections.items()):
        relative = PurePosixPath(path)
        if (len(relative.parts) < 2 or relative.parts[0] not in {"notices", "third_party"}
                or ".." in relative.parts or "\\" in path):
            raise ValueError(f"Third-party notice is outside the committed notice sources: {path}")
        text = (native / relative).read_text(encoding="utf-8").strip()
        if not text:
            raise ValueError(f"Empty third-party notice: {path}")
        result.append(f"[{', '.join(sorted(rids))}] {path}\n{text}\n")
    return "\n".join(result).encode("utf-8")
