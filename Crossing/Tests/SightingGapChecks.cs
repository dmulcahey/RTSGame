#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal (int Worker,int Patient) SightVolleyRepair()
        {
            var worker=units.Single(u=>u.Seat==0 && u.Kind==Hull.Worker && u.State==Work.Repair);
            return (worker.Id,worker.RepairId);
        }

        internal bool AtSightVolleyRepair(int worker,int patient) =>
            Find(worker) is {Seat:0,Kind:Hull.Worker,State:Work.Repair} repair && repair.RepairId==patient &&
            Find(patient) is {Seat:0,Kind:Hull.Worker} target && target.Health==target.Maximum-7 &&
            units.Count(u=>u.Kind==Hull.Patrol)==14*5 && units.Count(u=>u.Kind==Hull.Patrol && u.Health==1)==1;

        private sealed partial class CandidateGrid
        {
            // Compare both copies of the dirty input against the live
            // actor. An unchanged report can hide a stale observer range.
            internal bool CurrentEye(Duel game,int i,in EyeState row)
            {
                var actor=game.units[i];
                int key=ObserverEligible(actor) && game.InPlay(actor.Seat) ? game.FieldSensor(actor).Key : -1;
                var direct=new EyeState(actor,actor.MapX,actor.MapY,key);
                return row.Id==actor.Id && row.Seat==actor.Seat && row.Kind==actor.Kind &&
                    !row.Changed(direct) && row.Deployed==direct.Deployed && MatchesOrigin(actor,i) &&
                    sensorX[i]==row.X && sensorY[i]==row.Y && sensorKeys[i]==key;
            }

            // The resolver records each intended seat before dispatch. A
            // skipped seat may retain any payload, but never a header bit.
            // Recompute opened seats from the written words as a second check.
            private bool PointHeaders(int seats,out long bytes)
            {
                bytes=0;
                var batches=points!.Batches.Rows;
                for(int b=0;b<batches.Length;b++)
                {
                    var block=batches[b];
                    ref readonly var work=ref points.Work[b];
                    if(work.IntendedSeats!=work.ChangedSeats) return false;
                    // Rebuild the paint audience from the actual actor owner.
                    int owners=0;
                    if(points.Collect)
                    {
                        uint words=block.Words;
                        while(words!=0)
                        {
                            int word=(block.Start>>5)+RidgeBits.TakeBit(ref words);
                            uint ranks=points.Paint[word];
                            while(ranks!=0)
                                owners|=1<<owner.units[(word<<5)+RidgeBits.TakeBit(ref ranks)].Seat;
                        }
                    }
                    if(work.PaintOwners!=owners) return false;
                    int opened=0;
                    for(int seat=0;seat<seats;seat++)
                    {
                        var rows=PointRows(seat);
                        bool active=(work.IntendedSeats&(1u<<seat))!=0,any=false;
                        uint mask=block.Words;
                        while(mask!=0)
                        {
                            int i=(block.Start>>5)+RidgeBits.TakeBit(ref mask);
                            int page=i>>5;
                            bool used=active && rows[summary+i]!=0;
                            if(used!=((rows[roots+page]&(1u<<(i&31)))!=0) ||
                                used && roots!=0 && (rows[page>>5]&(1u<<(page&31)))==0) return false;
                            any|=used;
                            if(active) opened++;
                        }
                        if(active!=any) return false;
                    }
                    if(opened!=work.OpenedWords) return false;
                    bytes+=(long)opened*sizeof(uint);
                }
                return true;
            }

            internal void CheckPointHeaders(int seats,long before,bool requireTail=false)
            {
                if(!PointHeaders(seats,out long expected) || PointVisitBytes-before!=expected)
                    throw new InvalidOperationException("Missing point header or redundant seat scan.");
                CheckObserverOrder(seats,requireTail);
            }

            // Rebuild the reverse scatter independently from live actors
            // and occupied words. Equal disclosure can hide a different
            // witness and leave the next cut with a different hint.
            private void CheckObserverOrder(int seats,bool requireTail)
            {
                static bool Matches(List<int> order,int head,ReadOnlySpan<int> links)
                {
                    for(int j=order.Count-1;j>=0;j--)
                    {
                        int i=head-1;
                        if((uint)i>=(uint)links.Length || i!=order[j]) return false;
                        head=links[i];
                    }
                    return head==0;
                }
                var index=owner.dependencies.Knowledge!;
                var pass=points!;
                var next=pass.NextObserver.Span.Slice(0,positionCount);
                var expected=new Dictionary<(int Pair,bool Moved),List<int>>();
                var seen=new HashSet<int>();
                for(int cell=0;cell<width*height;cell++)
                {
                    if((pass.Grouped[cell>>5]&(1u<<(cell&31)))==0) continue;
                    int p=heads[cell],occupants=0;
                    while(p!=0)
                    foreach(ref readonly var entry in Range(links.Span,ref p))
                    for(int bit=0;bit<32;bit++)
                    {
                        if((entry.Bits&(1u<<bit))==0) continue;
                        int i=(entry.Word<<5)+bit;
                        var actor=owner.units[i];
                        if(!ObserverEligible(actor) || !owner.InPlay(actor.Seat)) continue;
                        if(!seen.Add(i) || Row(actor.MapY)*width+Column(actor.MapX)!=cell)
                            throw new InvalidOperationException("Duplicate or displaced knowledge origin.");
                        int pair=cell*seats+actor.Seat;
                        if((occupants&(1<<actor.Seat))==0)
                        {
                            occupants|=1<<actor.Seat;
                            expected.Add((pair,false),new List<int>());
                            expected.Add((pair,true),new List<int>());
                        }
                        expected[(pair,index.Origins[i].Exposure==index.Generation)].Add(i);
                    }
                    if(occupants!=pass.CellOwners[cell].Occupants)
                        throw new InvalidOperationException("Missing knowledge owner.");
                }
                foreach(var item in expected)
                {
                    var pair=pass.Groups[item.Key.Pair];
                    int head=item.Key.Moved ? pair.Changed.Head : pair.Still.Head;
                    if(!Matches(item.Value,head,next))
                        throw new InvalidOperationException("Observer order differs from reverse scatter.");
                    if(item.Value.Contains(positionCount-1) &&
                        (Matches(item.Value,head,next.Slice(0,positionCount-1)) ||
                         Matches(item.Value,positionCount+1,next)))
                        throw new InvalidOperationException("Accepted a short or out-of-range observer link.");
                }
                if(requireTail && !seen.Contains(positionCount-1))
                    throw new InvalidOperationException("Last observer rank was not exercised.");
            }

            // The previous mask drives revocation, even when the current
            // ray fails. Check it independently before any seat commits.
            internal bool VerifyPrior;
            partial void CheckPriorAudience(Duel game,int i,int previous)
            {
                if(!VerifyPrior) return;
                int mask=0;
                for(int seat=0;seat<game.SeatCount;seat++)
                    if((game.KnownMembers(seat,i/PublicationWidth)&(1UL<<(i%PublicationWidth)))!=0)
                        mask|=1<<seat;
                if(previous!=mask)
                    throw new InvalidOperationException($"Previous disclosure differs at row {i}: {previous} vs {mask}.");
            }

            // Exercise the same bounds used by the ordered point search.
            // One eye has an exact answer before terrain occlusion. Mixed
            // groups may overestimate, but must never lose a reachable row.
            internal static void CheckGradeEnvelope(Duel game)
            {
                var rules=game.Config;
                var map=game.CurrentPassages;
                int toe=RidgeLayout.OriginX+RidgeLayout.InnerToe;
                int crest=RidgeLayout.OriginX+RidgeLayout.InnerCrest;
                int range=crest-toe;
                int outer=RidgeTactics.MaximumSight(rules,range);
                int rejected=0;
                foreach(int y in new[]{RidgeLayout.SouthY,RidgeLayout.MinY,map.ShelfTop,map.Top})
                foreach(int x in new[]{toe,crest})
                {
                    EyeGroup group=default;
                    group.Prepend(group.Head,x,y,range,map.SupportGrade(x,y),outer);
                    foreach(int offset in new[]{range-1,range,range+1,outer,outer+1})
                    foreach(int sign in new[]{-1,1})
                    {
                        int tx=x+sign*offset;
                        int grade=int.MinValue;
                        long bound=group.ReachSquared(game,tx,y,ref grade);
                        int exact=RidgeTactics.Elevated(rules,map,x,y,tx,y,range);
                        if((bound>=0)!=(exact>=offset) || bound>=0 && bound!=(long)exact*exact)
                            throw new InvalidOperationException("Single-eye grade boundary disagrees with terrain.");
                        if(bound<0 && offset<=outer) rejected++;
                    }
                }
                CheckPointRange(game,toe,crest,range);
                if((outer>range)!=(rejected>0))
                    throw new InvalidOperationException("Missed the level-ground rejection control.");

                int row=RidgeLayout.SouthY;
                int shorter=range-1;
                {
                    // Probe the actual grade, including the shorter eye.
                    row-=map.Spine;
                    int edge=RidgeLayout.OriginX+map.LandMargin;
                    for(;crest<edge;crest+=RidgeMap.ReliefGrid.Pitch)
                    {
                        // The shortest eye is also enlarged downhill. Check
                        // both actual target stations, clamping submerged
                        // samples to the free surface used for eye height.
                        int level=Math.Max(RidgeCoast.Water,map.SupportGrade(crest,row));
                        int shortAt=crest-RidgeTactics.MaximumSight(rules,shorter);
                        if(level-Math.Max(RidgeCoast.Water,map.SupportGrade(shortAt,row))>=RidgeLayout.FirstRise &&
                            level-Math.Max(RidgeCoast.Water,map.SupportGrade(crest-outer,row))>=RidgeLayout.FirstRise) break;
                    }
                    if(crest>=edge) throw new InvalidOperationException("Missing full-rise relief control.");
                }
                int eye=crest-range/2;
                foreach(bool split in new[]{false,true})
                foreach(bool reverse in new[]{false,true})
                {
                    EyeGroup group=default;
                    void Add(int x,int radius) => group.Prepend(group.Head,x,row,radius,
                        map.SupportGrade(x,row),RidgeTactics.MaximumSight(rules,radius));
                    int lowRange=split ? range : shorter, highRange=split ? shorter : range;
                    int downhill=RidgeTactics.MaximumSight(rules,highRange);
                    if(reverse) Add(eye,lowRange);
                    Add(crest,highRange);
                    if(!reverse) Add(eye,lowRange);
                    int grade=int.MinValue;
                    long bound=group.ReachSquared(game,crest-downhill,row,ref grade);
                    if(bound<(long)downhill*downhill)
                        throw new InvalidOperationException("A second eye shortened the first eye's downhill range.");
                }
            }

            // Staged geometry. At the 3-4-5 diagonal a whole gap on
            // both axes loses an exact tie. The old unweighted box instead
            // keeps a target that only the distant longer eye could reach.
            private static void CheckPointRange(Duel game,int toe,int crest,int length)
            {
                int step=length/10,shorter=5*step,longer=10*step;
                int x=toe,y=RidgeLayout.SouthY;
                foreach(bool reverse in new[]{false,true})
                {
                    EyeGroup group=default;
                    void Short() => group.Prepend(group.Head,x,y,shorter,0,shorter);
                    if(reverse) Short();
                    group.Prepend(group.Head,x+shorter,y+shorter,longer,0,longer);
                    if(!reverse) Short();
                    bool Accept(int scale)
                    {
                        int tx=x-3*step*scale,ty=y-4*step*scale;
                        int grade=int.MinValue;
                        bool inside=group.ReachSquared(game,tx,ty,ref grade)>=0;
                        // The centre of three unit cells is not edge-clamped.
                        if(inside!=group.CoversCell(1,1,tx,ty,1,3,3))
                            throw new InvalidOperationException("Survey cell lost its point bound.");
                        return inside;
                    }
                    if(!Accept(1) || Accept(2))
                        throw new InvalidOperationException("Unequal-range sight did not preserve the diagonal boundary.");
                }

                // Compare both ground paths with direct elevation and the
                // actual passage walls. Exercise exactly-on and just-over
                // the two radii, with and without a stricter cap.
                var sensor=RidgeAdvance.Observe(game.Config,game.Tick,Side.Custodians,Hull.Patrol,0,false);
                int radius=sensor.Radius,outer=sensor.Range.Limit;
                var map=game.CurrentPassages;
                foreach(int row in new[]{y,RidgeLayout.MinY,map.ShelfTop,map.Top})
                foreach(int origin in new[]{toe,crest})
                foreach(int sign in new[]{-1,1})
                foreach(int span in new[]{radius-1,radius,radius+1,outer,outer+1})
                foreach(int cap in new[]{radius,int.MaxValue})
                {
                    int tx=origin+sign*span;
                    var source=new SensorOrigin(origin,row,sensor);
                    int actual=RidgeTactics.Elevated(game.Config,map,origin,row,tx,row,radius);
                    bool expected=span<=cap && span<=actual && map.FireLine(origin,row,tx,row);
                    long square=(long)span*span;
                    bool simple=GroundLine(map,source,tx,row,cap,out bool first);
                    bool reused=GroundLine(map,source,tx,row,cap,square,out bool second);
                    if(simple!=expected || reused!=expected || first!=second ||
                        second!=(span<=cap && span>radius && span<=outer))
                        throw new InvalidOperationException("Cached distance changed live sight or terrain sampling.");
                }
                var observer=new SensorOrigin(crest,y,sensor);
                try { GroundLine(map,observer,toe,y,int.MaxValue,(long)length*length+1,out _); }
                catch(InvalidOperationException e) when(e.Message=="Sight distance does not match its endpoints.") { return; }
                throw new InvalidOperationException("Accepted a stale squared distance.");
            }

            // Stage a real collapse before the viewer learns of it. Look
            // in the optical annulus for an unobstructed gap point visible
            // downhill only after the deck falls. No fixed survey position.
            internal static bool CheckBreachRange(Duel game)
            {
                var intact=game.TravelFor(0);
                for(int deck=0;deck<intact.PublicCount;deck++)
                    if(intact.Open(deck) && game.CurrentPassages.Open(deck) &&
                        BreachWitness(game,intact,deck)) return true;
                return false;
            }

            private static bool BreachWitness(Duel game,RidgeMap intact,int deck)
            {
                const int step=RidgeExploration.Cell/2;
                int x0=intact.SpanX(deck),y0=intact.SpanY(deck);
                int gap=intact.GapHalf(deck),width=intact.Deck(deck).HalfWidth;
                const Hull kind=Hull.Patrol;
                var sensor=RidgeAdvance.Observe(game.Config,game.Tick,Side.Custodians,kind,0,false);
                game.ChangeSpan(deck,false);
                var broken=game.CurrentPassages;
                try
                {
                    // Reverse the height change for segment coverage. Hold
                    // the observer coordinate and the receiving water level
                    // fixed to isolate range from the separate fan sweep.
                    var origin=new SensorOrigin(x0,y0,sensor);
                    int water=broken.FanHeight(x0,y0,x0+1,y0).High;
                    int raised=RidgeTactics.GradedSight(game.Config,intact.Deck(deck).Height(x0,y0),water,sensor.Radius);
                    if(raised<=sensor.Radius) return false; // This deck cannot witness a range gain.
                    if(game.TravelSight(intact,origin,water)!=raised ||
                        game.TravelSight(broken,origin,water)!=sensor.Radius)
                        throw new InvalidOperationException("A breached span retained the flight observer's elevation.");
                    for(int x=x0-gap+step;x<x0+gap;x+=step)
                    for(int offset=-width+step;offset<width;offset+=step)
                    {
                        int y=(int)Math.Round(intact.SpanYAt(deck,x))+offset;
                        if(!intact.Deck(deck).Contains(x,y) || intact.SupportGrade(x,y)==broken.SupportGrade(x,y)) continue;
                        // Sample a ring every five degrees, half a step radially.
                        for(int angle=0;angle<360;angle+=5)
                        for(int r=sensor.Radius+1;r<=sensor.Range.Limit;r+=step/2)
                        {
                            int a=x+(int)Math.Round(r*Math.Cos(Math.PI*angle/180));
                            int b=y+(int)Math.Round(r*Math.Sin(Math.PI*angle/180));
                            long square=RidgeSpan(a,b,x,y);
                            int old=RidgeTactics.Elevated(game.Config,intact,a,b,x,y,sensor.Radius);
                            int live=RidgeTactics.Elevated(game.Config,broken,a,b,x,y,sensor.Radius);
                            if(square<=(long)old*old || square>(long)live*live ||
                                !RidgeConvoy.Fits(broken,kind,a,b) || !broken.FireLine(a,b,x,y)) continue;
                            var eye=new SensorOrigin(a,b,sensor);
                            EyeGroup group=default;
                            group.Prepend(0,a,b,sensor.Radius,broken.SupportGrade(a,b),sensor.Range.Limit);
                            int grade=int.MinValue;
                            if(!game.GroundSight(eye,x,y) || !game.GroundSight(eye,x,y,square) ||
                                group.ReachSquared(game,x,y,ref grade)!=(long)live*live ||
                                game.GroundSight(eye,x,y,proposal:game.TravelFor(0)))
                                throw new InvalidOperationException("Physical and remembered bridge sight were conflated.");
                            game.ChangeSpan(deck,true);
                            if(game.GroundSight(eye,x,y) || !game.GroundSight(eye,x,y,proposal:broken))
                                throw new InvalidOperationException("Repaired deck changed retained breach sight.");
                            return true;
                        }
                    }
                    return false;
                }
                finally { game.ChangeSpan(deck,true); }
            }

            // Use the real window planner and physical roster. Poison both
            // the payload and its headers before each cut. A sparse reset
            // must leave unrelated words intact and unreachable.
            internal void CheckPointClears(Duel game)
            {
                BuildKnowledge(game);
                CheckCellProjection();
                CheckFootprintCorner(game);
                CheckMovingFootprints(game);
                var pass=points=new PointWorkspace();
                int count=Words-summary;
                if(count<=WindowGroup.WordCount) throw new Exception("Missing second point window");
                pass.Updates.Reserve(game,Words*game.SeatCount);
                pass.Valid.Reserve(game,count);
                foreach(bool dense in new[]{false,true,false})
                {
                    var source=Selection();
                    source.Clear();
                    pass.SelectedWords=0;
                    for(int k=0;k<count;k++)
                        if(dense || k==0 || k==count-1)
                        {
                            Include(source,k,1);
                            pass.SelectedWords++;
                        }
                    PlanWindows(game,pass,source);
                    pass.Valid.Span.Fill(uint.MaxValue);
                    pass.Updates.Span.Fill(uint.MaxValue);
                    var jobs=pass.Work.Reserve(game,pass.Batches.Count);
                    jobs.Clear();
                    long before=PointClearBytes;
                    ClearPointRows(pass);
                    long expected=(long)summary*game.SeatCount*sizeof(uint);
                    if(PointClearBytes-before!=expected)
                        throw new Exception("Point reset touched unopened payload");
                    int last=game.SeatCount-1,end=count-1;
                    ref var job=ref jobs[jobs.Length-1];
                    var batch=pass.Batches.Rows[jobs.Length-1];
                    OpenPointSeat(pass.Updates.Span,last,batch,ref job);
                    job.IntendedSeats=1u<<last;
                    int opened=0;
                    for(int seat=0;seat<game.SeatCount;seat++)
                    {
                        var rows=PointRows(seat);
                        var read=new CandidateRows(rows,positionCount);
                        if(read.Next()!=-1) throw new Exception("A stale header published a prior point");
                        for(int k=0;k<count;k++)
                        {
                            bool clear=seat==last && k>=batch.Start/32 && (dense || k==end);
                            if(clear) opened++;
                            if(rows[summary+k]!=(clear ? 0u : uint.MaxValue))
                                throw new Exception("Wrong point payload initialized");
                        }
                    }
                    if(opened!=job.OpenedWords || opened>=game.SeatCount*pass.SelectedWords)
                        throw new Exception("Point dispatch did not skip clean seats");
                    var missing=PointRows(last);
                    missing[summary+end]=1;
                    if(PointHeaders(game.SeatCount,out _))
                        throw new InvalidOperationException("Accepted an unindexed point transition.");
                    Include(missing,end,1);
                    if(!PointHeaders(game.SeatCount,out long reads) || reads!=opened*sizeof(uint))
                        throw new InvalidOperationException("Lost the last indexed point transition.");
                    job.PaintOwners=1;
                    if(PointHeaders(game.SeatCount,out _))
                        throw new InvalidOperationException("Accepted a nonexistent survey painter.");
                    job.PaintOwners=0;
                    Include(PointRows(0),end,1);
                    if(PointHeaders(game.SeatCount,out _))
                        throw new InvalidOperationException("Published an unopened point seat.");
                    Console.WriteLine($"PASS omitted point header and stale seat rejected dense={dense} opened={opened}/{game.SeatCount*pass.SelectedWords}");
                    DiscardPoints();
                    jobs.Clear(); // The retry starts with new worker-local masks.
                    if(!PointHeaders(game.SeatCount,out _) || pass.Valid.Span.IndexOf(uint.MaxValue)>=0 ||
                        PointClearBytes-before!=2*expected+count*sizeof(uint))
                        throw new Exception("Failed point workers retained a witness");
                    OpenPointSeat(pass.Updates.Span,last,batch,ref job);
                    if(missing[summary+end]!=0) throw new Exception("Point retry reused partial output");
                }
                if(PointDenseClears==0 || PointSparseClears==0 || PointClearBytes>=PointFullClearBytes)
                    throw new Exception("Point clearing did not exercise both paths");
                Console.WriteLine($"PASS point header and witness resets cleared={PointClearBytes} prior={PointFullClearBytes}");
            }

            // Keep the scalar grid as the oracle. Stage a cold zero,
            // every lower edge, the last interior coordinate, the first
            // rejected coordinate and both clamps in both traversal orders.
            private void CheckCellProjection()
            {
                CellProjection cursor=default;
                void Check(int x,int y)
                {
                    if(cursor.Column(this,x)!=Column(x) || cursor.Row(this,y)!=Row(y))
                        throw new InvalidOperationException($"Stale sight cell at {x},{y}.");
                }
                Check(0,0);
                for(int direction=1;direction>=-1;direction-=2)
                {
                    int length=Math.Max(width,height);
                    for(int i=0;i<length;i++)
                    {
                        int lane=direction>0 ? i : length-1-i;
                        int x=left+Math.Min(width-1,lane)*Pitch;
                        int y=top+Math.Min(height-1,lane)*Pitch;
                        Check(x,y);
                        long used=cursor.Reused;
                        Check(x+Pitch-1,y+Pitch-1);
                        if(cursor.Reused-used!=2)
                            throw new InvalidOperationException("Repeated a known interior sight projection.");
                        Check(x+Pitch,y);
                        Check(x,y+Pitch);
                        Check(x-1,y-1);
                        Check(x+Pitch,y+Pitch);
                    }
                }
                long edge=cursor.Reused;
                for(int i=0;i<2;i++) Check(left-1,top-1);
                if(cursor.Reused!=edge)
                    throw new InvalidOperationException("Reused an out-of-map sight projection.");
            }

            // Stage centres on the real grid. Compare all visited cells,
            // including empty ones, with two independent endpoint squares.
            // Merely checking disclosure would miss filling a gap.
            private void CheckMovingFootprints(Duel game)
            {
                var pair=game.units.Where(u=>u.Seat==0 && u.Kind==Hull.Patrol && ObserverEligible(u)).Take(2).ToArray();
                var actor=pair[0];
                int rank=game.EyeRank(actor.Id);
                var sensor=game.FieldSensor(actor);
                int reach=sensor.Range.Limit;
                int x=left+width/2*Pitch,y=top+height/2*Pitch;
                EyeState Eye(int dx,int dy) => new EyeState(actor,x+dx,y+dy,sensor.Key);
                var home=Eye(0,0);
                var far=Eye(2*(reach+Pitch),0);
                bool Has(EyeState row,int c,int r) => row.Life!=0 && row.SensorKey>=0 &&
                    Column(row.X-reach)<=c && c<=Column(row.X+reach) && Row(row.Y-reach)<=r && r<=Row(row.Y+reach);
                bool Same(EyeState a,EyeState b,bool grant)
                {
                    var cells=knowledgeCells.Span;
                    for(int r=0;r<height;r++)
                    for(int c=0;c<width;c++)
                        if((cells[r*width+c].Visit==knowledgeVisit)!=(grant && (Has(a,c,r) || Has(b,c,r))))
                            return false;
                    return true;
                }
                void Check(EyeState a,EyeState b,bool merged,int viewer=0)
                {
                    long before=JoinedFootprints;
                    var edit=new SightChange(b.Life==0 ? -1 : rank,a,b);
                    KnowledgeRows(game,viewer,new[]{edit},0);
                    if(!Same(a,b,game.CanSeeThrough(viewer,actor.Seat)) || JoinedFootprints-before!=(merged ? 1 : 0))
                        throw new InvalidOperationException($"Wrong sight footprint ({a.X},{a.Y}) to ({b.X},{b.Y}) seat {viewer}.");
                }
                Check(home,Eye(2*reach,0),true);
                Check(Eye(0,reach),home,true);
                Check(home,Eye(Pitch,Pitch),false);
                Check(home,far,false);
                Check(home,default,false,1);
                Check(default,home,false,2);
                // Identical coordinates and profiles cannot suppress a new life.
                var next=new EyeState(pair[1],x,y,sensor.Key);
                Check(home,next,true);

                // Deliberately drop the old centre, then bridge both squares.
                var missing=new[]{new SightChange(rank,default,far)};
                var rows=KnowledgeRows(game,0,missing,0);
                if(Same(home,far,true)) throw new InvalidOperationException("Accepted missing departure.");
                RegionProjection probe=default;
                Affected(rows,knowledgeCells.Span,ref probe,x-reach,y-reach,far.X+reach,y+reach);
                if(Same(home,far,true)) throw new InvalidOperationException("Accepted a bridged gap.");
                Check(home,far,false);
                int bytes=System.Runtime.InteropServices.MemoryMarshal.AsBytes(missing.AsSpan()).Length;
                int single=System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[]{home}.AsSpan()).Length;
                if(bytes>=single) throw new InvalidOperationException("Journal retained a whole eye.");
                Console.WriteLine($"PASS exact sight union, rejected missing departure and bridged gap, journal={bytes} eye={single}");
            }

            // A horizontal and a vertical span have the same top left
            // corner. Combining their extents would falsely certify the
            // occupied diagonal. Recheck after the visit stamp wraps.
            private void CheckFootprintCorner(Duel game)
            {
                int rank=0;
                while(rank<positionCount && (Column(X[rank])==0 || Row(Y[rank])==0)) rank++;
                if(rank==positionCount) throw new Exception("Missing interior sight cell");
                int x=left+Column(X[rank])*Pitch,y=top+Row(Y[rank])*Pitch;
                for(int cut=0;cut<2;cut++)
                {
                    if(cut!=0) knowledgeVisit=int.MaxValue;
                    var rows=KnowledgeRows(game,null,ReadOnlySpan<SightChange>.Empty,0);
                    var cells=knowledgeCells.Span;
                    RegionProjection probe=default;
                    Affected(rows,cells,ref probe,x-Pitch,y-Pitch,x,y-Pitch);
                    Affected(rows,cells,ref probe,x-Pitch,y-Pitch,x-Pitch,y);
                    if(ContainsRank(rows,rank)) throw new Exception("Corner included before the square");
                    Affected(rows,cells,ref probe,x-Pitch,y-Pitch,x,y);
                    if(!ContainsRank(rows,rank)) throw new Exception("Overlapping sight spans skipped a live corner");
                    long before=Contained;
                    Affected(rows,cells,ref probe,x-Pitch,y-Pitch,x,y);
                    if(Contained!=before+1) throw new Exception("Repeated square was scanned twice");
                }

                bool ContainsRank(ReadOnlySpan<uint> rows,int target)
                {
                    var set=new CandidateRows(rows,positionCount);
                    for(int i=set.Next();i>=0;i=set.Next()) if(i==target) return true;
                    return false;
                }
            }

            // Inspect the real geometric proof without suggesting an observer.
            internal bool HasSurveyRay(Duel game,int observer,Unit target)
            {
                ref readonly var ray=ref hints[target.Id%hints.Length];
                int i=ray.Slot-1;
                return (uint)i<(uint)game.units.Count && game.units[i].Id==observer &&
                    ray.Covers(Origin(game,i),target.MapX,target.MapY);
            }

            internal int Resumed;
            internal int FailPointBlock=-1;
            internal int CompletedPointBlocks;
            partial void AfterPointBlock(int block)
            {
                System.Threading.Interlocked.Increment(ref CompletedPointBlocks);
                if(block==FailPointBlock)
                {
                    FailPointBlock=-1;
                    throw new InvalidOperationException("Deliberate fault after writing point witnesses.");
                }
            }

            partial void CheckResumedHint(int id,int observer)
            {
                if(hints[id%hints.Length].Slot!=observer || observer<=0)
                    throw new InvalidOperationException("Viewer hint was not restored.");
                ++Resumed;
            }
        }

        internal bool CheckBreachRange() => CandidateGrid.CheckBreachRange(this);

        internal void CheckGradeEnvelope(RidgeMap? prior=null)
        {
            CandidateGrid.CheckGradeEnvelope(this);
            CheckSurveyGrades(prior);
        }

        // Deliberately stage enough prior endpoint queries to open the
        // public plane. Test its exact limit and the first invalid index.
        private static RidgeMap AlternateSurvey(RidgeMap map) =>
            map.SameSurvey(RidgeMap.Reference) ? RidgeMap.Generate(615,true) : RidgeMap.Reference;

        private void CheckSurveyGrades(RidgeMap? prior)
        {
            var terrain=new SurveyGrades();
            var map=layout.Survey;
            var other=prior??AlternateSurvey(map);
            int width=RidgeExploration.Columns(map),height=RidgeExploration.Rows(map);
            int count=checked(width*height);
            // Permit-only reaches have no deck to lose. A real public
            // crossing can be oblique and need not be at the first slot.
            const int cell=RidgeExploration.Cell;
            int left=RidgeLayout.OriginX-map.Margin;
            RidgeMap? breached=null;
            int changed=-1;
            for(int id=0;id<map.PublicCount;id++)
            {
                if(!map.Open(id)) continue;
                int col=(map.SpanX(id)-left)/cell;
                int row=(map.Bottom-map.SpanY(id))/cell;
                int px=left+col*cell+cell/2,py=map.Bottom-row*cell-cell/2;
                var broken=map.WithPassages(map.OpenMask.Without(id));
                if(map.SupportGrade(px,py)==broken.SupportGrade(px,py)) continue;
                changed=row*width+col;
                breached=broken;
                break;
            }
            if(map.PublicCount>0 && breached==null)
                throw new InvalidOperationException("No changed grade under any surveyed public deck.");
            terrain.Prepare(map);
            terrain.Credit(other,count);
            if(breached!=null) terrain.Credit(breached,count);
            terrain.Credit(map,count-1);
            terrain.Prepare(map);
            if(!terrain.For(map).IsEmpty)
                throw new InvalidOperationException("A cold survey charged another terrain's work.");
            terrain.Credit(map,1);
            terrain.Prepare(map);
            var held=terrain.For(map);
            if(held.Length!=count || !terrain.For(other).IsEmpty)
                throw new InvalidOperationException("Prepared grades crossed survey bounds.");
            var values=held.Span;
            // The survey stores the bed under each road. Derive the support
            // independently from the active span bounds and surveyed plane.
            int Support(int x,int y)
            {
                foreach(ref readonly var span in map.TidalSpans)
                {
                    if(x<span.Left || x>span.Right || y<span.Top || y>span.Bottom) continue;
                    // Test the oriented footprint independently. The corners
                    // of an oblique span's bounding box may be open water.
                    double dx=span.TX-span.X,dy=span.TY-span.Y;
                    double along=(x-span.X)*dx+(y-span.Y)*dy;
                    double cross=(x-span.X)*dy-(y-span.Y)*dx;
                    double square=dx*dx+dy*dy;
                    if(along>=0 && along<=square && Math.Abs(cross)<=span.HalfWidth*Math.Sqrt(square))
                        return span.Height(x,y);
                }
                return map.Grade(x,y);
            }
            bool rejected=false;
            try { _=values[count]; }
            catch(IndexOutOfRangeException) { rejected=true; }
            if(!rejected) throw new InvalidOperationException("Accepted an out-of-plane survey sample.");

            int radius=RidgeLayout.InnerCrest-RidgeLayout.InnerToe;
            var range=new RidgeTactics.SightRange(Config,radius);
            int ox=RidgeLayout.OriginX+RidgeLayout.InnerCrest;
            int oy=RidgeLayout.SouthY;
            int grade=int.MinValue;
            for(int spot=0;spot<count;spot++)
            {
                int x=RidgeLayout.OriginX-map.Margin+spot%width*cell+cell/2;
                int y=map.Bottom-spot/width*cell-cell/2;
                if(values[spot]!=Support(x,y))
                    throw new InvalidOperationException($"Mismatched survey grade at {spot}.");
                // Supply the exact squared tie and its two neighbours to
                // both branches. Direct elevation does not read the plane.
                int reach=RidgeTactics.Elevated(Config,map,ox,oy,x,y,radius);
                long tie=(long)reach*reach;
                for(long square=tie-1;square<=tie+1;square++)
                    if(range.Contains(map,ox,oy,square,ref grade,values,spot)!=(square<=tie) ||
                        range.Contains(map,ox,oy,x,y,square)!=(square<=tie))
                        throw new InvalidOperationException($"Prepared survey range lost a grade tie at {spot}.");
            }
            if((range.Limit>range.Radius)!=(grade!=int.MinValue))
                throw new InvalidOperationException("Survey sampled an unambiguous range or missed an annulus.");

            // On a single public survey a viewer can learn that the deck
            // broke and later see the repair. Another seat can still have
            // the intact deck. Never share its samples across that change.
            if(breached!=null)
            {
                var restored=breached.WithPassages(map.OpenMask);
                terrain.Prepare(breached);
                if(values[changed]==breached.SupportGrade(left+changed%width*cell+cell/2,map.Bottom-changed/width*cell-cell/2) ||
                    !map.SameSurvey(breached) || !terrain.For(breached).IsEmpty ||
                    !terrain.For(map).Equals(held) || !terrain.For(restored).Equals(held))
                    throw new InvalidOperationException("Survey grade plane ignored a breach or discarded the intact view.");
            }
            terrain.Prepare(other);
            if(!terrain.For(map).IsEmpty || !terrain.For(other).IsEmpty)
                throw new InvalidOperationException("A changed survey retained prepared endpoints.");
            terrain.Credit(other,checked(RidgeExploration.Columns(other)*RidgeExploration.Rows(other)));
            terrain.Prepare(other);
            if(terrain.For(other).IsEmpty || terrain.For(other).Equals(held) ||
                held.Span[count-1]!=Support(RidgeLayout.OriginX-map.Margin+(width-1)*cell+cell/2,
                    map.Bottom-(height-1)*cell-cell/2))
                throw new InvalidOperationException("A changed survey overwrote retained grades.");
        }

        // Use the candidate controls' offset-slice owner. Route 64-bit
        // membership separately so a bad sighting block cannot fail earlier
        // in the actor directory or sensor grid and satisfy this check.
        internal sealed class SightAllocator : IActorAllocator
        {
            internal readonly GridAllocator Store=new();
            internal int Origins,Journal,Contacts,Masks;
            internal bool ShortMask,ShortRetirements,ShortJournal;
            internal int PositionReads,JournalReads;

            private sealed class Counted<T> : IActorColumn<T> where T:unmanaged
            {
                private readonly SightAllocator owner;
                private readonly IActorColumn<T> column;
                internal Counted(SightAllocator owner,IActorColumn<T> column)
                { this.owner=owner; this.column=column; }
                public Span<T> Span
                {
                    get
                    {
                        if(typeof(T)==typeof(double)) System.Threading.Interlocked.Increment(ref owner.PositionReads);
                        else System.Threading.Interlocked.Increment(ref owner.JournalReads);
                        return column.Span;
                    }
                }
                public void Dispose() => column.Dispose();
            }

            public IActorList<T> AllocateList<T>(int capacity) where T:unmanaged
            {
                if(typeof(T)==typeof(int) && ShortRetirements)
                {
                    ShortRetirements=false;
                    capacity--;
                }
                return new WorkRows<T>(Allocate<T>(capacity));
            }
            public IActorColumn<T> Allocate<T>(int length,bool bits=false) where T:unmanaged
            {
                if(typeof(T)==typeof(EyeState)) Origins++;
                if(typeof(T)==typeof(SightChange))
                {
                    Journal++;
                    if(ShortJournal) { ShortJournal=false; --length; }
                }
                if(typeof(T)==typeof(Disclosure)) Contacts++;
                if(bits && typeof(T)==typeof(ulong))
                {
                    Masks++;
                    if(ShortMask) { ShortMask=false; --length; }
                    return Store.Allocate<T>(length);
                }
                var column=Store.Allocate<T>(length,bits);
                return typeof(T)==typeof(double) || typeof(T)==typeof(SightChange) ? new Counted<T>(this,column) : column;
            }
        }

        // Stage only restored, unrecorded copies on the two sides of the
        // light boundary. Keep poses, serials and all other inputs fixed.
        internal void CheckNightBoundary()
        {
            int night=2*Config.WeatherTicks;
            if(Recording!=null || night<=Tick || RidgeTactics.Light(Config,night-1)==RidgeTactics.Light(Config,night))
                throw new InvalidOperationException("Missing night transition control");
            Tick=night-1;
            PrepareKnowledge();
            CheckKnowledgeRows();
            long before=KnowledgeWork.Full;
            Tick=night;
            PrepareKnowledge();
            CheckKnowledgeRows();
            if(KnowledgeWork.Full!=before+SeatCount)
                throw new InvalidOperationException("Timed optics survived the night boundary");
        }

        internal ulong SightGeneration(int actor) => Find(actor)!.Generation;

        // Mutate only the route, within one tick. No command, motion,
        // other posture change or forced cache reset may mask a stale row.
        internal void CheckRouteDisclosure(int detector,int target)
        {
            var scout=Find(detector)!;
            var hidden=Find(target)!;
            int tick=Tick;
            if(!Stationary(scout) || !Concealed(hidden) || Jammer(scout)!=0)
                throw new InvalidOperationException("Missing stationary scout control");
            void Expect(bool visible)
            {
                PrepareKnowledge();
                CheckKnowledgeRows();
                if(Tick!=tick || KnowsActor(scout.Seat,target)!=visible)
                    throw new InvalidOperationException("Stale route disclosure");
            }

            Expect(true);
            var first=KnownSighting(scout.Seat,target);
            var plan=new Stack<(int X,int Y)>();
            var point=(scout.MapX,scout.MapY);
            plan.Push(point);
            scout.SetPath(plan);
            Expect(false);
            var retained=scout.Path!;
            plan.Clear();
            if(retained.Count!=1) throw new InvalidOperationException("Route retained the planner's writable stack");
            Expect(false);
            retained.Clear();
            Expect(true);
            if(KnownSighting(scout.Seat,target)==first)
                throw new InvalidOperationException("Disclosure crossed a missed scan");

            retained.Push(point);
            Expect(false);
            retained.Push(point);
            retained.Pop();
            Expect(false);
            retained.Pop();
            Expect(true);
            retained.Push(point);
            Expect(false);
            hidden.SetPath(new());
            hidden.Path!.Push((hidden.MapX,hidden.MapY));
            Expect(true);
            hidden.SetPath(null);
            Expect(false);
            scout.SetPath(new());
            Expect(true);
        }

        internal long KnowledgeUpdates(int seat) => sightings![seat]!.Updates;

        // A writer can retire multiple rows and move a survivor before
        // publishing. In particular the packed last row may already occupy
        // an earlier physical slot by the time knowledge sees the edit.
        internal void LoseEyes(params int[] ranks)
        {
            using var edit=new Scenario.Edit(this);
            foreach(int rank in ranks)
            {
                var actor=units[rank];
                if(!RidgeStats.Mobile(actor.Kind)) throw new InvalidOperationException("Expected mobile eye.");
                actor.Health=0;
            }
            if(units.RetireDead()!=ranks.Length) throw new InvalidOperationException("Wrong retirement set.");
            RefreshBuildings();
        }

        internal int ReturnEye(Contact prior)
        {
            using var edit=new Scenario.Edit(this);
            var actor=RidgeAdd(prior.Seat,prior.Kind,(prior.X,prior.Y));
            if(ConflictRows(actor,actor.X,actor.Y,false,default,null)!=null)
                throw new InvalidOperationException("Blocked replacement eye.");
            return actor.Id;
        }

        internal int FirstStoredDisclosure(int seat) => sightings![seat]!.Current.Active[0].Id;
        internal int EyeRank(int id) => units.Hot.Rank(Find(id)!.Row);
        // Exercise a roster version change without replacing an identity.
        internal void StageIdentityRemap() => units.MembershipVersion++;
        internal long SkippedSightGrants => dependencies.Knowledge!.SkippedGrants;
        internal long DirectSightMarks => dependencies.Knowledge!.Grid.DirectMarks;

        // Stage a casualty before retirement. An unfinished depot has no
        // sensor on either side of death, so exposure alone cannot prove
        // its membership unchanged for the owner or a borrowing viewer.
        internal void CheckFoundationLoss(int id,int viewer)
        {
            StageLinkLoss(id);
            PrepareKnowledge();
            var actor=Find(id)!;
            var index=dependencies.Knowledge!;
            int rank=EyeRank(id);
            var before=index.Origins[rank];
            long full=KnowledgeWork.Full;
            var turned=new EyeState(actor,before.X,before.Y,before.SensorKey,index.Generation,before,
                before.Heading+1,before.FX,before.FY,actor.Health,actor.FieldDeployed);
            if(!before.Changed(turned))
                throw new InvalidOperationException("A rotated foundation was treated as a point.");
            if(before.SensorKey>=0 || !KnowsActor(actor.Seat,id) || !KnowsActor(viewer,id))
                throw new InvalidOperationException("Missing granted foundation.");
            using var edit=new Scenario.Edit(this);
            actor.Health=0;
            PrepareKnowledge();
            if(index.Origins[rank].Exposure!=before.Exposure || KnowledgeWork.Full!=full)
                throw new InvalidOperationException("Expected a local casualty with unchanged exposure.");
            if(KnowsActor(actor.Seat,id) || KnowsActor(viewer,id))
                throw new InvalidOperationException("Lost foundation retained by a direct grant.");
            CheckKnowledgeRows();
        }

        // Stage a deployment and a move between otherwise identical
        // observation cuts. A stale profile must fail on the actual sensor.
        internal void CheckSensorReuse(int observer)
        {
            using var edit=new Scenario.Edit(this);
            int slot=EyeRank(observer);
            var eye=units[slot];
            var grid=new CandidateGrid();
            try
            {
                EnterPhase(RidgePhase.Observation);
                grid.BuildSensors(this,null);
                long rows=grid.OriginRows;
                var before=grid.Origin(this,slot).Sensor;
                EnterPhase(RidgePhase.FinalObservation);
                grid.BuildSensors(this,null);
                if(rows!=units.Count || grid.OriginRows!=rows || grid.ShapeComparisons!=0 || grid.ReusedSensors!=1)
                    throw new InvalidOperationException("Stationary observation repeated its origin walk.");
                eye.FieldDeployed=!eye.FieldDeployed;
                grid.BuildSensors(this,null);
                if(before==FieldSensor(eye) || grid.Origin(this,slot).Sensor!=FieldSensor(eye))
                    throw new InvalidOperationException("Deployment left a stale observation sensor.");
                eye.X++;
                grid.BuildSensors(this,null);
                if(grid.Origin(this,slot).X!=eye.MapX || grid.ReusedSensors!=1)
                    throw new InvalidOperationException("Moved observation retained a stale centre.");

                // Stage the last research tick with a deployed scout. Study
                // changes its range without writing a single actor column.
                EnterPhase(RidgePhase.Work);
                grid.BuildSensors(this,null);
                long warm=grid.ReusedSensors;
                ulong knowledge=units.Hot.KnowledgeVersion;
                before=grid.Origin(this,slot).Sensor;
                EnterPhase(RidgePhase.Research);
                CompleteStudy(eye.Seat,RidgeAdvance.Optics);
                EnterPhase(RidgePhase.FinalObservation);
                grid.BuildSensors(this,null);
                if(knowledge!=units.Hot.KnowledgeVersion || before==FieldSensor(eye) ||
                    grid.Origin(this,slot).Sensor!=FieldSensor(eye) || grid.ReusedSensors!=warm)
                    throw new InvalidOperationException("Research left a stale observation sensor.");

                // A single cut can alternate fitted and ordinary eyes.
                // Compare the scoped lookup to both independent producers.
                var profiles=new SightProfiles(Config);
                var fitted=FieldSensor(eye);
                if(before.Key==fitted.Key || profiles.At(before.Key)!=before || profiles.At(before.Key)!=before ||
                    profiles.At(fitted.Key)!=fitted || profiles.At(before.Key)!=before)
                    throw new InvalidOperationException("A repeated sensor key hid a changed fitting.");
            }
            finally { EnterPhase(RidgePhase.Idle); }

            PrepareKnowledge();
            var reader=PublicationSensors(0)!;
            long first=reader.OriginRows;
            var again=PublicationSensors(0)!;
            var controller=PublicationSensors(0,true)!;
            if(first==0 || again!=reader || reader.OriginRows!=first || reader.ReusedSensors==0 ||
                controller==reader || controller.OriginRows==0)
                throw new InvalidOperationException("Private reader origins did not remain independent.");
            var other=PublicationSensors(1)!;
            if(other.OriginRows==first)
                throw new InvalidOperationException("A private reader reused another seat's origins.");
            CheckKnowledgeRows();

            // Stage two dirty writes on the same life and tick. Preserve
            // the old input as a negative control for each comparison.
            var index=dependencies.Knowledge!;
            var previous=index.Origins[slot];
            long kept=index.KeptProfiles,retained=index.Grid.KeptOrigins;
            eye.X++;
            PrepareKnowledge();
            if(index.Grid.CurrentEye(this,slot,previous) || !index.Grid.CurrentEye(this,slot,index.Origins[slot]) ||
                index.KeptProfiles!=kept+1 || index.Grid.KeptOrigins!=retained+1)
                throw new InvalidOperationException("Dirty move did not keep only the unchanged observer profile.");
            previous=index.Origins[slot];
            eye.FieldDeployed=!eye.FieldDeployed;
            PrepareKnowledge();
            if(index.Grid.CurrentEye(this,slot,previous) || !index.Grid.CurrentEye(this,slot,index.Origins[slot]) ||
                index.KeptProfiles!=kept+1 || index.Grid.KeptOrigins!=retained+1)
                throw new InvalidOperationException("An unchanged centre hid a changed deployment.");
            Console.WriteLine("PASS dirty sensor retained a moving profile and rejected both stale centres and stale deployment.");
            CheckKnowledgeRows();
        }

        // Stage bounds on the real writer with offset storage. Capacity
        // may exceed demand, including after a failed growth and a shrink.
        internal void CheckJournalBounds(SightAllocator allocator)
        {
            static void Edge(Span<SightChange> rows,int count)
            {
                if(rows.Length!=count) throw new InvalidOperationException("Wrong journal bound.");
                if(count!=0) rows[count-1]=new SightChange(count-1,default,default);
                try { rows[count]=default; throw new Exception("Accepted a spare journal row."); }
                catch(IndexOutOfRangeException) { }
            }

            int live=allocator.Store.Live;
            using(var store=new EyeJournal())
            {
                const int block=CandidateGrid.MinRoster;
                Edge(store.Rows(this,0),0);
                Edge(store.Rows(this,block-1),block-1);
                Edge(store.Rows(this,block),block);
                int attached=allocator.Store.Live;
                allocator.ShortJournal=true;
                try
                {
                    store.Rows(this,block,1);
                    throw new Exception("Accepted a short observer journal.");
                }
                catch(InvalidOperationException e) when(e.Message=="Incomplete phase column.") { }
                if(allocator.ShortJournal || allocator.Store.Live!=attached ||
                    store.Rows(this,block)[block-1].Rank!=block-1)
                    throw new InvalidOperationException("Failed growth displaced the resident observer journal.");
                Edge(store.Rows(this,block,1),block+1);
                // Grow just beyond two blocks. The existing geometric
                // list policy must absorb a subsequent fourth block.
                Edge(store.Rows(this,2*block,1),2*block+1);
                int grown=allocator.Journal;
                Edge(store.Rows(this,4*block),4*block);
                if(allocator.Journal!=grown)
                    throw new InvalidOperationException("Observer journal discarded spare growth.");
                Edge(store.Rows(this,0,1),1);
                Edge(store.Rows(this,0),0);
            }
            if(allocator.Store.Live!=live) throw new InvalidOperationException("Observer journal leaked its owner.");
        }

        // Stage one dirty cut after real casualty compaction with the
        // offset allocator. Reopening the physical X/Y columns for each
        // actor gives the same disclosure but violates the borrow bound.
        internal void CheckPackedEyes(SightAllocator allocator)
        {
            using var edit=new Scenario.Edit(this);
            var mobile=units.Where(u=>RidgeStats.Mobile(u.Kind)).ToArray();
            var index=dependencies.Knowledge!;
            var old=index.Origins.ToArray();
            var hot=units.Hot;
            if(!mobile.Any(u=>u.Row==units.Count-1) || !mobile.Any(u=>hot.Rank(u.Row)!=u.Row))
                throw new InvalidOperationException("Missing displaced eye or final packed row.");
            foreach(var actor in mobile)
            {
                actor.X+=1.5; // A rounding tie within DensityMoves.
                SetHull(actor,actor.Row,units.Count);
                if(RidgeConvoy.Large(actor.Kind)) actor.Heading=TravelHeading(actor);
            }
            long refreshed=KnowledgeIndexWork.Origins;
            int journals=allocator.JournalReads;
            PrepareKnowledge();
            int borrowed=allocator.JournalReads-journals;
            if(borrowed!=1)
                throw new InvalidOperationException($"Observer journal opened {borrowed} times for {mobile.Length} changes.");
            if(KnowledgeIndexWork.Origins-refreshed!=mobile.Length)
                throw new InvalidOperationException("Displaced observer omitted after compaction.");
            foreach(var actor in mobile)
            {
                int i=hot.Rank(actor.Row);
                if(index.Grid.CurrentEye(this,i,old[i]) || !index.Grid.CurrentEye(this,i,index.Origins[i]))
                    throw new InvalidOperationException($"Displaced observer mismatch at rank {i}.");
            }
            CheckKnowledgeRows();
            // Restore each facing before observation. The writer still
            // visits every dirty row, while seats have no changes to read.
            foreach(var actor in mobile)
            {
                int face=actor.FaceX;
                actor.FaceX=face==0 ? 1 : -face;
                actor.FaceX=face;
            }
            int reads=allocator.PositionReads;
            journals=allocator.JournalReads;
            long visits=KnowledgeWork.Visits;
            refreshed=KnowledgeIndexWork.Origins;
            PrepareKnowledge();
            int opened=allocator.PositionReads-reads;
            if(opened!=2 || KnowledgeWork.Visits-visits!=mobile.Length || KnowledgeIndexWork.Origins!=refreshed)
                throw new InvalidOperationException($"Packed observer positions opened {opened} times for {mobile.Length} actors.");
            if(allocator.JournalReads!=journals) throw new InvalidOperationException("Unchanged eyes opened the observer journal.");
            var retired=mobile.First(u=>u.Kind==Hull.Worker);
            LoseEyes(hot.Rank(retired.Row));
            if(ObserverEligible(retired)) throw new InvalidOperationException("Retired worker observed terrain.");
            try { _=retired.BuildTicks; throw new Exception("Retired worker still had construction storage."); }
            catch(InvalidOperationException e) when(e.Message=="Retired actor.") { }
            PrepareKnowledge();
            CheckKnowledgeRows();
            Console.WriteLine($"PASS packed eyes refreshed {mobile.Length} actors, rechecked unchanged poses in {opened} position borrows and rejected a retired observer.");
        }

        // Independently bound the static opponents a one-millimetre
        // movement in the staged Worker/Patrol column can possibly affect.
        // Include every structure. Points need only the larger of the two
        // upper limits, expanded by one millimetre for the old position.
        internal int PossibleSightTargets(int rank)
        {
            var source=units[rank];
            long reach=RidgeTactics.MaximumSight(Config,FieldSight(source))+1L;
            return units.Count(u=>u.Seat!=source.Seat && (!RidgeStats.Mobile(u.Kind) ||
                RidgeSpan(u.MapX,u.MapY,source.MapX,source.MapY)<=reach*reach));
        }

        internal void NudgeEye(int rank)
        {
            using var edit=new Scenario.Edit(this);
            units[rank].X++;
        }

        // Reuse the same swept lanes across all ownership and seat cases.
        // Reserve a millimetre for each rounded movement, cold then warm.
        private const int DensityMoves=2;
        internal (Hull Kind,int X,int Y,int Sight)[] DensityLanes(bool sparse)
        {
            var kinds=new[]{Hull.Worker,Hull.Patrol};
            int gap=kinds.Max(a=>kinds.Max(b=>Scale.Gap(a,b)))+DensityMoves;
            int pitch=sparse ? 2*gap : gap;
            var lanes=new (Hull Kind,int X,int Y,int Sight)[CandidateGrid.MinRoster*RidgeMap.Banks];
            // Keep the same swept lanes for all rosters. Find each bank's
            // openings independently: its trees and outcrops need not mirror
            // the opposite bank. Interleave the two columns as before.
            const int field=2;
            int half=layout.SpanHalfLength(field);
            // Measure one shared point cut per moving hull. A covered
            // target instead needs a separate canopy decision per viewer,
            // so find open ground for both cold and warm displacements.
            bool Open(int x,int y)
            {
                for(int i=0;i<=DensityMoves;i++)
                    if(CurrentPassages.Overhead(x+i,y)!=RidgeMap.Canopy.Open) return false;
                return true;
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int rank=0;
                var start=layout.BridgeAnchor(field,bank);
                for(int offset=gap;offset+half<layout.LandMargin && rank<CandidateGrid.MinRoster;offset+=pitch)
                for(int row=0;row<RidgeCandidateKernel.Width && rank<CandidateGrid.MinRoster;row++)
                {
                    int x=start.X+(bank==0 ? -offset : offset);
                    int y=start.Y+(row%2==0 ? row/2 : -(row+1)/2)*pitch;
                    var kind=kinds[rank%kinds.Length];
                    if(!layout.Contains(x,y) || !layout.Contains(x+DensityMoves,y) || !Open(x,y) ||
                        !ClearWatchLane(0,kind,x,y,x+DensityMoves,y)) continue;
                    int radius=RidgeTactics.Ambient(Config,Tick,Config.Sight(kind));
                    lanes[rank*RidgeMap.Banks+bank]=(kind,x,y,radius);
                    rank++;
                }
                if(rank!=CandidateGrid.MinRoster)
                    throw new InvalidOperationException($"Only {rank} matched sight lanes on bank {bank}, sparse={sparse}.");
            }
            return lanes;
        }

        internal (int Target,int Eye) StageDensity((Hull Kind,int X,int Y,int Sight)[] lanes,int owners,bool spread,
            bool orderedFootprints=false)
        {
            using var edit=new Scenario.Edit(this);
            units.RemoveAll(u=>RidgeStats.Mobile(u.Kind));
            int target=0,eye=0;
            var rows=Enumerable.Range(0,lanes.Length);
            // Keep the same sites, roles and original ownership. The matrix
            // needs adjacent matching Y cells even on asymmetric landings.
            if(orderedFootprints) rows=rows.OrderBy(i=>lanes[i].Y).ThenBy(i=>lanes[i].X);
            foreach(int i in rows)
            {
                var lane=lanes[i];
                int bank=i%RidgeMap.Banks,rank=i/RidgeMap.Banks;
                // Concentrated ranks exchange one forward observer, keeping
                // both populations equal and exercising real hostile rays.
                int seat=spread ? (rank+bank)%owners : rank==0 ? 1-bank : bank;
                if(!RidgeConvoy.Fits(CurrentPassages,lane.Kind,lane.X,lane.Y) ||
                    !ClearWatchLane(seat,lane.Kind,lane.X,lane.Y,lane.X+DensityMoves,lane.Y))
                    throw new InvalidOperationException("Matched sight lane obstructed.");
                var actor=RidgeAdd(seat,lane.Kind,(lane.X,lane.Y));
                if(RidgeStanding.Armed(actor.Kind)) actor.Fire=FirePolicy.Hold;
                if(FieldSight(actor)!=lane.Sight || ConflictRows(actor,actor.X,actor.Y,false,default,null)!=null)
                    throw new InvalidOperationException("Mismatched sensor or overlapping body.");
                if(i==0) target=actor.Id;
                if(i==RidgeMap.Banks) eye=actor.Id;
            }
            var groups=units.Where(u=>RidgeStats.Mobile(u.Kind)).GroupBy(u=>u.Seat).ToArray();
            if(units.Count!=lanes.Length+SeatCount || units.Any(u=>!ObserverEligible(u)) ||
                groups.Length!=owners || groups.Any(group=>group.Count()!=lanes.Length/owners || group.Count()>Config.Capacity))
                throw new InvalidOperationException("Unmatched active sight population.");
            InvalidateDerived();
            RefreshBuildings();
            PrepareKnowledge();
            CheckKnowledgeRows();
            return (target,eye);
        }

        internal long DensityCut(int active,int owners,bool warm,string label)
        {
            var index=dependencies.Knowledge!;
            int pitch=index.Grid.Pitch,left=RidgeLayout.OriginX-layout.Margin,top=layout.Top;
            int rim=units.Max(actor=>RidgeBody.Bound(actor.Kind,Scale));
            var movers=units.Where(u=>RidgeStats.Mobile(u.Kind)).OrderBy(u=>u.Row).ToArray();
            long minimumCentres=0,minimumEdges=0;
            int? previousTop=null,previousBottom=null;
            // Count only in-range matches on one axis. This independent
            // lower bound excludes clamping and never reads a cached cell.
            bool SharesCell(int a,int b,int origin,int limit) =>
                a>=origin && b>=origin && a<=limit && b<=limit && (a-origin)/pitch==(b-origin)/pitch;
            foreach(var actor in movers)
            {
                int x=actor.MapX,y=actor.MapY;
                if(SharesCell(x,x+1,left,RidgeLayout.OriginX+layout.Margin)) minimumCentres++;
                int reach=FieldSensor(actor).Range.Limit+rim;
                int first=y-reach,last=y+reach;
                if(previousTop is int upper && SharesCell(upper,first,top,layout.Bottom)) minimumEdges++;
                if(previousBottom is int lower && SharesCell(lower,last,top,layout.Bottom)) minimumEdges++;
                previousTop=first;
                previousBottom=last;
            }
            if(minimumCentres==0 || minimumEdges==0)
                throw new InvalidOperationException($"Unexercised cell-reuse geometry {label}, centres={minimumCentres}, edges={minimumEdges}.");

            var before=KnowledgeWork;
            var start=KnowledgeRegions;
            long area=index.Grid.FootprintArea,probes=index.Grid.FootprintProbes,contained=index.Grid.Contained;
            long centres=index.Grid.ReusedCentres,edges=index.Grid.ReusedEdges;
            long deferred=index.Grid.DeferredEyes,joined=index.Grid.JoinedFootprints;
            long direct=DirectSightMarks;
            long profiles=index.KeptProfiles,retained=index.Grid.KeptOrigins;
            long read=index.Grid.PointVisitBytes,selected=index.Grid.PointSelectedBytes;
            long prior=index.Grid.PriorPoints,donors=index.Grid.PriorOwners,omitted=index.Grid.TileOmitted;
            index.Grid.VerifyPrior=true;
            var initial=index.Publication.Totals;
            long origins=KnowledgeIndexWork.Origins;
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                if(RidgeStats.Mobile(actor.Kind)) actor.X++;
            PrepareKnowledge();
            var after=KnowledgeWork;
            var end=KnowledgeRegions;
            index.Grid.VerifyPrior=false;
            index.Grid.CheckPointHeaders(SeatCount,read,requireTail:true);
            long opened=index.Grid.PointVisitBytes-read,available=index.Grid.PointSelectedBytes-selected;
            Console.WriteLine($"Survey work {label} warm={warm} profiles={index.KeptProfiles-profiles} origins={index.Grid.KeptOrigins-retained} headerBytes={opened}/{available}");
            if(DirectSightMarks!=direct)
                throw new InvalidOperationException($"Repeated a direct target mark under its own footprint {label}.");
            long usedCentres=index.Grid.ReusedCentres-centres,usedEdges=index.Grid.ReusedEdges-edges;
            if(usedCentres<minimumCentres || usedEdges<minimumEdges)
                throw new InvalidOperationException($"Inactive cell reuse on the moving survey {label}, "+
                    $"centres={usedCentres}/{minimumCentres}, edges={usedEdges}/{minimumEdges}.");
            if(index.Grid.JoinedFootprints-joined!=active)
                throw new InvalidOperationException($"Repeated aligned observer footprints {label}.");
            if(index.KeptProfiles-profiles!=active || index.Grid.KeptOrigins-retained!=active)
                throw new InvalidOperationException($"Stable observer inputs were resolved again {label}.");
            for(int i=0;i<units.Count;i++)
                if(!index.Grid.CurrentEye(this,i,index.Origins[i]))
                    throw new InvalidOperationException($"Dirty input disagrees for actor {units[i].Id} {label}.");
            if(warm && (index.Grid.PriorPoints==prior || index.Grid.PriorOwners==donors))
                throw new InvalidOperationException($"Unexercised prior point membership {label}.");
            // With every seat observing a dense lane there need not be
            // any empty tiles. Hold the actors fixed and add empty seats.
            if(!warm && SeatCount>owners && index.Grid.TileOmitted==omitted)
                throw new InvalidOperationException($"No empty viewer tiles rejected {label}.");
            var q=index.Publication.Totals;
            long touched=end.Touched-start.Touched,scanned=end.Scanned-start.Scanned;
            long candidates=end.Candidates-start.Candidates,pruned=end.Pruned-start.Pruned;
            long hints=q.HintRows-initial.HintRows,rays=q.Probes+q.HintTests-initial.Probes-initial.HintTests;
            long tests=after.Tests-before.Tests;
            CheckKnowledgeRows();
            if(!index.SharedPoints || before.Full!=after.Full || after.Local-before.Local!=SeatCount ||
                KnowledgeIndexWork.Origins-origins!=active || tests!=active ||
                touched<=0 || scanned<0 || candidates<0 || pruned<0 ||
                (warm ? hints<=0 : scanned==0 || candidates==0 || rays==0))
                throw new InvalidOperationException($"Unmatched sight cut {label} warm={warm}, rows={tests}, cells={touched}, bins={scanned}, candidates={candidates}, hints={hints}, rays={rays}.");
            area=index.Grid.FootprintArea-area;
            probes=index.Grid.FootprintProbes-probes;
            contained=index.Grid.Contained-contained;
            deferred=index.Grid.DeferredEyes-deferred;
            if(contained<=0 || probes>=area || deferred!=(CandidateKernel.Serial ? 0 : active))
                throw new InvalidOperationException($"Unproven dense footprint or own survey {probes}/{area}, contained={contained}, deferred={deferred}/{active}.");
            if(warm && hints>=active && SeatCount>RidgeCapacity.PairedSeats &&
                pruned==0 && scanned>0 && candidates==0)
                throw new InvalidOperationException("Redundant scan after warm localized sight lookup.");
            Console.WriteLine($"EX03 {label} active={active} warm={warm} visits={after.Visits-before.Visits} tests={tests} cells={touched} bins={scanned} pointCandidates={candidates} pruned={pruned} allCandidates={q.Candidates-initial.Candidates} hints={hints} rays={rays} footprint={probes}/{area} deferred={deferred}");
            return touched;
        }

        internal (Hull Kind,double X,double Y,int Sight)[] DensityMoverShape() =>
            units.Where(u=>RidgeStats.Mobile(u.Kind))
                .Select(u=>(Kind:u.Kind,X:u.X,Y:u.Y,Sight:FieldSight(u)))
                .OrderBy(u=>u.Y).ThenBy(u=>u.X).ThenBy(u=>u.Kind).ThenBy(u=>u.Sight).ToArray();

        internal void RecoverDensitySight(int seat,Contact eye)
        {
            using var edit=new Scenario.Edit(this);
            var fresh=RidgeAdd(seat,eye.Kind,(eye.X,eye.Y));
            if(!RidgeConvoy.Fits(CurrentPassages,eye.Kind,eye.X,eye.Y) ||
                ConflictRows(fresh,fresh.X,fresh.Y,false,default,null)!=null)
                throw new InvalidOperationException("Vacated observer lane is no longer clear.");
            PrepareKnowledge();
            CheckKnowledgeRows();
        }

        internal void CheckPointClears() => new CandidateGrid().CheckPointClears(this);

        internal void FaultPoints() => dependencies.Knowledge!.Grid.FailPointBlock=0;
        internal bool RetriedPoints => dependencies.Knowledge!.Grid.FailPointBlock<0 &&
            dependencies.Knowledge.Grid.CompletedPointBlocks>=3;

        internal (long Visits,long Tests,long Rays) CheckDenseSight(int target,int x,bool independent,bool warmed=false,bool mixed=false)
        {
            var index=dependencies.Knowledge!;
            index.IndependentPoints=independent;
            var path=Detection;
            var before=KnowledgeWork;
            var initial=index.Publication.Totals;
            long read=index.Grid.PointVisitBytes;
            var counters=candidates??=new CandidateGrid();
            using var edit=new Scenario.Edit(this);
            foreach(var actor in units)
                if(actor.Kind==Hull.Patrol && (!mixed || actor.Seat<2 || actor.Id==target))
                    actor.X=actor.Id==target ? x : actor.X+1;
            int rays;
            counters.Probes=0;
            try { PrepareKnowledge(); rays=counters.Probes; }
            finally { counters.Probes=-1; }
            var after=KnowledgeWork;
            var done=index.Publication.Totals;
            if(warmed && done.HintRows==initial.HintRows)
                throw new InvalidOperationException("Continuing dense sight discarded all live witness hints.");
            long searches=done.Probes+done.HintTests-initial.Probes-initial.HintTests;
            Console.WriteLine($"Dense sight independent={independent} observer probes={searches} exact tests={rays}");
            long points=Detection.Points-path.Points,ordered=Detection.Private-path.Private;
            if(Detection.Shared-path.Shared!=(independent ? 0 : 1) || (independent ? points!=0 : points==0) ||
                points+ordered!=after.Tests-before.Tests)
                throw new InvalidOperationException("Unattributed private or shared visibility work");
            if(index.SharedPoints==independent || after.Full!=before.Full || after.Local-before.Local!=SeatCount)
                throw new InvalidOperationException("Dense movement did not exercise the selected local path.");
            if(!independent) index.Grid.CheckPointHeaders(SeatCount,read);
            if(!independent && (index.Grid.PointSelectedBytes==0 ||
                index.Grid.PointVisitBytes>index.Grid.PointSelectedBytes ||
                index.Grid.PointClearBytes>index.Grid.PointFullClearBytes))
                throw new InvalidOperationException("Shared point traffic exceeded full resets.");
            CheckKnowledgeRows();
            return (after.Visits-before.Visits,after.Tests-before.Tests,rays);
        }

        // Scheduled edits use the same rounded pose writers as Travel.
        // Check the committed masks against the uncached exact oracle.
        internal void KnowledgePose(int actor,int x,int y)
        {
            using var edit=new Scenario.Edit(this);
            if(actor==0)
            {
                foreach(var u in units)
                    if(u.Kind==Hull.Patrol) u.X+=x;
            }
            else
            {
                var u=Find(actor)!;
                u.X=x;
                u.Y=y;
            }
            PrepareKnowledge();
        }

        internal void StageSurveyDemand()
        {
            var terrain=dependencies.Knowledge!.Grades;
            // The initial roster can already have requested heights.
            // Rebind the public plane before staging the exact boundary.
            terrain.Prepare(AlternateSurvey(layout));
            terrain.Prepare(layout);
            terrain.Credit(layout,checked(RidgeExploration.Columns(layout)*RidgeExploration.Rows(layout))-1);
            terrain.Prepare(layout);
            if(!terrain.For(layout).IsEmpty)
                throw new InvalidOperationException("A short survey demand built a full plane.");
        }

        internal bool PreparedSurvey => !dependencies.Knowledge!.Grades.For(layout).IsEmpty;
        internal long PreparedEyes => sightings!.Sum(viewer=>viewer!.Survey.PreparedEyes);

        internal void ScanExploration()
        {
            PrepareKnowledge();
            foreach(var viewer in sightings!) viewer!.Survey.ScanAll=true;
        }

        private sealed partial class SurveyMemory
        {
            internal void PlantFull() => Array.Fill(filled,uint.MaxValue);
            internal int ProofBytes => (filled.Length+settled.Length)*sizeof(uint);

            // Deliberately stage a single unresolved endpoint just beyond
            // the radius. The proof crosses a word and the next sample row
            // starts at a different bit. Try the hole in every strip row.
            internal static void CheckColumns(Duel game)
            {
                const int word=sizeof(uint)*8,pitch=RidgeExploration.Cell;
                const int reach=StripHeight/2,first=word-reach,last=word+reach;
                int columns=last+1,rows=StripHeight+1;
                var origin=new RidgeVision.Source(0,RidgeLayout.OriginX+word*pitch,
                    game.layout.Bottom-reach*pitch,reach*pitch);
                long pruned=0;
                for(int hole=0;hole<StripHeight;hole++)
                {
                    var trial=new SurveyMemory { map=game.layout, left=RidgeLayout.OriginX,
                        bottom=game.layout.Bottom, width=columns, height=rows,
                        settled=new uint[CandidateWords(columns*rows)],filled=new uint[CandidateWords(columns*2)] };
                    Array.Fill(trial.settled,uint.MaxValue);
                    int sample=hole*columns+last;
                    trial.settled[sample>>5]&=~(1u<<(sample&31));
                    trial.Source(game.Config,origin);
                    long reads=trial.SampleReads;
                    trial.Source(game.Config,origin);
                    if(trial.OpenColumns(first,last,true)!=1u<<(last-first) ||
                        trial.PartialProofs!=1 || trial.PrunedWords==0 || trial.SampleReads-reads>=reads ||
                        trial.Cost.Rays!=0 || trial.Cost.Writes!=0)
                        throw new InvalidOperationException($"Partial survey proof lost row {hole} or reopened a settled word.");
                    pruned+=trial.PrunedWords;
                    // A wider query must not retire the second word even
                    // when all columns of the first have been certified.
                    trial.MarkSaturated(0,word-1,true,uint.MaxValue);
                    if(trial.OpenColumns(0,last,false)==0)
                        throw new InvalidOperationException("Wide survey discarded an unresolved column.");
                }
                Console.WriteLine($"PASS partial survey strips rows={StripHeight} pruned={pruned}");
            }

            // Check the terrain alone as well as the combined mask. A
            // previously explored cell must not hide a bad terrain endpoint.
            internal void CheckTerrainSamples(RidgeMap layer)
            {
                var terrain=new SurveyMemory { cells=new uint[cells.Length],
                    width=width,height=height,left=left,bottom=bottom };
                terrain.SeedSamples(layer);
                const int pitch=RidgeExploration.Cell;
                for(int row=0;row<height;row++)
                for(int column=0;column<width;column++)
                {
                    int x=left+column*pitch+pitch/2,y=bottom-row*pitch-pitch/2;
                    bool blocked=false;
                    foreach(var wall in layer.TerrainRows)
                        if(wall.L<=x && x<=wall.R && wall.T<=y && y<=wall.B) { blocked=true; break; }
                    int i=row*width+column;
                    uint bit=1u<<(i&31);
                    if(blocked!=((terrain.settled[i>>5]&bit)!=0))
                        throw new Exception($"Wrong survey terrain endpoint {x},{y}");
                    bool explored=(cells[i>>5]&bit)!=0;
                    int proof=row/StripHeight*width+column;
                    if((filled[proof>>5]&(1u<<(proof&31)))!=0 && !explored && !blocked)
                        throw new Exception($"Survey proof covered an unresolved sample at {x},{y}");
                    if((blocked || explored)!=((settled[i>>5]&bit)!=0))
                        throw new Exception($"Wrong private survey mask at {x},{y}");
                }
            }
        }

        internal (long Reads,long Full,long Seeds) SurveySamples(int seat)
        {
            var survey=sightings![seat]!.Survey;
            return (survey.SampleReads,survey.FullWords,survey.SeedWords);
        }

        internal void CheckSurveyColumns() => SurveyMemory.CheckColumns(this);
        internal void PlantSurveyProof(int seat) => sightings![seat]!.Survey.PlantFull();
        internal int SurveyProofBytes(int seat) => sightings![seat]!.Survey.ProofBytes;
        internal void CheckTerrainSamples(int seat) =>
            sightings![seat]!.Survey.CheckTerrainSamples(View(seat).Layout);

        // Isolate the production observation between a pose write and
        // the next publication. No physical wall changes on this cut.
        internal void ApproachSurveyWall(int id,(int X,int Y) point)
        {
            using var edit=new Scenario.Edit(this);
            var eye=Find(id)!;
            if(!RidgeConvoy.Fits(CurrentPassages,eye.Kind,point.X,point.Y))
                throw new InvalidOperationException("Blocked survey approach");
            eye.X=point.X;
            eye.Y=point.Y;
            ObserveBuildings();
        }

        internal void RetireSurveyWall(int id)
        {
            using var edit=new Scenario.Edit(this);
            var wall=Find(id)!;
            if(wall.Kind!=Hull.Depot) throw new InvalidOperationException("Missing intervening wall");
            wall.Health=0;
            if(units.RetireDead()!=1) throw new InvalidOperationException("Wrong intervening casualty");
            RefreshBuildings();
        }

        internal bool HasSurveyRay(int observer,int target) =>
            dependencies.Knowledge!.Grid.HasSurveyRay(this,observer,Find(target)!);

        internal void CheckKnowledgeRows()
        {
            for(int seat=0;seat<SeatCount;seat++)
            for(int i=0;i<units.Count;i++)
            {
                var u=units[i];
                bool expected=(!layout.FreePlacement || AllActiveSeatsReady || u.Seat==seat) && RidgeVisible(seat,u);
                bool masked=(KnownMembers(seat,i/PublicationWidth)&(1UL<<(i%PublicationWidth)))!=0;
                if(expected!=masked || expected!=KnowsActor(seat,u.Id))
                    throw new InvalidOperationException($"Disclosure disagreement at {Tick}, seat {seat}, actor {u.Id}.");
            }
        }

        // Drop every shared ray and origin. An unpublished same-tick edit
        // needs the same validation as the next command or clock boundary.
        internal int CheckUnpublished(bool scan=false,bool edit=false)
        {
            if(edit) ++Operation;
            var grid=dependencies.Knowledge!.Grid;
            grid.Sensors=!scan;
            InvalidateDerived();
            grid.Resumed=0;
            try { PrepareKnowledge(); }
            finally { grid.Sensors=true; }
            return grid.Resumed;
        }
    }

    public static partial class DuelChecks
    {
        private static void KnowledgeHandoff(Duel source)
        {
            var state=source.SaveState();
            var bound=Duel.RestoreState(state,source.Scale);
            var reference=Duel.RestoreState(state,source.Scale);
            var held=bound.View(0);
            var packet=SeatPacket(held);
            var checkpoint=bound.CaptureKnowledge();
            var observer=held.Units.First(c=>c.Seat==0 && c.Kind==Hull.Patrol);
            var prior=bound.KnowledgeWork;
            var allocator=new Duel.SightAllocator();
            using(bound.OwnActorColumns(allocator))
            {
                allocator.ShortMask=true;
                try
                {
                    bound.PrepareKnowledge();
                    throw new InvalidOperationException("Accepted short sighting membership");
                }
                catch(InvalidOperationException error) when(error.Message=="Incomplete phase column.") { }
                Require(!allocator.ShortMask,"Wrong block rejected");
                bound.PrepareKnowledge();
                int issued=allocator.Store.Issued;
                bound.PrepareKnowledge();
                Require(allocator.Store.Issued==issued && bound.KnowledgeWork==prior &&
                    allocator.Masks>bound.SeatCount && allocator.Origins>0 && allocator.Contacts>0 &&
                    packet.SequenceEqual(SeatPacket(bound.View(0))),"Handoff lost or rebuilt warm knowledge");
                bound.CheckKnowledgeRows();
                bound.RestoreKnowledge(checkpoint);
                bound.CheckKnowledgeRows();
                Require(packet.SequenceEqual(SeatPacket(bound.View(0))),"Restoring resident knowledge lost the disclosure");
                foreach(var copy in new[]{bound,reference})
                {
                    copy.KnowledgePose(observer.Id,observer.X+1,observer.Y);
                    copy.CheckKnowledgeRows();
                    copy.CheckNightBoundary();
                }
                Require(allocator.Journal>0 && bound.SaveState().SequenceEqual(reference.SaveState()),
                    "Missing resident journal or changed authority");
                for(int seat=0;seat<bound.SeatCount;seat++)
                {
                    var a=bound.View(seat);
                    var b=reference.View(seat);
                    Require(SeatPacket(a).SequenceEqual(SeatPacket(b)) && a.Exploration!.SameCoverage(b.Exploration),
                        "Storage changed sighting or exploration");
                }
            }
            Require(allocator.Store.Live==0 && packet.SequenceEqual(SeatPacket(held)),
                "A phase column leaked or a frozen report retained borrowed storage");
        }

        // Clip bytes must be independent of checkpoint reuse. The existing
        // staged volley retires the first foreign row on physical impact.
        // Revisit this control if compact storage stops swapping in the tail.
        private static void WindowRankChecks(Duel source)
        {
            var game=source.CaptureCheckpoint().Restore();
            using var journal=Scenario.Record(game,1,1,watch:true,openingTerrain:game.CheckpointTerrain.DepositGround());
            int lost=game.FirstStoredDisclosure(0);
            using var gameplay=Scenario.TimedGameplay(game,"volley-lethal-window");
            game.Step();
            Require(game.KnowsActor(0,lost),"Foreign disclosure retired at launch");
            Scenario.Situation.CompareBranch(SightVolleyRecipe,game,"lethal-window");
            Until(game,RidgeFlightPath.LongestLife,()=>!game.KnowsActor(0,lost),
                "First foreign row survived the volley");
            Require(game.View(0).Events.Any(e=>e.Phase==RidgeEventPhase.Impact && e.Tick==game.Tick &&
                e.Target==lost && e.Lethal),"First disclosure retired without a witnessed casualty");
            int first=game.View(0).Units.First(c=>c.Seat!=0).Id;
            Require(!game.KnowsActor(0,lost) && game.FirstStoredDisclosure(0)!=first,
                "Volley did not disturb compact disclosure order");

            using(Scenario.TimingVerification()) CheckPrivateWindow(game,journal,"casualty",first);
        }

        // Stage an extra observer at the founding HQ, then retire that
        // observer while the newer building remains in sight. Keep this
        // live-before-remembered pair in the opposite order to actor IDs.
        private static void BuildingWindowChecks(Duel source,int house,int gap)
        {
            var game=source.CaptureCheckpoint().Restore();
            using var journal=Scenario.Record(game,1,1,watch:true,openingTerrain:game.CheckpointTerrain.DepositGround());
            var owner=game.View(1);
            var home=new RidgeSite(RidgeHomestead.FoundingHQ(owner,1)!);
            var near=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>home.ExitAt(i,gap))
                .First(p=>RidgeConvoy.Fits(owner.Layout,Hull.Heavy,p.X,p.Y));
            int eye=game.StageScaleActor(0,Hull.Heavy,near,hold:true);
            using var gameplay=Scenario.TimedGameplay(game,"building-sight-window");
            game.Step();
            var held=game.View(0);
            var prior=held.Exploration!.Buildings.ToArray();
            Require(home.Id<house && prior.Any(b=>b.Id==home.Id && b.VisibleNow) &&
                prior.Any(b=>b.Id==house && b.VisibleNow),"Missing both live sites before withdrawal");

            game.LoseEyes(game.EyeRank(eye));
            game.Step();
            var live=game.View(0);
            var sites=live.Exploration!.Buildings.ToArray();
            Require(sites.Length==2 && sites[0].Id==house && sites[0].VisibleNow && sites[1].Id==home.Id &&
                !sites[1].VisibleNow && sites[1].LastSeenTick==held.Tick && live.ReportedContact(home.Id)==null &&
                !game.View(1).Exploration!.Buildings.ToArray().Any(b=>b.Id==home.Id || b.Id==house),
                "Window needs a visible site and an older remembered site exclusive to its viewer");
            using(Scenario.TimingVerification()) CheckPrivateWindow(game,journal,"building sight loss");
            Require(held.Exploration.Buildings.ToArray().SequenceEqual(prior) &&
                live.Exploration.Buildings.ToArray().SequenceEqual(sites),"Window changed held building markers");
        }

        private static void CheckPrivateWindow(Duel game,MatchRecording journal,string label,int? first=null)
        {
            var bytes=journal.Capture().Encode();
            var history=RecordedMatch.Read(bytes,game.Scale,out var terrain);
            var ground=terrain!.DepositGround();
            int mark=history.Timeline.Checkpoints.Span[^1];
            Require(history.Marks[mark].Tick==game.Tick && history.Timeline.Knowledge.At(mark)==null,
                $"Missing cold {label} checkpoint");
            var cold=history.Window(game.Tick,game.Tick).Encode();
            Require(history.Timeline.Knowledge.At(mark)!=null &&
                (first==null || history.Timeline.Open(history.Timeline.End,ground).VerifiedGame.FirstStoredDisclosure(0)==first),
                $"Missing restored {label} checkpoint or disclosure order");
            var warm=history.Window(game.Tick,game.Tick,ground).Encode();
            Require(cold.SequenceEqual(warm),$"Checkpoint reuse changed private window bytes after a {label}");

            var clip=RecordedMatch.Read(cold,game.Scale,out var clipTerrain,openingTerrain:ground);
            Scenario.VerifyHistory(clip,null,clipTerrain);
            var reader=clip.Timeline.Open(clip.Timeline.End,clipTerrain);
            Require(clip.Encode().SequenceEqual(cold) && clip.FinalFingerprint==history.FinalFingerprint &&
                history.Encode().SequenceEqual(bytes) && reader.Game.SaveState().SequenceEqual(game.SaveState()),
                "Window changed the source or game state");
            // Read the saved marker order before a full survey can regroup
            // live and remembered buildings and hide an export error.
            var opening=Duel.RestoreState(clip.Marks[0].State!,game.Scale,ground);
            clip.Timeline.Knowledge.At(0)!.Restore(opening,null);
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var live=game.View(seat);
                var replay=reader.Observe(seat);
                var sites=live.Exploration!.Buildings.ToArray();
                Require(SeatPacket(live).SequenceEqual(SeatPacket(replay)) &&
                    live.Exploration.SameCoverage(replay.Exploration) &&
                    sites.SequenceEqual(opening.Exploration(seat)!.Buildings.ToArray()) &&
                    sites.SequenceEqual(replay.Exploration!.Buildings.ToArray()) &&
                    live.Units.Zip(replay.Units,(a,b)=>a.SameSighting(b)).All(s=>s),
                    $"Window changed a private report or sighting for seat {seat}");
            }
            Console.WriteLine($"PASS {label} window tick {game.Tick}, {cold.Length} bytes cold and restored");
        }

        private static void RecycledKnowledge(Duel source,SightVolleyInputs inputs)
        {
            // Use a real earlier cue. Only an explicit fixture can replace
            // the same ID while leaving all saved actor fields unchanged.
            var game=source.CaptureCheckpoint().Restore();
            var ground=game.CheckpointTerrain.DepositGround();
            using var journal=game.Record(RidgeFlightPath.LongestLife+2,1);
            Contact old,fresh;
            BattleEvent cue;
            using(Scenario.TimedGameplay(game,"volley-recycled-sighting"))
            {
                game.Step();
                bool Hit(BattleEvent e)=>e.Phase==RidgeEventPhase.Impact && e.Damage>0 && !e.Lethal;
                Until(game,RidgeFlightPath.LongestLife,()=>game.View(0).Events.Any(Hit),
                    "No witnessed impact for disclosure replacement");
                var held=game.View(0);
                old=held.Units.First(u=>u.Seat!=0 && u.Kind==Hull.Patrol &&
                    held.Events.Any(e=>Hit(e) && e.Target==u.Id && u.InSighting(e)));
                cue=held.Events.First(e=>Hit(e) && e.Target==old.Id && old.InSighting(e));
                Scenario.Situation.CompareBranch(SightVolleyRecipe,game,"recycled-journal");
                var original=game.CaptureKnowledge();
                game.StageObservedTransfer(old.Seat,old.Id);
                fresh=Actor(game,0,old.Id);
                Require(old.Sighting>0 && fresh.Sighting>old.Sighting && !fresh.SameSighting(old) &&
                    !fresh.InSighting(cue) && old.InSighting(cue),"A replacement inherited its predecessor's hit");
                game.RestoreKnowledge(original);
                Require(fresh.SameSighting(Actor(game,0,old.Id)),
                    "Same-world restore revived a retired actor");
            }

            // Seek back into a separately allocated world. The issued
            // generations differ, yet this is the very same confirmed cut.
            var state=game.SaveState();
            var saved=game.CaptureKnowledge();
            var seek=Duel.RestoreState(state,game.Scale,ground);
            Require(seek.SightGeneration(old.Id)!=game.SightGeneration(old.Id),
                "The restore control reused its original attachment number");
            seek.RestoreKnowledge(saved);
            seek.CheckKnowledgeRows();
            var restored=Actor(seek,0,old.Id);
            Require(restored.SameSighting(fresh) && !restored.InSighting(cue) &&
                state.SequenceEqual(seek.SaveState()) && SeatPacket(game.View(0)).SequenceEqual(SeatPacket(seek.View(0))),
                "A seek changed an uninterrupted disclosure or canonical state");
            Scenario.Situation.CompareDirect(SightVolleyRecipe,inputs,seek,"recycled-reattachment",()=>
            {
                seek.StageObservedTransfer(old.Seat,old.Id);
                var replacement=Actor(seek,0,old.Id);
                Require(!restored.SameSighting(replacement),
                    "The reattached identity was not fenced against another reuse");
                string result=ScenarioFiles.Json(new { replacement.Id, Previous=restored.Sighting,
                    Current=replacement.Sighting, Cue=replacement.InSighting(cue) });
                return (System.Text.Encoding.UTF8.GetBytes(result),0);
            },validEndReport:true);

            using var continued=Scenario.TimedGameplay(game,"volley-recycled-journal");
            int first=journal.InputCount;
            game.StageObservedTransfer(old.Seat,old.Id);
            var again=Actor(game,0,old.Id);
            int second=journal.InputCount;
            Require(second==first+1 && state.SequenceEqual(game.SaveState()) &&
                !fresh.SameSighting(again) && !again.InSighting(cue),
                "An identical replacement was coalesced or inherited an earlier hit");
            using(new Scenario.Edit(game)) { }
            Require(journal.InputCount==second && again.SameSighting(Actor(game,0,old.Id)),
                "An unchanged fixture issued a replacement");
            game.KnowledgePose(old.Id,again.X+1,again.Y);
            var moved=Actor(game,0,old.Id);
            Require(journal.InputCount==second+1 && moved.SameSighting(again) && moved.X==again.X+1,
                "Editing a continuing actor severed its sighting");

            using var verification=Scenario.TimingVerification();
            var recorded=journal.Capture();
            var file=recorded.Encode();
            var history=RecordedMatch.Read(file,game.Scale,out var verifiedTerrain,openingTerrain:ground);
            Scenario.VerifyHistory(history,null,verifiedTerrain);
            var reader=history.Timeline.Open(history.Timeline.At(history.StartTick,0),verifiedTerrain);
            void Expect(int applied,Contact expected)
            {
                reader.Advance(game.Tick,applied);
                var replayed=Actor(reader.Game,0,old.Id);
                Require(expected.SameSighting(replayed) && expected.X==replayed.X &&
                    expected.InSighting(cue)==replayed.InSighting(cue),
                    $"Recorded fixture changed sighting or cue eligibility at operation {applied}");
            }
            Expect(first-1,old);
            Expect(first,fresh);
            Expect(second,again);
            Expect(second+1,moved);
            Require(reader.Game.SaveState().SequenceEqual(game.SaveState()) &&
                history.Encode().SequenceEqual(file),"Fixture replay changed canonical state or bytes");
            reader.Seek(game.Tick,first);
            Expect(first,fresh);
            Expect(second,again);
            var broken=history.Input(second-1);
            broken.FixtureIds(out int length);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(broken.Data.AsSpan(length),int.MaxValue);
            RejectRecording(()=>Scenario.VerifyHistory(history,null,verifiedTerrain),"replacement absent from the fixture");
            Scenario.Situation.CheckResult(game,journal,recorded);
            Console.WriteLine("PASS recorded identical replacement, adjacent edit, cue fence and rewind");
        }

        // Cold-decode each seat once per independent stream. Every later
        // cut still checks the public survey and all private packet bytes.
        private static SeatReceiver[] SightReaders(Duel game) =>
            Enumerable.Range(0,game.SeatCount).Select(_=>new SeatReceiver()).ToArray();

        private static void MatchSightOpening(Duel source,params Duel[] branches)
        {
            var state=source.SaveState();
            foreach(var branch in branches)
                Require(!ReferenceEquals(source,branch) && state.SequenceEqual(branch.SaveState()),
                    "Sight comparison started with different authority state.");
        }

        internal sealed record IndependentSightInputs(int Tick,int Actors);

        private static Duel PrepareIndependentSight(RidgeMap survey)
        {
            var d=ScaleBattle(CapacityRules(("fog",1),("weatherTicks",0)),map:survey);
            d.StageSensorReserve();
            return d;
        }

        internal static (Duel Game,IndependentSightInputs Inputs) AuthorIndependentSight()
        {
            var game=PrepareIndependentSight(Scenario.Situation.Proposals(RidgeMap.Reference));
            return (game,new IndependentSightInputs(game.Tick,game.ActorMembership.Field));
        }

        internal static bool AtIndependentSightCut(Duel game,IndependentSightInputs input) =>
            game.StagedSource && game.AllActiveSeatsReady && game.Config.Fog &&
            game.Config.WeatherTicks==0 && game.Tick==input.Tick &&
            game.ActorMembership.Field==input.Actors && input.Actors>Duel.IndexedRoster;

        private static void IndependentKnowledge(bool saved=false)
        {
            var prior=saved ? null : RidgeMap.Reference.WithPrivateDeposits();
            Duel Setup(string branch,RidgeMap? ground=null)
            {
                var game=saved ? Scenario.Situation.Load<IndependentSightInputs>("sight-independent",
                    startGameplay:false,openingTerrain:ground).Game :
                    PrepareIndependentSight(prior!);
                // Build the live knowledge grid and preserve the transition
                // into the first measured tick on every independent branch.
                using var gameplay=Scenario.TimedGameplay(game,branch);
                game.PrepareKnowledge();
                game.Step();
                return game;
            }
            var game=Setup("observed-sight-start");
            var ground=game.CheckpointTerrain.DepositGround();
            var silent=Setup("silent-sight-start",ground);
            MatchSightOpening(game,silent);
            var old=game.KnowledgeWork;
            using(Scenario.TimedGameplay(game,"observed-sight-step"))
            {
                var state=game.SaveState();
                var readers=SightReaders(game);
                for(int i=0;i<8;i++)
                    for(int viewer=0;viewer<game.SeatCount;viewer++) readers[viewer].ReadSnapshot(game.View(viewer));
                Require(game.KnowledgeWork==old && game.SaveState().SequenceEqual(state),
                    "Diagnostics changed knowledge or history");
                game.Step();
            }
            using(Scenario.TimedGameplay(silent,"silent-sight-step")) silent.Step();
            var quiet=game.KnowledgeWork;
            Require(quiet==silent.KnowledgeWork && quiet.Full==old.Full && quiet.Tests==old.Tests &&
                game.SaveState().SequenceEqual(silent.SaveState()),
                $"Quiet visibility or subsequent work changed {old} -> {quiet} vs {silent.KnowledgeWork}");
            var west=game.View(0);
            var east=game.View(1);
            var held=west.Exploration!;
            var observer=west.Units.First(c=>c.Kind==Hull.Patrol && c.Seat==0);
            var map=west.Layout;
            const int step=RidgeExploration.Cell;
            int x=0,y=0;
            bool found=false;
            for(int j=0;j<RidgeExploration.Rows(map) && !found;j++)
            for(int i=0;i<RidgeExploration.Columns(map);i++)
            {
                x=RidgeLayout.OriginX-map.Margin+i*step+step/2;
                y=map.Bottom-j*step-step/2;
                if(held.Explored(x,y) || east.Exploration!.Explored(x,y) ||
                    !map.Contains(x,y) || !RidgeConvoy.Fits(map,Hull.Patrol,x,y)) continue;
                found=true;
                break;
            }
            Require(found,"No undiscovered exploration control");
            var checkpoint=game.CaptureKnowledge();
            var other=ObservationBytes(game.View(1));
            // Deliberately contaminate a private branch with a bogus full
            // strip. Detection must continue and the coverage oracle must
            // catch the planted omission at this exact sample.
            var stale=game.CaptureCheckpoint().Restore();
            stale.RestoreKnowledge(checkpoint);
            Require(SameSurveyCut(stale.View(0),game.View(0)),"Unmatched stale survey control");
            stale.PlantSurveyProof(0);
            stale.KnowledgePose(observer.Id,x,y);
            var invalid=stale.View(0);
            Require(RidgeVision.Current(invalid,x,y) && !invalid.Exploration!.Explored(x,y),
                "Planted saturated strip did not suppress an uncharted sample");
            game.KnowledgePose(observer.Id,x,y);
            Require(game.Exploration(0)!.Explored(x,y) && !SameSurveyCut(game.View(0),invalid),
                "Stale strip survived independent coverage comparison");
            Require(!game.KnowsActor(1,observer.Id) && other.SequenceEqual(ObservationBytes(game.View(1))),
                "Hidden exploration changed the other bank’s private report");
            var local=game.KnowledgeWork;
            game.CheckKnowledgeRows();
            Require(local.Full==quiet.Full && local.Local>quiet.Local && local.Tests>quiet.Tests &&
                local.Tests-quiet.Tests<game.ActorMembership.Field*game.SeatCount,
                $"Localized knowledge scanned the roster {quiet} -> {local}");
            game.KnowledgePose(observer.Id,observer.X,observer.Y);
            game.CheckKnowledgeRows();
            var after=game.View(0);
            Require(after.Exploration!.Explored(x,y) && !held.Explored(x,y) &&
                !game.View(1).Exploration!.Explored(x,y) && !RidgeVision.Current(after,x,y),
                "History was lost or leaked through a skipped publication");
            bool refused=false;
            try { held.CopyTo(1,map,new byte[RidgeExploration.Columns(map)*RidgeExploration.Rows(map)]); }
            catch(InvalidOperationException) { refused=true; }
            Require(refused,"Exploration on the wrong seat was accepted");
            var clone=Duel.RestoreState(game.SaveState(),game.Scale,ground);
            clone.RestoreKnowledge(game.CaptureKnowledge());
            Require(after.Exploration.SameCoverage(clone.View(0).Exploration),"Checkpoint forgot explored land");
            clone.RestoreKnowledge(checkpoint);
            Require(held.SameCoverage(clone.View(0).Exploration) && !clone.View(0).Exploration!.Explored(x,y),
                "A seek retained future exploration");
            var beforeDense=game.KnowledgeWork;
            game.KnowledgePose(0,1,0);
            var dense=game.KnowledgeWork;
            game.CheckKnowledgeRows();
            Require(dense.Tests-beforeDense.Tests>local.Tests-quiet.Tests,"Dense movement control did not exercise more rows");
            // Disclose a building then withdraw without producing a lens.
            // A later seat switch must recover its last authorized timestamp.
            int gap=game.Config.Sight(Hull.Heavy)/2;
            var lot=ScaleLot(game,Hull.Base,gap);
            int house=game.StageScaleActor(1,Hull.Base,(lot.X,lot.Y),hold:true);
            int eye=game.StageScaleActor(0,Hull.Heavy,lot.ToWorld(-lot.LocalHalfX-gap,0),hold:true);
            game.PrepareKnowledge();
            var active=game.Exploration(0)!;
            Require(game.KnowsActor(0,house),"Missing live building control");
            BuildingWindowChecks(game,house,gap);
            int seenAt=game.Tick;
            game.KnowledgePose(eye,observer.X,observer.Y);
            Require(!game.KnowsActor(0,house) && game.Exploration(0)!.Buildings.ToArray().Any(site=>
                site.Id==house && !site.VisibleNow && site.LastSeenTick==seenAt) &&
                active.Buildings.ToArray().Any(site=>site.Id==house && site.VisibleNow) &&
                !game.Exploration(1)!.Buildings.ToArray().Any(site=>site.Id==house),
                "A historical structure was lost, overwritten or shared with another seat");
            Console.WriteLine($"PASS knowledge work (visits, tests, full, local) start={old} quiet={quiet} local={local} dense={dense}");
        }

        // A concentrated column contains stationary, sight-sharing actors
        // and a forward opponent. Only one observer moves. Stage the
        // same change in an unchanged roster, a forced identity remap and a
        // direct rebuild without the grid. Version changes are test inputs.
        internal sealed record StationarySightInputs(int Eye,int Tick,int Actors);

        private static RidgeDeployment StationarySightDeployment(RidgeMap survey)
        {
            const int seats=RidgeCapacity.Participants,viewer=2,owner=0;
            var people=MatchFixtures.People(seats);
            var p=people[viewer];
            people[viewer]=new RidgeParticipant(p.Id,people[owner].Team,p.Faction,p.Controller,sight:1<<owner);
            // An authoritative deployment realizes private deposits once.
            // Every test path builds separate actors and warmed sight state.
            return new RidgeDeployment(new RidgeRoster(people),survey,MatchFixtures.Rules(seats));
        }

        private static (Duel Game,StationarySightInputs Inputs) PrepareStationarySight(RidgeDeployment deployment,bool record)
        {
            var game=new Duel(deployment);
            if(record) Scenario.Record(game);
            CommitRoster(game);
            var lanes=game.DensityLanes(false);
            // Rank zero retains the original forward opponent. At rank
            // one, the first column is the moving donor and the second
            // is a stationary hostile. Keep the same rows and owners.
            int donorIndex=RidgeMap.Banks,probeIndex=donorIndex+1;
            var donor=lanes[donorIndex];
            var probe=lanes[probeIndex];
            var ground=game.OccupiedFixtureGround;
            long reach=RidgeTactics.MaximumSight(game.Config,donor.Sight);
            long limit=reach*reach;
            bool Room(int x,int y)
            {
                for(int i=0;i<lanes.Length;i++)
                {
                    if(i==probeIndex) continue;
                    var row=lanes[i];
                    long dx=(long)x-row.X,dy=(long)y-row.Y;
                    long gap=ground.Scale.Gap(probe.Kind,row.Kind)+2L;
                    if(dx*dx+dy*dy<gap*gap) return false;
                }
                return game.ClearWatchLane(1,probe.Kind,x,y,x+2,y);
            }

            // Choose a real stand inside both rectangles and beyond
            // both maximum sight circles. The result must not depend
            // on grid cell alignment or another observer's current cue.
            bool found=false;
            foreach(var (x,y) in SurveyStands(ground,(donor.X,donor.Y)))
            {
                long dx=(long)x-donor.X,dy=(long)y-donor.Y;
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))>reach) break;
                long moved=dx-1;
                if(Math.Abs(moved)>reach || dx*dx+dy*dy<=limit || moved*moved+dy*dy<=limit ||
                    !Room(x,y)) continue;
                lanes[probeIndex]=(probe.Kind,x,y,probe.Sight);
                found=true;
                break;
            }
            Require(found,$"No open stationary hostile in both sight rectangles outside both radii on {ground.Code}.");
            var pair=game.StageDensity(lanes,RidgeCapacity.PairedSeats,false);
            return (game,new StationarySightInputs(pair.Eye,game.Tick,game.ActorMembership.Field));
        }

        internal static (Duel Game,StationarySightInputs Inputs) AuthorStationarySight() =>
            PrepareStationarySight(StationarySightDeployment(Scenario.Situation.Proposals(RidgeMap.Reference)),record:true);

        internal static bool AtStationarySightCut(Duel game,StationarySightInputs input) =>
            game.StagedSource && game.AllActiveSeatsReady && game.SeatCount==RidgeCapacity.Participants &&
            game.Tick==input.Tick && game.ActorMembership.Field==input.Actors && input.Actors>Duel.IndexedRoster &&
            game.CanSeeThrough(2,0) && game.View(0).ReportedContact(input.Eye) is { Seat:0 };

        private static void StationarySightings(bool saved=false)
        {
            const int seats=RidgeCapacity.Participants,viewer=2,owner=0;
            var prior=saved ? null : StationarySightDeployment(RidgeMap.Reference);
            (Duel Game,StationarySightInputs Inputs) Setup()
            {
                if(!saved) return PrepareStationarySight(prior!,record:false);
                var cut=Scenario.Situation.Load<StationarySightInputs>("sight-stationary",startGameplay:false);
                cut.Game.PrepareKnowledge();
                cut.Game.CheckKnowledgeRows();
                return cut;
            }
            var (dirty,input)=Setup();
            var remap=Setup().Game;
            var direct=Setup().Game;
            MatchSightOpening(dirty,remap,direct);
            int eye=input.Eye;
            int rank=dirty.EyeRank(eye);
            var mark=dirty.KnownSighting(viewer,eye);
            Require(mark.Serial>0 && dirty.CanSeeThrough(viewer,owner),"Missing granted observer control.");
            foreach(var game in new[]{dirty,remap,direct})
            {
                // Keep the nudge and the selected refresh in one recorded edit.
                // Sealing the nudge alone would run the dirty refresh first.
                using var edit=new Scenario.Edit(game);
                var before=game.KnowledgeWork;
                var index=game.KnowledgeIndexWork;
                var cost=game.Detection;
                long skipped=game.SkippedSightGrants;
                long marks=game.DirectSightMarks;
                game.NudgeEye(rank);
                if(game==remap) game.StageIdentityRemap();
                if(game==direct) game.CheckUnpublished(scan:true);
                else game.PrepareKnowledge();
                var after=game.KnowledgeWork;
                long origins=game.KnowledgeIndexWork.Origins-index.Origins;
                long visits=after.Visits-before.Visits,tests=after.Tests-before.Tests;
                string path=game==dirty ? "dirty" : game==remap ? "remap" : "direct";
                skipped=game.SkippedSightGrants-skipped;
                int rows=game.ActorMembership.Field;
                var end=game.Detection;
                long unchanged=end.Unchanged-cost.Unchanged,outside=end.Outside-cost.Outside;
                Require(end.Full-cost.Full==(game==direct ? 1 : 0) &&
                    end.Remap-cost.Remap==(game==remap ? 1 : 0) && end.Dirty-cost.Dirty==(game==dirty ? 1 : 0) &&
                    end.Changes-cost.Changes==(game==direct ? 0 : 1) && end.Points==cost.Points &&
                    end.Private-cost.Private==tests && (game==direct ? unchanged==0 : unchanged>0),
                    $"Unattributed private work on {path}, unchanged={unchanged}");
                Console.WriteLine($"Sight {path} visits={visits} tests={tests} origins={origins} rows={rows} skippedGrants={skipped} unchanged={unchanged} outside={outside}");
                Require(origins==(game==dirty ? 1 : game.ActorMembership.Field) &&
                    after.Full-before.Full==(game==direct ? seats : 0) &&
                    after.Local-before.Local==(game==direct ? 0 : seats),"Wrong sight path "+path);
                // All targets here are alive. Charge the eye read even
                // when it skips disclosure. Rebuilds also gather the full
                // roster, and an identity remap probes its surviving tail.
                long preparation=origins+(game==dirty ? 0 : rows)+(game==remap ? 1 : 0);
                Require(visits==preparation+tests+skipped+outside,
                    $"Unaccounted sight candidates on {path}, visits {visits}, preparation {preparation}, tests {tests}, skipped {skipped}.");
                // StageDensity supplies one site per seat and equal mobile
                // columns. Only donors' viewers can see a changed footprint.
                // Charge every other possible target plus the moving eye for
                // every seat. Rechecking the whole column fails this bound.
                int column=(rows-seats)/RidgeCapacity.PairedSeats;
                int recipients=Enumerable.Range(0,seats).Count(s=>game.CanSeeThrough(s,owner));
                long possible=recipients*game.PossibleSightTargets(rank);
                Require(unchanged<=possible,$"Sight {path} rechecked {unchanged} static targets, at most {possible} in reach.");
                // This one optical change selects its own rank through each
                // authorized footprint. All other seats still need its bit.
                Require(game.DirectSightMarks-marks==(game==direct ? 0 : seats-recipients),
                    $"Wrong direct target marks on {path}.");
                Require(game==direct ? tests==(long)rows*seats && skipped==0 && outside==0 :
                    skipped>0 && outside>=recipients && tests>=seats && tests+outside<=seats+recipients*(rows-column),
                    $"Repeated or missing grant work on {path}, tests {tests}, skipped {skipped}, outside {outside}, recipients {recipients}.");
                game.CheckKnowledgeRows();
                Require(game.KnownSighting(viewer,eye)==mark,"Unchanged donor cue restarted.");
            }
            foreach(var game in new[]{dirty,remap})
            {
                Require(game.SaveState().SequenceEqual(direct.SaveState()),"Sight cut changed authority.");
                for(int seat=0;seat<seats;seat++)
                {
                    var actual=game.View(seat);
                    var expected=direct.View(seat);
                    Require(SeatPacket(actual).SequenceEqual(SeatPacket(expected)) &&
                        actual.Exploration!.SameCoverage(expected.Exploration) &&
                        actual.Units.Zip(expected.Units,(a,b)=>a.SameSighting(b)).All(x=>x),
                        $"Stationary sight cut differs for seat {seat}.");
                }
            }
            var site=ScaleLot(dirty,Hull.Depot,dirty.Scale.Gap(Hull.Heavy,Hull.Worker),seat:owner);
            int depot=dirty.StageScaleActor(owner,Hull.Depot,(site.X,site.Y));
            dirty.CheckFoundationLoss(depot,viewer);
        }

        internal sealed record RemappedSightInputs(int Target,int Eye,int Tick,int Actors);

        private static RidgeDeployment RemappedSightDeployment(RidgeMap survey) =>
            new RidgeDeployment(new RidgeRoster(MatchFixtures.People(RidgeCapacity.Participants)),
                survey,MatchFixtures.Rules(RidgeCapacity.Participants));

        private static (Duel Game,RemappedSightInputs Inputs) PrepareRemappedSight(RidgeDeployment deployment,bool record)
        {
            var game=new Duel(deployment);
            if(record) Scenario.Record(game);
            Scenario.Audience(game);
            CommitRoster(game);
            var pair=game.StageDensity(game.DensityLanes(false),RidgeCapacity.PairedSeats,false);
            return (game,new RemappedSightInputs(pair.Target,pair.Eye,game.Tick,game.ActorMembership.Field));
        }

        internal static (Duel Game,RemappedSightInputs Inputs) AuthorRemappedSight() =>
            PrepareRemappedSight(RemappedSightDeployment(Scenario.Situation.Proposals(RidgeMap.Reference)),record:true);

        internal static bool AtRemappedSightCut(Duel game,RemappedSightInputs input) =>
            game.StagedSource && game.AllActiveSeatsReady && game.CanWatch && game.SeatCount==RidgeCapacity.Participants &&
            game.Tick==input.Tick && game.ActorMembership.Field==input.Actors &&
            input.Actors>2*Duel.PublicationWidth && input.Target!=input.Eye &&
            game.View(1).ReportedContact(input.Target) is { Seat:1 } &&
            game.View(0).ReportedContact(input.Eye) is { Seat:0 };

        private static void RemappedSightings(bool saved=false)
        {
            const int seats=RidgeCapacity.Participants,width=Duel.PublicationWidth;
            var prior=saved ? null : RemappedSightDeployment(RidgeMap.Reference);
            (Duel Game,RemappedSightInputs Inputs) Setup(RidgeMap? ground=null)
            {
                if(!saved) return PrepareRemappedSight(prior!,record:false);
                var cut=Scenario.Situation.Load<RemappedSightInputs>("sight-remapped",
                    startGameplay:false,openingTerrain:ground);
                cut.Game.PrepareKnowledge();
                cut.Game.CheckKnowledgeRows();
                return cut;
            }
            var (game,input)=Setup();
            var oracle=Setup(game.CheckpointTerrain.DepositGround()).Game;
            MatchSightOpening(game,oracle);
            int target=input.Target,eye=input.Eye;
            var allocator=new Duel.SightAllocator();
            Duel.WorldGeneration held;
            byte[] original;
            using(game.OwnActorColumns(allocator))
            using(game.Recording)
            {
                var publish=game.LivePublisher();
                held=publish(0);
                original=SeatPacket(oracle.WatchReport(1));
                var marker=Actor(game,0,target);
                var survivor=Actor(game,1,eye);
                var prefix=game.KnowledgePageVersion(0,0);
                var shifted=game.KnowledgePageVersion(0,1);
                long local=0,full=0;
                var readers=SightReaders(game);
                var checks=SightReaders(oracle);
                void Compare(Action<Duel> edit)
                {
                    // A compound edit must reach the same observation boundary
                    // in both branches before either recorder seals it.
                    using var gameEdit=new Scenario.Edit(game);
                    using var oracleEdit=new Scenario.Edit(oracle);
                    var before=game.KnowledgeWork;
                    var initial=oracle.KnowledgeWork;
                    long origins=game.KnowledgeIndexWork.Origins;
                    edit(game);
                    edit(oracle);
                    game.PrepareKnowledge();
                    oracle.CheckUnpublished(scan:true);
                    var a=game.KnowledgeWork;
                    var b=oracle.KnowledgeWork;
                    Require(before.Full==a.Full && a.Local-before.Local==seats &&
                        b.Full-initial.Full==seats && game.KnowledgeIndexWork.Origins-origins==game.ActorMembership.Field &&
                        a.Tests-before.Tests<b.Tests-initial.Tests,
                        $"Roster edit rebuilt every seat {before} -> {a} vs {initial} -> {b}.");
                    local+=a.Tests-before.Tests;
                    full+=b.Tests-initial.Tests;
                    game.CheckKnowledgeRows();
                    var cut=publish(0);
                    for(int seat=0;seat<seats;seat++)
                    {
                        var actual=cut.View(seat);
                        var expected=oracle.WatchReport(seat);
                        Require(readers[seat].ReadSnapshot(actual).SequenceEqual(checks[seat].ReadSnapshot(expected)) &&
                            actual.Exploration!.SameCoverage(expected.Exploration) &&
                            actual.Units.Zip(expected.Units,(x,y)=>x.SameSighting(y)).All(s=>s),
                            $"Remapped disclosure or cue differs for {seat}.");
                    }
                }

                // Cross bit 63 and retire the partial final page. Leave
                // the first page intact and exercise an edit on a survivor.
                int tail=game.ActorMembership.Field-2*width;
                var drops=Enumerable.Range(2*width-tail/2,tail-2).Prepend(width+2).Prepend(width).ToArray();
                Compare(d=>{ d.NudgeEye(width+1); d.LoseEyes(drops); });
                Require(game.ActorMembership.Field==2*width && game.KnowledgePageVersion(0,0)==prefix &&
                    game.KnowledgePageVersion(0,1)!=shifted && survivor.SameSighting(Actor(game,1,eye)),
                    "Wrong page retired or unrelated survivor lost its mark.");
                Compare(d=>d.StageObservedTransfer(1,target));
                var replaced=Actor(game,0,target);
                Require(!marker.SameSighting(replaced),"Recycled ID retained its observer cue.");
                Compare(d=>d.StageObservedTransfer(2,target));
                var transferred=Actor(game,0,target);
                Require(transferred.Seat==2 && !replaced.SameSighting(transferred) &&
                    !game.KnowsActor(1,eye),"Losing the final local eye left an old-owner disclosure.");
                Compare(d=>d.LoseEyes(d.EyeRank(target)));
                Require(!game.KnowsActor(0,target),"Retired identity remained visible.");
                Compare(d=>d.ReturnEye(marker));
                Require(!survivor.SameSighting(Actor(game,1,eye)),"Returning eye revived a stale cue.");

                // Force native retirement-list growth. A rejected storage
                // span must not expose half-remapped membership on retry.
                using(new Scenario.Edit(game))
                {
                    game.LoseEyes(Enumerable.Range(width,tail+1).ToArray());
                    allocator.ShortRetirements=true;
                    try { game.PrepareKnowledge(); throw new Exception("Accepted short retirement list."); }
                    catch(InvalidOperationException e) when(e.Message=="Invalid phase list storage.") { }
                    Require(!allocator.ShortRetirements,"Wrong remap allocation failed.");
                    game.PrepareKnowledge();
                    game.CheckKnowledgeRows();
                }
                Console.WriteLine($"PASS sight remap localTests={local} forcedFullTests={full}");
                game.CheckPackedEyes(allocator);
                game.CheckJournalBounds(allocator);
            }
            Require(allocator.Store.Live==0 && original.SequenceEqual(SeatPacket(held.View(1))),
                "Native storage leak or deferred reader inherited a later rank.");
        }

        private static readonly (int Seats,int Owners,bool Spread,bool Grant)[] MatchedSightVariants =
        {
            (RidgeCapacity.Participants,RidgeCapacity.PairedSeats,false,false),
            (RidgeCapacity.PairedSeats,RidgeCapacity.PairedSeats,false,false),
            (RidgeCapacity.PairedSeats,RidgeCapacity.PairedSeats,true,false),
            (RidgeCapacity.Participants,RidgeCapacity.PairedSeats,true,false),
            (RidgeCapacity.Participants,RidgeCapacity.Participants,true,false),
            (RidgeCapacity.Participants,RidgeCapacity.PairedSeats,false,true)
        };

        internal sealed record MatchedSightInputs(bool Sparse,int Variant,int Active,int Target,int Eye,int Tick);

        internal static IEnumerable<(string Id,bool Sparse,int Variant)> MatchedSightRecipes()
        {
            foreach(bool sparse in new[]{false,true})
                for(int variant=0;variant<MatchedSightVariants.Length;variant++)
                    yield return (MatchedSightRecipe(sparse,variant),sparse,variant);
        }

        private static string MatchedSightRecipe(bool sparse,int variant) =>
            $"sight-density-{(sparse ? "sparse" : "dense")}-{variant}";

        private static Duel OpenMatchedSight(RidgeMap survey,int seats,bool grant,bool record=false)
        {
            const int all=RidgeCapacity.Participants,viewer=2;
            var people=MatchFixtures.People(seats);
            if(seats==all)
            {
                var p=people[viewer];
                people[viewer]=new RidgeParticipant(p.Id,people[0].Team,p.Faction,p.Controller,
                    sight:grant ? 1<<0 : 0);
            }
            var game=new Duel(new RidgeDeployment(new RidgeRoster(people),survey,MatchFixtures.Rules(all)));
            if(record) Scenario.Record(game);
            CommitRoster(game);
            return game;
        }

        internal static (Duel Game,MatchedSightInputs Inputs) AuthorMatchedSight(bool sparse,int variant)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var (seats,owners,spread,grant)=MatchedSightVariants[variant];
            var source=OpenMatchedSight(survey,RidgeCapacity.Participants,false,record:variant==0);
            var lanes=source.DensityLanes(sparse);
            var game=variant==0 ? source : OpenMatchedSight(survey,seats,grant,record:true);
            var (target,eye)=game.StageDensity(lanes,owners,spread,orderedFootprints:true);
            return (game,new MatchedSightInputs(sparse,variant,lanes.Length,target,eye,game.Tick));
        }

        internal static bool AtMatchedSightCut(Duel game,MatchedSightInputs input,bool sparse,int variant)
        {
            var (seats,owners,_,grant)=MatchedSightVariants[variant];
            return input.Sparse==sparse && input.Variant==variant && input.Tick==game.Tick &&
                input.Active==Duel.IndexedRoster*RidgeMap.Banks && input.Target!=input.Eye &&
                game.StagedSource && game.AllActiveSeatsReady && game.SeatCount==seats &&
                game.ActorMembership.Field==input.Active+seats &&
                Enumerable.Range(0,seats).Count(seat=>game.View(seat).Units.Any(u=>u.Seat==seat && RidgeStats.Mobile(u.Kind)))==owners &&
                (seats!=RidgeCapacity.Participants || game.CanSeeThrough(2,0)==grant);
        }

        private static void MatchedSightDensity(bool saved=false)
        {
            const int all=RidgeCapacity.Participants,viewer=2;
            var prior=saved ? null : RidgeMap.Reference.WithPrivateDeposits();
            // Vary seat count without redistributing a sensor, then vary
            // distribution without changing the number or range of sensors.
            // Two-seat matches require opposing teams, so only the matched
            // eight-seat pair can toggle the unilateral grant.
            long dense=0;
            foreach(bool sparse in new[]{false,true})
            {
                var source=saved ? null : OpenMatchedSight(prior!,all,false);
                var lanes=source?.DensityLanes(sparse);
                long baseline=0,warmed=0;
                int activeLanes=0;
                RidgeMap? ground=null;
                (Hull Kind,double X,double Y,int Sight)[]? movers=null;
                for(int variant=0;variant<MatchedSightVariants.Length;variant++)
                {
                    var (seats,owners,spread,grant)=MatchedSightVariants[variant];
                    Duel game;
                    int target,eye,active;
                    if(saved)
                    {
                        var cut=Scenario.Situation.Load<MatchedSightInputs>(MatchedSightRecipe(sparse,variant),
                            startGameplay:false,openingTerrain:ground);
                        game=cut.Game;
                        (target,eye,active)=(cut.Inputs.Target,cut.Inputs.Eye,cut.Inputs.Active);
                        game.PrepareKnowledge();
                        game.CheckKnowledgeRows();
                    }
                    else
                    {
                        game=variant==0 ? source! : OpenMatchedSight(prior!,seats,grant);
                        (target,eye)=game.StageDensity(lanes!,owners,spread,orderedFootprints:true);
                        active=lanes!.Length;
                    }
                    string label=$"sparse={sparse} seats={seats} owners={owners} spread={spread} grant={grant}";
                    if(variant==0)
                    {
                        ground=game.CheckpointTerrain;
                        movers=game.DensityMoverShape();
                    }
                    else
                    {
                        var terrain=game.CheckpointTerrain;
                        Require(terrain.SameSurvey(ground) && terrain.SameDeposits(ground) &&
                            movers!.SequenceEqual(game.DensityMoverShape()),
                            $"Matched sight fixture changed the survey or moving sensors {label}.");
                    }
                    var first=game.DensityCut(active,owners,false,label);
                    var next=game.DensityCut(active,owners,true,label);
                    if(variant==0) { baseline=first; warmed=next; activeLanes=active; }
                    Require(first==baseline && next==warmed,
                        $"Seat or owner count changed the physical sight footprint {label}.");
                    if(seats!=all || spread) continue;
                    Require(!game.CanSeeThrough(0,viewer) && game.CanSeeThrough(viewer,0)==grant &&
                        game.KnowsActor(viewer,target)==grant,"Missing unilateral sight control.");
                    if(!grant) continue;
                    using var grantPlay=Scenario.TimedGameplay(game,MatchedSightRecipe(sparse,variant));
                    var held=game.View(viewer);
                    var frozen=SeatPacket(held);
                    var donor=Actor(game,viewer,eye);
                    var seen=Actor(game,viewer,target);
                    Require(game.Apply(0,new Directive(Maneuver.Concede)) && game.Winner<0,
                        "Observer surrender did not leave an active contest.");
                    game.PrepareKnowledge();
                    game.CheckKnowledgeRows();
                    Require(!game.CanSeeThrough(viewer,0) && !game.KnowsActor(viewer,target),
                        "Departed donor retained a private sighting.");
                    game.Step();
                    game.RecoverDensitySight(viewer,donor);
                    Require(!game.CanSeeThrough(viewer,0) && !seen.SameSighting(Actor(game,viewer,target)) &&
                        frozen.SequenceEqual(SeatPacket(held)),"Reacquisition revived borrowed history.");
                }
                if(!sparse) dense=baseline;
                else
                {
                    Require(baseline>dense,$"Sparse and dense coverage did not separate {baseline} vs {dense}.");
                    Console.WriteLine($"PASS shared sight cut, {activeLanes} open lanes, dense {dense} cells, sparse {baseline}.");
                }
            }
        }

        private static void DenseKnowledge()
        {
            CheckDenseKnowledge(false);
            CheckDenseKnowledge(true);
        }

        internal sealed record DenseSightInputs(int Target,int Tick,int Actors);

        private static RidgeDeployment DenseSightDeployment(RidgeMap survey)
        {
            // Seat 1 may borrow seat 0. The reverse is deliberately absent.
            var people=MatchFixtures.People(RidgeCapacity.Participants,teamSize:2);
            var p=people[1];
            people[1]=new RidgeParticipant(p.Id,p.Team,p.Faction,p.Controller,sight:1<<0);
            return new RidgeDeployment(new RidgeRoster(people),survey,MatchFixtures.Rules(people.Length));
        }

        private static (Duel Game,DenseSightInputs Inputs) PrepareDenseSight(RidgeDeployment deployment,bool record)
        {
            var game=new Duel(deployment);
            if(record) Scenario.Record(game);
            CommitRoster(game);
            game.StageSensorReserve();
            game.StageRosterGun(0,0);
            int gap=game.Scale.Gap(Hull.Patrol,Hull.Patrol);
            int target=game.StageRosterGun(2,gap);
            // A cluster outside maximum sight can still occupy a cell
            // in the rectangular sensor query. The oracle checks misses.
            int edge=RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Patrol));
            for(int seat=3;seat<game.SeatCount;seat++)
                game.StageRosterGun(seat,-edge-(seat-2)*gap);
            return (game,new DenseSightInputs(target,game.Tick,game.ActorMembership.Field));
        }

        internal static (Duel Game,DenseSightInputs Inputs) AuthorDenseSight() =>
            PrepareDenseSight(DenseSightDeployment(Scenario.Situation.Proposals(RidgeMap.Reference)),record:true);

        internal static bool AtDenseSightCut(Duel game,DenseSightInputs input) =>
            game.StagedSource && game.AllActiveSeatsReady && game.SeatCount==RidgeCapacity.Participants &&
            game.Tick==input.Tick && game.ActorMembership.Field==input.Actors && input.Actors>Duel.IndexedRoster &&
            game.CanSeeThrough(1,0) && !game.CanSeeThrough(0,1) &&
            game.View(2).ReportedContact(input.Target) is { Seat:2,Kind:Hull.Patrol };

        private static void CheckDenseKnowledge(bool partial,bool saved=false)
        {
            var deployment=saved ? null : DenseSightDeployment(RidgeMap.Reference);
            (Duel Game,int Target) Setup()
            {
                var (game,input)=saved ? Scenario.Situation.Load<DenseSightInputs>("sight-dense",startGameplay:false) :
                    PrepareDenseSight(deployment!,record:false);
                game.PrepareKnowledge();
                game.CheckKnowledgeRows();
                return (game,input.Target);
            }
            var (live,target)=Setup();
            var (reference,other)=Setup();
            var (retry,failed)=Setup();
            MatchSightOpening(live,reference,retry);
            var prior=live.KnownSighting(1,target);
            var readers=SightReaders(live);
            var checks=SightReaders(reference);
            var restored=SightReaders(retry);
            var allocator=new Duel.SightAllocator();
            using(live.OwnActorColumns(allocator))
            using(live.Recording)
            {
                if(!partial) live.CheckPointClears();
                int centre=RidgeLayout.OriginX;
                int near=centre+live.Scale.Gap(Hull.Patrol,Hull.Patrol);
                foreach(int x in new[]{near+1,centre+RidgeLayout.InnerToe,near})
                {
                    bool mixed=partial && x!=near+1;
                    var a=live.CheckDenseSight(target,x,false,warmed:x!=near+1,mixed:mixed);
                    var b=reference.CheckDenseSight(other,x,true,mixed:mixed);
                    bool fail=x==near+1;
                    if(fail) retry.FaultPoints();
                    using(RidgePreparation.Control(fail ? 2 : 1,reverse:true))
                        retry.CheckDenseSight(failed,x,false,mixed:mixed);
                    if(fail) Require(retry.RetriedPoints,"Deliberate point failure never exercised the joined retry.");
                    // A deliberate independent rescan must fail the same
                    // work bound, with identical marks, cue order and land.
                    long limit=(long)live.ActorMembership.Field*live.SeatCount/2;
                    // Only the all-moving fixture covers the whole roster.
                    // Mixed edits already prune unrelated seats in the oracle.
                    Require(a.Tests<b.Tests && a.Visits<b.Visits && (mixed || a.Tests<limit && b.Tests>=limit),
                        $"Dense search did not remove repeated rows {a} vs {b}, bound {limit}");
                    // The reserve deliberately has coincident eyes on each
                    // bank. Count actual calls, independently of query totals.
                    Require(a.Rays>0 && a.Rays<=b.Rays,
                        $"Repeated clear sight lines in the shared search {a.Rays} vs {b.Rays}");
                    for(int seat=0;seat<live.SeatCount;seat++)
                    {
                        var actual=live.View(seat);
                        var expected=reference.View(seat);
                        var recovered=retry.View(seat);
                        var packet=checks[seat].ReadSnapshot(expected);
                        Require(restored[seat].ReadSnapshot(recovered).SequenceEqual(packet) &&
                            recovered.Exploration!.SameCoverage(expected.Exploration) &&
                            recovered.Units.Zip(expected.Units,(row,otherRow)=>row.SameSighting(otherRow)).All(s=>s),
                            $"Partial point cut survived worker retry at {x} for seat {seat}.");
                        Require(readers[seat].ReadSnapshot(actual).SequenceEqual(packet) &&
                            actual.Exploration!.SameCoverage(expected.Exploration) &&
                            actual.Units.Zip(expected.Units,(row,otherRow)=>row.SameSighting(otherRow)).All(s=>s),
                            $"Shared point search changed disclosure at {x} for seat {seat}.");
                    }
                    if(x==near+1) Require(live.KnownSighting(1,target)==prior,"Continuing sight restarted.");
                    else if(x==near) Require(live.KnownSighting(1,target).Serial>prior.Serial,"Reacquisition kept a stale cue.");
                    else Require(!live.KnowsActor(1,target),"A stale shared witness disclosed a departed target.");
                    Console.WriteLine($"PASS dense sight (visits, tests, rays) shared={a} independent={b}");
                }
            }
            Require(allocator.Store.Live==0,"Dense sight retained a native lease.");
        }

        private const int SurveySaturationSeed=68231;
        internal sealed record SurveySaturationInputs(int Tick,int Patrols);

        private static RidgeConfig SurveySaturationRules() => CapacityRules(("fog",1),
            ("sightPercent",RidgeConfig.Setting(GridField("sightPercent")).Max),("weatherTicks",0));

        internal static (Duel Game,SurveySaturationInputs Inputs) AuthorSurveySaturation()
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(SurveySaturationSeed));
            var game=CapacityGame(SurveySaturationRules(),survey:map);
            Scenario.Record(game,seed:SurveySaturationSeed);
            CapacityStart(game);
            game.StageScaleDuel();
            int patrols=game.StageMarchingLines(Duel.IndexedRoster,true);
            Require(patrols==Duel.IndexedRoster,"Incomplete survey formation");
            return (game,new SurveySaturationInputs(game.Tick,patrols));
        }

        internal static bool AtSurveySaturationCut(Duel game,SurveySaturationInputs inputs) =>
            inputs.Tick==1 && game.Tick==inputs.Tick && game.StagedSource && game.AllActiveSeatsReady &&
            game.SourceSeed==SurveySaturationSeed && game.Config.Equals(SurveySaturationRules()) &&
            inputs.Patrols==Duel.IndexedRoster && SurveySaturationPatrols(game).Count==inputs.Patrols;

        private static HashSet<(int Seat,int Id)> SurveySaturationPatrols(Duel game) =>
            Enumerable.Range(0,game.SeatCount).SelectMany(seat=>game.View(seat).Units
                .Where(u=>u.Seat==seat && u.Kind==Hull.Patrol).Select(u=>(seat,u.Id))).ToHashSet();

        internal static int SurveySaturationHistoryInputs=>4+Duel.IndexedRoster;

        internal static void VerifySurveySaturationHistory(Duel game,RecordedMatch cut) =>
            VerifySurveySaturationHistory(game,cut,cut.Input);

        private static void VerifySurveySaturationHistory(Duel game,RecordedMatch cut,Func<int,MatchInput> input)
        {
            Require(cut.Staged && cut.Seed==SurveySaturationSeed && cut.StartTick==0 && cut.EndTick==game.Tick &&
                cut.InputCount==SurveySaturationHistoryInputs,"Changed saturated survey formation history");
            var patrols=SurveySaturationPatrols(game);
            for(int i=0;i<cut.InputCount;i++)
            {
                var row=input(i);
                Require(row.Accepted && (i<2 ? row.Tick==0 && row.Seat==i && row.Origin==InputOrigin.Player && row.Order.Same(Ready) :
                    row.Tick==1 && (i<4 ? row.Origin==InputOrigin.Fixture && row.Seat==-1 :
                        row.Origin==InputOrigin.Player && row.Order.Action==Maneuver.March)),
                    $"Wrong saturated survey formation operation {i}");
                if(i>=4 && !patrols.Remove((row.Seat,row.Order.Unit)))
                    throw new System.IO.InvalidDataException($"Duplicate or foreign saturated survey patrol at operation {i}.");
            }
            if(patrols.Count!=0) throw new System.IO.InvalidDataException("Saturated survey patrol is missing its march.");
        }

        // Stage a dense march on a previously explored lane. Live Admin
        // optics shrink the visible area without deleting any history.
        private static void SurveySaturation()
        {
            int field=GridField("sightPercent");
            var sight=RidgeConfig.Setting(field);
            var (game,_)=Scenario.Situation.Load<SurveySaturationInputs>("sight-survey-saturation",startGameplay:false);
            using var capture=game.Recording!;
            using(Scenario.TimingVerification())
            {
                var opening=capture.Capture();
                VerifySurveySaturationHistory(game,opening);
                // Preserve the original accepted input count but omit the
                // second patrol by repeating the first one's actual command.
                RejectRecording(()=>VerifySurveySaturationHistory(game,opening,i=>opening.Input(i==5 ? 4 : i)),
                    "duplicate and missing saturated survey patrol");
            }
            RidgeExploration original;
            using(Scenario.TimedGameplay(game,"survey-saturation-tune"))
            {
                original=game.View(0).Exploration!;
                Scenario.Order(game,0,new Directive(Maneuver.Tune,field,sight.Min,game.ConfigRevision));
            }
            var start=capture.Capture();
            var ground=game.CheckpointTerrain.DepositGround();
            var scan=start.Timeline.Open(start.Timeline.End,ground).VerifiedGame;
            scan.ScanExploration();
            var a=game.ExplorationCost(0);
            var b=scan.ExplorationCost(0);
            var masks=game.SurveySamples(0);
            // Three live cuts exercise repeated coverage and cross-column
            // reuse against the same origins with strip skipping disabled.
            for(int tick=0;tick<3;tick++)
            {
                using(Scenario.TimedGameplay(game,$"survey-saturation-live-{tick}")) game.Step();
                using(Scenario.TimedGameplay(scan,$"survey-saturation-scan-{tick}")) scan.Step();
                game.CheckKnowledgeRows();
                Require(game.SaveState().SequenceEqual(scan.SaveState()),"Saturated survey changed gameplay");
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var actual=game.View(seat);
                    var reference=scan.View(seat);
                    game.CheckTerrainSamples(seat);
                    Require(SameSurveyCut(actual,reference),"Saturated survey lost a private update");
                }
            }
            var live=game.ExplorationCost(0);
            var direct=scan.ExplorationCost(0);
            long cost=live.ProofReads-a.ProofReads+live.ProofWrites-a.ProofWrites;
            long skipped=live.Skipped-a.Skipped,words=live.Words-a.Words,plain=direct.Words-b.Words;
            var end=game.SurveySamples(0);
            long reads=end.Reads-masks.Reads,seeds=end.Seeds-masks.Seeds,writes=live.Writes-a.Writes;
            Console.WriteLine($"Survey mask reads={reads}/{2*words} fullWords={end.Full-masks.Full} seeded={seeds} updated={writes}");
            Require(reads==words && reads>0 && end.Full>masks.Full && seeds==0 && reads+2*writes<2*words,
                "Warm survey reread two masks or rebuilt settled samples");
            Console.WriteLine($"Survey saturated bytes={game.SurveyProofBytes(0)} sources={live.Sources-a.Sources} rows={live.Rows-a.Rows} " +
                $"skipped={skipped} proofReads={live.ProofReads-a.ProofReads} proofWrites={live.ProofWrites-a.ProofWrites} " +
                $"words={words}/{plain} rays={live.Rays-a.Rays} writes={live.Writes-a.Writes}");
            Require(live.Sources-a.Sources==direct.Sources-b.Sources && live.Rows-a.Rows==direct.Rows-b.Rows &&
                // Count the strip proof and a read and write per new cell.
                skipped>0 && direct.Skipped==b.Skipped && words+skipped<=plain && reads+2*writes+cost<plain &&
                live.Rays-a.Rays<=direct.Rays-b.Rays && live.Writes==a.Writes && direct.Writes==b.Writes &&
                original.SameCoverage(game.Exploration(0)),"Warm coverage repeated full scans or skipped new exposure");
            game.CheckSurveyColumns();
            CapacityReplay(capture,game);
            SurveyBoundaries(start,ground);
        }

        // A patrol needs an exposed face and a screened survey sample.
        // Worker races and depot foundation clearance are separate controls.
        private static (int Id,int X,int Y,int TX,int TY) SurveyStand(Duel game,RidgeMap map)
        {
            const int pitch=RidgeExploration.Cell;
            int west=RidgeLayout.OriginX-map.Margin;
            for(int i=0;i<map.GroveCount;i++)
            {
                int id=RidgeFeature.Grove(0,i);
                var open=map.WithClearings(1UL<<id);
                foreach(var g in RidgeFeature.WoodlotBodies(map,id))
                {
                    int tx=west+(g.X-west)/pitch*pitch+pitch/2;
                    int ty=map.Bottom-(map.Bottom-g.Y)/pitch*pitch-pitch/2;
                    if(!RidgeFeature.WoodlotContains(map,id,tx,ty)) continue;
                    int dx=g.Width+RidgeSite.Access,dy=g.Depth+RidgeSite.Access;
                    foreach(var (x,y) in new[]{(g.X,g.Y+dy),(g.X,g.Y-dy),(g.X+dx,g.Y),(g.X-dx,g.Y)})
                    {
                        var lip=RidgeFeature.Point(map,id,x,y);
                        if(game.OpenProjectStand(Hull.Patrol,x,y) && map.FireLine(x,y,lip.X,lip.Y) &&
                            !map.Clear(x,y,tx,ty) && open.Clear(x,y,tx,ty)) return (id,x,y,tx,ty);
                    }
                }
            }
            throw new InvalidOperationException($"No screened patrol survey sample on {map.Code}");
        }

        private const int SurveyClearingSeed=68231;
        internal sealed record SurveyClearingInputs(int Grove,int X,int Y,int TX,int TY);

        internal static (Duel Game,SurveyClearingInputs Inputs) AuthorSurveyClearing()
        {
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(SurveyClearingSeed,false));
            var game=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,RiverSettings(),survey:map);
            Scenario.Record(game,seed:SurveyClearingSeed);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Crossing readiness");
            var (id,x,y,tx,ty)=SurveyStand(game,game.CheckpointTerrain);
            return (game,new SurveyClearingInputs(id,x,y,tx,ty));
        }

        internal static bool AtSurveyClearingCut(Duel game,SurveyClearingInputs inputs)
        {
            var map=game.CheckpointTerrain;
            var (id,x,y,tx,ty)=inputs;
            if(game.Tick!=0 || game.StagedSource || !game.AllActiveSeatsReady ||
                game.SourceSeed!=SurveyClearingSeed || !game.Config.Equals(RiverSettings()) ||
                !Enumerable.Range(0,map.GroveCount).Any(i=>id==RidgeFeature.Grove(0,i))) return false;
            var lip=RidgeFeature.Point(map,id,x,y);
            return RidgeFeature.WoodlotContains(map,id,tx,ty) && game.OpenProjectStand(Hull.Patrol,x,y) &&
                map.FireLine(x,y,lip.X,lip.Y) && !map.Clear(x,y,tx,ty) && map.WithClearings(1UL<<id).Clear(x,y,tx,ty);
        }

        internal static void VerifySurveyClearingHistory(Duel game,RecordedMatch cut)
        {
            Require(!cut.Staged && cut.Seed==SurveyClearingSeed && cut.StartTick==0 && cut.EndTick==game.Tick &&
                cut.InputCount==RidgeCapacity.PairedSeats,"Changed clearing survey readiness history");
            for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
            {
                var row=cut.Input(seat);
                Require(row.Tick==0 && row.Seat==seat && row.Origin==InputOrigin.Player && row.Accepted &&
                    row.Order.Same(Ready),"Missing clearing survey readiness order");
            }
        }

        // The real clearing command must retire both endpoint and strip
        // proofs for its observer, while the other seat retains its woods.
        private static void SurveyClearing()
        {
            var (game,inputs)=Scenario.Situation.Load<SurveyClearingInputs>("sight-survey-clearing",startGameplay:false);
            var map=game.CheckpointTerrain;
            var (scan,control)=Scenario.Situation.Load<SurveyClearingInputs>("sight-survey-clearing",
                startGameplay:false,openingTerrain:map.DepositGround());
            Require(inputs==control,"Mismatched clearing survey inputs");
            MatchSightOpening(game,scan);
            scan.ScanExploration();
            var (id,x,y,tx,ty)=inputs;
            int Stage(Duel d) => TerrainStand(d,map,0,Hull.Patrol,x,y);
            var initial=game.ExplorationCost(0);
            var prior=scan.ExplorationCost(0);
            int patrol=Stage(game);
            Require(Stage(scan)==patrol,"Mismatched clearing witness");
            var held=game.View(0);
            game.CheckTerrainSamples(0);
            Require(SameSurveyCut(held,scan.View(0)) && !held.Exploration!.Explored(tx,ty),
                "A terrain endpoint was disclosed before clearing");
            long rays=game.ExplorationCost(0).Rays-initial.Rays;
            long all=scan.ExplorationCost(0).Rays-prior.Rays;
            Require(rays<all,$"Clearing control exercised no blocked samples {rays}/{all}");
            int steps=0;
            using(Scenario.TimedGameplay(game,"survey-clearing-live"))
            {
                Require(!game.Apply(1,new Directive(Maneuver.ClearSite,patrol,id)),
                    "Rival commanded the survey patrol");
                Order(game,0,Maneuver.ClearSite,patrol,id);
                int budget=Duel.Rate*60;
                while(!game.View(0).Layout.Cleared(id) && budget-->0)
                {
                    game.Step();
                    steps++;
                }
            }
            using(Scenario.TimedGameplay(scan,"survey-clearing-scan"))
            {
                Order(scan,0,Maneuver.ClearSite,patrol,id);
                Advance(scan,steps);
            }
            var cleared=game.View(0);
            var rival=game.View(1);
            Require(cleared.Layout.Cleared(id) && cleared.Exploration!.Explored(tx,ty) &&
                !held.Exploration!.Explored(tx,ty) && !rival.Layout.Cleared(id) && !rival.Exploration!.Explored(tx,ty),
                $"Stand {id} clearing={cleared.Layout.Cleared(id)} explored={cleared.Exploration!.Explored(tx,ty)} " +
                $"held={held.Exploration!.Explored(tx,ty)} rival={rival.Layout.Cleared(id)}/{rival.Exploration!.Explored(tx,ty)}");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                Require(SameSurveyCut(game.View(seat),scan.View(seat)),"Clearing differs from the full survey");
                game.CheckTerrainSamples(seat);
            }
            Console.WriteLine($"Survey clearing rays={rays}/{all} retired private terrain proof, " +
                $"{map.Code} grove={id} stand=({x},{y}) sample=({tx},{ty})");
        }

        private static bool SameSurveyCut(DuelView a,DuelView b) =>
            a.Exploration!.SameCoverage(b.Exploration) &&
            a.Exploration.Buildings.SequenceEqual(b.Exploration!.Buildings) &&
            ObservationBytes(a).SequenceEqual(ObservationBytes(b));

        // Observe immediately after each production building observation.
        // Keep these extra inspection cuts on separate forks of the replay.
        private static void SurveyBoundaries(RecordedMatch start,RidgeMap ground)
        {
            var timeline=start.Timeline;
            var live=timeline.Open(timeline.End,ground).VerifiedGame;
            var full=timeline.Open(timeline.End,ground).VerifiedGame;
            full.ScanExploration();
            var cuts=new Queue<(RidgePhase Phase,DuelView Report)>();
            int matched=0;
            void Read(Duel game,RidgePhase phase)
            {
                if(phase is not (RidgePhase.Allocation or RidgePhase.Standing)) return;
                if(game==full) game.CheckUnpublished(scan:true);
                else game.PrepareKnowledge();
                game.CheckKnowledgeRows();
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var row=game.InspectPhaseView(seat);
                    if(game==live) cuts.Enqueue((phase,row));
                    else
                    {
                        var prior=cuts.Dequeue();
                        Require(phase==prior.Phase && SameSurveyCut(prior.Report,row),
                            $"Private survey changed at {phase} for seat {seat}");
                        matched++;
                    }
                }
            }
            live.PhaseChanged+=phase=>Read(live,phase);
            full.PhaseChanged+=phase=>Read(full,phase);
            using(Scenario.TimedGameplay(live,"survey-phase-live")) live.Step();
            using(Scenario.TimedGameplay(full,"survey-phase-scan")) full.Step();
            Require(matched==2*live.SeatCount && cuts.Count==0 &&
                live.SaveState().SequenceEqual(full.SaveState()),"Missing or divergent observation boundary");
        }

        // Both endpoints stay still. Inserting and retiring an intervening
        // structure must re-evaluate live rays even on fully explored land.
        private static (long Tests,long Visits,long Sources) SurveyWall(RidgeMap survey,bool reserve)
        {
            var game=ScaleBattle(CapacityRules(("fog",1)),map:survey);
            // The reserve is far from the changed wall. Keep both the
            // nearby rays and the distant witnesses on the same field.
            if(reserve) game.StageSensorReserve();
            long totalTests=0,totalVisits=0,totalSources=0;
            int gap=game.Scale.Gap(Hull.Heavy,Hull.Scout);
            var lot=SurveyDepot(game,gap);
            var a=lot.ToWorld(-lot.LocalHalfX-gap,0);
            var b=lot.ToWorld(lot.LocalHalfX+gap,0);
            game.StageScaleActor(0,Hull.Scout,a);
            int target=game.StageScaleActor(1,Hull.Worker,b);
            var before=game.View(0);
            Require(RidgeConvoy.Fits(before.Layout,Hull.Scout,a.X,a.Y) &&
                RidgeConvoy.Fits(before.Layout,Hull.Worker,b.X,b.Y),"Obstructed survey endpoints");
            Require(before.ReportedContact(target)!=null && before.Exploration!.Explored(b.X,b.Y),
                "Missing open survey lane");
            var initial=game.Detection;
            var direct=game.CaptureCheckpoint().Restore();
            direct.RestoreKnowledge(game.CaptureKnowledge());
            void Edit(string label,Action<Duel> change)
            {
                var work=game.KnowledgeWork;
                var scan=direct.KnowledgeWork;
                var old=game.ExplorationCost(0);
                var baseline=direct.ExplorationCost(0);
                change(game);
                change(direct);
                game.PrepareKnowledge();
                direct.CheckUnpublished(scan:true);
                long tests=game.KnowledgeWork.Tests-work.Tests,forced=direct.KnowledgeWork.Tests-scan.Tests;
                long sources=game.ExplorationCost(0).Sources-old.Sources,all=direct.ExplorationCost(0).Sources-baseline.Sources;
                long repairs=game.ExplorationCost(0).RepairSources-old.RepairSources;
                long probes=game.ExplorationCost(0).RepairVisits-old.RepairVisits;
                totalTests+=tests;
                totalVisits+=probes;
                totalSources+=sources;
                Console.WriteLine($"Survey {label} rows={game.ActorMembership.Field} tests={tests}/{forced} sources={sources}/{all} repairs={repairs}/{probes}");
                Require(tests>0 && tests<forced && probes>=repairs && repairs>0 && sources<all,
                    $"Wall {label} did not exercise local detection and exploration");
                Require(game.SaveState().SequenceEqual(direct.SaveState()),"Wall repair changed gameplay");
                for(int seat=0;seat<game.SeatCount;seat++)
                    Require(SameSurveyCut(game.View(seat),direct.View(seat)),$"Wall {label} changed private survey for seat {seat}");
            }
            int wall=0;
            Edit("closure",d=>
            {
                int id=d.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
                if(d==game) wall=id;
                else Require(id==wall,"Mismatched wall identity");
            });
            var closed=game.View(0);
            game.CheckKnowledgeRows();
            Require(!game.KnowsActor(0,target) && closed.Exploration!.Explored(b.X,b.Y) &&
                !closed.Layout.FireLine(a.X,a.Y,b.X,b.Y),"Inserted wall lost history or exposed a target");
            var rays=new RidgeMap.SurveyRays();
            int blocked=0,clear=0;
            foreach(int dy in new[]{0,lot.LocalHalfY-1,lot.LocalHalfY,lot.LocalHalfY+1})
            {
                var left=lot.ToWorld(-lot.LocalHalfX-gap,dy);
                var right=lot.ToWorld(lot.LocalHalfX+gap,dy);
                rays.Begin(closed.Layout,left.X,left.Y,right.X-left.X);
                bool expected=closed.Layout.FireLine(left.X,left.Y,right.X,right.Y);
                Require(rays.FireLine(right.X,right.Y)==expected,"Survey skipped a grazing wall");
                if(expected) clear++; else blocked++;
            }
            rays.Clear();
            // A deliberately fresh survey of the closed position lacks
            // the earlier coverage. Losing the same wall must expose new
            // ground even with both endpoints and their sensor keys fixed.
            var fresh=game.CaptureCheckpoint().Restore();
            var hidden=fresh.View(0).Exploration!;
            Require(!hidden.Explored(b.X,b.Y),"Missing unexplored area behind the wall");
            fresh.RetireSurveyWall(wall);
            Require(fresh.View(0).Exploration!.Explored(b.X,b.Y) && !hidden.Explored(b.X,b.Y),
                "Stationary observer failed to explore the reopened lane");
            Edit("reopening",d=>d.RetireSurveyWall(wall));
            var open=game.View(0);
            game.CheckKnowledgeRows();
            Require(blocked>0 && clear>0 && game.Detection.Full==initial.Full &&
                game.Detection.BlockerCuts==initial.BlockerCuts+2 &&
                game.KnowsActor(0,target) && !open.ReportedContact(target)!.SameSighting(before.ReportedContact(target)!) &&
                closed.ReportedContact(target)==null,"Retired wall kept a stale ray or cue");
            Console.WriteLine($"Survey wall blocked={blocked} clear={clear} local cuts={game.Detection.BlockerCuts-initial.BlockerCuts}");
            return (totalTests,totalVisits,totalSources);
        }

        // Stage the worker on a survey sample. A visible actor near the
        // corner of a cell does not imply an unobstructed ray to its centre.
        // Check the plate, approaches and grazing ray before any wall edit.
        private static RidgeSite SurveyDepot(Duel game,int gap)
        {
            var map=game.View(1).Layout;
            var shape=game.Scale.Site(Hull.Depot);
            int reach=shape.HalfX+gap;
            const int cell=RidgeExploration.Cell;
            int left=RidgeLayout.OriginX-map.Margin;
            RidgeSite Plate(int x,int y) => new RidgeSite(0,1,Hull.Depot,
                left+(x+reach-left)/cell*cell+cell/2-reach,
                map.Bottom-(map.Bottom-y)/cell*cell-cell/2,scale:game.Scale);
            var p=OpenStrip(map,shape.HalfY+cell/2,reach+cell/2,accept:(x,y)=>
            {
                var lot=Plate(x,y);
                int a=lot.X-reach,b=lot.X+reach,row=lot.Y,lip=row+lot.LocalHalfY+1;
                return map.Fits(lot) && map.TimberClear(lot) &&
                    game.OpenProjectStand(Hull.Scout,a,row) && game.OpenProjectStand(Hull.Worker,b,row) &&
                    map.Overhead(b,row)==RidgeMap.Canopy.Open && map.FireLine(a,row,b,row) &&
                    map.FireLine(a,lip,b,lip);
            });
            return Plate(p.X,p.Y);
        }

        // Moving a depot keeps the roster intact. A positive line between
        // stationary endpoints is valid only until a wall crosses it.
        private static void SurveyRelocation()
        {
            var game=ScaleBattle(CapacityRules(("fog",1)));
            int gap=game.Scale.Gap(Hull.Heavy,Hull.Scout);
            var lot=SurveyDepot(game,gap);
            // The other bank has its own relief, water and woodland.
            // Use the public survey for the second clear depot location.
            var map=game.View(1).Layout;
            var p=OpenStrip(map,lot.LocalHalfY,lot.LocalHalfX,anchor:map.Pad(game.View(1).HomePad),
                accept:(x,y)=>Math.Abs(y-lot.Y)>2*lot.LocalHalfY+gap && map.Fits(new RidgeSite(0,1,Hull.Depot,x,y)));
            var away=new RidgeSite(0,1,Hull.Depot,p.X,p.Y);
            int wall=game.StageScaleActor(1,Hull.Depot,(away.X,away.Y));
            var a=lot.ToWorld(-lot.LocalHalfX-gap,0);
            var b=lot.ToWorld(lot.LocalHalfX+gap,0);
            int eye=game.StageScaleActor(0,Hull.Scout,a);
            int target=game.StageScaleActor(1,Hull.Worker,b);
            var before=game.View(0);
            game.CheckUnpublished();
            Require(before.ReportedContact(target)!=null && game.HasSurveyRay(eye,target),
                "Missing warm line before wall relocation");
            var direct=game.CaptureCheckpoint().Restore();
            direct.RestoreKnowledge(game.CaptureKnowledge());
            var initial=game.Detection;
            DuelView Move(RidgeSite site,bool visible)
            {
                game.StageKnowledgeSite(wall,site);
                direct.StageKnowledgeSite(wall,site);
                game.PrepareKnowledge();
                direct.CheckUnpublished(scan:true);
                game.CheckKnowledgeRows();
                Require(game.KnowsActor(0,target)==visible && game.SaveState().SequenceEqual(direct.SaveState()),
                    "Relocated wall retained stale sight or changed gameplay");
                for(int seat=0;seat<game.SeatCount;seat++)
                    Require(SameSurveyCut(game.View(seat),direct.View(seat)),"Relocated wall changed private survey");
                return game.View(0);
            }
            var closed=Move(lot,false);
            var opened=Move(away,true);
            var end=game.Detection;
            Require(end.BlockerCuts==initial.BlockerCuts+2 && end.Dirty==initial.Dirty+2 &&
                end.Full==initial.Full && end.Remap==initial.Remap && closed.ReportedContact(target)==null &&
                opened.ReportedContact(target)!=null && !opened.ReportedContact(target)!.SameSighting(before.ReportedContact(target)!),
                "Same-roster wall failed to invalidate a warm ray and renew the cue");
            Console.WriteLine("Survey relocation invalidated a warm line on two dirty cuts");
        }

        // A newly spotted building changes only one seat's remembered
        // map. Physical disclosure must neither rebuild that seat's whole
        // roster nor repaint the moving eye twice.
        private static void SurveyDiscovery()
        {
            var game=ScaleBattle(CapacityRules(("fog",1)));
            game.StageSensorReserve();
            int gap=game.Scale.Gap(Hull.Heavy,Hull.Patrol);
            var lot=ScaleLot(game,Hull.Depot,gap);
            int wall=game.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y));
            var held=game.View(0);
            int id=held.Units.First(c=>c.Seat==0 && c.Kind==Hull.Patrol).Id;
            Require(!held.Layout.Structures.Any(s=>s.Id==wall) && held.ReportedContact(wall)==null,
                "Private discovery already disclosed");
            var direct=game.CaptureCheckpoint().Restore();
            direct.RestoreKnowledge(game.CaptureKnowledge());
            var work=game.KnowledgeWork;
            var old=game.ExplorationCost(0);
            var other=game.ExplorationCost(1);
            var initial=game.Detection;
            var point=lot.ToWorld(-lot.LocalHalfX-gap,0);
            game.ApproachSurveyWall(id,point);
            direct.ApproachSurveyWall(id,point);
            game.PrepareKnowledge();
            direct.CheckUnpublished(scan:true);
            var result=game.ExplorationCost(0);
            var row=game.View(0);
            Require(game.KnowledgeWork.Full==work.Full && game.Detection.BlockerCuts==initial.BlockerCuts &&
                result.RepairVisits>old.RepairVisits && result.RepairSources==old.RepairSources &&
                game.ExplorationCost(1).RepairVisits==other.RepairVisits &&
                row.ReportedContact(wall)!=null && row.Layout.Structures.Any(s=>s.Id==wall) &&
                held.ReportedContact(wall)==null,"Private discovery rebuilt, repeated or leaked its observer");
            game.CheckKnowledgeRows();
            for(int seat=0;seat<game.SeatCount;seat++)
                Require(SameSurveyCut(game.View(seat),direct.View(seat)),"Private discovery differs from the full survey");
            Console.WriteLine($"Survey discovery tests={game.KnowledgeWork.Tests-work.Tests} visits={result.RepairVisits-old.RepairVisits} repaint={result.RepairSources-old.RepairSources}");
        }

        // Stage two nonoverlapping allied scanners. Remove one contributor,
        // then let the donor withdraw. The surviving enemy stays concealed.
        private static void SurveyContributors()
        {
            const int viewer=0,donor=1,enemy=2;
            var game=MatchFixtures.Create(3,teamSize:2,sight:true);
            using var capture=Scenario.Record(game,watch:true);
            CommitRoster(game);
            game.StageScaleDuel();
            // A screen is a woodland face, independent of who holds a
            // homeland. Use one measured face for all three witnesses.
            var known=game.View(donor);
            var home=known.Layout.Pad(known.HomePad);
            int sector=Enumerable.Range(0,RidgeMap.Banks).OrderBy(i=>
            {
                var grove=known.Layout.Cover(i,0);
                long x=home.X-grove.X,y=home.Y-grove.Y;
                return x*x+y*y;
            }).First();
            var lane=game.ScreenFace(sector);
            var rules=game.Config;
            int first=game.AtScreen(sector,donor,Hull.Scout,rules.ScanRadius,0,lane:lane);
            game.AtScreen(sector,donor,Hull.Scout,rules.EdgeDepth+rules.CloseDetect,0,lane:lane);
            int target=game.AtScreen(sector,enemy,Hull.Scout,rules.EdgeDepth,0,lane:lane);
            var held=game.View(viewer);
            var packet=SeatPacket(held);
            var marker=Actor(game,viewer,target);
            Require(marker.Sighting>0 && Actor(game,enemy,target).Concealed,"Missing borrowed detection control");
            var a=game.Detection;
            game.LoseEyes(game.EyeRank(first));
            var retained=game.View(viewer);
            game.CheckKnowledgeRows();
            Require(game.Detection.Remap==a.Remap+1 && game.Detection.Full==a.Full &&
                marker.SameSighting(retained.ReportedContact(target)!),"Losing one witness erased the other");
            int cursor=capture.InputCount;
            Scenario.Order(game,donor,new Directive(Maneuver.Concede));
            var lost=game.View(viewer);
            Require(!game.CanSeeThrough(viewer,donor) && !game.KnowsActor(viewer,target) &&
                game.KnowsActor(enemy,target) && lost.ReportedContact(target)==null &&
                packet.SequenceEqual(SeatPacket(held)),"Retired donor leaked a sighting or rewrote a held cut");
            var match=capture.Capture();
            match.Verify();
            var rewind=match.Fork(game.Tick,cursor);
            var end=match.Fork(game.Tick);
            Require(SameSurveyCut(retained,rewind.View(viewer)) && SameSurveyCut(lost,end.View(viewer)) &&
                end.SaveState().SequenceEqual(game.SaveState()),"Same-tick seek crossed revocation");
        }

        // Poisoning and post-paint failure stay in unrecorded branches.
        // A retry must discard the worker's private summary with its draft,
        // even when another observer already filled part of the same strip.
        private static void SurveyRetry()
        {
            var game=MatchFixtures.Create(3,teamSize:2,sight:true);
            CommitRoster(game);
            game.StageSensorReserve();
            // Replay restores the private timeline alongside actor state.
            // A raw state checkpoint alone cannot recover prior exploration.
            var knowledge=game.CaptureKnowledge();
            var direct=game.CaptureCheckpoint().Restore();
            direct.RestoreKnowledge(knowledge);
            direct.ScanExploration();
            for(int seat=0;seat<game.SeatCount;seat++)
                Require(SameSurveyCut(game.View(seat),direct.View(seat)),$"Unmatched retry origin for seat {seat}");
            var held=game.View(0);
            var retained=direct.View(0);
            int attempts=game.SurveyAttempts(0);
            var before=game.ExplorationCost(0);
            var masks=game.SurveySamples(0);
            // Leave one direct height request outstanding. Count only
            // the committed retry and open the plane on the next cut.
            game.StageSurveyDemand();
            game.SurveyFault(0,1);
            using(RidgePreparation.Control(game.SeatCount,reverse:true))
                game.KnowledgePose(0,RidgeExploration.Cell,0);
            direct.KnowledgePose(0,RidgeExploration.Cell,0);
            direct.CheckUnpublished(scan:true);
            Require(!game.PreparedSurvey,"A discarded survey admitted prepared heights.");
            var work=game.ExplorationCost(0);
            Require(work.Discarded==before.Discarded+1 && game.SurveyAttempts(0)-attempts==2 &&
                work.Writes>before.Writes && !held.Exploration!.SameCoverage(game.Exploration(0)) &&
                game.SaveState().SequenceEqual(direct.SaveState()),"Survey draft was not discarded and rebuilt");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var actual=game.View(seat);
                var reference=direct.View(seat);
                Require(SameSurveyCut(actual,reference),$"Discarded coverage reached seat {seat}, "+
                    $"land={actual.Exploration!.SameCoverage(reference.Exploration)}, " +
                    $"marks={actual.Exploration.Buildings.SequenceEqual(reference.Exploration!.Buildings)}, " +
                    $"report={ObservationBytes(actual).SequenceEqual(ObservationBytes(reference))}");
            }
            for(int seat=0;seat<game.SeatCount;seat++) game.CheckTerrainSamples(seat);
            var after=game.SurveySamples(0);
            Require(after.Seeds>masks.Seeds && after.Reads>masks.Reads,"Missing survey mask recovery");
            Console.WriteLine($"Survey recovery reads={after.Reads-masks.Reads} fullWords={after.Full-masks.Full} seeded={after.Seeds-masks.Seeds}");
            Console.WriteLine($"Survey retry attempts={game.SurveyAttempts(0)-attempts} discarded={work.Discarded-before.Discarded} " +
                $"writes={work.Writes-before.Writes}");

            // Continue the same formation past the restored edge. Charge
            // the private read and write on each new sample against the
            // former pair of word reads, including partial word boundaries.
            game.KnowledgePose(0,RidgeExploration.Cell,0);
            direct.KnowledgePose(0,RidgeExploration.Cell,0);
            game.CheckKnowledgeRows();
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                Require(SameSurveyCut(game.View(seat),direct.View(seat)),
                    $"Survey growth changed the private report for seat {seat}");
                game.CheckTerrainSamples(seat);
            }
            Require(game.PreparedSurvey && !direct.PreparedSurvey,
                "The committed survey did not admit the prepared public grades.");
            Require(game.PreparedEyes>0 && direct.PreparedEyes==0 && SameSurveyCut(held,retained),
                "Prepared grades missed active eyes or changed a retained survey.");
            var growth=game.ExplorationCost(0);
            var next=game.SurveySamples(0);
            long words=growth.Words-work.Words,reads=next.Reads-after.Reads,writes=growth.Writes-work.Writes;
            Console.WriteLine($"Survey growth reads={reads}/{2*words} updated={writes} fullWords={next.Full-after.Full} seeded={next.Seeds-after.Seeds}");
            Require(next.Seeds==after.Seeds && reads==words && writes>0 && reads+2*writes<2*words,
                "Additional survey coverage did not exercise the combined word");

        }

        // Reference for the relief survey only. Intersect every candidate
        // triangle edge inside the segment box, independent of the production
        // traversal and its integer floors. Omitting the diagonal can reveal
        // a target even when both the vertical and horizontal edges clear.
        private static bool ReliefOracle(RidgeMap map,int x,int y,int tx,int ty,out bool diagonal)
        {
            var grid=map.ReliefSurface;
            const int pitch=RidgeMap.ReliefGrid.Pitch;
            int x0=(Math.Min(x,tx)-grid.Left)/pitch,y0=(Math.Min(y,ty)-grid.Top)/pitch;
            int x1=(Math.Max(x,tx)-grid.Left)/pitch,y1=(Math.Max(y,ty)-grid.Top)/pitch;
            int dx=tx-x,dy=ty-y;
            // A sensor over submerged terrain is carried at water level,
            // while the intervening surveyed triangles retain their depths.
            int Eye(int east,int south)=>Math.Max(RidgeCoast.Water,map.SupportGrade(east,south))+RidgeTactics.SensorHeight;
            int a=Eye(x,y),b=Eye(tx,ty);
            diagonal=false;
            // Isolate relief from other obstructions. Test where the ray
            // enters and leaves each span independently of the shot sweep.
            if(!map.WoodlandSight(x,y,tx,ty)) return false;
            foreach(var span in map.TidalSpans)
            {
                double enter=0,leave=1;
                if(!span.Clip(x,y,tx,ty,0,0,ref enter,ref leave)) continue;
                double Above(double t)=>a+(b-a)*t-span.Elevation(x+dx*t,y+dy*t);
                double start=Above(enter),end=Above(leave);
                if(Math.Min(start,end)<=0 && Math.Max(start,end)>=-RidgeMap.TidalSpan.Thickness) return false;
            }
            bool slope=false,axis=false;
            for(int j=y0;j<=y1;j++)
            for(int i=x0;i<=x1;i++)
            {
                int sx=grid.Left+i*pitch-x,sy=grid.Top+j*pitch-y;
                bool Blocks(int u,int v)
                {
                    long d=(long)dx*v-(long)dy*u;
                    long n=(long)sx*v-(long)sy*u;
                    long f=(long)sx*dy-(long)sy*dx;
                    if(d<0) { d=-d; n=-n; f=-f; }
                    if(n<=0 || n>=d || f<0 || f>d) return false;
                    int h=grid.Height(i,j),end=grid.Height(i+u/pitch,j+v/pitch);
                    return h*(d-f)+end*f>=a*(d-n)+b*n;
                }
                axis|=Blocks(pitch,0) || Blocks(0,pitch);
                slope|=Blocks(pitch,pitch);
            }
            diagonal=slope && !axis;
            return !axis && !slope;
        }

        private static void ReliefRays()
        {
            int clear=0,blocked=0,vertical=0,diagonals=0;
            bool breach=false;
            var rays=new RidgeMap.SurveyRays();
            void Check(RidgeMap map,int x,int y,int tx,int ty,bool expected)
            {
                rays.Begin(map,x,y,Math.Max(Math.Abs(tx-x),Math.Abs(ty-y)));
                if(map.FireLine(x,y,tx,ty)!=expected || map.FireLine(tx,ty,x,y)!=expected ||
                    rays.FireLine(tx,ty)!=expected)
                    throw new InvalidOperationException($"Relief sight {map.Code} ({x},{y}) to ({tx},{ty}) expected {expected}.");
            }
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(seed,compact);
                var game=CapacityGame(CapacityRules(),false,survey);
                game.CheckGradeEnvelope();
                var map=game.View(0).Layout;
                Require(map.SameSurvey(survey) && !map.TidalWalls.IsEmpty,"Lost the generated terrain in a private report.");
                var random=new Random(seed);
                int limit=RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Scout));
                const int centre=RidgeLayout.OriginX;
                int room=map.LandMargin-limit;
                for(int k=0;k<256;k++)
                {
                    int x=centre+random.Next(-room,room),y=random.Next(map.ShelfTop+limit,map.Bottom-limit);
                    int tx=k%4==0 ? x : x+random.Next(-limit,limit);
                    int ty=k%4==1 ? y : y+random.Next(-limit,limit);
                    if(!map.Visible(x,y,tx,ty) || !map.Visible(tx,ty,x,y)) continue;
                    bool allowed=ReliefOracle(map,x,y,tx,ty,out bool diagonal);
                    Check(map,x,y,tx,ty,allowed);
                    if(allowed) clear++;
                    else
                    {
                        blocked++;
                        if(tx==x) vertical++;
                        if(diagonal) diagonals++;
                    }
                }
                // Find a diagonal crest on the actual survey. Move both
                // eyes outward by one millimetre across the first tangent.
                // The axis-only control must still say clear at this point.
                var grid=map.ReliefSurface;
                const int pitch=RidgeMap.ReliefGrid.Pitch;
                int arm=(int)Math.Sqrt((long)limit*limit/8);
                bool found=false;
                for(int j=1;!found && grid.Top+(j+1)*pitch<map.Bottom-arm;j++)
                for(int i=1;!found && grid.Left+(i+1)*pitch<centre+map.LandMargin-arm;i++)
                {
                    int x=grid.Left+i*pitch+pitch/2,y=grid.Top+j*pitch+pitch/2;
                    if(x-arm<centre-map.LandMargin || y-arm<map.ShelfTop) continue;
                    int crest=grid.Height(i,j)+grid.Height(i+1,j+1);
                    if(crest<=grid.Height(i+1,j)+grid.Height(i,j+1)) continue;
                    bool Above(int r)=>map.Grade(x-r,y+r)+map.Grade(x+r,y-r)+2*RidgeTactics.SensorHeight>crest;
                    if(Above(arm)) continue;
                    int low=0,high=arm;
                    while(high-low>1)
                    {
                        int mid=(low+high)/2;
                        if(Above(mid)) low=mid; else high=mid;
                    }
                    if(!map.Visible(x-high,y+high,x+high,y-high) ||
                        !map.Visible(x+high,y-high,x-high,y+high) ||
                        !ReliefOracle(map,x-low,y+low,x+low,y-low,out _) ||
                        ReliefOracle(map,x-high,y+high,x+high,y-high,out bool diagonal) || !diagonal) continue;
                    Check(map,x-low,y+low,x+low,y-low,true);
                    Check(map,x-high,y+high,x+high,y-high,false);
                    long before=GC.GetAllocatedBytesForCurrentThread();
                    bool leaked=map.FireLine(x-high,y+high,x+high,y-high) || rays.FireLine(x+high,y-high);
                    Require(!leaked && before==GC.GetAllocatedBytesForCurrentThread(),"Warm relief ray changed or allocated.");
                    diagonals++;
                    found=true;
                }
                Require(found,"Missing one-millimetre diagonal crest control.");
                var sea=map.Coast!;
                int y0=sea.Top+RidgeMap.ReliefGrid.Pitch;
                Check(map,centre,y0,centre+limit,y0,true);
                // Find a real flat landing above sensor height. A rocky
                // inlet may have no north-facing working quay, so admit
                // either an axial face or an exact surveyed cut endpoint.
                // At one eye-height setback the tangent's wet leg equals
                // the rise above the waterborne eye, in millimetres.
                bool Flat(int x,int y,int dx,int dy)
                {
                    int lip=map.Grade(x,y);
                    const int eye=RidgeTactics.SensorHeight;
                    int leg=lip-RidgeCoast.Water-eye;
                    int ax=x+leg*dx,ay=y+leg*dy;
                    int bx=x-eye*dx,by=y-eye*dy;
                    if(leg<=0 || map.Grade(bx,by)!=lip || !sea.Wet(ax,ay) ||
                        !sea.Wet(ax+dx,ay+dy) || !map.Visible(ax,ay,bx,by)) return false;
                    Check(map,ax,ay,bx,by,false);
                    Check(map,ax+dx,ay+dy,bx,by,true);
                    return true;
                }
                bool FlatFacing()
                {
                    foreach(var edge in sea.Shores)
                        for(int i=pitch/2;i<=edge.Length-pitch/2;i+=pitch/4)
                        {
                            var p=edge.At(i);
                            if(Flat(p.X,p.Y,edge.DX,edge.DY))return true;
                        }
                    foreach(var cut in sea.Cuts)
                    {
                        int dx=Math.Sign(cut.X-centre);
                        if(dx!=0 && sea.Wet(cut.X-dx,cut.Y) && Flat(cut.X,cut.Y,-dx,0))return true;
                    }
                    return false;
                }
                Require(FlatFacing(),"Missing clear waterline tangent control.");
                foreach(int sign in new[]{-1,1})
                {
                    // Find the nearest elevated, inlet-facing mainland
                    // corner on each bank. A low alluvial mouth need not
                    // have a raised shoulder inside a fixed apron radius.
                    const int eye=RidgeTactics.SensorHeight;
                    long closest=long.MaxValue;
                    (int Wet,int Dry,int Row) tangent=default;
                    void Corner(int x,int y)
                    {
                        long dx=x-centre,dy=y-sea.ShelfTop,distance=dx*dx+dy*dy;
                        if(distance>=closest || Math.Sign(dx)!=sign || dy>=0 ||
                            sea.Island(x,y) || !sea.Wet(x-sign,y)) return;
                        int dry=x+sign*eye;
                        int lip=map.Grade(x,y);
                        int rise=map.Grade(dry,y)+eye-lip;
                        if(lip<=RidgeCoast.BankHeight || rise<=0 || rise==eye || sea.Wet(dry,y)) return;
                        int gap=(int)((long)eye*(lip-RidgeCoast.Water-eye)/rise);
                        int wet=x-sign*gap;
                        if(!sea.Wet(wet,y) || !sea.Wet(wet-sign,y) ||
                            sea.IntersectsDry(wet-sign,y,x-sign,y) ||
                            !map.Visible(wet-sign,y,dry,y) || !map.WoodlandSight(wet-sign,y,dry,y)) return;
                        // The ray that clears the lip by moving one mm
                        // seaward must clear every inland sample as well.
                        // Check the near half-mm of each rounded interval.
                        int span=eye+gap+1,baseHeight=RidgeCoast.Water+eye;
                        for(int k=1;k<=eye;k++)
                            if(2L*span*(sea.DryGrade(x+sign*k,y)-baseHeight)>=
                                (2L*(gap+k)+1)*(lip+rise-baseHeight)) return;
                        tangent=(wet,dry,y);
                        closest=distance;
                    }
                    foreach(var cut in sea.Cuts)
                    {
                        Corner(cut.X,cut.Y);
                        Corner(cut.EndX,cut.EndY);
                    }
                    Require(closest!=long.MaxValue,$"Missing elevated inlet lip on {map.Code} side {sign}.");
                    Check(map,tangent.Wet,tangent.Row,tangent.Dry,tangent.Row,false);
                    Check(map,tangent.Wet-sign,tangent.Row,tangent.Dry,tangent.Row,true);
                }
                if(!breach) breach=game.CheckBreachRange();
            }
            Require(breach,"No downhill sight control across a failed span.");
            rays.Clear();
            Console.WriteLine($"Relief rays clear={clear}, blocked={blocked}, vertical={vertical}, diagonal only={diagonals}");
            Require(clear>0 && blocked>0 && vertical>0 && diagonals>0,"Unexercised relief obstruction.");
        }

        // A turn changes published pose and armour facing on both streams.
        // For a point hull it cannot change an origin, footprint or ray.
        private static void FacingSight()
        {
            var game=ScaleBattle(CapacityRules(("fog",1)));
            int gap=game.Scale.Gap(Hull.Heavy,Hull.Scout);
            // An empty depot plate can still contain obstructing timber.
            // Validate each mobile footprint before staging the sight cuts.
            var map=game.View(1).Layout;
            var near=OpenStrip(map,gap,2*gap,accept:(x,y)=>
                game.OpenProjectStand(Hull.Scout,x,y) && game.OpenProjectStand(Hull.Heavy,x-2*gap,y) &&
                map.Overhead(x-2*gap,y)==RidgeMap.Canopy.Open && map.FireLine(x,y,x-2*gap,y) &&
                RidgeTactics.CanFace(map,x-2*gap,y,x,y+gap));
            int id=game.StageScaleActor(0,Hull.Heavy,(near.X-2*gap,near.Y),hold:true);
            int scout=game.StageScaleActor(1,Hull.Scout,near);
            var prior=Actor(game,1,id);
            var direct=game.CaptureCheckpoint().Restore();
            direct.RestoreKnowledge(game.CaptureKnowledge());
            direct.PrepareKnowledge();
            var start=game.Detection;
            var work=game.KnowledgeWork;
            foreach(var d in new[]{game,direct}) Order(d,0,Maneuver.Face,id,near.X,near.Y+gap);
            game.PrepareKnowledge();
            direct.CheckUnpublished(scan:true);
            game.CheckKnowledgeRows();
            var pose=game.SnapshotFields(id);
            Require(pose.Y!=prior.FaceY && game.SaveState().SequenceEqual(direct.SaveState()),
                "Turn control did not change facing or match the full scan");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var actor=Actor(game,seat,id);
                Require(actor.FaceX==pose.X && actor.FaceY==pose.Y &&
                    (seat==0 || actor.SameSighting(prior)) && SameSurveyCut(game.View(seat),direct.View(seat)),
                    $"Turn changed survey, pose or sighting on seat {seat}");
            }
            var end=game.Detection;
            long tests=game.KnowledgeWork.Tests-work.Tests;
            Console.WriteLine($"Sight turn dirty={end.Dirty-start.Dirty} changes={end.Changes-start.Changes} tests={tests}");
            Require(end.Dirty>start.Dirty && end.Changes==start.Changes && tests==0,
                "A pure turn of a point hull reran detection");

            // Withdraw the only observer and then return. Using just the
            // new range for loss or just the old range for gain fails here.
            int limit=RidgeTactics.MaximumSight(game.Config,game.Config.Sight(Hull.Scout));
            var away=OpenStrip(map,gap,gap,anchor:near,accept:(x,y)=>
                near.X-2*gap-x>limit && game.OpenForStage(scout,x,y));
            void Move((int X,int Y) p,bool visible)
            {
                var cost=game.Detection;
                game.StageReach(scout,p);
                direct.StageReach(scout,p);
                game.PrepareKnowledge();
                direct.CheckUnpublished(scan:true);
                game.CheckKnowledgeRows();
                Require(game.Detection.Dirty==cost.Dirty+1 && game.KnowsActor(1,id)==visible &&
                    game.SaveState().SequenceEqual(direct.SaveState()),"Missing single-eye transition");
                for(int seat=0;seat<game.SeatCount;seat++)
                    Require(SameSurveyCut(game.View(seat),direct.View(seat)),"Withdrawal changed private survey");
            }
            Move(away,false);
            Move(near,true);
            Require(!Actor(game,1,id).SameSighting(prior),"A stationary target retained a broken sighting");
        }

        private static void StaleSensorReuse()
        {
            Scenario.Isolated(() =>
            {
                var game=ScaleBattle(CapacityRules(("fog",1)));
                game.StageSensorReserve();
                int gap=game.Scale.Gap(Hull.Scout,Hull.Scout);
                var stand=OpenStrip(game.View(0).Layout,gap,gap,accept:(x,y)=>
                    game.OpenProjectStand(Hull.Scout,x,y) && game.OpenProjectStand(Hull.Scout,x+1,y) &&
                    game.OpenProjectStand(Hull.Scout,x+2,y));
                game.CheckSensorReuse(game.StageScaleActor(0,Hull.Scout,stand));
            });
        }

        private static void UnseenFoundationLoss()
        {
            Scenario.Isolated(() =>
            {
                // Deliberately stage a dirty casualty without fog. The
                // foundation has no current or previous sensor footprint.
                var game=ScaleBattle(CapacityRules(("fog",0)));
                game.StageSensorReserve();
                var lot=ScaleLot(game,Hull.Depot,game.Scale.Gap(Hull.Heavy,Hull.Worker));
                game.CheckFoundationLoss(game.StageScaleActor(1,Hull.Depot,(lot.X,lot.Y)),0);
            });
        }

        private static void CompareSurveyWalls()
        {
            var wallSurvey=RidgeMap.Reference.WithPrivateDeposits();
            Require(SurveyWall(wallSurvey,false)==SurveyWall(wallSurvey,true),"A distant reserve amplified local wall repair");
        }

        private const string SightVolleyRecipe="sight-volley-gap";
        internal sealed record SightVolleyInputs(int Worker,int Patient);

        internal static (Duel Game,SightVolleyInputs Inputs) AuthorSightVolley()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var game=Duel.RidgeVolleyFixture(repair:true,survey:survey,recordOpening:true);
            var (worker,patient)=game.SightVolleyRepair();
            return (game,new SightVolleyInputs(worker,patient));
        }

        internal static bool AtSightVolleyCut(Duel game,SightVolleyInputs inputs) =>
            game.Tick==0 && game.StagedSource && game.AllActiveSeatsReady &&
            game.AtSightVolleyRepair(inputs.Worker,inputs.Patient);

        internal static void VerifySightVolleyHistory(Duel game,RecordedMatch cut)
        {
            Require(cut.Staged && cut.StartTick==0 && cut.EndTick==0 && cut.InputCount==2,
                "Changed pre-volley service history");
            var fixture=cut.Input(0);
            var repair=cut.Input(1);
            var (worker,patient)=game.SightVolleyRepair();
            Require(fixture.Tick==0 && fixture.Seat==-1 && fixture.Origin==InputOrigin.Fixture && fixture.Accepted &&
                repair.Tick==0 && repair.Seat==0 && repair.Origin==InputOrigin.Player && repair.Accepted &&
                repair.Order.Same(new Directive(Maneuver.Repair,worker,patient)),"Missing original pre-volley service order");
        }

        private static void SkippedSightings()
        {
            var (live,inputs)=Scenario.Situation.Load<SightVolleyInputs>(SightVolleyRecipe,startGameplay:false);
            var plain=live.CaptureCheckpoint().Restore();
            plain.RestoreKnowledge(live.CaptureKnowledge());
            MatchSightOpening(live,plain);
            WindowRankChecks(live);
            RecycledKnowledge(live,inputs);
            for(int seat=0;seat<live.SeatCount;seat++)
            {
                live.View(seat);
                plain.View(seat);
            }
            Scenario.Situation.CompareDirect(SightVolleyRecipe,inputs,plain,"unpublished-full-scan",()=>
            {
                // An omitted volley may be the first disclosure of either
                // endpoint. Keep the private streams separate through two gaps.
                for(int gap=0;gap<2;gap++)
                {
                    using(Scenario.TimedGameplay(live,$"volley-gap-live-{gap}")) live.Step();
                    using(Scenario.TimedGameplay(plain,$"volley-gap-scan-{gap}"))
                    {
                        plain.Step();
                        plain.CheckUnpublished(scan:true);
                    }
                    using(Scenario.TimedGameplay(live,$"volley-gap-reuse-{gap}"))
                    {
                        int reused=live.CheckUnpublished();
                        Require(gap==0 || reused>0,"No per-viewer observer survived a shared grid reset.");
                    }
                }
                Require(live.SaveState().SequenceEqual(plain.SaveState()),"Gap changed committed state.");
                var reports=new string[live.SeatCount];
                for(int seat=0;seat<live.SeatCount;seat++)
                {
                    var a=live.View(seat);
                    var b=plain.View(seat);
                    var packet=SeatPacket(b);
                    Require(a.Events.Length>0 && a.Events.SequenceEqual(b.Events) &&
                        SeatPacket(a).SequenceEqual(packet) && a.Units.Zip(b.Units,(x,y)=>x.SameSighting(y)).All(x=>x),
                        $"Skipped volley differed from ordered sight for seat {seat}.");
                    reports[seat]=ScenarioFiles.Hash(packet);
                }
                return (System.Text.Encoding.UTF8.GetBytes(string.Join(",",reports)),0);
            },validEndReport:true);
        }

        private static void JammedSightings()
        {
            // Make a scout visible as an ordinary point first. On concealment
            // a jammer invalidates the long scan without moving either end.
            var rules=CapacityRules(("fog",1),("weatherTicks",300),("nightSight",50),("highSight",50));
            var edge=CapacityGame(rules,false);
            CapacityStart(edge);
            edge.StageScaleDuel();
            edge.StageSensorReserve();
            int detector=edge.AtScreen(0,0,Hull.Scout,13500,0);
            int hidden=edge.AtScreen(0,1,Hull.Scout,rules.EdgeDepth,0);
            int jammer=edge.AtScreen(0,1,Hull.Scout,1000,3000);
            Order(edge,1,Maneuver.Signal,hidden,1);
            var before=Actor(edge,0,hidden);
            edge.CheckUnpublished(edit:true);
            Order(edge,1,Maneuver.Signal,hidden,0);
            Order(edge,1,Maneuver.Signal,jammer,1);
            // Removing a live emitter must invalidate the hidden target
            // even for a seat that could never borrow the emitter's eyes.
            var loss=Duel.RestoreState(edge.SaveState(),edge.Scale);
            loss.PrepareKnowledge();
            Require(!loss.KnowsActor(0,hidden),"Missing active jammer control.");
            long full=loss.KnowledgeWork.Full;
            loss.LoseEyes(loss.EyeRank(jammer));
            loss.PrepareKnowledge();
            loss.CheckKnowledgeRows();
            Require(loss.KnowledgeWork.Full==full && loss.KnowsActor(0,hidden),
                "Retired jammer footprint was lost or forced a global survey.");
            Order(edge,1,Maneuver.Signal,jammer,0);
            var after=Actor(edge,0,hidden);
            Require(before.Sighting>0 && !before.SameSighting(after),
                "A stale observer bridged a jammed scan.");
            Duel.RestoreState(edge.SaveState(),edge.Scale).CheckRouteDisclosure(detector,hidden);
            KnowledgeHandoff(edge);
        }

        private static void TransferredSightings()
        {
            // Returning to the original owner must still break continuity
            // when both transfers occurred between publications.
            const int count=RidgeCapacity.Participants, owner=3, other=5;
            var game=MatchFixtures.Create(count,teamSize:count/2,sight:true);
            CommitRoster(game);
            int id=game.StageObservedTransfer(owner);
            var first=Actor(game,0,id);
            game.CheckUnpublished(edit:true);
            game.StageObservedTransfer(other,id);
            game.CheckUnpublished(edit:true);
            game.StageObservedTransfer(owner,id);
            Require(!first.SameSighting(Actor(game,0,id)),"Transferred contact retained its private history.");
        }

        private static IEnumerable<(int Seed,bool Compact)> SightGradeSurveys()
        {
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
                yield return (seed,compact);
        }

        private static void CheckSightGrades(int seed,bool compact)
        {
            var high=RidgeConfig.Setting(GridField("highSight"));
            var survey=RidgeMap.Generate(seed,compact);
            // Revisit the initial setting after the extreme values on the
            // same survey. All four game and proof states are private.
            foreach(int value in new[]{high.Min,high.Initial,high.Max,high.Initial})
                CapacityGame(CapacityRules(("highSight",value)),false,survey).CheckGradeEnvelope();
        }

        internal static IEnumerable<Checks.Family> SightingGapFamilies()
        {
            yield return Checks.Family.Probe(FacingSight,"sight.facing");
            yield return Checks.Family.Probe(() => StationarySightings(saved:true),"sight.stationary");
            yield return Checks.Family.Probe(ReliefRays,"sight.relief-rays");
            yield return Checks.Family.Probe(StaleSensorReuse,"sight.sensor-reuse");
            yield return Checks.Family.Probe(UnseenFoundationLoss,"sight.foundation-loss");
            yield return Checks.Family.Probe(() => IndependentKnowledge(saved:true),"sight.independent-knowledge");
            yield return Checks.Family.Probe(SurveySaturation,"sight.survey-saturation");
            yield return Checks.Family.Probe(SurveyClearing,"sight.survey-clearing");
            yield return Checks.Family.Probe(CompareSurveyWalls,"sight.survey-wall");
            yield return Checks.Family.Probe(SurveyRelocation,"sight.survey-relocation");
            yield return Checks.Family.Probe(SurveyDiscovery,"sight.survey-discovery");
            yield return Checks.Family.Probe(SurveyContributors,"sight.survey-contributors");
            yield return Checks.Family.Probe(() => Scenario.Isolated(SurveyRetry),"sight.survey-retry");
            yield return Checks.Family.Probe(() => CheckDenseKnowledge(false,saved:true),"sight.dense-all");
            yield return Checks.Family.Probe(() => CheckDenseKnowledge(true,saved:true),"sight.dense-mixed");
            yield return Checks.Family.Probe(() => MatchedSightDensity(saved:true),"sight.matched-density");
            foreach(var (seed,compact) in SightGradeSurveys())
                yield return Checks.Family.Probe(() => CheckSightGrades(seed,compact),
                    $"sight.grade-{seed}{(compact ? "C" : "W")}");
            yield return Checks.Family.Probe(() => RemappedSightings(saved:true),"sight.remapped");
            yield return Checks.Family.Probe(SkippedSightings,"sight.volley-gap");
            yield return Checks.Family.Probe(JammedSightings,"sight.jammed-scan");
            yield return Checks.Family.Probe(TransferredSightings,"sight.contact-transfer");
        }

        // Keep the original single-scope run as the matched control while
        // qualification compares the new runner's independent child results.
        internal static void SightingGapChecks()
        {
            FacingSight();
            StationarySightings();
            ReliefRays();
            StaleSensorReuse();
            UnseenFoundationLoss();
            IndependentKnowledge();
            SurveySaturation();
            SurveyClearing();
            CompareSurveyWalls();
            SurveyRelocation();
            SurveyDiscovery();
            SurveyContributors();
            Scenario.Isolated(SurveyRetry);
            DenseKnowledge();
            MatchedSightDensity();
            foreach(var (seed,compact) in SightGradeSurveys()) CheckSightGrades(seed,compact);
            Console.WriteLine("PASS unequal sight ranges, diagonal and grade ties, rejected stale distance");
            RemappedSightings();
            SkippedSightings();
            JammedSightings();
            TransferredSightings();
            Console.WriteLine("PASS skipped sightings, private volleys, cold origins, jammed scanner and transfer");
        }
    }
}
