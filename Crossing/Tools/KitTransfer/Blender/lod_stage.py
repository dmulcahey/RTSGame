"""Draft additional Unity LOD slots and stage the independently reviewed result.

The last native level seeds each new private Editor slot. It does not register a master, simplify geometry or publish.
"""
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
from types import MappingProxyType
import re
import shutil
import tempfile
import uuid

if __package__:
    from . import masters
else:
    import masters
import kit_buffers
import prefab
import lod
from workspace import input_path, require, sha, source_entries, source_rights


KITS = masters.KITS.relative_to(masters.ROOT)
MASTERS = masters.MASTERS.relative_to(masters.ROOT)


def _tree(root, name, rules):
    walker = name in kit_buffers.WALKERS
    tree = masters.tree(name, rules) if walker else prefab.hierarchy(root / KITS, name)
    if walker:
        ids = {prefab._metadata(root / KITS / (key + '.asset')) for key in rules.keys(name)}
        require(len(ids) == rules.count(name), 'Duplicate direct resource GUID')
    groups = {}
    members = {}
    for key, binding in tree['bindings'].items():
        part, number = key.rsplit('_LOD', 1)
        level = binding['lod']
        policy = rules.policy(part)
        require(policy['units'] == ('pixels' if walker else 'relative')
                and key in rules.keys(part) and level['level'] == int(number)
                and (walker or level['screenRelativeHeight'] == policy['thresholds'][int(number)]),
                'Stale LOD binding ' + key)
        group = level.get('group', name)
        require(members.setdefault(part, group) == group, 'Split LOD membership ' + part)
        groups.setdefault(group, set()).add(part)
    expected = {k for part in members for k in rules.keys(part)}
    require(expected == tree['bindings'].keys(), 'Incomplete LOD bindings')
    for part in members:
        files = {p.name for p in (root / KITS).glob(part + '_LOD*.asset*')}
        require(files == {k + ext for k in rules.keys(part) for ext in ('.asset', '.asset.meta')},
                'Missing or unexpected native input ' + part)
    return tree, groups


def _catalogue(document, rules, groups, profiles):
    require(isinstance(profiles, dict) and profiles and profiles.keys() <= set.union(*groups.values()),
            'Expected profiles for members of this master')
    additions = {}
    for part, policy in profiles.items():
        current = rules.policy(part)
        require('parts' not in rules.kits[part], 'Moving partitions require authored review')
        require(isinstance(policy, dict) and policy.keys() == current.keys()
                and policy['units'] == current['units']
                and all(isinstance(policy[k], list) for k in ('thresholds', 'rise', 'fall', 'motion')),
                'Expected a fully specified profile for ' + part)
        lod.profile(policy, rules.maximum)
        ident = policy['id']
        require(ident.strip() and ident not in rules.profiles and additions.get(ident, policy) == policy,
                'Expected a new unambiguous profile ID')
        additions[ident] = policy
        require(len(policy['thresholds']) > rules.count(part), 'Can only add levels to ' + part)
    for parts in groups.values():
        if parts.intersection(profiles):
            require(parts <= profiles.keys() and len({profiles[k]['id'] for k in parts}) == 1,
                    'Extend the complete LOD group with one profile: ' + ', '.join(sorted(parts)))
    kits = [dict(row, profile=profiles[row['name']]['id']) if row['name'] in profiles else row
            for row in document['kits']]
    return dict(document, kits=kits, profiles=[*document['profiles'], *additions.values()])


def _encode(document):
    """Retain the existing one-line-per-policy layout for review."""
    def rows(key):
        return ',\n'.join('    ' + json.dumps(row, separators=(',', ': '), allow_nan=False)
                           for row in document[key])
    return ('{\n  "version": ' + str(document['version']) + ',\n  "maximum": ' + str(document['maximum']) +
            ',\n  "profiles": [\n' + rows('profiles') + '\n  ],\n  "kits": [\n' +
            rows('kits') + '\n  ]\n}\n').encode()


