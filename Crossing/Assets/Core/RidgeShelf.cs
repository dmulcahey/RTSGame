#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Public survey metres to authoritative millimetres. No private home,
    // faction or machinery state participates in constructing this geometry.
    public sealed partial class RidgeMap
    {
        internal const int ShelfVariants=5;
        public const int ShelfNear=32000,ShelfFar=196000,ShelfEntry=109000,ShelfEnd=237000,OldNorth=SouthY-MinY;
        public const int InnerGate=98000,OuterGate=183000,GateHalf=9000,ShelfRise=3250;
        public const int BayInner=59000,BayOuter=169000,BayWidth=44000,RingDiameter=35000,
            FoldedDiameter=26000, SpinalWidth=34000, Street=149000,StreetWidth=18000;
        private const int CivicCentre=68000,DepotCentre=122000;
        public const int CivicWidth=65000,CivicDepth=18000,DepotWidth=26000,DepotDepth=16000,
            PlantWidth=32000,PlantDepth=24000;
        public const int SurveyMinY=SouthY-ShelfEnd;
        public bool Extended=>plan[Extension]!=0;
        public int ShelfTop=>Extended?SouthY-NorthEnd:MinY;
        public int Top=>Coastal ? ShelfTop-RidgeCoast.Reach : ShelfTop;
        public int Bottom=>MaxY;
        public int Height=>(Bottom-Top)/1000;
        public int Spine=>200000+(ShelfShape-3)*500;
        public (int X,int Y) SurveyPoint(int seat,int radialMm,int northMm)=>At(seat,radialMm,northMm);
        public (int X,int Y) Campus(int seat,int index)
        {
            if(!Extended) throw new InvalidOperationException("This survey has no industrial terrace.");
            return At(seat,index switch {
                0=>BayOuter,1=>BayInner,2=>CivicCentre,3=>DepotCentre,4=>BayOuter,
                _=>throw new ArgumentOutOfRangeException(nameof(index))},Spine);
        }
        public static float NorthShelf(int station,float worldX,float worldZ)
        {
            float blend=Math.Clamp((worldZ*1000f+station-OldNorth)/(ShelfEntry-OldNorth),0,1);
            return Level(worldX)*(1-blend)+ShelfRise*.001f*blend;
        }
        public int Grade(int x,int y)
        {
            if(Coastal && (y<=ShelfTop || OnReturn(x))) return Coast!.Grade(x,y);
            return InlandGrade(x,y);
        }
        private bool OnReturn(int x)=>Flanks && (x<OriginX-LandMargin || x>OriginX+LandMargin);
        // Two eroded benches continue the southern contours north of
        // the gates. The mouth, bridge seats and landings stay level.
        private static int Bench(int r) => ShelfRise
            +Math.Clamp(r-50000,0,32000)*1440/32000
            +Math.Clamp(r-126000,0,42000)*1810/42000;

        public float Terrace(float x,float z)
        {
            if (!Flanks && !Relief) return NorthShelf(Station,x,z);
            return InlandGrade(OriginX+(int)Math.Round(x*1000f),MainY-(int)Math.Round(z*1000f))*.001f;
        }

        internal int InlandGrade(int x,int y) => Relief ? ReliefSurface.Sample(x,y) : InlandGrade(x,y,Extended,Flanks);

        internal static int InlandGrade(int x,int y,bool extended,bool flanks)
        {
            if(!extended || y>=MinY) return RidgeTactics.Ground(x);
            int n=SouthY-y;
            int terrace=flanks ? Bench(Math.Abs(x-OriginX)) : ShelfRise;
            if(n>=ShelfEntry) return terrace;
            int ground=RidgeTactics.Ground(x);
            return ((ShelfEntry-n)*ground+(n-OldNorth)*terrace+(ShelfEntry-OldNorth)/2)/(ShelfEntry-OldNorth);
        }
        // Both ends must work from each district without using the other gate.
        private bool NorthernRoutes()
        {
            for(int seat=0;seat<Banks;seat++)
            {
                var yard=ExitAt(Yard(seat),0);
                for(int i=0;i<2;i++)
                {
                    int gate=GateRadius(i);
                    var foot=At(seat,gate,OldNorth);
                    var work=At(seat,gate,Spine-RingDiameter/2-5000);
                    if(!Clear(foot.X,foot.Y,work.X,work.Y) || Blocked(foot.X,foot.Y) ||
                        Route(yard.X,yard.Y,foot.X,foot.Y)==null) return false;
                }
            }
            return true;
        }
        private void AddNorthernLimits(List<(int,int,int,int)> list)
        {
            // Closed rectangles, with a corner outside each endpoint for the
            // existing visibility graph. Never let the tips bypass the river.
            for(int seat=0;seat<Banks;seat++)
            {
                void Wall(int a,int b,int low,int high)
                {
                    var p=At(seat,a,low);var q=At(seat,b,high);
                    list.Add((Math.Min(p.X,q.X),q.Y,Math.Max(p.X,q.X),p.Y));
                }
                // The high terrace reaches the real water line. RiverWalls
                // controls walking over water independently of sight.
                if(Wilds && !FreeBanks)
                {
                    Wall(0,NearEdge-1,ShelfEntry,SouthY-NorthLip.Max-1);
                    Wall(0,NearEdge-1,SouthY-NorthLip.Min+1,NorthEnd);
                }
                else if (!FreeBanks) Wall(0,NearEdge-1,ShelfEntry,NorthEnd);
                if(!Flanks) Wall(FarEdge+1,LandMargin,ShelfEntry,NorthEnd);
                Wall(0,GateRadius(0)-GateHalf-1,OldNorth+1,ShelfEntry-1);
                Wall(GateRadius(0)+GateHalf+1,GateRadius(1)-GateHalf-1,OldNorth+1,ShelfEntry-1);
                Wall(GateRadius(1)+GateHalf+1,LandMargin,OldNorth+1,ShelfEntry-1);
            }
            Coast?.AddRocks(list);
        }
    }
}
