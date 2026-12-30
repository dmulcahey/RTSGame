"""Share custody of the named Stage between its writers and repeat readers."""
from contextlib import contextmanager
from dataclasses import dataclass
import fcntl
import os
from pathlib import Path
import stat
import sys

from workspace import input_path, require

INHERITED = "CROSSING_STAGE_LOCK_FD"


def inherited_descriptor():
    value = os.environ.get(INHERITED)
    if value is None:
        return None
    require(value.isascii() and value.isdecimal() and int(value) >= 3, "Invalid inherited Stage lock")
    return int(value)


@dataclass(frozen=True)
class StageLock:
    descriptor: int
    path: Path
    identity: os.stat_result

    def check(self):
        current = self.path.lstat()
        require(current.st_uid == os.getuid() and current.st_nlink == 1 and
                os.path.samestat(self.identity, current), "Replaced Stage lock")

    def child_options(self):
        self.check()
        return dict(env=dict(os.environ, **{INHERITED: str(self.descriptor)}), pass_fds=(self.descriptor,))


@contextmanager
def hold(project, *, inherited=None, shared=False):
    """An inherited build lock stays exclusive when its child reads Stage."""
    path = input_path(project, "Builds/Tools/stage.lock")
    if inherited is None:
        path.parent.mkdir(parents=True, exist_ok=True)
        flags = os.O_CREAT | os.O_WRONLY | os.O_NOFOLLOW | os.O_NONBLOCK
        descriptor = os.open(path, flags, 0o600)
    else:
        require(inherited >= 3, "Invalid inherited Stage lock")
        descriptor = inherited
    try:
        identity = os.fstat(descriptor)
        require(stat.S_ISREG(identity.st_mode) and identity.st_uid == os.getuid() and identity.st_nlink == 1
                and os.path.samestat(identity, path.lstat()), "Wrong Stage lock identity")
        mode = fcntl.LOCK_SH if shared and inherited is None else fcntl.LOCK_EX
        try:
            fcntl.flock(descriptor, mode | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise ValueError("Another Stage operation is using this project") from error
        lock = StageLock(descriptor, path, identity)
        lock.check()
        recovery = next((project / "Builds/Stage").glob(".stage-sign-*/exchange.json"), None)
        require(recovery is None, f"Unfinished Stage exchange. Preserve both payloads at {recovery}")
        yield lock
    finally:
        if inherited is None:
            os.close(descriptor)


def editor():
    project = Path.cwd()
    inherited = inherited_descriptor()
    with hold(project, inherited=inherited) as lock:
        if inherited is not None:
            return
        child = lock.child_options()
        os.set_inheritable(lock.descriptor, True)
        os.execve("./Tools/editor.sh", ["./Tools/editor.sh", "build"], child["env"])


if __name__ == "__main__":
    try:
        require(sys.argv[1:] == ["editor"], "Expected the Stage Editor launcher")
        editor()
    except (OSError, ValueError) as error:
        raise SystemExit(f"Stage custody: {error}") from None
