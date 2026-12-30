"""Inspect signed build copies and historical records. Never install or launch a player."""
from __future__ import annotations

import argparse
import collections
from contextlib import contextmanager, ExitStack, nullcontext
import ctypes
import fcntl
import hashlib
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import signal
import stat
import struct
import subprocess
import sys
import tempfile
from typing import TypedDict, cast

from check_inputs import read_manifest

ROOT = Path(__file__).resolve().parents[4]
sys.path.insert(0, str(ROOT / "Crossing/Tools"))
import player_native
import stage_guard
import toolchain
from KitTransfer import source_rights
from workspace import input_path, is_digest, relative, require, require_stage_library, sha, unique

APP = "The Crossing.app"
GUIDE = {"settings.html", "review.html", "rules.txt", "catalogue.tsv"}
RULE_EXPORT = {"reference.json", "catalogue.tsv", "rules.txt"}
HELPER_SUITES = ("RIDGE_FOCUS", "SAVE_HOST", "RECORDED_PAIR", "ROLE_HOST")
PLAYER, HOST, PLUGIN = "MacOS/The Crossing", "Helpers/CrossingServer", "PlugIns/CrossingWindow.bundle"
BINARIES = (PLAYER, HOST, PLUGIN)
BUNDLE = "games.meridian.crossing"
BOOT = "Resources/Data/boot.config"
SETTINGS = {"gfx-enable-gfx-jobs": "1", "gfx-enable-native-gfx-jobs": "1", "gfx-threading-mode": "4",
            "wait-for-native-debugger": "0", "hdr-display-enabled": "1"}
MODULES = ("Assembly-CSharp.dll", "Crossing.Core.dll", "Crossing.Link.dll", "Crossing.PlantCommands.dll")
REQUIRED = ("OpenLibrary", "RidgeFabrication", "RecordedMatch", "RidgeScale", "RidgeCapacity",
            "DirectiveCodec", "RidgeGangway")
GPU_PROBES = player_native.GPU_PROBES
PRIVATE = ("RidgeReview HarborProof OperationProof RouteProof PairProof SoloProof DiagnosticPacket "
           "WatchProof Rehearsal PlayerArchive ProbeHistory MatchLibraryProof ScenarioCommand "
           "Atlas12Scale Atlas12Capture Atlas12Boarding Atlas12Stops ProofStage RidgeScaleProof "
           "WatchDigest WatchStop ReplayFrames RidgeWatchWorkload ReplaySequence CheckStopAudiences "
           "WatchMetal ScaleSession StopFingerprint").split() + list(player_native.WATCH_PROBES)


def private(path):
    """Only canonical, private temporary trees can supply executable or mutable fixtures."""
    path = Path(path).absolute()
    bases = {Path("/private/tmp"), Path("/tmp")}
    if sys.platform == "darwin":
        bases.add(Path(subprocess.check_output(["/usr/bin/getconf", "DARWIN_USER_TEMP_DIR"], text=True).strip()).resolve())
    require(any(p in path.parents for p in bases) and ".." not in path.parts and
            not any(p.endswith(".app") for p in path.parts), "Expected an isolated temporary directory")
    require(path.resolve(strict=True) == path and path.is_dir(), "Unexpected link or directory")
    info = path.stat()
    require(info.st_uid == os.getuid() and not info.st_mode & 0o077, "Expected private owner and mode 700")
    return path


def inventory(folder):
    require(folder.is_dir() and folder.resolve() == folder, "Missing or linked fixture")
    rows = {}
    for base, dirs, names in os.walk(folder, onerror=raise_error):
        for name in dirs + names:
            p = Path(base) / name
            key = relative(p.relative_to(folder).as_posix())
            info = p.lstat()
            require(info.st_uid == os.getuid(), f"Unexpected owner for {key}")
            if stat.S_ISDIR(info.st_mode):
                rows[key] = ["directory"]
            else:
                require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, f"Unexpected link or special file {key}")
                rows[key] = ["file", info.st_size, sha(p), stat.S_IMODE(info.st_mode)]
    return rows


def raise_error(exc):
    raise exc


def match(actual, expected, label):
    changed = sorted(k for k in actual.keys() | expected.keys() if actual.get(k) != expected.get(k))
    require(not changed, f"{label} mismatch: {changed[:3]}")


def load(folder, name):
    return json.loads(input_path(folder, name).read_bytes(), object_pairs_hook=unique)


def commit_id(value):
    require(isinstance(value, str) and re.fullmatch("[0-9a-f]{40}", value), "Expected full commit")
    return value


