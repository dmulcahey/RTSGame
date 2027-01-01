"""Derive scoped evidence from raw probes. A requested mode is never a result."""
from math import isfinite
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
       for seat in (0, 1) for side, sign in (("West", -1), ("East", 1))},
}
OFF_CHART_OPENINGS = {
    "OffChart.Detached615": (615, True, 1, True),
    "OffChart.Detached615Wide": (615, False, 1, True),
    "OffChart.Mainland68231.0": (68231, True, 0, False),
    "OffChart.Mainland68231.1": (68231, True, 1, False),
    "OffChart.Mainland0.1": (0, True, 1, False),
}
# This regression covers the reopened 68231 wide survey. Each executed draw
# also reports the live count so a change to the survey cannot go unnoticed.
ROLE_SURVEY_DRAWS = 240
LANDING_OBSTACLES = ("Ferry", "Worker", "Heavy")

def observed_case(selector):
    return (selector in FLIGHT_CASES or selector in TRAIL_CASES or
            selector.startswith(("COAST_OPENING.", "ROLE_SURVEY.", "OPPOSED_COAST.")))


def verify_observations(selector, observations, result):
    if selector in FLIGHT_CASES or selector in TRAIL_CASES:
        return verify_flight_trail_outcomes(observations, selector, result)
    return verify_role_coast_outcome(observations, selector)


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
        def pair(value, element):
            return type(value) is list and len(value) == 2 and all(element(item) for item in value)

        for seat, seed in enumerate((116658273, 249806689)):
            area = take(f"covered-region-seat-{seat}", Seat=seat, Seed=seed,
                        Covered=lambda value: pair(value, nonnegative),
                        Usable=lambda value: pair(value, lambda item: type(item) is bool))
            require(any(count > 0 and not usable for count, usable
                                  in zip(area["Covered"], area["Usable"], strict=True)), error)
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
    else:
        require(False, error)

    require(position == len(observations), error)


def probe_observations(observations, selector, *names):
    require([name for name, _ in observations] == list(names) and len(set(names)) == len(names),
                      f"Missing, repeated or substituted observations for {selector}")
    return [facts for _, facts in observations]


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


def uint64(value):
    return nonnegative_int(value) and value < 1 << 64


def survey_identity(facts, selector):
    stamp = facts["Survey"]
    code = facts["Board"]
    require(uint64(stamp) and stamp > 0 and code == f"{(stamp ^ (stamp >> 32)) & 0xffffffff:08X}",
                      f"Invalid survey identity for {selector}")
    return code, stamp


def verify_role_coast_outcome(observations, selector):
    provider, _, suffix = selector.partition(".")
    error = f"Missing or changed original probe outcomes for {selector}"
    if provider == "COAST_OPENING":
        return verify_coast_opening_outcome(observations, selector, error)
    parts = suffix.split(".")
    method = parts[0]
    positive, nonnegative = positive_int, nonnegative_int
    if provider == "ROLE_SURVEY":
        if method == "OccupiedWorkshopApproach":
            facts, = probe_observations(observations, selector, "occupied-workshop-approach")
            verify_probe_facts(facts, selector, Patrol=positive, Paid=positive, Tick=positive)
        elif method == "RotatedRamp":
            facts, = probe_observations(observations, selector, "rotated-ramp")
            def distance(value):
                return type(value) in (int, float) and value >= 0

            verify_probe_facts(facts, selector, Reach=positive, NearDistance=distance, FarDistance=distance,
                               Fitted=True, FarFitted=False)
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
            return survey_identity(facts, selector)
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

    predicate, _ = TRAIL_CASES[selector]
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
