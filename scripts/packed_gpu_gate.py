"""Assemble the desktop presentation and distribution receipt at one clean checkout."""

from collections import Counter
from decimal import InvalidOperation
import subprocess
from xml.etree.ElementTree import ParseError
from zipfile import BadZipFile

from packed_gpu_assets import LIBRARIES, read_json, require, sha256
from packed_gpu_gate_distribution import (bind_stage, cell, feed_proof, minimum, product_identity, showcase,
                                          stage_proof, vulkan_pair)
from packed_gpu_gate_host import Archives
from packed_gpu_gate_physical import COCOA
from packed_gpu_refusals import CASES, refusal
from packed_gpu_sizes import NO_BASELINE, comparison
from packed_gpu_gate_routes import HEADLESS, MINIMUM, PACKED, SCRIPTS, STOCK_METAL, WSI, required_rows
from packed_gpu_gate_suites import goldens, headless, matrix, product_gpu, reference, stock_metal

ERRORS = (InvalidOperation, RuntimeError, ValueError, TypeError, KeyError, IndexError, OSError, AttributeError, ParseError,
          BadZipFile, subprocess.CalledProcessError)


class Hosted:
    def __init__(self, directory, source, branch, before=None, new_package=False):
        self.directory = directory
        self.source = source
        self.branch = branch
        self.before = before
        self.new_package = new_package

    def __call__(self, rows, evidence):
        archives = Archives(self.directory, rows, evidence)
        self.active = PACKED + "/sizes"
        identity, manifest, sizes = feed_proof(archives, self.source)
        self.active = PACKED + "/feed"
        product_identity(identity, evidence, self.branch)
        self.active = "all/metal-stage"
        metal = stage_proof(archives.get("all", "metal-suite-native-osx-arm64"), identity, "osx-arm64")
        self.active = "all/vulkan-stage"
        library = archives.get("all", "vulkan-suite-native-linux-x64") / LIBRARIES["linux-x64"]
        require(sha256(library) == identity["libraries"]["linux-x64"]["sha256"], "VULKAN_STAGE")
        proofs, references = {}, {}
        for row in rows:
            self.active = row.key
            route, name = row.route, row.name
            proof = {}
            if route == "product" and name in ("startup-refusals", "vulkan", "sanitized"):
                proof = product_gpu(archives.get(route, row.artifacts[0]), name)
            elif route == "all" and "/" in name:
                proof = matrix(row, archives, identity, metal)
            elif route == STOCK_METAL:
                proof = stock_metal(row, archives)
            elif route == WSI:
                proof = vulkan_pair(row, archives.get(route, row.artifacts[0]), identity)
            elif route == MINIMUM and name == "draw":
                proof = minimum(archives, identity, sizes)
            elif route in (*HEADLESS, PACKED) and name == "stage":
                stage_proof(archives.get(route, row.artifacts[0]), identity, row.platform)
            elif route in (*HEADLESS, PACKED) and name == "reference":
                references[route], proof = reference(row, archives, identity)
            elif route in HEADLESS and name != "reference-verdict":
                proof = headless(row, archives, identity, references[route])
            elif route == PACKED:
                if name == "sizes":
                    baseline = read_json(self.before) if self.before else NO_BASELINE
                    delta = comparison(sizes, baseline, self.new_package)
                    proof = dict(bytes=sizes["bytes"], tools=sizes["tools"], comparison=delta)
                    if delta is None:
                        proof["gap"] = "No size baseline supplied. Absolute bytes only."
                elif name == "goldens":
                    stage = read_json(archives.get(route, "windows-packed-vulkan-inputs") / "stage.json")
                    bind_stage(stage, identity, "win-x64")
                    require(stage == read_json(archives.get(route, "vulkan-headless-native-win-x64") / "qualification.json"),
                            "GOLDEN_STAGE")
                    proof = goldens(row, archives, identity, references[route])
                elif name == "showcase":
                    proof = showcase(archives, identity)
                elif name.startswith("refusals/"):
                    directory = archives.get(route, row.artifacts[0])
                    require(read_json(directory / "feed.json") == manifest, "PROBE_FEED")
                    proof = refusal(directory, name.split("/")[-1], identity)
                elif "/" in name:
                    proof = cell(row, archives.get(route, row.artifacts[0]), manifest, identity)
            proofs[row.key] = proof
        self.active = PACKED + "/reference"
        dedicated = proofs["vulkan-headless-windows/reference"]
        packed = proofs[self.active]
        require(all(dedicated[field] == packed[field] for field in ("device", "driver", "profile"))
                and all(proofs[f"{PACKED}/win-x64/{mode}"]["profile"] == dedicated["profile"] for mode in ("jit", "aot")),
                "WINDOWS_PROFILE")
        return identity, proofs


