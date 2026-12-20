"""Generate a private capacity overlay for a sealed ACTIVE_SCALE scenario.

From Crossing in a disposable copy:
  Tools/python.sh -B Tools/active_scale.py --mobile 2000 --orders 4000 --out "$profile"
Stage "$profile/overlay.json" with workspace.py after the corresponding source
overlay. Run Tools/scenario.sh batch --out "$result" ACTIVE_SCALE in that copy.
This managed trial cannot build a Unity player. Its results cover only the
exercised map, orders and queues. Render reserves remain at the installed size.
"""
import argparse
import json
from pathlib import Path

import scale


def qualification(source, mobile, orders):
    """Raise only the roster and the readers that need room for this trial."""
    doc = scale.decode(source)
    cap = doc["capacity"]
    scale.require(not cap.get("headlessTrial") and type(mobile) is int and
                  mobile > max(cap["mobile"], cap["render"]["mobile"]) and type(orders) is int,
                  "Specify a larger per-seat population and its plan budget.")
    cap["mobile"] = mobile
    cap["headlessTrial"] = True
    for name in ("save", "wire"):
        cap[name]["mobile"] = max(cap[name]["mobile"], mobile)
    cap["command"]["orders"] = orders
    cap["save"]["orders"] = max(cap["save"]["orders"], orders)
    cap["wire"]["orders"] = max(cap["wire"]["orders"], orders + 1)
    proposed = scale.decode(scale.encode(doc))
    scale.resolve(proposed, {})  # Core validates orders per actor and encoded widths.
    return proposed


def overlay(out, mobile, orders):
    scale.require(out.is_absolute() and not out.resolve().is_relative_to(scale.ROOT)
                  and out.parent.is_dir() and not out.exists(), "Use a fresh external private directory.")
    source = scale.SOURCE.read_bytes()
    scale.check(scale.ROOT, scale.decode(source))
    profile = qualification(source, mobile, orders)
    catalogue = scale.SOURCE.relative_to(scale.ROOT).as_posix()
    changes = {catalogue: scale.encode(profile), **scale.projections(profile)}
    rows = {}
    out.mkdir(mode=0o700)
    for key, data in changes.items():
        before = scale.snapshot(scale.ROOT / key)
        if before == data:
            continue
        path = out / key
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        rows[key] = dict(file=key, before=scale.digest(before), after=scale.digest(data))
    (out / "overlay.json").write_text(json.dumps(rows, indent=2) + "\n")


if __name__ == "__main__":
    import scenario
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--mobile", type=int, required=True)
    parser.add_argument("--orders", type=int, required=True)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    try:
        with scenario.isolation.slot("managed", 600):
            overlay(args.out, args.mobile, args.orders)
    except (OSError, ValueError) as error:
        parser.error(str(error))
