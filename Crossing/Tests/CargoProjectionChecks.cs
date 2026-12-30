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
        // Exercise the same clearance rule as the one-hit yard staging.
        // Occupied crew ground must fail even on a valid recovery lane.
        internal bool CargoLaneClear(int target,int collector)
        {
            var victim=Find(target)!;
            var crew=Find(collector)!;
            return RidgeOpen(victim,victim.MapX,victim.MapY) && !RidgeOpen(victim,crew.MapX,crew.MapY);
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
        // Protect the duplicate scrap field on the current DL43 wire separately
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
            Require(DuelWire.Version==0x33344C44 &&
                BinaryPrimitives.ReadInt32LittleEndian(suffix)==7 &&
                BinaryPrimitives.ReadInt32LittleEndian(suffix[4..])==0 &&
                BinaryPrimitives.ReadInt32LittleEndian(operation.ToArray().AsSpan()[^13..])==7,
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

        private static void CargoWait(Duel game,DuelView yard,int victim,int salvager,int miner,
            int budget,Func<bool> done,string reason)
        {
            int start=game.Tick;
            try { Until(game,budget,done,reason); }
            catch(InvalidOperationException error) when (ReferenceEquals(error.Data["Match"],game) &&
                Equals(error.Data["Expected"],reason))
            {
                var home=game.Deployment!.Home(0);
                int node=RidgeLayout.HomeNode(yard.HomePad);
                throw Scenario.Timeout(game,$"{reason} since {start}, wreck #{victim}, node {node} " +
                    $"stock {game.SeamStock(node)}/{yard.Remaining[node]}, HQ #{home.Site.Id} " +
                    $"opening #{RidgeHomestead.OpeningId(0,home.Hauler)} {home.Pickup} to {home.Receiver}. " +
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
        private static void CargoGuests(RidgeMap estate,RidgeConfig config)
        {
            var game=CargoOpening(estate,config,false,out int victim);
            using var recording=Scenario.Record(game);
            game.Step();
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

        internal static void CargoProjection()
        {
            var config=Preset((GridField("alloyLoad"),7),(GridField("salvagePercent"),50),
                (GridField("alloyRecovery"),300));
            var estate=CargoEstate();
            var game=CargoOpening(estate,config,true,out int victim);
            using var recording=Scenario.Record(game);
            game.Step();
            var yard=game.View(0);
            int node=RidgeLayout.HomeNode(yard.HomePad), initial=game.SeamStock(node);
            var crew=yard.Units.Where(u=>u.Seat==0 && u.Kind==Hull.Worker).ToArray();
            int salvager=crew[0].Id, miner=crew[1].Id, empty=crew[2].Id;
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
            var paid=game.View(0);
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
            var replay=CapacityReplay(recording,game);
            CargoSelection(replay.View(0),2,0,3,miner,salvager);
            CargoGuests(estate,game.Config);
            Console.WriteLine($"PASS cargo recovery 7 on #{salvager}, 3 ore on #{miner} " +
                $"via node {node} slot {loaded.X},{loaded.Y} at {reached.Tick} (ordered {travel} ticks), " +
                $"HQ #{works.Id} receipt at {paid.Tick}, owner selection, disclosure, wire refusals and replay");
        }
    }
}
