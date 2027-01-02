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
from collections import Counter
from functools import lru_cache
from math import gcd


GRAPH = 'Crossing/Assets/Resources/RidgeTrace.vfx'

# Direct cross-system reads. Group by logical quantity, leaving local names,
# helpers, iteration order and unrelated code free to change. The independent
# production-tree test discovers readers outside the sparse staging inventory.
CHANNELS = {
    'Mobile': 'ActorState RidgeConfig RidgeStanding DuelTransport DuelLink',
    'Queue': 'RidgeConfig',
    'Sites': 'RidgeConfig RidgeGrid DuelTransport',
    'InitialMobile': 'RidgeConfig ScaleOpenings',
    'Walkers': 'DuelTransport MatchStream MatchState RidgeArmyGesture RidgeFormation RidgeFlightLedger '
               'RidgeFlightState RidgeOrders DuelOrders TransitWireChecks',
    'Contacts': 'DuelTypes RidgeConfig RidgeCandidates',
    'Command.Orders': 'MatchRecording MatchPlan RidgeArmyGesture RidgeIncidentInput',
    'Save.Mobile': 'ActorState',
    'Save.Contacts': 'ActorState MatchFile',
    'Save.Queue': 'ActorState',
    'Save.Orders': 'MatchPlan',
    'Wire.Mobile': 'DuelOrders',
    'Wire.Contacts': 'DuelTypes DuelTransport DuelLink TransitWireChecks',
    'Wire.Orders': 'RidgeArmyGesture DuelTransport DuelOrders',
    'Render.Walkers': 'RidgeCompany RidgeIntent RidgeRoles RidgeWalkerCompute',
    'Render.Contacts': 'RidgeFleetView RidgeMotion',
    'Render.SiteCapacity': 'RidgeIndustry RidgeEffects RidgeShroud',
    'Render.DrawBatch': 'RidgeCompany',
    'Render.Apertures': 'ViewRig',
    'Save.SiteRows': 'MatchTerrain',
    'Save.SiteBytes': 'MatchTerrain',
    'Save.MarkRows': 'MatchFile',
    'Save.MarkBytes': 'MatchFile',
    'Wire.SiteBytes': 'DuelTransport DuelLink',
    'Map.MaxPassages': 'RidgeCapacity RidgeCrossings MatchStream RidgeStanding DuelLink DeckShelter RidgeInfrastructureCues',
    'Outer': 'RidgeConfig RidgeAdmin',
    'Layout.MaxSites': 'MatchTerrain RidgeWatch MatchDirective RidgeGrid RidgeAI RidgeStanding RidgeIndustry RidgePanel DuelLink',
    'DirectiveCodec.QueueLimit': 'Duel DuelLink DuelTransport MatchState MatchStream RidgeIntentAuthority '
                                 'RidgeIntentDesk TransitWireChecks ActiveRosterChecks',
    'MatchStream.CollectionBudget': 'MatchPlayback MatchState RidgeGrid RidgeFelling',
    'DuelTransport.MaxReport': 'DuelLink ReportChanges TransitWireChecks WorkerClearing',
}

# Include indirect readers in preflight, the digest seal and sparse KitTransfer
# projects. Exercise their runtime behavior in their owning suites. These
# groups describe who must be rechecked when a boundary changes.
GROUPS = {
    'Core': '''
        RidgeCapacity RidgeConfig RidgeDeployment RidgeParticipants RidgeHomestead RidgeDocks RidgeSites RidgeRecruitment
        RidgeScaleSnapshot RidgeSiting RidgeBoard RidgeFelling RidgeLayout RidgeFrontier RidgeCoast
        RidgeCrossings RidgeCauseways RidgeBridgeGround RidgeEngineering RidgeTidalTravel RidgeRelief RidgeShelf
        RidgeGrid RidgeAdvance RidgeAI RidgeAIPlacement RidgeStanding Duel DuelTypes
        RidgeArmyGesture RidgeFormation RidgeWatch RidgeWatchLedger RidgeWatchWorkload
        ActorState OpponentState MatchDirective MatchStream MatchInputs MatchPlayback
        MatchRecording MatchFile MatchChain MatchIssue MatchLibrary MatchPlan MatchState MatchTerrain
        Ridge RidgeActorColumns RidgeDueWork RidgeRoster RidgeTactics RidgeAuthority
        RidgeCandidates RidgeFlightLedger RidgeFlightState RidgeFlightPath RidgeFlightContacts
        RidgeCombat RidgeRules LandscapeAudience''',
    'Link': 'ReportChanges DuelTransport DuelOrders DuelLink',
    'Client': '''
        RidgeInfrastructureCues RidgePassageDesk RidgeSpanControls
        RidgeAdmin RidgeCompany RidgeMetalWalkers RidgeMetalTable RidgeOrders RidgePlans RidgeIncidentInput RidgePanel RidgeIntentDesk
        RidgeCommandBar RidgeSpecialists RidgeWalkerCompute
        RidgeFleetView RidgeSelection RidgeIndustry RidgeRoles RidgeCollectors RidgeEffects
        RidgeRemains RidgeShroud RidgeProjection RidgeMotion RidgeIntent ViewRig RidgeImpulses
        RidgeTraceBatch RidgeTraceGraph WatchDiagnostics WatchReplayDiagnostics''',
    'Valley': 'DeckShelter ValleyCollapse ValleyScene',
    'Editor': 'Package',
    'Crossing/Diagnostics': 'Probe',
    'Crossing/Tools/Atlas/inspection': 'WatchSequence',
    'Crossing/Server': 'Program HostCadence DuelHost',
    'Crossing/Tests': '''
        ScenarioFixtures TransitWireChecks WorkerClearing RecordingChecks ScenarioFiles ActiveRosterChecks
        ScenarioCommand RoleHost ScaleOpenings WatchParity ScenarioScript''',
}
CS = {name: f'{folder}/{name}.cs' for folder, names in GROUPS.items() for name in names.split()}
CS['RidgeIntentAuthority'] = 'Core/RidgeIntent.cs'
READERS = {file: {key for key, names in CHANNELS.items() if name in names.split()}
           for name, file in CS.items()}
