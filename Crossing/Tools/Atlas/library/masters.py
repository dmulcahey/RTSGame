"""Read the existing private Atlas bindings as data. Never update their pins."""
from collections import defaultdict
import csv
import hashlib
import io
import json
from pathlib import Path
import re

from Atlas import mesh_policy
from KitTransfer.kit_editor import KITS
from workspace import input_path, require, sha, unique


REFERENCE = 'design/review/ridge-foundry/waves/atlas12/plates/reference.json'
ASSEMBLIES = 'design/review/ridge-foundry/waves/atlas12/scale/assemblies.csv'
LEVEL = re.compile(re.escape(KITS) + r'([A-Za-z0-9_]+)_LOD(\d+)\.asset')


def read(root):
    """Missing private data is normal in a sealed copy. Reject an altered or partial map."""
    path = input_path(root, REFERENCE)
    lock = input_path(root, str(Path(REFERENCE).with_name('lock.json')))
    if not path.exists() and not lock.exists():
        return {}, {}
    data = json.loads(path.read_text(), object_pairs_hook=unique)
    pins = json.loads(lock.read_text(), object_pairs_hook=unique)
    canonical = json.dumps(data, sort_keys=True, ensure_ascii=False, separators=(',', ':')).encode()
    require(data['schema'] == 'A2' and
            all(data[k] == pins[k] for k in ('edition', 'schema', 'reader', 'release')) and
            hashlib.sha256(canonical).hexdigest() == pins['bindingSHA256'], 'Atlas reference lock mismatch')
    release = data['releaseInputs']
    manifest = input_path(root, release['path']).read_bytes()
    require(hashlib.sha256(manifest).hexdigest() == release['sha256'], 'Atlas source manifest mismatch')
    return data, json.loads(manifest, object_pairs_hook=unique)


def scale_links(root, data):
    """Reuse measured assembly membership only, never historical dimensions or verdicts."""
    links = input_path(root, ASSEMBLIES)
    receipt = input_path(root, str(Path(ASSEMBLIES).with_name('verification.json')))
    if not data or not links.exists() and not receipt.exists():
        return {}
    pins = json.loads(receipt.read_text(), object_pairs_hook=unique)
    content = links.read_bytes()
    require(pins['release'] == data['release'] and pins['reference'] == sha(root/REFERENCE)
            and hashlib.sha256(content).hexdigest() == pins['outputs'][links.name],
            'Atlas assembly inventory mismatch')
    return unique((row['key'], set(row['measured_links'].split()))
                  for row in csv.DictReader(io.StringIO(content.decode())))


class Bindings:
    def __init__(self, root):
        self.root = root
        self.data, self.pins = read(root)
        self.measured = scale_links(root, self.data)
        self.designs = self.data.get('roles', {}) | self.data.get('families', {})
        self.parents = defaultdict(set)
        self.levels = defaultdict(dict)
        self.masters = {}
        for name, row in self.data.get('masters', {}).items():
            # Exclude retired figures and read-only rig provenance. They are not mesh authors.
            if mesh_policy.retired(name) or not row['owner'].startswith('Crossing/'):
                continue
            self.masters[name] = row
            # Parent prefab names need not be the names of their individual rigid groups.
            listed = set()
            for path, local in row.get('meshes', []):
                match = LEVEL.fullmatch(path)
                if match:
                    key = match[1]
                    require(path not in listed, 'Duplicate Atlas level ' + path)
                    listed.add(path)
                    self.parents[key].add(name)
                    self.levels[key][path] = int(local)

    def record(self, kit):
        names = self.parents.get(kit, ())
        if len(names) == 1:
            name, = names
            return name, self.masters[name]
        return kit, {}

    def scale_users(self, catalogue):
        users = defaultdict(set)
        for design in catalogue['designs']:
            key = design['key']
            for name in self.measured.get(key, ()):
                users[name].add(key)
                for child in self.masters.get(name, {}).get('nested', {}):
                    users[child].add(key)
        return users

    def state(self, path, digest):
        if not digest:
            return 'missing'
        if path not in self.pins:
            return 'unrecorded'
        return 'matches' if digest == self.pins[path] else 'changed'

    def observe(self, path, expected):
        file = input_path(self.root, path)
        return dict(path=path, state=('missing' if not file.is_file() else
                                     'matches' if sha(file) == expected else 'changed'))

    def reference(self, design):
        """Identify the selected original, the historical player and its actual camera."""
        row = self.designs[design]
        primary = row.get('target', row['plates'][0])
        ids = dict.fromkeys([primary, *row['plates'], *row.get('support', ()), row['world'], row['anchor']])
        originals = {}
        for key in ids:
            plate = self.data['plates'][key]
            originals[key] = self.observe(plate['path'], plate['sha256'])
            if 'crop' in plate:
                crop = plate['crop']
                originals[key]['detail'] = dict(self.observe(crop['path'], crop['sha256']), xyxy=crop['xyxy'])
        players = self.data['players']
        best = row['best']
        group, name = best.split('/', 1)
        frame, run = players['frames'][best], players['groups'][group]
        player = self.observe(run['directory'] + '/' + name, frame['sha256'])
        player.update(receipt=self.observe(run['path'], run['sha256']), px=frame['px'])
        if 'scope' in run:
            player['scope'] = run['scope']
        for kind in ('camera', 'observer'):
            if kind in frame:
                player[kind] = dict(zip(players[kind + 'Order'], frame[kind], strict=True))
        if 'reach' in frame:
            player['reach'] = frame['reach']
        return dict(design=design, primary=primary, originals=originals, historical_player=player,
                    runtime=row['runtime'], **{k: row[k] for k in ('subject','support','gap','limit','scope') if k in row})
