"""Derive scoped evidence from raw probes. A requested mode is never a result."""
from math import isfinite
import re

from workspace import require, unique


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
    require(current, f"Missing HDR probe for {scope}. Display availability and capture format alone are insufficient")
    require(locked, "Missing HDR output measurement boundary")
    return current


def fixed(features):
    """Generations identify transitions within a run, not across independent launches."""
    display = {k: v for k, v in features["hdrPresentation"].items() if k != "generation"}
    return dict(features, hdrPresentation=display)