def validate_receipt(data, revision):
    """The unversioned signed receipt is schema 1. Its location is never used."""
    require(data.get("version", 1) == 1 and data["commit"] == commit_id(revision), "Wrong receipt version or commit")
    rows = data["files"]
    require(isinstance(rows, dict) and rows, "Invalid payload inventory")
    require(data["details"]["CFBundleIdentifier"] == BUNDLE and data["details"]["CFBundleName"] == APP[:-4],
            "Wrong application identity")
    for key, row in rows.items():
        require(relative(key).split("/")[0] == "Contents", "Wrong application root")
        if row != ["directory"]:
            require(len(row) == 4 and row[0] == "file" and type(row[1]) is int and row[1] >= 0 and
                    re.fullmatch("[0-9a-f]{64}", row[2]) and type(row[3]) is int and 0 <= row[3] <= 0o777,
                    f"Invalid file receipt for {key}")
        require(key == "Contents" or rows.get(str(Path(key).parent)) == ["directory"], "Missing directory")
    require(dict(collections.Counter(r[0] for r in rows.values())) == data["counts"], "Wrong receipt counts")
    for key in BINARIES:
        row = rows["Contents/" + key]
        require(row[0] == "file" and row[1] and row[3] & 0o100, f"Wrong binary mode for {key}")
    return rows


def history(folder, commit=None, build=None, staged=False):
    """Inspect evidence only. Historical path, rollback and location fields are inert."""
    folder = folder.absolute()
    require(folder.resolve() == folder and not any(p.endswith(".app") for p in folder.parts), "Linked or app path")
    stem = "staged" if staged else "installed"
    record = load(folder, stem + ".json")
    require(record.get("version", 1) == 1, "Unsupported historical version")
    if commit:
        require(record["revision"] == commit_id(commit) and record["status"] in (("staged",) if staged else ("verified", "installed")),
                "Wrong historical commit or status")
        count, digest = record["files"], record["manifestSHA256"]
    else:
        require(not staged and build and record["build"] == build and "revision" not in record, "Wrong historical build")
        count, digest = record["installedFiles"], record["installedManifestSHA256"]
    manifest = input_path(folder, stem + "-files.json.gz")
    require(sha(manifest) == digest, "Wrong historical manifest digest")
    entries = read_manifest(manifest)
    require(len(entries) == count, "Wrong historical file count")
    signed = record["signed"]
    require(re.fullmatch("[a-f0-9]{40}", signed["cdhash"]), "Invalid signature receipt")
    prefix = APP + "/Contents/"
    for name in BINARIES:
        require(prefix + name in entries, f"Missing historical binary {name}")
    if "binaries" in signed:
        require(set(BINARIES) <= signed["binaries"].keys() and signed["threading"] == "gfx-threading-mode=4"
                and signed["environment"] == {"MTL_HUD_ENABLED": "1"}, "Wrong historical release settings")
        for name, value in {**signed["binaries"], "Info.plist": signed["infoSHA256"], BOOT: signed["bootSHA256"]}.items():
            require(entries[prefix + relative(name)] == value, f"Wrong historical binary {name}")
    else:
        rows = validate_receipt(load(folder, "receipt.json"), commit)
        expected = {APP + "/" + k: r[2] for k, r in rows.items() if r[0] == "file"}
        require(set(record["companion"]) == GUIDE, "Wrong companion set")
        match(entries, {**expected, **record["companion"]}, "Historical payload")
        sig = input_path(folder, "codesign.txt").read_text().splitlines()
        require("CDHash=" + signed["cdhash"] in sig and "Identifier=" + BUNDLE in sig and
                "Signature=adhoc" in sig, "Wrong historical signature")
    return {"identity": commit or build, "files": count, "cdhash": signed["cdhash"], "scope": "historical evidence"}


def signature(app, tools):
    for path in (app, app / "Contents" / HOST):
        toolchain.run(tools["codesign"], "--verify", "--strict", "--deep", path)
    details = subprocess.check_output([tools["codesign"], "-d", "--verbose=4", app],
                                      stderr=subprocess.STDOUT, text=True, timeout=20).splitlines()
    require("Signature=adhoc" in details and "Identifier=" + BUNDLE in details, "Wrong signature identity")
    hashes = [line[7:] for line in details if re.fullmatch("CDHash=[a-f0-9]{40}", line)]
    require(len(hashes) == 1, "Missing or ambiguous CDHash")
    return hashes[0]


