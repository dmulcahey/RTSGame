#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Signed survey 68231 uses the second shelf shape at both widths.
        // Assemble the old records independently of WithWilds, using the
        // recorded v9 codes and both physical woodlots as controls.
        private static void SavedWildSurveys(RidgeMap original,bool compact)
        {
            string[] codes=compact
                ? new[]{"B7C905C6","B7C905FD","B7C905F8","B7C905F7"}
                : new[]{"BF1D3209","BF1D3232","BF1D3237","BF1D3238"};
            var west=compact ? (-121700,-53200,4200,4700) : (-98700,-53300,4900,4300);
            var east=compact ? (133700,-53200,4200,4700) : (110700,-53300,4900,4300);
            var fields=original.Blueprint().Split(',');
            string Record(string version,int extension)
            {
                fields[0]=version;
                fields[fields.Length-1]=extension.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return string.Join(",",fields);
            }
            var basis=original.WithFrontier(true,true);
            var older=basis.WithWilds(RidgeMap.WildVersion);
            var newer=basis.WithWilds();
            for(int i=0;i<4;i++)
            {
                bool large=i>=2, rich=(i&1)!=0;
                string previous=Record("9",27+i*5), current=Record("10",47+i*5);
                Require(RidgeMap.TryBlueprint(previous,out var saved) &&
                    saved.BoardVersion==9 && saved.Wilds && !saved.FeederWoods &&
                    saved.Code==codes[i] && saved.Blueprint()==previous &&
                    saved.Expanded==large && saved.Rich==rich &&
                    saved.Grove(0,1)==west && saved.Grove(1,1)==east &&
                    saved.WithWilds()==saved && saved.WithFrontier(true,true).Code==codes[3] &&
                    older.WithFrontier(large,rich).Blueprint()==previous,"Legacy woodlot or survey identity changed");
                Require(RidgeMap.TryBlueprint(current,out var fresh) &&
                    fresh.BoardVersion==10 && fresh.Wilds && fresh.FeederWoods &&
                    fresh.Blueprint()==current && newer.WithFrontier(large,rich).Blueprint()==current &&
                    fresh.Expanded==large && fresh.Rich==rich && fresh.Grove(0,1)!=west && fresh.Grove(1,1)!=east &&
                    fresh.Code!=saved.Code && fresh.Agreement(RidgeConfig.Default)!=saved.Agreement(RidgeConfig.Default),
                    "New terrain must use a distinct board agreement");
            }
            Require(!RidgeMap.TryBlueprint(Record("9",46),out _) && !RidgeMap.TryBlueprint(Record("10",45),out _) &&
                !RidgeMap.TryBlueprint(Record("10",66),out _) && !RidgeMap.TryBlueprint(Record("010",62),out _) &&
                !RidgeMap.TryBlueprint(Record("11",62),out _),"Unknown or mismatched terrain family accepted");
            Console.WriteLine($"PASS v9 {codes[3]} four saved profiles, old woodlots and distinct v10 agreements");
        }

        // Probe the same four lanes on every board, without using a tree
        // centre as a destination. Only a real detour and sight change count.
        private static int FeederChoice(RidgeMap m,int seat,string label)
        {
            var g=m.Grove(seat,1);
            Require(g.Y<MinY && g.Y>SouthY-88000,label+" feeder outside the approach");
            var cleared=m.WithClearings(1<<RidgeFeature.Grove(seat,1));
            int choice=-1;
            for(int lane=0;lane<4;lane++)
            {
                int r=m.GateRadius(lane/2)+(lane%2==0?-6000:6000);
                var p=m.SurveyPoint(seat,r,67000);
                int x=p.X,a=p.Y,b=SouthY-88000;
                Require(cleared.Clear(x,a,x,b) && cleared.Visible(x,a,x,b),label+" blocked after clearing");
                if(m.Clear(x,a,x,b))
                {
                    Require(m.Visible(x,a,x,b),label+" unexplained sight break");
                    continue;
                }
                Require(choice<0 && !m.Visible(x,a,x,b) && m.Route(x,a,x,b)?.Count>1 &&
                    m.Route(x,b,x,a)?.Count>1 && cleared.Route(x,a,x,b)?.Count==1 &&
                    m.Blocked(g.X,g.Y),label+" feeder detour, return or sight");
                choice=lane;
            }
            Require(choice>=0,label+" no change to any shoulder");
            return choice;
        }

        // Use actual published Frontier controls. Dimensions below are
        // independently taken from the Reach guide and clearance fixture.
        public static void WildChecks()
        {
            var gates=new HashSet<(int,int)>();
            var near=new HashSet<int>();
            var deep=new HashSet<int>();
            var shoulders=new HashSet<int>();
            int screened=0,different=0,retained=0;
            int boards=0, loads=0, shifted=0, alternate=0, southFallbacks=0, oldFallbacks=0, shortcuts=0;
            var seeds=new[]{68231,615,972,25619}.AsEnumerable();
            if(Environment.GetEnvironmentVariable("CROSSING_WILD_SWEEP")=="1")
                seeds=seeds.Concat(Enumerable.Range(0,64));
            foreach(int seed in seeds)
            foreach(bool compact in new[]{false,true})
            {
                var original=RidgeMap.Generate(seed,compact);
                var old=original.WithFrontier(true,true);
                if(seed==68231)
                {
                    Require(original.Code==(compact?"EEAA2FF5":"2C05D8F6") &&
                        old.Code==(compact?"F9AA8B4C":"7FC1D207"),"Published survey drift");
                    SavedWildSurveys(original,compact);
                }
                var prior=old.WithWilds(RidgeMap.WildVersion);
                var full=old.WithWilds();
                Require(!old.Wilds && !original.Wilds && full.Wilds && full.Frontier && full.FeederWoods &&
                    prior.Wilds && !prior.FeederWoods && prior.WithWilds()==prior && full.WithWilds()==full &&
                    full.OriginalShelf().Blueprint()==original.Blueprint(),"Wild upgrade modified its source");
                gates.Add((full.GateRadius(0),full.GateRadius(1)));
                near.Add(Math.Abs(full.Site(14).X-OriginX)/10000);
                deep.Add(Math.Abs(full.Site(18).X-OriginX)/10000);
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var m=full.WithFrontier(expanded,rich);
                    var previous=prior.WithFrontier(expanded,rich);
                    string label=$"Wild {seed} {compact} {m.Code} {expanded}/{rich}";
                    Require(m.Blueprint()==original.WithFrontier(expanded,rich).WithWilds().Blueprint() &&
                        m.BoardVersion==RidgeMap.FeederVersion && previous.BoardVersion==RidgeMap.WildVersion &&
                        previous.Code!=m.Code && previous.SiteTotal==m.SiteTotal && previous.GroveCount==m.GroveCount &&
                        m.Rich==rich && m.Expanded==expanded && m.Wilds,label+" profile");
                    Require(RidgeMap.TryBlueprint(m.Blueprint(),out var copy) && copy.Code==m.Code &&
                        copy.Blueprint()==m.Blueprint(),label+" reload or playable");
                    boards++;
                    var west=m.Grove(0,1);
                    var east=m.Grove(1,1);
                    Require(west==full.Grove(0,1) && east==full.Grove(1,1) &&
                        west.Width==east.Width && west.Depth==east.Depth && west.Y==east.Y,
                        label+" unequal or profile-dependent wood");
                    if(expanded && rich)
                    {
                        // Keep the old high-ground fallback separate from a
                        // deliberate feeder placement in the new generation.
                        bool fallback=west==previous.Grove(0,1);
                        Require(fallback==(east==previous.Grove(1,1)),label+" one-sided fallback");
                        if(fallback) retained++;
                        else
                        {
                            int a=FeederChoice(m,0,label), b=FeederChoice(m,1,label);
                            screened++;
                            shoulders.Add(a); shoulders.Add(b);
                            if(a!=b) different++;
                        }
                    }
                    int count=(expanded?1:0)+(rich?1:0);
                    Require(m.GroveCount==4+2*count && m.SiteTotal==14+4*count,label+" density");
                    for(int seat=0;seat<2;seat++)
                    {
                        var start=m.ExitAt(Yard(seat),0);
                        (int X,int Y) At(int r,int n)=>m.SurveyPoint(seat,r,n);
                        Require(m.Home(seat)==original.Home(seat) && m.Expansion(seat)==full.Expansion(seat) &&
                            Math.Abs(m.Expansion(seat).X-OriginX)>=29650,label+" deployment or landing");
                        var reserved=new List<(int R,int N,int W,int D)> {
                            (59000,m.Spine,22000,22000),(169000,m.Spine,22000,22000),
                            (114000,m.Spine,68000,17000),(68000,m.Spine,32500,9000),
                            (122000,m.Spine,13000,8000),(169000,m.Spine,16000,12000),
                            (59000,124000,12500,12500),(169000,124000,12500,12500),
                            (54000,124000,7000,7000),(113000,124000,7000,7000),
                            (94000,149000,55000,9000),(114000,149000,64500,9000),
                            (160000,149000,30000,30000)
                        };
                        void Check(int x,int y,int w,int d)
                        {
                            int r=Math.Abs(x-OriginX),n=SouthY-y;
                            foreach(var p in reserved)
                                Require(Math.Abs(r-p.R)>w+p.W || Math.Abs(n-p.N)>d+p.D,
                                    label+$" obstruction {r}/{n} vs {p}");
                            reserved.Add((r,n,w,d));
                        }
                        for(int j=0;j<m.GroveCount;j++)
                        {
                            var g=m.Grove(seat,j);
                            Require(g==copy.Grove(seat,j) && m.Blocked(g.X,g.Y),label+" missing grove");
                            var before=previous.Grove(seat,j);
                            if(j!=1) Require(g==before,label+" unrelated grove changed");
                            if(j==0 && g.Y==SouthY-230000) southFallbacks++;
                            if(j<2 && before.Y==SouthY-230000) oldFallbacks++;
                            Check(g.X,g.Y,g.Width,g.Depth);
                            if(expanded && rich)
                            {
                                int id=RidgeFeature.Grove(seat,j);
                                var clear=m.WithClearings(1<<id);
                                int a=g.Y-g.Depth-250,b=g.Y+g.Depth+250;
                                Require(!m.Blocked(g.X,a) && !m.Blocked(g.X,b) &&
                                    !m.Clear(g.X,a,g.X,b) && clear.Clear(g.X,a,g.X,b) &&
                                    m.Blocked(g.X,g.Y) && clear.Code==m.Code,label+$" missing shortcut {seat}/{j}");
                                shortcuts++;
                            }
                        }
                        for(int i=0;i<2;i++)
                        {
                            int gate=m.GateRadius(i);
                            var a=At(gate,67000);var b=At(gate,m.Spine-22500);
                            Require(gate==full.GateRadius(i) && m.Clear(a.X,a.Y,b.X,b.Y),label+" feeder");
                            int basis=Mine(seat)+i;
                            Require(Enumerable.Range(0,m.SiteTotal).Where(id=>RidgeMap.ReserveBase(id)==basis)
                                .Sum(id=>m.Deposit(RidgeConfig.Default,id))==original.Deposit(RidgeConfig.Default,basis),
                                label+" changed reserves");
                        }
                        for(int id=SiteCount;id<m.SiteTotal;id++)
                        {
                            var s=m.Site(id);
                            if(s.Seat!=seat) continue;
                            Check(s.X,s.Y,3800,2250);
                            Require(s==copy.Site(id) && s==previous.Site(id) && s==full.Site(id+(rich?0:4)),label+" pocket moved");
                            if(seat==0 && m.Site(id+2).Y!=s.Y) shifted++;
                            var p=m.PickupAt(id,2);
                            Require(m.Route(start.X,start.Y,p.X,p.Y)!=null,label+" pickup");
                            loads++;
                        }
                        for(int i=0;i<m.WorkyardCount;i++)
                        {
                            var door=m.WorkyardEntrance(seat,i);
                            Require(!m.Blocked(door.X,door.Y) && m.Route(start.X,start.Y,door.X,door.Y)!=null,label+$" workyard {i}");
                        }
                        if(expanded && rich)
                        {
                            // Collect the full lazy enumerable to exercise every
                            // road endpoint, including all unoccupied starts.
                            Require(m.Roads(seat).All(e=>m.Clear(e.X,e.Y,e.U,e.V)),label+" road crossed a work site");
                            var goal=At(169000,230000);
                            for(int i=0;i<2;i++)
                            {
                                var block=At(m.GateRadius(i),88000);
                                var bar=new List<(int,int,int,int)>{(block.X-9500,block.Y-500,block.X+9500,block.Y+500)};
                                Require(m.Route(start.X,start.Y,goal.X,goal.Y,bar)!=null &&
                                    m.Route(goal.X,goal.Y,start.X,start.Y,bar)!=null,label+" ore bypass");
                                alternate+=2;
                            }
                        }
                    }
                }
            }
            Require(gates.Count>=3 && near.Count>=2 && deep.Count>=2 && shifted>0,"No route variation");
            Require(different>0 && shoulders.Count>=2,"No asymmetric feeder choices");
            Require(retained*10<=screened+retained,$"Feeder fallbacks {retained}/{screened+retained} exceed 10% of matched layouts");
            Console.WriteLine($"PASS Feeder woods {screened} matched layouts, {different} with different shoulders, {shoulders.Count}/4 choices, {retained}/{screened+retained} feeder fallbacks");
            Console.WriteLine($"PASS Wild {boards} surveys, {gates.Count} gate pairs, {near.Count}/{deep.Count} near/far alloy sectors, {loads} pickups, {shifted} asymmetric pairs, {alternate} ore detours, {shortcuts} opened shortcuts, {oldFallbacks} v9 lower-grove and {southFallbacks} v10 southern-grove fallbacks across bank/profile checks");
        }
    }
}
