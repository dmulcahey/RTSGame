"""Native pixel material-region diagnostics. Numbers carry no acceptance verdict."""
import argparse
import hashlib
import json
from pathlib import Path
import sys

import numpy as np
from PIL import Image, ImageDraw

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mesh_policy import leaked_renderer


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def mask(size, region):
    """Coordinates are integer pixel centers, top left origin, polygon edges included."""
    target = Image.new("1", size)
    draw = ImageDraw.Draw(target)
    for kind, fill in (("include", 1), ("exclude", 0)):
        for points in region.get(kind, []):
            if len(points) < 3 or any(len(p) != 2 or any(type(x) != int or not 0 <= x < n
                                                        for x, n in zip(p, size)) for p in points):
                raise ValueError(f"bad {kind} polygon")
            draw.polygon([tuple(p) for p in points], fill)
    result = np.asarray(target)
    if not result.any():
        raise ValueError("empty material region")
    return result


def correlation(y, roi, dx, dy):
    """Self-similarity at a declared offset, counting only pairs inside the region."""
    h, w = roi.shape
    if any(type(v) != int for v in (dx, dy)) or not (0 <= dx < w and 0 <= dy < h and dx + dy):
        raise ValueError("invalid shift")
    a, b = np.s_[:h-dy, :w-dx], np.s_[dy:, dx:]
    paired = roi[a] & roi[b]
    left, right = y[a][paired], y[b][paired]
    r = np.corrcoef(left, right)[0, 1] if len(left) > 2 and left.std() and right.std() else None
    return dict(pairs=len(left), correlation=r)


def measure(rgb, roi, shifts=()):
    rows, cols = np.nonzero(roi)
    span = np.s_[rows.min():rows.max()+1, cols.min():cols.max()+1]
    roi, rgb = roi[span], rgb[span]
    # Display-space luma in 8-bit codes, intentionally not HDR energy.
    y = .2126*rgb[..., 0] + .7152*rgb[..., 1] + .0722*rgb[..., 2]
    pixels = rgb[roi]
    p05, p50, p95 = np.percentile(y[roi], [5, 50, 95])
    scores = dict(pixels=len(pixels), median_rgb=np.median(pixels, axis=0).tolist(),
                  clipped_high=np.any(pixels == 255, axis=1).mean(),
                  clipped_low=np.any(pixels == 0, axis=1).mean(),
                  luma_p05=p05, luma_median=p50, luma_p95=p95, luma_sd=y[roi].std(),
                  chroma_median=np.median(np.ptp(pixels, axis=1)))
    # Erode support at each scale, never sample a neighboring material.
    scores["detail"] = {}
    for r in (1, 3):
        center = np.s_[r:-r, r:-r]
        neighbors = (np.s_[:-2*r, r:-r], np.s_[2*r:, r:-r],
                     np.s_[r:-r, :-2*r], np.s_[r:-r, 2*r:])
        valid = roi[center].copy()
        for offset in neighbors:
            valid &= roi[offset]
        residual = (y[center] - sum(y[i] for i in neighbors)/4)[valid]
        if len(residual):
            scores["detail"][str(r)] = dict(pixels=len(residual), rms=np.sqrt(np.mean(residual**2)),
                                            abs_p99=np.percentile(abs(residual), 99))
    scores["shifts"] = {f"{dx},{dy}": correlation(y, roi, dx, dy) for dx, dy in shifts}
    return scores


def drift(a, b):
    delta = abs(a.astype(float) - b)
    return dict(rgb_mae=delta.mean(), rgb_p95=np.percentile(delta, 95),
                changed_fraction=np.any(delta != 0, axis=1).mean())


def coverage_mask(pixels, bounds):
    limits = np.asarray(bounds, float)
    if (limits.shape != (2,3) or not np.isfinite(limits).all() or
            (limits < 0).any() or (limits > 255).any() or (limits[0] > limits[1]).any()):
        raise ValueError("invalid RGB range")
    return ((pixels >= limits[0]) & (pixels <= limits[1])).all(axis=1)


def overlap(a, b):
    union = np.count_nonzero(a | b)
    return dict(lost_pixels=int((a & ~b).sum()), gained_pixels=int((b & ~a).sum()),
                iou=float((a & b).sum()/union) if union else None)


