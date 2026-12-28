from pathlib import Path
import os
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ET


def run(arguments, **kwargs):
    subprocess.run(arguments, check=True, **kwargs)


def machine():
    if os.name == "nt":
        return subprocess.check_output(
            ["pwsh", "-NoProfile", "-Command",
             "Get-CimInstance Win32_Processor | Select-Object Name, LoadPercentage | ConvertTo-Json -Compress"],
            text=True).strip()
    cpu = subprocess.check_output(["lscpu"], text=True)
    return f"{cpu}Load average: {Path('/proc/loadavg').read_text().strip()}"


root = Path.cwd()
scratch = Path(os.environ["RUNNER_TEMP"])
rid, stage_path = sys.argv[1:]
stage = Path(stage_path)
native_name = "khaoz_native.dll" if rid.startswith("win-") else "libkhaoz_native.so"
staged_library = stage / native_name
if not staged_library.is_file():
    raise SystemExit(f"Missing qualified library for {rid}")
report_dir = scratch / "speed"
report_dir.mkdir()
rig = root / "KhaozEngine.Showcase/assets/character/Player.glb"
test_project = "KhaozEngine.Render.Tests"
env = os.environ.copy()
env.pop("KE_TEST_ANIMATION", None)
env["KE_NATIVE_TESTS"] = "1"

baseline_commit = subprocess.check_output(["git", "rev-parse", "HEAD^^"], text=True).strip()
baseline_parent = subprocess.check_output(["git", "rev-parse", "HEAD^^^"], text=True).strip()
if not baseline_parent.startswith("87c858c9e"):
    raise SystemExit(f"Unexpected baseline parent {baseline_parent}")
test_fix_files = subprocess.check_output(
    ["git", "diff", "--name-only", baseline_parent, baseline_commit], text=True).splitlines()
if test_fix_files != ["native/src/render/CMakeLists.txt"]:
    raise SystemExit(f"Unexpected arm64 baseline test correction: {test_fix_files}")
run(["git", "diff", "--exit-code", baseline_commit, "HEAD", "--", "native"])
baseline = scratch / "baseline"
run(["git", "worktree", "add", "--detach", str(baseline), baseline_commit])


def build_tests(source):
    (source / "local-feed").mkdir(exist_ok=True)
    run(["dotnet", "build", f"{test_project}/{test_project}.csproj", "-c", "Release",
         f"-p:KhaozNativeLibPath={stage}", "-p:KhaozNativeLibraryOnly=true"], cwd=source)
    tests = source / test_project / "bin/Release/net10.0"
    library = tests / "runtimes" / rid / "native" / native_name
    if not library.is_file() or library.read_bytes() != staged_library.read_bytes():
        raise SystemExit("Managed test output does not contain the qualified library")
    return tests


def verify(tests):
    scope = "KhaozEngine.Tests.Render3D.Animation."
    trace = scope + "NativeAnimationParityTests.TheCommandTraceMatchesAndKeepsItsStoredBytes"
    contract = scope + "NativeAnimationContractTests."
    default = contract + "ANewPlayerAndStackUseTheEngineThisProcessAsksFor"
    parity = scope + "SingleKeyPoseParityTests."
    green = True
    for engine in ("native", "managed"):
        tests_filter = f"FullyQualifiedName~{contract}"
        if engine == "native":
            tests_filter += f"|FullyQualifiedName={trace}|FullyQualifiedName~{parity}"
        filename = f"animation-{engine}.trx"
        result = subprocess.run(
            ["dotnet", "vstest", str(tests / f"{test_project}.dll"), f"/TestCaseFilter:{tests_filter}",
             f"/ResultsDirectory:{report_dir}", "/Logger:console;verbosity=normal", f"/Logger:trx;LogFileName={filename}"],
            env={**env, "KE_TEST_ANIMATION": engine})
        proof = report_dir / filename
        if not proof.is_file():
            print(f"The {engine} test host produced no result file", flush=True)
            green = False
            continue
        results = ET.parse(proof).findall(".//{*}UnitTestResult")
        passed = {row.attrib["testName"] for row in results if row.attrib["outcome"] == "Passed"}
        engine_green = result.returncode == 0 and len(passed) == len(results)
        engine_green &= default in passed and sum(name.startswith(contract) for name in passed) >= 2
        if engine == "native":
            engine_green &= trace in passed and sum(name.startswith(parity) for name in passed) == 29
            summaries = 0
            for row in results:
                for stdout in row.findall(".//{*}StdOut"):
                    for line in (stdout.text or "").splitlines():
                        line = line.strip()
                        if line.startswith("Native palette "):
                            print(line, flush=True)
                            summaries += "strict lane differences" in line
            engine_green &= summaries == 7
        print(f"{engine} animation verification: {'passed' if engine_green else 'failed'} "
              f"({len(passed)}/{len(results)} test rows)", flush=True)
        green &= engine_green
    return green


def build_caller(name, tests):
    directory = scratch / f"caller-{name}"
    directory.mkdir()
    for filename in ("CallerClipSpeed.csproj", "CallerClipSpeed.cs"):
        shutil.copyfile(root / "hosted-tool" / filename, directory / filename)
    out = directory / "out"
    run(["dotnet", "build", str(directory / "CallerClipSpeed.csproj"), "-c", "Release",
         "-o", str(out), f"-p:EngineBinaries={tests}"])
    resolve = out / "runtimes" / rid / "native"
    resolve.mkdir(parents=True)
    shutil.copyfile(staged_library, resolve / native_name)
    return out


patch_tests = build_tests(root)
parity_passed = verify(patch_tests)
if not parity_passed:
    print("Exact parity failed. Collecting independent cost data before failing the platform job.", flush=True)
tests_by_side = {"base": build_tests(baseline), "patch": patch_tests}
callers = {name: build_caller(name, tests) for name, tests in tests_by_side.items()}

for name, process in (("base", 1), ("patch", 1), ("patch", 2), ("base", 2)):
    tests = tests_by_side[name]
    source = baseline if name == "base" else root
    report = report_dir / f"loaded-{name}-{process}.txt"
    report.write_text(f"{machine()}\n", encoding="utf-8")
    env["KHAOZ_REPOSITORY_ROOT"] = str(source)
    env["KE_ANIMATION_SPEED_REPORT"] = str(report)
    run(["dotnet", "vstest", str(tests / f"{test_project}.dll"),
         "/TestCaseFilter:FullyQualifiedName~AnimationSpeedReport.PosesOfTwoHundredCharacters"], env=env)
    loaded = report.read_text(encoding="utf-8")
    if loaded.count("batch: median ") != 2 or loaded.count("batch palettes equal the per-object ones: True") != 2:
        raise SystemExit("The loaded report is incomplete or batch palettes differ")
    caller_report = report_dir / f"caller-{name}-{process}.txt"
    with caller_report.open("w", encoding="utf-8") as output:
        output.write(f"{machine()}\n")
        output.flush()
        run(["dotnet", str(callers[name] / f"{test_project}.dll"), str(rig)], stdout=output, env=env)
    if caller_report.read_text(encoding="utf-8").count("per pair: median ") != 5:
        raise SystemExit("The caller report is incomplete")

if not parity_passed:
    raise SystemExit(f"The {rid} parity gate failed")
