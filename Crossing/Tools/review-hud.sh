#!/bin/bash
set -euo pipefail
if [[ "${1:-}" == --help || "${1:-}" == -h ]]; then
  echo 'Usage: Tools/review-hud.sh APP_PATH   (physical path to a private temporary review app)'
  exit 0
fi
[[ $# == 1 ]] || { echo 'Expected one review app path.' >&2; exit 2; }
tools="$(cd -P "$(dirname "$0")" && pwd -P)"
exec "$tools/python.sh" -B - "$tools/../.." "$1" <<'PYTHON'
from contextlib import ExitStack, suppress
import os
from pathlib import Path
import plistlib
import stat
import sys
from uuid import uuid4

root = Path(sys.argv[1]).resolve()
sys.path.insert(0, str(root / ".agents/skills/crossing-release/scripts"))
from release import private, require

NO_LINK = getattr(os, "O_NOFOLLOW_ANY", os.O_NOFOLLOW)
PLIST = "Info.plist"


def open_owned(stack, name, parent=None, *, directory=False):
    info = os.stat(name, dir_fd=parent, follow_symlinks=False)
    require(not stat.S_ISLNK(info.st_mode), f"Link in {name}")
    valid = stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1
    require(valid, f"Expected regular source or directory: {name}")
    require(info.st_uid == os.getuid() and not info.st_mode & (0o077 if parent is None else 0o022),
            f"Expected owner-controlled review input: {name}")
    flags = os.O_RDONLY | NO_LINK | (os.O_DIRECTORY if directory else os.O_NONBLOCK)
    fd = os.open(name, flags, dir_fd=parent)
    stack.callback(os.close, fd)
    opened = os.fstat(fd)
    require(os.path.samestat(info, opened) and opened.st_mode == info.st_mode
            and opened.st_uid == info.st_uid and (directory or opened.st_nlink == 1),
            f"Changed review input: {name}")
    return fd


def update(app):
    require(app.is_absolute() and app.suffix == ".app", "Expected a physical review app path")
    scratch = private(app.parent)
    with ExitStack() as stack:
        scratch_fd = open_owned(stack, scratch, directory=True)
        app_fd = open_owned(stack, app.name, scratch_fd, directory=True)
        contents_fd = open_owned(stack, "Contents", app_fd, directory=True)
        plist_fd = open_owned(stack, PLIST, contents_fd)
        entries = ((scratch, None, scratch_fd), (app.name, scratch_fd, app_fd),
                   ("Contents", app_fd, contents_fd))
        original = os.fstat(plist_fd)

        def unchanged_directories():
            for name, parent, fd in entries:
                current = os.stat(name, dir_fd=parent, follow_symlinks=False)
                owned = os.fstat(fd)
                require(os.path.samestat(current, owned) and current.st_uid == os.getuid()
                        and not current.st_mode & (0o077 if parent is None else 0o022),
                        f"Changed review directory: {name}")

        def unchanged():
            unchanged_directories()
            current = os.stat(PLIST, dir_fd=contents_fd, follow_symlinks=False)
            require(os.path.samestat(current, original) and current.st_ctime_ns == original.st_ctime_ns
                    and current.st_mtime_ns == original.st_mtime_ns and current.st_nlink == 1,
                    f"Changed review file: {PLIST}")

        with os.fdopen(plist_fd, "rb", closefd=False) as stream:
            raw = stream.read()
        data = plistlib.loads(raw)
        require(isinstance(data, dict), "Expected a plist dictionary")
        env = data.setdefault("LSEnvironment", {})
        require(isinstance(env, dict), "Expected an LSEnvironment dictionary")
        unchanged()
        if env.get("MTL_HUD_ENABLED") == "1":
            return
        env["MTL_HUD_ENABLED"] = "1"
        fmt = plistlib.FMT_BINARY if raw.startswith(b"bplist00") else plistlib.FMT_XML
        payload = plistlib.dumps(data, fmt=fmt, sort_keys=False)

        temporary = ".review-hud-" + uuid4().hex
        flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | NO_LINK
        fd = os.open(temporary, flags, 0o600, dir_fd=contents_fd)
        stack.callback(os.close, fd)
        staged = os.fstat(fd)
        try:
            with os.fdopen(fd, "wb", closefd=False) as out:
                out.write(payload)
                out.flush()
                os.fchmod(fd, stat.S_IMODE(original.st_mode))
                os.fsync(fd)
            unchanged()
            current = os.stat(temporary, dir_fd=contents_fd, follow_symlinks=False)
            require(os.path.samestat(current, staged) and current.st_nlink == 1, "Changed temporary review plist")
            os.replace(temporary, PLIST, src_dir_fd=contents_fd, dst_dir_fd=contents_fd)
            unchanged_directories()
            current = os.stat(PLIST, dir_fd=contents_fd, follow_symlinks=False)
            require(os.path.samestat(current, staged) and current.st_nlink == 1, "Changed updated review plist")
        finally:
            with suppress(FileNotFoundError):
                current = os.stat(temporary, dir_fd=contents_fd, follow_symlinks=False)
                if os.path.samestat(current, staged):
                    os.unlink(temporary, dir_fd=contents_fd)


try:
    update(Path(sys.argv[2]))
except (OSError, ValueError) as error:
    raise SystemExit(f"Review HUD: {error}") from None
PYTHON
