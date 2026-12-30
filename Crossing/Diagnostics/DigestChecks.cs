#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal void OffsetDigestRally(int id) => ++Find(id)!.RallyX;

        internal Stack<(int X,int Y)> StageDigestRoute(int id,bool reverse)
        {
            var plan=StagedTurns();
            if(reverse) plan=new Stack<(int X,int Y)>(plan);
            Find(id)!.SetPath(plan);
            return plan;
        }

        internal void OffsetDigestDonor(int site,bool position)
        {
            var donor=Find(site)!.Training.Peek().Donor!;
            if(position) donor.X+=0.125;
            else donor.RallyX++;
        }
    }

    public static partial class DuelChecks
    {
        internal static void DigestChecks()
        {
            // The survey is a diagnostic input. When a stand was first
            // requested is not. Exercise an actually cold pickup table and
            // retain a control that changes the recorded passage status.
            var map=RidgeMap.Generate(0, false, RidgeConfig.Standard.CoverCount);
            var before=EncodeDigestValue(map);
            Require(map.PickupRows==null,"Diagnostic read populated survey pickups");
            _=map.PickupAt(0,0);
            Require(map.PickupRows!=null && before.SequenceEqual(EncodeDigestValue(map)),
                "Pickup warmth changed the digest");
            var linked=map.OpenMask.IsEmpty ? PassageBoard(m=>!m.OpenMask.IsEmpty,"closure digest") : map;
            Require(!EncodeDigestValue(linked).SequenceEqual(EncodeDigestValue(linked.WithPassages(default))),
                "A real closure disappeared from the digest");
            var empty=EncodeDigestValue(default(PassageSet));
            for(int i=0;i<PassageSet.WordCount(RidgeMap.MaxPassages);i++)
            {
                int id=Math.Min((i+1)*64,RidgeMap.MaxPassages)-1;
                var high=PassageSet.Only(id);
                Require(!high.IsEmpty && !empty.SequenceEqual(EncodeDigestValue(high)) &&
                    empty.SequenceEqual(EncodeDigestValue(high.Without(id))),
                    $"Passage digest lost slot {id}");
            }
            ProjectionChecks();
            SealedCheckpoint();
            OrderedSites();
            OrderedRoute();
            UnsupportedCollections();
            NestedActor();
            var game=CapacityGame();
            CapacityStart(game);
            var crew=game.CapacityFixture(0,Hull.Worker,30);
            var original=Digest.Capture(game);
            void Same(Duel other,string phase)
            {
                var now=Digest.Capture(other);
                var drift=now.FirstOrDefault(kv=>!original.TryGetValue(kv.Key,out var old) || old!=kv.Value);
                Require(original.Count==now.Count && drift.Key==null,$"{phase} changed digest {drift.Key}");
            }
            var saved=game.SaveState();
            Same(game,"Writing a save");
            Require(game.ActorMembership.Indexed>0 &&
                new[]{"Health","RallyX","Training","Id"}.All(name=>original.ContainsKey("units[0]."+name)) &&
                new[]{"report","Room","training","columns","parked"}.All(name=>!original.ContainsKey("units[0]."+name)),
                "Missing logical actor fields or leaked actor storage");
            game.UseActorScan();
            game.OrderChanged+=_=>{};
            game.PhaseChanged+=_=>{};
            game.InvalidateDerived();
            game.View(0);
            game.View(1);
            Same(game,"Roster lookup, observers or previews");
            Same(Duel.RestoreState(saved),"Restore");
            var cold=Duel.RestoreState(saved);
            cold.OffsetDigestRally(crew[0]);
            var owner=Digest.Capture(cold);
            var changedCold=owner.Where(kv=>original[kv.Key]!=kv.Value).ToArray();
            Require(changedCold.Length==1 && changedCold[0].Key.EndsWith(".RallyX",StringComparison.Ordinal) &&
                Digest.Capture(Duel.RestoreState(cold.SaveState())).SequenceEqual(owner),
                "Cold owner field absent from digest or restore");
            game.DamagePost(crew[0],1);
            var changed=Digest.Capture(game).Where(kv=>original[kv.Key]!=kv.Value).ToArray();
            Require(changed.Length==1 && changed[0].Key.EndsWith(".Health",System.StringComparison.Ordinal),
                "Actor damage missing from diagnostic state");
            var scale=RidgeScale.Default;
            var wider=scale.With(new RidgeScaleEdit("CU-Base",width:scale.For(Side.Custodians,Hull.Base).Width+10));
            Require(Digest.Capture(AuthorityMatch(scale))["layout"]!=Digest.Capture(AuthorityMatch(wider))["layout"],
                "Different physical scale produced the same layout digest");
        }

        private static byte[] EncodeDigestValue(object value)
        {
            using var bytes=new MemoryStream();
            using var writer=new BinaryWriter(bytes);
            new Digest.Encoder(0).Write(writer,value,0);
            return bytes.ToArray();
        }

        private static void OrderedRoute()
        {
            var game=Match();
            game.Step();
            int id=Own(game,0,Hull.Worker).Id;
            var before=Digest.Capture(game);
            var plan=game.StageDigestRoute(id,false);
            var populated=Digest.Capture(game);
            var changes=populated.Where(kv=>kv.Value!=before[kv.Key]).ToArray();
            Require(plan.Count>1 && changes.Length==1 && changes[0].Key.EndsWith(".Path",StringComparison.Ordinal) &&
                changes[0].Value==Probe.Hash(EncodeDigestValue(plan)), "Route digest changed the archived stack order");
            var restored=Duel.RestoreState(game.SaveState());
            Require(populated.SequenceEqual(Digest.Capture(restored)), "Populated route changed on restore");
            var reversed=restored.StageDigestRoute(id,true);
            var reordered=Digest.Capture(restored).Where(kv=>kv.Value!=populated[kv.Key]).ToArray();
            Require(reordered.Length==1 && reordered[0].Key==changes[0].Key &&
                reordered[0].Value==Probe.Hash(EncodeDigestValue(reversed)), "Route digest missed a waypoint reversal");
        }

        private static void OrderedSites()
        {
            var sites=new[]{new RidgeSite(1,0,Hull.Tower,0,0),new RidgeSite(2,1,Hull.Tower,0,0)};
            var expected=EncodeDigestValue(sites);
            Require(expected.SequenceEqual(EncodeDigestValue(new RidgeMap.Rows<RidgeSite>(sites))) &&
                !expected.SequenceEqual(EncodeDigestValue(new RidgeMap.Rows<RidgeSite>(sites.Reverse().ToArray()))),
                "Map site encoding lost array type or order");
        }

        private static void UnsupportedCollections()
        {
            foreach(var unsupported in new object[]{new HashSet<int>{2,1},new RidgeMap.Rows<int>(new[]{2,1}),
                new HashSet<(int X,int Y)>{(2,1),(1,2)}})
            {
                try { EncodeDigestValue(unsupported); }
                catch(InvalidDataException error) when(error.Message.StartsWith("Unsupported collection ",StringComparison.Ordinal))
                { continue; }
                throw new InvalidOperationException("Accepted unsupported checkpoint collection");
            }
        }

        private static void NestedActor()
        {
            // A real refit removes the donor from the roster. The training
            // queue is now the only owner of both parts of its archive row.
            var game=Match(Preset((GridField("startAlloy"),0),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),1),(GridField("deployTicks"),3)));
            int site=Own(game,0,Hull.Base).Id, donor=Own(game,0,Hull.Patrol).Id;
            game.StrikeSite(Own(game,0,Hull.Worker).Id);
            game.Step();
            game.StageDoor(site,donor);
            Order(game,0,Maneuver.Train,site,(int)Hull.Worker,donor);
            var prior=Digest.Capture(game);
            Require(prior.SequenceEqual(Digest.Capture(Duel.RestoreState(game.SaveState()))),
                "Refit queue changed on restore");
            foreach(bool position in new[]{true,false})
            {
                game.OffsetDigestDonor(site,position);
                var now=Digest.Capture(game);
                var changed=now.Where(kv=>prior[kv.Key]!=kv.Value).ToArray();
                Require(changed.Length==1 && changed[0].Key.EndsWith(".Training",StringComparison.Ordinal),
                    $"Detached donor {(position ? "position" : "rally")} missing from training digest");
                prior=now;
            }
        }

        private static void SealedCheckpoint()
        {
            var game=Match(solo:true);
            using var history=game.Record(snapshotEvery:2,fingerprintEvery:1);
            var start=history.ProbeCheckpoint();
            game.Step();
            game.Step();
            var expected=game.SaveState();
            game.Step();
            var latest=history.ProbeCheckpoint();
            latest.Verify();
            Require(start.StartTick+2==latest.StartTick && latest.StartTick==latest.EndTick &&
                latest.InputCount==0 && latest.CheckpointCount==1 &&
                latest.Open(latest.EndTick).Game.SaveState().SequenceEqual(expected),
                "Diagnostic checkpoint used a later hash-only mark or live inputs");
        }

        private static void ProjectionChecks()
        {
            var map=RidgeWatch.LiveBoard(68231,false,false);
            var watch=RidgeWatch.LiveControl(Side.FarShore,map,0);
            var control=RidgeWatch.LiveControl(Side.FarShore,map,0).Match;
            var work=new Probe.Projection();
            var game=watch.Match;
            const int steps=3;
            for(int i=0;i<steps;i++)
            {
                game.WatchTick();
                control.WatchTick();
                work.Observe(watch);
                var packets=work.Oracle(game);
                Require(game.SaveState().SequenceEqual(control.SaveState()),"Projection changed the match");
                if(i==steps-1)
                    Require(packets.SequenceEqual(Enumerable.Range(0,control.SeatCount)
                        .Select(seat=>Probe.Hash(Packet(control.View(seat))))),"Projection changed seat packets");
            }
            Require(work.Intermediate.Calls==steps && work.SeatViews.Calls==steps*control.SeatCount &&
                work.PacketChecks.Calls==work.SeatViews.Calls,"Incomplete projection cost accounting");
        }
    }
}
