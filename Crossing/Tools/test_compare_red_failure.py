"""Synthetic comparator controls, not gameplay evidence."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import uuid

from compare_red_failure import compare


def write(folder, name, value):
    path = folder / name
    path.write_bytes(value if isinstance(value, bytes) else json.dumps(value).encode())
    path.chmod(0o600)


def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


class RedFailureComparison(unittest.TestCase):
    selector = "RIDGE_ROLES.DuelChecks.LandmarkChecks.P.0"
    recipe = "project-road-p-0"

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.old, self.new = [self.bundle(name, origin) for name, origin in
                              (("old", "ProjectRoad"), ("restored", self.recipe))]
        self.cut, self.new_cut = [self.preparation(name, retired) for name, retired in
                                  (("cut", False), ("regenerated", True))]

    def seal(self, folder):
        order = ["case.json", "history.rcm", "checkpoint.rcm", "failure.json", "recent.json"]
        evidence = sha("\n".join(name + " " + sha((folder / name).read_bytes()) for name in order).encode())
        write(folder, "managed.json", dict(format=1, evidence=evidence))

    def bundle(self, name, origin):
        folder = self.root / name
        folder.mkdir(mode=0o700)
        suite, family = self.selector.split(".", 1)
        message = "No clearance for Heavy"
        write(folder, "case.json", dict(format=2, suite=suite, family=family, name=family,
              reproduce=f"Tools/scenario.sh suite {suite}", matches=1, hosts=0, origin=origin,
              build=str(uuid.uuid4()), expected=None, actual=message, message=message, controls={}))
        write(folder, "failure.json", dict(reason="InvalidOperationException", expected=None,
              actual=message, message=message, related=False, failingTick=113, operation=14,
              lastValidOperation=14, checkpoint=0, checkpointOperation=0,
              recording=dict(EndTick=113, InputCount=14, FinalFingerprint="same")))
        write(folder, "history.rcm", b"synthetic full history")
        write(folder, "checkpoint.rcm", b"synthetic checkpoint")
        write(folder, "recent.json", {})
        self.seal(folder)
        return folder

    def preparation(self, name, retired):
        folder = self.root / name
        folder.mkdir()
        archive = b"synthetic captured cut"
        write(folder, "original.rcm", archive)
        inputs = {"Opening": {"CapturedArchiveSha256": sha(archive)}} if retired else {"Typed": "values"}
        write(folder, "inputs.json", inputs)
        write(folder, "expected.json", dict(boundary="paid setup", applied=8,
              inputType="Data" if retired else "Provisional"))
        write(folder, "source.json", dict(format=1, origin="simulator-generated", recipe=self.recipe,
              simulation=10, state=10, Seed=0, Staged=True, EndTick=90, FinalFingerprint="cut",
              archiveSha256=sha(archive), inputsSha256=sha((folder/"inputs.json").read_bytes()),
              expectedSha256=sha((folder/"expected.json").read_bytes())))
        return folder

    def compare(self):
        return compare(self.selector,self.old,self.new,self.cut,self.new_cut)

    def test_exact_red_conversion_equivalence(self):
        proof = self.compare()
        self.assertEqual((proof["tick"],proof["applied"]),(113,14))
        self.assertEqual(proof["reason"],"InvalidOperationException")

    def test_unsealed_history_refuses(self):
        write(self.new,"history.rcm",b"changed")
        with self.assertRaisesRegex(ValueError,"pin"):
            self.compare()

    def test_resealed_different_history_or_checkpoint_refuses(self):
        for name in ("history.rcm", "checkpoint.rcm"):
            with self.subTest(name=name):
                write(self.new,name,b"changed")
                self.seal(self.new)
                with self.assertRaisesRegex(ValueError,"bytes differ"):
                    self.compare()
                write(self.new,name,(self.old/name).read_bytes())
                self.seal(self.new)

    def test_same_type_different_failure_refuses(self):
        failure = json.loads((self.new/"failure.json").read_bytes())
        case = json.loads((self.new/"case.json").read_bytes())
        failure["message"] = failure["actual"] = case["message"] = case["actual"] = "Different clearance failure"
        write(self.new,"failure.json",failure)
        write(self.new,"case.json",case)
        self.seal(self.new)
        with self.assertRaisesRegex(ValueError,"Different actual failure"):
            self.compare()

    def test_same_failure_different_cursor_refuses(self):
        failure = json.loads((self.new/"failure.json").read_bytes())
        failure["operation"] = failure["lastValidOperation"] = failure["recording"]["InputCount"] = 15
        write(self.new,"failure.json",failure)
        self.seal(self.new)
        with self.assertRaisesRegex(ValueError,"Different actual failure"):
            self.compare()

    def test_related_or_divergent_failure_refuses(self):
        write(self.new,"divergence.json",{})
        with self.assertRaisesRegex(ValueError,"divergent"):
            self.compare()

    def test_changed_preparation_companion_refuses(self):
        write(self.new_cut,"inputs.json",{"Opening":{"CapturedArchiveSha256":"wrong"}})
        with self.assertRaisesRegex(ValueError,"Changed preparation"):
            self.compare()


if __name__ == "__main__":
    unittest.main()
