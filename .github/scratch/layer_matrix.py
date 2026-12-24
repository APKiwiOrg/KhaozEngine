"""Ask both loaders for the layer with the old and the new path, with and without the SDK's folder on PATH."""
import json
import os
from pathlib import Path
import subprocess
import sys
import winreg

proof, sdk = Path(sys.argv[1]), sys.argv[2]
KEY = r"SOFTWARE\Khronos\Vulkan\ExplicitLayers"
clean = os.pathsep.join(part for part in os.environ["PATH"].split(os.pathsep) if "vulkan-profile" not in part)
rows = []
for loader in ("t4", "rehearsal"):
    for manifest in ("old", "new"):
        folder = proof / f"layer-{manifest}"
        path = folder / "VkLayer_khronos_validation.json"
        with winreg.CreateKeyEx(winreg.HKEY_LOCAL_MACHINE, KEY, 0, winreg.KEY_ALL_ACCESS | winreg.KEY_WOW64_64KEY) as key:
            for name in [winreg.EnumValue(key, index)[0] for index in range(winreg.QueryInfoKey(key)[1])]:
                winreg.DeleteValue(key, name)
            winreg.SetValueEx(key, str(path), 0, winreg.REG_DWORD, 0)
        for on_path in (False, True):
            env = {name: value for name, value in os.environ.items() if not name.startswith(("VK_", "VULKAN"))}
            env.update(PATH=f"{sdk}{os.pathsep}{clean}" if on_path else clean, VK_LOADER_DEBUG="error,warn,layer")
            ended = subprocess.run([sys.executable, str(Path(__file__).with_name("layer_probe.py")),
                                    str(proof / f"loader-{loader}/vulkan-1.dll")], env=env, cwd=proof, capture_output=True,
                                   text=True, check=False)
            (proof / f"probe-{loader}-{manifest}-{'sdk' if on_path else 'clean'}.log").write_text(ended.stdout + ended.stderr)
            answer = json.loads(ended.stdout) if ended.stdout.startswith("{") else {"result": f"exit {ended.returncode}"}
            failed = [line for line in ended.stderr.splitlines() if "Failed to open dynamic library" in line]
            rows.append({"loader": loader, "library_path": json.loads(path.read_text())["layer"]["library_path"],
                         "sdk_on_path": on_path, "result": answer["result"], "layer": answer.get("layer"), "error": failed[0].strip() if failed else None})
            print(json.dumps(rows[-1]), flush=True)
# The cases that follow must not find a manifest of this matrix.
with winreg.CreateKeyEx(winreg.HKEY_LOCAL_MACHINE, KEY, 0, winreg.KEY_ALL_ACCESS | winreg.KEY_WOW64_64KEY) as key:
    for name in [winreg.EnumValue(key, index)[0] for index in range(winreg.QueryInfoKey(key)[1])]:
        winreg.DeleteValue(key, name)
(proof / "matrix.json").write_text(json.dumps(rows, indent=1))
found = {(row["loader"], row["library_path"][1], row["sdk_on_path"]): row for row in rows}
own = str(proof / "layer-new").lower()
problems = [f"{loader}: the new path gives {row}" for loader in ("t4", "rehearsal")
            if (row := found[loader, "\\", False])["result"] != 0 or not (row["layer"] or "").lower().startswith(own)]
old = found["t4", "/", False]
if old["result"] == 0 or "error 87" not in (old["error"] or ""):
    problems.append(f"the T4 loader does not refuse the old path with error 87: {old}")
print("\n".join(problems) or "PROOF: the T4 loader refuses the old path with error 87, and both loaders attach the packed layer "
      "through the new one")
raise SystemExit(bool(problems))
