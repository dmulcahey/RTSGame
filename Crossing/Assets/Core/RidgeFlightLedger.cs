#nullable enable
using System;
using static Crossing.RidgeFlightSweep;

namespace Crossing
{
    public sealed partial class Duel
    {
        // LongestLife reads GuardProjectileSpeed from a different part of
        // Duel. Bind the reserve outside Duel's unordered field initializers.
        internal static int FlightLimit => FlightLedger.Limit;

        // Never expose the simulation's array index. Each audience has its
        // own monotone, revocable launch reference. No per-round GC objects.
        private struct FlightLinks
        {
            internal long All,A,B,C,D,E,F,G,H;
            internal readonly long Get(int seat) => seat switch
            {
                0=>A,1=>B,2=>C,3=>D,4=>E,5=>F,6=>G,7=>H,
                _=>throw new ArgumentOutOfRangeException(nameof(seat))
            };
            internal void Set(int seat,long value)
            {
                switch(seat)
                {
                    case 0:A=value; break;
                    case 1:B=value; break;
                    case 2:C=value; break;
                    case 3:D=value; break;
                    case 4:E=value; break;
                    case 5:F=value; break;
                    case 6:G=value; break;
                    case 7:H=value; break;
                    default:throw new ArgumentOutOfRangeException(nameof(seat));
                }
            }
        }

        // No target handle, mutable unit or live config is retained. The
        // record order is the launch tiebreak, even across compacted holes.
        private struct GuardRound
        {
            internal int Tick,Source,Seat,Fringe,StationX,StationY,Reach;
            internal int FaceX,FaceY,AimX,AimY,AimZ;
            internal RidgeFlightPath Path;
            internal RidgeLaunchContext Launch;
            internal FlightLinks Links;
        }

        private sealed class FlightLedger
        {
            // At most one launch per field slot per tick. Do not rely on reload
            // to justify the reserve: destroyed launchers may have replacements.
            internal static readonly int Limit = checked(RidgeCapacity.Walkers*RidgeFlightPath.LongestLife);

            internal GuardRound[] rounds=Array.Empty<GuardRound>();
            internal int count;

            internal int Add(in GuardRound item)
            {
                if(count>=FlightLimit) throw new InvalidOperationException("Exhausted Guard flight reserve.");
                if(count==rounds.Length)
                    Array.Resize(ref rounds,Math.Min(FlightLimit,Math.Max(1,checked(count*2))));
                rounds[count]=item;
                return count++;
            }

            internal void Revoke(int seat)
            {
                for(int i=0;i<count;i++) rounds[i].Links.Set(seat,0);
            }
        }

        private FlightLedger? flights;

        // The same immutable scale, survey and launch inputs drive a new
        // shot and a restored one. Never take an independent endpoint from
        // disk or look up the target or the shooter's current pose on load.
        private bool FitGuard(RidgeMap map,in GuardRound round,out RidgeFlightPath path)
        {
            path=default;
            int x=round.StationX,y=round.StationY;
            if(!RidgeFlightPath.Inside(map,x,y) || !RidgeFlightPath.Inside(map,round.AimX,round.AimY) ||
                !RidgeMountGeometry.TryPatrol(Scale,sides[round.Seat],out var mount)) return false;
            var station=new Segment(x,y,map.SupportGrade(x,y),round.AimX,round.AimY,round.AimZ);
            return mount.TryAim(station,round.FaceX,round.FaceY,out var bore) &&
                RidgeFlightPath.TryGuard(map,x,y,round.Reach,GuardSpeedMmPerSecond,bore,out path);
        }

