"""Matched offline workloads for the resource scheduler. See Scheduling.md."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / "Crossing/Tools"


def sha(path):
    with path.open("rb") as src:
        return hashlib.file_digest(src, "sha256").hexdigest()


def require(value, message):
    if not value:
        raise ValueError(message)


def data(value):
    return json.dumps(value, separators=(",", ":"), sort_keys=True, allow_nan=False).encode()


def trial_inputs():
    root = Path(os.environ["CROSSING_TRIAL_ROOT"])
    require(root.is_absolute() and root.resolve() == root and
            root.is_relative_to(Path("/private/tmp").resolve()) and
            root.is_dir() and root.stat().st_uid == os.getuid() and
            not root.stat().st_mode & 0o077 and not ROOT.is_relative_to(root),
            "Expected a private trial root separate from the working copy")
    return root


def command(resource, index, output):
    root = trial_inputs()
    project = root / f"p{index}"
    # These jobs share immutable inputs only. Neither writes the source tree.
    if resource in ("light", "native"):
        project = root / f"reader{index}"
        project.mkdir(mode=0o700, exist_ok=True)
    else:
        seal = json.loads((project / ".crossing-source.json").read_bytes())
        require(seal["path"] == str(project) and project.stat().st_ino == seal["inode"] and
                project.stat().st_dev == seal["device"] and project.resolve() == project and
                not (project / ".git").exists(), "Expected an isolated disposable project")
    argv = [sys.executable, "-B", str(Path(__file__).resolve()), resource, str(output)]
    return project, argv, {"CROSSING_TRIAL_ROOT": str(root)}


def preflight(resource, count):
    """Check the actual workload once, before asking for an exclusive batch."""
    import toolchain
    root = trial_inputs()
    toolchain.scratch(root)
    if resource in ("native", "managed"):
        toolchain.resolve("scenario")
        require((root / "command.rcm").is_file(), "Supply the matched command.rcm recording")
    if resource == "native":
        for ext in (".dll", ".deps.json", ".runtimeconfig.json"):
            require((root / "checks" / ("Checks" + ext)).is_file(), f"Missing compiled Checks{ext}")
    if resource == "light":
        require((TOOLS / "scale.py").is_file(), "Missing catalogue checker")
    if resource in ("light", "native"):
        return
    if resource in ("player", "gpu"):
        import watch_stops
        watch_stops.prepare(json.loads((root / (resource + ".json")).read_bytes()), sha(root / (resource + ".rcm")))
    original = None
    for index in range(count):
        project, _, _ = command(resource, index, root)
        toolchain.scratch(project)
        source = project / "Crossing"
        seal = json.loads((project / ".crossing-source.json").read_bytes())
        require(not index or original == seal["files"], "Different trial workspace sources")
        original = seal["files"]
        if resource in ("blender", "editor", "managed"):
            toolchain.resolve("scenario" if resource == "managed" else resource, source)
        if resource == "blender":
            for family in ("Heavy", "Cutwater"):
                path = source / "Tools/KitTransfer/Blender" / (family + ".blend")
                require(sha(path) == original[str(path.relative_to(project))], "Changed master " + family)
        if resource == "editor":
            toolchain.resolve("preflight", source)
            require((project / "AtlasInspection/staged.json").is_file(), "Missing Watch overlay")
        if resource in ("player", "gpu"):
            player = source / "Builds/Diagnostics/The Crossing.app/Contents/MacOS/The Crossing"
            require(player.is_file() and os.access(player, os.X_OK), "Missing diagnostic player")


def digest(resource, index, output):
    path = output / "outcome.json"
    expected = json.loads(path.read_bytes())
    require(resource == expected["resource"], "Workload changed")
    for name, fingerprint in expected["files"].items():
        source = output / name
        require(source.resolve().is_relative_to(output) and sha(source) == fingerprint,
                f"Evidence changed {name}")
    return hashlib.sha256(data(expected["semantic"])).hexdigest()


def execute(resource, output):
    root = trial_inputs()
    project = Path.cwd()
    require(project.parent == root and output.is_absolute() and output.resolve() == output,
            "Run only inside a prepared fixture")
    local = project / "Crossing/Tools"
    record = output / "records"
    env = dict(os.environ, CROSSING_RECORD_DIR=str(record),
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1",
               DOTNET_CLI_USE_MSBUILD_SERVER="0", DOTNET_GENERATE_ASPNET_CERTIFICATE="false",
               DOTNET_CLI_HOME=str(project / "sdk"))
    evidence = []

    def run(*args, log="job.log"):
        path = output / log
        with path.open("xb") as stream:
            subprocess.run(args, env=env, stdout=stream, check=True)
        evidence.append(path)
        return path

    def scenario(dll, *args):
        import toolchain
        dotnet = toolchain.resolve("scenario")["paths"]["dotnet"]
        receipt = json.loads(run(dotnet, dll, "scenario", *args, log="scenario.json").read_bytes())
        require(receipt["EndTick"] > 0 and receipt["FinalFingerprint"], "Incomplete replay")
        return receipt

    if resource == "light":
        # A batch of independent catalogue and projection checks.
        result = []
        for verb in ("check", "atlas"):
            argv = ["--json"] if verb == "check" else []
            result.append(json.loads(run(sys.executable, "-B", TOOLS / "scale.py", verb,
                                         *argv, log=verb+".json").read_bytes()))
        require(result[0]["outputs"] and result[1]["designs"] and result[1]["components"],
                "Missing catalogue or component projections")
    elif resource == "managed":
        work = output / "compile"
        run(local / "check.sh", "preflight", "--target", "checks", "--output", work)
        folder = work / "Release/checks"
        stamp = json.loads((folder / "result.json").read_bytes())
        require(stamp["compiled"] and stamp["result"] == "pass", "Expected a real compilation")
        proof = folder / "managed.json"
        require(sha(proof) == stamp["evidence"], "Compiler receipt changed")
        dll = Path(json.loads(proof.read_bytes())["source"]["profile"]["TargetPath"])
        require(dll.resolve().is_relative_to(folder), "Unexpected build output")
        evidence.extend([proof, folder / "result.json", dll])
        result = [stamp["catalogue"], stamp["versions"], scenario(dll, "verify", root / "command.rcm")]
    elif resource == "native":
        game = root / "command.rcm"
        result = [sha(game), sha(root / "checks/Checks.dll"),
                  scenario(root / "checks/Checks.dll", "verify", game)]
    elif resource == "blender":
        log = run(local / "python.sh", "--atlas", "-B",
                  local / "KitTransfer/Blender/test_vertex_channels.py")
        result = [line for line in log.read_text().splitlines() if line.startswith("VERTEX PASS ")]
        require([line.split()[2] for line in result] == ["HeavyCU_LOD2", "HeavyFS_LOD2", "Cutwater_LOD0"],
                "Incomplete mesh readback")
    elif resource == "editor":
        # Cold staging, package resolution and the first import precede timing.
        run(local / "editor.sh", "diagnostics")
        report = project / "Crossing/Logs/diagnostics.log"
        text = report.read_text(errors="replace")
        require("Crossing built with 0 errors, 0 warnings" in text, "Unclean Editor build")
        folder = project / "Crossing/Builds/Diagnostics/The Crossing.app/Contents/Resources/Data/Managed"
        binaries = {k: sha(folder/k) for k in ("Assembly-CSharp.dll", "Crossing.Core.dll", "Crossing.Link.dll")}
        result = [binaries, sha(project/"AtlasInspection/staged.json")]
        archived = output / "build.log"
        archived.write_bytes(report.read_bytes())
        evidence.append(archived)
    elif resource in ("player", "gpu"):
        plan, game = root / (resource+".json"), root / (resource+".rcm")
        capture = output / "watch"
        run(project/"benchmark/run-comparison.sh", "--watch", "--replay", game, "--sequence", plan,
            "--output", capture, *(["--gpu"] if resource == "gpu" else []))
        result = [sha(game), sha(plan)]
        for row in map(json.loads, (capture/"frames.jsonl").read_text().splitlines()):
            evidence.append(capture / (row["name"]+".png"))
            result.append([row[key] for key in ("name", "tick", "applied", "authority", "packet",
                                               "camera", "pixelsSha256")])
        labels = json.loads(plan.read_bytes())["expected"]
        require(labels and [row[0] for row in result[2:]] == labels and len(set(labels)) == len(labels),
                "Wrong replay frame inventory")
        evidence.extend([capture / "frames.jsonl", capture / "summary.json"])
    else:
        raise ValueError("Unknown workload")
    proof = dict(resource=resource, semantic=result,
                 files={str(p.relative_to(output)): sha(p) for p in evidence})
    (output / "outcome.json").write_bytes(data(proof))


if __name__ == "__main__":
    os.umask(0o077)
    execute(sys.argv[1], Path(sys.argv[2]))
