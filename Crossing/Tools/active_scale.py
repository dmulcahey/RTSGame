"""Generate a private active-roster overlay in a disposable sealed copy.

From Crossing use one of these profiles, with a fresh external output directory.
  Tools/python.sh -B Tools/active_scale.py --mobile 25000 --orders 50000 --out "$profile"
  Tools/python.sh -B Tools/active_scale.py --integrated 50000 --shares 26000,24000 --out "$profile"

Stage "$profile/overlay.json" last with workspace.py on the same base inputs.
--mobile is the existing per-seat, managed-only ACTIVE_SCALE trial.
--integrated plans combined mobile and building totals across all seats.
The optional --shares list adds one combined opening at the maximum total.
qualification.json also lists mobile stress controls with one extra HQ per seat.
Record each row with --combined-roster or --active-roster as named by kind.
Use requested as its total. Supply --shares only for a custom combined split.
Only the diagnostic player can use that profile. Neither mode proves gameplay.
"""
import argparse
import json
from pathlib import Path

import scale


def base(source):
    doc = scale.decode(source)
    cap = doc["capacity"]
    scale.require(not cap.get("headlessTrial") and not cap.get("integratedTrial"),
                  "Start each trial from the installed profile.")
    return doc


def qualification(source, mobile, orders):
    """Raise only the roster and the readers that need room for this trial."""
    doc = base(source)
    cap = doc["capacity"]
    scale.require(type(mobile) is int and mobile > max(cap["mobile"], cap["render"]["mobile"])
                  and type(orders) is int, "Specify a larger per-seat population and its plan budget.")
    cap["headlessTrial"] = True
    reserve(cap, mobile, orders)
    proposed = scale.decode(scale.encode(doc))
    scale.resolve(proposed, {})  # Core validates orders per actor and encoded widths.
    return proposed


def reserve(cap, mobile, orders):
    cap["mobile"] = mobile
    for name in ("save", "wire"):
        cap[name]["mobile"] = max(cap[name]["mobile"], mobile)
    cap["command"]["orders"] = orders
    cap["save"]["orders"] = max(cap["save"]["orders"], orders)
    cap["wire"]["orders"] = max(cap["wire"]["orders"], orders + 1)


def integrated_profile(source, maximum, limits, shares=None):
    """Size the paired physical envelope for every admitted deployment."""
    doc = base(source)
    cap = doc["capacity"]
    cap["integratedTrial"] = maximum
    if shares is not None:
        cap["combinedShares"] = shares
    mobile = max(cap["mobile"], scale.trial_mobile(cap, limits))
    reserve(cap, mobile, max(cap["command"]["orders"], mobile * limits["ordersPerActor"]))
    render = cap["render"]
    render["mobile"] = max(render["mobile"], mobile)
    render["apertures"] = max(render["apertures"], limits["players"] * mobile)
    return scale.decode(scale.encode(doc))


def overlay(out, mobile=None, orders=None, *, integrated=None, shares=None):
    scale.require(out.is_absolute() and not out.resolve().is_relative_to(scale.ROOT)
                  and out.parent.is_dir() and not out.exists() and not out.is_symlink(),
                  "Use a fresh external private directory.")
    if integrated is None:
        scale.require(shares is None, "Use --shares only with --integrated.")
        source = scale.snapshot(scale.SOURCE)
        scale.check(scale.ROOT, scale.decode(source))
        write(out, qualification(source, mobile, orders))
        return

    import workspace
    scale.require(mobile is None and orders is None, "Integrated trials derive the per-seat limits.")
    with workspace.lease(scale.ROOT, None, read_only=True) as seal:
        workspace.verify(scale.ROOT, seal)
        source = scale.snapshot(scale.SOURCE)
        checked = scale.check(scale.ROOT, scale.decode(source))
        profile = integrated_profile(source, integrated, checked["limits"], shares)
        scale.resolve(profile, {})
        _, limits, graph = scale.inspect_capacity(scale.ROOT, profile["capacity"])
        plan = dict(revision=seal["revision"], inputs=scale.digest(json.dumps(seal["files"], sort_keys=True).encode()),
                    limits=limits, trials=scale.trial_rosters(integrated, limits, shares))
        write(out, profile, graph, plan)


def write(out, profile, graph=None, plan=None):
    catalogue = scale.SOURCE.relative_to(scale.ROOT).as_posix()
    changes = {catalogue: scale.encode(profile), **scale.projections(profile)}
    if graph is not None:
        changes[scale.limits.GRAPH] = graph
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
    overlay = (json.dumps(rows, indent=2) + "\n").encode()
    if plan is not None:
        plan["overlay"] = scale.digest(overlay)
        (out / "qualification.json").write_text(json.dumps(plan, indent=2) + "\n")
    (out / "overlay.json").write_bytes(overlay)


def seat_counts(text):
    parts = text.split(",")
    if not all(part.isascii() and part.isdecimal() for part in parts):
        raise argparse.ArgumentTypeError("Expected comma-separated combined seat counts.")
    return [int(part) for part in parts]


if __name__ == "__main__":
    import scenario
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--mobile", type=int)
    mode.add_argument("--integrated", type=int, choices=scale.TRIAL_TOTALS)
    parser.add_argument("--shares", type=seat_counts)
    parser.add_argument("--orders", type=int)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if (args.mobile is None) != (args.orders is None):
        parser.error("--orders is required with --mobile only.")
    if args.shares is not None and args.integrated is None:
        parser.error("--shares requires --integrated.")
    try:
        with scenario.isolation.slot("managed", 600):
            overlay(args.out, args.mobile, args.orders, integrated=args.integrated, shares=args.shares)
    except (OSError, ValueError) as error:
        parser.error(str(error))
