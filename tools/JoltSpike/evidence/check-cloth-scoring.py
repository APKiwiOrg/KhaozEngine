#!/usr/bin/env python3
"""Reject callable cloth attribution members in the scoring assemblies."""

import argparse
from pathlib import Path


ADAPTER_MEMBERS = ("ClothPhaseTrace", "SwitchExternal", "ObserveNative", "NativePhase",
                   "_phaseStart", "khaoz_physics_cost_cloth_observer")
COST_MEMBERS = ("ClothPhaseTrace", "SwitchExternal", "_phaseFrame", "_phaseSwitch", "_trace")
FALLBACK_MEMBERS = ("PinnedClothCostProbe",)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("managed", type=Path)
    parser.add_argument("fallback", type=Path)
    args = parser.parse_args()
    assemblies = (
        (args.managed / "KhaozEngine.Physics.Jolt.dll", ADAPTER_MEMBERS),
        (args.managed / "JoltSpike.Cost.dll", COST_MEMBERS),
        *((args.fallback / f"{name}.dll", FALLBACK_MEMBERS) for name in
          ("KhaozEngine.Attachments", "KhaozEngine.Attachments.Render3D", "KhaozEngine.Render.Tests")),
    )
    failures = []
    for assembly, members in assemblies:
        data = assembly.read_bytes()
        if data[:2] != b"MZ":
            failures.append(f"{assembly.name}: expected a PE assembly")
        for member in members:
            if member.encode("ascii") + b"\0" in data:
                failures.append(f"{assembly.name}: found {member}")
    if failures:
        parser.exit(1, "\n".join(failures) + "\n")
    print(f"Checked {len(assemblies)} scoring assemblies for cloth attribution members.")


if __name__ == "__main__":
    main()
