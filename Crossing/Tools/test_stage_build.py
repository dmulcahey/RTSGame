"""Exercise the real Stage launcher on a private sealed replica, without building or installing.

Keep the release boundary cheap to test on every launcher edit. The Stage owner
must revisit these controls when the production preflight or handoff changes.
"""
import fcntl
import inspect
import json
import os
from pathlib import Path
import plistlib
import shlex
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest

import checks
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
import sys
import tempfile

from checks import UNIT_COMPLETED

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

def verify_lock():
    with open("Builds/Tools/stage.lock", "a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return
        raise RuntimeError("unlocked Stage")

def command(args, *, check, env=None, stdout=None, stderr=None, pass_fds=()):
    if not check:
        raise RuntimeError("unchecked child")
    signing = args[-1] == "./Tools/sign.sh"
    verify_lock()
    if signing or args == ["./Tools/editor.sh", "build"] or args[2:3] == ["Tools/stage_smoke.py"]:
        if len(pass_fds) != 1 or env.get("CROSSING_STAGE_LOCK_FD") != str(pass_fds[0]) or not os.path.samestat(
                os.fstat(pass_fds[0]), Path("Builds/Tools/stage.lock").stat()):
            raise RuntimeError("wrong inherited Stage lock")
    elif pass_fds:
        raise RuntimeError("unexpected Stage lock outside signing")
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
        # The real children print these after closing their own receipt.
        if name == "smoke":
            print("Stage offline lifecycle", "a"*64)
        else:
            print("Stage offline watch", "b"*64)
    else:
        name = " ".join(args)
    if record(name):
        raise subprocess.CalledProcessError(42, args)
    if args[2:4] == ["Tools/checks.py", "_unit"] and failure == "fixture exits early":
        subprocess.run([sys.executable, "-c", "import os; os._exit(0)"], check=True, stderr=stderr)
    elif args[2:4] == ["Tools/checks.py", "_unit"] or (
            args[2:3] == ["Tools/test_scale.py"] and failure == "fixture exits early"):
        digest = json.loads(Path("../.crossing-source.json").read_text())["files"]["Crossing/Tools/test_stage_smoke.py"]
        (stderr if stderr is not None else stdout).write((UNIT_COMPLETED + digest + "\n").encode())

@contextmanager
def process(args, **kwargs):
    verify_lock()
    if args == ["./Tools/editor.sh", "build"]:
        fd, = kwargs["pass_fds"]
        if kwargs["env"].get("CROSSING_STAGE_LOCK_FD") != str(fd) or not os.path.samestat(
                os.fstat(fd), Path("Builds/Tools/stage.lock").stat()):
            raise RuntimeError("wrong inherited Stage Editor lock")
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
        shutil.copy(Path(workspace.__file__).with_name("stage_guard.py"), tools/"stage_guard.py")
        (tools/"checks.py").write_text(
            f"UNIT_COMPLETED = {checks.UNIT_COMPLETED!r}\n" + inspect.getsource(checks.unit_completed))
        (tools/"test_stage_smoke.py").write_text("# inert Stage provider\n")
        (tools/"KitTransfer").mkdir()
        source_rights = tools/"KitTransfer/source_rights.py"
        shutil.copy(Path(workspace.source_rights.__file__), source_rights)
        declaration = workspace.source_rights.PRODUCTS
        shutil.copy(declaration, tools/"KitTransfer/products.json")
        # The replica has no registry. Pin the parent's reviewed manifest;
        # the actual rights and source readers still verify its copied bytes.
        reviewed = workspace.source_rights._reviewed_digest()
        with source_rights.open("a") as fixture:
            fixture.write(f"\ndef _reviewed_digest():\n    return {reviewed!r}\n")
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
            import stage_smoke
            self.assertIn("build verified", result.stdout)
            build_log = self.parent / "build.log"
            build_log.write_text(result.stdout)
            proof, = (Path(line.removeprefix("Stage evidence ")) for line in result.stdout.splitlines()
                      if line.startswith("Stage evidence "))
            self.assertEqual(stage_smoke.build_anchors(build_log, proof),
                             (workspace.sha(self.seal), "a"*64, "b"*64))
            build_log.write_text(result.stdout.replace("Stage offline lifecycle", "Missing lifecycle"))
            with self.assertRaisesRegex(ValueError, "Missing, malformed or duplicate build anchor"):
                stage_smoke.build_anchors(build_log, proof)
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

    def test_zero_exit_without_completed_provider_stops_stage(self):
        events = self.launch(stop="fixture exits early")
        self.assertEqual(events[-2:], [self.fixtures, "released"])
        self.assertNotIn(self.compile, events)
        self.assertNotIn(self.editor, events)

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


class ReviewHud(unittest.TestCase):
    def setUp(self):
        self.parent = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.script = self.parent / "Crossing/Tools/review-hud.sh"
        self.script.parent.mkdir(parents=True)
        shutil.copy2(workspace.ROOT / "Crossing/Tools/review-hud.sh", self.script)
        # Run the exact shell body with the test interpreter against private data.
        # The fault replaces a fixture directory after the temporary plist is flushed.
        bootstrap = r'''
import os, subprocess, sys
from pathlib import Path
source, _, _, _, supplied = sys.argv[1:]
app = Path(supplied)
sys.argv[:] = ["-", source, supplied]
def fixture_temp_base(command, *, text):
    if command != ["/usr/bin/getconf", "DARWIN_USER_TEMP_DIR"] or not text:
        raise AssertionError(command)
    return str(app.parent.parent)
subprocess.check_output = fixture_temp_base
if app.name == "interrupted.app":
    original_fsync = os.fsync
    def replace_contents(fd):
        original_fsync(fd)
        contents = app / "Contents"
        contents.rename(app / "CheckedContents")
        contents.symlink_to(app.parent / "sibling", target_is_directory=True)
    os.fsync = replace_contents
exec(compile(sys.stdin.read(), "review-hud.sh", "exec"))
'''
        python = self.script.with_name("python.sh")
        command = shlex.join([sys.executable, "-I", "-B", "-c", bootstrap, str(workspace.ROOT)])
        python.write_text('#!/bin/bash\nexec ' + command + ' "$@"\n')
        python.chmod(0o700)
        self.original = {"Keep": [1, "owned fixture"], "LSEnvironment": {"OTHER": "kept", "MTL_HUD_ENABLED": "0"}}

    def plist(self, name, fmt):
        path = self.parent / name / "Contents/Info.plist"
        path.parent.mkdir(parents=True)
        path.write_bytes(plistlib.dumps(self.original, fmt=fmt))
        path.chmod(0o640)
        return path

    def update(self, path):
        return subprocess.run([self.script, path.parents[1]], cwd=self.parent, env=dict(PATH=os.defpath),
                              capture_output=True, text=True, timeout=10)

    def test_hud_preserves_plist_format_and_is_idempotent(self):
        for fmt, magic in ((plistlib.FMT_XML, b"<?xml"), (plistlib.FMT_BINARY, b"bplist00")):
            with self.subTest(format=fmt):
                path = self.plist(fmt.name + ".app", fmt)
                before = path.stat()
                result = self.update(path)
                self.assertEqual(result.returncode, 0, result.stderr)
                raw, after = path.read_bytes(), path.stat()
                self.assertTrue(raw.startswith(magic))
                expected = dict(self.original, LSEnvironment={"OTHER": "kept", "MTL_HUD_ENABLED": "1"})
                self.assertEqual(plistlib.loads(raw), expected)
                self.assertEqual((after.st_uid, stat.S_IMODE(after.st_mode)), (before.st_uid, 0o640))
                self.assertFalse(os.path.samestat(before, after))
                result = self.update(path)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertTrue(os.path.samestat(after, path.stat()))
                self.assertEqual(path.stat().st_mtime_ns, after.st_mtime_ns)
                self.assertEqual(path.read_bytes(), raw)

    def test_hud_refuses_replaced_contents_before_publication(self):
        path = self.plist("interrupted.app", plistlib.FMT_BINARY)
        sibling = self.parent / "sibling/Info.plist"
        sibling.parent.mkdir()
        saved = path.read_bytes()
        sibling.write_bytes(saved)
        result = self.update(path)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Changed review directory", result.stderr)
        checked = path.parents[1] / "CheckedContents/Info.plist"
        self.assertEqual(sibling.read_bytes(), saved)
        self.assertEqual(checked.read_bytes(), saved)
        self.assertEqual(list(checked.parent.iterdir()), [checked])


if __name__ == "__main__":
    unittest.main()