def player_markers(native, metadata, bindings):
    # Unity 6000.7 GlobalMetadataFileInternals.h, v112. Read identifiers, never user-facing literals.
    blob = metadata.read_bytes()
    header = 8 + 45 * 12  # magic, version, then 45 (offset, size, count) sections
    require(len(blob) >= header and struct.unpack_from("<II", blob) == (0xFAB11BAF, 112),
            "Unsupported IL2CPP metadata header")
    sections = list(struct.iter_unpack("<III", blob[8:header]))
    end = header
    for start, size, _ in sections:
        require(end <= start <= len(blob) - size, "Invalid IL2CPP metadata section")
        end = start + size
    start, size, count = sections[2]
    require(size and count and blob[start + size - 1] == 0, "Invalid IL2CPP identifiers")
    names = set(blob[start:start + size].split(b"\0"))
    for marker in (*MODULES, *bindings.ordinary, *REQUIRED):
        require(marker.encode() in names, f"Missing {marker} in IL2CPP metadata")
    for marker in (*PRIVATE, *GPU_PROBES):
        require(marker.encode() not in names, f"Private overlay {marker} in IL2CPP metadata")

    # The stripped GameAssembly still names each generated module and native binding.
    # Private GPU entry points may be exported by the plug-in but never imported here.
    code = native.read_bytes()
    for marker in (*MODULES, *bindings.ordinary):
        require(b"\0" + marker.encode() + b"\0" in code, f"Missing {marker} in GameAssembly")
    for marker in player_native.PRIVATE_BINDINGS:
        require(marker.encode() + b"\0" not in code, f"Private overlay {marker} in GameAssembly")


# Output roles of the pinned macOS IL2CPP exporter. A new exporter or loose
# asset needs inspection before distribution. Data paths in StreamingAssets
# are commissioned separately by the exact per-project content inventory.
PLAYER_OUTPUTS = {
    "Helpers/CrossingServer", "MacOS/The Crossing", "PlugIns/CrossingWindow.bundle",
    "PlugIns/lib_burst_generated.bundle", "Frameworks/GameAssembly.dylib", "Frameworks/UnityPlayer.dylib",
    "Info.plist", "_CodeSignature/CodeResources", "Resources/DefaultPreferences.plist",
    "Resources/MainMenu.nib/designable.nib", "Resources/MainMenu.nib/keyedobjects.nib",
    "Resources/PrivacyInfo.xcprivacy",
} | {"Resources/Data/" + name for name in (
    "Resources/unity default resources", "Resources/unity_builtin_extra", "RuntimeInitializeOnLoads.json",
    "ScriptingAssemblies.json", "app.info", "boot.config", "globalgamemanagers",
    "globalgamemanagers.assets", "globalgamemanagers.assets.resS", "il2cpp_data/Metadata/global-metadata.dat",
    "il2cpp_data/Resources/mscorlib.dll-resources.dat", "level0", "resources.assets",
    "resources.assets.resS", "sharedassets0.assets", "sharedassets0.assets.resS",
)}


def product_files(app):
    files = inventory(app)
    approval = source_rights.check_exports(
        ((key, row[2], app/key) for key, row in files.items() if row[0] == "file"), package=True)
    for key, row in files.items():
        if row[0] != "file" or key.startswith("Contents/Resources/Data/StreamingAssets/"):
            continue
        require(key.startswith("Contents/") and key[len("Contents/"):] in PLAYER_OUTPUTS,
                "Ambiguous player backend or unreviewed package input: " + key)
    return files, approval


def _approved_stage(stage, review):
    files, approval = product_files(stage)
    require(approval == review, "Changed Stage approval")
    return files


@contextmanager
def _signing_interrupts():
    """Unwind the Stage transaction on ordinary launcher shutdown signals."""
    received = None

    def interrupt(signum, _):
        nonlocal received
        if received is None:
            received = signum
            raise SystemExit(128 + signum)

    with ExitStack() as restore:
        for signum in (signal.SIGTERM, signal.SIGHUP):
            restore.callback(signal.signal, signum, signal.signal(signum, interrupt))
        yield


def _stage_exchange_record(stage, pending, original_id, pending_id, original, result, parents):
    """Keep recoverable identities if a process exits without unwinding."""
    original_sha = hashlib.sha256(json.dumps(original, sort_keys=True).encode()).hexdigest()
    journal = pending.parent / "exchange.json"
    with journal.open("x") as output:
        os.fchmod(output.fileno(), 0o600)
        json.dump({"version": 1, "stage": str(stage), "pending": str(pending),
                   "prior": {"device": original_id.st_dev, "inode": original_id.st_ino,
                             "payloadSHA256": original_sha},
                   "incoming": {"device": pending_id.st_dev, "inode": pending_id.st_ino,
                                "signed": result}}, output, sort_keys=True)
        output.flush()
        os.fsync(output.fileno())
    for fd in parents:
        os.fsync(fd)
    print(f"Stage exchange recovery: {journal}", file=sys.stderr, flush=True)


