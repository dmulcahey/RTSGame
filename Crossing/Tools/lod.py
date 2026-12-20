"""Read the same per-kit representation policy as the player and Editor.

No bpy, numpy or engine dependency. Blender's isolated interpreter can load
this module by adding Crossing/Tools to its script path.
"""
import json
from pathlib import Path
import math
import re
import struct

ROOT = Path(__file__).resolve().parents[2]
SOURCE = 'Crossing/Assets/Resources/RidgeLod.json'


def require(condition, reason):
    if not condition:
        raise ValueError('LOD '+reason)


def unique(items):
    data = {}
    for k, v in items:
        require(k not in data, 'duplicate field '+k)
        data[k] = v
    return data


def finite(value):
    return type(value) in (int, float) and math.isfinite(value) and value >= 0


def profile(row, maximum):
    ident, unit = row['id'], row['units']
    require(isinstance(ident, str) and ident.strip() and unit in ('relative', 'pixels'), 'invalid profile identity')
    count = len(row['thresholds'])
    require(1 <= count <= maximum, 'level count '+ident)
    for field in ('thresholds', 'rise', 'fall'):
        values = row[field]
        require(isinstance(values, list) and len(values) == count and all(finite(v) for v in values)
                and all(a > b for a, b in zip(values, values[1:]))
                and (values[0] <= 1 if unit == 'relative' else values[-1] == 0),
                'invalid '+field+' for '+ident)
        # A boundary that rounds onto its neighbour or zero would disappear
        # when JsonUtility loads the policy into the player's float arrays.
        try:
            rounded = [struct.unpack('<f', struct.pack('<f', v))[0] for v in values]
        except OverflowError as error:
            raise ValueError('LOD boundary overflows Unity float for '+ident) from error
        require(all(math.isfinite(f) and (f or not v) for f, v in zip(rounded, values)) and
                all(a > b for a, b in zip(rounded, rounded[1:])), 'lost boundary precision for '+ident)
    require(all(a <= b <= c for a, b, c in zip(row['fall'], row['thresholds'], row['rise'])),
            'unordered hysteresis '+ident)
    require(all(type(row[k]) is int and 0 <= row[k] < count for k in ('shadow', 'reflection')),
            'unknown view level '+ident)
    require(len(row['motion']) == count and all(type(i) is int and 0 <= i <= 2 for i in row['motion']),
            'invalid motion class '+ident)


class Catalogue:
    def __init__(self, document):
        self.maximum = document['maximum']
        require(type(document['version']) is int and document['version'] == 1 and
                type(self.maximum) is int and 1 <= self.maximum <= 8,
                'unsupported version or Unity limit')
        self.profiles, self.kits = {}, {}
        for item in document['profiles']:
            profile(item, self.maximum)
            require(item['id'] not in self.profiles, 'repeated profile')
            self.profiles[item['id']] = item
        for row in document['kits']:
            name = row['name']
            require(re.fullmatch('[A-Za-z][A-Za-z0-9_]*', name) and name not in self.kits and
                    row['profile'] in self.profiles, 'invalid, duplicate or unbound kit '+name)
            self.kits[name] = row
            if 'parts' in row:
                require(len(row['parts']) == self.count(name), 'missing joint partition '+name)
                for r in row['parts']:
                    start, end, total = r['start'], r['end'], r['total']
                    axle, stop = r.get('axle', 0), r.get('stop', 0)
                    require(all(type(i) is int and i % 3 == 0 for i in (start, end, total, axle, stop))
                            and 0 < start < end <= total and (axle == stop == 0 or start <= axle < stop <= end),
                            'invalid joint partition '+name)
        require(self.kits, 'empty catalogue')

    def policy(self, name):
        require(name in self.kits, 'undeclared kit '+name)
        return self.profiles[self.kits[name]['profile']]

    def count(self, name):
        return len(self.policy(name)['thresholds'])

    def comparison_level(self, index):
        """Validate the shared CLI range. Each stage checks its primary kit."""
        require(type(index) is int and 0 <= index < self.maximum,
                f'comparison level must be an integer from 0 to {self.maximum - 1}')
        return index

    def levels(self, name):
        return range(self.count(name))

    def keys(self, name):
        return tuple(f'{name}_LOD{i}' for i in self.levels(name))

    def select(self, name, size, previous=None, *, shadow=False, reflection=False):
        """Size uses the profile's units. A result of count means the kit culled."""
        policy, count = self.policy(name), self.count(name)
        require(finite(size) and (previous is None or type(previous) is int and 0 <= previous <= count),
                'invalid measurement or prior tier')
        floor = max(policy['shadow'] if shadow else 0, policy['reflection'] if reflection else 0)
        for i in range(floor, count):
            key = 'thresholds' if previous is None else 'rise' if previous > i else 'fall'
            if size >= policy[key][i]:
                return i
        return count


def read(root=ROOT):
    try:
        return Catalogue(json.loads((Path(root)/SOURCE).read_bytes(), object_pairs_hook=unique))
    except (KeyError, TypeError) as error:
        raise ValueError('Invalid LOD schema '+str(error)) from error
