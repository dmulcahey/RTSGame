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
        public int Radial, Health, Max, Builder, Quote, Left, Total, Rack, Arrears;
        // Free surveys carry the physical centre separately from an owner's
        // requested destination. Pending crews have not occupied their lot.
        public int X,Y,TargetX,TargetY;
        public int Heading,TargetHeading;
        private RidgeScaleSnapshot? scale;
        public RidgeScaleSnapshot Scale { readonly get => scale ?? RidgeScale.Default; internal set => scale = value; }
        public bool Pending;
        public bool Independent, Committed;
        public bool Online => Phase==SitePhase.Active || Phase==SitePhase.Isolated;
        public bool LinkedCivic(Side faction)=>Phase==SitePhase.Active && faction==Side.Custodians;
        public bool Busy => Phase==SitePhase.Seating || Phase==SitePhase.Rebuilding;
        public bool HasNorthernOre(Side side)=>side==Side.FarShore && Online && Rack>0;
        public int RecoveryCost(RidgeConfig cfg)=>Committed?cfg.WorksRecovery:0;
        // The paired scenario starts works at each resolved homeland.
        public static bool Enabled(bool paired,RidgeConfig rules) => paired && rules.WorksEnabled;
        internal static bool TryOpening(RidgeMap field,int pad,Side side,RidgeConfig config,out CampusReport result)
        {
            result=default;
            int slot=side==Side.FarShore ? 0 : 2;
            if(!field.TryCampusForHome(pad,slot,out var p) ||
               !field.TryCampusForHome(pad,slot+1,out _))return false;
            result=new CampusReport
            {
                Phase=SitePhase.Cold, Max=config.WorksHP, Health=config.WorksHP,
                X=p.X, Y=p.Y, Radial=Math.Abs(p.X-RidgeLayout.OriginX), Scale=field.Scale
            };
            return true;
        }
        public static bool EmptyWorker(Hull kind,int cargo,int scrap,int ammoPack)=>
            kind==Hull.Worker && cargo==0 && scrap==0 && ammoPack==0;
        internal bool HasWing(Side side)=>side!=Side.FarShore && !Independent;
        private RidgeSize Size(Side side)=>Scale.Get(side==Side.FarShore ?
            Committed || Phase==SitePhase.Seating ? "FS-Anchored" : "FS-Travelling" :
            Independent ? "CU-Plant" : "CU-District");
        public int Width(Side side)=>Size(side).Width;
        public int Depth(Side side)=>Size(side).Depth;
        public (int X,int Y) Point(RidgeMap m,int seat)=>(X,Y);
        public (int X,int Y) Face(RidgeMap m,int seat,Side side,int x,int y)
        {
            var body=Footprint(seat,side);
            if(!HasWing(side)) return body.Nearest(x,y);
            var annex=Service(seat,m);
            return (annex.Distance(x,y)<body.Distance(x,y)?annex:body).Nearest(x,y);
        }
        public (int X,int Y) Door(RidgeMap m,int seat,bool north=false)
        {
            if(Pending) return DoorAt(m,Side.Custodians,TargetX,TargetY,heading:TargetHeading);
            if(Independent) return DoorAt(m,Side.Custodians,X,Y,heading:Heading);
            return DoorAt(m,Side.FarShore,X,Y,north,Heading);
        }
        public (int X,int Y) Ore(RidgeMap m,int seat)=>OreAt(m,X,Y,Heading);
        internal (int X,int Y) CrewGoal(RidgeMap m,int seat,Side side,WorksAction action)
        {
            if(action==WorksAction.Harvest) return Ore(m,seat);
            if(Pending) return Door(m,seat);
            // Repair the physical building. An attached civic district
            // has neither a detached plant's nor a shop's wall depth.
            var body=Footprint(seat,side);
            return body.ToWorld(0,body.LocalHalfY+StandOff);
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
            if(!CampusReport.Enabled(Participants.Paired,Config)) return;
            for(int s=0;s<SeatCount;s++)
            {
                if(!CampusReport.TryOpening(layout,homePads[s],sides[s],Config,out works[s]))
                    throw new InvalidOperationException("Unserved industrial opening.");
            }
        }
        private int ReserveSize(int seat,RidgeConfig cfg) =>
            works[seat].Independent || sides[seat]==Side.FarShore && CampusReport.PrimeAt(layout,works[seat].X,works[seat].Y)
                ? cfg.WorksPrime : cfg.WorksStock;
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
        private CampusReport ReportWorks(int observer,int s,MapSight sight=default)
        {
            var k=works[s];
            if(observer==s || k.Phase==SitePhase.None) return k;
            if(Config.Fog)
            {
                if(sight.Grid!=null)
                {
                    var main=k.Footprint(s,sides[s]);
                    var wing=k.HasWing(sides[s]) ? k.Service(s,layout) : main;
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
                Committed=k.Committed,Independent=k.Independent,Heading=k.Heading,Scale=k.Scale};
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
            if(s<0 || !Stationary(u) || !InWorksRange(u,s))
            { u.AimWorks=false;return false; }
            if(u.Cooldown==0)
            {
                worksVolley[s]+=SiteRound(u);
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
                    target<0 || !InWorksRange(a,target) || ReportWorks(seat,target).Phase==SitePhase.None) return false;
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
            if(action==WorksAction.TravelOrBuild || action==WorksAction.Reverse)
            {
                if(action==WorksAction.Reverse) return shop && a==null && ReverseShop(seat);
                if(!CampusReport.TryDestination(new RuleQuery(this,seat),d.Unit,shop,out int x,out int y)) return false;
                return SiteWorks(seat,new Directive(Maneuver.SiteWorks,d.Unit,x,y,d.Heading,d.Flags));
            }
            if(k.Builder!=0 || k.Busy || k.Phase==SitePhase.Moving) return false;
            if(action==WorksAction.Commission && k.Phase!=SitePhase.Cold ||
                action==WorksAction.Rebuild && k.Phase!=SitePhase.Disabled) return false;
            if(action==WorksAction.Commission && shop && !ShopCanSeat(seat)) return false;
            if(action==WorksAction.Harvest && !k.HasNorthernOre(sides[seat])) return false;
            var sponsor=Sponsor(seat);
            if(sponsor==null) return false;
            int cost=action==WorksAction.Rebuild?k.RecoveryCost(Config):0;
            if(action!=WorksAction.Commission)
            {
                if(a==null || !CampusReport.EmptyWorker(a.Kind,a.Cargo,a.Scrap,a.AmmoPack) || stock[seat]<cost) return false;
                var goal=k.CrewGoal(layout,seat,sides[seat],action);
                ReleaseTask(a);a.Duty=Duty.Off;a.State=Work.Commission;a.Escrow=cost;
                stock[seat]-=cost;k.Builder=a.Id;
                a.Flags=d.Flags;
                RidgeStop(a);
                if(action==WorksAction.Harvest)
                {
                    NextHaul(a,goal);
                    return true;
                }
                AssignWorksFace(a,k.Footprint(seat,sides[seat]),goal);
            }
            previousWorks[seat]=k.Phase;
            worksSponsor[seat]=sponsor.Id;
            k.Phase=action==WorksAction.Rebuild?SitePhase.Rebuilding:SitePhase.Seating;
            k.Left=k.Total=Config.WorksSeat;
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
                k.Independent=false;k.Heading=0;
                (k.X,k.Y)=layout.CampusForHome(homePads[seat],2);
                k.Radial=Math.Abs(k.X-RidgeLayout.OriginX);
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
            var p=full?k.Door(layout,seat,true):k.Ore(layout,seat);
            if(Distance2(u,p.X,p.Y)>1)
            {
                if(!(u.Path?.Count>0) && (Tick+u.Id)%(Rate/2)==0) NextHaul(u,p);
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
                p=k.Ore(layout,seat);
                if(k.Rack==0) ReleaseTask(u); else NextHaul(u,p);
                return;
            }
            if(k.Rack==0){ReleaseTask(u);return;}
            if(!HarvestTick(u,false,k.Rack)) return;
            k.Rack-=u.Cargo;reserveSpent[seat]+=u.Cargo;
            u.LoadNode=RidgeLayout.HomeNode(homePads[seat]);
            p=k.Door(layout,seat,true);
            NextHaul(u,p);
        }
        private void NextHaul(Unit u,(int X,int Y) p)
        {
            if(!WorksRoute(u,p.X,p.Y)) HoldWorks(u,p);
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
                    k.Phase=SitePhase.Disabled;
                    continue;
                }
                if(k.Phase==SitePhase.Moving)
                {
                    driveCarry[seat]+=Config.WorksSpeed;
                    int distance=driveCarry[seat]/Rate;
                    driveCarry[seat]%=Rate;
                    MoveShop(seat,distance);
                    continue;
                }
                if(k.Online)
                {
                    CivicUse(seat);
                    if(a!=null) NorthHaul(a);
                    continue;
                }
                if(!k.Busy) continue;
                if(Find(worksSponsor[seat])==null)
                {
                    var replacement=Sponsor(seat);
                    if(replacement==null) continue;
                    worksSponsor[seat]=replacement.Id;
                }
                if(k.Builder!=0 && (a==null || a.State!=Work.Commission))
                {
                    if(a!=null){RidgeStop(a);ReleaseTask(a);}else CancelWorks(seat);
                    continue;
                }
                if(a!=null)
                {
                    if(!WorksFaceReady(a)) continue;
                    if(k.Pending && !PlacePlant(seat))
                    {
                        HoldWorks(a,(a.TargetX,a.TargetY));
                        continue;
                    }
                }
                if(k.Left>0 && --k.Left>0) continue;
                // Seating holds the folding kit. Only the last physical
                // clearance check consumes it and establishes the cold shop.
                if(k.Phase==SitePhase.Seating && sides[seat]==Side.FarShore && !ShopCanSeat(seat)) continue;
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
