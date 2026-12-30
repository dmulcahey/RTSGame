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

from release import (GUIDE, input_path, match, private, read_reviewed_helper_receipt, read_rule_export, require,
                     rule_export_hashes, toolchain, unique)


def safe_text(text):
    # Check comments and inactive content too, before the isolated browser starts.
    decoded = unescape(unquote(unquote(text))).replace("\\", "/")
    require(not re.search(r"(?i)/users/|/home/|/private/|/tmp/|[.][.]/|(?:file|https?|ftp):|"
                          r"design/review/|CROSSING_[A-Z_]+|/\.codex/|/\.agents/", decoded),
            "Private path, external URL or escaping link in guide")


def reference(folder, *, with_receipt=False, expected=None):
    """Check export data. A standalone reference has no release provenance."""
    raw = read_rule_export(folder)
    hashes = rule_export_hashes(raw)
    if expected is not None:
        match(hashes, expected, "Reviewed helper export")
    receipt = json.loads(raw["reference.json"], object_pairs_hook=unique)
    require(isinstance(receipt, dict) and
            set(receipt) == {"schema", "version", "protocol", "count", "catalogue", "rules"} and
            all(type(receipt[k]) is int for k in ("schema", "version", "count")) and
            receipt["schema"] == 1 and isinstance(receipt["protocol"], str) and
            re.fullmatch(r"DL[0-9]{2}", receipt["protocol"]), "Invalid guide reference")
    fields = raw["catalogue.tsv"].decode().splitlines()
    rules = raw["rules.txt"].decode().splitlines()
    require(fields and fields[0].split("\t") == "index group key label value min max step live unit".split(),
            "Unknown catalogue schema")
    lines = [i for i, line in enumerate(rules) if line and not line.startswith("#")]
    require(len(lines) == len(fields) > 1 and re.fullmatch("version=[1-9][0-9]*", rules[lines[0]]),
            "Missing, extra or unversioned rules")
    version = int(rules[lines[0]].split("=")[1])
    require(version == receipt["version"], "Unsupported rules version")
    require(len(fields) - 1 == receipt["count"], "Incomplete exported catalogue")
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
    require(hashes["catalogue.tsv"] == receipt["catalogue"] and hashes["rules.txt"] == receipt["rules"],
            "Changed compiled export")
    if with_receipt:
        return version, table, receipt["protocol"], raw
    return version, table


def check_copy(directory, export, commit, *, helper_receipt, helper_receipt_sha256):
    directory, export = private(directory), export.absolute()
    require(re.fullmatch("[0-9a-f]{7,40}", commit), "Invalid guide commit")
    proof = read_reviewed_helper_receipt(helper_receipt, helper_receipt_sha256)
    require(proof["revision"].startswith(commit), "Guide commit does not match the reviewed helper revision")
    require({p.name for p in directory.iterdir()} == GUIDE, "Unexpected guide files")
    version, rows, code, raw = reference(export, with_receipt=True, expected=proof["export"])
    pages = {}
    for name in GUIDE:
        p = input_path(directory, name)
        require(p.stat().st_uid == os.getuid(), "Unexpected guide owner")
        data = p.read_bytes()
        pages[name] = data.decode()
        safe_text(pages[name])
        if name in raw:
            require(not p.samefile(input_path(export, name)) and data == raw[name],
                    f"Need matching independent {name}")
    settings, review = pages["settings.html"], pages["review.html"]
    require(set(re.findall(r"\bDL[0-9]+\b", review)) == {code}, "Stale guide protocol")
    require("inside the starting alloy ring" not in review and "/*ITEMS*/" not in settings, "Stale guide")
    provenance = dict(revision=proof["revision"], sourceSealSHA256=proof["source"],
                      payloadSHA256=proof["signed"]["payloadSHA256"], helperSHA256=proof["helper"],
                      checksSHA256=proof["checks"], helperReceiptSHA256=helper_receipt_sha256)
    return dict(schema=1, version=version, commit=commit, rows=rows, protocol=code, pages=pages,
                provenance=provenance)


def check(directory, export, commit, *, helper_receipt, helper_receipt_sha256):
    data = check_copy(directory, export, commit, helper_receipt=helper_receipt,
                      helper_receipt_sha256=helper_receipt_sha256)
    require({"siteLimit", "capacity"} <= {row[2] for row in data["rows"]}, "Missing capacity or siteLimit")
    runtime = toolchain.resolve("browser")
    paths = runtime["paths"]
    with tempfile.TemporaryDirectory(dir=directory.parent, prefix="reader-") as scratch:
        scratch = str(Path(scratch).resolve(strict=True))
        # No inherited home, startup flags, proxy settings, personal cookies, trace or browser bridge.
        env = dict(HOME=scratch, TMPDIR=scratch, PATH=os.defpath, LANG="en_US.UTF-8")
        process = subprocess.run([paths["node"], Path(__file__).with_name("reader.cjs")],
            env=env, cwd=scratch, timeout=75, capture_output=True, text=True,
            input=json.dumps({**data, "paths": paths, "versions": runtime["versions"]}))
        require(process.returncode == 0, process.stderr.strip()[:700] or "Reader check failed")
        return {**json.loads(process.stdout), "versions": runtime["versions"], "provenance": data["provenance"]}


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("directory", type=Path)
    cli.add_argument("--export", type=Path, required=True, help="Independent CROSSING_RULE_REFERENCE output")
    cli.add_argument("--commit", required=True, help="Exact build label displayed in both pages")
    cli.add_argument("--helper-receipt", type=Path, required=True, help="Retained official helper result")
    cli.add_argument("--helper-receipt-sha256", required=True, help="Independently reviewed helper receipt digest")
    args = cli.parse_args()
    try:
        print(json.dumps(check(args.directory, args.export, args.commit, helper_receipt=args.helper_receipt,
                               helper_receipt_sha256=args.helper_receipt_sha256), sort_keys=True))
    except (OSError, ValueError, KeyError, IndexError, subprocess.SubprocessError) as error:
        raise SystemExit(f"FAIL {error}") from None
