#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        private static Stack<(int X,int Y)> StagedTurns() => new(new[] { (9,13), (8,11), (3,7) });

        // Compare the owned route against the archive's path grammar.
        // A round trip alone cannot catch a reversal in both directions.
        internal static void CheckActorPathCodec()
        {
            var source=new Unit(1,0,Hull.Scout,0,0,Side.FarShore);
            var target=new Unit(1,0,Hull.Scout,0,0,Side.FarShore);
            void Check(Stack<(int X,int Y)>? plan)
            {
                source.SetPath(plan);
                var row=source.ArchiveReport();
                using var emitted=new MemoryStream();
                using(var output=new BinaryWriter(emitted)) Unit.Route.Transfer(new MatchStream(output),source,ref row);
                using var expected=new MemoryStream();
                using(var output=new BinaryWriter(expected)) new MatchStream(output).Path(plan);
                var bytes=expected.ToArray();
                if(!bytes.SequenceEqual(emitted.ToArray()))
                    throw new InvalidOperationException("Actor route changed the saved point sequence.");

                using var input=new BinaryReader(new MemoryStream(bytes));
                var decoded=target.ArchiveReport();
                Unit.Route.Transfer(new MatchStream(input),target,ref decoded);
                target.RestoreReport(decoded);
                var path=target.Path;
                if(input.BaseStream.Position!=input.BaseStream.Length ||
                    (plan==null ? path!=null : path==null || !path.OwnedBy(target) || !path.SequenceEqual(plan)))
                    throw new InvalidOperationException("Actor route lost its owner, presence or order.");
            }

            Check(null);
            Check(new());
            Check(new Stack<(int X,int Y)>(new[]{(2,3)}));
            Check(StagedTurns());
            var words=StagedTurns().ToArray();
            source.SetPreparedPath(words);
            words[0]=default;
            var saved=source.Path!.ToArray();
            saved[0]=default;
            if(!source.Path!.SequenceEqual(StagedTurns())) throw new InvalidOperationException("Route borrowed scratch");
            var reused=source.Path!;
            reused.Clear();
            reused.Push((1,2));
            reused.Push((3,4));
            reused.Pop();
            if(reused.Peek()!=(1,2)) throw new InvalidOperationException("Inline goal overwritten");
            source.SetPreparedPath(StagedTurns().ToArray());
            var held=target.Path;
            try
            {
                target.RestoreReport(source.ArchiveReport());
                throw new InvalidOperationException("Accepted another actor's writable route.");
            }
            catch(InvalidOperationException error) when(error.Message=="Foreign actor route.") { }
            if(target.Path!=held) throw new InvalidOperationException("Rejected route replaced the decoded path.");
            Check(null);
        }

        // Replace only the actor graph at the same tick. The rest of the
        // match is untouched, so subsequent real orders exercise every link.
        internal byte[] ActorBytes()
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            ActorState(new MatchStream(writer));
            writer.Flush();
            return bytes.ToArray();
        }

        internal void ReadActorBytes(byte[] bytes)
        {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            ActorState(new MatchStream(reader));
            if (reader.BaseStream.Position != bytes.Length) throw new InvalidDataException("Extra actor rows.");
        }

        internal bool ReplaceActors()
        {
            var original = units.ToArray();
            var bytes = ActorBytes();
            if (!original.SequenceEqual(units) || !ActorBytes().SequenceEqual(bytes)) return false;
            ReadActorBytes(bytes);
            return !original.Intersect(units).Any() && ActorBytes().SequenceEqual(bytes) &&
                units.Count(u=>u.Room!=null)==quarters.Count &&
                quarters.All(q => Find(q.Host.Id) == q.Host && q.Host.Room==q && q.Guests.All(g => Find(g.Crew.Id) == null)) &&
                houseLifts.All(h => Find(h.Mover.Id) == h.Mover &&
                    Find(h.Lot.Id) == (h.Mover.Detail.Load == 0 ? h.Lot : null)) &&
                clinicFeeds.SelectMany(x => x).All(p => Find(p.Site.Id) == p.Site);
        }

        internal void CheckRoomLifetime()
        {
            var host=units.First(u=>u.Kind==Hull.Base);
            var room=new Quarters(host);
            quarters.Add(room);
            try
            {
                _=new Quarters(host);
                throw new InvalidOperationException("Accepted duplicate shelter host");
            }
            catch(InvalidDataException) { }
            if(host.Room!=room) throw new InvalidOperationException("Duplicate room replaced an occupant");
            ShelterStep();
            if(host.Room!=null || quarters.Count!=0) throw new InvalidOperationException("Closed shelter stayed attached");
            quarters.Add(new Quarters(host) { Hold=true });
            if(!ReplaceActors()) throw new InvalidOperationException("Reopened shelter lost on restore");
        }

        // Staged private state never represented by a seat packet.
        internal bool ActorMemoryFixture()
        {
            var worker = units.First(u => u.Kind == Hull.Worker);
            CrewCredit(worker);
            worker.Health = worker.Maximum / 2;
            CrewDamage(worker);
            worker.Health = worker.Maximum;
            CrewRepair(worker);
            var crew = worker.Crew!;
            var stations = Enumerable.Range(0, crew.Capacity).Select(i => crew.Station(i)).ToArray();
            var site = RidgeAdd(1, Hull.Clinic, (0, 0));
            clinicFeeds[1].Add(new ClinicFeed { Site = site, Staffed = true, Charge = 3, Partner = 2 });
            worker.X += 0.123456789;
            worker.Y -= 0.987654321;
            worker.Stats = worker.SiteTerms = worker.RepairTerms = Config;
            worker.SetPath(StagedTurns());
            site.SetPath(new Stack<(int, int)>());
            units[0].SetPath(null);
            if (!ReplaceActors()) return false;
            var restored = Find(worker.Id)!;
            return restored.X == worker.X && restored.Y == worker.Y &&
                restored.Stats != null && restored.Stats == restored.RepairTerms && restored.Stats == restored.SiteTerms &&
                restored.Path!.SequenceEqual(worker.Path!) && Find(site.Id)!.Path?.Count == 0 && units[0].Path == null &&
                restored.Crew != crew && restored.Crew!.Info.Equals(crew.Info) && crew.Info.Replacements > 0 &&
                stations.Distinct().Count() > 1 && stations.SequenceEqual(
                    Enumerable.Range(0, crew.Capacity).Select(i => restored.Crew.Station(i)));
        }
    }

    public static partial class DuelChecks
    {
        internal static void ActorStateChecks()
        {
            // Artificial codec-only graphs and rejected payloads never enter
            // a live simulation or become a recorded gameplay condition.
            Scenario.Isolated(() => Require(DeployedMatch().ActorMemoryFixture(),
                "Lost casualty ring, clinic, path, terms or sub-millimetre position"));
            var d = DeployedMatch();
            int home = Own(d, 0, Hull.Base).Id, worker = Own(d, 0, Hull.Worker).Id;
            d.StageDoor(home, worker, loaded: true);
            Order(d, 0, Maneuver.HoldPost, home, 1);
            Order(d, 0, Maneuver.Shelter, worker, home);
            Until(d, Rate * 4, () => d.View(0).Residents.Length == 1, "Actor snapshot admission");
            Order(d, 0, Maneuver.Evacuate, home, worker);
            Require(d.ReplaceActors() && Actor(d, 0, home).HoldPost && d.View(0).Residents.Single().Leaving,
                "Restored host lost its guest or exit order");
            d.Step();
            Require(Actor(d, 0, worker).Cargo == 3 && d.View(0).Evacuated == 1, "Restored guest failed to leave once");

            var cfg = Preset((GridField("startAlloy"), 0), (GridField("startingWorkers"), 1),
                (GridField("startingGuards"), 1), (GridField("deployTicks"), 3));
            d = DeployedMatch(cfg);
            home = Own(d, 0, Hull.Base).Id;
            int donor = Own(d, 0, Hull.Patrol).Id;
            d.StrikeSite(Own(d, 0, Hull.Worker).Id);
            d.Step();
            d.StageDoor(home, donor);
            Order(d, 0, Maneuver.Train, home, (int)Hull.Worker, donor);
            int ticket = Actor(d, 0, home).Jobs.Single().Id;
            var plugs = d.PlugDoors(home);
            Order(d, 0, Maneuver.CancelJob, home, ticket);
            d.Step();
            Require(d.ReplaceActors() && Actor(d, 0, home).State == Work.Blocked &&
                d.View(0).Cancelled.DonorId == donor && d.View(0).HonourRoll.Length == 1,
                "Lost casualty, blocked donor or cancellation");
            d.StrikeSite(plugs[0]);
            d.Step();
            Require(Actor(d, 0, donor).Veteran == 1 && Actor(d, 0, home).Queued == 0 && d.View(0).Stock == 0,
                "Restored donor changed veteran or payment");

            var (road, mover, near, far, lot) = ProjectRoad(0, Hull.Mover);
            var before = Actor(road, 0, lot).Detail;
            ProjectOp(road, 0, mover, FieldOp.MoveShop, lot);
            Advance(road, 22);
            Require(Actor(road, 0, lot).Detail.Offline && road.ReplaceActors(), "Lost shared lot during packing");
            Until(road, 600, () => Actor(road, 0, mover).Detail.Load == lot, "Actor snapshot freight pickup");
            Require(road.ReplaceActors(), "Packed shop was still deployed");
            // A rejected detour through the solid origin crane must preserve
            // the loaded route. Budget travel and actual lowering separately.
            var origin = Actor(road, 0, near);
            Require(!Go(road, 0, mover, origin.X, origin.Y), "Loaded mover entered the origin crane");
            var cargo = Actor(road, 0, mover).Detail;
            Require(cargo.Mode == FieldOp.Relocate && cargo.Destination == far && cargo.Load == lot,
                "Restored mover lost its load or receiver");
            int travel = HaulTicks(road, 0, mover);
            Until(road, travel, () => Actor(road, 0, mover).Detail.Mode == FieldOp.Unload,
                "Restored mover failed to reach the receiving crane");
            var landing = Actor(road, 0, mover).Detail;
            Require(landing.Load == lot && landing.Left == road.Config.Duration(cargo.Payload) &&
                !road.View(0).Units.Any(u => u.Id == lot), "Packed shop released before unloading");
            Advance(road, landing.Left - 1);
            Require(Actor(road, 0, mover).Detail.Load == lot, "Restored mover released its shop early");
            road.Step();
            var shop = Actor(road, 0, lot);
            var crane = Actor(road, 0, far);
            Require(Actor(road, 0, mover).Detail.Load == 0 && shop.Detail.Equals(before) &&
                RidgeActions.LiftReach(crane.X, crane.Y, shop.X, shop.Y) &&
                road.View(0).Layout.Structures.Count(s => s.Id == lot) == 1,
                "Restored freight lost the original shop detail, destination or single release");

            Scenario.Probe(SnapshotFields);
            Scenario.Isolated(()=>DeployedMatch().CheckRoomLifetime());
            Scenario.Isolated(RejectActorHeaders);
            Console.WriteLine("PASS actor state: private crew, clinic, paths, guests, refit, packing, release and corrupt references");
        }

        private static void RejectActorHeaders()
        {
            // The roster begins with its size, then a positive identity, a
            // seat and a hull. A reference has no legal target at this point.
            foreach (var (word, invalid) in new[] { (0, int.MaxValue), (1, 0), (1, -1), (1, int.MinValue),
                (2, RidgeCapacity.PairedSeats), (3, 256) })
            {
                var bad = DeployedMatch();
                byte[] bytes = bad.ActorBytes();
                using var writer = new BinaryWriter(new MemoryStream(bytes));
                writer.BaseStream.Position = word * sizeof(int);
                writer.Write(invalid);
                try { bad.ReadActorBytes(bytes); }
                catch (InvalidDataException) { continue; }
                throw new InvalidOperationException($"Accepted invalid actor header word {word} = {invalid}");
            }
        }
    }
}
