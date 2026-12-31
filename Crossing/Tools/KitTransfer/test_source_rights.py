"""KitTransfer intake controls. Synthetic records only, no real account or license evidence.
Revisit the fail-closed format boundary when an inspected new source format is needed.
"""
import hashlib
import io
import json
import os
from pathlib import Path
import re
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
        # A native packed triangle from the reviewed mesh, not an arbitrary
        # unrelated blob declared to be a derivative by the fixture.
        vertices = self.mesh.read_text().split("points = ", 1)[1].splitlines()[0]
        self.permitted = struct.pack("<9f", *map(float, re.findall(r"-?[0-9.]+", vertices)))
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
        self.module = module
        case.enter_context(self.reviewed())

    def reviewed(self):
        """Pin exactly the synthetic bytes present on entry, independent of later edits."""
        return patch.object(self.module, "_reviewed_digest", return_value=workspace.sha(self.project))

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
            with self.subTest(added=name), self.assertRaisesRegex(ValueError, "outside product"):
                intake.require_products(complete | {name: workspace.sha(data)})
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
                           sources={"pilot": dict(terms="Crossing", version="1"*40, status="current")})
        self.project.write_text(json.dumps(declaration))
        with self.assertRaisesRegex(ValueError, "changed reviewed"):
            intake.inventory_id()
        with self.reviewed():
            empty = intake.inventory_id()
            self.assertTrue(empty and empty != original)
            self.review.unlink()
            self.assertEqual(empty, intake.inventory_id())
            self.project.unlink()
            with self.assertRaisesRegex(ValueError, "provenance"):
                intake.inventory_id()

    def test_managed_assets_recheck_only_consumed_grants(self):
        native = self.temp / "native.asset"
        native.write_bytes(self.permitted)
        public = self.temp / "public.asset"
        public.write_bytes(b"independent synthetic geometry")
        public_key = "Crossing/Assets/Resources/Public.asset"
        other_key = "Crossing/Assets/Resources/Other.asset"
        other = self.temp / "other.asset"
        other.write_bytes(b"other incorporated geometry")
        master = self.temp / "Blender/Masters/Fixture.json"
        master.parent.mkdir(parents=True)
        master_key = "Crossing/Tools/KitTransfer/Blender/Masters/Fixture.json"
        blend = master.with_suffix(".blend")
        blend.write_bytes(b"synthetic editable object")
        projected_key = "Crossing/Assets/Resources/Fixture.asset"
        projected = self.temp / "projection.asset"
        projected.write_bytes(b"synthetic native projection")
        master.write_text(json.dumps(dict(version=1, name="Fixture", blend_sha256=workspace.sha(blend),
                                          inputs={projected_key: workspace.sha(projected)})))
        declaration = self.declaration | {
            "sources": {"public": dict(terms="Crossing", version="1"*40, status="current")},
            "protected": self.declaration["protected"] | {"other": self.declaration["protected"]["pilot"]},
            "products": self.declaration["products"] | {
                public_key: [workspace.sha(public), "public"],
                other_key: [workspace.sha(other), "other"],
            },
            "masters": {"Blender/Masters/Fixture.json": [workspace.sha(master), "pilot"]},
        }
        self.project.write_text(json.dumps(declaration))
        approval = self.approval | {"productsSHA256": workspace.sha(self.project)}
        self.review.write_text(json.dumps(approval))
        unrelated = self.review.with_name("other.json")
        unrelated.write_text(json.dumps(approval))
        unrelated.chmod(0o600)
        policy = {}
        with self.reviewed():
            admitted, hashes = intake.checked_inputs([
                (intake.PRODUCT_KEY, self.project), (self.key, native), (public_key, public),
                (other_key, other), (master_key, master), (master_key.removesuffix(".json") + ".blend", blend),
                (projected_key, projected),
            ], managed_policy=policy)

        current = policy | {"files": hashes}
        consumed = [(self.key, native), (public_key, public), (master_key, master), (projected_key, projected),
                    (master_key.removesuffix(".json") + ".blend", blend)]
        self.enterContext(patch.object(intake, "_current_registry",
                                       return_value=(declaration, approval["productsSHA256"])))
        first, actual = intake.checked_managed_inputs(consumed, current)
        self.assertRegex(first, r"^[a-f0-9]{64}$")
        self.assertEqual(actual, {key: workspace.sha(path) for key, path in consumed})
        unrelated.unlink()
        self.assertEqual(intake.checked_managed_inputs(reversed(consumed), current), (first, actual))
        with self.assertRaisesRegex(ValueError, "private source inventory"):
            intake.checked_managed_inputs([(other_key, other)], current)
        with self.assertRaisesRegex(ValueError, "Unknown managed asset"):
            intake.checked_managed_inputs([("Crossing/Assets/Unlisted.asset", native)], current)

        # A new independently reviewed unrelated product must not invalidate
        # the sealed reader, even when the current project grant was rebound.
        other.write_bytes(b"updated unrelated incorporated geometry")
        revised = declaration | {
            "products": declaration["products"] | {other_key: [workspace.sha(other), "other"]},
        }
        self.project.write_text(json.dumps(revised))
        backlink = workspace.sha(self.project)
        rebound = approval | {"productsSHA256": backlink}
        self.review.write_text(json.dumps(rebound))
        unrelated.write_text(json.dumps(rebound))
        unrelated.chmod(0o600)
        with self.reviewed():
            self.assertNotEqual(intake.inventory_id(), admitted)
        unrelated.unlink()
        with patch.object(intake, "_current_registry", return_value=(revised, backlink)):
            self.assertEqual(intake.checked_managed_inputs(consumed, current), (first, actual))
            self.review.write_text(json.dumps(approval))
            self.assertEqual(intake.checked_managed_inputs(consumed, current), (first, actual))
            self.review.write_text(json.dumps(rebound | {"productsSHA256": "0"*64}))
            with self.assertRaisesRegex(ValueError, "Unreviewed managed asset grant registry"):
                intake.checked_managed_inputs(consumed, current)
        self.review.write_text(json.dumps(rebound))
        for changed, error in (
            ({"products": revised["products"] | {self.key: ["1"*64, "pilot"]}}, "lineage"),
            ({"products": revised["products"] | {self.key: [workspace.sha(native), "other"]}}, "lineage"),
            ({"products": {key: row for key, row in revised["products"].items() if key != self.key}}, "lineage"),
            ({"masters": revised["masters"] | {"Blender/Masters/Fixture.json": ["1"*64, "pilot"]}}, "lineage"),
            ({"protected": revised["protected"] | {"pilot": revised["protected"]["pilot"] | {"status": "revoked"}}},
             "origin"),
        ):
            updated = revised | changed
            self.project.write_text(json.dumps(updated))
            approved = workspace.sha(self.project)
            for backlink in (approval["productsSHA256"], approved):
                self.review.write_text(json.dumps(approval | {"productsSHA256": backlink}))
                with self.subTest(change=changed, renewed=backlink == approved), \
                        patch.object(intake, "_current_registry", return_value=(updated, approved)), \
                        self.assertRaisesRegex(ValueError, "Changed managed asset " + error):
                    intake.checked_managed_inputs(consumed, current)
        self.review.write_text(json.dumps(approval))
        native.write_bytes(b"mutated native asset")
        with self.assertRaisesRegex(ValueError, "Changed managed asset"):
            intake.checked_managed_inputs(consumed, current)
        native.write_bytes(self.permitted)
        mesh = self.mesh.read_bytes()
        self.mesh.write_bytes(mesh + b"\n")
        with self.assertRaisesRegex(ValueError, "private source inventory"):
            intake.checked_managed_inputs(consumed, current)
        self.mesh.write_bytes(mesh)
        self.review.write_text(json.dumps(approval | {"reviewer": "different valid reviewer"}))
        with self.assertRaisesRegex(ValueError, "Changed managed asset grant"):
            intake.checked_managed_inputs(consumed, current)
        self.review.write_text(json.dumps(approval))
        read = intake._verified_file

        def change_grant(*args, **kwargs):
            stamp = read(*args, **kwargs)
            self.review.write_text(json.dumps(approval | {"reviewer": "changed during read"}))
            return stamp

        with patch.object(intake, "_verified_file", side_effect=change_grant), \
                self.assertRaisesRegex(ValueError, "approval during verification"):
            intake.checked_managed_inputs(consumed, current)
        self.review.write_text(json.dumps(approval | {"decision": "revoked"}))
        with self.assertRaisesRegex(ValueError, "private source inventory"):
            intake.checked_managed_inputs(consumed, current)
        self.assertEqual(intake.checked_managed_inputs([(public_key, public)], current)[1],
                         {public_key: workspace.sha(public)})

    def test_undeclared_or_ambiguous_scope(self):
        for change in (dict(sources={"pilot": self.declaration["protected"]["pilot"]}),
                       dict(schema=True), dict(project="another"), dict(products={}),
                       dict(protected={}), dict(unknown=True)):
            self.project.write_text(json.dumps(self.declaration | change))
            with self.subTest(change=change), self.reviewed(), \
                    self.assertRaises(ValueError):
                intake.inventory_id()

    def test_reviewed_main_and_reset_are_distinct_from_working_head(self):
        # Isolate the Git responses: do not move a real checkout or create a ref.
        origin = self.temp/"source"
        (origin/".git").mkdir(parents=True)
        base = "1"*40
        pinned = "2"*40
        main_ref = f"refs/heads/main {base} commit \n".encode()
        reset_ref = f"refs/crossing/reviewed-products {pinned} commit \n".encode()
        doc = json.dumps(dict(sources=dict(Crossing=dict(version=base)))).encode()
        main_blob = b"main review"

        def blob(data):
            return b"f"*40 + b" blob " + str(len(data)).encode() + b"\n" + data + b"\n"

        def review(refs, contents):
            def run(args, **options):
                self.assertNotIn("HEAD", " ".join(args))
                self.assertNotIn("GIT_DIR", options["env"])
                self.assertIn("--no-lazy-fetch", args)
                self.assertIn("--no-replace-objects", args)
                if "cat-file" in args:
                    self.assertIn((base + ":" + intake.PRODUCT_KEY).encode(), options["input"])
                return subprocess.CompletedProcess(args, 0, contents if "cat-file" in args else refs)
            with patch.object(subprocess, "run", side_effect=run):
                return intake._reviewed_blob(origin)

        absent = (base + ":" + intake.PRODUCT_KEY + " missing\n").encode()
        self.assertEqual(review(main_ref + reset_ref, absent + blob(doc)), hashlib.sha256(doc).hexdigest())
        self.assertEqual(review(main_ref + reset_ref, blob(main_blob) + blob(doc)),
                         hashlib.sha256(main_blob).hexdigest())
        self.assertEqual(review(main_ref, blob(main_blob)), hashlib.sha256(main_blob).hexdigest())
        for refs, response in ((main_ref, absent), (reset_ref, blob(doc)),
                               (main_ref + reset_ref, absent + blob(doc.replace(b"1"*40, b"4"*40))),
                               (main_ref + reset_ref.replace(b" commit ", b" commit refs/heads/topic"), blob(doc)),
                               (main_ref, blob(main_blob)[:-1])):
            with self.subTest(refs=refs), self.assertRaises(ValueError):
                review(refs, response)

    def test_review_requires_unchanged_registry_and_versioned_source(self):
        # Updating the asset, its local row and the current private product hash
        # together cannot replace the independent project approval.
        target = self.temp/"asset"
        target.write_bytes(b"unreviewed geometry")
        forged = dict(self.declaration, products={self.key: [workspace.sha(target), "pilot"]})
        self.project.write_text(json.dumps(forged))
        self.review.write_text(json.dumps(dict(self.approval, productsSHA256=workspace.sha(self.project))))
        with self.assertRaisesRegex(ValueError, "changed reviewed"):
            intake.checked_inputs([(self.key, target)])
        with self.assertRaisesRegex(ValueError, "changed reviewed"):
            intake.require_products({self.key: workspace.sha(target), intake.PRODUCT_KEY: workspace.sha(self.project)})
        with self.reviewed():
            self.assertEqual(intake.checked_inputs([(self.key, target)])[1], {self.key:workspace.sha(target)})

        for terms, version in (("CC0-1.0", "https://example.invalid/item"), ("CC0-1.0", "unknown@"+"a"*64),
                               ("Crossing", "latest"), ("Unity project", " ")):
            bad = dict(status="current", terms=terms, version=version)
            self.project.write_text(json.dumps(dict(forged, protected={}, sources={"pilot":bad})))
            with self.subTest(terms=terms, version=version), self.reviewed(), self.assertRaises(ValueError):
                intake.inventory_id()

    def test_checked_inputs_single_read_placement_and_mutation(self):
        product = self.temp/"product"
        product.write_bytes(self.permitted)
        self.assertEqual(struct.unpack("<9f", product.read_bytes()), (0,0,0, 0,0,1, 1,0,0))
        stamp = workspace.sha(product)
        before = intake.inventory_id()
        entries = [(self.key, product)]
        self.assertEqual(intake.checked_inputs(entries), (before, {self.key:stamp}))
        self.assertEqual(intake.check_exports([("Contents/Resources/Data/resources.assets", stamp, product)],
                                              package=True), before)
        with self.assertRaisesRegex(ValueError, "outside product"):
            intake.checked_inputs([("Crossing/Tools/Unknown.asset", product)])
        with self.assertRaisesRegex(ValueError, "Duplicate"):
            intake.checked_inputs(entries + [(self.key.upper(), product)])
        with self.assertRaisesRegex(ValueError, "Unverified"):
            intake.check_exports([(self.key, None, product)])
        for raw in (self.mesh, self.image, self.entitlement, self.license, self.rights):
            with self.subTest(raw=raw.name), self.assertRaisesRegex(ValueError, "Private"):
                intake.checked_inputs([(self.key, raw)])
        alias = self.temp/"alias"
        alias.symlink_to(product)
        with self.assertRaises(ValueError):
            intake.checked_inputs([(self.key, alias)])
        alias.unlink()
        os.link(product, alias)
        with self.assertRaises(ValueError):
            intake.checked_inputs(entries)
        alias.unlink()
        parent = self.temp/"via-link"
        parent.symlink_to(self.temp)
        with self.assertRaises(ValueError):
            intake.checked_inputs([(self.key, parent/product.name)])

        def swap(*args):
            substitute = self.temp/"replacement"
            substitute.write_bytes(self.permitted)
            os.replace(substitute, product)

        with patch.object(intake, "_inspect", side_effect=swap), self.assertRaisesRegex(ValueError, "Changed"):
            intake.checked_inputs(entries)
        self.assertEqual(intake.checked_inputs(entries)[0], before)

        def revoke():
            yield self.key, product
            self.review.write_text(json.dumps(dict(self.approval, decision="revoked")))

        with self.assertRaisesRegex(ValueError, "private source"):
            intake.checked_inputs(revoke())

    def test_private_editor_observation_checks_grants_and_embedded_originals(self):
        product = self.temp/"candidate"
        product.write_bytes(self.permitted)
        seal = dict(files={self.key: workspace.sha(product), intake.PRODUCT_KEY: workspace.sha(self.project)},
                    privateSources=intake.inventory_id())
        inputs = [(self.key, product)]
        self.assertEqual(intake.inspect_kit(inputs, seal), {self.key:workspace.sha(product)})
        with self.assertRaisesRegex(ValueError, "private source"):
            intake.inspect_kit(inputs, dict(seal, privateSources="c"*64))
        for path in (self.mesh, self.image, self.rights, self.entitlement):
            product.write_bytes(self.permitted + path.read_bytes())
            with self.subTest(embedded=path.name), self.assertRaisesRegex(ValueError, "Extractable private"):
                intake.inspect_kit(inputs, seal)
        product.write_bytes(self.permitted)
        self.review.write_text(json.dumps(dict(self.approval, decision="revoked")))
        with self.assertRaisesRegex(ValueError, "private source"):
            intake.inspect_kit(inputs, seal)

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
        with patch.object(intake, "_scope", return_value=original._replace(protected={}, grants={})):
            entry = [("Crossing/README.md", digest, data)]
            self.assertEqual(intake.check_exports(entry), original.identity)
            data.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, 'Changed export input'):
                intake.check_exports(entry)

    def sealed_candidate(self):
        def export(stage, revision):
            (stage/"Crossing").mkdir()
            (stage/"Crossing"/"README.md").write_text("permitted source")
            for name, content in ((self.key, self.permitted), (self.key+".meta", b"meta"),
                                  (intake.PRODUCT_KEY, self.project.read_bytes())):
                target = stage/name
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_bytes(content)
            return workspace.files(stage)

        # A fixture export comes from its own unsealed source, even when the
        # surrounding checkout is itself a sealed verification copy.
        origin = self.temp/"source"
        origin.mkdir(mode=0o700)
        self.enterContext(patch.object(workspace, "ROOT", origin))
        candidate = self.temp/"candidate"
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.temp/"registry")))
        with patch.object(workspace, "git", return_value=b"1"*40), patch.object(workspace, "export", export):
            workspace.create(candidate, "HEAD")
        seal = json.loads((candidate/workspace.SEAL).read_bytes())
        self.assertIn("privateSources", seal)
        self.assertTrue(workspace.verify(candidate, seal)["verified"])
        return candidate, seal

    def test_generated_plugin_is_scanned_without_becoming_a_source(self):
        candidate, seal = self.sealed_candidate()
        plugin = candidate/workspace.PLUGIN
        plugin.parent.mkdir(parents=True)
        safe = b"generated native bytes"
        plugin.write_bytes(safe)
        plugin.chmod(0o700)

        def verify():
            self.assertEqual(workspace.main(["verify", str(candidate)])["inputs"], len(seal["files"]))

        def package():
            with workspace.package_inputs(candidate) as approved:
                self.assertEqual(approved, seal["privateSources"])

        def inspect_editor():
            with workspace.source_entries(candidate) as (rows, modes):
                self.assertEqual(intake.inspect_kit(rows, seal), seal["files"])
                self.assertEqual(modes, seal["executables"])

        self.assertNotIn(workspace.PLUGIN, seal["files"])
        raw = self.mesh.read_bytes()
        for check in (verify, package, inspect_editor):
            check()
            for reason, data in (("Private source", raw), ("Extractable", safe + raw),
                                 ("Raw authoring", safe + self.entitlement.read_bytes()),
                                 ("Private derivative", self.permitted)):
                plugin.write_bytes(data)
                with self.subTest(path=check.__name__, reason=reason), self.assertRaisesRegex(ValueError, reason):
                    check()
            plugin.write_bytes(safe)
            check()
        # Recheck the live bytes on leaving the package consumer as well.
        with self.assertRaisesRegex(ValueError, "Extractable"):
            with workspace.package_inputs(candidate):
                plugin.write_bytes(safe + raw)
        plugin.unlink()
        package()
        with self.assertRaisesRegex(ValueError, "Wrong generated plugin location"):
            intake.checked_inputs([(workspace.PLUGIN, self.mesh)])

    def test_restricted_inventory_cannot_disappear_from_sealed_build(self):
        candidate, seal = self.sealed_candidate()
        # Verify the copy's separate registry entry, including inside the
        # exclusive lease held by an Editor. A copied seal cannot register itself.
        with workspace.lease(candidate, seal["owner"]):
            self.assertEqual(intake._review_origin(candidate), (workspace.ROOT, workspace.sha(self.project)))
        nested = workspace.ROOT/workspace.SEAL
        nested.write_text("{}")
        with self.assertRaisesRegex(ValueError, "Changed source checkout"):
            intake._review_origin(candidate)
        nested.unlink()
        impostor = self.temp/"impostor"
        impostor.mkdir(mode=0o700)
        false_seal = dict(seal, path=str(impostor), device=impostor.stat().st_dev, inode=impostor.stat().st_ino)
        (impostor/workspace.SEAL).write_text(json.dumps(false_seal))
        (impostor/workspace.SEAL).chmod(0o600)
        with self.assertRaises((OSError, ValueError)):
            intake._review_origin(impostor)
        with workspace.package_inputs(candidate) as approved:
            self.assertEqual(approved, seal["privateSources"])
        for name in ("Crossing/Assets/Resources/__pycache__/Unlisted.bytes",
                     "Crossing/Assets/StreamingAssets/__pycache__/mesh.cpython-315.pyc",
                     "Crossing/Packages/local/Resources/__pycache__/Unknown.cs",
                     workspace.PLUGIN+"/hidden.bytes"):
            path = candidate/name
            path.parent.mkdir(parents=True,exist_ok=True)
            path.write_bytes(self.mesh.read_bytes())
            with self.subTest(hidden=name), self.assertRaises(ValueError):
                workspace.verify(candidate, seal)
            with self.subTest(packaged=name), self.assertRaises(ValueError):
                with workspace.package_inputs(candidate):
                    self.fail("Private source accepted for packaging")
            path.unlink()
            if path.parent == candidate/workspace.PLUGIN:
                path.parent.rmdir()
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