def sign_stage(root, *, inherited_lock=None, receipt_stream=None):
    """Sign and independently verify disposable copies before replacing the owned Stage."""
    import workspace
    root = private(root)
    project = root / "Crossing"
    stage = project / "Builds/Stage" / APP
    with stage_guard.hold(project, inherited=inherited_lock) as lock, _signing_interrupts(), \
            ExitStack() as scratch, ExitStack() as custody:
        # Use the owned Stage filesystem for the final atomic exchange. Keep
        # the original bundle in the hidden directory until readback succeeds.
        with workspace.package_inputs(root) as review:
            require_stage_library(project)
            original = _approved_stage(stage, review)
            original_id = stage.lstat()
            directory = private(Path(tempfile.mkdtemp(prefix=".stage-sign-", dir=stage.parent)))
            directory_id = directory.lstat()
            scratch.callback(_remove_stage_scratch, directory, directory_id)
            stage_parent = stage.parent.lstat()
            pending = directory / APP
            signed_dir = scratch.enter_context(tempfile.TemporaryDirectory(prefix="crossing-sign-"))
            peer = private(Path(signed_dir).resolve()) / APP
            tools = toolchain.resolve("sign", project)["paths"]
            copy_flags = ("--noextattr", "--norsrc")
            toolchain.run(tools["ditto"], *copy_flags, stage, peer)
            match(inventory(peer), original, "Unsigned Stage copy")
            helper = peer / "Contents" / HOST
            helper.parent.mkdir(exist_ok=True)
            shutil.copy2(input_path(project, "Builds/Host/CrossingServer"), helper)
            toolchain.run(project / "Tools/review-hud.sh", peer)
            for path in (*sorted((peer / "Contents/Frameworks").glob("*.dylib")),
                         *sorted((peer / "Contents/PlugIns").glob("*.bundle")), helper, peer):
                toolchain.run(tools["codesign"], "--force", "--sign", "-", path)
            toolchain.run(tools["ditto"], *copy_flags, peer, pending)
            payload, result = _inspect_signed_copies(project, pending, peer, tools)
            require(result["productReview"] == review, "Product approval changed while signing")
            resources = "Contents/Resources/"
            match({k: v for k, v in payload.items() if k.startswith(resources)},
                  {k: v for k, v in original.items() if k.startswith(resources)}, "Signed Stage resources")
            pending_id = pending.lstat()

        paths = ((stage.parent, stage_parent), (directory, directory_id))
        parents = []
        try:
            # package_inputs has completed its end-of-lease source and
            # registration checks. No Stage mutation can precede those checks.
            for path, info in paths:
                fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW)
                custody.callback(os.close, fd)
                require(os.path.samestat(os.fstat(fd), info), "Changed Stage custody")
                parents.append(fd)
            match(inventory(stage), original, "Original Stage")
            match(inventory(pending), payload, "Pending Stage")
            require(os.path.samestat(stage.lstat(), original_id) and
                    os.path.samestat(pending.lstat(), pending_id), "Changed Stage identity")
            _stage_exchange_record(stage, pending, original_id, pending_id, original, result, parents)
            require(source_rights.inventory_id() == review, "Product approval changed before Stage publication")
            lock.check()
            exchange(stage, pending, parents=parents)
            require(os.path.samestat(stage.lstat(), pending_id) and
                    os.path.samestat(pending.lstat(), original_id), "Ambiguous Stage exchange")
            require(source_rights.inventory_id() == review, "Product approval changed after Stage exchange")
            lock.check()
            if receipt_stream is not None:
                print(json.dumps(result, sort_keys=True), file=receipt_stream, flush=True)
        except BaseException:
            recovery = scratch.pop_all()
            try:
                require(_same_stage_entry(stage.parent, stage_parent) and _same_stage_entry(directory, directory_id),
                        "Changed Stage custody")
                if _same_stage_entry(stage, pending_id) and _same_stage_entry(pending, original_id):
                    exchange(stage, pending, parents=parents)
                require(_same_stage_entry(stage, original_id), "Ambiguous Stage exchange")
            except (OSError, ValueError) as exc:
                raise ValueError(f"Preserve Stage recovery at {directory}: {exc}") from exc
            recovery.close()
            raise
        return result


def _same_stage_entry(path, info):
    try:
        return os.path.samestat(path.lstat(), info)
    except FileNotFoundError:
        return False


def _remove_stage_scratch(directory, info):
    if _same_stage_entry(directory, info):
        shutil.rmtree(directory)


def inspect(app, tools, *, bindings=None):
    data = app / "Contents"
    files, approval = product_files(app)
    info = plistlib.loads((data / "Info.plist").read_bytes())
    require(info["CFBundleIdentifier"] == BUNDLE and info["CFBundleName"] == APP[:-4] and
            info["CFBundleExecutable"] == APP[:-4], "Wrong application identity")
    lines = (data / BOOT).read_text().splitlines()
    require(info.get("LSEnvironment") == {"MTL_HUD_ENABLED": "1"} and
            all([s for s in lines if s.partition("=")[0].strip() == key] == [f"{key}={value}"]
                for key, value in SETTINGS.items()), "Wrong release settings")
    native, metadata = player_native.verify_player(data)
    require(not (data / "Resources/Data/Managed/Crossing.PlantCommands.dll").exists(), "Ambiguous player backend")
    for key in (*BINARIES, "Frameworks/UnityPlayer.dylib", "Frameworks/GameAssembly.dylib"):
        path = data / key
        kind = "bundle" if key == PLUGIN else "executable"
        if key.endswith(".dylib"):
            kind = "dynamically linked shared library"
        require(os.access(path, os.X_OK) and toolchain.run(tools["file"], "-b", path) ==
                f"Mach-O 64-bit {kind} arm64", f"Wrong native binary {key}")
    if bindings is None:
        bindings = player_native.Bindings()
    bindings.check_exports(data / PLUGIN)
    player_markers(native, metadata, bindings)
    return files, signature(app, tools), approval


