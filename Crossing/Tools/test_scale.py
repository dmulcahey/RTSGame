"""Exercise the real scale command against isolated source and generated files."""
import contextlib
import csv
import io
import json
import re
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import active_scale
import capacity_contract as limits
import scale


# One independent native witness for each non-roster assembly. A witness is
# not a claim that the complete design is visible in every live scenario.
VALLEY = scale.ROOT / "Crossing/Assets/Valley/Resources/Valley"
KITS = {
    "CU-Signal": "WatchTowerCU", "FS-Signal": "WatchTowerFS",
    "CU-District": "CampusTerrace", "CU-Service": "CampusService", "CU-Plant": "CampusPlant",
    "FS-Travelling": "CampusTower", "FS-Anchored": "CampusRing",
    "Dry-Alloy": "AssayAlloy", "Dry-Rare": "AssayRare", "Wet-Ore": "MarineOre", "Campus-Ore": "AssayTray",
    "Wreck-CU": "WreckCU", "Wreck-FS": "WreckFS", "Wreck-Bare": "WreckBare", "Wreck-cable": "WreckCable",
    "Handcart": "QuayDolly", "Cart-drums": "QuayDolly", "Cart-flowers": "QuayDolly",
    "Cart-floats": "QuayDolly", "Forklift": "CourtForklift", "Lift-public": "PublicLift",
    "Lift-east": "EastLift", "Booth-west": "WestBoardingBay", "MarketRow": "MarketRow",
    "Canteen": "CourtWorkshop", "Glasshouse": "CourtNursery", "Cable-gantry": "CourtGantry",
    "Loft": "CourtLoft", "Market": "CourtArcade", "Market-with-lift": "CourtApron",
    "QuayParasol": "QuayParasolWood", "QuayTier": "QuayTierWood", "QuayUpright": "QuayUprightWood",
    **{p.stem: p.stem for tree in ("Fir", "Larch") for p in (VALLEY / "Kits").glob(tree + "*.prefab")},
}


