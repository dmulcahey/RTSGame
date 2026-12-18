#nullable enable
using System.Collections.Generic;
using Subject = Crossing.RidgeSelection.Subject;
using Target = Crossing.RidgeSelection.Target;

namespace Crossing
{
    internal static partial class RidgeOrders
    {
        internal static RidgeSite WoodlotFootprint(DuelView v,int id)
        {
            var g=RidgeFeature.Woodlot(v.Layout,id);
            return new RidgeSite(id,RidgeFeature.Bank(id),default,g.X,g.Y,g.Width,g.Depth);
        }

        // A terrain ray can hit blocked ground. Only living woodlots in the
        // current seat report are orders. Never pick scenery or a rock screen.
        internal static int GroveAt(DuelView v,int x,int y)
        {
            for(int id=RidgeFeature.Fixed;id<v.Features.Length;id++)
            {
                if(RidgeFelling.Visible(v,id) && WoodlotFootprint(v,id).Contains(x,y)) return id;
            }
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
            if(!Active(v) || target.What!=Subject.Grove || (uint)id>=v.Features.Length || !RidgeFelling.Visible(v,id))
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
    }
}
