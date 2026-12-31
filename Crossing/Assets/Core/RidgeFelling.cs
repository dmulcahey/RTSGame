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
    public static partial class RidgeFelling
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
            int ticks=view.GroveLeft(featureId);
            if(ticks==0) ticks=view.Config.FellTicks;
            if (worker.State==Work.Fell && worker.AimSite==featureId)
                return new RidgeFellOffer(worker.TargetX,worker.TargetY,worker.WorkTicks>0 ? worker.WorkTicks : ticks);

            return Approach(view,worker).FellFace(view,worker,featureId,ticks);
        }
        private static RidgeMap Approach(RuleQuery view,Contact worker)
        {
            // The same closure warning which rules out a new march must
            // not route a cutter across a failing deck. Allow stepping off.
            var layout=view.Layout;
            var open=layout.OpenMask;
            var passages=view.Passages;
            for (int i=0;i<passages.Length;i++)
                if (passages[i].Warning>0 && !layout.OnFailedSection(i,worker.X,worker.Y)) open=open.Without(i);
            return layout.WithPassages(open);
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
            void Face((int L,int T,int R,int B) g,bool across,int side)
            {
                int edge=across ? side<0 ? g.L : g.R : side<0 ? g.T : g.B;
                int at=edge+side*RidgeSite.Access;
                int low=across ? g.T : g.L, high=across ? g.B : g.R;
                int middle=low+(high-low)/2;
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
            foreach(var g in StandingWood(id))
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
            ulong worked=0;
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
                if(id<0) { LaneStep(u); continue; }
                int x=u.MapX,y=u.MapY;
                var lip=RidgeFeature.Point(CurrentPassages,id,x,y);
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
                // The quote starts at physical contact, survives interruption
                // and advances once per face per tick, even in a race.
                ulong bit=1UL<<id;
                if((worked&bit)==0)
                {
                    worked|=bit;
                    if(groveLeft[id]==0) groveLeft[id]=Config.FellTicks;
                    groveLeft[id]--;
                }
                u.WorkTicks=groveLeft[id];
                if (u.WorkTicks>0) continue;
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
                if (u.State==Work.Fell && u.AimSite>=0 && u.Health>0 &&
                    (TravelFor(u.Seat).Cleared(u.AimSite) ||
                     siteVolley[u.AimSite]>=FeatureHealth(u.AimSite) && SeesFeature(u.Seat,u.AimSite)))
                    FinishFelling(u,Standby.Ready);
            }
        }
    }

    public sealed partial class RidgeMap
    {
        // A cut contains a point already reached by a crew. Only unfinished
        // work has a nonzero Left. Neither form carries a future destination.
        internal readonly struct Cut
        {
            internal readonly int X,Y,Width,Left,FaceX,FaceY;
            internal Cut(int x,int y,int width,int left=0,int faceX=0,int faceY=0)
            { X=x; Y=y; Width=width; Left=left; FaceX=faceX; FaceY=faceY; }
            internal bool Same(Cut p)=>X==p.X && Y==p.Y && Width==p.Width;
            internal Cut Pending(int left,int x,int y)=>new(X,Y,Width,left,x,y);
            internal bool ValidFace(RidgeMap map)
            {
                long dx=(long)FaceX-X,dy=(long)FaceY-Y;
                return DirectiveCodec.Point(FaceX,FaceY) && map.Contains(FaceX,FaceY) &&
                    dx*dx+dy*dy<=(long)RidgeSite.Access*RidgeSite.Access;
            }
            internal bool Exposed=>RidgeFelling.Exposes(Width);
            // Each pair of caps spans at most one service reach. Allow for
            // aligned endpoints and their integer rounding, so the middle
            // of the join never narrows below the requested full width.
            internal int Radius=>(int)Math.Ceiling(Math.Sqrt((long)Width*Width+
                (long)RidgeSite.Access*RidgeSite.Access)/2)+1;
            // The cost basis is one square bridge approach per grove quote.
            // Raising the representable sweep must never discount existing
            // work. Round each physical station up to a full tick.
            internal int Quote(RidgeConfig config)=>Quote(config.FellTicks);
            private int Quote(int ticks)
            {
                const long area=4L*BridgeHalfWidth*BridgeHalfWidth;
                return checked((int)(((long)Width*RidgeSite.Access*ticks+area-1)/area));
            }
            internal bool Hits(RidgeMap map,Wreck wreck)=>map.WreckContact(wreck,X,Y,Radius);
            internal bool Valid(RidgeMap map,bool pending)=>
                Width>=RidgeFelling.MinWidth && Width<=map.Scale.MaximumLaneWidth &&
                DirectiveCodec.Point(X,Y) && map.Contains(X,Y) &&
                (pending ? Left>0 && Left<=Quote(RidgeFelling.MaxTicks) : Left==0);
        }

        // The same closed rectangles clip the physics, stem and sight
        // layers. Bounds are signed mm. Round strips out from each cap.
        internal sealed class CutLayer
        {
            internal const int Pitch=StationStep/4;
            internal static readonly CutLayer Empty=new(Array.Empty<Cut>());
            internal readonly Cut[] Cuts;
            internal readonly (int L,int T,int R,int B)[] Bounds;
            private readonly RidgeTileRanges? indexByCentre;
            private readonly int reach;
            private readonly Dictionary<(int,int),int>? widths;
            internal CutLayer(Cut[] cuts)
            {
                if(cuts.Length==0) { Cuts=Array.Empty<Cut>(); Bounds=Array.Empty<(int,int,int,int)>(); return; }
                // Knowledge can be earned in either direction. Canonical
                // order prevents a later observer learning the cutting order.
                widths=new();
                foreach(var p in cuts)
                {
                    var key=(p.X,p.Y);
                    widths.TryGetValue(key,out int previous);
                    widths[key]=Math.Max(p.Width,previous);
                }
                Cuts=new Cut[widths.Count];
                int index=0;
                foreach(var pair in widths) Cuts[index++]=new Cut(pair.Key.Item1,pair.Key.Item2,pair.Value);
                Array.Sort(Cuts,(a,b)=>a.X==b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
                // Index one centre per station. The transmitted rows can span
                // very wide lanes. Materializing every half-metre strip and
                // duplicating tile references would amplify their size before
                // the first query. Expand just the strip under a queried point.
                Bounds=new (int,int,int,int)[Cuts.Length];
                var centres=new (int,int,int,int)[Cuts.Length];
                int l=int.MaxValue,t=l,r=int.MinValue,b=r;
                for(int i=0;i<Cuts.Length;i++)
                {
                    var cut=Cuts[i];
                    int radius=cut.Radius;
                    reach=Math.Max(reach,radius);
                    Bounds[i]=(cut.X-radius,cut.Y-radius,cut.X+radius,cut.Y+radius);
                    centres[i]=(cut.X,cut.Y,cut.X,cut.Y);
                    l=Math.Min(l,cut.X); t=Math.Min(t,cut.Y);
                    r=Math.Max(r,cut.X); b=Math.Max(b,cut.Y);
                }
                indexByCentre=new RidgeTileRanges(l,t,r,b,centres);
            }

            // Half-metre strips stay anchored at the centre, including
            // the short caps. Ground, canopy and clipped wood share this
            // one rounding rule even on the negative side of a station.
            private (int L,int T,int R,int B) Strip(int i,int at)
            {
                var cut=Cuts[i];
                int radius=Bounds[i].R-cut.X;
                int top=Math.Max(-radius,at),bottom=Math.Min(radius,at+Pitch-1);
                int rise=Math.Max(0,Math.Max(top,-bottom));
                int run=(int)Math.Ceiling(Math.Sqrt((long)radius*radius-(long)rise*rise));
                return (cut.X-run,cut.Y+top,cut.X+run,cut.Y+bottom);
            }

            internal IEnumerable<(int L,int T,int R,int B)> Patches
            {
                get
                {
                    for(int i=0;i<Cuts.Length;i++)
                    {
                        int radius=Bounds[i].R-Cuts[i].X;
                        for(int at=-((radius+Pitch-1)/Pitch)*Pitch;at<=radius;at+=Pitch)
                            yield return Strip(i,at);
                    }
                }
            }

            internal bool Contains(int x,int y,bool canopy)
            {
                if(indexByCentre==null) return false;
                foreach(int i in new RidgeTileRanges.Candidates(indexByCentre,x-reach,y-reach,x+reach,y+reach))
                {
                    var bound=Bounds[i];
                    if(x<bound.L || x>bound.R || y<bound.T || y>bound.B || canopy && !Cuts[i].Exposed) continue;
                    int dy=y-Cuts[i].Y;
                    int at=(dy<0 ? dy-Pitch+1 : dy)/Pitch*Pitch;
                    var strip=Strip(i,at);
                    if(x>=strip.L && x<=strip.R) return true;
                }
                return false;
            }
            internal bool HasCentre(Cut cut)=>widths!=null && widths.ContainsKey((cut.X,cut.Y));
            internal bool Done(Cut cut)=>widths!=null && widths.TryGetValue((cut.X,cut.Y),out int width) && width>=cut.Width;
            internal bool Matches(CutLayer other)
            {
                if(Cuts.Length!=other.Cuts.Length) return false;
                for(int i=0;i<Cuts.Length;i++) if(!Cuts[i].Same(other.Cuts[i])) return false;
                return true;
            }
        }

        private readonly CutLayer cutLayer=CutLayer.Empty;
        internal CutLayer Cuts=>cutLayer;
        // Bounds invalidate nearby presentation. Only the strips describe the cut surface.
        public ReadOnlySpan<(int L,int T,int R,int B)> CutBounds=>cutLayer.Bounds;
        public IEnumerable<(int L,int T,int R,int B)> CutPatches=>cutLayer.Patches;
        public bool CutAt(int x,int y)=>cutLayer.Contains(x,y,false);
        public bool CanopyCutAt(int x,int y)=>cutLayer.Contains(x,y,true);
        public object CutIdentity=>cutLayer;
        public bool SameCuts(RidgeMap other)=>ReferenceEquals(cutLayer,other.cutLayer);
        internal RidgeMap WithCuts(CutLayer cuts)=>cuts==cutLayer || cutLayer.Matches(cuts) ? this :
            new RidgeMap(this,OpenMask,deckSites,BuiltMask,ClearedMask,cuts:cuts);
        internal bool NeedsCut(Cut cut) => NeedsCut(cut,null);
        private bool NeedsCut(Cut cut,WoodCut? planned)
        {
            if(cutLayer.Done(cut)) return false;
            int r=cut.Radius;
            return !WoodlandClear(cut.X,cut.Y,cut.X,cut.Y,r,r,planned) ||
                cut.Exposed && Overhead(cut.X,cut.Y,planned)!=Canopy.Open;
        }

        // LaneStep skips work already removed by a preceding station.
        // Project those same caps over the issuing seat's woodland only.
        // On a straight lane both coordinates are monotone. Once a cap
        // cannot intersect this root or canopy query, earlier caps cannot
        // either. This keeps the moving window independent of lane length.
        internal bool NeedsLaneWork(Cut cut,List<Cut> preceding)
        {
            if(!NeedsCut(cut)) return false;
            int query=Math.Max(cut.Radius+MaxFlare,cut.Exposed ? MaximumCrown+ReliefPitch/2 : 0);
            int reach=cut.Radius+query;
            int first=preceding.Count;
            while(first>0)
            {
                var p=preceding[first-1];
                if(Math.Abs(p.X-cut.X)>reach || Math.Abs(p.Y-cut.Y)>reach) break;
                first--;
            }
            if(first==preceding.Count) return true;
            var local=new Cut[preceding.Count-first];
            preceding.CopyTo(first,local,0,local.Length);
            return NeedsCut(cut,new WoodCut(this,new CutLayer(local)));
        }
        // A seat sends one unsigned 16-bit station count per list.
        // Completed and in-progress records share that single allowance.
        internal const int CutCapacity=ushort.MaxValue;
        internal bool SpaceFor(int n)=>n>=0 && n<=CutCapacity-cutLayer.Cuts.Length;
        internal RidgeMap ExtendCuts(IReadOnlyList<Cut> additions)
        {
            if(!SpaceFor(additions.Count))
            {
                // A stale seat can learn a wider opening at a known
                // centre even when every station slot is already occupied.
                int fresh=0;
                foreach(var cut in additions) if(!cutLayer.HasCentre(cut)) fresh++;
                if(!SpaceFor(fresh)) throw new InvalidOperationException("Too many woodland cuts.");
            }
            var prior=cutLayer.Cuts;
            var next=new Cut[prior.Length+additions.Count];
            prior.CopyTo(next,0);
            for(int i=0;i<additions.Count;i++) next[prior.Length+i]=additions[i];
            return WithCuts(new CutLayer(next));
        }
    }

    // Survey millimetres. Work excludes the separate travel estimate, which
    // cannot predict traffic, new obstructions or changes beyond this seat.
    public readonly struct RidgeLaneOffer
    {
        public readonly int X,Y,Ticks,TravelTicks,Width,Length;
        public readonly int BlockedCount,FirstBlockedId;
        public readonly Hull FirstBlockedKind;
        public readonly string Reason;
        public readonly bool Exposed;
        public readonly Directive Order;
        internal readonly int First;
        public bool Allowed=>Ticks>0 && BlockedCount==0;
        internal RidgeLaneOffer(string reason) { this=default; Reason=reason; }
        internal RidgeLaneOffer(Directive order,int first,int x,int y,int ticks,int travel,int length,bool exposed)
        {
            this=default;
            Order=order; First=first; X=x; Y=y; Ticks=ticks; TravelTicks=travel;
            Width=RidgeFelling.Width(order); Length=length; Exposed=exposed;
            Reason="";
        }
        internal RidgeLaneOffer(RidgeLaneOffer worker,int count,Contact blocked,string reason)
        {
            this=worker;
            Order=default;
            BlockedCount=count; FirstBlockedId=blocked.Id; FirstBlockedKind=blocked.Kind;
            Reason=reason;
        }
    }

    public static partial class RidgeFelling
    {
        // Structural wire limit only. No turning box can be wider than
        // the shorter axis of the entire legal coordinate envelope. Frames
        // carry signed int32 millimetres and may precede the match profile.
        // Never use this bound to allocate a cut or admit an order.
        public const int MinWidth=2*(Clearance+1);
        private static readonly int MaximumWall=Math.Min(MaxX-MinX,MaxY-RidgeMap.LowestY)/2;
        internal static readonly int MaximumFrameWidth=TurningWidth(MaximumWall);
        internal static bool Exposes(int width)=>width>=2*LaneHalfWidth;
        internal static readonly int MaxTicks=RidgeConfig.Setting(RidgeConfig.IndexOf("fellTicks")).Max;

        // A turning body's worst projection is its diagonal. A marked
        // straight lane uses the same quantized bearing and rounded rectangle
        // as motion. Ordinary movers retain their axis-aligned clearance box.
        private static int WidthFor(double half)=>checked(2*((int)Math.Ceiling(half)+RidgeMap.MaxFlare+1));
        private static int TurningWidth(int wall)=>WidthFor(Math.Sqrt(2L*wall*wall));
        public static int GroupWidth(RidgeScaleSnapshot scale,Hull kind)
        {
            if(!RidgeConvoy.LandMobile(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
            int wall=scale.Wall(kind);
            if(wall>MaximumWall) throw new ArgumentOutOfRangeException(nameof(scale),"Land hull exceeds survey bounds.");
            return TurningWidth(wall);
        }
        internal static int AlignedWidth(RidgeScaleSnapshot scale,Hull kind,int dx,int dy)
        {
            double length=Math.Sqrt((long)dx*dx+(long)dy*dy);
            if(length==0) return RidgeConvoy.Large(kind) ?
                WidthFor(RidgeConvoy.Half(scale.Site(kind).Width)) : GroupWidth(scale,kind);
            if(!RidgeConvoy.Large(kind))
                return WidthFor(scale.Wall(kind)*((double)Math.Abs(dx)+Math.Abs(dy))/length);
            // SweepBody keeps the lateral component of a cardinal run
            // exactly zero. Projecting sin(pi) here instead can add 2 mm
            // after outward rounding when the same line is reversed.
            if(dx==0 || dy==0) return WidthFor(RidgeConvoy.Half(scale.Site(kind).Width));
            int bearing=RidgeConvoy.Bearing(dx,dy);
            var sweep=RidgeConvoy.SweepBody(kind,0,0,dx,dy,bearing,scale);
            ref readonly var axis=ref RidgeHeading.At(bearing);
            double across=Math.Abs(dx*axis.Sin-dy*axis.Cos)/length;
            double along=Math.Abs(dx*axis.Cos+dy*axis.Sin)/length;
            return WidthFor(across*sweep.LocalHalfX+along*sweep.LocalHalfY);
        }
        private static bool GroundMember(DuelView v,Contact u)=>RidgeActions.CanDirect(v,u) &&
            u.BoardingId==0 && u.BuildTicks==0 && RidgeConvoy.LandMobile(u.Kind);

        public static int GroupWidth(DuelView v,IReadOnlyCollection<int> ids,int dx=0,int dy=0)
        {
            int width=0;
            Span<bool> seen=stackalloc bool[byte.MaxValue+1]; // Hull is byte-backed.
            seen.Clear();
            foreach(int id in ids)
            {
                var u=v.ReportedContact(id);
                if(u==null || !GroundMember(v,u) || seen[(int)u.Kind]) continue;
                seen[(int)u.Kind]=true;
                width=Math.Max(width,AlignedWidth(v.Layout.Scale,u.Kind,dx,dy));
            }
            return width;
        }

        // Exact ClearSite has two anchored points. Its scalar is a full
        // width in survey mm, never a bearing. Ordinary ClearSite names a
        // single feature and has no extension.
        public static int Width(Directive d)=>LaneFrame(d) ? d.Heading :
            throw new ArgumentException("Expected an exact lane order.",nameof(d));
        public static bool LaneFrame(Directive d)=>
            d.Action==Maneuver.ClearSite && d.Flags==OrderFlags.Exact && d.Unit>0 &&
            d.Heading>=MinWidth && d.Heading<=MaximumFrameWidth && DirectiveCodec.Point(d.X,d.Y) &&
            DirectiveCodec.Point(d.X2,d.Y2) && (d.X!=d.X2 || d.Y!=d.Y2);
        internal static bool ValidLane(Directive d,RidgeScaleSnapshot scale)=>
            LaneFrame(d) && d.Heading<=scale.MaximumLaneWidth;

        public static RidgeLaneOffer PreviewLane(DuelView view,int workerId,int x,int y,int x2,int y2,int widthMm,
            IReadOnlyCollection<int>? ids=null) =>
            PreviewLane(new RuleQuery(view),new Directive(Maneuver.ClearSite,workerId,x,y,widthMm,OrderFlags.Exact,x2,y2),
                ids==null ? null : (view,ids));

        internal readonly struct Lane
        {
            internal readonly Directive Order;
            internal readonly int Steps,Length;
            internal Lane(Directive d)
            {
                Order=d;
                long dx=d.X2-d.X,dy=d.Y2-d.Y;
                Length=(int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy));
                // Keep the next station within actual service reach, even
                // after both endpoints round independently to survey mm.
                Steps=(Length+RidgeSite.Access-3)/(RidgeSite.Access-2);
            }
            internal RidgeMap.Cut At(int step)
            {
                int x=Order.X+(int)((long)(Order.X2-Order.X)*step/Steps);
                int y=Order.Y+(int)((long)(Order.Y2-Order.Y)*step/Steps);
                return new RidgeMap.Cut(x,y,Width(Order));
            }
            internal (int X,int Y) Behind()
            {
                int x=Order.X-(int)((long)(Order.X2-Order.X)*RidgeSite.Access/Length);
                int y=Order.Y-(int)((long)(Order.Y2-Order.Y)*RidgeSite.Access/Length);
                return (x,y);
            }
        }

        // A cutter order moves only the named worker. Fitting an escort
        // is a question about this seat's knowledge after the planned cut.
        // Never send a list of contacts, query hidden state or order a split.
        private static RidgeLaneOffer CheckGroup(DuelView v,IReadOnlyCollection<int> ids,RidgeMap after,
            RidgeLaneOffer offer)
        {
            var d=offer.Order;
            int count=0;
            Contact? blocked=null;
            string why="";
            bool crew=false;
            var profiles=new Dictionary<Hull,string>();
            foreach(int id in ids)
            {
                var u=v.ReportedContact(id);
                if(u==null || !RidgeActions.CanDirect(v,u))
                    return new RidgeLaneOffer("Check the current selection.");
                if(id==d.Unit) { crew=true; continue; }
                if(!GroundMember(v,u)) continue;
                if(!profiles.TryGetValue(u.Kind,out string? reason))
                    profiles[u.Kind]=reason=LaneClearance(after,u.Kind,d);
                if(reason.Length==0) reason=RidgeActions.MarchNeed(v,u);
                if(reason.Length==0 &&
                    !RidgeConvoy.Clear(after,u.Kind,u.X,u.Y,d.X,d.Y,u.Heading) &&
                    RidgeConvoy.Plan(after,u.Kind,u.X,u.Y,d.X,d.Y,heading:u.Heading)==null)
                    reason="No known approach to the start.";
                if(reason.Length==0) continue;
                count++;
                if(blocked==null || id<blocked.Id) { blocked=u; why=reason; }
            }
            if(!crew) return new RidgeLaneOffer("Select the cutting crew.");
            return blocked==null ? offer : new RidgeLaneOffer(offer,count,blocked,why);
        }

        private static string LaneClearance(RidgeMap after,Hull kind,Directive d)
        {
            int dx=d.X2-d.X,dy=d.Y2-d.Y;
            if(Width(d)<AlignedWidth(after.Scale,kind,dx,dy))
                return "Too narrow. Widen the cut or change the group.";
            return after.CheckLandPassage(kind,d.X,d.Y,d.X2,d.Y2) switch
            {
                RidgeMap.LandPassage.Clear => "",
                RidgeMap.LandPassage.StartBlocked => "No turning room at the start. Extend the line.",
                RidgeMap.LandPassage.ExitBlocked => "No turning room at the exit. Extend the line.",
                _ => "The hull cannot pass. Move the line."
            };
        }

        internal static RidgeLaneOffer PreviewLane(RuleQuery view,Directive d,
            (DuelView View,IReadOnlyCollection<int> Ids)? group=null)
        {
            if(!ValidLane(d,view.Layout.Scale)) return new RidgeLaneOffer("Draw a start, an end and a valid lane width.");
            var worker=view.Contact(d.Unit);
            if(worker==null || worker.Seat!=view.Seat || worker.Kind!=Hull.Worker || !Ready(worker))
                return new RidgeLaneOffer("Select an empty working crew.");
            var map=Approach(view,worker);
            if(!map.Contains(d.X,d.Y) || !map.Contains(d.X2,d.Y2))
                return new RidgeLaneOffer("Keep the lane inside the survey.");
            var lane=new Lane(d);
            int first=-1,ticks=0,needed=view.KnownWorkCount;
            var planned=new List<RidgeMap.Cut>();
            for(int i=0;i<=lane.Steps;i++)
            {
                var cut=lane.At(i);
                foreach(var wreck in view.Wrecks)
                    if(cut.Hits(map,wreck)) return new RidgeLaneOffer("Recover the wreck blocking this lane first.");
                if(!map.NeedsLaneWork(cut,planned)) continue;
                if(first<0) first=i;
                planned.Add(cut);
                int left=view.LaneLeft(cut);
                if(left==0) needed++;
                ticks=checked(ticks+(left>0 ? left : cut.Quote(view.Config)));
            }
            if(first<0) return new RidgeLaneOffer("No standing woodland along this lane.");
            if(!map.SpaceFor(needed)) return new RidgeLaneOffer("No remaining survey space for this lane.");
            var front=lane.At(first);
            var stand=first>0 ? lane.At(first-1) : front;
            int x=stand.X,y=stand.Y;
            if(first==0 && !RidgeConvoy.Fits(map,Hull.Worker,x,y)) (x,y)=lane.Behind();
            if(!RidgeConvoy.Fits(map,Hull.Worker,x,y))
                return new RidgeLaneOffer("Start the cut at an accessible woodland edge.");
            // Certify the requested line on a private copy of this seat's
            // map. Only woodland is removed. Banks, cliffs and sites remain.
            var after=map.ExtendCuts(planned);
            if(!RidgeConvoy.Clear(after,Hull.Worker,x,y,front.X,front.Y) ||
                !RidgeConvoy.Clear(after,Hull.Worker,d.X,d.Y,d.X2,d.Y2))
                return new RidgeLaneOffer("Ground, a crossing or a structure still blocks this line.");
            double walk;
            if(RidgeConvoy.Clear(map,Hull.Worker,worker.X,worker.Y,x,y))
            {
                long dx=x-worker.X,dy=y-worker.Y;
                walk=Math.Sqrt(dx*dx+dy*dy);
            }
            else
            {
                var route=view.WorkerRoute(map,worker,x,y);
                if(route==null) return new RidgeLaneOffer("No clear route to this working edge.");
                walk=RidgeStanding.RouteLength(worker.X,worker.Y,route);
            }
            var last=planned[planned.Count-1];
            long a=last.X-x,b=last.Y-y;
            walk+=Math.Max(0,Math.Sqrt(a*a+b*b)-RidgeSite.Access);
            int travel=(int)Math.Min(int.MaxValue,Math.Ceiling(walk*Duel.Rate/worker.Speed));
            bool exposed=Exposes(Width(d));
            for(int i=0;!exposed && i<=lane.Steps;i++)
            {
                var p=lane.At(i);
                exposed=after.Overhead(p.X,p.Y)==RidgeMap.Canopy.Open;
            }
            var offer=new RidgeLaneOffer(d,first,x,y,ticks,travel,lane.Length,exposed);
            return group is { } selection ? CheckGroup(selection.View,selection.Ids,after,offer) : offer;
        }
    }

    public sealed partial class DuelView
    {
        internal RidgeMap.Cut[] LaneWork=Array.Empty<RidgeMap.Cut>();
    }

    internal readonly partial struct RuleQuery
    {
        internal int GroveLeft(int id)=>game!=null ? game.GroveLeft(Seat,id) : view!.Features[id].WorkTicks;
        internal int KnownWorkCount=>game!=null ? game.KnownWorkCount(Seat) : view!.LaneWork.Length;
        internal int LaneLeft(RidgeMap.Cut mark)
        {
            if(game!=null) return game.LaneLeft(Seat,mark);
            foreach(var p in view!.LaneWork) if(p.Same(mark)) return p.Left;
            return 0;
        }
    }

    public sealed partial class Duel
    {
        // Progress belongs to the physical cutting face. Orders only carry
        // the crew and the next station. Never persist a worker's cancelled
        // destination as public terrain or use a remote seat as a sensor.
        private readonly int[] groveLeft=new int[RidgeFeature.Limit];
        private readonly List<RidgeMap.Cut> laneWork=new();
        private readonly SortedDictionary<int,LaneJob> laneJobs=new();
        private sealed class LaneJob
        {
            internal readonly RidgeFelling.Lane Lane;
            internal int At;
            internal bool Advance;
            internal LaneJob(Directive order,int first)
            { Lane=new RidgeFelling.Lane(order); At=first; }
        }
        internal int GroveLeft(int seat,int id)=>SeesFeature(seat,id) ? groveLeft[id] : 0;
        internal int KnownWorkCount(int seat)
        {
            int n=0;
            foreach(var p in laneWork)
                if(RidgeVisible(seat,p.X,p.Y) || RidgeVisible(seat,p.FaceX,p.FaceY)) n++;
            return n;
        }
        internal int LaneLeft(int seat,RidgeMap.Cut mark)
        {
            foreach(var p in laneWork)
                if(p.Same(mark)) return RidgeVisible(seat,p.X,p.Y) || RidgeVisible(seat,p.FaceX,p.FaceY) ? p.Left : 0;
            return 0;
        }

        private RidgeMap.Cut[] VisibleWork(int seat,bool all,MapSight sight)
        {
            if(laneWork.Count==0) return Array.Empty<RidgeMap.Cut>();
            List<RidgeMap.Cut>? seen=null;
            foreach(var p in laneWork)
                if(all || RidgeVisible(seat,p.X,p.Y,sight) || RidgeVisible(seat,p.FaceX,p.FaceY,sight))
                    (seen??=new()).Add(new RidgeMap.Cut(p.X,p.Y,p.Width,p.Left));
            return seen?.ToArray()??Array.Empty<RidgeMap.Cut>();
        }

        private bool LaneOrder(Unit u,Directive d)
        {
            if(!RidgeFelling.ValidLane(d,layout.Scale) || u.Kind!=Hull.Worker) return false;
            if(u.State==Work.Fell && laneJobs.TryGetValue(u.Id,out var active) && active.Lane.Order.Same(d)) return true;
            var offer=RidgeFelling.PreviewLane(new RuleQuery(this,u.Seat),d);
            if(!offer.Allowed || !RidgeRoute(u,offer.X,offer.Y)) return false;
            ReleaseTask(u);
            laneJobs.Add(u.Id,new LaneJob(d,offer.First));
            u.State=Work.Fell;
            u.AimSite=-1;
            u.Duty=Duty.Off;
            u.Standby=Standby.Ready;
            return true;
        }

        // A new physical layer is observed in EngineeringStep, before
        // choosing the next approach. Never route on hidden future cuts.
        private void LaneStep(Unit u)
        {
            var job=laneJobs[u.Id];
            var map=CurrentPassages;
            if(job.Advance)
            {
                while(++job.At<=job.Lane.Steps)
                {
                    var cut=job.Lane.At(job.At);
                    if(!TravelFor(u.Seat).NeedsCut(cut)) continue;
                    var next=job.Lane.At(job.At-1);
                    if(!RidgeRoute(u,next.X,next.Y)) FinishFelling(u,Standby.NoLane);
                    job.Advance=false;
                    return;
                }
                FinishFelling(u,Standby.Ready);
                return;
            }
            var mark=job.Lane.At(job.At);
            if(Distance2(u,u.TargetX,u.TargetY)>1 || Distance2(u,mark.X,mark.Y)>(long)RidgeSite.Access*RidgeSite.Access ||
                !RidgeConvoy.Fits(map,Hull.Worker,u.MapX,u.MapY))
            { FinishFelling(u,Standby.NoLane); return; }
            foreach(var wreck in wrecks)
                if(mark.Hits(map,wreck)) { FinishFelling(u,Standby.NoLane); return; }
            if(!map.NeedsCut(mark))
            { job.Advance=true; u.WorkTicks=0; return; }
            SetHull(u,mark.X-u.MapX,mark.Y-u.MapY);
            int pos=0;
            while(pos<laneWork.Count && !laneWork[pos].Same(mark)) pos++;
            if(pos==laneWork.Count && !map.SpaceFor(laneWork.Count+1))
            { FinishFelling(u,Standby.Capacity); return; }
            int remaining=pos==laneWork.Count ? mark.Quote(Config) : laneWork[pos].Left;
            u.WorkTicks=remaining-1;
            if(u.WorkTicks>0)
            {
                var next=mark.Pending(u.WorkTicks,u.MapX,u.MapY);
                if(pos==laneWork.Count) laneWork.Add(next);
                else laneWork[pos]=next;
                return;
            }
            if(pos<laneWork.Count) laneWork.RemoveAt(pos);
            physicalSpans=map.ExtendCuts(new[]{mark});
            // A wider completion also settles a pending narrower request
            // at that same physical face, regardless of who started it.
            for(int i=laneWork.Count-1;i>=0;i--)
                if(physicalSpans.Cuts.Done(laneWork[i])) laneWork.RemoveAt(i);
            // A final physical remnant retires through the feature volley
            // once, just like simultaneous ordinary felling and combat.
            for(int id=0;id<RidgeFeature.Limit;id++)
                if(HasFeature(id) && !RidgeFeature.Relay(id) && FeatureHealth(id)>0 && physicalSpans.StandingWood(id).IsEmpty)
                    siteVolley[id]=FeatureHealth(id);
            if(job.At==job.Lane.Steps) FinishFelling(u,Standby.Ready);
            else job.Advance=true;
        }

        private RidgeMap ObserveCuts(RidgeMap known,int seat,MapSight sight)
        {
            var physical=CurrentPassages;
            if(physical.SameCuts(known)) return known;
            if(!Config.Fog) return known.WithCuts(physical.Cuts);
            List<RidgeMap.Cut>? discovered=null;
            foreach(var p in physical.Cuts.Cuts)
                if(!known.Cuts.Done(p) && RidgeVisible(seat,p.X,p.Y,sight))
                    (discovered??=new()).Add(p);
            if(discovered==null) return known;
            var observed=known.ExtendCuts(discovered);
            return observed.Cuts.Matches(physical.Cuts) ? known.WithCuts(physical.Cuts) : observed;
        }
    }

    public sealed partial class RidgeMap
    {
        // Checkpoint layers and seat packets carry only *their own* known
        // records. Reject malformed sizes and invalid positions before
        // building any spatial index.
        internal static Cut[] TransferCuts(MatchStream io,RidgeMap map,IReadOnlyList<Cut>? source,
            bool pending,bool includeFace=false,int? wireCount=null)
        {
            int n=wireCount??io.Count(source?.Count??0,CutCapacity);
            MatchStream.Check((uint)n<=CutCapacity && (io.Reading || source?.Count==n),"Invalid clearing count.");
            MatchStream.Check(!pending || map.SpaceFor(n),"Too many unfinished clearings.");
            if(n==0) return Array.Empty<Cut>();
            var result=io.Reading ? new Cut[n] : Array.Empty<Cut>();
            // A broader lane can still be in progress over a narrower
            // completed centre. Exactly repeated work is never a new job.
            var seen=new HashSet<(int,int,int)>();
            for(int i=0;i<n;i++)
            {
                var src=io.Reading ? default : source![i];
                var p=new Cut(io.Number(src.X),io.Number(src.Y),io.Number(src.Width),pending ? io.Number(src.Left) : 0);
                if(includeFace) p=p.Pending(p.Left,io.Number(src.FaceX),io.Number(src.FaceY));
                MatchStream.Check((!includeFace || p.ValidFace(map)) && p.Valid(map,pending) &&
                    seen.Add((p.X,p.Y,pending ? p.Width : 0)) && (!pending || !map.Cuts.Done(p)) &&
                    (io.Reading || pending || src.Left==0),"Invalid clearing record.");
                if(io.Reading) result[i]=p;
            }
            return result;
        }
        internal static CutLayer ReadCuts(Cut[] cuts)=>cuts.Length==0 ? CutLayer.Empty : new CutLayer(cuts);
    }

    public sealed partial class Duel
    {
        private void TransferFelling(MatchStream io)
        {
            io.Fixed(groveLeft);
            for(int i=0;i<groveLeft.Length;i++)
                MatchStream.Check(groveLeft[i]==0 || (groveLeft[i]>0 && groveLeft[i]<=RidgeFelling.MaxTicks &&
                    RidgeFeature.IsGrove(i) && HasFeature(i) && FeatureHealth(i)>0),"Invalid grove progress.");
            var pending=RidgeMap.TransferCuts(io,CurrentPassages,laneWork,true,includeFace:true);
            if(io.Reading) laneWork.AddRange(pending);
            int count=io.Count(laneJobs.Count,units.Count);
            using var jobs=laneJobs.GetEnumerator();
            for(int i=0;i<count;i++)
            {
                if(!io.Reading) jobs.MoveNext();
                var task=jobs.Current.Value;
                var order=io.Order(task?.Lane.Order??default);
                int at=io.Number(task?.At??0);
                bool advance=io.Flag(task?.Advance??false);
                MatchStream.Check(RidgeFelling.ValidLane(order,layout.Scale) && layout.Contains(order.X,order.Y) &&
                    layout.Contains(order.X2,order.Y2) && Find(order.Unit) is Unit u && u.Kind==Hull.Worker &&
                    u.State==Work.Fell && u.AimSite==-1 && u.Health>0 &&
                    at>=0 && at<=new RidgeFelling.Lane(order).Steps,"Invalid active clearing order.");
                if(io.Reading)
                {
                    MatchStream.Check(!laneJobs.ContainsKey(order.Unit),"Duplicate active clearing order.");
                    laneJobs.Add(order.Unit,new LaneJob(order,at) { Advance=advance });
                }
            }
            if(io.Reading)
                foreach(var worker in units)
                    if(worker.State==Work.Fell && worker.AimSite<0)
                        MatchStream.Check(laneJobs.ContainsKey(worker.Id),"Missing active clearing order.");
        }
    }
}
