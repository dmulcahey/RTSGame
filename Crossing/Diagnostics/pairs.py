"""Advisory paired screens for Watch. Only compare opposite assignments of the same start."""
from collections import Counter, defaultdict
from math import sqrt
from pathlib import Path
import sys

sys.path.append(str(Path(__file__).resolve().parents[1] / "Tools"))
import watch_stops as stops

FACTIONS = ("FarShore", "Custodians")
BANKS = ("west", "east")
# Screening choices, not rules of the game or significance tests for human play.
MIN_BOARDS, MIN_SHARE = 8, .75
TRIP_RATIO, EXTRA_MM = 1.5, 2000
LOAD_RATIO, MIN_LOADS, MIN_SECONDS = 2, 100, 600


def _wilson(k, n):
    if not n:
        return None
    z = 1.96
    p = k / n
    center = p + z*z/(2*n)
    width = z * sqrt((p*(1-p) + z*z/(4*n)) / n)
    scale = 1 + z*z/n
    return [max(0, (center-width)/scale), min(1, (center+width)/scale)]


def _direction(values, minimum, ratio, gap):
    if any(x is None or x < 0 for x in values):
        return None
    lo, hi = sorted(values)
    if hi >= minimum and hi >= lo * ratio and hi - lo >= gap:
        return values.index(hi)


def _map_alerts(pair):
    for metric in ("tripMm", "deliveries"):
        values = pair[metric]
        if metric == "tripMm":
            seats = [_direction(v, 0, TRIP_RATIO, EXTRA_MM) for v in values]
            tick, label = 1, "longer opening trip (mm)"
        else:
            if min(pair["ticks"]) < MIN_SECONDS * pair["rate"]:
                continue
            seats = [_direction(v, MIN_LOADS, LOAD_RATIO, 1) for v in values]
            tick, label = pair["ticks"][0], "more deliveries"
        if seats[0] is None or seats[0] != seats[1]:
            continue
        bank = BANKS[seats[0]]
        yield dict(kind="map-effect", case=pair["cases"][0], tick=tick, metric=metric, bank=bank,
                   cases=pair["cases"], values=values,
                   detail=f"{pair['code']} start {pair['starts']} · {bank} {label} in both swaps "
                          f"(west/east {values[0][0]}/{values[0][1]} and {values[1][0]}/{values[1][1]}).",
                   next="Check routes, congestion and losses in both games, then vary the starts.")


def _screen(kind, labels, rows, alerts):
    counts = Counter(p[kind] for p in rows if kind in p)
    n = sum(counts.values())
    leading = max(labels, key=lambda label: counts[label])
    share = counts[leading] / n if n else None
    interval = _wilson(counts[leading], n)
    flagged = n >= MIN_BOARDS and share >= MIN_SHARE and interval[0] > .5
    if flagged:
        support = [p for p in rows if p.get(kind) == leading]
        first = support[0]
        alerts.append(dict(kind=kind+"-skew", case=first["cases"][0], tick=first["ticks"][0],
                           cases=[key for p in support for key in p["cases"]], leader=leading,
                           share=share, interval=interval, boards=n,
                           detail=f"{leading} won both games on {counts[leading]}/{n} {kind} sweep boards.",
                           next="Repeat on held-out layouts and vary AI policy before considering a balance change."))
    return dict(counts={label: counts[label] for label in labels}, boards=n,
                leader=leading if n and counts[leading]*2 > n else None,
                leadingShare=share, interval95=interval, flagged=flagged)


def analyze(records):
    slots = defaultdict(dict)
    duplicates = 0
    outcomes = Counter()
    for record in records:
        c = record["case"]
        winner = stops.outcome(record["result"]["winner"], *stops.case_roster(c))
        if not c["paired"]:
            continue
        west = c["west"]
        if west not in FACTIONS:
            raise ValueError("Unknown west assignment")
        pads = tuple(b["pad"] for b in record["audit"]["map"]["banks"])
        identity = (c["board"], c["starts"], pads, c["rules"], c["ticks"], c["rate"])
        slot = slots[identity]
        if west in slot:
            duplicates += 1
            continue
        slot[west] = record
        outcomes[winner] += 1

    pairs, alerts, boards = [], [], {}
    for identity, slot in sorted(slots.items()):
        if len(slot) != 2:
            continue
        a, b = (slot[f] for f in FACTIONS)
        c = a["case"]
        winners = [r["result"]["winner"] for r in (a, b)]
        pair = dict(code=c["code"], starts=c["starts"], pads=list(identity[2]), rate=c["rate"],
                    cases=[a["key"], b["key"]], winners=winners,
                    ticks=[r["result"]["tick"] for r in (a, b)],
                    tripMm=[[bank["bestTripMm"] for bank in r["audit"]["map"]["banks"]] for r in (a, b)],
                    deliveries=[[bank["deliveries"] for bank in r["audit"]["banks"]] for r in (a, b)])
        if all(w in (0, 1) for w in winners):
            if winners[0] == winners[1]:
                pair["bank"] = BANKS[winners[0]]
            else:
                pair["faction"] = FACTIONS[winners[0]]
        # Preselect the lowest paired start before inspecting outcomes. Never replace
        # a draw or cutoff by a win at a different start on the same board.
        pair["selected"] = c["board"] not in boards
        boards.setdefault(c["board"], pair)
        pairs.append(pair)
        alerts.extend(_map_alerts(pair))
    result = dict(pairs=pairs, alerts=alerts, boards=len(boards), duplicates=duplicates,
                  unpaired=len(slots)-len(pairs), windows=outcomes[-1], draws=outcomes["draw"],
                  terminalWins={bank: outcomes[i] for i, bank in enumerate(BANKS)})
    for kind, labels in (("bank", BANKS), ("faction", FACTIONS)):
        result[kind] = _screen(kind, labels, boards.values(), alerts)
    return result


