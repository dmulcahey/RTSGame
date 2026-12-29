#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public partial struct CampusReport
    {
        internal const int StandOff=Clearance+900;
        private const int OreDistance=30000;
        // Campus geometry occupies negative IDs, separate from all actors.
        private static int WorksId(int seat)=>-(seat+1);

        private static RidgeSite Part(int id,int seat,int x,int y,RidgeScaleSnapshot scale,RidgeSize size,int heading=0)=>
            new RidgeSite(id,seat,Hull.Depot,x,y,size.HalfX,size.HalfY,heading,scale);
        public RidgeSite Footprint(int seat,Side side)=>
            Part(WorksId(seat),seat,X,Y,Scale,Size(side),Heading);

        // A linked civic report's visible main hall identifies its public
        // companion. Neither the opponent's private pad nor its seat index
        // is a source of geography. A detached plant identifies no hall.
        public bool TryService(int seat,RidgeMap m,out RidgeSite site)
        {
            site=default;
            if(Independent || Phase==SitePhase.None || (uint)seat>=RidgeCapacity.Participants)return false;
            foreach(int pad in m.Homelands)
            {
                if(!m.TryCampusForHome(pad,2,out var hall) || hall!=(X,Y) ||
                   !m.TryCampusForHome(pad,3,out var p))continue;
                site=Part(-3-seat,seat,p.X,p.Y,m.Scale,m.Scale.Get("CU-Service"));
                return true;
            }
            return false;
        }

        public RidgeSite Service(int seat,RidgeMap m)=>TryService(seat,m,out var site) ? site :
            throw new InvalidOperationException("Unknown linked civic hall.");

        // Only a viewer with an authorized pad may resolve the reserved
        // cancellation footprint during independent construction.
        public static RidgeSite ServiceForHome(int seat,RidgeMap m,int pad)
        {
            var p=m.CampusForHome(pad,3);
            return Part(-3-seat,seat,p.X,p.Y,m.Scale,m.Scale.Get("CU-Service"));
        }

        public static RidgeSite Landed(int seat,RidgeMap m,int pad)
        {
            var p=m.CampusForHome(pad,2);
            return Part(-5-seat,seat,p.X,p.Y,m.Scale,m.Scale.Get("CU-District"));
        }

        // The public seam describes geology, not the opponent's active mines
        // or remaining stock. The works has one finite rack for its lifetime.
        public static bool PrimeAt(RidgeMap m,int x,int y)
        {
            int diameter=m.Scale.Get("FS-Anchored").Width;
            for(int i=m.FoundingSites;i<m.DrySites;i++)
            {
                if(!m.TrySite(i,out var seam)) continue;
                if(IsRare(seam.Type)) continue;
                long dx=(long)x-seam.X,dy=(long)y-seam.Y;
                if(Math.Abs(dx)>diameter || Math.Abs(dy)>diameter) continue;
                if(dx*dx+dy*dy<=(long)diameter*diameter) return true;
            }
            return false;
        }

        public static (int X,int Y) DoorAt(RidgeMap m,Side side,int x,int y,bool north=false,int heading=0)
        {
            var site=Proposed(0,side,x,y,true,heading,m.Scale);
            return site.ToWorld(0,(north?-1:1)*(site.LocalHalfY+StandOff));
        }

        public static (int X,int Y) OreAt(RidgeMap m,int x,int y,int heading=0) =>
            Proposed(0,Side.FarShore,x,y,true,heading,m.Scale).ToWorld(0,-OreDistance);

        internal static RidgeSite Proposed(int seat,Side side,int x,int y,bool anchor,int heading=0,
            RidgeScaleSnapshot? scale=null)
        {
            scale??=RidgeScale.Default;
            return Part(side==Side.Custodians?-7-seat:WorksId(seat),seat,x,y,scale,
                scale.Get(side==Side.Custodians?"CU-Plant":anchor?"FS-Anchored":"FS-Travelling"),heading);
        }

        private static string Space(RuleQuery v,int x,int y,bool anchor,int heading=0)
        {
            if(!DirectiveCodec.Bearing(heading) || !v.Layout.Contains(x,y)) return "Choose a point on the survey.";
            var lot=Proposed(v.Seat,v.Own,x,y,anchor,heading,v.Layout.Scale);
            var known=RidgeSiting.ForPlacement(v,lot);
            if(!known.Fits(lot))
                return "The works footprint needs supported, unobstructed ground.";
            if(!anchor && v.Own==Side.FarShore)
            {
                var shop=v.HomeWorks;
                if((shop.X!=x || shop.Y!=y) && Duel.ShopRoute(known,lot,shop.X,shop.Y)==null)
                    return "No known route fits the folded shop.";
            }
            // A paid construction order may wait for a body to move. A
            // folded rig tests collisions along its path, including the end.
            if(!anchor) return "";
            foreach(var u in v.Visible)
                if(u.Health>0 && RidgeStats.Mobile(u.Kind) &&
                    Duel.BlocksFoundation(lot,v.FactionOf(u.Seat),u.Kind,u.X,u.Y,u.Heading))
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
                if(k.X==x && k.Y==y && heading==k.Heading) return "The shop is already here.";
                if(k.Phase==SitePhase.Moving && k.TargetX==x && k.TargetY==y &&
                    heading==k.TargetHeading) return "Already travelling here.";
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
            return Space(v,x,y,false,heading);
        }

        // Keep the rig outside the public deposit and the worker's
        // loading lane. Both generation and navigation use this offset.
        internal static int SeamOffset(RidgeMap m,int type) =>
            m.Scale.Get("FS-Anchored").HalfX+m.Scale.DryOre(type).HalfX+2*Clearance;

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
            var start=v.HomeWorks.Point(m,v.Seat);
            long best=long.MaxValue;
            int bx=0,by=0;
            bool requireOre=preferPrime && shop;
            void Consider(int px,int py)
            {
                long dx=(long)start.X-px,dy=(long)start.Y-py,d=dx*dx+dy*dy;
                if(d>=best || Preview(v,unit,px,py).Length!=0) return;
                if(shop)
                {
                    if(requireOre && !PrimeAt(m,px,py) || Space(v,px,py,true).Length!=0) return;
                }
                bx=px;by=py;best=d;
            }
            void Around(int cx,int cy,int radius)
            {
                for(int a=-1;a<=1;a++) for(int b=-1;b<=1;b++)
                    if(a!=0 || b!=0) Consider(cx+a*radius,cy+b*radius);
            }
            if(preferPrime && shop)
            {
                for(int i=m.FoundingSites;i<m.DrySites;i++)
                {
                    if(!m.TrySite(i,out var p)) continue;
                    if(!IsRare(p.Type))
                        Around(p.X,p.Y,SeamOffset(m,p.Type));
                }
            }
            if(best==long.MaxValue && !requireOre)
            {
                int radius=shop ? m.Scale.Get("FS-Anchored").Width :
                    m.Scale.Get("CU-District").Depth+m.Scale.Get("CU-Plant").Depth;
                Around(start.X,start.Y,radius);
                Around(start.X,start.Y,2*radius);
                // A valid terrace may lie between the two sampled rings,
                // or within the first one. Resolve it at survey pitch.
                int pitch=RidgeMap.ReliefPitch;
                for(int delta=pitch;delta<radius && best==long.MaxValue;delta+=pitch)
                {
                    Around(start.X,start.Y,radius-delta);
                    Around(start.X,start.Y,radius+delta);
                }
            }
            x=bx;y=by;
            return best!=long.MaxValue;
        }
    }
}
