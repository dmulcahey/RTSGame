#nullable enable
using System;

namespace Crossing
{
    public enum SitePhase : byte { None, Cold, Moving, Seating, Active, Isolated, Disabled, Rebuilding }

    // Maneuver.Found carries these exact values in Directive.X. The faction
    // selects travel (Far Shore) or independent construction (Custodians).
    public enum WorksAction
    {
        Commission = 1, TravelOrBuild = 2, Cancel = 3, Rebuild = 4,
        Attack = 5, Harvest = 6, Reverse = 7
    }

    // A support facility is not a production HQ. Damage and service use the
    // real industrial footprint. Do not inject a target into the unit roster.
    public partial struct CampusReport
    {
        public SitePhase Phase;
        public int Radial, Health, Max, Builder, Quote, Left, Total, Rack, Arrears, Target;
        // Free surveys carry the physical centre separately from an owner's
        // requested destination. Pending crews have not occupied their lot.
        public int X,Y,TargetX,TargetY;
        public int Heading,TargetHeading;
        public bool WorldScale;
        private RidgeScaleSnapshot? scale;
        public RidgeScaleSnapshot Scale { readonly get => scale ?? RidgeScale.Default; internal set => scale = value; }
        public bool Pending;
        public bool Independent, Committed;
        public bool Online => Phase==SitePhase.Active || Phase==SitePhase.Isolated;
        public bool LinkedCivic(Side faction)=>Phase==SitePhase.Active && faction==Side.Custodians;
        public bool Busy => Phase==SitePhase.Seating || Phase==SitePhase.Rebuilding;
        public bool AtBerth => Radial==RidgeMap.BayInner || Radial==RidgeMap.BayOuter;
        public bool HasNorthernOre(Side side)=>side==Side.FarShore && Online && Rack>0;
        public int RecoveryCost(RidgeConfig cfg)=>Committed?cfg.WorksRecovery:0;
        // These fixed campuses belong to the paired bank scenario. An
        // extended survey also supports explicit, independent deployments.
        public static bool Enabled(bool paired,RidgeMap survey,RidgeConfig rules) =>
            paired && survey.Extended && rules.WorksEnabled;
        public static bool EmptyWorker(Hull kind,int cargo,int scrap,int ammoPack)=>
            kind==Hull.Worker && cargo==0 && scrap==0 && ammoPack==0;
        internal bool HasCentre=>X!=0 || Y!=0;
        internal bool HasWing(Side side)=>side!=Side.FarShore && !Independent;
        private RidgeSize Size(Side side)=>Scale.Get(side==Side.FarShore ?
            Committed || Phase==SitePhase.Seating ? "FS-Anchored" : "FS-Travelling" :
            Independent ? "CU-Plant" : "CU-District");
        public int Width(Side side)=>WorldScale ? Size(side).Width :
            side==Side.FarShore ? Committed || (Phase==SitePhase.Seating && HasCentre)
            ? RidgeMap.RingDiameter : RidgeMap.FoldedDiameter :
            Independent ? RidgeMap.PlantWidth : RidgeMap.CivicWidth;
        public int Depth(Side side)=>WorldScale ? Size(side).Depth : side==Side.FarShore ? Width(side) :
            Independent ? RidgeMap.PlantDepth : RidgeMap.CivicDepth;
        public (int X,int Y) Point(RidgeMap m,int seat)=>HasCentre?(X,Y):m.SurveyPoint(seat,Radial,m.Spine);
        public (int X,int Y) Face(RidgeMap m,int seat,Side side,int x,int y)
        {
            if(m.WorldScale && HasCentre)
            {
                var body=Footprint(seat,side);
                if(!HasWing(side)) return body.Nearest(x,y);
                var annex=Service(seat,m);
                return (annex.Distance(x,y)<body.Distance(x,y)?annex:body).Nearest(x,y);
            }
            var p=Point(m,seat);
            int dx=x-p.X,dy=y-p.Y;
            if(side==Side.FarShore)
            {
                double t=Math.Min(1,Width(side)*.5/Math.Max(1,Math.Sqrt((long)dx*dx+(long)dy*dy)));
                return (p.X+(int)Math.Round(dx*t),p.Y+(int)Math.Round(dy*t));
            }
            var a=(X:p.X+Math.Clamp(dx,-Width(side)/2,Width(side)/2),Y:p.Y+Math.Clamp(dy,-Depth(side)/2,Depth(side)/2));
            if(Independent) return a;
            // The civic hall and its service wing share one circuit. Either
            // facade can be scouted and attacked from its own exterior.
            var wing=m.Campus(seat,3);
            var b=(X:wing.X+Math.Clamp(x-wing.X,-RidgeMap.DepotWidth/2,RidgeMap.DepotWidth/2),
                Y:wing.Y+Math.Clamp(y-wing.Y,-RidgeMap.DepotDepth/2,RidgeMap.DepotDepth/2));
            long Range((int X,int Y) q)=>(long)(x-q.X)*(x-q.X)+(long)(y-q.Y)*(y-q.Y);
            return Range(a)<=Range(b)?a:b;
        }
        public (int X,int Y) Door(RidgeMap m,int seat,bool north=false)
        {
            if(!HasCentre)
                return m.SurveyPoint(seat,Radial,m.Spine+(north?1:-1)*(RidgeMap.RingDiameter/2+RidgeLayout.Clearance+900));
            if(Pending) return DoorAt(m,Side.Custodians,TargetX,TargetY,heading:TargetHeading);
            if(Independent) return DoorAt(m,Side.Custodians,X,Y,heading:Heading);
            return DoorAt(m,Side.FarShore,X,Y,north,Heading);
        }
        public (int X,int Y) Ore(RidgeMap m,int seat)=>HasCentre?OreAt(m,X,Y,Heading):m.SurveyPoint(seat,Radial,RidgeMap.ShelfEnd-7000);
        internal (int X,int Y) CrewGoal(RidgeMap m,int seat,WorksAction action)
        {
            if(action==WorksAction.Harvest) return Ore(m,seat);
            // A new independent plant uses the outer door. Preview the trip
            // without moving the actual works before the order is accepted.
            var job=this;
            if(!m.FreePlacement && action==WorksAction.TravelOrBuild) job.Radial=RidgeMap.BayOuter;
            return job.Door(m,seat);
        }
    }

