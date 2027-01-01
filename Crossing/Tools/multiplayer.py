"""Reject paired assumptions in participant code before preflight compilation.

This is a focused C# source lint. Bind dimensions to their indexing expressions
(including across partial classes) and classify operations by their operands.
A two-bank map, a vector, an animation phase and a host's explicit paired mode
are not participant limits. Behavioral coverage belongs to the match suites.
"""
from collections import defaultdict
import hashlib
from pathlib import Path
import re


# Keep statement and line boundaries. In particular, comments between tokens
# must neither trigger a finding nor hide a bad expression.
TRIVIA = re.compile(r"""//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"([^"\\]|\\.)*"|'(?:[^'\\]|\\.)*'""", re.S)
PARTS = re.compile(r'[^;{}]+|[;{}]')
TYPE = re.compile(r'\b(?:class|struct|record)\s+(\w+)')
PERSON = r'\b(?:seat|owner|player|participant|viewer|perspective|\w*Seat|\w*Owner)(?:Id)?\b'
PATH = rf'(?:\w+\s*\.\s*)*{PERSON}'
INDEX = re.compile(r'\b(\w+)\s*\[([^\[\]{};]+)\]')
BY_PERSON = re.compile(PERSON, re.I)
DIRECT_INDEX = re.compile(rf'(?:\(\s*(?:u?int|byte)\s*\)\s*)?{PATH}', re.I)
OWNER_METHOD = re.compile(r'\b(?:int|uint|byte|bool)\s+(?:IsParticipantSeat|(?:Get)?(?:Seat|Owner|Player)(?:Of|FromId|FromActor|ForId)?)\s*\(')
OTHER_INDEX = re.compile(r'\b(?:bank|buffer|frame|tick|phase|axis)\b|(?:&\s*1|%\s*2)\b', re.I)
SEAT_ARRAY = re.compile(r'\b(?:per(?:Player|Seat|Owner)\w*|\w*(?:Players|Seats|Participants|BySeat|ByOwner|ByPlayer)|'
                        r'(?:seat|player|owner|participant)(?:Data|State|Scores?|Counts?|Stock|Views?|Reports?|Cache)|'
                        r'views|reports|sightings|opponents|plans|stock|nextId|homePads|works)\b', re.I)
SIZE = re.compile(r'\b(\w+)\s*(?:\?\?=|=)\s*(?:stackalloc|new)\s+[\w.<>?]+\s*\[([^\]]+)\]')
# Two-element implicit initializers, including constructors with arguments.
ELEMENT = r'(?:[^{}(),;]|\([^{}()]*\))+'
PAIR = re.compile(rf'\b(\w+)\s*=\s*(?:new\s*[\w.<>?]*\s*\[\s*\]\s*)?\{{{ELEMENT},{ELEMENT},?\s*\}}')
OBSERVATION = re.compile(r'\b(?:DuelView|Sightings|Observation|SeatReport|Observer|WatchReport)\??\s+'
                         r'(?:\w+\s*,\s*)*(?:west|east)(?:View|Report|Sight)?\b|'
                         r'\b(?:int|long)\s+All\s*,\s*(?:int|long)\s+West\s*,\s*(?:int|long)\s+East\b', re.I)
RIVAL = re.compile(r'\b(?:RivalSeat|RivalHomePad|AwayWorks|SingleRival|OpponentSeat)\b|'
                   r'\.\s*Rival\b|\bRival\s*\(|\bSide\s+(?:Own\s*,\s*)?Rival\b')
FLIP = re.compile(rf'\b1\s*[-^]\s*\(?\s*{PATH}|{PERSON}\s*\^\s*1\b', re.I)
BOUND = re.compile(rf'{PERSON}\s*(?:(?:>=|<)\s*(?:2[uU]?\b|RidgeMap\s*\.\s*Banks\b)|(?:<=|>)\s*1[uU]?\b)|'
                   r'\b(?:(?:Player|Seat|Participant)Count|(?:Players|Seats|Participants)\s*\.\s*(?:Count|Length))'
                   r'\s*(?:[!=<>]=?|is)\s*2\b|\bRidgeMap\s*\.\s*Players\b|'
                   rf'{PERSON}\s+is\s+(?:not\s+)?\(?\s*0\s+or\s+1\b|'
                   rf'\b(?:2\s*>|1\s*>=)\s*(?:\(u?int\)\s*)?{PATH}', re.I)
WIN = re.compile(r'\b(?:winner|draw)\s*(?:[!<>=]=?|is)\s*2\b|'
                 r'\b(?:survivors|aliveMask|activeMask)\s*(?:[!<>=]=?|is)\s*3\b|'
                 r'\bwinner\s*=\s*[^;]*?(?:[?:]\s*2\b|survivors\s*-\s*1\b)', re.I)
