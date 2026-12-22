"""Check the package, transport and installed byte boundaries of the packed desktop report."""

from copy import deepcopy
import hashlib
import json
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile
import unittest
from zipfile import ZIP_DEFLATED, ZipFile

SCRIPTS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SCRIPTS))
from packed_gpu_assets import CellRefusal, LIBRARIES, NATIVE, NOTICE_FILE, read_json, sha256
from packed_gpu_receipt import APP
from packed_gpu_sizes import collect, measure, publish_pair

KIT = runpy.run_path(str(Path(__file__).with_name("desktop-feed.test.py")))
RID = "osx-arm64"
MANAGED = KIT["managed_asset"](NATIVE)
IMAGE = LIBRARIES[RID]


class DesktopSizeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        scratch = tempfile.TemporaryDirectory()
        cls.addClassCleanup(scratch.cleanup)
        cls.fixture = KIT["ProductFixture"](Path(scratch.name).resolve())
        cls.fixture.scaffold_fake_pack()
        cls.fixture.serve(None)
        result = cls.fixture.qualify()
        if result.returncode:
            raise RuntimeError(result.stderr)
        cls.qualified = cls.fixture.root / "output"

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.feed = self.root / "feed"
        self.feed.mkdir()
        for path in self.qualified.iterdir():
            shutil.copyfile(path, self.feed / path.name)
        self.package = self.feed / KIT["filename"](NATIVE)
        self.manifest = self.feed / "manifest.json"
        self.inventory = self.feed / "inventory.json"
        self.rows = self.root / "rows"
        self.rows.mkdir()

    def refresh_manifest(self):
        manifest = read_json(self.manifest)
        manifest["inventory_sha256"] = sha256(self.inventory)
        native = next(row for row in manifest["packages"] if row["id"] == NATIVE)
        native["sha256"] = manifest["package_comparisons"][NATIVE]["product_ci_sha256"] = sha256(self.package)
        self.manifest.write_text(json.dumps(manifest))

    def publish(self, rid=RID):
        cells = self.root / rid
        image = LIBRARIES[rid]
        with ZipFile(self.package) as archive:
            for mode in ("jit", "aot"):
                cell = cells / mode
                publish = cell / "publish"
                for name in ("publish", "consumer", "evidence"):
                    (cell / name).mkdir(parents=True, exist_ok=True)
                shutil.copyfile(self.manifest, cell / "evidence/feed.json")
                (cell / "evidence/cell.json").write_text(json.dumps({"rid": rid, "mode": mode, "exit": 0}))
                (cell / "consumer/global.json").write_text('{"sdk":{"version":"10.0.405"}}')
                (publish / image).write_bytes(archive.read(f"runtimes/{rid}/native/{image}"))
                (publish / NOTICE_FILE).write_bytes(archive.read(NOTICE_FILE))
                if mode == "jit":
                    (publish / Path(MANAGED).name).write_bytes(archive.read(MANAGED))
                    (publish / f"{APP}.dll").write_bytes(b"app")
                else:
                    (publish / (APP + (".exe" if rid == "win-x64" else ""))).write_bytes(b"linked application and runtime")
                (publish / "other").mkdir(exist_ok=True)
                (publish / "other/resource").write_bytes(b"resource")
        pair = publish_pair(self.feed, sha256(self.manifest), rid, cells)
        (self.rows / f"{rid}.json").write_text(json.dumps(pair))
        return pair

    def report(self, **options):
        return collect(self.feed, sha256(self.manifest), self.rows, local_rid=RID, **options)

    def test_one_new_archive_includes_all_rids_but_excludes_debug_and_transport_bytes(self):
        self.publish()
        result = self.report(new_package=True)
        totals = result["bytes"]
        length = self.package.stat().st_size
        with ZipFile(self.package) as archive:
            raw = sum(len(archive.read(name)) for name in archive.namelist())
            self.assertEqual(raw, totals["archive"]["uncompressed"])
            self.assertEqual(length - raw, totals["archive"]["zip_overhead"])
            self.assertEqual(len(archive.read(MANAGED)), totals["archive"]["managed_dll"])
            self.assertEqual(len(b"<doc/>"), totals["archive"]["xml"])
            self.assertEqual(len(archive.read(NOTICE_FILE)), totals["archive"]["notices"])
            self.assertEqual(raw, sum(totals["archive"][name] for name in ("managed_dll", "xml", "notices", "metadata"))
                             + sum(row["native"] for row in totals["rids"].values()))
        self.assertEqual(length, totals["archive"]["nupkg"])
        self.assertEqual(length, result["comparison"]["delta"]["archive"]["nupkg"])
        self.assertNotIn("publishes", result["comparison"]["delta"])
        self.assertEqual({"osx-arm64", "linux-arm64", "linux-x64", "win-x64"}, set(totals["rids"]))
        for rid, library in LIBRARIES.items():
            with self.subTest(rid=rid):
                row = totals["rids"][rid]
                symbols = sorted(path for path in (self.fixture.stage / "symbols" / rid).rglob("*") if path.is_file())
                self.assertEqual(sum(path.stat().st_size for path in symbols), row["symbols"])
                self.assertEqual({sha256(path) for path in symbols},
                                 {item["sha256"] for item in result["stage"][rid]["symbols"]})
                upload = self.fixture.uploads[f"khaoz-native-stage-{rid}"]
                transport = self.fixture.artifacts / f"{upload['id']}.zip"
                self.assertEqual(transport.stat().st_size, row["stage_transport"])
                self.assertEqual((self.fixture.stage / "lib" / rid / library).stat().st_size, row["native"])
                self.assertEqual(row["native"], row["compressed"])
                self.assertEqual(row["native"] + totals["archive"]["managed_dll"], row["managed_and_native"])

    def test_replacement_uses_signed_differences_and_actual_compressed_entries(self):
        self.publish()
        before = self.report()
        with ZipFile(self.package) as archive:
            files = {name: archive.read(name) for name in archive.namelist()}
        files["README.md"] += b"a" * 250
        KIT["write_archive"](self.package, files, compression=ZIP_DEFLATED)
        self.refresh_manifest()
        self.publish()
        after = self.report(before=before)
        delta = after["comparison"]["delta"]
        self.assertEqual(250, delta["archive"]["metadata"])
        self.assertLess(delta["archive"]["nupkg"], 0)
        self.assertEqual(self.package.stat().st_size - before["bytes"]["archive"]["nupkg"],
                         delta["archive"]["nupkg"])
        self.assertEqual(0, delta["publishes"][RID]["aot"]["output"])
        with ZipFile(self.package) as archive:
            name = f"runtimes/{RID}/native/{IMAGE}"
            self.assertEqual(ZIP_DEFLATED, after["entries"][name]["method"])
            self.assertEqual(archive.getinfo(name).compress_size, after["bytes"]["rids"][RID]["compressed"])
            self.assertEqual(self.package.stat().st_size - sum(info.compress_size for info in archive.infolist()),
                             after["bytes"]["archive"]["zip_overhead"])

    def test_explicit_baseline_requires_a_report_and_both_digests(self):
        self.publish()
        control = self.report()
        self.assertIsNone(control["comparison"])
        baseline = self.root / "before.json"
        for field in ("valid", "null", "schema", "package.sha256", "manifest_sha256"):
            with self.subTest(field=field):
                before = deepcopy(control)
                if field == "schema":
                    before["schema"] = True
                elif field == "package.sha256":
                    before["package"]["sha256"] = "x"
                elif field == "manifest_sha256":
                    before["manifest_sha256"] = "g" * 64
                baseline.write_text(json.dumps(None if field == "null" else before))
                output = self.root / f"{field}.json"
                result = subprocess.run([sys.executable, "-B", SCRIPTS / "run-packed-gpu-sizes.py", "report",
                                         "--feed", self.feed, "--manifest-sha256", sha256(self.manifest),
                                         "--rows", self.rows, "--local-rid", RID, "--before", baseline,
                                         "--output", output], text=True, capture_output=True)
                if field == "valid":
                    self.assertEqual(0, result.returncode, result.stderr)
                    self.assertEqual(0, read_json(output)["comparison"]["delta"]["archive"]["nupkg"])
                else:
                    self.assertEqual(22, result.returncode, result.stderr)
                    refusal = json.loads(result.stderr)
                    if field in ("null", "schema"):
                        self.assertEqual("BASELINE_IDENTITY", refusal["reason"])
                    else:
                        self.assertEqual("BASELINE_DIGEST", refusal["reason"])
                        self.assertEqual(field, refusal["identifiers"]["field"])
                    self.assertFalse(output.exists())

    def test_schema_requires_every_runtime_member_in_the_zip_inventory(self):
        self.publish()
        entries = self.report()["entries"]
        required = set(read_json(SCRIPTS / "packed-gpu-sizes.schema.json")["properties"]["entries"]["required"])
        self.assertFalse(required - entries.keys())
        for rid, library in LIBRARIES.items():
            with self.subTest(rid=rid):
                path = f"runtimes/{rid}/native/{library}"
                incomplete = entries.copy()
                del incomplete[path]
                self.assertEqual({path}, required - incomplete.keys())

    def test_jit_and_aot_keep_the_rest_of_the_output_out_of_native_cost(self):
        rids = {"osx-arm64", "linux-x64", "linux-arm64", "win-x64"}
        for rid in rids:
            self.publish(rid)
        totals = collect(self.feed, sha256(self.manifest), self.rows)["bytes"]
        self.assertEqual(rids, set(totals["publishes"]))
        notices = totals["archive"]["notices"]
        for mode, managed, app in (("jit", len(b"fixture assembly"), b"app"),
                                   ("aot", 0, b"linked application and runtime")):
            for rid in sorted(rids):
                with self.subTest(rid=rid, mode=mode):
                    native = totals["rids"][rid]["native"]
                    row = totals["publishes"][rid][mode]
                    self.assertEqual((native, notices, managed), (row["native"], row["notices"], row["managed_dll"]))
                    self.assertEqual(native + notices + managed, row["attributable"])
                    self.assertEqual(row["attributable"] + len(app) + len(b"resource"), row["output"])

    def test_inventory_must_match_the_image_even_with_an_updated_manifest(self):
        control = read_json(self.inventory)
        self.assertEqual(sha256(self.package), measure(self.feed, sha256(self.manifest))["package"]["sha256"])
        for field, wrong, reason in (("size", 1, "NATIVE_SIZE"), ("sha256", "0" * 64, "NATIVE_HASH")):
            with self.subTest(field=field):
                inventory = deepcopy(control)
                inventory[RID]["library"][field] = wrong
                self.inventory.write_text(json.dumps(inventory))
                self.refresh_manifest()
                with self.assertRaises(CellRefusal) as failure:
                    measure(self.feed, sha256(self.manifest))
                self.assertEqual(reason, failure.exception.reason)
                self.assertEqual(RID, failure.exception.identifiers["rid"])

    def test_runtime_archive_rejects_an_included_symbol(self):
        self.assertIn(RID, measure(self.feed, sha256(self.manifest))["stage"])
        symbol = read_json(self.inventory)[RID]["symbols"][0]["path"]
        with ZipFile(self.package, "a") as archive:
            archive.write(self.fixture.stage / symbol, symbol)
        self.refresh_manifest()
        with self.assertRaises(CellRefusal) as failure:
            measure(self.feed, sha256(self.manifest))
        self.assertEqual("EXTRA_ASSETS", failure.exception.reason)
        self.assertIn(symbol, failure.exception.identifiers["extra"])

    def test_handoff_refuses_missing_pairs_stale_manifests_and_substituted_publishes(self):
        pair = self.publish()
        self.assertEqual({"jit", "aot"}, set(self.report()["publishes"][RID]))
        with self.assertRaises(CellRefusal) as failure:
            collect(self.feed, sha256(self.manifest), self.rows)
        self.assertEqual("PUBLISH_ROSTER", failure.exception.reason)
        for reason in ("PUBLISH_PIN", "PUBLISH_MODES", "PUBLISH_ASSET"):
            with self.subTest(reason=reason):
                changed = deepcopy(pair)
                if reason == "PUBLISH_PIN":
                    changed["manifest_sha256"] = "0" * 64
                elif reason == "PUBLISH_MODES":
                    del changed["modes"]["aot"]
                else:
                    changed["modes"]["jit"]["files"][IMAGE]["sha256"] = hashlib.sha256(b"substitute").hexdigest()
                (self.rows / f"{RID}.json").write_text(json.dumps(changed))
                with self.assertRaises(CellRefusal) as failure:
                    self.report()
                self.assertEqual(reason, failure.exception.reason)


if __name__ == "__main__":
    unittest.main()