        private bool LaunchGuard(Unit source,Unit target,MapSight eyes,out Impact launch)
        {
            launch=default;
            var map=CurrentPassages;
            int x=source.MapX,y=source.MapY;
            var line=AimSurface(source.Kind,CombatBody(source),target,CombatBody(target),out int section);
            int reach=LiveFireRange(source).Radius(Config,layout,x,y,line);
            int floor=target.Kind==Hull.Dock || RidgeStats.Marine(target.Kind)
                ? RidgeCoast.Water : map.SupportGrade(target.MapX,target.MapY);
            int aim=floor+(target.Kind==Hull.Dock ? section : Scale.For(sides[target.Seat],target.Kind).Height/2);
            var item=new GuardRound
            {
                Tick=Tick, Source=source.Id, Seat=source.Seat, Fringe=Fringe(source),
                StationX=x, StationY=y, Reach=reach, FaceX=source.FaceX, FaceY=source.FaceY,
                AimX=line.TX, AimY=line.TY, AimZ=aim,
                Launch=Config.CaptureLaunch(source.Kind,VeteranBonus(source,source.Damage))
            };
            if(!FitGuard(map,item,out var path)) return false;
            // A short-range Guard can traverse to the centre of a tall
            // building yet expire before its near wall. Preserve a rejected
            // mount. For a legal but clipped bore, try the exposed sensor
            // height on that same solid face. A dock needs its own plate.
            if(target.Kind!=Hull.Dock && RidgeDesigns.Building(target.Kind) &&
                !path.AimInTravel(reach,line.TX,line.TY,aim))
            {
                int exposed=RidgeTactics.Surface(map.SupportGrade(line.TX,line.TY))+RidgeTactics.SensorHeight;
                if(aim<=floor || exposed>=aim) return false;
                item.AimZ=Math.Max(floor+1,exposed);
                if(!FitGuard(map,item,out path) || !path.AimInTravel(reach,line.TX,line.TY,item.AimZ)) return false;
            }
            item.Path=path;
            var bore=path.Ray;
            var shooter=new DisclosureQuery(this,source,eyes);
            int viewers=0;
            for(int seat=0;seat<SeatCount;seat++)
                if(InPlay(seat) && shooter.Visible(seat)) viewers|=1<<seat;

            int row=(flights??=new FlightLedger()).Add(item);
            var fact=FlightPoint(RidgeEventPhase.Launch,bore.X,bore.Y,bore.Z);
            fact.Source=source.Id;
            fact.PointBore(item.AimX-bore.X,item.AimY-bore.Y,item.AimZ-bore.Z);
            launch=new Impact(fact,viewers,row);
            return true;
        }

        // Defer serial binding until the existing ordered impact batch
        // commits. Interleaved instant shots keep the same roster ordering.
        private void PublishLaunch(BattleEvent fact,int viewers,int row)
        {
            ref var round=ref flights!.rounds[row];
            if(round.Tick!=Tick || round.Source!=fact.Source || fact.Phase!=RidgeEventPhase.Launch)
                throw new InvalidOperationException("Stale Guard launch slot.");
            AudienceEvent(fact);
            if(audience!=null) round.Links.All=audienceSerial;
            uint bits=(uint)viewers;
            while(bits!=0)
            {
                int seat=RidgeBits.TakeBit(ref bits);
                RidgeRecord(seat,fact);
                round.Links.Set(seat,shotSerial[seat]);
            }
        }

        private static BattleEvent FlightPoint(RidgeEventPhase phase,int x,int y,int z) =>
            new BattleEvent{Phase=phase,Source=-1,Target=-1,X=x,Y=y,Z=z,TX=x,TY=y,TZ=z};

        // This transient row is valid only for the immediately preceding
        // travel cut. The fraction in Hit is relative to the actual interval.
        private struct FlightStep : IComparable<FlightStep>
        {
            internal int Row,Target;
            internal double Time;
            internal Segment Span;
            internal FlightSection Section;
            internal bool Terminal;
            internal GuardBrace Failure;
            internal int CreditSource;
            public readonly int CompareTo(FlightStep other)
            {
                int order=Time.CompareTo(other.Time);
                return order!=0 ? order : Row.CompareTo(other.Row);
            }
        }

        // Validate the fitted moving body at the same authoritative travel
        // cut. Only labelled, exposed deployed supports can lose function.
        // No persistent system identity is derived from a hull ordinal.
        private RidgeImpactResult ResolveImpact(in GuardRound round,Unit victim,in FlightSection section)
        {
            ValidateFlightSection(victim,section);
            var ray=round.Path.Ray;
            var line=new RidgeShotLine(ray.X,ray.Y,ray.TX,ray.TY);
            return ResolveImpact(round.Launch,victim,line,round.Fringe);
        }

