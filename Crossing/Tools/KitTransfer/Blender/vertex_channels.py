"""Evaluated Blender corners. Only the owning writer chooses runtime fields."""
import math
import re

# PlateNear and PlateFar belong only to the generated, disposable FBX.
PLATE_PAIRS = ('PlateNear', 'PlateFar')
DETAIL_UV = 'RidgeDetail'
_RESERVED = {'joint', 'surface', 'detail', 'edges', 'rest',
             *(name.casefold() for name in PLATE_PAIRS)}


class CornerUVs:
    """Texture UVs are seam keys, never replacements for a runtime channel."""

    def __init__(self, mesh, *, walker=False):
        self.layers = {}
        for layer in mesh.uv_layers:
            name = layer.name
            lower = name.casefold()
            if (lower in _RESERVED or re.fullmatch(r'texcoord[0-7]', lower)
                    or (lower == DETAIL_UV.casefold() and not (walker and name == DETAIL_UV))):
                raise ValueError(f'{mesh.name} UV name collides with {name}')
            attr = mesh.attributes[name]
            if (attr.domain != 'CORNER' or attr.data_type != 'FLOAT2'
                    or len(layer.uv) != len(mesh.loops)):
                raise ValueError(f'{mesh.name} invalid corner UV {name}')
            self.layers[name] = layer.uv
        if DETAIL_UV in mesh.attributes and DETAIL_UV not in self.layers:
            raise ValueError(f'{mesh.name} expected a corner UV named {DETAIL_UV}')

    def key(self, loop):
        values = tuple(tuple(data[loop].vector) for data in self.layers.values())
        if not all(math.isfinite(x) for uv in values for x in uv):
            raise ValueError(f'Nonfinite texture UV at corner {loop}')
        return values

    def treatment(self, material, loop):
        # WalkerSurface uses these coordinates only for lens, stencil, warning
        # and cable materials. The Heavy optical crown computes its own UV.
        kind = material['finish']
        if kind not in range(8):
            raise ValueError(f'{material.name} invalid treatment {kind}')
        if kind not in (3, 4, 5, 6):
            return 0., 0.
        if DETAIL_UV not in self.layers:
            raise ValueError(f'{material.name} requires {DETAIL_UV}')
        return tuple(self.layers[DETAIL_UV][loop].vector)