@contextmanager
def _signed_stage(root, peer):
    """Keep Stage stable through the comparison and any fixture snapshot."""
    root, peer = private(root), private(peer)
    import workspace
    with workspace.package_inputs(root) as rights, stage_guard.hold(
            root / "Crossing", inherited=stage_guard.inherited_descriptor(), shared=True) as stage:
        result = _compare_signed_payload(root, peer)
        require(result["productReview"] == rights, "Product approval changed while signing")
        yield result
        stage.check()


def signed(root, peer):
    """Compare final signed scratch against the copied stage, including the current native inputs."""
    with _signed_stage(root, peer) as result:
        return result


def _compare_signed_payload(root, peer):
    """Check the binary comparison independently on throwaway copies as well."""
    project = root / "Crossing"
    require_stage_library(project)
    stage = project / "Builds/Stage" / APP
    source = peer / APP
    tools = toolchain.resolve("sign")["paths"]
    return _inspect_signed_copies(project, stage, source, tools)[1]


def _inspect_signed_copies(project, stage, source, tools):
    require(not stage.samefile(source), "Need an independent signed copy")
    expected = inventory(source)
    actual, code, approval = inspect(stage, tools, bindings=player_native.Bindings(project))
    match(actual, expected, "Signed stage")
    require(code == signature(source, tools), "Different copied signature")
    # Re-sign independent copies, since the ad hoc signatures change the build bytes.
    with tempfile.TemporaryDirectory(dir=project.parent) as copy:
        for native, key in (("Builds/Host/CrossingServer", HOST), ("Assets/Plugins/CrossingWindow.bundle", PLUGIN)):
            duplicate = Path(copy) / Path(key).name
            shutil.copy2(input_path(project, native), duplicate)
            toolchain.run(tools["codesign"], "--force", "--sign", "-", duplicate)
            require(sha(duplicate) == actual["Contents/" + key][2], f"Stale signed native input {key}")
    return actual, package_receipt(actual, code, approval)


STAGE_RECEIPT_VERSION = 2


class StageReceipt(TypedDict):
    version: int
    cdhash: str
    helper: str
    entries: int
    productReview: str
    payloadSHA256: str


def package_receipt(actual, code, approval) -> StageReceipt:
    require(approval == source_rights.inventory_id(), "Product approval changed during package inspection")
    return {"version": STAGE_RECEIPT_VERSION, "cdhash": code, "helper": actual["Contents/" + HOST][2],
            "entries": len(actual),
            "productReview": approval,
            "payloadSHA256": hashlib.sha256(json.dumps(actual, sort_keys=True).encode()).hexdigest()}


def read_stage_receipt(log: Path) -> StageReceipt:
    """Read the single signed package receipt from Stage's mixed signing log."""
    log = log.absolute()
    receipts = []
    for line in input_path(log.parent, log.name).read_text().splitlines():
        if line.lstrip().startswith("{"):
            record = json.loads(line, object_pairs_hook=unique)
            if "payloadSHA256" in record:
                receipts.append(record)
    require(len(receipts) == 1, "Need one signed comparison from the Stage signing command")
    return validate_stage_receipt(receipts[0])


def validate_stage_receipt(receipt: object) -> StageReceipt:
    require(isinstance(receipt, dict) and receipt.keys() == StageReceipt.__required_keys__,
            "Invalid signed Stage receipt fields")
    require(type(receipt["version"]) is int and receipt["version"] == STAGE_RECEIPT_VERSION,
            "Invalid signed Stage receipt version")
    require(type(receipt["entries"]) is int and receipt["entries"] > 0, "Invalid signed Stage receipt entries")
    require(isinstance(receipt["cdhash"], str) and re.fullmatch(r"[0-9a-f]{40}", receipt["cdhash"]),
            "Invalid signed Stage receipt cdhash")
    for field in ("helper", "productReview", "payloadSHA256"):
        require(is_digest(receipt[field]), f"Invalid signed Stage receipt {field}")
    return cast(StageReceipt, receipt)


def _is_project_stage(app: Path, project: Path) -> bool:
    if tuple(part.casefold() for part in app.parts[-3:]) != ("builds", "stage", APP.casefold()):
        return False
    # The project identity survives a Stage exchange or a temporarily absent app.
    return app.parents[2].samefile(project)


