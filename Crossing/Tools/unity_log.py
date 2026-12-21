"""Check completed Unity logs, including native shutdown after a successful test."""
from pathlib import Path
import re
import sys


def check_shutdown(text):
    leak = re.search(r"^(?:Leak Detected\s*:|Found [1-9][0-9]* leak\(s\) from callstack:|"
                     r"A Native Collection has not been disposed|"
                     r"A (?:GraphicsBuffer|ComputeBuffer) has been garbage collected without being disposed).*",
                     text, re.M | re.I)
    if leak:
        raise ValueError(f"Unity reported an outstanding resource at shutdown. {leak[0]}")


if __name__ == "__main__":
    try:
        check_shutdown(Path(sys.argv[1]).read_text(errors="replace"))
    except (OSError, ValueError) as error:
        sys.exit(str(error))