def _replace(text, old, new):
    require(text.count(old) == 1, 'Expected exactly one ' + old.strip())
    return text.replace(old, new)


def _seeds(kits, source, targets):
    original = kits / (source + '.asset')
    guid = prefab._metadata(original)
    mesh = original.read_bytes().decode()
    meta = original.with_suffix('.asset.meta').read_bytes().decode()
    require('\r' not in mesh and '\r' not in meta and mesh.count('--- !u!') == 1,
            'Unsupported native format ' + source)
    buffer = kit_buffers.native(original)
    for target in targets:
        new = kits / (target + '.asset')
        # Recreate the exact slot in the independent reader without trusting
        # any Unity bytes or identifiers supplied by the draft.
        new_guid = uuid.uuid5(uuid.UUID(guid), target).hex
        new.write_bytes(_replace(mesh, '  m_Name: ' + source + '\n', '  m_Name: ' + target + '\n').encode())
        new.with_suffix('.asset.meta').write_bytes(_replace(meta, 'guid: ' + guid + '\n',
                                                           'guid: ' + new_guid + '\n').encode())
        require(prefab._metadata(new) == new_guid and kit_buffers.native(new) == buffer,
                'Changed seed buffer ' + target)
        yield target, new_guid


def _prefab(path, tree, profiles, rules, guids):
    text = path.read_bytes().decode()
    require('\r' not in text and text.endswith('\n'), 'Unsupported prefab text format')
    header, *blocks = re.split(r'(?=^--- !u!)', text, flags=re.M)
    docs = {re.match(r'--- !u!\d+ &(\d+)\n', block)[1]: block for block in blocks}
    used = set(docs)
    nodes = {n['mesh']: n for n in tree['nodes'] if n['mesh']}
    replacements, policies = {}, {}
    for target, guid in guids.items():
        part, number = target.rsplit('_LOD', 1)
        source = rules.keys(part)[-1]
        node, binding = nodes[source], tree['bindings'][source]
        group = binding['lod']['group']
        policies[group] = profiles[part]
        # Clone only a leaf's own four documents. The socket/parent and the
        # material stay linked to the originals. No global ID replacement.
        require('  m_Children: []\n' in docs[node['id']], 'Cannot clone an articulated node ' + source)
        ids = {}
        for key in (node['gameObject'], node['id'], binding['filter'], binding['renderer']):
            uid = str(uuid.uuid5(uuid.UUID(guid), key).int % (2**63 - 1) + 1)
            require(uid not in used, 'Duplicate local ID')
            used.add(uid)
            ids[key] = uid
        for old, new in ids.items():
            block = _replace(docs[old], '&' + old + '\n', '&' + new + '\n')
            block = re.sub(r'(?<=\{fileID: )\d+(?=\})', lambda m: ids.get(m[0], m[0]), block)
            if old == node['gameObject']:
                block = _replace(block, '  m_Name: ' + source + '\n', '  m_Name: ' + target + '\n')
            if old == binding['filter']:
                block = _replace(block, binding['guid'], guid)
            docs[new] = block
        parent = node['parent']
        child = '  - {fileID: ' + ids[node['id']] + '}\n'
        docs[parent] = _replace(docs[parent], '  m_Father:', child + '  m_Father:')
        replacements.setdefault((group, int(number)), {})[binding['renderer']] = ids[binding['renderer']]

    for group, profile in policies.items():
        before, body = docs[group].split('  m_LODs:\n')
        levels, after = body.split('  m_Enabled:')
        old_rows = levels.split('  - screenRelativeHeight: ')[1:]
        rows = []
        for i, height in enumerate(profile['thresholds']):
            _, rest = old_rows[min(i, len(old_rows) - 1)].split('\n', 1)
            if i >= len(old_rows):
                mapping = replacements[group, i]
                rest = re.sub(r'(?<=renderer: \{fileID: )\d+(?=\})', lambda m: mapping[m[0]], rest)
            rows.append(f'  - screenRelativeHeight: {height}\n' + rest)
        docs[group] = before + '  m_LODs:\n' + ''.join(rows) + '  m_Enabled:' + after
    path.write_bytes((header + ''.join(docs.values())).encode())


