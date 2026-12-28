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
        private const int Span=33600; // Seed-cell extent in survey millimetres.

        private static void CheckRoot(RidgeMap map,Plant plant)
        {
            var (key,pose)=plant;
            var root=(Vector3)pose.GetColumn(3);
            // Scree is sunk along the slope. Restore the bed, not a
            // vertical projection of the visible chip on a different cell.
            if (key=="BeachcombOre")
            {
                var axis=(Vector3)pose.GetColumn(1);
                root+=axis*.387f+axis.normalized*.02244f;
            }
            else root.y+=.044f;
            int x=RidgeLayout.OriginX+Mathf.RoundToInt(root.x*1000);
            int y=map.MainY-Mathf.RoundToInt(root.z*1000);
            int grade=map.Grade(x,y);
            if (!(pose.determinant>0) || Mathf.Abs(root.y*1000-grade)>.1f ||
                Mathf.Abs(x-RidgeLayout.OriginX)>=map.LandMargin || y<=map.ShelfTop || y>=map.Bottom ||
                grade<=RidgeCoast.Water+44 || map.RiverWet(x,y))
                throw new InvalidOperationException($"{map.Code} {key} misses dry ground at ({x},{y}), bed {root.y*1000:R} vs {grade}.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SeededPatchRespectsGradeAndBorders()
        {
            foreach (bool compact in new[] { false,true })
            {
                var map=RidgeMap.Generate(68231,compact).WithSites(Array.Empty<RidgeSite>());
                List<Plant> Draw(int seed,int col=2,int row=5,int bank=0)
                {
                    var plants=ValleyTerrain.Verges(map,default,(bank,col,row,seed)).Plants ?? new List<Plant>();
                    foreach (var plant in plants) CheckRoot(map,plant);
                    return plants;
                }
                void Reject(int bank,int col,int row)
                {
                    try { Draw(0,col,row,bank); }
                    catch (ArgumentOutOfRangeException error) when (error.ParamName=="patch") { return; }
                    throw new InvalidOperationException($"Accepted patch {bank}/{col}/{row}.");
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

                // A patch owns clump centres. Shoots can cross cell borders.
                int lastColumn=(map.LandMargin-RidgeMap.ReliefShoe-1)/Span;
                int lastRow=(map.NorthEnd-RidgeLayout.SouthY+map.Bottom-1)/Span;
                int edgeRoots=0;
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    edgeRoots+=Draw(714239,lastColumn,1,bank).Count;
                    edgeRoots+=Draw(714239,2,lastRow,bank).Count;
                }
                if (edgeRoots==0) throw new InvalidOperationException($"No edge roots on width {map.Width}.");
                Reject(0,lastColumn+1,0);
                Reject(0,0,lastRow+1);
                Reject(RidgeMap.Banks,0,0);
                Reject(0,-1,0);
                Reject(0,0,-1);
            }
        }
    }
}
