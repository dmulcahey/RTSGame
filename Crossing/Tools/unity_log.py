"""Check completed Unity logs, including native shutdown after a successful test."""
from contextlib import ExitStack
import os
from pathlib import Path
import re
import stat
import sys
import tempfile


def verify_editor_log(text, project, *, log=None, engine=None):
    lines = text.splitlines()
    projects = [line for line in lines if line.lstrip().startswith("Successfully changed project path to:")]
    modes = [line.split() for line in lines if line.lstrip().startswith("Batch mode:")]
    engines = [line for line in lines if line.lstrip().startswith("Initialize engine version:")]
    if (projects != [f"Successfully changed project path to: {project}"] or modes != [["Batch", "mode:", "YES"]]
            or engine is not None and engines != [f"Initialize engine version: {engine}"]):
        raise ValueError("Wrong engine, project or Editor mode.")
    if log is not None:
        operands = [lines[index + 1:index + 2] if line == "-logFile" else []
                    for index, line in enumerate(lines) if re.match(r"^\s*-logFile(?:\s|=|$)", line)]
        if operands != [[str(log)]]:
            raise ValueError("Editor log belongs to a different invocation.")
    # A clean Editor exit alone can conceal an earlier helper failure.
    # UPM may still write to the closed pipe after native teardown. Report
    # that precise sequence without excusing faults while the Editor runs.
    fatal = "Application terminated due to an uncaught exception:"
    if fatal in text:
        # Keep the exception tied to its writer and the end of this run,
        # allowing stack line numbers to vary with the bundled runtime.
        prefix, marker, event = text.rpartition("\nCodeReloadManager destroyed\n")
        failure = (r"\[Unity Package Manager \(Upm\)\]\n" + re.escape(fatal) +
                   r"\n  Error: write EPIPE\n(?:    at [^\n]+\n)*    at [^\n]+ \{\n"
                   r"  errno: -32,\n  code: 'EPIPE',\n  syscall: 'write'\n\}\s*")
        startup = max(i for i, line in enumerate(lines) if line == projects[0] or line.lstrip().startswith(
            ("Batch mode:", "Initialize engine version:", "[Pipeline] Pipeline started (")))
        shutdown = prefix.splitlines()
        if (not marker or len(engines) != 1 or shutdown.count("Cleanup mono") != 1
                or startup >= shutdown.index("Cleanup mono") or "CodeReloadManager destroyed" in shutdown
                or text.count(fatal) != 1
                or not re.search("(?m)^" + failure + r"\Z", event)):
            raise ValueError("Editor log records an uncaught exception. Inspect the affected process.")
        print("Unity Package Manager reported EPIPE after Editor shutdown.", file=sys.stderr)
    return lines


def check_shutdown(text):
    # The Editor can reject disposal and still return success, even after
    # a passing batch assertion. A mesh name may prefix the diagnostic.
    if "Destroy may not be called from edit mode" in text:
        raise ValueError("Unity rejected object destruction in Edit Mode. Check the resource owner.")
    leak = re.search(r"^(?:Leak Detected\s*:|Found [1-9][0-9]* leak\(s\) from callstack:|"
                     r"A Native Collection has not been disposed|"
                     r"A (?:GraphicsBuffer|ComputeBuffer) has been garbage collected without being disposed).*",
                     text, re.M | re.I)
    if leak:
        raise ValueError(f"Unity reported an outstanding resource at shutdown. {leak[0]}")


def _open_directory(stack, path, *, parent=None):
    fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
    stack.callback(os.close, fd)
    return fd, os.fstat(fd)


def _identity(info):
    return f"{info.st_dev}:{info.st_ino}"


def _stamp(info):
    if info is None:
        return "missing"
    return f"{_identity(info)}:{info.st_size}:{info.st_mtime_ns}:{info.st_ctime_ns}"


def _import_log_info(directory):
    try:
        info = os.stat("import.log", dir_fd=directory, follow_symlinks=False)
    except FileNotFoundError:
        return None
    if not (stat.S_ISREG(info.st_mode) and info.st_uid == os.getuid() and info.st_nlink == 1):
        raise ValueError("Editor import requires a regular log path inside the project.")
    return info


def prepare_import_log(project):
    logs = project / "Logs"
    with ExitStack() as stack:
        parent, parent_info = _open_directory(stack, logs)
        if parent_info.st_uid != os.getuid():
            raise ValueError("Foreign Editor import log directory.")
        previous = _stamp(_import_log_info(parent))
        folder = Path(tempfile.mkdtemp(prefix="import-", dir=logs))
        return folder.name, _identity(parent_info), _identity(folder.lstat()), previous


def finish_import_log(project, folder, parent_identity, folder_identity, previous, result):
    """Validate and publish the fresh owned child log after the exit survey."""
    logs = project / "Logs"
    name = "import.log"
    with ExitStack() as stack:
        parent, parent_info = _open_directory(stack, logs)
        if _identity(parent_info) != parent_identity or parent_info.st_uid != os.getuid():
            raise ValueError("Replaced or foreign Editor import log directory.")
        if _stamp(_import_log_info(parent)) != previous:
            raise ValueError("Replaced Editor import log target.")
        run, folder_info = _open_directory(stack, folder, parent=parent)
        if (_identity(folder_info) != folder_identity or folder_info.st_uid != os.getuid()
                or folder_info.st_mode & 0o077):
            raise ValueError("Replaced or foreign Editor import run directory.")
        output = _import_log_info(run)
        if output is None or not output.st_size:
            if not result:
                raise ValueError("Editor import produced no fresh log.")
            return

        fd = os.open(name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=run)
        with os.fdopen(fd, encoding="utf-8", errors="replace") as stream:
            if _stamp(os.fstat(fd)) != _stamp(output):
                raise ValueError("Replaced Editor import output.")
            shutdown_error = None
            if not result:
                text = stream.read()
                verify_editor_log(text, project, log=logs / folder / name)
                try:
                    check_shutdown(text)
                except ValueError as error:
                    shutdown_error = error

            if (not os.path.samestat(parent_info, logs.lstat()) or not os.path.samestat(
                    folder_info, os.stat(folder, dir_fd=parent, follow_symlinks=False))):
                raise ValueError("Replaced Editor import log directory.")
            if _stamp(_import_log_info(parent)) != previous:
                raise ValueError("Replaced Editor import log target.")
            if _stamp(_import_log_info(run)) != _stamp(output):
                raise ValueError("Replaced Editor import output.")
            os.replace(name, name, src_dir_fd=run, dst_dir_fd=parent)
            published = _import_log_info(parent)
            if (published is None or not os.path.samestat(published, output)
                    or not os.path.samestat(parent_info, logs.lstat())):
                raise ValueError("Replaced published Editor import log.")

        try:
            if os.path.samestat(folder_info, os.stat(folder, dir_fd=parent, follow_symlinks=False)):
                os.rmdir(folder, dir_fd=parent)
        except OSError:
            pass  # Retain any other Editor diagnostics in the owned run directory.
        if shutdown_error is not None:
            raise shutdown_error


if __name__ == "__main__":
    try:
        check_shutdown(Path(sys.argv[1]).read_text(errors="replace"))
    except (OSError, ValueError) as error:
        sys.exit(str(error))
