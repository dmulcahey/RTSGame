#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class RidgeMap
    {
        private static double Length(int x,int y,int tx,int ty)
        {
            long dx=tx-x,dy=ty-y;
            return Math.Sqrt(dx*dx+dy*dy);
        }

        private readonly struct HomeGround
        {
            internal readonly int Component,X,Y,Reach;
            internal HomeGround(int id,int x,int y,int reach) =>
                (Component,X,Y,Reach)=(id,x,y,reach);
        }

        // One candidate pool for everyone. Use connected working room to
        // bound the number of proposals. Each further site competes on
        // distance to actual prior sites, with no left/right assignment.
        private IEnumerable<int[]> PlaceStarts(Func<int,int,int,int,bool> place)
        {
            var ground=new List<HomeGround>();
            long sx=0,sy=0;
            int room=0;
            foreach(var region in access.Regions())
            {
                if(region.Area<=0)continue;
                foreach(var p in access.Sites(region.Id))
                {
                    ground.Add(new HomeGround(region.Id,p.X,p.Y,region.Reach));
                    sx+=p.X;sy+=p.Y;
                }
                room=checked(room+region.Reach);
            }
            if(ground.Count==0)yield break;
            int min=AutomaticDistricts ? RidgeCapacity.PairedSeats : Districts;
            int goal=AutomaticDistricts ?
                Math.Clamp(room/Math.Max(1,2*RidgeHomestead.Radius),min,MaxHomelands) : min;
            var choices=new List<(long Score,int Tie,int Index)>(ground.Count);
            long cx=sx/ground.Count,cy=sy/ground.Count;
            int width=RidgeHomestead.Radius*2;
            // Deterministic retries rotate the first physical anchor. They
            // leave drainage, forest and engineering exactly as surveyed.
            for(int trial=0;trial<4;trial++)
            {
                ClearStarts();
                if(trial>0)
                {
                    var origin=ground[WildIndex(0x3ea044+trial,ground.Count)];
                    cx=origin.X;cy=origin.Y;
                }
                var nearest=new long[ground.Count];
                for(int k=0;k<ground.Count;k++)
                {
                    long dx=ground[k].X-cx,dy=ground[k].Y-cy;
                    nearest[k]=dx*dx+dy*dy;
                }
                while(available<goal)
                {
                    choices.Clear();
                    for(int k=0;k<ground.Count;k++)
                    {
                        var candidate=ground[k];
                        if(available>0 && nearest[k]<=(long)width*width)continue;
                        long roomScore=Math.Min(nearest[k],(long)candidate.Reach*candidate.Reach);
                        int tie=WildIndex(unchecked(candidate.X*31+candidate.Y+trial),int.MaxValue);
                        choices.Add((-(nearest[k]+roomScore),tie,k));
                    }
                    choices.Sort();
                    bool found=false;
                    foreach(var choice in choices)
                    {
                        var p=ground[choice.Index];
                        if(!place(p.Component,available,p.X,p.Y))continue;
                        int pad=HomelandPad(available);
                        homeSites[available++]=pad;
                        access.Choose(pad,p.Component);
                        for(int k=0;k<ground.Count;k++)
                        {
                            long dx=(long)p.X-ground[k].X,dy=(long)p.Y-ground[k].Y;
                            long distance=dx*dx+dy*dy;
                            nearest[k]=available==1 ? distance : Math.Min(distance,nearest[k]);
                        }
                        found=true;
                        break;
                    }
                    if(!found)break;
                }
                if(available>=min)yield return Homelands.ToArray();
            }
        }
    }
}
