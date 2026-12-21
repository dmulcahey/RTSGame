#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Independent surveyed clearances in mm. These are the minimum physical
        // dimensions in the FS-U01, FS-L01, CU-L01 and CU-U03 study. Changing
        // a production constant must not shrink its own acceptance test.
        internal static void ReachClearance()
        {
            var spines=new HashSet<int>();
            int alternatives=0,packets=0;
            foreach(bool compact in new[]{true,false})
            for(int k=0;k<5;k++)
            {
                int seed=615+k;
                int gap=(k&1)==0 ? 25 : 28;
                var m=RidgeMap.Generate(seed,compact).WithGap(gap);
                var old=RidgeMap.Generate(seed,compact,extended:false).WithGap(gap);
                Require(old.Top==MinY && old.Bottom==MaxY && !old.Extended && old.Blocked(OriginX-98000,MinY-1) &&
                    RidgeMap.TryBlueprint(old.Blueprint(),out var previous) && previous.Blueprint()==old.Blueprint() &&
                    !previous.Extended,"A legacy board acquired the northern works");
                Require(m.Extended && m.Top==SouthY-237000 && m.Bottom==MaxY && m.Code!=old.Code &&
                    m.Width==(compact?398:478) && RidgeMap.TryBlueprint(m.Blueprint(),out var copy) &&
                    copy.Extended && copy.Code==m.Code && copy.Blueprint()==m.Blueprint() &&
                    copy.WithPassages(0).Blueprint()==m.Blueprint(),"Survey lost the extension or included live passage changes");
                var closed=m.WithPassages(0);
                var ground=m.Terrain();
                bool touches((int X,int Y) p,int dx,int dy) =>
                    ground.Any(w=>p.X+dx>=w.L && p.X-dx<=w.R && p.Y+dy>=w.T && p.Y-dy<=w.B);
                for(int seat=0;seat<2;seat++)
                {
                    int sgn=seat==0?-1:1;
                    int spine=SouthY-m.Campus(seat,0).Y;
                    spines.Add(spine);
                    (int X,int Y) Point(int r,int n)=>(OriginX+sgn*r,SouthY-n);
                    void Envelope(int r,int n,int width,int depth,string label)
                    {
                        var p=Point(r,n);
                        int dx=width/2,dy=depth/2;
                        if (r-dx<32000 || r+dx>196000 || n-dy<109000 || n+dy>237000 || touches(p,dx,dy))
                            throw new Exception($"{m.Code} bank {seat} terrain enters {label}");
                        foreach(int x in new[]{p.X-dx,p.X,p.X+dx})
                        foreach(int y in new[]{p.Y-dy,p.Y,p.Y+dy})
                            Require(m.Grade(x,y)==3250,"Sloping work or transfer envelope");
                    }
                    Require(spine>=199000 && spine<=201000,"Industrial lane outside the reserved plot");
                    Require(m.Campus(seat,0)==Point(169000,spine) && m.Campus(seat,1)==Point(59000,spine) &&
                        m.Campus(seat,2)==Point(68000,spine) && m.Campus(seat,3)==Point(122000,spine) &&
                        m.Campus(seat,4)==Point(169000,spine),"Campus anchor drift");
                    // Test the full swept rectangle against terrain. Ordinary infantry
                    // separately reserve the union of the FS and CU occupied strips.
                    foreach(int r in new[]{59000,169000})
                    {
                        Envelope(r,spine,44000,44000,"FS-U01 ring with service rim");
                        Envelope(r,124000,25000,25000,"FS-L01 apron");
                    }
                    Envelope(114000,spine,136000,34000,"FS-U01 folded transit");
                    Envelope(114000,149000,129000,18000,"FS-U05 mover and stands");
                    Envelope(68000,spine,65000,18000,"CU terrace");
                    Envelope(122000,spine,26000,16000,"CU service");
                    Envelope(169000,spine,32000,24000,"CU independent works");
                    Envelope(94000,149000,110000,18000,"CU-L01 fabrication and runout");
                    Envelope(160000,149000,60000,60000,"CU-U03 turning allowance");
                    foreach(int r in new[]{54000,113000}) Envelope(r,124000,14000,14000,"CU substation");
                    foreach(var (r,half) in new[]{(35500,9000),(100500,9000),(109000,8000),(135000,8000),
                        (41500,17500),(186500,17500),(153000,12000),(185000,12000)})
                    foreach(int n in new[]{spine-half,spine+half})
                    {
                        var p=Point(r,n);
                        Require(m.Blocked(p.X,p.Y),$"{m.Code} ordinary path enters rated plot at {r},{n}");
                    }
                    // Test navigation with one lane physically occluded by a
                    // parked line, then both. Closed spans rule out a detour
                    // through the other bank. No assumed centreline shortcut.
                    var from=m.ExitAt(Yard(seat),0);
                    var to=Point(114000,spine-22500);
                    Require(!m.Blocked(from.X,from.Y) && !m.Blocked(to.X,to.Y),"Service approach buried");
                    var both=new List<(int L,int T,int R,int B)>();
                    foreach(int open in new[]{98000,183000})
                    {
                        int other=open==98000?183000:98000;
                        var here=Point(open,88000);
                        var stop=Point(other,88000);
                        var bar=(L:stop.X-9500,T:stop.Y-500,R:stop.X+9500,B:stop.Y+500);
                        both.Add(bar);
                        foreach(int sign in new[]{-1,1})
                        {
                            int edge=here.X+sign*9000;
                            Require(!closed.Blocked(edge,here.Y) && closed.Blocked(edge+sign,here.Y),
                                "Road edge and impassable bank disagreed by a millimetre");
                        }
                        for(int n=67000;n<=109000;n+=1000)
                        {
                            var p=Point(open,n);
                            int a=m.Grade(p.X,MinY);
                            double expected=a+(3250-a)*(n-67000)/42000.0;
                            float z=(m.MainY-p.Y)*.001f;
                            float groundHeight=RidgeMap.NorthShelf(m.Station,(p.X-OriginX)*.001f,z);
                            Require(!closed.Blocked(p.X,p.Y) && Math.Abs(expected-m.Grade(p.X,p.Y))<=.51 &&
                                Math.Abs(1000*groundHeight-m.Grade(p.X,p.Y))<=1.1,"Disconnected or mismatched feeder grade");
                        }
                        foreach(bool back in new[]{false,true})
                        {
                            var a=back?to:from;
                            var b=back?from:to;
                            var route=closed.Route(a.X,a.Y,b.X,b.Y,new List<(int,int,int,int)>{bar}) ??
                                throw new Exception($"{m.Code} bank {seat} cannot use {open} from {a} to {b}");
                            bool used=false;
                            foreach(var p in route)
                            {
                                Require(closed.Clear(a.X,a.Y,p.X,p.Y) &&
                                    Battlefield.Clear(new[]{bar},a.X,a.Y,p.X,p.Y),"Route crossed blockade or wall");
                                if((a.Y<here.Y)!=(p.Y<here.Y))
                                {
                                    double x=a.X+(p.X-a.X)*(double)(here.Y-a.Y)/(p.Y-a.Y);
                                    Require(Math.Abs(x-here.X)<=9000,"Route took a path outside the remaining gate");
                                    used=true;
                                }
                                a=p;
                            }
                            Require(used && a==b,"Alternate ended away from the service lane");
                            alternatives++;
                        }
                    }
                    Require(closed.Route(from.X,from.Y,to.X,to.Y,both)==null,"Both feeders closed but a route remained");
                    var far=Point(114000,149000);
                    Require(closed.Route(far.X,far.Y,2*OriginX-far.X,far.Y)==null,"Extension bypassed the river");
                    // Same serialized opening when only the remote home changes.
                    byte[]? frame=null;
                    foreach(int other in new[]{0,1,2})
                    {
                        int assignment=seat==0?3*other:other;
                        var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,null,false,m,assignment, freePlacement:false);
                        var v=d.View(seat);
                        var packet=SeatPacket(v);
                        Require(v.HomeFor(1-v.Seat)<0 && v.Layout.Blueprint()==m.Blueprint() &&
                            (frame==null || frame.SequenceEqual(packet)),"Hidden selection altered public survey or opening");
                        frame=packet;
                        packets++;
                    }
                }
            }
            Require(spines.Count>1,"All generated works lanes were identical");
            Console.WriteLine($"Reach geometry: {spines.Count} offsets, {alternatives} alternate routes, {packets} seat packets");
        }
    }
}
