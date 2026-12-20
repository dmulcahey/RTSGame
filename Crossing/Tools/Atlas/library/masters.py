"""Resolve current Blender sources independently of the locked historical Atlas."""
from collections import defaultdict
import csv
import hashlib
import io
import json
from pathlib import Path
import re

import lod
from Atlas import mesh_policy
from KitTransfer.kit_editor import FAMILIES, KITS, NATIVE
from KitTransfer.Blender.kit_buffers import WALKERS
from workspace import input_path, require, sha, unique


REFERENCE = 'design/review/ridge-foundry/waves/atlas12/plates/reference.json'
ASSEMBLIES = 'design/review/ridge-foundry/waves/atlas12/scale/assemblies.csv'
LEVEL = re.compile(re.escape(KITS) + r'([A-Za-z0-9_]+)_LOD(\d+)\.asset')
BLENDER = 'Crossing/Tools/KitTransfer/Blender/'
MASTERS = BLENDER+'Masters/'
DIRECT = {*FAMILIES['Heavy'], *WALKERS}
RETAINED = {part:family for family, parts in FAMILIES.items() for part in parts}
SPLIT = {k:k.rsplit('_', 1)[0] for k in NATIVE['Tower']} | dict.fromkeys(
    ('CampusTrack','CampusArm'), 'CampusBogie')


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


