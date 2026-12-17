"""One benchmark owner per Mac user. Never terminate other applications."""
import fcntl
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from datetime import datetime

LOCK = Path(tempfile.gettempdir()) / f"meridian-{os.getuid()}.lock"
BLOCKERS = {"The Crossing", "CrossingServer", "Meridian", "Unity", "UnrealEditor", "UnrealEditor-Cmd", "bee_backend", "Unity Hub", "EpicGamesLauncher",
            "Blender", "ShaderCompileWorker", "UnrealBuildTool", "UnityShaderCompiler",
            "UnityPackageManager", "zenserver", "EpicWebHelper", "Unity Hub Helper"}

def exclusive(command):
    with LOCK.open("a+") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            sys.exit("Another Meridian operation is running. Refusing concurrent launch.")
        os.environ["MERIDIAN_OWNER"] = str(os.getpid())
        sys.exit(subprocess.call(command))

def blockers(processes):
    return [Path(line.strip()).name for line in processes.splitlines()
            if Path(line.strip()).name in BLOCKERS]

def check(label):
    for attempt in range(90):
        processes = subprocess.check_output(["/bin/ps", "-axo", "comm="], text=True)
        busy = blockers(processes)
        if busy and set(busy)=={'zenserver'}:
            import time
            time.sleep(2)
            continue
        if busy:
            sys.exit(f"{label} blocked by {', '.join(sorted(set(busy)))}")
        if label.endswith("-preview"):return
        sample = subprocess.check_output(["/usr/sbin/iostat", "-C", "-w", "1", "-c", "3"], text=True)
        idle = [int(row.split()[-4]) for row in sample.splitlines()[-2:]]
        if min(idle) >= 85:
            print(datetime.now().isoformat(timespec="seconds"), label, "no blockers, CPU idle", idle, flush=True)
            return
    if busy:sys.exit(f"{label} blocked by {busy}")
    sys.exit(f"CPU busy before {label}. Last idle percentages {idle}")

if __name__ == "__main__":
    if sys.argv[1] == "check":
        check(sys.argv[2])
    else:
        exclusive(sys.argv[1:])