def markdown(result):
    lines = ["## Swapped factions", "",
             f"{len(result['pairs'])} pairs on {result['boards']} distinct boards · "
             f"{result['unpaired']} unpaired · {result['duplicates']} duplicates excluded. "
             f"Unique eligible games include {result['windows']} windows and {result['draws']} draws.",
             "", "Each board contributes its lowest paired start. Only two outright wins for the same "
             "bank or the same faction count in that comparison. Intervals describe shares conditional "
             "on those sweeps. Layouts and bot policies limit generalization.", ""]
    for kind in ("bank", "faction"):
        row = result[kind]
        scores = ", ".join(f"{name} {count}" for name, count in row["counts"].items())
        ci = row["interval95"]
        text = (f"higher share {row['leadingShare']:.1%} (95% Wilson {ci[0]:.1%}–{ci[1]:.1%})"
                if ci else "no directional evidence")
        status = "below sample minimum" if row["boards"] < MIN_BOARDS else (
            "investigate" if row["flagged"] else "no flag")
        lines.append(f"- {kind.title()} sweeps · {scores} · {text} · {status}")
    return lines + [""]


def fixture_roster():
    paired, maximum = stops.participant_limits()
    # A deliberately synthetic outcome ensures no detector assumes a seat ID.
    return dict(seats=paired, paired=True, draw=maximum+1)


def _fixture(winners=(0, 1), trips=(6900, 6900), loads=(100, 100), size=8):
    """Synthetic observations with known directional effects. Never enter natural sample counts."""
    return [dict(key=f"fixture-{i}-{s}",
                 case=dict(west=west, board=str(i), starts=0, code=f"B{i}", rules="default",
                           ticks=18000, rate=30, **fixture_roster()),
                 audit=dict(map=dict(banks=[dict(pad=j, bestTripMm=v) for j, v in enumerate(trips)]),
                            banks=[dict(deliveries=v) for v in loads]),
                 result=dict(tick=18000, winner=winners[s]))
            for i in range(size) for s, west in enumerate(("FarShore", "Custodians"))]


def controls():
    """Counterfactual input checks, separate from live detector certification."""
    checks = {}
    for name, winner, settings, target in (
            ("faction-skew", "FarShore", {}, "leader"),
            ("bank-skew", "east", dict(winners=(1, 1)), "leader"),
            ("map-effect", "east", dict(size=1, trips=(4000, 6000)), "bank"),
            ("map-effect", "west", dict(size=1, loads=(100, 50)), "bank")):
        key = name+"-"+winner
        records = _fixture(**settings)
        expected = (name, winner)

        def exact(rows):
            return len(rows) == 1 and (rows[0]["kind"], rows[0].get(target)) == expected

        positive = analyze(records)["alerts"]
        checks[key] = exact(positive)
        checks[key+"-order"] = analyze(list(reversed(records)))["alerts"] == positive
        checks[key+"-missing-swap"] = not analyze(records[:-1])["alerts"]
        checks[key+"-suppressed"] = not exact([])
        checks[key+"-wrong-target"] = not exact([{"kind": name, target: "wrong"}])
        checks[key+"-unrelated"] = not exact([{"kind": "unrelated", target: winner}])
    checks["neutral"] = not analyze(_fixture((0, 0), size=4) + _fixture((1, 1))[8:])["alerts"]
    checks["repeat"] = not analyze(_fixture(size=1)*10)["alerts"]
    checks["cutoff"] = not analyze(_fixture((0, -1)))["alerts"]
    checks["draw"] = not analyze(_fixture((fixture_roster()["draw"], 1)))["alerts"]
    checks["shorter-trip-gap"] = not analyze(_fixture(trips=(4000, 5999), size=1))["alerts"]
    checks["small-delivery-sample"] = not analyze(_fixture(loads=(99, 10), size=1))["alerts"]
    return checks