PARITY = re.compile(r'\b(?:id|actorId|entityId|unitId)\s*(?:-\s*1\s*)?\)?\s*(?:&\s*1|%\s*2)\b', re.I)
ALLOCATE = re.compile(rf'\bnextId\s*\[\s*{PATH}\s*\]\s*\+=\s*2\b', re.I)
EQUALITY = re.compile(rf'{PERSON}\s*[!=]=\s*[01]\b', re.I)
COLLAPSE = re.compile(r'\b(?:owner0|seat0|zeroOwner|firstOwner|ownerBit|ownerMask|isFirst|isWest|ownerCache)\b|'
                      rf'\b\w+\s*\[[^]]+\]\s*[!=]=?\s*\(?\s*{PATH}\s*[!=]=|'
                      r'\)\s*[!=]=\s*\(|\[\s*[^\]]*\?\s*[01]\s*:\s*[01]\b', re.I)
FACTION = re.compile(r'\b(?:Side|Faction)\s*\.\s*(?:Custodians|FarShore)|\b(?:Own|Faction|OtherFaction)\b')
OTHER = re.compile(r'\bOtherFaction\s*\(')
PAIRED = re.compile(r'\b(?:Paired|Pair)\b|\bnew\s+Duel\s*\(')
BANK = re.compile(rf'\b(?:bank|homeBank|bankId|coast)\s*=(?:>)?\s*{PATH}\s*(?:$|[%&])|'
                  rf'\(\s*(?:Bank|RidgeBank)\s*\)\s*{PATH}', re.I)
# A participant no longer implies an outer coast. In particular the old
# lookup must fail even when buried inside an index or a coordinate call.
RETIRED_BANK = re.compile(r'\bBankOf\s*\(')
DIRECTION = re.compile(r'\?\s*(?:-\s*(\w+)\s*:\s*\1|(\w+)\s*:\s*-\s*\2)\b|'
                       r'\b(?:OriginX|bank|HomeBank|west|east|facing|FaceX|direction|sign|heading|FreeSpans)\b', re.I)
OWNER_FLIP = re.compile(r'\?\s*(?:1\s*:\s*0|0\s*:\s*1)\b')
CAST_SIDE = re.compile(rf'\(\s*Side\s*\)\s*{PATH}', re.I)
ZERO_MASK = re.compile(r'\b(?:seat0|owner0)\s*=\s*Friendly\s*\(\s*0\s*\)', re.I)


def statements(source):
    scopes = []
    scope, owner_method, header = '', False, ''
    for token in PARTS.finditer(source):
        code = token[0]
        if code == '{':
            scopes.append((scope, owner_method))
            if match := TYPE.search(header):
                scope = match[1]
            owner_method = owner_method or bool(OWNER_METHOD.search(header))
        elif code == '}':
            scope, owner_method = scopes.pop() if scopes else ('', False)
        elif code != ';':
            header = code.strip()
            if header:
                yield scope, owner_method, token.start() + len(code) - len(code.lstrip()), header


def violation(scope, owner_method, code):
    # The terrain generator's local seat denotes a geographic bank, whereas
    # actor.Seat is always a participant, including in terrain code.
    geography = scope in ('RidgeMap', 'ValleyTerrain', 'RidgeLayout') and not re.search(r'\.\s*Seat\b', code)
    if RETIRED_BANK.search(code):
        return 'retired participant bank lookup (query the assigned home or physical terrain)'
    if OBSERVATION.search(code):
        return 'fixed West/East observation collection'
    if RIVAL.search(code):
        return 'single rival (use roster relationships)'
    if FLIP.search(code):
        return 'binary opponent calculation'
    if WIN.search(code):
        return 'binary victory (use RidgeOutcome and active teams)'
    if ALLOCATE.search(code) or (not geography and PARITY.search(code) and
                                 (BY_PERSON.search(code) or owner_method or OWNER_METHOD.search(code))):
        return 'entity ID parity cannot encode ownership'
    if OTHER.search(code) and not (PAIRED.search(code) or scope == 'RidgeSeats'):
        return 'opponent faction inference'
    if CAST_SIDE.search(code):
        return 'faction inferred from participant ID'
    if BANK.search(code) or re.search(r'\.\s*SurveyPoint\s*\(\s*[\w.]+\s*\.\s*Seat\s*,', code):
        return 'bank inferred from participant ID (query physical terrain)'
    if BOUND.search(code) and not geography:
        return 'hardcoded participant bound (use SeatCount or IsParticipantSeat)'
    if ZERO_MASK.search(code):
        return 'binary owner cache'
    if EQUALITY.search(code):
        if FACTION.search(code) and '?' in code:
            return 'faction inferred from participant ID'
        if not geography and DIRECTION.search(code):
            return 'bank inferred from participant ID (query physical terrain)'
        if COLLAPSE.search(code):
            return 'binary owner cache'
        if OWNER_FLIP.search(code):
            return 'binary opponent calculation'


