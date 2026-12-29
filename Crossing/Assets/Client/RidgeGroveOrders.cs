#nullable enable
using System.Collections.Generic;
using Subject = Crossing.RidgeSelection.Subject;
using Target = Crossing.RidgeSelection.Target;

namespace Crossing
{
    internal static partial class RidgeOrders
    {
        internal static bool GroveHit(DuelView v,int id,int x,int y) =>
            RidgeFelling.Visible(v,id) && RidgeFeature.WoodlotContains(v.Layout,id,x,y);

        // A terrain ray can hit blocked ground. Only living woodlots in the
        // current seat report are orders. Never pick scenery or a rock screen.
        internal static int GroveAt(DuelView v,int x,int y)
        {
            for(int id=RidgeFeature.Fixed;id<RidgeFeature.WoodLimit && id<v.Features.Length;id++)
                if(GroveHit(v,id,x,y)) return id;
            return -1;
        }

        // Rank by edge distance and stable ID. Core supplies the work face.
        internal static long GroveDistance2(DuelView v,Contact u,int id)
        {
            var edge=RidgeFeature.Point(v.Layout,id,u.X,u.Y);
            return Distance2((long)u.X-edge.X,(long)u.Y-edge.Y);
        }

        internal static Order Fell(DuelView v,IReadOnlyCollection<int> ids,Target target)
        {
            int id=target.Id;
            if(!Active(v) || target.What!=Subject.Grove || !GroveHit(v,id,target.X,target.Y))
                return new Order("Choose a visible woodlot.");
            var workers=new List<(int Priority,long Distance,int Id)>();
            string unavailable="Select a worker to clear this woodlot.";
            foreach(var u in v.Units)
            {
                if(u.Kind!=Hull.Worker || !Selected(v,ids,u)) continue;
                if(u.State==Work.Fell && u.AimSite==id)
                    return new Order($"Worker #{u.Id} is already clearing woodlot #{id+1}.");
                if(!RidgeFelling.Ready(u))
                {
                    unavailable=u.Cargo>0 || u.Scrap>0 || u.AmmoPack>0 ?
                        "Unload first or select an empty worker." : "Select a worker available on land.";
                    continue;
                }
                int priority=u.State==Work.Idle ? 0 : u.State is Work.Build or Work.Repair ? 2 : 1;
                workers.Add((priority,GroveDistance2(v,u,id),u.Id));
            }
            // The nearest crew may be across a closed channel. Ask for the
            // next approach only on refusal, stopping at the first viable one.
            workers.Sort();
            string? reason=null;
            foreach(var worker in workers)
            {
                var offer=RidgeFelling.Preview(v,worker.Id,id);
                if(!offer.Allowed) { reason??=offer.Reason; continue; }
                string hint=$"Worker #{worker.Id}   ·   Clear woodlot #{id+1}   ·   {offer.Ticks/(float)Duel.Rate:0.#} s on site";
                return new Order(target,Maneuver.ClearSite,id,0,1,hint,worker.Id,v.ConfigRevision);
            }
            return new Order(reason ?? unavailable);
        }

        // A marked route belongs to this exact set of sightings. Keep only a
        // snapshot of their identity, never a retained contact or a world query.
        internal sealed class WoodlandGroup
        {
            private readonly RidgeSelection.Perspective viewer;
            private readonly RidgeMap survey;
            private readonly int tick,revision;
            private readonly List<RidgeSelection.Body> members=new();
            internal readonly int Cutter;

            internal WoodlandGroup(DuelView v,HashSet<int> ids)
            {
                viewer=new RidgeSelection.Perspective(v,retain:true);
                survey=v.Layout.Survey;
                tick=v.Tick;
                revision=v.ConfigRevision;
                Cutter=ChooseWorker(v,ids);
                foreach(int id in ids)
                {
                    var u=RidgeSelection.Find(v,id);
                    if(u==null || !RidgeSelection.CanSelect(v,u)) continue;
                    members.Add(new RidgeSelection.Body{Id=u.Id,Kind=u.Kind,Seat=u.Seat,
                        Sighting=u.Sighting,SeenFrom=u.SeenFrom,SeenAfter=u.SeenAfter});
                }
            }

            internal static int ChooseWorker(DuelView v,HashSet<int> ids)
            {
                int priority=int.MaxValue,chosen=0;
                foreach(int id in ids)
                {
                    var u=RidgeSelection.Find(v,id);
                    if(u==null || u.Seat!=v.Seat || u.Kind!=Hull.Worker || !RidgeFelling.Ready(u)) continue;
                    int rank=u.State==Work.Idle ? 0 : u.State is Work.Build or Work.Repair or Work.Fell ? 2 : 1;
                    if(rank<priority || rank==priority && id<chosen) { chosen=id; priority=rank; }
                }
                return chosen;
            }