        private int ResolveFlights(CandidateGrid? index,MapSight eyes,out int changes)
        {
            var ledger=flights!;
            int count=ledger.count;
            var cut=flightContacts??throw new InvalidOperationException("Missing Guard travel cut.");
            if(cut.steps.Length<count)
                Array.Resize(ref cut.steps,Math.Min(FlightLimit,Math.Max(count,checked(cut.steps.Length*2))));
            var order=cut.steps;
            bool sorted=true;
            for(int i=0;i<count;i++)
            {
                ref var round=ref ledger.rounds[i];
                int age=Tick-round.Tick;
                if(!round.Path.Interval(age,out var step,out double duration))
                    throw new InvalidOperationException("Expired Guard round survived a travel cut.");
                bool contact=FirstFlightContact(step,round.Source,out var hit,out int target,out var section,duration);
                if(contact)
                    step=new Segment(step.X,step.Y,step.Z,RidgeFlightPath.At(step.X,step.TX,hit.Time),
                        RidgeFlightPath.At(step.Y,step.TY,hit.Time),RidgeFlightPath.At(step.Z,step.TZ,hit.Time));
                order[i]=new FlightStep
                {
                    Row=i,Target=target,Section=section,Time=contact ? hit.Elapsed : duration,Span=step,
                    Terminal=contact || age==round.Path.Steps
                };
                if(i!=0 && order[i].Time<order[i-1].Time) sorted=false;
            }
            if(!sorted) Array.Sort(order,0,count);
            // All contacts see the same pre-casualty cut, including a
            // simultaneous attacker's last shot. Only one crosses zero.
            // A lethal contact can grant at most one credit. Pack IDs into
            // the visited prefix in impact order before retiring the rounds.
            // The step scratch survives compaction and this tick's launches.
            int keep=0,credits=0;
            changes=0;
            for(int i=0;i<count;i++)
            {
                ref var step=ref order[i];
                ref var round=ref ledger.rounds[step.Row];
                var span=step.Span;
                var end=FlightPoint(RidgeEventPhase.Expire,span.TX,span.TY,span.TZ);
                Unit? victim=null;
                if(step.Target>0)
                {
                    victim=Find(step.Target)??throw new InvalidOperationException("Missing swept contact.");
                    var result=ResolveImpact(round,victim,step.Section);
                    end.Phase=RidgeEventPhase.Impact;
                    end.Target=victim.Id;
                    end.Damage=result.HullDamage;
                    end.Outcome=result.Outcome;
                    if(step.Section.Brace!=GuardBrace.None)
                    {
                        // A support intercepts the round before the hull. A
                        // stopped hit never creates a failure or service bill.
                        // Every simultaneous hit sees the same intact posture.
                        var side=step.Section.Brace;
                        if(!RidgeCombatProfile.ValidBraces(victim.Kind,side) || side==GuardBrace.Both || !victim.Detail.Deployed)
                            throw new InvalidOperationException("Guard contact does not match its posture.");
                        end.Outcome=RidgeImpactOutcome.ZeroHull;
                        if(end.Damage>0 && (victim.Detail.DamagedBraces&side)==0)
                        {
                            step.Failure=end.Brace=side;
                            changes=i+1;
                            end.Outcome=RidgeImpactOutcome.BraceHit;
                        }
                        end.Damage=0;
                    }
                    else if(end.Damage>0)
                    {
                        end.Lethal=victim.Pending<victim.Health && victim.Pending+end.Damage>=victim.Health;
                        victim.Pending+=end.Damage;
                        if(index!=null) index.MarkWounded(units.Hot.Rank(victim.Row));
                        if(end.Lethal)
                        {
                            GridSalvage(round.Seat,victim);
                            if(Config.Progression && Hostile(round.Seat,victim.Seat))
                                order[credits++].CreditSource=round.Source;
                        }
                    }
                }
                PublishTravel(ref round,step,end,victim,eyes);
                if(step.Terminal) round.Source=0;
            }
            for(int i=0;i<count;i++)
            {
                if(ledger.rounds[i].Source==0) continue;
                if(keep!=i) ledger.rounds[keep]=ledger.rounds[i];
                ++keep;
            }
            ledger.count=keep;
            return credits;
        }

        // The swept rows survive until every firing decision has used the
        // old posture. Commit the ordered prefix before health and service.
        // Multiple strikes on one support cost one repair, including ties.
        private void CommitBraceFailures(int through)
        {
            var order=flightContacts!.steps;
            for(int i=0;i<through;i++)
            {
                ref readonly var step=ref order[i];
                if(step.Failure==GuardBrace.None) continue;
                var target=Find(step.Target)??throw new InvalidOperationException("Missing struck Guard.");
                var d=target.Detail;
                if((d.DamagedBraces&step.Failure)!=0) continue;
                d.DamagedBraces|=step.Failure;
                target.Detail=d;
            }
        }

        private void CommitFlightCredits(int count)
        {
            var order=flightContacts!.steps;
            for(int i=0;i<count;i++)
                if(Find(order[i].CreditSource) is Unit gun) RidgeCredit(gun);
        }

        // Only ordered commands and completed ticks commit sight loss.
        // A view, seek or restore can refresh knowledge without mutating links.
        // Persist the break immediately: an unobserved same-tick stand-down
        // followed by redeployment must survive even a bare checkpoint.
        private void CommitKnowledge()
        {
            if(!Config.Fog || flights is not { count: >0 } ledger)
            {
                PrepareKnowledge();
                return;
            }
            // Acquisitions increment both counts. A lost contact changes
            // their difference, including when another contact replaces it.
            static long Losses(Sightings? s) => s==null ? -1 : s.Serial-s.Current.Active.Length;
            FlightLinks prior=default;
            for(int seat=0;seat<SeatCount;seat++) prior.Set(seat,Losses(sightings?[seat]));
            PrepareKnowledge();
            for(int seat=0;seat<SeatCount;seat++)
            {
                var viewer=sightings![seat]!;
                bool lost=Losses(viewer)!=prior.Get(seat);
                if(!lost && Phase==RidgePhase.Command) continue;
                // Without losses only new launches need an end-of-tick check.
                for(int i=ledger.count-1;i>=0;i--)
                {
                    ref var round=ref ledger.rounds[i];
                    if(!lost && round.Tick!=Tick) break;
                    long link=round.Links.Get(seat);
                    if(link!=0 && !FlightSight(viewer,seat,round,link)) round.Links.Set(seat,0);
                }
            }
        }