def findings(sources):
    uses, sizes, errors = defaultdict(set), [], []
    for name, text in sources:
        source = TRIVIA.sub(lambda m: ' ' + '\n' * m[0].count('\n'), text)
        # Keep initializer expressions visible while normalizing the extent.
        source = PAIR.sub(lambda m: m[1] + '=new T[2](' + m[0].split('=', 1)[1].replace('{', ' ').replace('}', ')'),
                          source)
        for scope, owner_method, start, code in statements(source):
            if '[' in code:
                for match in INDEX.finditer(code):
                    for i, subscript in enumerate(match[2].split(',')):
                        if DIRECT_INDEX.fullmatch(subscript.strip()):
                            uses[scope, match[1], i].add('participant')
                        elif OTHER_INDEX.search(subscript):
                            uses[scope, match[1], i].add('geometry or buffer')
                for match in SIZE.finditer(code):
                    for i, extent in enumerate(match[2].split(',')):
                        if re.fullmatch(r'2|RidgeMap\s*\.\s*Banks', extent.strip()):
                            sizes.append((scope, match[1], i, name, source.count('\n', 0, start + match.start()) + 1))
            if reason := violation(scope, owner_method, code):
                errors.append(f"{name}:{source.count('\n', 0, start) + 1} {reason}")
    for scope, field, i, name, line in sizes:
        indices = uses[scope, field, i]
        if 'participant' in indices or (not indices and i == 0 and SEAT_ARRAY.fullmatch(field)):
            errors.append(f'{name}:{line} fixed two-player array {field} (use roster size)')
    return sorted(set(errors))


def fixture_reports(name, text):
    # The host publishes a complete participant directory. A synthetic
    # scenario should fail in preflight even if it never queries a homeland.
    source = TRIVIA.sub(lambda m: ' ' + '\n' * m[0].count('\n'), text)
    for match in re.finditer(r'\bnew\s+DuelView\s*(?=[({])', source):
        end = source.find(';', match.end())
        statement = source[match.end():end if end != -1 else len(source)]
        if not re.search(r'\.\s*WithRoster\s*\(', statement):
            yield f"{name}:{source.count(chr(10), 0, match.start()) + 1} unbound fixture view (use WithRoster)"


def fixture_outcomes(name, text):
    # Seats 0, 1 and 2 are valid winners in an FFA fixture. A test that
    # alternates between 2 and the in-progress sentinel must name the seat
    # or use RidgeOutcome.Draw. Include a locally computed expected result.
    source = TRIVIA.sub(lambda m: ' ' + '\n' * m[0].count('\n'), text)
    if not re.search(r'\bwinner\b', source, re.I):
        return
    expected = set(re.findall(r'\bwinner\s*[!=]=\s*(\w+)\b', source, re.I))
    for _, _, start, code in statements(source):
        if not (re.search(r'[?:]\s*2\b', code) and
                re.search(r'[?:]\s*(?:-\s*1|RidgeOutcome\s*\.\s*Playing)\b', code)):
            continue
        target = re.search(r'\b(\w+)\s*=(?!=)', code)
        if re.search(r'\bwinner\b', code, re.I) or (target and target[1] in expected):
            yield f"{name}:{source.count(chr(10), 0, start) + 1} ambiguous draw in fixture (use RidgeOutcome)"


def source_kind(name):
    parts = name.parts
    if name.suffix != '.cs' or {'obj', 'bin'}.intersection(parts):
        return None
    if parts[0] == 'Tests' or parts[:2] == ('Assets', 'Editor'):
        return 'fixture'
    if parts[0] in ('Assets', 'Server') and 'Editor' not in parts:
        return 'production'


def source_files(project):
    return {path.relative_to(project): kind for folder in ('Assets', 'Server', 'Tests')
            for path in (project/folder).rglob('*.cs')
            if (kind := source_kind(path.relative_to(project)))}


def sealed_source_files(keys):
    return {path for key in keys if key.startswith('Crossing/')
            and source_kind(path := Path(key).relative_to('Crossing'))}


def check(project, extra=(), *, seal=None):
    observed = {}
    names = source_files(project)
    if seal is not None:
        import workspace
        expected = sealed_source_files(seal['files'])
        missing, extra_paths = sorted(expected - names.keys()), sorted(names.keys() - expected)
        if missing or extra_paths or extra:
            raise ValueError(f'Changed scoped multiplayer inputs. Missing: {missing}. Extra: {extra_paths}.')
        executables = set(seal['executables'])

    def read(name):
        path = project / name
        if path.is_symlink():
            raise ValueError(f'Linked multiplayer input {name}')
        if seal is None:
            return path.read_text(encoding='utf-8-sig')
        key = (Path('Crossing') / name).as_posix()
        path = workspace.input_path(project, name.as_posix())
        content = path.read_bytes()
        stamp = hashlib.sha256(content).hexdigest()
        if (stamp != seal['files'][key]
                or bool(path.stat().st_mode & 0o111) != (key in executables)):
            raise ValueError(f'Changed scoped multiplayer input {name}')
        observed[key] = stamp
        return content.decode('utf-8-sig')

    def sources():
        for name in sorted(names):
            if names[name] == 'production':
                yield name, read(name)
        for assembly, path in extra:
            if assembly != 'Editor':
                yield path, path.read_text(encoding='utf-8-sig')

    issues = findings(sources())
    for name in sorted(names):
        if names[name] == 'fixture':
            text = read(name)
            issues.extend(fixture_outcomes(name, text))
            if name.parts[0] == 'Tests':
                issues.extend(fixture_reports(name, text))
    if issues:
        raise ValueError('Multiplayer contract:\n' + '\n'.join(issues))
    return observed