SOURCES = tuple(sorted(
    [path if path.startswith('Crossing/') else 'Crossing/Assets/' + path for path in READERS] +
    ['Crossing/' + folder + '/' + name + suffix for folder, suffix, names in (
        ('Tools', '.py', 'watch_stops watch positions watch_experiment'),
        ('Diagnostics', '.py', 'compare verify discovery pairs'),
        ('Assets/Valley/Resources/Valley', '.shader', 'ValleyRiver'),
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
                   'symbol': name if name.startswith(('DirectiveCodec.', 'MatchStream.', 'DuelTransport.')) else
                   'Ridge' + name if name.startswith(('Layout.', 'Map.')) else 'RidgeCapacity.' + name,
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
DIRECTIVE_BYTES = struct.calcsize('<B6iB')
OWNER_QUEUE_COUNT, READ_OWNER_QUEUE_COUNT = 'ushort', 'ReadUInt16'
UINT16_MAX = (1 << (8 * SIZE['ushort'])) - 1
INT32_MAX = (1 << (8 * SIZE['int'] - 1)) - 1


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
                     r'Mobile|Walkers|Sites|Queue|Contacts|InitialMobile|Outer)\b')


@lru_cache(maxsize=192)
def source_code(raw):
    return re.sub(r'\s*\.\s*', '.', OMIT.sub(' ', raw))


def uses(raw):
    source = source_code(raw)
    return (set(CHANNEL.findall(source)) |
            set(re.findall(r'\bRidge(Layout\.MaxSites|Map\.MaxPassages)\b', source)) |
            set(re.findall(r'\b(?:DirectiveCodec\.QueueLimit|MatchStream\.CollectionBudget|DuelTransport\.MaxReport)\b', source)))


def validate_readers(readers):
    for name, methods in WATCH.items():
        source = f'Crossing/{name}.py'
        missing = set(methods.split()) - watch_calls(readers[source], source)
        demand(not missing, f'{name} missing participant readers {sorted(missing)}')
    for key, expected in READERS.items():
        actual = uses(readers[key])
        if key == CS['RidgeCapacity']:
            # Internal aliases share their owner. External map bounds still
            # have to come from the actual survey definition.
            actual = {k for k in actual if k.startswith(('Map.', 'Layout.'))}
        demand(actual == expected, f'{key} unregistered or missing capacity reads {sorted(actual ^ expected)}')


def check_admission(core, values):
    """Solve a small set of real per-seat bounds with one constrained channel at a time."""
    key = 'RidgeCapacity.MobilePerSeat'
    seats, profile, allowance = one(core, r'intMobilePerSeat\(int(\w+),RidgeCapacityProfile(\w+),int(\w+)\)', key)
    body = block(core, r'intMobilePerSeat\([^{}]*\)', key)
    combined = block(core, r'intCombinedPerSeat\([^{}]*\)', key)
    joint_n, joint_p = one(core, r'intCombinedPerSeat\(int(\w+),RidgeCapacityProfile(\w+)\)', key)
    joint_vars = re.findall(r'(?:int|var)(\w+)=([^;]+);', combined)
    joint_result = one(combined, r'return([^;]+);', key)
    body = body.replace(f'CombinedPerSeat({seats},{profile})', 'joint')
    locals_ = re.findall(r'(?:int|var)(\w+)=([^;]+);', body)
    result = one(body, r'return([^;]+);', key)
    guards = one(core, r'boolAdmits\(int(\w+),RidgeConfig(\w+),RidgeCapacityProfile(\w+)\)=>([^;]+);', 'Admits')
    n, config, basis, guard = guards
    # Evaluate admission independently of the local names or operand order.
    guard = guard.replace(f'MobilePerSeat({n},{basis},{config}.SiteLimit)', 'MobilePerSeat')
    guard = guard.replace(f'OpeningMobiles({config})', 'OpeningMobiles')
    total = ('Contacts', 'Save.Contacts', 'Wire.Contacts', profile + '.Contacts')
    mobiles = ('Walkers', profile + '.Walkers')
    for count in range(values['PairedSeats'], values['Participants'] + 1):
        sites = values['Sites']
        base = {**values, seats: count, profile + '.Sites': sites, profile + '.Contacts': values['Contacts'],
                profile + '.Walkers': values['Walkers']}
        # A smaller presentation channel must not shrink a legal simulation.
        for shorter in (None, *total, *mobiles, 'Render.Contacts', 'Render.Walkers'):
            env = dict(base)
            if shorter:
                env[shorter] = count * (7 + (sites if shorter in total else 0)) - 1
            joint = min(env[v] // count for v in total)
            both = {**env, joint_n: count, joint_p + '.Contacts': env[profile + '.Contacts']}
            for name, expression in joint_vars:
                both[name] = integer(expression, both, key)
            quantity(joint_result, both, joint, key)
            for reserved in (0, 1, sites // 2, sites):
                args = {**env, 'joint': joint, allowance: reserved}
                for name, expression in locals_:
                    args[name] = integer(expression, args, key)
                quantity(result, args, min(*(env[v] // count for v in mobiles), joint-reserved), key)
        # Admission is independent of the policy's chosen maximum.
        for delta in (0, 1):
            env = {**values, n: count, 'OpeningMobiles': 4, 'MobilePerSeat': 17, basis + '.Sites': sites,
                   config + '.Capacity': 17 + delta, config + '.SiteLimit': sites}
            demand(all(integer(expr, env, 'Admits') for expr in guard.split('&&')) == (delta == 0),
                   'RidgeCapacity rejects the last seat or admits excess')
        env[config + '.Capacity'] = 17
        env['Render.SiteCapacity'] = count * sites - 1
        demand(all(integer(expr, env, 'Admits') for expr in guard.split('&&')),
               'Presentation storage changes simulation admission')
        env['Render.SiteCapacity'] = values['Render.SiteCapacity']
        for dimension in ('Save.Sites', 'Wire.Sites'):
            env[dimension] = sites - 1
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


def order_admission(order_queue, path, values):
    """Check the queue guards and prove their arithmetic fits signed C# widths."""
    where = path + ' outgoing Fits'
    count, fits = one(order_queue, r'\bbool\s+Fits\(\s*int\s+(\w+)\s*\)\s*=>\s*([^;]+);', where)
    int_min, int_max = -(1 << 31), (1 << 31) - 1
    long_max = (1 << 63) - 1
    orders = values['Wire.Orders']
    fixed = {'RidgeCapacity.Wire.Orders': orders, 'RidgeCapacity.Wire.Mobile': values['Wire.Mobile']}
    fields = constants(order_queue)
    for name in ('Window', 'DecisionLimit', 'TransitionReserve', 'OutcomeLimit'):
        demand(name in fields, f'{where} missing queue limit {name}')
        fixed[name] = integer(fields[name], fixed, where)
        demand(0 < fixed[name] <= int_max, f'{where} invalid queue limit {name}')
    fixed['long.MaxValue'] = long_max
    window = fixed['Window']
    dynamic = {'Count': orders, 'unreadDecisions': fixed['DecisionLimit'], 'receipts.Count': fixed['OutcomeLimit']}
    wide = {'Submitted', 'received', 'long.MaxValue'}
    symbols = fixed.keys() | dynamic.keys() | wide
    demand(count not in symbols, f'{where} request parameter shadows a queue operand')
    symbols.add(count)

    def verify_width(terms, bits, requests):
        bias = terms[''] + sum(terms[name] * value for name, value in fixed.items())
        # received = Submitted - outstanding, with 0 <= outstanding <= Window
        # and outstanding <= Submitted. The four corners bound every affine value.
        submitted = terms['Submitted'] + terms['received']
        outstanding = -terms['received']
        ends = (0, window * (submitted + outstanding), long_max * submitted,
                long_max * submitted + window * outstanding)
        ranges = [(terms[name] * size, 0) for name, size in dynamic.items()]
        ranges.append(tuple(terms[count] * request for request in requests))
        width = 1 << (bits - 1)
        demand(-width <= bias + min(ends) + sum(map(min, ranges)) and
               bias + max(ends) + sum(map(max, ranges)) < width,
               f'{where} arithmetic can overflow signed Int{bits}')

    def coefficients(node, arithmetic):
        if isinstance(node, ast.Constant) and type(node.value) is int:
            demand(0 <= node.value <= int_max, f'{where} unsupported integer literal')
            return Counter({'': node.value}), 32
        if isinstance(node, (ast.Name, ast.Attribute)):
            name = ast.unparse(node)
            demand(name in symbols, f'{where} unknown operand {name}')
            return Counter({name: 1}), 64 if name in wide else 32
        if isinstance(node, ast.BinOp):
            left, left_bits = coefficients(node.left, arithmetic)
            right, right_bits = coefficients(node.right, arithmetic)
            bits = max(left_bits, right_bits)
            terms = left.copy()
            if isinstance(node.op, (ast.Add, ast.Sub)):
                sign = 1 if isinstance(node.op, ast.Add) else -1
                terms.update({name: sign * value for name, value in right.items()})
            elif isinstance(node.op, ast.Mult):
                if right.keys() <= {''}:
                    left, right = right, left
                demand(left.keys() <= {''}, f'{where} expected a linear integer bound')
                terms = Counter({name: left[''] * value for name, value in right.items()})
            else:
                raise ValueError(f'Capacity contract: {where} expected a linear integer bound')
            arithmetic.append((terms, bits))
            return terms, bits
        raise ValueError(f'Capacity contract: {where} expected a linear integer bound')

    def bound(left, right, strict=False, arithmetic=None):
        if arithmetic is None:
            arithmetic = []
        left_terms, _ = coefficients(left, arithmetic)
        right_terms, _ = coefficients(right, arithmetic)
        terms = left_terms.copy()
        terms.update({name: -value for name, value in right_terms.items()})
        # Normalize integer comparisons to sum(terms) <= 0. Divide out a
        # common positive factor and round the constant toward rejection.
        factor = gcd(*(value for name, value in terms.items() if name)) or 1
        normalized = {name: value // factor for name, value in terms.items() if name}
        normalized[''] = -(-(terms[''] + strict) // factor)
        return frozenset((name, value) for name, value in normalized.items() if value)

    def guards(node):
        if isinstance(node, ast.BoolOp) and isinstance(node.op, ast.And):
            for part in node.values:
                yield from guards(part)
            return
        demand(isinstance(node, ast.Compare) and len(node.ops) == 1 and
               isinstance(node.ops[0], (ast.Lt, ast.LtE, ast.Gt, ast.GtE)),
               f'{where} expected a conjunction of capacity comparisons')
        op, left, right = node.ops[0], node.left, node.comparators[0]
        if isinstance(op, (ast.Gt, ast.GtE)):
            left, right = right, left
        arithmetic = []
        condition = bound(left, right, isinstance(op, (ast.Lt, ast.Gt)), arithmetic)
        # The sign test must work for any Int32. Real callers request either
        # a single order, a pair, or a plan with its resume slot. Also cover
        # one past the wire limit, which the owner must refuse.
        requests = (int_min, int_max) if condition == positive else (1, orders + 1)
        for terms, bits in arithmetic:
            verify_width(terms, bits, requests)
        yield condition

    # Count additions against each independently limited resource. In
    # particular, a correct outgoing bound cannot hide an extra admission cap.
    positive = bound(parse('1'), parse(count))
    expected = {bound(parse(used), parse(limit)) for used, limit in (
        (f'{count} + Count', 'RidgeCapacity.Wire.Orders'),
        (f'{count} + Submitted - received', 'Window'),
        (f'{count} + Submitted', 'long.MaxValue'),
        (f'{count} + Submitted - received + unreadDecisions', 'DecisionLimit'),
        (f'2 * ({count} + Submitted - received) + receipts.Count', 'OutcomeLimit - TransitionReserve'),
    )}
    try:
        # Unlike the shared expression parser, this must not erase C# type
        # suffixes. Unsupported syntax cannot certify arithmetic width.
        predicate = ast.parse('(' + fits.replace('&&', ' and ') + ')', mode='eval').body
        actual = set(guards(predicate))
    except SyntaxError as exc:
        raise ValueError(f'Capacity contract: {where} unsupported predicate') from exc
    demand(actual == (expected | {positive}), f'{where} changes an admission bound')


def deposit_readers(readers, values):
    """A deposit row is a survey ID, not a remembered building or a live contact."""
    def code(name):
        return ''.join(source_code(readers[CS[name]]).split())

    def fields(name, owner):
        return constants(block(source_code(readers[CS[name]]), r'\bclass\s+' + owner + r'\b', name))

    # Derive the physical envelope independently from the unclipped inland,
    # shore and shoal allotments. Check the actual maximum against the public
    # mask. A paired survey may occupy just the first word of that mask.
    layout = fields('RidgeLayout', 'RidgeLayout')
    frontier = fields('RidgeFrontier', 'RidgeMap')
    env = {'RidgeCapacity.Participants': values['Participants']}
    for name, owner, names in (('RidgeBoard', 'RidgeMap', ('MaxHomelands',)),
                               ('RidgeCoast', 'RidgeCoast', ('SeamCount', 'ShoalCount')),
                               ('RidgeLayout', 'RidgeMap', ('CatchmentBelts',))):
        source = fields(name, owner)
        for key in names:
            env[owner + '.' + key] = integer(source[key], env, name)
    env['CatchmentBelts'] = env['RidgeMap.CatchmentBelts']
    for key in ('MaxShoreSeams', 'MaxWaterShoals'):
        env['RidgeMap.' + key] = integer(frontier[key], env, 'RidgeFrontier')
    env['MaxInlandSites'] = integer(layout['MaxInlandSites'], env, 'RidgeLayout')
    demand(env['MaxInlandSites'] >= 16 + env['RidgeMap.MaxHomelands'], 'Short homeland site inventory')
    quantity(layout['PadCount'], env, 8 + 2*env['RidgeMap.MaxHomelands'], 'RidgeLayout.PadCount')
    maximum = env['MaxInlandSites'] + env['RidgeMap.MaxShoreSeams'] + env['RidgeMap.MaxWaterShoals']
    quantity(layout['MaxSites'], env, maximum, 'RidgeLayout.MaxSites')
    demand(0 < maximum <= struct.calcsize('<QQ') * 8, 'RidgeLayout exceeds the observation mask')
    values['Layout.MaxSites'] = maximum

    # A Watch comparison reads the same serialized origin before any controllers
    # run. A survey header, stamp, version and count precede four Int32s per site.
    reader = CS['RidgeWatch']
    origin = block(code('RidgeWatch'), r'RidgeMapReadOpening\([^;{}]*\)', reader)
    bound = one(origin, r'constint(\w+)=([^;]+);', reader)
    for fields in (1, maximum):
        capacity = SIZE['int'] * (fields + 2) + SIZE['ulong'] + maximum * struct.calcsize('<4i')
        quantity(bound[1], {'RidgeMap.Fields': fields, 'RidgeLayout.MaxSites': maximum}, capacity, reader)
        endpoints(origin, bound[0], capacity, reader)

    # Recovery reads the complete private table. Its fourth Int32 is the yield
    # code. A seat instead receives only observed (id, x, y) rows and no yield.
    terrain = code('MatchTerrain')
    owner = CS['MatchTerrain']
    scope = block(terrain, r'intDepositCount\([^;{}]*\)', owner)
    parameter = one(terrain, r'intDepositCount\(MatchStream\w+,int(\w+)=0\)', owner)
    n, source, limit, stride = one(scope, r'(?:var|int)(\w+)=\w+\.FixedRows\(([^,]+),([^,]+),([^;]+)\);', owner)
    quantity(limit, {'RidgeLayout.MaxSites': maximum}, maximum, owner)
    quantity(stride, {}, struct.calcsize('<4i'), owner)
    result = one(scope, r'return([^;]+);', owner)
    for size in (1, maximum, maximum + 1):
        quantity(source, {parameter: size}, size, owner)
        quantity(result, {n: size}, size, owner)
    demand(re.search(r'MatchStream.Check\(' + n + r'>0,', scope), owner + ' accepts empty deposits')
    host = block(terrain, r'Origin\(MatchStream[^;{}]*\)', owner)
    reader = one(host, r'(?:int|var)(\w+)=DepositCount\(\w+\);', owner)
    targets = re.findall(r'new(?:\(int,int,int\)|ushort)\[([^]]+)\]', host)
    demand(len(targets) == 2, owner + ' requires private locations and yields')
    for target in targets:
        quantity(target, {reader: maximum}, maximum, owner)

    # Check each actual table and loop independently. The public subset may
    # be smaller, but the final ID must remain addressable once discovered.
    for name, method, columns in (('RidgeFrontier', 'WithPrivateDeposits', 2),
                                   ('RidgeLayout', 'WithDisclosedDeposits', 1),
                                   ('DuelLink', 'ReadDeposits', 1), ('DuelLink', 'WriteDeposits', 0)):
        label = CS[name] + ' ' + method
        body = block(code(name), r'(?:RidgeMap|void)' + method + r'\([^;{}]*\)', label)
        bounds = re.findall(r'new(?:\(int\w*,int\w*,int\w*\)|ushort)\[([^]]+)\]', body)
        leased = re.findall(r'usingvar(\w+)=newRidgeCapacity\.Scratch<\(int\w*,int\w*,int\w*\)>\(([^;]+)\);'
                            r'var\w+=\1\.Items;', body)
        bounds.extend(size for _, size in leased)
        demand(len(bounds) == columns, label + ' missing deposit storage')
        inputs = {'SiteTotal': maximum}
        if method == 'ReadDeposits':
            count, survey, count_expr = one(body, r'(?:int|var)(\w+)=((?:\w+\.)+SiteTotal)([^;]*);', label)
            inputs[count] = integer(survey + count_expr, {survey: maximum}, label)
            quantity(one(body, r'ReadSeams\([^,]+,([^)]+)\)', label), inputs, maximum, label)
        if method == 'WriteDeposits':
            symbol = one(body, r'WriteSeams\([^,]+,[^,]+,(\w+\.SiteTotal)\);', label)
            inputs[symbol] = maximum
        for expression in bounds:
            quantity(expression, inputs, maximum, label)
        # Ignore inner search loops over placement attempts.
        limit = count if method == 'ReadDeposits' else 'SiteTotal'
        index, test = one(body, r'for\(int(\w+)=0;([^;]*\b' + re.escape(limit) +
                          r'\b[^;]*);(?:\1\+\+|\+\+\1)\)', label)
        for slot in (maximum - 1, maximum):
            quantity(test, {**inputs, index: slot}, slot < maximum, label)
    restore = block(code('RidgeLayout'), r'RidgeMapWithDeposits\([^;{}]*\)', 'RidgeLayout')
    endpoints(one(restore, r'\.Length([<>]=?SiteTotal(?:[-+]\d+)?)', 'RidgeLayout'),
              'SiteTotal', maximum, CS['RidgeLayout'])
    reject = one(restore, r'\.Id([<>]=?SiteTotal(?:[-+]\d+)?)', 'RidgeLayout')
    for slot in (maximum - 1, maximum):
        quantity(str(slot) + reject, {'SiteTotal': maximum}, slot == maximum, CS['RidgeLayout'])
    demand(len(re.findall(r'\.Length!=SiteTotal\b', restore)) == 2, 'RidgeLayout incomplete host deposit rows')


def live_readers(readers, values):
    """Inspect the receiving allocation, slice or admission. Ignore incidental old text."""
    def code(name):
        return ''.join(source_code(readers[CS[name]]).split())

    walkers = values['Walkers']
    for name, count in (('RidgeOrders', 1), ('RidgeFormation', 3), ('DuelOrders', 1)):
        endpoints(code(name), 'RidgeCapacity.Walkers', walkers, CS[name], count=count)
    # The real queue admission is independent of the shared formation bound.
    # Other references to Wire.Orders cannot prove that Fits can enqueue it.
    path = CS['DuelOrders']
    order_queue = block(source_code(readers[path]), r'\bclass\s+DuelOrders\b', path)
    order_admission(order_queue, path, values)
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
    budget = values['DuelTransport.MaxReport']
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

    lanes = code('RidgeFelling')
    endpoints(lanes, 'MaximumFrameWidth', 1 << 20, 'RidgeFelling wire mm', refuse=False)
    endpoints(lanes, 'scale.MaximumLaneWidth', 54001, 'RidgeFelling directive mm', refuse=False)
    endpoints(lanes, 'map.Scale.MaximumLaneWidth', 54001, 'RidgeFelling cut mm', refuse=False)
    lane_owner = code('RidgeScaleSnapshot')
    demand(re.search(r'Math\.Max\(\w+,RidgeFelling\.GroupWidth\(this,\w+\)\)', lane_owner)
           and re.search(r'\w+<=RidgeDesigns\.Last;', lane_owner), 'RidgeScaleSnapshot excludes a hull')
    demand(re.search(r'\.FixedRows\([^;]+,MatchStream\.CollectionBudget,CutRowBytes\(pending,includeFace\)\)', lanes),
           'RidgeFelling saved cut collection and byte budgets')
    row = one(lanes, r'intCutRowBytes\(boolpending,boolincludeFace=false\)=>([^;]+);', 'RidgeFelling')
    for pending, face in ((False, False), (True, False), (True, True)):
        concrete = row.replace('(pending?1:0)', str(int(pending))).replace('(includeFace?2:0)', str(2*int(face)))
        quantity(concrete, {}, (3+int(pending)+2*int(face))*SIZE['int'], 'RidgeFelling cut row')
    wire = code('DuelLink')
    payload = block(wire, r'longCutPayload\([^;{}]*\)', 'DuelLink')
    headroom = one(payload, r'bytes>(DuelTransport\.MaxReport[-\w.*()]+)\)throw', 'DuelLink cut payload')
    for used in (0, 65536*3*SIZE['int'], budget-2*SIZE['int']):
        quantity(headroom, {'DuelTransport.MaxReport': budget, 'usedBytes': used},
                 budget-2*SIZE['int']-used, 'DuelLink cut payload')
    writer = block(wire, r'voidWriteCutRows\([^;{}]*\)', 'DuelLink')
    reader = block(wire, r'Cut\[\]ReadCutRows\([^;{}]*\)', 'DuelLink')
    demand('CutPayload(records.Length,pending,usedBytes);' in writer and
           'CutPayload(count,pending,usedBytes);' in reader and 'input.Length-input.Position<bytes' in reader,
           'DuelLink missing cut byte guard')
    for call in ('WriteCutRows', 'ReadCutRows'):
        demand(re.search(call + r'\([^;]*,true,\(long\)\w+\.Length\*RidgeMap\.CutRowBytes\(false\)\)', wire),
               'Pending cuts not charged against completed payload')
    cut_bytes = one(code('TransitWireChecks'), r'longwoodland=\(ushort\.MaxValue\+1L\)\*(\d+)\*sizeof\(int\)',
                    'TransitWireChecks')
    demand(int(cut_bytes) * SIZE['int'] == struct.calcsize('<4i'), 'TransitWireChecks pending cut reserve')
    pressure = one(code('TransitWireChecks'), r'longreserved=([^;]+);', 'TransitWireChecks report stress')
    for walkers, contacts in ((values['Walkers'], values['Wire.Contacts']), (7, 11)):
        # Inventory marks include sites. Only a mobile can carry appended orders.
        sizes = {'woodland': 13, 'RidgeCapacity.Walkers': walkers, 'RidgeCapacity.Wire.Contacts': contacts,
                 'DirectiveCodec.QueueLimit': 5, 'DirectiveCodec.Size': DIRECTIVE_BYTES,
                 'mark': 20, 'DuelOrders.OutcomeLimit': 9, 'receipt': 38}
        quantity(pressure.replace('(long)', ''), sizes, 13 + walkers * 5 * DIRECTIVE_BYTES + contacts * 20 + 9 * 38,
                 'TransitWireChecks contact and order reserve')

    # Compare upload shapes at a partial and a full draw. The GPU fixture
    # checks the actual upload, fallback and last visible row independently.
    trays = code('RidgeCollectors')
    stage = one(code('RidgeCompany'), r'newRidgeRoles\.TrayJobs\([^,]+,([^,]+),', 'RidgeCompany')
    demand(re.fullmatch(r'\w+\.Length', stage), 'RidgeCompany short tray roster')
    arg = one(trays, r'TrayJobs\(RidgeCompany\w+,int(\w+),bool\w+\)', 'RidgeCollectors')
    field, assign = one(trays, r'this\.(\w+)=(' + arg + r'[^;]*);', 'RidgeCollectors')
    work = one(trays, r'newNativeArray<Work>\(([^,]+),', 'RidgeCollectors')
    extent = values['Render.Walkers']
    # A retained buffer can be longer than the admitted population. A
    # larger backing allocation cannot authorize an additional visible row.
    walker = code('RidgeWalkerCompute')
    owner = CS['RidgeWalkerCompute']
    n = one(walker, r'voidValidate\(int(\w+),int\w+,int\w+,int\w+,int\w+,int\w+\)', owner)
    guard = one(walker, n + r'([<>]=?RidgeCapacity\.Render\.Walkers(?:[-+]\d+)?)', owner)
    for count in (extent,extent+1):
        quantity(str(count)+guard, {'RidgeCapacity.Render.Walkers': extent}, count>extent, owner)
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


def passage_limit(sources, readers):
    """Bound the survey's lattice and landings from the actual physical inputs."""
    def members(file, name='RidgeMap'):
        source = source_code(sources[CS[file]])
        demand(re.findall(r'\bnamespace\s+([\w.]+)', source) == ['Crossing'], file + ' namespace')
        return constants(block(source, r'\bclass\s+' + name + r'\b', name))

    layout = members('RidgeLayout')
    world = members('RidgeLayout', 'RidgeLayout')
    frontier = members('RidgeFrontier')
    coast = members('RidgeCoast', 'RidgeCoast')
    crossings = members('RidgeCrossings')
    env = {}
    for table, name in (
            (world, 'HomeDepth'), (world, 'FieldHalfWidth'), (world, 'SouthY'), (world, 'MaxY'),
            (layout, 'StationStep'), (layout, 'CompactInset'), (layout, 'CatchmentBelts'),
            (layout, 'OceanSlope'), (layout, 'Divide'),
            (coast, 'FlankReach'), (layout, 'WidestLand'), (members('RidgeRelief'), 'ReliefPitch'),
            (frontier, 'BasinDepth'), (frontier, 'BasinEnd'), (crossings, 'CrossingHeadings'),
            (members('RidgeBridgeGround'), 'BridgeHalfWidth')):
        env[name] = integer(table.get(name, ''), env, name)
        if name == 'FlankReach':
            env['RidgeCoast.FlankReach'] = env[name]

    pitch, headings = env['ReliefPitch'], env['CrossingHeadings']
    owner = 'RidgeMap.MaxPassages'
    demand(pitch > 0 and headings == 3, owner + ' needs the three supported headings and a positive pitch')
    width, depth = 2 * env['WidestLand'], env['BasinDepth']
    expected = headings * (width // pitch + 1) * (depth // pitch + 1)
    quantity(crossings.get('MaxPassages', ''), env, expected, owner)
    demand(UINT16_MAX < expected and 2 * expected <= INT32_MAX, owner + ' landing storage must fit Int32')
    layout_source = readers[CS['RidgeLayout']]
    span, margin = one(layout_source, r'intLandMarginFor\(int(\w+)\)=>([^;]+);', owner)
    live_margin = one(layout_source, r'intLandMargin=>([^;]+);', owner)
    demand(live_margin == 'LandMarginFor(Span)', owner + ' must cover the live land margin')
    for extent in (0, 1, env['CompactInset']):
        quantity(margin, env | {span: extent}, env['WidestLand'] - extent * env['CatchmentBelts'],
                 owner + ' land margin')

    near = one(readers[CS['RidgeFrontier']], r'intNorthEnd=>([^;]+);', owner)
    env['NorthEnd'] = integer(near, env, owner)
    shelf = readers[CS['RidgeShelf']]
    top = integer(one(shelf, r'intShelfTop=>([^;]+);', owner), env, owner)
    bottom = integer(one(shelf, r'intBottom=>([^;]+);', owner), env, owner)
    demand(bottom - top == depth, owner + ' does not cover the shelf')
    landing = one(readers[CS['RidgeCrossings']], r'intDeckSiteCount=>([^;]+);', owner)
    quantity(landing, {'SpanCount': expected}, 2 * expected, owner)
    check_crossing_sampler(readers[CS['RidgeTidalTravel']], pitch, headings, env['BridgeHalfWidth'])
    return expected


def check_crossing_sampler(source, pitch, headings, bridge_half_width):
    where = 'Crossing survey sampler'
    body = block(source, r'List<CrossingSite>SurveyNarrows\(\)', where)
    declarations = one(body, r'constint([^;]+);', where)
    locals_ = dict(field.split('=', 1) for field in declarations.split(','))
    step, stride = declarations.split(',', 1)[0].split('=', 1)
    quantity(stride, {'ReliefPitch': pitch}, pitch, where)
    grid = one(body, r'var(\w+)=ReliefSurface;', where)
    loops = re.findall(r'for\(int(\w+)=([^;]+);([^;]+);(?:\1\+\+|\+\+\1)\)', body)
    coordinates, axes = {}, {}
    for axis in ('Left', 'Top'):
        reference = f'{grid}.{axis}'
        matches = [(index, first, condition) for index, first, condition in loops if reference in condition]
        demand(len(matches) == 1, where + ' must enumerate each lattice axis once')
        index, first, condition = matches[0]
        axes[axis] = index, condition
        quantity(first, {}, 1, where + ' lattice start')
        declaration = 'int' if axis == 'Left' else '(?:,|;int)'
        coordinates[axis] = one(body, declaration + r'(\w+)=' + re.escape(reference) + r'\+' + index +
                                r'\*' + step + r'(?=[,;])', where)
    x, y, inside = one(body, r'boolInside\(int(\w+),int(\w+)\)=>([^;]+);', where)
    apron_names = locals_.keys() & set(re.findall(r'\b\w+\b', inside))
    demand(len(apron_names) == 1 and bridge_half_width > 0, where + ' needs a physical crossing apron')
    apron_name, = apron_names
    for half_width, spacing in ((bridge_half_width, pitch), (bridge_half_width + 13, pitch + 7)):
        apron_inputs = {step: spacing, 'ReliefPitch': spacing,
                        'BridgeHalfWidth': half_width, 'RidgeMap.BridgeHalfWidth': half_width}
        quantity(locals_[apron_name], apron_inputs, half_width + 2 * spacing, where + ' crossing apron')
    # Use the verified apron on nonempty rectangles, including off-grid edges.
    apron = bridge_half_width + 2 * pitch
    env = dict(OriginX=3100, LandMargin=apron + 9500, ShelfTop=-41000, Bottom=29000 + 2 * apron)
    env[apron_name] = apron
    low_x, high_x = env['OriginX'] - env['LandMargin'] + apron, env['OriginX'] + env['LandMargin'] - apron
    low_y, high_y = env['ShelfTop'] + apron, env['Bottom'] - apron
    tests = inside.split('&&')
    for xx in (-1, 0, 1):
        for yy in (-1, 0, 1):
            for east in (low_x + xx, high_x + xx):
                for north in (low_y + yy, high_y + yy):
                    sample = env | {x: east, y: north}
                    allowed = all(integer(test, sample, where) for test in tests)
                    demand(allowed == (low_x <= east <= high_x and low_y <= north <= high_y),
                           where + ' physical envelope')
    # Verify the last lattice index and the following one at each boundary,
    # including when neither lies exactly on the physical edge.
    for axis, start_edge, end_edge in (('Left', low_x, high_x), ('Top', low_y, high_y)):
        index, condition = axes[axis]
        for offset in (0, 1, pitch - 1):
            origin = start_edge - pitch + offset
            last = (end_edge - origin) // pitch
            for sample in (1, last - 1, last, last + 1):
                arguments = env | {f'{grid}.{axis}': origin, index: sample, step: pitch}
                quantity(condition, arguments, sample <= last, where + ' ' + axis + ' lattice end')
    # Out-of-envelope points must be skipped before any heading is sampled.
    gate = r'if\(!Inside\(' + coordinates['Left'] + ',' + coordinates['Top'] + r'\)\|\|[^;]+\)continue;'
    heading, start, test, lean = one(body, gate +
        r'for\(int(\w+)=([^;]+);([^;]+);(?:\1\+\+|\+\+\1)\)Reach\(' +
        coordinates['Left'] + ',' + coordinates['Top'] + r',([^;]+)\);', where)
    env = {'CrossingHeadings': headings}
    quantity(start, env, 0, where)
    for i in range(headings + 1):
        quantity(test, env | {heading: i}, i < headings, where)
        if i < headings:
            quantity(lean, env | {heading: i}, i - headings // 2, where)
    reach = block(body, r'voidReach\(int\w+,int\w+,int\w+\)', where)
    collection = one(body, r'var(\w+)=newSystem\.Collections\.Generic\.List<CrossingSite>\(\);', where)
    name = re.escape(collection)
    append = r'\bif\((\w+)\.HasValue\)' + name + r'\.Add\(\1\.Value\);'
    demand(len(re.findall(r'Reach\(', body)) == 2 and
           len(re.findall(append, reach)) == 1,
           where + ' must contribute at most one reach per sample')
    # The sampler owns this collection. A nested cutoff or alias can prune
    # legitimate approaches even when seating itself never reads the count.
    remaining = re.sub(r'var' + name + r'=newSystem\.Collections\.Generic\.List<CrossingSite>\(\);|' +
                       r'return' + name + r';|' + append, '', body)
    demand(not re.search(r'\b' + name + r'\b', remaining),
           where + ' may only add surveyed reaches or return them')


def passage_readers(sources, readers, values):
    """Verify storage for every possible surveyed count, independent of balance."""
    limit = passage_limit(sources, readers)
    values['Map.MaxPassages'] = values['Outer'] = limit
    env = {'RidgeMap.MaxPassages': limit, 'MaxPassages': limit}
    permit = one(readers[CS['RidgeCapacity']], r'constintOuter=([^;]+);', 'Field permit maximum')
    quantity(permit, env, limit, 'RidgeCapacity.Outer')
    survey = readers[CS['RidgeCauseways']]
    endpoints(block(survey, r'voidInitializeSpans\(\)', 'Crossing survey'),
              'MaxPassages', limit, 'Crossing survey')
    seating = block(survey, r'boolSeatCrossings\([^{}]+\)', 'Crossing survey seating')
    stops = re.findall(r'if\(([^;{}]*?)\)\{?(?:return|break;|continue;)', seating)
    demand(not re.search(r'\b(?:MaxPassages|SpreadSites|Take|GetRange|RemoveRange)\b', seating)
           and not any(re.search(r'\b(?:publicCount|\w+\.(?:Count|Length))\b', guard) for guard in stops),
           'Crossing survey seating prunes opportunities by count')
    # One saved word for each nonempty group of 64 IDs, including the
    # partially filled final word. Recheck all boundaries without a map run.
    source = readers[CS['RidgeCrossings']]
    slots = one(source, r'intWordCount\(int(\w+)\)', 'PassageSet')
    words = block(source, r'intWordCount\(int\w+\)', 'PassageSet')
    endpoints(words, 'RidgeMap.MaxPassages', limit, 'PassageSet')
    width = one(words, r'return([^;]+);', 'PassageSet')
    field = one(source, r'constintMaxWords=([^;]+);', 'PassageSet')
    quantity(field, env, (limit + 63) // 64, 'PassageSet.MaxWords')
    groups = (1, 2, 3, 4, 5, 8, (limit - 1) // 128, (limit - 1) // 64)
    for n in {0, limit - 1, limit} | {64 * group + offset for group in groups for offset in (-1, 0, 1)}:
        quantity(width, {slots: n}, (n + 63) // 64, 'PassageSet.WordCount')
    # The transmitted slot and the actual survey length are different
    # domains. A shorter map also has a smaller last legal ID.
    wire = readers[CS['DuelLink']]
    count, index = one(wire, r'intCheckSpanId\(int(\w+),int(\w+)\)', 'DuelLink')
    guard = block(wire, r'intCheckSpanId\(int\w+,int\w+\)', 'DuelLink')
    demand(re.search(r'voidWriteSpanId\([^;]*?\)=>\w+\.Write\(CheckSpanId\(\w+,\w+\)\);', wire)
           and re.search(r'intReadSpanId\([^;]*?\)=>CheckSpanId\(\w+,\w+\.ReadInt32\(\)\);', wire),
           'DuelLink signed crossing slot width')
    endpoints(guard, 'RidgeMap.MaxPassages', limit, 'DuelLink')
    test = one(guard, index + r'([<>]=?' + count + r'(?:[-+]\d+)?)', 'DuelLink crossing ID')
    for n in (0, 1, 32, 64, 255, 256, 257, limit):
        for i in (n - 1, n):
            quantity(index + test, {index: i, count: n}, i >= n, 'DuelLink crossing ID')
    check_deck_uploads(sources, readers, limit)


def check_deck_uploads(sources, readers, limit):
    # Two ordered wakes per collapse and one roof per independently
    # posed panel. Zero active rows must never require a shader read.
    parts = constants(block(source_code(sources[CS['ValleyCollapse']]),
                            r'\bclass\s+ValleyCollapse\b', 'ValleyCollapse'))
    sections = integer(parts['Sections'], {}, 'ValleyCollapse')
    crests = integer(parts['CrestsPerSpan'], {}, 'ValleyCollapse')
    demand(sections > 0 and crests == 2, 'ValleyCollapse section or crest capacity')
    deck = readers[CS['DeckShelter']]
    shell = block(readers[CS['RidgeInfrastructureCues']], r'classCrestSheet:[^{]+', 'CrestSheet')
    # A geometry count limits the producer. The actual device may refuse
    # visible rows earlier. Prove both limits and the growth arithmetic.
    where = 'PassageTextureRows'
    rows = block(deck, r'classPassageTextureRows:[^{]+', where)
    reserve = block(rows, r'boolTryReserve\(int\w+\)', where)
    upload = block(rows, r'Texture2DUpload\(\)', where)
    demand('deviceRows=SystemInfo.maxTextureSize;' in rows, where + ' missing device bound')
    ceiling = one(reserve, r'intceiling=([^;]+);', where)
    height_check, width_check = one(reserve.replace('(uint)', ''),
                                    r'if\(([^|]+)\|\|([^;]+?)\)returnfalse;', where)
    growth = one(reserve, r'inttarget=([^;]+);', where)
    storage = one(reserve, r'Array.Resize\(ref\w+,checked\(([^;]+)\)\);', where)
    height = one(upload, r'intheight=([^;]+);', where)
    actual_width, actual_height = one(upload, r'newTexture2D\(([^,]+),([^,]+),TextureFormat\.RGBAFloat,', where)
    demand('Data=data;' in reserve and 'SetPixelData(Data,0);' in upload, where + ' backing storage')
    for maximum, device in ((257, 4096), (limit*sections, 1024)):
        last = min(maximum, device)
        for count in sorted({1, last-1, last, last+1}):
            for width in (1, 2, device, device+1):
                env = dict(capacity=maximum, deviceRows=device, columns=width,
                           ceiling=last, rows=count, current=max(0, count-1))
                quantity(ceiling, env, last, where)
                quantity(height_check, env, count>last, where)
                quantity(width_check, env, width>device, where)
                if count > last or width > device:
                    continue
                env['target'] = target = integer(growth, env, where)
                demand(count <= target <= last, where + ' cannot reserve the requested rows')
                env['Data.Length'] = target * width
                quantity(storage, env, target * width, where)
                quantity(height, env, target, where)
                env['height'] = target
                quantity(actual_height, env, target, where)
                quantity(actual_width, env, width, where)

    for where, body, columns, stride in (('DeckShelter', deck, 2, sections), ('CrestSheet', shell, 1, crests)):
        param = one(body, where + r'\(int(\w+)\)', where)
        init = block(body, where + r'\(int\w+\)', where)
        endpoints(init, 'RidgeMap.MaxPassages', limit, where)
        capacity = one(init, r'Capacity=([^;]+);', where)
        width = one(init, r'newPassageTextureRows\(Capacity,([^,]+),', where)
        env = {'ValleyCollapse.Sections': sections, 'ValleyCollapse.CrestsPerSpan': crests}
        if where == 'DeckShelter':
            env['Columns'] = integer(one(deck, r'constintColumns=([^;]+);', where), {}, where)
        quantity(width, env, columns, where)
        for count in (0, 1, 41, limit):
            env[param] = count
            quantity(capacity, env, count * stride, where)
        add = block(body, r'voidAdd\([^;{}]+\)', where)
        guard = one(add, r'if\(stopped\|\|!rows\.TryReserve\(([^()]+)\)\)', where)
        for count in (0, limit*stride-1):
            quantity(guard, {'count': count}, count+1, where)
        demand('if(count>=Capacity)throw' in add and 'stopped=true;Dispose();throw' in add,
               where + ' must stop before exceeding the survey or device')
        publish = block(body, r'voidPublish\(\)', where)
        demand('if(stopped)throw' in publish and 'rows.Upload()' in publish and
               'Unbind();rows.Dispose();' in body, where + ' partial frame')
    collapse = readers[CS['ValleyCollapse']]
    demand(re.search(r'foreach\(var\w+incrests\).*crestRow\(newVector4', collapse),
           'ValleyCollapse must emit each actual crest into the checked rows')
    river = readers['Valley/Resources/Valley/ValleyRiver.shader']
    row, condition = one(river, r'for\(int(\w+)=0;([^;]*_RidgeWaterCount[^;]*);(?:\1\+\+|\+\+\1)\)', 'River crests')
    col, sample = one(river, r'LOAD_TEXTURE2D\(_RidgeWaterHits,int2\(([^,]+),([^)]*)\)\)', 'River crests')
    for count in (0, 1, limit * crests):
        for i in (max(0, count - 1), count):
            env = {row: i, '_RidgeWaterCount': count}
            quantity(condition.replace('(int)', ''), env, i < count, 'River crests')
            if i < count:
                quantity(col, env, 0, 'River crests')
                quantity(sample, env, i, 'River crests')
    check_deck_readers(readers['Valley/Resources/Valley/RidgeWeather.hlsl'], limit * sections)


def check_deck_readers(weather, rows):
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
        for count in (1, 41, rows):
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


def check_seat_claims(readers):
    # A paired envelope can be several times a deployed seat's share. Probe
    # the calculation independently, then require both readers to apply it
    # before allocating their paid queues. Exercise real rows in ROSTER_WIRE.
    core = readers[CS['RidgeCapacity']]
    source = 'RidgeCapacity.SeatClaims'
    limit, combined, room = one(core, r'intFreeMobile\(int(\w+),int(\w+)\)\{long\w+=([^;]+);', source)
    sites, counts = one(core, r'boolSitesFit\(int(\w+)\)=>([^;]+);', source)
    for n in (10, 2048, (1 << 31) - 1):
        for delta in (-1, 0, 1):
            for extra in (-1, 0, 1):
                bound = min(n, (1 << 31)-11)
                actual = {limit: bound, combined: bound+10+extra, 'Field': bound-5,
                          'Paid': 3, 'Housed': 2+delta, 'Complete': 3, 'Foundations': 3, 'Reserved': 4}
                quantity(room.replace('(long)', ''), actual, min(0, extra)-delta, source)
            actual = {sites: n, 'Complete': n-7, 'Foundations': 3, 'Reserved': 4+delta}
            demand(all(integer(test.replace('(long)', ''), actual, source) for test in counts.split('&&')) ==
                   (delta <= 0), source + ' site reservations')
    for name in ('ActorState', 'DuelLink'):
        rows = readers[CS[name]]
        key = name + ' per-seat allocation'
        scope = block(rows, r'DuelViewReadView\(BinaryReader[^;{}]*\)', key) if name == 'DuelLink' else rows
        declaration = r'(?:int|var)' if name == 'DuelLink' else ''
        local, expression = one(scope, declaration+r'(\w+)=((?:checked\()?RidgeCapacity\.MobilePerSeat\([^;]+);', key)
        joint, both = one(scope, declaration+r'(\w+)=((?:checked\()?RidgeCapacity\.CombinedPerSeat\([^;]+);', key)
        seats = r'\w+.SeatCount' if name == 'ActorState' else r'\w+'
        budget = re.sub(r'RidgeCapacity\.MobilePerSeat\('+seats+r',[\w.]+\.Profile,0\)', 'limit', expression)
        quantity(budget, {'limit': 317}, 317, key)
        combined = re.sub(r'RidgeCapacity\.CombinedPerSeat\('+seats+r',[\w.]+\.Profile\)', 'limit', both)
        quantity(combined, {'limit': 461}, 461, key)
        demand('.AddLive(' in rows and re.search(local+r',[\w.]+\.Sites,'+joint+r'\)', scope),
               key + ' live or reserved quota disconnected')
        if name == 'ActorState':
            demand(f'.FreeMobile({local},{joint})' in scope and '.Fits(' in scope, key + ' paid jobs')
        else:
            demand('.Fits(' in block(rows, r'voidChargeContact\([^{}]*\)', key)
                   and '.Fits(' in block(rows, r'voidCheckOwner\([^{}]*\)', key), key + ' site claims')
        demand(re.search(r'\.Paid=checked\([^;]+\.(?:Queued|Training\.Count)\)', rows),
               key + ' unpaid queue rows')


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
                  r'\w+<0\|\|\w+>RidgeCapacity\.MobilePerSeat\(\w+\.SeatCount,\w+\.Layout\.Scale\.Profile,0\)-\w+',
                  r'\(uint\)\w+>BattleEvent\.NetworkLimit'):
        demand(re.search(r'int\w+=\w+\.ReadInt32\(\);if\(' + guard, wire), 'DuelLink int32 bounded count')
    # Check the clearing endpoints independently of the owner queue count.
    cuts_out = block(wire, r'voidWriteCutRows\([^()]*\)', 'DuelLink clearing writer')
    cuts_in = block(wire, r'RidgeMap\.Cut\[\]ReadCutRows\([^()]*\)', 'DuelLink clearing reader')
    demand(re.search(r'\.Write\(\w+\.Length\);', cuts_out)
           and re.match(r'int\w+=\w+\.ReadInt32\(\);', cuts_in),
           'DuelLink clearings require signed 32-bit lengths')
    check_seat_claims(readers)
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
    aperture = readers['Valley/Resources/Valley/RidgeAperture.hlsl']
    demand('TEXTURE2D(_RidgeApertures)' in aperture and '_RidgeApertureCount<=RIDGE_APERTURES' in aperture,
           'RidgeAperture shader projection')


def queue_and_report_limits(readers, values, orders_per_actor, included, block_bytes):
    plan = readers[CS['MatchPlan']]
    encoded = one(plan, r'constintEncodedOrders=([^;]+);', 'MatchPlan')
    quantity(encoded, {'ushort.MaxValue': UINT16_MAX}, UINT16_MAX, 'MatchPlan encoded orders')
    maximum_walkers = values['PairedSeats'] * ((UINT16_MAX - 1) // orders_per_actor)
    demand(0 < included < maximum_walkers, 'invalid included queue count')
    definition = readers[CS['MatchDirective']]
    quantity(one(definition, r'constintSize=([^;]+);', 'DirectiveCodec'), {}, DIRECTIVE_BYTES, 'DirectiveCodec')
    quantity(one(definition, r'constintMaximumWalkers=([^;]+);', 'DirectiveCodec'),
             {'RidgeCapacity.PairedSeats': values['PairedSeats'], 'PlanRow.EncodedOrders': UINT16_MAX,
              'PlanRow.OrdersPerActor': orders_per_actor}, maximum_walkers, 'DirectiveCodec encoded walkers')
    frame, copies = 1 << 20, 2
    for owner, member, expected in (('MatchFile', 'ArchiveFrameBytes', frame),
                                    ('MatchPlayback', 'ArchiveCheckpointCopies', copies)):
        quantity(one(readers[CS[owner]], rf'constint{member}=([^;]+);', owner), {}, expected, owner)
    slots = maximum_walkers - included
    room = INT32_MAX - frame - copies * (block_bytes + slots * SIZE['int'])
    queue_limit = room // (copies * slots * DIRECTIVE_BYTES)
    demand(0 < queue_limit <= UINT16_MAX, 'checkpoint budget cannot hold an encodable actor queue')
    archive_limits(maximum_walkers, included, block_bytes, queue_limit, copies, frame)
    overflow = frame + copies * (block_bytes + slots * (SIZE['int'] + (queue_limit + 1) * DIRECTIVE_BYTES))
    demand(overflow > INT32_MAX, 'one more order per walker fits the archive')
    quantity(one(definition, r'constintQueueLimit=([^;]+);', 'DirectiveCodec'),
             {'int.MaxValue': INT32_MAX, 'MaximumWalkers': maximum_walkers,
              'RecordedMatch.ArchiveFrameBytes': frame, 'RecordedMatch.ArchiveCheckpointCopies': copies,
              'Duel.BlockLimit': block_bytes, 'Duel.IncludedQueues': included, 'Size': DIRECTIVE_BYTES},
             queue_limit, 'DirectiveCodec queue budget')
    values['DirectiveCodec.QueueLimit'] = queue_limit

    transport = readers[CS['DuelTransport']]
    report = one(transport, r'constintMaxReport=([^;]+);', CS['DuelTransport'])
    values['DuelTransport.MaxReport'] = (1 << 20) + values['Wire.Contacts'] * 4096 + (
        values['Walkers'] * queue_limit * DIRECTIVE_BYTES)
    for walkers, contacts in ((values['Walkers'], values['Wire.Contacts']), (maximum_walkers, 4 * UINT16_MAX)):
        expected = (1 << 20) + contacts * 4096 + walkers * queue_limit * DIRECTIVE_BYTES
        demand(0 < expected <= INT32_MAX, 'DuelTransport report budget exceeds signed lengths')
        quantity(report, {'RidgeCapacity.Wire.Contacts': contacts, 'RidgeCapacity.Walkers': walkers,
                          'DirectiveCodec.QueueLimit': queue_limit, 'DirectiveCodec.Size': DIRECTIVE_BYTES},
                 expected, CS['DuelTransport'])
    return archive_limits(values['Walkers'], included, block_bytes, queue_limit, copies, frame)


def check_pending_orders(readers, values):
    """Check the actor FIFO in authority, owner projection and checkpoints."""
    symbol = 'DirectiveCodec.QueueLimit'
    limit = values[symbol]
    env = {symbol: limit}

    def boundary(body, count, last, legal, where):
        expression = r'(?<![\w.])' + re.escape(count) + r'([<>]=?)(' + re.escape(symbol) + r'\b(?:[-+][0-9_]+)?)'
        op, rhs = one(body, expression, where)
        for count, result in ((last, legal), (last + 1, not legal)):
            quantity(f'{count}{op}{rhs}', env, result, where)

    wire = CS['DuelLink']
    writer = block(readers[wire], r'voidWritePose\([^()]*\)', wire)
    rows = one(writer, r'var(\w+)=\w+\.Orders;', wire + ' owner queue')
    length = rows + '.Length'
    cast = r'\(' + OWNER_QUEUE_COUNT + r'\)' + re.escape(length)
    demand(re.search(r'\.Write\((?:' + cast + r'|checked\(' + cast + r'\))\);', writer),
           wire + ' owner queue write width')
    boundary(writer, length, limit, False, wire + ' owner queue writer')
    reader = block(readers[wire], r'voidReadPose\([^()]*\)', wire)
    count = one(reader, r'int(\w+)=\w+\.' + READ_OWNER_QUEUE_COUNT + r'\(\);', wire + ' owner queue read width')
    demand(re.search(r'newDirective\[' + count + r'\]', reader), wire + ' owner queue allocation')
    boundary(reader, count, limit, False, wire + ' owner queue reader')

    authority = CS['RidgeIntentAuthority']
    body = block(readers[authority], r'boolRidgeIntent\([^()]*\)', authority)
    actor = one(body, r'var(\w+)=[^;]*\bOrderActor\([^;]*;', authority + ' append actor')
    boundary(body, actor + '.Orders?.Count', limit - 1, False, authority + ' append')
    desk = CS['RidgeIntentDesk']
    body = block(readers[desk], r'boolSendIntent\([^()]*\)', desk)
    count = one(body, r'int(\w+)=\w+\.Orders\.Length;', desk + ' append count')
    boundary(body, count, limit - 1, False, desk + ' append')
    transport = CS['DuelTransport']
    outcome = r'boolValidOutcome\(long\w+,inRidgeOrderResult(\w+),DuelView\w+\)'
    result = one(readers[transport], outcome, transport)
    outcomes = block(readers[transport], outcome, transport)
    boundary(outcomes, result + '.Pending', limit, True, transport + ' pending receipt')

    duel = CS['Duel']
    transfer = block(readers[duel], r'voidTransferQueue\([^()]*\)', duel)
    mobile, fixed = one(transfer, r'\.Pending\([^{}]*\{[^{}]*\},'
                        r'RidgeStats\.Mobile\(\w+\.Kind\)\?([^:]+):([^;]+)\);', duel + ' pending transfer')
    quantity(mobile, env, limit, duel + ' mobile pending transfer')
    quantity(fixed, env, 0, duel + ' structure pending transfer')
    stream = CS['MatchStream']
    checkpoint = readers[stream]
    aggregate = values['Walkers'] * limit
    quantity(one(checkpoint, r'constintPendingLimit=([^;]+);', stream),
             {**env, 'RidgeCapacity.Walkers': values['Walkers']}, aggregate, stream)
    size, convert, bound = one(checkpoint, r'voidPending\(Queue<Directive>(\w+),Func<Directive,Directive>(\w+),'
                               r'int(\w+)\)', stream)
    demand(f'=>Queue({size},{convert},{bound},true);' in checkpoint, stream + ' pending checkpoint path')
    queue = r'voidQueue<T>\(Queue<T>(\w+),Func<T,T>\w+,int(\w+),bool(\w+)\)'
    rows, bound, actor = one(checkpoint, queue, stream)
    transfer = block(checkpoint, queue, stream)
    demand(f'Count({rows}.Count,{bound},{actor})' in transfer, stream + ' checkpoint queue count')
    count = r'intCount\(int\w+,int(\w+),bool\w+\)'
    bound = one(checkpoint, count, stream)
    count_rows = block(checkpoint, count, stream)
    endpoints(count_rows, bound, limit, stream, refuse=False)
    endpoints(count_rows, 'PendingLimit', aggregate, stream, refuse=False, used=limit)


def check_plan_rows(readers, values):
    path = CS['MatchPlan']
    source = readers[path]
    tag = one(source, r'constbyteFormat=([^;]+);', path)
    quantity(tag, {}, 0x10, path + ' private plan format')
    row = one(source, r'constintRowBytes=([^;]+);', path)
    row_bytes = struct.calcsize('<iiH')
    quantity(row, {}, row_bytes, path + ' private plan row')
    save = values['Save.Orders']
    maximum = one(source, r'constintMaximumBytes=([^;]+);', path)
    quantity(maximum, {'RidgeCapacity.Save.Orders': save, 'RowBytes': row_bytes,
                       'DirectiveCodec.Size': DIRECTIVE_BYTES},
             struct.calcsize('<BH') + save * (row_bytes + DIRECTIVE_BYTES), path + ' file header')
    writer = block(source, r'byte\[\]Encode\([^()]*\)', path)
    demand(re.search(r'\.Write\(Format\);[^;]*\.Write\(checked\(\(ushort\)\w+\.Count\)\);', writer)
           and re.search(r'\.Write\(checked\(\(ushort\)\w+\.Orders.Count\)\);', writer), path + ' writer widths')
    write_budget = one(writer, r'int(\w+)=RidgeCapacity.Command.Orders;', path)
    endpoints(writer, 'RidgeCapacity.Command.Orders', values['Command.Orders'], path + ' writer count', refuse=False)
    endpoints(writer, 'EncodedOrders', UINT16_MAX, path + ' writer encoded rows', count=2, refuse=False)
    endpoints(writer, write_budget, values['Command.Orders'], path + ' writer order budget', refuse=False)
    demand(re.search(rf'{write_budget}-=\w+\.Orders.Count;', writer), path + ' writer budget charge')
    reader = block(source, r'PlanRow\[\]Read\([^()]*\)', path)
    tag_input = one(reader, r'byte(\w+)=\w+\.ReadByte\(\);', path)
    count, remaining = one(reader, r'int(\w+)=\w+\.ReadUInt16\(\),(\w+)=RidgeCapacity.Save.Orders;', path)
    entries = one(reader, r'int(\w+)=\w+\.ReadUInt16\(\);', path)
    idx = one(reader, r'for\(int(\w+)=0;\1<' + count + r';\1\+\+\)', path)
    before_allocation = reader.split('newPlanRow[' + count + ']')[0]
    demand(before_allocation != reader and 'Check(' + tag_input + '==Format);' in before_allocation,
           path + ' format check before allocating rows')
    endpoints(before_allocation, remaining, save, path + ' total rows', refuse=False)
    width = one(before_allocation, r'\(long\)' + count + r'\*([^<]+)<=\w+.Length-\w+.Position', path)
    quantity(width, {'RowBytes': row_bytes, 'DirectiveCodec.Size': DIRECTIVE_BYTES},
             row_bytes + DIRECTIVE_BYTES, path + ' minimum row bytes')
    predicate = one(reader, rf'\b{entries}([<>]=?{remaining}[^)]*\([^)]*\))', path)
    for position, following, budget in ((0, 1, 2), (8, 0, 1), (255, 3, 10)):
        last = budget - following
        for size in (last, last + 1):
            env = {idx: position, count: position + following + 1, remaining: budget, entries: size}
            quantity(entries + predicate, env, size == last, path + ' surviving row budget')
    demand(f'{remaining}-={entries};' in reader, path + ' row budget charge')
    merge = block(source, r'boolTryMerge\([^()]*\)', path)
    demand(re.search(r'\bint\w+=OrderBudget\(\w+\);', merge), path + ' profile merge budget')
    profile, effective = one(source, r'intOrderBudget\(int(\w+)\)=>([^;]+);', path)
    command = values['Command.Orders']
    for requested in (9, command, command + 1):
        quantity(effective, {profile: requested, 'RidgeCapacity.Command.Orders': command},
                 min(requested, command), path + ' effective merge budget')
    desk = CS['RidgePlans']
    route = block(readers[desk], r'boolPlannedNotice\(\)', desk)
    demand(re.search(r'PlanRow\.TryMerge\([^,]+,[^,]+,\w+\.Layout\.Scale\.Profile\.PlanBudget,', route),
           desk + ' live profile merge')
    survivor, budget = one(merge, r'if\((\w+)>(\w+)\)returnfalse;', path)
    accepted = one(merge, r'\w+\.Add\(\w+\);returntrue;', path)
    reject = f'if({survivor}>{budget})returnfalse;'
    charge = f'{budget}-={survivor};'
    demand(reject + charge in merge and merge.index(reject) < merge.index(accepted) and
           merge.index(reject) < merge.index('.RemoveAll('),
           path + ' transactional merge budget')


def check_wreck_readers(readers, values):
    collection = values['MatchStream.CollectionBudget']
    for owner, method, width in (('MatchState', 'TransferWrecks', '<5iB'),
                                  ('RidgeGrid', 'TransferWreckLayer', '<ii')):
        path = CS[owner]
        body = block(readers[path], rf'(?:void|WreckLayer\?){method}\([^()]*\)', path)
        limit, row = one(body, r'\.FixedRows\([^,;]+,([^,;]+),([^,;]+)\);', path)
        quantity(limit, {'MatchStream.CollectionBudget': collection}, collection, path + ' wreck count')
        env = {name: integer(value, {}, path) for name, value in
               re.findall(r'constint(\w+)=([^;]+);', body)}
        quantity(row, env, struct.calcsize(width), path + ' wreck row bytes')
    state = CS['MatchState']
    transfer = block(readers[state], r'voidMatchState\([^()]*\)', state)
    demand(re.search(r'TransferWrecks\(\w+\);', transfer), state + ' live wreck transfer')
    terrain = CS['MatchTerrain']
    demand(re.search(r'=TransferWreckLayer\(\w+,\w+,\w+\);', readers[terrain]), terrain + ' live wreck projection')
    stream = CS['MatchStream']
    signature = r'intFixedRows\(int(\w+),int(\w+),int(\w+)\)'
    size, bound, width = one(readers[stream], signature, stream)
    fixed = block(readers[stream], signature, stream)
    count = one(fixed, rf'int(\w+)=Count\({size},{bound}\);', stream)
    demand(re.search(rf'checked\(\(long\){count}\*{width}\)<=(\w+)\.Length-\1\.Position', fixed) and
           f'return{count};' in fixed,
           stream + ' checks remaining fixed row bytes before allocating')

    path = CS['DuelLink']
    source = readers[path]
    row_bytes = struct.calcsize('<4iBB')
    quantity(one(source, r'constintWreckRowBytes=([^;]+);', path), {}, row_bytes, path + ' wreck row bytes')
    for operation, arguments in (('Write', 2), ('Read', 3)):
        live = block(source, rf'void{operation}Operations\([^()]*\)', path)
        demand(re.search(rf'{operation}Wrecks\(\w+' + r',\w+' * (arguments - 1) + r'\);', live),
               path + ' live wreck report ' + operation.lower())
    write = block(source, r'voidWriteWrecks\([^()]*\)', path)
    count = one(write, r'int(\w+)=\w+\.Wrecks.Length;', path)
    publish = block(source, r'voidWriteView\([^()]*\)', path)
    check = block(source, r'voidCheckWrecks\([^()]*\)', path)
    checked_count = one(check, r'int(\w+)=\w+\.Wrecks.Length;', path)
    first_byte = re.search(r'\.Write\(', publish)
    demand(first_byte and re.search(r'CheckWrecks\(\w+\);', publish[:first_byte.start()]),
           path + ' wreck admission before publication')
    budget = values['DuelTransport.MaxReport']
    demand(re.search(r'\.Write\(' + count + r'\);', write), path + ' wreck write width')
    read = block(source, r'voidReadWrecks\([^()]*\)', path)
    size = one(read, r'int(\w+)=\w+\.ReadInt32\(\);', path)
    available, frame = one(read, r'long(\w+)=([^;]+);', path)
    quantity(frame, {'DuelTransport.MaxReport': budget}, budget - SIZE['int'], path + ' wreck read budget')
    demand(re.search(rf'if\((\w+)\.BaseStream.CanSeek\){available}=Math.Min\({available},'
                     r'\1\.BaseStream.Length-\1\.BaseStream.Position\);', read), path + ' wreck read cursor')
    demand(re.search(rf'{size}<0.*{size}>\w+\.ActorIdLimit', read) and
           not re.search(r'new(?:List<Wreck>\(\w+\)|Wreck\[)', read), path + ' wreck allocation')
    demand(re.search(rf'{checked_count}>\w+\.ActorIdLimit', check) and
           all(re.search(r'!ValidWreckRow\(\w+,\w+\)', body) for body in (check, read)),
           path + ' wreck row admission')
    for body, n, where in ((check, checked_count, 'writer'), (read, size, 'reader')):
        lhs, op, rhs = one(body.replace('sizeof(int)', str(SIZE['int'])),
                           rf'(\(long\){n}\*WreckRowBytes)([<>]=?)([^);|]+)', path)
        allocation = 'newList<Wreck>()' if where == 'reader' else 'newHashSet<int>()'
        demand(allocation in body and body.index(lhs) < body.index(allocation), path + ' wreck bounds before allocation')
        for report in (budget, 256 * row_bytes + SIZE['int']):
            budget_max = (report - SIZE['int']) // row_bytes
            for n_rows in (50, 51, 256, budget_max, budget_max + 1):
                for present in (n_rows * row_bytes, n_rows * row_bytes - 1):
                    left = min(present, report - SIZE['int'])
                    env = {'WreckRowBytes': row_bytes, n: n_rows, available: left,
                           'DuelTransport.MaxReport': report}
                    limit = left if where == 'reader' else report - SIZE['int']
                    quantity(lhs.replace('(long)', '') + op + rhs, env, n_rows * row_bytes > limit,
                             path + ' wreck ' + where + ' bounds')


def check_history(readers, archive, values, reserve):
    def source(owner):
        return readers[CS[owner]]

    # Derive the production envelope again from its actual constant fields.
    # Keep archive_limits independent of those expressions and codec values.
    state = source('MatchState')
    env = {'RidgeCapacity.Walkers': values['Walkers'], 'DirectiveCodec.QueueLimit': values['DirectiveCodec.QueueLimit'],
           'DirectiveCodec.Size': DIRECTIVE_BYTES, 'SnapshotReserve': reserve,
           'ArchiveCheckpointCopies': archive['copies'], 'ArchiveFrameBytes': archive['frame']}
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
            ('RecordedMatch.FileLimit', 'RidgeWatchWorkload')):
        for owner in owners.split():
            comparisons = re.findall(r'([<>]=?)' + re.escape(field) + r'\b', source(owner))
            demand(comparisons and all(op == '<=' for op in comparisons),
                   f'{owner} loses the last legal {field} byte')
    # A library slot spans many bounded RCM payloads. Only the segment
    # reader applies FileLimit. Preserve the full width of the outer extent.
    slot, chain = source('MatchLibrary'), source('MatchChain')
    summary = block(slot, r'privateMatchEntryReadHeader\([^{};]*\)', 'MatchLibrary summary')
    header = block(slot, r'private(?:static)?byte\[\]Header\([^{};]*\)', 'MatchLibrary header')
    demand(re.search(r'outlong\w+,outbyte\[\]\w+\)', slot)
           and re.search(r'\.Write\(\w+\.Length\);', header)
           and re.search(r'\.ReadInt64\(\);', summary), 'MatchLibrary long chain length')
    size = one(slot, r'privateMatchEntryReadHeader\([^)]*outlong(\w+),outbyte\[\]\w+\)', 'MatchLibrary length')
    demand(re.search(r'(?:^|;)' + re.escape(size) + r'=\w+\.ReadInt64\(\);', summary), 'MatchLibrary size')
    demand(re.search(r'(\w+)\.BaseStream\.Length-\1\.BaseStream\.Position==' + re.escape(size) + r'[,)]', summary)
           and 'RecordedMatch.FileLimit' not in summary, 'MatchLibrary chain extent')
    demand(re.search(r'newMatchChainPlayback\(\w+\.BaseStream,', slot)
           and re.search(r'newFrame\(\w+\.ReadInt64\(\),', chain),
           'MatchLibrary bounded chain reader')
    checked = one(chain, r'RecordedMatch\.CheckFileSize\((\w+)\.Length\);', 'MatchChain segment bound')
    demand(re.search(r'RecordedMatch\.ReadSegment\(\w+,' + re.escape(checked) + r'\.Length,', chain),
           'MatchChain segment read')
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
    # Check the common admission rule and the arguments the opening actually
    # passes it. A correct, unused capacity check cannot protect the roster.
    count_arg, seat_arg = one(producer, r'DuelRosterOpening\(int(\w+),int(\w+),', owner)
    opening = block(producer, r'DuelRosterOpening\([^;{}]*\)', owner)
    rules = one(opening, r'\b(?:var|RidgeConfig)(\w+)=RosterRules\(' + count_arg + ',' + seat_arg + ',', owner)
    demand(re.search(r'newRidgeDeployment\(\w+,\w+,' + rules + r'\)', opening),
           'ActiveRosterChecks deployment did not use the admitted rules')
    n, seats = one(producer, r'RidgeConfigRosterRules\(int(\w+),int(\w+),', owner)
    admission = block(producer, r'RidgeConfigRosterRules\([^;{}]*\)', owner)
    cap = one(admission, r'int(\w+)=RidgeCapacity\.MobilePerSeat\(' + seats + ',', owner)
    test = one(admission, n + r'([<>]=?)\(long\)([^;]+?)\)thrownewArgumentOutOfRangeException', owner)
    for count in (values['PairedSeats'], values['Participants']):
        initial = int(one(source_code(sources[CS['RidgeConfig']]), r'\bInitialSites\s*=\s*(\d+)', 'RidgeConfig'))
        maximum = min(values['Walkers'] // count, values['Contacts'] // count - initial)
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
    demand(len(reads) == 3, 'CheckMovementRows expected home, outbound and movement inputs')
    for index in (0, legs - 1):
        for offset in (0, end - 1):
            args = {limit: end, row: offset, leg: index}
            quantity(reads[0], args, end + offset, 'CheckMovementRows home')
            quantity(reads[1], args, offset, 'CheckMovementRows outbound')
            quantity(reads[2], args, index * end + offset, 'CheckMovementRows leg')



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


def archive_limits(walkers, included, block, queue_limit, copies, frame):
    # Independent wire arithmetic. The wire check fixes the two bytes and
    # six Int32 fields. Plans and pending actor orders have separate owners.
    per_queue = SIZE['int'] + queue_limit * DIRECTIVE_BYTES
    demand(0 < included * per_queue < block, 'included pending queues exhaust the private block')
    state = block + max(0, walkers - included) * per_queue
    raw = copies * state
    compressed = raw + frame
    demand(compressed <= INT32_MAX, 'compressed match exceeds signed archive lengths')
    return dict(checkpoint=state, body=raw, compressed=compressed, copies=copies, frame=frame)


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

    def number(name, field):
        values = re.findall(r'(?:constint|,)' + field + r'=([0-9_]+)[,;]', readers['Core/' + name + '.cs'])
        demand(len(values) == 1, f'expected one integer {name}.{field}')
        return int(values[0])
    seats = number('RidgeCapacity', 'PairedSeats')
    per_actor = number('MatchPlan', 'OrdersPerActor')
    cap = capacity

    core = readers[CS['RidgeCapacity']]
    participants = number('RidgeCapacity', 'Participants')
    demand(seats == 2 and seats <= participants < 31,
           'paired storage and signed participant mask must cover admitted seats')
    values = projected_fields(source_code(sources[CS['RidgeCapacity']]), cap, seats, participants)
    check_admission(core, values)
    deposit_readers(sources, values)
    passage_readers(sources, readers, values)
    archive = queue_and_report_limits(readers, values, per_actor, number('MatchState', 'IncludedQueues'),
                                      number('MatchState', 'BlockMiB') << 20)
    values['MatchStream.CollectionBudget'] = number('MatchStream', 'CollectionBudget')
    live_readers(sources, values)
    check_abi(readers)
    check_pending_orders(readers, values)
    check_plan_rows(readers, values)
    check_wreck_readers(readers, values)
    check_work(sources, values)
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
                  historyEntries=values['MatchStream.CollectionBudget'],
                  archiveBytes={k: v for k, v in archive.items() if k not in ('copies', 'frame')}, contacts=contacts(cap), orders=orders, ordersPerActor=per_actor, backlog=burst,
                  apertures=cap['render']['apertures'], headless=cap.get('headlessTrial', False))
    if limits['headless']:
        # Render projections stay installed. Their compile-time #error prevents
        # turning a simulator-only experiment into a player.
        return files, limits, None
    original = load(GRAPH)
    return files, limits, trace_graph(original, burst)
