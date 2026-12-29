#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class RidgeActions
    {
        private static readonly FieldOp[] farReserve={FieldOp.Recover},
            farHaul={FieldOp.Survey,FieldOp.Recover,FieldOp.Repair},
            farFan={FieldOp.Deploy,FieldOp.Cooling}, farComb={FieldOp.Deploy,FieldOp.Cover},
            farService={FieldOp.Service}, farSweep={FieldOp.Sweep};

        public static FieldOp[] FarOptions(DuelView v,Contact actor) =>
            FarOptions(new RuleQuery(v),actor);

        private static FieldOp[] FarOptions(RuleQuery v,Contact actor)
        {
            if(!v.Layout.FreePlacement || v.Own!=Side.FarShore || actor.Seat!=v.Seat || actor.Detail.Offline ||
                actor.Kind==Hull.Eccentric && !v.CanOrderSpecialist(actor))
                return Array.Empty<FieldOp>();
            if(FarBusy(actor.Kind,actor.Detail.Mode)) return leave;
            if(actor.Detail.Mode!=FieldOp.None) return Array.Empty<FieldOp>();
            return actor.Kind switch
            {
                Hull.Base => farReserve,
                Hull.Thimble => farHaul,
                Hull.Parasol => actor.Detail.Deployed ? pack : actor.Detail.Fitted ? farComb : farFan,
                Hull.Workshop => farService,
                Hull.Eccentric => farSweep,
                _ => Array.Empty<FieldOp>()
            };
        }

        internal static bool FarBusy(Hull kind,FieldOp mode) => kind switch
        {
            Hull.Thimble => mode is FieldOp.Survey or FieldOp.Recover or FieldOp.Repair,
            Hull.Parasol => mode is FieldOp.Deploy or FieldOp.Cooling or FieldOp.Cover,
            Hull.Workshop => mode==FieldOp.Service,
            Hull.Eccentric => mode==FieldOp.Sweep,
            _ => false
        };

        public static int ShopVision(Side side,CampusReport shop,RidgeConfig cfg,int tick) =>
            side==Side.FarShore && shop.Health>0 && shop.Phase is SitePhase.Moving or SitePhase.Cold ?
                RidgeTactics.Ambient(cfg,tick,cfg.Sight(Hull.Scout)) : 0;

        internal static bool FarNear(int x,int y,int tx,int ty,int radius)
        {
            long dx=(long)x-tx,dy=(long)y-ty;
            return dx*dx+dy*dy<=(long)radius*radius;
        }

        // Work at a real threshold, measured from the edge of the package.
        // A service position on any face has the same clearance as a door.
        internal static bool AtFarSite(RidgeMap map,Hull site,int sx,int sy,Hull mobile,int x,int y)
        {
            var design=map.Scale.Site(site);
            int dx=Math.Max(0,Math.Abs(x-sx)-design.Width/2),dy=Math.Max(0,Math.Abs(y-sy)-design.Depth/2);
            return FarNear(dx,dy,0,0,map.Scale.Radius(mobile)+RidgeSite.Access) && map.FireLine(x,y,sx,sy);
        }

        internal static bool AtFarShop(RidgeMap map,int seat,CampusReport shop,int x,int y,int radius)
        {
            if(shop.Phase==SitePhase.None) return false;
            var face=shop.Face(map,seat,Side.FarShore,x,y);
            return FarNear(x,y,face.X,face.Y,radius) && map.FireLine(x,y,face.X,face.Y);
        }

        internal static bool AtColdWorkshop(RidgeMap map,int seat,CampusReport shop,int x,int y) =>
            AtFarShop(map,seat,shop,x,y,map.Scale.Radius(Hull.Thimble)+RidgeSite.Access);

        // The near sighting certifies a pair of opposing cable approaches.
        // A later survey replaces that operator's previous measurement.
        internal static bool FarMarker(RidgeConfig cfg,FieldDetail d,int x,int y) =>
            d.Deployed && (FarNear(d.SurveyX,d.SurveyY,x,y,cfg.ScanRadius) ||
                Math.Abs(x-OriginX)==RidgeMap.ApproachOffset && FarNear(d.SurveyX,d.SurveyY,2*OriginX-x,y,cfg.ScanRadius));

        public static bool Surveyed(DuelView v,int x,int y)
        {
            if(v.Own!=Side.FarShore || !v.HomeWorks.Online) return false;
            foreach(var c in v.Units)
                if(c.Seat==v.Seat && c.Kind==Hull.Thimble && c.Health>0 && FarMarker(v.Config,c.Detail,x,y)) return true;
            return false;
        }

        internal static int DutyLimit(RidgeConfig cfg,int branch) => branch==2 ?
            (cfg.KilnDuty*(100+cfg.DoctrinePercent)+50)/100 : cfg.KilnDuty;
        public static int FarDuty(DuelView v) => DutyLimit(v.Config,v.Doctrine);
        public static bool FarHot(Hull kind) =>
            kind is Hull.Sifter or Hull.Parasol or Hull.Shuttle or Hull.Eccentric or Hull.Mover;

        internal static bool HoldingCover(Hull kind,FieldDetail d) =>
            kind is Hull.Patrol or Hull.Heavy && d.Deployed && d.DamagedBraces==GuardBrace.None;
        internal static bool CoveringCrew(Hull kind,FieldDetail d) =>
            kind==Hull.Parasol && d.Deployed && !d.Fitted && d.Mode==FieldOp.None;

        // A canopy and a planted posture both use the existing cover rule.
        // The tactical view and the volley choose a single source of cover.
        public static bool DeployedCover(DuelView v,Contact target)
        {
            if(target.Seat!=v.Seat || target.State!=Work.Idle || !RidgeStats.Mobile(target.Kind) ||
                RidgeStats.Marine(target.Kind)) return false;
            if(HoldingCover(target.Kind,target.Detail)) return true;
            if(v.Own==Side.Custodians) return WardCover(v,target);
            foreach(var c in v.Units)
                if(c.Id!=target.Id && c.Seat==target.Seat && c.Health>0 && c.State==Work.Idle &&
                    CoveringCrew(c.Kind,c.Detail) && FarNear(c.X,c.Y,target.X,target.Y,v.Config.CanopyRadius) &&
                    v.Layout.FireLine(c.X,c.Y,target.X,target.Y)) return true;
            return false;
        }

        internal static bool ExtraCooling(RidgeMap map,int seat,CampusReport shop,RidgeConfig cfg,
            Hull kind,int x,int y,FieldDetail d) => !d.Offline &&
            (kind==Hull.Radiator || kind==Hull.Parasol && d.Deployed && d.Fitted &&
             d.Mode==FieldOp.None && AtFarShop(map,seat,shop,x,y,cfg.CanopyRadius));

        public static int FarCooling(DuelView v)
        {
            if(v.Own!=Side.FarShore || !v.HomeWorks.Online) return 0;
            int slots=1; // The original radiator stays with the foundation.
            foreach(var c in v.Units)
                if(c.Seat==v.Seat && c.Health>0 && c.BuildTicks==0 &&
                    ExtraCooling(v.Layout,v.Seat,v.HomeWorks,v.Config,c.Kind,c.X,c.Y,c.Detail)) slots++;
            return slots;
        }

        private static string ReserveNeed(RuleQuery v,Contact actor)
        {
            if(v.HomeWorks.Phase is not (SitePhase.Cold or SitePhase.Moving or SitePhase.Disabled))
                return "The reserve surveyor serves a folded or disabled shop.";
            if(actor.Detail.Deployed) return "The reserve surveyor has already deployed.";
            switch(v.ExistingLandmark(Hull.Thimble))
            {
                case LandmarkStatus.Deployed: return "A Thimble remains in the field.";
                case LandmarkStatus.Queued: return "A Thimble is already due.";
            }
            if(v.Sheltered(Hull.Thimble)) return "A sheltered Thimble can return.";
            return v.Recruitment.Accepting(actor,false) ? "" : "Free a queue and crew slot at HQ.";
        }

        public static string FarNeed(DuelView v,Contact actor,FieldOp op,int target) =>
            FarNeed(new RuleQuery(v),actor,op,target);

        private static string FarNeed(RuleQuery v,Contact actor,FieldOp op,int target)
        {
            if(actor.Health<=0 || actor.BuildTicks!=0 || Array.IndexOf(FarOptions(v,actor),op)<0)
                return "Choose an available Far Shore operator.";
            bool aimed=op is FieldOp.Cooling or FieldOp.Cover or FieldOp.Service or FieldOp.Sweep;
            if(!aimed && target!=0) return "This order takes no target.";
            if(op==FieldOp.StandDown) return "";
            if(actor.Kind==Hull.Base) return ReserveNeed(v,actor);
            if(actor.State!=Work.Idle || actor.BoardingId>0 || actor.EscortId>0)
                return "Stop the current job first.";
            var shop=v.HomeWorks;
            var cfg=v.Config;
            if(actor.Kind==Hull.Thimble)
            {
                if(op==FieldOp.Survey)
                {
                    if(actor.Cargo!=0) return "Unload before surveying.";
                    if(actor.Detail.Deployed && FarNear(actor.X,actor.Y,actor.Detail.SurveyX,actor.Detail.SurveyY,Clearance))
                        return "Move to new ground before surveying again.";
                    return v.Layout.Blocked(actor.X,actor.Y) ? "Choose open ground." : "";
                }
                if(!AtColdWorkshop(v.Layout,v.Seat,shop,actor.X,actor.Y))
                    return "Bring the Thimble to the workshop rim.";
                if(op==FieldOp.Repair)
                {
                    if(actor.Health>=actor.Maximum) return "The Thimble is intact.";
                    if(shop.Phase is not (SitePhase.Cold or SitePhase.Moving) &&
                        !(shop.Phase==SitePhase.Disabled && shop.Committed))
                        return "Use the folded shop or the surviving cold workshop.";
                    if(v.RepairClaimed(actor.Id)) return "Another crew is repairing this Thimble.";
                    return "";
                }
                if(shop.Phase!=SitePhase.Disabled || !shop.Committed) return "The kiln must be down on its foundation.";
                if(actor.CargoKind!=0 || actor.Scrap!=0 || actor.Cargo<cfg.Load(false))
                    return "Deliver a full load of raw alloy ore.";
                foreach(var c in v.OwnContacts)
                    if(c.Seat==v.Seat && c.Kind==Hull.Thimble && c.Detail.Mode==FieldOp.Recover)
                        return "A crew is already restarting the kiln.";
                return "";
            }
            if(!aimed) return "";
            if(op==FieldOp.Sweep) return SweepNeed(v,actor,target);
            var other=v.Contact(target);
            if(other==null || other.Health<=0) return "Choose a visible target.";
            if(other.Seat!=actor.Seat || other.BuildTicks!=0 || other.Detail.Offline)
                return "Choose an available friendly target.";
            if(op==FieldOp.Service)
            {
                if(!RidgeStats.Mobile(other.Kind) || RidgeStats.Marine(other.Kind) || !NeedsService(other) ||
                    other.State!=Work.Idle || other.BoardingId>0 || other.Detail.Mode!=FieldOp.None)
                    return "Choose a damaged stationary ground crew.";
                if(!AtFarSite(v.Layout,actor.Kind,actor.X,actor.Y,other.Kind,other.X,other.Y))
                    return "Park at a workshop door.";
                if(v.RepairClaimed(target)) return "A crew has already claimed this repair.";
                return v.Stock>=cfg.RepairCost ? "" : "More alloy is needed for this patch.";
            }
            return other.Kind==Hull.Radiator && AtFarSite(v.Layout,other.Kind,other.X,other.Y,actor.Kind,actor.X,actor.Y)
                ? "" : "Park the folded Parasol at a working radiator yard.";
        }

        // Fire at the near face, but keep the orbit around the target's
        // centre. The opponent uses the same test before halting an approach.
        internal static string SweepNeed(RuleQuery view,Contact actor,int target)
        {
            if(actor.Health<=0 || actor.BuildTicks!=0 || Array.IndexOf(FarOptions(view,actor),FieldOp.Sweep)<0)
                return "Choose an available Far Shore operator.";
            var other=view.Contact(target);
            if(other==null || other.Health<=0) return "Choose a visible target.";
            var map=view.Layout;
            if(actor.Detail.Charge>0) return "Wait for the cooling vanes.";
            if(!view.Hostile(other.Seat) || !RidgeTargeting.GunRange(view.Config,view.Seat,actor)
                .Within(view.Config,map,actor.X,actor.Y,RidgeTargeting.Line(actor,other)))
                return "Choose a visible enemy in reach.";
            return SweepPoint(map,actor.X,actor.Y,other.X,other.Y,actor.Speed,actor.Period,1,out _) ||
                SweepPoint(map,actor.X,actor.Y,other.X,other.Y,actor.Speed,actor.Period,-1,out _) ?
                "" : "Clear an arc around the target.";
        }

        // A segment is a short chord of the orbit. Never pathfind around a
        // solid to the back of a position as part of this attack.
        internal static bool SweepPoint(RidgeMap map,int x,int y,int ox,int oy,int speed,int period,int direction,
            out (int X,int Y) next)
        {
            double dx=x-ox,dy=y-oy;
            double distance=Math.Sqrt(dx*dx+dy*dy);
            double angle=direction*Math.Min(Math.PI/4,speed*(double)period/Duel.Rate/Math.Max(1,distance));
            double cos=Math.Cos(angle),sin=Math.Sin(angle);
            next=(ox+(int)Math.Round(dx*cos-dy*sin),oy+(int)Math.Round(dx*sin+dy*cos));
            return (next.X!=x || next.Y!=y) && RidgeConvoy.Clear(map,Hull.Eccentric,x,y,next.X,next.Y);
        }
    }

    public sealed partial class Duel
    {
        private readonly int[] freeCooling;
        private readonly bool[] reserveSurveyorSpent;

        private (int X,int Y,int Radius)? ShopSensor(int seat,bool fullDay)
        {
            int radius=RidgeActions.ShopVision(sides[seat],works[seat],Config,fullDay?0:Tick);
            if(radius==0) return null;
            var p=works[seat].Point(layout,BankOf(seat));
            return (p.X,p.Y,radius);
        }

        private bool ShopSight(int seat,int x,int y,bool fullDay=false) =>
            ShopSensor(seat,fullDay) is {} p && RidgeActions.FarNear(x,y,p.X,p.Y,p.Radius) &&
                (ProposalTerrain(seat) ?? CurrentPassages).FireLine(p.X,p.Y,x,y);

        private bool Surveyed(int seat,int x,int y)
        {
            if(sides[seat]!=Side.FarShore || !works[seat].Online) return false;
            foreach(var u in units.ForSeat(seat).Thimbles)
                if(u.Health>0 && RidgeActions.FarMarker(Config,u.Detail,x,y)) return true;
            return false;
        }

        private bool DeployedCover(Unit target)
        {
            if(!Stationary(target) || !RidgeStats.Mobile(target.Kind) || RidgeStats.Marine(target.Kind)) return false;
            if(RidgeActions.HoldingCover(target.Kind,target.Detail)) return true;
            if(sides[target.Seat]==Side.Custodians) return WardCover(target);
            foreach(var u in units.ForSeat(target.Seat).Parasols)
            {
                if(u==target || u.Health<=0 || !RidgeActions.CoveringCrew(u.Kind,u.Detail) ||
                    !Stationary(u)) continue;
                if(RidgeSees(u,target.MapX,target.MapY,Config.CanopyRadius)) return true;
            }
            return false;
        }

        private static bool HotJob(Unit producer) =>
            producer.QueueTicks>0 && producer.Training.Count>0 && !producer.Training.Peek().Returning &&
            RidgeActions.FarHot(producer.Training.Peek().Kind);

        // The normal grid has already selected this producer. Allocate a
        // cooling slot only while a paid hot batch actually advances.
        private bool FarProduction(Unit producer)
        {
            int seat=producer.Seat;
            if(sides[seat]!=Side.FarShore || works[seat].Phase==SitePhase.None || !HotJob(producer)) return true;
            if(!works[seat].Online || producer.Detail.Returning || producer.Detail.Offline) return false;
            if(freeCooling[seat]<0)
            {
                freeCooling[seat]=1;
                foreach(var u in units.ForSeat(seat).Actors)
                    if(u.Health>0 && u.BuildTicks==0 && RidgeActions.ExtraCooling(CurrentPassages,seat,
                        works[seat],Config,u.Kind,u.MapX,u.MapY,u.Detail)) freeCooling[seat]++;
            }
            if(freeCooling[seat]==0) return false;
            freeCooling[seat]--;
            if(++producer.FieldCharge>=RidgeActions.DutyLimit(Config,study[seat].Branch)) producer.FieldReturning=true;
            return true;
        }

        // The reserve remains at the founding shop while a ticket is queued,
        // including blocked exits. A cancellation never creates a cash refund.
        private void SpendSurveyor(int seat)
        {
            reserveSurveyorSpent[seat]=true;
            foreach(var u in units) if(u.Seat==seat && u.Kind==Hull.Base) u.FieldDeployed=true;
        }

        private bool FarOrder(Unit u,FieldOp op,int target,ref OrderDecision decision)
        {
            int seat=u.Seat;
            if(u.Kind==Hull.Base)
            {
                if(reserveSurveyorSpent[seat] || lastJobId[seat]==int.MaxValue) return false;
                decision.Job = ReserveTraining(u, new TrainingOrder(++lastJobId[seat],Hull.Thimble,Config.Duration(Hull.Thimble),
                    0,0,Config.DeployTicks,null){Stats=QuoteStats(seat,Hull.Thimble)});
                decision.Pending = u.Training.Count;
                return true;
            }
            if(op==FieldOp.StandDown)
            {
                if(u.Kind==Hull.Eccentric) { RidgeStop(u); u.State=Work.Idle; }
                CancelFarAction(u);
                return true;
            }
            if(op==FieldOp.Pack) { u.FieldDeployed=false; return true; }
            int duration=Config.RepairTicks;
            if(op==FieldOp.Sweep)
            {
                var other=Find(target);
                if(other==null) return false;
                int ox=other.MapX,oy=other.MapY;
                int direction=StartChord(u,ox,oy,1) ? 1 : StartChord(u,ox,oy,-1) ? -1 : 0;
                if(direction==0) return false;
                u.FieldOriginX=ox; u.FieldOriginY=oy;
                u.FieldReturning=direction<0;
                u.State=Work.Move;
                duration=4*u.Period;
            }
            if(op==FieldOp.Recover) duration=Config.WorksSeat;
            if(op==FieldOp.Survey)
            {
                int x=u.MapX,y=u.MapY,r=Scale.Radius(u.Kind);
                bool sloping=layout.Grade(x-r,y)!=layout.Grade(x+r,y) || layout.Grade(x,y-r)!=layout.Grade(x,y+r);
                if(sloping && u.Veteran==0) duration*=2;
            }
            if(op is FieldOp.Service or FieldOp.Repair)
            {
                u.RepairTerms=Config;
                u.RepairId=op==FieldOp.Service ? target : u.Id;
            }
            u.FieldMode=op;
            u.FieldTarget=target;
            u.FieldLeft=u.FieldTotal=duration;
            return true;
        }

        private void CancelFarAction(Unit u)
        {
            if(u.Kind==Hull.Parasol) u.FieldDeployed=false;
            if(!RidgeActions.FarBusy(u.Kind,u.Detail.Mode)) return;
            if(u.Detail.Mode==FieldOp.Sweep)
            {
                // A cancelled pass needs the same uninterrupted cooling cycle.
                u.FieldCharge=Math.Max(u.Period,Config.RepairTicks);
                u.FieldOriginX=u.FieldOriginY=u.FieldPartner=0;
                u.FieldReturning=false;
                u.FiringAt=-1;
            }
            if(u.Detail.Mode is FieldOp.Repair or FieldOp.Service)
            {
                u.RepairId=-1;
                u.RepairTerms=null;
            }
            u.FieldMode=FieldOp.None;
            u.FieldTarget=u.FieldLeft=u.FieldTotal=0;
        }

        private bool StartChord(Unit u,int ox,int oy,int direction)
        {
            return RidgeActions.SweepPoint(TravelFor(u.Seat),u.MapX,u.MapY,ox,oy,u.Speed,u.Period,direction,out var p) &&
                RidgeRoute(u,p.X,p.Y);
        }

        private Unit? SweepAim(Unit u,MapSight eyes)
        {
            if(u.Detail.Mode!=FieldOp.Sweep) return RidgeAim(u,eyes:eyes);
            if(u.State is not (Work.Move or Work.Idle) || u.AttackId>0) { CancelFarAction(u); return null; }
            if(u.Stalled>0) return null;
            Unit? best=null;
            long distance=long.MaxValue;
            // The rim fires from its surface. The combat grid already
            // covers each target's body, even without a fog query.
            var gun=LiveFireRange(u);
            var grid=candidates?.Ready(this,RidgePhase.Combat)==true ? candidates : null;
            Span<uint> rows=grid==null ? default : grid.Selection();
            grid?.Targets(rows,u.MapX,u.MapY,gun.Limit+RidgeBody.Bound(u.Kind,Scale));
            var scan=new CandidateRows(rows,units.Count,grid==null ? default : grid.ExcludeNonHostile(u.Seat));
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var other=units[i];
                if(!Hostile(u.Seat,other.Seat) || other.Health<=0 || other.Id==u.Detail.Partner) continue;
                bool focus=other.Id==u.Detail.Target;
                if(!focus && (u.Fire==FirePolicy.Hold ||
                    u.Fire==FirePolicy.ArmedOnly && (other.Damage==0 || other.BuildTicks!=0))) continue;
                var shot=FiringLine(u,other);
                if(!gun.Within(Config,CurrentPassages,u.MapX,u.MapY,shot) || !Disclosed(u.Seat,other,eyes)) continue;
                long range=shot.Square;
                if(focus && u.Detail.Partner==0) { best=other; break; }
                if(range>distance || range==distance && best!=null && best.Id<other.Id) continue;
                distance=range;
                best=other;
            }
            if(best!=null && u.Cooldown==0) u.FieldPartner=best.Id;
            return best;
        }

        private void ContinueSweep(Unit u)
        {
            if(u.State is not (Work.Move or Work.Idle)) { CancelFarAction(u); return; }
            if(--u.FieldLeft>0)
            {
                if(u.Path?.Count>0 && u.Stalled<Rate) return;
                if(u.Stalled<Rate && StartChord(u,u.Detail.OriginX,u.Detail.OriginY,u.Detail.Returning ? -1 : 1))
                { u.State=Work.Move; return; }
            }
            RidgeStop(u);
            u.State=Work.Idle;
            CancelFarAction(u);
        }

        private bool FarContested(Unit crew)
        {
            var cells=PositionCandidates();
            Span<uint> rows=stackalloc uint[cells?.Words??0];
            if(cells!=null) cells.Targets(rows,crew.MapX,crew.MapY,Config.CloseDetect);
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                var other=units[i];
                if(other.Seat!=crew.Seat && other.Health>0 && RidgeStats.Mobile(other.Kind) &&
                   RidgeSees(crew,other.MapX,other.MapY,Config.CloseDetect)) return true;
            }
            return false;
        }

        private bool CoolingStop(Unit u)
        {
            return !(u.Path?.Count>0) && !RepairClaimed(u.Seat,u.Id,RepairClaim.Working);
        }

        private void FarService(Unit u)
        {
            var terms=u.RepairTerms ?? Config;
            var target=Find(u.RepairId);
            bool self=u.Detail.Mode==FieldOp.Repair;
            int seat=u.Seat;
            var shop=works[seat];
            bool valid=self ? (shop.Phase is SitePhase.Cold or SitePhase.Moving ||
                    shop.Phase==SitePhase.Disabled && shop.Committed) &&
                    RidgeActions.AtColdWorkshop(CurrentPassages,seat,shop,u.MapX,u.MapY) :
                target!=null && target.Detail.Mode==FieldOp.None && stock[seat]>=terms.RepairCost &&
                    RidgeActions.AtFarSite(CurrentPassages,u.Kind,u.MapX,u.MapY,target.Kind,target.MapX,target.MapY);
            if(valid && target!=null && target.Health>0 && NeedsService(target) && Stationary(target))
            {
                if(--u.FieldLeft>0) return;
                if(!FarContested(target))
                {
                    if(!self) stock[seat]-=terms.RepairCost;
                    FinishService(u,target,terms,mechanical:!self,credit:false);
                    if(NeedsService(target) && (self || stock[seat]>=Config.RepairCost))
                    {
                        u.RepairTerms=Config;
                        u.FieldLeft=u.FieldTotal=Config.RepairTicks;
                        return;
                    }
                }
            }
            CancelFarAction(u);
        }

        private void FarStep(int seat)
        {
            if(sides[seat]!=Side.FarShore) return;
            freeCooling[seat]=-1;
            var active=dueWork.Select(this,RidgePhase.Economy,seat);
            for(int i=active.Next();i>=0;i=active.Next())
            {
                DueVisit(RidgePhase.Economy);
                var u=units[i];
                if(u.Health<=0) continue;
                if(u.Kind==Hull.Base && reserveSurveyorSpent[seat]) u.FieldDeployed=true;
                if(u.BuildTicks!=0 || u.Detail.Offline) continue;
                if(u.Kind is Hull.Workshop or Hull.Depot or Hull.Crane)
                {
                    if(u.Detail.Charge>0 && (u.Detail.Returning || !HotJob(u)))
                    {
                        int duty=RidgeActions.DutyLimit(Config,study[seat].Branch);
                        u.FieldCharge=Math.Max(0,u.Detail.Charge-(duty+Config.RepairTicks-1)/Config.RepairTicks);
                        if(u.Detail.Charge==0) u.FieldReturning=false;
                    }
                }
                // Movement and service do not substitute for a cooling stop.
                if(u.Kind==Hull.Eccentric && u.Detail.Charge>0 && CoolingStop(u)) u.FieldCharge--;
                if(!RidgeActions.FarBusy(u.Kind,u.Detail.Mode)) continue;
                if(u.Detail.Mode==FieldOp.Sweep) { ContinueSweep(u); continue; }
                if(!Stationary(u)) { CancelFarAction(u); continue; }
                if(u.Detail.Mode is FieldOp.Service or FieldOp.Repair) { FarService(u); continue; }
                if(u.Detail.Mode is FieldOp.Cooling or FieldOp.Cover)
                {
                    var yard=Find(u.Detail.Target);
                    if(yard==null || yard.Health<=0 || yard.Detail.Offline || yard.Kind!=Hull.Radiator ||
                        !RidgeActions.AtFarSite(CurrentPassages,yard.Kind,yard.MapX,yard.MapY,u.Kind,u.MapX,u.MapY))
                    { CancelFarAction(u); continue; }
                }
                if(--u.FieldLeft>0) continue;
                var op=u.Detail.Mode;
                CancelFarAction(u);
                if(FarContested(u)) continue;
                switch(op)
                {
                    case FieldOp.Cooling:
                    case FieldOp.Cover:
                        u.FieldFitted=op==FieldOp.Cooling;
                        break;
                    case FieldOp.Deploy:
                        u.FieldDeployed=true;
                        break;
                    case FieldOp.Survey:
                        if(CurrentPassages.Blocked(u.MapX,u.MapY)) break;
                        if(!u.Detail.Deployed || !RidgeActions.FarNear(u.Detail.SurveyX,u.Detail.SurveyY,u.MapX,u.MapY,Config.ScanRadius))
                            RidgeCredit(u);
                        u.FieldSurveyX=u.MapX;
                        u.FieldSurveyY=u.MapY;
                        u.FieldDeployed=true;
                        break;
                    case FieldOp.Recover:
                        ref var kiln=ref works[seat];
                        if(!kiln.Committed || kiln.Phase!=SitePhase.Disabled || u.CargoKind!=0 || u.Scrap!=0 ||
                            u.Cargo<Config.Load(false) || !RidgeActions.AtColdWorkshop(CurrentPassages,seat,kiln,
                                u.MapX,u.MapY)) break;
                        // The raw load goes into the original drum. No
                        // refining, new ore reserve, replacement site or kit.
                        u.Cargo=u.CargoKind=0;
                        u.LoadNode=-1;
                        u.Standby=Standby.Ready;
                        kiln.Phase=SitePhase.Active;
                        kiln.Health=kiln.Max;
                        basisMax[seat]=0;
                        RidgeCredit(u);
                        break;
                }
            }
        }
    }
}
