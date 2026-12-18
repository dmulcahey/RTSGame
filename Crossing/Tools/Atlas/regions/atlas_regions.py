"""Native pixel material-region diagnostics. Numbers carry no acceptance verdict."""
import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw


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


def run(config, root):
    size = tuple(config["size"])
    if len(size) != 2 or any(type(v) != int or v < 1 for v in size):
        raise ValueError("invalid image size")
    regions = {name: mask(size, region) for name, region in config["regions"].items()}
    if not regions or not config["frames"]:
        raise ValueError("need regions and frames")
    camera = config["camera"]
    registration = config["registration"]
    if not camera or not registration:
        raise ValueError("missing camera or spatial registration")
    report = dict(camera=camera, registration=registration, size=size, frames={}, comparisons=[],
                  sequences=[], tool_sha256=digest(Path(__file__)))
    samples = {}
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
    for first, second in config.get("compare", []):
        values = {key: drift(samples[first][key], samples[second][key]) for key in regions}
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
            scores[key] = dict(frame_mae=abs(d).mean(), acceleration_rms=np.sqrt(np.mean(np.diff(d, axis=0)**2)))
        report["sequences"].append(dict(frames=frames, alignment=series["alignment"], regions=scores))
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    result = run(json.loads(args.manifest.read_text()), args.manifest.parent)
    result["manifest_sha256"] = digest(args.manifest)
    text = json.dumps(result, indent=2, allow_nan=False)
    with args.output.open("x") as stream:
        stream.write(text + "\n")


if __name__ == "__main__":
    main()
