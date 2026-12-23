#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Compare against the largest physical hull, independently of the
        // routing radius. Include arbitrary heading changes at every corner.
        private static void CoastSweep(RidgeCoast sea,(int X,int Y) p,string label)
        {
            for(int i=0;i<16;i++)
            {
                double theta=Math.PI*i/8;
                double x=8500*Math.Cos(theta)-3750*Math.Sin(theta);
                double y=8500*Math.Sin(theta)+3750*Math.Cos(theta);
                int px=p.X+(int)Math.Round(x), py=p.Y+(int)Math.Round(y);
                Require(sea.Wet(px,py) && sea.Depth(px,py)>=900,label+" hull on shore or shoal");
            }
        }

        private static void CoastChannels(RidgeMap m,RidgeCoast sea)
        {
            // Two independently navigable east/west corridors, each wide
            // enough for two loaded turning envelopes abreast.
            foreach(int offset in new[]{69000,92000,192000,216000})
            {
                int y=sea.BaseY-offset, a=sea.Left+15500,b=sea.Right-15500;
                Require(sea.Clear(a,y,b,y) && m.Blocked(OriginX,y) &&
                    !m.Clear(a,y,b,y) && m.Visible(a,y,b,y),m.Code+" maritime lane blocked or walkable");
            }
            int west=OriginX-80000, east=OriginX+80000, mid=sea.BaseY-145000;
            Require(!sea.Clear(west,mid,east,mid) && !sea.Navigable(OriginX,mid),
                m.Code+" channel ignores island");
            int inlet=m.ShelfTop-20000;
            Require(sea.Wet(OriginX,inlet) && !sea.Navigable(OriginX,inlet) &&
                !sea.TryLanding(OriginX+10000,inlet,out _),m.Code+" vessel under old spans");
            bool landed=false;
            foreach(var edge in sea.Shores)
            {
                if(edge.Region!=2 || edge.DY!=-1 || edge.X>=OriginX || edge.X+edge.Length<=OriginX) continue;
                var p=edge.At(OriginX+3171-edge.X);
                Require(sea.TryLanding(p.X,p.Y,out var site),m.Code+" no island landing");
                var ship=site.LandingBerth; var foot=site.Landing;
                Require(ship.Y==p.Y-10250 && foot.Y==p.Y+1400 &&
                    sea.Navigable(ship.X,ship.Y) && !m.Blocked(foot.X,foot.Y) &&
                    m.FireLine(ship.X,ship.Y,foot.X,foot.Y) &&
                    sea.Route(west,mid,ship.X,ship.Y)!=null &&
                    m.Route(foot.X,foot.Y,OriginX-41000,m.ShelfTop-70000)==null,
                    m.Code+" failed amphibious transfer or walked to island");
                CoastSweep(sea,ship,m.Code);
                landed=true;
            }
            Require(landed,m.Code+" missing central island");
            foreach(bool northern in new[]{false,true})
            {
                // Shut one channel with a known obstruction. No order can
                // tunnel through its centre or through the other side's land.
                var blocks=new List<(int L,int T,int R,int B)> {
                    (OriginX-10000,northern?mid:sea.Top,OriginX+10000,northern?sea.ShelfTop:mid)
                };
                int start=northern?east:west, end=northern?west:east;
                var path=sea.Route(start,mid,end,mid,blocks);
                Require(path!=null && path.Count>1,m.Code+" no alternate");
                var p=(X:start,Y:mid);
                bool passed=false;
                foreach(var q in path!)
                {
                    Require(sea.Clear(p.X,p.Y,q.X,q.Y) && Battlefield.Clear(blocks.ToArray(),p.X,p.Y,q.X,q.Y),
                        m.Code+" unsafe detour");
                    if(northern?q.Y<mid:q.Y>mid) passed=true;
                    CoastSweep(sea,q,m.Code);
                    p=q;
                }
                Require(passed && p==(end,mid),m.Code+" wrong side of island");
                blocks.Add((OriginX-10000,sea.Top,OriginX+10000,sea.ShelfTop));
                Require(sea.Route(start,mid,end,mid,blocks)==null,m.Code+" sealed water crossed");
            }
        }

        private static void CoastBanks(RidgeMap m,RidgeCoast sea,int seat)
        {
            int side=seat==0?-1:1;
            int chosen=OriginX+side*40123;
            bool inner=false,outer=false,turned=false;
            var yard=m.ExitAt(Yard(seat),0);
            foreach(var edge in sea.Shores)
            {
                if(edge.Region!=seat) continue;
                bool direct=edge.DY<0 && edge.X<=chosen && edge.X+edge.Length>=chosen;
                bool beyond=edge.DY<0 && Math.Abs(edge.X+edge.Length/2-OriginX)>130000 && edge.Length>=35000;
                bool sideFace=edge.DX==-side && Math.Abs(edge.X-OriginX)<=74000;
                if(!direct && !beyond && !sideFace) continue;
                var p=edge.At(direct?chosen-edge.X:edge.Length/2+83);
                Require(sea.TryDock(p.X,p.Y,out var site) && site.X==p.X && site.Y==p.Y &&
                    site.DX==p.DX && site.DY==p.DY && sea.TryLanding(p.X,p.Y,out _),
                    m.Code+$" dock or landing {seat}/{p.X}/{p.Y}");
                var off=site.At(1);
                Require(!sea.TryDock(off.X,off.Y,out _) && sea.TryDock(off.X,off.Y,out var snap,1) &&
                    snap.X==p.X && snap.Y==p.Y,m.Code+" order changed a shore point");
                for(int lateral=-12000;lateral<=12000;lateral+=6000)
                {
                    var back=p.At(-9000,lateral);
                    var lip=p.At(0,lateral);
                    var mouth=p.At(21000,lateral);
                    Require(!sea.Wet(back.X,back.Y) && m.Grade(back.X,back.Y)==-3250 &&
                        m.Grade(lip.X,lip.Y)==-3250 && sea.Wet(mouth.X,mouth.Y) &&
                        m.Grade(mouth.X,mouth.Y)==-4000 && m.Blocked(mouth.X,mouth.Y),
                        m.Code+" inconsistent dock grade or extent");
                }
                var crew=p.Service; var berth=p.Berth; var exit=p.Exit;
                Require(!m.Blocked(crew.X,crew.Y) && !sea.Navigable(crew.X,crew.Y) &&
                    sea.Clear(berth.X,berth.Y,exit.X,exit.Y) && m.Blocked(berth.X,berth.Y) &&
                    sea.Route(berth.X,berth.Y,crew.X,crew.Y)==null,m.Code+" wrong contact surface");
                CoastSweep(sea,berth,m.Code);
                CoastSweep(sea,exit,m.Code);
                if(direct)
                {
                    var center=p.At(6000);
                    var dock=new RidgeSite(9001,seat,Hull.Dock,center.X,center.Y,12000,15000);
                    var live=m.WithSites(new[]{dock});
                    var left=p.At(10500,-14000); var right=p.At(10500,14000);
                    var dry=p.At(-4500);
                    Require(live.Blocked(dry.X,dry.Y) && !live.Blocked(crew.X,crew.Y) &&
                        live.Visible(p.X,p.Y,crew.X,crew.Y) && live.Visible(crew.X,crew.Y,p.X,p.Y) &&
                        live.FireLine(exit.X,exit.Y,berth.X,berth.Y) &&
                        live.FireLine(berth.X,berth.Y,exit.X,exit.Y) &&
                        live.FireLine(crew.X,crew.Y,berth.X,berth.Y) &&
                        m.Visible(left.X,left.Y,right.X,right.Y) &&
                        !live.Visible(left.X,left.Y,right.X,right.Y),
                        m.Code+" dock anchor, moored vessel or intervening dock");
                }
                if(direct || beyond)
                    Require(m.Route(yard.X,yard.Y,crew.X,crew.Y)!=null &&
                        m.Route(crew.X,crew.Y,yard.X,yard.Y)!=null,m.Code+" inland connection");
                inner|=direct; outer|=beyond; turned|=sideFace;
            }
            Require(inner && outer && turned,m.Code+" missing independent beaches or side approach");
            for(int i=seat;i<sea.Seams.Length;i+=2)
            {
                var seam=sea.Seams[i];
                Require(sea.Dry(seam.X,seam.Y,3000,1500) && m.Grade(seam.X,seam.Y)==-3250,
                    m.Code+" wet resource");
            }
            for(int i=seat;i<sea.Shoals.Length;i+=2)
            {
                var patch=sea.Shoals[i];
                Require(sea.Navigable(patch.X,patch.Y) && m.Blocked(patch.X,patch.Y) &&
                    sea.Route(patch.X,patch.Y,OriginX,sea.BaseY-80000)!=null,m.Code+" stranded shoal");
            }
        }

        // Independent closed-box oracle. A one-millimetre strip along a
        // rock, a last-cell corner or an island between two wet points can
        // change both sight and travel without moving the camera.
        private static void ShoreIndexChecks(RidgeCoast sea,RidgeCoast? prior=null)
        {
            // Static survey only. Compare every closed tile directly with the
            // original geometry, including the partial last row and column.
            int pitch=1<<RidgeCoast.ShoreShift;
            bool Valid(ReadOnlySpan<(int L,int T,int R,int B)> boxes,ReadOnlySpan<int> offsets,ReadOnlySpan<int> ids)
            {
                int cell=0,next=0;
                for(int y=sea.Top;y<=sea.Bottom;y+=pitch)
                for(int x=sea.Left;x<=sea.Right;x+=pitch)
                {
                    if(cell>=offsets.Length || offsets[cell++]!=next) return false;
                    int r=Math.Min(sea.Right,x+pitch-1),b=Math.Min(sea.Bottom,y+pitch-1);
                    for(int i=0;i<boxes.Length;i++)
                    {
                        var p=boxes[i];
                        if(p.L<=r && p.R>=x && p.T<=b && p.B>=y &&
                            (next>=ids.Length || ids[next++]!=i)) return false;
                    }
                }
                return offsets.Length==cell+1 && offsets[cell]==next && next==ids.Length;
            }
            void Check(RidgeCoast.ShoreIndex index,ReadOnlySpan<(int L,int T,int R,int B)> boxes)
            {
                Require(Valid(boxes,index.Offsets,index.Ids),"Wrong shore ranges or source order");
                Require(!index.Contains(sea.Left-1,sea.Top) && !index.Contains(sea.Right+1,sea.Bottom) &&
                    !index.Contains(sea.Left,sea.Top-1) && !index.Contains(sea.Right,sea.Bottom+1) &&
                    !index.Contains(int.MinValue,int.MaxValue),"Point outside the chart entered a shore tile");
                bool last=false;
                foreach(var box in boxes)
                    if(box.L<=sea.Right && box.R>=sea.Right && box.T<=sea.Bottom && box.B>=sea.Bottom)
                        last=true;
                Require(index.Contains(sea.Right,sea.Bottom)==last,"Wrong final shore cell");
                var bad=index.Offsets.ToArray();
                bad[1]++;
                Require(!Valid(boxes,bad,index.Ids),"Accepted a shifted range");
                Require(!Valid(boxes,index.Offsets.Slice(0,bad.Length-1),index.Ids),"Accepted a missing terminal");
                var seen=new bool[boxes.Length];
                int visits=0;
                foreach(int id in new RidgeCoast.ShoreIndex.Candidates(index,sea.Left,sea.Top,sea.Right,sea.Bottom))
                {
                    Require(!seen[id],"Repeated a multi-cell shore feature");
                    seen[id]=true;
                    visits++;
                }
                Require(visits==boxes.Length,"Incomplete shore scan");
                visits=0;
                for(int y=sea.Top;y<=sea.Bottom;y+=pitch)
                for(int x=sea.Left;x<=sea.Right;x+=pitch)
                    foreach(int id in new RidgeCoast.ShoreIndex.Candidates(index,x,y,x,y))
                        Require(index.Ids[visits++]==id,"Wrong shore tile candidates");
                Require(visits==index.Ids.Length && visits<(index.Offsets.Length-1)*boxes.Length,
                    "Shore queries did not limit candidate work");
            }
            Check(sea.LandIndex,sea.Land);
            Check(sea.WaterIndex,sea.WaterBoxes);
            if(prior!=null)
                Require(!Valid(sea.WaterBoxes,prior.WaterIndex.Offsets,prior.WaterIndex.Ids),
                    "Accepted the previous survey's water ranges");

            void Dry(int x,int y,int hx,int hy)
            {
                long l=(long)x-hx,r=(long)x+hx,t=(long)y-hy,b=(long)y+hy;
                bool dry=hx>=0 && hy>=0 && l>=sea.Left && r<=sea.Right && t>=sea.Top && b<=MaxY;
                foreach(var w in sea.WaterBoxes)
                    if(l<=w.R && r>=w.L && t<=w.B && b>=w.T) { dry=false; break; }
                Require(sea.Dry(x,y,hx,hy)==dry,"Closed water test or inland bound changed");
            }
            bool Overlap(int x,int y,int angle)
            {
                var site=new RidgeSite(0,0,Hull.Dock,x,y,Clearance,Clearance/2,angle,true);
                bool hit=false;
                foreach(var w in sea.WaterBoxes)
                    if(site.OverlapsBox(w.L,w.T,w.R,w.B)) { hit=true; break; }
                Require(sea.OverlapsWater(site)==hit,"Rotated water contact changed");
                return hit;
            }
            Dry(sea.Right,MaxY,0,0);
            Dry(sea.Right,MaxY+1,0,0);
            Dry(OriginX,sea.Bottom,Clearance,Clearance);
            Dry(OriginX,sea.Bottom,-1,0);
            Dry(int.MinValue,0,int.MaxValue,0);
            bool touch=false;
            foreach(var w in sea.WaterBoxes)
            {
                int x=(w.L+w.R)/2,y=(w.T+w.B)/2;
                if(!touch && w.T==sea.Top && w.B>w.T && w.R-w.L>4*Clearance)
                {
                    int edge=w.T-Clearance/2;
                    int rotated=w.T-new RidgeSite(0,0,Hull.Dock,x,y,Clearance,Clearance/2,450,true).HalfY;
                    touch=!Overlap(x,edge,0) && Overlap(x,edge+1,0) && !sea.Dry(x,w.T,0,0) &&
                        !Overlap(x,rotated,450) && Overlap(x,rotated+1,450);
                }
                for(int d=-1;d<=1;d++)
                {
                    Dry(w.L+d,y,0,0); Dry(w.R+d,y,0,0);
                    Dry(x,w.T+d,0,0); Dry(x,w.B+d,0,0);
                    Dry(w.L-Clearance+d,y,Clearance,Clearance);
                    Overlap(w.R+Clearance+d,y,0);
                    Overlap(x,w.B+Clearance+d,450);
                    Overlap(w.L+d,w.T+d,1327);
                }
            }
            Require(touch,"Expected touching and one millimetre of overlap at the chart edge");
            bool Open(int l,int t,int r,int b)
            {
                if(l<sea.Left || t<sea.Top || r>sea.Right || b>sea.Bottom) return false;
                foreach(var land in sea.Land)
                    if(land.L<=r && land.R>=l && land.T<=b && land.B>=t) return false;
                return true;
            }
            void Point(int x,int y)
            {
                bool wet=Open(x,y,x,y);
                Require(sea.Wet(x,y)==wet && sea.OpenWater(x,y,x,y)==wet,"Shore point missed a closed edge");
                int d=RidgeCoast.SoundingRange;
                foreach(var p in sea.Land)
                    d=Math.Min(d,Math.Max(Math.Max(p.L-x,x-p.R),Math.Max(p.T-y,y-p.B)));
                Require(sea.Depth(x,y)==(wet ? RidgeCoast.Sounding(d) : 0),"Shore sounding missed a feature");
            }
            void Line(int l,int t,int r,int b)
            {
                Require(sea.OpenWater(l,t,r,b)==Open(l,t,r,b),"Shore interval crossed a headland");
            }
            Point(sea.Left,sea.Top);
            Point(sea.Right,sea.Bottom);
            Point(sea.Right+1,sea.Bottom);
            Line(sea.Left-1,sea.Top,sea.Right,sea.Bottom);
            Line(sea.Left,sea.Top,sea.Right,sea.Top);
            foreach(var land in sea.Land)
            {
                int x=(land.L+land.R)/2,y=(land.T+land.B)/2;
                for(int d=-1;d<=1;d++)
                {
                    Point(land.L+d,y); Point(land.R+d,y);
                    Point(x,land.T+d); Point(x,land.B+d);
                    Point(land.R+d,land.B+d);
                    Line(sea.Left,land.T+d,sea.Right,land.T+d);
                    Line(land.R+d,sea.Top,land.R+d,sea.Bottom);
                }
                Line(land.L-1,y,land.R+1,y);
                Line(x,land.T-1,x,land.B+1);
            }
            foreach(var p in sea.Shoals) Require(sea.OpenWater(p.X,p.Y,p.X,p.Y),"Missing open water");
        }

        public static void CoastChecks()
        {
            var seeds=new[]{68231,615,972,25619}.AsEnumerable();
            if(Environment.GetEnvironmentVariable("CROSSING_COAST_SWEEP")=="1")
                seeds=seeds.Concat(Enumerable.Range(0,64));
            int profiles=0,minArea=int.MaxValue,maxArea=0;
            var fronts=new HashSet<(int,int)>();
            foreach(int seed in seeds)
            foreach(bool compact in new[]{false,true})
            {
                var origin=RidgeMap.Generate(seed,compact).WithFrontier(true,true);
                var old=origin.WithWilds();
                var both=old.WithCoast();
                foreach(var shape in new[]{both,both.WithFlanks(),both.WithBights()})
                    ShoreIndexChecks(shape.Coast!,shape==both ? null : both.Coast);
                Require(old.BoardVersion==10 && old.Coast==null && origin.Coast==null &&
                    origin.WithCoast().Blueprint()==both.Blueprint() &&
                    old.Code!=both.Code && both.WithCoast()==both,"coast version drift");
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var previous=old.WithFrontier(expanded,rich);
                    var m=both.WithFrontier(expanded,rich);
                    var sea=m.Coast??throw new InvalidOperationException("missing coastline");
                    Require(m.BoardVersion==11 && m.FeederWoods && m.Wilds && m.Coastal &&
                        m.Top==previous.Top-348000 && m.ShelfTop==previous.Top &&
                        m.Height==(expanded?710:626) && m.Grove(0,1)==previous.Grove(0,1) &&
                        m.Blueprint()==previous.WithCoast().Blueprint() &&
                        m.Agreement(RidgeConfig.Default)!=previous.Agreement(RidgeConfig.Default),
                        m.Code+" coastal identity");
                    Require(RidgeMap.TryBlueprint(m.Blueprint(),out var copy) && copy.Code==m.Code &&
                        copy.Blueprint()==m.Blueprint() && copy.Coast is RidgeCoast saved &&
                        saved.Islands.SequenceEqual(sea.Islands) && saved.Rocks.SequenceEqual(sea.Rocks) &&
                        saved.Shoals.SequenceEqual(sea.Shoals) && saved.Seams.SequenceEqual(sea.Seams),
                        m.Code+" changed shore on reopen");
                    if(expanded && rich) ShoreIndexChecks(copy.Coast!);
                    Require(!RidgeMap.TryBlueprint("10"+m.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint("11"+previous.Blueprint().Substring(2),out _) &&
                        !RidgeMap.TryBlueprint("12"+m.Blueprint().Substring(2),out _) &&
                        ReferenceEquals(m.WithPassages(0).Coast,sea),
                        m.Code+" cross-version identity or private terrain drift");
                    CoastChannels(m,sea);
                    for(int seat=0;seat<2;seat++) CoastBanks(m,sea,seat);
                    int area=0;
                    for(int x=sea.Left+2000;x<sea.Right;x+=4000)
                        for(int y=sea.Top+2000;y<sea.BaseY;y+=4000)
                            if(sea.Navigable(x,y)) area+=16;
                    Require(area>=54000,m.Code+" too little navigable water");
                    minArea=Math.Min(minArea,area);maxArea=Math.Max(maxArea,area);
                    fronts.Add((sea.Shores[0].Length,sea.Shores[0].Y-sea.ShelfTop));
                    profiles++;
                }
            }
            Require(fronts.Count>=3,"coast repeated");
            Console.WriteLine($"PASS coast v11 {profiles} profiles, {fronts.Count} outer contours, "+
                $"4m lattice {minArea}–{maxArea} navigable m2, both banks, two channels and turning clearance");
        }
    }
}
