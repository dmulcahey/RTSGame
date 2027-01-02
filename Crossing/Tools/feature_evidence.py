"""Derive scoped evidence from raw probes. A requested mode is never a result."""
from functools import lru_cache
import json
from math import isfinite
from pathlib import Path
import re

from workspace import require, unique


class InvalidExperiment(ValueError):
    """Keep diagnosis and evidence separate from an engine or hardware verdict."""
    def __init__(self, classification, reason):
        super().__init__(reason)
        self.classification = classification


def verdict(classification, reason, **facts):
    return dict(classification=classification, reason=reason, promotable=False, **facts)


def classify(feature, *, executions=None):
    """Describe a validated feature observation. Execution alone cannot establish a gain."""
    if executions is not None:
        require(type(executions) is int and executions >= 0, "Invalid feature execution count")
    reason = feature["reason"]
    result = dict(target=feature["target"], executions=executions)
    if feature.get("status") == "uninstrumented":
        return verdict("uninstrumented", reason, **result)
    if feature["capability"] == "unsupported":
        # Reconstruct the only negative hardware observation emitted by the player.
        require(feature.get("scope") == "window" and
                display_event(HDR_PREFIX + " ".join(f"{key}={feature[key]}" for key in HDR_FIELDS)) == feature,
                "Missing affirmative hardware probe")
        return verdict("confirmed unsupported", reason, **result)
    if feature["environment"] == "unavailable":
        return verdict("environment unavailable", reason, **result)
    if executions == 0:
        reason = "No execution observed for the requested workload"
    return verdict("inconclusive", reason, **result)


def record(fields, *, compatible=None, witness=None):
    """Only a target-specific capability probe can establish incompatibility.
    A separate, matching observation can verify activation for its stated scope.
    Never trust a result supplied by the producer.
    """
    target = fields["target"]
    available = fields["environment"]
    require(available in ("unknown", "unavailable", "available") and
            all(fields[key] for key in ("target", "requested", "active", "reason")) and
            not {"result", "verified", "verifiedBy"}.intersection(fields), "Invalid feature evidence")
    capability = "unknown" if compatible is None else "supported" if compatible else "unsupported"
    require(fields["capability"] == capability and
            (compatible is None or type(compatible) is bool and target not in ("none", "unknown")),
            f"Unsubstantiated hardware capability for {target}")
    if witness is None:
        return dict(fields, result="untested")
    require(fields.get("scope") not in ("offscreen", "window"),
            "Runtime activation cannot verify presentation")
    source, observed = witness
    require(source and available == "available" and compatible is not False and
            observed == fields["active"] and observed != "unknown", f"Unverified activation on {target}")
    return dict(fields, result="verified", verifiedBy=source)


HDR_PREFIX = "Crossing HDR "
HDR_FIELDS = frozenset(("target", "capability", "environment", "requested", "active", "reason",
                        "scope", "capture", "switch", "gamut", "format", "paperWhite", "minNits",
                        "maxNits", "potential", "headroom", "refreshHz", "refreshSource", "generation"))
LOCK = HDR_PREFIX + "locked"


def display_event(line):
    require(line.startswith(HDR_PREFIX), "Missing HDR probe prefix")
    fields = unique(token.split("=") for token in line.removeprefix(HDR_PREFIX).split())
    require(fields.keys() == HDR_FIELDS and all(fields.values()) and
            fields["requested"] in ("Auto", "On", "Off") and fields["active"] in ("unknown", "HDR", "SDR")
            and fields["scope"] in ("window", "offscreen") and fields["capture"] in ("none", "SDR")
            and re.fullmatch(r"[1-9][0-9]*", fields["generation"])
            and fields["switch"] in ("unknown", "runtime", "restart")
            and (fields["environment"] == "available") == (fields["active"] != "unknown"),
            "Invalid HDR probe or presentation claim")
    # Only NSScreen's *potential* identifies EDR support. Current headroom can
    # fall to one on a capable display. Unity availability is session-specific.
    compatible = None
    if fields["potential"] != "unknown":
        potential = float(fields["potential"])
        require(fields["scope"] == "window" and re.fullmatch(r"CG-[1-9][0-9]*", fields["target"])
                and isfinite(potential) and potential >= 1, "Invalid HDR capability probe")
        compatible = potential > 1
    if fields["reason"] == "incompatible":
        require(compatible is False, "Missing affirmative evidence of HDR incompatibility")
    if fields["refreshHz"] == "unknown":
        require(fields["refreshSource"] == "unknown", "Missing refresh measurement")
    else:
        rate = float(fields["refreshHz"])
        require(fields["refreshSource"] == "window" and isfinite(rate) and rate > 0,
                "Invalid display refresh measurement")
    if fields["scope"] == "offscreen":
        require(fields["target"] == "none" and fields["environment"] == "unavailable" and
                fields["reason"] == "batch" and fields["refreshHz"] == "unknown" and
                fields["active"] == "unknown", "Offscreen capture cannot establish HDR presentation")
    # A swapchain may briefly remain HDR across a screen change. This is
    # still only an activation reading, never a panel verification.
    return record(fields, compatible=compatible)


def display(text, *, scope, measured=False):
    # Allow asynchronous acquisition before sampling. Fail on any change
    # after the first sample boundary, including a transient switch back.
    current = locked = None
    for line in text.splitlines():
        if line == LOCK:
            require(current and (not measured or not locked), "Missing or ambiguous HDR measurement boundary")
            if scope == "window":
                require(current["reason"] in ("ready", "disabled", "restart", "headroom", "incompatible", "capture")
                        and current["capability"] != "unknown"
                        and (current["environment"] == "available" or current["capability"] == "unsupported")
                        and not (current["capture"] == "SDR" and current["active"] == "HDR"),
                        "HDR output unsettled at measurement start")
            locked = current
        elif line.startswith(HDR_PREFIX):
            current = display_event(line)
            require(current["scope"] == scope and (not locked or current == locked),
                    f"Changed or mismatched HDR output for {scope}")
            if not measured:
                locked = current
    if not current and scope == "offscreen" and re.search(
            r"^DISPLAY [^\n]* outputAvailable=false$", text, re.M):
        # A failed output query is affirmative evidence only about this environment.
        raise InvalidExperiment("environment unavailable", "Missing HDR probe. Offscreen display unavailable.")
    require(current, f"Missing HDR probe for {scope}. Display availability and capture format alone are insufficient")
    require(locked, "Missing HDR output measurement boundary")
    return current


def fixed(features):
    """Generations identify transitions within a run, not across independent launches."""
    display = {k: v for k, v in features["hdrPresentation"].items() if k != "generation"}
    return dict(features, hdrPresentation=display)


# Shared objective gameplay checks. The runner supplies the observations
# from the same pass that seals each executable result.
FLIGHT_TIMED = (*(f"dock-approach/seat-{seat}/{fit}" for seat in (0, 1) for fit in ("normal", "canted")),
                "real-paid-guard-transit")
FLIGHT_DIRECT = ("wide/ordered-ally-and-tower", "compact/contacts", "resized-guard-sections",
                 *(f"{test}/{fit}" for test in ("brace", "ground") for fit in ("native", "resized")),
                 "dock-sections/seat-0", "dock-sections/seat-1",
                 *(f"GuardLane/{mode}" for mode in ("clear", "displaced", "victim-killed", "shooter-killed", "friendly", "zero")),
                 *(f"{test}/{mode}" for test in ("GuardVolley", "GuardPromotion") for mode in ("scalar", "indexed")),
                 "GuardClock/unequal-interval-order", "GuardSight/visible-at-launch", "GuardSight/hidden-at-launch",
                 "GuardSightCut/window", "GuardSegmentSight/segment", "GuardSegmentPublication/publication",
                 "GuardRejected/rejected-mount")
FLIGHT_CASES = {f"FLIGHT_CONTACTS.{name.replace('/', '.')}": name for name in (*FLIGHT_TIMED, *FLIGHT_DIRECT)}
TRAIL_OWNER = "DuelChecks.TrailChecks"
TRAIL_CASES = {
    **{f"TRAIL.{TRAIL_OWNER}.NorthConvoy.{width.capitalize()}.{seat}":
       (f"NorthConvoy/{width}/seat-{seat}", "north-convoy")
       for width in ("wide", "compact") for seat in (0, 1)},
    **{f"TRAIL.{TRAIL_OWNER}.CrewThrough.{seat}.{side}":
       (f"CrewThrough/seat-{seat}/side-{sign}", "crew-through")
       for seat in (1, 0) for side, sign in (("West", -1), ("East", 1))},
}
TRAIL_PREFIX = f"TRAIL.{TRAIL_OWNER}."
TRAIL_PROBE_PREDICATES = {
    TRAIL_PREFIX + "BridgePermits": (
        *(f"BridgePermits/EmptyBreachSight/{seat}" for seat in (0, 1)),
        *(f"BridgePermits/ReducedLimitRaces/{distance}/{policy}"
          for distance in ("far", "near") for policy in ("retain", "cancel")),
        *(f"BridgePermits/FieldPermits/{seat}" for seat in (0, 1))),
    TRAIL_PREFIX + "RecruitmentChecks": (
        "RecruitmentChecks/RecruitmentRules", "RecruitmentChecks/CombinedClaims",
        *(f"RecruitmentChecks/{method}/{seat}" for seat in (0, 1) for method in
          ("RecruitmentFloor", "RecruitmentConversion", "RecruitmentStudy", "RecruitmentEscrow"))),
    TRAIL_PREFIX + "PlayerSpan": tuple(f"PlayerSpan/{width}/seat-{seat}"
                                      for width in ("wide", "compact") for seat in (0, 1)),
    TRAIL_PREFIX + "FreeTerrain": tuple(f"FreeTerrain/{method}/{seat}"
                                       for seat in (0, 1) for method in ("span", "OpenGrove")),
    TRAIL_PREFIX + "ConvoyDecision": ("ConvoyDecision/0", "ConvoyDecision/1",
                                      "ConvoyDecision/ConvoyDeliveryLane"),
}
TRAIL_PROBE_SPANS = {
    TRAIL_PREFIX + "BridgePermits": {
        name: (name + "/dispatch", name + "/control", name + "/settlement")
        for name in TRAIL_PROBE_PREDICATES[TRAIL_PREFIX + "BridgePermits"] if "/ReducedLimitRaces/" in name},
    TRAIL_PREFIX + "PlayerSpan": {
        name: tuple(f"{name}/{step}" for step in ("construction", "idle-construction", "opening",
                                                   "idle-opening", "sight-and-crossing"))
        for name in TRAIL_PROBE_PREDICATES[TRAIL_PREFIX + "PlayerSpan"]},
    TRAIL_PREFIX + "FreeTerrain": {
        name: (name + "/construction", name + "/control", name + "/crossing-and-repair")
        for name in TRAIL_PROBE_PREDICATES[TRAIL_PREFIX + "FreeTerrain"] if "/span/" in name},
    TRAIL_PREFIX + "RecruitmentChecks": {
        predicate: ((predicate,) if "/RecruitmentFloor/" in predicate else
                    (predicate + "/reservation", predicate + "/ammunition"))
        for predicate in TRAIL_PROBE_PREDICATES[TRAIL_PREFIX + "RecruitmentChecks"]
        if "/RecruitmentFloor/" in predicate or "/RecruitmentEscrow/" in predicate},
    TRAIL_PREFIX + "ConvoyDecision": {"ConvoyDecision/ConvoyDeliveryLane":
                                       ("ConvoyDecision/ConvoyDeliveryLane",)},
}
TRAIL_PROBE_COUPLED = {selector: tuple(name for name in names if name not in TRAIL_PROBE_SPANS.get(selector, {}))
                       for selector, names in TRAIL_PROBE_PREDICATES.items()}
TRAIL_PROBE_DIRECT = frozenset(TRAIL_PROBE_COUPLED[TRAIL_PREFIX + "RecruitmentChecks"])

# Reach invokes the same TrailFamilies in order, inside one enclosing case.
# Their observations stay bound to that case, without separate timing credit.
TRAIL_GROUPS = frozenset({f"REACH.{TRAIL_OWNER}", "RIDGE_MANAGED.DuelChecks.ReachChecks",
                          "RIDGE_FOCUS.DuelChecks.ReachChecks"})
OFF_CHART_OPENINGS = {
    "OffChart.Detached615": (615, True, 1, True),
    "OffChart.Detached615Wide": (615, False, 1, True),
    "OffChart.Mainland68231.0": (68231, True, 0, False),
    "OffChart.Mainland68231.1": (68231, True, 1, False),
    "OffChart.Mainland0.1": (0, True, 1, False),
}
DETACHED_RAMP = "COAST_EXPEDITION.DetachedRamp"
# This regression covers the reopened 68231 wide survey. Each executed draw
# also reports the live count so a change to the survey cannot go unnoticed.
ROLE_SURVEY_DRAWS = 240
LANDING_OBSTACLES = ("Ferry", "Worker", "Heavy")

FOCUS_GAMEPLAY_ROOT = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
FIELD_ANGLES = "RIDGE_SCENARIOS.DuelChecks.FieldAngles"
FIELD_ANGLE_VARIANTS = (*(f"signed-{sign}-{edge}" for sign in ("negative", "positive")
                          for edge in ("front-edge", "front-near", "rear-near", "rear-edge")),
                        "zero-heading", "front", "rear", "coincident-zero-heading", "moving", "crest")
FIELD_ANGLE_SPANS = {(FOCUS_GAMEPLAY_ROOT, predicate): (predicate,)
                     for seat in (0, 1) for variant in FIELD_ANGLE_VARIANTS
                     for predicate in (f"FieldAngles/{variant}/seat-{seat}",)}
REACH_OWNER = "DuelChecks.ReachChecks"
REACH_ROOT = f"case:public/REACH/{REACH_OWNER}"
WORKS_RECOVERY = "REACH.DuelChecks.WorksRecoveryEdges"
REACH_COMMAND_SERVICE = "REACH.DuelChecks.CommandService"
REACH_DETACHED_OPENING = "CommandOpening/seat-0/Custodians/detached-control"


def reach_opening_arms(seat, faction):
    commands = ("style0-220-local", "style1-220-local", "style2-220-local", "style1-500-local",
                "style2-500-paid-work", "style2-500-disabled")
    commands += (("style0-500-local", "style2-500-unavailable-prime", "style2-500-no-advantage")
                 if faction == "FarShore" else ("style2-500-unaffordable-paid-work",))
    return tuple(f"CommandOpening/seat-{seat}/{faction}/{command}" for command in commands)


REACH_COUPLED = {
    **{f"REACH.DuelChecks.CommandOpening{ordinal}{suffix}": reach_opening_arms(seat, faction)
       for seat, ordinal in enumerate(("First", "Second"))
       for faction, suffix in (("FarShore", "Shore"), ("Custodians", "Custodians"))},
    REACH_COMMAND_SERVICE: tuple(f"CommandService/seat-{seat}/{name}" for seat in (0, 1)
                                 for name in ("FarShore", "Custodians", "commissioned-courier-8-and-2")),
}
WORKS_RECOVERY_SPANS = {(REACH_ROOT, predicate): (predicate,)
                        for axis in ("normal", "reversed") for seat in (0, 1) for phase in ("before", "after")
                        for predicate in (f"WorksRecoveryEdges/{axis}/seat-{seat}/{phase}",)}
DOCTRINE = re.compile(r"RIDGE_SCENARIOS\.DuelChecks\.CheckAllDoctrines\.Seat([01])\.Doctrine([12])")
DOCTRINE_PAYMENT = "purchase-refund-and-funded-study"
DOCTRINE_COMPLETION = "completion-and-next-paid-work"
DOCTRINE_CREDIT = "guard-credit"
DOCTRINE_LAB_LOSS = "completed-upgrade-survives-loss"


def doctrine_spans(seat, branch):
    phases_by_mode = {}
    if branch == 1:
        phases_by_mode["casualty"] = (DOCTRINE_PAYMENT, DOCTRINE_COMPLETION)
    phases_by_mode["intact"] = (DOCTRINE_PAYMENT, DOCTRINE_COMPLETION, DOCTRINE_CREDIT, DOCTRINE_LAB_LOSS)
    return {(FOCUS_GAMEPLAY_ROOT, f"CheckAllDoctrines/doctrine-{branch}-{mode}/seat-{seat}"):
            tuple(f"{mode}-{phase}" for phase in phases)
            for mode, phases in phases_by_mode.items()}


DOCTRINE_SPANS = {f"RIDGE_SCENARIOS.DuelChecks.CheckAllDoctrines.Seat{seat}.Doctrine{branch}":
                  doctrine_spans(seat, branch) for seat in (0, 1) for branch in (1, 2)}
# LiveOpening restores the post-cancellation cut at tick 2 and checks the
# next controller decision at 1 + the edited 15-tick planning interval.
LIVE_OPENING_CUT_TICK = 2
LIVE_OPENING_DECISION_TICK = 1 + 15
LIVE_OPENING_MODES = ("unchanged", "hidden", "scouted", "fog off")


def live_opening_spans(seat, faction):
    return {(REACH_ROOT, f"LiveOpening/seat-{seat}/{faction}/{mode.replace(' ', '-')}"):
            tuple(f"investment-{phase}-{seat}-{faction}-{mode}" for phase in ("exposure", "decision"))
            for mode in LIVE_OPENING_MODES}


LIVE_OPENING_SPANS = {f"REACH.{REACH_OWNER}.LiveOpening.{seat}.{faction}": live_opening_spans(seat, faction)
                      for seat in (0, 1) for faction in ("FarShore", "Custodians")}

SITING_ROOT = "case:public/SITING/DuelChecks.SiteTrial"
SITING_PREFIX = "SITING.DuelChecks.SiteTrial."
SITING_BANK = SITING_PREFIX + "FreeBankChecks"
SITING_BANK_OUTCOMES = tuple(predicate for seat in (0, 1) for predicate in (
    f"FreeBankChecks/FieldAndExtras/seat-{seat}/single",
    f"FreeBankChecks/FieldAndExtras/seat-{seat}/multiple",
    f"FreeBankChecks/CompetingLandings/{seat}",
    f"FreeBankChecks/FacilityLanding/{seat}",
))
SITING_COUPLED = tuple(predicate for predicate in SITING_BANK_OUTCOMES if "/FieldAndExtras/" not in predicate)
SELECTED_CROSSING = SITING_PREFIX + "CompactCrossing"
CROSSING_RESULTS = ("original-first-fit-refused", "tower-escrow", "opening-journey/seat-0", "opening-journey/seat-1")
SITING_OUTCOMES = {
    SITING_PREFIX + "PaidDeploymentLots": tuple(
        f"FreeSites/PaidDeploymentLots/{width}/{seed}"
        for width, seeds in (("wide", (0, 68231, 905595137)), ("compact", (0, 615, 119)))
        for seed in seeds),
    SITING_PREFIX + "AutonomousSites": tuple(f"FreeSites/AutonomousSites/{width}" for width in ("compact", "wide")),
    SITING_PREFIX + "FreeSupply": ("FreeSupply/0", "FreeSupply/1"),
    SITING_BANK: SITING_BANK_OUTCOMES,
    SITING_PREFIX + "FreeCampus": ("FreeCampus/0", "FreeCampus/1"),
}
SITING_SPANS = {
    selector: {(SITING_ROOT, predicate):
               (tuple(f"{predicate}/{phase}" for phase in ("drive-and-recover", "held-and-released", "plant-escrow"))
                if predicate.startswith("FreeCampus/") else (predicate,))
               for predicate in predicates if predicate not in SITING_COUPLED}
    for selector, predicates in SITING_OUTCOMES.items()
}


CIVIC_SERVICES = "RIDGE_ROLES.DuelChecks.CustodianServices"
FAR_SHORE_SERVICES = "RIDGE_ROLES.DuelChecks.FarShoreServices"
CIVIC_SERVICE_PREDICATES = tuple(
    predicate for seat in (0, 1) for predicate in (
        f"CivicBuilders/seat-{seat}/household", f"CivicBuilders/seat-{seat}/independent",
        f"CivicPriority/seat-{seat}", f"CivicPower/seat-{seat}/1", f"CivicPower/seat-{seat}/2",
        f"CivicSharing/seat-{seat}", f"CivicReserve/seat-{seat}/Clinic", f"CivicReserve/seat-{seat}/Ward",
        f"CivicWard/seat-{seat}", f"CivicCradle/seat-{seat}", f"CivicBailiff/seat-{seat}",
        f"CivicHallExit/seat-{seat}"))
FAR_SHORE_INCOMING = (("Worker", ("exposed", "deployed", "moving")),
                      ("Patrol", ("planted", "exposed", "stacked")),
                      ("Heavy", ("planted", "exposed", "stacked")))
FAR_SHORE_SWEEP_AIM = ("SweepAim/fog-off", "SweepAim/fog-on")
FAR_SHORE_SERVICE_PREDICATES = FAR_SHORE_SWEEP_AIM + tuple(
    predicate for seat in (0, 1) for predicate in (
        f"FixedMapReserve/seat-{seat}", f"ColdWorks/seat-{seat}", f"HeatAndDuty/seat-{seat}",
        f"ComputeLimited/seat-{seat}", f"WorkshopAid/seat-{seat}",
        *(f"Incoming/seat-{seat}/{kind}/{posture}" for kind, postures in FAR_SHORE_INCOMING for posture in postures),
        f"SweepPass/seat-{seat}"))
FAR_SHORE_SERVICE_COUPLED = tuple(name for name in FAR_SHORE_SERVICE_PREDICATES
                                  if name.startswith(("SweepAim/", "FixedMapReserve/", "Incoming/")))
SERVICE_PREDICATES = {CIVIC_SERVICES: CIVIC_SERVICE_PREDICATES, FAR_SHORE_SERVICES: FAR_SHORE_SERVICE_PREDICATES}
SERVICE_SPANS = {
    selector: {("case:public/" + selector.replace(".", "/", 1), predicate):
               (tuple(f"{predicate}/{phase}" for phase in ("production", "alternate-doctrine", "refit"))
                if predicate.startswith("HeatAndDuty/") else (predicate,))
               for predicate in predicates if predicate not in FAR_SHORE_SERVICE_COUPLED}
    for selector, predicates in SERVICE_PREDICATES.items()
}


PLAY_ORDERS_CASE = "RIDGE_SCENARIOS.DuelChecks.PlayOrders"
PLAY_ORDERS_ROOT = "case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus"
PLAY_ORDERS_PROBES = {
    PLAY_ORDERS_CASE: tuple(f"PlayOrders/{name}" for name in
                            ("PlayStaffing", "PlayHaul", "PlayMarchPolicies")),
}
PLAY_ORDERS_SPANS = {
    PLAY_ORDERS_CASE: {(PLAY_ORDERS_ROOT, name): (name,) for name in PLAY_ORDERS_PROBES[PLAY_ORDERS_CASE]},
}


FOCUS_SUPPLY_PREFIX = "RIDGE_SCENARIOS.DuelChecks."
FOCUS_SUPPLY_PHASES = {
    "ContestedSupply": {f"first-{first}-delay-{delay}": () for delay in (0, 1) for first in (1, 2)},
    "JobClaims": {f"seat-{seat}": ("purchase", "paired", "release-and-loss") for seat in (0, 1)},
    "DelegatedSupply": {f"seat-{seat}": () for seat in (0, 1)},
    "WorkLanes": {f"seat-{seat}": ("recruit-and-reserve", "visibility-and-stop") for seat in (0, 1)},
    "ContestedDelivery": {arm: () for arm in ("hostile", "allied-grant")},
}
FOCUS_SUPPLY_SPANS = {
    FOCUS_SUPPLY_PREFIX + method: {
        (FOCUS_GAMEPLAY_ROOT, f"{method}/{branch}"):
            tuple(f"{method}/{branch}/{phase}" for phase in phases) or (f"{method}/{branch}",)
        for branch, phases in branches.items()
    } for method, branches in FOCUS_SUPPLY_PHASES.items()
}
FOCUS_SUPPLY_COUPLED = {
    FOCUS_SUPPLY_PREFIX + method: tuple(f"{method}/{branch}" for branch in branches)
    for method, branches in {
        "SupplyProof": ("direct-and-ordinary", "depletion-and-return"),
        "HiddenOre": ("seat-0", "seat-1"),
        "ResourceKnowledgeChecks": ("hidden-rival-twins", "hidden-depletion-twins"),
        "MagazineChecks": ("seat-0", "seat-1"),
        "ResourceOrderParity": ("worker-industrial-parity/seat-2", "worker-industrial-parity/seat-0"),
    }.items()
}
FOCUS_SUPPLY_SHORT = frozenset(name for selector, predicates in FOCUS_SUPPLY_COUPLED.items()
                               if selector.endswith((".MagazineChecks", ".ResourceOrderParity"))
                               for name in predicates)


OBSERVED_SPANS = {
    FIELD_ANGLES: FIELD_ANGLE_SPANS,
    WORKS_RECOVERY: WORKS_RECOVERY_SPANS,
    **DOCTRINE_SPANS,
    **LIVE_OPENING_SPANS,
    **SITING_SPANS,
    **SERVICE_SPANS,
    **PLAY_ORDERS_SPANS,
    **FOCUS_SUPPLY_SPANS,
}


def observed_span_case(selector):
    return selector in OBSERVED_SPANS


TACTICAL_ROOT = "case:public/RIDGE_ROLES/DuelChecks.TacticalIntegration"
TACTICAL_GROUP = "RIDGE_ROLES.DuelChecks.TacticalTargets"
ACTIVE_ROSTER_FRESH = "ACTIVE_ROSTER.FreshWatch.2"
ACTIVE_ROSTER_FRESH_CASES = frozenset((ACTIVE_ROSTER_FRESH, "ACTIVE_ROSTER.FreshWatch.8"))


TACTICAL_DETAIL_PREFIX = "RIDGE_ROLES.DuelChecks."
TACTICAL_DETAIL_OUTCOMES = {
    TACTICAL_DETAIL_PREFIX + "TacticalSignals": tuple(
        f"TacticalSignals/seat-{seat}/{arm}" for seat in (0, 1)
        for arm in ("disrupt-off", "disrupt-on", "heard-off", "heard-on")),
    TACTICAL_DETAIL_PREFIX + "TacticalFiringAngles": tuple(
        f"TacticalFiringAngles/seat-{seat}/{preset}/{terrain}/{side}" for seat in (0, 1)
        for preset in ("ordinary", "stacked") for terrain in ("edge", "open")
        for side in ("front", "side", "rear")),
    **{TACTICAL_DETAIL_PREFIX + owner: tuple(f"{owner}/seat-{seat}" for seat in (0, 1))
       for owner in ("TacticalScoutReports", "TacticalCrests", "TacticalBearings")},
    TACTICAL_DETAIL_PREFIX + "TacticalVolley": ("TacticalVolley/lethal", "TacticalVolley/survives"),
}
TACTICAL_DETAIL_COUPLED = {selector: names for selector, names in TACTICAL_DETAIL_OUTCOMES.items()
                           if selector.endswith(".TacticalSignals")}
TACTICAL_VOLLEY_RATES = (10, 37, 80)
TACTICAL_DETAIL_SPANS = {
    selector: {(TACTICAL_ROOT, name):
               tuple(f"{name}/speed-{speed}" for speed in TACTICAL_VOLLEY_RATES)
               if selector.endswith(".TacticalVolley") else (name,)
               for name in names}
    for selector, names in TACTICAL_DETAIL_OUTCOMES.items() if selector not in TACTICAL_DETAIL_COUPLED
}


def tactical_targets():
    """Original tactical calls in execution order, with their measured spans."""
    for seat in range(2):
        yield f"Broadside/seat-{seat}", f".Broadside.{seat}", None
        for hull in ("Procession", "Mover", "Cradle", "Hall", "Clinic", "Substation", "Crane", "Radiator", "Workshop"):
            yield f"NearFace/seat-{seat}/{hull}", "", f"near-{seat}-{hull}"
        for hull in ("Procession", "Hall"):
            for margin in (0, 1):
                part = f"seat-{seat}/{hull}/margin-{margin}"
                yield f"StationaryGun/{part}", "", f"tower-{seat}-{hull}-{margin}"
                for actor in ("player", "AI"):
                    predicate = f"SweepFace/{part}/{actor}"
                    if actor == "AI" and not margin:
                        yield predicate, f".Sweep.{seat}.{hull}", None
                    else:
                        edge = "-1" if margin else ""
                        yield predicate, "", f"tactical-target-sweep-{seat}-{hull.lower()}{edge}-{actor.lower()}"
        yield f"TurnCarrier/seat-{seat}", "", f"turn-{seat}"
        yield f"CancelSweep/seat-{seat}", "", f"cancel-{seat}"


TACTICAL_TARGETS = {"TacticalTargets/" + predicate: (TACTICAL_GROUP + suffix, span)
                    for predicate, suffix, span in tactical_targets()}
TACTICAL_SPANS = {(TACTICAL_ROOT, predicate): (span,)
                  for predicate, (_, span) in TACTICAL_TARGETS.items() if span}
TACTICAL_SELECTORS = frozenset(ticket for ticket, _ in TACTICAL_TARGETS.values())

RETAKE_OWNERS = frozenset("RetakeChecks." + name for name in (
    "RETAKE_PRESSURE", "CONTEST_FIRST", "CONTEST_SECOND", "RETAKE_RACE", "RETAKE_CAP",
    "RETAKE_SIEGE", "RETAKE_HEAVY", "RETAKE_CASH", "RECOVERY_FIRST", "RECOVERY_SECOND",
    "REFIT_FIRST_INTERRUPTED", "REFIT_FIRST_COMMITTED", "REFIT_SECOND_INTERRUPTED", "REFIT_SECOND_COMMITTED",
))


def observed_target_case(selector):
    return (selector in TACTICAL_SELECTORS or selector in ACTIVE_ROSTER_FRESH_CASES or
            selector.startswith("RETAKE.") and selector.removeprefix("RETAKE.") in RETAKE_OWNERS)


LAND_ADMISSION = "SCENARIOS.DuelChecks.ActorStateChecks.LandAdmission"
DENIAL_OBSERVATIONS = {f"SCENARIOS.DuelChecks.FactionDenial.{mode}.{seat}": (seat, plan)
                       for mode, plan in (("Normal", 60), ("Fast", 15)) for seat in (0, 1)}


def verify_denial(selector, observations):
    # RiverSettings fixes a three-volley window (12-tick Heavy period)
    # followed by 30 ticks of evacuation warning. Check that independently
    # at the ordinary rate, then compare actual archives at both faster rates.
    seat, plan = DENIAL_OBSERVATIONS[selector]
    rates = (10, 37, 80)
    modes = ("hostile", "friendly")
    names = tuple(f"denial/{mode}-{rate}" for mode in modes for rate in rates)
    rows = probe_observations(observations, selector, *names)
    launches, baselines = set(), set()
    for index, row in enumerate(rows):
        friend = index >= len(rates)
        rate = rates[index % len(rates)]
        verify_probe_facts(row, selector, Seat=seat, Plan=plan, Friend=friend, Rate=rate, Archive=str,
                           Transition=dict if rate == 10 else None)
        require(re.fullmatch("[A-F0-9]{64}", row["Archive"]) is not None, f"Invalid archive in {selector}")
        if rate == 10:
            state = row["Transition"]
            verify_probe_facts(state, selector, Start=positive_int, Plans=positive_int, Shots=0 if friend else 3,
                               Warning=0 if friend else positive_int, Open=friend, End=positive_int)
            launches.add(state["Start"])
            require((state["Start"] - 1) % plan == 0 and state["Plans"] == (55 + plan - 1) // plan
                    and state["End"] == state["Start"] + 55
                    and (friend or state["Warning"] == state["End"] - 30),
                    f"Incorrect shot or evacuation interval for {selector}")
            baseline = row["Archive"]
            baselines.add(baseline)
        else:
            require(row["Archive"] == baseline, f"Changed Watch archive for {selector}")
    require(len(launches) == 1 and len(baselines) == 2, f"Changed traffic controls for {selector}")
    return {"archives": len(rows)}


FRONTIER_PAIR = "FRONTIER.NetworkChecks.Frontier"


NATIVE_TRAIL = "TRAIL_HOST.NetworkChecks.LiveCrossings"
NATIVE_SITING = "SITING_HOST.NetworkChecks.FreeHost"


def frontier_pair_names(funded):
    mode = "funded" if funded else "unfunded"
    return (f"frontier/pair-{mode}-fog", f"frontier/pair-{mode}-clear")


def frontier_pair_arguments(fog, *, funded):
    fields = dict(Wire=str, Board=str, Survey=positive_int, Fog=fog,
                  SiteTotal=positive_int, FoundingSites=positive_int, DrySites=positive_int, Seats=list)
    if funded:
        fields.update(StartAlloy=500, OuterLimit=2, Permits=list)
    return fields


def verify_funded_permits(selector, state, fog):
    permits = state["Permits"]
    require(len(permits) == (2 if fog else 0), "Missing or unexpected funded Frontier permits")

    def pair_of_ids(check):
        return lambda items: (type(items) is list and len(items) == 2
                              and all(check(value) for value in items) and items[0] != items[1])

    def zero_pair(items):
        return type(items) is list and len(items) == 2 and all(type(value) is int and value == 0 for value in items)

    def closed_pair(items):
        return type(items) is list and len(items) == 2 and all(value is False for value in items)

    used_workers = {row["Worker"] for row in state["Seats"]}
    for seat, row in enumerate(permits):
        require(type(row) is dict, "Malformed funded Frontier permit")
        verify_probe_facts(row, selector, Seat=seat, Spans=pair_of_ids(nonnegative_int),
                           Builders=pair_of_ids(positive_int), Price=positive_int,
                           Escrow=positive_int, PeerBuilders=zero_pair, PeerRemaining=zero_pair,
                           PeerTotals=zero_pair, Refund=positive_int, FinalBuilders=zero_pair,
                           FinalPaid=zero_pair, Open=closed_pair)
        require(row["Escrow"] == row["Refund"] == 2 * row["Price"],
                "Funded Frontier deposits or refunds changed")
        require(used_workers.isdisjoint(row["Builders"]), "Reused funded Frontier builder")
        used_workers.update(row["Builders"])


def verify_frontier_pair(selector, observations, *, funded=False):
    fogged, clear = probe_observations(observations, selector, *frontier_pair_names(funded))
    identity = ("Wire", "Board", "Survey", "SiteTotal", "FoundingSites", "DrySites")
    for fog, state in ((True, fogged), (False, clear)):
        verify_probe_facts(state, selector, **frontier_pair_arguments(fog, funded=funded))
        total, homes, dry = (state[k] for k in identity[3:])
        require(re.fullmatch(r"[A-Z0-9]{4}", state["Wire"]) and re.fullmatch(r"[0-9A-F]{8}", state["Board"])
                and state["Survey"] < 1 << 64 and homes < dry < total and len(state["Seats"]) == 2,
                "Invalid Frontier survey or seat count")
        for seat, row in enumerate(state["Seats"]):
            require(isinstance(row, dict), f"Malformed Frontier seat {seat}")
            verify_probe_facts(row, selector, Seat=seat, Worker=positive_int, ControlNode=nonnegative_int,
                               ControlObserved=not fog, ControlRemaining=int, ControlSurveyTick=int,
                               Refused="Refused", UnassignedNode=int, HomeNode=nonnegative_int,
                               AssignedNode=nonnegative_int, Accepted="Accepted", Work="Gather", PickupBerth=True)
            require(row["UnassignedNode"] < 0 and row["HomeNode"] < homes,
                    f"Rejected Frontier order assigned a worker or invalid home on seat {seat}")
            if fog:
                require(homes <= row["ControlNode"] < dry and row["ControlRemaining"] < 0
                        and row["ControlSurveyTick"] < 0 and row["AssignedNode"] == row["HomeNode"],
                        f"Frontier hidden prospect or home assignment changed on seat {seat}")
            else:
                require(row["ControlNode"] == total - 1 and row["ControlRemaining"] > 0
                        and row["ControlSurveyTick"] >= 0 and homes <= row["AssignedNode"] < dry,
                        f"Frontier wet refusal or surveyed assignment changed on seat {seat}")
        require(state["Seats"][0]["Worker"] != state["Seats"][1]["Worker"], "Repeated Frontier worker")
        if funded:
            verify_funded_permits(selector, state, fog)
    require(all(fogged[k] == clear[k] for k in identity), "Changed Frontier survey across fog and clear")
    return {"hostPairs": 2, "gatherClaims": 4}





ACCESS_CHECKS = {f"REACH.DuelChecks.SurveyAccess.{seed}": seed for seed in range(671, 687)}
CLEARANCE_CHECKS = {f"REACH.DuelChecks.ReachClearance.{name}.{seed}": (seed, name == "Compact")
                    for name in ("Compact", "Wide") for seed in range(615, 620)}


def verify_reach_sample(selector, observations):
    error = f"Missing or inconsistent occupied survey evidence for {selector}"
    if selector in ACCESS_CHECKS:
        facts, = probe_observations(observations, selector, "survey-access")
        verify_probe_facts(facts, selector, Seed=ACCESS_CHECKS[selector], Board=str, Survey=int, Expansion=bool,
                           Reached=nonnegative_int, Unavailable=nonnegative_int, Incomplete=nonnegative_int,
                           PublicCount=nonnegative_int)
        require(facts["Reached"] + facts["Unavailable"] + facts["Incomplete"] == facts["PublicCount"] * 2,
                error)
    else:
        seed, compact = CLEARANCE_CHECKS[selector]
        facts, = probe_observations(observations, selector, "reach-map")
        verify_probe_facts(facts, selector, Seed=seed, Compact=compact, Board=str, Survey=int,
                           DrawCount=positive_int, Capacity=positive_int, Packets=positive_int,
                           Comparisons=nonnegative_int, Works=list)
        count = facts["Capacity"]
        works = facts["Works"]
        require(count * (count - 1) == facts["DrawCount"] and facts["Packets"] == 2 * facts["DrawCount"]
                and facts["Comparisons"] <= facts["Packets"]
                and all(type(point) is list and len(point) == 2 and all(type(x) is int for x in point)
                        for point in works) and len(set(map(tuple, works))) == len(works), error)
    survey_identity(facts, selector)
    return facts


def verify_reach_corpus(samples):
    # The original assertions are existential across the entire corpus.
    # An individual map may lack a crossing, a campus or a private alternative.
    require(samples.keys() == ACCESS_CHECKS.keys() | CLEARANCE_CHECKS.keys(),
            "Missing or additional Reach survey result")
    require(any(samples[k]["Expansion"] for k in ACCESS_CHECKS), "No occupied-root expansion control")
    require(any(samples[k]["Reached"] for k in ACCESS_CHECKS), "No swept public crossing route")
    works = {tuple(p) for k in CLEARANCE_CHECKS for p in samples[k]["Works"]}
    require(len(works) > 2 and any(samples[k]["Comparisons"] for k in CLEARANCE_CHECKS),
            "Missing distinct generated campuses or private alternatives")


BRIDGE_NAVIGATION = {
    "RIDGE_ROLES.DuelChecks.BridgeNavigationPaid0": ("bridge-navigation-paid", 0),
    "RIDGE_ROLES.DuelChecks.BridgeNavigationPaid1": ("bridge-navigation-paid", 1),
    "RIDGE_ROLES.DuelChecks.BridgeNavigationIncomplete": ("bridge-navigation-incomplete", 0),
    "RIDGE_ROLES.DuelChecks.BridgeNavigationDetachedDetour": ("bridge-navigation-detached-detour", 1),
}
RIDGE_NETWORK = "RIDGE_FOCUS.NetworkChecks.Run.Ridge"
LAYOUT_CASES = ("LAYOUT.LayoutChecks", "LAYOUT.FilmChecks")
DRILL_LINK_CASES = {f"DRILL.CheckLink.{passage}": passage for passage in ("Unknown", "Safe", "Closed")}
DRILL_CASES = ("DRILL.Managed", "DRILL.CheckPipeBoundary", *DRILL_LINK_CASES)
DRILL_CHILD_PREFIX = "drill-case/"


def drill_child_name(title):
    """Observation name for a DrillCase.Check: DrillCase.Key of its title.
    The actual title remains in each recording's Case."""
    return DRILL_CHILD_PREFIX + re.sub(r"[^A-Za-z0-9_./-]", "-", title)


def drill_managed_children():
    """Inventory predicate, DrillCase.Check title, verified histories and the
    stored settings that distinguish the variant, in Managed execution order."""
    yield "HiddenUntilContact", "HiddenUntilContact", 2, dict(North="Unknown")
    for north, detour in (("Safe", "known"), ("Unknown", "uncharted")):
        yield f"SplitBanks/{north}", f"Split banks with {detour} detour", 1, dict(North=north)
    for name in ("ScoutRestoresRoute", "StandingOrderAndRedirection", "InterruptedDetour", "StopClearsQueue",
                 "GarrisonAndEvacuation", "LossStands", "PausedOrders"):
        yield name, name, 1, {}
    for speed in (1000, 4600, 12000):
        for spacing in (1600, 2600):
            yield (f"AutomaticCollapse/speed-{speed}/spacing-{spacing}", f"AutomaticCollapse {speed}/{spacing}",
                   1, dict(Speed=speed, Spacing=spacing))
    for name in ("Mixed", "Solo", "Warning", "Reversal", "Turnaround", "Lanes", "Incident", "Formation", "Rescue"):
        yield name, name, 1, {}


DRILL_MANAGED_CHILDREN = {predicate: (title, histories, settings)
                          for predicate, title, histories, settings in drill_managed_children()}


FOCUS_ENGINEERING_PREFIX = "RIDGE_SCENARIOS.DuelChecks."
FOCUS_COLLAPSE = "EngineeringChecks/live-collapse-and-repair"
FOCUS_COLLAPSE_ARMS = ("warning", "private-cut", "intact-fork", "independent-repairs", "field-relay")
FOCUS_OPPONENT_PLANS = {9: (3, 1, 8), 12: (4, 2, 6)}
FOCUS_PASSAGE = FOCUS_ENGINEERING_PREFIX + "PassageChecks"
FOCUS_OPPONENT = FOCUS_ENGINEERING_PREFIX + "OpponentDecisions"
# Frozen original survey inputs and independent physical inventory. An
# ineligible field slot is outside the original loop's tested denominator.
PASSAGE_SURVEYS = (
    (3, False, "067E32AD4FCDE774", 24, 19, 23, 20),
    (3, True, "E9BCB9FF56CCB134", 16, 10, 16, 30),
    (11, False, "C1AD51FE0408E113", 19, 12, 19, 36),
    (11, True, "2655356ABF284FC9", 18, 17, 18, 30),
)
PASSAGE_GEOMETRY = {
    f"{FOCUS_PASSAGE}.Geometry.{seed}.{'Compact' if compact else 'Wide'}.{first}":
    (seed, compact, stamp, first, min(total, first + 8))
    for seed, compact, stamp, total, _, _, _ in PASSAGE_SURVEYS
    for first in range(0, total, 8)
}
PASSAGE_COVERAGE = FOCUS_PASSAGE + ".Coverage"
PASSAGE_GAMEPLAY = {
    FOCUS_PASSAGE + ".Threat": tuple(f"PassageChecks/threat-alternate/seat-{seat}" for seat in (0, 1)),
    FOCUS_PASSAGE + ".Hidden": tuple(f"PassageChecks/hidden-closure/seat-{seat}" for seat in (0, 1)),
    **{f"{FOCUS_PASSAGE}.Recovery.{seat}":
       tuple(f"PassageChecks/paid-return-{mode}/seat-{seat}" for mode in ("false", "true"))
       for seat in (0, 1)},
}
PASSAGE_TICKETS = set(PASSAGE_GEOMETRY) | {PASSAGE_COVERAGE} | set(PASSAGE_GAMEPLAY)

FOCUS_ENGINEERING_OUTCOMES = {
    **PASSAGE_GAMEPLAY,
    FOCUS_OPPONENT: tuple(f"OpponentDecisions/{name}/seat-{seat}" for seat in (0, 1)
                          for name in (*(f"force-{force}-style-{style}" for force in FOCUS_OPPONENT_PLANS
                                         for style in range(3)), "hidden-start-twin", "same-vs-distinct-observers",
                                       "expiry", "memory-reset")),
    FOCUS_ENGINEERING_PREFIX + "AIEngineeringChecks": tuple(f"AIEngineeringChecks/seat-{seat}" for seat in (0, 1)),
    FOCUS_ENGINEERING_PREFIX + "EngineeringChecks": (
        "EngineeringChecks/CommissionReach-true", "EngineeringChecks/CommissionReach-false",
        "EngineeringChecks/SurveyedDeckWork", FOCUS_COLLAPSE),
    FOCUS_ENGINEERING_PREFIX + "MixedPassage": tuple(f"MixedPassage/fog-{mode}/seat-{seat}"
                                                    for seat in (0, 1) for mode in ("off", "on")),
}
FOCUS_ENGINEERING_COUPLED = {
    FOCUS_OPPONENT: FOCUS_ENGINEERING_OUTCOMES[FOCUS_OPPONENT],
    **{selector: tuple(name for name in names if "/paid-return-true/" not in name)
       for selector, names in PASSAGE_GAMEPLAY.items()},
}
FOCUS_ENGINEERING_SPANS = {
    selector: {(FOCUS_GAMEPLAY_ROOT, name): tuple(f"{name}/{arm}" for arm in FOCUS_COLLAPSE_ARMS)
               if name == FOCUS_COLLAPSE else (name,)
               for name in names if name not in FOCUS_ENGINEERING_COUPLED.get(selector, ())}
    for selector, names in FOCUS_ENGINEERING_OUTCOMES.items() if selector != FOCUS_OPPONENT
}


GUARD_SCREEN_CASE = "RIDGE_SCENARIOS.DuelChecks.GuardScreen"
TRAINING_CASE = "RIDGE_SCENARIOS.DuelChecks.TrainingChecks"
RIDGE_FOCUS_COUPLED = {
    GUARD_SCREEN_CASE: tuple(f"GuardScreen/{probe}/seat-{seat}" for seat in (0, 1)
                             for probe in ("screen-hold", "screen-armed-only", "CounterVolley", "DepotRaid")),
    TRAINING_CASE: tuple(f"TrainingChecks/seat-{seat}" for seat in (0, 1)),
    **FOCUS_SUPPLY_COUPLED,
}


CARRYING_ROOT = "case:public/BOARD_LIBRARY/DuelChecks.CarryingChecks"
CARRYING_PREFIX = "BOARD_LIBRARY.carrying."
CARRYING_CASE = re.compile(
    r"(?:ward-(?:un)?supported|loaded-thimble|[WC]\.(?:survey|field-relief|throughput|leads|detours|"
    r"evacuation|exits|hull\.[A-Z][a-z]+))"
)


def carrying_case(selector):
    return selector.startswith(CARRYING_PREFIX) and CARRYING_CASE.fullmatch(selector.removeprefix(CARRYING_PREFIX))


# The original delegates assert wire, scenario or survey invariants directly.
# These tickets have no independently timed live transition.
SIGHT_ROSTER_DIRECT = {
    f"SIGHTING_GAP.sight.{probe}": "DuelChecks.SightingGapChecks"
    for probe in ("stationary", "relief-rays", "sensor-reuse", "foundation-loss", "survey-wall", "survey-relocation",
                  "survey-discovery", "survey-retry", "dense-all", "dense-mixed", "grade-68231W", "grade-68231C",
                  "grade-615W", "grade-615C", "remapped", "contact-transfer")
} | {
    f"ROSTER_WIRE.{probe}": "DuelChecks.RosterWire"
    for probe in ("capabilities", "outgoing-queue", "seat-claim-bounds", "saved-row-bounds", "paired-live-127",
                  "paired-live-128", "paired-held-rows", "explicit-live-rows", "explicit-mixed-rows", "solo-channel")
}


NORTH_REPORT_OWNER = "DuelChecks.NorthReportChecks"
NORTH_REPORT_CASES = ("north-orders", "interleaved-travel", "harvest-surveys", "private-no-grant", "private-shared-sight")
NORTH_REPORT_ORDERS = "NORTH_REPORT.north-orders"
MIXED_PUBLICATIONS = {
    "AUDIENCE_HANDOFFS": ("DuelChecks.AudienceHandoffs", ("private-audience-admission", "same-tick-revocation-and-origin")),
    "PUBLICATION": ("PublicationChecks.Run", ("private-opening-and-parallel-readers", "failed-reader-retry-and-held-transfer")),
}

MIXED_ENGINE_CONTROLS = {
    "ACTOR_COLUMNS": ("DuelChecks.ActorColumnsChecks", ("actor-identity-packets", "packed-roster-origin", "dirty-groups-managed", "dirty-groups-bound", "pose-writes-managed", "pose-writes-bound")),
    "CANDIDATE_KERNEL": ("CandidateKernelChecks.Run", ("live-kernel-parity", "ordered-kernel-column-release")),
    "HOST_CADENCE": ("DuelChecks.HostCadenceChecks", ("seat-cadence", "pressure-destruction", "pressure-mass-orders", "pressure-bridge-loss", "pressure-reinforcements", "pressure-AI", "pressure-combat-checkpoint")),
    "PUBLICATION_DELTA": ("DuelChecks.IncrementalPublication", ("publication-reuse", "publication-transfer", "private-order-and-retained-lens")),
}
MIXED_SCENARIO_CONTROLS = {
    "SCENARIOS.DuelChecks.DivergenceChecks": ("divergence-command", "divergence-travel-and-reduced-replay"),
    "SCENARIOS.DuelChecks.RosterChecks": ("dense-roster-orders", "roster-restore-loss-and-rematch"),
    "SCENARIOS.ScenarioHarnessChecks.Run": ("harness-admission", "prerequisite-retention-retries", "whole-group-retention-retry", "single-case-retention-retry"),
}


# These observations follow the original Estuary child probes in execution order.
# A passing nested ticket never establishes a missing or malformed predicate.
ESTUARY_COUPLED = {f"ESTUARY.DuelChecks.{owner}": predicates for owner, predicates in {
    "WoodlandChecks": ("woodland/occupied-wide-seat-0", "woodland/occupied-compact-seat-1",
                       "woodland/shallow-face-refusal"),
    "WorkerClearing": (
        *(f"worker/{probe}/seat-{seat}" for seat in (0, 1)
          for probe in ("fell-and-build", "fell-race", "second-stand")),
        "worker/lane/seat-0", "worker/lane/seat-1", "worker/arrival-terms", "worker/hidden-felling",
        *(f"worker/publication/{width}-bank-{bank}" for width in ("wide", "compact") for bank in (0, 1)),
    ),
    "DockOrders": ("dock/occupied-custodians", "dock/occupied-far-shore", "dock/wide-seat-0",
                   "dock/parallel-production/W-seat-1", "dock/wide-seat-1",
                   "dock/parallel-production/C-seat-0", "dock/compact-seat-0", "dock/compact-seat-1"),
    "PlacementSelection": tuple(f"placement/{width}-seat-{seat}" for width in ("W", "C") for seat in (0, 1)),
    "FleetChecks": ("fleet/seat-0", "fleet/seat-1"),
    "HullPriority": (*(f"hull-priority/seat-{seat}-{hull}" for seat in (0, 1) for hull in ("ferry", "cutter")),
                     "hull-priority/offshore-cutter", "hull-priority/withdraw-ferry"),
    "EstuaryHarvest": ("harvest/seat-0", "harvest/seat-1"),
    "PortDenial": ("port-denial/seat-0-early", "port-denial/seat-1-delayed"),
    "BeachConvoy": tuple(f"beach-convoy/{width}-seat-{seat}" for width in ("W", "C") for seat in (0, 1)),
    "EstuaryAI": tuple(f"ai/{probe}/seat-{seat}" for seat in (0, 1)
                       for probe in ("cutter-sweep", "cutter-withdrawal", "coastal-order-chain")),
}.items()}


BEACH_CONVOY = "ESTUARY.DuelChecks.BeachConvoy"
DOCK_ORDERS = "ESTUARY.DuelChecks.DockOrders"
# These submit at the setup cursor. Both remain required observations.
DOCK_AT_READY = frozenset(name for name in ESTUARY_COUPLED[DOCK_ORDERS]
                          if name.startswith("dock/parallel-production/"))


def interval_orders(selector, name):
    """Independent order counts for one advancing match, including refusals."""
    if selector == BEACH_CONVOY:
        return 16, 3
    if selector == FREIGHT_TICKET:
        return (8 if name.endswith("/return") else 5), 3
    if selector == DOCK_ORDERS and name not in DOCK_AT_READY:
        return (8, 1) if name.startswith("dock/occupied-") else (15, 8)
    if selector == REACH_COMMAND_SERVICE:
        # The planner may issue additional orders while responding to the gun.
        return positive_int, nonnegative_int
    if selector == GUARD_SCREEN_CASE:
        # Two escort/stance pairs and the attack. ArmedOnly also retargets.
        # The two volleys include the live changes to the rules.
        return {"screen-hold": 5, "screen-armed-only": 6,
                "CounterVolley": 9, "DepotRaid": 3}[name.split("/")[1]], 0
    raise ValueError(f"Missing live orders for {selector}/{name}")


def verify_branch_intervals(selector, result, intervals):
    # Use the independent transition ticks and order counts of each world.
    # A successful aggregate cannot transfer its clock to a sibling.
    spans = result.get("Spans", ())
    require(result.get("Complete") is True and result.get("SpanCount") == len(spans) == len(intervals)
            and result.get("LiveTicks") == sum(ticks for _, ticks in intervals),
            f"Missing world intervals for {selector}")
    for span, (name, ticks) in zip(spans, intervals, strict=True):
        accepted, refused = interval_orders(selector, name)
        require(ticks > 0, f"Missing transition for {name}")
        verify_probe_facts(span, name, Name=name, LiveTicks=ticks, LiveUs=positive_int,
                           HeldSteps=0, ActorRows=positive_int, AcceptedOrders=accepted, RejectedOrders=refused)


def verify_estuary_outcomes(selector, observations, result):
    names = ESTUARY_COUPLED[selector]
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing or changed executable result for {selector}")
    rows = probe_observations(observations, selector, *names)
    p = positive_int
    n = nonnegative_int
    for name, row in zip(names, rows):
        domain, probe, *_ = name.split("/")
        seat = int(name.split("seat-")[1][0]) if "seat-" in name else 0
        # Radius and dimensions come from the survey. Group membership fixes
        # which width and seat are due before any observations are supplied.
        compact = ("compact-" in name or "C-seat" in name or
                   (seat == 1 and (domain in {"fleet", "hull-priority", "harvest", "port-denial", "ai"} or
                                   (domain == "worker" and probe in {"fell-and-build", "fell-race", "second-stand", "lane"}))))
        def check(**facts):
            verify_probe_facts(row, f"{selector}/{name}", SurveyStamp=p, MapSpan=40000 if compact else 0, **facts)

        if domain == "woodland":
            if probe == "shallow-face-refusal":
                check(Seat=0, Feature=n, Worker=p, Dry=True, StartFits=False, Allowed=bool, OfferedFaceFits=bool)
                require(row["Allowed"] == row["OfferedFaceFits"], "Unusable offered woodland face")
            else:
                check(Seat=seat, GroveCount=p, Tick=p, OwnerCleared=p, RivalCleared=0)
                require(row["OwnerCleared"].bit_count() == 1, "Occupied woodland changed multiple stands")
        elif domain == "worker":
            if probe == "publication":
                bank = int(name[-1])
                check(Bank=bank, RequestedDraw=n, AssignedDraw=n, Feature=n, Worker=p, Observer=p,
                      StartTick=0, EndTick=p, Staged=False, Stops=list)
                expected = ("contact", "lost", "ordered", "cutting", "stale", "revealed")
                stops = row["Stops"]
                require(len(stops) == len(expected) and all(type(stop) is dict for stop in stops)
                        and row["Worker"] != row["Observer"], "Missing private clearing cursors")
                for stop, state in zip(stops, expected):
                    verify_probe_facts(stop, name, Name=state, Tick=n, Applied=p, Cut=state in {"stale", "revealed"})
                require(all((a["Tick"], a["Applied"]) < (b["Tick"], b["Applied"])
                            and a["Applied"] <= b["Applied"] for a, b in zip(stops, stops[1:]))
                        and stops[-1]["Tick"] == row["EndTick"], "Changed private clearing cursors")
            elif probe == "second-stand":
                check(Seat=seat, First=n, Second=n, Worker=p, Tick=p, ClearedMask=p)
                require(row["First"] != row["Second"] and row["ClearedMask"].bit_count() == 1
                        and row["ClearedMask"].bit_length() == row["Second"] + 1,
                        "Clearing changed the adjacent stand")
            elif probe == "fell-and-build":
                check(Seat=seat, Feature=n, Worker=p, Tick=p, Stock=n, Delivered=0, RivalCleared=True)
            elif probe == "fell-race":
                check(Seat=seat, Feature=n, LethalTick=p, LostBeforeCut=True, LoadedCargo=7, JointMask=p, VolleyMask=p)
                require(row["Feature"] < 64 and row["JointMask"] == row["VolleyMask"] == 1 << row["Feature"],
                        "Competing woodland jobs changed the cut")
            elif probe == "lane":
                check(Seat=seat, Feature=n, Worker=p, Width=p, Tick=p, RivalArrived=True, RivalKnowsLane=True)
            elif probe == "arrival-terms":
                check(Seat=0, Feature=n, Worker=p, Tick=p, FellTicks=3, Cleared=True)
            else:
                check(Seat=0, Feature=n, Worker=p, LiveCleared=True, ControlCleared=False, Released=True)
        elif domain == "dock":
            if probe.startswith("occupied-"):
                faction = "Custodians" if probe.endswith("-custodians") else "FarShore"
                check(Seat=0, Faction=faction, Tick=p, Dock=p, Ship=p, ClearedMouth=True)
                require(row["Dock"] != row["Ship"], "Dock and its launched vessel share an ID")
            elif probe == "parallel-production":
                check(Seat=seat, FirstDock=p, SecondDock=p, Tick=1, Paid=190, Orders=2)
                require(row["FirstDock"] != row["SecondDock"], "Parallel production used one berth")
            else:
                check(Seat=seat, Dock=p, Tick=p, Winner=1-seat, Stock=870, Ferries=1, DockHealth=p)
        elif domain == "placement":
            check(Seat=seat, Tick=p, Worker=p, RivalWorker=p, InitiallyHidden=True, Revealed=True)
            require(row["Worker"] != row["RivalWorker"], "Apron report substituted the builder for the rival")
        elif domain == "fleet":
            check(Seat=seat, Ferry=p, Held=2, LostCrew=2, Boat=p, BoardingEnd=p, RepairEnd=p, RepairSpend=p)
        elif domain == "hull-priority":
            ferry = name.endswith("ferry")
            check(Seat=seat, Tick=p, Kind="Ferry" if ferry else "Cutter", Offshore=probe == "offshore-cutter",
                  Withdraw=probe == "withdraw-ferry", Stock=1157 if ferry else 1117, Delivered=47, Cargo=0)
        elif domain == "harvest":
            check(Seat=seat, Tick=p, Worker=p, Boat=p, Shoal=n, Delivered=47, Reserve=0, Cargo=0)
            require(row["Worker"] != row["Boat"], "Gather test substituted a land worker for a vessel")
        elif domain == "port-denial":
            check(Seat=seat, Delayed=seat == 1, LostDock=p, Receiver=p, HitTick=p, PaidTick=p, Delivered=40, Credits=1)
            require(row["LostDock"] != row["Receiver"] and row["PaidTick"] > row["HitTick"],
                    "Replacement credited before the occupied port was lost")
        elif domain == "beach-convoy":
            check(Seat=seat, Ferry=p, Worker=p, Guard=p, LoadedTick=p, ReleaseTick=p,
                  LandedTick=p, PaidTick=p, Delivered=lambda value: p(value) and value >= 7, Evacuated=2)
            require(len({row["Ferry"], row["Worker"], row["Guard"]}) == 3
                    and row["LoadedTick"] < row["ReleaseTick"] < row["LandedTick"] < row["PaidTick"],
                    "Convoy lost its independent passengers or physical landing")
        elif probe == "cutter-sweep":
            check(Seat=seat, Cutter=p, Tick=p, TargetX=int, TargetY=int)
        elif probe == "cutter-withdrawal":
            check(Seat=seat, Cutter=p, Rival=p, Tick=p, GuardX=int, GuardY=int, Stays=True)
            require(row["Cutter"] != row["Rival"], "Cutter withdrawal substituted the rival vessel")
        else:
            check(Seat=seat, Builder=p, Node=n, Ferry=p, Patrol=p, Tick=p, Resident=True, LandOrders=p)
            require(len({row["Builder"], row["Ferry"], row["Patrol"]}) == 3,
                    "Coastal decision chain substituted an actor")
    if selector == DOCK_ORDERS and result.get("Complete") is True:
        # The occupied and contested matches step once for readiness.
        verify_branch_intervals(selector, result, [(name, row["Tick"] - 1)
                                                   for name, row in observations if name not in DOCK_AT_READY])
    if selector == BEACH_CONVOY and result.get("Complete") is True:
        # Each saved ready-at-zero world runs one more second at 30 Hz
        # after the first payment to detect any duplicate credit.
        verify_branch_intervals(selector, result, [(name, row["PaidTick"] + 30)
                                                   for name, row in observations])
    return dict(children=list(names))


FOCUS_TRANSPORT = "RIDGE_FOCUS.NetworkChecks.Run.Transport"
FOCUS_VOLLEY = "RIDGE_FOCUS.NetworkChecks.Run.Volley"
FOCUS_OPENING_ASSERTIONS = {
    FOCUS_TRANSPORT: "OpeningDeadline",
    "RIDGE_FOCUS.NetworkChecks.Run.RidgeAdmission": "OpeningAvailability",
}


PROJECTILE_ARCHIVE = "COMBAT_ARCHIVE.ProjectileArchive"


def observed_case(selector):
    if selector in (SELECTED_CROSSING, PROJECTILE_ARCHIVE):
        return True
    if (selector in FOCUS_OPENING_ASSERTIONS or selector in (FOCUS_VOLLEY, PASSAGE_COVERAGE)
            or selector in PASSAGE_GEOMETRY or selector in FOCUS_HOST_MEMBERS):
        return True
    if selector in CONTROL_MEMBERS and selector not in DIRECT_CONTROLS.values():
        return True
    return (selector == RIDGE_NETWORK or selector in LAYOUT_CASES or selector in DRILL_CASES or carrying_case(selector) or
            selector in TACTICAL_DETAIL_OUTCOMES or
            selector in MIXED_SCENARIO_CONTROLS or selector in FOCUS_ENGINEERING_OUTCOMES or selector in RIDGE_FOCUS_COUPLED or selector in ESTUARY_COUPLED or
            (selector.startswith("NORTH_REPORT.") and selector.removeprefix("NORTH_REPORT.") in NORTH_REPORT_CASES) or selector in SIGHT_ROSTER_DIRECT or
            selector in BRIDGE_NAVIGATION or
            selector in ACCESS_CHECKS or selector in CLEARANCE_CHECKS or selector in REACH_COUPLED or
            selector == LAND_ADMISSION or selector in DENIAL_OBSERVATIONS or
            site_trial_deployment(selector) is not None or
            observed_span_case(selector) or selector in STANDING_CASES or selector in ENDINGS_SPANS or
            observed_target_case(selector) or
            selector in DUE_OUTCOME_CASES or selector in ORDER_BATCH_OUTCOME_CASES or
            selector in TRAIL_GROUPS or selector in FLIGHT_CASES or selector in TRAIL_CASES or
            selector in TRAIL_PROBE_PREDICATES or
            selector in ROSTER_CASES or selector in SCOUT_CASES or selector == DETACHED_RAMP or
            selector.startswith(("COAST_OPENING.", "ROLE_SURVEY.", "OPPOSED_COAST.")))


def verify_observations(selector, observations, result):
    if selector == PROJECTILE_ARCHIVE:
        return verify_projectile_openings(selector, observations, result)
    if selector == SELECTED_CROSSING:
        return verify_compact_crossing(selector, observations, result)
    if selector == FOCUS_VOLLEY or selector in FOCUS_OPENING_ASSERTIONS:
        return verify_focus_network(selector, observations, result)
    if selector == PASSAGE_COVERAGE or selector in PASSAGE_GEOMETRY:
        return verify_passage_geometry(selector, observations, result)
    if selector in CONTROL_MEMBERS:
        return verify_control_members(selector, observations, result)
    if selector in FOCUS_HOST_MEMBERS:
        return verify_focus_host_members(selector, observations, result)
    if selector in TACTICAL_DETAIL_OUTCOMES:
        return verify_tactical_detail(selector, observations, result)
    if selector in ESTUARY_COUPLED:
        return verify_estuary_outcomes(selector, observations, result)
    if selector in FOCUS_ENGINEERING_OUTCOMES:
        return verify_focus_engineering(selector, observations, result)
    if carrying_case(selector):
        return verify_carrying(selector, observations, result)
    if selector in SIGHT_ROSTER_DIRECT:
        probe_observations(observations, selector)
        require(result.get("CaseId") == selector and result.get("Passed") is True and
                result.get("Complete") is False and result.get("Reason") == "no-gameplay-boundary" and
                all(type(result.get(key)) is int and result[key] == 0
                    for key in ("SpanCount", "LiveTicks", "LiveUs")) and not result.get("Spans"),
                f"Missing direct assertion result or unexpected live timing for {selector}")
        return
    if selector in MIXED_SCENARIO_CONTROLS:
        return verify_mixed_scenario_controls(selector, observations, result)
    if selector.startswith("NORTH_REPORT.") and selector.split(".", 1)[1] in NORTH_REPORT_CASES:
        reason = f"Missing or changed North Report assertion for {selector}"
        require(result.get("CaseId") == selector and result.get("Passed") is True, reason)
        if selector == NORTH_REPORT_ORDERS:
            facts, = probe_observations(observations, selector, "north-orders")
            verify_probe_facts(facts, selector, StartTick=nonnegative_int, EndTick=positive_int,
                               Before=positive_int, After=nonnegative_int, SameWeapons=True)
            require(facts["EndTick"] - facts["StartTick"] == 1, reason)
            if result.get("Complete"):
                spans = result.get("Spans", ())
                require(len(spans) == 1 and spans[0]["Name"] == "north-orders" and
                        spans[0]["LiveTicks"] == result["LiveTicks"] == 1 and
                        spans[0]["AcceptedOrders"] == result["AcceptedOrders"] == 5 and
                        spans[0]["RejectedOrders"] == result["RejectedOrders"] == 1, reason)
        else:
            probe_observations(observations, selector)
            require(result.get("Complete") is False and result.get("LiveTicks") == 0 and
                    result.get("SpanCount") == 0, reason)
        return
    if selector in RIDGE_FOCUS_COUPLED:
        return verify_ridge_focus_coupled(selector, observations, result)
    if selector in DRILL_CASES:
        require(result.get("CaseId") == selector and result.get("Passed") is True,
                f"Missing or changed executable result for {selector}")
        if selector == "DRILL.Managed":
            return verify_drill_managed(selector, observations)
        if selector == "DRILL.CheckPipeBoundary":
            return verify_drill_pipe(selector, observations)
        return verify_drill_link(selector, observations)
    if selector in BRIDGE_NAVIGATION:
        name, seat = BRIDGE_NAVIGATION[selector]
        row, = probe_observations(observations, selector, name)
        if name == "bridge-navigation-paid":
            verify_probe_facts(row, selector, Seat=seat, Span=6, Opening="Found", Collapsed="Unreachable",
                               Restored="Found", AuthorizedOpening="Found", AuthorizedCollapsed="Unreachable",
                               AuthorizedRestored="Found")
        elif name == "bridge-navigation-incomplete":
            verify_probe_facts(row, selector, Seat=seat, Span=5, Approach="Found", Egress="Incomplete")
        else:
            verify_probe_facts(row, selector, Seat=seat, Spans=list)
            require(len(row["Spans"]) == 3 and all(type(item) is dict for item in row["Spans"]),
                    "Missing or changed founding Patrol observation")
            for item, span in zip(row["Spans"], (1, 3, 4)):
                verify_probe_facts(item, selector, Span=span, Approach="Found", FoundingPatrol="Unreachable")
        return row
    if selector == LAYOUT_CASES[0]:
        row, = probe_observations(observations, selector, "render-pixel-mapping")
        expected = ((361, 579), (1762, 1048), (3892 / 2.15, 1080 - 92 / 2.15),
                    (99 / 2.15, 1080 - 1698 / 2.15), (960, 540), (960, -132 / 2.15),
                    (0, 540), (2240, 540))
        verify_probe_facts(row, selector, Points=list)
        points = row["Points"]
        require(len(points) == len(expected) and all(
            type(point) is list and len(point) == 2 and all(
                type(value) in (int, float) and target - .001 <= value <= target + .001
                for value, target in zip(point, wanted))
            for point, wanted in zip(points, expected)), "Invalid render pixel mapping observation")
        return row
    if selector == LAYOUT_CASES[1]:
        row, = probe_observations(observations, selector, "synthetic-caption-layout")
        verify_probe_facts(row, selector, Bypassed=list, InteractiveBypass=False, SampleCount=3,
                           Dialogue="First line\nNext line", AboveBallot=list, CaptionCount=40,
                           Speakers=["Speaker 20", "Speaker 21", "Speaker 32", "Speaker 33",
                                     "Speaker 40", None, None, "Speaker 01"])
        require(len(row["Bypassed"]) == 10 and all(value is True for value in row["Bypassed"])
                and len(row["AboveBallot"]) == 3 and row["AboveBallot"][0] is True
                and row["AboveBallot"][1] is True and row["AboveBallot"][2] is False,
                "Invalid synthetic caption layout observation")
        return row
    if selector == RIDGE_NETWORK:
        approach, exchange = probe_observations(observations, selector, "ridge-guard/approach", "ridge-guard/exchange")
        survey = 0x7A90A48EEDA54605
        verify_probe_facts(approach, selector, Draw=1, Tick=1, ProgressTick=positive_int,
                           Board="9735E28B", Survey=survey, West=dict, East=dict)
        verify_probe_facts(exchange, selector, Draw=11, Tick=positive_int, Board="9735E28B", Survey=survey,
                           Attacker=15, Defender=16, WestLinked=True, EastLinked=True, WestResult=0, EastResult=0,
                           Opening=positive_int, Pickup=positive_int, Cargo=positive_int, Depot=positive_int,
                           Guard=positive_int, Paid=nonnegative_int, Built=True, Trained=True)
        require(exchange["Opening"] == exchange["Pickup"] and
                exchange["Opening"] + exchange["Cargo"] == exchange["Paid"] + exchange["Depot"] + exchange["Guard"],
                "Changed Guard delivery or construction balance")
        west, east = approach["West"], approach["East"]

        def point(value):
            return type(value) is list and len(value) == 2 and all(
                type(coord) is int and -(1 << 31) <= coord < (1 << 31) for coord in value)

        def forward(start, after, next_point):
            return sum((a - s) * (n - s) for s, a, n in zip(start, after, next_point)) > 0

        verify_probe_facts(west, selector, Actor=15, Goal=lambda goal: point(goal) and goal == [-531158, -344000],
                           Accepted=False,
                           Stage="Refused", Reason="Position", Signal="Failed", LocalAccepted=True,
                           LocalStage="Accepted", LocalTarget=point, TargetBeforeRefusal=point,
                           TargetAfterRefusal=point, Retained=True, Start=point, After=point)
        verify_probe_facts(east, selector, Actor=16, Goal=lambda goal: point(goal) and goal == [29181, -300819],
                           Accepted=True,
                           Stage="Accepted", Reason="None", Signal="Planned", Target=point,
                           Start=point, Next=point, After=point)
        require(west["LocalTarget"] == west["TargetBeforeRefusal"] == west["TargetAfterRefusal"] and
                west["LocalTarget"] != west["Goal"] and west["LocalTarget"][0] > west["Start"][0] and
                west["LocalTarget"][1] == west["Start"][1] and east["Target"] == east["Goal"],
                "Guard order lost its authorized target")
        require(0 < approach["ProgressTick"] - approach["Tick"] <= 30 and
                forward(west["Start"], west["After"], west["LocalTarget"]) and
                forward(east["Start"], east["After"], east["Next"]),
                "Missing forward progress on the accepted Guard orders")
        require(survey_identity(approach, selector) == survey_identity(exchange, selector) and
                exchange["Tick"] > approach["Tick"], "Changed paired Guard evidence")
        return dict(exchange, children=["Ridge/no-siege"])
    if selector in ACCESS_CHECKS or selector in CLEARANCE_CHECKS:
        return verify_reach_sample(selector, observations)
    if selector in REACH_COUPLED:
        return verify_reach_command(selector, observations, result)
    if deployment := site_trial_deployment(selector):
        return verify_site_trial_draws(selector, deployment, observations)
    if selector in DENIAL_OBSERVATIONS:
        return verify_denial(selector, observations)
    if selector == LAND_ADMISSION:
        row, = probe_observations(observations, selector, "evacuation-and-paid-ticket")
        verify_probe_facts(row, selector, Cargo=3, Evacuated=1, TicketRestored=True,
                           Private=True, Debit=positive_int, Price=positive_int)
        require(row["Debit"] == row["Price"], "Changed paid worker ticket")
        return {"evacuated": row["Evacuated"]}
    if observed_target_case(selector):
        return verify_target_outcomes(selector, observations, result)
    if observed_span_case(selector):
        return verify_span_outcomes(selector, observations, result)
    if selector in STANDING_CASES:
        return verify_standing_outcomes(selector, observations, result)
    if selector in ENDINGS_SPANS:
        return verify_endings_outcomes(selector, observations, result)
    if selector in DUE_OUTCOME_CASES or selector in ORDER_BATCH_OUTCOME_CASES:
        return verify_due_or_order_outcome(selector, observations, result)
    if selector in ROSTER_CASES:
        return verify_roster_outcomes(selector, observations, result)
    if selector in SCOUT_CASES:
        return verify_scout_outcomes(observations, selector, result)
    if selector in TRAIL_PROBE_PREDICATES:
        return verify_trail_probe(observations, selector, result)
    if selector in TRAIL_GROUPS:
        start = 0
        for predicate, kind in TRAIL_CASES.values():
            end = start + (1 if kind == "north-convoy" else 3)
            verify_trail_group(observations[start:end], selector, predicate)
            start = end
        require(len(observations) == start, f"Unexpected nested Trail observations for {selector}")
        return {"trailCases": len(TRAIL_CASES)}
    if selector in FLIGHT_CASES or selector in TRAIL_CASES:
        return verify_flight_trail_outcomes(observations, selector, result)
    return verify_role_coast_outcome(observations, selector, result)


def site_trial_deployment(selector):
    match = re.fullmatch(r"(?:SITING|RIDGE_FOCUS|RIDGE_MANAGED)\.DuelChecks\.SiteTrial\.FreeDeployment\."
                         r"(Wide|Compact)\.(Standard|Expanded)\.(Normal|Rich)(?:\.([0-3]))?", selector)
    if match:
        width, profile, grade, block = match.groups()
        split = width == "Compact" and profile == "Expanded"
        if split == (block is not None):
            return width == "Compact", profile == "Expanded", grade == "Rich", int(block or 0), 4 if split else 1
    return None


def verify_site_trial_draws(selector, deployment, observations):
    compact, expanded, rich, partition, partitions = deployment
    facts, = probe_observations(observations, selector, "site-deployment-draws")
    verify_probe_facts(facts, selector, Board=str, Survey=int, Seed=615 if compact else 0, Compact=compact,
                       Expanded=expanded, Rich=rich, Partition=partition, Partitions=partitions,
                       DrawCount=positive_int, SeatCommitments=positive_int, RequestedDraws=list,
                       AssignedDraws=list, RecordedDraws=list, SubstitutedDraws=list)
    survey_identity(facts, selector)
    draws = facts["DrawCount"]
    first, end = draws * partition // partitions, draws * (partition + 1) // partitions
    requested, assigned, recorded, substituted = (facts[key] for key in (
        "RequestedDraws", "AssignedDraws", "RecordedDraws", "SubstitutedDraws"))
    reason = f"Missing or substituted SiteTrial deployment draws for {selector}"
    require(draws >= partitions and len(requested) == len(assigned) == end - first
            and all(type(draw) is int and draw == first + i for i, draw in enumerate(requested))
            and all(nonnegative_int(draw) and draw < draws for draw in assigned)
            and all(type(draw) is int for draw in recorded + substituted) and recorded == requested
            and substituted == [before for before, after in zip(requested, assigned) if before != after]
            and facts["SeatCommitments"] == 2 * len(requested), reason)
    return {"recordings": len(recorded)}


def survey_recording_count(selector, claim):
    if selector in TACTICAL_DETAIL_OUTCOMES:
        # Each Watch comparison preserves a live and a staged continuation.
        return 12 if selector.endswith(".TacticalVolley") else len(TACTICAL_DETAIL_OUTCOMES[selector])
    if carrying_case(selector):
        require(claim is not None and nonnegative_int(claim.get("recordings")),
                f"Missing Carrying recording count for {selector}")
        return claim["recordings"]
    if selector == "REACH.DuelChecks.ReachClearance.Approaches":
        return 4
    if selector in CLEARANCE_CHECKS:
        require(claim is not None and positive_int(claim.get("DrawCount")),
                f"Missing Reach deployment recording evidence for {selector}")
        return claim["DrawCount"]
    if selector in ACCESS_CHECKS:
        return 0
    if site_trial_deployment(selector) is not None:
        require(claim is not None and positive_int(claim.get("recordings")),
                f"Missing SiteTrial deployment recording evidence for {selector}")
        return claim["recordings"]
    provider, _, owner = selector.partition(".")
    if provider not in ("SITING", "RIDGE_FOCUS", "RIDGE_MANAGED"):
        return None
    return {
        "CompactCrossing": 1, "DisplacedPickup": 1, "HaulFrontage": 1, "FreeReservations.Held": 1,
        "PaidDeploymentLots": 6, "AutonomousSites": 2, "FreeReservations.0": 1, "FreeReservations.1": 1,
        "FreeMemory.0": 1, "FreeMemory.1": 1, "FreeSupply": 2, "FreeBankChecks": 12,
        "FreeCampus": 6, "TerrainOccupancy": 0,
    }.get(owner.removeprefix("DuelChecks.SiteTrial.")) if owner.startswith("DuelChecks.SiteTrial.") else None


def verify_reach_command(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing or changed executable result for {selector}")
    children = REACH_COUPLED[selector]
    names = (REACH_DETACHED_OPENING, *children) if selector.endswith("CommandOpeningFirstCustodians") else children
    opening_draws = None
    for name, row in zip(names, probe_observations(observations, selector, *names), strict=True):
        _, actor, mode, *_ = name.split("/")
        seat = int(actor.removeprefix("seat-"))
        if selector != REACH_COMMAND_SERVICE:
            verify_reach_opening(name, seat, mode, row)
            if name != REACH_DETACHED_OPENING and not row["Closed"]:
                if opening_draws is None:
                    opening_draws = row["Draws"]
                require(row["Draws"] == opening_draws, f"Changed paired opening for {name}")
        elif mode == "commissioned-courier-8-and-2":
            verify_reach_service_courier(name, seat, row)
        else:
            verify_reach_service_recovery(name, seat, mode, row)
    if selector == REACH_COMMAND_SERVICE:
        # Found, take one hit, then rebuild. The courier takes two physical trips.
        verify_branch_intervals(selector, result, [
            (name, row["Tick"] if name.endswith("/commissioned-courier-8-and-2") else 30 + 1 + 30)
            for name, row in observations])
    return {"children": list(children)}


def verify_reach_opening(name, seat, faction, row):
    arm = name.rsplit("/", 1)[-1]
    detached = name == REACH_DETACHED_OPENING
    style, funds = (2, 500) if detached else (int(arm[5]), int(arm.split("-")[1]))
    disabled = detached or arm.endswith("-disabled")
    paid = arm == "style2-500-paid-work"
    moving = paid and faction == "FarShore"
    closed = arm.endswith("-unavailable-prime")
    option = ("worksEnabled" if disabled else "worksPrime" if arm.endswith("-no-advantage") else
              "worksBuildPrice" if arm.endswith("-unaffordable-paid-work") else None)
    founding = [] if disabled else ["SiteWorks", "Found"] if moving else ["SiteWorks"] if paid else ["Found"]
    phase = "None" if disabled else "Moving" if moving else "Seating"

    def two_ids(values):
        return type(values) is list and len(values) == 2 and all(nonnegative_int(value) for value in values)

    verify_probe_facts(row, name, Seat=seat, Faction=faction, Style=style, Funds=funds, Option=option,
                       Value=int, Closed=closed, Draws=two_ids, Homes=two_ids, Rivals=two_ids, SameInput=True,
                       SameOrders=True, Phases=list, Builders=two_ids, Quotes=two_ids, BuildPrice=positive_int,
                       WorksStock=positive_int, FinalPhases=list, Founding=list)
    value = row["WorksStock"] if option == "worksPrime" else 600 if option == "worksBuildPrice" else 0
    require(row["Value"] == value and row["Draws"][0] != row["Draws"][1] and (not detached or row["Draws"][0] == 0)
            and row["Homes"][0] == row["Homes"][1] and row["Rivals"][0] != row["Rivals"][1]
            and row["Phases"] == [phase, phase] and row["Founding"] == [founding, founding],
            f"Invalid deployment or founding outcome for {name}")
    if paid and not moving:
        require(all(positive_int(builder) for builder in row["Builders"])
                and row["Quotes"] == [row["BuildPrice"]] * 2,
                f"Missing paid crew and escrow for {name}")
    else:
        require(row["Quotes"] == [0, 0], f"Unexpected funding for {name}")
    final = row["FinalPhases"]
    expected_final = ("Active", "Isolated") if moving else ("Seating", "Rebuilding") if paid else (phase,)
    require(len(final) == 2 and all(state in expected_final for state in final), f"Wrong final site phase for {name}")


def verify_reach_service_recovery(name, seat, faction, row):
    verify_probe_facts(row, name, Seat=seat, Faction=faction, DefaultPhase="Seating", DefaultIndependent=False,
                       DefaultQuote=0, HiddenPhase="None", DisabledPhase="Disabled", Shots=1, DangerStock=70,
                       DangerBuilder=0, DangerQuote=0, Jobs=2 if faction == "FarShore" else 1, PaidJobs=1,
                       PaidHull="Worker", PaidAlloy=30, PaidRare=0, ActiveStock=5, Builder=positive_int,
                       Worker=positive_int, ReleaseStock=70, ReleaseBuilder=0, RecoveryOnline=True, RecoveryStock=5,
                       RecoveryHealth=50, RecoveryBuilder=0, OriginalRack=nonnegative_int, RecoveryRack=nonnegative_int)
    require(row["Builder"] == row["Worker"] and row["RecoveryRack"] == row["OriginalRack"],
            f"Invalid worker claim or recovered rack for {name}")


def verify_reach_service_courier(name, seat, row):
    verify_probe_facts(row, name, Seat=seat, Worker=positive_int, InitialRack=10, Trips=list, Tick=positive_int,
                       Stock=10, Delivered=10, Rack=0, Builder=0)
    require(row["Tick"] > 30 and len(row["Trips"]) == 2, f"Missing or repeated courier trip for {name}")
    for trip, cargo, before in zip(row["Trips"], (8, 2), (0, 8), strict=True):
        verify_probe_facts(trip, name, Cargo=cargo, Stock=before, Delivered=before, Builder=row["Worker"],
                           Rack=10-before-cargo, AfterStock=before+cargo, AfterDelivered=before+cargo)


def verify_carrying_clock(result, selector, expected):
    spans = result.get("Spans", ())
    names = [name for name, _, _ in expected]
    require(result.get("SpanCount") == len(expected) and [span.get("Name") for span in spans] == names
            and len(set(names)) == len(names), f"Missing, repeated or substituted Carrying span for {selector}")
    if not expected:
        require(result.get("Complete") is False and result.get("LiveTicks") == 0,
                f"Credited a Carrying query without simulation for {selector}")
        return
    require(result.get("Complete") is True
            and result.get("LiveTicks") == sum(span.get("LiveTicks", 0) for span in spans),
            f"Incomplete Carrying gameplay for {selector}")
    for span, (name, ticks, accepted) in zip(spans, expected, strict=True):
        verify_probe_facts(span, name, Name=name, LiveTicks=positive_int if ticks is None else ticks,
                           HeldSteps=0, ActorRows=positive_int, LiveUs=positive_int,
                           AcceptedOrders=nonnegative_int if accepted is None else accepted,
                           RejectedOrders=nonnegative_int)


def carrying_rows(value):
    return type(value) is list and all(type(row) is dict for row in value)


def verify_carrying_throughput(name, row):
    verify_probe_facts(row, name, Capacity=12, Draws=carrying_rows)
    capacity = row["Capacity"]
    require(row["Draws"], f"Missing original Carrying throughput draws for {name}")
    expected = []
    requested = set()
    for draw in row["Draws"]:
        verify_probe_facts(draw, name, Requested=nonnegative_int, Assigned=nonnegative_int, Supported=positive_int,
                           Doors=positive_int, Paid=capacity + 2, Prefix=positive_int, Open=dict, Park=dict)
        require(draw["Requested"] not in requested and draw["Doors"] <= draw["Supported"] <= capacity,
                f"Repeated draw or unsupported exit for {name}")
        requested.add(draw["Requested"])
        for arm in ("Open", "Park"):
            release = draw[arm]
            verify_probe_facts(release, name, Ticks=positive_int, Elapsed=positive_int,
                               Delay=(lambda ticks: positive_int(ticks) and ticks > 30) if arm == "Park" else 0,
                               HeldAt=draw["Doors"] if arm == "Park" else 0, Released=draw["Paid"])
            require(release["Elapsed"] == draw["Prefix"] + release["Ticks"],
                    f"Repeated setup credited as Carrying gameplay for {name}")
            expected.append((f"{name}/{draw['Requested']}/{arm.lower()}", release["Ticks"], None))
        require(draw["Open"]["Elapsed"] == draw["Park"]["Elapsed"] - draw["Park"]["Delay"],
                f"Wrong open or recovered production cadence for {name}")
    require(row["Draws"][-1]["Doors"] == capacity
            and all(draw["Doors"] < capacity for draw in row["Draws"][:-1]),
            f"Missing or substituted full Carrying exit control for {name}")
    return expected


def verify_carrying_flow(name, row, kind):
    marine = kind in ("Skimmer", "Cutter", "Ferry")
    verify_probe_facts(row, name, Kind=kind, Sea=marine, Free=positive_int, Cells=positive_int,
                       Lanes=None if marine else nonnegative_int, Shots=list, Traffic=carrying_rows)
    require(row["Free"] < row["Cells"] and len(row["Shots"]) >= 2
            and all((positive_int if kind in ("Patrol", "Heavy", "Lead") else nonnegative_int)(n)
                    for n in row["Shots"]), f"Invalid carrying area for {name}")
    lanes = row["Lanes"]
    widths = [] if not lanes or kind == "Lead" else [(lanes, False)]
    if widths and kind == "Patrol":
        require(lanes <= len(row["Traffic"]), f"Unaccounted mixed widths for {name}")
        widths.extend((n, True) for n in range(1, lanes + 1))
    require(len(row["Traffic"]) == len(widths), f"Missing, duplicated or substituted traffic for {name}")
    expected = []
    for flow, (width, mixed) in zip(row["Traffic"], widths, strict=True):
        loaded = mixed or kind == "Worker"
        verify_probe_facts(flow, name, Lanes=width, Rows=positive_int, Mixed=mixed,
                           Staged=positive_int if loaded else 0, Legs=carrying_rows)
        rows = flow["Rows"]
        require(len(flow["Legs"]) == 3 and (not mixed or rows >= 5), f"Invalid traffic rows for {name}")
        elapsed = []
        reference = None
        for leg, direction in zip(flow["Legs"], (-1, 1, -1), strict=True):
            verify_probe_facts(leg, name, Direction=direction, Arrival=positive_int, First=list, Last=list, Cargo=list,
                               Local=positive_int if mixed else nonnegative_int)
            first, last, cargo = (leg[k] for k in ("First", "Last", "Cargo"))
            require(all(len(p) == 2 and p[0] == p[1] and all(nonnegative_int(n) for n in p)
                        for p in (first, last, cargo))
                    and 0 < first[0] <= last[0] <= leg["Arrival"] <= 60 * 30
                    and (first[0] < last[0]) == (rows > 1) and cargo[0] == flow["Staged"],
                    f"Invalid crossing or cargo for {name}")
            comparison = first[0], last[0], leg["Arrival"]
            require(reference is None or comparison == reference, f"Unmatched reciprocal traffic for {name}")
            reference = comparison
            elapsed.append(leg["Arrival"])
        expected.append((f"{name}/{'mixed' if mixed else 'formed'}-{width}", sum(elapsed), 6 * width * rows))
    return expected


def verify_carrying(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing executable Carrying result for {selector}")
    name = selector.removeprefix("BOARD_LIBRARY.")
    row, = probe_observations(observations, selector, name)
    suffix = selector.removeprefix(CARRYING_PREFIX)
    _, _, leaf = suffix.partition(".")
    expected = []
    recordings = 0
    if suffix == "ward-unsupported":
        verify_probe_facts(row, name, Span=nonnegative_int, Direct=False,
                           Turns=lambda value: value is None or positive_int(value))
    elif suffix == "ward-supported":
        verify_probe_facts(row, name, Span=nonnegative_int, Turns=list, Wall=positive_int, Width=positive_int)
        require(row["Wall"] > row["Width"] and len(row["Turns"]) == 4 and all(positive_int(n) for n in row["Turns"]),
                f"Missing Ward turn or reciprocal approach for {name}")
    elif suffix == "loaded-thimble":
        verify_probe_facts(row, name, Cargo=positive_int, Span=nonnegative_int, Closed=True,
                           Outward=positive_distance, Inward=positive_distance)
        recordings = 1
    elif leaf == "survey":
        verify_probe_facts(row, name, Compact=suffix.startswith("C."), Seed=nonnegative_int,
                           Stamp=positive_int, Width=positive_int, Height=positive_int, Pair=list)
        require(row["Stamp"] < 1 << 64 and len(row["Pair"]) == 2 and all(nonnegative_int(i) for i in row["Pair"])
                and row["Pair"][0] != row["Pair"][1], f"Missing distinct surveyed decks for {name}")
    elif leaf == "field-relief":
        verify_probe_facts(row, name, Sites=carrying_rows, Widths=list, Hulls=carrying_rows)
        require(row["Hulls"] and all(nonnegative_int(width) for width in row["Widths"]), f"Missing field inputs for {name}")
        hulls = {}
        for hull in row["Hulls"]:
            verify_probe_facts(hull, name, Kind=str, Width=positive_int)
            require(hull["Kind"] and hull["Kind"] not in hulls, f"Repeated field hull for {name}")
            hulls[hull["Kind"]] = hull["Width"]
        fitted = [kind for kind, width in hulls.items() if any(width <= span for span in row["Widths"])]
        observed = []
        for site in row["Sites"]:
            verify_probe_facts(site, name, Kind=str, Span=nonnegative_int, Site=int,
                               Outward=positive_int, Return=positive_int, Overland=nonnegative_int)
            require(site["Overland"] <= 2 and (suffix.startswith("C.") or site["Kind"] != "Bailiff" or site["Overland"]),
                    f"Invalid post-breach routes for {name}")
            observed.append(site["Kind"])
        require(observed == fitted, f"Missing, repeated or substituted field hull for {name}")
    elif leaf == "detours":
        verify_probe_facts(row, name, Direct=positive_int, Distances=list)
        require(len(row["Distances"]) == 4 and all(positive_int(mm) and mm > row["Direct"] for mm in row["Distances"]),
                f"Missing reciprocal detours for {name}")
    elif leaf == "evacuation":
        verify_probe_facts(row, name, Entry=nonnegative_int, Via=list, Crossed=list, Land=bool, StartTick=1,
                           CrossingTick=positive_int, ArrivalTick=positive_int, Cargo=positive_int,
                           Retained=positive_int, LandReturn=bool, Closed=True)
        via = row["Via"]
        require((not row["Land"] or suffix.startswith("C.")) and row["Land"] == (not via)
                and all(nonnegative_int(span) and span != row["Entry"] for span in via)
                and via == sorted(set(via)) == row["Crossed"] and all(type(span) is int for span in row["Crossed"])
                and row["StartTick"] < row["CrossingTick"] <= row["ArrivalTick"] and row["Cargo"] == row["Retained"],
                f"Missing supported evacuation or retained load for {name}")
        expected = [(name, row["ArrivalTick"] - row["StartTick"], None)]
        recordings = 1
    elif leaf == "leads":
        verify_probe_facts(row, name, Actors=list, Spans=list, AtLanding=list, StartTick=1, Tick=positive_int)
        require(len(row["Actors"]) == len(row["Spans"]) == 2 and all(positive_int(i) for i in row["Actors"])
                and all(nonnegative_int(i) for i in row["Spans"]) and row["Actors"][0] != row["Actors"][1]
                and row["Spans"][0] != row["Spans"][1] and len(row["AtLanding"]) == 2
                and all(landing is True for landing in row["AtLanding"]) and row["Tick"] - row["StartTick"] > 60 * 30,
                f"Missing distinct live lead arrivals for {name}")
        expected = [(name, row["Tick"] - row["StartTick"], 2)]
        recordings = 1
    elif leaf == "exits":
        verify_probe_facts(row, name, Before=nonnegative_int, After=positive_int, Paid=2, Left=0,
                           StartTick=1, ReleaseTick=positive_int, ArrivalTick=positive_int)
        require(row["After"] == row["Before"] + 2 and row["ArrivalTick"] > row["ReleaseTick"] > row["StartTick"] + 30,
                f"Invalid held deployment or recovery for {name}")
        expected = [(name, row["ArrivalTick"] - row["StartTick"], 2)]
        recordings = 1
    elif leaf == "throughput":
        expected = verify_carrying_throughput(name, row)
        recordings = len(expected)
    else:
        expected = verify_carrying_flow(name, row, leaf.removeprefix("hull."))
        recordings = len(expected)
    verify_carrying_clock(result, selector, expected)
    return {"recordings": recordings}


def positive_distance(value):
    return (type(value) is int or type(value) is float and isfinite(value)) and value > 0


def verify_tactical_signal(row, name, seat, arm):
    on = arm.endswith("-on")
    if arm.startswith("disrupt-"):
        verify_probe_facts(row, name, Seat=seat, Emitter=positive_int, Decoy=positive_int,
                           Jammer=positive_int if on else 0, Disclosed=not on, Picked=positive_int,
                           Recovered=True if on else None, InvalidEmitters=4 if on else None)
        require(row["Emitter"] != row["Decoy"] and row["Picked"] == row["Emitter" if on else "Decoy"]
                and (not on or row["Jammer"] == row["Emitter"]), f"Wrong jammer or guard target for {name}")
    else:
        verify_probe_facts(row, name, Seat=seat, Revealed=False, Cues=int(on),
                           AddedBytes=5 if on else 0, Bearing=("E" if seat == 0 else "W") if on else None)


def verify_tactical_scout(row, name, seat):
    verify_probe_facts(row, name, Seat=seat, Started=nonnegative_int, Ended=positive_int,
                       WeatherTicks=positive_int, EnemyRadius=0, Optics=16000, Checks=list)
    start, weather = row["Started"], row["WeatherTicks"]
    checkpoints = ((0, False, 10000, False), (0, True, 13000, False), (0, True, 13000, True),
                   (0, False, 10000, False), (0, False, 10000, False),
                   (weather, True, 6500, False), (4 * weather, True, 13000, True))
    require(len(row["Checks"]) == len(checkpoints) and row["Ended"] == start + 4 * weather,
            f"Missing standing scout weather transition for {name}")
    for sample, (offset, active, radius, seen) in zip(row["Checks"], checkpoints, strict=True):
        require(type(sample) is dict, f"Invalid tactical sight sample for {name}")
        verify_probe_facts(sample, name, Tick=start + offset, Active=active, Radius=radius,
                           TargetRadius=radius, Visible=seen, Reported=seen)


def verify_tactical_angle(row, name, seat, preset, terrain, side):
    sector = {"front": 1, "side": 0, "rear": -1}[side]
    covered = terrain == "edge"
    # The Patrol control holds base damage at 25. Only the stacked
    # preset raises the frontal and foliage percentages to 60.
    reduction = 60 if preset == "stacked" else 20
    pct = max(0, 100 + (-reduction if sector > 0 else 15 if sector < 0 else 0) - covered * reduction)
    verify_probe_facts(row, name, Seat=seat, Sector=sector, Covered=covered, Percent=pct, Raw=positive_int,
                       Damage=nonnegative_int, Lost=nonnegative_int, Outcome=str, Started=nonnegative_int,
                       Launch=positive_int, Hit=positive_int, Ended=positive_int)
    expected_damage = (row["Raw"] * pct + 50) // 100
    require(row["Launch"] == row["Started"] + 1 < row["Hit"] == row["Ended"]
            and row["Damage"] == row["Lost"] == expected_damage
            and row["Outcome"] == ("ZeroHull" if expected_damage == 0 else "Hull"),
            f"Incorrect tactical angle, damage or delayed impact for {name}")


def verify_tactical_bearing(row, name, seat):
    verify_probe_facts(row, name, Seat=seat, Gun=positive_int, Source=-1, LaunchSerial=0, Damage=positive_int,
                       Hidden=True, CollapsedOrigin=True, CueSource=nonnegative_int, CueSector=0,
                       VisibleSources=list, Started=nonnegative_int, Hit=positive_int, Ended=positive_int)
    visible = row["VisibleSources"]
    require(all(positive_int(i) for i in visible) and row["Gun"] not in visible
            and row["CueSource"] in (visible or [0]) and row["Hit"] == row["Ended"] > row["Started"] + 1,
            f"Hidden source or unconfirmed bearing for {name}")


def verify_tactical_crest(row, name, seat):
    verify_probe_facts(row, name, Seat=seat, Started=nonnegative_int, Acquired=positive_int, Launched=positive_int,
                       Lost=positive_int, Settled=nonnegative_int, Before=nonnegative_int, GuardTarget=int,
                       GuardFiring=int, Hidden=True, Ended=positive_int)
    require(row["Started"] < row["Acquired"] < row["Launched"] < row["Lost"] < row["Ended"]
            and row["GuardTarget"] < 0 and row["GuardFiring"] <= 0 and row["Settled"] == row["Before"],
            f"Missing crest acquisition, fire or loss for {name}")


def verify_tactical_volley(row, name, opening):
    survive = name.endswith("/survives")
    verify_probe_facts(row, name, Samples=list)
    require(len(row["Samples"]) == len(TACTICAL_VOLLEY_RATES), f"Missing matched Watch rates for {name}")
    reports = None
    for speed, sample in zip(TACTICAL_VOLLEY_RATES, row["Samples"], strict=True):
        require(type(sample) is dict, f"Invalid Watch sample for {name}")
        verify_probe_facts(sample, name, Speed=speed, Started=297, Ended=300, HitCount=2,
                           Lethal=0 if survive else 2, Repaired=2 if survive else 0, OwnedRepairs=list,
                           Opening=archive_digest, Reports=archive_digest, HiddenInRain=True)
        require(len(sample["OwnedRepairs"]) == 2
                and all(type(count) is int and count == int(survive) for count in sample["OwnedRepairs"]),
                f"Incorrect private repair settlement for {name}")
        require(opening in (None, sample["Opening"]) and reports in (None, sample["Reports"]),
                f"Watch opening or seat packets changed at another rate for {name}")
        opening, reports = sample["Opening"], sample["Reports"]
    return opening


def verify_tactical_detail(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing executable Tactical result for {selector}")
    names = TACTICAL_DETAIL_OUTCOMES[selector]
    rows = probe_observations(observations, selector, *names)
    spans = []
    opening = None
    for name, row in zip(names, rows, strict=True):
        family, actor, *arm = name.split("/")
        if family == "TacticalVolley":
            opening = verify_tactical_volley(row, name, opening)
            spans.extend((f"{name}/speed-{speed}", 3, None, None) for speed in TACTICAL_VOLLEY_RATES)
            continue
        seat = int(actor.removeprefix("seat-"))
        if family == "TacticalSignals":
            verify_tactical_signal(row, name, seat, *arm)
            continue
        if family == "TacticalScoutReports":
            verify_tactical_scout(row, name, seat)
            accepted, rejected = 6, 1
        elif family == "TacticalFiringAngles":
            verify_tactical_angle(row, name, seat, *arm)
            accepted, rejected = 2, 0
        elif family == "TacticalBearings":
            verify_tactical_bearing(row, name, seat)
            accepted, rejected = 1, 0
        else:
            verify_tactical_crest(row, name, seat)
            accepted, rejected = 5, 2
        spans.append((name, row["Ended"] - row["Started"], accepted, rejected))
    measured = result.get("Spans", ())
    require(result.get("SpanCount") == len(spans) and [row.get("Name") for row in measured] == [span[0] for span in spans]
            and result.get("Complete") is bool(spans) and result.get("LiveTicks") == sum(row[1] for row in spans),
            f"Missing, repeated or substituted Tactical span for {selector}")
    for span, (name, ticks, accepted, rejected) in zip(measured, spans, strict=True):
        verify_probe_facts(span, name, Name=name, LiveTicks=ticks, HeldSteps=0, ActorRows=positive_int, LiveUs=positive_int,
                           AcceptedOrders=nonnegative_int if accepted is None else accepted,
                           RejectedOrders=nonnegative_int if rejected is None else rejected)
    if selector in TACTICAL_DETAIL_COUPLED:
        return {"children": list(names)}
    return {"observations": len(names)}


def verify_span_outcomes(selector, observations, result):
    reason = f"Missing or changed executable result for {selector}"
    require(result.get("CaseId") == selector and result.get("Passed") is True, reason)
    if selector in SITING_OUTCOMES:
        return verify_siting_outcomes(selector, observations)
    if selector in SERVICE_SPANS:
        return verify_service_outcomes(selector, observations)
    if selector in PLAY_ORDERS_PROBES:
        return verify_play_orders(selector, observations, result)
    if selector in FOCUS_SUPPLY_SPANS:
        names = tuple(predicate for _, predicate in FOCUS_SUPPLY_SPANS[selector])
        verify_focus_supply(selector, names, observations)
        return {"observations": len(names)}
    names = tuple(predicate for _, predicate in OBSERVED_SPANS[selector])
    rows = probe_observations(observations, selector, *names)
    for name, row in zip(names, rows, strict=True):
        if selector == FIELD_ANGLES:
            verify_field_angle(row, name)
        elif selector == WORKS_RECOVERY:
            verify_works_recovery(row, name)
        elif selector in LIVE_OPENING_SPANS:
            verify_live_opening(row, name)
        else:
            verify_doctrine(row, name)
    if selector == FIELD_ANGLES:
        by_name = dict(zip(names, rows, strict=True))
        for seat in (0, 1):
            front = by_name[f"FieldAngles/front/seat-{seat}"]["Damage"]
            require(by_name[f"FieldAngles/moving/seat-{seat}"]["Damage"] == front,
                    f"Invalid moving armour damage for seat {seat}")
    return {"observations": len(rows)}


def verify_service_outcomes(selector, observations):
    names = SERVICE_PREDICATES[selector]
    facts = dict(zip(names, probe_observations(observations, selector, *names), strict=True))
    if selector == CIVIC_SERVICES:
        for name, row in facts.items():
            verify_civic_service(name, row)
        return {"observations": len(names)}
    for name, row in facts.items():
        verify_far_shore_service(name, row)
    for seat in (0, 1):
        for kind, postures in FAR_SHORE_INCOMING:
            rows = [facts[f"Incoming/seat-{seat}/{kind}/{posture}"] for posture in postures]
            first, second, third = (row["Damage"] for row in rows)
            guard = rows[0]["CoverGuard"]
            require(all(row["CoverGuard"] == guard for row in rows),
                    f"Changed cover rule between {kind} arms for seat {seat}")
            if kind == "Worker":
                require(second == max(1, (first * (100 - guard) + 50) // 100) and third == first,
                        f"Invalid worker cover damage for seat {seat}")
            else:
                require(first < second and first == third, f"Invalid {kind} cover damage for seat {seat}")
    return {"observations": len(names), "children": list(FAR_SHORE_SERVICE_COUPLED)}


def verify_civic_service(name, row):
    method, seat, *mode = name.split("/")
    match method:
        case "CivicBuilders":
            verify_probe_facts(row, name, Independent=mode == ["independent"],
                               Hall=positive_int, Clinic=positive_int, Crews=3)
            require(row["Hall"] != row["Clinic"], f"Reused service site identity for {name}")
        case "CivicPriority":
            verify_probe_facts(row, name, LostDebt=1, RebuiltDebt=1, FinalDebt=0, Online=True)
        case "CivicPower":
            branch = int(mode[0])
            verify_probe_facts(row, name, Doctrine=branch, BeforeCharge=nonnegative_int,
                               ClinicPower=positive_int, ReplacementCharge=0)
            require(row["BeforeCharge"] == (0 if branch == 1 else 8 * row["ClinicPower"]),
                    f"Changed clinic charge for {name}")
        case "CivicSharing":
            verify_probe_facts(row, name, Partner=0, Online=True, Mode="None")
        case "CivicReserve":
            verify_probe_facts(row, name, InitialStock=nonnegative_int, HeldStock=nonnegative_int,
                               Paid=positive_int, FinalStock=nonnegative_int, Held="Budget", Final="Ready")
            require(row["InitialStock"] == row["HeldStock"] and
                    row["InitialStock"] - row["FinalStock"] == (1 if mode == ["Clinic"] else 2) * row["Paid"],
                    f"Changed actual reserve payment for {name}")
        case "CivicWard":
            verify_probe_facts(row, name, Left=4, Right=4, Deployed=False, Fitted=True)
        case "CivicCradle":
            verify_probe_facts(row, name, Evacuated=1, Residents=0, Guest=positive_int,
                               Lineage=positive_int, Rescued=4)
            require(row["Guest"] == row["Lineage"], f"Changed evacuated guest for {name}")
        case "CivicBailiff":
            verify_probe_facts(row, name, Source=positive_int, Captured=positive_int, Seat=int(seat[-1]),
                               Health=12, Members=1, Before=nonnegative_int, After=nonnegative_int, Fee=positive_int)
            require(row["Source"] != row["Captured"] and row["Before"] - row["After"] == row["Fee"],
                    f"Duplicate or unpaid civic transfer for {name}")
        case "CivicHallExit":
            verify_probe_facts(row, name, Id=positive_int, State="Move", Blocks=False)
        case _:
            raise ValueError(f"Unknown civic service observation {name}")


def verify_far_shore_service(name, row):
    method, *mode = name.split("/")
    match method:
        case "SweepAim":
            fog = mode == ["fog-on"]
            verify_probe_facts(row, name, Fog=fog, Focus=positive_int, Armed=positive_int, First=positive_int,
                               Scout=positive_int, Selections=list, Visits=positive_int, Full=positive_int)
            focus, armed, first, scout = (row[k] for k in ("Focus", "Armed", "First", "Scout"))
            selections = [focus, 0, armed, first, 0, first if fog else scout, first]
            require(len({focus, armed, first, scout}) == 4 and row["Visits"] < row["Full"] and
                    all(nonnegative_int(x) for x in row["Selections"]) and row["Selections"] == selections,
                    f"Changed sweep aim or candidate coverage for {name}")
        case "FixedMapReserve":
            verify_probe_facts(row, name, Admitted=False, FixedEligible=False,
                               LiveEligible=True, FreePlacement=False)
        case "ColdWorks":
            verify_probe_facts(row, name, Online=True, Committed=True, Delivered=0, Cargo=0,
                               VeteranTicks=positive_int, NoviceTicks=positive_int, PeerX=0, PeerY=0)
            require(row["NoviceTicks"] == 2 * row["VeteranTicks"], f"Changed qualified survey duration for {name}")
        case "HeatAndDuty":
            verify_probe_facts(row, name, LightDoctrine=1, LightDuty=positive_int,
                               HeavyDuty=positive_int, BaseDuty=positive_int, Cooling=1, Deployed=False)
            require(row["LightDuty"] == row["BaseDuty"] < row["HeavyDuty"], f"Changed kiln duty for {name}")
        case "ComputeLimited":
            verify_probe_facts(row, name, ComputeDemand=positive_int, TrainCompute=positive_int,
                               Running=0, Released=1)
            require(row["ComputeDemand"] == 2 * row["TrainCompute"], f"Changed compute allocation for {name}")
        case "WorkshopAid":
            verify_probe_facts(row, name, Health=positive_int, Maximum=positive_int,
                               Paid=positive_int, Quoted=positive_int, Repaired=5)
            require(row["Health"] == row["Maximum"] and row["Paid"] == row["Quoted"],
                    f"Incomplete or unpaid workshop repair for {name}")
        case "Incoming":
            verify_probe_facts(row, name, Source=positive_int, Firer=positive_int,
                               Covered=mode[-1] in ("deployed", "planted", "stacked"), Damage=nonnegative_int,
                               CoverGuard=lambda x: nonnegative_int(x) and x <= 100)
            require(row["Source"] == row["Firer"], f"Wrong incoming fire source for {name}")
        case "SweepPass":
            verify_probe_facts(row, name, First=positive_int, Second=positive_int,
                               ExpectedFirst=positive_int, ExpectedSecond=positive_int,
                               EnemyTarget=0, EnemyPartner=0, Heat=positive_int, Mode="None")
            require(row["First"] != row["Second"] and
                    (row["First"], row["Second"]) == (row["ExpectedFirst"], row["ExpectedSecond"]),
                    f"Changed moving sweep targets for {name}")
        case _:
            raise ValueError(f"Unknown Far Shore service observation {name}")


def verify_play_orders(selector, observations, result):
    names = PLAY_ORDERS_PROBES[selector]
    staff, haul, march = probe_observations(observations, selector, *names)
    verify_probe_facts(staff, names[0], StartTick=nonnegative_int, EndTick=positive_int,
                       PaidQueue=1, PaidRole="Worker", SwitchedRole="Worker",
                       PaidTicks=positive_int, SwitchedTicks=staff.get("PaidTicks"), Node=nonnegative_int,
                       RallyNode=staff.get("Node"), RecruitNode=staff.get("Node"), RecruitDuty="Alloy",
                       GuardCount=positive_int, FinalGuardCount=positive_int, Floor=nonnegative_int,
                       HeldStock=staff.get("Floor"), HeldPhase="Cold", HeldDelivery=0, FinalOnline=True,
                       FinalCargo=0, Delivered=positive_int, FinalStock=positive_int, Research=0, Doctrine=0)
    require(staff["FinalGuardCount"] == staff["GuardCount"] + 1
            and staff["FinalStock"] == staff["Floor"] + staff["Delivered"],
            "Changed PlayOrders staffing and commissioned return")
    verify_probe_facts(haul, names[1], StartTick=nonnegative_int, EndTick=positive_int,
                       Load=positive_int, SwitchedLoad=haul.get("Load"), OriginalKind=0, SwitchedKind=0,
                       SwitchedDuty="Rare", InitialStock=nonnegative_int, SwitchingStock=haul.get("InitialStock"),
                       PaidStock=positive_int, Delivered=haul.get("Load"), DepositDecrement=haul.get("Load"),
                       InitialRare=nonnegative_int, PaidRare=haul.get("InitialRare"),
                       HiddenStandby="NoWork", HiddenNode=lambda value: type(value) is int and value < 0,
                       WasKnown=False, Surveyed=True, SurveyStock=positive_int, SurveyStandby="Unsafe",
                       SurveyDuty="Rare", SurveyNode=lambda value: type(value) is int and value < 0,
                       HomeNode=nonnegative_int, ManualNode=haul.get("HomeNode"), ManualDuty="Off", ManualWork="Gather")
    require(haul["PaidStock"] == haul["InitialStock"] + haul["Delivered"],
            "Changed PlayOrders delivery balance")
    verify_probe_facts(march, names[2], StartTick=nonnegative_int, EndTick=positive_int, Guards=list)
    guards = march["Guards"]
    require(len(guards) == 3, "Missing or repeated PlayOrders march guards")
    for guard, policy in zip(guards, ("Hold", "Free", "ArmedOnly"), strict=True):
        require(type(guard) is dict, "Invalid PlayOrders guard observation")
        verify_probe_facts(guard, names[2], Id=positive_int,
                           StartX=int, MovingX=int, EndX=int, MovingWork="Move", Policy=policy,
                           MovingTargetX=int, MovingTargetY=int,
                           EndTargetX=guard.get("MovingTargetX"), EndTargetY=guard.get("MovingTargetY"))
        require(guard["EndX"] < guard["MovingX"] < guard["StartX"]
                and guard["MovingTargetX"] == guard["StartX"] - 3000,
                "Interrupted or substituted PlayOrders march")
    require(len({guard["Id"] for guard in guards}) == len(guards), "Repeated PlayOrders march guard")

    expected = [(name, row["EndTick"] - row["StartTick"])
                for name, row in zip(names, (staff, haul, march), strict=True)]
    require(all(ticks > 0 for _, ticks in expected), "Missing PlayOrders gameplay")
    if result.get("Complete") is True:
        spans = [(span["Name"], span["LiveTicks"]) for span in result.get("Spans", ())]
        require(spans == expected and result.get("LiveTicks") == sum(ticks for _, ticks in expected),
                "Missing, reordered or padded PlayOrders gameplay")
    return {"observations": len(expected)}


def verify_siting_outcomes(selector, observations):
    names = SITING_OUTCOMES[selector]
    for name, row in zip(names, probe_observations(observations, selector, *names), strict=True):
        parts = name.split("/")
        if parts[0] == "FreeSites" and parts[1] == "PaidDeploymentLots":
            verify_probe_facts(row, name, Seed=int(parts[3]), Compact=parts[2] == "compact",
                               Ids=list, Pads=list, WorkLeft=list, Paid=list, Quote=positive_int)
            require(len(row["Ids"]) == 2 and all(positive_int(actor) for actor in row["Ids"])
                    and row["Ids"][0] != row["Ids"][1] and len(row["Pads"]) == len(row["WorkLeft"]) == len(row["Paid"]) == 2
                    and all(type(value) is int and value == -1 for value in row["Pads"])
                    and all(type(value) is int and value == 0 for value in row["WorkLeft"])
                    and all(type(value) is int and value == row["Quote"] for value in row["Paid"]),
                    f"Invalid paid off-lot construction for {name}")
        elif parts[0] == "FreeSites":
            compact = parts[2] == "compact"
            verify_probe_facts(row, name, Seed=615 if compact else 68231, Compact=compact,
                               Dispatch=list, Completion=list, Delivery=list, Tick=positive_int)
            ticks = (row["Dispatch"], row["Completion"], row["Delivery"])
            require(all(len(pair) == 2 and all(positive_int(tick) and tick <= row["Tick"] for tick in pair)
                        for pair in ticks)
                    and all(start < done for start, done in zip(*ticks[:2], strict=True))
                    and all(delivered <= 90 * 30 for delivered in row["Delivery"]),
                    f"Invalid autonomous work or shipment for {name}")
        elif parts[0] == "FreeSupply":
            def distance(value):
                return (type(value) is int or type(value) is float and isfinite(value)) and value > 0

            verify_probe_facts(row, name, Seat=int(parts[1]), Primary=positive_int, Backup=positive_int,
                               LocalLoaded=distance, LocalEmpty=distance, ControlLoaded=distance, ControlEmpty=distance,
                               RedirectedLoaded=distance, Delivered=positive_int, ForeignDelivered=0)
            require(row["Primary"] != row["Backup"] and 2 * row["LocalLoaded"] < row["ControlLoaded"]
                    and 2 * (row["LocalLoaded"] + row["LocalEmpty"]) < row["ControlLoaded"] + row["ControlEmpty"],
                    f"Invalid local or redirected supply for {name}")
        elif parts[0] == "FreeCampus":
            verify_probe_facts(row, name, Seat=int(parts[1]), Disabled="Disabled", Recovered=True,
                               Rack=positive_int, RecoveredRack=positive_int, Held="Moving", Arrived=True,
                               Plant="Isolated", PlantHeld=True, PlantDebit=positive_int, PlantQuote=positive_int)
            require(row["Rack"] == row["RecoveredRack"] and row["PlantDebit"] == row["PlantQuote"],
                    f"Invalid workshop recovery or plant payment for {name}")
        elif parts[1] == "FieldAndExtras":
            single = parts[3] == "single"
            seat = int(parts[2].removeprefix("seat-"))
            verify_probe_facts(row, name, Seat=seat, Quote=120 if seat == 0 else 150,
                               Debit=positive_int, FirstOpen=True, ExtraOpen=not single, Crossed=not single,
                               Collapsed=not single, RepairDebit=None if single else positive_int)
            require(row["Debit"] == (1 if single else 2) * row["Quote"]
                    and (single or row["RepairDebit"] == row["Quote"]),
                    f"Invalid independent bridge or repair payment for {name}")
        elif parts[1] == "CompetingLandings":
            seat = int(parts[2])
            verify_probe_facts(row, name, Seat=seat, Refusal="NoLane", HeldBuilder=0, HeldDebit=0,
                               RetryDebit=positive_int, Quote=150 if seat == 0 else 120, Opened=True)
            require(row["RetryDebit"] == row["Quote"], f"Invalid released bridge payment for {name}")
        else:
            verify_probe_facts(row, name, Seat=int(parts[2]), HeldTower="NoLane", HeldBridge="Unsafe",
                               Foundation=positive_int, FoundationDebit=positive_int, TowerQuote=positive_int,
                               RefundedBridge=True, Scouted=True, Allowed=False)
            require(row["FoundationDebit"] == row["TowerQuote"], f"Invalid released tower payment for {name}")
    return {"observations": len(names), "children": list(SITING_COUPLED) if selector == SITING_BANK else []}


def verify_field_angle(row, name):
    _, variant, actor = name.split("/")
    seat = int(actor.removeprefix("seat-"))
    if variant == "crest":
        def rays(value):
            return type(value) is list and all(type(ray) is bool for ray in value) and value == [True, False, False]

        verify_probe_facts(row, name, Seat=seat, Forward=rays, Reverse=rays,
                           HigherSeesLower=True, LowerSeesHigher=False, LowerAcceptedShot=False,
                           Approach=positive_int, Events=0)
        return
    if variant == "moving":
        verify_probe_facts(row, name, Seat=seat, Travel=positive_int, DamageBeforeHit=0,
                           ExpectedDamage=positive_int, Damage=positive_int, HeavyHealthLost=positive_int)
        require(row["Damage"] == row["ExpectedDamage"] == row["HeavyHealthLost"],
                f"Invalid moving armour damage for {name}")
        return

    # Independent sector boundaries. The probe emits offsets in the attacker's
    # coordinate system so both seats use the same inclusive-edge expectations.
    if variant.startswith("signed-"):
        _, sign, edge = variant.split("-", 2)
        dx, sector = {"front-edge": (2000, 1), "front-near": (1999, 0),
                      "rear-near": (-1999, 0), "rear-edge": (-2000, -1)}[edge]
        dy = -2000 if sign == "negative" else 2000
    else:
        dx, sector = {"zero-heading": (0, 1), "front": (2000, 1), "rear": (-2000, -1),
                      "coincident-zero-heading": (0, 1)}[variant]
        dy = 0
    zero = variant == "coincident-zero-heading"
    verify_probe_facts(row, name, Seat=seat, DX=dx, DY=dy, RawDamage=positive_int,
                       ExpectedDamage=nonnegative_int, InstantDamage=positive_int, GuardHealthLost=positive_int,
                       LaunchTick=positive_int, HitTick=positive_int, Damage=nonnegative_int,
                       HeavyHealthLost=nonnegative_int, Outcome="ZeroHull" if zero else "Hull", Lethal=False)
    damage, raw = row["Damage"], row["RawDamage"]
    correct_sector = (damage - raw) * sector < 0 if sector else damage == raw
    require(damage == row["ExpectedDamage"] == row["HeavyHealthLost"]
            and row["InstantDamage"] == row["GuardHealthLost"] and row["LaunchTick"] < row["HitTick"]
            and (damage == 0) == zero and correct_sector,
            f"Invalid hit damage or timing for {name}")


def verify_works_recovery(row, name):
    _, axis, actor, phase = name.split("/")
    seat = int(actor.removeprefix("seat-"))
    reversed_map, before = axis == "reversed", phase == "before"
    faction = "Custodians" if reversed_map == (seat == 0) else "FarShore"
    # WorksRecoveryRules fixes this control's rebuilding fee and health.
    verify_probe_facts(row, name, Seat=seat, Reversed=reversed_map, Before=before, Faction=faction,
                       UnseenPhase="None", UnseenAttackAccepted=False, HitPhase="Disabled", HitHealth=0,
                       RoundsSpent=1, ProgressLeft=1, StockBefore=nonnegative_int, RecoveryPrice=65,
                       DebitedStock=nonnegative_int, RefundedStock=nonnegative_int if before else None,
                       RetryStock=nonnegative_int if before else None, LostSponsor=True, BackupPresent=True,
                       RecoveredOnline=True, RecoveredHealth=50, OriginalHealth=50,
                       RecoveredRack=positive_int, OriginalRack=positive_int, RecoveredRadial=nonnegative_int,
                       OriginalRadial=nonnegative_int, RecoveredStock=nonnegative_int, Winner=1-seat)
    require(row["StockBefore"] - row["RecoveryPrice"] == row["DebitedStock"] == row["RecoveredStock"]
            and row["RecoveredRack"] == row["OriginalRack"] and row["RecoveredRadial"] == row["OriginalRadial"]
            and (not before or (row["RefundedStock"], row["RetryStock"]) == (row["StockBefore"], row["DebitedStock"])),
            f"Invalid recovery payment, rack or position for {name}")


def verify_live_opening(row, name):
    _, actor, faction, mode = name.split("/")
    seat = int(actor.removeprefix("seat-"))
    paid = mode == "hidden" and faction == "Custodians"
    moving = mode == "hidden" and faction == "FarShore"
    # The restored fixture uses the 260-alloy independent construction quote.
    verify_probe_facts(row, name, Seat=seat, Faction=faction, Tick=LIVE_OPENING_DECISION_TICK,
                       Observed=mode in ("scouted", "fog-off"), Phase="Moving" if moving else "Seating",
                       Builder=positive_int if paid else 0, Quote=260 if paid else 0)


def verify_doctrine(row, name):
    _, arm, actor = name.split("/")
    _, branch, mode = arm.split("-")
    seat, branch = int(actor.removeprefix("seat-")), int(branch)
    if mode == "intact":
        verify_probe_facts(row, name, Seat=seat, Branch=branch, Doctrine=branch, Siege=True,
                           GuardVeteran=1, FreshDoctrine=0, FreshSiege=False)
        return
    verify_probe_facts(row, name, Seat=seat, Branch=branch, OldLab=positive_int, NewLab=positive_int,
                       StaleStudyAccepted=False, StaleCancelAccepted=False, Doctrine=branch,
                       Stock=nonnegative_int, ExpectedStock=nonnegative_int, Rare=nonnegative_int,
                       ExpectedRare=nonnegative_int, Workers=positive_int, WorkersBefore=positive_int)
    require(row["OldLab"] != row["NewLab"] and row["Stock"] == row["ExpectedStock"]
            and row["Rare"] == row["ExpectedRare"] and row["Workers"] == row["WorkersBefore"] + 1,
            f"Invalid laboratory identity, payment or training for {name}")


def covered_region_expectations():
    path = (Path(__file__).resolve().parents[1] / "Tests" / "Fixtures" / "Scenarios"
            / "coast-covered-region" / "expected.json")
    try:
        return json.loads(path.read_bytes(), object_pairs_hook=unique)
    except OSError as exc:
        raise ValueError("Missing tracked coastal region expectations") from exc


def detached_ramp_inputs():
    path = (Path(__file__).resolve().parents[1] / "Tests" / "Fixtures" / "Situations"
            / "coast-ramp-access" / "inputs.json")
    try:
        return json.loads(path.read_bytes(), object_pairs_hook=unique)
    except OSError as exc:
        raise ValueError("Missing tracked detached ramp inputs") from exc


def verify_coast_opening_outcome(observations, selector, error):
    suffix = selector.removeprefix("COAST_OPENING.")
    position = 0

    def positive(value):
        return type(value) is int and value > 0

    def nonnegative(value):
        return type(value) is int and value >= 0

    def take(name, **expected):
        nonlocal position
        require(position < len(observations), error)
        observed, facts = observations[position]
        position += 1
        require(observed == name and facts.keys() == expected.keys() | {"Board", "Survey"}, error)
        stamp = facts["Survey"]
        require(positive(stamp) and stamp < 1 << 64
                          and facts["Board"] == f"{(stamp ^ (stamp >> 32)) & 0xffffffff:08X}", error)
        for key, check in expected.items():
            actual = facts[key]
            if isinstance(check, type):
                valid = type(actual) is check
            elif callable(check):
                valid = check(actual)
            else:
                valid = type(actual) is type(check) and actual == check
            require(valid, error)
        return facts

    def same(left, right, *fields):
        require(all(left[key] == right[key] for key in ("Board", "Survey", *fields)), error)

    if suffix == "WoodedShelf":
        def faces(name, node, rich):
            return take(name, Seed=68231, Node=node, Rich=rich,
                        Resolutions=["Unreachable"] * 5, BudgetProvedClosure=False, LocalClear=True)

        occupied = faces("wooded-work-faces", 42, False)
        cleared = take("woodland-removal-contrast", Node=42,
                       ClearedClosed=False, OccupiedClosed=True)
        rich = faces("rich-wooded-work-faces", 33, True)
        same(occupied, cleared)
        require(rich["Survey"] != occupied["Survey"], error)
    elif suffix == "Apron":
        decks = take("apron-open-decks", Seed=615, Compact=True, OpenDecks=positive)
        face = take("apron-detached-approach", Seat=1, Seed=615, Compact=False, Worker=positive,
                    LocalClosed=False, BudgetProvedClosure=False, InlandRoute=False)
        require(decks["Survey"] != face["Survey"], error)
    elif suffix == "CoveredShoal":
        route = take("covered-water-route", Seat=0, Seed=-1241888511 & 0x7fffffff, X=int, Y=int,
                     OpenTrip=True, WetLaunch=True, CoveredNavigable=False, CoveredRoute=False,
                     CoveredTrip=False)
        retained = take("covered-resource-retained", Seat=0, Node=66, BeforeX=int, BeforeY=int,
                        AfterX=int, AfterY=int, SeatRefused=True, HostRefused=True)
        same(route, retained, "Seat")
        before = retained["BeforeX"], retained["BeforeY"]
        require(before == (retained["AfterX"], retained["AfterY"])
                          and before != (route["X"], route["Y"]), error)
    elif suffix == "ClosedShortLane":
        launch = take("paid-launch-covered-claim", Seat=0, Dock=positive, Collector=positive,
                      Node=nonnegative, Remaining=positive, RemainingAfter=positive, Claimed=int,
                      GatherAccepted=False, Delivered=positive)
        require(launch["Remaining"] == launch["RemainingAfter"]
                          and launch["Node"] != launch["Claimed"] and launch["Dock"] != launch["Collector"], error)
    elif suffix == "CoveredRegion":
        expected = covered_region_expectations()
        require(type(expected) is dict and expected.keys() == {"schema", "retained", "compact"}
                and type(expected["schema"]) is int and expected["schema"] == 1, error)
        retained, compact = expected["retained"], expected["compact"]
        identity = {"Board", "Survey", "Seed", "DepositRows"}
        require(type(retained) is dict and retained.keys() == identity | {"Factions"}
                and type(compact) is dict and compact.keys() == identity | {"InLane", "Outside", "ApronLimit"}, error)
        for control in (retained, compact):
            require(type(control["DepositRows"]) is str
                    and re.fullmatch(r"[0-9A-F]{64}", control["DepositRows"])
                    and control["DepositRows"] != "0" * 64, error)
        require(retained["Factions"] == ["FarShore", "Custodians"]
                and retained["Seed"] != compact["Seed"] and retained["Survey"] != compact["Survey"]
                and retained["DepositRows"] != compact["DepositRows"], error)

        def frontage(value, fields):
            require(type(value) is dict and value.keys() == fields
                    and all(type(item) is int for item in value.values()), error)
            return value

        dock_fields = {"Region", "DockX", "DockY", "Heading"}
        in_lane = frontage(compact["InLane"], dock_fields | {"Node", "ShoalX", "ShoalY"})
        outside = frontage(compact["Outside"], dock_fields)
        apron_limit = compact["ApronLimit"]
        require(type(apron_limit) is int and all(nonnegative(front["Region"]) and nonnegative(front["Heading"])
                                                 for front in (in_lane, outside))
                and nonnegative(in_lane["Node"])
                and (in_lane["DockX"], in_lane["DockY"]) != (outside["DockX"], outside["DockY"]), error)

        def from_control(control, name, **facts):
            row = take(name, Seed=control["Seed"], DepositRows=control["DepositRows"], **facts)
            require(row["Board"] == control["Board"] and row["Survey"] == control["Survey"]
                    and type(control["Survey"]) is int and positive(control["Seed"]), error)
            return row

        def shore_regions(value):
            return type(value) is list and all(
                type(row) is dict and row.keys() == {"Region", "Covered", "Usable"}
                and nonnegative(row["Region"]) and nonnegative(row["Covered"])
                and type(row["Usable"]) is bool for row in value)

        known_regions = None
        for seat, faction in enumerate(retained["Factions"]):
            area = from_control(retained, f"covered-region-seat-{seat}",
                                Seat=seat, Faction=faction, Regions=shore_regions)
            regions = area["Regions"]
            ids = [row["Region"] for row in regions]
            require(ids == sorted(set(ids)) and ids[:2] == [0, 1]
                    and (known_regions is None or ids == known_regions), error)
            require(any(row["Covered"] > 0 and not row["Usable"] for row in regions[:2]), error)
            known_regions = ids

        def refused(seat):
            row = from_control(compact, f"covered-region-illegal-seat-{seat}", Seat=seat, **in_lane,
                               InLane=True, Open=True, Covered=True, Service=True, Work=True, Fits=False,
                               Launch=True, Apron=int, ApronLimit=apron_limit)
            require(row["Apron"] > apron_limit, error)
            return row["Apron"]

        require(refused(1) == refused(0), error)
        lawful = from_control(compact, "covered-region-valid-outside", Seat=1, **outside,
                              InLane=False, Service=True, Work=True, Fits=True, Launch=True,
                              Apron=int, ApronLimit=apron_limit)
        require(lawful["Apron"] <= apron_limit, error)
    elif suffix == "ShortHaulHiddenDeparture":
        def departure(name, known):
            return take(name, Seat=0, Node=nonnegative, Dock=positive, Ferry=positive, StockDebit=positive,
                        KnownBefore=known, KnownAfter=known, BlocksSource=not known, UsesNormalStop=not known,
                        StopX=int, StopY=int)

        hidden = departure("hidden-paid-departure", False)
        disclosed = departure("disclosed-paid-departure", True)
        same(hidden, disclosed, "Seat", "Node", "Dock", "StockDebit")
        require((hidden["StopX"], hidden["StopY"]) != (disclosed["StopX"], disclosed["StopY"]), error)
    elif suffix in {"ShortHaul", "ShortHaulStaged"}:
        staged = suffix == "ShortHaulStaged"
        face_fields = dict(Seat=0, Worker=positive, Shoal=nonnegative, X=int, Y=int, FaceX=int, FaceY=int)
        if staged:
            placement = take("staged-side-face", **face_fields, Found=False, BeforeX=int, BeforeY=int,
                             AfterFoundX=int, AfterFoundY=int)
            refused = placement["BeforeX"], placement["BeforeY"]
            require(refused == (placement["AfterFoundX"], placement["AfterFoundY"]), error)
        else:
            placement = take("ordinary-side-face", **face_fields, District=nonnegative, RearPlacable=False,
                             RearX=int, RearY=int)
            refused = placement["RearX"], placement["RearY"]
        face = placement["X"], placement["Y"]
        require(face == (placement["FaceX"], placement["FaceY"]) and face != refused, error)
        delivery = take("short-haul-delivery", Seat=0, Worker=positive, Shoal=nonnegative,
                        Ticket=positive, Held=positive, Collector=positive, Delivered=positive,
                        CreditBefore=positive, CreditAfter=positive, SurveyTick=positive,
                        Diversions=positive, Staged=staged)
        require(delivery["Held"] < delivery["SurveyTick"] <= delivery["Delivered"]
                          and delivery["CreditBefore"] < delivery["CreditAfter"]
                          and delivery["Worker"] != delivery["Collector"], error)
        same(placement, delivery, "Seat", "Worker", "Shoal")
    elif suffix in OFF_CHART_OPENINGS:
        seed, compact, seat, detached = OFF_CHART_OPENINGS[suffix]
        dock = take("off-chart-paid-dock", Seat=seat, Seed=seed, Compact=compact, Detached=detached,
                    Dock=positive, RemainingBuild=0, Tick=positive, WestPad=nonnegative, EastPad=nonnegative)
        pads = {"OffChart.Mainland68231.0": (34, 0), "OffChart.Mainland68231.1": (14, 34),
                "OffChart.Mainland0.1": (3, 36)}
        if suffix in pads:
            require((dock["WestPad"], dock["EastPad"]) == pads[suffix], error)
    elif suffix == "AlternateFerryPickup":
        identity = dict(Seat=0, Ferry=positive, Passenger=positive)
        planned = take("hidden-loss-matching-orders", **identity, IntactPassenger=positive,
                       SameWalk=True, SameReport=True, CutClosed=True, IntactClosed=False)
        require(planned["Passenger"] == planned["IntactPassenger"]
                          and planned["Passenger"] != planned["Ferry"], error)
        require(position < len(observations), error)
        if observations[position][0] == "hidden-loss-held":
            held = take("hidden-loss-held", **identity, Tick=positive, RouteHeld=True)
            final = take("restored-local-boarding", **identity, Tick=positive, RestoreTick=positive, CutClosed=True)
            same(planned, held, "Seat", "Passenger", "Ferry")
            require(final["RestoreTick"] < held["Tick"] and final["RestoreTick"] < final["Tick"], error)
        else:
            final = take("uninterrupted-boarding", **identity, Tick=positive)
        same(planned, final, "Seat", "Passenger", "Ferry")
    elif suffix in {"CoastInvestment.0", "CoastInvestment.1"}:
        seat = int(suffix.rsplit(".", 1)[1])
        faction = ("FarShore", "Custodians")[seat]
        if seat == 0:
            boarding = take("investment-boarding", Seat=seat, Faction=faction, Dock=positive,
                            Passenger=positive, Ferry=positive, Ticket=positive, Paid=positive, Tick=positive)
        delivery = take("investment-delivery", Seat=seat, Faction=faction, Dock=positive, Skimmer=positive,
                        Node=nonnegative, Paid=positive, Launch=positive, Pickup=positive, Tick=positive,
                        Loaded=40, CargoAfter=0, Delivered=40, AlloyDelta=40)
        require(delivery["Paid"] < delivery["Launch"] < delivery["Pickup"] < delivery["Tick"]
                          and delivery["Dock"] != delivery["Skimmer"], error)
        if seat == 0:
            same(boarding, delivery, "Seat", "Dock", "Faction")
            require(boarding["Paid"] < boarding["Tick"] < delivery["Tick"]
                              and len({boarding["Ferry"], boarding["Passenger"], delivery["Dock"],
                                       delivery["Skimmer"]}) == 4, error)
    elif selector == DETACHED_RAMP:
        # The simulator and fixture own the exact actors and coordinates.
        # Here the one view must join distinct actors, targets and route results
        # on the tracked public start.
        start = detached_ramp_inputs()
        require(type(start) is dict and start.keys() == {"Seed", "Draw"}
                and nonnegative(start["Seed"]) and nonnegative(start["Draw"]), error)
        ramp = take("detached-ramp", Seed=start["Seed"], Draw=start["Draw"], Seat=lambda seat: seat in (0, 1)
                    and type(seat) is int,
                    Worker=positive, WorkerX=int, WorkerY=int, Patrol=positive, PatrolX=int, PatrolY=int,
                    FaceX=int, FaceY=int, LipX=int, LipY=int, DetachedX=int, DetachedY=int,
                    Positive="Found", Negative="Unreachable")
        points = {(ramp[name + "X"], ramp[name + "Y"]) for name in ("Worker", "Patrol", "Face", "Lip", "Detached")}
        require(ramp["Worker"] != ramp["Patrol"] and len(points) == 5, error)
    else:
        require(False, error)

    require(position == len(observations), error)


def focus_transport_facts():
    p = positive_int
    return {
        "CommandHistory/paid-completion-and-destruction": dict(
            Tick=p, CompletionTick=p, Completed="Completed", Destroyed="Destroyed",
            Worker=p, Producer=p, CompletedTicket=p, DestroyedTicket=p),
        "MixedPeers/paired-controller-cut": dict(
            BeforeTick=p, Tick=p, Controllers=p, Attacks=p, ExpectedWinner=p, Winner=p),
        "MixedPeers/solo-explicit-step": dict(
            BeforeTick=p, Tick=p, Controllers=1, Paused=True, StepPending=False),
        **{f"RemappedPaidOrders/payer-{seat}": dict(
            Payer=seat, Ally=2-seat, Tick=1, InitialStock=p, PaidStock=nonnegative_int, Price=p,
            InputCount=5, InPlay=False) for seat in (0, 2)},
        "StateRecovery/newer-private-report": dict(BeforeTick=p, Tick=p, BeforeAudience=p, Audience=p),
        "StateRecovery/ScoutSightings": dict(BeforeTick=p, Tick=p, Scout=p, BeforeSighting=p, AfterSighting=p),
        "SightShot/natural": dict(Tick=p, LaunchTick=p, Shooter=p, Target=-1),
        "SightShot/downhill": dict(Tick=p, LaunchTick=p, ImpactTick=p, Damage=p, Source=-1),
        **{f"SightShot/hold-seat-{seat}": dict(
            Tick=p, LaunchTick=p, HeldSeat=seat, Shooter=p, Target=-1, Retained=True) for seat in (0, 1)},
        "SightShot/retreat-and-return": dict(Tick=p, LaunchTick=p, Retained=False),
        "SightShot/paused-tune": dict(Tick=p, LaunchTick=p, Retained=False, Paused=True),
        "ReceiptGapControl": dict(Tick=1, Events=p, EventSerial=p),
        "LostTerminal": dict(Tick=1, Sent=0, Received=-1, SentEvents=p, ReceivedEvents=0),
        "ReportChange/DelayedFrames": dict(Tick=p, DelayTicks=p, Commands=p, Operations=p),
    }


def focus_volley_facts():
    p = positive_int
    return {
        "PlannedVolley": dict(BeforeTick=p, Tick=p, Paused=False, KeepAlloy=20, KeepRare=10,
                              Held="Hold", Launches=1, Shooter=p, Target=-1),
        "BoundedWriter": dict(OpeningTick=0, Tick=2701, Winner=1, OpeningStock=p, Stock=p),
        "SingleVolley": dict(Tick=1, Events=p, IsPublished=True, Closed=True, CopyDelta=0),
        "ReliableVolley": dict(Tick=92, Winner=0, EventSerial=p, EffectsThrough=p, Delivered=p, Repairs=1),
        **{f"EventOverflow/{mode}": dict(Server=server, AuthorityTick=1, Launches=70, Tick=p, Winner=0,
                                        EventSerial=p, EffectsThrough=1, Retained=p)
           for mode, server in (("server", True), ("client", False))},
    }


def verify_focus_network(selector, observations, result):
    require(result and result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing or substituted opening assertion owner for {selector}")
    if selector == FOCUS_VOLLEY:
        fields = focus_volley_facts()
        rows = dict(zip(fields, probe_observations(observations, selector, *fields), strict=True))
        for name, row in rows.items():
            verify_probe_facts(row, selector, **fields[name])
        planned, bounded, _, reliable, server, client = rows.values()
        require(planned["Tick"] == planned["BeforeTick"] + 1 and bounded["Stock"] == bounded["OpeningStock"]
                and reliable["EventSerial"] == reliable["EffectsThrough"] + reliable["Delivered"]
                and all(row["Tick"] > row["AuthorityTick"]
                        and row["EventSerial"] == row["EffectsThrough"] + row["Retained"]
                        for row in (server, client)),
                "Changed Focus Volley transition")
        return {"children": list(fields)}
    name = FOCUS_OPENING_ASSERTIONS[selector]
    if selector == FOCUS_TRANSPORT:
        endings = CONTROL_MEMBERS[DEAD_POSITION]
        transport = focus_transport_facts()
        names = (*endings, name, *transport)
        rows = dict(zip(names, probe_observations(observations, selector, *names), strict=True))
        for member, fields in (endings | transport).items():
            verify_probe_facts(rows[member], selector, **fields)
        verify_focus_opening(selector, name, rows[name])
        verify_focus_transport_transitions(rows)
        return {"children": list(names)}
    row, = probe_observations(observations, selector, name)
    verify_focus_opening(selector, name, row)
    return {"children": [name]}


def verify_focus_transport_transitions(rows):
    job = rows["CommandHistory/paid-completion-and-destruction"]
    paired = rows["MixedPeers/paired-controller-cut"]
    solo = rows["MixedPeers/solo-explicit-step"]
    recovery = rows["StateRecovery/newer-private-report"]
    scout = rows["StateRecovery/ScoutSightings"]
    downhill = rows["SightShot/downhill"]
    paused = rows["SightShot/paused-tune"]
    gap = rows["ReceiptGapControl"]
    delay = rows["ReportChange/DelayedFrames"]
    require(job["Tick"] == job["CompletionTick"] + 1 and job["Worker"] != job["Producer"]
            and job["CompletedTicket"] != job["DestroyedTicket"] and paired["Winner"] == paired["ExpectedWinner"]
            and all(row["Tick"] == row["BeforeTick"] + 1 for row in (paired, solo, recovery))
            and recovery["Audience"] == recovery["BeforeAudience"]
            and scout["Tick"] == scout["BeforeTick"] and scout["BeforeSighting"] != scout["AfterSighting"]
            and downhill["LaunchTick"] < downhill["ImpactTick"] <= downhill["Tick"]
            and paused["Tick"] == paused["LaunchTick"]
            and 2 < gap["Events"] <= gap["EventSerial"]
            and delay["Tick"] == delay["DelayTicks"] + 1 and delay["Operations"] == delay["Commands"],
            "Changed Focus Transport transition")
    for seat in (0, 2):
        payer = rows[f"RemappedPaidOrders/payer-{seat}"]
        require(payer["InitialStock"] == payer["PaidStock"] + payer["Price"], "Changed remapped payment")
    for name in ("SightShot/natural", "SightShot/hold-seat-0", "SightShot/hold-seat-1", "SightShot/retreat-and-return"):
        shot = rows[name]
        require(shot["Tick"] > shot["LaunchTick"], "Focus Sight Shot never advanced past launch")


def verify_focus_opening(selector, name, row):
    if name == "OpeningDeadline":
        verify_probe_facts(row, selector, FrameMs=positive_int, StartupMs=positive_int,
                           Admissions=lambda values: type(values) is list and len(values) == 5
                           and all(got is wanted for got, wanted in zip(values, (True, False, True, False, False))),
                           FirstSurveyMs=positive_int, PreparationMs=29000, GuestSurveyMs=positive_int,
                           SplitElapsedMs=positive_int, SplitAccepted=True, SplitOverrun=False, Rejected=8)
        require(row["StartupMs"] > row["FrameMs"] and row["FirstSurveyMs"] == row["FrameMs"] + 1
                and row["GuestSurveyMs"] == row["StartupMs"] - 1
                and row["SplitElapsedMs"] == 2 * row["FrameMs"] - 2,
                "Opening deadlines no longer preserve independent budgets")
    else:
        verify_probe_facts(row, selector, WrongInvite="Invite rejected",
                           Unavailable="Could not find a playable opening. Choose another map or setup.",
                           Tag=8, Tail=-1, InvalidLobbies=3, Survey=positive_int, Seats=list,
                           LateRefused=True, LateStatus="Match disconnected. Invalid data or missing combat events.",
                           ReportRetained=True)
        require(row["Survey"] < 1 << 64 and len(row["Seats"]) == 2, "Changed opening survey or seat count")
        for seat, (view, own, rival) in enumerate(zip(row["Seats"], ("FarShore", "Custodians"),
                                                       ("Custodians", "FarShore"), strict=True)):
            require(type(view) is dict, "Invalid opening seat evidence")
            verify_probe_facts(view, selector, Seat=seat, Tick=0, Own=own, Rival=rival, Survey=row["Survey"],
                               WorksEnabled=False, OwnHome=nonnegative_int, RivalHome=-1)


def probe_observations(observations, selector, *names):
    require([name for name, _ in observations] == list(names) and len(set(names)) == len(names),
                      f"Missing, repeated or substituted observations for {selector}")
    return [facts for _, facts in observations]


def verify_projectile_openings(selector, observations, result):
    # Only the four fresh Ready transitions count. The flight edits,
    # archive validation and seek controls are outside these intervals.
    names = ("projectile-wide-initial", "projectile-wide-maximum",
             "projectile-wide-fence", "projectile-compact-maximum")
    rows = probe_observations(observations, selector, *names)
    reason = "Missing or changed live projectile opening"
    require(result is not None and result.get("CaseId") == selector and result.get("Passed") is True
            and result.get("Complete") is True and result.get("SpanCount") == result.get("LiveTicks") == len(names)
            and len(result.get("Spans", ())) == len(names), reason)
    for index, (name, row, span) in enumerate(zip(names, rows, result["Spans"], strict=True)):
        verify_probe_facts(row, name, Compact=index == 3, Speed=positive_int, Started=0, Ended=1)
        verify_probe_facts(span, name, Name=name, LiveTicks=1, HeldSteps=0, ActorRows=positive_int, LiveUs=positive_int,
                           AcceptedOrders=2, RejectedOrders=0)
    initial, maximum, fence, compact = (row["Speed"] for row in rows)
    require(initial == fence < maximum == compact, reason)
    return {"observations": len(names)}


def verify_compact_crossing(selector, observations, result):
    # The first fit and the retained playable crossing have distinct assignments.
    # Keep the original selection failure visible even when both paid journeys pass.
    first, escrow, west, east = probe_observations(observations, selector, *CROSSING_RESULTS)
    verify_probe_facts(first, selector, Requested=0, Assigned=0, Retained=32, Accepted=True,
                       PriorLanes=[2, 2], Prospects=[-1, -1], Valid=False)
    verify_probe_facts(escrow, selector, Draw=first["Retained"], Patrol=positive_int, Held=positive_int,
                       Resumed=positive_int, Tick=positive_int, TowerX=int, TowerY=int)
    reason = "Changed selected crossing or unproved paid journey"
    end = escrow["Tick"]
    require(result.get("Passed") is True and result.get("CaseId") == selector and
            (not result["Complete"] or end == result["LiveTicks"]), reason)
    for seat, row in enumerate((west, east)):
        verify_probe_facts(row, selector, Seat=seat, Loaded=positive_int, Paid=positive_int, Credit=positive_int,
                           Delivered=positive_int, Seated=positive_int, Built=positive_int, Alloy=(50, 36)[seat],
                           Downhill=positive_int, Bonus=positive_int, Arrivals=list)
        require(row["Loaded"] < row["Paid"] <= row["Seated"] < row["Built"] <= end
                and row["Credit"] < row["Delivered"] and row["Downhill"] <= end
                and len(row["Arrivals"]) == 3 and all(positive_int(tick) and tick <= end for tick in row["Arrivals"]),
                reason)
    require(east["Paid"] <= escrow["Held"] < escrow["Resumed"] == east["Seated"], reason)
    return dict(children=list(CROSSING_RESULTS))


def verify_probe_facts(facts, selector, **expected):
    require(facts.keys() == expected.keys(), f"Wrong observation fields for {selector}")
    for key, check in expected.items():
        value = facts[key]
        if isinstance(check, type):
            valid = type(value) is check
        elif callable(check):
            valid = check(value)
        else:
            valid = type(value) is type(check) and value == check
        require(valid, f"Invalid {key} observation for {selector}")


def positive_int(value):
    return type(value) is int and value > 0


def nonnegative_int(value):
    return type(value) is int and value >= 0


def verify_focus_supply(selector, names, observations):
    rows = probe_observations(observations, selector, *names)
    for name, row in zip(names, rows, strict=True):
        method, *arm = name.split("/")
        match method:
            case "ContestedSupply":
                verify_probe_facts(row, name, Winner=lambda x: type(x) is int and x in (1, 2),
                                   Raw=1, OtherRaw=0, Remaining=0, FirstCredit=0, SecondCredit=0, Replay=True)
                first, delay = map(int, arm[0].split("-")[1::2])
                require(not delay or row["Winner"] == first, f"Late worker won {name}")
            case "JobClaims":
                verify_probe_facts(row, name, Tickets=list, HeldTicket=positive_int, NewTicket=positive_int,
                                   PeerTickets=0, Remnant=0, Refund=0, RareSpent=nonnegative_int, Premium=nonnegative_int)
                ids = row["Tickets"]
                require(len(ids) == 3 and all(positive_int(x) for x in ids) and len(set(ids)) == 3
                        and row["HeldTicket"] == ids[-1] and row["NewTicket"] not in ids
                        and row["RareSpent"] == row["Premium"], f"Changed job identity or payment for {name}")
            case "DelegatedSupply":
                verify_probe_facts(row, name, DeliveredRare=positive_int, StockGain=positive_int, Load=positive_int,
                                   Extracted=positive_int, Duty="Off", Reopened=True)
                require(row["DeliveredRare"] == row["StockGain"] == row["Load"] == row["Extracted"],
                        f"Changed post-closure delivery or stock for {name}")
            case "WorkLanes":
                verify_probe_facts(row, name, Recruit=positive_int, Faces=positive_int, Capacity=positive_int,
                                   Standby="Unsafe", Survey=nonnegative_int, Observed=False,
                                   Paid=positive_int, Quote=positive_int, Active=0)
                require(row["Paid"] == row["Quote"] and row["Faces"] == row["Capacity"],
                        f"Changed recruit payment or occupied faces for {name}")
            case "ContestedDelivery":
                allied = arm == ["allied-grant"]
                verify_probe_facts(row, name, Hostile=not allied, Grant=allied, Debit=positive_int, Quote=positive_int,
                                   Raw=positive_int, Rate=positive_int, Paid=positive_int, Stock=positive_int,
                                   Fraction=nonnegative_int, RivalPaid=0, Unloaded=True, Replay=True)
                paid, change = divmod(row["Raw"] * row["Rate"], 100)
                require(row["Paid"] == row["Stock"] == paid and row["Fraction"] == change
                        and row["Debit"] == row["Quote"], f"Changed lawful contested delivery for {name}")
            case "SupplyProof":
                if arm == ["direct-and-ordinary"]:
                    verify_probe_facts(row, name, Held=True, Standby="Unsafe", Preserved=39,
                                       DirectPaid=52, DirectFraction=65, OrdinaryPaid=0)
                else:
                    verify_probe_facts(row, name, WestRaw=139, EastRaw=0, WestPaid=140, WestFraction=30,
                                       EastPaid=52, EastFraction=65, Rare=7, RareFraction=25,
                                       PrivateAdmissionRefused=True)
            case "HiddenOre":
                verify_probe_facts(row, name, SamePacket=True, Stolen=positive_int, Original=positive_int,
                                   Untouched=positive_int, Resurveyed=nonnegative_int,
                                   BeforeTick=nonnegative_int, AfterTick=positive_int)
                require(row["Untouched"] == row["Original"] and row["Resurveyed"] == row["Original"] - row["Stolen"]
                        and row["AfterTick"] > row["BeforeTick"], f"Changed legally resurveyed reserve for {name}")
            case "ResourceKnowledgeChecks":
                if arm == ["hidden-rival-twins"]:
                    verify_probe_facts(row, name, First=nonnegative_int, Second=nonnegative_int,
                                       ProposalsSame=True, OpeningSame=True, RevealedDifference=True)
                    require(row["First"] != row["Second"], "Hidden rival opening control used identical assignments")
                else:
                    verify_probe_facts(row, name, HiddenSame=True, QueuedSame=True, Full=1, Empty=0,
                                       Before=nonnegative_int, After=positive_int)
                    require(row["Before"] < row["After"], "Hidden depletion control has a stale resurvey")
            case "MagazineChecks":
                verify_probe_facts(row, name, Orders=2, First=positive_int, Second=positive_int,
                                   Loaded=positive_int, Debit=positive_int, Quote=positive_int, Claims=2)
                require(row["First"] == row["Second"] == row["Loaded"] and row["Debit"] == 2 * row["Quote"],
                        f"Changed parallel paid ammunition for {name}")
            case "ResourceOrderParity":
                seen = True if arm[-1] == "seat-2" else None
                verify_probe_facts(row, name, Owned=True, Refusals=3, WorkerQueued=1, IndustrialQueued=1,
                                   WitnessedWorker=seen, WitnessedIndustrial=seen)
            case _:
                raise ValueError(f"Unknown supply or knowledge observation {name}")
    if selector == FOCUS_SUPPLY_PREFIX + "ContestedSupply":
        require(rows[0]["Winner"] == rows[1]["Winner"], "Order of simultaneous arrival changed the winner")


def verify_opponent_plan(row, name, arm, seat):
    if arm.startswith("force-"):
        _, force, _, style = arm.split("-")
        force, style = int(force), int(style)
        verify_probe_facts(row, name, Seat=seat, Force=force, Style=style,
                           Home=FOCUS_OPPONENT_PLANS[force][style], Yard=0, Attacks=0)
    elif arm == "hidden-start-twin":
        verify_probe_facts(row, name, Seat=seat, SameReports=True, SameOrders=True, Home=nonnegative_int, Yard=nonnegative_int)
    elif arm == "same-vs-distinct-observers":
        verify_probe_facts(row, name, Seat=seat, SameReports=True,
                           RepeatHome=4, RepeatYard=0, DistinctHome=6, DistinctYard=6)
    else:
        verify_probe_facts(row, name, Seat=seat, Home=4, Yard=0)


def verify_passage_geometry(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True
            and result.get("Complete") is False and result.get("Reason") == "no-gameplay-boundary"
            and all(type(result.get(key)) is int and result[key] == 0 for key in ("SpanCount", "LiveTicks", "LiveUs"))
            and not result.get("Spans"), f"Missing or incorrectly timed original check for {selector}")
    if selector == PASSAGE_COVERAGE:
        probe_observations(observations, selector)
        return {}
    row, = probe_observations(observations, selector, "PassageGeometry")
    seed, compact, stamp, first, end = PASSAGE_GEOMETRY[selector]
    verify_probe_facts(row, selector, Seed=seed, Compact=compact, Survey=stamp,
                       First=first, End=end, Spans=list, Tested=nonnegative_int, SkewArms=nonnegative_int,
                       Footing=seed == 3 and not compact and first <= 19 < end, Incomplete=list)
    for field in ("Spans", "Incomplete"):
        values = row[field]
        require(all(type(i) is int and first <= i < end for i in values)
                and values == sorted(set(values)), f"Missing, repeated or foreign {field} for {selector}")
    require(row["Tested"] == len(row["Spans"]) and set(row["Incomplete"]) <= set(row["Spans"])
            and row["SkewArms"] <= 2 * row["Tested"] and row["SkewArms"] % 2 == 0,
            f"Missing or substituted geometry predicates for {selector}")
    # The executable checks local closure for every tested index. A bounded
    # whole-route search can stay incomplete even with a proven local closure.
    return dict(passageGeometry=row)


def verify_passage_corpus(jobs, geometry):
    owner = FOCUS_PASSAGE.split(".", 1)[1]
    prefix = FOCUS_PASSAGE + "."
    selected = [job for job in jobs if job["key"].startswith(prefix) or job.get("owner") == owner]
    require(len(selected) == len(PASSAGE_TICKETS) and {job["key"] for job in selected} == PASSAGE_TICKETS
            and all(job.get("owner") == owner for job in selected)
            and geometry.keys() == PASSAGE_GEOMETRY.keys(),
            "Missing, repeated or substituted original passage case")
    for seed, compact, stamp, total, public, tested, skew in PASSAGE_SURVEYS:
        rows = [row for row in geometry.values() if row["Survey"] == stamp]
        included = [i for row in rows for i in row["Spans"]]
        require(len(included) == len(set(included)) == tested
                and set(range(public)) <= set(included) <= set(range(total))
                and sum(row["SkewArms"] for row in rows) == skew
                and sum(row["Footing"] for row in rows) == (seed == 3 and not compact),
                f"Missing, repeated or substituted physical passage assertions on {stamp}")


def verify_focus_passage(row, name, arm, seat):
    if arm == "hidden-closure":
        verify_probe_facts(row, name, Seat=seat, Span=nonnegative_int, Physical=False, Advertised=True,
                           SamePath=True, Scout=positive_int, OwnerOpen=False, PeerOpen=True)
    elif arm == "threat-alternate":
        verify_probe_facts(row, name, Seat=seat, Entry=28, Backup=27, Hazard=10, Held=True, Resumed=True)
    elif arm == "paid-return-false":
        verify_probe_facts(row, name, Seat=seat, Span=nonnegative_int, Cargo=7, Held=True, Reason="Unsafe", Unpaid=True)
    else:
        verify_probe_facts(row, name, Seat=seat, Span=nonnegative_int, Receiver=positive_int, Cargo=0, Load=7,
                           Draw=nonnegative_int if seat else 0, Credited=positive_int, Delivered=positive_int,
                           Released=nonnegative_int, Crossed=True, Started=nonnegative_int, Ended=positive_int)
        require(row["Load"] + row["Draw"] == row["Credited"] == row["Delivered"] and row["Released"] == row["Draw"],
                f"Wrong physical delivery or rack credit for {name}")
        return [(name, row["Ended"] - row["Started"], 0, 0, 0)]
    return []


def verify_focus_deck_work(row, name, arm):
    if arm.startswith("CommissionReach-"):
        skew = arm.endswith("-true")
        verify_probe_facts(row, name, Span=nonnegative_int, Skew=skew, Near=int, Far=int, PeerFar=int,
                           Paid=positive_int, Quote=positive_int, ExtraDebit=0, Concealed=True, Discovered=True,
                           Started=nonnegative_int, Ended=positive_int)
        require((row["Near"] != row["Far"]) == skew and row["Far"] == row["PeerFar"]
                and row["Paid"] == row["Quote"] and row["Ended"] - row["Started"] == 30,
                f"Invalid landing, payment or commission clock for {name}")
        return [(name, 30, 0, 2, 5)]
    if arm == "SurveyedDeckWork":
        verify_probe_facts(row, name, Span=nonnegative_int, Started=nonnegative_int, Ended=positive_int,
                           OldReportClosed=True, Reopened=True, Casualty=True, Held=positive_int, Total=positive_int,
                           ExtraDebit=0, Support=int, ExpectedSupport=int)
        require(row["Held"] == row["Total"] and row["Support"] == row["ExpectedSupport"],
                f"Held work advanced or altered supported deck for {name}")
        return [(name, row["Ended"] - row["Started"], 0, 2, 1)]
    verify_probe_facts(row, name, Warning=30, WarningTicks=55, Retired=1, SafeCargo=7,
                       PrivateCut=False, Intact=True, SamePrivate=True, Scouted=True, BothOpen=True,
                       WestPaid=60, EastPaid=80, RepairTicks=positive_int, FieldTicks=positive_int,
                       FieldOpen=True, FieldDebit=240)
    require(row["RepairTicks"] > 60 and row["FieldTicks"] > 240, f"Missing completed repair or field relay for {name}")
    states = ((55, 1, 3, 7), (55, 0, 1, 0), (55, 0, 0, 0),
              (row["RepairTicks"], 0, 5, 1), (row["FieldTicks"], 0, 4, 1))
    return [(f"{name}/{arm}", *state) for arm, state in zip(FOCUS_COLLAPSE_ARMS, states, strict=True)]


def verify_focus_engineering(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing executable RidgeFocus result for {selector}")
    names = FOCUS_ENGINEERING_OUTCOMES[selector]
    rows = probe_observations(observations, selector, *names)
    expected = []
    for name, row in zip(names, rows, strict=True):
        family, branch, *rest = name.split("/")
        if family == "EngineeringChecks":
            expected.extend(verify_focus_deck_work(row, name, branch))
            continue
        seat = int((rest[0] if rest else branch).removeprefix("seat-"))
        if family == "OpponentDecisions":
            verify_opponent_plan(row, name, branch, seat)
        elif family == "PassageChecks":
            expected.extend(verify_focus_passage(row, name, branch, seat))
        elif family == "AIEngineeringChecks":
            verify_probe_facts(row, name, Seat=seat, Primary=nonnegative_int, HiddenSpan=nonnegative_int,
                               Hidden=True, Observed=True, SameReports=True, Debit=80 if seat else 60,
                               Quote=30 if seat else 60, Builder=positive_int, AtApproach=True,
                               Reopened=True, Started=nonnegative_int, Ended=positive_int)
            ticks = row["Ended"] - row["Started"]
            require(ticks > row["Quote"] and row["Primary"] != row["HiddenSpan"], f"Wrong paid approach for {name}")
            expected.append((name, ticks, 0, None, None))
        else:
            fog = branch == "fog-on"
            verify_probe_facts(row, name, Seat=seat, Fog=fog, Entry=nonnegative_int, Backup=nonnegative_int,
                               Warned=3 if fog else 0, Crossed=2, Detached=True, Ended=positive_int,
                               Started=nonnegative_int, Arrived=True, Reopened=True)
            require(row["Entry"] != row["Backup"], f"Mixed detour used the same deck for {name}")
            expected.append((name, row["Ended"] - row["Started"], 0, 9 if fog else 7, 0))

    measured = result.get("Spans", ())
    require(result.get("SpanCount") == len(expected)
            and [span.get("Name") for span in measured] == [name for name, *_ in expected]
            and result.get("Complete") is bool(expected) and result.get("LiveTicks") == sum(row[1] for row in expected),
            f"Missing, repeated or substituted RidgeFocus span for {selector}")
    for span, (name, ticks, held, accepted, rejected) in zip(measured, expected, strict=True):
        require(ticks > 0, f"Missing actual transition ticks for {name}")
        verify_probe_facts(span, name, Name=name, LiveTicks=ticks, HeldSteps=held, ActorRows=positive_int,
                           LiveUs=positive_int, AcceptedOrders=positive_int if accepted is None else accepted,
                           RejectedOrders=nonnegative_int if rejected is None else rejected)
    return {"children": list(FOCUS_ENGINEERING_COUPLED[selector])} if selector in FOCUS_ENGINEERING_COUPLED else {
        "observations": len(rows)}


# Keep the original executable assertions authoritative. Match the actual
# control identities in invocation order and attribute only distinct live spans.
DEAD_POSITION = "RIDGE_SCENARIOS.NetworkChecks.DeadPosition"
DECISION_ORDER = "RIDGE_ROLES.DuelChecks.DecisionOrder"
IMPACT_PILOT = "IMPACT_PILOT.DuelChecks.ImpactPilot"


CONTROLLER = "CONTROLLER_INPUTS.DuelChecks.ControllerInputs"
PUBLICATION = "WORLD_PUBLICATION.DuelChecks.WorldPublication"
WOODLAND = "TACTICS.DuelChecks.Woodland"
DETECTOR = "TACTICS.DuelChecks.DetectorService"
BROKEN_SUPPLY = "TACTICS.DuelChecks.BrokenSupply"
OUTPOST_CASE = "OUTPOST.DuelChecks.OutpostChecks"
SPATIAL_CASE = "SPATIAL_RANGES.SpatialRangeChecks.Run"
FRONTIER_ROUTES = "FRONTIER.DuelChecks.FrontierRoutes"
# Ordered logical coverage. The joined construction member independently
# validates both actual Ridge observations and represents one frozen case.
NATIVE_NETWORK_CONTROLS = {
    **{selector: {name: frontier_pair_arguments(fog, funded=funded)
                  for name, fog in zip(frontier_pair_names(funded), (True, False), strict=True)}
       for selector, funded in ((FRONTIER_PAIR, False), (NATIVE_TRAIL, True))},
    NATIVE_SITING: {"native-ridge/joined-paid-construction": {}},
}


FOCUS_HOST_PREFIX = "RIDGE_FOCUS.NetworkChecks.Run."
FOCUS_HOST_MEMBERS = {
    FOCUS_HOST_PREFIX + family: names for family, names in {
        "PresetLimits": ("PresetLimits",),
        "Frontier": frontier_pair_names(False),
        "LiveCrossings": frontier_pair_names(True),
        "CoastHost": ("TransitSolo", "DockOrders/wide", "DockOrders/compact"),
        "RoleHost": ("RoleOrders/open", "RoleOrders/fog"),
        "RidgeRematch": ("RidgeRematch",),
        "FirstAdmission": ("FirstAdmission",),
        "StalledReader": ("StalledReader",),
    }.items()
}


def verify_focus_host_members(selector, observations, metric):
    require(metric and metric.get("CaseId") == selector and metric.get("Passed") is True
            and metric.get("Complete") is False and metric.get("Reason") == "no-gameplay-boundary"
            and all(type(metric.get(key)) is int and metric[key] == 0
                    for key in ("SpanCount", "LiveTicks", "LiveUs")) and not metric.get("Spans"),
            f"Missing Focus host completion or unexpected timing for {selector}")
    names = FOCUS_HOST_MEMBERS[selector]
    family = selector.removeprefix(FOCUS_HOST_PREFIX)
    if family in ("Frontier", "LiveCrossings"):
        return dict(verify_frontier_pair(selector, observations, funded=family == "LiveCrossings"),
                    children=list(names))
    rows = probe_observations(observations, selector, *names)
    first = rows[0]
    positive = positive_int
    board = lambda value: type(value) is str and re.fullmatch(r"[0-9A-F]{8}", value) is not None
    survey = lambda value: positive(value) and value < 1 << 64
    if family == "CoastHost":
        verify_probe_facts(first, selector, Tick=lambda value: positive(value) and value > 2, Solo=True,
                           GuardSpeedMmPerSecond=60_000, Board=board, Survey=survey)
        wide, compact = rows[1:]
        for pair in (wide, compact):
            verify_probe_facts(pair, selector, Tick=positive, Winner=1, PeerWinner=1, Board=board, Survey=survey)
        require(wide["Survey"] != compact["Survey"], "Coast Host reused a survey across its distinct dock worlds")
    elif family == "RoleHost":
        for fog, row in zip((False, True), rows, strict=True):
            winner = int(not fog)
            verify_probe_facts(row, selector, Tick=positive, Winner=winner, PeerWinner=winner,
                               Board=board, Survey=survey, Fog=fog, West="FarShore" if fog else "Custodians")
        require((first["Board"], first["Survey"]) == (rows[1]["Board"], rows[1]["Survey"]),
                "Role Host changed its public survey across fog modes")
    elif family == "PresetLimits":
        verify_probe_facts(first, selector, Tick=positive, PeerTick=positive, Winner=0, PeerWinner=0,
                           Settings=positive, Expected=board, Actual=first.get("Expected"),
                           Peer=first.get("Expected"))
    elif family == "FirstAdmission":
        verify_probe_facts(first, selector, Tick=positive, PeerTick=positive, Winner=1, PeerWinner=1, Health=110,
                           Reserves=lambda values: type(values) is list and len(values) == 2
                           and all(type(value) is int for value in values) and values == [10, 20])
    elif family == "StalledReader":
        verify_probe_facts(first, selector, Issued=positive, Tick=positive, PeerTick=first.get("Tick"),
                           Winner=1, PeerWinner=1, Guard=positive, Accepted=True)
        require(first["Tick"] >= first["Issued"] + 15, "Stalled reader did not allow the active Guard to advance")
    else:
        verify_probe_facts(first, selector, Solo=True, FrozenTick=positive, StepTick=positive, ConfigRevision=5,
                           Tick=positive, Winner=1)
        require(first["StepTick"] == first["FrozenTick"] + 1 and first["Tick"] >= first["StepTick"] + 2,
                "Rematch lost its single-step or live resume")
    return dict(children=list(names))


def verify_native_network_control(selector, observations, metric):
    if selector == FRONTIER_PAIR:
        require(metric and metric.get("CaseId") == selector and metric.get("Passed") is True
                and metric.get("Complete") is False and metric.get("Reason") == "no-gameplay-boundary"
                and all(type(metric.get(key)) is int and metric[key] == 0
                        for key in ("SpanCount", "LiveTicks", "LiveUs")) and not metric.get("Spans"),
                "Missing Frontier completion or unexpected native timing")
        claim = verify_frontier_pair(selector, observations)
    else:
        require(metric is None, "Unexpected timing for coupled native controls")
        if selector == NATIVE_TRAIL:
            claim = verify_frontier_pair(selector, observations, funded=True)
        else:
            require(selector == NATIVE_SITING, "Unknown native network control")
            verify_observations(RIDGE_NETWORK, observations, None)
            claim = {}
    return dict(claim, children=list(NATIVE_NETWORK_CONTROLS[selector]))


UNTIMED_DIRECT = ("AUDIENCE_PROJECTION.DuelChecks.AudienceProjection", "REPORT_DEMAND.NetworkChecks.ReportDemandChecks",
                  SPATIAL_CASE, "EVENT_BATCH.EventBatchChecks.Run", "ROSTER_SITES.DuelChecks.DeploymentLimits",
                  "RULE_SITING.DuelChecks.RuleSitingChecks", "SURVEY_STORAGE.DuelChecks.SurveyStorageChecks",
                  NATIVE_TRAIL, NATIVE_SITING)
DIRECT_CONTROLS = {name.partition(".")[0]: name for name in
                   (IMPACT_PILOT, CONTROLLER, PUBLICATION, OUTPOST_CASE, "ACTIVE_SCALE.DuelChecks.ActiveScaleChecks",
                    "ROSTER_AVAILABILITY.DuelChecks.DeploymentAvailability", *UNTIMED_DIRECT)}


def outpost_samples(rows):
    return isinstance(rows, list) and len(rows) == 3 and all(
        isinstance(row, dict) and row.keys() == {"Speed", "Started", "Ended"}
        and type(row["Speed"]) is int and row["Speed"] == speed
        and nonnegative_int(row["Started"]) and nonnegative_int(row["Ended"])
        and row["Started"] <= row["Ended"] for row, speed in zip(rows, (10, 37, 80)))


def observed_controls():
    # Record the arguments that distinguish each original call. The original
    # assertions still own behavior. Never re-execute game policy in the reader.
    ticks = dict(Started=nonnegative_int, Ended=nonnegative_int)
    crew = {"paged-scout-inputs": dict(Inputs=nonnegative_int),
            "ally-relay-and-command-join": dict(SeatCount=positive_int, Tick=nonnegative_int, InputCount=nonnegative_int),
            "changed-role-and-survey-reuse": dict(SeatCount=positive_int, Tick=nonnegative_int),
            "dense-observer-retry": dict(Seed=int, StartTick=nonnegative_int)}
    for name, reverse, workers, invert, failure in (
            ("dense-fallback", False, 2, True, True), ("normal-one-worker", False, 1, False, False),
            ("normal-failed-worker", False, 2, True, True), ("reverse-many-workers", True, positive_int, False, False),
            ("reverse-one-worker", True, 1, True, False)):
        crew[name] = dict(Reverse=reverse, Workers=workers, Invert=invert, Fail=failure,
                          SeatCount=positive_int, Picks=nonnegative_int, Opening=lambda s: type(s) is str and
                          re.fullmatch(r"[0-9A-F]{64}", s))
    bounds = dict(StartTick=nonnegative_int, EndTick=nonnegative_int)
    crew["patrol-decision-boundary-and-reacquisition"] = dict(
        PatrolDue=bool, PlanDue=bool, ForeignGuard=positive_int, **bounds)
    crew["scout-command-batches"] = dict(SeatCount=positive_int, Tick=nonnegative_int)
    replay = dict(Seats=positive_int, InputCount=nonnegative_int, **bounds)
    cursor = dict(Owner=nonnegative_int, Worker=positive_int, BeforeCursor=nonnegative_int, AfterCursor=nonnegative_int)
    publication = {
        "recorded-pose-changes": dict(Moved=nonnegative_int, **replay),
        "recorded-paid-scout-publication": dict(Owner=nonnegative_int, Scout=positive_int, **replay),
        "scout-jam-and-refit-publication": dict(Owner=nonnegative_int, Rival=nonnegative_int,
                                               Scout=positive_int, Jammer=positive_int, Tick=nonnegative_int),
        "recorded-owner-duty-detail": dict(Tick=nonnegative_int, **cursor),
        "queued-orders-and-paid-ticket": dict(Ticket=positive_int, **cursor),
        "evacuation-notice/2": dict(Actor=positive_int, SeatCount=positive_int, **bounds)}
    woodland, detector, frontier, outpost = {}, {}, {}, {}
    spatial = {f"spatial-ranges/{kind}-ammunition": dict(Ammunition=live, SeatCount=positive_int, Tick=nonnegative_int)
               for kind, live in (("empty", False), ("live", True))}
    for seat in (0, 1):
        for flank, side in enumerate(("frontal", "flank")):
            woodland[f"edge/bank-{seat}-{side}"] = dict(Bank=seat, Flank=bool(flank), Target=int, Gun=int, **ticks)
        for roof, cover in enumerate(("edge", "roof")):
            stamp = None if roof else nonnegative_int
            woodland[f"canopy-loss/bank-{seat}-{cover}"] = dict(Bank=seat, Roof=bool(roof), Feature=int, Scout=int,
                                                                 MemoryStarted=stamp, MemoryEnded=stamp, **ticks)
        woodland[f"relay/bank-{seat}"] = dict(Bank=seat, Relay=int, Attacker=int, **ticks)
        detector[f"forest/understory/seat-{seat}"] = dict(Seat=seat, Eye=int, Gun=int, Target=int, **ticks)
        detector[f"forest/patchy-continuous/seat-{seat}"] = dict(
            Seat=seat, Patchy=int, Continuous=int, First=int, Renewed=int, **ticks)
        for area in ("base", "expanded"):
            for economy in ("normal", "rich"):
                frontier[f"FrontierRoutes/seat-{seat}/{area}/{economy}"] = dict(
                    Seat=seat, Expanded=area == "expanded", Rich=economy == "rich", Board=str, **ticks)
        frontier[f"FrontierSurvey/{seat}"] = dict(Seat=seat, Relay=int, Depot=int, Tick=nonnegative_int)
        for name in ("threat-authorization", "engineering-eyes"):
            spatial[name + ("/shared" if seat else "/private")] = dict(Shared=bool(seat), SeatCount=positive_int,
                                                                       Tick=nonnegative_int)
        sample = dict(Seat=seat, Board=str)
        outpost[f"defeat/seat-{seat}"] = dict(ReportBytes=positive_int, **sample)
        outpost[f"doors/seat-{seat}"] = dict(Samples=outpost_samples, **sample)
        outpost[f"bank/seat-{seat}"] = dict(OriginalDepot=int, Replacement=int, Hauler=int, Tick=nonnegative_int, **sample)
        for chart in (("compact", "wide615") if seat == 0 else ("compact",)):
            outpost[f"berth/{chart}-seat-{seat}"] = dict(Draw=nonnegative_int, Samples=outpost_samples, **sample)
    for seat in (0, 1):
        woodland[f"paid-heavy-courier/seat-{seat}"] = dict(Seat=seat, Gun=int, Dispatch=int, **ticks)
        detector[f"detector/seat-{seat}"] = dict(Seat=seat, Recipe=f"detector-service-arm-{seat}", Eye=int,
                                                Emitter=int, Guard=int, Target=int, **ticks)
    supply = {f"depot-loss/seat-{seat}": dict(Seat=seat, Depot=int, Receiver=int, Worker=int, Heavy=int, **ticks)
              for seat in (0, 1)}
    situations = {
        "paid-worker-fork-cancel-and-step": dict(CutTick=1, CutCursor=3, ContinuedTick=2, ContinuedCursor=5,
                                                CancelledQueue=0, AdvancedQueue=positive_int, RecipeBuilds=2),
        "authored-gather-commission-and-refund": dict(Tick=2, RefundTick=1, NaturalStaged=False, AuthoredStaged=True,
                                                    PaidTicket=positive_int, RebookedTicket=positive_int),
        "three-seat-grant-and-step": dict(Seats=3, Tick=2, ForkTick=1, Builds=1, AllyControl=3, ThirdControl=4),
    }
    return {CONTROLLER: crew, PUBLICATION: publication, WOODLAND: woodland, DETECTOR: detector, BROKEN_SUPPLY: supply,
            FRONTIER_ROUTES: frontier, SPATIAL_CASE: spatial, OUTPOST_CASE: outpost,
            "SCENARIOS.Scenario.SituationChecks": situations}


ADMIN_TICKET = "ESTUARY.DuelChecks.RidgeAdminV2"
OPPONENT = "RIDGE_OPENINGS.DuelChecks.FactionOpponent"
CARE_TICKET = OPPONENT + ".FactionCare"
BLOCKADE_TICKET = OPPONENT + ".FactionBlockade"
LANDMARK = "RIDGE_ROLES.DuelChecks.LandmarkChecks"
FREIGHT_TICKET = LANDMARK + ".Live.FreightProfiles"
LIFT_TICKET = LANDMARK + ".Live.ConcurrentLiftRestoreCheck"


def admin_arguments():
    clock = dict(Started=nonnegative_int, Ended=nonnegative_int)
    volley = dict(LaunchTick=nonnegative_int, ImpactTick=nonnegative_int, Damage=int, FinalHealth=int, **clock)
    edits = {
        "RidgeOuterEdits/paired-vs-local": dict(SoloRevision=int, PairedRevision=int, Tick=int,
                                               SoloLimit=int, PairedLimit=int),
        "BuildingLimits": dict(Tick=int, ConfigRevision=int, PairedRevision=int, Job=int, QueueTicks=int,
                               PaidAlloy=int, Stock=int),
        "EstuarySettings": dict(Tick=int, EventSerial=int, EffectsThrough=int, CoastAlloy=int, CoastRare=int,
                                ShoalAlloy=int, FerryCapacity=int, CutterReach=int),
        "RidgePaidWork": dict(Producer=positive_int, Queued=int, QueueTicks=int, PaidAlloy=int, Stock=int,
                              Rare=int, **clock),
        "RidgeActiveTimers": dict(Worker=positive_int, Node=int, Delivered=int, Stock=int, Cargo=int, **clock),
        "RidgeActiveTimers/RidgeDepotTimer": dict(Builder=positive_int, Depot=positive_int, PaidAlloy=int,
                                                   BuildTotal=int, BuildTicks=int, Health=int, Maximum=int, **clock),
        "RidgeLastLoads": dict(Node=int, Stock=int, Delivered=int, Remaining=int, **clock,
                               Cargo=lambda row: isinstance(row, list) and len(row) == 2 and all(
                                   nonnegative_int(n) for n in row)),
        "RidgeSightAndFire": dict(Span=-1, **volley),
        "RidgeDeckSightAndFire": dict(Span=nonnegative_int, **volley),
        "RidgeHiddenShot": dict(Shooter=int, Target=int, Damage=int, DisclosedSource=-1, Serial=int, Tick=int, **clock),
    }
    care = {f"FactionCare/{side}/seat-{seat}": dict(Seat=seat, Side=side, Provider=positive_int,
                Patient=positive_int, Mode=lambda v: v in ("Recover", "Service"), Health=int, **clock)
            for seat in (0, 1) for side in ("Custodians", "FarShore")}
    block = {f"FactionBlockade/seat-{seat}": dict(Seat=seat, Depot=positive_int, Bailiff=positive_int, Target=int,
                Mode="Dislodge", BeforeX=int, BeforeY=int, AfterX=int, AfterY=int, **clock) for seat in (0, 1)}
    return {ADMIN_TICKET: edits, CARE_TICKET: care, BLOCKADE_TICKET: block}


def role_arguments():
    convoy = {
        "MixedConvoyTurn": dict(Truck=positive_int, Worker=positive_int, Tick=nonnegative_int),
        "ConvoyTangent": dict(Truck=positive_int, Worker=positive_int, Lane=int, AfterY=int, Tick=nonnegative_int),
        "ConvoyReversal": dict(Mover=positive_int, North=int, South=int, Tick=nonnegative_int),
    }
    specialist = {}
    fabrication = {}
    patrol = {}
    raid = {}
    reports = {
        "ResidentsAndPaidTicket": dict(WestCrew=positive_int, EastCrew=positive_int, WestPost=positive_int,
            EastPost=positive_int, Housed=2, Queued=1, RemainingHost=positive_int, Tick=nonnegative_int),
    }
    landmark = {
        f"FreightProfiles/{payload}/{mode}": dict(Payload=payload, Returning=returning, Lot=positive_int,
            Maximum=positive_int, Health=nonnegative_int, Started=nonnegative_int, Tick=positive_int)
        for payload in ("Workshop", "Radiator")
        for mode, returning in (("advance", False), ("return", True))
    }
    lift = {"ConcurrentLiftRestoreCheck": dict(Seats=2, Seat0ReverseTicks=positive_int,
             Seat1ReverseTicks=positive_int, SourceTick=nonnegative_int, RestoreTick=nonnegative_int)}
    for seat, (moving, parked) in enumerate((("Mover", "Worker"), ("Worker", "Mover"))):
        convoy[f"ConvoyTraffic/seat-{seat}"] = dict(Seat=seat, Moving=moving, Parked=parked,
            Seen=True, Tick=nonnegative_int)
        for kind in ("Procession", "Mover"):
            convoy[f"ConvoyPaid/seat-{seat}/{kind}"] = dict(Seat=seat, Kind=kind, Machine=positive_int,
                Tick=nonnegative_int)
            fabrication[f"FabricationBank/seat-{seat}/{kind}"] = dict(Seat=seat, Kind=kind, Producer=positive_int,
                Child=positive_int, Tick=nonnegative_int)
        for mode, cable in (("field", False), ("cable", True)):
            specialist[f"SpecialistBridge/seat-{seat}/{mode}"] = dict(Seat=seat, Cable=cable, Slot=nonnegative_int,
                Rig=positive_int, Stock=nonnegative_int, StartTick=nonnegative_int, WarningTick=positive_int,
                BreachTick=positive_int, WithdrewGun=bool, CasualtyTicks=nonnegative_int, Tick=positive_int)
        patrol[f"HomePatrol/seat-{seat}"] = dict(Seat=seat, Guard=positive_int, Raider=positive_int,
            FastTick=nonnegative_int, LinkedTick=nonnegative_int, SlowTick=nonnegative_int, MissedTick=nonnegative_int)
        reports[f"ForeignOrders/seat-{seat}"] = dict(Seat=seat, Faction=("Custodians", "FarShore")[seat],
            Base=positive_int, Worker=positive_int, Tick=nonnegative_int)
    patrol["PatrolWireAndPause"] = dict(Guard=positive_int, Raider=positive_int, Tick=17, Paused=True,
        ThinkTicks=90, PatrolInterval=90)
    patrol["PatrolWatch"] = dict(SlowTick=17, FastTick=17, ReversedTick=nonnegative_int)
    for west, east in (("FarShore", "Custodians"), ("Custodians", "FarShore")):
        for seat, faction in enumerate((west, east)):
            raid[f"RaidBank/{west}/seat-{seat}"] = dict(Seat=seat, West=west, Faction=faction, OldLab=positive_int,
                RaidTick=nonnegative_int, EndTick=nonnegative_int, Doctrine=nonnegative_int,
                DeliveredAfterRaid=int, RareAfterRaid=int)
    settings = {
        "HostedSettings": dict(Seats=2, Fields=positive_int, ConfigVersion=positive_int, Tick=nonnegative_int),
        "PausedSettings": dict(Actor=positive_int, Paused=True, Tick=nonnegative_int, ConfigRevision=nonnegative_int,
            Maximum=positive_int),
    }
    return {
        f"RIDGE_ROLES.DuelChecks.{owner}": members
        for owner, members in (
            ("ConvoyChecks", convoy), ("SpecialistBridges", specialist),
            ("FabricationChecks", fabrication), ("ReactionCadence", patrol), ("RaidRecovery", raid),
            ("FieldReports", reports), ("SpecialistSettings", settings),
        )
    } | {FREIGHT_TICKET: landmark, LIFT_TICKET: lift}


def siting_arguments():
    return {
        "ROSTER_AVAILABILITY.DuelChecks.DeploymentAvailability": {
            "OpeningFireSeparation": dict(Board=str, SightBoundary=positive_int, Range=positive_int),
            "CrewStandClearance": dict(Seat=nonnegative_int, Guard=positive_int, Worker=positive_int,
                                       RequiredGap=positive_int, BlockedBy=positive_int),
            "CrewCommitClearance": dict(Worker=positive_int, RivalHQ=positive_int, SeatCount=2),
            "OpeningTravelClearance": dict(Seats=positive_int, Workers=positive_int, Tick=nonnegative_int),
            "rotated-host-loaded-return": dict(Seat=nonnegative_int, Heading=nonnegative_int, Worker=positive_int,
                                               Deposit=nonnegative_int, Receiver=positive_int, Delivered=positive_int,
                                               Started=nonnegative_int, Ended=positive_int),
            "constrained-roster-ready-and-restore": dict(SeatCount=positive_int, Capacity=positive_int,
                                                         Tick=nonnegative_int, RestoredTick=nonnegative_int),
        },
        "ROSTER_SITES.DuelChecks.DeploymentLimits": {
            "ProposalPrivacy/paired-rival": dict(Viewer=0, Rival=1, SeatCount=2, Heading=nonnegative_int),
            "ProposalPrivacy/shared-sight-ally": dict(Viewer=0, Ally=1, SeatCount=4, Heading=nonnegative_int),
            "DeploymentLimits/live-ffa-audiences": dict(SeatCount=positive_int, Tick=2, ActiveMask=nonnegative_int,
                                                         Capacity=positive_int),
        },
        "RULE_SITING.DuelChecks.RuleSitingChecks": {
            "paired-foundation-and-field-bridge": dict(Slot=nonnegative_int, Builder=positive_int, SeatCount=2,
                                                        Tick=nonnegative_int),
            "lot-cancel-and-private-works": dict(Worker=positive_int, Claims=nonnegative_int, Tick=nonnegative_int),
            "RuleSitingInvestment": dict(Node=28, Survey=nonnegative_int, Tick=nonnegative_int),
        },
        "SITING.DuelChecks.WatchParity": {
            "OrdinaryRecording/default": dict(FromLobby=False, Faction="FarShore", Board=str, Requested=0,
                                               Assigned=nonnegative_int, Started=nonnegative_int, Ended=positive_int,
                                               Decisions=positive_int),
            "OrdinaryRecording/from-lobby": dict(FromLobby=True, Faction="Custodians", Board=str, Requested=positive_int,
                                                  Assigned=nonnegative_int, Started=nonnegative_int, Ended=positive_int,
                                                  Decisions=positive_int),
            "observer-parity/FarShore-wide": dict(Faction="FarShore", Compact=False, Board=str, WatchTick=positive_int,
                                                   ReferenceTick=positive_int, PairedReports=positive_int),
            "observer-parity/Custodians-compact": dict(Faction="Custodians", Compact=True, Board=str, WatchTick=positive_int,
                                                       ReferenceTick=positive_int, PairedReports=positive_int),
        },
        "SURVEY_STORAGE.DuelChecks.SurveyStorageChecks": {
            "PrivateDepositHistory/occupied-sibling": dict(Board=str, Draw=nonnegative_int, OriginalTick=nonnegative_int,
                                                            SiblingTick=positive_int, Sites=positive_int),
            "PrivateDepositHistory/watch-recorded-seek": dict(Start=nonnegative_int, End=positive_int,
                                                               Applied=nonnegative_int, RestoredTick=positive_int),
            "PrivateDepositHistory/solo-library-restore": dict(Solo=True, Tick=positive_int, Seat=0, Draw=nonnegative_int),
        },
    }


def recording_arguments():
    scenario = "SCENARIOS.DuelChecks."
    replay = dict(StartTick=nonnegative_int, EndTick=nonnegative_int, InputCount=nonnegative_int)
    blocked = dict(Turn=nonnegative_int, RestoredTick=nonnegative_int, Live=nonnegative_int, Replay=nonnegative_int)
    completed = dict(EndTick=nonnegative_int, Winner=int, CanResume=bool, CanWatch=bool)
    controller = dict(Speed=positive_int, Initial=nonnegative_int, Final=nonnegative_int,
                      Decisions=positive_int, ChangedWithoutOrders=positive_int, Canonical=positive_int,
                      Retained=positive_int, Blocks=positive_int, Fingerprint=str)
    pair = dict(Board=str, StartTick=0, FinalTick=positive_int, RecordedTick=positive_int,
                CheckpointCount=positive_int, InputCount=7, Fingerprint=str)
    return {
        scenario + "RecordingChecks": {
            "RecordingChecks": dict(CheckpointCount=positive_int, ControllerOrders=positive_int,
                                    ControllerDecisions=positive_int, ArchiveFingerprint=str,
                                    ForkWinner=int, LiveWinner=int, **replay)},
        scenario + "BlockedTurnWithoutWorks": {"BlockedTurnWithoutWorks": dict(WorksEnabled=False, **blocked)},
        scenario + "BlockedTurnStandard": {"BlockedTurnStandard": dict(WorksEnabled=True, **blocked)},
        scenario + "ControllerHistory": {f"ControllerHistory/{mode}": dict(controller, Speed=speed)
                                           for mode, speed in (("normal", 120000), ("wide-base", 120000),
                                                               ("slow-guard", 60000))},
        scenario + "BranchChecks": {
            "BranchChecks/solo-pending-step-continuation": dict(Original=nonnegative_int, Final=nonnegative_int,
                LastValid=nonnegative_int, Held=nonnegative_int, SealedInputs=nonnegative_int,
                FinalFingerprint=str),
            "BranchChecks/watch-practice-isolation": dict(Solo=True, Tick=nonnegative_int, Staged=bool,
                InputCount=nonnegative_int, Source=nonnegative_int)},
        scenario + "PausedRecording": {
            "PausedRecording/pause-tune-one-step-and-terminal": dict(Held=nonnegative_int,
                Pending=nonnegative_int, ConfigRevision=nonnegative_int, Stepped=nonnegative_int,
                Winner=int, EndTick=nonnegative_int, InputCount=nonnegative_int)},
        scenario + "MatchLibraryChecks": {
            "SurveySaves/wide-and-compact": dict(Seed=68231, Boards=list, EndTicks=list, Continued=list),
            "solo-pending-step-and-concede": dict(Saved=71, Continued=72,
                Winner=1, CanResume=False, CanWatch=True),
            "paired-finish": dict(completed, Solo=False, Winner=0, CanResume=False, CanWatch=True),
            "seat-only-finish": dict(completed, CanWatchAll=False, CanResume=False, CanWatch=True),
            "early-departure": dict(EndTick=nonnegative_int, InputCount=nonnegative_int,
                                   Winner=int, AllActiveSeatsReady=bool)},
        scenario + "MatchProfileChecks": {
            "ProfileGangway": dict(Ramp=int, Walked=int, Speed=positive_int, Live=nonnegative_int,
                                   Restored=nonnegative_int, Work=0),
            "profile-ai-branch": dict(FinalFingerprint=str, Physical=str, **replay),
            "rotated-founding-paid-queue-pending-step": dict(Heading=int, Ticket=positive_int,
                Held=nonnegative_int, Total=nonnegative_int, BeforePending=False,
                AfterTick=2, Paused=True, Physical=str, Profile=str)},
        scenario + "ReplayWatchChecks": {
            "seat-only-clip-and-pending-terminal": dict(ClipStart=nonnegative_int, ClipEnd=nonnegative_int,
                CanWatchAll=False, Held=nonnegative_int, Prior=nonnegative_int, TerminalTick=14, Winner=1, Applied=1),
            "ReplayWatchCues": dict(Launch=nonnegative_int, Perspectives=[-1, 0, 1], LaunchSerials=list,
                                   EndSerials=list, **replay)},
        scenario + "OpponentStateChecks": {
            "two-seat-controller-restore": dict(SeatCount=2, Live=nonnegative_int, Restored=nonnegative_int,
                Compared=positive_int, InputCount=nonnegative_int, RestoredInputs=nonnegative_int)},
        scenario + "MatchStorageChecks": {
            "unavailable-library-terminal-retention": dict(Attempted=True, Winner=1, TerminalTick=nonnegative_int,
                RecoveredSaveTick=nonnegative_int, LiveTick=nonnegative_int, FailedWrites=positive_int)},
        scenario + "CapacityDecisions": {
            "CapacityDecisions/watch-one-minute-and-resume": dict(Live=1800, Resumed=1800,
                Offset=960, RestoredTick=900, InputCount=positive_int,
                TailInputs=nonnegative_int, ArchiveBytes=positive_int, Quiet=positive_int,
                Issued=positive_int, FinalFingerprint=str)},
        scenario + "ScenarioScriptChecks": {
            "NestedSurveyCuts": dict(Board=str, Cuts=[dict(Tick=0, Applied=0), dict(Tick=0, Applied=1),
                                                       dict(Tick=1, Applied=2), dict(Tick=2, Applied=2)],
                                     StandardSpeed=positive_int,
                                     VariedSpeed=positive_int, InputCount=nonnegative_int),
            "RecordedAdmin": dict(Seat=nonnegative_int, Tick=2, SourceFog=True, EditedFog=False, Rejected=True),
            "paused-resume-and-intervention": dict(ResumedTick=5, InterruptedTick=2, PauseTick=2,
                                                  ResumeInputs=1, InterventionInputs=2),
            "production-paid-release": dict(ReleaseTick=positive_int, RepeatTick=positive_int,
                TrainTick=nonnegative_int, TrainAccepted=True, RefundTick=2, RefundAccepted=True),
            "selected-ai-fresh-replay-disabled": dict(FreshTick=181, RecordedTick=181, DisabledTick=181,
                FreshInputs=positive_int, RecordedInputs=positive_int, DisabledInputs=0,
                LastFreshDecisionTick=nonnegative_int)},
        scenario + "ScenarioCaseChecks": {
            "recorded-fresh-held-ai-341": dict(SourceTick=341, SourceSeed=890, RecordedTick=278,
                FreshTick=278, HeldTick=278, Recorded=str, Fresh=str, Held=str)},
        "RECORDED_PAIR.RecordedRounds": {
            "RecordedRounds/paired-default": dict(Seed=int, Winner=0, Loser=1, AlternativeWinner=1, **pair),
            "RecordedRounds/paired-rematch": dict(Seed=lambda value: value is None or type(value) is int,
                                                 Winner=1, Loser=0, AlternativeWinner=0, **pair)},
        "EVENT_BATCH.EventBatchChecks.Run": {
            "evacuation-events": dict(Host=positive_int, Tick=nonnegative_int, PendingDeadline=positive_int,
                                     ExpiredDeadline=nonnegative_int, RetainedBeforeDeadline=True, EmptyAtDeadline=True)},
    }


def recording_intervals():
    scenario = "SCENARIOS.DuelChecks."
    return {
        scenario + "RecordingChecks": {
            "RecordingChecks": ("recording-watch-suffix", "recording-first-fork", "recording-second-fork",
                                "recording-fork-withdrawal", "recording-live-continuation")},
        scenario + "ControllerHistory": {
            f"ControllerHistory/{mode}": tuple(
                branch for tick in range(900)
                for branch in (f"controller-{mode}-source-{tick}", f"controller-{mode}-continued-{tick}")
            ) + (f"controller-{mode}-unsealed",) for mode in ("normal", "wide-base", "slow-guard")},
        scenario + "MatchProfileChecks": {
            "ProfileGangway": ("profile-gangway-board", "profile-gangway-live", "profile-gangway-restored"),
            "profile-ai-branch": ("profile-ai-branch",)},
        scenario + "CapacityDecisions": {
            "CapacityDecisions/watch-one-minute-and-resume": ("capacity-decisions-live", "capacity-decisions-resumed")},
        scenario + "ScenarioScriptChecks": {
            "production-paid-release": ("script-paid-release", "script-paid-repeat"),
            "selected-ai-fresh-replay-disabled": ("script-fresh-selected-ai", "script-explicitly-disabled-ai")},
    }


RECORDING_INTERVALS = recording_intervals()


def control_intervals(selector, name):
    if selector == "ACTIVE_SCALE.DuelChecks.ActiveScaleChecks":
        return tuple(f"{name}/{part}-window" for part in ("first", "second", "restored"))
    if selector in RECORDING_INTERVALS:
        return RECORDING_INTERVALS[selector].get(name, ())
    if name == "rotated-host-loaded-return" or name.startswith("OrdinaryRecording/"):
        return (name,)
    if selector == ADMIN_TICKET:
        return () if name in ("RidgeOuterEdits/paired-vs-local", "BuildingLimits", "EstuarySettings") else (name,)
    if selector in (CARE_TICKET, BLOCKADE_TICKET):
        return (name,)
    if selector.startswith("RIDGE_ROLES.DuelChecks.") and selector != DECISION_ORDER:
        if selector.endswith((".ConvoyChecks", ".SpecialistBridges", ".FabricationChecks", ".RaidRecovery")):
            return () if name == "ConvoyTangent" else (name,)
        return (name,) if name == "ResidentsAndPaidTicket" else ()
    if selector == WOODLAND and name.startswith("canopy-loss/") and name.endswith("-edge"):
        return name, name + "/memory"
    if selector == OUTPOST_CASE and name.startswith(("doors/", "berth/")):
        return tuple(f"{name}/speed-{speed}" for speed in (10, 37, 80))
    if (selector in (WOODLAND, DETECTOR, BROKEN_SUPPLY) or
            name.startswith(("BridgeBidControl/", "PaidWorkerDelivery/", "paid-impact/", "FrontierRoutes/")) or
            name.endswith("/repair") or name in {"patrol-decision-boundary-and-reacquisition",
                                                 "recorded-pose-changes", "recorded-paid-scout-publication"}):
        return (name,)
    return ()


def storage_and_report_arguments():
    return {
        "ACTIVE_SCALE.DuelChecks.ActiveScaleChecks": {
            "full-ordered-movement-and-resume": dict(
                PerSeat=positive_int, Seats=2, Moving=positive_int, AcceptedMarches=positive_int,
                StartTick=nonnegative_int, Window=4, EndTick=positive_int, RestoredTick=positive_int,
                InputCount=positive_int, Staged=True),
        },
        "AUDIENCE_PROJECTION.DuelChecks.AudienceProjection": {
            "four-commit-ally-concede": dict(
                Seats=4, BeforeTick=1, AfterTick=1, BeforeCursor=positive_int, AfterCursor=positive_int,
                BeforeSight=3, AfterSight=1, AfterControl=1, HiddenAlly=True, HiddenRival=True),
        },
        "REPORT_DEMAND.NetworkChecks.ReportDemandChecks": {
            "ReceiptPublicationCut": dict(
                Seat=0, OpeningTick=nonnegative_int, TerminalTick=nonnegative_int,
                Winner=1, OpeningStock=positive_int, PaidStock=nonnegative_int, RefundStock=positive_int,
                Price=positive_int, Ticket=positive_int, PaidSequence=positive_int,
                CancelSequence=positive_int, TerminalSequence=positive_int, RemainingReceipts=0),
        },
        "SCENARIO_LIMITS.DuelChecks.ScenarioLimits": {
            "play-continues-after-detach": dict(
                Limit="entry", HeldInputs=21 * 49_878 + 1, SealedInput=0, SealedTick=0,
                EndTick=1, Detached=True),
        },
        "SCENARIO_LIMITS.DuelChecks.MatchStorageLimits": {
            "play-continues-after-detach": dict(
                Limit="byte", SealedInput=nonnegative_int, SealedTick=nonnegative_int,
                BeforeTick=positive_int, EndTick=positive_int, SavedTick=positive_int, SavedInputs=0, Detached=True),
        },
    }


def focus_arguments():
    def pair_of_crossing_counts(values):
        return type(values) is list and len(values) == 2 and all(
            positive_int(value) and value >= 2 for value in values)

    def multiple(values):
        return positive_int(values) and values > 1

    def admissions(rows):
        return type(rows) is list and len(rows) == 6 and all(
            type(row) is list and len(row) == 7
            and all(type(value) is int for value in row)
            and row[:2] == list(divmod(index, 3))
            and row[2] > 0 and row[3] > 0 and row[4] > 0
            and row[5] == row[4] + 1 and row[6] == 1
            for index, row in enumerate(rows))

    return {
        "RIDGE_SCENARIOS.DuelChecks.ShelterChecks": {
            "ShelterChecks/admission-and-reclaim": dict(
                Id=positive_int, Host=positive_int, Veteran=1, PairedResidents=1, RivalResidents=0,
                Cargo=3, Health=positive_int, PreviousHealth=positive_int, Evacuated=1, Delivered=0),
            "ShelterChecks/collapse": dict(
                BlockedResidents=2, HiddenBlockedExit=False, Evacuated=1, LostCrew=1, RivalLostCrew=0, Remaining=0),
            "ShelterChecks/ShelterFireChecks": dict(
                Impacts=[10, 8, 9, 10], Cargo=3, Evacuated=2, Delivered=0),
            "ShelterChecks/OpeningShelterChecks": dict(
                Code=str, StartingGuards=3, Admissions=admissions),
        },
        "RIDGE_SCENARIOS.DuelChecks.GridChecks": {
            "GridChecks/power-priority-and-pause": dict(
                Stock=810, Rare=80, PowerSupply=5, PowerDemand=4, ComputeDemand=3,
                PowerAfterLoss=3, StudyAfterLoss=0, QueueProgress=3),
            "GridChecks/wreck-recovery-and-salvage": dict(
                Wreck=35, RivalMovementWreck=False, Scrap=8, RawRemaining=27, Salvaged=0, StockGain=0),
            "GridChecks/reroute-to-receiving-yard": dict(
                StockGain=8, Salvaged=8, Delivered=0, AlloyFraction=0, Cargo=0),
        },
        "RIDGE_SCENARIOS.DuelChecks.EscortChecks": {
            f"EscortChecks/seat-{seat}": dict(
                Seat=seat, Direction=direction, Cargo=7, Interruption="EscortEnded",
                RivalInterruption="Unavailable", EscortId=0, AttackId=positive_int, Raider=positive_int)
            for seat, direction in enumerate((-1, 1))
        },
        "RIDGE_SCENARIOS.DuelChecks.SpacingChecks": {
            f"SpacingChecks/occupied-{width}": dict(
                Compact=compact, Stations=[-12000, 12000], PublicCounts=pair_of_crossing_counts,
                Participants=[2, 2], UpstreamPositions=multiple, DeckLengths=multiple)
            for width, compact in (("wide", False), ("compact", True))
        },
    }


FOCUS_ARGUMENTS = focus_arguments()


def control_members():
    decisions = {}
    for laden in (False, True):
        name = "BridgeBidControl/" + ("laden" if laden else "empty")
        decisions[name] = dict(Seat=0, Span=nonnegative_int, Laden=laden)
    for seat, detour in ((0, False), (1, False), (1, True)):
        name = f"IsolatedBridge/seat-{seat}/" + ("detour" if detour else "repair")
        decisions[name] = dict(Seat=seat, Span=nonnegative_int, Detour=detour)
    for west in ("FarShore", "Custodians"):
        for kind, lethal in (("Patrol", False), ("Patrol", True), ("Base", True)):
            name = f"FireDecision/{west}/{kind}-" + ("lethal" if lethal else "nonlethal")
            decisions[name] = dict(West=west, Kind=kind, Lethal=lethal)
        for first in (0, 1):
            decisions[f"RepairDecision/{west}/first-{first}"] = dict(West=west, First=first, Span=nonnegative_int)

    endings = {"NoAction/remaining": dict(Exhausted=False, Winner=255, Tick=1),
               "NoAction/exhausted": dict(Exhausted=True, Winner=255, Tick=1)}
    for seat in (0, 1):
        endings[f"PaidWorkerDelivery/seat-{seat}"] = dict(Seat=seat, Winner=1-seat, Tick=positive_int,
            Worker=positive_int, Node=nonnegative_int, Stock=positive_int, Delivered=positive_int, Cargo=0)
        for role in ("Worker", "Lead", "Heavy", "Patrol"):
            endings[f"Survivor/seat-{seat}/{role}"] = dict(Seat=seat, Role=role, Winner=-1, Tick=1)
    endings["CooldownGun"] = dict(Winner=-1, Tick=positive_int, Events=positive_int)

    impacts = {"indexed-zero-versus-guard": dict(Actor=positive_int, Reused=True, Tick=positive_int),
               "credit/zero-first": dict(ZeroFirst=True, FirstActor=positive_int, SecondActor=positive_int),
               "credit/hit-first": dict(ZeroFirst=False, FirstActor=positive_int, SecondActor=positive_int),
               "disclosure-to-real-observer": dict(Observer=positive_int, Seat=2, SeatCount=4)}
    for seat in (0, 1):
        for suffix, tie in (("zero", False), ("tie", True)):
            branch = f"paid-derived/{seat}/{suffix}"
            actors = dict(Seat=seat, Tie=tie, Gun=positive_int, Tank=positive_int, Tick=positive_int)
            impacts[branch + "/launch-loss"] = actors
            impacts[f"paid-impact/seat-{seat}/{suffix}"] = dict(Seat=seat, Tie=tie, StartTick=nonnegative_int,
                                                               EndTick=positive_int, InputCount=positive_int)
            impacts[branch + "/scalar"] = dict(actors, Indexed=False)
            impacts[branch + "/indexed"] = dict(actors, Indexed=True)
    impacts["one-hull-base-zero"] = dict(Actor=positive_int, Tick=positive_int)
    return {DECISION_ORDER: decisions, DEAD_POSITION: endings, IMPACT_PILOT: impacts, **observed_controls(),
            **storage_and_report_arguments(),
            **role_arguments(), **FOCUS_ARGUMENTS, **admin_arguments(), **siting_arguments(), **recording_arguments(), **NATIVE_NETWORK_CONTROLS}


CONTROL_MEMBERS = control_members()
# A ticket can be one live child of an original compiler-partitioned probe.
CONTROL_PARENTS = {**dict.fromkeys(FOCUS_ARGUMENTS, "RIDGE_SCENARIOS.DuelChecks.RidgeFocus"),
                   FREIGHT_TICKET: LANDMARK, LIFT_TICKET: LANDMARK,
                   CARE_TICKET: OPPONENT, BLOCKADE_TICKET: OPPONENT,
                   **{f"SCENARIOS.DuelChecks.{name}": "SCENARIOS.DuelChecks.RecordingChecks"
                      for name in ("ControllerHistory", "BlockedTurnWithoutWorks", "BlockedTurnStandard",
                                   "PausedRecording", "BranchChecks")},
                   "SCENARIOS.DuelChecks.CapacityDecisions": "SCENARIOS.DuelChecks.MatchCapacityChecks",
                   "RECORDED_PAIR.RecordedRounds": "RECORDED_PAIR.RecordedPair.Run"}
CONTROL_ROOTS = {ticket: "case:public/" + CONTROL_PARENTS.get(ticket, ticket).replace(".", "/", 1)
                 for ticket in CONTROL_MEMBERS}
CONTROL_SPANS = {
    selector: {(CONTROL_ROOTS[selector], name): intervals
               for name in members if (intervals := control_intervals(selector, name))}
    for selector, members in CONTROL_MEMBERS.items()
}
CONTROL_COUPLED = {selector: tuple(name for name in members
                                   if (CONTROL_ROOTS[selector], name)
                                   not in CONTROL_SPANS[selector])
                   for selector, members in CONTROL_MEMBERS.items()}


SPECIALIST_BRIDGES = "RIDGE_ROLES.DuelChecks.SpecialistBridges"


def specialist_spans(owners, casualties):
    # A collapse can include a second, unwithdrawn run from the warning.
    # Charge its ticks and time to the same original field or cable case.
    def stages(name):
        repair = name + "/withdraw-and-repair"
        if name in casualties:
            return name, name + "/unwithdrawn-casualty", repair
        return name, repair

    return {key: stages(name) for key, (name,) in owners.items()}


def verify_control_members(selector, observations, metric):
    if selector in NATIVE_NETWORK_CONTROLS:
        return verify_native_network_control(selector, observations, metric)
    members = CONTROL_MEMBERS[selector]
    intervals = CONTROL_SPANS[selector]
    rows = probe_observations(observations, selector, *members)
    for row, fields in zip(rows, members.values(), strict=True):
        verify_probe_facts(row, selector, **fields)
    if selector == SPECIALIST_BRIDGES:
        intervals = specialist_spans(intervals, {name for name, row in observations if row["WithdrewGun"]})
    # Each payload and direction opens an independent occupied match.
    # The four intervals share a ticket, never the same simulation ticks.
    names = list(members) if selector == FREIGHT_TICKET else [
        name for group in intervals.values() for name in group]
    # Only the original 341-step recording is timed. Its three resumed
    # branches are required observations without independent rate credit.
    if selector == "SCENARIOS.DuelChecks.ScenarioCaseChecks":
        names = ["recorded-ai-source-341"]
    case = selector.partition(".")[0] if selector in DIRECT_CONTROLS.values() else selector
    reason = f"Missing or substituted control timing for {selector}"
    if selector in UNTIMED_DIRECT:
        require(metric is None, reason)
    else:
        require(metric and metric.get("Passed") is True and metric.get("CaseId") == case and
                ((metric.get("Complete") is True and [row["Name"] for row in metric["Spans"]] == names)
                 or (case == selector and metric.get("Complete") is False and not metric.get("Spans"))), reason)
    if selector == FREIGHT_TICKET and metric["Complete"]:
        verify_branch_intervals(selector, metric, [
            (name, row["Tick"] - row["Started"])
            for name, row in observations])
    if selector == SPECIALIST_BRIDGES:
        expected_ticks = []
        for row in rows:
            start, warning, collapse, end = (row[k] for k in ("StartTick", "WarningTick", "BreachTick", "Tick"))
            require(start < warning < collapse < end and
                    row["CasualtyTicks"] == (collapse - warning if row["WithdrewGun"] else 0),
                    "Inconsistent bridge collapse or casualty branch")
            expected_ticks.append(warning - start)
            if row["WithdrewGun"]:
                expected_ticks.append(row["CasualtyTicks"])
            expected_ticks.append(end - warning)
        if metric["Complete"] is True:
            require([span["LiveTicks"] for span in metric["Spans"]] == expected_ticks,
                    "Wrong tick count at bridge warning, casualty or repair")
    elif selector == "ACTIVE_SCALE.DuelChecks.ActiveScaleChecks":
        row, = rows
        require(row["Moving"] == row["PerSeat"] * row["Seats"]
                and row["AcceptedMarches"] == 2 * row["Moving"] <= row["InputCount"]
                and row["RestoredTick"] == row["EndTick"] == row["StartTick"] + 2 * row["Window"],
                "Wrong active roster, march count or checkpoint tick")
    elif selector == "AUDIENCE_PROJECTION.DuelChecks.AudienceProjection":
        require(rows[0]["AfterCursor"] > rows[0]["BeforeCursor"], "Missing same-tick audience change")
    elif selector == "REPORT_DEMAND.NetworkChecks.ReportDemandChecks":
        row, = rows
        require(row["TerminalTick"] == row["OpeningTick"]
                and row["PaidStock"] == row["OpeningStock"] - row["Price"]
                and row["RefundStock"] == row["OpeningStock"]
                and row["PaidSequence"] < row["CancelSequence"] < row["TerminalSequence"],
                "Wrong balance, tick or order of receipt publication")
    elif selector == "SCENARIO_LIMITS.DuelChecks.MatchStorageLimits":
        row, = rows
        require(row["SealedTick"] + 1 == row["BeforeTick"]
                and row["BeforeTick"] + 1 == row["EndTick"] == row["SavedTick"],
                "Wrong post-detach progression or position save")
    elif selector == "SCENARIOS.Scenario.SituationChecks":
        authored = rows[1]
        require(authored["PaidTicket"] != authored["RebookedTicket"], "Rebooked the cancelled situation ticket")
    elif selector == "SCENARIOS.DuelChecks.MatchProfileChecks":
        require(rows[2]["Total"] == rows[2]["Held"] + 1, "Wrong pending step cursor")
    elif selector == "RIDGE_SCENARIOS.DuelChecks.ShelterChecks":
        require(rows[0]["Health"] == 2 * rows[0]["PreviousHealth"], "Incorrect health after reclaim")
    elif selector == "RIDGE_SCENARIOS.DuelChecks.EscortChecks":
        require(all(row["AttackId"] == row["Raider"] for row in rows), "Escort attacked a different unit")
    elif selector == "RIDGE_SCENARIOS.DuelChecks.SpacingChecks":
        require(all(rows[0][key] == rows[1][key] for key in ("UpstreamPositions", "DeckLengths")),
                "Spacing surveys reported different aggregate geometry")
    return dict(children=list(CONTROL_COUPLED[selector]))


def verify_ridge_focus_coupled(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing or changed executable result for {selector}")
    children = RIDGE_FOCUS_COUPLED[selector]
    if selector in FOCUS_SUPPLY_COUPLED:
        verify_focus_supply(selector, children, observations)
        return {"children": list(children)}
    rows = probe_observations(observations, selector, *children)
    if selector == GUARD_SCREEN_CASE:
        arms = zip(rows[::4], rows[1::4], rows[2::4], rows[3::4], strict=True)
        for seat, (held, armed, counter, raid) in enumerate(arms):
            verify_probe_facts(held, selector, Seat=seat, Tick=positive_int, Stance="Hold",
                               WorkerHealth=0, WorkerCargo=0, HeavyHealth=180, EscortCount=0)
            verify_probe_facts(armed, selector, Seat=seat, Tick=positive_int, Stance="ArmedOnly",
                               WorkerHealth=11, WorkerCargo=7, HeavyHealth=0, EscortCount=1)
            verify_probe_facts(counter, selector, Seat=seat, Tick=positive_int,
                               InitialImpact=9, RetunedImpact=15, HeavyHealth=141)
            verify_probe_facts(raid, selector, Seat=seat, Tick=positive_int, PaidAlloy=positive_int,
                               Price=positive_int, BuildTicks=0, InitialHealth=positive_int,
                               RemainingHealth=positive_int)
            require(raid["PaidAlloy"] == raid["Price"] and raid["RemainingHealth"] == raid["InitialHealth"] - 9,
                    f"Changed paid depot or two-impact damage for seat {seat}")
        if result.get("Complete") is True:
            verify_branch_intervals(selector, result, [(name, row["Tick"]) for name, row in observations])
    else:
        for seat, row in enumerate(rows):
            verify_probe_facts(row, selector, Seat=seat, Tick=positive_int, DonorId=positive_int,
                               ReturnedId=positive_int, TicketId=positive_int, Queued=0, ReturnedStock=0,
                               DonorPreserved=True, ReturningWhileBlocked=True)
            require(row["DonorId"] == row["ReturnedId"], f"Different refit donor returned for seat {seat}")
    return {"children": list(children)}


def drill_digest(value):
    return nonnegative_int(value) and value < 1 << 64


def verify_drill_recovery(selector, observations):
    row, = probe_observations(observations, selector, "drill-recovery")
    verify_probe_facts(row, selector, Tick=1500, KnownDown=True, Caught=positive_int,
                       Rerouted=positive_int, Complete=True, Holding=0, BeaconInside=12,
                       Rescued=positive_int, Digest=drill_digest, ReplayTick=1500,
                       ReplayDigest=row.get("Digest"))
    return row


def drill_passage(value):
    return type(value) is str and value in DRILL_LINK_CASES.values()


def drill_fingerprint(value):
    return type(value) is str and re.fullmatch(r"[0-9A-F]{64}", value) is not None


def verify_drill_recording(selector, row, title, *, North=drill_passage, Speed=positive_int,
                           Spacing=positive_int, Orders=nonnegative_int, Refused=nonnegative_int,
                           Staged=nonnegative_int, Generation=positive_int, Tick=nonnegative_int,
                           Digest=drill_digest):
    reason = f"Missing, repeated or unverified Drill child history for {selector}"
    verify_probe_facts(row, selector, Case=title, Fingerprint=drill_fingerprint,
                       North=North, Speed=Speed, Spacing=Spacing,
                       Operations=positive_int, Marks=row.get("Operations"), Orders=Orders,
                       Refused=Refused, Staged=Staged, Generation=Generation,
                       Tick=Tick, Digest=Digest, ReplayGeneration=row.get("Generation"),
                       ReplayTick=row.get("Tick"), ReplayDigest=row.get("Digest"))
    # The opening mark carries neither an order nor a staged edit.
    require(row["Orders"] + row["Refused"] + row["Staged"] < row["Marks"], reason)


def verify_drill_managed(selector, observations):
    """Each managed DrillCase.Check reports its replayed stored histories, then the recovery."""
    expected = tuple(DRILL_MANAGED_CHILDREN.values())
    names = (*(drill_child_name(title) for title, _, _ in expected), "drill-recovery")
    *children, _ = probe_observations(observations, selector, *names)
    recovery = verify_drill_recovery(selector, observations[-1:])
    reason = f"Missing, repeated or unverified Drill child history for {selector}"
    fingerprints = set()
    for (title, histories, settings), facts in zip(expected, children, strict=True):
        verify_probe_facts(facts, selector, Recordings=list)
        recordings = facts["Recordings"]
        require(len(recordings) == histories and all(type(row) is dict for row in recordings), reason)
        for row in recordings:
            verify_drill_recording(selector, row, title, **settings)
            require(row["Fingerprint"] not in fingerprints, reason)
            fingerprints.add(row["Fingerprint"])
    rescue = children[-1]["Recordings"]
    require(any((row["Tick"], row["Digest"]) == (recovery["Tick"], recovery["Digest"]) for row in rescue),
            f"Drill recovery is not the verified Rescue history for {selector}")
    return recovery


def drill_primary_counts(history, observation):
    """Count primary steps across generations of one verified 30 Hz recording."""
    marks = history.get("Marks")
    reason = "Changed 30 Hz Drill history used for timing"
    require(history.get("Rate") == 30 and history.get("StdioReference") is False
            and isinstance(marks, list) and len(marks) == observation["Marks"], reason)
    generation, tick, prior_ticks, accepted, refused = 0, 0, 0, 0, 0
    for mark in marks:
        require(isinstance(mark, dict), reason)
        next_generation, next_tick = mark.get("Generation"), mark.get("Tick")
        require(type(next_generation) is int and nonnegative_int(next_tick), reason)
        if next_generation == generation:
            require(next_tick >= tick, reason)
        else:
            require(next_generation == generation + 1 and next_tick == 0, reason)
            prior_ticks += tick
        generation, tick = next_generation, next_tick
        if (order := mark.get("Order")) is not None:
            require(isinstance(order, dict) and type(order.get("Accepted")) is bool, reason)
            if order["Accepted"]:
                accepted += 1
            else:
                refused += 1
    require((generation, tick, accepted, refused) ==
            tuple(observation[key] for key in ("Generation", "Tick", "Orders", "Refused")), reason)
    return prior_ticks + tick, accepted, refused


def verify_drill_child_timing(observations, result, primary_counts):
    order = tuple(drill_child_name(title) for title, _, _ in DRILL_MANAGED_CHILDREN.values())
    *children, _ = probe_observations(observations, "DRILL.Managed", *order, "drill-recovery")
    spans = result.get("Spans", ())
    if result.get("Complete") is not True:
        require(not spans, "Incomplete Drill claims credited timing")
        return
    expected = []
    for name, facts in zip(order, children, strict=True):
        counts = []
        for row in facts["Recordings"]:
            primary = primary_counts.get(row["Fingerprint"])
            require(primary is not None, f"Timed Drill history is missing for {name}")
            counts.append(primary)
        ticks, accepted, refused = map(sum, zip(*counts, strict=True))
        if ticks:
            expected.append((name, ticks, accepted, refused))
    actual = [tuple(span[k] for k in ("Name", "LiveTicks", "AcceptedOrders", "RejectedOrders"))
              for span in spans]
    require(actual == expected, "Missing, duplicate or substituted Drill gameplay timing")


def verify_drill_pipe(selector, observations):
    early, rules, *opened = probe_observations(observations, selector, "previous-hello", "missing-rules",
        "truncated-frame-length", "truncated-frame-body", "truncated-encoded-order", "fresh-clean-eof")
    for row in (early, rules):
        verify_probe_facts(row, selector, ExitCode=3, HasReply=False)
    opening = opened[-1].get("InitialDigest")
    require(drill_digest(opening), f"Missing opening digest for {selector}")
    for row, status in zip(opened, (3, 3, 3, 0), strict=True):
        verify_probe_facts(row, selector, ExitCode=status, Protocol=0x31475243, Reply="Checkpoint",
                           Tick=0, InitialDigest=opening, Digest=opening, FollowupReplies=list)
        kinds = row["FollowupReplies"]
        require(kinds in ([], ["Advance"], ["Checkpoint"], ["Advance", "Checkpoint"]),
                f"Unexpected decision after opening for {selector}")
    return {"pipeVariants": len(observations)}


def verify_drill_link(selector, observations):
    passage = DRILL_LINK_CASES[selector]
    title = f"CheckLink {passage}"
    pause, refusals, hidden, contact, supersession, replay, closed, stored = probe_observations(
        observations, selector, "drill-link-pause", "drill-link-refusals", "drill-link-hidden",
        "drill-link-contact", "drill-link-supersession", "drill-link-replay", "drill-link-exit",
        drill_child_name(title))
    verify_probe_facts(pause, selector, Ready=True, Paused=True, Tick=positive_int,
                       LastVerifiedTick=pause.get("Tick"), Accepted=1, Acknowledgments=1,
                       ReplicaDigest=drill_digest, OfflineDigest=pause.get("ReplicaDigest"))
    verify_probe_facts(refusals, selector, Rejected=4, Accepted=1, Acknowledgments=1)
    verify_probe_facts(hidden, selector, KnownDown=False, WarningCount=0)
    verify_probe_facts(contact, selector, Passage=passage, KnownDown=True,
                       Holding=0 if passage == "Safe" else positive_int)
    verify_probe_facts(supersession, selector, BeaconInside=12, UnitX=int)
    # The original sequence sends nine accepted commands plus 480 advances
    # before replay, which adds one more accepted command.
    verify_probe_facts(replay, selector, Generation=2, Accepted=490, Verified=positive_int,
                       Rejected=4, Outstanding=0, Acknowledgments=490, ReplayTick=0, OfflineTick=0,
                       ReplayDigest=drill_digest, OfflineDigest=replay.get("ReplayDigest"))
    require(supersession["UnitX"] < -10000 and replay["Verified"] > replay["Accepted"],
            f"Missing superseding movement or replay checkpoint for {selector}")
    verify_probe_facts(closed, selector, Exited=True, Ready=False)
    verify_probe_facts(stored, selector, Recordings=list)
    recordings = stored["Recordings"]
    require(len(recordings) == 1 and type(recordings[0]) is dict,
            f"Missing, repeated or unverified Drill child history for {selector}")
    verify_drill_recording(selector, recordings[0], title, North=passage,
                           Orders=replay["Accepted"], Refused=replay["Rejected"], Staged=0,
                           Generation=replay["Generation"], Tick=replay["OfflineTick"],
                           Digest=replay["ReplayDigest"])
    return {"passage": passage}


def verify_target_outcomes(selector, observations, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing or changed executable result for {selector}")
    if selector in TACTICAL_SELECTORS:
        names = tuple(name for name, (ticket, _) in TACTICAL_TARGETS.items() if ticket == selector)
        for name, row in zip(names, probe_observations(observations, selector, *names), strict=True):
            verify_tactical_target(name, row)
    elif selector in ACTIVE_ROSTER_FRESH_CASES:
        verify_fresh_watch(selector, observations)
    else:
        verify_retake_outcome(selector, observations)
    return {"observations": len(observations)}


def verify_tactical_target(name, row):
    _, arm, place, *parts = name.split("/")
    bank = int(place.removeprefix("seat-"))
    mode = {"NearFace": "near", "StationaryGun": "tower", "SweepFace": "sweep",
            "TurnCarrier": "turn", "CancelSweep": "cancel", "Broadside": "broadside"}[arm]
    fixture = f"tactical-target-{mode}-{bank}"
    if parts:
        fixture += "-" + parts[0].lower()
    if arm == "NearFace":
        expected = dict(CanAttack=True, SelfAttackAccepted=False, DeployedAfterRejection=True,
                        DeployedAfterOrder=False, Damage=positive_int, AimMatchesFace=True,
                        ImpactMatchesFace=True, ImpactVisible=True,
                        HiddenImpactSanitized=True if parts[0] == "Procession" else None)
    elif arm in ("StationaryGun", "SweepFace"):
        margin = int(parts[1].removeprefix("margin-"))
        within = margin == 0
        if arm == "StationaryGun" or margin:
            fixture += f"-{margin}"
        expected = dict(Distance=positive_int, Range=positive_int, Margin=margin, AimMatchesFace=True, Fired=within)
        if arm == "StationaryGun":
            expected.update(CanAttack=within, Accepted=within)
        else:
            automatic = parts[2] == "AI"
            expected.update(PreviewAllowed=None if automatic else within,
                            Accepted=None if automatic else within,
                            ApproachStopped=within if automatic else None,
                            Sweeping=within, PivotMatchesTarget=True if within else None)
    elif arm == "TurnCarrier":
        expected = dict(InitiallyQuiet=True, FaceX=0, TracksCarrier=True, AimMatchesFace=True, ImpactMatchesFace=True)
    elif arm == "CancelSweep":
        expected = dict(SelfAttackAccepted=False, SweepAfterRejection=True, SweepEnded=True,
                        Charge=positive_int, FocusedNewTarget=True, RestartAccepted=False)
    else:
        require(arm == "Broadside", f"Unknown tactical target {name}")
        expected = dict(Damage=positive_int, DamageObservedTick=positive_int, GoalOutsideTurningSpace=True,
                        EnteredTurningSpace=bool)
    # Compare actual reported identities to the saved cut. Equal numeric
    # damage alone cannot distinguish a different target or seat.
    path = Path(__file__).resolve().parents[1] / "Tests" / "Fixtures" / "Situations" / fixture / "inputs.json"
    inputs = json.loads(path.read_bytes(), object_pairs_hook=unique)
    require(type(inputs["Bank"]) is int and inputs["Bank"] == bank, f"Wrong tactical seat for {name}")
    owner = bank if mode == "cancel" else 1 - bank
    gun = {"tower": "Tower", "sweep": "Eccentric", "cancel": "Eccentric"}.get(mode, "Patrol")
    kind = parts[0] if parts else {"broadside": "Procession", "turn": "Cradle", "cancel": "Worker"}[mode]
    expected.update(GunId=inputs["Gun"], GunSeat=owner, GunKind=gun,
                    TargetId=inputs["Ship" if mode == "broadside" else "Target"], TargetSeat=1-owner, TargetKind=kind)
    if mode == "cancel":
        expected.update(NextTargetId=inputs["Extra"], NextTargetSeat=1-owner, NextTargetKind="Worker")
    verify_probe_facts(row, name, **expected)
    if arm in ("StationaryGun", "SweepFace"):
        require(row["Distance"] == row["Range"] + margin, f"Invalid firing distance observation for {name}")


def verify_fresh_watch(selector, observations):
    seats = int(selector.rsplit(".", 1)[1])
    fresh_name = f"fresh-worker-and-private-history/{seats}"
    names = ("paid-watch-damage-window", fresh_name) if selector == ACTIVE_ROSTER_FRESH else (fresh_name,)
    *paid, fresh = probe_observations(observations, selector, *names)
    fingerprint = fresh.get("SourceFingerprint")
    require(type(fingerprint) is str and re.fullmatch(r"[0-9A-F]{64}", fingerprint),
            f"Invalid source fingerprint observation for {selector}")
    verify_probe_facts(fresh, selector, Mobiles=100, Seats=seats, Start=1, End=4,
                       Moved=lambda value: positive_int(value) and value <= 100,
                       Damage=positive_int, EventDelta=positive_int, PrivateReports=seats,
                       SourceFingerprint=fingerprint, ReplayFingerprint=fingerprint)
    if paid:
        damage = paid[0].get("Damage")
        require(positive_int(damage), f"Invalid paid damage observation for {selector}")
        verify_probe_facts(paid[0], selector, Ticks=62, Damage=damage, WorkerDamage=damage,
                           CombatActors=positive_int, RemainingCueDamage=0, RepairOnlyDamage=0,
                           RepairOnlyRejected=True)


RETAKE_FIXED_OUTCOMES = {
    "RETAKE_PRESSURE": ("retake-retention", dict(ReplayWrecks=260, FirstReportWrecks=260,
                                                 SecondReportWrecks=260, AfterDeckLoss=0, AfterDepletion=0,
                                                 DeliveredScrap=2)),
    "RETAKE_RACE": ("retake-strip-race", dict(AssemblyPrevented=True, DeliveredScrap=8,
                                             AlloyCredit=8, RivalCredit=0, WreckAmount=27)),
    "RETAKE_CAP": ("retake-capacity", dict(Blocked="NoLane", Held="Capacity", RetakeAccepted=False,
                                          WreckPreserved=True, AlloyDebit=30)),
    "RETAKE_SIEGE": ("retake-siege", dict(Status="Research", Accepted=False)),
    "RETAKE_HEAVY": ("retake-paid-heavy", dict(Health=63, Rounds=0, AlloyDebit=63, RareDebit=15)),
    "RETAKE_CASH": ("retake-unfunded", dict(Status="Budget", Accepted=False, Stock=0, WreckReusable=True)),
}


def verify_retake_outcome(selector, observations):
    case = selector.removeprefix("RETAKE.RetakeChecks.")
    if case in RETAKE_FIXED_OUTCOMES:
        name, expected = RETAKE_FIXED_OUTCOMES[case]
    elif case.startswith("CONTEST_"):
        name = "retake-contest"
        expected = dict(Seat=int(case.endswith("_SECOND")), AlloyDebit=35, RivalAlloyDebit=0,
                        ClaimPrivate=True, InterruptedWithoutDebit=True, WreckAmount=17, CrewMembers=2)
    elif case.startswith("RECOVERY_"):
        name = "retake-recovery"
        expected = dict(Seat=int(case.endswith("_SECOND")), PermitAlloy=150, Housed=1, Queued=1,
                        RefundStock=180, FinalStock=145, Wrecks=0, Occupied=12)
    else:
        _, bank, phase = case.split("_")
        interrupted = phase == "INTERRUPTED"
        name = "retake-refit"
        expected = dict(Seat=int(bank == "SECOND"), Interrupted=interrupted,
                        InterruptionStatus="Research" if interrupted else None,
                        AlloyDebit=63, RareDebit=15, Rounds=0, ImmediateDamage=0, HitDamage=positive_int)
    row, = probe_observations(observations, selector, name)
    verify_probe_facts(row, selector, **expected)


def uint64(value):
    return nonnegative_int(value) and value < 1 << 64


def survey_identity(facts, selector):
    stamp = facts["Survey"]
    code = facts["Board"]
    require(uint64(stamp) and stamp > 0 and code == f"{(stamp ^ (stamp >> 32)) & 0xffffffff:08X}",
                      f"Invalid survey identity for {selector}")
    return code, stamp


def verify_role_coast_outcome(observations, selector, result):
    provider, _, suffix = selector.partition(".")
    error = f"Missing or changed original probe outcomes for {selector}"
    if provider == "COAST_OPENING" or selector == DETACHED_RAMP:
        return verify_coast_opening_outcome(observations, selector, error)
    parts = suffix.split(".")
    method = parts[0]
    positive, nonnegative = positive_int, nonnegative_int
    if provider == "ROLE_SURVEY":
        if method == "OccupiedWorkshopApproach":
            facts, = probe_observations(observations, selector, "occupied-workshop-approach")
            verify_probe_facts(facts, selector, Patrol=positive, Paid=positive, Started=nonnegative, Tick=positive)
            accepted, rejected = 2, 0
        elif method == "RotatedRamp":
            facts, = probe_observations(observations, selector, "rotated-ramp")
            def distance(value):
                return type(value) in (int, float) and value >= 0

            verify_probe_facts(facts, selector, Reach=positive, NearDistance=distance, FarDistance=distance,
                               Fitted=True, FarFitted=False, Started=nonnegative, Tick=positive)
            accepted, rejected = 1, 2
            require(facts["NearDistance"] <= facts["Reach"] and facts["FarDistance"] == facts["Reach"] + 1,
                              error)
        else:
            require(method in ("Open", "Fog") and len(parts) == 2 and parts[1].isdecimal(), error)
            fog = method == "Fog"
            draw = int(parts[1])
            west = "FarShore" if fog else "Custodians"
            require(0 <= draw < ROLE_SURVEY_DRAWS, error)
            facts, = probe_observations(observations, selector, "paired-role-survey")
            verify_probe_facts(facts, selector, Board=str, Survey=int, Fog=fog, West=west, Draw=draw,
                               DrawCount=ROLE_SURVEY_DRAWS, Tick=positive)
            require(result is not None and result["CaseId"] == selector and result["Passed"] is True
                    and result["Complete"] is True and result["SetupTicks"] == 0
                    and result["LiveTicks"] == facts["Tick"] and result["LiveUs"] > 0
                    and [span["Name"] for span in result.get("Spans", ())] == ["paired-role-survey"],
                    f"Missing or changed live Role Survey timing for {selector}")
            return survey_identity(facts, selector)
        ticks = facts["Tick"] - facts["Started"]
        require(ticks > 0 and result is not None and result.get("CaseId") == selector
                and result.get("Passed") is True and result.get("Complete") is True
                and result.get("LiveTicks") == ticks and result.get("SpanCount") == 1
                and len(result.get("Spans", ())) == 1, f"Missing or changed live Role Survey timing for {selector}")
        verify_probe_facts(result["Spans"][0], selector, Name=observations[0][0], LiveTicks=ticks,
                           HeldSteps=0, ActorRows=positive_int, LiveUs=positive_int,
                           AcceptedOrders=accepted, RejectedOrders=rejected)
        return None

    require(provider == "OPPOSED_COAST", error)
    if method == "SharedBerth":
        facts, = probe_observations(observations, selector, "shared-berth")
        verify_probe_facts(facts, selector, Board=str, Region=nonnegative, Spacing=positive, Denials=2, Reopenings=2)
        require(re.fullmatch(r"[0-9A-F]{8}", facts["Board"]), error)
        return None

    require(len(parts) >= 2 and parts[1] in ("0", "1"), error)
    seat = int(parts[1])
    if method == "Exchange":
        facts, = probe_observations(observations, selector, "naval-exchange")
        verify_probe_facts(facts, selector, Seat=seat, First=positive, Second=positive, Volley=positive, ShoreHit=positive)
        require(facts["First"] != facts["Second"] and facts["Volley"] < facts["ShoreHit"], error)
    elif method == "ChannelChoice":
        branches = [(sight, spare) for sight in (False, True) for spare in (False, True)]
        names = [f"channel-choice-{'visible' if sight else 'hidden'}-{'spare' if spare else 'single'}"
                 for sight, spare in branches]
        observations = probe_observations(observations, selector, *names)
        for (sight, spare), facts in zip(branches, observations, strict=True):
            rebuilding = sight and not spare
            verify_probe_facts(facts, selector, Seat=seat, Sight=sight, Spare=spare, First=positive,
                               Second=positive if spare else 0, ReplacementPlans=int(rebuilding), TrainingDock=nonnegative)
            training = 0 if rebuilding else facts["Second"] if sight else facts["First"]
            require(facts["First"] != facts["Second"] and facts["TrainingDock"] == training, error)
    elif method == "PortRecovery":
        facts, = probe_observations(observations, selector, "port-recovery")
        verify_probe_facts(facts, selector, Seat=seat, Loss=positive, Paid=positive, Online=positive,
                           Boat=positive, Delivered=positive)
        require(facts["Loss"] < facts["Paid"] < facts["Online"] < facts["Delivered"], error)
    elif method == "CoverCargo":
        facts, = probe_observations(observations, selector, "cover-cargo")
        verify_probe_facts(facts, selector, Seat=seat, Boat=positive, Defended=positive, Delivered=positive,
                           Launch=nonnegative, Held=nonnegative, Resumed=nonnegative)
        boat, defended, delivered, launch, held, resumed = (
            facts[key] for key in ("Boat", "Defended", "Delivered", "Launch", "Held", "Resumed"))
        uninterrupted = (launch, held, resumed) == (0, 0, 0)
        released = launch > 0 and launch != boat and defended <= held < resumed < delivered
        require(defended < delivered and (uninterrupted or released), error)
    elif method == "Landing":
        require(len(parts) == 3 and parts[2] in LANDING_OBSTACLES, error)
        facts, = probe_observations(observations, selector, "contested-landing")
        verify_probe_facts(facts, selector, Seat=seat, Obstacle=parts[2], Redirected=positive, Crew=positive, Tick=positive)
    else:
        require(False, error)
    return None


SCOUT_CASES = {
    "RIDGE_ROLES.DuelChecks.ScoutOrders.PrivateLanding",
    *(f"RIDGE_ROLES.DuelChecks.ScoutOrders.{variant}.{seat}"
      for variant in ("Approaches", "Landing", "BlockedLanding", "Defended", "Priority", "Remembered", "LegacyRemembered")
      for seat in (0, 1)),
    *(f"{provider}.DuelChecks.{family}.{variant}.{seat}"
      for provider in ("SCENARIOS", "RIDGE_ROLES")
      for family, variants in (("PowerCut", ("Clinic", "Kiln")), ("BayTraffic", ("Procession", "Mover")))
      for variant in variants for seat in (0, 1)),
}


def verify_scout_outcomes(observations, selector, result):
    positive, nonnegative = positive_int, nonnegative_int
    terrain = dict(Board=str, Survey=int)
    _, _, family, variant, *audience = selector.split(".")
    seat = int(audience[0]) if audience else None
    error = f"Missing or changed original probe outcomes for {selector}"

    def distinct_ids(values):
        return type(values) is list and len(values) == 2 and all(positive(i) for i in values) and values[0] != values[1]

    def landing(facts, owner, opponent):
        verify_probe_facts(facts, selector, **terrain, Seat=owner, GuardVisible=opponent == "defended",
                           Span=nonnegative, OriginalSpan=nonnegative, Alternate=opponent == "defended",
                           Paid=positive, DispatchTick=nonnegative, PauseTick=nonnegative, OpenTick=nonnegative)
        dispatch, pause, opened = (facts[key] for key in ("DispatchTick", "PauseTick", "OpenTick"))
        if opponent == "hidden":
            require(dispatch < pause < opened and facts["Span"] == facts["OriginalSpan"], error)
        elif opponent == "empty":
            require(pause == opened == 0 and facts["Span"] == facts["OriginalSpan"], error)
        else:
            require(pause == 0 and dispatch < opened, error)
        return survey_identity(facts, selector)

    def matching_dispatch(facts, owner):
        verify_probe_facts(facts, selector, Seat=owner, ComparedBytes=positive, Matches=True)

    def memory(facts, owner, legacy):
        verify_probe_facts(facts, selector, **terrain, Seat=owner, Legacy=legacy, Span=nonnegative,
                           BeforeTick=nonnegative, ArriveTick=positive, DeployTick=positive, ReleaseTick=positive,
                           Holding=False, Depots=distinct_ids)
        require(facts["BeforeTick"] < facts["ArriveTick"] <= facts["DeployTick"] < facts["ReleaseTick"], error)
        return survey_identity(facts, selector)

    if family == "ScoutOrders":
        if variant == "PrivateLanding":
            variants = ("empty", "hidden", "matching-dispatch", "remembered", "defended")
            outcomes = probe_observations(observations, selector,
                                          *(f"fresh-{owner}-{part}" for owner in (0, 1) for part in variants))
            for owner in (0, 1):
                start = owner * len(variants)
                empty, hidden, matching, recalled, defended = outcomes[start:start + len(variants)]
                require(landing(empty, owner, "empty") == landing(hidden, owner, "hidden") ==
                        memory(recalled, owner, True), error)
                matching_dispatch(matching, owner)
                landing(defended, owner, "defended")
        elif variant == "Approaches":
            remembered, public = probe_observations(observations, selector, "remembered-approaches", "public-approaches")
            for facts, public_only in ((remembered, False), (public, True)):
                verify_probe_facts(facts, selector, **terrain, Seat=seat, PublicOnly=public_only, Tick=positive,
                                   Scouts=distinct_ids, Targets=list, BuildingGoals=nonnegative,
                                   DatedBefore=list, DatedAfter=list)
                points = facts["Targets"]
                dates = facts["DatedBefore"]
                require(len(points) == 2 and all(type(p) is list and len(p) == 2
                                                 and all(type(x) is int for x in p) for p in points)
                        and points[0] != points[1] and len(dates) == 2 and all(positive(t) for t in dates)
                        and all(positive(t) for t in facts["DatedAfter"]) and dates == facts["DatedAfter"]
                        and max(dates) <= facts["Tick"], error)
                goals = facts["BuildingGoals"]
                require(goals == 0 if public_only else goals == 1 if seat == 1 else goals <= 2, error)
            require(survey_identity(remembered, selector) == survey_identity(public, selector), error)
        elif variant == "Landing":
            empty, hidden, matching = probe_observations(observations, selector, "empty-landing", "hidden-landing",
                                                         "matching-dispatch")
            require(landing(empty, seat, "empty") == landing(hidden, seat, "hidden"), error)
            require(all(empty[key] == hidden[key] for key in ("Span", "Paid", "DispatchTick")), error)
            matching_dispatch(matching, seat)
        elif variant == "BlockedLanding":
            blocked, = probe_observations(observations, selector, "blocked-landing")
            verify_probe_facts(blocked, selector, **terrain, Seat=seat, GuardVisible=True, Bookings=0, Paid=0,
                               AlloyChange=0, RareChange=0, EngineeringOrders=0)
            survey_identity(blocked, selector)
        elif variant == "Defended":
            empty, manual, defended = probe_observations(observations, selector, "empty-landing", "manual-paid-landing",
                                                         "defended-landing")
            verify_probe_facts(manual, selector, **terrain, Seat=seat, Span=nonnegative, Rig=positive,
                               Builder=positive, Paid=positive, Debited=positive, RouteHeld=False)
            require(landing(empty, seat, "empty") == survey_identity(manual, selector) ==
                    landing(defended, seat, "defended") and manual["Rig"] == manual["Builder"]
                    and manual["Paid"] == manual["Debited"] == defended["Paid"], error)
        elif variant == "Priority":
            priority, = probe_observations(observations, selector, "public-priority")
            verify_probe_facts(priority, selector, **terrain, Seat=seat, UnmappedGoals=positive, Near=positive,
                               Far=positive, AbsentReports=0, AbsentOrders=0)
            require(priority["Near"] != priority["Far"], error)
            survey_identity(priority, selector)
        else:
            legacy = variant == "LegacyRemembered"
            recalled, = probe_observations(observations, selector, "legacy-remembered" if legacy else "remembered")
            memory(recalled, seat, legacy)
        return

    if family == "PowerCut":
        name = f"power-cut-{variant.lower()}-{seat}"
        branches = probe_observations(observations, selector, f"{name}/doctrine-1", f"{name}/doctrine-2")
        for branch, facts in enumerate(branches, 1):
            common = dict(**terrain, Seat=seat, Branch=branch, HitTick=positive, Lethal=True)
            if variant == "Clinic":
                verify_probe_facts(facts, selector, **common, Charge=0 if branch == 1 else positive,
                                   AfterCut=branch - 1, RestoredOne=1, RestoredTwo=2, IntactTreatments=3-branch,
                                   Cost=positive, Rate=positive)
                require(facts["Cost"] == 2 * facts["Rate"], error)
            else:
                verify_probe_facts(facts, selector, **common, InitialSlots=2, CutSlots=1, RestoredSlots=2, IntactSlots=2,
                                   RunningJob=3-branch, HotTick=positive, FirstTicket=positive, SecondTicket=positive)
                require(facts["FirstTicket"] != facts["SecondTicket"], error)
        require(survey_identity(branches[0], selector) == survey_identity(branches[1], selector), error)
        return

    blockers = ("Cradle" if variant == "Procession" else "Shuttle", "Worker")
    stages = ("assembly", "hold", "release", "refund")
    support = ("hidden-support", "visible-support", "nearer-idle", "restored-tie", "out-of-reach",
               "restored-reach", "lost-contact")
    outcomes = probe_observations(observations, selector, *(f"{b}-{s}" for b in blockers for s in stages), *support)
    assemblies = []
    for index, blocker in enumerate(blockers):
        assembly, hold, release, refund = outcomes[index * len(stages):(index + 1) * len(stages)]
        verify_probe_facts(assembly, selector, **terrain, Seat=seat, Kind=variant, Blocker=blocker, Host=positive,
                           AssemblyTick=nonnegative, BlockedTick=positive, ClearedTick=positive,
                           Fabricated=positive, Complete=positive, Ticket=positive, ClearedBay=0, Product=positive)
        require(assembly["AssemblyTick"] < assembly["BlockedTick"] < assembly["ClearedTick"]
                and assembly["Fabricated"] < assembly["Complete"], error)
        assemblies.append(survey_identity(assembly, selector))
        ticket = assembly["Ticket"]
        verify_probe_facts(hold, selector, Ticket=ticket, Tick=positive, StockChange=0, RareChange=0, Products=0)
        verify_probe_facts(release, selector, Product=positive, Birth=positive, ArrivalTick=positive, Queue=0, Bay=0,
                           StockChange=0, RareChange=0)
        verify_probe_facts(refund, selector, Ticket=ticket, Queue=0, Bay=0, Products=0, PaidAlloy=positive,
                           PaidRare=nonnegative, Alloy=positive, Rare=nonnegative)
        require(hold["Tick"] > assembly["BlockedTick"] and release["ArrivalTick"] > assembly["BlockedTick"]
                and release["Product"] == release["Birth"] and refund["PaidAlloy"] == refund["Alloy"]
                and refund["PaidRare"] == refund["Rare"], error)
    prior = None
    for mode, facts in zip(support, outcomes[len(blockers) * len(stages):]):
        visible = mode not in ("hidden-support", "lost-contact")
        reachable = mode != "out-of-reach"
        verify_probe_facts(facts, selector, **terrain, Seat=seat, Kind=variant, Shooter=1-seat, Active=positive,
                           Idle=positive, Attacked=positive, Visible=visible, ActiveRange=nonnegative,
                           IdleRange=nonnegative, ActiveInReach=reachable, IdleInReach=reachable, JobsDisclosed=0)
        active, idle = facts["Active"], facts["Idle"]
        identity = (active, idle, survey_identity(facts, selector))
        require(active != idle and (prior is None or prior == identity) and identity[-1] == assemblies[0]
                and assemblies[0] == assemblies[1], error)
        expected_target = active if visible and reachable and mode != "nearer-idle" else idle
        require(facts["Attacked"] == expected_target and
                (facts["ActiveRange"] > facts["IdleRange"] if mode == "nearer-idle" else
                 facts["ActiveRange"] == facts["IdleRange"]), error)
        prior = identity


def verify_flight_trail_outcomes(observations, selector, result):
    positive, nonnegative = positive_int, nonnegative_int
    error = f"Missing or changed original flight or trail outcome for {selector}"
    if selector in FLIGHT_CASES:
        leaf = FLIGHT_CASES[selector]
        if leaf == "real-paid-guard-transit":
            def pair(value):
                return type(value) is list and len(value) == 2 and all(positive(item) for item in value)

            facts, = probe_observations(observations, selector, leaf)
            verify_probe_facts(facts, selector, LaunchTick=nonnegative, LastTick=positive, ImpactTicks=pair, HullLosses=pair)
            launch, last = facts["LaunchTick"], facts["LastTick"]
            require(all(launch < impact < last for impact in facts["ImpactTicks"]),
                              "Paid Guard impacts were outside the observed transit")
            if result["Complete"]:
                require(result["LiveTicks"] == last - launch + 1,
                                  "Paid Guard timing omitted observed flight steps")
        elif leaf.startswith("dock-approach/"):
            _, audience, fit = leaf.split("/")
            owner = int(audience[-1])
            # DockCant uses 73 tenths from the local normal, mirrored by seat.
            cant = 0 if fit == "normal" else (73 if owner == 0 else -73)
            facts, = probe_observations(observations, selector, leaf)
            verify_probe_facts(facts, selector, Owner=owner, Attacker=1-owner, Heading=nonnegative, NaturalHeading=nonnegative,
                               DockX=int, DockY=int, StartX=int, StartY=int, ApproachX=int, ApproachY=int,
                               FiringX=int, FiringY=int, LaunchTick=positive, ImpactTick=positive, HullLoss=positive)
            start = facts["StartX"], facts["StartY"]
            approach = facts["ApproachX"], facts["ApproachY"]
            firing = facts["FiringX"], facts["FiringY"]
            require(facts["NaturalHeading"] < 3600 and facts["Heading"] == (facts["NaturalHeading"] + cant) % 3600
                              and approach not in (start, (0, 0)) and firing != start
                              and facts["LaunchTick"] < facts["ImpactTick"], error)
        else:
            probe_observations(observations, selector)
        return

    verify_trail_group(observations, selector, TRAIL_CASES[selector][0])


def verify_trail_probe(observations, selector, result):
    require(result.get("CaseId") == selector and result.get("Passed") is True,
            f"Missing or changed executable result for {selector}")
    names = TRAIL_PROBE_PREDICATES[selector]
    rows = probe_observations(observations, selector, *names)
    for name, row in zip(names, rows, strict=True):
        owner, method, *variant = name.split("/")
        if owner == "BridgePermits":
            verify_trail_permit(name, method, variant, row)
        elif owner == "RecruitmentChecks":
            verify_trail_recruitment(name, method, variant, row)
        elif owner == "ConvoyDecision":
            verify_trail_convoy(name, method, row)
        elif owner == "PlayerSpan":
            compact, seat = method == "compact", int(variant[0][-1])
            shift = 237 if seat == 0 else -679
            verify_probe_facts(row, name, Seat=seat, Compact=compact, Shift=shift, FarShift=shift,
                               HiddenAtOpening=True, Scouted=True, Paid=positive_int,
                               ConstructionTicks=positive_int, Finished=True, Used=True, Tick=positive_int)
            require(row["Tick"] > row["ConstructionTicks"], f"Missing crossing movement for {name}")
        elif method == "span":
            seat = int(variant[0])
            verify_probe_facts(row, name, Seat=seat, Displacement=127 if seat == 0 else -113,
                               HeavyCrossed=True, Scouted=True, Restored=True, Paid=240 if seat == 0 else 300,
                               ControlTicks=90 if seat == 0 else 60, Tick=positive_int)
            require(row["Tick"] > 2 * row["ControlTicks"], f"Missing breach and repair for {name}")
        else:
            verify_probe_facts(row, name, Seat=int(variant[0]), Feature=nonnegative_int, Depleted=0,
                               OwnerCleared=True, Hidden=True, Scouted=True, Traversed=True,
                               ControlTicks=positive_int, Tick=positive_int)
            require(row["Tick"] > row["ControlTicks"], f"Missing grove traversal for {name}")
    if result.get("Complete") and selector in TRAIL_PROBE_SPANS:
        expected = []
        for name, row in zip(names, rows, strict=True):
            spans = TRAIL_PROBE_SPANS[selector].get(name, ())
            if not spans:
                continue
            if name.startswith("BridgePermits/"):
                ticks = (0, 0, row["PrimaryTick"] - row["ControlTick"])
            elif name.startswith("PlayerSpan/"):
                build = row["ConstructionTicks"]
                ticks = (build - 1, build - 1, 1, 1, row["Tick"] - build)
            elif name.startswith("FreeTerrain/"):
                build = row["ControlTicks"]
                ticks = (build, build, row["Tick"] - build)
            elif len(spans) == 1:
                ticks = (row["EndTick"] - row["StartTick"],)
            else:
                ticks = (row["ReservationTicks"], row["PackTicks"])
            expected.extend(zip(spans, ticks, strict=True))
        actual = [(span["Name"], span["LiveTicks"]) for span in result.get("Spans", ())]
        require(actual == expected and result.get("LiveTicks") == sum(ticks for _, ticks in expected),
                f"Missing, reordered or padded Trail gameplay ticks for {selector}")
    return {"children": list(TRAIL_PROBE_COUPLED[selector])}


def verify_trail_permit(name, method, variant, row):
    if method == "ReducedLimitRaces":
        near, cancel = variant[0] == "near", variant[1] == "cancel"
        old_price, new_price = (150, 120) if near else (120, 150)
        verify_probe_facts(row, name, Near=near, Cancel=cancel, Limit=1, OldOpen=not cancel,
                           NewOpen=cancel, OldStock=1000 if cancel else 1000-old_price,
                           NewStock=1000-new_price if cancel else 1000, PrimaryTick=positive_int,
                           ControlTick=1)
        require(row["PrimaryTick"] > row["ControlTick"], f"Missing paid footing settlement for {name}")
    elif method == "EmptyBreachSight":
        verify_probe_facts(row, name, Seat=int(variant[0]), PrimaryTick=56, ControlTick=56,
                           FirstDifference=-1, Breached=True, Intact=True, Rounds=0)
    else:
        seat = int(variant[0])
        verify_probe_facts(row, name, Seat=seat, Outer=nonnegative_int, Lower=nonnegative_int,
                           Price=120 if seat == 0 else 150, BuildTicks=90 if seat == 0 else 60,
                           OccupiedBankStock=1000, AvailableBankStock=850 if seat == 0 else 880,
                           Restarted=True, Hidden=True)
        require(row["Outer"] != row["Lower"], f"Reused the same field permit for {name}")


def verify_trail_recruitment(name, method, variant, row):
    if method == "RecruitmentRules":
        verify_probe_facts(row, name, Reopened=True, Tickets=2, Locked=True)
    elif method == "CombinedClaims":
        verify_probe_facts(row, name, Occupied=11, Queued=2, MobileLimit=9, SiteClaims=2, SiteLimit=1,
                           Stock=nonnegative_int, Held=nonnegative_int)
        require(row["Stock"] == row["Held"], "Paid claims changed the retained stock")
    elif method == "RecruitmentFloor":
        verify_probe_facts(row, name, Seat=int(variant[0]), Housed=1, Strength=6, Paid=60, Queued=1,
                           Stock=370, StartTick=nonnegative_int, EndTick=positive_int)
        require(row["EndTick"]-row["StartTick"] >= 4*30+2, f"Missing recruitment floor intervals for {name}")
    elif method == "RecruitmentConversion":
        verify_probe_facts(row, name, Seat=int(variant[0]), Occupied=nonnegative_int, Full=positive_int,
                           DonorRestored=True, Queued=0, Stock=0)
        require(row["Occupied"] == row["Full"]-1, f"Converted donor changed the surviving roster for {name}")
    elif method == "RecruitmentStudy":
        verify_probe_facts(row, name, Seat=int(variant[0]), Queued=1, Stock=470, StudyHeld=True)
    else:
        verify_probe_facts(row, name, Seat=int(variant[0]), ReservationTicks=0, PackTicks=6,
                           Stock=252, OwnerPaid=0, RivalPaid=0)


def verify_trail_convoy(name, method, row):
    if method == "ConvoyDeliveryLane":
        verify_probe_facts(row, name, Seat=1, Depot=positive_int, Lane=nonnegative_int, Cargo=7,
                           Rack=positive_int, Delivered=positive_int, FinalDelivered=positive_int,
                           RivalDelivered=0, StartTick=nonnegative_int, ReceiptTick=positive_int, EndTick=positive_int)
        require(row["Cargo"]+row["Rack"] == row["Delivered"] == row["FinalDelivered"] and
                row["StartTick"] < row["ReceiptTick"] == row["EndTick"]-30,
                "Numbered convoy delivery was not settled exactly once")
        return
    verify_probe_facts(row, name, Seat=int(method), Bridge=nonnegative_int, Approach=nonnegative_int,
                       ScoutTick=positive_int, InterruptedTick=positive_int, CounterTick=positive_int,
                       CarrierTick=positive_int, EscortTick=positive_int, ReceiptTick=positive_int, Load=7,
                       Rack=nonnegative_int, Delivered=positive_int, RivalDelivered=0, EndTick=positive_int)
    require(row["Bridge"] != row["Approach"] and
            row["ScoutTick"] < row["InterruptedTick"] <= row["CounterTick"] <
                min(row["CarrierTick"], row["EscortTick"]) and
            max(row["CarrierTick"], row["EscortTick"]) < row["ReceiptTick"] == row["EndTick"]-30 and
            row["Delivered"] == row["Load"]+row["Rack"], f"Missing paid escorted convoy progression for {name}")


def verify_trail_group(observations, selector, predicate):
    positive, nonnegative = positive_int, nonnegative_int
    if predicate.startswith("NorthConvoy/"):
        _, width, audience = predicate.split("/")
        seat = int(audience[-1])
        facts, = probe_observations(observations, selector, predicate)
        verify_probe_facts(facts, selector, Board=str, Survey=int, Compact=width == "compact", Seat=seat,
                           Slot=nonnegative, SpanCount=positive, OpenMask=list, DepartTick=nonnegative,
                           CarrierTick=positive, GuardTick=positive, PhysicalCarrierTick=positive,
                           PhysicalGuardTick=positive, Cargo=7, MaxGapMm=positive, Paid=nonnegative,
                           CentreExitTick=positive, PartialExitTick=positive, ParkedExitTick=positive)
        survey_identity(facts, selector)
        spans, slot, mask = facts["SpanCount"], facts["Slot"], facts["OpenMask"]
        require(len(mask) == (spans + 63) // 64 and all(uint64(word) for word in mask)
                          and mask[-1] >> ((spans - 1) % 64 + 1) == 0
                          and slot < spans and mask[slot // 64] & (1 << (slot % 64)),
                          f"Convoy used a closed field installation for {selector}")
        carrier, guard, physical_carrier, physical_guard = (
            facts[key] for key in ("CarrierTick", "GuardTick", "PhysicalCarrierTick", "PhysicalGuardTick"))
        partial, parked = facts["PartialExitTick"], facts["ParkedExitTick"]
        require(facts["DepartTick"] < min(carrier, guard, physical_carrier, physical_guard)
                          and max(guard, physical_guard) <= partial < parked
                          and max(carrier, physical_carrier, facts["CentreExitTick"]) <= parked,
                          f"Missing full escort clearance after crossing for {selector}")
        return

    _, audience, side = predicate.split("/")
    seat, sign = int(audience[-1]), int(side.removeprefix("side-"))
    receiver, ore, final = probe_observations(
        observations, selector, f"{predicate}/to-receiver", f"{predicate}/to-ore", f"{predicate}/complete")
    axes = dict(Board=str, Survey=int, Seat=seat, Side=sign)
    verify_probe_facts(final, selector, **axes, Held=True, HeldCargo=7, FinalCargo=0, FinalStock=7, StoppedEscort=0)
    identity = survey_identity(final, selector)
    last_arrival = 0
    for facts in (receiver, ore):
        verify_probe_facts(facts, selector, **axes, DepartTick=nonnegative, CarrierTick=positive, GuardTick=positive,
                           ArrivedTick=positive, MaxGapMm=positive, FinalGapMm=positive, Paid=7)
        carrier, guard = facts["CarrierTick"], facts["GuardTick"]
        require(survey_identity(facts, selector) == identity
                          and last_arrival <= facts["DepartTick"] < min(carrier, guard)
                          and max(carrier, guard) <= facts["ArrivedTick"] and facts["FinalGapMm"] <= facts["MaxGapMm"],
                          f"Crew journey changed its survey, progression or spacing for {selector}")
        last_arrival = facts["ArrivedTick"]


ROSTER_CASES = frozenset({
    "ROSTER_COMBAT.FieldRelations.Dislodge", "ROSTER_COMBAT.FieldRelations.Sweep",
    "ROSTER_COMBAT.EscortRelations", "ROSTER_COMBAT.RosterFocus", "ROSTER_COMBAT.RosterRelations",
    "ROSTER_COMBAT.RosterCrossfire", "ROSTER_COMBAT.RosterTruce.Withdrawal", "ROSTER_COMBAT.RosterTruce.HqLoss",
    "ROSTER_COMBAT.RosterTruce.PendingShot", "ROSTER_COMBAT.RosterElimination", "ROSTER_COMBAT.RosterMutualDestruction",
    "ROSTER_LIFETIME.service-event-age", "ROSTER_FINAL.loser-0", "ROSTER_FINAL.loser-1",
    "ROSTER_COAST.eight-seat-coastal", "ROSTER_FFA.seat-2-victory", "ROSTER_AI.eight-ai", "ROSTER_AI.mixed-eight",
    "ACTIVE_SEAT_READY.mixed-third-unready", "ACTIVE_SEAT_READY.retired-middle-slot",
    *(f"ROSTER_TEAMS.{size}-seats.sight-{sight}.control-{control}" for size in (4, 8)
      for sight in ("false", "true") for control in ("false", "true")),
})


STANDING_PREFIX = "RIDGE_SCENARIOS.DuelChecks.StandingChecks."


def standing_contracts():
    for seat in (0, 1):
        yield f"ServiceSight/seat-{seat}", f"ServiceSight.{seat}", ()
        for kind in ("repair", "ammunition"):
            yield f"ServiceCompetition-{kind}/seat-{seat}", f"ServiceCompetition.{kind.capitalize()}.{seat}", ()
            yield f"ServiceDemand-{kind}/seat-{seat}", f"ServiceDemand.{kind.capitalize()}.{seat}", ()
    yield "paid-recruitment-replacement", "PaidRecruitmentReplacement", ("standing-paid-recruitment", "standing-paid-replacement")
    yield "StandingDefence", "StandingDefence", ()
    yield "unsafe-trip", "UnsafeTrip", ("standing-unsafe-trip",)
    for mode in ("assigned", "reversed"):
        yield f"surveyed-threat-{mode}", f"SurveyedThreat{mode.capitalize()}", ("standing-surveyed-threat",)
    yield "unknown-and-loaded-carrier", "UnknownAndLoadedCarrier", ("standing-unknown-and-loaded-carrier",)
    yield "service-reserve-override", "ServiceReserveOverride", ("standing-service-reserve-override",)


STANDING_CASES = {STANDING_PREFIX + suffix: f"StandingChecks/{predicate}"
                  for predicate, suffix, _ in standing_contracts()}


def verify_standing_outcomes(selector, observations, result):
    reason = f"Missing or changed standing outcomes for {selector}"
    require(selector in STANDING_CASES and result.get("CaseId") == selector and result.get("Passed") is True, reason)
    name = STANDING_CASES[selector]
    facts, = probe_observations(observations, selector, name)
    branch = name.split("/")[1]
    if branch.startswith("Service"):
        seat = int(name[-1])
        if branch == "ServiceSight":
            verify_probe_facts(facts, selector, Seat=seat, Warnings=2, Scout=positive_int, State="Returning")
            return
        shared = dict(Seat=seat, Ammunition=branch.endswith("-ammunition"), Visited=positive_int, Roster=positive_int)
        if branch.startswith("ServiceCompetition"):
            verify_probe_facts(facts, selector, **shared, Original=positive_int, Reclaimed=positive_int,
                               Released="Unsafe", Replacement="Ready")
            require(facts["Reclaimed"] == facts["Original"], reason)
        else:
            verify_probe_facts(facts, selector, **shared, Warnings=16, Refused=16)
        require(facts["Visited"] == facts["Roster"], reason)
    elif branch == "paid-recruitment-replacement":
        verify_probe_facts(facts, selector, RecruitDebit=positive_int, TotalDebit=positive_int, Price=positive_int,
                           Queued=1, Maintain=0)
        require(facts["RecruitDebit"] == facts["Price"] and facts["TotalDebit"] == 2 * facts["Price"], reason)
    elif branch == "StandingDefence":
        verify_probe_facts(facts, selector, Guard=positive_int, Target=positive_int, Unarmed=positive_int,
                           Armed=positive_int, Scout=positive_int, State="Returning")
        require(facts["Target"] == facts["Unarmed"] and
                len({facts[key] for key in ("Guard", "Unarmed", "Armed", "Scout")}) == 4, reason)
    elif branch == "unsafe-trip":
        verify_probe_facts(facts, selector, Home=positive_int, Alternate=positive_int, Receiver=positive_int,
                           Cargo=7, Returning=True, Source=nonnegative_int, LoadNode=nonnegative_int, Credits=0)
        require(facts["Home"] == facts["Receiver"] != facts["Alternate"] and facts["Source"] == facts["LoadNode"], reason)
    elif branch.startswith("surveyed-threat-"):
        verify_probe_facts(facts, selector, Reversed=branch.endswith("-reversed"), RareVisible=True,
                           NodeId=lambda value: type(value) is int and value < 0, Cargo=0, State="Unsafe")
    elif branch == "unknown-and-loaded-carrier":
        verify_probe_facts(facts, selector, HiddenState="NoWork", Aboard=positive_int, Stopped=positive_int,
                           Cargo=0, Duty="Off")
        require(facts["Aboard"] == facts["Stopped"], reason)
    elif branch == "service-reserve-override":
        verify_probe_facts(facts, selector, Gain=positive_int, Amount=positive_int, Held=nonnegative_int,
                           Reserve=positive_int, Stock=nonnegative_int, State="Budget")
        require(facts["Gain"] == facts["Amount"] and facts["Stock"] < facts["Held"] == facts["Reserve"], reason)
    else:
        require(False, reason)


ENDINGS_ROOT = "case:public/RIDGE_ROLES/DuelChecks.Endings"
ENDINGS_PREFIX = "RIDGE_ROLES.DuelChecks.Endings."


def ending_contracts():
    for phase in ("hit", "miss", "concede"):
        name = f"LastGuardRound/{phase}"
        yield "LastGuardRound." + phase.capitalize(), name, name, True
    for seat in (0, 1):
        def spans(family, cases, *, ticket=None):
            branch = f"{family}/seat-{seat}"
            for suffix, owner, short in cases:
                name = branch + suffix
                yield ticket or f"{family}.{seat}", name, branch + owner, short

        for family in ("PaidLastSurveyor", "ReserveLastSurveyor"):
            yield from spans(family, (("", "", False),), ticket=f"Surveyors.{seat}")
        vessel = f"IsolatedVessels.{seat}"
        yield from spans("IsolatedVessel", (("/Ferry", "/Ferry", True), ("/Skimmer", "/Skimmer", True)), ticket=vessel)
        yield from spans("SpentSea", (("", "", True),), ticket=vessel)
        if seat == 0:
            yield vessel, "CutterWithReachableHQ/seat-0", "IsolatedVessel/seat-0/Cutter", True
        yield from spans("IsolatedVessel", (("/Cutter", "/Cutter", True),), ticket=vessel)
        yield from spans("LastPassengers", (("", "", True),))
        yield from spans("LastDelivery", (("/loading", "/retained-dock", False),
                                          ("/lost-dock", "/lost-dock", False),
                                          ("/retained-dock", "/retained-dock", False)))
        yield from spans("LastGuns", (("/ship-v-land", "/ship-v-land", False),
                                      ("/shore-v-boat", "/shore-v-boat", False),
                                      ("/broadside-immediate", "/broadside", False),
                                      ("/broadside", "/broadside", False),
                                      ("/short-gun", "/broadside", False),
                                      ("/short-gun-separated", "/broadside", False)))
        yield from spans("LastFacade", (("/1-mm", "/1-mm", False), ("/0-mm", "/0-mm", False)))
        yield from spans("LastPier", (("/20000", "/20000", False),
                                      ("/20000-stock", "/20000", False),
                                      ("/24000-hidden", "/24000", False),
                                      ("/24000", "/24000", False)))
        yield from spans("LastLaunch", (("", "", False),))
        yield from spans("LastStudy", (("/unpaid", "/unpaid", True), ("/paid", "/paid", False)))
        yield from spans("LastSalvage", (("/no-crew", "/no-crew", True), ("/crew", "/crew", False)))
        yield from spans("LastObserver", tuple((f"/rate-{rate}", "", True) for rate in (10, 37, 80)) +
                         (("/fresh", "", True),))
        yield from spans("RecoveryEdges", (("", "", False),), ticket="RecoveryEdges")
        yield from spans("TerminalVolley", tuple((f"/{mode}", f"/{mode}", True)
                                               for mode in ("simultaneous", "one-short", "complete")),
                         ticket="TerminalVolley")
    for phase in ("dawn", "clear"):
        yield "LastWatch", f"LastWatch/{phase}", f"LastWatch/{phase}", True


ENDINGS_SPANS, ENDINGS_OWNERS, ENDINGS_BINDINGS = {}, {}, {}
for ticket, span, predicate, short in ending_contracts():
    selector, leaf = ENDINGS_PREFIX + ticket, (ENDINGS_ROOT, predicate)
    ENDINGS_SPANS.setdefault(selector, []).append(span)
    ENDINGS_OWNERS.setdefault(selector, {}).setdefault(leaf, []).append(span)
    ENDINGS_BINDINGS[leaf] = selector, short


def verify_endings_outcomes(selector, observations, result):
    reason = f"Missing or changed ending outcomes for {selector}"
    require(selector in ENDINGS_SPANS and result.get("CaseId") == selector and result.get("Passed") is True, reason)
    names = ENDINGS_SPANS[selector]
    rows = probe_observations(observations, selector, *names)
    for name, row in zip(names, rows, strict=True):
        family, *axes = name.split("/")
        branch = axes[-1]
        finish, winner, dead = "Ongoing", None, False
        if family in ("IsolatedVessel", "SpentSea", "ReserveLastSurveyor") or (family, branch) in {
            ("LastGuardRound", "miss"), ("LastDelivery", "lost-dock"), ("LastDelivery", "retained-dock"),
            ("LastGuns", "short-gun-separated"), ("LastFacade", "1-mm"), ("LastPier", "20000"),
            ("LastStudy", "unpaid"), ("LastSalvage", "no-crew"),
        } or family == "LastObserver" and branch != "fresh":
            finish, dead = "Draw", True
        elif family == "LastGuardRound":
            finish, winner = "Victory", 1 if branch == "concede" else 0
        elif family == "RecoveryEdges" or family == "TerminalVolley" and branch == "one-short":
            finish, winner = "Victory", 1 - int(axes[0][-1])
        elif family == "TerminalVolley" and branch == "simultaneous":
            finish = "Draw"
        elif (family, branch) in {
            ("LastGuns", "shore-v-boat"), ("LastGuns", "broadside"), ("LastGuns", "short-gun"),
            ("LastFacade", "0-mm"), ("LastPier", "24000"), ("LastPier", "24000-hidden"),
        }:
            # These outcomes assert an actual hit. The hit can settle the match.
            finish = lambda value: type(value) is str and value in ("Ongoing", "Draw", "Victory")
            if row.get("Finish") == "Victory":
                winner = lambda value: type(value) is int and value in (0, 1)
            dead = bool
        verify_probe_facts(row, selector, Finish=finish, Winner=winner, DeadPosition=dead, Tick=positive_int)
        require(not row["DeadPosition"] or row["Finish"] == "Draw", reason)


def verify_roster_outcomes(selector, observations, result):
    reason = f"Missing or changed original roster outcomes for {selector}"
    require(selector in ROSTER_CASES and result.get("CaseId") == selector and result.get("Passed") is True, reason)
    provider, _, case = selector.partition(".")

    def facts(row, **expected):
        verify_probe_facts(row, selector, **expected)

    if case.startswith("FieldRelations."):
        operation = case.split(".")[1]
        dislodge = operation == "Dislodge"
        first, *admission, neutral, replay = probe_observations(
            observations, selector, "paired-hostile", *(f"field-admission-seat-{seat}" for seat in range(4)),
            "newly-neutral", "field-replay")
        facts(first, Operation=operation, TargetSeat=1, Dislodged=dislodge, SweepHits=0 if dislodge else positive_int)
        for seat, row in enumerate(admission):
            hostile = seat == 3
            facts(row, Operation=operation, Owner=0, TargetSeat=seat, Controller=1, Offered=hostile,
                  Accepted=hostile, Stage="Accepted" if hostile else "Refused", ControllerStage="Refused")
        facts(neutral, Operation=operation, Owner=0, Rival=3, Hostile=False, HullLoss=0, Effects=0)
        facts(replay, Operation=operation, Owner=0, Rival=3, LiveTick=positive_int, ReplayTick=positive_int)
        require(replay["LiveTick"] == replay["ReplayTick"], reason)
    elif case == "EscortRelations":
        escort, = probe_observations(observations, selector, "escort-threats")
        facts(escort, Viewer=0, Ally=1, Neutral=2, AllyHostile=False, NeutralHostile=False, Enemy=3,
              EnemyHostile=True, Guard=positive_int, Worker=positive_int, AimingAt=positive_int)
        require(escort["Guard"] != escort["Worker"] and escort["AimingAt"] in (escort["Guard"], escort["Worker"]), reason)
    elif case == "RosterFocus":
        private, watch, hit = probe_observations(observations, selector, "private-impact", "watch-impact", "hostile-focused-impact")
        facts(hit, Shooter=3, Victim=0, Nearer=2, Target=positive_int, Damage=positive_int, HullLoss=positive_int, NearerLoss=0)
        for view in (private, watch):
            facts(view, Seat=1, Source=-1, LaunchSerial=0, Target=hit["Target"], Damage=hit["Damage"])
        require(hit["Damage"] == hit["HullLoss"], reason)
    elif case == "RosterRelations":
        scan, indexed = probe_observations(observations, selector, "roster-combat-relations-scan", "roster-combat-relations-indexed")
        for active, row in enumerate((scan, indexed)):
            facts(row, Indexed=bool(active), GridRoster=bool(active), Shooter=0, Ally=1, Neutral=2, Victim=3,
                  Damage=positive_int, VictimLoss=positive_int, AllyLoss=0, NeutralLoss=0,
                  LaunchSerial=positive_int, ImpactSerial=nonnegative_int, ImpactSource=int, Gun=positive_int)
            require(row["Damage"] == row["VictimLoss"] and (row["ImpactSerial"], row["ImpactSource"]) in
                    ((0, -1), (row["LaunchSerial"], row["Gun"])), reason)
    elif case == "RosterCrossfire":
        hit, = probe_observations(observations, selector, "friendly-interception")
        facts(hit, Ally=1, Target=2, Damage=positive_int, AllyLoss=positive_int, TargetLoss=0, Credits=0)
        require(hit["Damage"] == hit["AllyLoss"], reason)
    elif case == "RosterTruce.Withdrawal":
        draw, = probe_observations(observations, selector, "last-hostile-withdrawal")
        facts(draw, ActiveMask=3, Finish="Draw", DeadPosition=True, SeekBefore=positive_int, ReplayInputs=positive_int)
        require(draw["SeekBefore"] < draw["ReplayInputs"], reason)
    elif case == "RosterTruce.HqLoss":
        draw, = probe_observations(observations, selector, "last-hostile-hq")
        facts(draw, ActiveMask=3, Finish="Draw", DeadPosition=True, DefendingShots=nonnegative_int, PendingShots=0)
    elif case == "RosterTruce.PendingShot":
        withdrawal, draw = probe_observations(observations, selector, "withdrawal-with-live-shot", "restored-final-shot")
        facts(withdrawal, ActiveMask=3, Finish="Ongoing", PendingShots=1)
        facts(draw, ActiveMask=3, Finish="Draw", DeadPosition=True, HullLoss=positive_int, PendingShots=0,
              LiveTick=positive_int, RestoredTick=positive_int)
        require(draw["LiveTick"] == draw["RestoredTick"], reason)
    elif case == "RosterElimination":
        exchange, = probe_observations(observations, selector, "surviving-exchange")
        facts(exchange, ActiveMask=0b1011, Finish="Ongoing", EliminatedHostile=False, Damage=positive_int, HullLoss=positive_int)
        require(exchange["Damage"] == exchange["HullLoss"], reason)
    elif case == "RosterMutualDestruction":
        draw, = probe_observations(observations, selector, "mutual-destruction")
        facts(draw, ActiveMask=0, Finish="Draw", DeadPosition=False, Actors=0, Lethal=4, SeatCount=4)
    elif provider == "ROSTER_LIFETIME":
        lifetime, = probe_observations(observations, selector, "service-event-expiry")
        facts(lifetime, Seats=8, Owner=7, Deadline=positive_int, Elapsed=positive_int, UnreadElapsed=positive_int,
              CurrentRepairs=0, HeldFullRepairs=1, HeldPrivateRepairs=1, LiveSerial=positive_int,
              UnreadSerial=positive_int, HeldSerial=positive_int)
        require(lifetime["Elapsed"] == lifetime["UnreadElapsed"] == lifetime["Deadline"] and
                lifetime["LiveSerial"] == lifetime["UnreadSerial"] >= lifetime["HeldSerial"], reason)
    elif provider == "ROSTER_FINAL":
        loser = int(case[-1])
        reports = probe_observations(observations, selector, "terminal-seat-0", "terminal-seat-1")
        for seat, report in enumerate(reports):
            facts(report, Seat=seat, Loser=loser, Winner=1-loser, Finish="Victory", RestoredWinner=1-loser,
                  OpeningSight=nonnegative_int, TerminalSight=nonnegative_int, OpeningActors=positive_int, TerminalActors=positive_int)
            require(report["OpeningSight"] == report["TerminalSight"] and report["OpeningActors"] == report["TerminalActors"], reason)
    elif provider == "ROSTER_COAST":
        reports = probe_observations(observations, selector, *(f"coastal-seat-{seat}" for seat in range(8)))
        for seat, report in enumerate(reports):
            facts(report, Seat=seat, DecodedSeat=seat, HomePad=nonnegative_int, ExpectedHome=nonnegative_int,
                  Spans=positive_int, LastField=nonnegative_int, Tick=2, RestoredTick=2, ColdTick=2)
            require(report["HomePad"] == report["ExpectedHome"] and report["Spans"] == reports[0]["Spans"] == report["LastField"] + 1, reason)
        require(len({report["HomePad"] for report in reports}) == 8, reason)
    elif provider == "ROSTER_FFA":
        victory, = probe_observations(observations, selector, "third-seat-victory")
        facts(victory, Seat=2, SightMask=4, ControlMask=4, Tick=2, ActiveMask=4, Winner=2, WireWinner=2, Finish="Victory", ReplayTick=2)
    elif provider == "ROSTER_AI":
        *reports, cursor, rewind = probe_observations(observations, selector,
            *(f"controller-seat-{seat}" for seat in range(8)), "controller-cursor", "controller-rewind")
        for seat, report in enumerate(reports):
            bot = case == "eight-ai" or seat % 2 == 1
            facts(report, Seat=seat, Controller="Computer" if bot else "Human",
                  Commit="Controller" if bot else "Player", HasDecision=bot)
        facts(cursor, Tick=1, Applied=positive_int, Before=positive_int)
        require(cursor["Applied"] == cursor["Before"], reason)
        facts(rewind, SeatCount=8, Tick=2, RestoredTick=2, RewindTick=0, RewindApplied=0, LastSeat=7)
    elif provider == "ROSTER_TEAMS":
        size, sight, control = case.split(".")
        count = int(size.split("-")[0])
        team, = probe_observations(observations, selector, "team-grants-and-survival")
        facts(team, SeatCount=count, Viewer=0, Ally=1, Enemy=count//2, Sight=sight == "sight-true",
              Control=control == "control-true", Retired=False, RestoredSight=False, WinningSeat=0, WinningTeam=0, Finish="Victory")
    elif case == "mixed-third-unready":
        ready, = probe_observations(observations, selector, "mixed-third-ready")
        facts(ready, HeldTick=0, Tick=1, ActiveMask=0b0111, AllActiveSeatsReady=True,
              ControllerSeat=1, Origin="Controller", ObserverTick=1, Full=False, SeatCount=3)
    else:
        ready, = probe_observations(observations, selector, "retired-middle-ready")
        facts(ready, HeldTick=0, Tick=1, ActiveMask=0b1101, AllActiveSeatsReady=True, SeatCount=4,
              Participant=True, RetiredActive=False, RestoredTick=1)
    return {"observations": len(observations)}


DUE_OUTCOME_CASES = frozenset("DUE_WORK." + name for name in (
    "RecordedFieldOrders", "IdleDueWork", "PaidDueWork", "LinkedProducerDeaths",
    "StaleMembership", "StandingProducers.Seat0", "StandingProducers.Seat1",
))
ORDER_BATCH_OUTCOME_CASES = tuple("ENGAGEMENT.OrderBatches" + name for name in (
    "Travel", "Growth", "PursuitInspection", "PursuitRetry", "PursuitStep",
))


def verify_due_or_order_outcome(selector, observations, result):
    reason = f"Missing or changed executable result for {selector}"
    require(result.get("CaseId") == selector and result.get("Passed") is True, reason)

    def facts(row, **expected):
        verify_probe_facts(row, selector, **expected)

    if selector in ORDER_BATCH_OUTCOME_CASES:
        suffix = selector.removeprefix("ENGAGEMENT.OrderBatches")
        names = {
            "Travel": ("order-inspection", "order-retry", "order-step"),
            "Growth": ("pursuit-growth",),
            "PursuitInspection": ("order-inspection",),
            "PursuitRetry": ("order-retry",),
            "PursuitStep": ("order-step",),
        }[suffix]
        for name, row in zip(names, probe_observations(observations, selector, *names), strict=True):
            pursuit = suffix != "Travel"
            if name == "order-inspection":
                facts(row, Pursuit=pursuit, Candidates=positive_int, Phase="Idle")
            elif name == "order-retry":
                facts(row, Pursuit=pursuit, UnchangedFaults=2, Writes=2, MatchesScan=True)
            elif name == "order-step":
                facts(row, Pursuit=pursuit, OpeningTick=1, SingleTick=2, ParallelTick=2, ReferenceTick=2,
                      Reports=8, LiveStorage=0)
            else:
                facts(row, InitialRows=positive_int, FinalRows=positive_int, Allocations=2, LiveStorage=0)
                require(row["FinalRows"] - row["InitialRows"] == 32, reason)
        return {"observations": len(observations)}

    require(selector in DUE_OUTCOME_CASES, reason)
    case = selector.removeprefix("DUE_WORK.")
    if case == "LinkedProducerDeaths":
        deaths, = probe_observations(observations, selector, "linked-producer-deaths")
        facts(deaths, Producers=2, Destroyed=2, Remaining=0, ExtraRebuilds=0)
        return {"observations": len(observations)}
    if case == "StaleMembership":
        wake, = probe_observations(observations, selector, "membership-wake")
        facts(wake, StaleWoke=False, CurrentWoke=True)
        return {"observations": len(observations)}
    if case.startswith("StandingProducers."):
        standing, = probe_observations(observations, selector, "standing-producers")
        facts(standing, Seat=int(case[-1]), Rebuilds=1, Goal=positive_int, Strength=positive_int,
              Fee=positive_int, StockSpent=positive_int, HomeQueued=1, YardQueued=0)
        require(standing["Goal"] == standing["Strength"] and standing["StockSpent"] == standing["Fee"], reason)
        return {"observations": len(observations)}

    arm = {"IdleDueWork": "idle", "PaidDueWork": "paid", "RecordedFieldOrders": "field"}[case]
    trailing = ("paid-clock",) if arm == "paid" else ()
    dense, indexed, replay, *clock = probe_observations(
        observations, selector, f"scan-{arm}", f"indexed-{arm}", "replay-equivalence", *trailing)
    facts(replay, ScanTick=positive_int, IndexedTick=positive_int,
          ScanReplayTick=positive_int, IndexedReplayTick=positive_int, SameArchive=True)
    require(len({replay[key] for key in ("ScanTick", "IndexedTick", "ScanReplayTick", "IndexedReplayTick")}) == 1, reason)
    if arm == "idle":
        count = dense.get("Actors")
        require(positive_int(count) and count % 2 == 0, reason)
        facts(dense, Actors=count, Terrain=2*count, Spans=count, Boarding=count, Work=count, Standing=count, Far=count//2)
        facts(indexed, Actors=count, Terrain=0, Spans=0, Boarding=0, Work=0, Standing=2, Far=0)
    elif arm == "field":
        count, fee = dense.get("Actors"), dense.get("Fee")
        require(positive_int(count) and positive_int(fee), reason)
        for row, first, final in ((dense, count, 2*count), (indexed, 1, 1)):
            facts(row, Actors=count, Fee=fee, Booked=fee, Walking=True, Approaching=True,
                  FirstSpan=first, FirstBoarding=first, FinalSpan=final, FinalBoarding=final,
                  Refunded=True, RemainingPayment=0, StillApproaching=False)
    else:
        duration = dense.get("Duration")
        require(positive_int(duration) and duration >= 2, reason)
        for row, scan in ((dense, True), (indexed, False)):
            facts(row, Duration=duration, Fee=positive_int, StockSpent=positive_int,
                  FirstCharge=1, FirstQueue=duration-1, SecondCharge=0, NewActors=1, RemainingJobs=0,
                  Ticket=positive_int, ReservationTicket=positive_int, CompletionTicket=positive_int,
                  ReservedAt=nonnegative_int, CompletedAt=positive_int,
                  ReservedPending=1, CompletedPending=0, Spawned=positive_int,
                  WorkAfterStop=nonnegative_int if scan else 0, FarAfterStop=nonnegative_int if scan else 2)
            require(row["StockSpent"] == row["Fee"] and row["Ticket"] == row["ReservationTicket"] == row["CompletionTicket"]
                    and row["CompletedAt"] - row["ReservedAt"] == duration
                    and row["CompletedAt"] + 1 == replay["IndexedTick"], reason)
        facts(clock[0], Initial=duration, AfterStep=duration-1, BadDuration=duration+1,
              BadTick=replay["IndexedTick"]+1, RemainingJobs=0, RemainingTicks=0)
    return {"observations": len(observations)}


LEGAL_EXPLORE = "LEGAL_EXPLORE"
LEGAL_EXPLORE_OWNER = "DuelChecks.LegalExploration"
LEGAL_EXPLORE_GROUPS = (
    ("OpeningSearch", (109, 113, 127), False, {"Gather", "Reserve"}),
    ("BridgeSearch", (73, 83, 89, 97), True, {"Stance", "Breach"}),
    ("FerrySearch", (101, 103, 107), False, {"Shelter", "Evacuate"}),
)
LEGAL_EXPLORE_FERRY = "FerrySearch/visible-authorized-live-ramp"
LEGAL_EXPLORE_SELECTED = "selected-opening-reissue-and-script"
LEGAL_EXPLORE_CHILDREN = (
    LEGAL_EXPLORE_FERRY, LEGAL_EXPLORE_SELECTED,
    *(f"{group}/{seed}" for group, seeds, _, _ in LEGAL_EXPLORE_GROUPS for seed in seeds),
    "ReductionControls",
)


def verify_legal_explore(observations):
    reason = "Changed Legal Explore world or controls"
    probe_observations(observations, LEGAL_EXPLORE, *LEGAL_EXPLORE_CHILDREN)
    rows = dict(observations)
    openings = []
    for group, seeds, staged, operations in LEGAL_EXPLORE_GROUPS:
        branches = [rows[f"{group}/{seed}"] for seed in seeds]
        for seed, branch in zip(seeds, branches, strict=True):
            verify_probe_facts(branch, LEGAL_EXPLORE, Seed=seed, Staged=staged, Survey=positive_int,
                               Opening=drill_fingerprint, Archive=drill_fingerprint, Final=drill_fingerprint,
                               InputCount=positive_int,
                               StartTick=nonnegative_int, EndTick=positive_int, Actions=list, Observed=dict)
            actions = branch["Actions"]
            require(all(type(action) is str for action in actions)
                    and len(set(actions)) == len(actions)
                    and {*operations, "Pause", "Step"} == set(actions)
                    and len(actions) <= branch["InputCount"] <= 32
                    and 0 < branch["EndTick"] - branch["StartTick"] <= 180, reason)
            observed = branch["Observed"]
            if group == "OpeningSearch":
                verify_probe_facts(observed, LEGAL_EXPLORE, Ordered=positive_int, Restored=positive_int)
                require(observed["Ordered"] < 50 and observed["Ordered"] == observed["Restored"], reason)
            elif group == "BridgeSearch":
                verify_probe_facts(observed, LEGAL_EXPLORE, Seen=True, OwnBridgeOpen=False, RivalBridgeOpen=True)
            else:
                verify_probe_facts(observed, LEGAL_EXPLORE, PrivateCrew=True, Evacuated=1,
                                   Cargo=positive_int, RetainedCargo=positive_int)
                require(observed["Cargo"] == observed["RetainedCargo"] == rows[LEGAL_EXPLORE_FERRY]["Cargo"], reason)
        starts = {(r["Opening"], r["Survey"], r["StartTick"]) for r in branches}
        require(len(starts) == 1, reason)
        openings.append(next(iter(starts)))
    require(len({stamp for stamp, _, _ in openings}) == 3, reason)

    ferry = rows[LEGAL_EXPLORE_FERRY]
    opening, survey, start = openings[-1]
    verify_probe_facts(ferry, LEGAL_EXPLORE, Opening=opening, Survey=survey, StartTick=start, Staged=False,
                       Archive=drill_fingerprint, EndTick=positive_int, Worker=nonnegative_int,
                       VisibleWorker=nonnegative_int, VisiblePassengers=0, WorkerDisclosed=False,
                       Evacuated=1, Cargo=positive_int, ReturnedCargo=positive_int)
    require(ferry["EndTick"] > start and ferry["Worker"] == ferry["VisibleWorker"]
            and ferry["Cargo"] == ferry["ReturnedCargo"], reason)

    selected = rows[LEGAL_EXPLORE_SELECTED]
    picked = max((rows[f"OpeningSearch/{seed}"] for seed in LEGAL_EXPLORE_GROUPS[0][1]),
                 key=lambda row: row["InputCount"])
    verify_probe_facts(selected, LEGAL_EXPLORE, Seed=picked["Seed"], Source=picked["Archive"],
                       InputCount=picked["InputCount"], DroppedPauseRefused=True, Original=picked["Final"],
                       Reissued=drill_fingerprint, Scripted=drill_fingerprint, ScriptInputs=picked["InputCount"])
    require(selected["Original"] == selected["Reissued"] == selected["Scripted"], reason)

    reduced = rows["ReductionControls"]
    verify_probe_facts(reduced, LEGAL_EXPLORE, Source=picked["Archive"], Branches=3, Groups=2,
                       OriginalCommands=2, ReducedCommands=1, ReducedAction="Rally",
                       ReducedArchive=drill_fingerprint, NeighborArchive=drill_fingerprint, Refusals=5,
                       ColdTick=positive_int, WarmTick=positive_int, ColdApplied=1, WarmApplied=1,
                       WrongSurveyRefused=True)
    require(reduced["ColdTick"] == reduced["WarmTick"]
            and len({reduced["Source"], reduced["ReducedArchive"], reduced["NeighborArchive"]}) == 3, reason)


def verify_mixed_engine_controls(provider, owners, observations):
    owner, names = MIXED_ENGINE_CONTROLS[provider]
    reason = f"Missing or changed coupled service assertions for {provider}"
    require(tuple(owners) == (owner,), reason)
    rows = probe_observations(observations, provider, *names)
    positive, nonnegative = positive_int, nonnegative_int
    if provider == "ACTOR_COLUMNS":
        packet, origin, dirty, bound, pose, packed = rows
        verify_probe_facts(packet, provider, Owner=positive, Observer=0, Full=positive, ObserverLoad=1)
        require(packet["Owner"] == packet["Full"], reason)
        verify_probe_facts(origin, provider, ForeignHandle=False, ColdRestore=True, Rows=positive)
        for row, is_bound in ((dirty, False), (bound, True)):
            verify_probe_facts(row, provider, Bound=is_bound, Live=0)
        for row, is_bound in ((pose, False), (packed, True)):
            verify_probe_facts(row, provider, Bound=is_bound, Live=0, Actors=positive)
        require(pose["Actors"] == packed["Actors"], reason)
    elif provider == "CANDIDATE_KERNEL":
        comparison, release = rows
        verify_probe_facts(comparison, provider, StartTick=nonnegative, SerialTick=positive,
                           HostTick=positive, PackedTick=positive, SeatCount=4, CombatWords=positive,
                           SightWords=positive, Failed=False, Live=0)
        require(comparison["StartTick"] + 2 ==
                comparison["SerialTick"] == comparison["HostTick"] == comparison["PackedTick"], reason)
        verify_probe_facts(release, provider, Live=0, HostBurst=0)
    elif provider == "HOST_CADENCE":
        cadence, *pressure = rows
        verify_probe_facts(cadence, provider, Aligned=12, Staggered=12, AlignedPeak=2,
                           StaggeredPeak=1, Notices=2, FinalDeferred=False)
        for index, (row, duration) in enumerate(zip(pressure, (1, 14, 12, 10, 16, 12), strict=True)):
            verify_probe_facts(row, provider, StartTick=nonnegative, EndTick=positive, ReferenceTick=positive,
                               Reports=positive, Seats=1 if index == 4 else 2,
                               PeakStride=1 if index == 0 else 4, RecoveryPolls=positive, SameReplay=True)
            polls = duration + 20
            full = row["Seats"] * polls
            require(row["EndTick"] == row["ReferenceTick"] == row["StartTick"] + polls and
                    (row["Reports"] == full and row["RecoveryPolls"] <= 6 if index == 0 else
                     row["Reports"] < full and row["RecoveryPolls"] <= 13), reason)
    else:
        reuse, transfer, retained = rows
        verify_probe_facts(reuse, provider, Physical=positive, Visible=positive, Audiences=9, Quiet=True)
        verify_probe_facts(transfer, provider, Before=3, After=5, PreviousSighting=positive,
                           CurrentSighting=positive, NewPrivate=True, OldPrivate=False)
        require(transfer["PreviousSighting"] != transfer["CurrentSighting"], reason)
        verify_probe_facts(retained, provider, OldHeading=0, CurrentHeading=1, Immutable=True, Retained=True)


def verify_mixed_scenario_controls(selector, observations, result):
    reason = f"Missing or changed coupled scenario assertions for {selector}"
    require(result.get("CaseId") == selector and result.get("Passed") is True, reason)
    names = MIXED_SCENARIO_CONTROLS[selector]
    rows = probe_observations(observations, selector, *names)
    if selector.endswith(".DivergenceChecks"):
        command, replay = rows
        verify_probe_facts(command, selector, Tick=5, Phase="Command", Applied=1, Inputs=1, Related=True)
        verify_probe_facts(replay, selector, Tick=7, Phase="Travel", Applied=2, Inputs=2, ReducedRelated=0, SameField=True)
    elif selector.endswith(".RosterChecks"):
        orders, restore = rows
        verify_probe_facts(orders, selector, Rows=positive_int, Commands=positive_int, Logged=positive_int,
                           OracleRows=positive_int, OracleIndexed=0)
        verify_probe_facts(restore, selector, Source=positive_int, Branch=positive_int, FreshIndexed=0)
        require(orders["Rows"] == orders["OracleRows"] == restore["Source"] == restore["Branch"] + 1 and
                orders["Commands"] == orders["Logged"] and orders["Commands"] < orders["Rows"], reason)
    else:
        admission, prerequisites, group, case = rows
        verify_probe_facts(admission, selector, SnapshotEvery=positive_int, FingerprintEvery=positive_int,
                           Attached=True, Managed=False, Host=True)
        verify_probe_facts(prerequisites, selector, Cases=["AssemblyBay", "StudyQuote"], Remaining=0)
        verify_probe_facts(group, selector, Suite="RULE_SITING", Histories=3, OriginalsIntact=True, Outputs=1)
        verify_probe_facts(case, selector, Family="ServiceFieldAction", Histories=1, OriginalsIntact=True)
    return {"children": list(names)}


def verify_direct_outcomes(provider, owners, observations, metric=None):
    """A returned suite certifies exactly the delegate(s) which ran."""
    reason = f"Missing or substituted direct verdict for {provider}"
    require(owners and observations and observations[-1][0] == "case-complete", reason)
    end = observations[-1][1]
    owner = {"Owner": owners[0]} if len(owners) == 1 else {"Owners": list(owners)}
    verify_probe_facts(end, provider, Passed=True, **owner)
    outcomes = observations[:-1]
    if provider.startswith("CONTENTION_"):
        return verify_contention(provider, outcomes)
    if provider in DIRECT_CONTROLS:
        selector = DIRECT_CONTROLS[provider]
        require(tuple(owners) == (selector.partition(".")[2],), reason)
        verify_control_members(selector, outcomes, metric)
    elif provider == "HISTORY_HOST":
        require(tuple(owners) == ("DuelChecks.HistoryHost",) and metric is None, reason)
        row, = probe_observations(outcomes, provider, "fresh-crossfire-source")
        verify_probe_facts(row, provider, Archive=drill_fingerprint, EndTick=positive_int, InputCount=positive_int,
                           Fingerprint=drill_fingerprint, SeatCount=8, Damage=positive_int)
        return dict(owners=tuple(owners), children=["fresh-crossfire-source"], sourceArchive=row["Archive"])
    elif provider == "CHECK_PARTITION":
        # This is a public membership query, never credit for the held games.
        from checkout_checks import opening_census
        require(tuple(owners) == ("Checks.CheckOpeningPartition",), reason)
        return dict(owners=tuple(owners), openingCoverage=opening_census(outcomes))
    elif provider == "DRILL_MANAGED":
        verify_drill_managed(provider, outcomes)
    elif provider == WATCH_PRESSURE:
        require(tuple(owners) == (WATCH_PRESSURE_OWNER,), reason)
        verify_watch_pressure(provider, outcomes)
    elif provider == LEGAL_EXPLORE:
        require(tuple(owners) == (LEGAL_EXPLORE_OWNER,), reason)
        verify_legal_explore(outcomes)
    elif provider == ARCHIVE_ASYNC:
        require(tuple(owners) == (ARCHIVE_ASYNC_OWNER,), reason)
        verify_archive_async(provider, outcomes)
    elif provider in MIXED_ENGINE_CONTROLS:
        verify_mixed_engine_controls(provider, owners, outcomes)
    elif provider in MIXED_PUBLICATIONS:
        actual_owner, names = MIXED_PUBLICATIONS[provider]
        require(tuple(owners) == (actual_owner,), reason)
        first, second = probe_observations(outcomes, provider, *names)
        if provider == "AUDIENCE_HANDOFFS":
            verify_probe_facts(first, provider, Seat=0, OwnerAccepted=True, ForeignSeatAccepted=False,
                               FullAccepted=False, Published=True)
            verify_probe_facts(second, provider, OldTick=0, CurrentTick=0, RestoredTick=0,
                               GrantBefore=True, GrantAfter=False, DraftDisplayed=False, DraftQueued=False,
                               StaleQueued=False, RestoredQueued=False, StrippedQueued=False)
        else:
            verify_probe_facts(first, provider, Audiences=9, Full=True, PrivateOpening=True)
            verify_probe_facts(second, provider, HeldSeat=3, CurrentSeat=5, HeldTick=positive_int,
                               CurrentTick=positive_int, HeldSighting=positive_int, CurrentSighting=positive_int,
                               HeldPacket=True, HeldOwnerPacket=True, CurrentPrivate=True, FormerPrivate=False)
            require(second["HeldTick"] == second["CurrentTick"] and
                    second["HeldSighting"] != second["CurrentSighting"], reason)
    elif provider == "SAVE_HOST":
        # Each actual host exit follows its own request and recording policy.
        expected = {
            "recover": ("Exited", "Confirmed", "Confirmed", "None", False, 2),
            "timeout": ("Escalated", "Unconfirmed", "Unconfirmed", "None", True, 0),
            "replay": ("Escalated", "None", "Unconfirmed", "None", True, 0),
            "full": ("Exited", "Failed", "Failed", "None", True, 0),
            "exit": ("Exited", "Unconfirmed", "None", "None", True, 0),
            "refuse": ("Exited", "Failed", "None", "None", True, 0),
            "developer": ("Exited", "None", "None", "Confirmed", False, 1),
        }
        rows = probe_observations(outcomes, provider, *("Storage/" + mode for mode in expected))
        for row, (exit_state, request, replay, capture, warning, entries) in zip(rows, expected.values(), strict=True):
            verify_probe_facts(row, provider, Exit=exit_state, Request=request, Replay=replay, Capture=capture,
                               Warning=warning, Entries=entries)
    else:
        require(not outcomes, reason)
    return tuple(owners)


WATCH_PRESSURE = "WATCH_PRESSURE"
WATCH_PRESSURE_OWNER = "DuelChecks.WatchPressure"
WATCH_FIRST_CONTACT = ("FarShore", "Custodians")
WATCH_READINGS = ("stock", "installed-reserve")
WATCH_PRESSURE_CHILDREN = (*(f"first-contact/{side}" for side in WATCH_FIRST_CONTACT), "SharedWatchRows",
                           *(f"HeldVolleys/{reading}" for reading in WATCH_READINGS))
# Independent oracles for the original WatchPressure assertions:
# RequiredDamagingWindows, the 50 ms observation window of 12 ticks and the
# paid service, which restores 7 in Full and seat 0 and none for seat 1.
WATCH_DAMAGING_WINDOWS = 16
WATCH_OBSERVATION_WINDOW = 12
WATCH_PAID_REPAIRS = (7, 7, 0)


def watch_limit_inputs():
    """Current bytes of the lightweight owners, read once per verification:
    the scale catalogue, RidgeCapacity and RidgeConfig."""
    import scale
    assets = scale.ROOT / "Crossing/Assets"
    return (scale.snapshot(scale.SOURCE), scale.snapshot(assets / scale.limits.CS["RidgeCapacity"]),
            scale.snapshot(assets / scale.limits.CS["RidgeConfig"]))


@lru_cache(maxsize=4)
def watch_limits(catalogue, capacity_source, config_source):
    """(BattleEvent.Limit, stock ObserverWindow) keyed by the owners' content.

    BattleEvent.Limit is RidgeCapacity.Contacts. The stock fixture applies
    RidgeConfig.Standard to the deployed paired roster. Independently of
    DuelTypes: ObserverWindow = max(ObserverFloor, SeatWindow), and SeatWindow =
    PairedSeats * (max(PairedMobileFloor, Capacity) + max(PairedSiteFloor, SiteLimit)).
    The standard Capacity and SiteLimit default to InitialMobile and InitialSites."""
    import scale
    contract = scale.limits
    cap = scale.decode(catalogue)["capacity"]
    fields = contract.constants(contract.block(contract.source_code(capacity_source.decode("utf-8-sig")),
                                               r"\bclass\s+RidgeCapacity\b", "RidgeCapacity"))

    def literal(name):
        value = fields.get(name)
        require(value is not None and re.fullmatch(r"[0-9]+", value) is not None,
                f"Missing literal RidgeCapacity.{name}")
        return int(value)

    seats, participants = literal("PairedSeats"), literal("Participants")
    _, owners = contract.owner_values(cap, seats, participants)
    # RidgeConfig keeps strings: its setting rows are matched like capacity_contract.inspect.
    config = "".join(re.sub(r"//[^\n]*|/\*.*?\*/", "", config_source.decode("utf-8-sig"), flags=re.S).split())
    initial = re.findall(r"(?:constint|,)InitialSites=([0-9]+)[,;]", config)
    require(len(initial) == 1 and len(re.findall(
                r'newRidgeSetting\("Forces","capacity","[^"]+",RidgeCapacity\.InitialMobile,', config)) == 1
            and len(re.findall(r'newRidgeSetting\("Buildings","siteLimit","[^"]+",InitialSites,', config)) == 1,
            "Standard capacity or site limit no longer defaults to its installed initial value")
    window = seats * (max(literal("PairedMobileFloor"), cap["initialMobile"]) +
                      max(literal("PairedSiteFloor"), int(initial[0])))
    return owners["Contacts"], max(owners["ObserverFloor"], window)


def watch_counts(value):
    """Full, seat 0 and seat 1, in that order."""
    return type(value) is list and len(value) == 3 and all(nonnegative_int(item) for item in value)


def distinct_pair(check):
    return lambda value: (type(value) is list and len(value) == 2 and all(check(item) for item in value)
                          and value[0] != value[1])


def verify_watch_pressure(selector, observations, *, inputs=None):
    """inputs replaces the owners' current bytes only for controlled tests."""
    contacts, stock_window = watch_limits(*(watch_limit_inputs() if inputs is None else inputs))
    reason = f"Missing or changed Watch pressure outcome for {selector}"
    *contact, shared, stock, installed = probe_observations(observations, selector, *WATCH_PRESSURE_CHILDREN)
    for side, row in zip(WATCH_FIRST_CONTACT, contact, strict=True):
        verify_probe_facts(row, selector, West=side, Draw=nonnegative_int, Tick=positive_int,
                           Decisions=positive_int, LaunchTick=positive_int, Guards=distinct_pair(positive_int),
                           Launches=distinct_pair(positive_int), Impacts=list)
        # Both AI orders step once per decision, the first of which launched.
        require(row["Tick"] == row["LaunchTick"] + row["Decisions"] - 1 and len(row["Impacts"]) == 2
                and all(type(hit) is dict for hit in row["Impacts"]), reason)
        for seat, hit in enumerate(row["Impacts"]):
            verify_probe_facts(hit, selector, Tick=positive_int, LaunchSerial=row["Launches"][seat],
                               Target=row["Guards"][1 - seat], Damage=positive_int)
            require(row["LaunchTick"] < hit["Tick"] <= row["Tick"], reason)

    verify_probe_facts(shared, selector, Tick=positive_int, Patrol=positive_int, Enemy=positive_int,
                       Home=positive_int, Worker=positive_int, Post=positive_int, First=dict, Next=dict, Shelter=dict)
    require(len({shared[key] for key in ("Patrol", "Enemy", "Home", "Worker", "Post")}) == 5, reason)
    verify_probe_facts(shared["First"], selector, WestEnemySighting=positive_int, FullEnemySighting=0,
                       EastHomeGrid=positive_int, FullHomeGrid=0, WestPatrolAttack=shared["Enemy"])
    verify_probe_facts(shared["Next"], selector, Tick=shared["Tick"], WestEnemyReported=False,
                       WestPatrolAttack=-1, FullPatrolAttack=shared["Enemy"], EastHomeGrid=0, ReattackAccepted=False)
    verify_probe_facts(shared["Shelter"], selector, WestWorkerBoarding=shared["Post"], EastWorkerBoarding=0,
                       WestPostHold=True, EastPostHold=False, NextWestPostHold=False, NextWestWorkerBoarding=0)

    for reading, row, threshold in zip(WATCH_READINGS, (stock, installed), (stock_window, contacts), strict=True):
        # Stock must pass exactly its audience window. The reserve must pass
        # exactly the installed BattleEvent.Limit.
        verify_probe_facts(row, selector, Threshold=threshold, Window=WATCH_OBSERVATION_WINDOW,
                           Frames=positive_int, Tick=positive_int, Seen=watch_counts, Deaths=watch_counts,
                           HitWindows=watch_counts,
                           Repairs=lambda value: watch_counts(value) and tuple(value) == WATCH_PAID_REPAIRS)
        require(row["Tick"] == row["Frames"] * row["Window"] and min(row["Seen"]) > threshold
                and min(row["Deaths"]) >= 1
                and WATCH_DAMAGING_WINDOWS <= min(row["HitWindows"]) and max(row["HitWindows"]) <= row["Frames"],
                f"Insufficient or changed {reading} Watch pressure for {selector}")
    return {"readings": len(WATCH_READINGS), "installedLimit": contacts, "stockWindow": stock_window}


ARCHIVE_ASYNC = "ARCHIVE_ASYNC"
ARCHIVE_ASYNC_OWNER = "DuelChecks.ArchiveAsyncChecks"
ARCHIVE_ASYNC_NAMES = ("status-pipe", "held-writes", "terminal-seal", "publication-loss")
# Independent wire oracle for the status-only frame: Int32 version, mode
# byte, then "unread" as a 7-bit length prefix and six ASCII bytes.
ARCHIVE_STATUS_VERSION = 4
ARCHIVE_STATUS_HEADER = ARCHIVE_STATUS_VERSION + 1
ARCHIVE_STATUS_FRAME = ARCHIVE_STATUS_HEADER + 1 + len("unread")
# HostLibrary.Connect refuses a stale version after reading it and an invalid
# mode after reading it. RejectRecording accepts only this refusal type.
ARCHIVE_REFUSAL = "System.IO.InvalidDataException"
# The original cuts: OpenStorageGame reaches tick 1, the queued save pins
# tick 2 and the held pressure runs at tick 3.
ARCHIVE_PINNED_TICK, ARCHIVE_HELD_TICK = 2, 3
# RidgeChecks.Ready is new Directive(Maneuver.Commit, 1); the concession has no payload.
ARCHIVE_ORDER = dict(Unit=0, X=0, Y=0, Heading=0, Flags=0, X2=0, Y2=0)
ARCHIVE_READY = dict(ARCHIVE_ORDER, Action="Commit", Unit=1)
ARCHIVE_CONCEDE = dict(ARCHIVE_ORDER, Action="Concede")
# Indices into the test's table of CapturePending, CaptureSaved, CaptureUnavailable.
CAPTURE_PENDING, CAPTURE_SAVED, CAPTURE_UNAVAILABLE = range(3)
# The original owner replies: the first admitted write finds no space, the
# queued and later saves complete. One write per admitted request.
ARCHIVE_REPLIES = ["SPACE", "SAVED", "SAVED"]
ARCHIVE_TITLES = ["Second", "Third"]


def archive_digest(value):
    return type(value) is str and re.fullmatch(r"[0-9A-Fa-f]{64}", value) is not None


def capture_codes(*expected):
    return lambda value: (type(value) is list and all(type(code) is int for code in value)
                          and value == list(expected))


def verify_archive_replay(replay, selector):
    """A real replay of the terminal recording reaches the retiring host state."""
    require(type(replay) is dict, f"Missing terminal replay for {selector}")
    verify_probe_facts(replay, selector, EndTick=positive_int, InputCount=3, ExpectedTick=replay.get("EndTick"),
                       Ready=dict, Inputs=list, Winner=1, State=archive_digest, Expected=replay.get("State"))
    # The owner's Ready and each recorded order are complete Directives.
    verify_probe_facts(replay["Ready"], selector, **ARCHIVE_READY)
    inputs = replay["Inputs"]
    require(len(inputs) == 3 and all(type(row) is dict for row in inputs),
            f"Wrong terminal recording inputs for {selector}")
    for row, seat, order in zip(inputs, (0, 1, 0), (ARCHIVE_READY, ARCHIVE_READY, ARCHIVE_CONCEDE), strict=True):
        verify_probe_facts(row, selector, Origin="Player", Seat=seat, Order=dict, Accepted=True)
        verify_probe_facts(row["Order"], selector, **order)
    return replay


def verify_archive_async(selector, observations):
    status, held, terminal, loss = probe_observations(observations, selector, *ARCHIVE_ASYNC_NAMES)
    reason = f"Missing or changed archive handoff outcome for {selector}"

    # Stale and invalid private frames are refused before the path; the
    # current status-only frame consumes exactly its header and admits nothing.
    verify_probe_facts(status, selector, Frames=list)
    frames = status["Frames"]
    require(len(frames) == 3 and all(type(row) is dict for row in frames), reason)
    version = frames[0].get("Version")
    require(positive_int(version), reason)
    for row, wanted, mode, consumed, error in zip(
            frames, (version, version - 1, version), (0, 0, 2),
            (ARCHIVE_STATUS_HEADER, ARCHIVE_STATUS_VERSION, ARCHIVE_STATUS_HEADER),
            (None, ARCHIVE_REFUSAL, ARCHIVE_REFUSAL), strict=True):
        verify_probe_facts(row, selector, Version=wanted, Mode=mode, Length=ARCHIVE_STATUS_FRAME,
                           Consumed=consumed, Error=error)

    # A held first write fences later saves; pressure queues one capture,
    # and recovery writes the exact pinned cut and the later live cut.
    verify_probe_facts(held, selector, FenceWaiting=0, QueuedWaiting=1, PinnedTick=ARCHIVE_PINNED_TICK,
                       PinnedArchive=archive_digest, QueuedArchive=held.get("PinnedArchive"),
                       HeldCalls=1, HeldReplies=0, HeldWaiting=1, HeldTick=ARCHIVE_HELD_TICK,
                       Replies=ARCHIVE_REPLIES, Writes=len(ARCHIVE_REPLIES), LiveTick=ARCHIVE_HELD_TICK,
                       Titles=ARCHIVE_TITLES, Queued=dict, Later=dict)
    verify_probe_facts(held["Queued"], selector, EndTick=ARCHIVE_PINNED_TICK, InputCount=nonnegative_int,
                       Archive=held["PinnedArchive"])
    verify_probe_facts(held["Later"], selector, EndTick=ARCHIVE_HELD_TICK, InputCount=nonnegative_int)
    require(held["Queued"]["InputCount"] <= held["Later"]["InputCount"], reason)

    # Two seals commit one more write. The terminal result is ready before
    # the held disk, then publication reports saved and retires its spool.
    verify_probe_facts(terminal, selector, Writes=held["Writes"] + 1, Detached=True, Winner=1,
                       SealStatuses=capture_codes(CAPTURE_PENDING),
                       Statuses=capture_codes(CAPTURE_PENDING, CAPTURE_SAVED),
                       Published=1, Spool=0, Replay=dict)
    verify_archive_replay(terminal["Replay"], selector)

    # A refused publication exposes nothing and reports unavailable. The
    # preserved spool is the complete exact cut and replays to the same state.
    verify_probe_facts(loss, selector, Writes=1, Published=0,
                       Statuses=capture_codes(CAPTURE_PENDING, CAPTURE_UNAVAILABLE),
                       Spools=1, Recovered=dict, Replay=dict)
    replay = verify_archive_replay(loss["Replay"], selector)
    verify_probe_facts(loss["Recovered"], selector, Complete=True, Segments=1, EndTick=replay["ExpectedTick"],
                       EndApplied=replay["InputCount"], Applied=replay["InputCount"])
    return {"frames": len(frames), "writes": terminal["Writes"]}


def verify_contention(selector, observations):
    reason = f"Missing or changed original Contention outcomes for {selector}"
    match = re.fullmatch(r"CONTENTION_([1-7])", selector)
    require(match is not None, reason)
    pair = int(match[1])
    facts, = probe_observations(observations, selector, "ContentionMatch")
    verify_probe_facts(facts, selector, Pair=pair, FrameCount=positive_int, FirstDifferentTick=int,
                       IntentionalShift=bool, Same=dict, Offset=dict)

    def fingerprint(value):
        return type(value) is str and re.fullmatch(r"[0-9A-F]{64}", value) is not None

    same, later = facts["Same"], facts["Offset"]
    steps = facts["FrameCount"]
    for arm in (same, later):
        verify_probe_facts(arm, selector, Map=str, Seed=lambda value: value is None or type(value) is int,
                           PeakTick=positive_int, OtherTick=positive_int, ThroughTick=positive_int,
                           PeakCount=positive_int, OtherCount=positive_int, EventCount=nonnegative_int,
                           Backlog=nonnegative_int, PendingEnd=0, DrainTick=int, QuietTicks=nonnegative_int,
                           OpeningFingerprint=fingerprint, PlayerInputsFingerprint=fingerprint,
                           StateFingerprint=fingerprint, ArchiveFingerprint=fingerprint, ReplayFramesVerified=steps)
        require(re.fullmatch(r"[0-9A-F]{8}", arm["Map"])
                and arm["ThroughTick"] - arm["PeakTick"] + 1 == steps
                and 10 <= arm["QuietTicks"] <= arm["ThroughTick"] - arm["OtherTick"] - (2 if pair == 6 else 0)
                and arm["DrainTick"] == (arm["OtherTick"] if pair == 5 else -1), reason)

    matched = ("Map", "Seed", "PeakTick", "ThroughTick", "PeakCount", "OtherCount", "EventCount", "Backlog",
               "OpeningFingerprint", "PlayerInputsFingerprint")
    peak_tick = same["PeakTick"]
    offset = later["OtherTick"] - peak_tick
    shifted = same["ArchiveFingerprint"] != later["ArchiveFingerprint"]
    require(all(same[key] == later[key] for key in matched) and same["OtherTick"] == peak_tick
            and 0 < offset < steps and facts["IntentionalShift"] == shifted
            and facts["FirstDifferentTick"] == (peak_tick if shifted else -1)
            and (shifted or same["StateFingerprint"] == later["StateFingerprint"]), reason)
    peak, other = same["PeakCount"], same["OtherCount"]
    work = (peak >= 3 and other == 1, (peak, other) == (2, 1), (peak, other) == (2, 8),
            (peak, other) == (1, 32), peak > 20, peak >= 32 and other == 3, (peak, other) == (2, 70))
    require(work[pair - 1], reason)
    return dict(stepsPerArm=steps, offsetTicks=offset, shifted=shifted)