        private static bool FlightSight(Sightings viewer,int seat,in GuardRound round,long link) =>
            seat==round.Seat || viewer.Current.TryGetValue(round.Source,out var seen) &&
            seen.Owner==round.Seat && seen.Kind==Hull.Patrol && seen.After<link;

        private void PublishTravel(ref GuardRound round,in FlightStep step,BattleEvent end,Unit? victim,MapSight eyes)
        {
            var s=step.Span;
            bool travelled=s.X!=s.TX || s.Y!=s.TY || s.Z!=s.TZ;
            var segment=new BattleEvent
            {
                Source=-1,Target=-1,Phase=RidgeEventPhase.Segment,LaunchSerial=round.Links.All,
                X=s.X,Y=s.Y,Z=s.Z,TX=s.TX,TY=s.TY,TZ=s.TZ
            };
            if(travelled) AudienceEvent(segment);
            if(step.Terminal)
            {
                end.LaunchSerial=round.Links.All;
                AudienceEvent(end);
            }
            // Recheck both the shooter and contact independently. Never
            // connect a later observation to a launch across a gap, disclose
            // a hidden contact point, or name an unseen source by its path.
            var gun=Find(round.Source);
            eyes.Grid?.VolleyOrigins(this);
            for(int seat=0;seat<SeatCount;seat++)
            {
                if(!InPlay(seat)) continue;
                long link=round.Links.Get(seat);
                bool struck=victim!=null && new DisclosureQuery(this,victim,eyes).Visible(seat);
                bool follow=link!=0 && (!Config.Fog ||
                    gun!=null && FlightSight(sightings![seat]!,seat,round,link) &&
                    new DisclosureQuery(this,gun,eyes).Visible(seat) &&
                    TravelVisible(seat,s,eyes));
                if(!follow || victim!=null && !struck)
                {
                    if(link!=0) round.Links.Set(seat,0);
                    if(struck)
                    {
                        var neutral=end;
                        neutral.LaunchSerial=0;
                        neutral.X=neutral.TX=victim!.MapX;
                        neutral.Y=neutral.TY=victim.MapY;
                        neutral.Z=neutral.TZ=RidgeStats.Marine(victim.Kind) ? RidgeCoast.Water :
                            CurrentPassages.SupportGrade(victim.MapX,victim.MapY);
                        RidgeRecord(seat,neutral);
                    }
                    continue;
                }
                if(travelled)
                {
                    segment.LaunchSerial=link;
                    RidgeRecord(seat,segment);
                }
                if(step.Terminal)
                {
                    end.LaunchSerial=link;
                    RidgeRecord(seat,end);
                }
            }
        }

        // A grant at several points does not authorize the path between them.
        // Reuse the current observer window and ownership filters. Intersect
        // each sensor disc with the segment, then extend only a connected
        // prefix whose complete sight fan is clear. A change of observer is
        // legal, including two closed intervals meeting at one point.
        private bool TravelVisible(int seat,Segment s,MapSight eyes)
        {
            if(!SeesPoint(seat,s.X,s.Y,eyes)) return false;
            int dx=s.TX-s.X,dy=s.TY-s.Y;
            if(!Config.Fog || dx==0 && dy==0) return true;
            int cx=s.X+dx/2,cy=s.Y+dy/2;
            if(!SeesPoint(seat,s.TX,s.TY,eyes) || !SeesPoint(seat,cx,cy,eyes)) return false;
            var nearby=eyes.Near((cx,cy,(Math.Max(Math.Abs(dx),Math.Abs(dy))+1)/2));
            return TravelCovered(seat,s,nearby,ProposalTerrain(seat),0,1);
        }

        // A segment's observer and target heights come from the same
        // passage state, even while one seat remembers an intact deck.
        private int TravelSight(RidgeMap line,in SensorOrigin o,int high)
        {
            var range=o.Sensor.Range;
            return range.Limit>range.Radius
                ? RidgeTactics.GradedSight(Config,line.SupportGrade(o.X,o.Y),high,range.Radius)
                : range.Radius;
        }