def matrix_counts(rows):
    counts = {}
    for key, row in rows.items():
        route, name = key.split("/", 1)
        if route == "all" and row.get("counts") and not name.endswith("/sync"):
            counts.setdefault(key.rsplit("/", 1)[0], Counter()).update(row["counts"])
        if route in HEADLESS and row.get("providers") and name != "sync":
            for provider, result in row["providers"].items():
                counts.setdefault(route + "/" + provider, Counter()).update(result["counts"])
    return counts


def collect(source, branch, runs, inspect, physical):
    roster = required_rows()
    required = {r.key: dict(platform=r.platform, provider=r.provider, tier=r.tier, job=r.job,
                            artifacts=r.artifacts, steps=r.steps) for r in roster}
    physical_keys = ["physical/" + name for name in COCOA]
    for key in physical_keys:
        required[key] = dict(platform="osx-arm64", tier="physical API debug")
    rows, gaps, evidence, details = {}, {}, {}, {}
    identity = {}
    for row in roster:
        try:
            require(row.route in runs, "MISSING_RUN")
            evidence[row.key] = runs[row.route].evidence(row, source, branch)
        except ERRORS as error:
            gaps[row.key] = getattr(error, "reason", "MALFORMED_METADATA")
            if getattr(error, "identifiers", None):
                details[row.key] = error.identifiers
    if not gaps:
        try:
            identity, proofs = inspect(roster, evidence)
            require(identity["source"] == source, "FEED_IDENTITY")
            require(set(identity["libraries"]) == set(LIBRARIES), "GATE_LIBRARIES")
            for cases in CASES.values():
                for scenario in cases:
                    key = f"{PACKED}/refusals/{scenario}"
                    require(proofs.get(key, {}).get("refusal"), "GATE_REFUSALS", row=key)
            for row in roster:
                require(row.key in proofs, "MISSING_RECEIPT")
                proof = proofs[row.key]
                if not proof.get("device") and not proof.get("gap"):
                    proof["gap"] = "Job-level evidence only. No independent adapter or driver witness."
                rows[row.key] = dict(platform=row.platform, provider=row.provider, tier=row.tier,
                                     source=source, producer=identity["producer"], package=identity["package"],
                                     consumer=evidence[row.key], outcome="passed", device=None, driver=None) | proof
            counts = matrix_counts(rows)
            require(all(counts.get(f"{leg}/{provider}", {}).get("Passed", 0) for provider in ("candidate", "control")
                        for leg in ("all/vulkan", "all/metal", *HEADLESS))
                    and counts.get("all/windows-vulkan/candidate", {}).get("Passed", 0), "GATE_COUNTS")
        except ERRORS as error:
            key = getattr(error, "identifiers", {}).get("row", getattr(inspect, "active", "hosted"))
            gaps[key] = getattr(error, "reason", str(error)[:300])
            if getattr(error, "reason", None) in ("SUITE", "REQUIRED_FILE", "PRODUCER_ARTIFACT"):
                details[key] = error.identifiers
    if identity and not gaps:
        try:
            for name, result in physical.join(identity).items():
                key = "physical/" + name
                if result["outcome"] == "refused":
                    gaps[key] = result["gap"]
                else:
                    rows[key] = dict(result, source=source, package=identity["package"], producer=identity["producer"],
                                     consumer=dict(sha256=result["receipt_sha256"]))
        except ERRORS:
            gaps["physical"] = "INVALID_INDEX"
    for key in required.keys() - rows.keys() - gaps.keys():
        gaps[key] = "REPEAT after verifying final package and runtime" if key in physical_keys else "NOT_VERIFIED"
    return dict(schema=1, gate=3, outcome="refused" if gaps else "passed", source=source, branch=branch,
                runs={route: {k: run.info[k] for k in ("id", "head_sha", "head_branch", "run_attempt", "conclusion")}
                      for route, run in runs.items()},
                rosters={api: sha256(SCRIPTS / f"{api}-suite-roster.json") for api in ("vulkan", "metal")},
                identity=identity, required=required, rows=rows, gaps=gaps, details=details, counts=matrix_counts(rows),
                limitations=["Hosted Cocoa qualifies scheduling and readback only. Display requires physical macOS.",
                             "Windowed NativeAOT is unqualified (#2195). Window cells use JIT.",
                             "Linux uses deterministic zero extent and restore. Hosted iconification is unavailable.",
                             "Hosted WSI cannot prove physical DPI, monitor or display changes.",
                             "Windows software ICDs cannot approve hardware."])
