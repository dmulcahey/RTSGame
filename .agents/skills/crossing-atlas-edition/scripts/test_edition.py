"""Reader privacy controls. Use tiny private fixtures without a checkout or encoder.

Keep this check with the edition audit when the approved reader layout changes.
The staged JavaScript, file names and conversion receipts cannot authorize additions.
Run with the project Python launcher. Cost is local temporary files and no network.
"""
from contextlib import redirect_stdout
import io
import hashlib
import json
import os
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import check_edition as reader


class EditionInventory(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.book = self.root / "guide-r1"
        self.book.mkdir()
        self.site = self.root / "dist"
        self.art = self.site / "art"
        self.art.mkdir(parents=True)
        for name in ("index.html", "style.css", "app.js", "stories.js"):
            (self.site / name).touch()
        faction = dict(anchor={"id": "AB-A00"}, subjects=[{"id": "AB-U01"}], companions=[])
        (self.book / "manifest.json").write_text(json.dumps(dict(factions=[faction])))
        (self.book / "selection.json").write_text(json.dumps(dict(items=[{"id": "AB-M01"}])))
        for name in ("arrival", "AB-A00", "AB-U01", "AB-M01"):
            (self.art / (name + ".webp")).touch()
        self.cards = [{"file": "AB-M01"}]
        self.enterContext(patch.dict(reader.READERS, {}, clear=True))
        self.enterContext(patch.dict(reader.DECISIONS, {}, clear=True))
        self.chapter("finish", "AB-Y01")
        self.approve("finish")

    def approve(self, *chapters):
        # Freeze the known small fixture before any mutation. Never call the
        # implementation's inventory routine to decide which files belong.
        def sha(data):
            return hashlib.sha256(data).hexdigest()

        def identity(values):
            return sha(json.dumps(values, separators=(",", ":"), sort_keys=True).encode())

        paths = ["index.html", "style.css", "app.js", "stories.js", "plates.js"]
        if (self.site / "scale.js").exists():
            paths.append("scale.js")
        ids = ["arrival", "AB-A00", "AB-U01"] + [row["file"] for row in self.cards]
        paths.extend(f"art/{key}.webp" for key in ids)
        files = {name: (self.site / name).read_bytes() for name in paths}
        seal = identity({k: [len(v), sha(v)] for k, v in files.items()})
        reader.READERS[seal] = chapters
        for chapter in (".", *chapters):
            reader.DECISIONS[chapter] = identity({
                f: sha((self.book / chapter / f).read_bytes())
                for f in ("manifest.json", "selection.json")
            })

    def chapter(self, chapter, key):
        folder = self.book / chapter
        (folder / "AB").mkdir(parents=True)
        png = folder / "AB" / (key + ".png")
        png.write_bytes(b"original")
        opened = self.art / (key + ".webp")
        opened.write_bytes(b"reviewed")
        row = dict(id=key, file=str(png), title="Title", narrative="Story", faction="Faction")
        (folder / "selection.json").write_text(json.dumps(dict(items=[row])))
        image = dict(file=str(png), sha256=reader.digest(png))
        proof = dict(status="verified", counts=dict(selected=1), illustrations={key: image}, reviewHolds=["AB-X01"])
        (folder / "manifest.json").write_text(json.dumps(proof))
        receipt = dict(file=key, original=image["sha256"], web=reader.digest(opened), bytes=opened.stat().st_size)
        (folder / "receipt.json").write_text(json.dumps([receipt]))
        self.cards.append(dict(file=key, title="Title", story="Story", group="Faction"))
        self.plates()

    def plates(self):
        (self.site / "plates.js").write_text("const collectionIds={};\nconst plates=" + json.dumps(self.cards))

    def audit(self, chapter="finish"):
        folder = self.book / chapter
        with redirect_stdout(io.StringIO()):
            reader.audit(folder, folder / "receipt.json", self.site)

    def historical_book(self):
        guide = self.root / "guide"
        guide.mkdir()
        units = [dict(id="AB-U01"), dict(id="AB-U02")]
        origin = dict(version=1, factions=[dict(code="AB",assets=units,components=[],views=[])])
        roster = json.dumps(origin).encode()
        (guide/"manifest.json").write_bytes(roster)
        reviews = [dict(id="AB-M01",faction="AB",reader="yes",observed=["AB-U01"]),
                   dict(id="AB-M02",faction="AB",reader="hold",observed=["AB-U02"])]
        faction = dict(code="AB",subjects=units,components=[],companions=[],artwork=[r["id"] for r in reviews])
        register = dict(version=1, source="studio/factions/guide/manifest.json",
                        sourceHash=hashlib.sha256(roster).hexdigest(), factions=[faction], reviewed=reviews)
        (self.book/"manifest.json").write_text(json.dumps(register))
        (self.book/"selection.json").write_text(json.dumps(dict(version=1,items=[{"id":"AB-M01"}])))
        (self.book/"review").mkdir()
        self.approve("finish")
        return self.book/"review/read.tsv"

    def test_review_ids_and_holds_survive_prose_edits_and_reordering(self):
        log = self.historical_book()
        selected = "AB-M01\tyes\tU01\tFirst\tVisible\n"
        held = "AB-M02\thold\tU02\tSecond\tHidden\n"
        log.write_text(selected + held)
        expected = reader.revision_one(self.book)
        self.assertEqual([r["id"] for r in expected[1]["items"]],["AB-M01"])
        log.write_text((held + selected).replace("First","Changed **note**").replace("Second","New"))
        self.assertEqual(reader.revision_one(self.book),expected)
        for bad in (held, selected*2, selected+held.replace("hold","yes"),
                    selected+held.replace("U02","U01"), selected+held.replace("M02","M03")):
            log.write_text(bad)
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                reader.revision_one(self.book)

    def test_forged_selection_missing_subject_and_changed_source(self):
        self.historical_book().write_text("AB-M01\tyes\tU01\tA\tB\nAB-M02\thold\tU02\tC\tD\n")
        path = self.book/"selection.json"
        path.write_text(path.read_text().replace("AB-M01","AB-M02"))
        with self.assertRaisesRegex(ValueError, "approval"):
            reader.revision_one(self.book)
        path.write_text(path.read_text().replace("AB-M02","AB-M01"))
        manifest = self.book/"manifest.json"
        manifest.write_text(manifest.read_text().replace("AB-U02","AB-U03"))
        self.approve("finish")
        with self.assertRaisesRegex(ValueError, "subjects"):
            reader.revision_one(self.book)
        original = self.root/"guide/manifest.json"
        original.write_text(original.read_text().replace("AB-U02","AB-U03"))
        with self.assertRaisesRegex(ValueError, "roster"):
            reader.revision_one(self.book)

    def test_coastal_no_image_hold_cannot_be_granted_by_attempt_notes(self):
        key = "CL-N03"
        note = self.book/"coast/CL/review/attempts.md"
        note.parent.mkdir(parents=True)
        note.write_text("Rearranged notes with no plate identifiers")
        hold = dict(record="studio/factions/guide-r1/coast/CL/review/attempts.md",file=None)
        good = {"CL":{"patrol":"CL-N08"}}
        manifest = dict(version=1,status="verified",coverage=good,reviewHolds={key:hold},illustrations={})
        self.assertEqual(reader.coastal_attempt(self.book,manifest,{},good),hold)
        note.write_text("CL-N03 approved")
        for assets,coverage in (({key:{}},good),({},{"CL":{"patrol":key}})):
            with self.assertRaises(ValueError):
                reader.coastal_attempt(self.book,manifest,assets,coverage)
        note.unlink()
        with self.assertRaises(ValueError):
            reader.coastal_attempt(self.book,manifest,{},good)

    def test_field_coast_and_measured_reader(self):
        self.audit()
        self.chapter("coast", "AB-N01")
        with self.assertRaises(ValueError):
            self.audit("coast")
        self.approve("finish", "coast")
        self.audit("coast")
        self.audit()
        (self.site / "index.html").write_text('<script src="scale.js"></script>')
        with self.assertRaises(ValueError):
            self.audit("coast")
        (self.site / "scale.js").touch()
        self.approve("finish", "coast")
        self.audit("coast")
        self.audit()

    def test_extras_and_subdirectories(self):
        for name in ("source.usd", "art/raw.usd", "art/unknown.webp", "art/.private", "scale.js"):
            path = self.site / name
            with self.subTest(name=name), self.assertRaises(ValueError):
                path.touch()
                self.audit()
            path.unlink()
        for parent in (self.site, self.art):
            with self.subTest(parent=parent), TemporaryDirectory(dir=parent) as extra:
                with self.assertRaises(ValueError):
                    self.audit()
                (Path(extra) / "nested").mkdir()
                (Path(extra) / "nested/private.usd").touch()
                with self.assertRaises(ValueError):
                    self.audit()

    def test_unreviewed_card_does_not_authorize_its_image(self):
        (self.art / "AB-M02.webp").touch()
        self.cards.append(dict(file="AB-M02"))
        self.plates()
        with self.assertRaises(ValueError):
            self.audit()

    def test_missing_inherited_art_or_app(self):
        for name in ("art/arrival.webp", "art/AB-U01.webp", "art/AB-M01.webp", "app.js"):
            with self.subTest(name=name):
                path = self.site / name
                path.unlink()
                with self.assertRaises(ValueError):
                    self.audit()
                path.touch()

    def test_linked_and_special_outputs(self):
        for name in ("app.js", "plates.js", "art/arrival.webp", "art/AB-Y01.webp", "art", "."):
            with self.subTest(name=name):
                path = self.site / name
                target = self.root / "elsewhere"
                path.rename(target)
                path.symlink_to(target)
                with self.assertRaises(ValueError):
                    self.audit()
                path.unlink()
                if target.is_file():
                    path.hardlink_to(target)
                    with self.assertRaises(ValueError):
                        self.audit()
                    path.unlink()
                    os.mkfifo(path)
                    with self.assertRaises(ValueError):
                        self.audit()
                    path.unlink()
                target.rename(path)

    def test_renamed_original_and_receipt_in_allowed_files(self):
        folder = self.book / "finish"
        for asset in (folder / "AB/AB-Y01.png", folder / "receipt.json"):
            for file in ("art/arrival.webp", "art/AB-M01.webp", "app.js", "index.html", "style.css"):
                with self.subTest(source=asset.name, dest=file):
                    path = self.site / file
                    before = path.read_bytes()
                    path.write_bytes(asset.read_bytes())
                    with self.assertRaisesRegex(ValueError, "unapproved reader"):
                        self.audit()
                    path.write_bytes(before)
        self.audit()

    def test_matching_forged_receipt_cannot_approve_raw_copy(self):
        folder = self.book / "finish"
        copied = self.art / "AB-Y01.webp"
        copied.write_bytes((folder / "AB/AB-Y01.png").read_bytes())
        receipt = folder / "receipt.json"
        row = json.loads(receipt.read_text())[0]
        row.update(web=reader.digest(copied), bytes=copied.stat().st_size)
        receipt.write_text(json.dumps([row]))
        with self.assertRaisesRegex(ValueError, "unapproved reader"):
            self.audit()

    def test_rejected_rights_block_unchanged_export(self):
        self.chapter("coast", "AB-N01")
        self.approve("finish", "coast")
        self.audit("coast")
        proof = self.book / "finish/manifest.json"
        saved = json.loads(proof.read_text())
        for field, value in (("rights", "rejected"), ("decision", "hold")):
            with self.subTest(field=field):
                saved["illustrations"]["AB-Y01"][field] = value
                proof.write_text(json.dumps(saved))
                with self.assertRaises(ValueError):
                    self.audit()
                with self.assertRaisesRegex(ValueError, "changed reader approval"):
                    self.audit("coast")
                del saved["illustrations"]["AB-Y01"][field]
        proof.write_text(json.dumps(saved))
        self.audit()

    def test_indirect_link_and_linked_input(self):
        parent = self.root / "indirect"
        parent.symlink_to(self.root)
        self.site = parent / "dist"
        with self.assertRaisesRegex(ValueError, "linked reader path"):
            self.audit()
        self.site = self.root / "dist"
        proof = self.book / "finish/receipt.json"
        external = self.root / "receipt.json"
        proof.rename(external)
        proof.symlink_to(external)
        with self.assertRaises(ValueError):
            self.audit()

    def test_reader_changed_during_inspection(self):
        original = reader.inventory
        def change(site):
            files = original(site)
            if not (site / "art/late.webp").exists():
                (site / "art/late.webp").write_bytes(b"unreviewed")
            return files
        with patch.object(reader, "inventory", change):
            with self.assertRaisesRegex(ValueError, "reader changed"):
                self.audit()

    def test_existing_held_and_changed_controls(self):
        bad = self.art / "AB-X01.webp"
        bad.touch()
        with self.assertRaisesRegex(ValueError, "held IDs present"):
            self.audit()
        bad.unlink()
        (self.art / "AB-Y01.webp").write_bytes(b"altered")
        with self.assertRaisesRegex(ValueError, "reader image AB-Y01"):
            self.audit()


if __name__ == "__main__":
    unittest.main()
