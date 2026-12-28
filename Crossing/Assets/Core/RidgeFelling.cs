#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public readonly struct RidgeFellOffer
    {
        public readonly int X, Y, Ticks;
        public readonly string Reason;
        public bool Allowed => Ticks > 0;
        internal RidgeFellOffer(string reason) { X=Y=Ticks=0; Reason=reason; }
        internal RidgeFellOffer(int x,int y,int ticks) { X=x; Y=y; Ticks=ticks; Reason=""; }
    }

    // The player, opponent and order handler use the same seat knowledge.
    // A grove is public geography. Its condition must be observed.
    public static class RidgeFelling
    {
        public static bool Ready(Contact u) =>
            u.Health>0 && u.BuildTicks==0 && u.Speed>0 && u.BoardingId==0 &&
            CampusReport.EmptyWorker(u.Kind,u.Cargo,u.Scrap,u.AmmoPack);

        public static bool Visible(DuelView view,int id) =>
            new RuleQuery(view).StandingGrove(id);

        public static RidgeFellOffer Preview(DuelView view,int workerId,int featureId) =>
            Preview(new RuleQuery(view),workerId,featureId);

        internal static RidgeFellOffer Preview(RuleQuery view,int workerId,int featureId)
        {
            if (!RidgeFeature.IsGrove(featureId))
                return new RidgeFellOffer("Workers can clear woodland. Rock and relays need weapons.");
            if (!view.StandingGrove(featureId)) return new RidgeFellOffer("Choose a standing grove in sight.");
            var worker=view.Contact(workerId);
            if (worker==null || worker.Seat!=view.Seat || worker.Kind!=Hull.Worker)
                return new RidgeFellOffer("Select a worker.");
            if (!Ready(worker)) return new RidgeFellOffer("Use an empty worker. Deliver any load first.");
            int ticks=view.Config.FellTicks;
            if (worker.State==Work.Fell && worker.AimSite==featureId)
                return new RidgeFellOffer(worker.TargetX,worker.TargetY,worker.WorkTicks>0 ? worker.WorkTicks : ticks);

            // The same closure warning which rules out a new march must
            // not route a cutter across a failing deck. Allow stepping off.
            var layout=view.Layout;
            int open=layout.OpenMask;
            var passages=view.Passages;
            for (int i=0;i<passages.Length;i++)
                if (passages[i].Warning>0 && (Math.Abs(worker.X-OriginX)>RidgeMap.GapHalf(i) ||
                    Math.Abs(worker.Y-layout.SpanY(i))>LaneHalfWidth)) open &= ~(1<<i);
            return layout.WithPassages(open).FellFace(view,worker,featureId,ticks);
        }
    }

    public sealed partial class RidgeMap
    {
        // Stand clear of the crowns at the same reach used for repairs.
        // Project onto the four faces and onto the ends of gaps left by
        // nearby walls. This also finds narrow irregular approaches where
        // both a face centre and its corners are blocked.
        internal RidgeFellOffer FellFace(RuleQuery view,Contact worker,int id,int ticks)
        {
            var stands=new List<(int X,int Y,long Distance)>();
            void Face((int X,int Y,int Width,int Depth) g,bool across,int side)
            {
                int edge=across ? g.X+side*g.Width : g.Y+side*g.Depth;
                int at=edge+side*RidgeSite.Access;
                int middle=across ? g.Y : g.X, radius=across ? g.Depth : g.Width;
                int low=middle-radius, high=middle+radius;
                void Add(int along)
                {
                    if (along<low || along>high) return;
                    int x=across ? at : along, y=across ? along : at;
                    foreach (var old in stands) if (old.X==x && old.Y==y) return;
                    if (Blocked(x,y)) return;
                    var lip=RidgeFeature.Point(this,id,x,y);
                    if (!Clear(x,y,lip.X,lip.Y) || !FireLine(x,y,lip.X,lip.Y)) return;
                    long a=x-worker.X, b=y-worker.Y;
                    stands.Add((x,y,a*a+b*b));
                }
                Add(Math.Clamp(across ? worker.Y : worker.X,low,high));
                Add(middle);
                Add(low);
                Add(high);
                int start=Math.Min(at,edge+side), end=Math.Max(at,edge+side);
                foreach (var w in walls)
                {
                    if ((across ? w.L : w.T)>end || (across ? w.R : w.B)<start) continue;
                    Add((across ? w.T : w.L)-1);
                    Add((across ? w.B : w.R)+1);
                }
            }
            foreach(var g in RidgeFeature.WoodlotBodies(this,id))
            {
                Face(g,true,-1); Face(g,true,1); Face(g,false,-1); Face(g,false,1);
            }
            // Check reservations in one authorized walk, independent of the
            // number of candidate edges. Hidden positions never block a face.
            foreach (var other in view.Visible)
            {
                if (stands.Count==0) break;
                if (other.Id==worker.Id || !RidgeStats.Mobile(other.Kind) || RidgeStats.Marine(other.Kind)) continue;
                bool booked=other.Seat==worker.Seat && other.State==Work.Fell;
                int x=booked ? other.TargetX : other.X, y=booked ? other.TargetY : other.Y;
                int gap=Duel.OpeningClearance(other.Kind==Hull.Lead);
                for (int i=stands.Count-1;i>=0;i--)
                {
                    long dx=stands[i].X-x, dy=stands[i].Y-y;
                    if (dx*dx+dy*dy<(long)gap*gap) stands.RemoveAt(i);
                }
            }
            stands.Sort((a,b)=>a.Distance!=b.Distance ? a.Distance.CompareTo(b.Distance) :
                a.X!=b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            double best=double.PositiveInfinity;
            var offer=new RidgeFellOffer("No clear route to a working edge.");
            foreach (var p in stands)
            {
                if (p.Distance>=best*best) break;
                // A dry sample near a bank or an inside elbow can still
                // exclude the worker's body. Use the same endpoint and
                // swept clearance as the accepted motion.
                if (!RidgeConvoy.Fits(this,worker.Kind,p.X,p.Y)) continue;
                if (RidgeConvoy.Clear(this,worker.Kind,worker.X,worker.Y,p.X,p.Y))
                    return new RidgeFellOffer(p.X,p.Y,ticks);
                var path=view.WorkerRoute(this,worker,p.X,p.Y);
                if (path==null) continue;
                double walk=RidgeStanding.RouteLength(worker.X,worker.Y,path);
                if (walk>=best) continue;
                best=walk;
                offer=new RidgeFellOffer(p.X,p.Y,ticks);
            }
            return offer;
        }
    }

    public sealed partial class Duel
    {
        private bool FellOrder(Unit u,int id)
        {
            var offer=RidgeFelling.Preview(new RuleQuery(this,u.Seat),u.Id,id);
            if (!offer.Allowed) return false;
            if (u.State==Work.Fell && u.AimSite==id) return true;
            if (!RidgeRoute(u,offer.X,offer.Y)) return false;
            ReleaseTask(u);
            u.State=Work.Fell;
            u.AimSite=id;
            u.Duty=Duty.Off;
            u.Standby=Standby.Ready;
            return true;
        }

        private void FinishFelling(Unit u,Standby status)
        {
            RidgeStop(u);
            ReleaseTask(u);
            u.Standby=status;
        }

        // Combat has already resolved casualties. A completed cut provides
        // the remaining work to the ordinary feature volley. The existing
        // witness and movement layers publish a single opening per grove.
        private void ResolveFelling(DueWork.Rows crews)
        {
            bool active=false;
            var follow=crews;
            for(int row=crews.Next();row>=0;row=crews.Next())
            {
                DueVisit(RidgePhase.Features);
                var u=units[row];
                if (u.State!=Work.Fell || u.Health<=0) continue;
                active=true;
                if (u.Path?.Count>0)
                {
                    // Match a stalled service worker. Wait for real contact
                    // with an obstruction before releasing the assignment.
                    if (u.Stalled>=3*Rate) FinishFelling(u,Standby.Stalled);
                    continue;
                }
                int id=u.AimSite;
                int x=u.MapX,y=u.MapY;
                var lip=RidgeFeature.Point(layout,id,x,y);
                if (Distance2(u,u.TargetX,u.TargetY)>1 ||
                    Distance2(u,lip.X,lip.Y)>(long)RidgeSite.Access*RidgeSite.Access ||
                    !CurrentPassages.Clear(x,y,lip.X,lip.Y) || !SiteReach(u,id,RidgeSite.Access))
                {
                    FinishFelling(u,Standby.NoLane);
                    continue;
                }
                int left=FeatureHealth(id);
                if (siteVolley[id]>=left) { FinishFelling(u,Standby.Ready); continue; }
                SetHull(u,lip.X-x,lip.Y-y);
                if (u.WorkTicks==0) u.WorkTicks=Config.FellTicks;
                if (--u.WorkTicks>0) continue;
                siteVolley[id]=left;
                FinishFelling(u,Standby.Ready);
            }
            if (!active) return;
            // A rival or gun may finish first. Only an authorized observation
            // can retire a remote worker's still valid approach.
            for(int row=follow.Next();row>=0;row=follow.Next())
            {
                DueVisit(RidgePhase.Features);
                var u=units[row];
                if (u.State==Work.Fell && u.Health>0 &&
                    (TravelFor(u.Seat).Cleared(u.AimSite) ||
                     siteVolley[u.AimSite]>=FeatureHealth(u.AimSite) && SeesFeature(u.Seat,u.AimSite)))
                    FinishFelling(u,Standby.Ready);
            }
        }
    }
}