def compare_local_app(app: Path, log: Path) -> StageReceipt:
    """Verify the supplied app against a retained Stage receipt without modifying it."""
    expected = read_stage_receipt(log)
    project = ROOT / "Crossing"
    custody = (stage_guard.hold(project, inherited=stage_guard.inherited_descriptor(), shared=True)
               if _is_project_stage(app, project) else nullcontext())
    with custody as stage:
        actual = package_receipt(*inspect(app, toolchain.resolve("sign")["paths"]))
        match(actual, expected, "Local app")
        if stage is not None:
            stage.check()
        return actual


def owned_bytes(folder, name):
    path = input_path(folder, name)
    require(path.stat().st_uid == os.getuid(), f"Unexpected owner for {name}")
    return path.read_bytes()


def read_rule_export(folder):
    folder = private(folder)
    require({path.name for path in folder.iterdir()} == RULE_EXPORT, "Missing or unexpected rule export files")
    return {name: owned_bytes(folder, name) for name in sorted(RULE_EXPORT)}


def rule_export_hashes(files):
    return {name: hashlib.sha256(data).hexdigest() for name, data in files.items()}


def read_reviewed_helper_receipt(path, digest):
    """Read the result independently reviewed and pinned for this guide."""
    require(is_digest(digest), "Expected the reviewed helper receipt SHA-256")
    raw = owned_bytes(private(path.absolute().parent), path.name)
    require(hashlib.sha256(raw).hexdigest() == digest, "Changed or wrong reviewed helper receipt")
    receipt = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(receipt, dict) and set(receipt) == {
        "schema", "purpose", "revision", "source", "helper", "checks", "cdhash", "signed",
        "evidence", "passed", "export"
    } and type(receipt["schema"]) is int and receipt["schema"] == 1 and
        receipt["purpose"] == "official" and receipt["passed"] == list(HELPER_SUITES) and
        isinstance(receipt["evidence"], str) and receipt["evidence"],
        "Invalid or incomplete official helper receipt")
    commit_id(receipt["revision"])
    require(all(is_digest(receipt[key]) for key in ("source", "helper", "checks")), "Invalid helper input identity")
    signed = validate_stage_receipt(receipt["signed"])
    require(receipt["helper"] == signed["helper"] and receipt["cdhash"] == signed["cdhash"],
            "Signed payload disagrees with helper receipt")
    export = receipt["export"]
    require(isinstance(export, dict) and export.keys() == RULE_EXPORT and all(map(is_digest, export.values())),
            "Invalid helper rule export identity")
    # The recorded evidence path is informational. It never selects input files.
    return receipt


def exchange(first, second, *, parents=None):
    # Rename both trees atomically. No unlink or destructive fallback.
    libc = ctypes.CDLL(None, use_errno=True)
    paths = os.fsencode(first), os.fsencode(second)
    if parents is not None:
        paths = os.fsencode(first.name), os.fsencode(second.name)
    if sys.platform == "darwin":
        if parents is None:
            rc = libc.renamex_np(*paths, 2)  # RENAME_SWAP
        else:
            rc = libc.renameatx_np(parents[0], paths[0], parents[1], paths[1], 2)
    else:
        old, new = parents if parents is not None else (-100, -100)  # AT_FDCWD
        rc = libc.renameat2(old, paths[0], new, paths[1], 2)  # RENAME_EXCHANGE
    if rc:
        error = ctypes.get_errno()
        raise OSError(error, os.strerror(error))


class Rehearsal:
    """Own both slots in a newly allocated private replica, with no caller-supplied target."""
    def __init__(self, directory, old, new):
        self.root = Path(tempfile.mkdtemp(prefix="exchange-", dir=private(directory)))
        self.before, self.after = inventory(private(old)), inventory(private(new))
        require(self.before and self.after and self.before != self.after, "Expected distinct nonempty payloads")
        self.current, self.pending = self.root / "Current", self.root / "Incoming"
        for slot, src, expected in ((self.current, old, self.before), (self.pending, new, self.after)):
            shutil.copytree(src, slot, symlinks=True)
            match(inventory(slot), expected, "Staging")
        self.owner = self.root / ".owner"
        self.owner.touch(mode=0o600, exist_ok=False)
        self.identity = self.root.stat(), self.owner.stat()
        self.slots = self.current.stat(), self.pending.stat()

    def verify(self, current, pending):
        require(os.path.samestat(private(self.root).stat(), self.identity[0]),
                "Wrong root identity")
        identity = self.slots if current is self.before else self.slots[::-1]
        require(os.path.samestat(self.current.lstat(), identity[0]) and
                os.path.samestat(self.pending.lstat(), identity[1]), "Wrong slot identity")
        match(inventory(self.current), current, "Current")
        match(inventory(self.pending), pending, "Incoming")

    def trial(self, after_swap):
        with input_path(private(self.root), ".owner").open() as lock:
            require(os.path.samestat(os.fstat(lock.fileno()), self.identity[1]), "Wrong owner identity")
            try:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError as exc:
                raise ValueError("Active owner") from exc
            self.verify(self.before, self.after)
            try:
                exchange(self.current, self.pending)
                self.verify(self.after, self.before)
                after_swap()
            finally:
                if os.path.samestat(self.pending.lstat(), self.slots[0]):
                    match(inventory(self.pending), self.before, "Recovery")
                    exchange(self.current, self.pending)
                self.verify(self.before, self.after)