def _draft(root, work, name, profiles):
    require(isinstance(name, str) and re.fullmatch('[A-Za-z][A-Za-z0-9_]*', name)
            and not masters.mesh_policy.retired(name) and name not in masters.ORIGINALS |
            {'Heavy', 'ScoutFanFS', 'CombatPatrolCU'}, 'Unsupported or partitioned Blender master')
    policy = input_path(root, lod.SOURCE)
    data = policy.read_bytes()
    document = json.loads(data, object_pairs_hook=lod.unique)
    require(isinstance(document, dict) and document.keys() == {'version', 'maximum', 'profiles', 'kits'}
            and type(document['version']) is int,
            'Unsupported catalogue format')
    rules = lod.Catalogue(document)
    tree, groups = _tree(root, name, rules)
    revised = _catalogue(document, rules, groups, profiles)
    levels = sorted(tree['bindings'])
    walker = name in kit_buffers.WALKERS
    paths = [KITS / (k + '.asset') for k in levels]
    owner = KITS / (name + '.prefab')
    if not walker:
        paths.append(owner)
    paths += [Path(str(p) + '.meta') for p in paths]
    inputs = {str(p): sha(input_path(root, str(p))) for p in paths}
    plan = dict(name=name, levels=levels, inputs=inputs)
    masters.bind(plan, root / MASTERS)
    baseline = plan['blend_sha256']
    materials = {m['name'] for b in tree['bindings'].values() for m in b['materials']
                 if not walker and not m.get('builtin')}
    pins = dict(inputs)
    for item in materials:
        for ext in ('.mat', '.mat.meta'):
            key = str(KITS.parent / (item + ext))
            pins[key] = sha(input_path(root, key))
    for key, digest in pins.items():
        target = work / key
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(input_path(root, key), target)
        require(sha(target) == digest, 'Changed input ' + key)
    (work / lod.SOURCE).parent.mkdir(parents=True, exist_ok=True)
    (work / lod.SOURCE).write_bytes(_encode(revised))
    updated = lod.read(work)
    changes = {lod.SOURCE: kit_buffers.digest(data)}
    guids = {}
    for part in sorted(profiles):
        extra = updated.keys(part)[rules.count(part):]
        for target, guid in _seeds(work / KITS, rules.keys(part)[-1], extra):
            guids[target] = guid
            for ext in ('.asset', '.asset.meta'):
                changes[str(KITS / (target + ext))] = None
    if not walker:
        _prefab(work / owner, tree, profiles, rules, guids)
        changes[str(owner)] = inputs[str(owner)]
    current, _ = _tree(work, name, updated)
    require([n for n in current['nodes'] if n['mesh'] not in guids] == tree['nodes'],
            'Existing transforms changed')
    for key, prior in tree['bindings'].items():
        actual = current['bindings'][key]
        expected = dict(prior['lod'])
        if not walker:
            expected['screenRelativeHeight'] = updated.policy(key.rsplit('_LOD', 1)[0])['thresholds'][expected['level']]
        require(actual == dict(prior, lod=expected), 'Existing binding changed ' + key)
    for key, digest in (pins | changes).items():
        source = input_path(root, key)
        require((sha(source) if source.exists() else None) == digest, 'Stale input or path collision ' + key)
    masters.bind(plan, root / MASTERS)
    require(plan['blend_sha256'] == baseline, 'Registered master changed while staging')
    return dict(current, changes={k: dict(before=v, after=sha(work / k), file=k) for k, v in changes.items()}), pins


