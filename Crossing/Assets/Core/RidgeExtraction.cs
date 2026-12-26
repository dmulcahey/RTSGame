#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class RidgeActions
    {
        private static readonly FieldOp[] transferLoad={FieldOp.Transfer}, unloadOre={FieldOp.Unload};
        public static FieldOp[] HarvestOptions(DuelView v,Contact actor) => HarvestOptions(actor);
        private static FieldOp[] HarvestOptions(Contact actor) => actor.Kind switch
        {
            Hull.Sifter => transferLoad,
            Hull.Sluice or Hull.Thimble => unloadOre,
            _ => Array.Empty<FieldOp>()
        };

        public static bool HarvestAccess(DuelView v,Contact actor,int node) =>
            HarvestReason(v,actor,node).Length==0;

        public static string HarvestReason(DuelView v,Contact actor,int node) =>
            HarvestQuote(new RidgeHarvestFacts(v,node),actor,node,out _);

        internal static string HarvestQuote(RidgeHarvestFacts v,Contact actor,int node,out HarvestLeg leg)
        {
            leg=default;
            if(actor.Seat!=v.Seat || actor.Health<=0 || !RidgeDesigns.Industrial(actor.Kind) ||
                !RidgeDesigns.Supports(v.Own,actor.Kind))
                return "Select your collector.";
            if((uint)node>=v.Layout.DrySites || !v.Layout.Active(v.Config,node))
                return "Choose an active land deposit.";
            if(actor.NodeId==node && actor.State is Work.Gather or Work.Return) return "";
            if(actor.Detail.Mode!=FieldOp.None) return "Stop the current assignment first.";
            if(actor.Cargo>0) return actor.Kind==Hull.Sifter ? "Transfer the load first." : "Unload first.";
            var seam=v.Layout.Site(node);
            if((seam.Seat!=v.Bank || v.Layout.CoastNode(node)) && (!v.Layout.FreePlacement || !v.Observed))
                return "Bring this deposit into sight.";
            if(v.Amount<=0 ||
                seam.Type==0 && seam.Seat==v.Bank && node!=HomeNode(v.HomePad))
                return "No material available.";
            leg=HarvestRoute(v,actor,node);
            return leg.Path==null ? "No open approach for this collector." : "";
        }

        public static string HarvestNeed(DuelView v,Contact actor,FieldOp op,int target) =>
            CargoQuote(new RidgeHarvestFacts(v),actor,op,target,out _);

        private static bool LoadedThimble(Contact actor) =>
            actor.Kind==Hull.Thimble && actor.Detail.Mode==FieldOp.None && actor.Cargo>0;

        internal static string CargoOperation(RidgeHarvestFacts v,Contact actor,FieldOp op,int target,
            out HarvestLeg leg)
        {
            leg=default;
            bool offered=CanOperate(v.Seat,v.Own,actor) && Array.IndexOf(HarvestOptions(actor),op)>=0 &&
                (actor.Kind!=Hull.Thimble || LoadedThimble(actor));
            string shape=OperationShape(offered,actor.Kind,op,target);
            return shape.Length!=0 ? shape : CargoQuote(v,actor,op,target,out leg);
        }

        internal static string CargoQuote(RidgeHarvestFacts v,Contact actor,FieldOp op,int target,out HarvestLeg leg)
        {
            leg=default;
            if(actor.Seat!=v.Seat || actor.Health<=0 || !RidgeDesigns.Industrial(actor.Kind) ||
                !RidgeDesigns.Supports(v.Own,actor.Kind))
                return "Select your collector.";
            if(actor.Detail.Mode!=FieldOp.None) return "Stop the current assignment first.";
            if(actor.Cargo<=0) return "Gather a load first.";
            if(op==FieldOp.Unload && target==0 && actor.Kind is Hull.Thimble or Hull.Sluice)
            {
                if(actor.State==Work.Return) return "Already returning this load.";
                if(actor.Kind==Hull.Thimble && v.Closed) return "Open the kiln or keep this load for recovery.";
                leg=HarvestRoute(v,actor,-1);
                return leg.Path==null ? "Open a route to a working HQ or depot." : "";
            }
            if(op!=FieldOp.Transfer || actor.Kind!=Hull.Sifter) return "Choose a valid cargo order.";
            if(actor.State is not (Work.Idle or Work.Gather)) return "Stop the Sifter first.";
            var carrier=v.Carrier(target);
            if(carrier==null || carrier.State!=Work.Idle || carrier.Detail.Mode!=FieldOp.None || carrier.Cargo>0)
                return "Choose an idle, empty Thimble of your own.";
            leg=HarvestRoute(v,carrier,-1,actor);
            return leg.Path==null ? "Clear the route to the Sifter’s rear bin." : "";
        }

        internal static bool KilnClosed(CampusReport k) => k.Phase!=SitePhase.None && !k.Online;

        internal readonly struct HarvestLeg
        {
            internal readonly int Host, Face, X, Y;
            internal readonly Stack<(int X,int Y)>? Path;
            internal HarvestLeg(int host,int face,int x,int y,Stack<(int X,int Y)> path)
            { Host=host; Face=face; X=x; Y=y; Path=path; }
        }

        // Quote the same working face for a player preview, a bot and an
        // accepted assignment. Only allied destinations reserve a stand.
        internal static HarvestLeg HarvestRoute(RidgeHarvestFacts v,Contact mover,int node,
            Contact? source=null,(int X,int Y)? avoid=null)
        {
            bool risk=v.Layout.WorldScale && ((source??mover).Flags&OrderFlags.Direct)!=0;
            int mask=v.Layout.OpenMask;
            for(int i=0;!risk && i<v.Layout.SpanCount;i++)
                if((v.Warnings&(1<<i))!=0 && (Math.Abs(mover.X-OriginX)>RidgeMap.GapHalf(i) ||
                    Math.Abs(mover.Y-v.Layout.SpanYAt(i,mover.X))>v.Layout.LaneClearance(i))) mask&=~(1<<i);
            var board=v.Layout.WithPassages(mask);
            var options=new List<(long Cost,int Host,int Face,int X,int Y)>();
            List<(int L,int T,int R,int B)>? traffic=null;
            void Offer(RidgeSite site,int i)
            {
                var p=RidgeConvoy.Door(site,mover.Kind,i);
                if(avoid.HasValue && p==avoid.Value || v.Taken(mover,source,p.X,p.Y) ||
                    !RidgeConvoy.Fits(board,mover.Kind,p.X,p.Y) || !board.Visible(p.X,p.Y,site.X,site.Y)) return;
                long dx=mover.X-p.X,dy=mover.Y-p.Y;
                long cost=dx*dx+dy*dy;
                // Prefer room for a later collection, without reserving that
                // space or refusing the current extraction on a scaled map.
                if(mover.Kind==Hull.Sifter)
                {
                    var rig=new RidgeSite(board.WorldScale,mover.Id,v.Seat,mover.Kind,p.X,p.Y,
                        board.WorldScale ? RidgeConvoy.Bearing(site.X-p.X,site.Y-p.Y) : 0,board.Scale,bank:v.Bank);
                    var rear=RidgeConvoy.Door(rig,Hull.Thimble,board.WorldScale ? 3 : i);
                    if(!RidgeConvoy.Fits(board,Hull.Thimble,rear.X,rear.Y) || !board.Visible(p.X,p.Y,rear.X,rear.Y))
                    {
                        if(!board.WorldScale) return;
                        cost+=1L<<48;
                    }
                }
                options.Add((cost,site.Id,i,p.X,p.Y));
            }
            if(source!=null)
            {
                int r=Duel.Gap(source.Kind,mover.Kind,board.Scale);
                if(!board.WorldScale && (Math.Abs(mover.X-source.X)>r || Math.Abs(mover.Y-source.Y)>r))
                    traffic=new List<(int,int,int,int)>{ (source.X-r,source.Y-r,source.X+r,source.Y+r) };
                // The rear is a local socket. Rotating the Sifter rotates
                // its only receiving bay, even for an idle loaded machine.
                if(board.WorldScale) Offer(new RidgeSite(source,bank:v.Bank),3);
                else for(int i=0;i<4;i++)
                {
                    var p=RidgeConvoy.Door(new RidgeSite(source,bank:v.Bank),mover.Kind,i);
                    if(source.NodeId>=0)
                    {
                        var seam=board.Site(source.NodeId);
                        if(Math.Sign(p.X-source.X)!=Math.Sign(source.X-seam.X) ||
                            Math.Sign(p.Y-source.Y)!=Math.Sign(source.Y-seam.Y)) continue;
                    }
                    Offer(new RidgeSite(source,bank:v.Bank),i);
                }
            }
            else if(node>=0)
            {
                var seam=board.Site(node);
                var size=board.Scale.DryOre(seam.Type);
                var box=board.WorldScale
                    ? new RidgeSite(node,v.Seat,Hull.Worker,seam.X,seam.Y,size.HalfX,size.HalfY,worldScale:true,scale:board.Scale,bank:v.Bank)
                    : new RidgeSite(node,v.Seat,Hull.Worker,seam.X,seam.Y,PadHalfX,NodeHalfZ);
                for(int i=0;i<(mover.Kind==Hull.Sifter ? 4 : RidgeSite.Faces);i++) Offer(box,i);
            }
            else for(int n=0;n<v.Count;n++)
                if(v.Receiver(n,out var receiver))
                    for(int i=0;i<RidgeSite.Faces;i++) Offer(receiver,i);

            options.Sort();
            foreach(var p in options)
            {
                var path=v.Approach(board,mover,source,p.X,p.Y,traffic);
                if(path==null || !risk && FrontierCampus.Applies(board,v.Bank,mover.X,mover.Y,p.X,p.Y) &&
                    !v.Safe(mover.Speed,mover.X,mover.Y,path)) continue;
                return new HarvestLeg(p.Host,p.Face,p.X,p.Y,path);
            }
            return default;
        }

        // A parked rig occupies less than its turning circle. A hauler has
        // to enter the last leg straight, even after diverting around traffic.
        internal static Stack<(int X,int Y)>? ToChute(Duel? game,RidgeMap board,RidgeSite rig,Hull kind,
            double x,double y,int tx,int ty,int heading,List<(int L,int T,int R,int B)>? traffic)
        {
            int r=board.Scale.Gap(rig.Kind,kind);
            var lead=rig.ToWorld(0,(int)Math.Ceiling(Math.Sqrt(2)*r)+2);
            int aim=RidgeConvoy.Bearing(tx-lead.X,ty-lead.Y);
            if(!RidgeConvoy.Clear(board,kind,lead.X,lead.Y,tx,ty,aim)) return null;
            if(Math.Abs(x-rig.X)>r || Math.Abs(y-rig.Y)>r)
            {
                traffic??=new List<(int,int,int,int)>();
                traffic.Add((rig.X-r,rig.Y-r,rig.X+r,rig.Y+r));
            }
            var path=RidgeConvoy.Plan(game,board,kind,x,y,lead.X,lead.Y,traffic,heading);
            if(path==null) return null;
            Battlefield.Append(game,path,(tx,ty));
            return path;
        }
    }

    public sealed partial class Duel
    {
        private void HarvestTravel(Unit u,RidgeActions.HarvestLeg leg)
        {
            u.TargetX=u.DeliveryX=leg.X;
            u.TargetY=u.DeliveryY=leg.Y;
            u.Slot=leg.Face;
            u.ServiceAt=Tick+Rate;
            ResumeNorth(u,leg.Path!);
        }

        private bool HarvestStart(Unit u,int node)
        {
            var facts=HarvestFacts(u.Seat,node);
            if(RidgeActions.HarvestQuote(facts,HarvestContact(u),node,out var leg).Length!=0) return false;
            if(leg.Path==null) return true; // Same assignment, including a quoted scoop.
            ReleaseTask(u);
            u.NodeId=node;
            u.State=Work.Gather;
            HarvestTravel(u,leg);
            return true;
        }

        private bool HarvestOrder(Unit u,Directive order)
        {
            var op=(FieldOp)order.X;
            int target=order.Y;
            var facts=HarvestFacts(u.Seat,carrier:target);
            if(RidgeActions.CargoOperation(facts,HarvestContact(u),op,target,out var leg).Length!=0 ||
                layout.WorldScale && (order.Flags&OrderFlags.Exact)!=0) return false;
            if(op==FieldOp.Unload)
            {
                ReleaseTask(u);
                u.DropOnly=u.Returning=true;
                u.State=Work.Return;
                u.Receiver=leg.Host;
                HarvestTravel(u,leg);
                return true;
            }
            var carrier=Find(target)!;
            ReleaseTask(carrier);
            carrier.State=Work.Move;
            HarvestTravel(carrier,leg);
            u.FieldPartner=u.FieldTarget=carrier.Id;
            carrier.FieldPartner=carrier.FieldTarget=u.Id;
            u.FieldMode=carrier.FieldMode=FieldOp.Transfer;
            return true;
        }

        private bool DispatchThimble(Unit u,Unit carrier)
        {
            var leg=RidgeActions.HarvestRoute(HarvestFacts(u.Seat),HarvestContact(carrier),-1,HarvestContact(u));
            if(leg.Path==null) return false;
            carrier.State=Work.Move;
            HarvestTravel(carrier,leg);
            return true;
        }

        // A stopped or destroyed partner releases the rendezvous. Ore stays
        // where it last changed hands. A laden carrier keeps its return leg.
        private static void UnlinkHarvest(Unit u)
        {
            u.FieldMode=FieldOp.None;
            u.FieldPartner=u.FieldTarget=u.FieldLeft=0;
            if(u.WorkTicks==0) u.FieldTotal=0;
        }
        private void LeaveHarvest(Unit u)
        {
            if(!RidgeDesigns.Industrial(u.Kind)) return;
            if(u.WorkTicks>0) u.FieldTotal=0;
            BreakTransfer(u);
        }
        private void BreakTransfer(Unit u)
        {
            if(u.Detail.Mode!=FieldOp.Transfer) return;
            var other=Find(u.Detail.Partner);
            UnlinkHarvest(u);
            if(u.Kind==Hull.Sifter && u.Cargo>0) u.Standby=Standby.Carrying;
            if(other==null || other.Detail.Mode!=FieldOp.Transfer || other.Detail.Partner!=u.Id) return;
            UnlinkHarvest(other);
            if(other.Kind==Hull.Thimble && other.Cargo==0)
            {
                RidgeStop(other);
                ReleaseTask(other);
                other.Standby=Standby.Ready;
            }
            else if(other.Kind==Hull.Sifter && other.Cargo>0) other.Standby=Standby.Carrying;
        }

        private void HarvestReturn(Unit u,bool alternate=false)
        {
            u.State=Work.Return;
            u.Returning=true;
            u.Receiver=-1;
            u.ServiceAt=Tick+Rate;
            if(u.Kind==Hull.Thimble && RidgeActions.KilnClosed(works[u.Seat]))
            {
                RidgeStop(u);
                // Recovery needs an idle Thimble with the actual load. A
                // still-folded opening shop instead keeps its standing order.
                if(works[u.Seat].Phase==SitePhase.Disabled) ReleaseTask(u);
                u.Standby=Standby.Carrying;
                return;
            }
            var facts=HarvestFacts(u.Seat);
            var leg=RidgeActions.HarvestRoute(facts,HarvestContact(u),-1,null,
                alternate ? (u.DeliveryX,u.DeliveryY) : null);
            if(leg.Path==null)
            {
                RidgeStop(u);
                u.Standby=Standby.NoReceiver;
                for(int i=0;i<facts.Count;i++)
                    if(facts.Receiver(i,out _)) { u.Standby=Standby.NoLane; break; }
                return;
            }
            u.Receiver=leg.Host;
            HarvestTravel(u,leg);
        }

        private void HarvestReceipt(Unit u)
        {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            watchActivity?.Mark(u.Key,Participation.Economy);
#endif
            var host=Find(u.Receiver);
            if(host==null || host.Health<=0 || host.Seat!=u.Seat || host.BuildTicks>0 ||
                !RidgeStanding.Producer(host.Kind) ||
                u.Kind==Hull.Thimble && RidgeActions.KilnClosed(works[u.Seat]))
            {
                if(u.Receiver>=0 || Tick>=u.ServiceAt) HarvestReturn(u);
                return;
            }
            if(u.Path?.Count>0)
            {
                if(u.Stalled>=2*Rate && Tick>=u.ServiceAt) HarvestReturn(u,true);
                return;
            }
            var door=RidgeConvoy.Door(SiteOf(host),u.Kind,u.Slot);
            if(Distance2(u,door.X,door.Y)>1 || !CurrentPassages.Visible(door.X,door.Y,host.MapX,host.MapY))
            { HarvestReturn(u,true); return; }
            if(!AlignCollector(u,host.X-u.X,host.Y-u.Y)) return;
            DeliverSeam(u);
            if(u.Kind==Hull.Sluice) u.FieldCharge=0;
            u.Standby=Standby.Ready;
            u.Slot=-1;
            if(u.Detail.Mode==FieldOp.Transfer)
            {
                u.State=Work.Idle;
                u.DropOnly=false;
                u.ServiceAt=Tick;
                return;
            }
            if(u.DropOnly || u.NodeId<0 || !layout.Active(Config,u.NodeId)) { ReleaseTask(u); return; }
            var seam=layout.Site(u.NodeId);
            if(remaining[u.NodeId]==0 && RidgeVisible(u.Seat,seam.X,seam.Y)) { ReleaseTask(u); return; }
            u.State=Work.Gather;
            u.ServiceAt=Tick;
        }

        private void HarvestPickup(Unit u)
        {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            watchActivity?.Mark(u.Key,Participation.Economy);
#endif
            if(u.Slot<0 || u.Path?.Count>0)
            {
                if(Tick<u.ServiceAt || u.Slot>=0 && u.Stalled<2*Rate) return;
                var leg=RidgeActions.HarvestRoute(HarvestFacts(u.Seat),HarvestContact(u),u.NodeId,null,
                    u.Slot<0 ? null : (u.DeliveryX,u.DeliveryY));
                if(leg.Path!=null) HarvestTravel(u,leg);
                else
                {
                    RidgeStop(u);
                    u.Slot=-1;
                    u.ServiceAt=Tick+Rate;
                    u.Standby=Standby.NoLane;
                }
                return;
            }
            var seam=layout.Site(u.NodeId);
            if(Distance2(u,u.DeliveryX,u.DeliveryY)>1 || remaining[u.NodeId]<=0 ||
                !CurrentPassages.Visible(u.DeliveryX,u.DeliveryY,seam.X,seam.Y))
            { ReleaseTask(u); return; }
            if(!AlignCollector(u,seam.X-u.X,seam.Y-u.Y)) return;
            bool starting=u.WorkTicks==0;
            if(!ExtractSeam(u))
            {
                if(starting) u.FieldTotal=u.WorkTicks+1;
                return;
            }
            u.FieldTotal=0;
            if(u.Kind==Hull.Sifter)
            {
                u.FieldCharge=0;
                u.Standby=Standby.Carrying;
                return;
            }
            // Private action ticks let the carrying pose follow the committed
            // scoop even after Stop, reconnection or a change of observer.
            if(u.Kind==Hull.Sluice) u.FieldCharge=Tick;
            u.DropOnly=remaining[u.NodeId]==0;
            HarvestReturn(u);
        }

        private bool AlignCollector(Unit u,double dx,double dy)
        {
            if(layout.WorldScale)
            {
                int angle=Math.Abs(TravelHeading(u)-RidgeConvoy.Bearing(dx,dy));
                // Rounding a socket to the nearest millimetre may change its
                // bearing by one step. A real pivot needs the whole sweep.
                if(Math.Min(angle,RidgeHeading.Turn-angle)>1 && (!CurrentPassages.TurnClear(u.Kind,u.X,u.Y,u.X,u.Y) ||
                    Conflict(u,u.X,u.Y,false)!=null))
                {
                    u.Standby=Standby.NoLane;
                    return false;
                }
                if(u.Standby==Standby.NoLane) u.Standby=Standby.Ready;
            }
            SetHull(u,dx,dy);
            if(layout.WorldScale) u.Heading=TravelHeading(u);
            return true;
        }

        private void HarvestTransfer(Unit u,Unit carrier)
        {
#if CROSSING_DIAGNOSTICS || CROSSING_CHECKS
            watchActivity?.Mark(u.Key,Participation.Economy);
            watchActivity?.Mark(carrier.Key,Participation.Economy);
#endif
            if(carrier.Returning) return;
            if(carrier.Slot<0 || carrier.Path?.Count>0)
            {
                if(Tick<carrier.ServiceAt || carrier.Slot>=0 && carrier.Stalled<2*Rate) return;
                if(!DispatchThimble(u,carrier))
                {
                    RidgeStop(carrier);
                    carrier.Slot=-1;
                    carrier.ServiceAt=Tick+Rate;
                    carrier.Standby=Standby.NoLane;
                }
                return;
            }
            var rear=RidgeConvoy.Door(SiteOf(u),carrier.Kind,carrier.Slot);
            if(carrier.Cargo!=0 || Distance2(carrier,rear.X,rear.Y)>1 ||
                !CurrentPassages.Visible(rear.X,rear.Y,u.MapX,u.MapY))
            { BreakTransfer(u); return; }
            if(!layout.WorldScale) SetHull(u,u.X-carrier.X,u.Y-carrier.Y);
            if(!AlignCollector(carrier,u.X-carrier.X,u.Y-carrier.Y)) return;
            if(u.Detail.Left==0)
            {
                u.FieldTotal=carrier.FieldTotal=u.FieldLeft=Config.GatherTicks;
                u.Standby=Standby.Ready;
            }
            carrier.FieldLeft=--u.FieldLeft;
            if(u.Detail.Left>0) return;
            // This is the sole handoff. The receiver will settle the raw
            // units once through the same ledger as a worker or skimmer.
            carrier.Cargo=u.Cargo;
            carrier.CargoKind=u.CargoKind;
            carrier.LoadNode=u.LoadNode;
            carrier.DropOnly=true;
            u.Cargo=u.CargoKind=u.FieldTotal=carrier.FieldTotal=0;
            u.LoadNode=-1;
            u.FieldCharge=Tick;
            RidgeCredit(u);
            HarvestReturn(carrier);
            if(u.NodeId<0 || !layout.Active(Config,u.NodeId) || remaining[u.NodeId]==0) ReleaseTask(u);
        }

        partial void HarvestVisit();

        private void HarvestActor(Unit u)
        {
            HarvestVisit();
            if(u.Detail.Mode==FieldOp.Transfer)
            {
                var partner=Find(u.Detail.Partner);
                if(partner==null || partner.Health<=0 || partner.Detail.Partner!=u.Id ||
                    partner.Detail.Mode!=FieldOp.Transfer)
                {
                    BreakTransfer(u);
                    if(u.Kind==Hull.Thimble && u.Cargo==0) { RidgeStop(u); ReleaseTask(u); }
                }
                else if(u.Kind==Hull.Sifter && u.Cargo>0) { HarvestTransfer(u,partner); return; }
            }
            if(u.Returning && u.Cargo>0) HarvestReceipt(u);
            else if(u.State==Work.Gather && u.NodeId>=0 && u.Cargo==0) HarvestPickup(u);
        }

        private void HarvestStep(int seat)
        {
            var collectors=units.ForSeat(seat).Industrial;
            if(collectors.Count==0) return;
#if CROSSING_CHECKS
            if(dueWork.Scan || candidates?.Blockers==false)
            {
                foreach(var actor in collectors) HarvestActor(actor);
                return;
            }
#endif
            var active=dueWork.Select(this,RidgePhase.Economy,seat,harvest:true);
            // Do not walk a long almost-empty mask for an isolated pair
            // in a large army. Both sources retain the same roster order.
            if(active.Empty) return;
            if(collectors.Count<=CandidateWords(units.Count))
            {
                foreach(var actor in collectors) HarvestActor(actor);
                return;
            }
            for(int i=active.Next();i>=0;i=active.Next()) HarvestActor(units[i]);
        }
    }
}