        private bool TravelCovered(int seat,Segment s,MapSight eyes,RidgeMap? proposal,double left,double right)
        {
            int dx=s.TX-s.X,dy=s.TY-s.Y;
            var line=proposal??CurrentPassages;
            var heights=line.FanHeight(s.X+left*dx,s.Y+left*dy,s.X+right*dx,s.Y+right*dy);
            double start=left;
            while(start<right)
            {
                double next=start;
                var scan=new ObserverScan(this,seat,eyes,personal:proposal!=null);
                while(scan.Next(out var o,out _))
                {
                    if(Extend(line,o.X,o.Y,TravelSight(line,o,heights.High))) return true;
                }
                for(uint bits=(uint)ObservationMask(seat);bits!=0;)
                {
                    int owner=RidgeBits.TakeBit(ref bits);
                    var map=ProposalTerrain(owner)??CurrentPassages;
                    if(ServiceSensor(owner,false) is {} a && Extend(map,a.X,a.Y,a.Radius) ||
                       ShopSensor(owner,false) is {} b && Extend(map,b.X,b.Y,b.Radius)) return true;
                }
                if(next==start) break;
                start=next;

                bool Extend(RidgeMap map,int x,int y,int radius)
                {
                    double u=s.X-x,v=s.Y-y,length=(double)dx*dx+(double)dy*dy;
                    double cross=u*dy-v*dx,disc=(double)radius*radius*length-cross*cross;
                    if(disc<0) return false;
                    double centre=-u*dx-v*dy,half=Math.Sqrt(disc);
                    if((centre-half)/length>start) return false;
                    double end=Math.Min(right,(centre+half)/length);
                    if(end>next && map.SightFan(x,y,s.X+start*dx,s.Y+start*dy,s.X+end*dx,s.Y+end*dy))
                        next=end;
                    return next==right;
                }
            }
            // A crest or facade can split a sensor's disc. Retry smaller
            // fans at the terrain mesh scale. Ambiguity never grants sight.
            if((right-left)*(Math.Abs(dx)+Math.Abs(dy))<=RidgeMap.ReliefPitch/2) return false;
            double middle=(start+right)*.5;
            return TravelCovered(seat,s,eyes,proposal,start,middle) &&
                TravelCovered(seat,s,eyes,proposal,middle,right);
        }
    }

    public sealed partial class RidgeMap
    {
        internal bool InlandBounds(int l,int t,int r,int b) =>
            l>=RidgeLayout.OriginX-LandMargin && r<=RidgeLayout.OriginX+LandMargin && t>ShelfTop && b<=Bottom;

        // Enclose the whole visible strip. The inland mesh and coastal
        // cuts have separate height grids meeting at the survey seams.
        internal (int Low,int High) FanHeight(double x,double y,double tx,double ty) =>
            FanBox((int)Math.Floor(Math.Min(x,tx)),(int)Math.Floor(Math.Min(y,ty)),
                (int)Math.Ceiling(Math.Max(x,tx)),(int)Math.Ceiling(Math.Max(y,ty)));

        // An oblique crossing can leave both far corners of the chart
        // box entirely open. Test the steel's axes too, rounding odd
        // strip widths outwards by at most half a wire millimetre.
        private static bool MeetsFan(in TidalSpan deck,int l,int t,int r,int b)=>
            deck.Overlap(l,t,r,b) && deck.Contains((l+(double)r)*.5,(t+(double)b)*.5,
                (r-l+1)/2,(b-t+1)/2);

        private (int Low,int High) FanBox(int l,int t,int r,int b)
        {
            int lo=int.MaxValue,hi=int.MinValue;
            int west=RidgeLayout.OriginX-LandMargin,east=RidgeLayout.OriginX+LandMargin;
            if(r>=west && l<=east && b>=ShelfTop)
            {
                int u=Math.Max(west,l),v=Math.Min(east,r),top=Math.Max(t,ShelfTop);
                int h=ReliefSurface.Sample((u+v)/2,(top+b)/2);
                int delta=FanRise((v-u+1)/2+(b-top+1)/2,u,top,v,b);
                lo=h-delta; hi=h+delta;
            }
            if(l<west) Slope(l,t,Math.Min(west,r),b);
            if(r>east) Slope(Math.Max(l,east),t,r,b);
            if(t<=ShelfTop && r>=west && l<=east)
                Slope(Math.Max(l,west),t,Math.Min(r,east),Math.Min(ShelfTop,b));
            foreach(ref readonly var span in TidalSpans)
            {
                if(!MeetsFan(span,l,t,r,b)) continue;
                // The blocking slab is continuous. Round outwards to
                // enclose grazing rays as well as integer support samples.
                int x=Math.Max(l,span.Left),y=Math.Max(t,span.Top);
                int tx=Math.Min(r,span.Right),ty=Math.Min(b,span.Bottom);
                double nw=span.Elevation(x,y),ne=span.Elevation(tx,y);
                double sw=span.Elevation(x,ty),se=span.Elevation(tx,ty);
                int highest=(int)Math.Ceiling(Math.Max(Math.Max(nw,ne),Math.Max(sw,se)));
                int lowest=(int)Math.Floor(Math.Min(Math.Min(nw,ne),Math.Min(sw,se)));
                // The plane ends at the abutments, even when the clipped
                // world rectangle extends past both inclined end plates.
                hi=Math.Max(hi,Math.Min(highest,Math.Max(span.StartHeight,span.EndHeight)));
                lowest=Math.Max(lowest,Math.Min(span.StartHeight,span.EndHeight));
                if(span.Contains(l,t) && span.Contains(r,t) && span.Contains(l,b) && span.Contains(r,b))
                    lo=lowest;
                else lo=Math.Min(lo,lowest);
            }
            // The raw terrain bounds remain conservative for wet strips
            // after applying the same monotone clamp as the point query.
            return (RidgeTactics.Surface(lo),RidgeTactics.Surface(hi));

            void Slope(int x,int y,int tx,int ty)
            {
                var band=Coast.FanSlope(x,y,tx,ty);
                lo=Math.Min(lo,band.Low); hi=Math.Max(hi,band.High);
            }
        }

