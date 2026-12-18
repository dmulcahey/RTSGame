#!/usr/bin/env python3
"""Fail closed on omitted, duplicate, out-of-order or failed offscreen groups."""
from pathlib import Path
import argparse
import re


def check(labels, lines):
    if not labels or len(labels) != len(set(labels)):
        raise ValueError("empty or duplicate case list")
    done, active, frames = 0, None, None
    for line in lines:
        line = line.strip()
        if not line:
            continue
        if frames is not None:
            raise ValueError("extra output after driver completion")
        if (line.startswith(("CHECK-FAILED","FAIL ","ERROR ","Shader error")) or
                re.match(r"(?:[\w.]*\.)?\w*Exception:",line)):
            raise ValueError(line[:240])
        if line.startswith("ENTER "):
            next_label = labels[done] if done < len(labels) else None
            if active or line[6:] != next_label:
                raise ValueError(f"expected {active or next_label!r}, got {line!r}")
            active = next_label
        elif line.startswith("CHECK-"):
            if active is None or line != "CHECK-PASS " + active:
                raise ValueError(f"unexpected result {line!r}")
            done += 1
            active = None
        elif line.startswith("PASS siting driver "):
            m = re.fullmatch(r"PASS siting driver ([1-9][0-9]*) frames(?: .*)?",line)
            if not m or active or done != len(labels):
                raise ValueError(f"premature or invalid end at {done}/{len(labels)}")
            frames = int(m[1])
    if not frames:
        raise ValueError(f"no final marker after {done}/{len(labels)}")
    return frames


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("plan", type=Path)
    ap.add_argument("result", type=Path)
    args = ap.parse_args()
    labels = [s.strip() for s in args.plan.read_text().splitlines() if s.strip()]
    frames = check(labels, args.result.read_text().splitlines())
    print(f"PASS {len(labels)} planned groups, {frames} driver frames. Inspect behavior separately.")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError) as ex:
        raise SystemExit(f"FAIL {ex}")