def _helper_case(item):
    """Each native connection sequence owns its admission, home, recorder and host."""
    import scenario

    suite, evidence, runtime, dotnet, helper, checks = item
    work = evidence / suite
    work.mkdir(mode=0o700)
    cwd = runtime / suite
    host = cwd / "Builds/Host/CrossingServer"
    dll = runtime / "checks/Checks.dll"
    with scenario.isolation.slot("native", wait=300, project=work) as lease:
        require((lease.get("pressure") or {}).get("degraded") is False, "Missing helper safety counters")
        scenario.freeze(runtime / "CrossingServer", host, helper, executable=True)
        env = dict(HOME=str(cwd), TMPDIR=str(cwd) + "/", CFFIXED_USER_HOME=str(cwd),
                   PATH=os.defpath, DOTNET_CLI_HOME=str(cwd), DOTNET_ROOT=dotnet["dotnet_root"],
                   DOTNET_CLI_TELEMETRY_OPTOUT="1", CROSSING_RECORD_DIR=str(work / "evidence"))
        if suite == "RIDGE_FOCUS":
            (evidence / "export").mkdir(mode=0o700)
            env["CROSSING_RULE_REFERENCE"] = str(evidence / "export")
        require(sha(dll) == checks, "Changed helper checks")
        with (work / "test.log").open("xb") as log:
            proc = scenario.runner.command([dotnet["dotnet"], dll, "--purpose", "official",
                                            "scenario", "suite", suite], timeout=600, cwd=cwd,
                                           env=env, stdout=log, stderr=subprocess.STDOUT)
        require(sha(host) == helper and sha(dll) == checks, "Helper or checks changed")
        status = proc.returncode or int(not any(line.startswith("PASS ") for line in
                                              (work / "test.log").read_text().splitlines()))
        result = dict(ticket=suite, status=status)
        if suite == "RIDGE_FOCUS" and status == 0:
            result["export"] = rule_export_hashes(read_rule_export(evidence / "export"))
        lease["result"] = status if status >= 0 else 128-status
    return result


def exercise(root, helper, checks, *, purpose):
    """Only an explicit official request can schedule packaged helper suites."""
    require(purpose == "official", "Packaged helper suites require --purpose official")
    import xml.etree.ElementTree as ET
    import scenario
    import workspace

    root = private(root)
    project = root / "Crossing"
    app = project / "Builds/Stage" / APP
    isolation = scenario.isolation
    require(not isolation._inherited(), "Packaged helper tests require independent reservations")
    with isolation.producer("signed-helper", root), workspace.lease(root, None, read_only=True) as seal, \
            stage_guard.hold(project, inherited=stage_guard.inherited_descriptor(), shared=True) as stage:
        host = input_path(app / "Contents", HOST)
        source = sha(root / workspace.SEAL)
        require(not seal["changes"], "Expected unmodified release inputs")
        require_stage_library(project)
        workspace.verify_stage_import(root, seal, source)
        require(sha(host) == helper, "Wrong signed helper")
        tf = ET.parse(input_path(project, "Tests/Checks.csproj")).findtext(".//TargetFramework")
        dll = input_path(project, f"Tests/bin/Release/{tf}/Checks.dll")
        require(sha(dll) == checks, "Wrong test assembly")
        isolation.preflight("native", descendants=True)
        isolation.require_counter_access("native")
        suites = HELPER_SUITES
        with tempfile.TemporaryDirectory(prefix="helper-runtime-") as scratch:
            runtime = Path(scratch).resolve()
            with isolation.slot("native", wait=300, project=root):
                tools = toolchain.resolve("sign")["paths"]
                dotnet = toolchain.resolve("scenario", project)["paths"]
                files, code, approval = inspect(app, tools, bindings=player_native.Bindings(project))
                require(files["Contents/" + HOST][2] == helper, "Wrong signed helper")
                require(approval == seal["privateSources"], "Wrong approval for sealed helper workspace")
                signed_stage = package_receipt(files, code, approval)
                scenario.freeze(host, runtime / "CrossingServer", helper, executable=True)
                toolchain.run(tools["codesign"], "--verify", "--strict", runtime / "CrossingServer")
                outputs = scenario.siblings(dll)
                for key, digest in outputs.items():
                    path = (scenario.PROJECT / key).resolve()
                    scenario.freeze(path, runtime / "checks" / path.relative_to(dll.parent), digest)
                require(sha(runtime / "checks/Checks.dll") == checks, "Changed test assembly")
            evidence = private(Path(tempfile.mkdtemp(prefix="crossing-helper-")).resolve())
            print(f"Private helper evidence: {evidence}", file=sys.stderr)
            items = iter((suite, evidence, runtime, dotnet, helper, checks) for suite in suites)
            results = {}
            export = None
            stopped = False
            def take():
                return None if stopped else next(items, None)
            width = scenario.submissions.width(None, "native")
            for index, result in scenario.submissions.completed(_helper_case, take, width):
                require(type(index) is int and 0 <= index < len(suites) and index not in results and
                        result["ticket"] == suites[index] and type(result["status"]) is int, "Wrong helper result")
                results[index] = result["status"]
                if result["ticket"] == "RIDGE_FOCUS" and result["status"] == 0:
                    export = result.get("export")
                # Helper reports have their own ticket and signed export contract.
                # Forward the validated exit status to the common scheduler.
                stopped = scenario.stop_submissions(result["status"], official=True) or stopped
            unresolved = [suite for i, suite in enumerate(suites) if results.get(i) != 0]
            require(not unresolved, f"Failed or missing signed helper checks {unresolved}")
            require(sha(host) == helper and scenario.siblings(dll) == outputs, "Helper or checks changed")
            workspace.verify_stage_import(root, seal, source)
            require(export is not None and export == rule_export_hashes(read_rule_export(evidence / "export")),
                    "Changed or missing helper rule export")
        stage.check()
        return dict(schema=1, purpose=purpose, revision=commit_id(seal["revision"]), source=source,
                    helper=helper, checks=checks, cdhash=code, signed=signed_stage,
                    evidence=str(evidence), passed=list(suites), export=export)


