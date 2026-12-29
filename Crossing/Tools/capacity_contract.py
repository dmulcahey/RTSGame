"""Capacity preflight for the generated scale, its readers and the trace graph.

The owner of each storage dimension is the catalogue. Register a reader by the
dimension it consumes, never by a copy of its implementation. Bind observations
to the actual files in the same receipt as the derived limits. A source check
does not exercise the compiled player, the GPU or an actual recording.
"""

import ast
import hashlib
import operator
import re
import struct
from functools import lru_cache


GRAPH = 'Crossing/Assets/Resources/RidgeTrace.vfx'

# Direct cross-system reads. Group by logical quantity, leaving local names,
# helpers, iteration order and unrelated code free to change. The independent
# production-tree test discovers readers outside the sparse staging inventory.
CHANNELS = {
    'Mobile': 'ActorState RidgeConfig RidgeStanding DuelTransport DuelLink',
    'Queue': 'RidgeConfig',
    'Sites': 'RidgeAdmin RidgeConfig RidgeGrid DuelTransport',
    'InitialMobile': 'RidgeConfig ScaleOpenings',
    'Walkers': 'MatchStream MatchState RidgeArmyGesture RidgeFormation RidgeFlightLedger '
               'RidgeFlightState RidgeOrders DuelOrders',
    'Contacts': 'DuelTypes RidgeConfig RidgeCandidates',
    'Command.Orders': 'MatchRecording MatchPlan RidgeArmyGesture RidgePlans',
    'Save.Mobile': 'ActorState',
    'Save.Contacts': 'ActorState MatchFile',
    'Save.Queue': 'ActorState',
    'Save.Orders': 'MatchPlan',
    'Wire.Mobile': 'DuelOrders',
    'Wire.Contacts': 'DuelTypes DuelTransport DuelLink TransitWireChecks',
    'Wire.Orders': 'RidgeArmyGesture DuelTransport DuelOrders DuelLink',
    'Render.Walkers': 'RidgeCompany RidgeIntent RidgeRoles',
    'Render.Contacts': 'RidgeFleetView RidgeMotion',
    'Render.SiteCapacity': 'RidgeIndustry RidgeEffects RidgeShroud',
    'Render.DrawBatch': 'RidgeCompany',
    'Render.Apertures': 'ViewRig',
    'Save.SiteRows': 'MatchTerrain',
    'Save.SiteBytes': 'MatchTerrain',
    'Save.MarkRows': 'MatchFile',
    'Save.MarkBytes': 'MatchFile',
    'Wire.SiteBytes': 'DuelTransport DuelLink',
}

# Include indirect readers in preflight, the digest seal and sparse KitTransfer
# projects. Exercise their runtime behavior in their owning suites. These
# groups describe who must be rechecked when a boundary changes.
GROUPS = {
    'Core': '''
        RidgeCapacity RidgeConfig RidgeDeployment RidgeParticipants RidgeDocks RidgeSites
        RidgeScaleSnapshot RidgeSiting RidgeBoard RidgeFelling RidgeLayout RidgeFrontier
        RidgeGrid RidgeAdvance RidgeAI RidgeAIPlacement RidgeStanding Duel DuelTypes
        RidgeArmyGesture RidgeFormation RidgeWatch RidgeWatchLedger RidgeWatchWorkload
        ActorState OpponentState MatchDirective MatchStream MatchInputs MatchPlayback
        MatchRecording MatchFile MatchIssue MatchLibrary MatchPlan MatchState MatchTerrain
        Ridge RidgeActorColumns RidgeDueWork RidgeRoster RidgeTactics RidgeAuthority
        RidgeCandidates RidgeFlightLedger RidgeFlightState RidgeFlightPath RidgeFlightContacts
        RidgeCombat RidgeRules LandscapeAudience''',
    'Link': 'ReportChanges DuelTransport DuelOrders DuelLink',
    'Client': '''
        RidgeAdmin RidgeCompany RidgeMetalWalkers RidgeMetalTable RidgeOrders RidgePlans
        RidgeFleetView RidgeSelection RidgeIndustry RidgeRoles RidgeCollectors RidgeEffects
        RidgeRemains RidgeShroud RidgeProjection RidgeMotion RidgeIntent ViewRig RidgeImpulses
        RidgeTraceBatch RidgeTraceGraph WatchDiagnostics WatchReplayDiagnostics''',
    'Valley': 'DeckShelter',
    'Editor': 'Package',
    'Crossing/Diagnostics': 'Probe',
    'Crossing/Tools/Atlas/inspection': 'WatchSequence',
    'Crossing/Server': 'Program HostCadence DuelHost',
    'Crossing/Tests': '''
        ScenarioFixtures TransitWireChecks RecordingChecks ScenarioFiles ActiveRosterChecks
        ScenarioCommand RoleHost ScaleOpenings WatchParity ScenarioScript''',
}
CS = {name: f'{folder}/{name}.cs' for folder, names in GROUPS.items() for name in names.split()}
READERS = {file: {key for key, names in CHANNELS.items() if name in names.split()}
           for name, file in CS.items()}
SOURCES = tuple(sorted(
    [path if path.startswith('Crossing/') else 'Crossing/Assets/' + path for path in READERS] +
    ['Crossing/' + folder + '/' + name + suffix for folder, suffix, names in (
        ('Tools', '.py', 'watch_stops watch positions watch_experiment'),
        ('Diagnostics', '.py', 'compare verify discovery pairs'),
        ('Assets/Valley/Resources/Valley', '.hlsl', 'RidgeWeather RidgeAperture'))
     for name in names.split()]))


def demand(condition, message):
    if not condition:
        raise ValueError('Capacity contract: ' + message)


def owner_values(cap, seats, participants):
    """Independent expected slots per applied profile, before touching a reader."""
    values = {'PairedSeats': seats, 'Participants': participants}
    data = {}
    for group in ('', 'command', 'save', 'wire', 'render'):
        owner = group.capitalize()
        prefix = owner + '.' if owner else ''
        rows = cap[group] if group else {k: cap[k] for k in ('initialMobile', 'mobile', 'sites', 'observerFloor')}
        for name, value in rows.items():
            key = name[:1].upper() + name[1:]
            data['RidgeCapacityData.' + owner + key] = value
            if owner != 'Render' or key != 'Mobile':
                values[prefix + key] = value
        if group != 'command':
            values[prefix + 'Contacts'] = seats * (rows['mobile'] + rows['sites'])
        if group in ('', 'render'):
            values[prefix + 'Walkers'] = seats * rows['mobile']
        if group in ('', 'save'):
            values[prefix + 'Queue'] = rows['mobile']
    values['Render.SiteCapacity'] = participants * cap['render']['sites']
    return data, values


