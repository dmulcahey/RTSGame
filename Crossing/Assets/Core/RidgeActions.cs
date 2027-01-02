#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    public static partial class RidgeDesigns
    {
        // Both production ticks and player previews use this same count and
        // dependency test. A loss pauses a paid job without replacing its quote.
        internal struct Support
        {
            private int clinics, substations, radiators, workshops, cranes;
            internal void Add(Hull kind,bool available)
            {
                if(!available) return;
                switch(kind)
                {
                    case Hull.Clinic: clinics++; break;
                    case Hull.Substation: substations++; break;
                    case Hull.Radiator: radiators++; break;
                    case Hull.Crane: cranes++; break;
                    case Hull.Workshop: workshops++; break;
                }
            }

            private readonly int Count(Hull kind) => kind switch
            {
                Hull.Clinic => clinics, Hull.Substation => substations,
                Hull.Radiator => radiators, Hull.Crane => cranes,
                _ => 0
            };

            internal readonly string Reason(Hull k,CampusReport works,bool doctrine)
            {
                if(k!=Hull.Thimble && works.Phase!=SitePhase.None && !works.Online)
                    return "Commission or restore your home works.";
                if(k==Hull.Eccentric && (workshops==0 || radiators==0))
                    return "Complete a workshop and radiator yard.";
                if(k==Hull.Ward && clinics==0) return MissingClinic;
                var landmark=SupportForLandmark(k);
                if(k is not (Hull.Substation or Hull.Crane) && !landmark.HasValue) return "";
                if(!doctrine) return "Choose a doctrine first.";
                if(landmark is { } required)
                {
                    if(Count(required.Plant)<LandmarkSupport.Plants) return required.PlantReason;
                    return Count(required.Station)<LandmarkProducers ? required.StationReason : "";
                }
                if(k==Hull.Substation && clinics==0) return MissingClinic;
                if(k==Hull.Crane && radiators==0) return MissingRadiator;
                return "";
            }
        }

        public static string Need(DuelView v,Hull kind) => Need(new RuleQuery(v),kind);

        internal static string Need(RuleQuery v,Hull kind)
        {
            if(!Added(kind)) return "";
            if(!Supports(v.Own,kind)) return "Choose a design from your faction.";
            if(!v.Layout.FreePlacement) return "Choose a free-placement map.";
            return v.DesignSupport().Reason(kind,v.HomeWorks,!v.Config.Progression || v.Doctrine!=0);
        }

        internal static string Prerequisite(DuelView v,Contact producer,Hull kind) =>
            Prerequisite(new RuleQuery(v),producer,kind,out _);

        internal static string Prerequisite(RuleQuery v,Contact producer,Hull kind,out byte bay)
        {
            bay=0;
            if(producer.Seat!=v.Seat || producer.Health<=0 || producer.BuildTicks>0 ||
                !v.Config.CanTrain(producer.Kind,kind)) return "Choose a compatible producer.";
            if(producer.Detail.Offline || producer.Kind==Hull.Workshop && producer.Detail.Mode==FieldOp.Service)
                return "Return the producer to service.";
            var reason=Need(v,kind);
            if(reason.Length!=0 || !Landmark(kind)) return reason;
            var duplicate=v.ExistingLandmark(kind);
            if(duplicate!=LandmarkStatus.None) return duplicate==LandmarkStatus.Deployed ? "Already in the field." : "Already in production.";
            // Eligibility is independent of the optional automatic search.
            // The exact placement is checked against the caller's position.
            bay=RidgeFabrication.Assembly;
            return "";
        }

        public static string Eligible(DuelView v,Contact producer,Hull kind) =>
            Eligible(v,producer,kind,null);

        internal static string Eligible(DuelView v,Contact producer,Hull kind,RidgeRecruitment? roster)
        {
            string reason=Prerequisite(v,producer,kind);
            if(reason.Length!=0) return reason;
            return (roster ?? RidgeRecruitment.From(v)).Check(producer,kind) switch
            {
                Standby.Ready => "",
                Standby.Capacity => "Free a queue or crew slot.",
                Standby.Budget => $"Need {v.Config.Price(kind)} alloy and {v.Config.RareCost(kind)} rare.",
                Standby.Study => "Finish the current study.",
                Standby.Research => "Complete the required research.",
                _ => "Choose an available producer."
            };
        }

        public static string Eligible(DuelView v,Contact producer,Hull kind,Directive order)
        {
            string reason=Eligible(v,producer,kind);
            if(reason!="" || !Landmark(kind)) return reason;
            if((order.Flags&OrderFlags.Exact)!=0) return RidgeFabrication.AssemblyNeed(v,producer,kind,order);
            return RidgeFabrication.Choose(v,producer)!=0 ? "" : "Choose an assembly position.";
        }
    }

    // Operations use only what the issuing seat can see. A local posture
    // change needs just the crew's own state, even while paused.
    public static partial class RidgeActions
    {
        private static readonly FieldOp[] plant={ FieldOp.Deploy }, pack={ FieldOp.Pack },
            watch={ FieldOp.Service }, leave={ FieldOp.StandDown };

        private static bool CanOperate(int seat,Side own,Contact actor) =>
            actor.Seat==seat && CanOperate(own,actor.Kind,actor.Health,actor.BuildTicks);

        internal static bool CanOperate(Side own,Hull kind,int health,int buildTicks) =>
            health>0 && buildTicks==0 && RidgeDesigns.Supports(own,kind);

        public static bool NeedsService(Contact u) =>
            u.Health<u.Maximum || u.Detail.DamagedBraces!=GuardBrace.None;

        internal static bool FieldCrew(Hull kind) => kind is Hull.Patrol or Hull.Heavy or Hull.Scout;

        private static FieldOp[] CrewOptions(Hull kind,bool deployed) =>
            kind==Hull.Scout ? (deployed ? leave : watch) : (deployed ? pack : plant);

        public static FieldOp[] Options(DuelView v,Contact actor) =>
            Options(new RuleQuery(v),actor);

        private static FieldOp[] Options(RuleQuery v,Contact actor)
        {
            if(!CanOperate(v.Seat,v.Own,actor)) return Array.Empty<FieldOp>();
            if(FieldCrew(actor.Kind)) return CrewOptions(actor.Kind,actor.Detail.Deployed);
            switch(actor.Kind)
            {
                case Hull.Clinic: case Hull.Ward: case Hull.Cradle: case Hull.Bailiff: return CivicOptions(v,actor);
                case Hull.Procession: case Hull.Mover: return LandmarkOptions(actor);
                case Hull.Sluice: case Hull.Sifter: return HarvestOptions(actor);
                case Hull.Thimble:
                    var ops=FarOptions(v,actor);
                    if(LoadedThimble(actor))
                    {
                        Array.Resize(ref ops,ops.Length+1);
                        ops[ops.Length-1]=FieldOp.Unload;
                    }
                    return ops;
                default: return FarOptions(v,actor);
            }
        }

        public static bool Targeted(FieldOp op,Hull kind) => op switch
        {
            FieldOp.Service => kind is Hull.Clinic or Hull.Workshop,
            FieldOp.Recover => kind==Hull.Cradle,
            FieldOp.Evacuate or FieldOp.BridgeKit or FieldOp.Dislodge or FieldOp.Transfer or FieldOp.Cooling
                or FieldOp.Cover or FieldOp.Sweep or FieldOp.MoveShop or FieldOp.Relocate => true,
            _ => false
        };

        public static string Label(FieldOp op) => op switch
        {
            FieldOp.BridgeKit => "Swap ramp kit", FieldOp.MoveShop => "Lift site",
            FieldOp.StandDown => "Stand down", FieldOp.Service => "Start service",
            FieldOp.Cover => "Fit cover", FieldOp.Cooling => "Fit cooling",
            FieldOp.Relocate => "Deliver to crane", _ => op.ToString()
        };

        public static string MarchNeed(DuelView v,Contact actor)
        {
            if(!CanDirect(v,actor) || !RidgeStats.Mobile(actor.Kind) || actor.BuildTicks>0)
                return "Choose a mobile crew.";
            // Lift, service and grid status are private. Only the host can
            // check an allied crew's readiness beyond its visible condition.
            return actor.Seat==v.Seat ? MarchReadiness(actor) : "";
        }

        internal static string MarchReadiness(Contact actor)
        {
            if(actor.Kind==Hull.Mover && actor.Detail.Mode is FieldOp.Pack or FieldOp.Unload)
                return "Finish the lift first.";
            if(actor.Kind==Hull.Procession && (actor.Detail.Mode!=FieldOp.Service || actor.Detail.Offline || actor.GridHeld!=0))
                return "Restore service before moving.";
            return "";
        }

        internal static bool Handling(Hull kind,FieldOp op) =>
            kind is Hull.Sluice or Hull.Sifter || kind==Hull.Thimble && op==FieldOp.Unload;

        private static string OperationShape(bool offered,Hull kind,FieldOp op,int target)
        {
            if(!offered) return "Choose an available action.";
            return (Targeted(op,kind) ? target<=0 : target!=0) ? "Choose a valid target." : "";
        }

        internal static string CrewNeed(bool eligible,Hull kind,in FieldDetail detail,Work state,FieldOp op,int target)
        {
            bool deployed=detail.Deployed;
            bool offered=eligible && Array.IndexOf(CrewOptions(kind,deployed),op)>=0;
            string shape=OperationShape(offered,kind,op,target);
            if(shape.Length!=0) return shape;
            if(!deployed && detail.DamagedBraces!=GuardBrace.None) return "Repair the Guard’s braces before deploying.";
            return deployed || state==Work.Idle ? "" : "Stop before deploying.";
        }

        internal static bool InvalidExact(Hull kind,FieldOp op,OrderFlags flags) =>
            (flags&OrderFlags.Exact)!=0 && (kind!=Hull.Mover || op is not (FieldOp.Relocate or FieldOp.Unload));

        public static string Need(DuelView v,Contact actor,FieldOp op,int target) =>
            Need(new RuleQuery(v),actor,op,target);

        internal static string Need(RuleQuery v,Contact actor,FieldOp op,int target=0)
        {
            if(FieldCrew(actor.Kind)) return CrewNeed(CanOperate(v.Seat,v.Own,actor),actor.Kind,
                actor.Detail,actor.State,op,target);
            if(Handling(actor.Kind,op)) return CargoOperation(v.HarvestFacts(target),actor,op,target,out _);
            string shape=OperationShape(Array.IndexOf(Options(v,actor),op)>=0,actor.Kind,op,target);
            if(shape.Length!=0) return shape;
            return actor.Kind switch
            {
                Hull.Clinic or Hull.Ward or Hull.Cradle or Hull.Bailiff => CivicNeed(v,actor,op,target),
                Hull.Procession or Hull.Mover => LandmarkNeed(v,actor,op,target),
                _ => FarNeed(v,actor,op,target)
            };
        }

        public static string Need(DuelView v,Contact actor,Directive order) =>
            Need(new RuleQuery(v),actor,order);

        internal static string Need(RuleQuery v,Contact actor,Directive order)
        {
            if(order.Action!=Maneuver.Operate || order.Unit!=actor.Id ||
                !RidgeStanding.Valid(order.Action,order.Unit,order.X,order.Y)) return "Choose a valid operation.";
            var op=(FieldOp)order.X;
            string reason=Need(v,actor,op,order.Y);
            if(reason!="") return reason;
            if(actor.Kind==Hull.Mover && (order.Flags&OrderFlags.Cautious)!=0)
            {
                int crane=op switch
                {
                    FieldOp.MoveShop => PickupCrane(v,order.Y),
                    FieldOp.Return => CranePair(v,actor.Detail.OriginX,actor.Detail.OriginY).Origin,
                    FieldOp.Relocate => order.Y,
                    _ => actor.Detail.Destination
                };
                if(crane>0 && !FreeCrane(v,crane,true)) return "The selected crane is exposed.";
            }
            if(InvalidExact(actor.Kind,op,order.Flags)) return "Choose a freight operation.";
            return (order.Flags&OrderFlags.Exact)==0 ? "" : DropNeed(v,actor,order);
        }

        public static Contact[] Targets(DuelView v,Contact actor,FieldOp op)
        {
            if(!Targeted(op,actor.Kind)) return Array.Empty<Contact>();
            var matches=new List<Contact>();
            foreach(var other in v.Units)
                if(other.Id!=actor.Id && Need(v,actor,op,other.Id)=="") matches.Add(other);
            long Distance(Contact c)
            {
                long dx=(long)c.X-actor.X,dy=(long)c.Y-actor.Y;
                return dx*dx+dy*dy;
            }
            matches.Sort((a,b)=>
            {
                int order=Distance(a).CompareTo(Distance(b));
                return order==0 ? a.Id.CompareTo(b.Id) : order;
            });
            return matches.ToArray();
        }
    }

    public sealed partial class Duel
    {
        private bool ProjectReady(int seat,Hull kind)
        {
            var support=new RidgeDesigns.Support();
            foreach(var u in units.Sites)
                if(u.Seat==seat && u.Health>0 && u.BuildTicks==0)
                    support.Add(u.Kind,!u.Detail.Offline && (u.Kind!=Hull.Clinic || GridRuns(u)));
            return support.Reason(kind,works[seat],!Config.Progression || study[seat].Branch!=0)=="";
        }

        private bool Operate(Unit u,Directive order,ref OrderDecision decision)
        {
            if(!RidgeStanding.Valid(order.Action,u.Id,order.X,order.Y)) return false;
            FieldOp op=(FieldOp)order.X;
            int target=order.Y;
            if(RidgeActions.Handling(u.Kind,op)) return HarvestOrder(u,order);
            if(RidgeActions.FieldCrew(u.Kind))
            {
                bool eligible=RidgeActions.CanOperate(sides[u.Seat],u.Kind,u.Health,u.BuildTicks);
                if(RidgeActions.CrewNeed(eligible,u.Kind,u.Detail,u.State,op,target)!="" ||
                    RidgeActions.InvalidExact(u.Kind,op,order.Flags)) return false;
                // Only a scout changes its optics. Keep confirmed contacts
                // across unrelated posture orders issued at the same tick.
                if(u.Kind!=Hull.Scout)
                {
                    if(u.Detail.Deployed) decision.LocalSight=true;
                    else RedirectSight(u,ref decision);
                }
                if(u.Detail.Deployed) u.Detail=new FieldDetail { DamagedBraces=u.Detail.DamagedBraces };
                else
                {
                    RidgeStop(u);
                    ReleaseTask(u);
                    u.Duty=Duty.Off;
                    u.Detail=new FieldDetail { Mode=op, Deployed=true };
                    // A field report extends sight before the next order,
                    // even when the simulation clock is paused.
                    if(u.Kind==Hull.Scout && Config.Fog)
                    {
                        ObservePassages();
                        ObserveBuildings();
                        ObserveSeams();
                    }
                }
                return true;
            }
            var query=new RuleQuery(this,u.Seat);
            var actor=query.Contact(u.Id);
            if(actor==null || RidgeActions.Need(query,actor,order)!="") return false;
            switch(u.Kind)
            {
                case Hull.Clinic: case Hull.Ward: case Hull.Cradle: case Hull.Bailiff:
                    return CivicOrder(u,op,target);
                case Hull.Mover: case Hull.Procession: return LandmarkOrder(u,op,target,order);
                default: return FarOrder(u,op,target,ref decision);
            }
        }
    }
}