    public sealed partial class Duel
    {
        private readonly CampusReport[] works;
        private readonly int[] worksVolley, driveCarry, worksSponsor;
        private readonly int[] reserveSpent, basisHP, basisMax, lastHP;
        private readonly SitePhase[] previousWorks;
        private void StartWorks()
        {
            if(!CampusReport.Enabled(Participants.Paired,layout,Config)) return;
            for(int s=0;s<SeatCount;s++)
            {
                works[s]=new CampusReport {Phase=SitePhase.Cold,Radial=OpeningR(s),Max=Config.WorksHP,Health=Config.WorksHP,
                    WorldScale=layout.WorldScale,Scale=Scale};
                if(layout.FreePlacement) (works[s].X,works[s].Y)=layout.Campus(BankOf(s),sides[s]==Side.FarShore?0:2);
            }
        }
        private int OpeningR(int seat)=>Math.Abs(layout.Campus(BankOf(seat),sides[seat]==Side.FarShore?0:2).X-RidgeLayout.OriginX);
        private int ReserveSize(int seat,RidgeConfig cfg) => works[seat].Independent || (layout.FreePlacement
            ? sides[seat]==Side.FarShore && CampusReport.PrimeAt(layout,works[seat].X,works[seat].Y)
            : works[seat].Radial==RidgeMap.BayInner)
            ?cfg.WorksPrime:cfg.WorksStock;
        private void RetuneWorks(RidgeConfig next)
        {
            for(int s=0;s<SeatCount;s++)
            {
                ref var k=ref works[s];
                if(k.Phase==SitePhase.None) continue;
                if(k.Health>0)
                {
                    if(lastHP[s]!=k.Health || basisMax[s]==0) { basisHP[s]=k.Health;basisMax[s]=k.Max; }
                    k.Health=lastHP[s]=Math.Clamp((basisHP[s]*next.WorksHP+basisMax[s]/2)/basisMax[s],1,next.WorksHP);
                }
                k.Max=next.WorksHP;k.Arrears=Math.Min(k.Arrears,next.WorksSeat);
                if(k.Committed) k.Rack=Math.Max(0,ReserveSize(s,next)-reserveSpent[s]);
            }
        }
        private bool ColdShop(int seat)=>sides[seat]==Side.FarShore && works[seat].Phase!=SitePhase.None &&
            !works[seat].Online;
        private bool LinkedCivic(int seat)=>works[seat].LinkedCivic(sides[seat]);
        private int DrawRack(int seat)
        {
            if(sides[seat]!=Side.Custodians || !works[seat].Online || works[seat].Arrears!=0) return 0;
            int take=Math.Min(works[seat].Rack,Config.WorksRelease);
            works[seat].Rack-=take;reserveSpent[seat]+=take;
            return take;
        }
        private void SupplyWorks(int seat,GridBudget budget,int depotPower)
        {
            if(!works[seat].Online) return;
            budget.PowerSupply+=Config.WorksPower;
            if(!LinkedCivic(seat)) return;
            int demand=RidgeActions.HouseholdDemand(Config,Tick);
            // District output and completed depots serve households before
            // production. Preserve the HQ's emergency circuit on a shortfall.
            budget.PowerDemand+=demand;
            budget.PowerUsed+=Math.Min(demand,HouseholdSupply(seat,depotPower));
        }
        private void CivicUse(int seat)
        {
            if(!LinkedCivic(seat)) return;
            // A denied discretionary load is not a missed household shift.
            bool peak=RidgeActions.HouseholdDemand(Config,Tick)>HouseholdSupply(seat);
            works[seat].Arrears=Math.Clamp(works[seat].Arrears+(peak?1:-1),0,Config.WorksSeat);
        }
        private bool CoversWorks(Unit u,int s)
        {
            if(layout.WorldScale) return InWorksRange(u,s);
            var p=works[s].Face(layout,s,sides[s],u.MapX,u.MapY);
            return RidgeSees(u,p.X,p.Y,LiveReach(u));
        }
        private CampusReport ReportWorks(int observer,int s,MapSight sight=default)
        {
            var k=works[s];
            if(observer==s || k.Phase==SitePhase.None) return k;
            if(Config.Fog)
            {
                if(sight.Grid!=null && k.HasCentre)
                {
                    var main=k.Footprint(s,sides[s]);
                    var wing=k.HasWing(sides[s]) ? CampusReport.Service(s,layout) : main;
                    sight.Grid.WorksObservers(main,wing,sight.Rows);
                }
                else sight=new MapSight(null,default,cost:sight.Cost);
                var scan=new ObserverScan(this,observer,sight);
                bool seen=false;
                while(scan.Next(out var u,out _))
                {
                    var p=k.Face(layout,s,sides[s],u.X,u.Y);
                    if(!GroundSight(u,p.X,p.Y)) continue;
                    seen=true;
                    break;
                }
                if(!seen) return default;
            }
            return PublicWorks(k);
        }

