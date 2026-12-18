"""Measure paired edge distances on an evaluated grid of independent quads."""
import numpy as np


def edge_distances(quads, tolerance):
    """Each corner is xyz in metres and distances left, bottom, right, top.

    Order BL, BR, TR, TL. Inputs can come from a native reader or Blender.
    t denotes cumulative chord distance on the actual strip, not arc length.
    """
    q = np.asarray(quads, dtype=float)
    if q.ndim != 3 or q.shape[1:] != (4, 7) or not len(q) or not np.isfinite(q).all():
        raise ValueError("expected finite evaluated quads of shape (N,4,7)")
    if not np.isfinite(tolerance) or tolerance <= 0:
        raise ValueError("declare a tolerance in metres")
    uv = q[:, :, 3:]
    if uv.min() < -tolerance:
        raise ValueError("negative edge distance")
    result = {}
    for axis, edges, channel in (("across", [(0, 1), (3, 2)], 0), ("along", [(0, 3), (1, 2)], 1)):
        errors = []
        for a, b in edges:
            length = np.linalg.norm(q[:, b, :3] - q[:, a, :3], axis=1)
            if np.any(length <= 0):
                raise ValueError("zero-length edge")
            errors.extend([abs(uv[:, b, channel]-uv[:, a, channel]-length),
                           abs(uv[:, a, channel+2]-uv[:, b, channel+2]-length)])
        result[axis] = dict(samples=int(np.size(errors)), max_error_m=float(np.max(errors)),
                            outside_tolerance=int((np.asarray(errors) > tolerance).sum()))
    result["origin_corners"] = int(np.all(np.abs(uv[:, 0, :2]) <= tolerance, axis=1).sum())
    return result