class RosterStorage(unittest.TestCase):
    def test_ridge_is_the_only_match_path(self):
        project = scale.ROOT / "Crossing"
        retired = re.compile(r"\b(?:DuelMap|DuelStage|DuelModels|CROSSING_FULL_DUEL)\b|"
                             r"\bArena\s*\.\s*(?:Narrows|Divide)\b|-duel-lab\b")
        self.assertRegex('HasFlag("-duel-lab")', retired)
        self.assertRegex("Arena.Divide", retired)
        self.assertNotRegex("RidgeStudy Lab; Arena.Ridge", retired)
        for root in ("Assets/Core", "Assets/Link", "Assets/Client", "Assets/Editor", "Server", "Tests"):
            for path in (project / root).glob("*.cs"):
                self.assertIsNone(retired.search(path.read_text()), path)
        for asset in ("DuelMap", "DuelStage", "DuelModels"):
            self.assertFalse(list((project / "Assets/Client").glob(asset + ".cs*")), asset)

    def test_report_targets_never_rescan_the_contact_list(self):
        # One such predicate per reported unit makes a volley quadratic.
        # Check the references, not unrelated searches by gameplay conditions.
        rescans = re.compile(
            r"(?:\.(?:Exists|Any|Find|FirstOrDefault|SingleOrDefault|FindIndex)\s*\()"
            r"[^;{}]*?=>[^;{}]*?\.\s*(?:FiringAt|AttackId|RepairId)\b")
        for bad in ("visible.Exists(v => v.Id == c.FiringAt)",
                    "Array.Find(contacts,\n a => row.RepairId == a.Id)",
                    "visible.Any( q => q.Id==owner.AttackId )"):
            self.assertRegex(bad, rescans)
        self.assertNotRegex("if (!index.Contains(c.RepairId)) Clear(c);", rescans)
        assets = scale.ROOT / "Crossing/Assets"
        for path in ("Core/Duel.cs", "Core/RidgeRules.cs", "Core/DuelTypes.cs", "Client/RidgeSelection.cs"):
            with self.subTest(path=path):
                self.assertIsNone(rescans.search((assets/path).read_text()), "Use the report's authorized contact index")

    def test_pending_order_readers_match_owner_queue(self):
        cap = scale.decode(scale.SOURCE.read_bytes())["capacity"]
        _, proof, _ = limits.inspect(scale.ROOT, cap)
        owners = proof["owners"]
        pending = owners["DirectiveCodec.QueueLimit"]
        self.assertEqual(pending["symbol"], "DirectiveCodec.QueueLimit")
        self.assertEqual(pending["bound"], 599)
        self.assertIn("Core/Duel.cs", pending["readers"])
        self.assertIn("Link/DuelLink.cs", pending["readers"])
        bounds = {"Walkers": owners["Walkers"]["bound"], "DirectiveCodec.QueueLimit": pending["bound"]}
        readers = {}
        for owner in ("MatchDirective", "Duel", "MatchStream", "DuelLink", "DuelTransport",
                      "RidgeIntentAuthority", "RidgeIntentDesk"):
            path = limits.CS[owner]
            raw = (scale.ROOT / "Crossing/Assets" / path).read_text()
            readers[path] = "".join(limits.source_code(raw).split())

        # Exercise the production declarations through the verifier with
        # one reader changed at a time. A matching reference elsewhere
        # must not hide a shortened or unwired consumer.
        for owner, old, changed, reason in (
            ("DuelLink", ".Write(checked((ushort)orders.Length));", ".Write(checked((byte)orders.Length));", "write width"),
            ("DuelLink", "c.Flags=(OrderFlags)r.ReadByte();intcount=r.ReadUInt16();",
             "c.Flags=(OrderFlags)r.ReadByte();intcount=r.ReadByte();", "read width"),
            ("DuelLink", "orders.Length>DirectiveCodec.QueueLimit", "orders.Length>=DirectiveCodec.QueueLimit", "writer"),
            ("DuelLink", "count>DirectiveCodec.QueueLimit", "count>=DirectiveCodec.QueueLimit", "reader"),
            ("DuelLink", "count>DirectiveCodec.QueueLimit", "c.Lab.Id>DirectiveCodec.QueueLimit", "reader"),
            ("RidgeIntentAuthority", "Count>=DirectiveCodec.QueueLimit", "Count>DirectiveCodec.QueueLimit", "append"),
            ("RidgeIntentDesk", "pending>=DirectiveCodec.QueueLimit", "pending>DirectiveCodec.QueueLimit", "append"),
            ("DuelTransport", "Pending<=DirectiveCodec.QueueLimit", "Pending<DirectiveCodec.QueueLimit", "receipt"),
            ("Duel", "?DirectiveCodec.QueueLimit:0", "?DirectiveCodec.QueueLimit-1:0", "mobile pending transfer"),
            ("MatchStream", "Queue(values,transfer,limit,true);", "Queue(values,transfer,limit,false);", "checkpoint path"),
            ("MatchStream", "Count(values.Count,limit,actorOrders)", "Count(values.Count,limit-1,actorOrders)",
             "checkpoint queue count"),
            ("MatchStream", "n<=PendingLimit-pending", "n<PendingLimit-pending", "wrong PendingLimit boundary"),
        ):
            with self.subTest(owner=owner, changed=changed):
                path = limits.CS[owner]
                self.assertEqual(readers[path].count(old), 1)
                altered = {**readers, path: readers[path].replace(old, changed)}
                with self.assertRaisesRegex(ValueError, reason):
                    limits.check_pending_orders(altered, dict(bounds))

        # A checked cast and an equivalent append comparison have the
        # same effects on the last legal input and its successor.
        wire, desk = (limits.CS[owner] for owner in ("DuelLink", "RidgeIntentDesk"))
        equivalent = {**readers,
                      wire: readers[wire].replace("checked((ushort)orders.Length)", "(ushort)orders.Length"),
                      desk: readers[desk].replace("pending>=DirectiveCodec.QueueLimit",
                                                 "pending>DirectiveCodec.QueueLimit-1")}
        limits.check_pending_orders(equivalent, bounds)
        self.assertEqual(bounds["DirectiveCodec.QueueLimit"], pending["bound"])

    def test_roster_size_never_sets_thread_stack_size(self):
        # Packed query words have one bit per actor. Review new stack
        # shapes before raising the profile. Survey-sized crossing buffers
        # use pooled storage, including restore and report readers.
        # Accept compact wire records made entirely of primitive widths.
        # A name alone cannot establish the size of a stack allocation.
        def primitive_record(source, name):
            if not re.fullmatch(r'\w+', name):
                return False
            definitions = re.findall(r'^\s*private const int ' + name + r'\s*=\s*([^;]+);', source, re.M)
            if len(definitions) != 1:
                return False
            width = 0
            for term in definitions[0].split('+'):
                part = re.fullmatch(r'(?:(\d+)\s*\*\s*)?sizeof\((int|long)\)', term.strip())
                if not part:
                    return False
                width += int(part[1] or 1) * {'int': 4, 'long': 8}[part[2]]
            return 0 < width <= 64  # One small record on the stack.

        # Match size provenance, including the producer of packed query rows.
        # Reject a bare alias, shadowing or reassignment before the allocation.
        core = scale.ROOT / 'Crossing/Assets/Core'
        battlefield = (core/'Battlefield.cs').read_text()
        layout = (core/'RidgeLayout.cs').read_text()
        board = (core/'RidgeBoard.cs').read_text()
        capacity = (core/'RidgeCapacity.cs').read_text()
        duel = (core/'Duel.cs').read_text()
        # Preserve token boundaries and ignore commented-out guards and
        # quoted examples when identifying a provider in the same block.
        def code(text):
            return re.sub(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"', ' ', text, flags=re.S)

        def fixed_starts(owner):
            body = re.search(r'\bclass\s+SharedDestination\s*\{([^{}]*)', code(owner))
            sizes = re.findall(r'^\s*internal const int Recent\s*=\s*(\d+)\s*;', body[1], re.M) if body else []
            return len(sizes) == 1 and 0 < int(sizes[0]) * 4 <= 64

        def fixed_member(owner, cls, name, maximum):
            # Inspect the owning type, including comma-separated fields.
            # A literal in another class, local scope or comment proves nothing.
            owner = code(owner)
            if re.findall(r'\bnamespace\s+([\w.]+)', owner) != ['Crossing']:
                return False
            bodies = re.split(r'\bclass\s+' + cls + r'\s*\{', owner)
            if len(bodies) != 2:
                return False
            depth, conditional, values = 1, 0, []
            for token in re.finditer(r'#\s*(if|endif)\b|[{}]|\bconst\s+int\s+([^;{}]+);', bodies[1]):
                if token[1]:
                    conditional += 1 if token[1] == 'if' else -1
                if token[2] and depth == 1:
                    for field in token[2].split(','):
                        key, _, value = field.partition('=')
                        if key.strip().lstrip('@') == name:
                            if conditional:
                                return False
                            values.append(value.strip())
                depth += (token[0] == '{') - (token[0] == '}')
                if not depth:
                    break
            return len(values) == 1 and values[0].isdecimal() and 0 < int(values[0]) <= maximum

        def declared(owner, cls):
            source = limits.source_code(owner)
            limits.demand(re.findall(r'\bnamespace\s+([\w.]+)', source) == ['Crossing'], cls)
            return limits.block(source, r'\bclass\s+' + cls + r'\b', cls)

        def bounded_pads(owner, regions=board, seats=capacity):
            # Follow the actual pad arithmetic through the board and seat
            # declarations. The tiny fixed preview row is independent of
            # the roster. Larger layouts must review the byte-key budget.
            class Values(dict):
                def __missing__(self, key):
                    # Pop before descending to reject dependency cycles.
                    self[key] = limits.integer(fields.pop(key), self, key)
                    return self[key]

            try:
                fields = limits.constants(declared(owner, 'RidgeLayout'))
                for source, cls, keys in ((seats, 'RidgeCapacity', ('Participants',)),
                                          (regions, 'RidgeMap', ('MaxHomelands',))):
                    inputs = limits.constants(declared(source, cls))
                    for key in keys:
                        fields[cls + '.' + key] = inputs[key]
                return 0 < Values()['PadCount'] <= (1 << 8)
            except (KeyError, ValueError):
                return False

        def open_scopes(prefix, *, keep_parenthesized=False):
            # Drop sibling blocks with their headers. Keep enclosing
            # parameters and declarations, even across an inner block.
            scopes = ['']
            for part in re.split(r'([{}])', prefix):
                if part == '{':
                    scopes.append('')
                elif part == '}':
                    if len(scopes) == 1:
                        return []
                    scopes.pop()
                    parent = scopes[-1]
                    before, _, header = parent.rpartition(';')
                    if keep_parenthesized:
                        depth, boundary = 0, 0
                        for token in re.finditer(r'[();]', parent):
                            depth += (token[0] == '(') - (token[0] == ')')
                            if token[0] == ';' and not depth:
                                boundary = token.start()
                        if depth > 0:
                            # A condition can contain an initializer or a
                            # statement lambda. Its closing brace ends only
                            # the nested expression, not the loop header.
                            scopes[-1] += ' '
                            continue
                        before, header = parent[:boundary], parent[boundary:]
                    # An object initializer ends the expression, not the
                    # variable's lifetime in the surrounding block.
                    scopes[-1] = (scopes[-1] if re.search(r'=\s*new\b', header) else before) + ';'
                else:
                    scopes[-1] += part
            return scopes

        def record_bytes(body, types, *, read_only=False):
            if re.search(r'\{\s*(?:get|set|init)\b', body):
                return None
            width, alignment = 0, 1
            for part in open_scopes(body)[0].split(';'):
                if (not part.strip() or
                        re.match(r'\s*(?:internal|public|private)\s+(?:readonly\s+)?'
                                 r'(?:\w+\s+)?\w+(?:\([^;=]*\))?\s*=>', part)):
                    continue
                fields = re.fullmatch(r'\s*(?:internal|public|private)\s+' +
                                      (r'readonly\s+' if read_only else '') +
                                      r'(\w+)\s+(\w+(?:\s*,\s*\w+)*)\s*', part)
                if not fields or fields[1] not in types:
                    return None
                size = limits.SIZE[fields[1]]
                alignment = max(alignment, size)
                width = (width + size - 1) // size * size + (1 + fields[2].count(',')) * size
            return (width + alignment - 1) // alignment * alignment

        def claim_bytes(raw):
            body = limits.block(declared(raw, 'RidgeCapacity'), r'\bstruct\s+SeatClaims\b', 'SeatClaims')
            return record_bytes(body, {'int'})

        def seat_record_bytes(source, kind):
            # Prove the actual layout of a private Duel field record. Reject
            # attributed layouts, competing types, aliases and managed fields.
            if not re.fullmatch(r'\w+', kind) or re.search(r'\busing\s+@?' + kind + r'\s*=', source):
                return None
            if len(re.findall(r'\b(?:class|struct|interface|enum|record)\s+@?' + kind + r'\b', source)) != 1:
                return None
            try:
                owner = declared(source, 'Duel')
                pattern = r'[;}]\s*private\s+readonly\s+struct\s+' + kind + r'\b'
                declaration = re.search(pattern, owner)
                if not declaration or len(open_scopes(owner[:declaration.start()])) != 1:
                    return None
                body = limits.block(owner, pattern, kind)
                return record_bytes(body, {'int', 'long'}, read_only=True)
            except ValueError:
                return None

        def pair_alias(prefix, name):
            # A clock bound may be stored once and also used in arithmetic
            # before the allocation. Prove the local's binding and that every
            # intervening use is an arithmetic read within its own block.
            name = re.escape(name)
            for binding in re.finditer(r'\b(?:int|var)\s+@?' + name +
                                       r'\s*=\s*(@?\w+)\s*;', prefix):
                rest = prefix[binding.end():]
                if len(open_scopes(rest)) != 1 or re.search(r'#|\b(?:for|foreach|while|do|goto)\b', rest):
                    continue
                reads = r'(?<!\+)[+*]\s*@?\b' + name + r'\b\s*(?!\+\+|--)(?=[;+*/%\-)])'
                if not re.search(r'\b' + name + r'\b', re.sub(reads, '', rest)):
                    return binding[1].lstrip('@')
            return None

        def pair_in_loop(scopes):
            # Stack allocations belong to the nearest callable body. A
            # local function gets its own frame even when declared in a
            # loop. Match balanced headers so a previous for statement
            # cannot consume the parameters of a following function.
            headers = re.compile(r'\b(?:(for|foreach|while)\s*\(|(do)\b|'
                                 r'(?:void|bool|int|long|float|double)\s+@?\w+\s*\()')
            for level, scope in enumerate(reversed(scopes)):
                for header in reversed(list(headers.finditer(scope))):
                    end = header.end()
                    if not header[2]:
                        depth, separates_for_initializer = 1, False
                        for token in re.finditer(r'[();]', scope[end:]):
                            depth += (token[0] == '(') - (token[0] == ')')
                            if token[0] == ';' and depth == 1:
                                separates_for_initializer = True
                            if depth == 0:
                                end += token.end()
                                break
                        if depth:
                            if header[1] == 'while' or (header[1] == 'for' and separates_for_initializer):
                                return True
                            continue
                    tail = scope[end:]
                    if header[1] or header[2]:
                        if ';' not in tail:
                            return True
                    elif level and not tail.strip():
                        return False
            return False

        def pair_extent(source, start, count, max_pairs):
            # The caller accounts for both coordinates. A count must resolve
            # to a visible constant or a fixed rule on the simulation clock.
            # A mutable call argument cannot establish an allocation bound.
            base = re.fullmatch(r'(\w+)(?:\+\d+)?', count)
            if not base:
                return False
            name = base[1]
            provider = pair_alias(source[:start], name) or name
            # A declaration compiled out of this configuration cannot
            # prove an array size. Reject conditional definitions.
            depth = 0
            names = r'(?:' + re.escape(name) + '|' + re.escape(provider) + ')'
            for token in re.finditer(r'(?m)^\s*#\s*(if|endif)\b|\b(?:int|var)\s+@?' + names + r'\b', source):
                if token[1]:
                    depth += 1 if token[1] == 'if' else -1
                elif depth:
                    return False
            scopes = open_scopes(source[:start], keep_parenthesized=True)
            if pair_in_loop(scopes):
                return False
            if count.isdecimal():
                return 0 < int(count) <= max_pairs
            visible = ' '.join(scopes)
            if re.search(r'\bvar\s*\([^;=]*\b' + names + r'\b[^;=]*\)\s*=', visible):
                return False
            constant = r'\bconst\s+int\s+@?' + name + r'\s*=\s*(\d+)\s*;'
            local = re.findall(constant, visible)
            try:
                if len(local) == 1:
                    bindings = re.sub(constant, '', visible)
                    if re.search(r'\b(?!return\b|throw\b|case\b)\w+\s+@?' + name +
                                 r'\b(?=\s*[=,;)])', bindings):
                        return False
                    return 0 < limits.integer(count, {name: int(local[0])}, name) <= max_pairs
                if (re.search(r'\bMath\b(?!\s*\.)|\b(?:var|int)\s+@?Rate\b', source) or
                        re.search(r'\b\w+\s+@?' + provider + r'\b(?!\s*=>)', visible)):
                    return False
                property_expression = limits.one(
                    declared(source, 'Duel'), r'\bprivate\s+static\s+int\s+@?' + provider + r'\s*=>\s*([^;]+);', provider)
                rate = limits.constants(declared(duel, 'Duel'))['Rate']
                ticks = limits.integer(rate, {}, 'Duel.Rate')
                extent = limits.integer(''.join(property_expression.split()), {'Rate': ticks}, name)
                return 0 < limits.integer(count, {name: extent}, name) <= max_pairs
            except (IndexError, KeyError, ValueError):
                return False

        def two_sensors(prefix, count):
            # The service and shop append one (x, y, radius) each. A
            # mutable actor count would put the roster back on the stack.
            size = re.fullmatch(r'2\*(\w+)', count)
            if not size:
                return False
            name = size[1]
            scope = open_scopes(prefix)[-1]
            binding = re.search(r'\bint\s+([^;]*,\s*)?' + name + r'\s*=\s*game\.SeatCount\s*;', scope)
            return binding and not re.search(r'\b(?:ref|out|in)\s+' + name + r'\b|(?:\+\+|--)\s*\b'
                                             + name + r'\b|\b' + name + r'\s*(?:[-+*/%|&^]?=(?!=)|\+\+|--)',
                                             scope[binding.end():])

        def bounded_local(prefix, name, provider):
            block = re.split('[{}]', code(prefix))[-1]
            declaration = re.search(r'\b(?:var|int)\s+' + name + r'\s*=\s*' + provider + r'\s*;', block)
            if not declaration:
                return False
            # The only intervening read is a span length by value. Reject
            # other uses rather than trying to recognize every possible write.
            rest = block[declaration.end():]
            if name == 'seats':
                rest = re.sub(r'\.Slice\(\s*0\s*,\s*seats\s*\)', '', rest)
            return not re.search(r'\b' + name + r'\b', rest)

        # Resolve the count at the namespace root. An unqualified type
        # name can bind to a member, parameter or alias at the use site.
        surface_size = 'global::Crossing.RidgeSurfaceSearch.Spokes'
        sector_count = 'global::Crossing.ForestCue.Sectors'

        def fixed_sectors(source, caller):
            # Three eight-way passive roses and one sixteen-way active
            # return. Revisit the 40-int stack row if the encoding changes.
            return (caller == 'RidgeRules.cs' and
                    len(re.findall(r'\b(?:class|struct|interface|enum|record)\s+@?ForestCue\b', source)) == 1 and
                    re.search(r'\benum\s+ForestCueKind\s*:\s*byte\s*\{\s*Engine\s*,\s*Cutting\s*,\s*Scan\s*,\s*Return\s*\}'
                              r'\s*public\s+readonly\s+struct\s+ForestCue\s*\{', source) and
                    'privateconstintCoarse=8,Fine=Coarse*2,Focus=(int)ForestCueKind.Return*Coarse;'
                    'internalconstintSectors=Focus+Fine;' in ''.join(source.split()))

        def fixed_surface(source, start, caller):
            if caller != 'RidgeFiring.cs':
                return False
            # A namesake in another namespace must not certify this bound.
            owners = re.findall(r'\b(?:class|struct|interface|enum|record)\s+@?RidgeSurfaceSearch\b', source)
            field = re.search(r'\binternal\s+ref\s+struct\s+RidgeSurfaceSearch\s*\{\s*'
                              r'internal\s+const\s+int\s+Spokes\s*=\s*([0-9]+)\s*;', source)
            # A completed path guard can precede the allocation. An open
            # nested scope, a loop or a second stack allocation cannot.
            block = re.search(r'\bprivate\s+void\s+ApproachSurface\s*\([^{};]*\)\s*\{'
                              r'((?:[^{}#]|\{[^{}#]*\})*)\Z', source[:start])
            return (len(owners) == 1 and field and 0 < int(field[1]) <= 16 and block and
                    not re.search(r'\b(?:for|foreach|while|do|stackalloc)\b', block[1]))

        graph_cells = 32  # 512 bytes / four Int32 entries per graph cell.

        def unsafe(source, owner=battlefield, *, caller='RidgeFiring.cs', layout_source=layout):
            if 'stackalloc' not in source:
                return
            source = code(source)
            for match in re.finditer(r'\bstackalloc\b\s*([^;{]+?)\[([^;{]*?)\]', source):
                kind, count = (''.join(part.split()) for part in match.groups())
                # Two ints and two doubles per spoke, at most 384 payload
                # bytes. A literal substitution must also pass this guard.
                unnamed = re.sub(r'\b(int|double)\s+@?\w+', r'\1', match[1])
                if ''.join(unnamed.split()) == '(int,int,double,double)':
                    if count != surface_size or not fixed_surface(source, match.start(), caller):
                        yield match.group()
                    continue
                # Two ints per trail cell (256 bytes), or at most four ints
                # per graph cell (512 bytes) even on a large traffic retry.
                if (kind == '(int,int)' and count == 'SmallGraph' and caller == 'RidgeTraversal.cs'
                        and not re.search(r'\b\w+\s+@?SmallGraph\b', source)
                        and fixed_member(owner, 'Battlefield', count, graph_cells)):
                    continue
                # Apply the same 512-byte pair budget to literals, named
                # tuples and local constants. A literal may not bypass a
                # narrower contract by taking the byte-mask path.
                pair = ''.join(unnamed.split())
                if pair in ('(int,int)', '(double,double)'):
                    pair_bytes = 2 * limits.SIZE['int'] if pair == '(int,int)' else 2 * 8
                    if not pair_extent(source, match.start(), count, 512 // pair_bytes):
                        yield match.group()
                    continue
                if count.isdecimal():
                    # Keep the dedicated consumer checks for the native
                    # three-block window witness and the renderer quad.
                    word = limits.SIZE['int']
                    payload = 4 * graph_cells * word  # the fixed graph's 512 bytes
                    sizes = {'bool': 1, 'byte': 1, 'int': word, 'uint': word,
                             'long': 2 * word, 'ulong': 2 * word,
                             '(int,int,int)': 3 * word, '(double,double)': 4 * word}
                    if (caller, kind, count) in {('RidgeCandidateKernel.cs', 'WindowBlock', '3'),
                                                 ('RidgeTraceBatch.cs', 'Vertex', '4'),
                                                 ('RidgeCollectors.cs', 'T', '1')}:
                        continue
                    size = sizes.get(''.join(unnamed.split()))
                    if size is None or not 0 < int(count) <= 256 or int(count) * size > payload:
                        yield match.group()
                    continue
                if kind == 'byte' and (count == 'ChangeHeader' or primitive_record(source, count)):
                    continue
                # The native bounds probe intentionally skips one full
                # word. Both slices have a fixed bit width.
                if kind == 'int' and count == '2*Width' and (
                        'public const int Width=sizeof(uint)*8;' in source and
                        'public sealed class RidgeCandidateKernel' in source):
                    continue
                # Exactly one stamp per bit of a 64-bit membership word.
                if kind == '(long,int,long)' and count == 'Width' and (
                        'const int Width=PublicationWidth;' in source and
                        'const int PublicationWidth=sizeof(ulong)*8;' in source):
                    continue
                if (kind == '(int,int,int)' and caller == 'RidgeAuthority.cs'
                        and fixed_member(capacity, 'RidgeCapacity', 'Participants', 8)
                        and two_sensors(source[:match.start()], count)):
                    continue
                if (kind == 'RidgeCapacity.SeatClaims' and caller == 'DuelLink.cs'
                        and count == 'RidgeCapacity.Participants'
                        and not re.search(r'\bRidgeCapacity\b(?!\s*\.)', source)
                        and fixed_member(capacity, 'RidgeCapacity', 'Participants', 8)
                        and claim_bytes(capacity) == 6 * limits.SIZE['int']):
                    continue
                if (kind in {'int', 'long'} and count == 'RidgeCapacity.Participants'
                        and not re.search(r'\bRidgeCapacity\b(?!\s*\.)', source)
                        and fixed_member(capacity, 'RidgeCapacity', 'Participants', 8)):
                    continue
                # A fixed participant record uses at most 192 stack bytes,
                # independent of the live roster or the chosen pickup.
                if (count == 'RidgeCapacity.Participants'
                        and not re.search(r'\bRidgeCapacity\b(?!\s*\.)', source)
                        and fixed_member(capacity, 'RidgeCapacity', 'Participants', 8)
                        and len(open_scopes(source[:match.start()])) == 4):
                    width = seat_record_bytes(source, kind)
                    if width is not None and 0 < width <= 24:
                        continue
                # A pickup retries at most five physical berths. Check the
                # layout declaration independently of the name of the span.
                if kind == 'bool':
                    slots = re.fullmatch(r'(global::Crossing\.)?RidgeLayout\.(\w+)', count)
                    if slots and (slots[1] or not re.search(r'\bRidgeLayout\b(?!\s*\.)', source)):
                        if (bounded_pads(layout_source) if slots[2] == 'PadCount'
                                else fixed_member(layout_source, 'RidgeLayout', slots[2], 5)):
                            continue
                # Battlefield's closed-end searches have fixed local budgets.
                if (caller == 'Battlefield.cs' and kind == 'int' and re.fullmatch(r'\w+', count)
                        and len(re.findall(r'\b\w+\s+@?SmallGraph\b', source)) == 1
                        and not re.search(r'\bMath\b(?!\s*\.)', source)
                        and fixed_member(source, 'Battlefield', 'SmallGraph', graph_cells)
                        and bounded_local(source[:match.start()], count,
                            r'[^;{}?:]+\?\s*(?:System\.)?Math\s*\.\s*Min\s*\(\s*4\s*\*\s*SmallGraph\s*,'
                            r'\s*\w+\s*\.\s*Length\s*/\s*SmallGraph\s*\)\s*:\s*8')):
                    continue
                # All possible byte keys, one byte per entry.
                if kind in {'bool', 'byte'} and count == 'byte.MaxValue+1':
                    continue
                if kind == 'int' and count == sector_count and fixed_sectors(source, caller):
                    continue
                if kind == 'int' and count == 'Battlefield.SharedDestination.Recent' and fixed_starts(owner):
                    continue
                # SeatCount comes from the validated participant roster.
                if kind == 'ulong' and count == 'seats' and bounded_local(source[:match.start()], 'seats', r'game\.SeatCount'):
                    continue
                yield match.group()

        for sample in ('int[FreePlacement ? roster.Length : 0]', 'int[2*Width]', '(long,int,long)[Width]', '(double,double)[count]', 'Group[contacts.Length]', 'int[assigned.Count]', 'bool[graph.Length]',
                       'int[seats]', 'int[v.SeatCount]', 'int[game.SeatCount*hulls*2]', 'int[game.SeatCount*units.Count*2]', 'GridLoad[Math.Min(units.Count,RidgeCapacity.Sites)]'):
            self.assertTrue(list(unsafe('stackalloc ' + sample)))
        self.assertEqual([],list(unsafe('stackalloc int[RidgeCapacity.Participants]')))
        for kind, count in [('long', 'RidgeCapacity.Participants'), ('bool', 'RidgeLayout.PadCount')]:
            self.assertEqual([], list(unsafe(f'stackalloc {kind}[{count}]')))
            self.assertTrue(list(unsafe(f'stackalloc {kind}[{count}*actors.Length]')))
        # Exercise the real preview and transitive pad dependencies. The
        # previous name-only rule accepted a 50,000-entry preview row.
        preview = (core.parent/'Client/RidgeSelection.cs').read_text()
        self.assertFalse(list(unsafe(preview, caller='RidgeSelection.cs')))
        for field in ('PadCount',):
            oversized, changes = re.subn(r'\b' + field + r'\s*=\s*[^,;]+', field + '=50000', layout)
            self.assertEqual(changes, 1)
            self.assertTrue(list(unsafe(preview, caller='RidgeSelection.cs', layout_source=oversized)), field)
        enlarged, changes = re.subn(r'\bMaxHomelands\s*=\s*[^,;]+', 'MaxHomelands=50000', board)
        self.assertEqual(changes, 1)
        self.assertFalse(bounded_pads(layout, regions=enlarged))
        eyes = 'int seats=game.SeatCount; stackalloc (int,int,int)[2*seats]'
        self.assertFalse(list(unsafe(eyes, caller='RidgeAuthority.cs')))
        for bad in (eyes.replace('game.SeatCount', 'units.Count'), eyes.replace('2*', '3*'),
                    eyes.replace('stackalloc', 'seats++; stackalloc')):
            self.assertTrue(list(unsafe(bad, caller='RidgeAuthority.cs')), bad)
        claims = 'stackalloc RidgeCapacity.SeatClaims[RidgeCapacity.Participants]'
        self.assertFalse(list(unsafe(claims, caller='DuelLink.cs')))
        self.assertTrue(list(unsafe(claims.replace('Participants', 'Mobile'), caller='DuelLink.cs')))
        self.assertNotEqual(6 * limits.SIZE['int'], claim_bytes(capacity.replace('struct SeatClaims',
                            'struct SeatClaims { internal int extra; } struct Other')))
        # Exercise real-looking bindings, including previously allowed
        # allocations whose size was correctly derived from the survey.
        surveyed_words = ('class MatchStream { PassageSet Read(int slots, PassageSet layer) { '
                          'int width = PassageSet.WordCount(slots); stackalloc ulong[width]; } }')
        surveyed_crossings = ('namespace Crossing { partial class RidgeMap { '
                              'const int CrossingHeadings=3; '
                              'public const int MaxPassages=CrossingHeadings*1148*545; private TidalSpan[] spans; '
                              'public int SpanCount=>Survey.spans.Length; '
                              'void Fit() { stackalloc int[SpanCount]; } } }')
        surveyed_ends = ('class Layers { RidgeMap Survey { get; } void Read() { '
                         'var map=Survey; stackalloc int[map.DeckSiteCount]; } }')
        surveyed_report = ('class Reader { void Read(DuelView view) { '
                           'view.Passages=new RidgePassage[view.Layout.SpanCount]; '
                           'stackalloc int[view.Passages.Length]; } }')
        for caller, sample in (
                ('RidgeCrossings.cs', surveyed_crossings),
                ('RidgeEngineering.cs', 'stackalloc int[layout.SpanCount];'),
                ('MatchTerrain.cs', surveyed_ends), ('DuelLink.cs', surveyed_report),
                ('MatchStream.cs', surveyed_words)):
            self.assertTrue(list(unsafe(sample, caller=caller)), caller)
        # An unrelated fixed, small local buffer still passes the same scan.
        bounded_words = surveyed_words.replace('stackalloc ulong[width]', 'stackalloc ulong[8]')
        self.assertFalse(list(unsafe(bounded_words, caller='MatchStream.cs')))
        flags = 'Span<bool> visited = stackalloc bool[RidgeLayout.SlotCount]; visited.Clear();'
        fields = 'namespace Crossing { class RidgeLayout { public const int SlotCount = 5; } }'
        self.assertEqual([], list(unsafe(flags, layout_source=fields)))
        renamed = flags.replace('RidgeLayout.SlotCount', 'global::Crossing.RidgeLayout /* fixed */ . Bays')
        self.assertEqual([], list(unsafe(renamed, layout_source=fields.replace('SlotCount', 'Bays'))))
        self.assertTrue(list(unsafe(flags, layout_source=fields.replace('Crossing', 'Other'))))
        disabled = fields.replace('public', '\n#if false\npublic').replace('5;', '5;\n#endif\n')
        self.assertTrue(list(unsafe(flags, layout_source=disabled)))
        for expression in ('units.Count', 'RidgeLayout.SlotCount * actors.Length', 'RidgeLayout.Unknown',
                           'Unknown()', 'RidgeCapacity.Sites', 'SlotCount', '50000'):
            bad = flags.replace('visited', 'other').replace('RidgeLayout.SlotCount', expression)
            self.assertTrue(list(unsafe(flags + bad, layout_source=fields)), expression)
        self.assertTrue(list(unsafe('var RidgeLayout = other; ' + flags, layout_source=fields)))
        for value in ('units.Count', 'Unknown', '50000', '0', '5 + actors.Length'):
            changed = fields.replace('5;', value + '; /* SlotCount = 5 */')
            self.assertTrue(list(unsafe(flags, layout_source=changed)), value)
        trail = 'stackalloc (int,int)[SmallGraph]'
        graph = 'namespace Crossing; class Battlefield { internal const int SmallGraph = 32; '
        retry = 'int n = large ? Math.Min(4 * SmallGraph, turns.Length / SmallGraph) : 8; stackalloc int[n]'
        self.assertEqual([], list(unsafe(trail, caller='RidgeTraversal.cs')))
        self.assertEqual([], list(unsafe(graph + retry, caller='Battlefield.cs')))
        for value in ('33', 'units.Count', 'Unknown'):
            changed = graph.replace('32', value)
            self.assertTrue(list(unsafe(trail, changed, caller='RidgeTraversal.cs')))
            self.assertTrue(list(unsafe(changed + retry, caller='Battlefield.cs')))
        for bad in (retry.replace('Min', 'Max'), retry.replace('4 *', '5 *'), retry.replace('8;', 'units.Count;'),
                    retry.replace('stackalloc', 'n = units.Count; stackalloc'), 'stackalloc int[n]',
                    'int SmallGraph = units.Count; ' + retry, 'var Math = other; ' + retry):
            self.assertTrue(list(unsafe(graph + bad, caller='Battlefield.cs')), bad)
        for kind in ('byte', 'bool'):
            self.assertEqual([], list(unsafe(f'stackalloc {kind}[byte.MaxValue + 1]')))
            self.assertTrue(list(unsafe(f'stackalloc {kind}[byte.MaxValue + count]')))
        # CandidateGrid.Words is computed from the active roster. Neither
        # null propagation nor a known factory makes that a fixed size.
        for factory, name in (('PositionCandidates()', 'cells'), ('PositionCandidates()', 'grid'),
                              ('PrepareSensors(redirect:true)', 'sensors')):
            for size in (f'{name}.Words', f'{name}?.Words ?? 0'):
                self.assertTrue(list(unsafe(f'var {name}={factory}; stackalloc uint[{size}]')))
        decl, allocation, name = 'int seats=game.SeatCount;', 'stackalloc ulong[seats]', 'seats'
        self.assertEqual([], list(unsafe(decl + allocation)))
        for prefix in ('', 'var '+name+'=units.Count;', decl+name+'=other;', decl+'Change(ref '+name+');',
                       '/* '+decl+' */', '{ '+decl+' }', decl+name+' /* edit */ = other;',
                       decl+'('+name+', other) = replacement;'):
            self.assertTrue(list(unsafe(prefix + allocation)))
        field = 'internal ref struct RidgeSurfaceSearch { internal const int Spokes=16; }'
        method = 'private void ApproachSurface() { '
        ray = f'stackalloc (int,int,double,double)[{surface_size}]'
        named = f'stackalloc (int X,int Y,double DX,double DY)[{surface_size}]'
        for valid in (ray, named, ray.replace(' ', ''), ray.replace(' ', '/* rays */')):
            self.assertEqual([], list(unsafe(field + method + valid)), valid)
        # Exercise the real allocation, including both ways to redirect
        # its original unqualified count to a roster-sized expression.
        cue = (core/'RidgeRules.cs').read_text()
        self.assertEqual(1, code(cue).count(sector_count))
        self.assertFalse(list(unsafe(cue, caller='RidgeRules.cs')))
        pickup = 'stackalloc PickupYard[RidgeCapacity.Participants]'
        self.assertEqual(2, code(cue).count(pickup))
        self.assertEqual(24, seat_record_bytes(cue, 'PickupYard'))
        renamed_pickup = cue.replace('PickupYard', 'FrontageYard')
        self.assertFalse(list(unsafe(renamed_pickup, caller='RidgeRules.cs')))
        for bad in (
                cue.replace(pickup, 'stackalloc PickupYard[256]'),
                cue.replace(pickup, 'stackalloc PickupYard[units.Count]'),
                cue.replace(pickup, 'stackalloc PickupYard[RidgeCapacity.Mobile]'),
                cue.replace(pickup, 'stackalloc PickupYard[RidgeCapacity.Participants*actors.Length]'),
                cue.replace('internal readonly long Distance;', 'internal readonly long Distance,Extra;'),
                cue.replace('internal readonly long Distance;', 'internal readonly Unit Distance;'),
                cue.replace('internal readonly long Distance;',
                            'internal readonly long Distance; internal readonly long Extra = ((Func<long>)(()=>1))();'),
                cue.replace('private readonly struct PickupYard',
                            '[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential,Size=1024)]'
                            'private readonly struct PickupYard')):
            self.assertNotEqual(cue, bad)
            self.assertEqual(2, len(list(unsafe(bad, caller='RidgeRules.cs'))))
        for malformed in (cue.replace('Coarse=8', 'Coarse=80'), cue.replace('Scan, Return', 'Scan, Other, Return'),
                          cue.replace(sector_count, 'ForestCue.Sectors'), cue.replace(sector_count, 'units.Count')):
            self.assertNotEqual(cue, malformed)
            self.assertTrue(list(unsafe(malformed, caller='RidgeRules.cs')))
        self.assertTrue(list(unsafe(cue, caller='Other.cs')))
        escort = (core/'RidgeEscort.cs').read_text()
        self.assertFalse(list(unsafe(escort, caller='RidgeEscort.cs')))
        self.assertFalse(list(unsafe(escort.replace('interval', 'period'), caller='RidgeEscort.cs')))
        self.assertFalse(list(unsafe(escort.replace('[interval]', '[EscortInterval]'), caller='RidgeEscort.cs')))
        for pair, maximum in (('(int,int)', 64), ('(int X, int Y)', 64),
                              ('(double,double)', 32), ('(double X, double Y)', 32)):
            for extent in (1, 32, 33, 64, 65, 256):
                sample = f'stackalloc {pair}[{extent}]'
                self.assertEqual(bool(list(unsafe(sample))), extent > maximum, sample)
            self.assertTrue(list(unsafe(f'stackalloc {pair}[units.Count]')))
        self.assertTrue(list(unsafe('stackalloc Stride[6]')))
        for changed in (
                escort.replace('const int directions=32;', 'const int directions=64;'),
                escort.replace('const int directions=32;', '\n#if NEVER\nconst int directions=32;\n#endif\n'),
                escort.replace('const int directions=32;', 'int directions=units.Count;'),
                escort.replace('[interval]', '[units.Count]'),
                escort.replace('int interval = EscortInterval;', 'int interval = units.Count;'),
                escort.replace('int interval = EscortInterval;', 'int interval = EscortInterval; interval++;'),
                escort.replace('int interval = EscortInterval;', 'int interval = EscortInterval; ++interval;'),
                escort.replace('int interval = EscortInterval;', 'int interval = EscortInterval; Change(ref interval);'),
                escort.replace('int interval = EscortInterval;', 'int interval = EscortInterval; (interval, x) = Next();'),
                escort.replace('int interval = EscortInterval;', 'int interval = EscortInterval; x += interval++;'),
                escort.replace('int interval = EscortInterval;', '\n#if NEVER\nint interval = EscortInterval;\n#endif\n'),
                escort.replace('Span<(double X,double Y)> previewStrides=stackalloc (double,double)[interval];',
                               'for (int i = 0; i < units.Count; i++) Use(stackalloc (double,double)[interval]);'),
                escort.replace('Rate / 5', 'Rate * 5'),
                escort.replace('Rate / 5', 'units.Count')):
            self.assertNotEqual(escort, changed)
            self.assertTrue(list(unsafe(changed, caller='RidgeEscort.cs')))
        ledger = (core/'RidgeFlightLedger.cs').read_text()
        self.assertEqual([], list(unsafe(ledger, caller='RidgeFlightLedger.cs')))
        allocation = 'Span<(double X,double Y)> first=stackalloc (double,double)[8];'
        for replacement in ('while(More()) { ' + allocation + ' }',
                            'while(More()) Use(stackalloc (double,double)[8]);',
                            'while(More(stackalloc (double,double)[8])) Step();',
                            'for(int i=0; More(stackalloc (double,double)[8]); i++) Step();',
                            'for(int i=0; More(); Use(stackalloc (double,double)[8])) Step();',
                            'while(More(new Options { Limit = 1 })) Use(stackalloc (double,double)[8]);',
                            'while(More(() => { return true; })) Use(stackalloc (double,double)[8]);',
                            allocation.replace('[8]', '[units.Count]'),
                            allocation.replace('[8]', '[33]')):
            self.assertIn(allocation, ledger)
            self.assertEqual(1, len(list(unsafe(ledger.replace(allocation, replacement),
                                                caller='RidgeFlightLedger.cs'))))
        inside_loop = ('void Outer() { while (More()) { bool Clip(int x) { '
                       + allocation + ' return true; } Use(Clip(0)); } }')
        self.assertEqual([], list(unsafe(inside_loop)))
        self.assertEqual(1, len(list(unsafe(inside_loop.replace(allocation, 'while(More()) { ' + allocation + ' }')))))
        for condition in ('More(new Options { Limit = 1 })', 'More(() => { return true; })'):
            self.assertEqual([], list(unsafe('void Outer() { while (' + condition +
                                              ') Step(); ' + allocation + ' }')))
        local_extent = allocation.replace('[8]', '[strides]')
        self.assertEqual([], list(unsafe('void F() { const int strides=8; ' + local_extent + ' }')))
        self.assertEqual(1, len(list(unsafe('class C { const int strides=8; void F(int strides) { ' +
                                            local_extent + ' } }'))))
        self.assertEqual(1, len(list(unsafe('class C { const int strides=8; void F() { '
                                            'var (strides, other) = Bounds(); ' + local_extent + ' } }'))))
        self.assertEqual([], list(unsafe('void F() { const int strides=8; var (left, right) = Bounds(); ' +
                                         local_extent + ' }')))
        self.assertEqual([], list(unsafe('for(Use(stackalloc (double,double)[8]); More(); Step()) Work();')))
        self.assertFalse(list(unsafe(field + method + 'if(test){return;}' + ray)))
        self.assertTrue(list(unsafe(field + method + 'while(more){step();}' + ray)))
        actual = (core/'RidgeFiring.cs').read_text()
        self.assertEqual(1, code(actual).count(surface_size))
        decoy = 'namespace Auxiliary { ' + field + ' }\n'
        oversized = actual.replace('Spokes=16;', 'Spokes=17000;')
        self.assertTrue(list(unsafe(oversized.replace('namespace Crossing', decoy + 'namespace Crossing'))))
        unqualified = actual.replace(surface_size, 'RidgeSurfaceSearch.Spokes')
        shadow = ('private sealed class Bounds { internal int Spokes; } '
                  'private Bounds RidgeSurfaceSearch => new Bounds { Spokes=units.Count }; ')
        for changed in ('using @RidgeSurfaceSearch=Other;\n' + unqualified,
                        unqualified.replace('private void ApproachSurface', shadow + 'private void ApproachSurface')):
            self.assertTrue(list(unsafe(changed)))
        self.assertTrue(list(unsafe(field + method + ray, caller='Other.cs')))
        for bad in (field.replace('16', '17') + method + ray, field.replace('16', '0') + method + ray,
                    field.replace('16', 'units.Count') + method + ray, '/*' + field + '*/' + method + ray,
                    field + method + 'while(more){' + ray, field + method + ray.replace('global::Crossing.', ''),
                    field + method + ray + ';' + ray, field + method + ray.replace(surface_size, '17'),
                    field + method + ray.replace(surface_size, 'units.Count'),
                    field + method + 'stackalloc(int,int,double,double)[units.Count]',
                    field + method + 'stackalloc/* rays */(int,int,double,double)[units.Count]',
                    field + method + named.replace(surface_size, '17'),
                    field + method + ray.replace('double', 'long')):
            self.assertTrue(list(unsafe(bad)), bad)
        starts = 'stackalloc int[Battlefield.SharedDestination.Recent]'
        self.assertEqual([], list(unsafe(starts)))
        for size in ('units.Count', '1024'):
            self.assertTrue(list(unsafe(starts, 'class SharedDestination {\ninternal const int Recent='+size+';\n}')))
        record = 'private const int Row = {};\nstackalloc byte[Row]'
        self.assertEqual([], list(unsafe(record.format('sizeof(long) + 2 * sizeof(int)'))))
        for size in ('units.Count', 'Words', 'sites * sizeof(int)', '17 * sizeof(int)'):
            self.assertTrue(list(unsafe(record.format(size))))
        for directory in ('Core', 'Client', 'Link'):
            for path in (scale.ROOT / 'Crossing/Assets' / directory).rglob('*.cs'):
                with self.subTest(source=path):
                    self.assertEqual([], list(unsafe(path.read_text(), caller=path.name)), str(path))


class ScaleEdits(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.path = self.root / scale.SOURCE.relative_to(scale.ROOT)
        self.sheet = self.root / "original.csv"
        self.files = [self.path] + [self.root / name for name in scale.CONSUMERS]
        for path in self.files + [self.root / name for name in (*limits.SOURCES, limits.GRAPH)]:
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes((scale.ROOT / path.relative_to(self.root)).read_bytes())
        self.before = self.contents()
        self.doc = scale.decode(self.path.read_bytes())
        self.rows = scale.records(self.doc)

    def contents(self):
        return {p: p.read_bytes() if p.exists() else None for p in self.files}

    def invoke(self, *args):
        with contextlib.redirect_stdout(io.StringIO()) as out:
            scale.main(list(args), self.path)
            return out.getvalue()

    def refused(self, *args):
        before = self.contents()
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as stopped:
            self.invoke(*args)
        self.assertEqual(2, stopped.exception.code)
        self.assertEqual(before, self.contents())

    def affected(self):
        return {str(p.relative_to(self.root)) for p, v in self.contents().items()
                if p != self.path and v != self.before[p]}

    def kit_coverage(self, designs):
        self.assertEqual(set(KITS), {r["key"] for r in designs if r["hull"] is None})
        for key, kit in KITS.items():
            path = VALLEY / ("Assemblies" if key == "MarketRow" else "Kits") / (kit + ".prefab")
            self.assertTrue(path.is_file(), f"{key} missing native witness {kit}")
            self.assertTrue(Path(str(path)+".meta").is_file(), key)

    def test_catalogue_matches_roster_and_kits(self):
        # The adapter checks every (Side,Hull) against RidgeDesigns.Supports,
        # including unavailable roles. A fixed row count cannot find swaps.
        measurements = json.loads(self.invoke("atlas"))
        self.kit_coverage(measurements["designs"])
        self.assertEqual(list(self.rows), [r["key"] for r in measurements["designs"]])
        for r in measurements["designs"]:
            source = self.rows[r["key"]]
            self.assertEqual((source["side"], source["hull"], source["native"], source["size"]),
                             (r["side"], r["hull"], r["native"], r["mm"]))
        for name in ("CutwaterGun", "SundogGun"):
            body = (VALLEY / "Kits" / (name + ".prefab")).read_text()
            self.assertIn("  m_Name: Muzzle\n", body)
        archived = json.loads((scale.GENERATOR.parent / "Atlas/retired-figures.json").read_bytes())
        for key in archived["kits"]:
            self.assertNotIn(key, self.rows)
            self.refused("resize", key, "--by", "1.2", "--apply")
        for extra in (True, False):
            doc = scale.decode(self.path.read_bytes())
            if extra:
                doc["designs"].append(dict(self.rows["Fir"], key="NewFir"))
            else:
                doc["designs"] = [d for d in doc["designs"] if d["key"] != "Fir"]
            with self.assertRaises(AssertionError):
                self.kit_coverage(doc["designs"])
        for extra in (True, False):
            doc = scale.decode(self.path.read_bytes())
            if extra:
                row = next(d for d in doc["designs"] if d["key"] == "FS-Thimble")
                doc["designs"].append(dict(row, key="CU-Thimble", side="Custodians"))
            else:
                doc["designs"] = [d for d in doc["designs"] if d["key"] != "CU-Worker"]
            with self.assertRaisesRegex(ValueError, "roster disagree"):
                scale.resolve(doc, {})

    def test_one_batch_all_axes_and_derived_reads(self):
        changes = [{key: tuple(n + 17 if i == axis else None for i, n in enumerate(scale.dimensions(row)))
                    for key, row in self.rows.items()} for axis in range(3)]
        before, *cases = scale.resolve_batch([(self.doc, edits) for edits in [{}, *changes]])
        for axis, case in enumerate(cases):
            self.assertNotEqual(before["physical"], case["physical"])
            for original, actual in zip(before["designs"], case["designs"], strict=True):
                expected = original["mm"].copy()
                expected[axis] += 17
                self.assertEqual(original["key"], actual["key"])
                self.assertEqual(original["native"], actual["native"])
                self.assertEqual(expected, actual["mm"])
                self.assertEqual([(v + 1) // 2 for v in expected[:2]], actual["half"])
                self.assertGreater(actual["sweep"], 0)
                if axis == 2:
                    self.assertEqual(original["shared"], actual["shared"])
                for n, native, factor in zip(expected, actual["native"], actual["scale"]):
                    self.assertAlmostEqual(n/native, factor, places=5)
            self.assertEqual(before["components"], case["components"])

    def test_round_trip(self):
        listing = self.invoke("list")
        self.sheet.write_text(listing)
        self.assertEqual(list(self.rows), [r["key"] for r in csv.DictReader(io.StringIO(listing))])
        self.invoke("resize", "--all", "--by", "1.07")
        self.assertEqual(self.before, self.contents())
        for factor, compare in (("1.07", self.assertGreater), ("0.90", self.assertLess)):
            self.invoke("resize", "--all", "--by", factor, "--apply")
            self.assertEqual({scale.CORE}, self.affected())
            rows = scale.catalogue(self.path.read_bytes())
            for key, row in self.rows.items():
                self.assertEqual(row["native"], rows[key]["native"])
                for a, b in zip(scale.dimensions(rows[key]), scale.dimensions(row)):
                    compare(a, b)
        self.invoke("import", str(self.sheet), "--apply")
        self.assertEqual(self.before, self.contents())

    def test_pad_and_candidate_revision(self):
        for role in self.doc["foundations"]:
            key = "CU-" + role
            pair = "FS-" + role
            self.sheet.write_text(self.invoke("list"))
            args = ("resize", key, "--width", "12.3455", "--height", "17", "--json")
            preview = json.loads(self.invoke(*args))
            self.assertEqual(set(preview["changed"]), {key, pair})
            receipt = json.loads(self.invoke(*args, "--revision", preview["sourceRevision"], "--apply"))
            self.assertEqual(preview, receipt)
            rows = scale.catalogue(self.path.read_bytes())
            self.assertEqual(12346, rows[pair]["size"][0])
            self.assertEqual(17000, rows[key]["size"][2])
            self.assertEqual(self.rows[pair]["size"][2], rows[pair]["size"][2])
            self.refused(*args, "--revision", receipt["sourceRevision"], "--apply")
            self.invoke("import", str(self.sheet), "--apply")
            self.assertEqual(self.before, self.contents())

    def test_partial_import_and_aggregate(self):
        self.sheet.write_text(",".join(scale.FIELDS) + "\nCU-Heavy,1600,1860,1000\n")
        report = json.loads(self.invoke("import", str(self.sheet), "--apply", "--json"))
        self.assertEqual({"CU-Heavy"}, set(report["changed"]))
        self.assertEqual({"CU-Heavy", "FS-Heavy"}, set(report["sharedReaders"]))
        for width, expected in ((1600, 1350), (1700, 1400), (1450, 1350)):
            self.invoke("resize", "CU-Heavy", "--width", str(width/1000), "--apply")
            rows = json.loads(self.invoke("atlas"))["designs"]
            for row in rows:
                if row["hull"] == "Heavy":
                    self.assertEqual(row["shared"][0], expected)
                if row["key"] == "FS-Heavy":
                    self.assertEqual(row["mm"], self.rows["FS-Heavy"]["size"])

    def test_cosmetic_and_profile_projections(self):
        first = json.loads(self.invoke("atlas"))
        for key in ("CU-Base/gun", "FS-Tower/gun", "Lift-public/entrance"):
            self.invoke("resize", key, "--width", "1.32", "--apply")
            self.assertEqual({scale.PRESENTATION}, self.affected())
            edited = json.loads(self.invoke("atlas"))
            self.assertEqual(first["physical"], edited["physical"])
            self.assertNotEqual(first["presentation"], edited["presentation"])
            self.assertEqual(first["designs"], edited["designs"])
            self.assertEqual([key], [a["key"] for a,b in zip(first["components"], edited["components"]) if a != b])
            self.path.write_bytes(self.before[self.path])
            self.invoke("generate", "--apply")
            self.assertEqual(self.before, self.contents())

    def test_capacity_projections_are_independent(self):
        original = json.loads(self.invoke("atlas"))
        storage = self.root / scale.STORAGE
        # Change each input alone. Account for every byte in the C# projection,
        # including the saved state, command budget and seat report storage.
        for group, key, field, delta in ((None, "initialMobile", "InitialMobile", -1),
                                         (None, "mobile", "Mobile", -1),
                                         ("render", "drawBatch", "RenderDrawBatch", -1),
                                         ("render", "apertures", "RenderApertures", 1)):
            with self.subTest(key=key):
                doc = scale.decode(self.before[self.path])
                cap = doc["capacity"]
                target = cap[group] if group else cap
                old = target[key]
                target[key] += delta
                self.path.write_bytes(scale.encode(doc))
                self.invoke("generate", "--apply")
                outputs = {scale.STORAGE}
                if key == "apertures":
                    outputs.add(scale.APERTURES)
                self.assertEqual(outputs, self.affected())
                line = f"int {field} = {old};".encode()
                self.assertIn(line, self.before[storage])
                self.assertEqual(self.before[storage].replace(line, f"int {field} = {old+delta};".encode()),
                                 storage.read_bytes())
                self.assertIn(f'RIDGE_APERTURES {cap["render"]["apertures"]}\n',
                              (self.root / scale.APERTURES).read_text())
                if group == "render":
                    self.assertEqual(json.loads(self.invoke("atlas")), original)
                self.path.write_bytes(self.before[self.path])
                self.invoke("generate", "--apply")
                self.assertEqual(self.before, self.contents())

    def test_trace_projection_is_scoped_and_atomic(self):
        graph = self.root / limits.GRAPH
        old = graph.read_bytes()
        cap = self.doc["capacity"]
        proof = json.loads(self.invoke("check", "--json"))["limits"]
        cap["wire"]["mobile"] += 1
        new = proof["backlog"] + proof["players"]
        self.path.write_bytes(scale.encode(self.doc))
        self.assertIn(limits.GRAPH, self.invoke("generate"))
        self.assertEqual(old, graph.read_bytes())
        previous = scale.replace
        def fail(path, before, after):
            if path == graph:
                raise OSError("injected graph write failure")
            previous(path, before, after)
        with patch.object(scale, "replace", side_effect=fail):
            self.refused("generate", "--apply")
        self.assertEqual(old, graph.read_bytes())
        self.invoke("generate", "--apply")
        self.assertEqual(limits.trace_graph(old, new), graph.read_bytes())
        self.assertEqual(limits.trace_graph(graph.read_bytes(), proof["backlog"]), old)
        self.assertEqual(json.loads(self.invoke("check", "--json"))["limits"]["backlog"], new)
        good = graph.read_bytes()
        for bad in (old, limits.trace_graph(good, new+1), good+good, b"capacity: 1\\n"):
            graph.write_bytes(bad)
            self.refused("check")
        self.refused("generate", "--apply")
        self.assertEqual(graph.read_bytes(), bad)
        graph.write_bytes(good)
        self.invoke("check")

    def test_early_proof_rejects_consistently_regenerated_bad_budgets(self):
        for channel, key in (("command", "orders"), ("save", "orders"), ("wire", "orders"),
                             ("save", "sites"), ("wire", "sites"), ("render", "sites")):
            with self.subTest(channel=channel, field=key):
                doc = scale.decode(self.before[self.path])
                doc["capacity"][channel][key] = 1
                self.path.write_bytes(scale.encode(doc))
                for k, data in scale.projections(doc).items():
                    (self.root/k).write_bytes(data)
                self.refused("check")
        for path, data in self.before.items():
            path.write_bytes(data)
        self.invoke("check")

    def test_outgoing_queue_checks_complete_admission(self):
        reader = self.root / "Crossing/Assets/Link/DuelOrders.cs"
        source = reader.read_text()
        guard = "count <= RidgeCapacity.Wire.Orders - Count"
        self.assertEqual(source.count(guard), 1)
        self.assertEqual(self.invoke("check"), "Scale projections match.\n")
        for equivalent in ("count + Count <= RidgeCapacity.Wire.Orders",
                           "(RidgeCapacity.Wire.Orders + 1 > Count + count)",
                           "2 * count <= 2 * (RidgeCapacity.Wire.Orders - Count)"):
            with self.subTest(equivalent=equivalent):
                reader.write_text(source.replace(guard, equivalent))
                self.assertEqual(self.invoke("check"), "Scale projections match.\n")
        for bad in ("count <= 1 && " + guard,
                    guard + " && unreadDecisions < 3",
                    guard.replace("<=", "<"),
                    guard + " - 2",
                    guard + " + 1"):
            with self.subTest(bad=bad):
                reader.write_text(source.replace(guard, bad))
                with contextlib.redirect_stderr(io.StringIO()) as error, self.assertRaises(SystemExit) as stopped:
                    self.invoke("check")
                self.assertEqual(stopped.exception.code, 2)
                self.assertIn("DuelOrders.cs outgoing Fits", error.getvalue())

        for original, hostile, width in (
                (guard, "65536 * count <= 65536 * (RidgeCapacity.Wire.Orders - Count)", 32),
                ("Submitted <= long.MaxValue - count", "Submitted + count <= long.MaxValue", 64),
                ("count > 0", "2 * count > 0", 32)):
            with self.subTest(hostile=hostile):
                self.assertEqual(source.count(original), 1)
                reader.write_text(source.replace(original, hostile))
                with contextlib.redirect_stderr(io.StringIO()) as error, self.assertRaises(SystemExit) as stopped:
                    self.invoke("check")
                self.assertEqual(stopped.exception.code, 2)
                self.assertIn(f"arithmetic can overflow signed Int{width}", error.getvalue())

    def test_wreck_storage_readers(self):
        cap = self.doc["capacity"]
        _, proof, _ = limits.inspect(self.root, cap)
        # The ordinary verifier must follow the actual declaration at each
        # endpoint. A shorter sink is still wrong when the owner is unchanged.
        self.assertGreater(proof["historyEntries"], 256)
        for owner, old, changed, reason in (
            ("MatchState", "MatchStream.CollectionBudget,rowBytes", "MatchStream.CollectionBudget-1,rowBytes", "wreck count"),
            ("MatchState", "TransferWrecks(io);", "", "live wreck transfer"),
            ("MatchState", "5*sizeof(int)+sizeof(byte)", "4*sizeof(int)+sizeof(byte)", "wreck row bytes"),
            ("RidgeGrid", "MatchStream.CollectionBudget,2*sizeof(int)", "MatchStream.CollectionBudget,sizeof(int)", "wreck row bytes"),
            ("MatchStream", "count*rowBytes)<=source.Length", "count*rowBytes)<source.Length", "fixed row bytes"),
            ("DuelLink", "w.Write(count);\n            foreach(var item in view.Wrecks)",
             "w.Write((byte)count);\n            foreach(var item in view.Wrecks)", "wreck write width"),
            ("DuelLink", "int count=r.ReadInt32();\n            long available=",
             "int count=r.ReadByte();\n            long available=", "DuelLink"),
            ("DuelLink", "CheckWrecks(v);", "", "wreck admission before publication"),
            ("DuelLink", "!ValidWreckRow(view,wreck)", "false", "wreck row admission"),
            ("DuelLink", "!ValidWreckRow(view,item)", "false", "wreck row admission"),
            ("DuelLink", "WreckRowBytes>DuelTransport.MaxReport", "WreckRowBytes>=DuelTransport.MaxReport",
             "wreck writer bounds"),
            ("DuelLink", "WreckRowBytes>available", "WreckRowBytes>=available", "wreck reader bounds"),
            ("DuelLink", "ReadWrecks(r,v,ids);", "", "live wreck report read"),
            ("DuelLink", "r.BaseStream.Length-r.BaseStream.Position);\n            if(count<0",
             "r.BaseStream.Length);\n            if(count<0", "DuelLink"),
        ):
            with self.subTest(owner=owner, changed=changed):
                path = self.root / "Crossing/Assets" / limits.CS[owner]
                original = path.read_text()
                self.assertEqual(original.count(old), 1)
                try:
                    path.write_text(original.replace(old, changed))
                    with self.assertRaisesRegex(ValueError, reason):
                        limits.inspect(self.root, cap)
                finally:
                    path.write_text(original)
        limits.inspect(self.root, cap)

    def test_private_plan_readers(self):
        cap = self.doc["capacity"]
        for owner, old, changed, reason in (
            ("MatchPlan", "const byte Format=0x10", "const byte Format=0x08", "private plan format"),
            ("MatchPlan", "int count=file.ReadUInt16()", "int count=file.ReadByte()", "MatchPlan"),
            ("MatchPlan", "checked((ushort)rows.Count)", "checked((byte)rows.Count)", "writer widths"),
            ("MatchPlan", "n<=remaining-(count-i-1)", "n<=remaining", "MatchPlan"),
            ("MatchPlan", "if (kept>remaining) return false;", "if (kept>remaining) break;", "MatchPlan"),
            ("RidgePlans", "view.Layout.Scale.Profile.PlanBudget", "int.MaxValue", "live profile merge"),
            ("MatchLibrary", "length = data.ReadInt64()", "length = data.ReadInt32()", "MatchLibrary size"),
            ("MatchLibrary", "writer.Write(body.Length)", "writer.Write((int)body.Length)", "long chain length"),
            ("MatchChain", "RecordedMatch.CheckFileSize(frame.Length);", "", "segment bound"),
            ("MatchChain", "new Frame(reader.ReadInt64()", "new Frame(reader.ReadInt32()", "bounded chain reader"),
        ):
            with self.subTest(owner=owner, changed=changed):
                path = self.root / "Crossing/Assets" / limits.CS[owner]
                original = path.read_text()
                self.assertEqual(original.count(old), 1)
                try:
                    path.write_text(original.replace(old, changed))
                    with self.assertRaisesRegex(ValueError, reason):
                        limits.inspect(self.root, cap)
                finally:
                    path.write_text(original)
        limits.inspect(self.root, cap)

    def test_opening_and_direct_capacity_bindings(self):
        current = self.doc["capacity"]
        # The smallest complete profile must not inherit a larger order floor.
        _, bounds, _ = limits.inspect(self.root, current)
        opening = bounds["openingMobiles"]
        budget = opening * bounds["ordersPerActor"]
        small = dict(current, mobile=opening, initialMobile=opening, command=dict(orders=budget))
        limits.inspect(self.root, small)
        for changes, error in ((dict(command=dict(orders=budget-1)), "command.orders"),
                               (dict(initialMobile=opening-1), "opening")):
            with self.subTest(profile=changes):
                cap = dict(small, **changes)
                with self.assertRaisesRegex(ValueError, error):
                    limits.inspect(self.root, cap)
        path = self.root / "Crossing/Assets/Core/RidgeCapacity.cs"
        original = path.read_text()
        for field in ("Mobile", "RenderApertures", "SaveOrders", "WireMobile"):
            with self.subTest(field=field):
                token = "RidgeCapacityData." + field
                self.assertIn(token, original)
                path.write_text(original.replace(token, token+" - 1"))
                with self.assertRaisesRegex(ValueError, "Capacity contract"):
                    limits.inspect(self.root, current)
        path.write_text(original)
        cells = self.root / "Crossing/Assets/Core/RidgeCandidates.cs"
        bound = cells.read_text()
        for prefix in ('(uint)count<=', 'Math.Min('):
            with self.subTest(reader=prefix):
                token = prefix + 'RidgeCapacity.Contacts'
                self.assertEqual(bound.count(token), 1)
                cells.write_text(bound.replace(token, token + ' - 1'))
                with self.assertRaisesRegex(ValueError, 'RidgeCandidates'):
                    limits.inspect(self.root, current)
        cells.write_text(bound)
        # The tray roster, numeric jobs and instanced columns have different
        # bounds. Losing the last row in any one must fail before import.
        company = self.root / "Crossing/Assets/Client/RidgeCompany.cs"
        full = company.read_text()
        token = 'new RidgeRoles.TrayJobs(this,poses.Length,verify)'
        self.assertEqual(full.count(token), 1)
        company.write_text(full.replace(token, token.replace('poses.Length', 'poses.Length-1')))
        with self.assertRaisesRegex(ValueError, 'RidgeCompany'):
            limits.inspect(self.root, current)
        company.write_text(full)
        trays = self.root / "Crossing/Assets/Client/RidgeCollectors.cs"
        full = trays.read_text()
        for token, short in (('if (i>=Limit)', 'if (i>=Limit-1)'),
                             ('if (registered>=Count)', 'if (registered>=Count-1)'),
                             ('Array.Resize(ref Instruments,Math.Min(Limit,', 'Array.Resize(ref Instruments,Math.Min(Limit-1,'),
                             ('this.capacity=capacity;', 'this.capacity=capacity-1;'),
                             ('work=new NativeArray<Work>(capacity,', 'work=new NativeArray<Work>(capacity-1,'),
                             ('Array.Resize(ref Rows,Math.Min(Limit,', 'Array.Resize(ref Rows,Math.Min(Limit-1,'),
                             ('poses=new CollectorTransform[RidgeCompany.PropertyRows(Limit)]',
                              'poses=new CollectorTransform[RidgeCompany.PropertyRows(Limit)-1]'),
                             ('history=new float[RidgeCompany.PropertyRows(Limit)]',
                              'history=new float[RidgeCompany.PropertyRows(Limit)-1]')):
            with self.subTest(reader=token):
                self.assertEqual(full.count(token), 1)
                trays.write_text(full.replace(token, short))
                with self.assertRaisesRegex(ValueError, 'RidgeCollectors'):
                    limits.inspect(self.root, current)
        trays.write_text(full)
        limits.inspect(self.root,current)
        roof = self.root / "Crossing/Assets/Valley/DeckShelter.cs"
        full = roof.read_text()
        for token, change, reader in (
                ('Capacity,Columns,', 'Capacity,Columns-1,', 'DeckShelter'),
                ('rows.TryReserve(count+1)', 'rows.TryReserve(count)', 'DeckShelter'),
                ('target*columns)', 'target*columns-1)', 'PassageTextureRows'),
                ('height=Data.Length/columns;', 'height=Data.Length/columns-1;', 'PassageTextureRows'),
                ('columns>deviceRows', 'columns>=deviceRows', 'PassageTextureRows'),
                ('rows>(uint)ceiling', 'rows>=(uint)ceiling', 'PassageTextureRows')):
            with self.subTest(reader=reader, token=token):
                self.assertIn(token, full)
                roof.write_text(full.replace(token, change))
                with self.assertRaisesRegex(ValueError, reader):
                    limits.inspect(self.root, current)
        roof.write_text(full.replace('target*columns)', 'columns*target)'))
        limits.inspect(self.root,current)
        roof.write_text(full)
        weather = roof.parent / "Resources/Valley/RidgeWeather.hlsl"
        code = weather.read_text()
        for name in ("DeckLight", "DeckRain"):
            for token, short in (("_DeckBounds.x;i++", "_DeckBounds.x-1;i++"),
                                 ("int2(0,i)", "int2(0,0)"), ("int2(1,i)", "int2(1,0)")):
                with self.subTest(function=name, reader=token):
                    begin = code.index("float " + name + "(")
                    changed = code[:begin] + code[begin:].replace(token, short, 1)
                    self.assertNotEqual(code, changed)
                    weather.write_text(changed)
                    with self.assertRaisesRegex(ValueError, name):
                        limits.inspect(self.root, current)
        for token in ('next>=(int)_DeckBounds.x', 'int2(0,next)', 'int2(1,next)'):
            with self.subTest(reader=token):
                self.assertEqual(code.count(token), 1)
                weather.write_text(code.replace(token, token.replace('next', 'next+1')))
                with self.assertRaisesRegex(ValueError, 'DeckOverlap'):
                    limits.inspect(self.root, current)
        guard = 'if (next<0 || next>=(int)_DeckBounds.x) return;'
        for name, token, value in (
                ('DeckOverlap', 'overlap=0;', 'overlap=1;'),
                ('DeckOverlap', 'out float overlap', 'float overlap'),
                ('DeckLight', 'blocked-overlap', 'blocked+overlap')):
            with self.subTest(reader=token):
                self.assertEqual(code.count(token), 1)
                weather.write_text(code.replace(token, value))
                with self.assertRaisesRegex(ValueError, name):
                    limits.inspect(self.root, current)
        # Moving an intact check after a texture load must also fail.
        read = 'float4 bed=LOAD_TEXTURE2D(_DeckRoofs,int2(0,next));'
        self.assertEqual(code.count(guard), 1)
        self.assertEqual(code.count(read), 1)
        weather.write_text(code.replace(guard, '').replace(read, read + guard))
        with self.assertRaisesRegex(ValueError, 'DeckOverlap'):
            limits.inspect(self.root, current)
        weather.write_text(code)
        self.invoke("check")

    def test_admission_ignores_render_storage(self):
        # Headless and player builds share the same authority. Deliberately
        # wire a viewer bound back into each decision to check the verifier.
        path = self.root / "Crossing/Assets/Core/RidgeCapacity.cs"
        source = path.read_text()
        cap = self.doc["capacity"]
        limits.inspect(self.root, cap)
        for before, after in (
                ("Save.Contacts,Wire.Contacts", "Save.Contacts,Math.Min(Wire.Contacts,Render.Contacts)"),
                ("profile.Walkers,Walkers", "profile.Walkers,Math.Min(Walkers,Render.Walkers)"),
                ("config.Capacity>=OpeningMobiles(config)",
                 "checked(count*profile.Sites)<=Render.SiteCapacity && config.Capacity>=OpeningMobiles(config)")):
            with self.subTest(change=after):
                self.assertEqual(1, source.count(before))
                path.write_text(source.replace(before, after))
                with self.assertRaisesRegex(ValueError, "MobilePerSeat|Admits|[Aa]dmission"):
                    limits.inspect(self.root, cap)
        path.write_text(source)
        # A narrower viewer must still prevent a normal player projection.
        cap["render"]["mobile"] = cap["mobile"] - 1
        with self.assertRaisesRegex(ValueError, "render storage"):
            scale.decode(scale.encode(self.doc))

    def test_active_scale_overlay(self):
        out = self.root / "profile"
        _, bounds, _ = limits.inspect(self.root, self.doc["capacity"])
        installed = max(self.doc["capacity"]["mobile"], self.doc["capacity"]["render"]["mobile"])
        # The installed two-bank plan already uses the final encodable order
        # plus Resume. A private simulation may not bypass that reader.
        maximum = ((1 << 16) - 2) // bounds["ordersPerActor"]
        with self.assertRaises(ValueError):
            active_scale.overlay(out, maximum+1, (maximum+1)*bounds["ordersPerActor"])
        self.assertFalse(out.exists())
        # A smaller authoring profile can still be enlarged privately. Use
        # its actual catalogue and generated files as the overlay preimage.
        mobile = min(maximum, installed+1)
        lower = scale.decode(self.before[self.path])
        lower["capacity"]["mobile"] = lower["capacity"]["render"]["mobile"] = mobile - 1
        base = scale.encode(lower)
        orders = mobile * bounds["ordersPerActor"]
        trial = active_scale.qualification(base, mobile, orders)
        self.assertEqual(scale.decode(base), lower)
        from projections import patrol_inputs
        for source in patrol_inputs(scale.ROOT / "Crossing"):
            path = self.root / source.relative_to(scale.ROOT)
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes(source.read_bytes())
        self.path.write_bytes(base)
        for key, data in scale.projections(lower).items():
            (self.root / key).write_bytes(data)
        before = self.contents()
        with patch.object(scale, "ROOT", self.root), patch.object(scale, "SOURCE", self.path):
            active_scale.write(out, trial)
        rows = json.loads((out / "overlay.json").read_bytes())
        name = str(self.path.relative_to(self.root))
        self.assertEqual(set(rows), {name, scale.STORAGE})
        doc = scale.decode((out / name).read_bytes())
        cap = doc["capacity"]
        self.assertEqual((cap["mobile"], cap["command"]["orders"], cap["save"]["orders"],
                          cap["wire"]["orders"]), (mobile, orders, orders, orders + 1))
        self.assertTrue(cap["headlessTrial"])
        self.assertIn(b"bool HeadlessTrial = true;", (out / scale.STORAGE).read_bytes())
        self.assertIn(b"bool HeadlessTrial = false;", self.before[self.root / scale.STORAGE])
        self.assertEqual(cap["initialMobile"], self.doc["capacity"]["initialMobile"])
        self.assertEqual(cap["render"], lower["capacity"]["render"])
        self.assertIn(b"#if UNITY_STANDALONE || UNITY_EDITOR || UNITY_6000_0_OR_NEWER\n#error ",
                      (out / scale.STORAGE).read_bytes())
        self.assertNotIn(b"#error ", self.before[self.root / scale.STORAGE])
        expected = {name: scale.encode(doc), **scale.projections(doc)}
        for key, row in rows.items():
            self.assertEqual(row, dict(file=key, before=scale.digest(before[self.root / key]),
                                       after=scale.digest(expected[key])))
            self.assertEqual((out / key).read_bytes(), expected[key])
        for count, budget in ((mobile-1, orders), (mobile, orders - 1), (mobile, 65535)):
            with self.assertRaises(ValueError):
                active_scale.qualification(base, count, budget)
        with self.assertRaises(ValueError):
            active_scale.qualification(scale.encode(doc), mobile + 1, orders + bounds["ordersPerActor"])
        del cap["headlessTrial"]
        with self.assertRaises(ValueError):
            scale.decode(scale.encode(doc))
        with self.assertRaises(ValueError):
            active_scale.overlay(out, mobile, orders)
        self.assertEqual(before, self.contents())

    def test_incompatible_capacity_rejected_before_publication(self):
        roster = self.doc["capacity"]["mobile"]
        sites = self.doc["capacity"]["sites"]
        budget = self.doc["capacity"]["command"]["orders"]
        for group, key, value in (("command", "orders", budget-1), ("command", "orders", budget+1),
                                  ("save", "orders", budget-1), ("save", "orders", 65536), ("save", "mobile", roster-1),
                                  ("save", "sites", sites-1),
                                  ("wire", "orders", budget), ("wire", "orders", 65536), ("wire", "mobile", roster-1),
                                  ("wire", "sites", sites-1), ("render", "mobile", roster-1),
                                  ("render", "sites", sites-1),
                                  ("render", "apertures", roster-1), ("render", "apertures", self.doc["capacity"]["render"]["apertures"]-1),
                                  ("render", "apertures", 65536), ("render", "drawBatch", 0),
                                  ("render", "drawBatch", True)):
            with self.subTest(group=group, key=key, value=value):
                doc = scale.decode(self.before[self.path])
                doc["capacity"][group][key] = value
                self.path.write_bytes(scale.encode(doc))
                self.refused("generate", "--apply")

    def test_constrained_capacity_with_distinct_reader_limits(self):
        cap = self.doc["capacity"]
        _, bounds, _ = limits.inspect(self.root, cap)
        # The compiled catalogue must admit the standard site rule before
        # Resolve can select a smaller match. Fill the default eight-seat
        # contact budget exactly, with independent room in each reader.
        sites, initial = bounds["initialSites"], 80
        paired, seats = bounds["players"], bounds["participants"]
        mobile = (seats * (initial + sites) + paired - 1) // paired - sites
        orders = mobile * bounds["ordersPerActor"]
        apertures = paired * mobile + 1
        cap.update(initialMobile=initial, mobile=mobile, sites=sites)
        cap["command"].update(orders=orders)
        cap["save"].update(mobile=mobile+30, sites=sites+5, orders=orders+20)
        cap["wire"].update(mobile=mobile+40, sites=sites+15, orders=orders+40)
        cap["render"].update(mobile=mobile+10, sites=sites+3, apertures=apertures, drawBatch=32)
        with self.assertRaisesRegex(ValueError, "site limit"):
            limits.inspect(self.root, dict(cap, sites=sites-1))
        self.path.write_bytes(scale.encode(self.doc))
        self.invoke("generate", "--apply")
        self.invoke("check")
        stored = (self.root / scale.STORAGE).read_text()
        for field, value in (("Mobile", mobile), ("Sites", sites), ("CommandOrders", orders),
                             ("SaveMobile", mobile+30), ("SaveSites", sites+5), ("SaveOrders", orders+20),
                             ("WireMobile", mobile+40), ("WireSites", sites+15), ("WireOrders", orders+40),
                             ("RenderMobile", mobile+10), ("RenderSites", sites+3),
                             ("RenderApertures", apertures), ("RenderDrawBatch", 32)):
            self.assertIn(f"int {field} = {value};", stored)
        self.assertIn(f"RIDGE_APERTURES {apertures}\n", (self.root / scale.APERTURES).read_text())

    def test_local_station_is_sparse_and_cosmetic(self):
        original = json.loads(self.invoke("atlas"))
        for key, value, expected in (("CU-Tower/gun", "-0.0105", -11), ("FS-Tower/gun", ".0125", 13)):
            change = ["resize", key, "--socket-y", value]
            preview = json.loads(self.invoke(*change, "--json"))
            self.assertEqual(self.before, self.contents())
            self.assertEqual(preview["changed"][key]["socketY"], {"before": 0, "after": expected})
            self.invoke(*change, "--revision", preview["sourceRevision"], "--apply")
            self.assertEqual({scale.PRESENTATION}, self.affected())
            edited = json.loads(self.invoke("atlas"))
            self.assertEqual(edited["physical"], original["physical"])
            self.assertEqual(edited["presentation"], preview["presentation"])
            self.assertNotEqual(edited["presentation"], original["presentation"])
            self.assertEqual(edited["designs"], original["designs"])
            for part, old in zip(edited["components"], original["components"]):
                if old["key"] == key:
                    self.assertGreater(part.pop("elevationMetres"), 0)
                    self.assertEqual(part, dict(old, socketY=expected))
                else:
                    self.assertEqual(part, old)
            self.refused(*change, "--revision", preview["sourceRevision"], "--apply")
            self.invoke("resize", key, "--socket-y", "0", "--apply")
            self.assertEqual(self.contents(), self.before)
            self.assertEqual(json.loads(self.invoke("atlas")), original)
        self.invoke("resize", "CU-Tower/gun", "--width", "1.34", "--socket-y", "-0.005", "--apply")
        self.invoke("resize", "CU-Tower", "--height", "18", "--apply")
        self.invoke("resize", "CU-Tower/gun", "--width", "1.36", "--apply")
        parts = {p["key"]: p for p in json.loads(self.invoke("atlas"))["components"]}
        self.assertEqual(parts["CU-Tower/gun"]["mm"], [1360, None, None])
        self.assertEqual(parts["CU-Tower/gun"]["socketY"], -5)
        self.assertNotIn("socketY", parts["FS-Tower/gun"])
        self.invoke("resize", "CU-Tower/gun", "--height", "1.22", "--apply")
        after = json.loads(self.invoke("atlas"))
        gun = next(p for p in after["components"] if p["key"] == "CU-Tower/gun")
        self.assertGreater(gun["elevationMetres"], 17)
        self.assertNotIn(b"elevationMetres", self.path.read_bytes())

    def test_socket_refusals(self):
        for key in ("CU-Tower", "FS-Base/gun", "Lift-public/entrance", "CU-Heavy", "unknown"):
            self.refused("resize", key, "--socket-y", "-0.01", "--apply")
        for value in ("4", "-5", "0.4", "-1.5", "NaN", "Infinity", "-0.0001", "1e9999999", "0.5m"):
            self.refused("resize", "CU-Tower/gun", "--socket-y", value, "--apply")
        self.refused("resize", "CU-Tower/gun", "--socket-y", "0", "--socket-y", ".01", "--apply")
        self.refused("resize", "CU-Tower/gun", "--socket-y", "0", "--by", "2", "--apply")

    def test_determinism_and_staleness(self):
        meta = [Path(str(p) + ".meta") for p in self.files[1:]]
        for p in meta:
            p.write_text("guid: unchanged\n")
        before = {p: p.stat().st_mtime_ns for p in self.files + meta}
        a = self.invoke("check", "--json")
        self.invoke("generate", "--apply")
        self.invoke("generate", "--apply")
        self.assertEqual(a, self.invoke("check", "--json"))
        self.assertIn("Already at", self.invoke("resize", "--all", "--by", "1", "--apply"))
        self.assertEqual(before, {p: p.stat().st_mtime_ns for p in self.files + meta})
        for name in scale.CONSUMERS:
            projection = self.root / name
            projection.write_bytes(projection.read_bytes() + b" ")
            self.refused("check")
            self.refused("resize", "CU-Heavy", "--width", "1.7", "--apply")
            projection.unlink()
            self.refused("check")
            self.invoke("generate", "--apply")
            self.assertEqual(self.before, self.contents())
        self.assertTrue(all(p.read_text() == "guid: unchanged\n" and p.stat().st_mtime_ns == before[p] for p in meta))

    def test_reject_bad_edits(self):
        for value in ["0", "-1", "0.0001", "NaN", "inf", "2e10", "3.4m", "2147483.647"]:
            self.refused("resize", "CU-Scout", "--height", value, "--apply")
        for args in [("Unknown", "--by", "2"), ("--all", "--height", "3"),
                     ("FS-Heavy", "--by", "2", "--by", "3"), ("CU-Heavy", "--width", "1", "--width", "2"),
                     ("FS-Heavy", "--by", "2", "--width", "5"), ("CU-Scout", "CU-Scout", "--by", "2"),
                     ("Lift-public/entrance", "--depth", "1"), ("Lift-public/entrance", "--width", "3"),
                     ("FS-Base/unknown", "--width", "1"), ("CU-Heavy", "--width", "2147483.646")]:
            self.refused("resize", *args, "--apply")
        for values in ["CU-Base,100,200,300\nFS-Base,200,200,300",
                       "FS-Dock,1,2,3\nFS-Dock,1,2,3", "unknown,1,2,3", "Fir,1,2,3,4", "Fir,1,,2", ""]:
            self.sheet.write_text(",".join(scale.FIELDS) + "\n" + values + "\n")
            self.refused("import", str(self.sheet), "--apply")

    def test_reject_malformed_catalogue(self):
        for change in [lambda d: d.update(version=0),
                       lambda d: d["capacity"].update(mobile=d["capacity"]["save"]["mobile"] + 1),
                       lambda d: d["capacity"].update(initialMobile=d["capacity"]["mobile"] + 1),
                       lambda d: d["capacity"].update(initialMobile=8),
                       lambda d: d["capacity"].update(headlessTrial=True),
                       lambda d: d["capacity"].update(mobile=8),
                       lambda d: d["designs"].append(d["designs"][0]),
                       lambda d: d["designs"][0].update(side=None),
                       lambda d: d["designs"][0].update(height=True),
                       lambda d: d["designs"][0].update(field=[12, 13, 14]),
                       lambda d: d["designs"][0].update(native=[1, 2, 0]),
                       lambda d: d["designs"][0].update(native=[1, 2, 3]),
                       lambda d: d["designs"].reverse(),
                       lambda d: d["components"][-1].update(mm=[3000, None, 2220]),
                       lambda d: d["designs"].pop(0),
                       lambda d: d["components"][0].update(pivot=""),
                       lambda d: d["components"][0].update(key="CU-Base/gun/gun"),
                       lambda d: d["components"][0].update(fit="Stretch"),
                       lambda d: d["components"].pop()]:
            doc = scale.decode(self.before[self.path])
            change(doc)
            self.path.write_bytes(scale.encode(doc))
            self.refused("generate", "--apply")
        self.path.write_text('{"version": 1, "version": 2}')
        self.refused("generate", "--apply")

    def test_rollback_and_interrupted_recovery(self):
        replace = scale.replace
        def fail_output(path, original, output):
            if path == self.root / scale.CORE:
                raise OSError("injected publication failure")
            replace(path, original, output)
        args = ("resize", "CU-Heavy", "--width", "1.7", "--apply")
        with patch.object(scale, "replace", side_effect=fail_output):
            self.refused(*args)
        self.assertFalse(scale.journal(self.path).exists())
        with patch.object(scale, "replace", side_effect=fail_output), \
                patch.object(scale, "recover", side_effect=KeyboardInterrupt), self.assertRaises(KeyboardInterrupt):
            self.invoke(*args)
        self.assertNotEqual(self.before, self.contents())
        self.refused("check")
        self.invoke("recover")
        self.assertEqual(self.before, self.contents())

    def test_linked_transaction_blocks_catalogue_commands(self):
        pending = scale.journal(self.path)
        pending.symlink_to(pending.with_suffix(".missing"))
        try:
            self.refused("check")
            self.refused("generate", "--apply")
            self.refused("recover")
            self.assertTrue(pending.is_symlink())
        finally:
            pending.unlink()
        self.assertEqual(self.invoke("check"), "Scale projections match.\n")

    def test_preserve_concurrent_edit(self):
        original = self.before[self.path]
        self.path.write_bytes(original + b"\n")
        with self.assertRaises(ValueError):
            scale.replace(self.path, original, b"different")
        self.assertEqual(self.path.read_bytes(), original + b"\n")
        self.assertEqual([self.path], list(self.path.parent.iterdir()))
        self.path.write_bytes(original)
        resolve = scale.resolve
        def concurrent(doc, changes):
            result = resolve(doc, changes)
            self.path.write_bytes(original + b"\n")
            return result
        with patch.object(scale, "resolve", side_effect=concurrent), \
                contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            self.invoke("resize", "CU-Heavy", "--width", "1.7", "--apply")
        self.assertEqual(self.path.read_bytes(), original + b"\n")
        self.assertFalse(scale.journal(self.path).exists())
        self.assertFalse(self.affected())


if __name__ == "__main__":
    unittest.main()