def extend(root: Path, dest: Path, name: str, profiles: dict[str, dict]) -> dict:
    """Write only the changed files beneath an empty private directory."""
    masters.background.private_path(dest, root)
    require(dest.is_dir() and not dest.is_symlink() and not any(dest.iterdir()), 'Expected empty private destination')
    root, dest = root.resolve(), dest.resolve()
    try:
        with tempfile.TemporaryDirectory(dir=dest) as tmp:
            work = Path(tmp) / 'check'
            result, _ = _draft(root, work, name, profiles)
            output = Path(tmp) / 'output'
            for key in result['changes']:
                path = output / key
                path.parent.mkdir(parents=True, exist_ok=True)
                (work / key).rename(path)
            require(list(dest.iterdir()) == [Path(tmp)], 'Destination changed during staging')
            (output / 'Crossing').rename(dest / 'Crossing')
            return result
    except (KeyError, TypeError, OSError, OverflowError) as error:
        raise ValueError(f'Cannot stage {name}: {error}') from error


class SlotReference:
    """A private, reproducible reader input. Never registered as a workspace."""

    def __init__(self, origin, seal, draft, name, root):
        self.origin, self.root, self.name = origin, root, name
        self.seal = seal
        registry = source_rights.PRODUCT_KEY
        data = input_path(origin, registry).read_bytes()
        require(kit_buffers.digest(data) == seal['files'][registry]
                and f'Blender/Masters/{name}.json' in json.loads(data, object_pairs_hook=lod.unique)['masters'],
                'Unregistered tier source')
        current = lod.read(origin)
        proposed = lod.Catalogue(json.loads(input_path(draft, lod.SOURCE).read_bytes(),
                                            object_pairs_hook=lod.unique))
        parts = {k for k in current.kits if current.count(k) < proposed.count(k)}
        profiles = {part: row for row in proposed.profiles.values() for part in sorted(parts)
                    if proposed.policy(part) is row}
        rebuilt, pins = _draft(origin, root, name, profiles)
        changes = rebuilt['changes']
        supplied = json.loads(input_path(draft, 'overlay.json').read_bytes(), object_pairs_hook=lod.unique)
        require(changes == supplied, 'Draft differs from regenerated slots')
        self.changes = MappingProxyType({key: row['after'] for key, row in changes.items()})
        _bindings(draft, self.changes)
        require(pins.items() <= seal['files'].items()
                and all(row['before'] == seal['files'].get(key) for key, row in changes.items()),
                'Changed original tier source')
        self.files = MappingProxyType(seal['files'] | self.changes)
        self.added = {k for k in rebuilt['bindings'] if str(KITS/(k+'.asset')) not in seal['files']}
        # RidgeBlenderMaster inspects every prefab and assembly, including
        # indirect users. Copy only those references missing from _draft.
        for key in seal['files']:
            if key == lod.SOURCE+'.meta' or (Path(key).parent in (KITS, KITS.parent/'Assemblies')
                                             and key.endswith(('.prefab', '.prefab.meta'))):
                path = root/key
                if not path.exists():
                    path.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copyfile(input_path(origin, key), path)
                    pins[key] = seal['files'][key]
        self._expected = pins | self.changes
        # The batch writer checks this name against the actual reference files.
        inventory = ''.join(f'{key}\0{stamp}\n' for key, stamp in sorted(self._expected.items()))
        self.root = root.rename(root.parent/hashlib.sha256(inventory.encode()).hexdigest())
        self.check(origin, seal, name)

    def check(self, origin, seal, name):
        require((self.origin, self.seal, self.name) == (origin, seal, name)
                and not os.path.lexists(self.root/'.crossing-source.json'),
                'Foreign private tier reference')
        with source_entries(self.root) as (entries, modes):
            observed = source_rights.inspect_kit(entries, seal)
            require(not modes and observed == self._expected, 'Changed private tier reference')


