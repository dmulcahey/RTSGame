"""Compare a fixed Atlas annotation to a registered render. No fitting or resampling."""

import json
import math
import statistics
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw


GUIDES = {
    "iou": 0.95,
    "held_out_median": 0.015,
    "critical_max": 0.03,
    "max_ratio_error": 0.03,
    "max_angle_error_deg": 3.0,
}


def point(pair):
    x, y = pair
    if not (math.isfinite(x) and math.isfinite(y)):
        raise ValueError("Nonfinite pixel coordinate")
    return x, y


def polygon(mask, vertices, value):
    if len(vertices) < 3:
        raise ValueError("A polygon needs at least three vertices")
    ImageDraw.Draw(mask).polygon([point(p) for p in vertices], fill=value)


def exclusions(config):
    """Keep original plate pixels. Trace only the static figure's visible footprint."""
    return config.get('exclude', []) + config.get('static_humans', [])


def segment(a, b):
    if a == b:
        return None
    return math.dist(a, b), math.degrees(math.atan2(b[1]-a[1], b[0]-a[0]))


def measurements(config, reference, projected, usable, kind):
    rows = []
    for names in config.get(kind, []):
        if len(names) != (4 if kind == "ratios" else 2):
            raise ValueError(f"Invalid {kind} definition {names}")
        row = {"names": names}
        rows.append(row)
        if not all(usable[name] for name in names):
            row["unavailable"] = "Excluded or missing endpoint"
            continue
        for key, points in [("reference", reference), ("projected", projected)]:
            pairs = [segment(points[a], points[b]) for a, b in zip(names[::2], names[1::2])]
            if None in pairs:
                row["unavailable"] = f"Collapsed {key} segment"
                break
            row[key] = pairs[0][0]/pairs[1][0] if kind == "ratios" else pairs[0][1]
        else:
            a, b = row["reference"], row["projected"]
            if kind == "ratios":
                row["relative_error"] = abs(b/a - 1)
            else:
                row["error_deg"] = abs((b-a+180) % 360-180)
    return rows


