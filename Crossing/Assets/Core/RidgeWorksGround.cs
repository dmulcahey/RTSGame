#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public partial struct CampusReport
    {
        internal const int StandOff=Clearance+900;
        private const int OreDistance=30000, TrayClearance=3000;
        private const int FoldedHalf=RidgeMap.FoldedDiameter/2, RingHalf=RidgeMap.RingDiameter/2;
        // The rigid apron on both industrial kits has a 180 mm kerb.
        public const int MaxRelief=180;
        // Campus geometry occupies negative IDs, separate from all actors.
        private static int WorksId(int seat)=>-(seat+1);

        private static RidgeSite Part(int id,int seat,int x,int y,RidgeScaleSnapshot scale,RidgeSize size,int heading=0)=>
            new RidgeSite(id,seat,Hull.Depot,x,y,size.HalfX,size.HalfY,heading,true,scale);
        public RidgeSite Footprint(int seat,Side side)=>WorldScale ?
            Part(WorksId(seat),seat,X,Y,Scale,Size(side),Heading) :
            new RidgeSite(WorksId(seat),seat,Hull.Depot,X,Y,Width(side)/2,Depth(side)/2);

        public static RidgeSite Service(int seat,RidgeMap m)
        {
            var p=m.Campus(seat,3);
            if(m.WorldScale) return Part(-3-seat,seat,p.X,p.Y,m.Scale,m.Scale.Get("CU-Service"));
            return new RidgeSite(-3-seat,seat,Hull.Depot,p.X,p.Y,RidgeMap.DepotWidth/2,RidgeMap.DepotDepth/2);
        }

        // Keep the landed hall available for cancellation until the paid
        // independent plant has completed its first commissioning.
        public static RidgeSite Landed(int seat,RidgeMap m)
        {
            var p=m.Campus(seat,2);
            if(m.WorldScale) return Part(-5-seat,seat,p.X,p.Y,m.Scale,m.Scale.Get("CU-District"));
            return new RidgeSite(-5-seat,seat,Hull.Depot,p.X,p.Y,RidgeMap.CivicWidth/2,RidgeMap.CivicDepth/2);
        }

        // The public seam describes geology, not the opponent's active mines
        // or remaining stock. The works has one finite rack for its lifetime.
        public static bool PrimeAt(RidgeMap m,int x,int y)
        {
            int diameter=m.WorldScale ? m.Scale.Get("FS-Anchored").Width : RidgeMap.RingDiameter;
            for(int i=SiteCount;i<m.DrySites;i++)
            {
                var seam=m.Site(i);
                if(IsRare(seam.Type)) continue;
                long dx=(long)x-seam.X,dy=(long)y-seam.Y;
                if(Math.Abs(dx)>diameter || Math.Abs(dy)>diameter) continue;
                if(dx*dx+dy*dy<=(long)diameter*diameter) return true;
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

        public static (int X,int Y) DoorAt(RidgeMap m,Side side,int x,int y,bool north=false,int heading=0)
        {
            if(m.WorldScale)
            {
                var site=Proposed(0,side,x,y,true,true,heading,m.Scale);
                return site.ToWorld(0,(north?-1:1)*(site.LocalHalfY+StandOff));
            }
            var d=Axis(m,side,x,y);
            int half=side==Side.FarShore?RingHalf:d.X==0?RidgeMap.PlantDepth/2:RidgeMap.PlantWidth/2;
            int step=(north?1:-1)*(half+StandOff);
            return (x+d.X*step,y+d.Y*step);
        }

        public static (int X,int Y) OreAt(RidgeMap m,int x,int y,int heading=0)
        {
            if(m.WorldScale)
                return Proposed(0,Side.FarShore,x,y,true,true,heading,m.Scale).ToWorld(0,-OreDistance);
            var d=Axis(m,Side.FarShore,x,y);
            return (x+d.X*OreDistance,y+d.Y*OreDistance);
        }

        internal static RidgeSite Proposed(int seat,Side side,int x,int y,bool anchor,bool worldScale=false,int heading=0,
            RidgeScaleSnapshot? scale=null)
        {
            scale??=RidgeScale.Default;
            if(worldScale)
                return Part(side==Side.Custodians?-7-seat:WorksId(seat),seat,x,y,scale,
                    scale.Get(side==Side.Custodians?"CU-Plant":anchor?"FS-Anchored":"FS-Travelling"),heading);
            if(side==Side.Custodians)
                return new RidgeSite(-7-seat,seat,Hull.Depot,x,y,RidgeMap.PlantWidth/2,RidgeMap.PlantDepth/2);
            int r=anchor?RingHalf:FoldedHalf;
            return new RidgeSite(WorksId(seat),seat,Hull.Depot,x,y,r,r);
        }

        internal static bool GroundFits(RidgeMap m,RidgeSite lot)
        {
            if(!m.Fits(lot)) return false;
            if(m.WorldScale) return true;
            var grade=lot.Grade(m);
            return grade.High-grade.Low<=MaxRelief;
        }

        internal static bool Fits(RidgeMap m,RidgeSite lot,Side side,bool anchor)
        {
            int x=lot.X,y=lot.Y;
            if(!GroundFits(m,lot)) return false;
            if(m.WorldScale) return true;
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

        private static string Space(RuleQuery v,int x,int y,bool anchor,int crew=0,int heading=0)
        {
            if(!DirectiveCodec.Bearing(heading) || !v.Layout.Contains(x,y)) return "Choose a point on the survey.";
            var lot=Proposed(v.Seat,v.Own,x,y,anchor,v.Layout.WorldScale,heading,v.Layout.Scale);
            if(!Fits(RidgeSiting.ForPlacement(v,lot),lot,v.Own,anchor)) return v.Layout.WorldScale ?
                "The works footprint needs supported, unobstructed ground." : "Choose level ground with room for access.";
            // A paid construction order may wait for a body to move. A
            // folded rig tests collisions along its path, including the end.
            if(v.Layout.WorldScale && !anchor) return "";
            foreach(var u in v.Visible)
                if(u.Id!=crew && u.Health>0 && RidgeStats.Mobile(u.Kind) &&
                    (lot.WorldScale ? Duel.BlocksFoundation(v.Layout,lot,v.FactionOf(u.Seat),u.Kind,u.X,u.Y,u.Heading) :
                        RidgeConvoy.Blocks(lot,u.Kind,u.X,u.Y)))
                    return "Clear the footprint first.";
            foreach(var w in v.Wrecks)
                if(lot.Contains(w.X,w.Y)) return "Clear the wreck first.";
            return string.Empty;
        }

        public static string AnchorPreview(DuelView v,int x,int y,int heading=0)=>Space(new RuleQuery(v),x,y,true,heading:heading);
        public static string AnchorPreview(DuelView v)
        {
            var k=v.HomeWorks;
            if(!v.Layout.FreePlacement || v.Own!=Side.FarShore || k.Phase!=SitePhase.Cold)
                return "Stop the folded shop first.";
            return AnchorPreview(v,k.X,k.Y,k.Heading);
        }

        // Local advice consults only this seat's report. The worker rechecks
        // the actual site on arrival and the rig sweeps every travelled step.
        public static string Preview(DuelView v,int unit,int x,int y,int heading=0) =>
            Preview(new RuleQuery(v),unit,x,y,heading);

        internal static string Preview(RuleQuery v,int unit,int x,int y,int heading=0)
        {
            var k=v.HomeWorks;
            if(!v.Layout.FreePlacement || k.Health<=0 || k.Builder!=0) return "Works unavailable.";
            if(v.Own==Side.FarShore)
            {
                if(unit!=0 || k.Phase!=SitePhase.Cold && k.Phase!=SitePhase.Moving)
                    return "A folded shop is required.";
                if(k.X==x && k.Y==y && (!v.Layout.WorldScale || heading==k.Heading)) return "The shop is already here.";
                if(k.Phase==SitePhase.Moving && k.TargetX==x && k.TargetY==y &&
                    (!v.Layout.WorldScale || heading==k.TargetHeading)) return "Already travelling here.";
                if((x<OriginX)!=(k.X<OriginX) && !CanCross(v.Layout,heading)) return "The shop is wider than the crossings.";
            }
            else
            {
                if(k.Phase!=SitePhase.Cold) return "An opening has already been chosen.";
                if(v.Stock<v.Config.WorksBuildPrice) return "More alloy needed.";
                bool crew=false,sponsor=false;
                foreach(var u in v.OwnContacts)
                {
                    if(u.Seat!=v.Seat || u.Health<=0 || u.BuildTicks!=0) continue;
                    if(RidgeStanding.Producer(u.Kind)) sponsor=true;
                    if(u.Id==unit && EmptyWorker(u.Kind,u.Cargo,u.Scrap,u.AmmoPack)) crew=true;
                }
                if(!crew) return "Choose an empty worker.";
                if(!sponsor) return "A completed base or depot is required.";
            }
            return Space(v,x,y,false,unit,heading);
        }

        internal static bool CanCross(RidgeMap map,int heading)
        {
            if(!map.WorldScale || !DirectiveCodec.Bearing(heading)) return false;
            var body=Proposed(0,Side.FarShore,0,0,false,true,heading,map.Scale);
            for(int i=0;i<map.SpanCount;i++)
                if(map.Open(i) && map.LaneClearance(i)>=body.HalfY) return true;
            return false;
        }

        // A short candidate list for keyboard help and the opponent only.
        // Player coordinates never pass through this search or snap to a pad.
        public static bool TryDestination(DuelView v,int unit,bool preferPrime,out int x,out int y) =>
            TryDestination(new RuleQuery(v),unit,preferPrime,out x,out y);

        internal static bool TryDestination(RuleQuery v,int unit,bool preferPrime,out int x,out int y)
        {
            x=y=0;
            var m=v.Layout;
            if(!m.FreePlacement || v.HomeWorks.Phase!=SitePhase.Cold) return false;
            bool shop=v.Own==Side.FarShore;
            var start=v.HomeWorks.Point(m,v.BankOf(v.Seat));
            long best=long.MaxValue;
            int bx=0,by=0;
            void Consider(int px,int py)
            {
                long dx=(long)start.X-px,dy=(long)start.Y-py,d=dx*dx+dy*dy;
                if(d>=best || Preview(v,unit,px,py).Length!=0 ||
                    shop && Space(v,px,py,true).Length!=0) return;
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
                        Around(p.X,p.Y,(m.WorldScale ? m.Scale.Get("FS-Anchored").HalfX+
                            m.Scale.DryOre(p.Type).HalfX : RingHalf+PadHalfX)+2*Clearance);
                }
            }
            if(best==long.MaxValue)
            {
                int radius=m.WorldScale ? shop ? m.Scale.Get("FS-Anchored").Width :
                    m.Scale.Get("CU-District").Depth+m.Scale.Get("CU-Plant").Depth :
                    shop ? RidgeMap.RingDiameter : RidgeMap.CivicDepth+RidgeMap.PlantDepth;
                Around(start.X,start.Y,radius);
                Around(start.X,start.Y,2*radius);
            }
            x=bx;y=by;
            return best!=long.MaxValue;
        }
    }
}
