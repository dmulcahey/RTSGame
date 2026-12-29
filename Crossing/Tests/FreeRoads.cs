#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Occupancy belongs to a deployment. A seat's partial building
        // history must never repaint or disclose a different public survey.
        public static void TerrainOccupancy()
        {
            int count=0;
            foreach(int seed in new[]{615,68231,972,25619})
            foreach(bool compact in new[]{false,true})
            {
                var survey=RidgeMap.Generate(seed,compact);
                var ground=survey.ForDeployment();
                for(int seat=0;seat<RidgeMap.Banks;seat++)
                {
                    var tower=OpenSite(ground,seat);
                    int height=ground.Grade(tower.X,tower.Y);
                    var occupied=ground.WithSites(new[]{tower});
                    Require(occupied.Blocked(tower.X,tower.Y) && !ground.Blocked(tower.X,tower.Y) &&
                        occupied.SameSurvey(survey) && occupied.Blueprint()==survey.Blueprint() &&
                        occupied.Grade(tower.X,tower.Y)==height && occupied.Coast==ground.Coast &&
                        Enumerable.Range(0,survey.GroveCount).All(i=>survey.GroveBodies(seat,i)
                            .SequenceEqual(occupied.GroveBodies(seat,i))) &&
                        Enumerable.Range(0,survey.SiteTotal).All(i=>occupied.Site(i)==survey.Site(i)),
                        $"Local tower changed public terrain {survey.Code}, bank {seat}");
                    int cut=RidgeFeature.Grove(seat,0);
                    var cleared=occupied.WithClearings(1UL<<cut);
                    Require(cleared.Cleared(cut) && !cleared.Cleared(RidgeFeature.Grove(1-seat,0)) &&
                        !ground.Cleared(cut) && !survey.Cleared(cut) && cleared.SameSurvey(survey),
                        "Clearing escaped its bank or deployment");
                    count++;
                }
            }
            Console.WriteLine($"PASS {count} public terrain and occupancy controls on both banks");

            static RidgeSite OpenSite(RidgeMap ground,int seat)
            {
                var p=ground.Pad(ground.Homelands[seat]);
                for(int ring=0;ring<=RidgeLayout.HomeDepth/RidgeMap.ReliefPitch;ring++)
                for(int dx=-ring;dx<=ring;dx++)
                for(int dy=-ring;dy<=ring;dy++)
                {
                    if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                    int x=p.X+dx*RidgeMap.ReliefPitch,y=p.Y+dy*RidgeMap.ReliefPitch;
                    var site=RidgeSiting.Site(ground,809,seat,Hull.Tower,x,y);
                    if(!ground.Blocked(x,y) && ground.Fits(site)) return site;
                }
                throw new InvalidOperationException($"No open tower site near bank {seat} of {ground.Code}");
            }
        }
    }
}
