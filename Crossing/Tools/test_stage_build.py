"""Exercise the real Stage launcher on a private sealed replica, without building or installing.

Keep the release boundary cheap to test on every launcher edit. The Stage owner
must revisit these controls when the production preflight or handoff changes.
"""
import fcntl
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

import workspace


# Only the launcher and its pinned interpreter execute in this replica.
# This scheduler records attempted jobs instead of spawning any of them.
SCHEDULER = r'''
from contextlib import contextmanager, nullcontext
import fcntl
import json
import os
from pathlib import Path
import subprocess
import tempfile

parent = Path.cwd().parents[1]
failure = os.environ.get("STOP")
allocate = tempfile.mkdtemp
tempfile.mkdtemp = lambda **kw: allocate(prefix=kw['prefix'], dir=parent)

def record(name):
    with (parent/"trace").open("a") as stream:
        print(name, file=stream)
    return 42 if name == failure else 0

def preflight(name):
    record("access " + name)

def require_counter_access(name):
    record("counters " + name)

@contextmanager
def producer(name, project):
    record(name)
    try:
        yield {}
    finally:
        record("released")

def slot(resource, **kwargs):
    record("slot " + resource)
    return nullcontext()

def verify_lock(signing):
    with open("Builds/Tools/stage.lock", "a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            if signing:
                return
            raise
        if signing:
            raise RuntimeError("unlocked promotion")

def command(args, *, check, env=None, stdout=None):
    if not check:
        raise RuntimeError("unchecked child")
    signing = args[-1] == "./Tools/sign.sh"
    verify_lock(signing)
    if signing:
        stdout.write(b"signed replica\n")
    helper = Path("Builds/Host/CrossingServer")
    if args[0] == "./Tools/host.sh":
        helper.parent.mkdir(exist_ok=True)
        helper.write_bytes(b"expected helper")
    if args[0] == "./Tools/editor.sh" and failure == "helper":
        helper.write_bytes(b"changed helper")
    if args[0] == "./Tools/editor.sh" and failure in ("source", "settings"):
        path = "ProjectSettings/ProjectSettings.asset" if failure == "settings" else "Tools/build.sh"
        with open(path, "ab") as changed:
            changed.write(b"unreviewed")
    if args[2:3] == ["Tools/stage_smoke.py"]:
        if Path(args[4]).read_bytes() != b"signed replica\n":
            raise RuntimeError("wrong identity")
        name = "menu" if "--menu" in args else "smoke"
        if Path(args[-1]) != Path(args[4]).parent / name:
            raise RuntimeError("wrong receipt path")
    else:
        name = " ".join(args)
    if record(name):
        raise subprocess.CalledProcessError(42, args)

@contextmanager
def process(args, **kwargs):
    verify_lock(False)
    name = " ".join(args)
    class Job:
        def wait(self):
            return record("done " + name)
        @property
        def stdout(self):
            if failure != "no marker":
                yield b"Stage inputs frozen\n"
            if failure == "duplicate":
                yield b"Stage inputs frozen\n"
    record(name)
    yield Job()
'''


