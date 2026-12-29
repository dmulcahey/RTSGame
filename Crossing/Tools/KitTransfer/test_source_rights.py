"""KitTransfer intake controls. Synthetic records only, no real account or license evidence.
Revisit the fail-closed format boundary when an inspected new source format is needed.
"""
import hashlib
import io
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from KitTransfer import source_rights as intake
import workspace


def png(color=b"abc"):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(b"\0" + color)) + chunk(b"IEND", b""))


def compressed(data):
    destination = io.BytesIO()
    with zipfile.ZipFile(destination, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("renamed.dat", data)
    return destination.getvalue()


class Example:
    """Synthetic mesh, derivative and entitlement for workspace and package controls."""
    def __init__(self, directory):
        item = "a2b04e81-5075-479f-a9d2-4940022f330a"
        self.root = directory / item
        self.root.mkdir(mode=0o700)
        (self.root / "original").mkdir()
        (self.root / "derived").mkdir()
        self.mesh = self.root / "original/Pine.usda"
        self.mesh.write_bytes(b'''#usda 1.0
def Mesh "Pine" {
    int[] faceVertexCounts = [3]
    int[] faceVertexIndices = [0,1,2]
    point3f[] points = [(0,0,0), (0,0,1), (1,0,0)]
    float3[] extent = [(0,0,0), (1,0,1)]
}
''')
        self.image = self.root / "derived/Bark.png"
        self.image.write_bytes(png())
        self.rights = self.root / "rights.json"
        self.entitlement = self.root / "entitlement.txt"
        self.license = self.root / "license.txt"
        self.entitlement.write_text(f"""https://www.fab.com/listings/{item}
Baltic Pine
1.0
Quixel
Megaplants
Free
TEST-ORDER
Personal
Fab Standard License
""")
        clauses = {"source":"Synthetic grant to access source", "Unity":"Synthetic grant to use in Unity",
                   "modify":"Synthetic grant to modify", "embed":"Synthetic grant to distribute embedded in game"}
        self.license.write_text("Synthetic text only\nhttps://www.fab.com/eula\n" + "\n".join(clauses.values()))
        self.record = dict(listing="https://www.fab.com/listings/" + item, title="Baltic Pine",
                           seller="Quixel", collection="Megaplants", priceMinor=0, receipt="TEST-ORDER",
                           tier="Personal", license="Fab Standard License", clauses=clauses,
                           version="1.0", attribution="Quixel · test only", reviewedUTC="2026-11-01T03:00:00Z",
                           scope="private sources and derivatives, embedded game distribution only")
        self.write()

    def bind(self, case, module=intake):
        """Install an explicit private test grant, independent of the real project."""
        base = self.root.parent.parent
        self.key = "Crossing/Assets/Resources/Native.asset"
        self.permitted = b"integrated native geometry"
        self.project = base / "products.json"
        self.declaration = dict(schema=1, project="Crossing", sources={}, masters={}, inspection={},
            protected={"pilot": dict(terms="Fab Standard License", version="1.0", status="current")},
            products={self.key: [hashlib.sha256(self.permitted).hexdigest(), "pilot"]})
        self.project.write_text(json.dumps(self.declaration))
        self.review = base / "Crossing" / "pilot.json"
        self.review.parent.mkdir(mode=0o700)
        project_hash = hashlib.sha256(self.project.read_bytes()).hexdigest()
        self.approval = dict(listing=self.root.name, version="1.0", reviewer="fixture", decision="current",
                            rightsSHA256=self.inventory()["rights.json"], productsSHA256=project_hash)
        self.review.write_text(json.dumps(self.approval))
        self.review.chmod(0o600)
        case.enter_context(patch.object(module, "PRODUCTS", self.project))
        case.enter_context(patch.object(module, "PRODUCTS_SHA256", project_hash))

    def inventory(self):
        return {p.relative_to(self.root).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
                for p in self.root.rglob("*") if p.is_file()}

    def write(self, **changes):
        files = {k:dict(bytes=(self.root/k).stat().st_size, sha256=h) for k, h in self.inventory().items()}
        files.pop("rights.json", None)
        self.rights.write_text(json.dumps(dict(self.record, files=files) | changes))


class Intake(unittest.TestCase, Example):
    def setUp(self):
        self.temp = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        private = self.temp/"Quixel"
        private.mkdir(mode=0o700)
        self.enterContext(patch.object(intake, "PRIVATE", private))
        Example.__init__(self, private)
        from contextlib import ExitStack
        self.bind(self.enterContext(ExitStack()))

    def test_lineage_current_grant_and_wrong_revision(self):
        data = self.temp/"converted"
        data.write_bytes(self.permitted)
        original = self.inventory()
        entries = [(self.key, workspace.sha(data), data)]
        identity = intake.inventory_id()
        self.assertEqual(identity, intake.check_exports(entries))
        complete = {self.key: workspace.sha(data), intake.PRODUCT_KEY: workspace.sha(self.project)}
        self.assertEqual(identity, intake.require_products(complete))
        for key in complete:
            with self.subTest(key=key), self.assertRaises(ValueError):
                intake.require_products({k: v for k, v in complete.items() if k != key})
        for name in ("Crossing/Assets/Resources/Unknown.asset",
                     "Crossing/Assets/StreamingAssets/Unknown.cs", "Crossing/Assets/Secret.png"):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "outside product"):
                intake.check_exports([(name, workspace.sha(data), data)])
        data.write_bytes(b"unauthorized near-copy")
        with self.assertRaisesRegex(ValueError, "revision"):
            intake.check_exports([(self.key, workspace.sha(data), data)])
        data.write_bytes(self.permitted)
        for change in (dict(decision="held"), dict(decision="revoked"), dict(reviewer=""),
                       dict(version="1.1"), dict(listing="../foreign"), dict(productsSHA256="0"*64)):
            self.review.write_text(json.dumps(self.approval | change))
            with self.subTest(change=change), self.assertRaises(ValueError):
                intake.check_exports(entries)
            with self.assertRaises(ValueError):
                intake.check_exports(entries, package=True)
        self.assertEqual(self.inventory(), original)
        self.review.unlink()
        with self.assertRaisesRegex(ValueError, "private source"):
            intake.inventory_id()

    def test_unrelated_listing_and_explicit_absence(self):
        original = intake.inventory_id()
        # Unrelated even if no review has been done for this other acquisition.
        (intake.PRIVATE / "9257b627-e37a-4112-82c7-4a99c1a8aec6").mkdir(mode=0o700)
        self.assertEqual(original, intake.inventory_id())
        declaration = dict(self.declaration, protected={},
                           sources={"pilot": dict(terms="Crossing", version="1.0", status="current")})
        self.project.write_text(json.dumps(declaration))
        with self.assertRaisesRegex(ValueError, "changed reviewed"):
            intake.inventory_id()
        with patch.object(intake, "PRODUCTS_SHA256", workspace.sha(self.project)):
            empty = intake.inventory_id()
            self.assertTrue(empty and empty != original)
            self.review.unlink()
            self.assertEqual(empty, intake.inventory_id())
            self.project.unlink()
            with self.assertRaisesRegex(ValueError, "provenance"):
                intake.inventory_id()

    def test_undeclared_or_ambiguous_scope(self):
        for change in (dict(sources={"pilot": self.declaration["protected"]["pilot"]}),
                       dict(schema=True), dict(project="another"), dict(products={}),
                       dict(protected={}), dict(unknown=True)):
            self.project.write_text(json.dumps(self.declaration | change))
            with self.subTest(change=change), patch.object(intake, "PRODUCTS_SHA256", workspace.sha(self.project)), \
                    self.assertRaises(ValueError):
                intake.inventory_id()

    def test_complete_private_inventory_and_cli(self):
        before = self.inventory()
        expected = frozenset(before.values())
        self.assertEqual(intake.review(self.root), expected)
        with patch("sys.stdout", io.StringIO()) as output:
            intake.main([str(self.root)])
            self.assertEqual(json.loads(output.getvalue()), sorted(expected))
        self.assertEqual(before, self.inventory())
        self.write(priceMinor=1)
        with patch("sys.stderr", io.StringIO()), self.assertRaises(SystemExit):
            intake.main([str(self.root)])
        # A separate process must not register this temporary test location
        # as evidence available to the real workspace and package guards.
        real = subprocess.run([sys.executable, "-B", intake.__file__, self.root],
                              capture_output=True, text=True, timeout=10)
        self.assertNotEqual(real.returncode, 0)
        self.assertIn("private Quixel source directory", real.stderr)
        self.assertFalse(real.stdout)

    def test_grant_and_review(self):
        for field, value in (("listing","https://www.fab.com.invalid/listings/" + self.root.name),
                             ("listing","https://www.fab.com/listings/9257b627-e37a-4112-82c7-4a99c1a8aec6"),
                             ("seller","Another"), ("collection","Other"), ("priceMinor",False),
                             ("priceMinor",0.001), ("tier","Reference-Only"), ("tier","Unreal-only"),
                             ("license","Unreal Engine Only"), ("receipt","OTHER"), ("scope","public"),
                             ("reviewedUTC",""), ("version","2.0"), ("attribution"," "), ("clauses",True),
                             ("clauses",dict(self.record["clauses"], source="Unrelated text from another license"))):
            with self.subTest(field=field, value=value), self.assertRaises(ValueError):
                self.write(**{field:value})
                intake.review(self.root)
        for key in self.record["clauses"]:
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.write(clauses={k:v for k,v in self.record["clauses"].items() if k != key})
                intake.review(self.root)

    def test_size_and_published_digest(self):
        data = json.loads(self.rights.read_text())["files"]
        row = data["original/Pine.usda"]
        row["providerSHA256"] = row["sha256"]
        self.write(files=data)
        self.assertIn(row["sha256"], intake.review(self.root))
        for field, value in (("bytes", True), ("bytes", row["bytes"]+1), ("providerSHA256", "a"*64)):
            with self.subTest(field=field), self.assertRaises(ValueError):
                self.write(files=data | {"original/Pine.usda":row | {field:value}})
                intake.review(self.root)

    def test_private_data_never_enters_workspace(self):
        target = self.temp/"checkout"
        key = "Crossing/Tools/KitTransfer/terrain.bytes"
        path = target/key
        path.parent.mkdir(parents=True)
        path.write_bytes(png(b"xyz"))
        before = workspace.files(target)
        with patch.object(workspace, "ROOT", target):
            workspace.source_plan([], [key], {})
            for source in (self.image, self.entitlement, self.license, self.mesh, self.rights):
                path.write_bytes(source.read_bytes())
                with self.subTest(source=source.name):
                    with self.assertRaisesRegex(ValueError, "Private source"):
                        workspace.source_plan([], [key], {})
                    with self.assertRaisesRegex(ValueError, "Private source"):
                        workspace.files(target)
            path.write_bytes(b"native" + self.image.read_bytes())
            with self.assertRaisesRegex(ValueError, "Extractable"):
                workspace.files(target)
            path.write_bytes(compressed(self.mesh.read_bytes()))
            with self.assertRaisesRegex(ValueError, "archive"):
                workspace.files(target)
            path.write_text("version https://git-lfs.github.com/spec/v1\noid sha256:"
                            + workspace.sha(self.image) + "\nsize 69\n")
            with self.assertRaisesRegex(ValueError, "LFS"):
                workspace.source_plan([], [key], {})
        # The last layer is clean. The first would still be copied before it.
        raw = self.temp/"disguised"
        raw.write_bytes(self.mesh.read_bytes())
        path.write_bytes(png(b"xyz"))
        layers = []
        for old, candidate in ((before[key], raw), (workspace.sha(raw), path)):
            layer = self.temp/(candidate.name + ".json")
            layer.write_text(json.dumps({key:dict(before=old, after=workspace.sha(candidate),
                                                  file=str(candidate.relative_to(self.temp)))}))
            layers.append(layer)
        with self.assertRaisesRegex(ValueError, "Private source"):
            workspace.source_plan(layers, [], before)
        self.assertEqual(before, workspace.files(target))

    def test_unsafe_review_location(self):
        with patch.object(intake, "PRIVATE", self.temp/"elsewhere"), self.assertRaisesRegex(
                ValueError, "private Quixel source directory"):
            intake.review(self.root)
        for marker in (".git", ".crossing-source.json"):
            (self.temp/marker).touch()
            with self.assertRaisesRegex(ValueError, "outside Git"):
                intake.review(self.root)
            (self.temp/marker).unlink()

    def test_unprotected_export_must_match_reviewed_bytes(self):
        data = self.temp/"local.txt"
        data.write_bytes(b"reviewed")
        digest = workspace.sha(data)
        # An empty restricted inventory cannot excuse checking stale inputs.
        original = intake._scope()
        with patch.object(intake, "_scope", return_value=(original[0], original[1], {}, original[3])):
            entry = [("Crossing/README.md", digest, data)]
            self.assertEqual(intake.check_exports(entry), original[0])
            data.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, 'Changed export input'):
                intake.check_exports(entry)

    def test_restricted_inventory_cannot_disappear_from_sealed_build(self):
        def export(stage, revision):
            (stage/"Crossing").mkdir()
            (stage/"Crossing"/"README.md").write_text("permitted source")
            for name, content in ((self.key, self.permitted), (self.key+".meta", b"meta"),
                                  (intake.PRODUCT_KEY, self.project.read_bytes())):
                target = stage/name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(content)
            return workspace.files(stage)

        candidate = self.temp/"candidate"
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.temp/"registry")))
        with patch.object(workspace, "git", return_value=b"1"*40), patch.object(workspace, "export", export):
            workspace.create(candidate, "HEAD")
        seal = json.loads((candidate/workspace.SEAL).read_bytes())
        self.assertIn("privateSources", seal)
        self.assertTrue(workspace.verify(candidate, seal)["verified"])
        with self.assertRaisesRegex(ValueError, "Missing or changed private source"):
            workspace.verify(candidate, {key: value for key, value in seal.items() if key != "privateSources"})
        other = intake.PRIVATE / "9257b627-e37a-4112-82c7-4a99c1a8aec6"
        other.mkdir(mode=0o700)
        self.assertTrue(workspace.verify(candidate, seal)["verified"])
        moved = self.temp/"relocated"
        intake.PRIVATE.rename(moved)
        with self.assertRaisesRegex(ValueError, "Missing or changed private source"):
            workspace.verify(candidate, seal)
        moved.rename(intake.PRIVATE)
        self.assertTrue(workspace.verify(candidate, seal)["verified"])
        self.write(attribution="Changed credit")
        with self.assertRaisesRegex(ValueError, "Missing or changed private source"):
            workspace.verify(candidate, seal)

    def test_wrong_tree_even_with_matching_receipt(self):
        self.entitlement.write_text(self.entitlement.read_text().replace("Baltic Pine", "Black Alder"))
        self.write(title="Black Alder")
        with self.assertRaises(ValueError):
            intake.review(self.root)

    def test_ambiguous_evidence(self):
        self.rights.write_text('{"priceMinor": 100, ' + self.rights.read_text()[1:])
        with self.assertRaises(ValueError):
            intake.review(self.root)
        original = self.entitlement.read_text()
        for extra in ("Reference Only", "$49.95", "Other seller", "Unreal Engine only"):
            self.entitlement.write_text(original + extra + "\n")
            self.write()
            with self.subTest(extra=extra), self.assertRaises(ValueError):
                intake.review(self.root)

    def test_conflicting_reviewed_grants(self):
        text = self.license.read_text()
        compatible = "Synthetic grant to use with any compatible tools"
        self.license.write_text(text.replace(self.record["clauses"]["Unity"], compatible)
                                + "\nNo standalone distribution\nNo attribution required")
        self.write(clauses=self.record["clauses"] | {"Unity":compatible})
        self.assertIn(workspace.sha(self.mesh), intake.review(self.root))
        for extra in ("Unreal Engine only", "Reference-Only access", "No source access",
                      "Use in Unity forbidden", "Cannot modify", "Distribution not permitted"):
            self.license.write_text(text + "\n" + extra)
            self.write()
            with self.subTest(terms=extra), self.assertRaisesRegex(ValueError, "license citations"):
                intake.review(self.root)
        for alternative in ("Use in Unity forbidden", "Unity", "Synthetic grant to import in Unreal"):
            self.license.write_text(text.replace(self.record["clauses"]["Unity"], alternative))
            self.write(clauses=self.record["clauses"] | {"Unity":alternative})
            with self.subTest(alternative=alternative), self.assertRaisesRegex(ValueError, "license citations"):
                intake.review(self.root)

    def test_executable_and_missing_records(self):
        extra = self.image.parent / "Executable.png"
        with os.fdopen(os.open(extra, os.O_WRONLY | os.O_EXCL | os.O_CREAT, 0o700), "wb") as f:
            f.write(png())
        self.write()
        with self.assertRaises(ValueError):
            intake.review(self.root)
        extra.unlink()
        self.entitlement.unlink()
        self.write()
        with self.assertRaises(ValueError):
            intake.review(self.root)

    def test_every_file_pinned(self):
        for p in (self.mesh, self.image, self.entitlement, self.license):
            original = p.read_bytes()
            p.write_bytes(original + b"\n")
            with self.subTest(p=p.name), self.assertRaises(ValueError):
                intake.review(self.root)
            p.write_bytes(original)
        (self.image.parent / "Extra.png").write_bytes(png())
        with self.assertRaises(ValueError):
            intake.review(self.root)
        self.write()
        self.image.unlink()
        with self.assertRaises(ValueError):
            intake.review(self.root)

    def test_even_rehashed_unsafe_content_fails(self):
        for name, data in (("Run.py", b"print(123)"), ("Run.zip", b"PK\x03\x04"), ("Run.png", b"#!/bin/sh"),
                           ("Tail.png", png()+b"#!/bin/sh"), ("Payload.png", png()[:-1]),
                           ("Run.usd",b"PXR-USDC"), ("Empty.usda",b""),
                           ("Compose.usda",b'#usda 1.0\ndef Mesh "a" (references = @../x@) {}'),
                           ("Run.usda",b'#usda 1.0\ndef Mesh "a" { python = "unsafe" }')):
            path = self.image.parent / name
            path.write_bytes(data)
            self.write()
            with self.subTest(name=name), self.assertRaises(ValueError):
                intake.review(self.root)
            path.unlink()

    def test_unsafe_entries(self):
        extra = self.image.parent / "Copy.png"
        extra.symlink_to(self.image)
        self.write()
        with self.assertRaises(ValueError):
            intake.review(self.root)
        extra.unlink()
        os.link(self.image, extra)
        self.write()
        with self.assertRaises(ValueError):
            intake.review(self.root)
        extra.unlink()
        self.write()
        os.mkfifo(extra)
        with self.assertRaises(ValueError):
            intake.review(self.root)
        extra.unlink()
        (self.root / "untrusted").symlink_to(self.image.parent, target_is_directory=True)
        with self.assertRaises(ValueError):
            intake.review(self.root)


if __name__ == "__main__":
    unittest.main()
