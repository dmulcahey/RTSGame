#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Plant = System.ValueTuple<string,UnityEngine.Matrix4x4>;

namespace Crossing.Editor
{
    public sealed class ValleyVergeTests
    {
        // Test the contract in survey millimetres, independently of the generator's loop bounds.
        private const int Border=4200, Span=8*Border;

        private static void CheckRoot(RidgeMap map,int bank,int column,int row,float x,float y,float z)
        {
            int px=(int)Math.Round(x*1000d), pz=(int)Math.Round(z*1000d);
            int r=bank==0 ? -px : px, n=pz+map.Station;
            int r0=map.NearEdge+column*Span, n0=RidgeLayout.SouthY-map.Bottom+row*Span;
            int r1=Math.Min(r0+Span,map.LandMargin), n1=Math.Min(n0+Span,map.NorthEnd+RidgeCoast.Slope);
            if (r<r0+Border || r>=r1-Border || n<n0+Border || n>=n1-Border)
                throw new InvalidOperationException($"Bank {bank} tile ({column},{row}) root ({r},{n}) crossed the fixed border.");

            // The metre scale and the product each round to binary32. Compare the stored
            // translation in mm, allowing both roundings but no change of survey grade.
            const double u=1.0/(1<<24);
            int expected=map.Grade(RidgeLayout.OriginX+px,map.MainY-pz)-26;
            double actual=y*1000d;
            if (Math.Round(actual)!=expected || Math.Abs(actual-expected)>Math.Abs(expected)*(2*u+u*u))
                throw new InvalidOperationException($"Root ({px},{pz}) expected {expected} mm, found {actual:R} mm.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SeededPatchRespectsGradeAndBorders()
        {
            foreach (bool compact in new[] { false,true })
            {
                var map=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithCoast().WithBights()
                    .AtScale().WithSites(Array.Empty<RidgeSite>());
                // Open public mask at two texels per metre. Isolate root placement from paving
                // and use the generator's own soil fallback. No scene, player or camera is needed.
                const int width=1024, south=128;
                var roads=new byte[width*width];
                Array.Fill(roads,byte.MaxValue);
                List<Plant> Draw(int seed,int col=2,int row=5,int bank=0)
                {
                    var plants=ValleyTerrain.Verges(map,roads,width,south,default,(bank,col,row,seed)).Plants
                        ?? new List<Plant>();
                    foreach (var (_,pose) in plants)
                        CheckRoot(map,bank,col,row,pose.m03,pose.m13,pose.m23);
                    return plants;
                }

                var original=Draw(0);
                var adjacent=Draw(0,3);
                var changed=Draw(714239);
                (float,float) Position(Plant p) => (p.Item2.m03,p.Item2.m23);
                if (original.Count==0 || adjacent.Count==0 ||
                    !changed.Select(Position).Except(original.Select(Position)).Any())
                    throw new InvalidOperationException($"No distinct interior planting on width {map.Width}.");
                if (!adjacent.SequenceEqual(Draw(0,3)) || !original.SequenceEqual(Draw(0)) ||
                    !changed.SequenceEqual(Draw(714239)))
                    throw new InvalidOperationException($"Seed changed a neighbor or failed to repeat on width {map.Width}.");

                // Clip each partial tile to the map before reserving its outer border.
                int lastColumn=(map.LandMargin-map.NearEdge-1)/Span;
                int lastRow=(map.NorthEnd+RidgeCoast.Slope-RidgeLayout.SouthY+map.Bottom-1)/Span;
                int edgeRoots=0;
                for (int bank=0;bank<RidgeMap.Players;bank++)
                {
                    edgeRoots+=Draw(714239,lastColumn,1,bank).Count;
                    edgeRoots+=Draw(714239,2,lastRow,bank).Count;
                }
                if (edgeRoots==0) throw new InvalidOperationException($"No edge roots on width {map.Width}.");
                Array.Clear(roads,0,roads.Length);
                if (Draw(714239).Count!=0) throw new InvalidOperationException("Planting crossed a reserved road.");
            }
        }
    }
}