def findings(report, alerts):
    # Artist-calibrated intervals, never universal rejection thresholds.
    result = []
    for rule in alerts:
        lo, hi = rule.get("min"), rule.get("max")
        if (lo is None and hi is None or
                any(type(x) not in (int,float) or not np.isfinite(x) for x in (lo,hi) if x is not None)
                or (lo is not None and hi is not None and lo > hi)):
            raise ValueError("invalid alert bounds")
        if "pair" in rule:
            matches = [v for v in report["comparisons"] if v["pair"] == rule["pair"]]
            if len(matches) != 1:
                raise ValueError("need one registered pair")
            row = matches[0]
        else:
            row = report["frames"][rule["frame"]]
        value = row["regions"][rule["region"]]
        for key in rule["metric"].split("."):
            value = value[key]
        if value is None or not np.isscalar(value) or not np.isfinite(value):
            raise ValueError("unmeasured alert metric")
        if (lo is not None and value < lo) or (hi is not None and value > hi):
            result.append(dict(rule=rule, observed=value))
    return result


def run(config, root):
    size = tuple(config["size"])
    if len(size) != 2 or any(type(v) != int or v < 1 for v in size):
        raise ValueError("invalid image size")
    figures = config.get("static_humans", [])
    regions = {name: mask(size, dict(region, exclude=region.get("exclude", []) + figures))
               for name, region in config["regions"].items()}
    if not regions or not config["frames"]:
        raise ValueError("need regions and frames")
    camera = config["camera"]
    registration = config["registration"]
    if not camera or not registration:
        raise ValueError("missing camera or spatial registration")
    report = dict(camera=camera, registration=registration, size=size, frames={}, comparisons=[],
                  sequences=[], tool_sha256=digest(Path(__file__)))
    samples, occupancy = {}, {}
    coverage = config.get("coverage")
    if coverage is not None and coverage not in ("fixed", "gameplay"):
        raise ValueError("choose fixed or gameplay coverage")
    report.update(coverage=coverage, features={k:v.get("kind","region") for k,v in config["regions"].items()})
    has_masks = ["silhouette" in frame for frame in config["frames"].values()]
    if any(has_masks) and not all(has_masks):
        raise ValueError("silhouettes required for all registered frames")
    has_absent = ["absent" in frame for frame in config["frames"].values()]
    if any(has_absent) and not all(has_absent):
        raise ValueError("absent controls required for all registered frames")
    for name, frame in config["frames"].items():
        if frame["camera"] != camera:
            raise ValueError("camera changed; re-register before comparison")
        path = root / frame["image"]
        with Image.open(path) as image:
            if image.size != size or image.mode not in ("RGB", "RGBA"):
                raise ValueError(f"{path} must be a registered RGB(A) capture at {size}")
            rgb = np.asarray(image.convert("RGB"))
        # Save only region pixels between frames.
        samples[name] = {key: rgb[roi] for key, roi in regions.items()}
        data = {key: measure(rgb, roi, config["regions"][key].get("shifts", []))
                for key, roi in regions.items()}
        report["frames"][name] = dict(image=frame["image"], sha256=digest(path), regions=data)
        silhouette = None
        if "silhouette" in frame:
            source = root / frame["silhouette"]
            with Image.open(source) as layer:
                if layer.size != size or layer.mode not in ("1","L","RGBA"):
                    raise ValueError("expected same-size coverage mask or RGBA alpha")
                alpha = layer.getchannel("A") if layer.mode == "RGBA" else layer.convert("L")
                silhouette = np.asarray(alpha) >= 128
                if figures:
                    silhouette &= ~mask(size, {"include": figures})
            report["frames"][name]["silhouette_sha256"] = digest(source)
            report["frames"][name]["object_pixels"] = int(silhouette.sum())
        absent = None
        if "absent" in frame:
            source = root / frame["absent"]
            with Image.open(source) as control:
                if control.size != size or control.mode not in ("RGB","RGBA"):
                    raise ValueError("wrong absent control size or format")
                absent = np.asarray(control.convert("RGB"))
            report["frames"][name]["absent_sha256"] = digest(source)
        occupancy[name] = {}
        for key, roi in regions.items():
            region = config["regions"][key]
            pixels = samples[name][key]
            scores = data[key]
            scores.update(luma_span=scores["luma_p95"]-scores["luma_p05"],
                          mean_rgb=pixels.mean(axis=0).tolist(),
                          mean_chroma=np.ptp(pixels,axis=1).mean())
            occupied = occupancy[name][key] = {}
            if absent is not None:
                threshold = region.get("noise_floor", 4)
                if type(threshold) is not int or not 0 <= threshold < 255:
                    raise ValueError("invalid region noise floor")
                change = pixels.astype(np.int16) - absent[roi]
                occupied["response"] = np.max(abs(change),axis=1) > threshold
                scores["response_mae"] = abs(change).mean()
                scores["response_luma_delta"] = change.mean(axis=0) @ [.2126,.7152,.0722]
            if "rgb_range" in region:
                occupied["color"] = coverage_mask(pixels,region["rgb_range"])
            if silhouette is not None:
                occupied["silhouette"] = silhouette[roi]
                scores["void_fraction"] = 1 - occupied["silhouette"].mean()
            for channel, layer in occupied.items():
                scores[channel+"_coverage"] = layer.mean()
    for first, second in config.get("compare", []):
        values = {key: drift(samples[first][key], samples[second][key]) for key in regions}
        for key in values:
            a, b = samples[first][key], samples[second][key]
            d = np.sum((b.astype(float)-a) * [.2126,.7152,.0722],axis=1)
            values[key].update(luma_delta=d.mean(), luma_mae=abs(d).mean())
            for channel, layer in occupancy[first][key].items():
                values[key][channel] = overlap(layer,occupancy[second][key][channel])
        report["comparisons"].append(dict(pair=[first, second], regions=values))
    for series in config.get("sequences", []):
        frames = series["frames"]
        if len(frames) < 3 or len(set(frames)) != len(frames) or not series["alignment"]:
            raise ValueError("need three distinct aligned samples and alignment evidence")
        scores = {}
        for key in regions:
            x = np.stack([samples[f][key] for f in frames]).astype(float)
            d = np.diff(x, axis=0)
            # Temporal second differences suppress constant-speed ramps.
            jumps = abs(d).mean(axis=(1,2))
            peak = int(jumps.argmax())
            scores[key] = dict(frame_mae=abs(d).mean(), acceleration_rms=np.sqrt(np.mean(np.diff(d, axis=0)**2)),
                               largest_step_mae=jumps[peak], largest_step_pair=frames[peak:peak+2])
        report["sequences"].append(dict(frames=frames, alignment=series["alignment"], regions=scores))
    report["findings"] = findings(report, config.get("alerts", []))
    return report