        // Every triangle splits a cell along its NW–SE diagonal. Its two
        // axis gradients are edge differences divided by pitch. Bound the
        // L1 displacement with the actual intersecting cells, including
        // carved tidal beds and steep cliffs, before granting visibility.
        private int FanRise(int span,int l,int t,int r,int b)
        {
            if(span==0) return 0;
            var grid=ReliefSurface;
            int left=(l-grid.Left)/ReliefPitch, right=(r-grid.Left)/ReliefPitch;
            int top=(t-grid.Top)/ReliefPitch, bottom=(b-grid.Top)/ReliefPitch;
            int rise=0;
            for(int row=top;row<=bottom;row++)
            {
                int a=grid.Height(left,row),c=grid.Height(left,row+1);
                rise=Math.Max(rise,Math.Abs(c-a));
                for(int col=left+1;col<=right+1;col++)
                {
                    int next=grid.Height(col,row),below=grid.Height(col,row+1);
                    rise=Math.Max(rise,Math.Max(Math.Abs(next-a),Math.Abs(below-c)));
                    rise=Math.Max(rise,Math.Abs(below-next));
                    a=next; c=below;
                }
            }
            // Opposite signs can round the two wire samples away from
            // zero at exact half-mm ties. Flat intervals need no padding.
            return rise==0 ? 0 : checked((int)((long)span*rise/ReliefPitch)+1);
        }

