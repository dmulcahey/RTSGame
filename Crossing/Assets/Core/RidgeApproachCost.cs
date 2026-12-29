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

        // Search the whole connected district, with distinct suggested
        // homelands selected by geographical room rather than road cost.
        private bool PlaceStarts(Func<int,int,int,int,bool> place)
        {
            for(int bank=0;bank<Banks;bank++)
            {
                int sign=BankSign(bank);
                int slot=0;
                var choices=new List<(long Distance,int X,int Y)>();
                var candidates=new List<(int X,int Y)>(MainlandSites(bank));
                while(slot<SurveyBasins)
                {
                    choices.Clear();
                    foreach(var (x,y) in candidates)
                    {
                        long depth=(x-OriginX)*sign;
                        if(depth<0) continue;
                        long clearance=depth*depth;
                        for(int i=0;i<slot;i++)
                        {
                            var p=Pad(Candidate(bank,i));
                            long dx=x-p.X,dy=y-p.Y;
                            clearance=Math.Min(clearance,dx*dx+dy*dy);
                        }
                        choices.Add((-clearance,x,y));
                    }
                    choices.Sort();
                    bool found=false;
                    foreach(var p in choices)
                        if(place(bank,slot,p.X,p.Y)){found=true;break;}
                    if(!found)break;
                    slot++;
                }
                if(slot<SurveyBasins)return false;
            }
            return true;
        }
    }
}
