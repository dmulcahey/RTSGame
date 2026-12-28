#nullable enable
using System;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Public survey metres to authoritative millimetres. No private home,
    // faction or machinery state participates in constructing this geometry.
    public sealed partial class RidgeMap
    {
        internal const int ShelfVariants=5;
        public const int ShelfNear=32000,ShelfFar=196000,ShelfEntry=109000,OldNorth=SouthY-MinY;
        public const int InnerGate=98000,OuterGate=183000,GateHalf=9000,ShelfRise=3250;
        public const int BayInner=59000,BayOuter=169000,BayWidth=44000,RingDiameter=35000,
            FoldedDiameter=26000, SpinalWidth=34000, Street=149000,StreetWidth=18000;
        public const int CivicWidth=65000,CivicDepth=18000,DepotWidth=26000,DepotDepth=16000,
            PlantWidth=32000,PlantDepth=24000;
        public int ShelfTop=>SouthY-NorthEnd;
        public int Top=>ShelfTop-RidgeCoast.Reach;
        public int Bottom=>MaxY;
        public int Height=>(Bottom-Top)/1000;
        public int Spine=>200000+(ShelfShape-3)*500;
        public (int X,int Y) SurveyPoint(int seat,int radialMm,int northMm)=>At(seat,radialMm,northMm);
        // Find the public industrial sites on the completed survey. A seat's
        // live buildings, observations and cleared trees cannot move them.
        private const int CampusSites=4;
        public (int X,int Y) Campus(int seat,int index)
        {
            if((uint)seat>=Banks) throw new ArgumentOutOfRangeException(nameof(seat));
            if((uint)index>=CampusSites) throw new ArgumentOutOfRangeException(nameof(index));
            return Survey.access.Site(seat,index);
        }

        public bool SurveyedDrainage(int y)=>y>=ShelfTop && y<=MainY-DrainageStart;
        public int Grade(int x,int y)
        {
            // The head of the estuary has one bed shared by the sea and
            // river meshes.
            if(y==ShelfTop && Math.Abs(x-OriginX)<=RidgeCoast.MouthHalf) return Coast.Bed(x,y);
            if(y<=ShelfTop || OnReturn(x)) return Coast.Grade(x,y);
            return InlandGrade(x,y);
        }
        private bool OnReturn(int x)=>x<OriginX-LandMargin || x>OriginX+LandMargin;

        public float Terrace(float x,float z)=>
            ReliefSurface.TerraceSample(OriginX+(int)Math.Round(x*1000f),MainY-(int)Math.Round(z*1000f))*.001f;

        internal int InlandGrade(int x,int y)=>ReliefSurface.Sample(x,y);
    }
}