def harness_config(config, log):
    """Join a single registered view across every requested native tier."""
    prefix = {"fixed":"close","gameplay":"play"}[config["coverage"]]
    asset = config["asset"]
    rows = {}
    for line in log.read_text().splitlines():
        row = json.loads(line)
        name = row["name"]
        if row["asset"] == asset and name.startswith(prefix+"-"):
            if name in rows:
                raise ValueError("duplicate harness case "+name)
            rows[name] = row
    base = prefix+"-auto"
    if base not in rows:
        raise ValueError(f"missing automatic case {base}")
    camera = rows[base]["camera"]
    view = rows[base]["view"]
    if len(camera)!=8 or not np.isfinite(camera).all() or not 0 < camera[-1] < 180:
        raise ValueError("invalid camera")
    frames = {}
    for name, row in rows.items():
        if any(leaked_renderer(r) for r in row.get("renderers", [])):
            raise ValueError("retired display figure in "+name)
        if row["renders"]!=1 or row["frame"]!=row["lastDraw"] or row["frame"]!=row["readback"]:
            raise ValueError("frame association failed "+name)
        if row["scope"]!=rows[base]["scope"] or row["image"]==row["absent"]:
            raise ValueError("invalid isolation "+name)
        if (row["view"]!=view or row["camera"]!=camera or
                row["forced"]!=(-1 if name==base else int(name[len(prefix)+1:]))):
            raise ValueError("inconsistent camera or level "+name)
        frames[name]=dict(camera=camera,image=row["image"],absent=row["absent"])
    tiers = sorted((n for n in rows if n!=base), key=lambda n:rows[n]["forced"])
    levels = config.get("levels",len(tiers))
    if type(levels) is not int or levels<1 or [rows[n]["forced"] for n in tiers]!=list(range(levels)):
        raise ValueError("missing or noncontiguous forced tiers")
    with Image.open(log.parent / frames[base]["image"]) as image:
        width,height = image.size
    if config.get("size",[width,height]) != [width,height]:
        raise ValueError("configuration is registered at another resolution")
    if "regions" in config and "size" not in config:
        raise ValueError("specify native size for registered regions")
    whole = dict(include=[[[0,0],[width-1,0],[width-1,height-1],[0,height-1]]],kind="whole view")
    pairs = [[base,t] for t in tiers] + [list(x) for x in zip(tiers,tiers[1:])]
    return dict(config,frames=frames,registration=view,camera=camera,size=[width,height],
                regions=config.get("regions",{"frame":whole}),compare=pairs)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--harness", type=Path, help="atlas-frames.jsonl")
    args = parser.parse_args()
    config = json.loads(args.manifest.read_text())
    if args.harness:
        config = harness_config(config, args.harness)
        result = run(config,args.harness.parent)
        result.update(harness_sha256=digest(args.harness),asset=config["asset"],
                      limitations="Present-minus-absent includes shadows and reflections. Inspect all renderer and frame records separately.")
    else:
        result = run(config,args.manifest.parent)
    result["manifest_sha256"] = digest(args.manifest)
    text = json.dumps(result, indent=2, allow_nan=False)
    with args.output.open("x") as stream:
        stream.write(text + "\n")


if __name__ == "__main__":
    main()
