"""Host-side Blender launcher for trusted Atlas scripts. Never import bpy here."""
import argparse
from contextlib import contextmanager
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
TOOLS = HERE.parents[1]
ROOT = TOOLS.parents[1]


def private_path(path, *sources):
    """Guard authoring output and scratch before the first write, even in other copies."""
    if (not path.is_absolute() or path.resolve() != path or not path.parent.is_dir()
            or any(path.is_relative_to(root) for root in (ROOT, *sources))
            or any(os.path.lexists(p/'.git') or os.path.lexists(p/'.crossing-source.json')
                   for p in (path, *path.parents))):
        raise ValueError('Use a direct private path outside every checkout and sealed workspace')


def tool(operation, key, **overrides):
    """Use the project resolver without modifying a caller's environment."""
    result = subprocess.run([sys.executable, "-B", str(TOOLS / "toolchain.py"),
                             operation, "--path", key], capture_output=True, text=True,
                            env=dict(os.environ, **overrides))
    if result.returncode:
        raise ValueError(result.stderr.strip())
    return result.stdout.strip()


@contextmanager
def command(script, *args, source=None, binary=None):
    """Keep config and user scripts separate for the lifetime of the subprocess."""
    blender = tool("blender", "blender", **({"ATLAS_BLENDER": binary} if binary is not None else {}))
    with tempfile.TemporaryDirectory(prefix="crossing-blender-", dir="/private/tmp") as home:
        cmd = ["/usr/bin/env"]
        for key in sorted(os.environ):
            if key.startswith(("PYTHON", "BLENDER_")):
                cmd.extend(["-u", key])
        cmd.extend([f"HOME={home}", f"BLENDER_USER_RESOURCES={home}", f"TMPDIR={home}",
                    "PYTHONDONTWRITEBYTECODE=1", blender, "--background", "--factory-startup",
                    "--offline-mode", "--disable-autoexec", "--python-exit-code", "17"])
        workers = os.environ.get("MERIDIAN_JOB_WORKERS")
        if workers or source is not None:
            cmd.extend(["-t", workers or "8"])
        if source is not None:
            cmd.append(str(source))
        # Blender's isolated Python ignores PYTHONDONTWRITEBYTECODE. Disable cache
        # writes before the trusted entrypoint imports from the source checkout.
        cmd.extend(["--python-expr", "import sys; sys.dont_write_bytecode = True"])
        yield [*cmd, "--python", str(script), "--", *map(str, args)]


def scheduled(command):
    """Apply a lease granted after the command was prepared."""
    workers = os.environ.get("MERIDIAN_JOB_WORKERS")
    if not workers or "--background" not in command:
        return command
    args = list(command)
    start, end = args.index("--background"), args.index("--python")
    if "-t" in args[start:end]:
        args[args.index("-t", start, end) + 1] = workers
    else:
        args[end:end] = ["-t", workers]
    return args


def export():
    parser = argparse.ArgumentParser(description="Export a reviewed master to a new private folder.")
    parser.add_argument("master", choices=("Cutwater", "Heavy"))
    parser.add_argument("out", type=Path)
    for flag in ("preview", "review", "save-source"):
        parser.add_argument("--" + flag, action="store_true")
    args = parser.parse_args()
    flags = ["--" + name.replace("_", "-") for name in ("preview", "review", "save_source")
             if getattr(args, name)]
    if args.master == "Heavy" and flags:
        parser.error("Optional source and view flags apply only to Cutwater")
    private_path(args.out)
    if args.out.exists() or args.out.is_symlink():
        parser.error("Use a fresh absolute destination outside the checkout with an existing parent")
    source = (HERE / (args.master + ".blend")).resolve(strict=True)
    script = HERE / (args.master.lower() + "_export.py")
    subprocess.run([sys.executable, "-B", str(ROOT / "benchmark/isolation.py"), "owned", "blender"], check=True)
    with command(script, args.out, *flags, source=source) as cmd:
        return subprocess.run(cmd).returncode


if __name__ == "__main__":
    try:
        sys.exit(export())
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