        internal bool SightFan(int x,int y,double ax,double ay,double bx,double by)
        {
            int l=(int)Math.Floor(Math.Min(x,Math.Min(ax,bx))),t=(int)Math.Floor(Math.Min(y,Math.Min(ay,by)));
            int r=(int)Math.Ceiling(Math.Max(x,Math.Max(ax,bx))),b=(int)Math.Ceiling(Math.Max(y,Math.Max(ay,by)));
            if(!Walls(terrain,terrainIndex,false) || !Walls(footprints,footprintIndex,true)) return false;
            if(!Discs(Timber,true)) return false;
            if(WreckIndex is {} wrecks)
            {
                if(ax==bx && ay==by && ax==(int)ax && ay==(int)ay)
                {
                    if(!WreckSight(x,y,(int)ax,(int)ay)) return false;
                }
                else if(!Discs(wrecks,false)) return false;
            }
            bool inland=InlandBounds(l,t,r,b);
            var decks=TidalSpans;
            int deck=-1;
            bool nearby=false,multiple=false;
            for(int i=0;i<decks.Length;i++)
            {
                ref readonly var crossing=ref decks[i];
                if(!MeetsFan(crossing,l,t,r,b)) continue;
                nearby=true;
                if(!inland) break;
                if(!FanHits(
                    (crossing.Along(x,y),crossing.Across(x,y)),
                    (crossing.Along(ax,ay),crossing.Across(ax,ay)),
                    (crossing.Along(bx,by),crossing.Across(bx,by)),
                    0,-crossing.HalfWidth,(int)Math.Ceiling(crossing.Length),crossing.HalfWidth)) continue;
                if(deck>=0) { multiple=true; break; }
                deck=i;
            }
            if(inland && deck>=0 && !multiple &&
                DeckSightFan(decks[deck],x,y,ax,ay,bx,by,l,t,r,b)) return true;
            if(inland && !nearby)
            {
                // At fraction u, every ray differs from the centre ray
                // by at most u*span in L1. Lower its target by BOTH the
                // maximum target drop and the maximum intervening rise.
                // ReliefClear then checks the same exact mesh crossings.
                int cx=(int)Math.Round((ax+bx)*.5),cy=(int)Math.Round((ay+by)*.5);
                int span=(int)Math.Ceiling(Math.Max(Math.Abs(ax-cx)+Math.Abs(ay-cy),
                    Math.Abs(bx-cx)+Math.Abs(by-cy)));
                int debit=2*FanRise(span,l,t,r,b);
                return debit<RidgeTactics.SensorHeight && ReliefClear(x,y,cx,cy,debit);
            }
            int eye=RidgeTactics.Surface(SupportGrade(x,y)),target=FanHeight(ax,ay,bx,by).Low;
            return Band(0,1);

            // Enclose each ruled strip by its four corners. A dry edge
            // inside the water prefix is a blocker even on a grazing ray.
            bool Band(double a,double z)
            {
                double ux=Math.Min(ax,bx)-x,vx=Math.Max(ax,bx)-x;
                double uy=Math.Min(ay,by)-y,vy=Math.Max(ay,by)-y;
                int left=(int)Math.Floor(x+Math.Min(a*ux,z*ux)),right=(int)Math.Ceiling(x+Math.Max(a*vx,z*vx));
                int top=(int)Math.Floor(y+Math.Min(a*uy,z*uy)),bottom=(int)Math.Ceiling(y+Math.Max(a*vy,z*vy));
                int high=FanBox(left,top,right,bottom).High;
                if(high<eye+RidgeTactics.SensorHeight+(target-eye)*(eye<target ? a : z)) return true;
                if((z-a)*Math.Max(r-l,b-t)<=ReliefPitch/2) return false;
                double m=(a+z)*.5;
                return Band(a,m) && Band(m,z);
            }

            // A stem can be wholly inside this fan even when the observer
            // sees both ends and the midpoint. Test the three edges against
            // each candidate disc, then test the centre for full enclosure.
            bool Discs(RidgeTileRanges index,bool timber)
            {
                int? minimum=null;
                foreach(int i in new RidgeTileRanges.Candidates(index,l,t,r,b))
                {
                    var box=index.Boxes[i];
                    if(!RidgeTileRanges.Meets(box,(l,t,r,b))) continue;
                    var body=Stem(box);
                    int cx=body.X,cy=body.Y;
                    double radius=body.Radius+(timber ? .5 : 0),sq=radius*radius;
                    if(RidgeFleet.SegmentDistanceSquared(cx,cy,x,y,ax,ay)>sq &&
                       RidgeFleet.SegmentDistanceSquared(cx,cy,x,y,bx,by)>sq &&
                       RidgeFleet.SegmentDistanceSquared(cx,cy,ax,ay,bx,by)>sq &&
                       !FanHits((x,y),(ax,ay),(bx,by),cx,cy,cx,cy)) continue;
                    if(timber)
                    {
                        if(Standing(body)) return false;
                        continue;
                    }
                    if(cx==x && cy==y) continue;
                    // A chassis below both the observer and the lowest
                    // possible target cannot cut any ray. TravelCovered
                    // retries smaller strips when a wider interval fails.
                    minimum??=Math.Min(RidgeTactics.Surface(SupportGrade(x,y)),
                        RidgeTactics.Surface(FanHeight(ax,ay,bx,by).Low))+RidgeTactics.SensorHeight;
                    if(WreckTop(cx,cy)>=minimum.Value) return false;
                }
                return true;
            }

            bool Walls((int L,int T,int R,int B)[] boxes,Battlefield.WallIndex? index,bool sites)
            {
                var rows=index==null ? default : new Battlefield.WallIndex.Rows(index,l,t,r,b);
                for(int i=0;i<boxes.Length;i++)
                {
                    if(index!=null && (i=rows.Next())==boxes.Length) break;
                    var w=boxes[i];
                    if(r<w.L || l>w.R || b<w.T || t>w.B) continue;
                    if(sites && i<Structures.Length)
                    {
                        var site=Structures.Span[i];
                        var o=site.ToLocal(x,y); var a=site.ToLocal(ax,ay); var z=site.ToLocal(bx,by);
                        int hx=site.LocalHalfX,hy=site.LocalHalfY;
                        // SightEndpoint exempts the eye at a building's
                        // centre, and a whole strip on the same near face.
                        if(o==(0,0) || site.Kind==Hull.Dock && site.Contains(x,y)) continue;
                        if(RidgeBody.RoundRadius(site.Kind,hx,hy)==0 &&
                           (Face(o.X,a.X,z.X,a.Y,z.Y,hx,hy,site.Rounding) ||
                            Face(o.Y,a.Y,z.Y,a.X,z.X,hy,hx,site.Rounding))) continue;
                        if(FanHits(o,a,z,-hx,-hy,hx,hy)) return false;
                    }
                    else if(FanHits((x,y),(ax,ay),(bx,by),w.L,w.T,w.R,w.B)) return false;
                }
                return true;
            }

            static bool Face(double eye,double a,double z,double u,double v,int m,int n,double margin) =>
                Math.Max(Math.Abs(u),Math.Abs(v))<=n+margin &&
                (eye>m+.5 && Math.Min(a,z)>=m-margin || eye< -m-.5 && Math.Max(a,z)<=-m+margin);
        }

