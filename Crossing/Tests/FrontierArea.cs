#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // ObserverRoutes counted unblocked 2 m cells. A cell can be isolated.
        // Use Core's real blocked points AND swept segments to count the
        // component connected to a home exit. This is a horizontal estimate.
        internal static void FrontierArea()
        {
            var cfg=RidgeConfig.Default;
            foreach(int seed in new[]{68231,615,972,25619})
            foreach(bool compact in new[]{false,true})
            {
                var basis=RidgeMap.Generate(seed,compact);
                var stock=new int[4];
                for(int i=-1;i<4;i++)
                {
                    var m=i<0 ? basis : basis.WithFrontier(i>=2,(i&1)!=0);
                    Require(m.OriginalShelf().Code==basis.Code,"Different base survey");
                    var ids=Enumerable.Range(0,m.SiteTotal).Where(id=>m.Active(cfg,id) &&
                        (m.Site(id).Type!=0 || id==HomeNode(Candidate(m.Site(id).Seat,0)))).ToArray();
                    for(int k=0;k<4;k++)
                    {
                        var total=ids.Where(id=>m.Site(id).Seat==k/2 && IsRare(m.Site(id).Type)==(k%2!=0))
                            .Sum(id=>m.Deposit(cfg,id));
                        if(i<0) stock[k]=total;
                        Require(total==stock[k],"Resource split changed starting supply");
                    }
                    const int step=2000;
                    int width=2*m.Margin/step, height=(m.Bottom-m.Top)/step;
                    int X(int col)=>OriginX-m.Margin+step/2+step*col;
                    int Y(int row)=>m.Bottom-step/2-step*row;
                    var grid=new byte[width*height];
                    int open=0, north=0, close=0;
                    for(int cell=0;cell<grid.Length;cell++)
                        if(!m.Blocked(X(cell%width),Y(cell/width))) {grid[cell]=1;open++;}
                    int Link((int X,int Y) p, byte state)
                    {
                        int col=(p.X-X(0)+step/2)/step,row=(Y(0)-p.Y+step/2)/step;
                        for(int a=Math.Max(0,col-2);a<=Math.Min(width-1,col+2);a++)
                        for(int b=Math.Max(0,row-2);b<=Math.Min(height-1,row+2);b++)
                            if(grid[b*width+a]==state && m.Clear(p.X,p.Y,X(a),Y(b)))return b*width+a;
                        return -1;
                    }
                    int start=Link(m.ExitAt(Candidate(0,0),0),1);
                    Require(start>=0,"Home outside the measured component");
                    var q=new Queue<int>();
                    q.Enqueue(start);grid[start]=2;
                    long radius=cfg.Sight(Hull.Scout);
                    while(q.Count>0)
                    {
                        int cell=q.Dequeue(),c=cell%width,r=cell/width,x=X(c),y=Y(r);
                        if(y<MinY)north++;
                        foreach(int id in ids)
                        {
                            var site=m.Site(id);
                            long dx=x-site.X,dy=y-site.Y;
                            if(dx*dx+dy*dy<=radius*radius) { close++; break; }
                        }
                        void Visit(int a,int b)
                        {
                            if((uint)a>=width || (uint)b>=height)return;
                            int j=b*width+a;
                            if(grid[j]!=1 || !m.Clear(x,y,X(a),Y(b)))return;
                            grid[j]=2;q.Enqueue(j);
                        }
                        Visit(c-1,r); Visit(c+1,r); Visit(c,r-1); Visit(c,r+1);
                    }
                    int connected=grid.Count(z=>z==2);
                    int pickup=ids.Count(id=>Link(m.PickupAt(id,0),2)>=0);
                    Console.WriteLine($"AREA seed={seed} compact={(compact?1:0)} profile={i} board={m.Code} base={basis.Code} total={4*open} connected={4*connected} north={4*north} nearby={4*close} radius={radius} sites={ids.Length} pickup={pickup} stock={string.Join("/",stock)}");
                    Require(Link(m.ExitAt(Candidate(1,0),0),2)>=0 && pickup==ids.Length,"Home or loading berth disconnected");
                }
            }
            Console.WriteLine("PASS Frontier area 8 matched blocks times 5 profiles, both home exits and loading berths, per-bank stock");
        }
    }
}
