"""Participant guard controls and production scan for quick, integration and full."""
from contextlib import contextmanager
import hashlib
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import compile as preflight
import multiplayer


@contextmanager
def sealed_source(project, seal):
    consumed = False
    inputs = {}

    def check():
        nonlocal consumed
        consumed = True
        inputs.update(multiplayer.check(project, seal=seal))

    with patch.object(Multiplayer, 'check_product', staticmethod(check)):
        yield inputs
    if not consumed:
        raise ValueError('Scoped participant reader did not run')


class Multiplayer(unittest.TestCase):
    @staticmethod
    def check_product():
        multiplayer.check(preflight.PROJECT)

    def test_product(self):
        self.check_product()

    def test_lobby_pairing_is_explicit(self):
        # The production lobby checks the invited peers. A name alone
        # cannot establish their relationship in another expression.
        def check(expression):
            code = f'class DuelHost {{ Side Choose() {{ return {expression}; }} }}'
            return multiplayer.findings([('Host.cs', code)])

        for people in ('players', 'members'):
            self.assertEqual([], check(f'solo ? first : {people} [ 1 ] /* joined */ .Side'))
            for flag in ('solo', 'bot', 'localComputer', f'{people}.Count == RidgeCapacity.PairedSeats'):
                bad = f'{flag} ? RidgeSeats.OtherFaction(first) : {people}[1].Side'
                self.assertIn('opponent faction inference', check(bad)[0])

    def test_reject_paired_assumptions(self):
        faults = {
            'fixed two-player array': (
                'var reserve = new int[2]; reserve[unit.Seat]++;',
                'var seen = new byte[width, 2]; seen[x, owner] = 1;',
                'var occupied = stackalloc int[2]; occupied[seat]++;',
                'int[] plans = { 0, 0 };',
                'var perPlayer = new List<int>?[2];',
                'var stocks = new[] { Initial(3, 1), Initial(3, 2) }; return stocks[player];',
                'var masks = new int[RidgeMap.Banks]; masks[seat]++;'),
            'binary opponent': (
                'return 1 /* not a bank */ -\n report.Seat;',
                'return owner ^ 1;',
                'int Next(int seat) => seat == 0 ? 1 : 0;'),
            'single rival': (
                'return Friendly(RidgeSeats.Rival(seat));',
                'return view.AwayWorks;',
                'return v.Rival;',
                'var enemy = OpponentSeat(player);',
                'var fields = new[] { v.Own, v.Rival };'),
            'entity ID parity': (
                'var owner = (entityId - 1) & 1;',
                'return actor.Id % 2 == view.Seat;',
                'int SeatFromId(int id) { return id & 1; }',
                'bool IsParticipantSeat(int id) { return (id & 1) == 0; }',
                'nextId[seat] += 2;'),
            'hardcoded participant bound': (
                'if ((uint) contact.Seat > 1) throw new Exception();',
                'for (int seat=0; seat < 2; ++seat) Publish(seat);',
                'return participant >= 2;',
                'return players.Length != 2;',
                'return seat < RidgeMap.Banks;',
                'return seat is 0 or 1;',
                'return 2 > (uint)owner;'),
            'binary victory': (
                'if (survivors != 3) Finish();',
                'Winner = survivors == 0 ? 2 : survivors - 1;',
                'return view.Winner == 2;',
                'const int Draw = 2;'),
            'fixed West/East observation': (
                'internal readonly DuelView AllView, West, East;',
                'public (DuelView West, DuelView East) Reports();',
                'public (int All, int West, int East) WatchSerials;'),
            'binary owner cache': (
                'var seat0 = Friendly(0);',
                'if ((actor.Seat == 0) != ((mask & bit) != 0)) return false;',
                'owners[i] = actor.Seat != 0;',
                'return caches[owner == 0 ? 0 : 1];'),
            'faction': (
                'Side faction = seat == 0 ? Side.Custodians : Side.FarShore;',
                'Side side = (Side)actor.Seat;',
                'second = RidgeSeats.OtherFaction(first);',
                'return actor.Seat == view.Seat ? view.Own : OtherFaction(view.Own);'),
            'retired participant bank lookup': (
                'lane[BankOf(seat)] = axis[1];',
                'map.SurveyPoint(report.BankOf(actor.Seat), x, y);',
                'var side = roster.BankOf /* fallback */ (0);'),
            'bank inferred': (
                'int bank = actor.Seat;',
                'var p = board.SurveyPoint(view.Seat, x, 0);',
                'int forward = (seat == 0) ? -1 : 1;',
                'return (p.X < OriginX) == (observer.Seat == 0);',
                'return (Bank)seat;',
                'int bank = player % 2;'),
        }
        for expected, snippets in faults.items():
            for snippet in snippets:
                with self.subTest(source=snippet):
                    errors = multiplayer.findings([('Fixture.cs', 'class Match {\n' + snippet + '\n}')])
                    self.assertTrue(any(expected in e for e in errors), errors)

    def test_partial_class_dimension_binds_to_its_own_users(self):
        fields = 'partial class Match {\n  int[] charge = new int[2];\n}'
        use = 'partial class Match { int Read(int seat) => charge[seat]; }'
        for sequence in ([('Fields.cs', fields), ('Read.cs', use)], [('Read.cs', use), ('Fields.cs', fields)]):
            self.assertEqual(['Fields.cs:2 fixed two-player array charge (use roster size)'],
                             multiplayer.findings(sequence))
        self.assertFalse(multiplayer.findings([('Fields.cs', fields), ('Read.cs', use.replace('Match', 'Other'))]))

    def test_valid_geography_buffers_and_roster(self):
        good = r'''
            class Game {
                const string warning = "Winner == 2 || 1 - seat";
                // actor.Seat == 0 ? -1 : 1
                /* RidgeSeats.Rival(seat); */
                readonly int[] axis = new int[2], lane = new int[RidgeMap.Banks];
                readonly DuelView[] reports = new DuelView[2];
                readonly byte[,] dimensions = new byte[SeatCount, 2];
                readonly int[] stock = new int[SeatCount];
                readonly int[] seats = new int[RidgeCapacity.PairedSeats];
                void Apply() {
                    if (roster.Paired) second = RidgeSeats.OtherFaction(first);
                    if (roster.Count == RidgeCapacity.PairedSeats) ConfigurePair();
                    if (Solo && view.Seat == 0) AllowAdmin();
                    if ((activeMask & (activeMask-1)) != 0) Continue();
                    if (Winner == RidgeOutcome.Draw) Finish();
                    if (!view.IsParticipantSeat(contact.Seat)) Reject();
                    var phase = (unit.Id & 1) == 0 ? 1 : -1;
                    var direction = bank == 0 ? 1 : -1;
                    var oppositeBank = 1 - bank;
                    lane[bank] = axis[1];
                    map.SurveyPoint(road.Bank, x, y);
                    if (view.IsParticipantSeat(actor.Seat)) {
                        int pad = view.HomeFor(actor.Seat);
                        if (map.AcceptsHome(pad)) Visit(map.Pad(pad));
                    }
                    var allowed = roster.Contains(seat) && game.Hostile(view.Seat, seat);
                    dimensions[seat, 1] = reports[tick & 1].Tick;
                    foreach (var rival in enemies) Target(rival);
                    for (int seat = 0; seat < SeatCount; ++seat) {
                        stock[seat] += Growth(seat);
                        views[seat] = FactionOf(seat);
                        if (Hostile(viewer, seat)) Publish(seat);
                    }
                }
            }
            class RidgeMap {
                int Geo(int id) { int seat = id % 2; return seat == 0 ? 1 : -1; }
            }
        '''
        self.assertEqual([], multiplayer.findings([('Fixture.cs', good)]))

    def test_require_roster_on_synthetic_scenario(self):
        with tempfile.TemporaryDirectory() as root:
            project = Path(root).resolve()
            path = project/'Tests'/'Report.cs'
            path.parent.mkdir()
            for ctor in ('new DuelView()', 'new DuelView { Seat=seat, Units=new[]{actor} }'):
                path.write_text('var view = ' + ctor + ' /* .WithRoster(players) */ ;')
                with self.assertRaisesRegex(ValueError, 'unbound fixture view'):
                    multiplayer.check(project)
                path.write_text('var page = new DuelView[capacity]; var view = ' + ctor + '.WithRoster(players);')
                multiplayer.check(project)
            # Bind the bytes this reader actually consumes. A missing
            # unrelated asset cannot satisfy or invalidate this C# claim.
            content = path.read_bytes()
            seal = dict(files={'Crossing/Tests/Report.cs': hashlib.sha256(content).hexdigest(),
                               'Crossing/Assets/Unrelated.png': 'f' * 64}, executables=[])
            with sealed_source(project, seal):
                self.check_product()
            with self.assertRaisesRegex(ValueError, 'reader did not run'), sealed_source(project, seal):
                pass
            path.write_bytes(content + b' ')
            with self.assertRaisesRegex(ValueError, 'Changed scoped multiplayer input'):
                multiplayer.check(project, seal=seal)
            path.write_bytes(content)
            extra = path.with_name('Additional.cs')
            extra.write_bytes(content)
            with self.assertRaisesRegex(ValueError, 'Extra:.*Additional.cs'):
                multiplayer.check(project, seal=seal)
            extra.unlink()
            path.unlink()
            with self.assertRaisesRegex(ValueError, 'Missing:.*Report.cs'):
                multiplayer.check(project, seal=seal)

    def test_mutual_defeat_is_not_a_third_seat(self):
        with tempfile.TemporaryDirectory() as root:
            project = Path(root)
            path = project/'Tests'/'Volley.cs'
            path.parent.mkdir()
            for text in ('Check(d.Winner == (dead ? 2 : -1));',
                         'Check(d.Winner == (dead ? RidgeOutcome.Playing : 2));',
                         'int expected = both ? 2 : saved ? -1 : other; Check(d.Winner == expected);'):
                path.write_text(text)
                with self.assertRaisesRegex(ValueError, 'Volley.cs:1 ambiguous draw'):
                    multiplayer.check(project)
                path.write_text(text.replace('2', 'RidgeOutcome.Draw'))
                multiplayer.check(project)
            path.write_text('int cost = far ? 2 : -1; Check(d.Winner == 2);')
            multiplayer.check(project)

    def test_preflight_rejects_before_scheduling(self):
        with tempfile.TemporaryDirectory() as root:
            project = Path(root).resolve()
            (project/'Server').mkdir()
            test = project/'Server/Fault.cs'
            test.write_text('class Host {\n    bool Valid(int seat) => (uint)seat <= 1;\n}')
            with patch.object(preflight.toolchain, 'resolve'), patch.object(preflight.toolchain, 'scratch'), \
                 patch.object(preflight.projections, 'check', return_value=({}, 'verified')), \
                 patch.object(preflight.submissions, 'completed') as submit:
                with self.assertRaisesRegex(ValueError, 'Server/Fault.cs:2 hardcoded participant bound'):
                    preflight.main(['--project', str(project), '--target', 'client'])
                submit.assert_not_called()


if __name__ == '__main__':
    unittest.main()