        // When all three corners are on one convex slab, the entire fan
        // rides its affine grade. Bound the two rounded wire heights and
        // compare clearance against the terrain under the fan itself.
        private bool DeckSightFan(TidalSpan deck,int x,int y,double ax,double ay,double bx,double by,
            int left,int top,int right,int bottom)
        {
            if(!deck.Contains(x,y) || !deck.Contains(ax,ay) || !deck.Contains(bx,by)) return false;
            const int clearance=RidgeTactics.SensorHeight-2;
            if(Math.Min(deck.Elevation(x,y),Math.Min(deck.Elevation(ax,ay),deck.Elevation(bx,by)))+
                clearance<=RidgeCoast.Water) return false;
            var grid=ReliefSurface;
            const int pitch=ReliefPitch;
            for(int row=(top-grid.Top)/pitch;row<=(bottom-grid.Top)/pitch;row++)
            for(int col=(left-grid.Left)/pitch;col<=(right-grid.Left)/pitch;col++)
            {
                int u=grid.Left+col*pitch,v=grid.Top+row*pitch;
                double nw=grid.Height(col,row)-deck.Elevation(u,v);
                double ne=grid.Height(col+1,row)-deck.Elevation(u+pitch,v);
                double sw=grid.Height(col,row+1)-deck.Elevation(u,v+pitch);
                double se=grid.Height(col+1,row+1)-deck.Elevation(u+pitch,v+pitch);
                if(Math.Max(nw,Math.Max(ne,se))>=clearance && !ClearPatch(u,v,nw,ne-nw,se-ne,true) ||
                   Math.Max(nw,Math.Max(sw,se))>=clearance && !ClearPatch(u,v,nw,se-sw,sw-nw,false))
                    return false;
            }
            return true;

            bool ClearPatch(int u,int v,double height,double riseX,double riseY,bool north)
            {
                // Clip the fan to the survey's NW–SE terrain triangle.
                // The difference between planes peaks on a clipped vertex,
                // including when the fan collapses to a single oblique ray.
                Span<(double X,double Y)> first=stackalloc (double,double)[8];
                Span<(double X,double Y)> second=stackalloc (double,double)[8];
                first[0]=(x-u,y-v);
                first[1]=(ax-u,ay-v);
                first[2]=(bx-u,by-v);
                int count=Clip(first[..3],second,-1,0,0);
                count=Clip(second[..count],first,1,0,pitch);
                count=Clip(first[..count],second,0,-1,0);
                count=Clip(second[..count],first,0,1,pitch);
                count=Clip(first[..count],second,north ? -1 : 1,north ? 1 : -1,0);
                foreach(var p in second[..count])
                    if(height+(riseX*p.X+riseY*p.Y)/pitch>=clearance) return false;
                return true;
            }

            static int Clip(ReadOnlySpan<(double X,double Y)> input,Span<(double X,double Y)> output,
                int normalX,int normalY,int bound)
            {
                if(input.IsEmpty) return 0;
                // Round outward at contacts. The height margin above also
                // covers support rounding and arithmetic at millimetre ties.
                const double padding=0.000001;
                double Distance((double X,double Y) p) => bound+padding-normalX*p.X-normalY*p.Y;
                int count=0;
                var prior=input[^1];
                double a=Distance(prior);
                foreach(var point in input)
                {
                    double b=Distance(point);
                    if((a>=0)!=(b>=0))
                    {
                        double f=a/(a-b);
                        output[count++]=(prior.X+(point.X-prior.X)*f,prior.Y+(point.Y-prior.Y)*f);
                    }
                    if(b>=0) output[count++]=point;
                    prior=point;
                    a=b;
                }
                return count;
            }
        }

        // A box touches the fan if an edge enters it or the fan encloses
        // it. Use Battlefield's half-mm closed boundary in the wall's frame.
        private static bool FanHits((double X,double Y) o,(double X,double Y) a,(double X,double Y) b,
            int l,int t,int r,int d)
        {
            if(Edge(o,a) || Edge(o,b) || Edge(a,b)) return true;
            double i=Side(o,a),j=Side(a,b),k=Side(b,o);
            return i>0 && j>0 && k>0 || i<0 && j<0 && k<0;

            bool Edge((double X,double Y) p,(double X,double Y) q)
            {
                double enter=0,leave=1;
                return Battlefield.Clip(p.X,q.X-p.X,l,r,ref enter,ref leave) &&
                    Battlefield.Clip(p.Y,q.Y-p.Y,t,d,ref enter,ref leave);
            }
            double Side((double X,double Y) p,(double X,double Y) q) =>
                (q.X-p.X)*((t+d)*.5-p.Y)-(q.Y-p.Y)*((l+r)*.5-p.X);
        }
    }

    public sealed partial class RidgeCoast
    {
        internal (int Low,int High) FanSlope(int l,int t,int r,int b)
        {
            if(OpenWater(l,t,r,b)) return (Water,Water);
            var dry=DryBounds(l,t,r,b);
            bool wet=WaterIndex.Intersects((l,t,r,b)) || IntersectsCut(l,t,r,b,false);
            return wet ? (Math.Min(Water,dry.Low),Math.Max(Water,dry.High)) : dry;
        }
    }
}
