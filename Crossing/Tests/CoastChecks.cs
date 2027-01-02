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
                Require(sea.Wet(px,py) && sea.Depth(px,py)>=RidgeCoast.Draft,label+" hull on shore or shoal");
            }
        }

        // Find a real section through an offshore island. Require turning
        // space on both sides without assuming its position or orientation.
        internal static (int West,int East,int Mid,int Axis) IslandSection(RidgeCoast sea)
        {
            int turn=sea.Marine.StandOff;
            foreach(var row in sea.Islands.ToArray().OrderByDescending(r=>(long)(r.R-r.L)*(r.B-r.T)))
            {
                int axis=(row.L+row.R)/2,mid=(row.T+row.B)/2;
                int west=row.L-turn-1,east=row.R+turn+1;
                while(west>sea.Left+turn && !sea.Navigable(west,mid)) west-=RidgeMap.ReliefPitch;
                while(east<sea.Right-turn && !sea.Navigable(east,mid)) east+=RidgeMap.ReliefPitch;
                if(west<=sea.Left+turn || east>=sea.Right-turn) continue;
                Require(sea.Island(axis,mid) && !sea.Navigable(axis,mid) &&
                    !sea.Clear(west,mid,east,mid),"A vessel crossed the solid centre of an island");
                return (west,east,mid,axis);
            }
            throw new InvalidOperationException("No offshore island with two navigable approaches");
        }

        private static void CoastChannels(RidgeMap m,RidgeCoast sea)
        {
            var (west,east,mid,axis)=IslandSection(sea);
            foreach(int x in new[]{west,east})
            {
                Require(m.Blocked(x,mid) && !m.Clear(x,mid,x,mid) && sea.Clear(x,mid,x,mid),
                    m.Code+" navigable sea also admitted land travel");
                CoastSweep(sea,(x,mid),m.Code);
            }
            Require(!sea.Navigable(OriginX,m.MainY) && !sea.TryLanding(OriginX,m.MainY,out _),
                m.Code+" vessel on the inland survey");
            foreach(bool northern in new[]{false,true})
            {
                // Close one side of the island. A detour must pass through
                // the remaining gap without tunnelling through either wall.
                var blocks=new List<(int L,int T,int R,int B)> {
                    (axis,northern?mid:sea.Top,axis,northern?sea.Bottom:mid)
                };
                int start=northern?east:west, end=northern?west:east;
                var path=sea.Route(start,mid,end,mid,blocks);
                Require(path!=null && path.Count>1,m.Code+" no alternate island channel");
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
                blocks.Add((axis,sea.Top,axis,sea.Bottom));
                Require(sea.Route(start,mid,end,mid,blocks)==null,m.Code+" sealed water crossed");
            }
        }

        // A working dock can have its centre stand blocked by timber.
        // Check the centre independently whenever usable, and require
        // real worker clearance even at an alternate face.
        private static IEnumerable<(int X,int Y)> DockStations(RidgeMap map,ShoreSite p,RidgeSite lot)
        {
            var center=p.Service;
            bool clear=!map.Blocked(center.X,center.Y) && map.Visible(center.X,center.Y,p.X,p.Y) &&
                RidgeConvoy.Fits(map,Hull.Worker,center.X,center.Y);
            foreach(var q in RidgeSiting.WorkFaces(map,lot))
            {
                if(!RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y)) continue;
                Require(!clear || q==center,map.Code+" clear central dock stand omitted");
                clear=false;
                yield return q;
            }
            Require(!clear,map.Code+" no central work face on clear dock");
        }

        private static void CoastGeometry(RidgeMap m,RidgeCoast sea,int section)
        {
            // Exercise actual usable anchors, including the normal, offset,
            // service stand and turning clearance on the deployed chart.
            bool landed=false,docked=false;
            const int seat=0; // Bare geometry. OccupiedPort checks each actual owner.
            foreach(var p in sea.Beaches(OriginX,sea.ShelfTop,false)
                .Concat(sea.Beaches(OriginX,sea.ShelfTop,true)).Where(p=>p.Region==section))
            {
                if(landed && docked) break;
                if(!landed && RidgeFleet.TryLanding(m,p.X,p.Y,out var beach))
                {
                    var ship=beach.LandingBerth;
                    var foot=beach.Landing;
                    Require(sea.Navigable(ship.X,ship.Y) && !m.Blocked(foot.X,foot.Y) &&
                        ship==p.At(m.Marine.FerryDistance) && foot==p.At(-beach.Step) &&
                        RidgeFleet.TryRamp(m,ship.X,ship.Y,out var ramp) && ramp.Landing==foot &&
                        m.FireLine(ship.X,ship.Y,foot.X,foot.Y),m.Code+" failed amphibious transfer");
                    CoastSweep(sea,ship,m.Code);
                    landed=true;
                }
                if(docked || !sea.TryDock(p.X,p.Y,out var site) || !RidgeFleet.CanLaunch(m,site,seat)) continue;
                var dock=RidgeSiting.Site(m,9001,seat,Hull.Dock,site.X,site.Y,site.Heading);
                if(!m.Fits(dock)) continue;
                var stands=DockStations(m,site,dock).Take(1).ToArray();
                if(stands.Length==0) continue;
                var off=site.At(1);
                int reach=(int)Math.Ceiling(Math.Sqrt((off.X-p.X)*(off.X-p.X)+(off.Y-p.Y)*(off.Y-p.Y)));
                Require(site.X==p.X && site.Y==p.Y && site.DX==p.DX && site.DY==p.DY &&
                    !sea.TryDock(off.X,off.Y,out _) && sea.TryDock(off.X,off.Y,out var snap,reach) &&
                    sea.TryDock(snap.X,snap.Y,out var exact,heading:snap.Heading) && snap.Service==exact.Service,m.Code+" dock changed a shore point");
                var crew=stands[0]; var berth=site.Berth; var exit=site.Exit;
                Require(!m.Blocked(crew.X,crew.Y) && !sea.Wet(crew.X,crew.Y) &&
                    sea.Clear(berth.X,berth.Y,exit.X,exit.Y) && m.Blocked(berth.X,berth.Y) &&
                    m.Grade(berth.X,berth.Y)==RidgeCoast.Water &&
                    sea.Route(berth.X,berth.Y,crew.X,crew.Y)==null,m.Code+" wrong contact surface");
                CoastSweep(sea,berth,m.Code);
                CoastSweep(sea,exit,m.Code);
                var pier=site.Pier;
                var live=m.WithSites(new[]{dock});
                var left=site.At(pier.BerthDistance,-pier.DockHalf-Clearance);
                var right=site.At(pier.BerthDistance,pier.DockHalf+Clearance);
                var dry=site.At(-pier.DryLength/2);
                Require(live.Blocked(dry.X,dry.Y) && !live.Blocked(crew.X,crew.Y) &&
                    live.Visible(p.X,p.Y,crew.X,crew.Y) && live.Visible(crew.X,crew.Y,p.X,p.Y) &&
                    live.FireLine(exit.X,exit.Y,berth.X,berth.Y) &&
                    live.FireLine(berth.X,berth.Y,exit.X,exit.Y) &&
                    m.Visible(left.X,left.Y,right.X,right.Y) && !live.Visible(left.X,left.Y,right.X,right.Y),
                    m.Code+" dock anchor, moored vessel or intervening dock");
                docked=true;
            }
            Require(landed && docked,$"{m.Code} shore {section} landing={landed} dock={docked}");
        }

        // One-to-one chart binding, independent of survey order and seating.
        private static void CoastalDeposits(RidgeMap m,RidgeCoast sea)
        {
            var seams=sea.Seams.ToArray().ToHashSet();
            var shoals=sea.Shoals.ToArray().ToHashSet();
            Require(seams.Count==sea.Seams.Length && shoals.Count==sea.Shoals.Length,m.Code+" duplicate deposits");
            for(int id=0;id<m.SiteTotal;id++)
            {
                if(!m.CoastNode(id))continue;
                var p=m.Site(id);
                if(m.WetNode(id))
                {
                    Require(shoals.Remove((p.X,p.Y)) && sea.Navigable(p.X,p.Y) &&
                        sea.Depth(p.X,p.Y)>=RidgeCoast.Draft && m.Blocked(p.X,p.Y),m.Code+" stranded shoal");
                    continue;
                }
                var size=m.Scale.DryOre(p.Type);
                Require(seams.Remove((p.X,p.Y)) && sea.Dry(p.X,p.Y,size.HalfX,size.HalfY) &&
                    m.Grade(p.X,p.Y)>RidgeCoast.Water,m.Code+" wet or unbound coastal resource");
            }
            Require(seams.Count==0 && shoals.Count==0,m.Code+" unbound coastal deposits");
        }

        // Independent closed-box oracle. A one-millimetre strip along a
        // rock, a last-cell corner or an island between two wet points can
        // change both sight and travel without moving the camera.
        private static void ShoreIndexChecks(RidgeCoast sea,RidgeCoast? prior=null)
        {
            // Static survey only. Compare every closed tile directly with the
            // original geometry, including the partial last row and column.
            int pitch=1<<RidgeTileRanges.Shift;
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
            void Check(RidgeTileRanges index,ReadOnlySpan<(int L,int T,int R,int B)> boxes)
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
                foreach(int id in new RidgeTileRanges.Candidates(index,sea.Left,sea.Top,sea.Right,sea.Bottom))
                {
                    Require(!seen[id],"Repeated a multi-cell shore feature");
                    seen[id]=true;
                    visits++;
                }
                Require(visits==boxes.Length,"Incomplete shore scan");
                visits=0;
                for(int y=sea.Top;y<=sea.Bottom;y+=pitch)
                for(int x=sea.Left;x<=sea.Right;x+=pitch)
                    foreach(int id in new RidgeTileRanges.Candidates(index,x,y,x,y))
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
                bool dry=hx>=0 && hy>=0 && l>=sea.Left && r<=sea.Right && t>=sea.Top && b<=sea.Bottom;
                foreach(var w in sea.WaterBoxes)
                    if(l<=w.R && r>=w.L && t<=w.B && b>=w.T) { dry=false; break; }
                if(dry)
                    foreach(var cut in sea.Cuts)
                        if(cut.Meets((int)l,(int)t,(int)r,(int)b,false)) { dry=false; break; }
                Require(sea.Dry(x,y,hx,hy)==dry,"Closed water test or inland bound changed");
            }
            bool Overlap(int x,int y,int angle)
            {
                var site=new RidgeSite(0,0,Hull.Dock,x,y,Clearance,Clearance/2,angle);
                bool hit=false;
                foreach(var w in sea.WaterBoxes)
                    if(site.OverlapsBox(w.L,w.T,w.R,w.B)) { hit=true; break; }
                foreach(var cut in sea.Cuts)
                    if(cut.Overlaps(site,false,0)) { hit=true; break; }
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
                    int rotated=w.T-new RidgeSite(0,0,Hull.Dock,x,y,Clearance,Clearance/2,450).HalfY;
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
                foreach(var cut in sea.Cuts)
                    if(cut.Meets(l,t,r,b,true)) return false;
                return true;
            }
            void Point(int x,int y)
            {
                bool wet=Open(x,y,x,y);
                bool island=false;
                foreach(var p in sea.Islands)
                    if(p.L<=x && x<=p.R && p.T<=y && y<=p.B) island=true;
                foreach(var cut in sea.Cuts)
                    if(cut.Region>=RidgeMap.Banks && cut.Meets(x,y,x,y,true)) island=true;
                Require(sea.Island(x,y)==island,"Island membership changed at a closed edge");
                Require(sea.Wet(x,y)==wet && sea.OpenWater(x,y,x,y)==wet,"Shore point missed a closed edge");
                int d=RidgeCoast.SoundingRange;
                foreach(var p in sea.Land)
                    d=Math.Min(d,Math.Max(Math.Max(p.L-x,x-p.R),Math.Max(p.T-y,y-p.B)));
                foreach(var cut in sea.Cuts)
                    d=Math.Min(d,cut.Distance(x,y));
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
            // An oblique half-cell can contain water even inside the nominal
            // slope band. Cross its separating diagonal in both directions.
            int crossings=0;
            foreach(var cut in sea.Cuts)
            {
                var p=cut.Bounds;
                if(p.T>sea.ShelfTop-RidgeCoast.Slope+1 && p.L>OriginX-sea.SideEnd+1 &&
                    p.R<OriginX+sea.SideEnd-1)
                {
                    double ax=(3d*p.L+p.R)/4,bx=(p.L+3d*p.R)/4;
                    double ay=(3d*p.T+p.B)/4,by=(p.T+3d*p.B)/4;
                    if((cut.EndX>cut.X)==(cut.EndY>cut.Y)) (ay,by)=(by,ay);
                    Require(!sea.CutsClear(ax,ay,bx,by,0,0) && !sea.CutsClear(bx,by,ax,ay,0,0),
                        $"A travel segment crossed a sheltered shore triangle at {p}");
                    ++crossings;
                }
                Point(cut.X,cut.Y);
                Point((cut.X+cut.EndX)/2,(cut.Y+cut.EndY)/2);
            }
            Require(crossings>0,"No sheltered shore crossing exercised");
            // Probe a footprint offset from the outer lattice, including its
            // interior. The sampled height must never escape the broad phase.
            const int reach=RidgeMap.ReliefPitch;
            bool varied=false;
            foreach(var island in sea.Islands)
            {
                int x=(island.L+island.R)/2, y=(island.T+island.B)/2;
                var limits=sea.DryBounds(x-reach,y-reach,x+reach,y+reach);
                int baseHeight=sea.DryGrade(x,y);
                for(int dx=-reach;dx<=reach;dx+=reach/4)
                for(int dy=-reach;dy<=reach;dy+=reach/4)
                {
                    int z=sea.DryGrade(x+dx,y+dy);
                    varied|=z!=baseHeight;
                    Require(z>=limits.Low && z<=limits.High,
                        $"Island elevation {z} escaped {limits} at ({x+dx},{y+dy})");
                }
            }
            Require(varied,"No island relief sampled");
            foreach(var p in sea.Shoals) Require(sea.OpenWater(p.X,p.Y,p.X,p.Y),"Missing open water");
        }

        // Flood the complement of the actual shipping walls. Diagonal
        // contact is enough to keep a possible route in play. The inland
        // ground belongs to the walking survey, never a second sea barrier.
        private static void CoastConnectivity(RidgeMap map)
        {
            var sea=map.Coast;
            Require(DryJunction(sea.Cuts,OriginX),map.Code+" wet triangle crossed a dry shore junction");
            var xs=new SortedSet<int>{sea.Left,sea.Right+1};
            var ys=new SortedSet<int>{sea.Top,sea.ShelfTop,sea.Bottom+1};
            foreach(var w in sea.WaterBoxes)
            {
                xs.Add(w.L); xs.Add(w.R+1);
                ys.Add(w.T); ys.Add(w.B+1);
            }
            var cols=xs.ToArray(); var rows=ys.ToArray();
            int width=cols.Length-1,height=rows.Length-1;
            static int Cell(int[] cuts,int p)
            {
                int i=Array.BinarySearch(cuts,p);
                return i>=0 ? i : ~i-1;
            }
            int[,] Flood()
            {
                var labels=new int[width,height];
                foreach(var w in sea.WaterBoxes)
                    for(int i=Cell(cols,w.L);cols[i]<=w.R;i++)
                    for(int j=Cell(rows,w.T);rows[j]<=w.B;j++) labels[i,j]=-1;
                int part=0;
                var queue=new Queue<(int X,int Y)>();
                for(int i=0;i<width;i++)
                for(int j=0;j<height;j++)
                {
                    if(labels[i,j]!=0) continue;
                    labels[i,j]=++part;
                    queue.Enqueue((i,j));
                    while(queue.Count>0)
                    {
                        var p=queue.Dequeue();
                        for(int u=Math.Max(0,p.X-1);u<=Math.Min(width-1,p.X+1);u++)
                        for(int v=Math.Max(0,p.Y-1);v<=Math.Min(height-1,p.Y+1);v++)
                            if(labels[u,v]==0) { labels[u,v]=part; queue.Enqueue((u,v)); }
                    }
                }
                return labels;
            }
            var open=Flood();
            int Ground(int x,int y)
            {
                int i=Cell(cols,x),j=Cell(rows,y);
                if(i<0 || i>=width || j<0 || j>=height || open[i,j]<=0)return 0;
                // A cut owns its whole bounding cell in the broad phase.
                // Its submerged half and the surveyed river are unknown.
                if(y>=sea.ShelfTop && map.RiverWet(x,y))return 0;
                bool In((int L,int T,int R,int B) p)=>x>=p.L && x<=p.R && y>=p.T && y<=p.B;
                bool patch=false;
                foreach(var cut in sea.Cuts)
                {
                    if(!In(cut.Bounds))continue;
                    long cross=(long)(cut.EndX-cut.X)*(y-cut.Y)-(long)(cut.EndY-cut.Y)*(x-cut.X);
                    if(cross>=0)return open[i,j];
                    patch=true;
                }
                // A dry rectangle can share an edge with the submerged
                // half of the other lip at an enclosed northern cove.
                if(patch)
                {
                    foreach(var land in sea.Land)if(In(land))return open[i,j];
                    return 0;
                }
                return open[i,j];
            }
            var anchors=new List<(int X,int Y,int Label)>();
            void Anchor(int x,int y)
            {
                int label=Ground(x,y);
                if(label>0 && !anchors.Any(p=>p.Label==label))anchors.Add((x,y,label));
            }
            foreach(var s in sea.Shores)Anchor(s.X,s.Y);
            foreach(var island in sea.Islands)Anchor((island.L+island.R)/2,(island.T+island.B)/2);
            int separate=0,shared=0;
            void Check(int x,int y)
            {
                int label=Ground(x,y);
                foreach(var (tx,ty,other) in anchors)
                {
                    bool known=label>0 && (y<sea.ShelfTop || ty<sea.ShelfTop);
                    bool island=known && label!=other;
                    Require(sea.Disconnected(x,y,tx,ty)==island && sea.Disconnected(tx,ty,x,y)==island,
                        $"Shore separation disagrees with wet cells at {x},{y} to {tx},{ty}");
                    if(island)separate++;
                    else if(known && (x!=tx || y!=ty))shared++;
                }
            }
            foreach(var b in sea.Land)
            {
                Check(b.L,b.T); Check(b.R,b.B); Check((b.L+b.R)/2,(b.T+b.B)/2);
            }
            foreach(var w in sea.WaterBoxes) Check(w.R,w.B);
            foreach(int d in new[]{-1,1})
            {
                int north=OriginX+d*map.NorthOutletHalf,south=OriginX+d*map.SouthOutletHalf;
                Check(north,sea.ShelfTop);
                Check(north+d,sea.ShelfTop);
                Check(south,map.MainY);
                Check(south+d,map.MainY);
                Check(south,sea.Bottom);
                Check(south,sea.Bottom+1);
            }
            Check(OriginX,sea.ShelfTop); Check(sea.Right+1,sea.Top); Check(sea.Left-1,sea.Bottom);
            Require(separate>0 && shared>0,"Missing island or connected land control on a coastal survey");
        }

        // A dry terminal cannot also lie inside the facing wet half.
        // Different toe elevations once disagreed along the closed seam.
        private static bool DryJunction(ReadOnlySpan<ShoreCut> faces,int x)
        {
            foreach(var a in faces)
            {
                if(a.X!=x && a.EndX!=x)continue;
                int y=a.X==x ? a.Y : a.EndY;
                foreach(var b in faces)
                {
                    var p=b.Bounds;
                    if(x>=p.L && x<=p.R && y>=p.T && y<=p.B &&
                        (long)(b.EndX-b.X)*(y-b.Y)<(long)(b.EndY-b.Y)*(x-b.X))return false;
                }
            }
            return true;
        }

        // One millimetre of diagonal contact joins the whole chain.
        // A real intervening wet cell must leave the chain offshore.
        private static void DiagonalCoast()
        {
            const int x=OriginX;
            var faces=new[]{new ShoreCut(x-2,-4,x,0,0),new ShoreCut(x,0,x+2,-4,1)};
            Require(DryJunction(faces,x),"Rejected a shared dry toe");
            faces[1]=new ShoreCut(x,-1,x+2,-4,1);
            Require(!DryJunction(faces,x),"A one-millimetre overlap passed a closed sound");
            foreach(int gap in new[]{1,2})
            {
                var land=new[]{(x-4,0,x-2,4),(x+2,0,x+4,4),(x-1,-3,x,-gap),(x,-3,x+1,-gap)};
                var tiles=new RidgeTileRanges(x-4,-3,x+4,4,land);
                var labels=RidgeCoast.ConnectLand(tiles,2,2,4);
                Require(labels[0]==labels[1] && (labels[0]==0)==(gap==1),
                    "Lost diagonal shore contact or joined across a wet cell");
            }
        }

        // Land components can only reject a search over the complete
        // installed water walls. Use the real shore, a fractional start
        // and a deliberately dry subset to exercise the authority boundary.
        private static void CoastRoutes(RidgeMap map)
        {
            var sea=map.Coast;
            var closed=map.WithPassages(default);
            var opened=closed.WithPassages(map.OpenMask);
            const Hull kind=Hull.Worker;
            int r=map.Scale.Wall(kind);
            var installed=map.ConvoyWalls(kind);
            // Pick a real usable approach, independent of orientation or id.
            // Breaching the deck must stop the direct leg. A longer route
            // can still exist, and must agree with a full search.
            var leg=Enumerable.Range(0,map.SpanCount).Where(i=>map.PublicSpan(i) && map.Open(i))
                .Select(id=>(A:map.Approach(id,0),B:map.Approach(id,1)))
                .First(p=>RidgeConvoy.Fits(closed,kind,p.A.X,p.A.Y) &&
                    RidgeConvoy.Fits(closed,kind,p.B.X,p.B.Y) &&
                    RidgeConvoy.Clear(opened,kind,p.A.X,p.A.Y,p.B.X,p.B.Y) &&
                    !RidgeConvoy.Clear(closed,kind,p.A.X,p.A.Y,p.B.X,p.B.Y));
            int left=leg.A.X,y=leg.A.Y;
            var section=sea.Islands.ToArray().OrderByDescending(b=>(long)(b.R-b.L)*(b.B-b.T))
                .Select(b=>(X:(b.L+b.R)/2,Y:(b.T+b.B)/2)).First(p=>
                    RidgeConvoy.Fits(map,kind,p.X,p.Y) && RidgeConvoy.Fits(map,kind,p.X+r,p.Y));
            int ix=section.X,isle=section.Y;
            Require(map.FreePlacement && sea.Island(ix,isle) && !map.Blocked(ix,isle) &&
                !map.Blocked(left,y) && !map.Blocked(leg.B.X,leg.B.Y),"Coast route controls need dry endpoints");
            void Compare(RidgeMap shape,double x,int sy,int tx,int ty,bool possible,bool cut)
            {
                var layer=shape.ConvoyWalls(kind);
                Battlefield.ColdRoutes();
                var exact=Battlefield.Route(x,sy,tx,ty,null,shape,layer.Boxes,halfX:r,halfY:r,index:layer.Index);
                Require((exact!=null)==possible && (possible || Battlefield.DirectPortals==1),
                    $"Unexpected coast reference {x},{sy} to {tx},{ty}");
                Battlefield.ColdRoutes();
                var fast=shape.TurnRoute(kind,x,sy,tx,ty,null);
                Require(Battlefield.DirectPortals==0 &&
                    (possible ? fast!=null && fast.SequenceEqual(exact!) : fast==null &&
                     Battlefield.CompiledPortals==(cut ? 0 : 1) && (!cut || Battlefield.PortalCount==0)),
                    $"Coast route changed or took the wrong search {x},{sy} to {tx},{ty}");
            }
            try
            {
                Compare(map,ix,isle,left,y,false,true);
                Compare(map,left,y,ix,isle,false,true);
                Compare(map,ix+.25,isle,left,y,false,false);
                Compare(closed,ix,isle,ix+r,isle,true,false);
                var layer=closed.ConvoyWalls(kind);
                Battlefield.ColdRoutes();
                var reference=Battlefield.Route(left,y,leg.B.X,leg.B.Y,null,closed,layer.Boxes,
                    halfX:r,halfY:r,index:layer.Index);
                Battlefield.ColdRoutes();
                var detour=closed.TurnRoute(kind,left,y,leg.B.X,leg.B.Y,null);
                Require(Battlefield.DirectPortals==0 && (reference==null ? detour==null :
                    detour!=null && detour.SequenceEqual(reference)),"Changed access after a breach");
                Compare(opened,leg.B.X,leg.B.Y,left,y,true,false);
                Battlefield.ColdRoutes();
                Require(map.Route(ix,isle,left,y)==null && Battlefield.CompiledPortals==0 &&
                    Battlefield.DirectPortals==0,"Pedestrian route missed a disconnected island");
                var dry=Array.Empty<(int,int,int,int)>();
                Require(map.LandPortals(installed.Boxes,r,r,installed)==installed.Portals &&
                    closed.LandPortals(installed.Boxes,r,r,installed)==null &&
                    map.LandPortals(dry,r,r,installed)==null,
                    "Incomplete or stale water walls licensed an island rejection");
                // Removing the chart boxes never removes the actual
                // cliffs, timber or diagonal cuts. Compare the same subset
                // without a layer. A refusal still owes a real search.
                Battlefield.ColdRoutes();
                var bare=Battlefield.Route(ix,isle,left,y,null,map,dry,halfX:r,halfY:r);
                Require(bare!=null || Battlefield.DirectPortals==1,"Missing independent incomplete-wall search");
                Battlefield.ColdRoutes();
                var supplied=Battlefield.Route(ix,isle,left,y,null,map,dry,halfX:r,halfY:r,land:installed);
                Require(Battlefield.CompiledPortals==0 && (bare==null ?
                    supplied==null && Battlefield.DirectPortals==1 :
                    supplied!=null && supplied.SequenceEqual(bare)),
                    "Incomplete geometry borrowed an island rejection");
                Require(Battlefield.Route(ix,isle,ix+r,isle,null,map,dry,halfX:r,halfY:r,land:installed)!=null,
                    "Incomplete geometry blocked a clear island step");
            }
            finally { Battlefield.ColdRoutes(); }
        }

        // Floor/truncation can place a cut midpoint less than half a mm
        // from the lip. Such a centre must not be offered when the first
        // millimetre of retreat would already fail the rounded sweep.
        private static void ReliefRetreat(RidgeMap map)
        {
            var sea=map.Coast;
            bool land=false,water=false;
            foreach(var cut in sea.Cuts)
            {
                int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                int x=(cut.X+cut.EndX)/2,y=(cut.Y+cut.EndY)/2;
                long cross=(long)dx*(y-cut.Y)-(long)dy*(x-cut.X);
                if(2*Math.Abs(cross)>=Math.Abs(dx)+Math.Abs(dy)) continue;
                bool ship=cross<0;
                if(ship ? water : land) continue;
                int side=ship ? -1 : 1;
                int nx=-side*Math.Sign(dy),ny=side*Math.Sign(dx);
                int r=ship ? map.Marine.StandOff : map.Scale.Wall(Hull.Lead);
                if(ship)
                {
                    // The rotating ship covers a disc. Shift the centre
                    // along that normal and choose the last blocked mm.
                    double length=Math.Sqrt((long)dx*dx+(long)dy*dy);
                    x+=(int)Math.Round(dy*r/length);
                    double lip=cut.Y+((double)dy*(x-cut.X)-length*r-(Math.Abs(dx)+Math.Abs(dy))*.5)/dx;
                    y=dx>0 ? (int)Math.Ceiling(lip) : (int)Math.Floor(lip);
                }
                else { x+=nx*r; y+=ny*r; }
                bool Fits(int a,int b)=>ship ? RidgeFleet.Navigable(map,a,b) : RidgeConvoy.Fits(map,Hull.Lead,a,b);
                bool Clear(int a,int b,int c,int d)=>ship ? RidgeFleet.Clear(map,-1,a,b,c,d) :
                    RidgeConvoy.Clear(map,Hull.Lead,a,b,c,d);
                int sx=x+nx,sy=y+ny;
                if(!Fits(sx,sy)) continue;
                Require(Clear(sx,sy,sx+nx,sy+ny) && !Fits(x,y) && !Clear(x,y,x,y) &&
                    !Clear(x,y,sx,sy) && !Clear(sx,sy,x,y),
                    $"{map.Code} offered a stranded {(ship ? "ship" : "lead")} at {x},{y}");
                if(ship) water=true; else land=true;
                if(water && land) return;
            }
            Require(false,map.Code+" missing sub-millimetre retreat controls");
        }

        // A monotone bend has one exposed tangent on the convex side
        // and none on the concave side. Strip seams used to add both,
        // including duplicate nodes that overflowed the Watch graph.
        private static void ReliefTurns(RidgeMap map)
        {
            var sea=map.Coast;
            var seen=new HashSet<(int,int,int,int,int)>();
            foreach(var p in sea.RouteTurns)
                Require(seen.Add(p),$"{map.Code} duplicate shoreline turn at {p.X},{p.Y}");
            int land=0,water=0;
            foreach(var a in sea.Cuts)
            foreach(var b in sea.Cuts)
            {
                if(a.EndX!=b.X || a.EndY!=b.Y) continue;
                int dx=a.EndX-a.X,dy=a.EndY-a.Y,ex=b.EndX-b.X,ey=b.EndY-b.Y;
                if(Math.Sign(dx)!=Math.Sign(ex) || Math.Sign(dy)!=Math.Sign(ey)) continue;
                int side=Math.Sign((long)dx*ey-(long)dy*ex);
                if(side==0) continue;
                int sx=side*Math.Sign(dy),sy=-side*Math.Sign(dx);
                Require(seen.Contains((b.X,b.Y,sx,sy,side)) && !seen.Contains((b.X,b.Y,-sx,-sy,-side)),
                    $"{map.Code} wrong shoreline tangent at {b.X},{b.Y}");
                if(side>0) water++; else land++;
            }
            Require(land>0 && water>0,map.Code+" missing opposite shore bends");
        }

        // Public geometry controls. A rectangle-only scan must miss the
        // blocked point so a disconnected movement reader fails this test.
        // Pin both banks and widths for both pedestrian and convoy bodies.
        private static void ReliefSweeps(RidgeMap map)
        {
            ReliefRetreat(map);
            ReliefTurns(map);
            var sea=map.Coast;
            Require(!sea.Cuts.IsEmpty && map.WithPassages(default).Coast==sea,
                "Movement chart changed across a passage edit");
            foreach(var kind in new[]{Hull.Lead,Hull.Shuttle})
            {
                var field=map;
                var layer=field.ConvoyWalls(kind);
                int radius=field.Scale.Wall(kind);
                int seen=0;
                foreach(var cut in sea.Cuts.ToArray().OrderByDescending(c=>Math.Abs(c.EndX-c.X)+Math.Abs(c.EndY-c.Y)))
                {
                    if((uint)cut.Region>=RidgeMap.Banks || (seen&(1<<cut.Region))!=0) continue;
                    int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                    if(Math.Min(Math.Abs(dx),Math.Abs(dy))<2*Battlefield.CornerPad) continue;
                    int nx=-Math.Sign(dy),ny=Math.Sign(dx);
                    // A square's extreme corner is two millimetres
                    // either side of the diagonal before centre rounding.
                    (int X,int Y) Point(int extra)=>((cut.X+cut.EndX)/2+(radius+extra)*nx,
                        (cut.Y+cut.EndY)/2+(radius+extra)*ny);
                    var a=Point(4); var b=Point(2); var bad=Point(-2);
                    if(!Battlefield.Clear(layer.Boxes,a.X,a.Y,bad.X,bad.Y) ||
                        !field.RiverClear(a.X,a.Y,bad.X,bad.Y,radius,radius)) continue;
                    var label=$"{field.Code} {kind} shore {cut.Region} at {bad.X},{bad.Y}";
                    Require(!sea.Wet(b.X-radius*nx,b.Y-radius*ny) &&
                        sea.Wet(bad.X-radius*nx,bad.Y-radius*ny),label+" invalid hull controls");
                    Require(RidgeConvoy.Fits(field,kind,b.X,b.Y) && !RidgeConvoy.Fits(field,kind,bad.X,bad.Y) &&
                        RidgeConvoy.Clear(field,kind,a.X+.25,a.Y,b.X,b.Y) &&
                        !RidgeConvoy.Clear(field,kind,a.X+.25,a.Y,bad.X,bad.Y) &&
                        !field.OpenTravel(kind,bad.X,bad.Y,bad.X,bad.Y),label+" movement or travel proof");
                    if(kind==Hull.Lead)
                    {
                        Require(radius==Clearance && !field.Blocked(b.X,b.Y) && field.Blocked(bad.X,bad.Y) &&
                            field.Clear(a.X,a.Y,b.X,b.Y) && !field.Clear(a.X,a.Y,bad.X,bad.Y) &&
                            field.OpenTravel(kind,a.X,a.Y,a.X,a.Y),label+" pedestrian clearance");
                    }
                    var direct=RidgeConvoy.Plan(field,kind,a.X+.25,a.Y,b.X,b.Y);
                    Require(direct?.Count==1 && direct.Peek()==b &&
                        RidgeConvoy.Plan(field,kind,a.X+.25,a.Y,bad.X,bad.Y)==null,label+" route endpoint");
                    seen|=1<<cut.Region;
                }
                Require(seen==(1<<RidgeMap.Banks)-1,$"{field.Code} {kind} missing bank control {seen}");
            }
            var (west,east,mid,axis)=IslandSection(sea);
            Require(RidgeFleet.Plan(map,west,mid,axis,mid,-1)==null,map.Code+" landed on an island without a ramp");
            foreach(int start in new[]{west,east})
            {
                int goal=start==west ? east : west;
                double x=start+.25,y=mid;
                var path=RidgeFleet.Plan(map,x,y,goal,mid,-1);
                Require(path!=null && path.Count>1 && !sea.Clear(x,y,goal,mid),map.Code+" ship detour");
                foreach(var end in path!)
                {
                    Require(RidgeFleet.Clear(map,-1,x,y,end.X,end.Y),map.Code+" unsafe ship leg");
                    CoastSweep(sea,end,map.Code);
                    x=end.X; y=end.Y;
                }
                Require(x==goal && y==mid,map.Code+" ship missed destination");
            }
        }
        public static void CoastChecks()
        {
            ObliqueBeaches();
            DiagonalCoast();
            ReliefContours();
            RidgeCoast? previous=null;
            var seeds=new[]{68231,615,972,25619}.AsEnumerable();
            if(Environment.GetEnvironmentVariable("CROSSING_COAST_SWEEP")=="1")
                seeds=seeds.Concat(Enumerable.Range(0,64));
            int profiles=0,minArea=int.MaxValue,maxArea=0;
            var fronts=new HashSet<(int,int)>();
            foreach(int seed in seeds)
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(seed,compact);
                var sea=survey.Coast;
                Require(survey.Expanded && survey.Rich && sea.Top==survey.Top && sea.Bottom==survey.Bottom &&
                    sea.ShelfTop==survey.ShelfTop && survey.Height*1000==sea.Bottom-sea.Top &&
                    sea.Right-sea.Left==survey.Width*1000 && sea.Seams.Length==RidgeMap.MaxShoreSeams &&
                    sea.Shoals.Length==RidgeMap.MaxWaterShoals && !sea.Cuts.IsEmpty,survey.Code+" survey extent");
                Require(RidgeMap.TryBlueprint(survey.Blueprint(),out var copy) && copy.Code==survey.Code &&
                    copy.Blueprint()==survey.Blueprint() && copy.Coast.Islands.SequenceEqual(sea.Islands) &&
                    copy.Coast.Rocks.SequenceEqual(sea.Rocks) && copy.Coast.Shoals.SequenceEqual(sea.Shoals) &&
                    copy.Coast.Seams.SequenceEqual(sea.Seams) &&
                    copy.Coast.Cuts.ToArray().SequenceEqual(sea.Cuts.ToArray()),
                    survey.Code+" changed shore on reopen");
                Require(ReferenceEquals(survey.WithPassages(default).Coast,sea),survey.Code+" private shore drift");
                ShoreIndexChecks(sea,previous);
                CoastConnectivity(survey);
                OutletContact(survey);
                previous=sea;
                var m=survey.ForDeployment();
                if(seed==68231)
                {
                    ReliefSweeps(m);
                    if(!compact) CoastRoutes(m);
                }
                CoastChannels(m,sea);
                int area=0;
                for(int x=sea.Left+2000;x<sea.Right;x+=4000)
                    for(int y=sea.Top+2000;y<sea.BaseY;y+=4000)
                        if(sea.Navigable(x,y)) area+=16;
                Require(area>=54000,m.Code+" too little navigable water");
                minArea=Math.Min(minArea,area);maxArea=Math.Max(maxArea,area);
                var first=sea.Cuts[0];
                fronts.Add((first.X,first.Y-sea.ShelfTop));
                profiles++;
                for(int section=0;section<RidgeMap.Banks;section++) CoastGeometry(m,sea,section);
                CoastalDeposits(m,sea);
            }
            Require(fronts.Count>=3,"coast repeated");
            Console.WriteLine($"PASS coast v{RidgeMap.Version} {profiles} surveys, {fronts.Count} outer contours, "+
                $"4m lattice {minArea}–{maxArea} navigable m2, both banks, two channels and turning clearance");
        }
    }
}
