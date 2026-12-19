"""Verify a copied release guide against an independent game export, offline."""
import argparse
from html import unescape
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
from urllib.parse import unquote

from release import GUIDE, ROOT, input_path, inventory, private, require, toolchain


def safe_text(text):
    # Check comments and inactive content too, before the isolated browser starts.
    decoded = unescape(unquote(unquote(text))).replace("\\", "/")
    require(not re.search(r"(?i)/users/|/home/|/private/|/tmp/|[.][.]/|(?:file|https?|ftp):|"
                          r"design/review/|CROSSING_[A-Z_]+|/\.codex/|/\.agents/", decoded),
            "Private path, external URL or escaping link in guide")


def reference(folder):
    """Keep the game's TSV order. Its rules file independently records each range and phase."""
    fields = input_path(folder, "catalogue.tsv").read_text().splitlines()
    rules = input_path(folder, "rules.txt").read_text().splitlines()
    require(fields and fields[0].split("\t") == "index group key label value min max step live unit".split(),
            "Unknown catalogue schema")
    lines = [i for i, line in enumerate(rules) if line and not line.startswith("#")]
    require(len(lines) == len(fields) > 1 and re.fullmatch("version=[1-9][0-9]*", rules[lines[0]]),
            "Missing, extra or unversioned rules")
    version = int(rules[lines[0]].split("=")[1])
    source = (ROOT / "Crossing/Assets/Core/RidgeConfig.cs").read_text()
    require(str(version) in re.findall(r"\b(?:World)?Version\s*=\s*(\d+)", source), "Unsupported rules version")
    table = []
    keys = set()
    for row, line in zip(fields[1:], lines[1:], strict=True):
        cells = row.split("\t")
        require(len(cells) == 10, "Malformed catalogue row")
        index, group, key, label, value, low, high, step, live, unit = cells
        require(index == str(len(table)) and group and label and re.fullmatch(r"[\w.]+", key) and
                key not in keys and "<" not in row and ">" not in row, f"Invalid or duplicate field {key}")
        require(int(low) <= int(value) <= int(high) and int(step) > 0 and live in ("True", "False"),
                f"Invalid bounds or phase for {key}")
        phase = "live" if live == "True" else "setup only"
        require(rules[line] == f"{key}={value}" and
                rules[line-1] == f"# {label}{unit} [{low}..{high}] step {step} {phase}",
                f"Rules and catalogue disagree on {key}")
        keys.add(key)
        table.append(cells)
    require("outerLimit" in keys, "Missing outerLimit")
    return version, table


def check_copy(directory, export, commit):
    directory, export = private(directory), private(export)
    require(re.fullmatch("[0-9a-f]{7,40}", commit), "Invalid guide commit")
    entries = inventory(directory)
    require(set(entries) == GUIDE and all(v[0] == "file" for v in entries.values()), "Unexpected guide files")
    for name in GUIDE:
        p = directory / name
        safe_text(p.read_text())
        if name in ("catalogue.tsv", "rules.txt"):
            source = input_path(export, name)
            require(not p.samefile(source) and p.read_bytes() == source.read_bytes(), f"Need matching independent {name}")
    version, rows = reference(export)
    outer = next(r[4] for r in rows if r[2] == "outerLimit")
    settings = (directory / "settings.html").read_text()
    review = (directory / "review.html").read_text()
    source = (ROOT / "Crossing/README.md").read_text().split("## Ridge ·", 1)[1].split("\n## ", 1)[0]
    headings = [re.sub("[^a-z]+", "-", h.lower()).strip("-") for h in re.findall(r"^### (.+)$", source, re.M)]
    require(headings and re.findall(r'<section id="([^"]+)">', review) == headings, "Changed guide sections")
    require(re.findall(r"Standard allows (\d+)\.", settings) == [outer] and
            re.findall(r"(\d+) outer permits", review) == [outer], "Stale shared outer permit limit")
    protocol = (ROOT / "Crossing/Assets/Link/DuelLink.cs").read_text()
    wire = re.search(r"const uint Version\s*=\s*(0x[a-fA-F0-9]+)", protocol)
    require(wire, "Unknown wire version")
    code = int(wire[1], 16).to_bytes(4, "little").decode("ascii")
    require(set(re.findall(r"\bDL[0-9]+\b", review)) == {code}, "Stale guide protocol")
    require("inside the starting alloy ring" not in review and "/*ITEMS*/" not in settings, "Stale guide")
    return dict(schema=1, version=version, commit=commit, rows=rows, protocol=code)


def check(directory, export, commit):
    data = check_copy(directory, export, commit)
    require(any(row[2] == "capacity" for row in data["rows"]), "Missing capacity")
    runtime = toolchain.resolve("browser")
    paths = runtime["paths"]
    with tempfile.TemporaryDirectory(dir=directory.parent, prefix="reader-") as scratch:
        # No inherited home, startup flags, proxy settings, personal cookies, trace or browser bridge.
        env = dict(HOME=scratch, TMPDIR=scratch, PATH=os.defpath, LANG="en_US.UTF-8")
        process = subprocess.run([paths["node"], Path(__file__).with_name("reader.cjs")],
            env=env, cwd=scratch, timeout=75, capture_output=True, text=True,
            input=json.dumps({**data, "paths": paths, "versions": runtime["versions"],
                              "pages": {p: (directory / p).read_text() for p in GUIDE}}))
        require(process.returncode == 0, process.stderr.strip()[:700] or "Reader check failed")
        return {**json.loads(process.stdout), "versions": runtime["versions"]}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("directory", type=Path)
    cli.add_argument("--export", type=Path, required=True, help="Independent CROSSING_RULE_REFERENCE output")
    cli.add_argument("--commit", required=True, help="Exact build label displayed in both pages")
    args = cli.parse_args()
    try:
        print(json.dumps(check(args.directory, args.export, args.commit), sort_keys=True))
    except (OSError, ValueError, KeyError, IndexError, subprocess.SubprocessError) as error:
        raise SystemExit(f"FAIL {error}") from None
