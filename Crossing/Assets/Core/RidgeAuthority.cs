#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // The named phase owns writes until the next boundary. Reads see all
    // preceding writes, including earlier movers in Travel. A phase is never
    // permission to retain a query across a mutation within the same phase.
    internal enum RidgePhase : byte
    {
        Idle, Command,  // orders, reservations, paused edits
        Clock,          // prior light, tick and expired events
        Grid,           // surviving facilities and held work
        Pursuit, Travel,// targets, then sequential poses and collisions
        Combat,         // volleys from all seats, then damage
        Features, Engineering, // damaged features, works and passages
        Casualties,     // crew, jobs, survivors and vacated lots
        Shelter, Escort, Works,
        Observation,    // rebuilt walls and first seat memory
        Allocation,     // current budgets and held flags
        Victory,        // all seats' survivors after the same volley
        Economy,        // per seat, civic through landmarks
        Work,           // actors present at pass entry, including training
        Research,       // study and discovery
        FinalObservation, Standing, Intents, End
    }

    public sealed partial class Duel
    {
        // These tokens are local to this Duel. A restored match, a branch
        // and a rematch own fresh derived data. Never serialize these tokens
        // or use them to infer the archive's applied input count.
        internal RidgePhase Phase { get; private set; }
        internal long Operation { get; private set; }
        internal long Revision { get; private set; }
        internal event Action<RidgePhase>? PhaseChanged;
        // A query epoch is deliberately broader than any one reader's inputs.
        // Physical writes and roster edits have independent versions, so a
        // new pickup, rally or queue entry need not invalidate a sensor.
        private struct QueryDependencies
        {
            internal ulong Optics, Concealment;
            internal WeaponProjection[]? North;
            internal NorthTravel? Moving;
        }
        private QueryDependencies dependencies;

        private readonly struct SensorStamp
        {
            private readonly Duel owner;
            private readonly RidgeMap terrain;
            private readonly int rules, active, tick;
            private readonly ulong membership, position, vitality, optics;

            internal SensorStamp(Duel game)
            {
                owner=game;
                terrain=game.CurrentPassages;
                rules=game.ConfigRevision;
                active=game.ActiveMask;
                tick=game.Tick;
                membership=game.units.MembershipVersion;
                position=game.units.Hot.PositionVersion;
                vitality=game.units.Hot.VitalVersion;
                optics=game.dependencies.Optics;
            }

            internal bool Matches(Duel game) => Matches(game,game.units.Hot.PositionVersion);

            // Only the ordered travel journal may account for a later write.
            internal bool Matches(Duel game,ulong recordedPosition) => owner==game && tick==game.Tick &&
                optics==game.dependencies.Optics && rules==game.ConfigRevision &&
                active==game.ActiveMask && membership==game.units.MembershipVersion &&
                position==recordedPosition && vitality==game.units.Hot.VitalVersion &&
                terrain==game.CurrentPassages;
        }

        // Explicit fixture edits, restoration and replacement can change
        // visibility without a command or an intervening simulation tick.
        internal void InvalidateDerived()
        {
            Revision++;
            dependencies.Optics++;
        }

        // Called by the direct writer and by execution of queued legs.
        // A scout can start or stop scanning while its centre stays put.
        // Signal changes also have a roster version, including script edits.
        private void FinishDependencies(int seat,Directive order,bool accepted,Unit? scanner,bool queued,bool localSight)
        {
            if(!accepted || queued) return;
            if(scanner!=null || order.Action==Maneuver.Face) dependencies.Concealment++;
            if(localSight || order.Action is Maneuver.Signal or Maneuver.Face or Maneuver.Pause or
                Maneuver.Step or Maneuver.Train or Maneuver.CancelJob or Maneuver.Maintain or
                Maneuver.RallyNode) return;
            // Unclassified orders, including deployment and scope changes,
            // must reestablish sensor eligibility before another query.
            dependencies.Optics++;
        }
        internal bool SameFixture(Duel other) => map == other.map &&
            layout.Fingerprint == other.layout.Fingerprint && layout.WorldScale == other.layout.WorldScale &&
            layout.FreePlacement == other.layout.FreePlacement &&
            Participants.SameAs(other.Participants) && SameStarts(other) && ActiveMask == other.ActiveMask &&
            Solo == other.Solo && Tick == other.Tick &&
            Paused == other.Paused && BothReady == other.BothReady;

        private bool SameStarts(Duel other)
        {
            if (Participants.Paired) return StartDraw == other.StartDraw;
            for (int seat = 0; seat < SeatCount; ++seat)
                if (!Deployment![seat].Equals(other.Deployment![seat])) return false;
            return true;
        }

        private void EnterPhase(RidgePhase phase,bool sameOrigins=false)
        {
            // A publisher can skip an entire committed position, including
            // one between two commands while the clock is stopped.
            if (sightings != null && (phase is RidgePhase.Command or RidgePhase.Clock))
                CheckSkippedSightings();
            // A quiet field may skip the next grid build entirely.
            if(Phase==RidgePhase.Travel)
            {
                candidates?.ReleasePassengers();
                dependencies.Moving?.End();
            }
            long previous=Revision;
            // The phase writer owns temporary rows. Origin and contact
            // validity are independent of that scratch lifetime. Recheck
            // after pursuit, combat and works, study and standing orders.
            if(phase is RidgePhase.Travel or RidgePhase.Work or RidgePhase.Intents or RidgePhase.FinalObservation ||
                phase==RidgePhase.Idle && Phase!=RidgePhase.Command) dependencies.Optics++;
            Phase = phase;
            Revision++;
            if (phase==RidgePhase.Command || sameOrigins) candidates?.CarryOrigins(previous,Revision);
            PhaseChanged?.Invoke(phase);
        }

        // History belongs to the presentation stream. Never retain a Unit,
        // report or hidden position. Only IDs disclosed by a contact or a
        // filtered event need another detection test during a gap.
        private Sightings?[]? sightings;
        private void CheckSkippedSightings()
        {
            // All observers see the same committed world before this command
            // or tick. Borrow one set of origins for the omitted publication.
            CandidateGrid? sensors = null;
            foreach (var observer in sightings!)
                if (observer?.Pending(this)==true)
                {
                    sensors = PrepareSensors();
                    break;
                }
            var eyes = new MapSight(sensors,stackalloc uint[sensors?.Words ?? 0]);
            foreach (var observer in sightings) observer?.CheckSkipped(this,eyes);
        }

        private sealed class Sightings
        {
            private readonly int seat;
            private int tick, through;
            private long operation, serial;
            // One-based observer slot, local to this viewer. A different
            // viewer may have overwritten the grid hint for the same actor.
            private Dictionary<int,(int Owner,Hull Kind,long Serial,int Since,int After,int Observer)> current = new(), next = new();

            internal Sightings(int seat) => this.seat = seat;

            internal void Commit(Duel game)
            {
                checkedScouts = false;
                screened.Clear();
                (current,next) = (next,current);
                next.Clear();
                tick = game.Tick;
                operation = game.Operation;
                through = game.shotSerial[seat];
            }

            // A contact cannot disappear between two destinations just
            // because they were issued separately. Carry only confirmed
            // history across the order, never a missed tick or volley.
            private bool checkedScouts;
            private readonly List<int> screened = new();

            internal void Retain(Duel game,Unit? scanner)
            {
                if (tick!=game.Tick || operation+1!=game.Operation || through!=game.shotSerial[seat]) return;
                if (scanner!=null && game.Config.Fog)
                {
                    if (game.CanSeeThrough(seat,scanner.Seat))
                    {
                        if (!Stationary(scanner)) LoseScan(game,scanner);
                    }
                    else if (current.ContainsKey(scanner.Id) && game.Concealed(scanner))
                    {
                        // A scout coming to rest can hide, or remain just
                        // visible to another stationary scan.
                        if (!game.SeenAfterRedirect(seat,scanner)) current.Remove(scanner.Id);
                        checkedScouts=false;
                    }
                }
                operation=game.Operation;
            }

            private void LoseScan(Duel game,Unit eye)
            {
                // Only disclosed scouts in cover between the two limits
                // could have depended on this observer's long scan. Reuse
                // their IDs until publication or a new concealment.
                if (!checkedScouts)
                {
                    screened.Clear();
                    foreach (var entry in current)
                        if (entry.Value.Kind==Hull.Scout && game.Find(entry.Key) is Unit scout && game.Concealed(scout))
                            screened.Add(entry.Key);
                    checkedScouts=true;
                }
                long scan=game.Config.ScanRadius, close=game.Config.CloseDetect;
                for (int i=screened.Count-1;i>=0;--i)
                {
                    int id=screened[i];
                    if (game.Find(id) is Unit scout)
                    {
                        long distance=RidgeSpan(eye.MapX,eye.MapY,scout.MapX,scout.MapY);
                        if (distance<=close*close || distance>scan*scan || game.SeenAfterRedirect(seat,scout)) continue;
                    }
                    current.Remove(id);
                    screened[i]=screened[screened.Count-1];
                    screened.RemoveAt(screened.Count-1);
                }
            }

            internal bool Pending(Duel game) =>
                (tick!=game.Tick || operation!=game.Operation) &&
                (current.Count!=0 || through!=game.shotSerial[seat]);

            internal void CheckSkipped(Duel game,MapSight eyes)
            {
                if (tick == game.Tick && operation == game.Operation) return;
                if (!game.layout.FreePlacement || game.BothReady)
                {
                    foreach (var entry in current)
                    {
                        var seen=entry.Value;
                        if(game.Find(entry.Key) is not Unit actor || actor.Seat!=seen.Owner ||
                            actor.Kind!=seen.Kind) continue;
                        // A stale or reused slot can only change search order.
                        // Disclosed still validates the live eye, geometry,
                        // range and concealment, then falls back on a miss.
                        if(seen.Observer!=0) eyes.Grid?.ResumeHint(actor.Id,seen.Observer);
                        if(!game.Disclosed(seat,actor,eyes)) continue;
                        seen.Observer=eyes.Grid?.ObserverHint(game,seat,actor) ?? 0;
                        next.Add(entry.Key,seen);
                    }

                    // A first volley can be the only disclosure before the
                    // next order or tick. Keep its visible endpoints under
                    // the same loss checks as already published contacts.
                    if (through != game.shotSerial[seat])
                        foreach (var shot in game.recentShots[seat])
                            if (shot.Serial > through)
                            {
                                ObserveEndpoint(game,shot.Source,eyes);
                                ObserveEndpoint(game,shot.Target,eyes);
                            }
                }
                Commit(game);
            }

            private void ObserveEndpoint(Duel game,int id,MapSight eyes)
            {
                if (id > 0 && !next.ContainsKey(id) && game.Find(id) is Unit actor &&
                    actor.Seat != seat && game.Disclosed(seat,actor,eyes))
                    next.Add(id,(actor.Seat,actor.Kind,0,game.Tick,through,
                        eyes.Grid?.ObserverHint(game,seat,actor) ?? 0));
            }

            internal void Publish(Duel game,DuelView report)
            {
                var rows=report.Selection;
                for(int i=0;i<rows.Count;i++)
                {
                    var actor=rows.At(i);
                    if (actor.Seat == seat) continue;
                    // A captured actor can retain both its ID and hull.
                    // Never attach its former owner's event history.
                    if (!current.TryGetValue(actor.Id,out var seen) || seen.Owner != actor.Seat || seen.Kind != actor.Kind)
                        seen = (actor.Seat,actor.Kind,0,report.Tick,through,0);
                    // An endpoint lost before publication consumes no serial.
                    if (seen.Serial == 0) seen.Serial = checked(++serial);
                    rows.Stamp(i,seen.Serial,seen.Since,seen.After);
                    next.Add(actor.Id,seen);
                }
                Commit(game);
            }
        }
    }

    // A stopped development fixture owns its own reconstruction recipe.
    // Rebuild from the original survey and inputs, never from occupied walls
    // or another match's derived state. The old match remains usable if a
    // preflight, reconstruction or validation fails.
    public sealed class RidgeFixture
    {
        private readonly Func<RidgeScaleSnapshot,Duel> reconstruct;
        private readonly RidgeScaleSnapshot original;
        private bool replacing;
        public Duel Current { get; private set; }
        public long Generation { get; private set; }
        public event Action<RidgeScaleSnapshot>? Replacing;
        public event Action<Duel>? Replaced;

        public RidgeFixture(RidgeScaleSnapshot initial, Func<RidgeScaleSnapshot,Duel> reconstruct)
        {
            this.reconstruct = reconstruct ?? throw new ArgumentNullException(nameof(reconstruct));
            original = initial ?? throw new ArgumentNullException(nameof(initial));
            Current = Build(initial);
        }

        private static bool Stopped(Duel game) => game.Phase == RidgePhase.Idle &&
            !game.StepPending && (game.Tick == 0 || game.Paused || game.Winner >= 0);

        private Duel Build(RidgeScaleSnapshot scale)
        {
            var next = reconstruct(scale);
            if (next == null || next.Map != Arena.Ridge || !ReferenceEquals(next.Scale, scale) || !Stopped(next))
                throw new InvalidOperationException("Reconstruction needs a stopped match with the requested scale.");
            return next;
        }

        public void Reset(long expectedGeneration) => Replace(original, expectedGeneration);
        public void Replace(RidgeScaleSnapshot scale, long expectedGeneration)
        {
            if (scale == null) throw new ArgumentNullException(nameof(scale));
            if (replacing || Generation != expectedGeneration || !Stopped(Current))
                throw new InvalidOperationException("Stale or running fixture.");
            replacing = true;
            try
            {
                long revision = Current.Revision;
                Replacing?.Invoke(scale);
                var next = Build(scale);
                if (ReferenceEquals(Current,next) || !Current.SameFixture(next) ||
                    Current.Revision != revision || !Stopped(Current))
                    throw new InvalidOperationException("Reconstruction did not reproduce the stopped position.");
                var previous = Current;
                Current = next;
                Generation++;
                try { Replaced?.Invoke(next); }
                catch
                {
                    Current = previous;
                    Generation--;
                    throw;
                }
            }
            finally { replacing = false; }
        }
    }
}