            internal bool Matches(DuelView v,HashSet<int> ids)
            {
                if(!Active(v) || members.Count!=ids.Count || v.ConfigRevision!=revision ||
                    v.Tick<tick || !survey.SameSurvey(v.Layout) || !viewer.Matches(v)) return false;
                foreach(var member in members)
                {
                    var u=RidgeSelection.Find(v,member.Id);
                    if(!ids.Contains(member.Id) || !member.Matches(u) || !RidgeSelection.CanSelect(v,u)) return false;
                }
                return true;
            }
        }

        // All three tools require confirmation, including a full woodlot
        // selected by its existing context click. A field click only places
        // or replaces a mark. Choosing the scouts never reselects them.
        internal enum WoodlandTool { March, Lane, Woodlot }
        internal sealed class WoodlandPlan
        {
            internal readonly WoodlandGroup Group;
            internal readonly WoodlandTool Tool;
            internal readonly OrderFlags Flags;
            internal readonly int Worker;
            internal int Width { get; private set; }
            internal bool AutoFit { get; private set; }=true;
            internal bool CrewOnly;
            internal int FitWidth(DuelView v,HashSet<int> ids)=>Marked ?
                RidgeFelling.GroupWidth(v,ids,End.X-Start.X,End.Y-Start.Y) : RidgeFelling.GroupWidth(v,ids);

            internal void Resize(int mm)
            {
                AutoFit=mm==0;
                if(!AutoFit) Width=mm;
                CrewOnly=false;
                Invalidate();
            }
            internal RidgeFormation.RouteChoice Route;
            internal Target Start,End;
            internal bool Marked=>End.What!=Subject.None;
            internal RidgeFormation.MarchReport March;
            internal RidgeLaneOffer Lane;
            internal Order Request;
            internal bool Allowed;
            internal string Reason="";
            private DuelView? quoted;
            internal int Revision { get; private set; }

            internal WoodlandPlan(WoodlandGroup group,WoodlandTool tool,OrderFlags flags,int width=0,Order lot=default)
            {
                Group=group; Tool=tool; Flags=flags;
                Worker=tool==WoodlandTool.Woodlot ? lot.WorkerId : group.Cutter;
                Width=width;
                if(tool==WoodlandTool.Woodlot) End=lot.Target;
            }

            internal void Invalidate()
            {
                quoted=null;
                Revision++;
                Allowed=false;
            }

            internal void Mark(Target point)
            {
                if(point.What!=Subject.Ground || Tool==WoodlandTool.Woodlot) return;
                Invalidate();
                CrewOnly=false;
                if(Tool==WoodlandTool.Lane && (Start.What==Subject.None || Marked))
                {
                    Start=point;
                    End=default;
                }
                else End=point;
            }

            internal void Quote(DuelView v,HashSet<int> ids)
            {
                if(ReferenceEquals(v,quoted) && v.IsPublished) return;
                if(Tool==WoodlandTool.Lane && AutoFit) Width=FitWidth(v,ids);
                if(!Marked) return;
                quoted=v;
                bool allowed=Allowed;
                var prior=March;
                var lane=Lane;
                int eligible=Request.Eligible;
                if(Tool==WoodlandTool.Lane)
                {
                    Lane=RidgeFelling.PreviewLane(v,Worker,Start.X,Start.Y,End.X,End.Y,Width,CrewOnly ? null : ids);
                    Allowed=Lane.Allowed;
                    Reason=Lane.Reason;
                    if(lane.Exposed!=Lane.Exposed || lane.Width!=Lane.Width || lane.Ticks!=Lane.Ticks ||
                        lane.X!=Lane.X || lane.Y!=Lane.Y || lane.BlockedCount!=Lane.BlockedCount ||
                        lane.FirstBlockedId!=Lane.FirstBlockedId || lane.Reason!=Lane.Reason) Revision++;
                }
                else if(Tool==WoodlandTool.Woodlot)
                {
                    Request=Fell(v,ids,End).WithIntent(Flags);
                    Allowed=Request.Allowed && Request.WorkerId==Worker;
                    Reason=Request.Allowed && !Allowed ? "Crew changed. Choose the woodlot again." : Request.Hint;
                }
                else
                {
                    Request=Resolve(v,ids,End).WithIntent(Flags);
                    March=RoutePreview(v,ids,End.X,End.Y,Route,Flags);
                    Allowed=Request.Allowed && Request.Action==Maneuver.March && March.Available && March.Moving>0;
                    Reason=!Request.Allowed ? Request.Hint : March.Hint;
                    if(prior.Moving!=March.Moving || prior.Scouts!=March.Scouts ||
                        prior.Narrowed!=March.Narrowed || prior.Exposed!=March.Exposed ||
                        prior.ExposedMm/1000!=March.ExposedMm/1000) Revision++;
                }
                if(allowed!=Allowed || eligible!=Request.Eligible) Revision++;
            }
        }
    }
}
