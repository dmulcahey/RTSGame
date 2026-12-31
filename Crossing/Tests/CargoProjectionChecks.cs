#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The owner projection intentionally hides the slot of a drop-only delivery.
        internal (int LoadNode,int Slot,bool DropOnly,int Receiver) StandingSalvageClaim(int id)
        {
            var worker=Find(id)!;
            return (worker.LoadNode,worker.Slot,worker.DropOnly,worker.Receiver);
        }

        // Exercise the same clearance rule as the one-hit yard staging.
        // Occupied crew ground must fail even on a valid recovery lane.
        internal bool CargoLaneClear(int target,int collector)
        {
            var victim=Find(target)!;
            var crew=Find(collector)!;
            return RidgeOpen(victim,victim.MapX,victim.MapY) && !RidgeOpen(victim,crew.MapX,crew.MapY);
        }

        // Alter one field on a disposable branch only. No commands, new
        // gameplay or mutation of the recorded authority on this branch.
        internal byte[] CargoMarkerControl(int id,int scrap)
        {
            var copy=CaptureCheckpoint().Restore();
            copy.Find(id)!.Scrap=scrap;
            return copy.SaveState();
        }

        // Failure context only. The public contact intentionally omits
        // the receiver reservation, path and occupied service slot.
        internal string CargoRoute(int id)
        {
            var u=Find(id);
            if(u==null) return $"#{id} missing";
            return $"#{id} {u.State}/{u.Standby} at {u.MapX},{u.MapY} to {u.TargetX},{u.TargetY} "+
                $"path {u.Path?.Count??0} held {u.RouteHeld} stalled {u.Stalled} avoiding {u.AvoidId} "+
                $"work {u.WorkTicks} node {u.NodeId}/{u.Slot} receiver {u.Receiver}@{u.DeliveryX},{u.DeliveryY} "+
                $"cargo {u.Cargo}/{u.CargoKind} scrap {u.Scrap}";
        }

        // Author a current paired restore position. Fresh deployment rejects
        // fixed maps, so the fixture starts at the reader's constructor.
        internal static (Duel Game,int Worker,int Wreck,int Receiver) FixedSalvagePosition(
            RidgeMap estate,RidgeConfig rules,int seat,int pad,int rival,int alternate,
            bool surveyed,bool homeOpen,bool alternateBlocked)
        {
            int draw=RidgeDeployment.PairedDraw(estate,seat==0 ? pad : rival,seat==0 ? rival : pad);
            var first=seat==0 ? Side.FarShore : Side.Custodians;
            var game=new Duel(Arena.Ridge,first,RidgeSeats.OtherFaction(first),rules,true,
                estate,draw,false,null,null,restoring:true);
            using var edit=new Scenario.Edit(game);
            game.RefreshSeams();
            int receiver=0;
            for(int owner=0;owner<game.SeatCount;owner++)
            {
                int home=game.homePads[owner];
                var hq=game.RidgeAdd(owner,Hull.Base,estate.Pad(home));
                hq.Pad=home;
                if(owner==seat) receiver=hq.Id;
            }

            int node=RidgeLayout.HomeNode(pad);
            int slots=RidgeLayout.SlotCount;
            int open=slots/2;
            var homePickups=Enumerable.Range(0,slots).Select(i=>estate.PickupAt(node,i)).ToArray();
            var blockers=homePickups.Where((_,i)=>!homeOpen || i!=open).ToList();
            if(alternateBlocked)
                blockers.AddRange(Enumerable.Range(0,slots).Select(i=>estate.PickupAt(alternate,i)));
            var terrain=game.CurrentPassages;
            foreach(var point in blockers)
            {
                if(!RidgeConvoy.Fits(terrain,Hull.Worker,point.X,point.Y))
                    throw new InvalidOperationException($"Fixed salvage obstructed fixture pickup {point}.");
                game.RidgeAdd(seat,Hull.Worker,point);
            }

            bool north=estate.NorthFace(pad,homeOpen ? node : alternate);
            var middle=estate.DeliveryAt(pad,open,north);
            var faces=Enumerable.Range(0,slots).Where(i=>!homeOpen || i==open)
                .Select(i=>estate.DeliveryAt(pad,i,north)).ToArray();
            int step=estate.Scale.Gap(Hull.Worker,Hull.Worker);
            int wreckGap=estate.WreckRadius+estate.Scale.Service(Hull.Worker)-1;
            int away=north ? -1 : 1;
            (int X,int Y)? workerPoint=null;
            (int X,int Y) wreckPoint=default;
            bool Room((int X,int Y) point,Hull kind)=>
                RidgeConvoy.Fits(terrain,kind,point.X,point.Y) && !blockers.Any(p=>
                    TargetOverlap(kind,point.X,point.Y,Hull.Worker,p.X,p.Y,estate.Scale));
            for(int depth=1;depth<=4 && workerPoint==null;depth++)
                for(int side=-3;side<=3 && workerPoint==null;side++)
                {
                    var stand=(X:middle.X+side*step,Y:middle.Y+away*depth*step);
                    var shell=(X:stand.X,Y:stand.Y+away*wreckGap);
                    if(!Room(stand,Hull.Worker) || !Room(shell,Hull.Patrol) ||
                        !terrain.Visible(stand.X,stand.Y,shell.X,shell.Y) ||
                        !faces.All(p=>Room(p,Hull.Worker) && RidgeConvoy.Clear(terrain,Hull.Worker,
                            stand.X,stand.Y,p.X,p.Y))) continue;
                    workerPoint=stand;
                    wreckPoint=shell;
                }
            if(workerPoint is not { } pointAtWreck)
                throw new InvalidOperationException($"Fixed salvage needs a clear receiving fan at pad {pad}, north={north}.");
            var worker=game.RidgeAdd(seat,Hull.Worker,pointAtWreck);
            var patrol=game.RidgeAdd(1-seat,Hull.Patrol,wreckPoint);
            game.GridSalvage(seat,patrol);
            game.units.Remove(patrol);
            game.BindWrecks();
            if(!AtWreck(game.CurrentPassages,worker,game.wrecks.Single(),false))
                throw new InvalidOperationException("Fixed salvage worker is outside the authored work face.");

            // Commit together through the same paired authority as a resumed
            // match. The known run represents an earlier sighting of one seam.
            var ready=new Directive(Maneuver.Commit,1);
            if(!game.Apply(0,ready) || !game.Apply(1,ready) || !game.AllActiveSeatsReady)
                throw new InvalidOperationException("Fixed salvage site pair cannot commit.");
            if(surveyed)
            {
                game.seamHistory[seat,alternate]=new SeamReading(-1,game.Tick);
                game.RefreshTravelDeposits(seat);
            }
            return (game,worker.Id,patrol.Id,receiver);
        }
    }

    public static partial class DuelChecks
    {
        // Recipe 1. A public seed does not reproduce the host's private
        // mineral draw. Keep the measured dry and wet rows in site order
        // (millimetres, yield code) and validate every row on the real survey.
        // Only the test authority receives them. Never retry a blocked yard.
        private static RidgeMap CargoEstate()
        {
            var fields=new (int X,int Y,ushort Yield)[]
            {
                (-1496977,-624945,52), (-149689,-530765,29997), (-742600,-440657,13586), (1450063,-840563,32496),
                (169093,-38493,63052), (269791,-421758,64458), (1134076,-591553,31294), (-436698,-1049877,11555),
                (776200,-738646,61093), (-472711,-515619,23715), (-12038,-402964,3114), (1206740,39812,65187),
                (624018,-1069071,40638), (-381529,-1327868,44898), (800270,-406298,45007), (-861550,-857222,31211),
                (-1131278,-81143,64487), (-3656,-900085,33421), (382083,-487927,59722), (-422982,-904600,28541),
                (-408788,-380049,9336), (-1112043,-449632,22295), (-1261540,-909619,37874), (1079559,-715280,37003),
                (314473,-940879,44950), (-595605,-663879,16764), (-332841,-51928,55270), (846850,-121898,3911),
                (1277371,-197645,11509), (378287,-91446,7191), (-76398,-390064,34319), (-718547,-147630,35036),
                (-1100142,-672809,15504), (-945133,-251840,50143), (-705836,-918827,49733), (-1042129,-939174,50464),
                (-336513,-275151,27927), (-366353,-1080790,973), (-825714,-1023491,39642), (-330871,-691259,17152),
                (73022,-45517,7799), (51066,-149646,8927), (-44923,-536460,44014), (22564,-200098,7414),
                (-6889,-140339,44272), (344606,-711448,55816), (83247,-36786,30338), (215913,-752538,34578),
                (306936,-825348,14909), (838569,-907321,60821), (465924,-709059,13375), (600166,-742834,18335),
                (1097124,-1091933,24608), (1027857,-144028,58994), (983253,-1033135,45506), (1030725,-310850,42626),
                (-918615,-1214068,2081), (-800893,-1321561,27283), (1501864,-924008,29016), (1450668,-740471,35383),
                (-240391,-1158177,50955), (-284918,-1360642,60946), (-1553695,-633863,46344), (-1367048,-480210,3906),
                (252258,-1299531,8629), (-147397,-1177270,35619), (-1219847,-224568,14435), (1423107,-543944,58587),
                (468079,-1148002,22369), (496411,-1324210,38219), (1384762,-237212,39553), (-1245703,-41489,102),
                (838495,-1363370,41859), (1044365,-1257081,51715),
            };
            return RidgeMap.Reference.WithDeposits(
                fields.Select((p,id)=>(Id:id,p.X,p.Y)).ToArray(),true,fields.Select(p=>p.Yield).ToArray());
        }

        // The only staged combat input is the one-hit wreck from RidgeGridChecks.
        // Recovery, ore, settlement, snapshots and seat filtering are production.
        // Protect the duplicate scrap field on the current DL45 wire separately
        // from the material totals. Revisit the offsets on a protocol change.
        private static void CargoPacket(DuelView report,int id)
        {
            var row=report.ReportedContact(id)!;
            using var contact=new MemoryStream();
            using var operation=new MemoryStream();
            using(var writer=new BinaryWriter(contact)) DuelWire.WriteContact(writer,report,row);
            using(var writer=new BinaryWriter(operation)) DuelWire.WriteActorOperations(writer,report,row);
            // Non-building worker suffix after Cargo has thirteen Int32 and
            // eight single-byte fields. After Scrap come four flags, an ID and a span.
            var suffix=contact.ToArray().AsSpan()[^64..];
            var operationTail=operation.ToArray().AsSpan()[^16..];
            Require(DuelWire.Version==0x35344C44 &&
                BinaryPrimitives.ReadInt32LittleEndian(suffix)==7 &&
                BinaryPrimitives.ReadInt32LittleEndian(suffix[4..])==0 &&
                BinaryPrimitives.ReadInt32LittleEndian(operationTail)==7 &&
                BinaryPrimitives.ReadInt32LittleEndian(operationTail[^4..])==row.Span,
                "Recovery lost the owner wire amount, base tag or scrap alias");
            SeatPacket(report,out var decoded,preparedSurvey:report.Layout.Survey);
            var worker=decoded.ReportedContact(id)!;
            Require((worker.Cargo,worker.CargoKind,worker.Scrap)==(7,0,7),"Recovery changed on receipt");
            void Receive() => SeatPacket(decoded,out _,preparedSurvey:report.Layout.Survey);
            Receive();
            worker.Scrap=6;
            RejectRecording(Receive,"scrap not equal to physical cargo");
            worker.Scrap=7;
            worker.CargoKind=1;
            RejectRecording(Receive,"recovery also labelled rare");
            worker.CargoKind=0;
            Receive();
        }

        // Screen the real archive independently of DL45. Locate the saved
        // marker with a one-field control so both a bad writer and a bad
        // reader are challenged, even if they agree with one another.
        private static void CargoCheckpoint(Duel game,int id)
        {
            var state=game.SaveState();
            var reference=game.CargoMarkerControl(id,0);
            int offset=0;
            while(offset<state.Length && offset<reference.Length && state[offset]==reference[offset]) offset++;
            Require(offset<state.Length && state.Length==reference.Length && state[offset]==7 &&
                reference[offset]==0 && state.AsSpan(offset+1).SequenceEqual(reference.AsSpan(offset+1)),
                "Expected one saved recovery marker");
            var restored=Duel.RestoreState(state,game.Scale);
            Require(Actor(restored,0,id) is {Cargo:7,Scrap:7,CargoKind:0} &&
                restored.SaveState().AsSpan().SequenceEqual(state),"Recovery changed on restore");
            state[offset]=6;
            RejectRecording(()=>Duel.RestoreState(state,game.Scale),"checkpoint with inconsistent recovery marker");
            RejectRecording(()=>game.CargoMarkerControl(id,6),"saving inconsistent recovery marker");
        }

        // Select by real report identity. Expected totals come from the
        // physically removed wreck and deposit amounts, never the tag reader.
        private static void CargoSelection(DuelView report,int count,int scrap,int raw,params int[] ids)
        {
            var rows=new List<int>();
            var group=new RidgeSeatOverview(report).SelectedRows(new HashSet<int>(ids),rows);
            var result=new RidgeCargoTotals();
            var seen=new HashSet<int>();
            foreach(int position in rows)
            {
                var actor=report.Units[position];
                Require(seen.Add(actor.Id) && actor.Seat==report.Seat,"Duplicate or foreign owner row");
                result.Include(actor);
            }
            Require(group.Owned==count && group.Count==count && rows.Count==count &&
                (count==0 || seen.SetEquals(ids)) && result.Scrap==scrap &&
                result.RawAlloy==raw && result.RareOre==0 && result.Rounds==0,
                $"Owner cargo {result.RawAlloy} raw, {result.Scrap} scrap across {rows.Count} rows");
        }

        private static Duel CargoOpening(RidgeMap estate,RidgeConfig config,bool solo,out int victim)
        {
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,config,solo:solo,survey:estate);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Cargo opening");
            victim=game.GridYardTarget();
            var first=Own(game,0,Hull.Worker);
            Require(game.CargoLaneClear(victim,first.Id),"Occupied or invalid recovery staging");
            return game;
        }

        internal sealed record CargoProjectionInputs(bool Solo,int Tick,int Victim);

        private static RidgeConfig CargoRules(bool solo) =>
            Preset((GridField("alloyLoad"),solo ? 7 : 3),(GridField("salvagePercent"),50),
                (GridField("alloyRecovery"),300),(GridField("fog"),solo ? 1 : 0));

        internal static (Duel Game,CargoProjectionInputs Inputs) AuthorCargoProjection(bool solo)
        {
            var game=CargoOpening(CargoEstate(),CargoRules(solo),solo,out int victim);
            Scenario.Record(game,MatchRecording.DefaultSnapshotEvery,MatchRecording.DefaultFingerprintEvery);
            game.Step(); // The original opening's real killing shot supplies the wreck.
            return (game,new CargoProjectionInputs(solo,game.Tick,victim));
        }

        internal static bool AtCargoProjectionCut(Duel game,CargoProjectionInputs inputs)
        {
            if(game.Tick!=1 || inputs.Tick!=game.Tick || game.Solo!=inputs.Solo || !game.AllActiveSeatsReady ||
                !game.FreeSites || !game.CheckpointTerrain.HasPrivateDeposits || !game.Config.Equals(CargoRules(inputs.Solo)))
                return false;
            var yard=game.View(0);
            return yard.Salvaged==0 && yard.Delivered==0 &&
                yard.Wrecks.Any(w=>w.Id==inputs.Victim && w.Amount>game.Config.Load(false)) &&
                yard.Units.Where(u=>u.Seat==0 && u.Kind==Hull.Worker).All(u=>u.Cargo==0 && u.Scrap==0);
        }

        internal static void VerifyCargoHistory(Duel game,RecordedMatch prefix)
        {
            Require(prefix.StartTick==0 && prefix.EndTick==1 && prefix.InputCount==0 && prefix.StagedAtStart &&
                prefix.SnapshotEvery==MatchRecording.DefaultSnapshotEvery &&
                prefix.FingerprintEvery==MatchRecording.DefaultFingerprintEvery,
                "Cargo lost the original zero-input shot and recording cadence");

            // Advance the verified opening cursor through the shot. Seeking to
            // the end could restore a finished wreck without replaying the kill.
            var cursor=prefix.Timeline.Open(prefix.Timeline.At(0,0),game.CheckpointTerrain);
            var opening=cursor.VerifiedGame;
            var before=opening.View(0);
            var rivalBefore=opening.View(1);
            var target=rivalBefore.Units.Single(u=>u.Seat==1 && u.Kind==Hull.Patrol && u.Health==1);
            Require(opening.AllActiveSeatsReady && opening.Config.Equals(game.Config) &&
                !before.Wrecks.Any(w=>w.Id==target.Id) &&
                opening.CargoLaneClear(target.Id,Own(opening,0,Hull.Worker).Id),
                "Cargo replay did not start with the live Patrol on a clear work face");
            var minerals=Enumerable.Range(0,opening.CheckpointTerrain.SiteTotal).Select(opening.SeamStock).ToArray();

            cursor.Advance(1,0);
            var replay=cursor.VerifiedGame;
            var after=replay.View(0);
            var rivalAfter=replay.View(1);
            var wreck=after.Wrecks.Single(w=>w.Id==target.Id);
            Require(cursor.RestoredTick==0 && cursor.Applied==0 &&
                (wreck.X,wreck.Y,wreck.Kind)==(target.X,target.Y,Hull.Patrol) && wreck.Amount>0 && wreck.Reusable &&
                rivalAfter.ReportedContact(target.Id)==null &&
                (replay.Config.Fog || rivalAfter.Wrecks.Any(w=>w.Id==target.Id)),
                "The original uncommanded shot did not produce the surveyed, visible wreck");
            static bool Unpaid(DuelView previous,DuelView current) =>
                (previous.Stock,previous.Salvaged,previous.Delivered,previous.DeliveredRare)==
                (current.Stock,current.Salvaged,current.Delivered,current.DeliveredRare);
            Require(Unpaid(before,after) && Unpaid(rivalBefore,rivalAfter) &&
                minerals.SequenceEqual(Enumerable.Range(0,minerals.Length).Select(replay.SeamStock)) &&
                replay.SaveState().SequenceEqual(game.SaveState()),
                "The replayed cargo opening changed stock, deposits or the saved cut");
        }

        private static void CargoWait(Duel game,DuelView yard,int victim,int salvager,int miner,
            int budget,Func<bool> done,string reason)
        {
            int start=game.Tick;
            try { Until(game,budget,done,reason); }
            catch(InvalidOperationException error) when (ReferenceEquals(error.Data["Match"],game) &&
                Equals(error.Data["Expected"],reason))
            {
                int node=RidgeLayout.HomeNode(yard.HomePad);
                string opening=game.Deployment?.Home(0) is {} home
                    ? $"HQ #{home.Site.Id} opening #{RidgeHomestead.OpeningId(0,home.Hauler)} {home.Pickup} to {home.Receiver}."
                    : $"Restored HQ #{RidgeHomestead.FoundingHQ(yard,0)?.Id} at home {yard.HomePad}.";
                throw Scenario.Timeout(game,$"{reason} since {start}, wreck #{victim}, node {node} " +
                    $"stock {game.SeamStock(node)}/{yard.Remaining[node]}, {opening} " +
                    $"{game.CargoRoute(salvager)}. {game.CargoRoute(miner)}. " +
                    $"crew "+string.Join(" ",yard.Units.Where(u=>u.Seat==0).Select(u=>$"#{u.Id}@{u.X},{u.Y}")));
            }
        }

        private static void CargoRedacted(DuelView rival,int salvager,int miner)
        {
            foreach(int id in new[]{salvager,miner})
                Require(rival.ReportedContact(id) is {Cargo:0,CargoKind:0,Scrap:0},"Foreign cargo published");
            CargoSelection(rival,0,0,0,salvager,miner);
        }

        // Only a real two-human game can exercise both incoming channels.
        // Reuse the estate and effective rules, with no Admin edits. A hand
        // already on the seam supplies the independent raw-ore control.
        private static void CargoGuests()
        {
            var (game,inputs)=Scenario.Situation.Load<CargoProjectionInputs>("cargo-projection-guests");
            using var recording=game.Recording!;
            var config=game.Config;
            Require(!inputs.Solo && config.Equals(CargoRules(solo:false)),
                "Paired cargo opening lost the effective Solo edits");
            int victim=inputs.Victim;
            var estate=game.CheckpointSurvey;
            var yard=game.View(0);
            int node=RidgeLayout.HomeNode(yard.HomePad);
            int salvager=Own(game,0,Hull.Worker).Id;
            int miner=yard.Units.First(u=>u.Seat==0 && u.Kind==Hull.Worker && u.Id!=salvager &&
                Enumerable.Range(0,RidgeLayout.SlotCount).Any(i=>At(u,yard.Layout.PickupAt(node,i)))).Id;
            Order(game,0,Maneuver.Recover,salvager,victim);
            CargoWait(game,yard,victim,salvager,miner,config.SalvageTicks+2*Duel.Rate,()=>Actor(game,0,salvager).Scrap>0,
                "Paired recovery failed");
            Order(game,0,Maneuver.Stop,salvager);
            Order(game,0,Maneuver.Gather,miner,node);
            CargoWait(game,yard,victim,salvager,miner,OpeningLimit,()=>Actor(game,0,miner).Cargo>0,"Paired ore pickup failed");
            SeatPacket(game.View(0),out var owner,preparedSurvey:estate.Survey);
            SeatPacket(game.View(1),out var rival,preparedSurvey:estate.Survey);
            Require(!owner.Solo && !rival.Solo && owner.Hostile(1) && rival.Hostile(0) &&
                owner.ReportedContact(salvager) is {Cargo:3,Scrap:3} &&
                owner.ReportedContact(miner) is {Cargo:3,Scrap:0,CargoKind:0},"Paired owner lost distinct loads");
            CargoSelection(owner,2,3,3,miner,salvager);
            CargoRedacted(rival,salvager,miner);
        }

        private static void StandingSalvage()
        {
            const int seat=0, scrap=7;
            var (game,inputs)=Scenario.Situation.Load<CargoProjectionInputs>("cargo-projection-solo",startGameplay:false);
            using var recording=game.Recording!;
            Require(inputs.Solo,"The standing salvage control must start in the same Solo yard");
            int victim=inputs.Victim;
            var config=game.Config;
            var yard=game.View(seat);
            int homeNode=RidgeLayout.HomeNode(yard.HomePad);
            var home=new RidgeSite(RidgeHomestead.FoundingHQ(yard,seat)!);
            int worker=Own(game,seat,Hull.Worker).Id;
            int initialOre=game.SeamStock(homeNode);
            int wreckBefore=yard.Wrecks.Single(w=>w.Id==victim).Amount;
            Require(yard.Layout.FreePlacement && game.CheckpointTerrain.HasPrivateDeposits &&
                initialOre>scrap && wreckBefore>scrap,"Missing occupied salvage yard with usable home mineral");
            using(Scenario.TimedGameplay(game,"recover-and-stop"))
            {
                Order(game,seat,Maneuver.Recover,worker,victim);
                CargoWait(game,yard,victim,worker,worker,config.SalvageTicks+2*Duel.Rate,
                    ()=>Actor(game,seat,worker).Scrap>0,"Recover loose salvage at the occupied yard");
                var lifted=game.StandingSalvageClaim(worker);
                Require(lifted.LoadNode==homeNode && lifted.DropOnly && lifted.Slot<0 &&
                    Actor(game,seat,worker) is {Cargo:scrap,Scrap:scrap,CargoKind:0},
                    $"Recovery did not carry loose scrap from the wreck. {game.CargoRoute(worker)}");
                Order(game,seat,Maneuver.Stop,worker);
                var stopped=game.View(seat);
                var stoppedClaim=game.StandingSalvageClaim(worker);
                Require(stopped.ReportedContact(worker) is {State:Work.Idle,Duty:Duty.Off,NodeId:-1,Cargo:scrap,Scrap:scrap} &&
                    stoppedClaim.LoadNode==homeNode && stoppedClaim.Slot<0 && stoppedClaim.Receiver<0 &&
                    stopped.Wrecks.Single(w=>w.Id==victim).Amount==wreckBefore-scrap &&
                    game.SeamStock(homeNode)==initialOre && stopped.Stock==yard.Stock &&
                    stopped.Salvaged==0 && stopped.Delivered==0,
                    $"Stop did not leave an unpaid physical recovery load. {game.CargoRoute(worker)}");
            }

            var manual=game.CaptureCheckpoint().Restore();
            using var manualRecording=Scenario.Record(manual);
            Scenario.Situation.CompareBranch("cargo-projection-solo",manual,"manual-gather");
            using(Scenario.TimedGameplay(manual,"manual-gather-order"))
                Order(manual,seat,Maneuver.Gather,worker,homeNode);

            Contact resumed;
            (int LoadNode,int Slot,bool DropOnly,int Receiver) booked;
            using(Scenario.TimedGameplay(game,"standing-duty-order"))
            {
                Order(game,seat,Maneuver.Duty,worker,(int)Duty.Alloy);
                game.Step();
                resumed=Actor(game,seat,worker);
                booked=game.StandingSalvageClaim(worker);
                Require(resumed is {State:Work.Return,Duty:Duty.Alloy,Cargo:scrap,Scrap:scrap} &&
                    booked.Receiver==home.Id,
                    $"Alloy duty did not return the stopped salvage. {game.CargoRoute(worker)}");
                Console.WriteLine($"Standing salvage tick {game.Tick}, home mineral {homeNode}, published node {resumed.NodeId}, " +
                    $"reserved slot {booked.Slot}, drop-only {booked.DropOnly}, {game.CargoRoute(worker)}");
            }
            var checkpoint=game.CaptureCheckpoint();
            var restored=checkpoint.Restore();
            using var restoredRecording=Scenario.Record(restored);
            Scenario.Situation.CompareBranch("cargo-projection-solo",restored,"standing-restore");
            Require(checkpoint.State.SequenceEqual(restored.SaveState()) &&
                restored.StandingSalvageClaim(worker)==booked,
                "Restoring an in-flight salvage load changed its reservation");

            void Settle(Duel branch,string reason)
            {
                var trip=Actor(branch,seat,worker);
                int travel=WorkLegTicks(branch,seat,trip);
                CargoWait(branch,yard,victim,worker,worker,OpeningLimit+travel,
                    ()=>Actor(branch,seat,worker).Scrap==0,reason);
                var paid=branch.View(seat);
                var delivered=paid.ReportedContact(worker)!;
                Require(ReceivingPoints(home).Any(p=>At(delivered,p)) &&
                    paid.Layout.Visible(delivered.X,delivered.Y,home.X,home.Y) &&
                    paid.Stock==yard.Stock+scrap && paid.Salvaged==scrap &&
                    paid.Delivered==0 && paid.DeliveredRare==0 && paid.AlloyFraction==yard.AlloyFraction &&
                    delivered.Cargo==0 && branch.SeamStock(homeNode)==initialOre,
                    $"Salvage changed ore or was credited away from the receiver. {branch.CargoRoute(worker)}");
            }
            using(Scenario.TimedGameplay(game,"standing-return"))
                Settle(game,"Standing salvage did not settle");
            using(Scenario.TimedGameplay(restored,"restored-return"))
                Settle(restored,"Restored standing salvage did not settle");
            Contact ore;
            using(Scenario.TimedGameplay(manual,"manual-return-and-extraction"))
            {
                Settle(manual,"An explicit Gather did not unload its existing salvage");
                Require(game.Tick==restored.Tick && game.SaveState().SequenceEqual(restored.SaveState()),
                    "Restored standing salvage diverged through settlement");

                Order(manual,seat,Maneuver.Gather,worker,homeNode);
                var gather=Actor(manual,seat,worker);
                var pickup=Enumerable.Range(0,RidgeLayout.SlotCount)
                    .Select(i=>yard.Layout.PickupAt(homeNode,i)).ToArray();
                Require(gather.State==Work.Gather && gather.NodeId==homeNode && gather.Cargo==0 &&
                    pickup.Contains((gather.TargetX,gather.TargetY)),"Explicit ore order did not claim a surveyed pickup");
                CargoWait(manual,yard,victim,worker,worker,OpeningLimit+WorkLegTicks(manual,seat,gather),
                    ()=>Actor(manual,seat,worker).Cargo>0,"Explicit Gather did not extract the new ore load");
                ore=Actor(manual,seat,worker);
                Require(ore.Cargo>0 && ore.Scrap==0 && pickup.Any(p=>At(ore,p)) &&
                    manual.SeamStock(homeNode)==initialOre-ore.Cargo && manual.View(seat).Salvaged==scrap,
                    "Explicit Gather lost the distinction between new ore and recovered scrap");
            }

            Require(booked.Slot<0 && booked.DropOnly && resumed.NodeId<0,
                $"Standing salvage reserved ore before settlement: mineral {homeNode}, slot {booked.Slot}. " +
                "Credit, restore and explicit extraction controls passed.");
            Console.WriteLine($"PASS standing salvage returned {scrap} once without a pickup; " +
                $"restored credit and a separate {ore.Cargo}-unit Gather agree");
        }

        internal sealed record FixedSalvageInputs(int Sample,int Seat,bool Known,bool HomeOpen,bool Blocked,
            int Pad,int Alternate,int Worker,int Wreck,int Receiver);

        private static readonly (int Seat,bool Known,bool HomeOpen,bool Blocked)[] fixedSalvageCases=
        {
            (0,false,false,false), (0,true,false,false), (1,true,false,false),
            (1,true,false,true), (1,false,true,false)
        };

        internal static int FixedSalvageCount => fixedSalvageCases.Length;

        private static RidgeConfig FixedSalvageRules() =>
            Preset((GridField("worksEnabled"),0),(GridField("fog"),1),
                (GridField("alloyLoad"),7),(GridField("salvagePercent"),50));

        private static IEnumerable<int> DrySalvageDeposits(RidgeMap estate,RidgeConfig rules) =>
            Enumerable.Range(0,estate.DrySites).Where(i=>
            {
                var material=estate.DepositClass(i);
                return material.Type!=0 && !RidgeLayout.IsRare(material.Type) && estate.Active(rules,i);
            });

        internal static (Duel Game,FixedSalvageInputs Inputs) AuthorFixedSalvage(int sample)
        {
            if((uint)sample>=fixedSalvageCases.Length) throw new ArgumentOutOfRangeException(nameof(sample));
            var (seat,known,homeOpen,blocked)=fixedSalvageCases[sample];
            var estate=CargoEstate();
            var rules=FixedSalvageRules();
            var (pad,rival)=estate.PairedHomes(0);
            var dry=DrySalvageDeposits(estate,rules).ToArray();
            int alternate=Array.Find(dry,i=>estate.DepositClass(i).Seat==0 &&
                Enumerable.Range(0,RidgeLayout.SlotCount).All(slot=>
                {
                    var point=estate.PickupAt(i,slot);
                    return RidgeConvoy.Fits(estate,Hull.Worker,point.X,point.Y);
                }));
            Require(dry.Contains(alternate),"Fixed salvage estate lacks a dry alternative for the exchanged seat");
            var (authored,worker,wreck,receiver)=Duel.FixedSalvagePosition(estate,rules,seat,pad,rival,alternate,
                known,homeOpen,blocked);
            var opening=authored.CaptureCheckpoint();
            var game=opening.Restore();
            var inputs=new FixedSalvageInputs(sample,seat,known,homeOpen,blocked,pad,alternate,worker,wreck,receiver);
            Require(opening.State.SequenceEqual(game.SaveState()) && AtFixedSalvageCut(game,inputs),
                $"Fixed salvage fixture changed placement or seat knowledge after restore. {inputs}");
            return (game,inputs);
        }

        internal static bool AtFixedSalvageCut(Duel game,FixedSalvageInputs inputs)
        {
            if((uint)inputs.Sample>=fixedSalvageCases.Length ||
                (inputs.Seat,inputs.Known,inputs.HomeOpen,inputs.Blocked)!=fixedSalvageCases[inputs.Sample] ||
                game.Tick!=0 || game.FreeSites || !game.Solo || !game.AllActiveSeatsReady ||
                !game.CheckpointTerrain.HasPrivateDeposits || !game.Config.Equals(FixedSalvageRules())) return false;
            var before=game.View(inputs.Seat);
            var dry=DrySalvageDeposits(game.CheckpointTerrain,game.Config);
            return before.HomePad==inputs.Pad && before.Own==Side.FarShore &&
                before.Layout.TrySite(inputs.Alternate,out _)==inputs.Known &&
                dry.Where(i=>before.Layout.TrySite(i,out _)).SequenceEqual(
                    inputs.Known ? new[]{inputs.Alternate} : Array.Empty<int>()) &&
                before.ReportedContact(inputs.Worker) is {Kind:Hull.Worker,Cargo:0,Scrap:0} &&
                before.ReportedContact(inputs.Receiver) is {Kind:Hull.Base} &&
                before.Wrecks.Any(w=>w.Id==inputs.Wreck);
        }

        private static void FixedSalvage(int index)
        {
            const int scrap=7;
            string id=$"cargo-projection-fixed-{index}";
            var (game,sample)=Scenario.Situation.Load<FixedSalvageInputs>(id,startGameplay:false);
            Require(sample.Sample==index,"Saved fixed salvage case changed");
            var estate=game.CheckpointTerrain;
            var rules=game.Config;
            int seat=sample.Seat,pad=sample.Pad,alternate=sample.Alternate,worker=sample.Worker,
                wreck=sample.Wreck,receiver=sample.Receiver;
            var before=game.View(seat);
            int home=RidgeLayout.HomeNode(pad);
            int wreckBefore=before.Wrecks.Single(w=>w.Id==wreck).Amount;
            Require(wreckBefore>scrap,"Fixed salvage needs a partial wreck lift");
            var minerals=Enumerable.Range(0,estate.SiteTotal).Select(game.SeamStock).ToArray();
            using var recording=game.Recording!;
            int node,returnTicks;
            Duel restored;
            (int LoadNode,int Slot,bool DropOnly,int Receiver) claim;
            using(Scenario.TimedGameplay(game,"fixed-salvage"))
            {
                Order(game,seat,Maneuver.Recover,worker,wreck);
                Until(game,rules.SalvageTicks+2,()=>Actor(game,seat,worker).Scrap>0 ||
                    Actor(game,seat,worker).Standby==Standby.NoLane,"Fixed salvage did not evaluate its service lane");

                if(!sample.HomeOpen && (!sample.Known || sample.Blocked))
                {
                    Advance(game,2);
                    var held=game.View(seat);
                    Require(Actor(game,seat,worker) is {State:Work.Salvage,Standby:Standby.NoLane,Cargo:0,Scrap:0,NodeId:-1} &&
                        held.Wrecks.Single(w=>w.Id==wreck).Amount==wreckBefore && held.Stock==before.Stock &&
                        held.Salvaged==before.Salvaged && held.Delivered==before.Delivered,
                        $"A hidden or blocked fixed lane lifted scrap. {sample} {game.CargoRoute(worker)}");
                    CapacityReplay(recording,game);
                    Console.WriteLine($"PASS fixed salvage {index} held without lifting or crediting scrap");
                    return;
                }

                node=sample.HomeOpen ? home : alternate;
                claim=game.StandingSalvageClaim(worker);
                var carried=game.View(seat);
                Require(claim.LoadNode==node && claim.Receiver==receiver && !claim.DropOnly &&
                    (uint)claim.Slot<RidgeLayout.SlotCount &&
                    (!sample.HomeOpen || claim.Slot==RidgeLayout.SlotCount/2) &&
                    Actor(game,seat,worker) is {Cargo:scrap,Scrap:scrap} &&
                    carried.Wrecks.Single(w=>w.Id==wreck).Amount==wreckBefore-scrap && carried.Stock==before.Stock,
                    $"Fixed salvage selected a different lane or paid before arrival. {sample} {game.CargoRoute(worker)}");
                var midstream=game.CaptureCheckpoint();
                restored=midstream.Restore();
                Require(midstream.State.SequenceEqual(restored.SaveState()) &&
                    restored.StandingSalvageClaim(worker)==claim,"Fixed salvage lost its claim on restore");
                while(game.Tick-carried.Tick<30*Duel.Rate && Actor(game,seat,worker).Scrap!=0)
                    game.Step();
                returnTicks=game.Tick-carried.Tick;
            }
            Scenario.Situation.CompareDirect(id,sample,restored,"fixed-restored-return",()=>
            {
                int tick=restored.Tick;
                using(Scenario.TimedGameplay(restored,"fixed-restored-return"))
                    Advance(restored,returnTicks);
                return (BitConverter.GetBytes(restored.Tick-tick),0);
            },validEndReport:true);
            var paid=game.View(seat);
            var arrival=estate.DeliveryAt(pad,claim.Slot,estate.NorthFace(pad,node));
            var workerAfter=Actor(game,seat,worker);
            Require(At(workerAfter,arrival) && workerAfter is {Cargo:0,Scrap:0} &&
                paid.Stock==before.Stock+scrap && paid.Salvaged==before.Salvaged+scrap &&
                paid.Delivered==before.Delivered && paid.DeliveredRare==before.DeliveredRare &&
                paid.AlloyFraction==before.AlloyFraction && minerals.SequenceEqual(
                    Enumerable.Range(0,estate.SiteTotal).Select(game.SeamStock)) &&
                game.SaveState().SequenceEqual(restored.SaveState()),
                $"Fixed salvage did not settle exactly once at its own receiver. {sample} {game.CargoRoute(worker)}");
            CapacityReplay(recording,game);
            Console.WriteLine($"PASS fixed salvage {index} settled once at the surveyed receiver");
        }

        internal static void CargoProjection() => Checks.RunFamilies("CARGO_PROJECTION");

        internal static IEnumerable<Checks.Family> CargoProjectionFamilies()
        {
            for(int index=0;index<FixedSalvageCount;index++)
            {
                int sample=index;
                yield return Checks.Family.Probe(()=>FixedSalvage(sample),$"FixedSalvage.{sample}");
            }
            yield return Checks.Family.Probe(SoloProjectionSettlement);
            yield return Checks.Family.Probe(CargoGuests);
            yield return Checks.Family.Probe(StandingSalvage,"SoloStandingSalvage");
        }

        private static void SoloProjectionSettlement()
        {
            var (game,inputs)=Scenario.Situation.Load<CargoProjectionInputs>("cargo-projection-solo",startGameplay:false);
            using var recording=game.Recording!;
            Require(inputs.Solo,"Mixed cargo projection needs the Solo authority");
            Duel replay;
            DuelView paid;
            int miner,node,initial;
            string outcome;
            using(Scenario.TimedGameplay(game,"cargo-projection"))
            {
                int victim=inputs.Victim;
                var estate=game.CheckpointSurvey;
                var config=game.Config;
                var yard=game.View(0);
                node=RidgeLayout.HomeNode(yard.HomePad);
                initial=game.SeamStock(node);
                var crew=yard.Units.Where(u=>u.Seat==0 && u.Kind==Hull.Worker).ToArray();
                int salvager=crew[0].Id, empty=crew[2].Id;
                miner=crew[1].Id;
                int recoverable=yard.Wrecks.Single(w=>w.Id==victim).Amount;
                Order(game,0,Maneuver.Recover,salvager,victim);
                CargoWait(game,yard,victim,salvager,miner,config.SalvageTicks+2*Duel.Rate,()=>Actor(game,0,salvager).Scrap>0,
                    "Wreck did not yield physical scrap");
                Order(game,0,Maneuver.Stop,salvager);
                var held=game.View(0);
                Require(held.Wrecks.Single(w=>w.Id==victim).Amount==recoverable-7 &&
                    game.SeamStock(node)==initial && held.Stock==yard.Stock && held.Salvaged==0 &&
                    held.Delivered==0 && Actor(game,0,empty).Cargo==0 &&
                    game.View(1).ReportedContact(salvager)==null,"Recovery disclosed, extracted or paid early");
                CargoSelection(held,1,7,0,salvager);
                CargoSelection(held,1,0,0,empty);
                CargoSelection(held,2,7,0,salvager,empty);
                CargoSelection(held,2,7,0,empty,salvager,salvager);
                CargoSelection(held,2,7,0,Own(game,0,Hull.Patrol).Id,salvager);
                CargoPacket(held,salvager);
                CargoCheckpoint(game,salvager);

                // A new load quote must not reclassify the first carrier's scrap.
                Adjust(game,GridField("alloyLoad"),3);
                Order(game,0,Maneuver.Gather,miner,node);
                var trip=Actor(game,0,miner);
                var points=Enumerable.Range(0,RidgeLayout.SlotCount).Select(i=>yard.Layout.PickupAt(node,i)).ToArray();
                Require(trip.NodeId==node && trip.State==Work.Gather && trip.Cargo==0 &&
                    points.Contains((trip.TargetX,trip.TargetY)) && held.Remaining[node]==initial,
                    $"Worker #{miner} was not sent to a surveyed pickup. {game.CargoRoute(miner)}");
                // The second hand starts across the HQ. The opening bound alone
                // is shorter than its ordered walk. Charge one measured outbound
                // leg only, never renew the budget for traffic, and retain the
                // original deadline as a progress and unpaid-cargo check.
                int travel=WorkLegTicks(game,0,trip);
                int progress=game.Tick+OpeningLimit;
                int limit=travel+game.Config.GatherTicks>OpeningLimit ? checked(OpeningLimit+travel) : OpeningLimit;
                CargoWait(game,yard,victim,salvager,miner,limit,()=>
                {
                    var hand=Actor(game,0,miner);
                    if(game.Tick==progress && hand.Cargo==0)
                        Require(hand.State==Work.Gather && hand.NodeId==node && !hand.RouteHeld &&
                            !At(hand,(trip.X,trip.Y)) && game.SeamStock(node)==initial &&
                            game.View(0).Stock==yard.Stock && Actor(game,0,salvager).Scrap==7,
                            $"No unpaid approach by {progress}. {game.CargoRoute(miner)}");
                    return hand.Cargo>0;
                },"Second worker did not extract ore");
                var reached=game.View(0);
                var loaded=reached.ReportedContact(miner)!;
                Require(loaded.State==Work.Return && loaded.NodeId==node && points.Any(p=>At(loaded,p)) &&
                    reached.Observed(node) && reached.Remaining[node]==initial-3 && game.SeamStock(node)==initial-3,
                    $"Worker #{miner} did not extract at the assigned mineral. {game.CargoRoute(miner)}");
                Order(game,0,Maneuver.Stop,miner);
                var mixed=game.View(0);
                var raw=mixed.ReportedContact(miner)!;
                Require(game.SeamStock(node)==initial-3 && (raw.Cargo,raw.CargoKind,raw.Scrap)==(3,0,0) &&
                    mixed.Stock==yard.Stock && mixed.Delivered==0 && mixed.Salvaged==0 &&
                    mixed.ReportedContact(salvager)!.Scrap==7,"Distinct material changed while carried");
                CargoSelection(mixed,2,7,3,miner,salvager);
                SeatPacket(mixed,out var received,preparedSurvey:mixed.Layout.Survey);
                CargoSelection(received,2,7,3,salvager,miner);
                CargoSelection(held,2,7,0,salvager,miner);
                Adjust(game,GridField("fog"),0);
                var bot=game.View(1);
                Require(RidgeRoster.PairedReport(bot) && !RidgeRoster.PairedLobby(bot,bot.Own,true),
                    "Solo bot confused with a human viewer");
                CargoRedacted(bot,salvager,miner);
                RejectRecording(()=>SeatPacket(bot,out _,preparedSurvey:estate.Survey),"Solo bot as a human peer");
                Order(game,0,Maneuver.Gather,salvager,node);
                CargoWait(game,yard,victim,salvager,miner,OpeningLimit,()=>game.View(0).Salvaged>0,"Recovery failed to reach receiver");
                paid=game.View(0);
                var works=new RidgeSite(RidgeHomestead.FoundingHQ(paid,0)!);
                var recycler=paid.ReportedContact(salvager)!;
                Require(ReceivingPoints(works).Any(p=>At(recycler,p)) &&
                    paid.Layout.Visible(recycler.X,recycler.Y,works.X,works.Y),
                    $"Scrap bypassed HQ #{works.Id} receiver. {game.CargoRoute(salvager)}");
                Require(paid.Stock==yard.Stock+7 && paid.Salvaged==7 && paid.Delivered==0 &&
                    paid.DeliveredRare==0 && paid.AlloyFraction==yard.AlloyFraction &&
                    paid.ReportedContact(salvager) is {Cargo:0,Scrap:0} &&
                    paid.ReportedContact(miner)!.Cargo==3 && game.SeamStock(node)==initial-3,
                    "Recycling changed ore, refined value or research eligibility");
                CargoSelection(paid,2,0,3,miner,salvager);
                replay=CapacityReplay(recording,game);
                CargoSelection(replay.View(0),2,0,3,miner,salvager);
                Require(game.Config.Equals(CargoRules(solo:false)),
                    "The real Solo Admin edits changed rules for the paired control");
                outcome=$"PASS cargo recovery 7 on #{salvager}, 3 ore on #{miner} " +
                    $"via node {node} slot {loaded.X},{loaded.Y} at {reached.Tick} (ordered {travel} ticks), " +
                    $"HQ #{works.Id} receipt at {paid.Tick}, owner selection, disclosure, wire refusals and replay";
            }
            CargoSettlement(replay,miner,node,initial,paid);
            Console.WriteLine(outcome);
        }

        // Resume the verified fork without rerunning the approach. The Far
        // Shore worker has three raw units and no civic rack. Change rates
        // before delivery to make the independently expected carry visible.
        private static void CargoSettlement(Duel game,int miner,int node,int initial,DuelView paid)
        {
            using var recording=Scenario.Record(game);
            Scenario.Situation.CompareBranch("cargo-projection-solo",game,"replay-settlement");
            using var timing=Scenario.TimedGameplay(game,"replay-fork-settlement");
            Adjust(game,GridField("alloyRecovery"),125);
            Order(game,0,Maneuver.Gather,miner,node);
            int travel=WorkLegTicks(game,0,Actor(game,0,miner));
            int deadline=checked(game.Tick+OpeningLimit+travel);
            // Recycling can settle at a cold shop. Ore must reach a real
            // face and wait for the owner's commissioning order.
            var works=new RidgeSite(RidgeHomestead.FoundingHQ(paid,0)!);
            var faces=ReceivingPoints(works).ToArray();
            bool AtReceiver()
            {
                var hand=Actor(game,0,miner);
                return At(hand,(hand.TargetX,hand.TargetY)) && faces.Any(p=>At(hand,p)) &&
                    paid.Layout.Visible(hand.X,hand.Y,works.X,works.Y);
            }
            Until(game,deadline-game.Tick,AtReceiver,"Ore failed to reach an HQ receiving face");
            game.Step();
            var held=game.View(0);
            Require(held.HomeWorks.Phase==SitePhase.Cold && held.Stock==paid.Stock &&
                held.Delivered==0 && held.AlloyFraction==paid.AlloyFraction &&
                held.ReportedContact(miner) is {Cargo:3,CargoKind:0,Scrap:0,State:Work.Return} && AtReceiver(),
                $"Cold kiln lost or credited ore. {game.CargoRoute(miner)}");
            Order(game,0,Maneuver.Found,0,(int)WorksAction.Commission);
            Require(game.Config.WorksSeat<=deadline-game.Tick,"Commissioning exceeds the return deadline");
            Advance(game,game.Config.WorksSeat-1);
            var seating=game.View(0);
            Require(seating.HomeWorks.Phase==SitePhase.Seating && seating.Stock==paid.Stock &&
                seating.Delivered==0 && seating.ReportedContact(miner)!.Cargo==3,
                "Ore credited during commissioning");
            Until(game,deadline-game.Tick,()=>Actor(game,0,miner).Cargo==0,"Commissioned kiln did not receive ore");
            Order(game,0,Maneuver.Stop,miner);
            var settled=game.View(0);
            Require(settled.HomeWorks.Online && settled.Stock==paid.Stock+3 && settled.AlloyFraction==75 &&
                settled.Delivered==3 && settled.DeliveredRare==0 && settled.Salvaged==7 &&
                game.SeamStock(node)==initial-3,"Three raw at 125 percent credited incorrectly");

            // This is an independent founding seam. A new budget must keep
            // measured depletion, and renewal replaces only one raw unit.
            var rules=game.Config;
            int first=GridField("west.home"),second=GridField("east.home");
            int change=RidgeConfig.Setting(first).Step;
            Adjust(game,first,rules[first]-change);
            Adjust(game,second,rules[second]-change);
            Require(game.SeamStock(node)==initial-change-3,"Budget edit erased extraction");
            Adjust(game,first,rules[first]);
            Adjust(game,second,rules[second]);
            Adjust(game,GridField("renewTicks"),Duel.Rate);
            Advance(game,Duel.Rate-1);
            Require(game.SeamStock(node)==initial-3,"Early replenishment");
            game.Step();
            var renewed=game.View(0);
            Require(game.SeamStock(node)==initial-2 && renewed.Observed(node) &&
                renewed.Remaining[node]==initial-2 && renewed.Stock==settled.Stock &&
                renewed.AlloyFraction==75 && renewed.Salvaged==7 && renewed.Delivered==3 &&
                renewed.DeliveredRare==0,"Renewal changed a wallet or delivery counter");
            CapacityReplay(recording,game);
        }
    }
}
