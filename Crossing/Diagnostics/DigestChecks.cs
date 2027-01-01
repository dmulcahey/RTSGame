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

        internal void StageDigestOrders(int id,Directive[] legs)
        {
            var actor=Find(id)!;
            var pending=new Unit.PendingOrders(actor);
            foreach(var leg in legs) pending.Enqueue(leg);
            actor.Orders=pending;
        }

        internal bool DigestOrdersPublished(int id) => Find(id)!.Orders?.Version!=null;

        internal void OffsetDigestDonor(int site,bool position)
        {
            var donor=Find(site)!.Training.Peek().Donor!;
            if(position) donor.X+=0.125;
            else donor.RallyX++;
        }
    }

    public static partial class DuelChecks
    {
        internal static void DigestChecks(Action<Action> check)
        {
            check(SurveyDigest);
            check(DeploymentDigest);
            check(SealedCheckpoint);
            check(OrderedSites);
            check(OrderedRoute);
            check(OrderedQueue);
            check(UnsupportedCollections);
            check(NestedActor);
            check(ActorDigest);
            check(ScaleDigest);
        }

        private static void SurveyDigest()
        {
            // The survey is a diagnostic input. When a stand was first
            // requested is not. Exercise an actually cold pickup table and
            // retain a control that changes the recorded passage status.
            var map=RidgeMap.Generate(0, false, RidgeConfig.Standard.CoverCount);
            int node=RidgeLayout.HomeNode(map.Homelands[0]);
            Require(map.TrySite(node,out _) && !map.WetNode(node) && map.PickupRows==null,
                "Expected a known dry opening with cold pickup rows");
            var before=EncodeDigestValue(map);
            Require(map.PickupRows==null,"Diagnostic read populated survey pickups");
            var proposed=map.OpeningPickup(node,0);
            Require(map.PickupRows==null,"Opening probe populated survey pickups");
            Require(map.PickupAt(node,0)==proposed && map.PickupRows!=null,
                "Dry pickup did not publish the surveyed stand");
            Require(before.SequenceEqual(EncodeDigestValue(map)),"Pickup warmth changed the digest");
            CutDigest(map);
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
        }

        private static void ActorDigest()
        {
            var game=CapacityGame();
            CapacityStart(game);
            DepositDigest(game.CheckpointTerrain);
            var crew=game.CapacityFixture(0,Hull.Worker,30);
            var original=Digest.Capture(game);
            Require(game.Participants.Paired && game.Deployment!=null &&
                original["<Deployment>k__BackingField"]==Probe.Hash(EncodeDigestValue(game.StartDraw)) &&
                original["<Deployment>k__BackingField"]!=Probe.Hash(EncodeDigestValue(game.StartDraw+1)) &&
                original.ContainsKey("homePads"),"Paired draw or occupied pads absent from digest");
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
        }

        private static void ScaleDigest()
        {
            var scale=RidgeScale.Default;
            var wider=scale.With(new RidgeScaleEdit("CU-Base",width:scale.For(Side.Custodians,Hull.Base).Width+10));
            var baseline=AuthorityMatch(scale);
            var resized=AuthorityMatch(wider,baseline.CheckpointTerrain);
            Require(baseline.CheckpointTerrain.SameDeposits(resized.CheckpointTerrain) &&
                Digest.Capture(baseline)["layout"]!=Digest.Capture(resized)["layout"],
                "Different physical scale produced the same layout digest on fixed deposits");
            Console.WriteLine("PASS diagnostic digest: owner state, derived reads, restore and ordered archive fields");
        }

        // Stage one completed station inside an actual standing trunk group.
        // Exercise the real map and its public survey across the first face read.
        private static void CutDigest(RidgeMap survey)
        {
            var original=EncodeDigestValue(survey);
            var field=survey.ForDeployment();
            var uncut=EncodeDigestValue(field);
            int id=Enumerable.Range(RidgeFeature.Fixed,RidgeFeature.WoodLimit-RidgeFeature.Fixed)
                .First(i=>RidgeFeature.Exists(field,i));
            var body=field.StandingWood(id)[0];
            int x=(body.L+body.R)/2,y=(body.T+body.B)/2;
            var station=new RidgeMap.Cut(x,y,RidgeFelling.MinWidth);
            Require(station.Valid(field,false) && field.NeedsCut(station) &&
                RidgeFeature.WoodlotContains(field,id,x,y) && field.Cuts.Cuts.Length==0,
                "Expected intact woodland and an empty clearing layer");
            var cut=field.ExtendCuts(new[]{station});
            Require(cut.CutAt(x,y) && !RidgeFeature.WoodlotContains(cut,id,x,y) &&
                cut.Cuts.Cuts.Length==1,
                "The station did not clear real woodland and publish exactly one record");
            var cold=EncodeDigestValue(cut);
            var faces=cut.GroveLips(id);
            var warm=EncodeDigestValue(cut);
            Require(!faces.IsEmpty && !faces.SequenceEqual(field.GroveLips(id)) &&
                faces.SequenceEqual(cut.GroveLips(id)),"No stable changed face on the cleared grove");
            Require(cold.SequenceEqual(warm) && warm.SequenceEqual(EncodeDigestValue(cut)),
                "Reading a cleared grove face changed its digest");
            Require(original.SequenceEqual(EncodeDigestValue(survey)) && uncut.SequenceEqual(EncodeDigestValue(field)),
                "A cut or face query changed the original survey or an uncut view");
            Require(!uncut.SequenceEqual(cold) &&
                uncut.SequenceEqual(EncodeDigestValue(cut.WithCuts(RidgeMap.CutLayer.Empty))),
                "A physical clearing disappeared from the digest or survived removal");
            Require(EncodeDigestValue(cut.Cuts).SequenceEqual(EncodeDigestValue(new[]{station})),
                "Clearing digest lost the completed station");
            var wider=new RidgeMap.Cut(x,y,station.Width+1);
            var widened=cut.ExtendCuts(new[]{wider});
            Require(widened.Cuts.Cuts.Length==1 &&
                !cold.SequenceEqual(EncodeDigestValue(widened)) &&
                EncodeDigestValue(widened.Cuts).SequenceEqual(EncodeDigestValue(new[]{wider})),
                "Widening a known station lost its width or duplicated its record");
        }

        private static void DeploymentDigest()
        {
            var roster=new RidgeRoster(MatchFixtures.People(4,teamSize:2,sight:true));
            var deployment=new RidgeDeployment(roster,RidgeMap.Reference,MatchFixtures.Rules(roster.Count));
            var game=new Duel(deployment);
            CommitRoster(game);
            const string key="<Deployment>k__BackingField";
            var ordered=Enumerable.Range(0,roster.Count).Select(seat=>deployment[seat]).ToArray();
            string value=Digest.Capture(game)[key];
            Require(!game.Participants.Paired &&
                value==Probe.Hash(EncodeDigestValue(ordered)) &&
                value!=Probe.Hash(EncodeDigestValue(ordered.Reverse().ToArray())) &&
                value==Digest.Capture(Duel.RestoreState(game.SaveState()))[key],
                "Custom deployment lost its ordered founders across capture or restore");
        }

        private static void DepositDigest(RidgeMap host)
        {
            // Compare the same disclosed ID on the same survey. The host draws
            // a different legal position from the original navigable shoal.
            var survey=host.Survey;
            int id=host.SiteTotal-1;
            var proposal=survey.Site(id);
            var actual=host.Site(id);
            Require(host.WetNode(id) && proposal!=actual,"Missing displaced shoal control");
            RidgeMap Report(int x,int y)=>survey.WithDeposits(new[]{(id,x,y)},false);
            var first=Report(proposal.X,proposal.Y);
            var second=Report(actual.X,actual.Y);
            Require(first.DisclosedDeposits==second.DisclosedDeposits &&
                !EncodeDigestValue(first).SequenceEqual(EncodeDigestValue(second)),
                "A moved deposit disappeared from the digest");

            // Reuse this match's placement. Only one private yield changes.
            var codes=Enumerable.Range(0,host.SiteTotal).Select(host.DepositYield).ToArray();
            var original=FixtureDeposits(host,survey,codes);
            codes[id]^=1;
            var edited=FixtureDeposits(host,survey,codes);
            Require(original.DepositYield(id)!=edited.DepositYield(id) &&
                !EncodeDigestValue(original).SequenceEqual(EncodeDigestValue(edited)),
                "A private yield change disappeared from the digest");
            var disclosed=default(SeamMask).With(id);
            var originalSeat=original.WithDisclosedDeposits(disclosed);
            var editedSeat=edited.WithDisclosedDeposits(disclosed);
            Require(!originalSeat.HasPrivateDeposits && !editedSeat.HasPrivateDeposits &&
                originalSeat.TrySite(id,out var known) && known==actual &&
                EncodeDigestValue(originalSeat).SequenceEqual(EncodeDigestValue(editedSeat)),
                "A private yield changed the digest of otherwise identical seat knowledge");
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
            var game=DeployedMatch();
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

        private static void OrderedQueue()
        {
            const int ownerSeat=0, guestSeat=1;
            var game=DeployedMatch();
            int id=Own(game,ownerSeat,Hull.Worker).Id;
            var map=game.CheckpointTerrain;
            var home=map.Pad(map.Homelands[0]);
            var legs=new[]
            {
                new Directive(Maneuver.March,id,home.X,home.Y,flags:OrderFlags.Append),
                new Directive(Maneuver.March,id,home.X,home.Y+1,flags:OrderFlags.Append)
            };
            var guest=Packet(game.View(guestSeat));
            var before=Digest.Capture(game);
            game.StageDigestOrders(id,legs);
            var populated=Digest.Capture(game);
            var changes=populated.Where(kv=>kv.Value!=before[kv.Key]).ToArray();
            Require(changes.Length==1 && changes[0].Key.EndsWith(".Orders",StringComparison.Ordinal) &&
                changes[0].Value==Probe.Hash(EncodeDigestValue(legs)) && !game.DigestOrdersPublished(id),
                "Digest lost the logical queue or published a private inspection");
            // A direct seat view copies orders. The host publisher pins the
            // queue sequence so a later publication can reuse its suffix.
            var publish=game.NetworkPublisher();
            var owner=publish(1<<ownerSeat).View(ownerSeat).Units.Single(unit=>unit.Id==id);
            Require(game.DigestOrdersPublished(id),"Host publication did not pin the queue");
            Require(owner.OrderInputs.Length==legs.Length &&
                legs[0].Same(owner.OrderInputs[0]) && legs[1].Same(owner.OrderInputs[1]),
                "The owner publication lost or reordered queued legs");
            Require(guest.SequenceEqual(Packet(game.View(guestSeat))),
                "A private queue changed the other seat's packet");
            Require(populated.SequenceEqual(Digest.Capture(game)),
                "Publishing a private queue changed the authoritative digest");
            var restored=Duel.RestoreState(game.SaveState());
            Require(populated.SequenceEqual(Digest.Capture(restored)), "Queued legs changed on restore");
            var reversed=legs.Reverse().ToArray();
            restored.StageDigestOrders(id,reversed);
            var reordered=Digest.Capture(restored).Where(kv=>kv.Value!=populated[kv.Key]).ToArray();
            Require(reordered.Length==1 && reordered[0].Key==changes[0].Key &&
                reordered[0].Value==Probe.Hash(EncodeDigestValue(reversed)), "Digest missed a queue reversal");
        }

        private static void UnsupportedCollections()
        {
            // A cut owns an ordered station array. An arbitrary tuple-keyed
            // lookup must still be refused, including inside another value.
            bool rejected=false;
            try { EncodeDigestValue(new[]{new Dictionary<(int,int),int>{[(1,2)]=3}}); }
            catch(InvalidDataException error) when(error.Message.StartsWith("Unsupported table key ",StringComparison.Ordinal))
            { rejected=true; }
            Require(rejected,"Accepted a tuple-keyed diagnostic table");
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
            var game=DeployedMatch(Preset((GridField("startAlloy"),0),(GridField("startingWorkers"),1),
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
            var game=DeployedMatch(solo:true);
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

        internal static void ProjectionChecks()
        {
            var map=RidgeWatch.LiveBoard(68231,false,false);
            var realized=RidgeWatch.LiveOpening(map,Side.FarShore);
            var watch=RidgeWatch.LiveControl(Side.FarShore,realized,0);
            var game=watch.Match;
            // A public survey does not determine the host's placement. Start
            // both controllers on separate copies of this exact private draw.
            var fixedMap=FixtureDeposits(game.CheckpointTerrain,map);
            Require(watch.InitialState==ScenarioFiles.Hash(game.SaveState()),"Initial observation was not the actual deployment");
            var bytes=RidgeWatch.OpeningBytes(realized,Side.FarShore);
            string path=Path.Combine(ScenarioFiles.Home,Guid.NewGuid().ToString("N"));
            try
            {
                ScenarioFiles.Save(path,bytes);
                var restored=RidgeWatch.ReadOpening(map,Side.FarShore,path,ScenarioFiles.Hash(bytes));
                Require(restored.SameDeposits(fixedMap) && restored.SameSurvey(map) && !map.HasPrivateDeposits &&
                    restored.SourceSeed==68231, "Restored origin changed the authority, source seed or public survey");
                MustReject(() => RidgeWatch.ReadOpening(RidgeMap.Reference,Side.FarShore,path,
                    ScenarioFiles.Hash(bytes)),"Private opening does not match");
                var yields=Enumerable.Range(0,realized.SiteTotal).Select(realized.DepositYield).ToArray();
                yields[yields.Length-1]^=1;
                var changed=FixtureDeposits(realized,map,yields);
                Require(changed.SameSurvey(map) && !changed.SameDeposits(realized),"Invalid changed-yield control");
                MustReject(() => RidgeWatch.ReadOpening(map,Side.FarShore,path,
                    ScenarioFiles.Hash(RidgeWatch.OpeningBytes(changed,Side.FarShore))),"Private opening changed.");
                MustReject(() => RidgeWatch.LiveControl(Side.FarShore,map,0),"Realize the private opening");
                MustReject(() => RidgeWatch.LiveControl(Side.FarShore,changed,0,watch.InitialState),"Watch initial state changed");
                MustReject(() => RidgeWatch.LiveControl(Side.FarShore,restored,0,new string('0',64)),"Watch initial state changed");
                var copy=RidgeWatch.LiveControl(Side.FarShore,restored,0,watch.InitialState).Match;
                Require(copy.SaveState().SequenceEqual(game.SaveState()) && copy.SourceSeed==68231,
                    "Restored opening did not reproduce deployment bytes and recording seed");
            }
            finally { File.Delete(path); }
            static void MustReject(Action start,string message)
            {
                try { start(); }
                catch (InvalidDataException e) when (e.Message.StartsWith(message,StringComparison.Ordinal)) { return; }
                throw new InvalidOperationException("Missing pre-step refusal: "+message);
            }
            var control=RidgeWatch.LiveControl(Side.FarShore,fixedMap,0,watch.InitialState).Match;
            Require(game.SaveState().SequenceEqual(control.SaveState()),"Projection controls started on different matches");
            var work=new Probe.Projection();
            const int steps=3;
            for(int i=0;i<steps;i++)
            {
                game.WatchTick();
                control.WatchTick();
                work.Observe(watch);
                var packets=work.Oracle(game);
                Require(game.SaveState().SequenceEqual(control.SaveState()),"Projection changed the match");
                if(i==steps-1)
                {
                    Require(Digest.Capture(game).SequenceEqual(Digest.Capture(control)),
                        "Projection changed the authoritative diagnostic digest");
                    Require(packets.SequenceEqual(Enumerable.Range(0,control.SeatCount)
                        .Select(seat=>Probe.Hash(Packet(control.View(seat))))),"Projection changed seat packets");
                }
            }
            Require(work.Intermediate.Calls==steps && work.SeatViews.Calls==steps*control.SeatCount &&
                work.PacketChecks.Calls==work.SeatViews.Calls,"Incomplete projection cost accounting");
        }
    }
}
