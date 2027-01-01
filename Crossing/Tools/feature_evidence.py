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
    return (selector in FLIGHT_CASES or selector in TRAIL_CASES or selector in ROSTER_CASES or selector in SCOUT_CASES or
            selector.startswith(("COAST_OPENING.", "ROLE_SURVEY.", "OPPOSED_COAST.")))


def verify_observations(selector, observations, result):
    if selector in ROSTER_CASES:
        return verify_roster_outcomes(selector, observations, result)
    if selector in SCOUT_CASES:
        return verify_scout_outcomes(observations, selector, result)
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


def verify_direct_outcomes(provider, owners, observations):
    """A returned suite certifies exactly the delegate(s) which ran."""
    reason = f"Missing or substituted direct verdict for {provider}"
    require(owners and observations and observations[-1][0] == "case-complete", reason)
    end = observations[-1][1]
    owner = {"Owner": owners[0]} if len(owners) == 1 else {"Owners": list(owners)}
    verify_probe_facts(end, provider, Passed=True, **owner)
    outcomes = observations[:-1]
    if provider.startswith("CONTENTION_"):
        return verify_contention(provider, outcomes)
    if provider == "SAVE_HOST":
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
