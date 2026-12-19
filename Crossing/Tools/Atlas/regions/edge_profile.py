"""Measure a bright line at a projected contact in a native RGB capture.

Supply endpoints in image coordinates from the same camera and assembly.
Exclude occluded sections before calling. The peak is the brightest central
sample minus the brighter of both flanks, in 8-bit display luma. Choose the
minimum excess from a matching known fault and clean control. No usable
coverage returns None. This measurement alone cannot identify the cause.
"""
import numpy as np


def edge_profile(rgb, endpoints, *, excess):
    """Use one nine-sample cross-section per dominant-axis pixel."""
    points = np.asarray(endpoints, dtype=float)
    if (rgb.dtype != np.uint8 or rgb.ndim != 3 or rgb.shape[-1] != 3 or
            points.shape != (2, 2) or not np.isfinite(points).all() or
            not 0 <= excess <= 255):
        raise ValueError("Expected native RGB8, two finite image points and a luma threshold")
    if np.all(points[0] == points[1]):
        return None
    dx, dy = np.abs(points[1] - points[0])
    if dy > dx:
        rgb = rgb.transpose(1, 0, 2)
        points = points[:, ::-1]
    points = points[np.argsort(points[:, 0])]
    start = max(0, int(np.ceil(points[0, 0])))
    stop = min(rgb.shape[1], int(np.floor(points[1, 0])))
    if start >= stop:
        return None
    x = np.arange(start, stop)
    y = np.interp(x + .5, points[:, 0], points[:, 1])
    inside = (y >= 5) & (y < rgb.shape[0] - 6)
    if not np.any(inside):
        return None
    x, y = x[inside], y[inside].astype(int)
    samples = rgb[y[:, None] + np.arange(-4, 5), x[:, None]]
    luma = samples @ [.2126, .7152, .0722]
    flank = np.maximum(luma[:, :3].max(1), luma[:, 6:].max(1))
    peaks = luma[:, 3:6].max(1) - flank
    bright = peaks > excess
    run_edges = np.flatnonzero(np.diff(np.r_[False, bright, False]))
    longest = np.diff(run_edges)[::2].max(initial=0)
    return dict(samples=len(x), bright=int(bright.sum()), longest=int(longest),
                peak95=float(np.percentile(peaks, 95)),
                luma=np.median(luma, axis=0).tolist())