@contextmanager
def reference(origin, seal, draft, name):
    """Both cold imports start from the ordinary, independently verified source."""
    if draft is None:
        yield None
        return
    require(source_rights.registered_source(origin) == seal, 'Unregistered tier source')
    masters.background.private_path(draft, origin, masters.ROOT)
    require(draft.is_dir(), 'Missing private draft')
    with tempfile.TemporaryDirectory(prefix='kit-tiers-', dir=draft.parent) as tmp:
        yield SlotReference(origin, seal, draft, name, Path(tmp).resolve()/'reference')


def candidate(args):
    """Run the independent cold reader once. No saved summary can authorize staging."""
    import sys
    from argparse import Namespace
    sys.path.insert(0, str(masters.HERE.parent))
    import transfer
    import workspace

    require(isinstance(getattr(args, 'case', None), Path), 'Supply the private export case for a cold Verify')
    root, draft, reader, case = masters.ROOT, args.draft, args.reader, args.case
    name = args.name
    require(reader.is_absolute() and reader.resolve() == reader and reader != root, 'Use a separate sealed reader')
    masters.new_path(args.out, reader, case, draft)
    masters.background.private_path(case, reader, draft, root)
    masters.background.private_path(draft, reader, case, root)
    base = masters.setup(name)
    masters.bind(base, masters.MASTERS)
    tested = transfer.read(input_path(case, 'request.json'))
    allow = [key+'='+channel for key, edits in tested['edits'].items() for channel in edits]
    require(allow, 'Empty transfer')
    extension = draft if transfer.read(input_path(draft, 'overlay.json')) else None
    options = Namespace(action='reopen', family=name, master=None, copy=reader, case=case,
                        draft=extension, manifest=draft/(name+'.json'), camera=None, warm=False,
                        exchange=draft/'bin', export_proof=draft/'proof.json', allow=allow, position=None,
                        receipt=args.receipt, wait=transfer.WAIT, owner=None)
    with workspace.lease(reader, None) as seal:
        for ext in ('.blend', '.json'):
            path = str(MASTERS/(name+ext))
            require(seal['files'][path] == sha(input_path(root, path)), 'Master changed since review')

        def publish(spec, record, ready, master, files, verify):
            return _overlay(args, base, spec, record, ready, master, seal, files, verify)

        return transfer.execute(options, seal, publish=publish, output=args.out)


def _bindings(root, expected, error='Changed material or assembly '):
    for key, value in expected.items():
        source = input_path(root, key)
        require(source.exists() and sha(source) == value, error+key)


def _candidate_files(root, expected):
    # No extra files, directories or links may ride along on the final rename.
    tree = {}
    for key in expected:
        path = input_path(root, key)
        while path != root:
            tree.setdefault(path.parent, set()).add(path)
            path = path.parent
    for folder, children in tree.items():
        require(not folder.is_symlink() and set(folder.iterdir()) == children, 'Unexpected candidate content')
    for key in expected:
        path = root/key
        require(not path.stat().st_mode & 0o111, 'Executable candidate content')
        yield key, path


