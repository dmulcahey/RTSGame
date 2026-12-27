#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool ProbeSeaReach(int x,int y,int reach)=>SeaWithinReach(x,y,reach);
    }

    public static partial class DuelChecks
    {
        // Two legal coastal economies on the same public chart. Both seats
        // commission, build, launch, survey and collect without fixture edits.
        // A probe of static dock geometry cannot establish access or payment.
        private static void ReliefFishing(RidgeMap chart)
        {
            var d=PortTrial(chart,0,RidgeConfig.Standard.FerryCapacity);
            var cfg=d.View(0).Config;
            int[] seats={0,1};
            var moorings=new ShoreSite[seats.Length];
            var crews=new int[seats.Length];
            var boats=new int[seats.Length];
            var nodes=new int[seats.Length];
            var cash=new int[seats.Length];
            foreach(int seat in seats) Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat);
            int Budget(Hull kind)=>seats.Max(i=>2*chart.Margin*Duel.Rate/cfg.Speed(kind,d.View(i).Own));
            foreach(int seat in seats)
            {
                var view=d.View(seat);
                var board=view.Layout;
                var sea=board.Coast!;
                Require(cfg.Fog && view.HomeWorks.Online,chart.Code+" missing commissioned harbor services");
                crews[seat]=Own(d,seat,Hull.Worker).Id;
                int bank=view.BankOf(seat);
                int home=board.RearStation(bank,CandidateSlot(bank,view.HomePad));
                var source=sea.Shoals[RidgeMap.Banks+bank];
                nodes[seat]=Enumerable.Range(board.DrySites,board.SiteTotal-board.DrySites).Single(i=>
                    (board.Site(i).X,board.Site(i).Y)==source);
                int best=int.MaxValue;
                foreach(var edge in sea.Shores)
                {
                    if(edge.Region!=bank || edge.DX==0) continue;
                    int along=Math.Clamp((home-edge.Y)*edge.DX,0,edge.Length);
                    var at=edge.At(along);
                    if(!sea.TryDock(at.X,at.Y,out var site) || Math.Abs(site.Y-home)>=best ||
                        !RidgeFleet.CanLaunch(board,site,seat) ||
                        RidgeSiting.Probe(view,crews[seat],Hull.Dock,site.X,site.Y,site.Heading).Length!=0)
                        continue;
                    moorings[seat]=site;
                    best=Math.Abs(site.Y-home);
                }
                Require(best<int.MaxValue,$"{chart.Code} bank {bank} missing legal rear dock");
                var p=moorings[seat];
                Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,crews[seat],p.X,p.Y,p.Heading));
            }
            bool ReadyDock(int seat)
            {
                var poll=new Duel.ScenarioPoll(d,seat);
                return poll.OwnCount(Hull.Dock)==1 && poll.First(Hull.Dock).BuildTicks==0;
            }
            Until(d,Budget(Hull.Worker)+cfg.Duration(Hull.Dock),()=>seats.All(ReadyDock),chart.Code+" rear docks");
            foreach(int seat in seats)
            {
                var dock=Own(d,seat,Hull.Dock);
                var site=moorings[seat];
                Require(At(dock,(site.X,site.Y)) && dock.Heading==site.Heading,chart.Code+" dock changed bearing");
                Order(d,seat,Maneuver.Train,dock.Id,(int)Hull.Skimmer);
            }
            Advance(d,cfg.Duration(Hull.Skimmer)+cfg.DeployTicks);
            foreach(int seat in seats)
            {
                var boat=Own(d,seat,Hull.Skimmer);
                boats[seat]=boat.Id;
                var source=chart.Site(nodes[seat]);
                Require(At(boat,moorings[seat].Berth),chart.Code+" failed launch");
                March(d,seat,boat.Id,(source.X,source.Y));
            }
            bool AtShoal(int seat)
            {
                var p=d.CrewStepSample(boats[seat],crews[seat]);
                var deposit=chart.Site(nodes[seat]);
                return (p.X,p.Y)==(deposit.X,deposit.Y);
            }
            Until(d,Budget(Hull.Skimmer),()=>seats.All(AtShoal),chart.Code+" coastal prospecting");
            foreach(int seat in seats)
            {
                var own=ShelterPacket(d,seat);
                int node=nodes[seat],other=nodes[1-seat];
                Require(own.Observed(node) && own.Remaining[node]==cfg.ShoalAlloy &&
                    !own.Observed(other) && own.Remaining[other]==-1,chart.Code+" invalid shoal knowledge");
                cash[seat]=own.Stock;
                Order(d,seat,Maneuver.Gather,boats[seat],node);
            }
            Advance(d,cfg.SkimmerTicks);
            foreach(int seat in seats)
            {
                var view=d.View(seat);
                Require(Actor(d,seat,boats[seat]).Cargo==cfg.SkimmerLoad &&
                    view.Remaining[nodes[seat]]==cfg.ShoalAlloy-cfg.SkimmerLoad &&
                    view.Stock==cash[seat] && view.Delivered==0 && view.Remaining[nodes[1-seat]]==-1,
                    chart.Code+" missing cargo, early credit or leaked rival extraction");
            }
            var paid=new bool[seats.Length];
            bool Credited()
            {
                foreach(int seat in seats)
                {
                    if(paid[seat]) continue;
                    var ship=d.CrewStepSample(boats[seat],crews[seat]);
                    if(ship.Cargo!=0) continue;
                    var view=ShelterPacket(d,seat);
                    int due=cfg.SkimmerLoad*cfg.RecoveryRate(false);
                    Require((ship.X,ship.Y)==moorings[seat].Berth && view.Stock==cash[seat]+due/100 &&
                        view.Delivered==due/100 && view.AlloyFraction==due%100 &&
                        view.Remaining[nodes[1-seat]]==-1,chart.Code+" coastal receipt or privacy");
                    paid[seat]=true;
                }
                return paid[0] && paid[1];
            }
            Until(d,Budget(Hull.Skimmer),Credited,chart.Code+" returning workboats");
            Console.WriteLine($"PASS {chart.Code} paid both coastal loads of {cfg.SkimmerLoad} by tick {d.Tick}");
        }

        // A last shot may be possible only opposite a sloping bank. The
        // rectangular projection test misses that station. Probe a tiny
        // range in wire mm and enumerate every candidate independently.
        private static void ReliefLastShot(RidgeMap map)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,RidgeConfig.Standard,false,
                map,worldScale:true);
            var sea=map.Coast!;
            int gap=sea.Marine.StandOff,checkedBanks=0;
            const int window=4;
            foreach(var edge in sea.Cuts)
            {
                if(edge.Region>=RidgeMap.Banks || (checkedBanks&(1<<edge.Region))!=0) continue;
                int dx=edge.EndX-edge.X,dy=edge.EndY-edge.Y;
                if(Math.Abs(dx)<Math.Abs(dy)) continue;
                int x=edge.X+dx/2+Math.Sign(dy)*gap;
                decimal lip=edge.Y+((decimal)dy*(x-edge.X)-(gap+.5m)*(Math.Abs(dx)+Math.Abs(dy)))/dx;
                int outside=dx>0 ? (int)Math.Ceiling(lip)-1 : (int)Math.Floor(lip)+1;
                if(!sea.Navigable(x,outside)) continue;
                int y=outside+Math.Sign(dx)*window;
                int nearest=int.MaxValue;
                for(int i=-window;i<=window;i++)
                for(int j=-window;j<=window;j++)
                    if(sea.Navigable(x+i,y+j)) nearest=Math.Min(nearest,i*i+j*j);
                int range=(int)Math.Ceiling(Math.Sqrt(nearest));
                Require(range>0 && range<=window && game.ProbeSeaReach(x,y,range) &&
                    !game.ProbeSeaReach(x,y,range-1),$"{map.Code} last shot near {x}/{y} at {range} mm");
                checkedBanks|=1<<edge.Region;
            }
            Require(checkedBanks==(1<<RidgeMap.Banks)-1,map.Code+" last shot controls missed a bank");
        }

        // The first oblique chord beyond each working quay used to read
        // as an extension of the dock. Extra collinear vertices are not a
        // correction. Check actual dry and wet changes on both sides of
        // the old chord while retaining all service stations and resources.
        private static void CapeContours(RidgeCoast prior,RidgeCoast current,string code)
        {
            static (int,int,int,int,int,int) Face(ShoreEdge e)=>(e.X,e.Y,e.DX,e.DY,e.Length,e.Region);
            Require(prior.Shores.ToArray().Select(Face).SequenceEqual(current.Shores.ToArray().Select(Face)) &&
                prior.Seams.SequenceEqual(current.Seams) && prior.Shoals.SequenceEqual(current.Shoals),
                code+" moved a working face, seam or shoal");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int x=OriginX+(bank==0 ? -prior.SideStart : prior.SideStart);
                var line=prior.Cuts.ToArray().Single(c=>c.Region==bank && (c.X==x || c.EndX==x));
                bool Curved(RidgeCoast candidate)
                {
                    bool point=false,recess=false;
                    foreach(var cut in candidate.Cuts)
                    {
                        if(cut.Region!=bank || cut.X<line.Bounds.L || cut.X>line.Bounds.R) continue;
                        // A rock point occupies former water. The opposite
                        // pocket opens at least one draft of former ground.
                        int y=cut.Y;
                        if(prior.Wet(cut.X,y) && !candidate.Wet(cut.X,y)) point=true;
                        y-=RidgeCoast.Draft;
                        if(!prior.Wet(cut.X,y) && candidate.Wet(cut.X,y)) recess=true;
                    }
                    return point && recess;
                }
                Require(!Curved(prior) && Curved(current),$"{code} straight return at bank {bank}");
            }
        }

        // The v15 negative control already has the irregular shoreline.
        // A silhouette or material-only correction cannot change a crossing,
        // a foundation or a low sight line on this public dry strip.
        private static void RaisedBanks(RidgeMap prior,RidgeMap map)
        {
            var sea=map.Coast!;
            var old=prior.Coast!;
            Require(prior.Capes && !prior.Headlands && old.Land.SequenceEqual(sea.Land) &&
                old.Cuts.ToArray().SequenceEqual(sea.Cuts.ToArray()) &&
                old.Seams.SequenceEqual(sea.Seams) && old.Shoals.SequenceEqual(sea.Shoals),
                map.Code+" raised bank changed a footprint, resource or shoreline");
            bool absent=false,invalid=false;
            try { _=old.SpurPeak(0); }
            catch(InvalidOperationException) { absent=true; }
            try { _=sea.SpurPeak(RidgeMap.Banks); }
            catch(ArgumentOutOfRangeException) { invalid=true; }
            Require(absent && invalid,"Unknown bank or prior survey reported a crest");
            var field=map.WithSites(Array.Empty<RidgeSite>());
            var before=prior.WithSites(Array.Empty<RidgeSite>());
            const int floor=RidgeCoast.BankHeight,pitch=RidgeMap.ReliefPitch;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1;
                int quay=OriginX+sign*sea.SideStart,end=OriginX+sign*sea.SideEnd;
                var first=sea.Cuts.ToArray().Single(c=>c.Region==bank && (c.X==quay || c.EndX==quay));
                int lip=first.X==quay ? first.Y : first.EndY;
                var p=sea.SpurPeak(bank);
                int high=map.Grade(p.X,p.Y);
                string label=$"{map.Code} bank {bank} at {p}";
                Require(prior.Grade(p.X,p.Y)==floor && high>floor+2*RidgeTactics.SensorHeight &&
                    field.Grade(quay,p.Y)==floor && field.Grade(end,p.Y)==floor &&
                    field.Grade(p.X,p.Y-pitch)<high && field.Grade(p.X,p.Y+pitch)<high,
                    "Missing cross-shore relief "+label);

                // A distant shallow hill passed the first check but left
                // the reverse dock view flat. Require real foreground relief,
                // a folded face and a dry service lip. On each axis the
                // vertical normal component must still dominate the slope.
                Require(high-floor>RidgeCoast.DryLength/2 &&
                    p.Y-lip<2*RidgeCoast.DockHalf &&
                    sea.RockRise(p.X,p.Y)==high-floor && old.RockRise(p.X,p.Y)==0 &&
                    sea.Grade(p.X,p.Y-2*pitch)>floor+RidgeTactics.SensorHeight &&
                    sea.RockRise(quay,lip+RidgeCoast.ServiceDistance)==0,
                    "Missing foreground shoulder "+label);
                const int step=pitch/8;
                int delta=0;
                void Trace(int x,int y,int dx,int dy,int length)
                {
                    int last=floor;
                    for(int d=0;d<=length;d+=step)
                    {
                        int u=x+dx*d,v=y+dy*d;
                        if(old.Wet(u,v)) continue;
                        if(old.Grade(u,v)!=floor) break;
                        int h=sea.Grade(u,v);
                        delta=Math.Max(delta,Math.Abs(h-last));
                        Require(h>=floor && h<=high && delta<=step+1 &&
                            h-old.Grade(u,v)==sea.RockRise(u,v),
                            $"Headland seam {label} at {u}/{v} grade {last} to {h}");
                        last=h;
                    }
                    Require(last==floor,"Raised bank did not rejoin "+label);
                }
                Trace(quay,p.Y,sign,0,sea.SideEnd-sea.SideStart);
                Trace(p.X,lip,0,1,sea.ShelfTop-lip);
                Require(delta>step/2,"Shallow bank "+label);
                int forest=0,forestX=0,forestY=0;
                // Cross each woodland panel along both axes. A conservative
                // range is needed even where the peak lies between knots.
                for(int d=0;d<=2*RidgeCoast.DockHalf+2*RidgeCoast.DryLength;d+=pitch)
                for(int n=pitch;n<RidgeCoast.Slope;n+=pitch)
                {
                    int x=quay-sign*d,y=sea.ShelfTop-n;
                    var woodland=sea.DryBounds(x-pitch,y-pitch,x+pitch,y+pitch);
                    int gain=sea.RockRise(x,y);
                    int h=sea.Grade(x,y);
                    Require(gain>=0 && h-old.Grade(x,y)==gain &&
                        woodland.Low<=h && woodland.High>=h &&
                        (d>RidgeCoast.ServiceDistance || gain==0) &&
                        (n<RidgeCoast.Slope-2*pitch || gain==0),
                        $"Woodland range or service gap {label} at {x}/{y}");
                    if(gain>forest && field.Clear(x,y-pitch,x,y+pitch))
                        { forest=gain; forestX=x; forestY=y; }
                }
                Require(forest>2*RidgeTactics.SensorHeight &&
                    field.Clear(forestX,forestY-pitch,forestX,forestY+pitch) &&
                    field.Route(forestX,forestY+pitch,forestX,forestY-pitch)!=null,
                    "Missing traversable woodland relief "+label);
                Console.WriteLine($"WOODLAND {label} rise={forest}mm at {forestX}/{forestY}");
                var rays=new RidgeMap.SurveyRays();
                foreach(var (x,tx) in new[]{(quay,end),(end,quay)})
                {
                    rays.Begin(field,x,p.Y,Math.Abs(x-tx));
                    Require(field.Clear(x,p.Y,tx,p.Y) && field.Route(x,p.Y,tx,p.Y)!=null &&
                        before.FireLine(x,p.Y,tx,p.Y) && !field.FireLine(x,p.Y,tx,p.Y) &&
                        !rays.FireLine(tx,p.Y) && field.FireLine(p.X,p.Y,p.X+pitch,p.Y),
                        "Crossing or low ray missed the bank "+label);
                }

                // All four edges can pass below an off-centre high point.
                // A separate horizontal edge must also find the maximum
                // between its endpoints when the crest is outside the lot.
                foreach(int heading in new[]{0,450})
                {
                    var plate=new RidgeSite(-2,bank,Hull.Base,p.X+pitch,p.Y,2*pitch,2*pitch,heading,true);
                    Require(plate.Grade(prior)==(floor,floor) && plate.Grade(map).High==high,
                        "Foundation missed enclosed bank "+label);
                }
                var strip=new RidgeSite(-2,bank,Hull.Depot,p.X+pitch,p.Y-2*pitch,2*pitch,pitch,0,true);
                int lo=int.MaxValue,hi=int.MinValue;
                for(int x=strip.X-2*pitch;x<=strip.X+2*pitch;x++)
                {
                    lo=Math.Min(lo,sea.Grade(x,strip.Y-pitch));
                    hi=Math.Max(hi,sea.Grade(x,strip.Y+pitch));
                }
                var range=strip.Grade(map);
                Require(range==(lo,hi),$"Bank plate {label} expected {lo}..{hi} got {range}");
                Console.WriteLine($"HEADLAND {label} rise={high-floor}mm maxStep={delta}/{step}mm");
            }
        }

        // An eroded ledge can pass the old crest and quay controls even
        // when rays still bound the uncut plane. Check the two channels
        // against the preceding survey and sample actual site and ray uses.
        private static void GullyColumns(RidgeMap prior,RidgeMap map,bool district)
        {
            var sea=map.Coast!;
            var old=prior.Coast!;
            const int pitch=RidgeMap.ReliefPitch,step=pitch/8;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var p=sea.SpurPeak(bank);
                string label=$"{map.Code} bank {bank}";
                Require(p==old.SpurPeak(bank) && sea.Grade(p.X,p.Y)==old.Grade(p.X,p.Y),
                    "Gully moved the summit "+label);
                int inner=0,outer=0,slope=0;
                for(int x=p.X-4*pitch;x<=p.X+4*pitch;x+=step)
                for(int y=p.Y;y>=p.Y-7*pitch;y-=step)
                {
                    int h=sea.DryGrade(x,y);
                    int cut=old.DryGrade(x,y)-h;
                    if(cut==0) continue;
                    int dx=Math.Abs(h-sea.DryGrade(x+step,y));
                    int dy=Math.Abs(h-sea.DryGrade(x,y-step));
                    slope=Math.Max(slope,Math.Max(dx,dy));
                    if(Math.Abs(x-OriginX)<Math.Abs(p.X-OriginX))inner=Math.Max(inner,cut);
                    else outer=Math.Max(outer,cut);
                    var range=sea.DryBounds(x-step,y-step,x+step,y+step);
                    if(cut<0 || h<=RidgeCoast.BankHeight || y==p.Y || sea.Wet(x,y) ||
                        h!=RidgeCoast.BankHeight+sea.RockRise(x,y) || sea.DryBounds(x,y,x,y)!=(h,h) ||
                        sea.DryGrade(x,y-1)>h || sea.DryGrade(x,y+1)<h ||
                        range.Low>h || range.High<h || slope>step+1)
                        throw new InvalidOperationException(
                            $"Gully {label} at {x},{y} h={h} cut={cut} range={range} step={slope}/{step}");
                }
                Require(Math.Min(inner,outer)>RidgeTactics.SensorHeight/2,
                    $"Missing continuous cuts {label}: inner={inner} outer={outer}");

                // Each forward column still drains to the sea. Walk both
                // ends of every enclosed wire column independently, even
                // when neither low point is at a foundation corner.
                var plate=new RidgeSite(-2,bank,Hull.Depot,p.X,p.Y-3*pitch,2*pitch,pitch/2,0,true);
                int lo=int.MaxValue,hi=int.MinValue;
                for(int x=plate.X-2*pitch;x<=plate.X+2*pitch;x++)
                {
                    lo=Math.Min(lo,sea.Grade(x,plate.Y-pitch/2));
                    hi=Math.Max(hi,sea.Grade(x,plate.Y+pitch/2));
                }
                var actual=plate.Grade(map);
                Require(actual==(lo,hi),$"Gully foundation {label} expected {lo}..{hi} got {actual}");
                Console.WriteLine($"GULLIES {label} cuts={inner}/{outer}mm step={slope}/{step}mm");
            }
            if(!district)return;

            // A west-to-east chord on the recorded district has identical
            // endpoints. Erosion opens it below the old bench. Walk each
            // public mm to prove the sign, independent of the interval code.
            var west=sea.SpurPeak(0);
            int left=west.X-3*pitch/4,right=west.X+3*pitch,row=west.Y-3*pitch/2;
            foreach(int x in new[]{left,right})
                Require(old.Grade(x,row)==sea.Grade(x,row),"Gully shot endpoint moved");
            foreach(var chart in new[]{prior,map})
            {
                var field=chart.WithSites(Array.Empty<RidgeSite>());
                long a=field.Grade(left,row)+RidgeTactics.SensorHeight;
                long b=field.Grade(right,row)+RidgeTactics.SensorHeight;
                long gap=long.MaxValue;
                for(int x=left+1;x<right;x++)
                    gap=Math.Min(gap,a*(right-x)+b*(x-left)-(long)field.Grade(x,row)*(right-left));
                bool clear=gap>0;
                Require(gap!=0 && clear==chart.Gullies,$"{chart.Code} bank ray margin {gap}/{right-left}");
                foreach(var (x,tx) in new[]{(left,right),(right,left)})
                {
                    var rays=new RidgeMap.SurveyRays();
                    rays.Begin(field,x,row,right-left);
                    Require(field.Clear(x,row,tx,row) && field.FireLine(x,row,tx,row)==clear &&
                        rays.FireLine(tx,row)==clear,$"{chart.Code} gully shot {x} to {tx} clear={clear}");
                }
            }
        }

        // True relief on the former apron. Its peaks are separate from
        // the return. A site may enclose either peak or only cut across
        // a sloping face with both vertical edge endpoints on flat soil.
        private static void OutcropSurvey(RidgeMap prior,RidgeMap map,bool district)
        {
            var sea=map.Coast!;
            var old=prior.Coast!;
            var field=map.WithSites(Array.Empty<RidgeSite>());
            var before=prior.WithSites(Array.Empty<RidgeSite>());
            const int pitch=RidgeMap.ReliefPitch,step=pitch/8,floor=RidgeCoast.BankHeight;
            Require(old.OutcropPeaks.IsEmpty && old.Land.SequenceEqual(sea.Land) &&
                old.Cuts.ToArray().SequenceEqual(sea.Cuts.ToArray()) && old.Seams.SequenceEqual(sea.Seams) &&
                old.Shoals.SequenceEqual(sea.Shoals),map.Code+" displaced public shore");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                int sign=bank==0 ? -1 : 1;
                int corner=OriginX+sign*sea.SideStart;
                int saddle=(RidgeCoast.ServiceDistance+3*RidgeCoast.DryLength)/2;
                int across=corner-sign*pitch/2;
                int inside=corner-sign*(map.Foreland ? saddle : RidgeCoast.ServiceDistance-pitch/2);
                int start=sea.ShelfTop-RidgeCoast.Slope;
                int peaks=0,maximum=0,change=0,accessible=0;
                string label=$"{map.Code} bank {bank}";
                foreach(var p in sea.OutcropPeaks)
                {
                    if((p.X-OriginX)*sign<=0) continue;
                    int rise=sea.RockRise(p.X,p.Y);
                    Require(rise>RidgeTactics.SensorHeight && old.Grade(p.X,p.Y)==floor &&
                        sea.Grade(p.X,p.Y)==floor+rise && sea.Dry(p.X,p.Y,pitch,pitch) &&
                        start>=p.Y && p.Y>=sea.ShelfTop-sea.MaximumNorthSlope,
                        $"Outcrop summit {label} {p} height {rise}");
                    peaks++;
                    maximum=Math.Max(maximum,rise);
                    var plate=new RidgeSite(-2,bank,Hull.Depot,p.X+step,p.Y,pitch/2,pitch/2,450,true);
                    Require(plate.Grade(prior)==(floor,floor) && plate.Grade(map).High==floor+rise,
                        $"Enclosed outcrop {label} at {p}");
                    // Distinguish a forest that already covers a crest
                    // from a change to movement or the new grade itself.
                    int left=p.X-pitch,right=p.X+pitch;
                    bool open=before.Clear(left,p.Y,right,p.Y);
                    Require(field.Clear(left,p.Y,right,p.Y)==open && field.Blocked(p.X,p.Y)==before.Blocked(p.X,p.Y),
                        $"Changed crest access {label} at {p}");
                    if(open && rise>=FirstRise)
                    {
                        Require(field.Route(left,p.Y,p.X,p.Y)!=null && field.Route(p.X,p.Y,left,p.Y)!=null &&
                            field.Route(right,p.Y,p.X,p.Y)!=null && field.Route(p.X,p.Y,right,p.Y)!=null,
                            $"Lost high ground {label} at {p}");
                        accessible++;
                    }
                    if(Math.Abs(corner-p.X)>RidgeCoast.ServiceDistance) continue;
                    // Two level endpoints still bracket the whole face.
                    foreach(var (x,tx) in new[]{(across,inside),(inside,across)})
                    {
                        var rays=new RidgeMap.SurveyRays();
                        rays.Begin(field,x,p.Y,Math.Abs(x-tx));
                        bool passed=before.Clear(x,p.Y,tx,p.Y);
                        Require(sea.Grade(x,p.Y)==floor && sea.Grade(tx,p.Y)==floor &&
                            field.Clear(x,p.Y,tx,p.Y)==passed && (!passed || field.Route(x,p.Y,tx,p.Y)!=null) &&
                            before.FireLine(x,p.Y,tx,p.Y)==before.Visible(x,p.Y,tx,p.Y) &&
                            !field.FireLine(x,p.Y,tx,p.Y) &&
                            !rays.FireLine(tx,p.Y),$"Outcrop traversal or sight {label} at {p}");
                    }
                }
                Require(peaks>=2 && accessible>0 && maximum>3*RidgeTactics.SensorHeight,"Missing accessible outcrop "+label);

                // Check sloped interiors and the gap independently of the
                // crest list. Use both axial pitches of the renderer normal.
                int samples=0;
                for(int d=0;d<=3*RidgeCoast.DryLength+RidgeCoast.DockHalf;d+=step)
                {
                    int x=corner-sign*d;
                    for(int y=start;y>=sea.ShelfTop-sea.MaximumNorthSlope;y-=step)
                    {
                        int rise=sea.RockRise(x,y);
                        if(rise==0)continue;
                        int h=sea.DryGrade(x,y);
                        var range=sea.DryBounds(x-step,y-step,x+step,y+step);
                        change=Math.Max(change,Math.Max(Math.Abs(h-sea.DryGrade(x+step,y)),
                            Math.Abs(h-sea.DryGrade(x,y+step))));
                        if(h!=floor+rise || old.DryGrade(x,y)!=floor || sea.Wet(x,y) ||
                            sea.DryBounds(x,y,x,y)!=(h,h) || range.Low>h || range.High<h ||
                            (map.Foreland ? Math.Abs(d-saddle)<=pitch :
                                d>=RidgeCoast.ServiceDistance && d<=3*RidgeCoast.DryLength) || change>step+1)
                            throw new InvalidOperationException(
                                $"Outcrop support {label} at {x},{y} h={h} rise={rise} range={range} step={change}/{step}");
                        samples++;
                    }
                }
                // A vertical, off-axis face crosses the first bed. Neither
                // the centre nor the four corners attain its true high point.
                var summit=sea.OutcropPeaks.ToArray().First(p=>(p.X-OriginX)*sign>0);
                int edge=summit.X-sign*pitch/2;
                var strip=new RidgeSite(-2,bank,Hull.Depot,edge-sign*step,summit.Y-pitch,
                    step,2*pitch,0,true);
                int low=int.MaxValue,high=int.MinValue;
                void Sample(int x,int y)
                {
                    int h=sea.Grade(x,y);
                    low=Math.Min(low,h); high=Math.Max(high,h);
                }
                for(int y=strip.Y-2*pitch;y<=strip.Y+2*pitch;y++)
                {
                    Sample(edge,y);
                    Sample(edge-sign*2*step,y);
                }
                for(int x=strip.X-step;x<=strip.X+step;x++)
                {
                    Sample(x,strip.Y-2*pitch);
                    Sample(x,strip.Y+2*pitch);
                }
                var actual=strip.Grade(map);
                Require(actual==(low,high),$"Vertical bed {label} expected {low}..{high} got {actual}");
                int lane=corner-sign*saddle;
                // Keep the old lane plate even where an existing woodlot
                // prevents building. Require an actual full-size depot on
                // each bank, with an open work face and a clear service run.
                var pad=new RidgeSite(true,0,bank,Hull.Depot,lane,start-4*pitch,scale:map.Scale);
                var tilted=new RidgeSite(true,0,bank,Hull.Depot,summit.X,summit.Y,scale:map.Scale);
                Require(pad.Grade(prior)==(floor,floor) && pad.Grade(map)==(floor,floor) &&
                    before.Fits(pad)==field.Fits(pad) &&
                    before.FireLine(lane,start-pitch,lane,start-6*pitch)==field.FireLine(lane,start-pitch,lane,start-6*pitch),
                    $"Changed build plate or lane {label} at {pad.X},{pad.Y}");
                bool WorkSite()
                {
                    // Sample the shared approach within half a dock width
                    // of its axis, stopping before the edge of the apron.
                    for(int offset=0;offset<=RidgeCoast.DockHalf/2;offset+=pitch)
                    for(int direction=-1;direction<=1;direction+=2)
                    for(int d=4*pitch;d<=RidgeCoast.Apron-RidgeCoast.Slope+RidgeCoast.DryLength;d+=pitch)
                    {
                        if(offset==0 && direction>0) break;
                        int x=lane+direction*offset,y=start-d;
                        var lot=new RidgeSite(true,0,bank,Hull.Depot,x,y,scale:map.Scale);
                        if(!before.Fits(lot) || !field.Fits(lot) || lot.Grade(prior)!=(floor,floor) ||
                            lot.Grade(map)!=(floor,floor) || !lot.WorkFrontage(field).Any()) continue;
                        if(field.FireLine(x,y+3*pitch,x,y-2*pitch)) return true;
                    }
                    return false;
                }
                Require(WorkSite(),"Missing full depot, frontage or clear lane "+label);
                Require(tilted.Foundation(prior).Supported && !tilted.Foundation(map).Supported &&
                    !field.Fits(tilted),$"Outcrop missed by depot foundation {label} at {summit}");
                Console.WriteLine($"OUTCROPS {label} peaks={peaks} rise={maximum}mm samples={samples} step={change}/{step}mm accessible={accessible}");
            }

            if(!district)return;
            if(map.Foreland)
            {
                // The long lateral shot shows both sides of the relay.
                // Two rocks rising only near the frame edge used to pass
                // a summit count while leaving this entire crossing bare.
                var apron=prior.WithOutcrops();
                foreach(int side in new[]{-1,1})
                {
                    int sx=-215000+side*4*pitch;
                    Require(apron.Grade(sx,-400000)==floor &&
                        sea.Grade(sx,-400000)>floor+2*RidgeTactics.SensorHeight &&
                        field.Route(-215000,-400000,sx,-400000)!=null,
                        $"Missing accessible relay shoulder {map.Code} at {sx}");
                }
            }
            // Staged simultaneous siting on the recorded district. Keep
            // the actual worker run open beside a full-size depot. The
            // terrain resolves a sight line independently of mobility.
            foreach(var survey in new[]{before,field})
            {
                var dock=RidgeSiting.Site(survey,21,0,Hull.Dock,-218950,-439000);
                var store=RidgeSiting.Site(survey,22,0,Hull.Depot,-208000,-418000);
                var landing=survey.WithSites(new[]{dock});
                var loaded=survey.WithSites(new[]{dock,store});
                Require(survey.Fits(dock) && landing.Fits(store) &&
                    store.Grade(survey)==(floor,floor) && loaded.Blocked(store.X,store.Y) &&
                    loaded.Clear(-211000,-381000,-215000,-400000) &&
                    loaded.Clear(-215000,-400000,-218950,-428000) &&
                    store.WorkFrontage(landing).Any(p=>loaded.Route(-218950,-428000,p.X,p.Y)!=null),
                    $"Depot interrupted work on {survey.Code}");
            }
            // Exact public worker stations from the 31-order district.
            foreach(var (x,y) in new[]{(-211000,-381000),(-215000,-400000),(-218950,-428000)})
                for(int side=-1;side<=1;side++)
                {
                    int sx=x+side*LaneHalfWidth;
                    Require(old.Grade(sx,y)==sea.Grade(sx,y) && !sea.Wet(sx,y),
                        $"Recorded service shoulder moved at {sx},{y}");
                }
        }

        // A crest-only witness also passes a smooth, unbroken cone.
        // Check a connected landing on the actual grade of each bank,
        // and reject version swaps before they can move a recorded shot.
        private static void TerraceSurvey(RidgeMap old,RidgeMap map,bool district)
        {
            const int step=RidgeMap.ReliefPitch/8;
            var sea=map.Coast!;
            string record=map.Blueprint();
            var terrace=old.WithTerraces();
            var expected=map.Folded ? terrace.WithFolds() : terrace;
            Require(!old.Terraces && map.Foreland && map.Terraces && !terrace.Folded &&
                map.BoardVersion==(map.Folded ? RidgeMap.FoldVersion : RidgeMap.TerraceVersion) &&
                expected.SameSurvey(map) && old.Coast!.OutcropPeaks.SequenceEqual(sea.OutcropPeaks) &&
                RidgeMap.TryBlueprint(record,out var copy) && copy.AtScale(map.WorldScale).SameSurvey(map) &&
                !RidgeMap.TryBlueprint(RidgeMap.ForelandVersion+record.Substring(record.IndexOf(',')),out _),
                $"Terrace identity {map.Code}");
            int banks=0;
            foreach(var p in sea.OutcropPeaks)
            {
                Require(old.Grade(p.X,p.Y)==map.Grade(p.X,p.Y),$"Terrace crown {map.Code} {p}");
                for(int side=-1;side<=1;side+=2)
                {
                    int run=0,x=p.X;
                    for(int d=step;d<=3*RidgeMap.ReliefPitch;d+=step)
                    {
                        int next=p.X+side*d;
                        int prior=old.Grade(x,p.Y)-old.Grade(next,p.Y);
                        int drop=map.Grade(x,p.Y)-map.Grade(next,p.Y);
                        run=prior>step/2 && drop>0 && drop<step/4 ? run+step : 0;
                        if(run>=3*step) banks|=p.X<OriginX ? 1 : 2;
                        x=next;
                    }
                }
            }
            Require(banks==3,$"Missing connected landing {map.Code} banks={banks}");
            if(!district) return;

            // The district keeps its saved v20 code and both original
            // relay shoulders. A new identity alone cannot prove folding.
            Require(terrace.Code=="D9D8DB1F" && terrace.Grade(-223000,-400000)==-1360 &&
                terrace.Grade(-207000,-400000)==-1781,$"Changed v20 shoulder {terrace.Code}");
            if(map.Folded)
            {
                Require(map.Grade(-223000,-400000)==-1082 && map.Grade(-207000,-400000)==-1392,
                    $"Missing folded relay shoulders {map.Code}");

                // Two walkable crossings exchange cover at the new joint.
                // Visible checks walls alone. Compare direct and prepared
                // rays to each surveyed profile sampled every millimetre.
                foreach(var (left,lane,opened) in new[]{(-226250,-384500,false),(-224750,-385000,true)})
                foreach(var target in new[]{terrace,map})
                {
                    const int width=3000;
                    int right=left+width;
                    var field=target.WithSites(Array.Empty<RidgeSite>());
                    bool clear=target.Folded==opened;
                    int west=field.Grade(left,lane),east=field.Grade(right,lane);
                    int gap=int.MaxValue;
                    for(int i=0;i<=width;i++)
                        gap=Math.Min(gap,west+RidgeTactics.SensorHeight+(east-west)*i/width-field.Grade(left+i,lane));
                    Require(clear ? gap>0 : gap<0,$"Changed fold clearance {target.Code} at {lane}, gap={gap}");
                    foreach(var (from,to) in new[]{(left,right),(right,left)})
                    {
                        var rays=new RidgeMap.SurveyRays();
                        rays.Begin(field,from,lane,width);
                        Require(field.Clear(from,lane,to,lane) && field.Route(from,lane,to,lane)!=null &&
                            field.Visible(from,lane,to,lane) && field.FireLine(from,lane,to,lane)==clear &&
                            rays.FireLine(to,lane)==clear,$"Fold route or sight {target.Code} at {lane} from {from}");
                    }
                }
            }

            // Recorded district crest. Scan the whole crossing independently
            // in integer mm before asking either direct or prepared sight.
            const int x0=-224578,y=-408000;
            foreach(var survey in new[]{old,map})
            foreach(var (radius,margin) in new[]{(875,10),(1000,-100)})
            {
                var field=survey.WithSites(Array.Empty<RidgeSite>());
                int l=x0-radius,r=x0+radius,top=field.Grade(l,y);
                for(int x=l+1;x<=r;x++) top=Math.Max(top,field.Grade(x,y));
                int height=field.Grade(l,y)+RidgeTactics.SensorHeight;
                Require(field.Grade(l,y)==field.Grade(r,y) && height-top==margin,
                    $"Changed grazing clearance {survey.Code} {radius} expected {margin} got {height-top}");
                foreach(var (a,b) in new[]{(l,r),(r,l)})
                {
                    var rays=new RidgeMap.SurveyRays();
                    rays.Begin(field,a,y,r-l);
                    Require(field.FireLine(a,y,b,y)==(height>top) && rays.FireLine(b,y)==(height>top),
                        $"Terrace grazing shot {survey.Code} {a} to {b}");
                }
            }
        }

        // Survey construction, independent of the movement and rendering
        // readers. An axis-only implementation mislabels the two half-cells
        // of every cut. Exercise the real chart in both scale directions.
        private static void ReliefContours()
        {
            foreach(int seed in new[]{68231,615,972,25619})
            foreach(bool compact in new[]{false,true})
            foreach(bool expanded in new[]{false,true})
            foreach(int version in new[]{RidgeMap.ReliefVersion,RidgeMap.CapeVersion,RidgeMap.HeadlandVersion,
                RidgeMap.GullyVersion,RidgeMap.OutcropVersion,RidgeMap.ForelandVersion,RidgeMap.TerraceVersion,RidgeMap.FoldVersion})
            {
                var old=RidgeMap.Generate(seed,compact).WithFrontier(expanded,true).WithCoast().WithBights();
                var prior=old.WithRelief().AtScale();
                var map=version==RidgeMap.FoldVersion ? prior.WithTerraces().WithFolds() :
                    version==RidgeMap.TerraceVersion ? prior.WithTerraces() :
                    version==RidgeMap.ForelandVersion ? prior.WithForeland() :
                    version==RidgeMap.OutcropVersion ? prior.WithOutcrops() :
                    version==RidgeMap.GullyVersion ? prior.WithGullies() :
                    version==RidgeMap.HeadlandVersion ? prior.WithHeadlands() :
                    version==RidgeMap.CapeVersion ? prior.WithCapes() : prior;
                var sea=map.Coast!;
                if(map.Capes) CapeContours(prior.Coast!,sea,map.Code);
                if(map.Headlands) RaisedBanks(prior.WithCapes(),map);
                if(map.Gullies) GullyColumns(prior.WithHeadlands(),map,seed==68231 && !compact && expanded);
                if(map.Outcrops) OutcropSurvey(prior.WithGullies(),map,seed==68231 && !compact && expanded);
                if(map.Terraces) TerraceSurvey(prior.WithForeland(),map,seed==68231 && !compact && expanded);
                Require(old.Coast!.Cuts.IsEmpty && !sea.Cuts.IsEmpty && old.Code!=map.Code,
                    map.Code+" coast profile identity");
                if(seed==68231 && expanded)
                {
                    ReliefLastShot(map);
                    ReliefFishing(map);
                }
                if(seed==68231 && !compact && expanded)
                    Require(old.Code=="58C578EC" &&
                        sea.TryDock(-218950,-439000,out var dock,heading:0) &&
                        dock.Service==(-218950,-428000) && dock.Berth==(-218950,-449500) &&
                        dock.Exit==(-218950,-471000),"Recorded working quay moved");
                foreach(var p in sea.Seams)
                    Require(sea.Dry(p.X,p.Y,Clearance,Clearance),map.Code+" submerged resource");
                foreach(var p in sea.Shoals)
                    Require(sea.Navigable(p.X,p.Y),map.Code+" stranded fishing slip");
                var field=map.WithSites(Array.Empty<RidgeSite>());
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                for(int slot=0;slot<RidgeMap.StartsPerBank;slot++)
                {
                    int pad=Candidate(bank,slot),y=map.RearStation(bank,slot);
                    var exit=field.ExitAt(pad,0);
                    bool found=false;
                    foreach(var face in sea.Shores)
                        if(face.Region==bank && face.DX!=0 && sea.TryLanding(face.X,y,out _) &&
                            sea.TryDock(face.X,y,out var berth))
                        {
                            var work=berth.Service;
                            if(seed==68231 && expanded)
                                Require(field.Route(exit.X,exit.Y,work.X,work.Y)!=null &&
                                    field.Route(work.X,work.Y,exit.X,exit.Y)!=null,
                                    $"{map.Code} severed rear approach {bank}/{slot}");
                            found=true;
                            break;
                        }
                    Require(found,$"{map.Code} rear approach {bank}/{slot}");
                }
                // Check natural turns at the two open headlands. Follow
                // the actual rim rather than the order of stored strips:
                // a right or tighter corner gives the old square profile.
                int rounded=0;
                var incoming=sea.Cuts.ToArray().ToDictionary(c=>(c.EndX,c.EndY));
                foreach(var b in sea.Cuts)
                {
                    if(b.Region>=RidgeMap.Banks || b.Y>=sea.ShelfTop-RidgeCoast.Slope ||
                        Math.Abs(b.X-OriginX)<=sea.SideStart || !incoming.TryGetValue((b.X,b.Y),out var a))
                        continue;
                    long dot=(long)(a.EndX-a.X)*(b.EndX-b.X)+(long)(a.EndY-a.Y)*(b.EndY-b.Y);
                    Require(dot>0,$"{map.Code} squared headland at {b.X}/{b.Y}");
                    rounded|=1<<b.Region;
                }
                Require(rounded==(1<<RidgeMap.Banks)-1,map.Code+" missing headland turn");
                int inside=0;
                foreach(var edge in sea.Cuts)
                {
                    int dx=edge.EndX-edge.X,dy=edge.EndY-edge.Y;
                    Require(dx!=0 && dy!=0 && map.Grade(edge.X,edge.Y)==RidgeCoast.BankHeight &&
                        map.Grade(edge.EndX,edge.EndY)==RidgeCoast.BankHeight,map.Code+" discontinuous bank");
                    // Interpolate the middle station independently. Round
                    // towards dry ground, then step a single mm seaward.
                    bool horizontal=Math.Abs(dx)>=Math.Abs(dy);
                    int run=horizontal ? dx : dy,rise=horizontal ? dy : dx;
                    int axis=run/2,sign=horizontal ? Math.Sign(run) : -Math.Sign(run);
                    decimal line=(decimal)rise*axis/run;
                    int off=(int)(sign>0 ? Math.Ceiling(line) : Math.Floor(line));
                    int x=edge.X+(horizontal ? axis : off),y=edge.Y+(horizontal ? off : axis);
                    int wx=x-(horizontal ? 0 : sign),wy=y-(horizontal ? sign : 0);
                    Require(!sea.Wet(x,y) && sea.Dry(x,y,0,0) && sea.Depth(x,y)==0 &&
                        map.Grade(x,y)==RidgeCoast.BankHeight && sea.Wet(wx,wy) && !sea.Dry(wx,wy,0,0) &&
                        sea.Depth(wx,wy)==RidgeCoast.Sounding(1) && map.Grade(wx,wy)==RidgeCoast.Water &&
                        sea.IntersectsDry(wx,wy,x,y) && !sea.IntersectsDry(wx,wy,x,y,0,1) &&
                        sea.IntersectsDry(x,y,wx,wy),$"{map.Code} shore split {x}/{y} to {wx}/{wy}");
                    if(!sea.LandIndex.Contains(x,y) && !sea.WaterIndex.Contains(wx,wy)) inside++;
                }
                Require(inside>0,map.Code+" missing rectangle-only rejection control");
            }
        }

        // The outlines and terrain cells are public. Check the edge itself
        // and one millimetre to either side, including the short island faces.
        private static void ShoreContours(RidgeMap map,RidgeCoast original)
        {
            var sea=map.Coast ?? throw new InvalidOperationException("Missing shore in seat report");
            Require(sea.Land.SequenceEqual(original.Land) && sea.Rocks.SequenceEqual(original.Rocks) &&
                sea.Shores.Length==original.Shores.Length,map.Code+" changed coastal survey");
            foreach(var edge in original.Shores)
            {
                var lip=edge.At(edge.Length/2);
                var dry=lip.At(-1);
                var wet=lip.At(1);
                Require(sea.Dry(dry.X,dry.Y,0,0) && sea.Dry(lip.X,lip.Y,0,0) &&
                    map.Grade(lip.X,lip.Y)==RidgeCoast.BankHeight && sea.Wet(wet.X,wet.Y) &&
                    sea.Depth(wet.X,wet.Y)>0 && sea.Bed(wet.X,wet.Y)<RidgeCoast.Water &&
                    map.Grade(wet.X,wet.Y)==RidgeCoast.Water && map.Blocked(wet.X,wet.Y) &&
                    !sea.Navigable(wet.X,wet.Y),map.Code+$" wet/dry split at {lip.X}/{lip.Y}");
            }
            // Sight tests rocks. A low shot must also clear the island lip.
            var rock=sea.Rocks.ToArray().Single(r=>r.L<OriginX && r.R>OriginX);
            int near=sea.BaseY-92000,far=sea.BaseY-192000;
            int side=rock.R+3000;
            Require(!map.Visible(OriginX,near,OriginX,far) && map.Visible(side,near,side,far) &&
                !map.FireLine(side,near,side,far) && !map.FireLine(side,far,side,near) &&
                !sea.Clear(side,near,side,far) && sea.Clear(side,near,side+10000,near) &&
                map.FireLine(side,near,side+10000,near),map.Code+" island cover or open water fire");
            int y=sea.ShelfTop;
            Require(!map.BridgeCoordinate(RidgeMap.NorthSite,y+RidgeMap.BridgeHalfWidth-1) &&
                map.BridgeCoordinate(RidgeMap.NorthSite,y+RidgeMap.BridgeHalfWidth) &&
                map.DeckHeight(y+RidgeMap.BridgeHalfWidth)==RidgeMap.ShelfRise &&
                map.Grade(OriginX+RidgeMap.ThirdHalf,y)==RidgeMap.ShelfRise,map.Code+" bridge on slope");
            foreach(int dx in new[]{1-RidgeMap.ThirdHalf,0,RidgeMap.ThirdHalf-1})
            {
                int x=OriginX+dx;
                Require(sea.Wet(x,y) && map.Grade(x,y)==RidgeCoast.Water && map.Grade(x,y-1)==RidgeCoast.Water &&
                    map.Grade(x,y+1)==RidgeMap.ShelfRise,
                    map.Code+$" inlet seam {x}/{y} grade {map.Grade(x,y)} vs {sea.Grade(x,y)}");
            }
        }

        internal static void ShoreAgreement()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(var (seed,compact) in new[]{(68231,false),(615,true)})
            {
                var inland=RidgeMap.Generate(seed,compact).WithFrontier(true,true).WithWilds();
                var map=inland.WithCoast();
                var sea=map.Coast!;
                Require(inland.Coast==null && inland.Grade(OriginX,inland.ShelfTop)==RidgeMap.ShelfRise &&
                    inland.ShelfTop==sea.ShelfTop,map.Code+" changed inland chart");
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Shore readiness");
                game.Step();
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    ShoreContours(ShelterPacket(game,seat).Layout,sea);
                    ShoreSite North(int region,int x)
                    {
                        foreach(var edge in sea.Shores)
                            if(edge.Region==region && edge.DY==-1 && x>edge.X && x<edge.X+edge.Length)
                                return edge.At(x-edge.X);
                        throw new InvalidOperationException(map.Code+" missing northern edge");
                    }
                    var shore=North(seat,OriginX+(seat==0?-41473:41473));
                    var lot=shore.At(-PadHalfZ);
                    var island=North(2,OriginX+3171).At(-PadHalfZ);
                    int id=Own(game,seat,Hull.Worker).Id;
                    var site=new RidgeSite(0,seat,Hull.Depot,lot.X,lot.Y);
                    game.StageReach(id,site.Approach(0));
                    var v=ShelterPacket(game,seat);
                    var hidden=SeatPacket(game.View(1-seat));
                    void Reject((int X,int Y) p,bool fits)
                    {
                        var at=new RidgeSite(0,seat,Hull.Depot,p.X,p.Y);
                        Require(v.Layout.Fits(at)==fits &&
                            RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,p.X,p.Y,out var why)==null &&
                            why.Length>0 && !game.Apply(seat,new Directive(Maneuver.PlaceDepot,id,p.X,p.Y)) &&
                            game.View(seat).Stock==v.Stock,map.Code+$" accepted invalid lot {p}");
                    }
                    Reject(shore.At(1-PadHalfZ),false);
                    Reject(island,true);
                    var pointer=shore.At(RidgeCoast.DryLength);
                    Require(v.Layout.Coast!.TryDock(pointer.X,pointer.Y,out var dock,RidgeCoast.DryLength) &&
                        (dock.X,dock.Y)==(shore.X,shore.Y) &&
                        !game.Apply(seat,new Directive(Maneuver.PlaceDock,id,pointer.X,pointer.Y)) &&
                        game.View(seat).Stock==v.Stock,map.Code+" preview assistance changed a submitted order");
                    Require(RidgeSiting.SelectBuilder(v,new[]{id},Hull.Depot,lot.X,lot.Y,out var need)?.Id==id &&
                        need.Length==0 && RidgeSiting.WorkFaces(v.Layout,site).Contains(site.Approach(0)),
                        map.Code+" dry lip has no builder or service face");
                    Order(game,seat,Maneuver.PlaceDepot,id,lot.X,lot.Y);
                    var paid=ShelterPacket(game,seat);
                    var worker=paid.Units.Single(c=>c.Id==id);
                    Require((worker.PlannedX,worker.PlannedY)==lot && paid.Stock==v.Stock-cfg.Price(Hull.Depot) &&
                        hidden.SequenceEqual(SeatPacket(game.View(1-seat))),map.Code+" quote, location or disclosure");
                    Order(game,seat,Maneuver.Stop,id);
                    Require(game.View(seat).Stock==v.Stock,map.Code+" cancelled site charged");
                    Order(game,seat,Maneuver.PlaceDepot,id,lot.X,lot.Y);
                    game.Step();
                    var built=ShelterPacket(game,seat);
                    var foundation=built.Units.Single(c=>c.Seat==seat && c.Kind==Hull.Depot);
                    Require(At(foundation,lot) && foundation.BuildTicks>0 && built.Stock==paid.Stock &&
                        !built.Layout.Fits(site) && built.Layout.Structures.Any(b=>b.Id==foundation.Id &&
                            (b.X,b.Y,b.HalfX,b.HalfY)==(lot.X,lot.Y,site.HalfX,site.HalfY)),
                        map.Code+" moved, resized, overlapping or unpaid foundation");
                    Console.WriteLine($"PASS {map.Code} seat {seat}, {sea.Shores.Length} edges, inlet seam, island cover, dock snap, depot {lot} and 1 mm denial");
                }
            }
        }
    }
}