def declarations(values):
    """Project concrete bounds and owner-to-reader edges into the scale receipt."""
    demand(set(CHANNELS) <= values.keys(), 'undeclared reader dimension')
    demand(all(name in CS for names in CHANNELS.values() for name in names.split()), 'unregistered reader')
    return {name: {'bound': size, 'unit': 'bytes per row' if name.endswith('Bytes') else 'slots',
                   'readers': sorted(CS[key] for key in CHANNELS.get(name, '').split())}
            for name, size in sorted(values.items())}


# Evaluate a deliberately small integer grammar. Never execute target source.
# An unresolved symbol or unsupported operation fails closed. Two unrelated
# channels can be equal at the installed profile, so also vary their inputs.
ARITHMETIC = {ast.Add: operator.add, ast.Sub: operator.sub, ast.Mult: operator.mul,
              ast.Div: operator.floordiv, ast.Gt: operator.gt, ast.GtE: operator.ge,
              ast.Lt: operator.lt, ast.LtE: operator.le, ast.Eq: operator.eq}
SIZE = {key: struct.calcsize('<' + code) for key, code in
        dict(byte='B', ushort='H', int='i', long='q', ulong='Q').items()}


@lru_cache(maxsize=512)
def parse(text):
    text = re.sub(r'\b(\d[\d_]*)[uUlL]+\b', r'\1', text)
    text = re.sub(r'\bsizeof\((\w+)\)', lambda m: str(SIZE[m[1]]), text)
    return ast.parse(text, mode='eval').body


def integer(text, env, where):
    def value(node):
        if isinstance(node, ast.Constant) and type(node.value) is int:
            return node.value
        if isinstance(node, (ast.Name, ast.Attribute)):
            return env[ast.unparse(node)]
        if isinstance(node, ast.BinOp):
            return ARITHMETIC[type(node.op)](value(node.left), value(node.right))
        if isinstance(node, ast.Compare) and len(node.ops) == 1:
            return ARITHMETIC[type(node.ops[0])](value(node.left), value(node.comparators[0]))
        if isinstance(node, ast.Call) and not node.keywords:
            func = {'checked': operator.index, 'Math.Min': min, 'Math.Max': max}[ast.unparse(node.func)]
            return func(*(value(arg) for arg in node.args))
        raise ValueError('expected integer expression')
    try:
        return value(parse(text))
    except (KeyError, TypeError, ValueError, ArithmeticError, SyntaxError) as exc:
        raise ValueError(f'Capacity contract: {where} unresolved integer bound {text}') from exc


def block(source, pattern, owner):
    """One specific declaration scope. A second function cannot witness a missing read."""
    starts = list(re.finditer(pattern + r'\s*\{', source))
    demand(len(starts) == 1, f'{owner} needs one definition')
    start = starts[0].end()
    depth = 1
    for token in re.finditer(r'[{}]', source[start:]):
        depth += 1 if token[0] == '{' else -1
        if not depth:
            return source[start:start + token.start()]
    raise ValueError(f'Capacity contract: incomplete {owner}')


def constants(body):
    # Only direct members of this type can declare its capacity.
    fields = {}
    depth = 0
    for token in re.finditer(r'[{}]|\bconst\s+int\s+([^;{}]+);', body):
        if token[1] is None:
            depth += 1 if token[0] == '{' else -1
        elif not depth:
            for field in re.split(r',(?=\s*\w+\s*=)', token[1]):
                name, _, expression = field.partition('=')
                name = name.strip()
                demand(name not in fields, f'duplicate integer member {name}')
                fields[name] = ''.join(expression.split())
    return fields


def projected_fields(source, cap, seats, participants):
    data, expected = owner_values(cap, seats, participants)
    # Use unequal diagnostic inputs even where installed slot counts match.
    tags = iter(range(11, 100))
    trial = {key: ({field: next(tags) for field in value} if isinstance(value, dict) else next(tags))
             for key, value in cap.items()}
    profiles = ((data, expected), owner_values(trial, seats, participants))
    enclosing = block(source, r'\bclass\s+RidgeCapacity\b', 'RidgeCapacity')
    for group in ('', 'Command', 'Wire', 'Save', 'Render'):
        body = block(enclosing, r'\bclass\s+' + group + r'\b', group) if group else enclosing
        fields = constants(body)
        prefix = group + '.' if group else ''
        # Check values and provenance. Distinct input tags expose even an
        # equal-valued substitution from a different generated column.
        for inputs, limits in profiles:
            env = dict(inputs, Participants=participants, PairedSeats=seats)
            env['RidgeCapacity.PairedSeats'] = seats
            for name, expression in fields.items():
                target = prefix + name
                if target not in expected:
                    continue
                actual = integer(expression, env, target)
                want = limits[target]
                demand(actual == want, f'{target} supplies {actual}, need {want} from its owner')
                env[name] = actual
            missing = {k.removeprefix(prefix) for k in expected if k.rpartition('.')[0] == group} - fields.keys()
            demand(not missing, f'{group or "RidgeCapacity"} missing {sorted(missing)}')
    return expected


# Exclude examples in comments, strings and disabled branches from declarations.
OMIT = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|'
                  r"'(?:\\.|[^'\\])*'|^\s*#if\s+(?:false|0)\b.*?^\s*#endif\b", re.S | re.M)
CHANNEL = re.compile(r'\bRidgeCapacity\.((?:Command|Save|Wire|Render)\.\w+|'
                     r'Mobile|Walkers|Sites|Queue|Contacts|InitialMobile)\b')


@lru_cache(maxsize=192)
def source_code(raw):
    return re.sub(r'\s*\.\s*', '.', OMIT.sub(' ', raw))


def uses(raw):
    return set(CHANNEL.findall(source_code(raw)))


def validate_readers(readers):
    for name, methods in WATCH.items():
        source = f'Crossing/{name}.py'
        missing = set(methods.split()) - watch_calls(readers[source], source)
        demand(not missing, f'{name} missing participant readers {sorted(missing)}')
    for key, expected in READERS.items():
        if key == CS['RidgeCapacity']:
            continue
        actual = uses(readers[key])
        demand(actual == expected, f'{key} unregistered or missing capacity reads {sorted(actual ^ expected)}')


