#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public partial struct CampusReport
    {
        private const int StandOff=Clearance+900;
        private const int OreDistance=30000, TrayClearance=3000;
        private const int FoldedHalf=RidgeMap.FoldedDiameter/2, RingHalf=RidgeMap.RingDiameter/2;
        // The rigid apron on both industrial kits has a 180 mm kerb.
        public const int MaxRelief=180;
        private static int WorksId(int seat)=>-1-seat;

        public RidgeSite Footprint(int seat,Side side)=>
            new RidgeSite(WorksId(seat),seat,Hull.Depot,X,Y,Width(side)/2,Depth(side)/2);

        public static RidgeSite Service(int seat,RidgeMap m)
        {
            var p=m.Campus(seat,3);
            return new RidgeSite(-3-seat,seat,Hull.Depot,p.X,p.Y,RidgeMap.DepotWidth/2,RidgeMap.DepotDepth/2);
        }

        // Keep the landed hall available for cancellation until the paid
        // independent plant has completed its first commissioning.
        public static RidgeSite Landed(int seat,RidgeMap m)
        {
            var p=m.Campus(seat,2);
            return new RidgeSite(-5-seat,seat,Hull.Depot,p.X,p.Y,RidgeMap.CivicWidth/2,RidgeMap.CivicDepth/2);
        }

        // The public seam describes geology, not the opponent's active mines
        // or remaining stock. The works has one finite rack for its lifetime.
        public static bool PrimeAt(RidgeMap m,int x,int y)
        {
            for(int i=SiteCount;i<m.DrySites;i++)
            {
                var seam=m.Site(i);
                if(IsRare(seam.Type)) continue;
                long dx=(long)x-seam.X,dy=(long)y-seam.Y;
                if(Math.Abs(dx)>RidgeMap.RingDiameter || Math.Abs(dy)>RidgeMap.RingDiameter) continue;
                if(dx*dx+dy*dy<=(long)RidgeMap.RingDiameter*RidgeMap.RingDiameter) return true;
            }
            return false;
        }

        // Resolve the service edge from the immutable public survey. A new
        // building, a felled tree or a sight change cannot move a loaded tray.
        private static (int X,int Y) Axis(RidgeMap m,Side side,int x,int y)
        {
            var ground=m.Survey;
            bool shop=side==Side.FarShore;
            bool Outside(int px,int py)=>px<OriginX-ground.Margin || px>OriginX+ground.Margin ||
                py<ground.Top || py>ground.Bottom ||
                ground.Coast is RidgeCoast sea && !sea.Dry(px,py,Clearance,Clearance);
            for(int i=0;i<4;i++)
            {
                int dx=i==2?1:i==3?-1:0,dy=i==0?-1:i==1?1:0;
                int half=shop?RingHalf:dx==0?RidgeMap.PlantDepth/2:RidgeMap.PlantWidth/2;
                int reach=half+StandOff;
                int standX=x-dx*reach,standY=y-dy*reach;
                // The original travel graph contains a reserved industrial
                // strip. Only its terrain and public resources count here.
                if(Outside(standX,standY) || !ground.Visible(standX,standY,standX,standY)) continue;
                if(shop)
                {
                    int endX=x+dx*(OreDistance+TrayClearance),endY=y+dy*(OreDistance+TrayClearance);
                    if(Outside(endX,endY) || !ground.Visible(x+dx*reach,y+dy*reach,endX,endY)) continue;
                }
                return (dx,dy);
            }
            return (0,-1);
        }

        public static (int X,int Y) DoorAt(RidgeMap m,Side side,int x,int y,bool north=false)
        {
            var d=Axis(m,side,x,y);
            int half=side==Side.FarShore?RingHalf:d.X==0?RidgeMap.PlantDepth/2:RidgeMap.PlantWidth/2;
            int step=(north?1:-1)*(half+StandOff);
            return (x+d.X*step,y+d.Y*step);
        }

        public static (int X,int Y) OreAt(RidgeMap m,int x,int y)
        {
            var d=Axis(m,Side.FarShore,x,y);
            return (x+d.X*OreDistance,y+d.Y*OreDistance);
        }

        internal static RidgeSite Proposed(int seat,Side side,int x,int y,bool anchor)
        {
            if(side==Side.Custodians)
                return new RidgeSite(-7-seat,seat,Hull.Depot,x,y,RidgeMap.PlantWidth/2,RidgeMap.PlantDepth/2);
            int r=anchor?RingHalf:FoldedHalf;
            return new RidgeSite(WorksId(seat),seat,Hull.Depot,x,y,r,r);
        }

        internal static bool GroundFits(RidgeMap m,RidgeSite lot)
        {
            if(!m.Fits(lot)) return false;
            var grade=lot.Grade(m);
            return grade.High-grade.Low<=MaxRelief;
        }

        internal static bool Fits(RidgeMap m,RidgeSite lot,Side side,bool anchor)
        {
            int x=lot.X,y=lot.Y;
            if(!GroundFits(m,lot)) return false;
            if(side==Side.FarShore && !anchor) return true;
            var door=DoorAt(m,side,x,y);
            if(m.Blocked(door.X,door.Y)) return false;
            if(side!=Side.FarShore) return true;
            var receiver=DoorAt(m,side,x,y,true);
            var axis=Axis(m,side,x,y);
            int gap=OreDistance+TrayClearance;
            return !m.Blocked(x+axis.X*gap,y+axis.Y*gap) &&
                m.Clear(receiver.X,receiver.Y,x+axis.X*gap,y+axis.Y*gap);
        }

        private static string Space(DuelView v,int x,int y,bool anchor,int crew=0)
        {
            var lot=Proposed(v.Seat,v.Own,x,y,anchor);
            if(!Fits(v.Layout,lot,v.Own,anchor)) return "Choose level ground with room for access.";
            foreach(var u in v.Units)
                if(u.Id!=crew && u.Health>0 && RidgeStats.Mobile(u.Kind) && RidgeConvoy.Blocks(lot,u.Kind,u.X,u.Y))
                    return "Clear the footprint first.";
            foreach(var w in v.Wrecks)
                if(lot.Contains(w.X,w.Y)) return "Clear the wreck first.";
            return string.Empty;
        }

        public static string AnchorPreview(DuelView v,int x,int y)=>Space(v,x,y,true);
        public static string AnchorPreview(DuelView v)
        {
            var k=v.HomeWorks;
            if(!v.Layout.FreePlacement || v.Own!=Side.FarShore || k.Phase!=SitePhase.Cold)
                return "Stop the folded shop first.";
            return AnchorPreview(v,k.X,k.Y);
        }

        // Local advice consults only this seat's report. The worker rechecks
        // the actual site on arrival and the rig sweeps every travelled step.
        public static string Preview(DuelView v,int unit,int x,int y)
        {
            var k=v.HomeWorks;
            if(!v.Layout.FreePlacement || k.Health<=0 || k.Builder!=0) return "Works unavailable.";
            if(v.Own==Side.FarShore)
            {
                if(unit!=0 || k.Phase!=SitePhase.Cold && k.Phase!=SitePhase.Moving)
                    return "A folded shop is required.";
                if(k.X==x && k.Y==y) return "The shop is already here.";
                if(k.Phase==SitePhase.Moving && k.TargetX==x && k.TargetY==y) return "Already travelling here.";
                if((x<OriginX)!=(k.X<OriginX)) return "The shop is wider than the crossings.";
            }
            else
            {
                if(k.Phase!=SitePhase.Cold) return "An opening has already been chosen.";
                if(v.Stock<v.Config.WorksBuildPrice) return "More alloy needed.";
                bool crew=false,sponsor=false;
                foreach(var u in v.Units)
                {
                    if(u.Seat!=v.Seat || u.Health<=0 || u.BuildTicks!=0) continue;
                    if(RidgeStanding.Producer(u.Kind)) sponsor=true;
                    if(u.Id==unit && EmptyWorker(u.Kind,u.Cargo,u.Scrap,u.AmmoPack)) crew=true;
                }
                if(!crew) return "Choose an empty worker.";
                if(!sponsor) return "A completed base or depot is required.";
            }
            return Space(v,x,y,false,unit);
        }

        // A short candidate list for keyboard help and the opponent only.
        // Player coordinates never pass through this search or snap to a pad.
        public static bool TryDestination(DuelView v,int unit,bool preferPrime,out int x,out int y)
        {
            x=y=0;
            var m=v.Layout;
            if(!m.FreePlacement || v.HomeWorks.Phase!=SitePhase.Cold) return false;
            bool shop=v.Own==Side.FarShore;
            var start=v.HomeWorks.Point(m,v.Seat);
            long best=long.MaxValue;
            int bx=0,by=0;
            void Consider(int px,int py)
            {
                long dx=(long)start.X-px,dy=(long)start.Y-py,d=dx*dx+dy*dy;
                if(d>=best || Preview(v,unit,px,py).Length!=0 ||
                    shop && AnchorPreview(v,px,py).Length!=0) return;
                bx=px;by=py;best=d;
            }
            void Around(int cx,int cy,int radius)
            {
                for(int a=-1;a<=1;a++) for(int b=-1;b<=1;b++)
                    if(a!=0 || b!=0) Consider(cx+a*radius,cy+b*radius);
            }
            if(preferPrime && shop)
            {
                for(int i=SiteCount;i<m.DrySites;i++)
                {
                    var p=m.Site(i);
                    if(!IsRare(p.Type) && (p.X<OriginX)==(start.X<OriginX))
                        Around(p.X,p.Y,RingHalf+PadHalfX+2*Clearance);
                }
            }
            if(best==long.MaxValue)
            {
                int radius=shop?RidgeMap.RingDiameter:RidgeMap.CivicDepth+RidgeMap.PlantDepth;
                Around(start.X,start.Y,radius);
                Around(start.X,start.Y,2*radius);
            }
            x=bx;y=by;
            return best!=long.MaxValue;
        }
    }
}