def score(directory: Path):
    """Write native-sized diagnostic images and return the same report as score.json."""
    directory = Path(directory)
    path = directory / "score.json"
    if path.exists():
        path.unlink()  # A failed rerun must not advertise old metrics.
    config = json.loads((directory / "config.json").read_text())
    projected = {name: point(xy) for name, xy in
                 json.loads((directory / "projected.json").read_text()).items()}
    with Image.open(directory / "original.png") as original:
        base = original.convert("RGB")
    w, h = base.size
    with Image.open(directory / "clay.png") as clay, Image.open(directory / "mask.png") as mask:
        if any(im.size != base.size or im.mode != "RGBA" for im in [mask, clay]):
            raise ValueError("Clay and mask must be RGBA at native plate dimensions")
        candidate = np.asarray(mask.getchannel("A")) >= 128
        Image.blend(base.convert("RGBA"), Image.alpha_composite(base.convert("RGBA"), clay),
                    .5).convert("RGB").save(directory / "overlay.png")

    outline = config["outline"]
    xs, ys = zip(*map(point, outline))
    if min(xs) < 0 or min(ys) < 0 or max(xs) > w or max(ys) > h:
        raise ValueError("Outline exceeds native bounds")
    diagonal = math.hypot(max(xs)-min(xs), max(ys)-min(ys))
    if diagonal == 0:
        raise ValueError("Empty reference extent")
    ref = Image.new("L", base.size)
    ignored = Image.new("L", base.size)
    polygon(ref, outline, 255)
    for hole in config.get("holes", []):
        polygon(ref, hole, 0)
    for area in exclusions(config):
        polygon(ignored, area, 255)
    ref.save(directory / "reference-mask.png")
    ignored.save(directory / "exclusion-mask.png")
    region = np.asarray(ref) > 0
    skip = np.asarray(ignored) > 0
    missing = region & ~candidate & ~skip
    extra = candidate & ~region & ~skip
    overlap = region & candidate & ~skip
    diff = np.zeros((h, w, 3), dtype=np.uint8)
    diff[overlap] = (90, 105, 118)
    diff[missing] = (250, 88, 45)
    diff[extra] = (0, 207, 239)
    diff[skip] = (149, 94, 199)
    Image.fromarray(diff).save(directory / "silhouette-diff.png")
    tp, fn, fp = (int(a.sum()) for a in (overlap, missing, extra))
    warnings = []
    if not tp + fn:
        warnings.append("No reference area survives exclusions")
    if not tp + fp:
        warnings.append("Empty visible render mask")
    confidence = config.get("confidence", "unknown")
    if confidence in ("low", "unknown"):
        warnings.append("Uncertain reference or camera registration. No verdict.")

    draw = ImageDraw.Draw(base)
    reference, usable, rows = {}, {}, {}
    for name, item in config["landmarks"].items():
        x, y = reference[name] = point(item["pixel"])
        role = item["role"]
        if role not in ("fit", "check", "critical"):
            raise ValueError(f"Invalid landmark role {role}")
        row = rows[name] = {"role": role, "reference": [x, y]}
        if not (0 <= x < w and 0 <= y < h):
            raise ValueError(f"Reference landmark outside plate {name}")
        if skip[int(y), int(x)] or name not in projected:
            row["unavailable"] = "Excluded" if name in projected else "Missing projection"
            usable[name] = False
            warnings.append(f"{name} {row['unavailable']}")
            continue
        usable[name] = True
        u, v = projected[name]
        distance = math.hypot(u-x, v-y)
        row.update(projected=[u, v], dx=u-x, dy=v-y, pixels=distance,
                   normalized=distance/diagonal)
        draw.line((x, y, u, v), fill="yellow", width=2)
        draw.ellipse((x-4, y-4, x+4, y+4), outline="orange", width=2)
        draw.line((u-3, v, u+3, v), fill="cyan", width=2)
        draw.line((u, v-3, u, v+3), fill="cyan", width=2)
        draw.text((x+6, y-10), name, fill="white", stroke_width=1, stroke_fill="black")
    base.save(directory / "landmark-offsets.png")
    fit = [reference[n] for n in rows if usable[n] and rows[n]["role"] == "fit"]
    if len(set(fit)) < 4 or np.linalg.matrix_rank(np.array(fit)-fit[0]) < 2:
        warnings.append("Fewer than four distinct noncollinear fit anchors")
    held = [r["normalized"] for r in rows.values() if r["role"] != "fit" and "normalized" in r]
    critical = [r["normalized"] for r in rows.values() if r["role"] == "critical" and "normalized" in r]
    ratios = measurements(config, reference, projected, usable, "ratios")
    angles = measurements(config, reference, projected, usable, "angles")
    if any("unavailable" in r for r in ratios + angles):
        warnings.append("Incomplete segment evidence")
    report = dict(asset=config["asset"], confidence=confidence, verdict=None,
                  reference_diagonal_px=diagonal, size=[w, h],
                  pixels=dict(overlap=tp, missing=fn, extra=fp, excluded=int(skip.sum()),
                              excluded_reference=int((region & skip).sum())),
                  iou=tp/(tp+fn+fp) if tp+fn else None,
                  held_out_median=statistics.median(held) if held else None,
                  critical_max=max(critical, default=None), held_out_count=len(held),
                  critical_count=len(critical), landmarks=rows, ratios=ratios, angles=angles,
                  max_ratio_error=max((r["relative_error"] for r in ratios if "relative_error" in r), default=None),
                  max_angle_error_deg=max((r["error_deg"] for r in angles if "error_deg" in r), default=None),
                  illustrative_only=GUIDES, warnings=warnings)
    summary = [f"{report['asset']} • confidence {confidence} • diagnostics only, no verdict",
               "Illustrative guides only. Distances use the reference outline bounding-box diagonal.",
               "Held out includes check and critical. Angles clockwise from +X in native pixels."]
    for key, guide in GUIDES.items():
        value = report[key]
        display = f"{value:.5f}" if value is not None else "unavailable"
        summary.append(f"{key} {display} (guide {'>=' if key == 'iou' else '<='} {guide})")
    ranked = sorted(((r["pixels"], name) for name,r in rows.items()
                     if r["role"] != "fit" and "pixels" in r), reverse=True)
    for distance, name in ranked[:3]:
        summary.append(f"{name} offset {distance:.1f} px")
    summary.extend(["Diff: orange missing, cyan extra, grey shared, purple excluded.",
                    "Landmarks: orange reference, cyan projection, yellow displacement.", *warnings])
    (directory / "summary.txt").write_text("\n".join(summary)+"\n")
    path.write_text(json.dumps(report, indent=2, allow_nan=False)+"\n")
    return report


if __name__ == "__main__":
    target = Path(sys.argv[1])
    score(target)
    print((target / "summary.txt").read_text(), end="")