        private static CampusReport PublicWorks(CampusReport k)
        {
            return new CampusReport {Phase=k.Pending?SitePhase.Cold:k.Phase,Radial=k.Radial,Max=k.Max,Health=k.Health,X=k.X,Y=k.Y,
                Committed=k.Committed,Independent=k.Independent,Heading=k.Heading,WorldScale=k.WorldScale,Scale=k.Scale};
        }
        // The paired works directive carries no target ID. Only that
        // survey has fixed campuses, with one eligible hostile owner.
        private int WorksTarget(int seat)
        {
            if(Participants.Paired)
                for(int owner=0;owner<SeatCount;owner++)
                    if(Hostile(seat,owner) && works[owner].Health>0) return owner;
            return -1;
        }

        private bool FireOnWorks(Unit u)
        {
            if(!u.AimWorks) return false;
            int s=WorksTarget(u.Seat);
            if(s<0 || !Stationary(u) || !CoversWorks(u,s))
            { u.AimWorks=false;return false; }
            if(u.Cooldown==0)
            {
                SpendRound(u);
                worksVolley[s]+=Config.Shot(u.Kind,Hull.Depot,VeteranBonus(u,u.Damage));
                u.Cooldown=u.Period;
                if(!HasRound(u)) u.AimWorks=false;
            }
            return true;
        }
        private Unit? Sponsor(int seat)=>units.Sites.Find(u=>u.Seat==seat && u.Health>0 && u.BuildTicks==0 && RidgeStanding.Producer(u.Kind));
        private bool WorksOrder(int seat,Directive d)
        {
            if(!InPlay(seat)) return false;
            ref var k=ref works[seat];
            if(k.Phase==SitePhase.None || !RidgeStanding.Valid(d.Action,d.Unit,d.X,d.Y)) return false;
            var action=(WorksAction)d.X;
            bool shop=sides[seat]==Side.FarShore;
            Unit? a=d.Unit==0?null:Find(d.Unit);
            if(d.Unit!=0 && (a==null || a.Seat!=seat || a.Health<=0 || a.BuildTicks>0)) return false;
            if(action==WorksAction.Attack)
            {
                int target=WorksTarget(seat);
                if(a==null || !Stationary(a) || !RidgeStats.Mobile(a.Kind) || a.Damage<=0 || !HasRound(a) ||
                    target<0 || !CoversWorks(a,target) || ReportWorks(seat,target).Phase==SitePhase.None) return false;
                ReleaseTask(a);RidgeStop(a);a.Duty=Duty.Off;a.AimWorks=true;
                return true;
            }
            if(action==WorksAction.Cancel)
            {
                if(k.Phase==SitePhase.Moving) { StopShop(seat);return true; }
                if(k.Builder!=0 && Find(k.Builder) is Unit crew)
                { RidgeStop(crew);ReleaseTask(crew); }
                else if(k.Busy) CancelWorks(seat);
                else return false;
                if(layout.FreePlacement) RefreshBuildings();
                return true;
            }
            if(layout.FreePlacement && (action==WorksAction.TravelOrBuild || action==WorksAction.Reverse))
            {
                if(action==WorksAction.Reverse) return shop && a==null && ReverseShop(seat);
                if(!CampusReport.TryDestination(new RuleQuery(this,seat),d.Unit,shop,out int x,out int y)) return false;
                return SiteWorks(seat,new Directive(Maneuver.SiteWorks,d.Unit,x,y,d.Heading,d.Flags));
            }
            if((action==WorksAction.TravelOrBuild && shop) || action==WorksAction.Reverse)
            {
                if(!shop || a!=null || (k.Phase!=SitePhase.Cold && k.Phase!=SitePhase.Moving)) return false;
                int destination=k.Phase==SitePhase.Moving ? (k.Target==RidgeMap.BayInner ? RidgeMap.BayOuter : RidgeMap.BayInner) :
                    action==WorksAction.Reverse || k.Radial==RidgeMap.BayInner ? RidgeMap.BayOuter:RidgeMap.BayInner;
                if(k.Radial==destination || k.Phase==SitePhase.Moving && action!=WorksAction.Reverse) return false;
                k.Target=destination;
                k.Phase=SitePhase.Moving;
                return true;
            }
            if(k.Builder!=0 || k.Busy || k.Phase==SitePhase.Moving) return false;
            bool build=action==WorksAction.TravelOrBuild;
            if((action==WorksAction.Commission || build) && k.Phase!=SitePhase.Cold ||
                action==WorksAction.Rebuild && k.Phase!=SitePhase.Disabled) return false;
            if(action==WorksAction.Commission && shop && (layout.FreePlacement
                ? !ShopCanSeat(seat) : !k.AtBerth)) return false;
            if(action==WorksAction.Harvest && !k.HasNorthernOre(sides[seat])) return false;
            var sponsor=Sponsor(seat);
            if(sponsor==null) return false;
            int cost=build?Config.WorksBuildPrice:action==WorksAction.Rebuild?k.RecoveryCost(Config):0;
            if(action!=WorksAction.Commission)
            {
                if(a==null || !CampusReport.EmptyWorker(a.Kind,a.Cargo,a.Scrap,a.AmmoPack) || stock[seat]<cost) return false;
                var goal=k.CrewGoal(layout,BankOf(seat),action);
                if(!layout.WorldScale && !NorthRoute(a,goal.X,goal.Y) &&
                    !(layout.FreePlacement && action==WorksAction.Rebuild && RouteRecovery(a))) return false;
                ReleaseTask(a);a.Duty=Duty.Off;a.State=Work.Commission;a.Escrow=cost;
                stock[seat]-=cost;k.Builder=a.Id;
                if(layout.WorldScale)
                {
                    a.Flags=d.Flags;
                    RidgeStop(a);
                    if(action==WorksAction.Harvest) NextHaul(a,goal);
                    else AssignWorksFace(a,k.Footprint(seat,sides[seat]),goal);
                }
                if(action==WorksAction.Harvest) return true;
            }
            previousWorks[seat]=k.Phase;
            worksSponsor[seat]=sponsor.Id;
            if(build){k.Radial=RidgeMap.BayOuter;k.Independent=true;}
            k.Phase=action==WorksAction.Rebuild?SitePhase.Rebuilding:SitePhase.Seating;
            k.Left=k.Total=build?Config.WorksBuild:Config.WorksSeat;
            k.Quote=cost;
            if(layout.FreePlacement && shop && action==WorksAction.Commission) RefreshBuildings();
            return true;
        }
        private void CancelWorks(int seat)
        {
            ref var k=ref works[seat];
            if(k.Busy) k.Phase=previousWorks[seat];
            if(k.Phase==SitePhase.Cold && k.Independent)
            {
                k.Independent=false;k.Radial=OpeningR(seat);k.Heading=0;
                if(layout.FreePlacement) (k.X,k.Y)=layout.Campus(BankOf(seat),2);
            }
            k.Pending=false;k.TargetX=k.TargetY=k.TargetHeading=0;
            k.Left=k.Total=k.Quote=k.Builder=worksSponsor[seat]=0;
        }
        private void LeaveWorks(Unit u)
        {
            if(works[u.Seat].Builder==u.Id) CancelWorks(u.Seat);
        }
        private void NorthHaul(Unit u)
        {
            int seat=u.Seat;
            ref var k=ref works[seat];
            bool full=u.Cargo!=0;
            var p=full?k.Door(layout,BankOf(seat),true):k.Ore(layout,BankOf(seat));
            if(Distance2(u,p.X,p.Y)>1)
            {
                if(layout.WorldScale && !(u.Path?.Count>0) && (Tick+u.Id)%(Rate/2)==0) NextHaul(u,p);
                return;
            }
            if(full)
            {
#if CROSSING_PROBE
                Probe.Audit?.Receive(Tick,seat,false,u.Cargo,Config);
#endif
                int amount=Config.Refine(false,u.Cargo,ref alloyFraction[seat]);
                stock[seat]+=amount;study[seat].Delivered+=amount;
                RidgeCredit(u);
                u.Cargo=u.CargoKind=0;u.LoadNode=-1;
                p=k.Ore(layout,BankOf(seat));
                if(k.Rack==0) ReleaseTask(u); else NextHaul(u,p);
                return;
            }
            if(k.Rack==0){ReleaseTask(u);return;}
            if(!HarvestTick(u,false,k.Rack)) return;
            k.Rack-=u.Cargo;reserveSpent[seat]+=u.Cargo;
            u.LoadNode=RidgeLayout.HomeNode(homePads[seat]);
            p=k.Door(layout,BankOf(seat),true);
            NextHaul(u,p);
        }
        private void NextHaul(Unit u,(int X,int Y) p)
        {
            if(WorksRoute(u,p.X,p.Y)) return;
            if(layout.WorldScale) { HoldWorks(u,p);return; }
            if(!layout.Frontier) { ReleaseTask(u); return; }
            WaitNorth(u,p.X,p.Y);
        }
        private void WorksStep()
        {
            for(int seat=0;seat<SeatCount;seat++)
            {
                ref var k=ref works[seat];
                if(!InPlay(seat) || k.Phase==SitePhase.None) continue;
                Unit? a=k.Builder!=0?Find(k.Builder):null;
                int damage=worksVolley[seat];worksVolley[seat]=0;
                if(damage>0 && k.Health>0 && (k.Health=Math.Max(0,k.Health-damage))==0)
                {
                    if(a!=null){RidgeStop(a);ReleaseTask(a);}else CancelWorks(seat);
                    if(k.Phase==SitePhase.Moving) StopShop(seat);
                    k.Phase=SitePhase.Disabled;k.Target=0;
                    continue;
                }
                if(k.Phase==SitePhase.Moving)
                {
                    driveCarry[seat]+=Config.WorksSpeed;
                    int distance=driveCarry[seat]/Rate;
                    driveCarry[seat]%=Rate;
                    if(layout.FreePlacement) { MoveShop(seat,distance);continue; }
                    k.Radial+=Math.Clamp(k.Target-k.Radial,-distance,distance);
                    if(k.Radial==k.Target){k.Phase=SitePhase.Cold;k.Target=0;}
                    continue;
                }
                if(k.Online)
                {
                    CivicUse(seat);
                    if(a!=null) NorthHaul(a);
                    continue;
                }
                if(!k.Busy) continue;
                if(layout.WorldScale && Find(worksSponsor[seat])==null)
                {
                    var replacement=Sponsor(seat);
                    if(replacement==null) continue;
                    worksSponsor[seat]=replacement.Id;
                }
                if(Find(worksSponsor[seat])==null || k.Builder!=0 && (a==null || a.State!=Work.Commission))
                {
                    if(a!=null){RidgeStop(a);ReleaseTask(a);}else CancelWorks(seat);
                    continue;
                }
                if(a!=null)
                {
                    if(layout.WorldScale && !WorksFaceReady(a)) continue;
                    var p=layout.WorldScale || layout.FreePlacement && k.Phase==SitePhase.Rebuilding
                        ? (X:a.TargetX,Y:a.TargetY) : k.Door(layout,BankOf(seat));
                    if(Distance2(a,p.X,p.Y)>1) continue;
                    if(k.Pending && !PlacePlant(seat))
                    {
                        if(layout.WorldScale) { HoldWorks(a,p);continue; }
                        RidgeStop(a);ReleaseTask(a);
                        continue;
                    }
                }
                if(k.Left>0 && --k.Left>0) continue;
                // Seating holds the folding kit. Only the last physical
                // clearance check consumes it and establishes the cold shop.
                if(k.Phase==SitePhase.Seating && layout.FreePlacement && sides[seat]==Side.FarShore && !ShopCanSeat(seat))
                {
                    if(layout.WorldScale) continue;
                    CancelWorks(seat);
                    RefreshBuildings();
                    continue;
                }
                if(k.Phase==SitePhase.Rebuilding) { k.Health=k.Max;basisMax[seat]=0; }
                else
                {
                    k.Committed=true;
                    k.Rack=ReserveSize(seat,Config);
                }
                k.Phase=!k.Committed?SitePhase.Cold:k.Independent?SitePhase.Isolated:SitePhase.Active;
                k.Left=k.Total=k.Quote=k.Builder=worksSponsor[seat]=0;
                if(a!=null) {a.Escrow=0;ReleaseTask(a);}
            }
        }
    }
}