class StageBuild(unittest.TestCase):
    stack = "./Tools/python.sh -B Tools/test_scale.py RosterStorage.test_roster_size_never_sets_thread_stack_size"
    fixtures = "./Tools/python.sh -B Tools/checks.py _unit Tools/test_stage_smoke.py"
    compile = "./Tools/check.sh preflight --target checks"
    host = "./Tools/host.sh"
    editor = "./Tools/editor.sh build"
    sign = "./Tools/sign.sh"
    official = "./Tools/check.sh --purpose official"

    def setUp(self):
        self.parent = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.parent/"sealed"
        self.root.mkdir(mode=0o700)
        self.project = self.root/"Crossing"
        tools = self.project/"Tools"
        tools.mkdir(parents=True)
        self.script = tools/"build.sh"
        shutil.copy(Path(__file__).with_name("build.sh"), self.script)
        shutil.copy(Path(workspace.__file__), tools/"workspace.py")
        (tools/"KitTransfer").mkdir()
        shutil.copy(Path(workspace.source_rights.__file__), tools/"KitTransfer/source_rights.py")
        declaration = workspace.source_rights.PRODUCTS
        shutil.copy(declaration, tools/"KitTransfer/products.json")
        for master in json.loads(declaration.read_bytes())["masters"]:
            target = tools/"KitTransfer"/master
            target.parent.mkdir(exist_ok=True, parents=True)
            shutil.copy(declaration.parent/master, target)
        bootstrap = tools/"python.sh"
        bootstrap.write_text('#!/bin/bash\nexec "' + sys.executable + '" -E -s "$@"\n')
        bootstrap.chmod(0o700)
        (self.root/"benchmark").mkdir()
        (self.root/"benchmark/isolation.py").write_text(SCHEDULER)
        (self.project/"ProjectSettings").mkdir()
        (self.project/"ProjectSettings/ProjectSettings.asset").write_text("settings")
        files = workspace.files(self.root)
        self.seal = self.root/workspace.SEAL
        self.seal.write_text(json.dumps(dict(version=1, path=str(self.root), revision="1"*40, changes=[],
            privateSources=workspace.source_rights.inventory_id(),
            device=self.root.stat().st_dev, inode=self.root.stat().st_ino, files=files,
            executables=sorted(key for key in files if os.access(self.root/key, os.X_OK)))))

    def launch(self, *args, stop="", success=False):
        trace = self.parent/"trace"
        trace.write_text("")
        result = subprocess.run([self.script, *args], cwd=self.parent, timeout=10, text=True,
            capture_output=True, env=dict(PATH=os.defpath, STOP=stop))
        self.assertEqual(result.returncode == 0, success, result.stdout + result.stderr)
        events = trace.read_text().splitlines()
        if events:
            self.assertEqual(events[-1], "released")
        if success:
            self.assertIn("build verified", result.stdout)
        else:
            self.assertNotIn("build verified", result.stdout)
        return events

    def test_local_never_requests_release_jobs(self):
        for warm, args in ((False, ()), (True, ("--purpose", "local"))):
            if warm:
                (self.project/"Library/ScriptAssemblies").mkdir(parents=True)
            events = self.launch(*args, success=True)
            self.assertEqual(events, ["stage-build", "access editor", "counters editor", "slot light",
                self.stack, self.fixtures, "./Tools/python.sh -B Tools/toolchain.py editor",
                "./Tools/python.sh -B Tools/toolchain.py sign", self.compile, self.host,
                self.editor, "slot light", self.sign, "smoke", "menu", "released"])

    def test_unknown_or_implicit_official_rejected_before_any_job(self):
        for args in (("--purpose", "other"), ("--purpose",), ("--openings", "/receipt"),
                     ("--purpose", "local", "--openings", "/receipt"),
                     ("--purpose", "official", "--openings", "relative"), ("--purpose", "official", "extra")):
            self.assertEqual(self.launch(*args), [])
        self.seal.unlink()
        self.assertEqual(self.launch(), [])

    def test_local_changes_cannot_enter_official_build(self):
        seal = json.loads(self.seal.read_text())
        self.seal.write_text(json.dumps(dict(seal, changes=[["Crossing/Tools/build.sh", "original", "local"]])))
        self.assertEqual(self.launch("--purpose", "official"), ["stage-build", "released"])
        self.assertIn(self.sign, self.launch(success=True))

    def test_official_requires_frozen_jobs_and_both_results(self):
        receipt = self.parent/"a receipt"
        args = ("--purpose", "official", "--openings", str(receipt))
        self.assertNotIn(self.host, self.launch(*args))
        receipt.write_text("checked by official dispatcher")
        full = self.official + " --openings " + str(receipt)
        joined = self.launch(*args, success=True)
        self.assertEqual(joined[joined.index(full):], [full, self.editor, "done " + full,
            "done " + self.editor, "slot light", self.sign, "smoke", "menu", "released"])
        for cause in ("no marker", "duplicate", "done " + full, "done " + self.editor):
            events = self.launch(*args, stop=cause)
            self.assertNotIn(self.sign, events)
            if cause == "no marker":
                self.assertNotIn(self.editor, events)
            if cause.startswith("done "):
                self.assertIn("done " + self.editor, events)
                self.assertIn("done " + full, events)

    def test_failures_stop_dependents_and_release_locks(self):
        for job in (self.stack, self.fixtures, self.compile, self.host, self.editor, self.sign, "smoke", "menu"):
            with self.subTest(job=job):
                history = self.launch(stop=job)
                self.assertEqual(history[-2], job)
                self.assertNotIn(self.official, history)
        self.launch(success=True)

    def test_busy_destination_and_diagnostic_import(self):
        path = self.project/"Builds/Tools"
        path.mkdir(parents=True)
        for name in ("stage.lock", "stage-workspace.lock"):
            with (path/name).open("a") as other:
                fcntl.flock(other, fcntl.LOCK_EX)
                self.assertNotIn(self.stack, self.launch())
        (self.project/"Library").mkdir()
        (self.project/"Library"/workspace.WARM_MARKER).touch()
        self.assertNotIn(self.stack, self.launch())

    def test_changed_source_cannot_be_signed(self):
        self.assertNotIn(self.sign, self.launch(stop="helper"))
        for key, cause in (("ProjectSettings/ProjectSettings.asset", "settings"), ("Tools/build.sh", "source")):
            path = self.project/key
            before = path.read_bytes()
            events = self.launch(stop=cause)
            self.assertIn(self.editor, events)
            self.assertNotIn(self.sign, events)
            self.assertNotIn(self.host, self.launch())
            path.write_bytes(before)


if __name__ == "__main__":
    unittest.main()
