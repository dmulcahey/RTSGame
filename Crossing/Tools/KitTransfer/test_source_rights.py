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

    def test_restricted_inventory_cannot_disappear_from_sealed_build(self):
        def export(stage, revision):
            (stage/"Crossing").mkdir()
            (stage/"Crossing"/"README.md").write_text("permitted source")
            return workspace.files(stage)

        candidate = self.temp/"candidate"
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.temp/"registry")))
        with patch.object(workspace, "git", return_value=b"1"*40), patch.object(workspace, "export", export):
            workspace.create(candidate, "HEAD")
        seal = json.loads((candidate/workspace.SEAL).read_bytes())
        self.assertIn("privateSources", seal)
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
