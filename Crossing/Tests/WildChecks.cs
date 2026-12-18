#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Use actual published Frontier controls. Dimensions below are
        // independently taken from the Reach guide and clearance fixture.
        public static void WildChecks()
        {
            var gates=new HashSet<(int,int)>();
            var near=new HashSet<int>();
            var deep=new HashSet<int>();
            int boards=0, loads=0, shifted=0, alternate=0, fallback=0, shortcuts=0;
            var seeds=new[]{68231,615,972,25619}.AsEnumerable();
            if(Environment.GetEnvironmentVariable("CROSSING_WILD_SWEEP")=="1")
                seeds=seeds.Concat(Enumerable.Range(0,64));
            foreach(int seed in seeds)
            foreach(bool compact in new[]{false,true})
            {
                var original=RidgeMap.Generate(seed,compact);
                var old=original.WithFrontier(true,true);
                if(seed==68231)
                    Require(original.Code==(compact?"EEAA2FF5":"2C05D8F6") &&
                        old.Code==(compact?"F9AA8B4C":"7FC1D207"),"Published survey drift");
                var full=old.WithWilds();
                Require(!old.Wilds && !original.Wilds && full.Wilds && full.Frontier &&
                    full.OriginalShelf().Blueprint()==original.Blueprint(),"Wild upgrade modified its source");
                gates.Add((full.GateRadius(0),full.GateRadius(1)));
                near.Add(Math.Abs(full.Site(14).X-OriginX)/10000);
                deep.Add(Math.Abs(full.Site(18).X-OriginX)/10000);
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var m=full.WithFrontier(expanded,rich);
                    string label=$"Wild {seed} {compact} {m.Code} {expanded}/{rich}";
                    Require(m.Blueprint()==original.WithFrontier(expanded,rich).WithWilds().Blueprint() &&
                        m.Blueprint().StartsWith("9,",StringComparison.Ordinal) &&
                        m.Rich==rich && m.Expanded==expanded && m.Wilds,label+" profile");
                    Require(RidgeMap.TryBlueprint(m.Blueprint(),out var copy) && copy.Code==m.Code &&
                        copy.Blueprint()==m.Blueprint(),label+" reload or playable");
                    boards++;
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
                            if(j<2 && g.Y<MinY) fallback++;
                            Check(g.X,g.Y,g.Width,g.Depth);
                            if(expanded && rich)
                            {
                                int id=RidgeFeature.Grove(seat,j);
                                var clear=m.WithWorks(m.OpenMask,m.SpanY(2),m.SpanY(3),m.BuiltMask,1<<id);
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
                            Require(s==copy.Site(id) && s==full.Site(id+(rich?0:4)),label+" pocket moved");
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
            Console.WriteLine($"PASS Wild {boards} surveys, {gates.Count} gate pairs, {near.Count}/{deep.Count} near/far alloy sectors, {loads} pickups, {shifted} asymmetric pairs, {alternate} ore detours, {shortcuts} opened shortcuts, {fallback} lower-grove fallbacks across bank/profile checks");
        }
    }
}