def check_admission(core, values):
    """Solve a small set of real per-seat bounds with one constrained channel at a time."""
    key = 'RidgeCapacity.MobilePerSeat'
    seats, profile = one(core, r'intMobilePerSeat\(int(\w+),RidgeCapacityProfile(\w+)\)', key)
    body = block(core, r'intMobilePerSeat\([^{}]*\)', key)
    locals_ = re.findall(r'(?:int|var)(\w+)=([^;]+);', body)
    result = one(body, r'return([^;]+);', key)
    guards = one(core, r'boolAdmits\(int(\w+),RidgeConfig(\w+),RidgeCapacityProfile(\w+)\)=>([^;]+);', 'Admits')
    n, config, basis, guard = guards
    # Evaluate admission independently of the local names or operand order.
    guard = re.sub(r'(OpeningMobiles|MobilePerSeat)\([^)]+\)', r'\1', guard)
    total = ('Contacts', 'Save.Contacts', 'Wire.Contacts', 'Render.Contacts', profile + '.Contacts')
    mobiles = ('Walkers', 'Render.Walkers', profile + '.Walkers')
    for count in range(values['PairedSeats'], values['Participants'] + 1):
        sites = values['Sites']
        base = {**values, seats: count, profile + '.Sites': sites, profile + '.Contacts': values['Contacts'],
                profile + '.Walkers': values['Walkers']}
        for shorter in (None, *total, *mobiles):
            env = dict(base)
            if shorter:
                env[shorter] = count * (7 + (sites if shorter in total else 0)) - 1
            for name, expression in locals_:
                env[name] = integer(expression, env, key)
            expected = min(*(env[v] // count for v in mobiles), *(env[v] // count - sites for v in total))
            quantity(result, env, expected, key)
        # Admission is independent of the policy's chosen maximum.
        for delta in (0, 1):
            env = {**values, n: count, 'OpeningMobiles': 4, 'MobilePerSeat': 17, basis + '.Sites': sites,
                   config + '.Capacity': 17 + delta, config + '.SiteLimit': sites}
            demand(all(integer(expr, env, 'Admits') for expr in guard.split('&&')) == (delta == 0),
                   'RidgeCapacity rejects the last seat or admits excess')
        for dimension in ('Render.SiteCapacity', 'Save.Sites', 'Wire.Sites'):
            env[config + '.Capacity'] = 17
            env[dimension] = count * sites - 1 if dimension == 'Render.SiteCapacity' else sites - 1
            demand(not all(integer(expr, env, 'Admits') for expr in guard.split('&&')),
                   f'RidgeCapacity admits an undersized {dimension}')
            env[dimension] = values[dimension]


# The Watch tools read the authoritative participant metadata. Extract calls
# from the parsed source so a rename, whitespace or unrelated string is inert.
WATCH = {
    'Tools/watch_stops': 'participant_limits roster_size',
    'Tools/watch': 'case_roster participant_limits check_packets seat_rows viewpoint',
    'Tools/watch_experiment': 'participant_limits roster_size',
    'Tools/positions': 'declared_roster participant_limits',
    'Diagnostics/verify': 'case_roster check_packets',
    'Diagnostics/compare': 'case_roster seat_rows',
    'Diagnostics/pairs': 'case_roster',
    'Diagnostics/discovery': 'case_roster',
}


@lru_cache(maxsize=24)
def watch_calls(raw, source):
    try:
        tree = ast.parse(raw, filename=source)
    except SyntaxError as exc:
        raise ValueError(f'Capacity contract: unreadable {source}') from exc
    local = source == 'Crossing/Tools/watch_stops.py'
    names, prefixes = {}, set()
    for node in tree.body:
        if isinstance(node, ast.Import):
            prefixes.update(v.asname or v.name for v in node.names if v.name == 'watch_stops')
        if isinstance(node, ast.ImportFrom) and node.module == 'watch_stops':
            names.update({v.asname or v.name: v.name for v in node.names})
    calls = set()
    for node in ast.walk(tree):
        if not isinstance(node, ast.Call):
            continue
        f = node.func
        if isinstance(f, ast.Name) and (local or f.id in names):
            calls.add(names.get(f.id, f.id))
        if isinstance(f, ast.Attribute) and isinstance(f.value, ast.Name) and f.value.id in prefixes:
            calls.add(f.attr)
    return calls


def one(text, pattern, where):
    matches = re.findall(pattern, text)
    demand(len(matches) == 1, f'{where} expected a unique reader, got {len(matches)}')
    return matches[0]


def quantity(expression, env, needed, where):
    actual = integer(expression, env, where)
    demand(actual == needed, f'{where} needs {needed}, got {actual}')


def endpoints(body, symbol, maximum, where, *, count=1, refuse=True, used=0):
    """Evaluate actual comparison at the final legal count and its successor."""
    tests = re.findall(r'(?<![<>=])([<>]=?)(' + re.escape(symbol) + r'\b(?:[-+]\w+)*)', body)
    demand(len(tests) == count, f'{where} expected {count} {symbol} bounds, found {len(tests)}')
    for op, expression in tests:
        inputs = {symbol: maximum}
        if used:
            name = one(expression, r'-(\w+)', where)
            inputs[name] = used
        for n in (maximum - used, maximum - used + 1):
            result = integer(str(n) + op + expression, inputs, where)
            demand(result == ((n + used > maximum) == refuse), f'{where} wrong {symbol} boundary at {n}')


def live_readers(readers, values):
    """Inspect the receiving allocation, slice or admission. Ignore incidental old text."""
    def code(name):
        return ''.join(source_code(readers[CS[name]]).split())

    walkers = values['Walkers']
    for name, count in (('RidgeOrders', 1), ('RidgeFormation', 3), ('DuelOrders', 1)):
        endpoints(code(name), 'RidgeCapacity.Walkers', walkers, CS[name], count=count)
    name = 'RidgeCandidates'
    endpoints(code(name), 'RidgeCapacity.Contacts', values['Contacts'], CS[name], refuse=False)
    for name, owner in (('RidgeCandidates', 'Contacts'), ('RidgeOrders', 'Walkers')):
        capacity = 'RidgeCapacity.' + owner
        expression = one(code(name), r'Math.Min\((?:\w+.Count,)?(' + re.escape(capacity) + r'[^,)]*)', CS[name])
        quantity(expression, {capacity: values[owner]}, values[owner], CS[name])

    # The flight column has to contain every intervening actor at the cut.
    # Name the type and the two actual sinks, then evaluate them on partial
    # and complete rosters. The scratch and local variable names are free.
    path = CS['RidgeFlightContacts']
    body = block(source_code(readers[path]), r'\bclass\s+FlightContacts\b', path)
    column = one(body, r'PhaseColumn<FlightBody>\s+(\w+)\s*=', path)
    for method, operation in (('Begin', 'Reserve'), ('End', 'Slice')):
        arg = one(body, rf'\bvoid\s+{method}\s*\(\s*Duel\s+(\w+)\s*\)', path)
        scope = block(body, rf'\bvoid\s+{method}\s*\([^)]*\)', path)
        prefix = column + ('.Span' if operation == 'Slice' else '')
        call = re.escape(prefix + '.' + operation) + r'\([^,]*,([^;]+?)\)(?:\))?;'
        compact = ''.join(scope.split())
        expression = one(compact, call, path)
        if operation == 'Reserve':
            rows = one(scope, r'\b(\w+)\s*=\s*' + column + r'\.Reserve\(', path)
            index, test = one(compact, r'for\(int(\w+)=0;([^;]+);(?:\1\+\+|\+\+\1)\)', path)
            write = one(compact, rows + r'\[([^]]+)\]=newFlightBody\b', path)
        for active in (1, 33, values['Contacts']):
            env = {arg + '.units.Count': active}
            for local in re.findall(r'\b(?:var|int)\s+(\w+)\s*=\s*' + arg + r'\.units\.Count\s*;', scope):
                env[local] = active
            quantity(expression, env, active, f'{path} {method} {operation}')
            if operation == 'Reserve':
                env[rows + '.Length'] = active
                for i in (0, active - 1, active):
                    env[index] = i
                    quantity(test, env, i < active, path + ' populated rows')
                    if i < active:
                        quantity(write, env, i, path + ' destination')

    # A correct resident list cannot witness the separately decoded live roster.
    actor = code('ActorState')
    for consumer in ('RosterEntry', 'Room'):
        quantity(one(actor, r'\.' + consumer + r',([^;]+)\);', CS['ActorState']),
                 {'RidgeCapacity.Save.Contacts': values['Save.Contacts']},
                 values['Save.Contacts'], CS['ActorState'])

    # Each seat needs its own set of masks. A non-full last word remains live.
    name = 'RidgeDueWork'
    scope = block(source_code(readers[CS[name]]), r'\bvoid\s+Begin\s*\([^)]*\)', name)
    words = one(scope, r'(\w+)\s*=\s*CandidateWords\(', name)
    game = one(scope, r'CandidateWords\((\w+).units.Count\)', name)
    length, expression = one(scope, r'\bint\s+(\w+)\s*=\s*([^;]+);', name)
    reserve = one(scope, r'\.Reserve\([^,]+,([^)]+)\)', name)
    for seats in (values['PairedSeats'], values['Participants']):
        count = (values['Contacts'] + 31) // 32
        slots = integer(expression, {words: count, game + '.SeatCount': seats, 'FarGroups': 4}, name)
        quantity(reserve, {length: slots}, count * (4 + 2 * seats), name)
    body = code(name)
    demand(re.search(r'foreach\(int\w+in\w+\.units\.Hot\.Health\)', body), f'{name} short health span')
    masks = re.findall(r'\[(SurvivorGroup[^]]+)\]', body)
    demand(len(masks) == 2, f'{name} missing survivor mask read or write')
    for address in masks:
        last = one(address, r'\+(\w+)', name)
        quantity(address, {'SurvivorGroup': 3, words: count, last: count - 1}, 4 * count - 1, name)

    # Typed source data, measured against independent non-square dimensions.
    grades = block(source_code(readers[CS['RidgeAuthority']]), r'\bclass\s+SurveyGrades\b', 'SurveyGrades')
    cols = one(grades, r'(\w+)\s*=\s*RidgeExploration\.Columns\(', 'RidgeAuthority')
    rows = one(grades, r'(\w+)\s*=\s*RidgeExploration\.Rows\(', 'RidgeAuthority')
    extent = one(grades, r'new\s+int\[([^\]]+)\]', 'RidgeAuthority')
    quantity(extent, {cols: 53, rows: 17}, 53 * 17, 'RidgeAuthority survey plane')
    firing = source_code(readers[CS['RidgeCombat']])
    slot = one(firing, r'\bFiringClass\(\s*Duel\s+\w+\s*,\s*Unit\s+\w+\s*,\s*int\s+(\w+)', 'RidgeCombat')
    firing = block(firing, r'\bAimClass\s+FiringClass\([^)]*\)', 'RidgeCombat')
    row = one(firing, r'\w+\[([^]]+)\]\.Eligible\s*\?', 'RidgeCombat eligibility')
    quantity(row, {slot: values['Contacts'] - 1}, values['Contacts'] - 1, 'RidgeCombat eligibility')

    # The publication must supply aligned whole columns, including the tail.
    reports = code('RidgeRules')
    for field in ('X', 'Y', 'FaceX', 'FaceY', 'Heading', 'Health', 'Maximum', 'FiringAt'):
        demand(re.search(r'=\w+\.' + field + r';', reports), f'RidgeRules short publication {field}')
    demand(not re.search(r'\.(?:Contains|With)\(\w+%64\)', reports), 'Core/RidgeRules.cs folded resource index')
    pads = re.findall(r'(?:new|stackalloc)bool\[(RidgeLayout\.[^]]+)\]', code('RidgeSelection'))
    demand(len(pads) == 2 and all(p == 'RidgeLayout.PadCount' for p in pads),
           'Client/RidgeSelection.cs short pad storage')

    # Memory is bounded by issued IDs and decodable bytes, independent of live slots.
    live = code('RidgeCapacity')
    for group, count, width in (('Save', 'Site', '<8i'), ('Save', 'Mark', '<6iB'),
                                ('Wire', 'Site', '<6iHBB')):
        owner = block(live, 'staticclass' + group, group)
        size = struct.calcsize(width)
        label = group + '.' + count
        quantity(one(owner, count + r'Bytes=([^;,]+)', label), {}, size, label)
        values[label + 'Bytes'] = size
        if group == 'Save':
            budget = int(one(code('MatchState'), r'BlockMiB=([0-9_]+);', label)) << 20
            rows = budget // size
            quantity(one(owner, count + r'Rows=([^;,]+)', label),
                     {'Duel.BlockLimit': budget, count + 'Bytes': size}, rows, CS['RidgeCapacity'])
            values[label + 'Rows'] = rows
    transfer = code('DuelTransport')
    frame = one(transfer, r'MaxSiteRows=([^;]+);', 'DuelTransport')
    amount = values['Wire.SiteBytes']
    budget = integer(one(transfer, r'constintMaxReport=([^;]+);', 'DuelTransport'),
                     {'RidgeCapacity.Wire.Contacts': values['Wire.Contacts'],
                      'DirectiveCodec.QueueLimit': 255, 'DirectiveCodec.Size': struct.calcsize('<B6iB')},
                     CS['DuelTransport'])
    demand(0 < budget < 1 << 31, 'DuelTransport report budget exceeds signed lengths')
    max_rows = (budget - SIZE['int']) // amount
    for n in (254, 255, 256, 257, max_rows):
        for available in (n * amount, n * amount - 1):
            quantity(frame, {'MaxReport': available + SIZE['int'], 'RidgeCapacity.Wire.SiteBytes': amount},
                     available // amount, CS['DuelTransport'])
    wire = code('DuelLink')
    endpoints(wire, 'DuelTransport.MaxSiteRows', max_rows, CS['DuelLink'])
    writer = block(wire, r'voidWriteRemembered\([^()]*\)', 'DuelLink')
    reader = block(wire, r'voidReadRemembered\([^()]*\)', 'DuelLink')
    demand(re.search(r'\.Write\(\w+\.Count\);', writer) and re.match(r'int\w+=\w+\.ReadInt32\(\);', reader)
           and all('.FitsReader(' in part for part in (reader, writer)), CS['DuelLink'] + ' site count or budget')
    for name in ('MatchTerrain', 'MatchFile'):
        demand('.FixedRows(' in code(name), f'{name} missing fixed-width site bound')

    for name, op in (('RidgeGrid', 2), ('DuelLink', 2)):
        endpoints(code(name), 'RidgeEconomy.WreckLimit', 255, CS[name], count=op)
    demand(re.search(r'\.Count\([^;]+,RidgeEconomy\.WreckLimit\);', code('RidgeGrid')), 'RidgeGrid wreck rows')
    lanes = code('RidgeFelling')
    endpoints(lanes, 'MaximumFrameWidth', 1 << 20, 'RidgeFelling wire mm', refuse=False)
    endpoints(lanes, 'scale.MaximumLaneWidth', 54001, 'RidgeFelling directive mm', refuse=False)
    endpoints(lanes, 'map.Scale.MaximumLaneWidth', 54001, 'RidgeFelling cut mm', refuse=False)
    lane_owner = code('RidgeScaleSnapshot')
    demand(re.search(r'Math\.Max\(\w+,RidgeFelling\.GroupWidth\(this,\w+\)\)', lane_owner)
           and re.search(r'\w+<=RidgeDesigns\.Last;', lane_owner), 'RidgeScaleSnapshot excludes a hull')
    frame = (1 << 16) - 1
    demand(re.search(r'CutCapacity=ushort.MaxValue;', lanes), 'RidgeFelling station width')
    demand(re.search(r'<=CutCapacity-\w+\.Cuts\.Length;', lanes), 'RidgeFelling shared station capacity')
    demand(re.search(r'\.Count\([^;]+,CutCapacity\)', lanes), 'RidgeFelling station reader')
    wire = code('DuelLink')
    for method in ('WriteCutRows', 'ReadCutRows'):
        scope = block(wire, method + r'\([^;{}]*\)', method)
        # Endpoints exercise the remaining allowance after the first batch.
        remaining = one(scope, r'([<>]=?RidgeMap.CutCapacity-\w+)', method)
        endpoints(remaining, 'RidgeMap.CutCapacity', frame, method, used=37)
    demand(re.search(r'ReadCutRows\([^;]*,true,\w+.Length\)', wire), 'Pending cuts missing prior rows')
    cut_bytes = one(code('TransitWireChecks'), r'RidgeMap\.CutCapacity\*(\d+)\*sizeof\(int\)', 'TransitWireChecks')
    demand(int(cut_bytes) * SIZE['int'] == struct.calcsize('<4i'), 'TransitWireChecks cut reserve')

    # Compare upload shapes at a partial and a full draw. The GPU fixture
    # checks the actual upload, fallback and last visible row independently.
    trays = code('RidgeCollectors')
    stage = one(code('RidgeCompany'), r'newRidgeRoles\.TrayJobs\([^,]+,([^,]+),', 'RidgeCompany')
    demand(re.fullmatch(r'\w+\.Length', stage), 'RidgeCompany short tray roster')
    arg = one(trays, r'TrayJobs\(RidgeCompany\w+,int(\w+),bool\w+\)', 'RidgeCollectors')
    field, assign = one(trays, r'this\.(\w+)=(' + arg + r'[^;]*);', 'RidgeCollectors')
    work = one(trays, r'newNativeArray<Work>\(([^,]+),', 'RidgeCollectors')
    extent = values['Render.Walkers']
    quantity(assign, {arg: extent}, extent, 'RidgeCollectors constructor')
    quantity(work, {field: extent}, extent, 'RidgeCollectors jobs')
    for symbol in ('Count', 'Limit'):
        tests = re.findall(r'if\(\w+>=(' + symbol + r'(?:[-+]\d+)?)\)throw', trays)
        demand(tests, f'RidgeCollectors missing {symbol} guard')
        for test in tests:
            quantity(test, {symbol: extent}, extent, 'RidgeCollectors guard')
    dimensions = re.findall(r'Array.Resize\(ref\w+,Math.Min\(([^,]+),', trays)
    demand(len(dimensions) == 2, 'RidgeCollectors missing rows or instruments')
    for test in dimensions:
        quantity(test, {'Limit': extent}, extent, 'RidgeCollectors growth')
    columns = re.findall(r'new(?:float|CollectorTransform)\[(RidgeCompany.PropertyRows[^]]+)\]', trays)
    demand(len(columns) == 2, 'RidgeCollectors property columns')
    for column in columns:
        count = re.sub(r'RidgeCompany.PropertyRows\(Limit\)', 'rows', column)
        quantity(count, {'rows': 19}, 19, 'RidgeCollectors property rows')
    deck = code('DeckShelter')
    pixels = one(deck, r'newVector4\[([^]]+)\]', 'DeckShelter')
    width, height = one(deck, r'newTexture2D\(([^,]+),([^,]+),TextureFormat\.RGBAFloat,', 'DeckShelter')
    env = {'Columns': 2, 'Capacity': 41}
    for value, required in ((pixels, 82), (width, 2), (height, 41)):
        quantity(value, env, required, 'DeckShelter')


def check_deck_readers(weather):
    # Each shader function must reach both columns on its own last row.
    # Extract local names and evaluate the active loop or adjacent-row guard.
    for name in ('DeckRain', 'DeckLight', 'DeckOverlap'):
        where = 'RidgeWeather ' + name
        body = block(weather, '(?:float|void)' + name + r'\([^()]*\)', where)
        if name == 'DeckOverlap':
            out = one(weather, r'voidDeckOverlap\([^)]*outfloat(\w+)\)', where)
            guard = r'if\((\w+)<0\|\|([^;]+?)\)return;'
            row, condition = one(body, guard, where)
            outside = True
            demand(body.startswith(out + '=0;'), where + ' must return zero outside the deck')
        else:
            guard = r'for\(int(\w+)=0;([^;]+);(?:\1\+\+|\+\+\1)\)'
            row, condition = one(body, guard, where)
            outside = False
        start = re.search(guard, body).end()
        loads = list(re.finditer(r'LOAD_TEXTURE2D\(_DeckRoofs,int2\((\d+),([^)]*)\)\)', body))
        demand(sorted(m[1] for m in loads) == ['0', '1'] and all(m.start() >= start for m in loads),
               where + ' must guard both reads')
        for count in (1, 41):
            for i in (count - 1, count):
                env = {row: i, '_DeckBounds.x': count}
                quantity(condition.replace('(int)', ''), env, (i >= count) == outside, where)
                if i < count:
                    for load in loads:
                        quantity(load[2], env, i, where)
        if name == 'DeckLight':
            index, overlap = one(body, r'DeckOverlap\((\w+),[^;]+,(\w+)\);', where)
            demand(index == row and re.search(r'(\w+)=max\(0,\1-' + overlap + r'\);', body),
                   where + ' must remove the shared overlap')


def check_abi(readers):
    # Preserve checks on the binary ABI. A round trip cannot detect two
    # peers which have both narrowed the same field.
    wire = readers[CS['DuelLink']]
    for field in ('Queued', 'Maintain'):
        demand(re.search(r'\.Write\(\w+\.' + field + r'\);', wire)
               and re.search(r'\.' + field + r'=\w+\.ReadInt32\(\);', wire),
               'DuelLink int32 ' + field)
    events = one(wire, r'int(\w+)=[^;]*\?\?\w+\.Events\.Length;', 'DuelLink event count')
    for field in (r'\w+\.Contacts\.Length', r'\w+\.Residents\.Length', events):
        demand(re.search(r'\.Write\(' + field + r'\);', wire), 'DuelLink int32 ' + field)
    for guard in (r'\(uint\)\w+>Math\.Min\(RidgeCapacity\.Wire\.Contacts',
                  r'\w+<0\|\|\w+>\w+\.Layout\.Scale\.Profile\.Mobile',
                  r'\(uint\)\w+>BattleEvent\.NetworkLimit'):
        demand(re.search(r'int\w+=\w+\.ReadInt32\(\);if\(' + guard, wire), 'DuelLink int32 bounded count')
    demand(re.search(r'\.Write\(checked\(\(ushort\)\w+.Length\)\);', wire)
           and re.search(r'ReadCutRows\([^;{}]+\)\{int\w+=\w+\.ReadUInt16\(\);', wire),
           'DuelLink clearings require unsigned 16-bit lengths')
    for label in ('Mobile', 'Sites'):
        demand(re.search(r'\+\+\w+\[\w+\.Seat\]>\w+\.Profile\.' + label, wire),
               'DuelLink missing per-seat count ' + label)
    demand(re.search(r'\[\w+\.Seat\]\+=\w+\.Queued\)>\w+\.Profile\.Mobile', wire),
           'DuelLink missing paid reservations')
    for owner, width in (('WordBits', 64), ('Capacity', 128)):
        quantity(one(readers[CS['DuelTypes']], 'constint' + owner + r'=([^;]+);', CS['DuelTypes']),
                 {'WordBits': 64}, width, CS['DuelTypes'])
    demand(re.search(r'\.Write\(\w+\.High\);', wire)
           and re.search(r'>SeamMask\.WordBits\?\w+\.ReadUInt64\(\):0UL', wire),
           'Link/DuelLink.cs requires both seam words')
    gesture = readers[CS['RidgeArmyGesture']]
    for field in ('members', 'frame'):
        demand(re.search(r'\.Write\(' + field + r'\.Length\);', gesture), CS['RidgeArmyGesture'] + ' int32 frame')
    journal = block(gesture, r'ReadJournal\(BinaryReader\w+\)', 'ReadJournal')
    demand(len(re.findall(r'\.ReadInt32\(\)', journal)) == 3, CS['RidgeArmyGesture'] + ' int32 journal')
    extent = one(gesture, r'MaximumMembers=>([^;]+);', CS['RidgeArmyGesture'])
    for channel in ('Walkers', 'Command.Orders', 'Wire.Orders'):
        # Vary each reader independently, including an intentionally shorter one.
        env = {'RidgeCapacity.' + key: 127 if key == channel else 128
               for key in ('Walkers', 'Command.Orders', 'Wire.Orders')}
        quantity(extent, env, 127, CS['RidgeArmyGesture'])
    peer = readers[CS['DuelTransport']]
    order = ['Default.Version', 'Mobile', 'Sites', 'Wire.Orders', 'Participants']
    writes = re.findall(r'\.Write\(RidgeCapacity\.([\w.]+)\);', peer)
    demand(writes[:len(order)] == order, 'DuelTransport incorrect hello order')
    hello = block(peer, r'boolCompatible\(BinaryReader[^{};]*\)', 'DuelTransport hello')
    for name, field in zip(re.findall(r'(?:int|,)(\w+)=\w+\.ReadInt32\(\)', hello)[:len(order)], order, strict=True):
        demand(re.search(name + r'(?:==|!=)RidgeCapacity\.' + re.escape(field) + r'\b', hello),
               'DuelTransport unverified ' + field)
    demand(re.search(r'\.Write\(Physical\)', peer) and re.search(r'\.ReadByte\(\)==\w+;', hello),
           'DuelTransport missing physical identity')
    directive = readers[CS['MatchDirective']]
    quantity(one(directive, r'constintSize=([^;]+);', 'DirectiveCodec'), {},
             struct.calcsize('<B6iB'), 'DirectiveCodec')
    quantity(one(directive, r'constintQueueLimit=([^;]+);', 'DirectiveCodec'), {'byte.MaxValue': 255},
             255, 'DirectiveCodec')
    aperture = readers['Valley/Resources/Valley/RidgeAperture.hlsl']
    demand('TEXTURE2D(_RidgeApertures)' in aperture and '_RidgeApertureCount<=RIDGE_APERTURES' in aperture,
           'RidgeAperture shader projection')


def check_history(readers, archive, values, reserve):
    def source(owner):
        return readers[CS[owner]]

    # Derive the production envelope again from its actual constant fields.
    # Keep archive_limits independent of those expressions and codec values.
    state = source('MatchState')
    env = {'RidgeCapacity.Walkers': values['Walkers'], 'DirectiveCodec.QueueLimit': 255,
           'DirectiveCodec.Size': struct.calcsize('<B6iB'), 'SnapshotReserve': reserve}
    for owner, field in (('MatchState', 'BlockMiB'), ('MatchState', 'BlockLimit'),
                         ('MatchState', 'IncludedQueues'), ('MatchState', 'ExtraQueues'),
                         ('MatchState', 'ExtraOrders'), ('MatchState', 'StateLimit'),
                         ('MatchPlayback', 'MaximumBytes'), ('MatchPlayback', 'ExpandedLimit'),
                         ('MatchFile', 'FileLimit')):
        expression = one(source(owner), r'const(?:int|long)' + field + r'=([^;]+);', owner)
        if '?' in expression:
            condition, yes, no = re.split('[?:]', expression)
            expression = yes if integer(condition, env, owner) else no
        env[field] = integer(expression.replace('(long)', ''), env, owner)
        if field == 'StateLimit':
            env['Duel.StateLimit'] = env[field]
    for key, field in (('checkpoint', 'StateLimit'), ('body', 'MaximumBytes'),
                       ('expanded', 'ExpandedLimit'), ('compressed', 'FileLimit')):
        demand(env[field] == archive[key], 'archive ' + field + ' differs from independent byte budget')

    # Test each exposed comparison in its owning channel. Local variable names
    # are immaterial. The last byte is legal, the following byte is not.
    for field, owners in (
            ('StateLimit', 'MatchState'),
            ('HeaderLimit', 'MatchLibrary'),
            ('Duel.BlockLimit', 'MatchFile MatchRecording'),
            ('MaximumBytes', 'MatchFile RecordingChecks'),
            ('ExpandedLimit', 'MatchFile'),
            ('FileLimit', 'MatchFile RecordingChecks'),
            ('RecordedMatch.FileLimit', 'MatchLibrary RidgeWatchWorkload')):
        for owner in owners.split():
            comparisons = re.findall(r'([<>]=?)' + re.escape(field) + r'\b', source(owner))
            demand(comparisons and all(op == '<=' for op in comparisons),
                   f'{owner} loses the last legal {field} byte')
    for owner in ('MatchIssue', 'Program'):
        endpoints(source(owner), 'RecordedMatch.FileLimit', archive['compressed'], owner)
    for owner in ('MatchState', 'MatchFile', 'MatchRecording', 'ScenarioFixtures'):
        for argument in re.findall(r'Check(?:Body|State|File|Expanded)Size\(([^;{}]+?)\);', source(owner)):
            demand(not re.search(r'[-+]\d+$', argument), owner + ' shifted size check')
    file = source('MatchFile')
    demand(re.search(r'Exact\(\w+,\w+,\w+\);', file) and
           re.search(r'int(\w+)=Duel\.BlockLimit\)', file) and
           re.search(r'\w+<=\w+&&\w+<=\w+.BaseStream.Length-', file),
           'MatchFile block length')
    for owner in ('MatchFile', 'MatchRecording'):
        demand(re.search(r'<=expanded\b', source(owner)), owner + ' expanded count')
    history = source('MatchRecording')
    for key in ('MaximumBytes', 'MaximumEntries', 'ExpandedLimit'):
        demand(re.search(r'>RecordedMatch\.' + key + r'-[A-Za-z]', history),
               'MatchRecording ' + key + ' reserve')
    demand(not re.search(r'Math\.Max\(0,RecordedMatch\.MaximumBytes[-+]\d', history),
           'MatchRecording remaining bytes')
    stream = source('MatchStream')
    demand(re.search(r'-\w+<=remaining&&', stream) and
           re.search(r'remaining-=Math.Max\(0,\w+-\w+\);', stream),
           'MatchStream pending collection budget')
    demand(re.search(r'\?RecordedMatch\.FileLimit:', source('ScenarioCommand')), 'ScenarioCommand file cap')
    loader = source('ScenarioFiles')
    limit = one(loader, r'int(\w+)=RecordedMatch\.FileLimit\)', 'ScenarioFiles')
    endpoints(loader, limit, archive['compressed'], 'ScenarioFiles')


def check_work(sources, values):
    # This is a byte-free index probe. The staged replay suite separately
    # checks admissions, movement and activity on the actual roster.
    producer = ''.join(source_code(sources[CS['ActiveRosterChecks']]).split())
    worker = ''.join(source_code(sources[CS['RidgeWatchWorkload']]).split())
    owner = 'ActiveRosterChecks'
    n, seats = one(producer, r'RosterOpening\(int(\w+),int(\w+),', owner)
    opening = block(producer, r'DuelRosterOpening\([^;{}]*\)', owner)
    cap = one(opening, r'int(\w+)=RidgeCapacity\.MobilePerSeat\(' + seats + ',', owner)
    test = one(opening, n + r'([<>]=?)\(long\)([^;]+?)\)thrownewArgumentOutOfRangeException', owner)
    for count in (values['PairedSeats'], values['Participants']):
        maximum = min(values['Walkers'] // count, values['Contacts'] // count - values['Sites'])
        if maximum <= 0:  # A reduced two-seat fixture need not admit eight seats.
            continue
        for size in (count * maximum, count * maximum + 1):
            demand(integer(str(size) + ''.join(test), {seats: count, cap: maximum}, owner) == (size > count * maximum),
                   'ActiveRosterChecks wrong seat boundary')
    extent = one(producer, r'new\(int,Directive,Directive\)\[([^]]+)\]', owner)
    length = one(producer, r'StageMovementRoster\(int(\w+)\)', owner)
    actual = one(producer, r'\.StageMovementRoster\((\w+(?:[+-]\d+)?)\)', owner)
    end = values['Walkers']
    quantity(extent, {length: end}, end, owner)
    quantity(actual, {re.match(r'\w+', actual)[0]: end}, end, owner)
    scope = block(worker, r'voidCheckWatchOpening\([^;{}]*\)', 'CheckWatchOpening')
    count = one(scope, r'newint\[([^]]+)\]', 'RidgeWatchWorkload')
    quantity(count, {'SeatCount': values['Participants']}, values['Participants'], 'RidgeWatchWorkload')
    share = one(worker, r'\+\(\w+([<>]=?)\w+%\w+\?1:0\)', 'RidgeWatchWorkload')
    demand(share == '<', 'RidgeWatchWorkload allocates a spurious remainder')
    scope = block(worker, r'voidCheckMovementRows\([^;{}]*\)', 'CheckMovementRows')
    limit = one(worker, r'CheckMovementRows\(RecordedMatch\w+,int(\w+),', 'CheckMovementRows')
    row, final = one(scope, r'Check\((\w+)==([^,]+),\);', 'CheckMovementRows')
    leg, bound = one(scope, r'for\(int(\w+)=0;\w+<([^;]+);', 'CheckMovementRows')
    legs = int(one(worker, r'constintMovementLegs=(\d+);', 'RidgeWatchWorkload'))
    quantity(bound, {'RidgeWatchWorkload.MovementLegs': legs}, legs, 'CheckMovementRows')
    quantity(final, {limit: end}, end, 'CheckMovementRows')
    reads = re.findall(r'\.Input\(([^)]+)\)', scope)
    demand(len(reads) == 2, 'CheckMovementRows expected home and movement inputs')
    for index in (0, legs - 1):
        for offset in (0, end - 1):
            args = {limit: end, row: offset, leg: index}
            quantity(reads[0], args, end + offset, 'CheckMovementRows home')
            quantity(reads[1], args, index * end + offset, 'CheckMovementRows leg')



def trace_graph(original, slots):
    """Change just the scalar on the one particle system. Leave all other bytes intact."""
    blocks = re.split(rb'(?m)(^--- !u!\d+ &-?\d+\r?\n)', original)
    particle = b'  m_EditorClassIdentifier: Unity.VisualEffectGraph.Editor::UnityEditor.VFX.VFXDataParticle'
    matches = [i for i in range(2, len(blocks), 2) if particle in blocks[i].splitlines()]
    demand(len(matches) == 1, f'{GRAPH} needs exactly one trace particle system')
    i = matches[0]
    demand(b'  dataType: 0' in blocks[i].splitlines(), f'{GRAPH} has an unsupported particle type')
    fields = re.findall(rb'(?m)^  capacity:.*$', blocks[i])
    demand(len(fields) == 1 and re.fullmatch(rb'  capacity: [0-9]+\r?', fields[0]),
           f'{GRAPH} needs one direct particle capacity')
    blocks[i] = re.sub(rb'(?m)^  capacity: [0-9]+', f'  capacity: {slots}'.encode(), blocks[i], count=1)
    return b''.join(blocks)


def archive_limits(walkers, included, block_mib):
    # Independent wire arithmetic. The wire check fixes the two bytes and
    # six Int32 fields. Plans and pending actor orders have separate owners.
    directive = struct.calcsize('<B6iB')
    per_queue = struct.calcsize('<i') + ((1 << 8) - 1) * directive
    block = block_mib << 20
    demand(0 < included * per_queue < block, 'included pending queues exhaust the private block')
    state = block + max(0, walkers - included) * per_queue
    raw = 2 * state
    compressed = raw + (1 << 20)
    demand(compressed < 1 << 31, 'compressed match exceeds signed archive lengths')
    return dict(checkpoint=state, body=raw, compressed=compressed)


def inspect(root, capacity):
    """Return the actual input digests, derived limits and expected graph, if applicable."""
    files = {}
    def load(key):
        f = root/key
        demand(f.is_file() and not f.is_symlink(), 'missing or linked reader ' + key)
        data = f.read_bytes()
        files[key] = hashlib.sha256(data).hexdigest()
        return data


    sources = {key.removeprefix('Crossing/Assets/'): load(key).decode('utf-8-sig') for key in SOURCES}
    validate_readers(sources)
    readers = {name: ''.join(source_code(raw).split()) for name, raw in sources.items()
               if not name.endswith('.py')}
    readers[CS['RidgeConfig']] = ''.join(re.sub(r'//[^\n]*|/\*.*?\*/', '', sources[CS['RidgeConfig']], flags=re.S).split())

    check_deck_readers(readers['Valley/Resources/Valley/RidgeWeather.hlsl'])

    def number(name, field):
        values = re.findall(r'(?:constint|,)' + field + r'=([0-9_]+)[,;]', readers['Core/' + name + '.cs'])
        demand(len(values) == 1, f'expected one integer {name}.{field}')
        return int(values[0])
    seats = number('RidgeCapacity', 'PairedSeats')
    per_actor = number('MatchPlan', 'OrdersPerActor')
    demand(0 < number('RidgeRules', 'WreckLimit') <= (1 << 8) - 1,
           'wreck count does not fit the one-byte report field')
    cap = capacity

    core = readers[CS['RidgeCapacity']]
    participants = number('RidgeCapacity', 'Participants')
    demand(seats == 2 and seats <= participants < 31,
           'paired storage and signed participant mask must cover admitted seats')
    values = projected_fields(source_code(sources[CS['RidgeCapacity']]), cap, seats, participants)
    check_admission(core, values)
    live_readers(sources, values)
    check_abi(readers)
    check_work(sources, values)
    archive = archive_limits(seats * cap['mobile'], number('MatchState', 'IncludedQueues'),
                             number('MatchState', 'BlockMiB'))
    cadence = number('MatchRecording', 'DefaultSnapshotEvery')
    demand(cadence > 0, 'recording cadence must be positive')
    reserve = 60 * 60 * number('Duel', 'Rate') // cadence
    archive['expanded'] = archive['body'] + archive['checkpoint'] * reserve
    demand(archive['body'] < archive['expanded'] < 1 << 63, 'expanded history must fit Int64')
    check_history(readers, archive, values, reserve)
    orders = cap['command']['orders']
    needed = cap['mobile'] * per_actor
    demand(orders >= needed, f'command.orders {orders} cannot hold {needed} planned orders')
    demand(orders >= seats * cap['mobile'], 'command.orders must cover a shared mobile selection')
    demand(cap['save']['orders'] >= orders, f'save.orders must hold {orders} planned orders')
    demand(cap['wire']['orders'] >= orders + 1, f'wire.orders must hold {orders} orders and Resume')
    def contacts(channel):
        return seats * (channel['mobile'] + channel['sites'])
    # Check the ordinary Admin policy as well as the reduced fixture settings.
    config = readers['Core/RidgeConfig.cs']
    # Active trials use the standard opening. Read each host default and the
    # mandatory lead directly, before checking extra staged patrol capacity.
    parameter, expression = one(core, r'OpeningMobiles\(RidgeConfig(\w+)\)=>([^;]+);', 'OpeningMobiles')
    crew = {}
    for key in ('startingWorkers', 'startingGuards'):
        rows = re.findall(r'newRidgeSetting\("Opening","' + key + r'","[^"]+",([0-9_]+),', config)
        demand(len(rows) == 1, f'expected one standard opening {key} setting')
        crew[parameter + '.' + key[0].upper() + key[1:]] = int(rows[0])
    opening = 1 + sum(crew.values())
    quantity(expression, crew, opening, 'OpeningMobiles')
    quantity(expression, dict(zip(crew, (3, 7))), 11, 'OpeningMobiles')
    for key, bound in (('capacity', 'Mobile'), ('queueLimit', 'Queue')):
        minima = re.findall(r'newRidgeSetting\("Forces","' + key +
                            r'","[^"]+",RidgeCapacity\.InitialMobile,(\d+),RidgeCapacity\.' + bound + r',', config)
        demand(len(minima) == 1 and int(minima[0]) <= cap['initialMobile'] <= cap['mobile'],
               f'opening {key} must bind initialMobile within the admitted profile')
    demand(opening <= cap['initialMobile'], 'opening crews exceed the default mobile limit')
    site_rows = re.findall(r'newRidgeSetting\("Buildings","siteLimit","[^"]+",InitialSites,1,RidgeCapacity\.Sites,1,', config)
    # The host constructs the catalogue before applying a smaller match profile.
    # Every compiled reader must admit that initial setting.
    initial_sites = number('RidgeConfig', 'InitialSites')
    demand(len(site_rows) == 1 and 1 <= initial_sites <= cap['sites'], 'site limit must bind the site profile')
    selectable = cap['render']['mobile'] if cap.get('headlessTrial') else cap['mobile']
    demand(cap['render']['apertures'] >= seats * selectable, 'renderer cannot hold a shared selection')
    burst = max(contacts(cap), contacts(cap['wire']), cap['observerFloor'])
    limits = dict(owners=declarations(values), players=seats, participants=participants, openingMobiles=opening, initialSites=initial_sites,
                  historyEntries=number('MatchStream', 'CollectionBudget'),
                  archiveBytes=archive, contacts=contacts(cap), orders=orders, ordersPerActor=per_actor, backlog=burst,
                  apertures=cap['render']['apertures'], headless=cap.get('headlessTrial', False))
    if limits['headless']:
        # Render projections stay installed. Their compile-time #error prevents
        # turning a simulator-only experiment into a player.
        return files, limits, None
    original = load(GRAPH)
    return files, limits, trace_graph(original, burst)