def rehearse(old, new, old_manifest, new_manifest):
    """Verify an exchange and an interrupted exchange in fresh replicas."""
    private(old)
    private(new)
    with tempfile.TemporaryDirectory(dir=old.parent) as tmp:
        copy = Rehearsal(Path(tmp), old, new)
        for rows, manifest in ((copy.before, old_manifest), (copy.after, new_manifest)):
            expected = read_manifest(manifest)
            match({k: r[2] for k, r in rows.items() if r[0] == "file"}, expected, "Wrong payload")
            parents = {str(p) for k in expected for p in Path(k).parents if p != Path(".")}
            require({k for k, r in rows.items() if r == ["directory"]} == parents, "Wrong payload directories")
        copy.trial(lambda: None)

        class InterruptedSwap(Exception):
            pass

        def interrupt():
            raise InterruptedSwap
        try:
            copy.trial(interrupt)
        except InterruptedSwap:
            pass
        else:
            raise ValueError("Missed interruption")
        copy.verify(copy.before, copy.after)
    return {"restored": True, "interrupted": True, "priorEntries": len(copy.before)}


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    actions = cli.add_subparsers(dest="action", required=True)
    hist = actions.add_parser("history", help="Check previous records without accessing any recorded paths")
    hist.add_argument("folder", type=Path)
    hist.add_argument("--staged", action="store_true", help="Check the staged manifest instead")
    identity = hist.add_mutually_exclusive_group(required=True)
    identity.add_argument("--commit")
    identity.add_argument("--build")
    verify = actions.add_parser("signed", help="Check a disposable build against the signed scratch directory")
    verify.add_argument("root", type=Path)
    verify.add_argument("peer", type=Path)
    compare = actions.add_parser("compare-local-app", help="Check an app read-only against a Stage signing log")
    compare.add_argument("app", type=Path)
    compare.add_argument("sign_log", type=Path)
    native = actions.add_parser("helper", help="Official signed helper suites in fresh private homes",
                                allow_abbrev=False)
    native.add_argument("root", type=Path)
    native.add_argument("--purpose", action="append", choices=("official",), required=True)
    native.add_argument("--helper-sha256", required=True)
    native.add_argument("--checks-sha256", required=True)
    swap = actions.add_parser("rehearse", help="Copy two approved fixtures and restore both after interruption")
    for name in ("old", "new", "old_manifest", "new_manifest"):
        swap.add_argument(name, type=Path)
    args = cli.parse_args()
    if args.action == "history":
        result = history(args.folder, args.commit, args.build, args.staged)
    elif args.action == "compare-local-app":
        result = compare_local_app(args.app, args.sign_log)
    elif args.action == "helper":
        require(len(args.purpose) == 1, "Choose one helper purpose")
        result = exercise(args.root, args.helper_sha256, args.checks_sha256, purpose=args.purpose[0])
    elif args.action == "rehearse":
        result = rehearse(args.old, args.new, args.old_manifest, args.new_manifest)
    else:
        result = signed(args.root, args.peer)
    print(json.dumps(result, sort_keys=True))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, TypeError, KeyError, IndexError, subprocess.SubprocessError) as error:
        raise SystemExit(f"FAIL {error}") from None
