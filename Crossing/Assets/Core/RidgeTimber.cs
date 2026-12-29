#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        // Highland trees grow outside the explicitly targetable groves. One
        // stem, regardless of the number of rendered parts. The narrow test
        // uses the root flare, never the crown, grass, litter or understory.
        // Units are survey mm. The common fir root flare is scaled to crown
        // diameter in metres, with the same physical limits as tree seating.
        public const int FlareMmPerMetre=52, MinFlare=110, MaxFlare=620;
        private static int StemRadius(int radius) =>
            Math.Clamp((2*radius*FlareMmPerMetre+500)/1000,MinFlare,MaxFlare);

        // Index once per public survey, independently of seat and activity.
        // Keep roots out of the wall list and its per-actor clearance copies.
        private sealed class ForestStems
        {
            internal readonly (int X,int Y,int Radius,int Seed)[] Plants;
            internal readonly RidgeTileRanges Index;
            internal ForestStems(RidgeMap map)
            {
                Plants=new List<(int,int,int,int)>(map.GrowForest()).ToArray();
                var rows=new (int,int,int,int)[Plants.Length];
                for(int i=0;i<Plants.Length;i++)
                {
                    var (x,y,radius,_)=Plants[i];
                    int r=StemRadius(radius);
                    rows[i]=(x-r,y-r,x+r,y+r);
                }
                Index=new RidgeTileRanges(OriginX-map.Margin,map.Top,OriginX+map.Margin,map.Bottom,rows);
            }
        }

        private ForestStems? forestStems;
        private ForestStems Forest=>Volatile.Read(ref Survey.forestStems) ??
            PublishGeometry(ref Survey.forestStems,new ForestStems(Survey));
        private RidgeTileRanges Timber=>Forest.Index;

        public IEnumerable<(int X,int Y,int Radius,int Seed)> HighlandForest()
        {
            foreach(var plant in Forest.Plants) yield return plant;
        }

        private static (int X,int Y,int Radius) Stem((int L,int T,int R,int B) row) =>
            ((row.L+row.R)/2,(row.T+row.B)/2,(row.R-row.L)/2);

        // A decorative nurse tree may grow beside a standing obstacle and
        // use the same kit. Match the surveyed socket, not its clearance.
        // This is public planting identity, independent of live occupation.
        public bool HighlandRoot(int x,int y)
        {
            var index=Timber;
            foreach(int row in new RidgeTileRanges.Candidates(index,x,y,x,y))
            {
                var stem=Stem(index.Boxes[row]);
                if(stem.X==x && stem.Y==y) return true;
            }
            return false;
        }

        // A seated footing displaces only intersecting stems. Derive this
        // from immutable occupied rows, never from a plan or a road reserve.
        // A seat's travel layout contains only its own knowledge. Rendering
        // passes its currently observed footings through the same predicate.
        private HashSet<(int X,int Y)>? trimmed;
        private HashSet<(int X,int Y)> Trimmed=>Volatile.Read(ref trimmed) ??
            PublishGeometry(ref trimmed,TrimOccupied());

        private HashSet<(int X,int Y)> TrimOccupied()
        {
            var result=new HashSet<(int,int)>();
            TrimSpurRoots(result);
            for(int i=0;i<SpanCount;i++) TrimDeckRoots(i,result);
            foreach(var site in Structures) TrimRoots(site,result);
            foreach(var site in Supports) TrimRoots(site,result);
            return result;
        }

        public void TrimRoots(in RidgeSite site,HashSet<(int X,int Y)> roots)
        {
            var index=Timber;
            foreach(int i in new RidgeTileRanges.Candidates(index,site.X-site.HalfX,site.Y-site.HalfY,
                    site.X+site.HalfX,site.Y+site.HalfY))
            {
                var tree=Stem(index.Boxes[i]);
                if(site.Blocks(tree.X,tree.Y,tree.Radius)) roots.Add((tree.X,tree.Y));
            }
        }

        // A hidden or pending bridge must not cut a telltale hole in the
        // trees. Remembered steel follows the seat's last published state.
        // Without a matching report only the public starting spans exist.
        public static RidgeMap? ReportedTimberDeck(DuelView view,int i)
        {
            var map=view.Layout;
            if ((uint)i>=map.SpanCount) return null;
            if (i<view.Passages.Length && map.BuiltMask.Contains(i))
            {
                var contact=view.Passages[i];
                if (contact.Built && (contact.Seen || contact.LastSeen>=0) && contact.Open==map.Open(i) &&
                    contact.Y==map.SpanNearY(i) && contact.FarY==map.SpanFarY(i)) return map;
            }
            return map.Survey.BuiltMask.Contains(i) ? map.Survey : null;
        }

        // Permanent approach viaducts have no damage or work id. Remove
        // their roots even on a survey without a public crossing.
        public void TrimSpurRoots(HashSet<(int X,int Y)> roots)
        {
            foreach(ref readonly var section in Survey.TidalSpans)
            {
                if(Survey.DeckSection(section)>=0) continue;
                var body=new BridgeBody(section,section.HalfWidth);
                TrimSection(body,roots);
            }
        }

        // Query nearby roots by the enclosing box, then test their actual
        // circular footprints against only the surviving oriented steel.
        private void TrimSection(in BridgeBody body,HashSet<(int X,int Y)> roots)
        {
            var index=Timber;
            foreach(int row in new RidgeTileRanges.Candidates(index,
                (int)Math.Floor(body.CentreX-body.ExtentX),(int)Math.Floor(body.Centre-body.ExtentY),
                (int)Math.Ceiling(body.CentreX+body.ExtentX),(int)Math.Ceiling(body.Centre+body.ExtentY)))
            {
                var tree=Stem(index.Boxes[row]);
                if(body.Touches(tree.X,tree.Y,tree.Radius)) roots.Add((tree.X,tree.Y));
            }
        }

        public void TrimDeckRoots(int i,HashSet<(int X,int Y)> roots)
        {
            if ((uint)i>=SpanCount || !BuiltMask.Contains(i)) return;
            foreach(var road in CrossingApproaches)
                if(road.Span==i) road.Trim(Timber,roots);
            if(Open(i)) TrimSection(DeckBody(i),roots);
            else foreach(ref readonly var section in TidalSpans)
                if(DeckSection(section)==i)
                    TrimSection(new BridgeBody(section,FullHalfWidth(i)),roots);
        }

        public bool StandingTree(int x,int y)=>HighlandRoot(x,y) && Standing(x,y);

        private bool Standing(int x,int y)=>!CutAt(x,y) && !Trimmed.Contains((x,y));
        private bool Standing((int X,int Y,int Radius) tree)=>Standing(tree.X,tree.Y);

        // Find actual working intervals between adjacent roots, including
        // rotated walls whose midpoint and both ends are obstructed.
        private void TimberCuts((int X,int Y) a,(int X,int Y) b,int radius,
            double begin,double end,List<double> cuts)
        {
            var index=Timber;
            double dx=(double)b.X-a.X,dy=(double)b.Y-a.Y,length=dx*dx+dy*dy;
            if(length==0) return;
            foreach(int i in new RidgeTileRanges.Candidates(index,
                Math.Min(a.X,b.X)-radius,Math.Min(a.Y,b.Y)-radius,
                Math.Max(a.X,b.X)+radius,Math.Max(a.Y,b.Y)+radius))
            {
                var stem=Stem(index.Boxes[i]);
                double reach=stem.Radius+radius+.5;
                double x=stem.X-a.X,y=stem.Y-a.Y,axis=x*dx+y*dy,cross=x*dy-y*dx;
                double q=length*reach*reach-cross*cross;
                if(q<0 || !Standing(stem)) continue;
                double band=Math.Sqrt(q);
                double lo=(axis-band)/length,hi=(axis+band)/length;
                if(lo>begin && lo<end) cuts.Add(lo);
                if(hi>begin && hi<end) cuts.Add(hi);
            }
        }

        // Certify every point of a shortcut box. Independent rounding on
        // both axes can move the corner by more than half a millimetre.
        internal bool TimberBoxClear(double x,double y,int hx,int hy) =>
            BoxBodies(Timber,true,x,y,hx,hy);

        private bool BoxBodies(RidgeTileRanges index,bool stems,double x,double y,int hx,int hy)
        {
            double w=hx+.5,h=hy+.5;
            foreach(int i in new RidgeTileRanges.Candidates(index,(int)Math.Floor(x-w),(int)Math.Floor(y-h),
                    (int)Math.Ceiling(x+w),(int)Math.Ceiling(y+h)))
            {
                var tree=Stem(index.Boxes[i]);
                double dx=Math.Max(0,Math.Abs(tree.X-x)-w),dy=Math.Max(0,Math.Abs(tree.Y-y)-h);
                if(dx*dx+dy*dy<=(tree.Radius+.5)*(tree.Radius+.5) && (!stems || Standing(tree))) return false;
            }
            return true;
        }

        // Straight oriented transport uses the complete swept rectangle.
        internal bool TimberClear(in RidgeSite site) => SiteBodies(Timber,true,site);

        private bool SiteBodies(RidgeTileRanges index,bool stems,in RidgeSite site)
        {
            foreach(int i in new RidgeTileRanges.Candidates(index,site.X-site.HalfX,site.Y-site.HalfY,
                    site.X+site.HalfX,site.Y+site.HalfY))
            {
                var tree=Stem(index.Boxes[i]);
                if(site.Blocks(tree.X,tree.Y,tree.Radius) && (!stems || Standing(tree))) return false;
            }
            return true;
        }

        internal bool TimberClear(double x,double y,double tx,double ty,int halfX,int halfY,CutLayer? planned=null) =>
            ClearBodies(Timber,true,x,y,tx,ty,halfX,halfY,false,out _,planned);

        internal bool TimberClear(double x,double y,double tx,double ty,int halfX,int halfY,
            out (int X,int Y,int Radius) obstacle) =>
            ClearBodies(Timber,true,x,y,tx,ty,halfX,halfY,true,out obstacle);

        // Closest approach to a circle for turning bodies. For a translating
        // aligned rectangle, sweep its four rounded corners and both strips.
        private bool ClearBodies(RidgeTileRanges index,bool stems,double x,double y,double tx,double ty,int halfX,int halfY,
            bool nearest,out (int X,int Y,int Radius) obstacle,CutLayer? planned=null)
        {
            obstacle=default;
            double dx=tx-x,dy=ty-y,length=dx*dx+dy*dy;
            int l=(int)Math.Floor(Math.Min(x,tx)-halfX-.5),r=(int)Math.Ceiling(Math.Max(x,tx)+halfX+.5);
            int t=(int)Math.Floor(Math.Min(y,ty)-halfY-.5),b=(int)Math.Ceiling(Math.Max(y,ty)+halfY+.5);
            double best=double.PositiveInfinity;
            foreach(int i in new RidgeTileRanges.Candidates(index,l,t,r,b))
            {
                var row=index.Boxes[i];
                if(!RidgeTileRanges.Meets(row,(l,t,r,b))) continue;
                var tree=Stem(row);
                double u=tree.X-x,v=tree.Y-y;
                bool round=halfX==halfY;
                // A hull can fall beside an actor already within its turning
                // margin. Allow a separating stride, never an inward one.
                if(!stems && round && length>0 && u*dx+v*dy<=0) continue;
                double radius=tree.Radius+.5+(round ? halfX : 0);
                double limit=radius*radius,hit=double.PositiveInfinity;
                void Disc(double a,double c)
                {
                    double projection=a*dx+c*dy;
                    double q=length==0 ? 0 : Math.Clamp(projection/length,0,1);
                    double ox=a-dx*q,oy=c-dy*q;
                    if(ox*ox+oy*oy>limit) return;
                    if(!nearest || length==0) { hit=0; return; }
                    double cross=a*dy-c*dx;
                    hit=Math.Min(hit,Math.Max(0,(projection-Math.Sqrt(Math.Max(0,length*limit-cross*cross)))/length));
                }
                void Strip(double hx,double hy)
                {
                    double enter=0,leave=1;
                    if(Battlefield.Clip(-u,dx,-hx,hx,ref enter,ref leave) &&
                       Battlefield.Clip(-v,dy,-hy,hy,ref enter,ref leave))
                        hit=Math.Min(hit,enter);
                }
                if(round) Disc(u,v);
                else
                {
                    Strip(halfX+radius,halfY); Strip(halfX,halfY+radius);
                    Disc(u-halfX,v-halfY); Disc(u+halfX,v-halfY);
                    Disc(u-halfX,v+halfY); Disc(u+halfX,v+halfY);
                }
                if(hit>=best || stems && (!Standing(tree) || planned?.Contains(tree.X,tree.Y,false)==true)) continue;
                obstacle=tree;
                if(!nearest) return false;
                best=hit;
            }
            return double.IsPositiveInfinity(best);
        }
    }
}
