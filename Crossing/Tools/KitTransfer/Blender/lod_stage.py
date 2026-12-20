"""Draft additional Unity LOD slots and stage the independently reviewed result.

The last native level seeds each new slot. This writes a private workspace
overlay only. It does not register a master, simplify geometry or publish.
"""
import json
from pathlib import Path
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
from workspace import input_path, require, sha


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
        new_guid = uuid.uuid4().hex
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
            uid = str(uuid.uuid4().int % (2**63 - 1) + 1)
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
    return dict(current, changes={k: dict(before=v, after=sha(work / k), file=k) for k, v in changes.items()})


def extend(root: Path, dest: Path, name: str, profiles: dict[str, dict]) -> dict:
    """Write only the changed files beneath an empty private directory."""
    require(isinstance(name, str) and re.fullmatch('[A-Za-z][A-Za-z0-9_]*', name)
            and not masters.mesh_policy.retired(name) and name not in masters.ORIGINALS |
            {'Heavy', 'ScoutFanFS', 'CombatPatrolCU'}, 'Unsupported or partitioned Blender master')
    require(dest.is_dir() and not dest.is_symlink() and not any(dest.iterdir()), 'Expected empty private destination')
    root, dest = root.resolve(), dest.resolve()
    require(not dest.is_relative_to(root / 'Crossing'), 'Draft must be outside the game project')
    try:
        with tempfile.TemporaryDirectory(dir=dest) as tmp:
            work = Path(tmp) / 'check'
            result = _draft(root, work, name, profiles)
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


def candidate(args):
    """Replace seeds with verified native geometry. Never publish to the source tree."""
    import sys
    from argparse import Namespace
    sys.path.insert(0, str(masters.HERE.parent))
    import transfer
    import workspace

    root, draft, reader = masters.ROOT, args.draft, args.reader
    name = args.name
    base = masters.setup(name)
    masters.bind(base, masters.MASTERS)
    require(all(p.is_absolute() and p.resolve() == p for p in (draft, reader, args.reopened)),
            'Use absolute physical paths')
    opened = transfer.read(input_path(args.reopened.parent, args.reopened.name))
    require(opened.get('receipt') == args.receipt and opened.get('family') == name
            and opened.get('status') == 'reopened', 'No independent reopen of this receipt')
    attempt = Path(opened['attempt'])
    require(attempt.is_absolute() and attempt.name.startswith('reopen-') and attempt.resolve() == attempt,
            'Invalid reader attempt')
    ready = attempt.parent/'ready'
    check = transfer.read(input_path(attempt, 'reopen.json'))
    tested = transfer.read(input_path(attempt.parent, 'request.json'))
    allow = [key+'='+channel for key, edits in tested['edits'].items() for channel in edits]
    options = Namespace(family=name, master=None, copy=reader, manifest=draft/(name+'.json'), camera=None,
                        exchange=draft/'bin', export_proof=draft/'proof.json', allow=allow, position=None)
    with workspace.lease(reader, None, read_only=True) as seal:
        workspace.verify(reader, seal)
        master, spec = transfer.request(options, seal)
        require(spec == tested and transfer.digest(spec) == opened['request']
                and opened['changed'] == spec['edits'] and bool(allow), 'Unreviewed or empty transfer')
        record = transfer.validate(ready, args.receipt, spec, reader)
        require(check['receipt'] == args.receipt and check['levels'] == record['after']
                and check['verify']['warm'] is False and check['provenance']['files'] == transfer.digest(seal['files'])
                and record['before'] == transfer.cohort(reader, transfer.blend.family(spec)),
                'Independent import, tier inventory or reader changed')
        # The approved export pins each seed, material, binding and actual
        # exchange. Refuse to stage against a different registered master.
        for ext in ('.blend', '.json'):
            path = str(MASTERS/(name+ext))
            require(seal['files'][path] == sha(input_path(root, path)), 'Master changed since review')
        return _overlay(args, base, spec, record, ready, master, seal['files'])


def _bindings(root, expected):
    for key, value in expected.items():
        source = input_path(root, key)
        require(source.exists() and sha(source) == value, 'Changed material or assembly '+key)


def _overlay(args, base, spec, record, ready, master, sealed):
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
    overlay = json.loads(input_path(args.draft, 'overlay.json').read_bytes(), object_pairs_hook=lod.unique)
    require(overlay.keys() == permitted, 'Unexpected draft changes')
    for key in inputs.keys() | {lod.SOURCE}:
        previous = input_path(root, key)
        before = sha(previous) if previous.exists() else None
        if key in overlay:
            require(overlay[key] == dict(before=before, after=sealed[key], file=key)
                    and sha(input_path(args.draft, key)) == sealed[key], 'Stale draft '+key)
        else:
            require(before == sealed[key], 'Changed input '+key)
    with tempfile.TemporaryDirectory(dir=args.out.parent) as folder:
        work = Path(folder)/'candidate'
        work.mkdir()
        patch = {}

        def stage(relative, data):
            path = work/relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
            source = input_path(root, relative)
            previous = sha(source) if source.exists() else None
            patch[relative] = dict(before=previous, after=sha(path), file=relative)

        payloads = {str(KITS/(key+'.asset')): key for key in spec['edits']}
        for path in permitted-payloads.keys():
            stage(path, input_path(args.draft, path).read_bytes())
            require(patch[path]['after'] == sealed[path], 'Draft changed during staging')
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
        patch[rel] = dict(before=sealed[rel], after=sha(clean), file=rel)
        info = dict(version=1, name=name, levels=levels, inputs=inputs, blend_sha256=sha(clean))
        stage(str(MASTERS/(name+'.json')), (json.dumps(info, sort_keys=True, indent=2)+'\n').encode())
        for path, row in patch.items():
            current = input_path(root, path)
            require((sha(current) if current.exists() else None) == row['before'], 'Source changed '+path)
        _bindings(root, spec['blender']['bindings'])
        (work/'overlay.json').write_text(json.dumps(patch, sort_keys=True, indent=2)+'\n')
        masters.new_path(args.out)
        work.rename(args.out)
    return dict(name=name, levels=len(levels), added=sorted(extra), changed=sorted(spec['edits']),
                overlay=str(args.out/'overlay.json'), receipt=args.receipt)