class BlenderSources:
    """Check a whole current authoring group once, even for a single selected child."""
    def __init__(self, bindings, reverse):
        self.root, self.bindings = bindings.root, bindings
        self.policy_hash = sha(input_path(self.root,lod.SOURCE))
        self.catalogue = lod.read(self.root)
        self.levels = defaultdict(set)
        for path in (self.root/KITS).glob('*_LOD*.asset'):
            match = LEVEL.fullmatch(path.relative_to(self.root).as_posix())
            require(match, 'Unknown native level '+path.name)
            self.levels[match[1]].add(path.stem)
        self.kits = self.levels.keys() | bindings.parents.keys() | self.catalogue.kits.keys()
        self.parents, self.groups, self.problems = {}, defaultdict(set), {}
        for kit in self.kits:
            parents = bindings.parents.get(kit, ())
            parent = SPLIT.get(kit, bindings.record(kit)[0])
            # Current multipart prefabs can postdate the locked Atlas. Infer
            # their group from the native links, then require every link and
            # the complete pinned companion below, including sibling parts.
            if not parents and kit not in SPLIT and kit not in DIRECT and '_' in kit:
                prefab = {p for level in self.levels[kit] for p in reverse.get(KITS+level+'.asset', ())
                          if p.endswith('.prefab')}
                if len(prefab) == 1:
                    name = Path(next(iter(prefab))).stem
                    if kit.startswith(name+'_'):
                        parent = name
            self.parents[kit] = parent
            self.groups[self.path(kit)].add(kit)
            if len(parents) > 1 or parents and parent not in parents:
                self.problems[kit] = 'ambiguous historical parents '+', '.join(sorted(parents))
            for level in self.levels[kit]:
                actual = {p for p in reverse.get(KITS+level+'.asset', ()) if p.endswith('.prefab')}
                expected = set() if kit in DIRECT else {KITS+parent+'.prefab'}
                if actual != expected and kit not in self.problems:
                    self.problems[kit] = 'ambiguous or missing prefab link '+level
        self.claims, self.records, self.checked = defaultdict(set), {}, {}
        self.parent_claims = defaultdict(set)
        # Read companion headers to catch other files claiming this group. Hash only selected masters.
        headers = list((self.root/MASTERS).glob('*.json'))
        for family in FAMILIES:
            companion = self.root/BLENDER/(family+'.json')
            if companion.exists() or companion.is_symlink():
                headers.append(companion)
        for path in headers:
            name = path.relative_to(self.root).as_posix()
            try:
                raw = input_path(self.root, name).read_bytes()
                obj = json.loads(raw, object_pairs_hook=unique)
                require(isinstance(obj,dict) and isinstance(obj.get('levels'),list)
                        and all(isinstance(level,str) for level in obj['levels']), 'Invalid Blender companion')
                self.records[name] = obj, hashlib.sha256(raw).hexdigest()
                if isinstance(obj.get('name'),str):
                    self.parent_claims[obj['name']].add(name)
                for level in obj['levels']:
                    self.claims[level.rsplit('_LOD',1)[0]].add(name)
            except (OSError, ValueError) as exc:
                self.records[name] = str(exc)

    def path(self, kit):
        if kit in RETAINED:
            return BLENDER+RETAINED[kit]+'.blend'
        return MASTERS+self.parents[kit]+'.blend'

    def check(self, kit, evidence):
        path = self.path(kit)
        evidence[lod.SOURCE] = self.policy_hash
        if path not in self.checked:
            try:
                self.checked[path] = self._check(kit, path, evidence)
            except (ValueError, OSError) as exc:
                self.checked[path] = dict(editable=None, source='refused', expected_master=path, refusal=str(exc))
        # A shared source may contain rigid groups with different transition policies.
        result = self.checked[path].copy()
        if kit in self.catalogue.kits:
            policy = self.catalogue.policy(kit).copy()
            policy['profile'] = policy.pop('id')
            policy['count'] = self.catalogue.count(kit)
            result['lod'] = policy
        return result

    def _check(self, kit, path, evidence):
        parts = self.groups[path]
        retained = RETAINED.get(kit)
        parent = retained or self.parents[kit]
        receipt = path.removesuffix('.blend')+'.json'
        declared = self.parent_claims[parent]
        require(not declared or declared == {receipt},
                'Ambiguous Blender companions for '+parent+': '+', '.join(sorted(declared)))
        required = set(FAMILIES[retained]) if retained else {k for k,v in SPLIT.items() if v==parent}
        require(not required or required == parts, 'Incomplete or ambiguous Blender group '+parent)
        files, levels = set(), set()
        for part in sorted(parts):
            require(part not in self.problems, self.problems.get(part))
            claims = self.claims[part]
            require(not claims or claims == {receipt},
                    'Ambiguous Blender claims for '+part+': '+', '.join(sorted(claims)))
            native = self.levels[part]
            expected = set(self.catalogue.keys(part))
            require(native == expected, 'Wrong LOD inventory for '+part+
                    f' missing={sorted(expected-native)} extra={sorted(native-expected)}')
            levels.update(native)
            if part not in DIRECT:
                files.add(KITS+self.parents[part]+'.prefab')
        files.update(KITS+name+'.asset' for name in levels)
        files.update({name+'.meta' for name in files})
        historical = retained and receipt not in self.records
        if historical:
            # Only an absent companion permits fallback. A stale or invalid one must fail.
            pins = self.bindings.pins
        else:
            record = self.records.get(receipt)
            require(record is not None, 'Missing Blender companion '+receipt)
            if not isinstance(record,tuple):
                raise ValueError('Invalid Blender companion '+receipt+' '+record)
            obj, evidence[receipt] = record
            require(type(obj.get('version')) is int and obj['version']==1 and obj.get('name')==parent,
                    'Wrong Blender companion version or parent '+receipt)
            require(sorted(obj['levels'])==sorted(levels), 'Wrong Blender level inventory '+receipt)
            inputs = obj.get('inputs')
            require(isinstance(inputs,dict) and set(inputs)==files, 'Wrong Blender input inventory '+receipt)
            pins = {**inputs, path:obj.get('blend_sha256')}
        for name in [path,*sorted(files)]:
            file = input_path(self.root,name)
            require(file.is_file() and file.stat().st_size, 'Missing or empty Blender input '+name)
            evidence[name] = sha(file)
            if not historical or pins:
                require(evidence[name]==pins.get(name), 'Stale Blender input '+name)
        return dict(editable=path, source='matches' if pins else 'unrecorded',
                    master_basis='retained' if historical else receipt)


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
