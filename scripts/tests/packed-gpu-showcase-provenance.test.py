"""Exercise a real collectible assembly load and the packaged screenshot codec without a window."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import unittest
from xml.etree import ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from packed_gpu_assets import CellRefusal, sha256
from packed_gpu_workspace import ROOT, find_sdk, sdk_environment, sdk_run, workspace
import packed_gpu_showcase_receipt as checker

PROBE = """
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using KhaozEngine.Gpu.Qualification;
using KhaozEngine.Imaging;
using KhaozEngine.Render2D;

if (args[0] == "jpeg")
{
    byte[] pixels = new byte[96 * 80 * 4];
    for (int i = 0; i < pixels.Length; i += 4)
    {
        pixels[i] = (byte)(i / 4);
        pixels[i + 1] = (byte)(i / 96);
        pixels[i + 3] = 255;
    }
    byte[] encoded = JpegWriter.Encode(pixels, 96, 80, 92);
    File.WriteAllBytes("shot.jpg", encoded);
    File.WriteAllBytes("decoded.rgba", ImageRgba.Decode(encoded).Pixels);
    return 0;
}

string root = AppContext.BaseDirectory;
var managed = Directory.EnumerateFiles(root, "KhaozEngine.*.dll")
    .ToDictionary(path => Path.GetFileName(path), ShowcaseBundle.Hash);
var native = NativeModuleIdentity.Read();
string name = Path.GetFileName(native.Path);
var bundle = new ShowcaseBundle(1, "", "", native.ExpectedAbi, "", "", "", name, managed,
    new() { [name] = native.Sha256 });
bundle.VerifyLoads();
if (args[0] == "late")
{
    var weak = LoadAndRelease(args[1]);
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    if (weak.IsAlive) throw new InvalidOperationException("The collectible context remained live.");
}

try
{
    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) bundle.Verify(assembly);
    return 0;
}
catch (PlayerException failure)
{
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { reason = failure.Reason.ToString(), failure.Subject }));
    return 2;
}

[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference LoadAndRelease(string path)
{
    var context = new AssemblyLoadContext("late", isCollectible: true);
    var weak = new WeakReference(context);
    context.LoadFromAssemblyPath(path);
    context.Unload();
    return weak;
}
"""


class ShowcaseProvenanceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        work = cls.work
        workspace(work, cls.player)
        app = work / "probe"
        app.mkdir()
        project = app / "Probe.csproj"
        (app / "global.json").write_text(json.dumps({"sdk": {"version": find_sdk("dotnet", None, work)}}))
        (app / "NuGet.Config").write_text("<configuration><packageSources><clear /></packageSources></configuration>")
        tree = ET.Element("Project", Sdk="Microsoft.NET.Sdk")
        properties = ET.SubElement(tree, "PropertyGroup")
        for key, value in dict(OutputType="Exe", TargetFramework="net10.0", AllowUnsafeBlocks="true",
                               AssemblyName="KhaozEngine.Gpu.Qualification", Nullable="enable",
                               TreatWarningsAsErrors="true").items():
            ET.SubElement(properties, key).text = value
        group = ET.SubElement(tree, "ItemGroup")
        for name in ("KhaozEngine.Native", "KhaozEngine.Imaging", "KhaozEngine.Render2D"):
            ref = ET.SubElement(group, "Reference", Include=name)
            ET.SubElement(ref, "HintPath").text = str(cls.player / f"{name}.dll")
        ET.ElementTree(tree).write(project)
        shutil.copyfile(ROOT / "scripts/packed-showcase/ShowcaseBundle.cs", app / "ShowcaseBundle.cs")
        shutil.copyfile(ROOT / "native/gpu-smoke/qualification/PlayerRefusal.cs", app / "PlayerRefusal.cs")
        identity = ROOT / "native/gpu-smoke/qualification/NativeModuleIdentity.cs"
        if os.name == "nt":
            shutil.copyfile(identity, app / identity.name)
        else:
            # The private player checks the Windows RID even in this headless host-side load probe.
            source = identity.read_text().replace("abi.RuntimeIdentifier,", '"win-x64",')
            (app / identity.name).write_text(source)
        (app / "Program.cs").write_text(PROBE)
        sdk_run("dotnet", ["build", project, "-c", "Release", "-m:1"], project, work, "probe")
        cls.output = app / "bin/Release/net10.0"
        shutil.copyfile(cls.native, cls.output / cls.native.name)

    def probe(self, mode):
        result = subprocess.run(["dotnet", self.output / "KhaozEngine.Gpu.Qualification.dll", mode, self.source_dll],
                                cwd=self.work, env=sdk_environment(self.work), text=True, capture_output=True, timeout=90)
        print(f"{mode}: exit {result.returncode} {result.stdout.strip()}", flush=True)
        return result

    def test_collectible_assembly_cannot_erase_the_load_refusal(self):
        control = self.probe("clean")
        self.assertEqual(0, control.returncode, control.stderr)
        late = self.probe("late")
        self.assertEqual(2, late.returncode, late.stderr)
        reason = json.loads(late.stdout)
        self.assertEqual("ManagedLoad", reason["reason"])
        self.assertTrue(reason["Subject"].startswith("KhaozEngine.Gpu, Version="))

    def test_real_recorder_jpeg_and_mismatched_pixels(self):
        self.addCleanup((self.work / "shot.jpg").unlink, missing_ok=True)
        self.addCleanup((self.work / "decoded.rgba").unlink, missing_ok=True)
        result = self.probe("jpeg")
        self.assertEqual(0, result.returncode, result.stderr)
        rgba = (self.work / "decoded.rgba").read_bytes()
        colors = {rgba[i:i + 3] for y in range(20, 60, 4) for x in range(24, 72, 4) for i in [(96 * y + x) * 4]}
        path = self.work / "shot.jpg"
        image = dict(file=path.name, width=96, height=80, sha256=sha256(path),
                     rgbaSha256=hashlib.sha256(rgba).hexdigest(), sceneColors=len(colors))
        checker.check_capture(path, image, self.native)
        for key, value in (("rgbaSha256", "0" * 64), ("width", 95), ("sceneColors", len(colors) + 1)):
            with self.subTest(key=key), self.assertRaises(CellRefusal):
                checker.check_capture(path, image | {key: value}, self.native)
        path.write_bytes(b"\xff\xd8bad\xff\xd9")
        with self.assertRaises(CellRefusal):
            checker.check_capture(path, image | {"sha256": sha256(path)}, self.native)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for option in ("player", "work", "native", "source-dll"):
        parser.add_argument("--" + option, type=Path, required=True)
    for name, value in vars(parser.parse_args()).items():
        setattr(ShowcaseProvenanceTests, name, value.resolve())
    unittest.main(argv=[sys.argv[0]], verbosity=2)