def _overlay(args, base, spec, record, ready, master, seal, reference_files, verify):
    import portable
    root, name = masters.ROOT, args.name
    inputs = dict(spec['blender']['inputs'])
    _bindings(root, spec['blender']['bindings'])
    levels = spec['blender']['levels']
    extra = set(levels) - set(base['levels'])
    require(set(base['levels']) <= set(levels) and extra <= spec['edits'].keys(),
            'Removed an original tier or attempted to adopt a seed')
    permitted = {str(KITS/(k+ext)) for k in extra for ext in ('.asset', '.asset.meta')}
    if extra:
        permitted.add(lod.SOURCE)
        if name not in kit_buffers.WALKERS:
            permitted.add(str(KITS/(name+'.prefab')))
        # A private overlay may extend only the approved representation
        # groups. It must leave other profiles, part lists and limits alone.
        original = json.loads(input_path(root, lod.SOURCE).read_bytes(), object_pairs_hook=lod.unique)
        current = lod.Catalogue(original)
        _, groups = _tree(root, name, current)
        updated = lod.read(args.draft)
        parts = {k.rsplit('_LOD', 1)[0] for k in extra}
        policies = {p: row for row in updated.profiles.values() for p in sorted(parts)
                    if updated.policy(p) is row}
        expected = _catalogue(original, current, groups, policies)
        require(_encode(expected) == input_path(args.draft, lod.SOURCE).read_bytes(),
                'Unexpected changes outside this level group')
    draft_manifest = input_path(args.draft, 'overlay.json').read_bytes()
    overlay = json.loads(draft_manifest, object_pairs_hook=lod.unique)
    require(overlay.keys() == permitted, 'Unexpected draft changes')
    for key in inputs.keys() | {lod.SOURCE}:
        previous = input_path(root, key)
        before = sha(previous) if previous.exists() else None
        if key in overlay:
            require(overlay[key] == dict(before=before, after=reference_files[key], file=key)
                    and sha(input_path(args.draft, key)) == reference_files[key], 'Stale draft '+key)
        else:
            require(before == reference_files[key], 'Changed input '+key)
    with tempfile.TemporaryDirectory(dir=args.out.parent) as folder:
        work = Path(folder)/'candidate'
        work.mkdir()
        patch = {}

        def stage(relative, data):
            path = work/relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
            patch[relative] = dict(before=seal['files'].get(relative), after=sha(path), file=relative)

        payloads = {str(KITS/(key+'.asset')): key for key in spec['edits']}
        for path in permitted-payloads.keys():
            stage(path, input_path(args.draft, path).read_bytes())
            require(patch[path]['after'] == reference_files[path], 'Draft changed during staging')
        for path, key in payloads.items():
            stage(path, input_path(ready/'payload', key+'.asset').read_bytes())
            inputs[path] = record['after'][key]['sha256']
            require(patch[path]['after'] == inputs[path] and
                    kit_buffers.digest(kit_buffers.native(work/path)) == spec['blender']['export']['files'][key+'.bin'],
                    'Reopened native asset differs from Blender '+key)
        (work/MASTERS).mkdir(parents=True, exist_ok=True)
        clean = work/MASTERS/(name+'.blend')
        require(portable.clean(master, clean) == 0 and sha(clean) == spec['inputs']['master'],
                'Clean private paths and verify the selected candidate')
        rel = str(clean.relative_to(work))
        patch[rel] = dict(before=seal['files'][rel], after=sha(clean), file=rel)
        info = dict(version=1, name=name, levels=levels, inputs=inputs, blend_sha256=sha(clean))
        stage(str(MASTERS/(name+'.json')), (json.dumps(info, sort_keys=True, indent=2)+'\n').encode())
        manifest = (json.dumps(patch, sort_keys=True, indent=2)+'\n').encode()
        (work/'overlay.json').write_bytes(manifest)
        verify()
        for path in inputs.keys() | patch.keys() | {lod.SOURCE}:
            current = input_path(root, path)
            require((sha(current) if current.exists() else None) == seal['files'].get(path), 'Source changed '+path)
        _bindings(root, spec['blender']['bindings'])
        require(input_path(args.draft, 'overlay.json').read_bytes() == draft_manifest, 'Changed draft manifest')
        _bindings(args.draft, {key:reference_files[key] for key in permitted}, 'Changed draft slot ')
        output = {key:row['after'] for key,row in patch.items()}
        output['overlay.json'] = kit_buffers.digest(manifest)
        observed = source_rights.inspect_kit(_candidate_files(work, output), seal)
        require(observed == output, 'Changed candidate output')
        masters.new_path(args.out, args.reader, args.case, args.draft)
        work.rename(args.out)
    return dict(name=name, levels=len(levels), added=sorted(extra), changed=sorted(spec['edits']),
                overlay=str(args.out/'overlay.json'), sha256=output['overlay.json'], receipt=args.receipt)
