"""Stage and identify the RID-specific native image used by a GPU test host."""

from pathlib import Path
import re
import shutil
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "native/scripts"))
from native_binary_identity import check_binary_identity
from native_stage import abi_version, LIBRARIES, sha256


# How the library of a GPU run that somebody started by hand can match its checkout.
EXACT_MATCH, COMPILE_MATCH = "same native tree", "same compile inputs"


def host_library(host, rid):
    return host / "runtimes" / rid / "native" / LIBRARIES[rid]


def stage_hosts(source, checkout, rid):
    hosts = sorted({path.parent for path in checkout.glob("**/bin/Release/**/testhost.dll")})
    targets = [host_library(host, rid) for host in hosts
               if (host / "KhaozEngine.Gpu.Vulkan.dll").exists() or (host / "KhaozEngine.Native.dll").exists()]
    if not targets:
        raise ValueError("No Release test hosts to stage")
    for target in targets:
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source, target)


def qualification(rid, inventory, consumer, producer):
    asset = inventory["library"]
    return {"rid": rid, "abi": inventory["abi"], "sha256": asset["sha256"], "size": asset["size"],
            "reused_objects": inventory.get("reused_objects"), "consumer_source": consumer,
            "producer_source": inventory["source"], "producer": producer}


def check_qualification(record, source, library, rid, accepts=None):
    """Bind a library to its checkout. Only a record that names its compile match may ask `accepts` about another tree."""
    if record["rid"] != rid:
        raise ValueError("NATIVE_RID_MISMATCH")
    if record["abi"] != abi_version():
        raise ValueError("NATIVE_ABI_MISMATCH")
    producer = record["producer"]
    if (producer["repository"] != "APKiwiOrg/KhaozEngine" or producer["workflow"] != "product-ci.yml"
            or any(type(producer[field]) is not int or producer[field] < 1 for field in ("run", "attempt"))):
        raise ValueError("NATIVE_PRODUCER_MISMATCH")
    origin = record["producer_source"]
    same_inputs = origin["native_inputs"] == source["native_inputs"] or (
        accepts is not None and record.get("native_match") == COMPILE_MATCH and accepts(origin["native_inputs"]))
    if (record["consumer_source"] != source or not same_inputs
            or set(origin) != set(source) or any(not re.fullmatch(r"[0-9a-f]{40}", value) for value in origin.values())):
        raise ValueError("NATIVE_SOURCE_MISMATCH")
    check_binary_identity(rid, library)
    if library.name != LIBRARIES[rid] or record["size"] != library.stat().st_size or record["sha256"] != sha256(library):
        raise ValueError("NATIVE_DIGEST_MISMATCH")


def check_loaded(record, staged, loaded):
    if not loaded:
        return ["NATIVE_LOAD_PROOF_MISSING"]
    checks = (("rid", "NATIVE_RID_MISMATCH"), ("sha256", "NATIVE_DIGEST_MISMATCH"), ("abi", "NATIVE_ABI_MISMATCH"))
    problems = [reason for key, reason in checks if loaded.get(key) != record[key]]
    path = Path(loaded.get("path") or "")
    if not path.is_absolute() or path.resolve() != staged.resolve():
        problems.append("NATIVE_LOADED_PATH_MISMATCH")
    return problems
