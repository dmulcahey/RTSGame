#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    // Private Stage driver. An observer of published owner reports can
    // propose one ordinary order, never reserve a service or mutate a world.
    internal sealed class StageSupply
    {
        private readonly int selected;
        public StageSupply(int selectedWorker) { selected=selectedWorker; }
        public int ScoutTick {get;private set;}=-1;
        public int DockId {get;private set;}=-1;
        public int CarrierId {get;private set;}=-1;
        public int ReceiverId {get;private set;}=-1;
        public int DistrictId {get;private set;}=-1;
        public int Node {get;private set;}=-1;
        public int Project=>2;
        public int InterruptedTick {get;private set;}=-1;
        public int UsedTick {get;private set;}=-1;
        public int RecoveredTick {get;private set;}=-1;
        public int ProducedTick {get;private set;}=-1;
        public int KnownTick {get;private set;}=-1;
        public int BuiltTick {get;private set;}=-1;
        public int LoadedTick {get;private set;}=-1;
        public int DeliveredTick {get;private set;}=-1;
        public int BoatId {get;private set;}=-1;
        public int BoatReturnTick {get;private set;}=-1;
        public int BoatNode {get;private set;}=-1;
        public int BoatLoadedTick {get;private set;}=-1;
        public int BoatBefore {get;private set;}=-1;
        public int BoatAfter {get;private set;}=-1;
        public int PaidTick {get;private set;}=-1;
        public int DeliveryBefore {get;private set;}=-1;
        public int DeliveryAfter {get;private set;}=-1;
        public int DistrictCarrierId {get;private set;}=-1;
        public int DistrictLoadTick {get;private set;}=-1;
        public int DistrictNode {get;private set;}=-1;
        public int RecoveryLoadTick {get;private set;}=-1;
        public int BoatLastLoad {get;private set;}=-1;
        public int LastLoad {get;private set;}=-1;
        public int Traffic=>traffic.Count;
        public bool Complete=>commissioned && UsedTick>=0 && RecoveredTick>=0 && ProducedTick>=0 && BoatReturnTick>=0
            && Traffic>0 && ScoutTick>=0 && KnownTick>=0 && DeliveredTick>=0;

        private readonly HashSet<int> traffic=new();
        private static long Gap(int x,int y,int a,int b)=>(long)(x-a)*(x-a)+(long)(y-b)*(y-b);
        private static long Sq(int a)=>(long)a*a;
        private static long Range(Contact u,(int X,int Y) p)=>Gap(u.X,u.Y,p.X,p.Y);
        private int last=-1, first=-1,commission=-1,dockOrder=-1,depotOrder=-1,shipOrder=-1,training=-1;
        private int scout=-1,rareScout=-1,depotBuilder=-1,scouted=-1,landCargo,waterCargo;
        private int previousAlloy,previousRare,previousStock,previousDelivered,previousTick;
        private int interruptionBalance=-1,resume=-1,guards=-1;
        private bool commissioned;
        private readonly Dictionary<int,(int Node,int Tick)> laden=new();
        private int position, shoreProbe, blockedAt=-1, dockHeld=-1;
        private readonly List<(int X,int Y)> avoided=new();
        private bool preposition;
        private int[] workers=Array.Empty<int>();
        private ShoreSite[] shores=Array.Empty<ShoreSite>();
        private ShoreSite shore;
        private int coast,lot,rareNode=-1,waterNode=-1;
        private bool haveShore;
        private readonly Dictionary<int,int> retry=new();
        private readonly Dictionary<int,(bool Disclosed,int Cursor)> approach=new();
        private readonly HashSet<int> skipped=new();
        private readonly Dictionary<int,int> refusals=new();
        private readonly Dictionary<int,int> held=new();
        private Directive? pending;
        private static bool Working(Contact u)=>u.State==Work.Gather || u.State==Work.Return;
        private bool Ready(Contact u,int tick)=>!retry.TryGetValue(u.Id,out int next)||next<=tick;
        private Directive? Send(Directive proposal) => pending=proposal;
        private static List<int> Prospects(DuelView v,bool water,int x,int y)
        {
            var rows=new List<(long Gap,int Id)>();
            for(int i=0;i<v.Layout.SiteTotal;i++)
            {
                var c=v.Layout.DepositClass(i);
                if(v.Layout.WetNode(i)!=water || (!water && !RidgeLayout.IsRare(c.Type)) ||
                    v.KnownSeam(i) && v.Remaining[i]==0 ||
                    !v.TryProspect(i,out var p)) continue;
                rows.Add((Gap(x,y,p.X,p.Y),i));
            }
            rows.Sort();
            return rows.Select(p=>p.Id).ToList();
        }

        private int Prospect(DuelView v,bool water,Contact origin)=>
            Prospects(v,water,origin.X,origin.Y).Where(id=>!skipped.Contains(id)).DefaultIfEmpty(-1).First();

        private void Retire(int id,int observer)
        {
            skipped.Add(id);
            approach.Remove(observer);
            held.Remove(observer);
            if(id==waterNode) waterNode=-1;
            else
            {
                rareNode=-1;
                position=lot=0;
                preposition=false;
                held.Remove(CarrierId);
            }
        }

        // Never abandon a load or substitute a different seam for the
        // interrupted route. Only change an uncommitted search on owner evidence.
        private bool Stalled(DuelView v,int id,Contact actor)
        {
            if(id<0 || actor.Cargo>0)return false;
            if(v.KnownSeam(id) && v.Remaining[id]==0)return true;
            if(refusals.TryGetValue(id,out int count) && count>=RidgeLayout.SlotCount)return true;
            if(!actor.RouteHeld){held.Remove(actor.Id);return false;}
            if(!held.TryGetValue(actor.Id,out int since)){held[actor.Id]=v.Tick;return false;}
            return v.Tick-since>=3*Duel.Rate;
        }

        private void NextDock()
        {
            haveShore=false;
            dockHeld=dockOrder=scouted=ScoutTick=-1;
            shoreProbe=0;
        }

        private void Prepare(DuelView v,Contact[] own,Contact hand,Contact home)
        {
            first=v.Tick;
            workers=own.Where(u=>u.Kind==Hull.Worker && u.Id!=selected).Select(u=>u.Id).ToArray();
            var scouts=own.Where(u=>u.Kind==Hull.Patrol || u.Kind==Hull.Scout).Select(u=>u.Id).ToArray();
            if(workers.Length==0 || scouts.Length<2)return;
            CarrierId=workers[^1];
            depotBuilder=workers[0];
            scout=scouts[^1];
            rareScout=scouts[1];
            var water=Prospects(v,true,home.X,home.Y);
            double Score(ShoreSite p)
            {
                double best=double.PositiveInfinity;
                foreach(int id in water)
                    if(v.TryProspect(id,out var q))
                        best=Math.Min(best,Math.Sqrt(Gap(q.X,q.Y,p.Berth.X,p.Berth.Y)));
                return Math.Sqrt(Range(hand,p.Service))/hand.Speed+
                    2*best/v.Config.Speed(Hull.Skimmer,v.Own);
            }
            var chart=v.Layout.Coast;
            shores=chart.Beaches(hand.X,hand.Y,true)
                .Where(p=>!chart.Disconnected(hand.X,hand.Y,p.Service.X,p.Service.Y))
                .OrderBy(Score).ToArray();
        }
        private bool NextShore(DuelView v,Contact hand)
        {
            if(haveShore)return true;
            if(RidgeSiting.Ready(v,hand.Id,Hull.Dock)!="")return false;
            for(int n=0;n<16 && coast<shores.Length;n++)
            {
                var p=shores[coast++];
                if(!RidgeFleet.CanLaunch(v.Layout,p,v.Seat)||
                    RidgeSiting.Probe(v,hand.Id,Hull.Dock,p.X,p.Y,p.Heading)!="")continue;
                shore=p;
                haveShore=true;
                return true;
            }
            return false;
        }

        private Directive? Plot(DuelView v,Contact u,Contact home)
        {
            if(RidgeSiting.Ready(v,u.Id,Hull.Depot)!="")return null;
            if(rareNode<0 || !v.Layout.TrySite(rareNode,out var seam))return null;
            // Face the working pickup edge. A depot behind the seam can
            // lose every loaded return to HQ and leave a single district.
            var edge=v.Layout.PickupAt(rareNode,RidgeLayout.SlotCount/2);
            double bearing=Math.Atan2(edge.Y-seam.Y,edge.X-seam.X);
            for(int i=0;i<10 && lot<480;i++)
            {
                int j=lot++;
                double angle=bearing+2*Math.PI*(j%24)/24;
                int radius=10000+2000*(j/24);
                int x=seam.X+(int)(radius*Math.Cos(angle)), y=seam.Y+(int)(radius*Math.Sin(angle));
                if(avoided.Any(a=>Gap(a.X,a.Y,x,y)<Sq(5000)))continue;
                if(RidgeSiting.Probe(v,u.Id,Hull.Depot,x,y)!="")continue;
                var footprint=RidgeSiting.Site(v.Layout,0,v.Seat,Hull.Depot,x,y,0);
                if(!v.Units.Any(c=>c.Id!=u.Id && c.Health>0 && c.Seat==v.Seat &&
                    c.State==Work.Idle && RidgeConvoy.Blocks(footprint,c.Kind,c.X,c.Y)))
                    return new Directive(Maneuver.PlaceDepot,u.Id,x,y);
            }
            return null;
        }

        // An indication is only a search square. Only a published contact
        // can replace it with an exact location.
        private Directive? Search(DuelView v,Contact u,int id)
        {
            if(!Ready(u,v.Tick)||!v.TryProspect(id,out var q))return null;
            bool sight=v.Layout.TrySite(id,out var p);
            if(sight)q=(p.X,p.Y);
            int start=approach.TryGetValue(u.Id,out var prior) && prior.Disclosed==sight ? prior.Cursor : 0;
            if(u.State==Work.Move && (!sight || Gap(u.TargetX,u.TargetY,q.X,q.Y)<Sq(v.SeamSurveyRange(id))))return null;
            // Eight bearings per ring. Once a position is disclosed, start
            // a fresh close survey around it instead of circling its old tile.
            int limit=sight ? 8 : 24;
            for(int attempt=0;attempt<16 && start+attempt<limit;attempt++)
            {
                int j=start+attempt;
                double a=2*Math.PI*(j%8)/8;
                int radius=u.Kind==Hull.Skimmer && j==0 ? 0 :
                    sight ? (v.SeamSurveyRange(id)*3/4) : (DuelView.ProspectHalfWidth*(1+(j/8)%3)/2);
                int x=q.X+(int)(radius*Math.Cos(a)),y=q.Y+(int)(radius*Math.Sin(a));
                if(!v.Layout.Contains(x,y) || Gap(u.X,u.Y,x,y)<Sq(500)) continue;
                if(u.Kind==Hull.Skimmer ? !RidgeFleet.Navigable(v.Layout,x,y,v.Seat) :
                    !RidgeConvoy.Fits(v.Layout,u.Kind,x,y))continue;
                approach[u.Id]=(sight,j+1);
                return new Directive(Maneuver.March,u.Id,x,y);
            }
            if(start+16>=limit)Retire(id,u.Id);
            else approach[u.Id]=(sight,start+16);
            return null;
        }

        // The seat receives poses, not the host's private service assignment.
        // Match a single open receiving face within this report interval.
        private int Receipt(DuelView v,Contact[] own,Contact u)
        {
            int dt=v.Tick-previousTick;
            if(dt<=0)return -1;
            // A late poll can span the only delivery enabling this purchase.
            // Reject ambiguous faces. CheckSupply verifies the exact unload step.
            int reach=2+(int)Math.Ceiling((double)dt*u.Speed/Duel.Rate);
            int found=-1;
            foreach(var c in own)
            {
                if(c.BuildTicks!=0 || c.Kind==Hull.Dock || !RidgeStanding.Producer(c.Kind))continue;
                var lot=RidgeSiting.Site(v.Layout,c.Id,v.Seat,c.Kind,c.X,c.Y,c.Heading);
                bool Near((int X,int Y) p)=>Range(u,p)<=Sq(reach) && !v.Layout.Blocked(p.X,p.Y) && v.Layout.Visible(p.X,p.Y,lot.X,lot.Y);
                bool match=false;
                for(int k=0;k<RidgeLayout.SlotCount && !match;k++)
                    match=Near(lot.Delivery(k,true)) || Near(lot.Delivery(k,false));
                for(int k=0;k<RidgeSite.Faces && !match;k++)match=Near(lot.Approach(k));
                if(!match)continue;
                if(found>=0)return -1;
                found=c.Id;
            }
            return found;
        }

        private void Observe(DuelView v,Contact[] own,Contact? carrier,Contact? boat)
        {
            commissioned|=v.WorksFor(v.Seat).Online;
            if(carrier!=null)
            {
                if(carrier.Cargo>0 && carrier.CargoKind!=0 && carrier.NodeId>=0)
                {
                    if(landCargo==0 && DeliveredTick<0 && BuiltTick>=0 && v.Tick>BuiltTick &&
                        v.DeliveredRare+carrier.Cargo>=v.Config.RequiredRare(Project) &&
                        v.Rare+carrier.Cargo>=v.Config.ProjectRare(Project))
                    {
                        LoadedTick=v.Tick;
                        Node=carrier.NodeId;
                        traffic.Clear();
                    }
                    if(LoadedTick>=0 && DeliveredTick<0)LastLoad=v.Tick;
                    if(resume>=0 && RecoveredTick<0)RecoveryLoadTick=v.Tick;
                    if(LoadedTick>=0 && DeliveredTick<0)foreach(var other in own)
                        if(other.Id!=carrier.Id && other.Kind==Hull.Worker &&
                            (Working(other)||other.State==Work.Move) &&
                            Gap(carrier.X,carrier.Y,other.X,other.Y)<=Sq(12000))traffic.Add(other.Id);
                }
                if(landCargo>0 && carrier.Cargo==0 && v.DeliveredRare>previousDelivered)
                {
                    int receiver=Receipt(v,own,carrier);
                    if(DeliveredTick<0 && LoadedTick>BuiltTick && receiver>0 &&
                        (previousDelivered<v.Config.RequiredRare(Project) || previousRare<v.Config.ProjectRare(Project)) &&
                        v.DeliveredRare>=v.Config.RequiredRare(Project) && v.Rare>=v.Config.ProjectRare(Project))
                    {
                        DeliveryBefore=previousRare;
                        DeliveryAfter=v.Rare;
                        DeliveredTick=v.Tick;
                        ReceiverId=receiver;
                    }
                    if(resume>=0 && RecoveredTick<0 && receiver==ReceiverId)RecoveredTick=v.Tick;
                }
                landCargo=carrier.CargoKind!=0 ? carrier.Cargo : 0;
            }
            if(boat!=null)
            {
                if(boat.Cargo>0 && BoatReturnTick<0)BoatLastLoad=v.Tick;
                if(boat.Cargo>0 && BoatLoadedTick<0){ BoatLoadedTick=v.Tick; BoatNode=boat.NodeId; }
                if(waterCargo>0 && boat.Cargo==0 && v.Delivered>previousAlloy && BoatReturnTick<0)
                {
                    BoatBefore=previousStock; BoatAfter=v.Stock; BoatReturnTick=v.Tick;
                }
                waterCargo=boat.Cargo;
            }
            foreach(var u in own)
            {
                if(u.Kind!=Hull.Worker || u.Id==CarrierId)continue;
                // A return lane can also belong to a recovered wreck.
                // Only an observed ore load can witness district production.
                if(u.Cargo>0)
                {
                    var cargo=new RidgeCargoTotals();
                    cargo.Include(u);
                    if(cargo.RawAlloy>0 && u.NodeId>=0)laden[u.Id]=(u.NodeId,v.Tick);
                    else laden.Remove(u.Id);
                    continue;
                }
                if(laden.TryGetValue(u.Id,out var load) && laden.Remove(u.Id) && InterruptedTick>=0 && load.Tick>InterruptedTick && ProducedTick<0 &&
                    v.Delivered>previousAlloy && v.Delivered>interruptionBalance)
                {
                    int site=Receipt(v,own,u);
                    if(site>0 && site!=ReceiverId)
                    {
                        DistrictId=site; ProducedTick=v.Tick;
                        DistrictCarrierId=u.Id; DistrictLoadTick=load.Tick; DistrictNode=load.Node;
                    }
                }
            }
            previousTick=v.Tick;
            previousAlloy=v.Delivered;
            previousRare=v.Rare;
            previousStock=v.Stock;
            previousDelivered=v.DeliveredRare;
        }

        public Directive? Next(DuelView v)
        {
            if(pending.HasValue || Complete || v.Tick<=last || v.Tick>12600 || v.Paused ||
               !v.Solo || v.IsAllSeatsObserver || v.Seat!=0 || v.Own!=Side.Custodians || !v.InPlay(v.Seat))return null;
            last=v.Tick;
            var own=v.Units.Where(u=>u.Seat==v.Seat && u.Health>0).ToArray();
            Contact? Actor(int id)=>own.FirstOrDefault(u=>u.Id==id);
            var home=own.FirstOrDefault(u=>u.Kind==Hull.Base && u.BuildTicks==0);
            var hand=Actor(selected);
            if(home==null || hand==null || hand.Kind!=Hull.Worker)return null;
            if(first<0)Prepare(v,own,hand,home);
            var carrier=Actor(CarrierId);
            var scoutUnit=Actor(scout);
            var spotter=Actor(rareScout);
            var builder=Actor(depotBuilder);
            var dock=own.FirstOrDefault(u=>u.Kind==Hull.Dock);
            var depot=own.FirstOrDefault(u=>u.Kind==Hull.Depot && u.BuildTicks==0);
            var boat=own.FirstOrDefault(u=>u.Kind==Hull.Skimmer);
            if(dock!=null){DockId=dock.Id;if(dock.BuildTicks==0 && BuiltTick<0)BuiltTick=v.Tick;}
            if(boat!=null)BoatId=boat.Id;
            Observe(v,own,carrier,boat);
            if(carrier==null || builder==null)return null;
            if(commission<0 && (!retry.TryGetValue(0,out int next) || v.Tick>=next))return Send(new Directive(Maneuver.Found,0,(int)WorksAction.Commission));
            int source=RidgeLayout.HomeNode(v.HomePad);
            if(dockOrder>=0 && dock==null && hand.State==Work.Build && hand.Placement &&
               hand.PlannedKind==Hull.Dock && hand.FoundationId<=0 && hand.RouteHeld)
            {
                if(dockHeld<0)dockHeld=v.Tick;
                if(Ready(hand,v.Tick) && v.Tick-dockHeld>=3*Duel.Rate)
                    return Send(new Directive(Maneuver.Stop,hand.Id));
            }
            else dockHeld=-1;
            bool Surveyed()=>rareNode>=0 && v.KnownSeam(rareNode) && v.Remaining[rareNode]>0 &&
                (!v.Layout.CoastNode(rareNode) || v.Observed(rareNode));
            if(LoadedTick<0 && carrier.Cargo==0 && (Stalled(v,rareNode,carrier) ||
                spotter!=null && !Working(carrier) && !Surveyed() && Stalled(v,rareNode,spotter)))
                Retire(rareNode,rareScout);
            if(rareNode<0)rareNode=Prospect(v,false,home);
            foreach(int id in workers)
            {
                var u=Actor(id);
                if(u==null || id==CarrierId || id==depotBuilder && depotOrder>=0 ||
                    !Ready(u,v.Tick) || Working(u) || u.State==Work.Build)continue;
                if(v.KnownSeam(source) && RidgeStanding.WorkerGatherEligibility(v,u,source)=="")
                    return Send(new Directive(Maneuver.Gather,u.Id,source));
            }
            if(dockOrder<0 && Ready(hand,v.Tick) && NextShore(v,hand))
            {
                if(scoutUnit!=null && scouted<0 && shoreProbe<3 && Ready(scoutUnit,v.Tick))
                {
                    var look=shore.At(-shore.Pier.ServiceDistance-2500*shoreProbe++);
                    if(RidgeConvoy.Fits(v.Layout,scoutUnit.Kind,look.X,look.Y))
                        return Send(new Directive(Maneuver.March,scoutUnit.Id,look.X,look.Y,flags:OrderFlags.Direct));
                }
                if(scouted>=0 || shoreProbe>=3)return Send(new Directive(Maneuver.PlaceDock,hand.Id,shore.X,shore.Y,shore.Heading));
            }
            bool SeesShore(Contact u)=>Range(u,(shore.X,shore.Y))<=Sq(RidgeAdvance.Sight(v,u)) &&
                v.Layout.Visible(u.X,u.Y,shore.X,shore.Y);
            if(ScoutTick<0 && haveShore && (scouted>=0 && scoutUnit!=null && SeesShore(scoutUnit) ||
                dockOrder>=0 && BuiltTick<0 && SeesShore(hand)))
                ScoutTick=v.Tick;
            if(builder.State==Work.Build && builder.RouteHeld && builder.FoundationId<=0 && depotOrder>=0)
            {
                if(blockedAt<0)blockedAt=v.Tick;
                if(Ready(builder,v.Tick) && v.Tick-blockedAt>=3*Duel.Rate)
                {
                    avoided.Add((builder.PlannedX,builder.PlannedY));
                    return Send(new Directive(Maneuver.Stop,builder.Id));
                }
            }
            else blockedAt=-1;
            if(depotOrder<0 && Ready(builder,v.Tick) && builder.Cargo==0 && Plot(v,builder,home) is Directive site)return Send(site);
            if(dock!=null && BuiltTick>=0 && shipOrder<0 && v.Stock>=v.Config.Price(Hull.Skimmer) && Ready(dock,v.Tick))
                return Send(new Directive(Maneuver.Train,dock.Id,(int)Hull.Skimmer));
            if(boat!=null && BoatLoadedTick<0 && Stalled(v,waterNode,boat))
                Retire(waterNode,boat.Id);
            if(boat!=null && BoatLoadedTick<0 && !Working(boat) && Ready(boat,v.Tick))
            {
                if(waterNode<0)waterNode=Prospect(v,true,boat);
                if(waterNode>=0)
                {
                    if(v.Observed(waterNode) && v.Remaining[waterNode]>0)
                        return Send(new Directive(Maneuver.Gather,boat.Id,waterNode));
                    if(Search(v,boat,waterNode) is Directive atSea)return Send(atSea);
                }
            }
            if(Surveyed())
            {
                // Preserve the paid local shipment for the commissioned
                // waterfront. Earlier runs may supply the other prerequisites.
                int needed=Math.Max(v.Config.ProjectRare(Project),v.Config.RequiredRare(Project));
                if(DeliveredTick<0 && (BuiltTick<0 || depot==null || BoatReturnTick<0 ||
                    v.Stock<v.Config.ProjectAlloy(Project) || v.Delivered<v.Config.RequiredAlloy(Project)) &&
                    v.DeliveredRare+v.Config.Load(true)>=needed)
                {
                    if(Working(carrier) && carrier.Cargo==0 && Ready(carrier,v.Tick))return Send(new Directive(Maneuver.Stop,CarrierId));
                    return null;
                }
                if(!Working(carrier) && Ready(carrier,v.Tick) &&
                    (InterruptedTick<0 || ProducedTick>=0 && v.Tick>ProducedTick && resume<0) &&
                    RidgeStanding.WorkerGatherEligibility(v,carrier,rareNode)=="")
                {
                    if(carrier.State==Work.Move)return null;
                    while(preposition && position<RidgeLayout.SlotCount)
                    {
                        var p=v.Layout.PickupAt(rareNode,position++);
                        if(Range(carrier,p)<=Sq(500) || !RidgeConvoy.Fits(v.Layout,carrier.Kind,p.X,p.Y))continue;
                        return Send(new Directive(Maneuver.March,CarrierId,p.X,p.Y,flags:OrderFlags.Direct));
                    }
                    if(preposition)
                    {
                        if(LoadedTick<0)Retire(rareNode,rareScout);
                        else { position=0; preposition=false; retry[CarrierId]=v.Tick+15; }
                        return null;
                    }
                    if(InterruptedTick>=0)KnownTick=v.Tick;
                    return Send(new Directive(Maneuver.Gather,CarrierId,rareNode,flags:OrderFlags.Direct));
                }
            }
            else if(LoadedTick<0 && carrier.Cargo==0 && spotter!=null && rareNode>=0 &&
                Search(v,spotter,rareNode) is Directive inland)return Send(inland);
            if(LoadedTick>=0 && DeliveredTick<0 && depot!=null && builder.State==Work.Idle &&
                v.DeliveredRare+carrier.Cargo>=v.Config.RequiredRare(Project) &&
                Ready(builder,v.Tick) && RidgeStanding.WorkerGatherEligibility(v,builder,rareNode)=="")
                return Send(new Directive(Maneuver.Gather,builder.Id,rareNode));
            if(PaidTick<0 && BoatReturnTick>=0 && DeliveredTick>=0 && v.Tick>DeliveredTick && depot!=null && Ready(depot,v.Tick) &&
               RidgeAdvance.CanStudy(v,depot,Project))
                return Send(new Directive(Maneuver.Research,depot.Id,Project));
            if(v.Doctrine==Project && training<0 && Ready(home,v.Tick) && v.Stock>=v.Config.Price(Hull.Patrol))
            {
                guards=own.Count(u=>u.Kind==Hull.Patrol);
                return Send(new Directive(Maneuver.Train,home.Id,(int)Hull.Patrol));
            }
            if(UsedTick<0 && training>=0 && own.Count(u=>u.Kind==Hull.Patrol)>guards)UsedTick=v.Tick;
            if(DeliveredTick>=0 && Working(builder) && builder.Cargo==0 && Ready(builder,v.Tick))
                return Send(new Directive(Maneuver.Stop,builder.Id));
            if(UsedTick>=0 && v.Tick>UsedTick && InterruptedTick<0 && Working(carrier) && carrier.Cargo==0 && Ready(carrier,v.Tick))
                return Send(new Directive(Maneuver.Stop,carrier.Id));
            return null;
        }

        public void Submitted(Directive order,int tick,bool accepted)
        {
            if(!pending.HasValue || !pending.Value.Equals(order) || tick<last)
                throw new InvalidOperationException("Unmatched Stage supply response.");
            pending=null;
            last=tick;
            if(!accepted)
            {
                retry[order.Unit]=tick+15;
                if(order.Action==Maneuver.PlaceDock)NextDock();
                if(order.Action==Maneuver.Gather && (order.Unit==CarrierId || order.Unit==BoatId))
                    refusals[order.X]=(refusals.TryGetValue(order.X,out int count)?count:0)+1;
                if(order.Action==Maneuver.Gather && order.Unit==CarrierId)preposition=true;
                return;
            }
            switch(order.Action)
            {
                case Maneuver.Found: commission=tick; break;
                case Maneuver.March: if(order.Unit==scout)scouted=tick; if(order.Unit==CarrierId)preposition=false; break;
                case Maneuver.PlaceDock: dockOrder=tick;break;
                case Maneuver.PlaceDepot: depotOrder=tick;break;
                case Maneuver.Train:
                    if(order.X==(int)Hull.Skimmer)shipOrder=tick;else training=tick;
                    break;
                case Maneuver.Research: PaidTick=tick;break;
                case Maneuver.Stop:
                    if(order.Unit==selected && BuiltTick<0)NextDock();
                    if(order.Unit==depotBuilder && DeliveredTick<0)depotOrder=-1;
                    if(order.Unit==CarrierId && UsedTick>=0)
                    { InterruptedTick=tick; interruptionBalance=previousAlloy; }
                    break;
                case Maneuver.Gather:
                    refusals.Remove(order.X);
                    if(order.Unit==CarrierId)
                    {
                        position=0;
                        if(InterruptedTick>=0)resume=tick;
                    }
                    break;
            }
        }
    }
}
