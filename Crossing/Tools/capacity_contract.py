"""Check capacity relationships and external readers before compiling a player.

The catalogue owns sizes. Require direct use of the shared symbols at each
registered boundary, even when a copied number would happen to fit today.
Only the system capacity field belongs to this tool in the hand-authored graph.
"""

import hashlib
import re


GRAPH = 'Crossing/Assets/Resources/RidgeTrace.vfx'
# These are binding checks. Arithmetic and the actual allocation, codec,
# shader and last-live-slot tests are independent of this source lint.
BINDINGS = {
    'Core/RidgeConfig.cs': (
        '"capacity"=>new RidgeSetting(this,profile.Mobile,RidgeCapacity.InitialMobile)',
        '"queueLimit"=>new RidgeSetting(this,profile.Queue,RidgeCapacity.InitialMobile)'),
    'Core/ActorState.cs': ('ScaledMatch?RidgeCapacity.Save.Contacts:', 'scaled?RidgeCapacity.Save.Queue:'),
    'Core/MatchPlan.cs': ('remaining=RidgeCapacity.Command.Orders;', 'extended?RidgeCapacity.Save.Orders:'),
    'Core/DuelTypes.cs': ('Limit=RidgeCapacity.Contacts,', 'Backlog=RidgeCapacity.Wire.Contacts>RidgeCapacity.ObserverFloor'
                          '?RidgeCapacity.Wire.Contacts:RidgeCapacity.ObserverFloor;'),
    'Core/RidgeCombat.cs': ('BattleEvent.SeatWindow(layout.WorldScale,Config)',),
    'Core/RidgeWatch.cs': ('BattleEvent.ObserverWindow(layout.WorldScale,Config)',),
    'Link/DuelOrders.cs': ('count<=RidgeCapacity.Wire.Orders-Count',),
    'Link/DuelLink.cs': ('Math.Min(RidgeCapacity.Wire.Contacts,scale.Profile.Contacts)', 'count>BattleEvent.Backlog'),
    'Client/RidgeCompany.cs': ('Capacity=RidgeCapacity.Render.Walkers;', 'Limit=RidgeCapacity.Render.DrawBatch;'),
    'Client/RidgeMotion.cs': ('Capacity=RidgeCapacity.Render.Contacts;',),
    'Client/RidgeIntent.cs': ('Limit=RidgeCapacity.Mobile;',),
    'Client/ViewRig.cs': ('apertures=new Vector4[RidgeCapacity.Render.Apertures];',),
    'Valley/Resources/Valley/RidgeAperture.hlsl': ('#include"RidgeCapacity.hlsl"', '_RidgeApertures[RIDGE_APERTURES];'),
    'Client/RidgeImpulses.cs': ('BurstCapacity=TracePool.BatchLimit;',),
    'Client/RidgeTraceBatch.cs': ('BatchLimit=Math.Max(BattleEvent.Limit,BattleEvent.Backlog);',
                                  'Samples=new RidgeTraceSample[TracePool.BatchLimit]'),
    'Client/RidgeTraceGraph.cs': ('new GraphicsBuffer(GraphicsBuffer.Target.Structured,capacity,',
                                  'Effect.SetFloat("TraceSlots",capacity);'),
}
SOURCES = tuple('Crossing/Assets/' + name for name in
                (*BINDINGS, 'Core/RidgeBoard.cs', 'Core/RidgeRules.cs', 'Core/RidgeCapacity.cs'))


def demand(condition, message):
    if not condition:
        raise ValueError('Capacity contract: ' + message)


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


def inspect(root, capacity):
    """Return the actual input digests, derived limits and expected graph, if applicable."""
    files = {}
    def load(key):
        f = root/key
        demand(f.is_file() and not f.is_symlink(), 'missing or linked reader ' + key)
        data = f.read_bytes()
        files[key] = hashlib.sha256(data).hexdigest()
        return data

    readers = {}
    for key in SOURCES:
        raw = load(key).decode('utf-8-sig')
        clean = re.sub(r'//[^\n]*|/\*.*?\*/', '', raw, flags=re.S)
        readers[key.removeprefix('Crossing/Assets/')] = ''.join(clean.split())
    for key, fragments in BINDINGS.items():
        for fragment in fragments:
            demand(''.join(fragment.split()) in readers[key], f'{key} must bind {fragment}')

    def number(name, field):
        values = re.findall(r'(?:constint|,)' + field + r'=([0-9_]+)[,;]', readers['Core/' + name + '.cs'])
        demand(len(values) == 1, f'expected one integer {name}.{field}')
        return int(values[0])
    seats = number('RidgeBoard', 'Players')
    per_actor = number('MatchPlan', 'OrdersPerActor')
    classic = number('RidgeRules', 'Capacity')
    cap = capacity
    core = readers['Core/RidgeCapacity.cs']
    for group in ('', 'command', 'save', 'wire', 'render'):
        fields = cap[group] if group else ('initialMobile', 'mobile', 'sites', 'observerFloor')
        for field in fields:
            symbol = group.capitalize() + field[0].upper() + field[1:]
            demand('RidgeCapacityData.' + symbol in core, f'missing {symbol} reader')
    demand(core.count('Contacts=RidgeMap.Players*(Mobile+Sites)') == 3,
           'simulation, save and wire contacts must include both rosters and sites')
    demand('Walkers=RidgeMap.Players*RidgeCapacityData.RenderMobile;' in core and
           'Contacts=Walkers+RidgeMap.Players*Sites;' in core, 'renderer must cover every seat')
    orders = cap['command']['orders']
    needed = max(classic, cap['mobile']) * per_actor
    demand(orders >= needed, f'command.orders {orders} cannot hold {needed} planned orders')
    demand(cap['save']['orders'] >= orders, f'save.orders must hold {orders} planned orders')
    demand(cap['wire']['orders'] >= orders + 1, f'wire.orders must hold {orders} orders and Resume')
    for channel in ('save', 'wire', 'render'):
        demand(cap[channel]['remembered'] >= (1 << 8) - 1, f'{channel} truncates remembered sites')
    def contacts(channel):
        return seats * (channel['mobile'] + channel['sites'])
    burst = max(contacts(cap), contacts(cap['wire']), cap['observerFloor'])
    limits = dict(players=seats, contacts=contacts(cap), orders=orders, backlog=burst,
                  apertures=cap['render']['apertures'], headless=cap.get('headlessTrial', False))
    if limits['headless']:
        # Render projections stay installed. Their compile-time #error prevents
        # turning a simulator-only experiment into a player.
        return files, limits, None
    original = load(GRAPH)
    return files, limits, trace_graph(original, burst)
