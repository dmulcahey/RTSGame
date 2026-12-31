#!/usr/bin/env python3
"""Compare two actual red case artifacts, never reinterpret a test exit as pass.

This strict, read-only check accepts one managed, non-divergent, pinned
failure per execution and requires byte-identical complete history/checkpoint
and prepared archive. Production runners have independently replayed each
history before retaining it. Independently check the original cut against the
failure history at its exact cursor through production before using this
diagnosis. If archive bytes differ this check deliberately refuses; use
production-decoder comparison rather than weakening it.
"""
import argparse
import hashlib
import json
from pathlib import Path
import stat
import uuid


def require(condition, message):
    if not condition:
        raise ValueError(message)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "Duplicate JSON field")
        result[key] = value
    return result


def digest(data):
    return hashlib.sha256(data).hexdigest().upper()


def private(path, directory=False, require_private=True):
    mode = path.lstat().st_mode
    require(not stat.S_ISLNK(mode) and (stat.S_ISDIR(mode) if directory else stat.S_ISREG(mode)),
            f"Not a private ordinary {'directory' if directory else 'file'}: {path}")
    if require_private:
        require(mode & 0o077 == 0, f"Nonprivate evidence: {path}")


def load_failure(folder, selector):
    require(folder.is_absolute(), "Absolute failure directory required")
    private(folder, directory=True)
    required = {"case.json", "managed.json", "history.rcm", "checkpoint.rcm", "failure.json", "recent.json"}
    names = {entry.name for entry in folder.iterdir()}
    require(names == required, "Unsupported, incomplete or divergent failure evidence")
    data = {}
    for name in sorted(names):
        path = folder / name
        private(path)
        data[name] = path.read_bytes()

    def doc(name):
        return json.loads(data[name], object_pairs_hook=unique)

    case, failure, pin = doc("case.json"), doc("failure.json"), doc("managed.json")
    seal_order = ["case.json", "history.rcm", "checkpoint.rcm", "failure.json", "recent.json"]
    seal = digest("\n".join(name + " " + digest(data[name]) for name in seal_order if name in data).encode())
    require(pin == {"format": 1, "evidence": seal}, "Managed evidence pin does not verify")
    suite, family = selector.split(".", 1)
    require(case["format"] == 2 and case["suite"] == suite and case["family"] == family
            and case["matches"] == 1 and case["hosts"] == 0
            and case["reproduce"] == "Tools/scenario.sh suite " + suite, "Not the selected single managed failure")
    require(failure["related"] is False and type(failure["failingTick"]) is int
            and type(failure["operation"]) is int and failure["operation"] == failure["lastValidOperation"],
            "Ambiguous or nonterminal failure cursor")
    require(failure["expected"] == case["expected"] and failure["actual"] == case["actual"]
            and failure["message"] == case["message"] and failure["message"] and failure["reason"],
            "Inconsistent actual failure identity")
    require(type(failure["recording"]["EndTick"]) is int
            and failure["failingTick"] == failure["recording"]["EndTick"]
            and failure["operation"] == failure["recording"]["InputCount"],
            "Failure is not at the fully retained history end")
    require(uuid.UUID(case["build"]).int != 0, "Missing source build identity")
    return case, failure, data


def load_preparation(folder):
    require(folder.is_absolute(), "Absolute fixture directory required")
    private(folder, directory=True, require_private=False)
    names = {"source.json", "inputs.json", "expected.json", "original.rcm"}
    require({entry.name for entry in folder.iterdir()} == names, "Incomplete or extra preparation inputs")
    data = {}
    for name in names:
        path = folder / name
        private(path, require_private=False)
        data[name] = path.read_bytes()
    source = json.loads(data["source.json"], object_pairs_hook=unique)
    expected = json.loads(data["expected.json"], object_pairs_hook=unique)
    require(source["format"] == 1 and source["origin"] == "simulator-generated"
            and source["archiveSha256"] == digest(data["original.rcm"])
            and source["inputsSha256"] == digest(data["inputs.json"])
            and source["expectedSha256"] == digest(data["expected.json"]), "Changed preparation companion")
    return source, expected, data


def compare(selector, original_failure, restored_failure, original_cut, restored_cut):
    require(original_failure.resolve() != restored_failure.resolve(), "Need separate actual executions")
    before, left, old = load_failure(original_failure, selector)
    after, right, new = load_failure(restored_failure, selector)
    source, expected, prep = load_preparation(original_cut)
    regenerated, expected_new, prep_new = load_preparation(restored_cut)
    require(all(source[field] == regenerated[field] for field in ("recipe", "simulation", "state", "Seed",
                "Staged", "EndTick", "FinalFingerprint", "archiveSha256"))
            and prep["original.rcm"] == prep_new["original.rcm"], "Original vs regenerated preparation differs")
    require(expected["boundary"] == expected_new["boundary"] and expected["applied"] == expected_new["applied"],
            "Changed preparation boundary or input cursor")
    require(before["origin"] and before["origin"] != source["recipe"] and after["origin"] == source["recipe"],
            "Need actual original author and restored fixture execution")
    regenerated_inputs = json.loads(prep_new["inputs.json"], object_pairs_hook=unique)
    captured_opening = regenerated_inputs.get("Opening", regenerated_inputs)
    require(captured_opening.get("CapturedArchiveSha256") == source["archiveSha256"],
            "Regenerated data does not identify actual original capture")
    require(before["name"] == after["name"] and before["controls"] == after["controls"],
            "Changed registered predicate or execution controls")
    for field in ("reason", "expected", "actual", "message", "failingTick", "operation",
                  "lastValidOperation", "checkpoint", "checkpointOperation", "recording"):
        require(left[field] == right[field], f"Different actual failure: {field}")
    # A direct throw can lack CallerArgumentExpression; exact exception/type,
    # cursor, unchanged test owner and full histories establish identity.
    require(left["failingTick"] > source["EndTick"] or left["operation"] > expected["applied"],
            "Failure occurred before the qualified preparation boundary")
    for name in ("history.rcm", "checkpoint.rcm"):
        require(old[name] == new[name], f"Retained {name} bytes differ; independent production comparison required")
    return dict(selector=selector, reason=left["reason"], message=left["message"], tick=left["failingTick"],
                applied=left["operation"], history=digest(old["history.rcm"]),
                checkpoint=digest(old["checkpoint.rcm"]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("selector")
    parser.add_argument("original_failure", type=Path)
    parser.add_argument("restored_failure", type=Path)
    parser.add_argument("original_cut", type=Path)
    parser.add_argument("restored_cut", type=Path)
    args = parser.parse_args()
    try:
        proof = compare(args.selector,args.original_failure,args.restored_failure,args.original_cut,args.restored_cut)
        print(f"RED_EQUIVALENT {proof['selector']} tick={proof['tick']} operation={proof['applied']} "
              f"history={proof['history']} checkpoint={proof['checkpoint']}: {proof['reason']}: {proof['message']}")
        print("Conversion equivalence only; both actual gameplay tests remain RED.")
    except (ValueError, KeyError, TypeError, OSError) as error:
        parser.exit(1, f"Red equivalence NOT established: {error}\n")
