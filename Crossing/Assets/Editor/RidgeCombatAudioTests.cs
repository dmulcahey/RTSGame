#nullable enable
using System;
using System.Linq;
using System.Threading;
using UnityEngine;
using ListenerEvent = Crossing.RidgeEffects.ListenerEvent;

namespace Crossing.Editor
{
    public sealed class RidgeCombatAudioTests
    {
        private static void Check(bool pass, string message)
        {
            if (!pass) throw new InvalidOperationException(message);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CombatVoicePairsReserveLossesAndRejectNearDuplicates()
        {
            Vector3 point = Vector3.zero;
            Vector3 near = Vector3.right * 4.99f;
            Vector3 edge = Vector3.right * 5;
            for (int kind = 0; kind < 3; kind++)
            {
                int first = kind * RidgeEffects.VoicesPerClass;
                int Slot(Vector3? a, Vector3? b) => RidgeEffects.VoiceSlot(kind, point, a, b);
                Check(Slot(null, null) == first + 1, "Initial voice differs.");
                Check(Slot(edge, null) == first + 1 && Slot(null, edge) == first, "Exact separation or reuse failed.");
                Check(Slot(near, null) == RidgeEffects.NearbyVoice && Slot(null, near) == RidgeEffects.NearbyVoice &&
                      Slot(-edge, near) == RidgeEffects.NearbyVoice, "Nearby voice duplicated.");
                Check(Slot(edge, -edge) == RidgeEffects.FullVoices, "Stole a voice from another report class.");
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void DenseAdmissionKeepsTheLossPairAndReleasesOnlyFinishedVoices()
        {
            // Staged 50k volley. No DSP or frame timing. Exercise the production
            // reservation loop without waiting for a source to start playing.
            const int volley = 50_000;
            const int classes = 3;
            int pair = RidgeEffects.VoicesPerClass;
            var active = new RidgeEffects.VoiceSet(classes * pair, _ => { });
            var source = new Contact { Id = 1, Health = 1 };
            var target = new Contact { Id = 2, Health = 1, Seat = 1 };
            var shots = new BattleEvent[volley + 3];
            for (int i = 0; i < shots.Length; i++)
                shots[i] = new BattleEvent { Tick = 1, Serial = i + 1, Source = source.Id, Target = target.Id,
                    Outcome = RidgeImpactOutcome.Hull, Damage = 1, Lethal = i >= volley };
            var view = new DuelView { Tick = 1, EventSerial = shots.Length, Events = shots,
                Units = new[] { source, target } }.PairedView();
            ListenerEvent Event(int row) => ListenerEvent.Hit(view, null, row);
            for (int n = 0; n < volley; n++)
            {
                var point = Vector3.right * (10 * (n % 3));
                var cue = Event(n);
                for (int kind = 0; kind < 2; kind++)
                {
                    var slot = active.Reserve(view, cue, point, launch: kind == 0);
                    int expected = n < pair ? (kind + 1) * pair - n - 1 :
                        n % 3 == 2 ? RidgeEffects.FullVoices : RidgeEffects.NearbyVoice;
                    Check(slot == expected, "A repeated impact stole an active voice.");
                }
            }
            Check(active.Count == 2 * pair, "Dense impacts consumed the loss reserve.");
            int loss = active.Reserve(view, Event(volley), Vector3.zero) ?? -1;
            Check(loss == classes * pair - 1 && active.Reserve(view, Event(volley + 1), Vector3.right * 10) == loss - 1 &&
                  active.Count == classes * pair, "Loss pair unavailable.");
            active.Release(loss);
            Check(active.Count == classes * pair - 1 && active.Reserve(view, Event(volley + 2), Vector3.zero) == loss,
                "The completed source stayed reserved.");
            active.Clear();
            Check(active.Count == 0 && active[loss] == null && active.Reserve(view, Event(0), Vector3.zero, launch: true) == pair - 1,
                "A listener cut left an occupied slot.");
        }

        // The paid crossing opening in MatchLibraryChecks.LegalGuardTransit.
        // Keep the eastern guard on hold and make the first impact lethal.
        // An authorized contact can lie off centre without naming a shooter.
        private static DuelView WitnessedTransitLoss()
        {
            const int seed = 68231, west = 17, east = 16;
            var map = RidgeMap.Generate(seed);
            var draft = RidgeConfig.Standard.ToArray();
            int Index(string key) => Enumerable.Range(0, RidgeConfig.Count).Single(i => RidgeConfig.Setting(i).Key == key);
            draft[Index("startAlloy")] = 310;
            draft[Index("weatherTicks")] = 0;
            int movement=Index("speedPercent");
            draft[movement]=RidgeConfig.Setting(movement).Max;
            int health = Index("Patrol.hp"), damage = Index("Patrol.damage");
            draft[health] = RidgeConfig.Setting(health).Min;
            draft[damage] = RidgeConfig.Setting(damage).Max;
            Check(RidgeConfig.TryCreate(draft, out var rules), "Invalid Transit loss preset.");
            var (game,stands) = GuardEncounter.Opening(map,rules,west,east);
            using(var approach=game.Record(watch:true,seed:seed))
            {
                GuardEncounter.Approach(game,west,east,chosen:stands);
                var opening=approach.Capture();
                Check(!opening.Staged && opening.StartTick==0 && opening.EndTick==game.Tick &&
                    opening.InputCount==6 && Enumerable.Range(0,opening.InputCount).Select(opening.Input).All(i=>i.Origin==InputOrigin.Player && i.Accepted),
                    "Unpaid or incomplete Guard approach.");
            }
            using var journal=game.Record(snapshotEvery:1,watch:true,seed:seed);
            Check(game.Apply(0,new Directive(Maneuver.Attack,west,east)), "Guard exchange refused.");
            int speed = game.GuardSpeedMmPerSecond;
            int limit = game.Tick + 1 + (game.Config.Range(Hull.Patrol) * Duel.Rate + speed - 1) / speed;
            while (game.Tick < limit && game.Winner < 0)
            {
                game.Step();
                if (game.View(0).Wrecks.Any(w => w.Id == east)) break;
            }
            var tape = journal.Capture();
            var live = game.View(1);
            var watch = new RidgeWatch(tape);
            watch.Seek(game.Tick - 1);
            var receiving = watch.Display(1);
            var cursor = new RidgeEffects.EventCursor();
            cursor.Begin(receiving);
            var prior = cursor.Unread(receiving, BattleEvent.PresentationTicks);
            Check(receiving.EventSerial > 0 && !prior.Read(out _), "Seek replayed a pre-checkpoint cue.");
            cursor.Accept(prior);
            watch.SpeedTenths = RidgeWatch.Maximum;
            Check(watch.Advance(1_000_000) == 0, "Speed change advanced paused playback.");
            watch.PlaybackPaused = false;
            watch.Advance(1_000_000);
            var replay = watch.Display(1);
            var audience = watch.Observe(RidgeWatch.All);
            Check(watch.Finished && watch.Applied == journal.InputCount && replay.Tick == live.Tick &&
                replay.Seat == 1 && !replay.IsAllSeatsObserver && audience.IsAllSeatsObserver && !cursor.Begin(replay) &&
                replay.EventSerial == live.EventSerial && replay.Events.SequenceEqual(live.Events),
                "Watch changed the seated impact history.");
            var current = cursor.Unread(replay, BattleEvent.PresentationTicks);
            int losses = 0;
            while (current.Read(out var receipt))
                if (receipt.Lethal && receipt.Phase == RidgeEventPhase.Impact && receipt.Target == east) losses++;
            cursor.Accept(current);
            watch.SpeedTenths = RidgeWatch.Minimum;
            var held = watch.Display(1);
            Check(losses == 1 && !cursor.Begin(held) && !cursor.Unread(held, BattleEvent.PresentationTicks).Read(out _),
                "A held loss was repeated or absent.");
            RidgeIncidentTests.RecordedLoss(receiving,replay,audience,east);
            var previous = tape.Fork(game.Tick - 1);
            var before = previous.View(0);
            var now = tape.Fork(game.Tick).View(0);
            var wreck = now.Wrecks.Single(w => w.Id == east && w.Kind == Hull.Patrol && w.Reusable);
            var hit = now.Events.Single(e => e.Target == east && e.Lethal);
            Check(hit.Phase == RidgeEventPhase.Impact && hit.Source == -1 && hit.LaunchSerial > 0 &&
                  (hit.TX != wreck.X || hit.TY != wreck.Y), "Expected a linked off-centre loss.");
            var cue = ListenerEvent.Hit(now, before, Array.FindIndex(now.Events.ToArray(), e => e.Serial == hit.Serial));
            Check(cue.Allows(now) && cue.Kind(false) == 2 && !cue.Allows(now, true) &&
                  RidgeIndustry.Witness(before, now, wreck).Paint == Side.FarShore,
                  "The impact lost its loss cue or witnessed equipment, or replayed a launch.");

            // Negative controls alter only disclosure, not the saved encounter.
            bool Bare(DuelView? prior, DuelView view) => !RidgeIndustry.Witness(prior, view, wreck).Paint.HasValue;
            Check(Bare(null, now) && Bare(previous.View(1), now) && Bare(before, now.WithEvents(Array.Empty<BattleEvent>())) &&
                  Bare(before, now.WithEvents(now.Events, hit.Serial)), "A hidden or retired loss disclosed paint.");
            var wrong = hit;
            wrong.Target = west;
            Check(Bare(before, now.WithEvents(new[] { wrong })), "A different target supplied the loss.");
            wrong = hit;
            wrong.LaunchSerial = 0;
            Check(Bare(before, now.WithEvents(new[] { wrong })), "A redacted point bypassed the centre check.");
            return audience;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SaturatedPrivateVolleyKeepsAuthorizedLosses()
        {
            var other = WitnessedTransitLoss();
            int lossRow = Array.FindIndex(other.Events.ToArray(),e=>e.Lethal && e.Phase==RidgeEventPhase.Impact);
            var foreign = ListenerEvent.Hit(other,null,lossRow);
            Check(foreign.Allows(other) && foreign.Shot.Lethal,"No public loss in the recorded volley.");

            // Stage four instant Heavy receipts for the simultaneous class
            // saturation boundary. The real Guard launches above are separate
            // from their impacts, and cannot exercise this boundary alone.
            const int tick = 2;
            int[] shooters = { 1, 2, 3, 4 };
            int[] victims = { 2, 1, 6, 5 };
            var map=RidgeMap.Reference;
            Contact Body(int id)
            {
                int front=id<=2 ? map.MainY-2*RidgeIncidents.Radius : map.MainY;
                return new Contact { Id=id, Kind=Hull.Heavy, Seat=(id-1)%2,
                    X=RidgeLayout.OriginX+(id%2==1 ? -3700 : 3700),
                    Y=front, Health=id>4 ? 1 : 2, Maximum=2 };
            }
            var bodies=Enumerable.Range(1,6).Select(Body).ToArray();
            var before=new DuelView { Tick=tick-1, Map=Arena.Ridge, Layout=map, Units=bodies }.PairedView();
            var shots=shooters.Select((id,i)=>
            {
                var source=bodies[id-1];
                var target=bodies[victims[i]-1];
                return new BattleEvent { Tick=tick, Serial=i+1, Source=id, Target=target.Id, Damage=1,
                    X=source.X, Y=source.Y, TX=target.X, TY=target.Y, Outcome=RidgeImpactOutcome.Hull, Lethal=i>=2 };
            }).ToArray();
            var survivors=Enumerable.Range(1,4).Select(Body).ToArray();
            survivors[0].Health=survivors[1].Health=1;
            var view=new DuelView { Tick=tick, Map=Arena.Ridge, Layout=before.Layout, Units=survivors,
                EventSerial=shots.Length, Events=shots }.PairedView();
            var cursor = new RidgeEffects.EventCursor();
            cursor.Begin(before);
            cursor.Accept(cursor.Unread(before,BattleEvent.PresentationTicks));
            Check(!cursor.Begin(view),"Staged volley cut its own seat.");
            RidgeIncidentTests.TwoFronts(before,view,other,1,5);

            var warnings = new DuelDesk.AttackWindow();
            Check(warnings.Allows(view, view, IncidentUrgency.High, false, 0) &&
                !warnings.Allows(other, other, IncidentUrgency.High, false, 0),
                "An all-seat observer received a private warning or the seated warning was missing.");
            int pair = RidgeEffects.VoicesPerClass;
            var bank = new RidgeEffects.VoiceSet(3 * pair, _ => throw new InvalidOperationException("Stole a voice."));
            var expected = new Vector3[3 * pair];
            var receipt = cursor.Unread(view, BattleEvent.PresentationTicks);
            int count = 0;
            while (receipt.Read(out var shot, out int row))
            {
                int i = count++;
                bool loss = i >= pair;
                Check(i < victims.Length && shot.Source == shooters[i] && shot.Target == victims[i] &&
                      shot.Serial == before.EventSerial + count && shot.Lethal == loss &&
                      shot.Equals(shots[i]), "Wrong staged shot.");
                var cue = ListenerEvent.Hit(view, cursor.Previous, row);
                var origin = RidgeField.World(shot.X, shot.Y,map.Station);
                var impact = RidgeField.World(shot.TX, shot.TY,map.Station);
                if (loss)
                {
                    Check(bank.Reserve(view, foreign, impact) == null && bank.Reserve(view, foreign, origin, true) == null,
                          "Public cue probed a private bank.");
                    Check(RidgeSelection.Find(view, shot.Target) == null && bank.Count == pair + i,
                          "The loss did not arrive against a saturated bank.");
                }
                int rank = i % pair;
                int launch = loss ? RidgeEffects.FullVoices : pair - 1 - rank;
                int hit = (loss ? 3 : 2) * pair - 1 - rank;
                if (!loss) expected[launch] = origin;
                expected[hit] = impact;
                Check(bank.Reserve(view, cue, origin, true) == launch && bank.Reserve(view, cue, impact) == hit,
                      "An overflowing launch stole a slot or suppressed an authorized loss.");
            }
            cursor.Accept(receipt);
            for (int slot = 0; slot < expected.Length; slot++)
                Check(bank[slot] == expected[slot], "A later cue displaced an accepted position.");
            var held = view.WithEvents(view.Events);
            Check(count == victims.Length && bank.Count == 3 * pair && !cursor.Begin(held) &&
                  !cursor.Unread(held, BattleEvent.PresentationTicks).Read(out _), "Held volley duplicated or short.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void OnlyDisclosedEmittersSurviveANewReportAtAHeldTick()
        {
            // Synthetic reports isolate disclosure revocation. A redacted source
            // cannot erase a lawful impact or turn a later sighting into a launch.
            const int tick = 12;
            var gun = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 1, Sighting = 1 };
            var body = new Contact { Id = 2, Kind = Hull.Cutter, Health = 1 };
            var reacquired = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 1, Sighting = 2 };
            var transferred = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 0, Sighting = 1 };
            DuelView Report(bool seen, params Contact[] units) =>
                new DuelView { Tick = tick, EventSerial = 2, Map = Arena.Ridge, Layout = RidgeMap.Reference, Units = units,
                    Events = new[] { new BattleEvent { Tick = tick, Serial = 1, Source = gun.Id, Target = body.Id, Outcome = RidgeImpactOutcome.Hull, Damage = 1 },
                        new BattleEvent { Tick = tick, Serial = 2, Source = gun.Id, Target = body.Id, Outcome = RidgeImpactOutcome.Hull, Damage = 1, Lethal = true } },
                    Features = new[] { new RidgeFeature { Seen = seen } } }.PairedView();
            // Afloat contacts need no land surface. Observe real presentation tracks.
            var motion = new RidgeMotion();
            void Observe(DuelView view) => motion.Advance(view, null!, 0, 0, true);
            var stopped = new System.Collections.Generic.List<int>();
            var active = new RidgeEffects.VoiceSet(3 * RidgeEffects.VoicesPerClass, stopped.Add);
            var visible = Report(true, gun, body);
            var hidden = Report(false, body);
            Observe(visible);
            Check(!active.ChangeSession(motion.Frame.Session), "New listener was already active.");
            ListenerEvent Hit(DuelView view, bool lethal = false) => ListenerEvent.Hit(view, null, lethal ? 1 : 0);
            int launch = active.Reserve(visible, Hit(visible), Vector3.zero, launch: true) ?? -1;
            int impact = active.Reserve(visible, Hit(visible), Vector3.zero) ?? -1;
            int site = active.Reserve(visible, ListenerEvent.Site(visible, 0), Vector3.right * 10) ?? -1;
            int loss = active.Reserve(visible, Hit(visible, true), Vector3.zero) ?? -1;
            Check(Math.Min(Math.Min(launch, impact), Math.Min(site, loss)) >= 0, "Visible cue rejected.");
            bool Heard(int slot, DuelView view) => active.Disclosed(slot, view, motion);
            Check(Heard(launch, visible) && Heard(impact, visible) && Heard(site, visible),
                "A disclosed emitter disappeared.");
            Observe(visible);
            Check(!active.ChangeSession(motion.Frame.Session) && Heard(launch, visible) && !Heard(launch, hidden),
                "A held report restarted or accepted an unsampled view.");
            var moving = new Contact { Id = 1, Kind = Hull.Cutter, Health = 1, Seat = 1, Sighting = 1,
                X = RidgeLayout.OriginX + RidgeIncidents.Radius };
            var moved = Report(true, moving, body);
            Observe(moved);
            Check(active.Refresh(launch, true, moved, motion) && active[launch] == Vector3.zero &&
                active.Reserve(moved, Hit(moved), Vector3.zero, launch: true) == RidgeEffects.NearbyVoice && stopped.Count == 0,
                "An event followed a moving actor or lost its original position.");
            foreach (var actor in new[] { reacquired, transferred })
            {
                var newer = Report(false, actor);
                Observe(newer);
                Check(!Heard(launch, newer) && !Heard(impact, newer) && Heard(loss, newer),
                    "Revoked or reassigned actor kept an old bearing.");
            }
            Observe(hidden);
            Check(!active.Refresh(launch, false, hidden, motion) && !active.Refresh(site, true, hidden, motion) &&
                  active.Refresh(impact, true, hidden, motion) && active.Refresh(loss, true, hidden, motion) &&
                  stopped.Count == 2 && stopped[0] == launch && stopped[1] == site && active.Count == 2,
                "Delayed launch or revoked active site survived, or lawful impact and loss were stopped.");
            Observe(visible);
            Check(active.Reserve(visible, Hit(visible), Vector3.zero, launch: true) == launch &&
                  active.Reserve(visible, ListenerEvent.Site(visible, 0), Vector3.right * 10) == site,
                "A retired emitter blocked source reuse.");

            // The same IDs, report and tick cannot revive cues across a match swap.
            motion.Clear();
            Observe(visible);
            Check(!Heard(loss, visible) && active.ChangeSession(motion.Frame.Session), "Match swap retained a voice.");
            active.Clear();
            Check(stopped.Count == 6 && active.Count == 0, "Match cut did not stop every active slot.");
            active.Reserve(visible, Hit(visible), Vector3.zero, launch: true);
            var other = Report(true, gun, body);
            other.SwitchPairedViewer(1);
            Observe(other);
            Check(active.ChangeSession(motion.Frame.Session), "Viewer cut retained old cues.");
            active.Clear();
            Check(stopped.Count == 7 && stopped[6] == launch, "Viewer cut did not stop the last source.");

            // Staged grant-only cuts. Hold the seat, actors, event and tick
            // fixed so neither a lost contact nor a viewer switch can mask a leak.
            foreach (bool sight in new[] { false, true })
            {
                Observe(visible);
                active.ChangeSession(motion.Frame.Session);
                var cue = Hit(visible);
                int slot = active.Reserve(visible, cue, Vector3.zero, launch: true) ?? -1;
                Check(slot >= 0 && Heard(slot, visible), "Granted voice did not start.");
                var restricted = visible.WithEvents(visible.Events);
                if (sight) restricted.SightMask = 0;
                else restricted.ControlMask = 0;
                int prior = stopped.Count;
                Observe(restricted);
                Check(!Heard(slot, restricted) && active.ChangeSession(motion.Frame.Session),
                    "Permission change kept the old audio session.");
                active.Clear();
                Check(stopped.Count == prior + 1 && stopped[prior] == slot && active.Count == 0 &&
                    active.Reserve(restricted, cue, Vector3.zero, launch: true) == null,
                    "A revoked grant kept or revived an old source.");
            }
            CheckPoolLifetime(visible, hidden, other);
        }

        // Deliberately staged offline callbacks. Watch owns the stop-to-gate
        // boundary. Keep these cheap controls while Unity reports no source
        // identity on a listener pull, even when the clip has stopped.
        private static void CheckPoolLifetime(DuelView first, DuelView hidden, DuelView other)
        {
            var pool = new WatchCombatAudio.Pool();
            var sources = new WatchCombatAudio.Voice[3 * RidgeEffects.VoicesPerClass];
            var active = new RidgeEffects.VoiceSet(sources.Length, i => pool.Release(ref sources[i]));
            var motion = new RidgeMotion();
            bool Switch(DuelView view)
            {
                motion.Advance(view, null!, 0, 0, true);
                return active.ChangeSession(motion.Frame.Session);
            }
            int Admit(DuelView view, bool site = false)
            {
                var request = site ? ListenerEvent.Site(view, 0) : ListenerEvent.Hit(view, null, 0);
                int i = active.Reserve(view, request, Vector3.zero, !site) ?? -1;
                Check(i >= 0, "Expected an authorized pooled cue.");
                pool.Bind(ref sources[i], request.Viewer, i, request.Kind(!site), site ? null : request.Shot);
                sources[i].Gated = sources[i].Playing = true;
                return i;
            }
            Check(!Switch(first) && !first.IsAllSeatsObserver && first.Seat != other.Seat, "Missing private controls.");
            int launch = Admit(first), site = Admit(first, true);
            pool.Observe(sources, false, 2);
            Check(pool.CombatGates == 1 && pool.SiteGates == 1 && !pool.Invalid, "Site became combat.");

            var unbound = pool;
            sources[0].Gated = true; // first discharge used the other slot of this pair
            unbound.Observe(sources, false, 2);
            sources[0].Gated = false;
            Check(unbound.Invalid && unbound.UnboundGates == 1, "Unbound gate ignored alongside combat.");
            var muted = pool;
            muted.Observe(sources, true, 2);
            Check(muted.Invalid && muted.MutedGates == 2, "Muted gate admitted.");
            Check(!Switch(hidden) && !active.Refresh(launch, false, hidden, motion), "Dormant launch retained.");
            var late = pool;
            sources[launch].Gated = true;
            late.Observe(sources, false, 2);
            sources[launch].Gated = false;
            Check(late.Invalid && late.RetiredGates == 1 && late.SiteGates == 2, "Retired tail hidden by a site.");
            Check(Switch(other), "Private cut failed to retire a site.");
            pool.Cut();
            active.Clear();
            Check(pool.Observe(sources, true, 0) == null && pool.MutedPulls == 0, "Zero-length render credited.");
            var noPull = pool;
            var reused = sources[launch];
            noPull.Bind(ref reused, other.Seat, launch, 0, other.Events[0]);
            noPull.Release(ref reused);
            Check(noPull.Observe(sources, false, 2) == null && noPull.Confirmed == 0 && !noPull.Invalid,
                "A later render certified an unobserved cut.");
            Check(pool.Observe(sources, true, 2) == (0, first.Seat) && pool.MutedPulls == 1 &&
                pool.Observe(sources, false, 2) == null && pool.Confirmed == 1, "Missing or duplicate quiet cut.");
            Check(Admit(other) == launch, "Private slot not reusable.");
            var stale = pool;
            sources[site].Gated = true;
            stale.Observe(sources, false, 2);
            sources[site].Gated = false;
            Check(stale.Invalid && stale.RetiredGates == 1, "Old site revived under a different viewer.");
            pool.Observe(sources, false, 2);
            pool.Cut();
            active.Clear();
            Check(pool.Observe(sources, false, 2) == (1, other.Seat) && pool.Confirmed == pool.Generations &&
                !pool.Invalid && pool.CombatGates == 2 && pool.SiteGates == 1, "Wrong second private receipt.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void DefendingCommandTonesRespectAudienceMuteCutAndEscalation()
        {
            // Deliberately staged escalation while another front is active.
            var west = new DuelView { Map = Arena.Ridge }.PairedView();
            var east = new DuelView { Map = Arena.Ridge, Seat = 1 }.PairedView();
            var gate = new DuelDesk.AttackWindow();
            bool Heard(IncidentUrgency level, double at = 0) => gate.Allows(west, west, level, false, at);
            Check(Heard(IncidentUrgency.High) && !Heard(IncidentUrgency.Information) &&
                !Heard((IncidentUrgency)255) && !gate.Allows(west, east, IncidentUrgency.High, false, 0) &&
                !gate.Allows(null, west, IncidentUrgency.High, false, 0) &&
                !gate.Allows(west, west, IncidentUrgency.Critical, true, 0), "Warning gate accepted an invalid report.");
            gate.Begin(IncidentUrgency.High, 1);
            Check(!Heard(IncidentUrgency.Moderate) && !Heard(IncidentUrgency.High) &&
                Heard(IncidentUrgency.Critical) && Heard(IncidentUrgency.Moderate, 1), "Priority or expiry failed.");
            gate.Begin(IncidentUrgency.Critical, 2);
            Check(!Heard(IncidentUrgency.High, 1), "A lower warning cut a critical alarm.");
            gate = default;
            Check(gate.Allows(east, east, IncidentUrgency.Moderate, false, 0), "Outgoing front suppressed a new seat.");
            east.ActiveMask = 0;
            Check(!gate.Allows(east, east, IncidentUrgency.High, false, 0), "Inactive seat received a warning.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void LaunchReportsRespectDisclosedMountAndViewer()
        {
            // Keep the receiver and outcome fixed while permission and mount vary.
            ListenerEvent.Timbre Report(Hull hull, Side faction, int source = 1, bool cut = false)
            {
                var shooter = new Contact { Id = 1, Seat = 1, Kind = hull, Health = 1, Sighting = 1 };
                var target = new Contact { Id = 2, Health = 1 };
                var shot = new BattleEvent { Source = source, Target = 2, Tick = 1, Serial = 1, Outcome = RidgeImpactOutcome.Hull, Damage = 1 };
                var report = new DuelView { Map = Arena.Ridge, Tick = 1, EventSerial = 1, Events = new[] { shot },
                    Units = new[] { shooter, target } }.PairedView(east: faction);
                var cue = ListenerEvent.Hit(report, null, 0);
                Check(cue.Allows(report) == (source != 0), "Redaction and a forged source were conflated.");
                return cue.Launch(cut ? report.WithEvents(report.Events) : report);
            }
            Check(Report(Hull.Patrol, Side.Custodians) == ListenerEvent.Timbre.Light &&
                Report(Hull.Patrol, Side.FarShore) == ListenerEvent.Timbre.Rail &&
                Report(Hull.Heavy, Side.Custodians) == ListenerEvent.Timbre.Heavy &&
                Report(Hull.Heavy, Side.FarShore) == ListenerEvent.Timbre.Heavy &&
                Report(Hull.Heavy, Side.FarShore, -1) == ListenerEvent.Timbre.Silent &&
                Report(Hull.Patrol, Side.Custodians, 0) == ListenerEvent.Timbre.Silent &&
                Report(Hull.Patrol, Side.Custodians, cut: true) == ListenerEvent.Timbre.Silent,
                "A launch used an indistinct, hidden or stale report.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void HiddenRequestsCannotProbeOrPerturbTheVoicePool()
        {
            // Staged privacy control. Compare against omitting the forbidden
            // requests entirely, including when an admission would be near/full.
            const int tick = 12;
            var gun = new Contact { Id = 1, Health = 1, Seat = 1, Sighting = 1 };
            var body = new Contact { Id = 2, Health = 1 };
            var later = new Contact { Id = 3, Health = 1, Seat = 1, Sighting = 2, SeenFrom = tick, SeenAfter = 2 };
            BattleEvent Shot(int serial, int source, int target = 2, bool loss = false) =>
                new() { Tick = tick, Serial = serial, Source = source, Target = target, Outcome = RidgeImpactOutcome.Hull, Damage = 1, Lethal = loss };
            // -1 is the game redaction. Row seven separately stages invalid source zero.
            var rows = new[] { Shot(1, -1), Shot(2, later.Id), Shot(3, gun.Id, 4), Shot(4, gun.Id),
                Shot(5, later.Id), Shot(6, -1, 4, true), Shot(7, 0) };
            var view = new DuelView { Tick = tick, Units = new[] { gun, body, later }, EventSerial = rows.Length,
                Events = rows, Features = new[] { new RidgeFeature { Seen = false } } }.PairedView();
            var other = view.WithEvents(view.Events);
            other.SwitchPairedViewer(1);
            var cursor = new RidgeEffects.EventCursor();
            cursor.Begin(view);
            var receipt = cursor.Unread(view, BattleEvent.PresentationTicks);
            var cues = new ListenerEvent[rows.Length];
            while (receipt.Read(out var shot, out int row))
            {
                Check(row == shot.Serial - 1, "Listener read another event.");
                cues[row] = ListenerEvent.Hit(view, null, row);
            }
            cursor.Accept(receipt);
            Check(!cursor.Unread(view, BattleEvent.PresentationTicks).Read(out _, out int none) && none == -1,
                "A held report replayed a listener event.");

            int pair = RidgeEffects.VoicesPerClass;
            RidgeEffects.VoiceSet Bank() => new(3 * pair, _ => throw new InvalidOperationException("Stole a voice."));
            var omitted = Bank();
            var mixed = Bank();
            void Hidden(Vector3 point)
            {
                Check(mixed.Reserve(view, cues[0], point, true) == null && mixed.Reserve(view, cues[1], point, true) == null &&
                    mixed.Reserve(view, cues[2], point) == null && mixed.Reserve(view, cues[2], point, true) == null &&
                    mixed.Reserve(view, cues[6], point, true) == null && mixed.Reserve(view, cues[6], point) == null &&
                    mixed.Reserve(view, ListenerEvent.Site(view, 0), point) == null &&
                    mixed.Reserve(other, cues[3], point, true) == null && mixed.Reserve(other, cues[5], point) == null &&
                    mixed.Reserve(view.WithEvents(view.Events), cues[3], point) == null && mixed.Count == omitted.Count,
                    "A redacted, stale, unseen or foreign request probed the pool.");
            }
            void Play(int row, bool launch, Vector3 point, int expected)
            {
                Check(mixed.Reserve(view, cues[row], point, launch) == expected &&
                    omitted.Reserve(view, cues[row], point, launch) == expected, "Disclosed admission changed.");
            }
            Hidden(Vector3.zero);
            Play(3, true, Vector3.zero, pair - 1);
            Play(0, false, Vector3.zero, 2 * pair - 1);
            Hidden(Vector3.zero);
            Play(4, true, Vector3.right * 10, 0);
            Play(1, false, Vector3.right * 10, pair);
            Play(5, false, Vector3.zero, 3 * pair - 1);
            Hidden(Vector3.right * 20);
            for (int i = 0; i < 3 * pair; i++)
                Check(mixed[i] == omitted[i], "A forbidden request altered an occupied slot.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void PublicTerrainAttenuatesWithoutSilencingAndPanFollowsTheLens()
        {
            // Find a broad, dry crest in the current survey without consulting
            // the mixer. A metre profile checks the entire raised ray, while
            // the low ray must be buried across the middle of the same 48 m.
            var map = RidgeMap.Reference;
            const int lift = 20000;
            (Vector3 Point, Vector3 Eye) Profile()
            {
                const int run = 48000, step = 1000;
                for (int y = map.MainY - run; y > map.ShelfTop; y -= run / 2)
                for (int x = RidgeLayout.OriginX - map.LandMargin; x + run <= RidgeLayout.OriginX + map.LandMargin; x += run / 4)
                {
                    int source = map.Grade(x, y) + 100, lens = map.Grade(x + run, y) + 2000;
                    if (map.Grade(x + run / 2, y) <= (source + lens) / 2 + 100) continue;
                    bool fits = true;
                    for (int d = 0; d <= run; d += step)
                    {
                        int ground = map.Grade(x + d, y);
                        double t = (double)d / run, lowRay = source + t * (lens - source);
                        if (ground <= RidgeCoast.Water || map.TidalSupport(x + d, y, out _) ||
                            ground >= lowRay + lift * t - 50 ||
                            (Math.Abs(d - run / 2) <= 3000 && ground <= lowRay + 100))
                        {
                            fits = false;
                            break;
                        }
                    }
                    if (fits)
                        return (RidgeField.World(x, y, map.Station) + Vector3.up * (source * .001f),
                            RidgeField.World(x + run, y, map.Station) + Vector3.up * (lens * .001f));
                }
                throw new InvalidOperationException($"No dry crest with a clear raised ray on {map.Code}.");
            }
            var (point, eye) = Profile();
            var projected = new Vector3(.25f, .5f, 35);
            var low = RidgeEffects.VoiceMix(map, point, eye, projected);
            var high = RidgeEffects.VoiceMix(map, point, eye + Vector3.up * (lift * .001f), projected);
            var right = RidgeEffects.VoiceMix(map, point, eye + Vector3.up * (lift * .001f), projected + Vector3.right * .5f);
            var behind = RidgeEffects.VoiceMix(map, point, eye, new Vector3(.25f, .5f, -35));
            var reverse = RidgeEffects.VoiceMix(map, eye, point, projected);
            Check(low.Gain > 0 && low.Gain < high.Gain && low.Gain == behind.Gain && reverse.Gain == low.Gain,
                $"Public crest {map.Code} {point} to {eye}: low={low.Gain}, high={high.Gain}, behind={behind.Gain}, reverse={reverse.Gain}.");
            Check(high.Pan < 0 && right.Pan == -high.Pan && behind.Pan == right.Pan && high.Gain == right.Gain,
                "Held cue did not follow the lens.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void OfflinePullCannotOpenARealTimeThread()
        {
            float[] samples = { .3f, -.2f };
            float[] other = (float[])samples.Clone();
            WatchAudioGate.Pulling = true;
            try
            {
                bool passed = true;
                var audioThread = new Thread(() => passed = WatchAudioGate.Pass(other));
                audioThread.Start();
                audioThread.Join();
                Check(!passed && other[0] == 0 && other[1] == 0, "A live thread inherited a capture permit.");
                Check(WatchAudioGate.Pass(samples) && samples[0] == .3f && samples[1] == -.2f,
                    "Offline samples lost.");
                Check(!WatchAudioGate.Pass(other), "Silence counted as a combat source.");
            }
            finally { WatchAudioGate.Pulling = false; }
            Check(!WatchAudioGate.Pass(samples) && samples[0] == 0 && samples[1] == 0, "Gate remained open.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CombatEvidenceRequiresSourceActivityAndMixedSignalInTheSamePull()
        {
            var stats = new WatchCombatAudio.Evidence();
            Check(stats.Result() == ("unavailable", "no-output-format"), "Unknown output format.");
            stats.Channels = 2;
            stats.Rate = 48000;
            Check(stats.Result() == ("unavailable", "renderer-declined"), "Missing renderer.");
            stats.Started = true;
            stats.Voices = RidgeEffects.VoicesPerClass;
            Check(WatchCombatAudio.SingleEndpoint(1, 0, 0) && WatchCombatAudio.SingleEndpoint(0, 1, 0) &&
                !WatchCombatAudio.SingleEndpoint(1, 1, 0) && !WatchCombatAudio.SingleEndpoint(2, 0, 0) &&
                !WatchCombatAudio.SingleEndpoint(0, 1, 1) && !WatchCombatAudio.SingleEndpoint(0, 0, 0),
                "Watch accepted an ambiguous filter binding.");
            Check(stats.Result() == ("failed", "invalid-gate-layout"), "Unbound listener credited.");
            stats.Isolated = true;
            // Watch owns this pure control. Independent maxima, unrelated site
            // sounds and a missing listener must never substantiate combat.
            // Revisit if the source gate or offline render boundary changes.
            var slots = new WatchCombatAudio.Voice[RidgeEffects.VoicesPerClass];
            // A combat receipt with zero low word is still a combat voice.
            const long wide = 1L << 32;
            var probe = new WatchCombatAudio.Pool();
            var voice = new WatchCombatAudio.Voice();
            probe.Bind(ref voice, 0, 0, 1, new BattleEvent { Serial = wide, Tick = 1, Source = 1, Target = 2, Outcome = RidgeImpactOutcome.Hull, Damage = 1 });
            voice.Playing = voice.Gated = true;
            Check(voice.Serial == wide && voice.Concurrent, "Wide event misidentified as a site sound.");
            probe.Release(ref voice);
            Check(!voice.Concurrent && voice.Serial == 0, "Retired event kept its voice.");
            var signal = new[] { -.3f, .15f };
            stats.Observe(Array.Empty<float>(), slots, true);
            Check(stats.Result() == ("failed", "no-samples"), "Empty mixer credited.");
            slots[0].Playing = slots[0].Gated = true;
            stats.SitePlays++;
            stats.Observe(signal, slots, true);
            Check(stats.Result() == ("untested", "no-combat") && stats.SignalPulls == 0, "Site sound credited.");
            stats.Plays = 2;
            slots[0].Serial = 1;
            slots[1].Serial = 2;
            slots[1].Playing = slots[1].Gated = true;
            stats.Observe(new float[2], slots, true);
            var missing = stats;
            missing.ListenerPulls = 0;
            missing.Observe(signal, slots, false);
            Check(missing.SourcePulls > 0 && missing.SignalPulls == 0 &&
                missing.Result() == ("failed", "missing-listener-signal"), "Desk source substituted for listener.");
            stats.Observe(signal, slots, false);
            slots[0].Gated = slots[1].Playing = false;
            stats.Observe(signal, slots, true);
            Check(stats.Result() == ("failed", "silent-combat") && stats.Cues == 0,
                "Silent, disjoint or missing listener activity credited.");
            slots[0].Gated = true;
            stats.Observe(signal, slots, true);
            Check(stats.Result() == ("signal", "none") && stats.MaxPlaying == 2 && stats.MaxMixed == 2 &&
                stats.OverlapPulls == 0 && stats.SignalPulls == 1 && stats.Cues == 1, "Independent peaks credited.");
            slots[1].Playing = true;
            stats.Observe(signal, slots, true);
            Check(stats.SourcePulls == 4 && stats.ListenerPulls == 4 &&
                stats.OverlapPulls == 1 && stats.SignalPulls == 2 && stats.Cues == 2 &&
                stats.Peak == .3f && stats.Samples == 12 && stats.Pulls == 7, "Correlated gates missing.");
            foreach (var bad in new[] { 1f, -1f, float.NaN, float.PositiveInfinity })
            {
                var invalid = stats;
                invalid.Observe(new[] { bad, .1f }, slots, true);
                Check(invalid.Result().Status == "failed", "Clipped or invalid mixer output credited.");
            }
        }
    }
}
