#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Sight is measured from the observer to the near face. Using
        // 10 m between pivots would overlap today's 12 m tower footprints.
        internal const int WatchFaceDistance=10000;
        private void StageWatchTowers()
        {
            var field=CurrentPassages;
            var size=Scale.Site(Hull.Tower);
            int span=WatchFaceDistance+size.HalfX;
            int right=RidgeLayout.OriginX+field.Margin-size.HalfX;
            for(int x=RidgeLayout.OriginX+RidgeLayout.Bank+size.HalfX;x+span<right;x+=size.HalfX)
            for(int y=field.Top+size.HalfY;y+size.HalfY<field.Bottom;y+=size.HalfY)
            {
                var a=new RidgeSite(0,0,Hull.Tower,x,y,scale:Scale);
                var b=new RidgeSite(0,1,Hull.Tower,x+span,y,scale:Scale);
                if(!field.Fits(a) || !field.Fits(b) || a.Overlaps(b) || !field.FireLine(x,y,b.X,y) ||
                    Math.Abs(field.Grade(x,y)-field.Grade(b.X,y))>=RidgeLayout.FirstRise) continue;
                RidgeAdd(0,Hull.Tower,(a.X,y)).Cooldown=3;
                RidgeAdd(1,Hull.Tower,(b.X,y)).Cooldown=3;
                return;
            }
            throw new InvalidOperationException("No supported tower pair with clear mutual fire");
        }

        internal static Duel LastWatchFixture(RidgeConfig weather,int tick,RidgeMap survey)
        {
            var d=NoForces(-1,true,null,true,survey);
            using var edit = new Scenario.Edit(d);
            d.Config=weather;
            d.Tick=tick;
            return d;
        }
    }

    public static partial class DuelChecks
    {
        internal sealed record LastWatchInputs(bool Clear,int Dawn,int FirstTower,int SecondTower);

        private static RidgeConfig LastWatchRules(bool clear) =>
            Preset((GridField("weatherTicks"),clear?0:300),(GridField("nightSight"),50));

        internal static (Duel Game,LastWatchInputs Inputs) AuthorLastWatch(bool clear)
        {
            int dawn=3*LastWatchRules(false).WeatherTicks;
            var survey=Scenario.Situation.Proposals(RidgeMap.Reference);
            var d=Duel.LastWatchFixture(LastWatchRules(clear),dawn-6,survey);
            return (d,new LastWatchInputs(clear,dawn,Own(d,0,Hull.Tower).Id,Own(d,1,Hull.Tower).Id));
        }

        internal static bool AtLastWatchCut(Duel d,LastWatchInputs inputs,bool clear)
        {
            if(inputs.Clear!=clear || d.SourceSeed!=0 || inputs.Dawn!=3*LastWatchRules(false).WeatherTicks || d.Tick!=inputs.Dawn-6 ||
                !d.Config.Equals(LastWatchRules(clear)) || !d.AllActiveSeatsReady || !d.StagedSource ||
                d.Paused || d.Winner!=RidgeOutcome.Playing || d.Solo) return false;
            var west=d.View(0);
            var east=d.View(1);
            return west.EventSerial==0 && east.EventSerial==0 &&
                west.ReportedContact(inputs.FirstTower) is { Kind:Hull.Tower,Seat:0 } &&
                east.ReportedContact(inputs.SecondTower) is { Kind:Hull.Tower,Seat:1 } &&
                west.Units.Count(c=>c.Seat==0)==2 && east.Units.Count(c=>c.Seat==1)==2;
        }

        internal static void LastWatch()
        {
            const string dawnLeaf="LastWatch/dawn",clearLeaf="LastWatch/clear";
            var (d,night)=Scenario.Situation.Load<LastWatchInputs>("ending-last-watch-dawn",startGameplay:false);
            Require(AtLastWatchCut(d,night,false),"Changed night watch start");
            var cfg=d.Config;
            int dawn=night.Dawn;
            int radius=cfg.Sight(Hull.Tower),face=Duel.WatchFaceDistance;
            Require(cfg.Fog && cfg.Range(Hull.Tower)>=face &&
                RidgeTactics.Ambient(cfg,dawn-1,radius)<face && RidgeTactics.Ambient(cfg,dawn,radius)>=face,
                "Watch needs an in-range target beyond current night vision");
            using (Scenario.TimedGameplay(d,dawnLeaf))
            {
                while(d.Tick<dawn-1)
                {
                    d.Step();
                    Require(d.Winner<0 && d.AllActiveSeatsReady,"Temporary darkness forced a dead-position draw");
                    for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                    {
                        var v=ShelterPacket(d,seat);
                        Require(!v.DeadPosition && v.Units.All(c=>c.Seat==seat) && v.EventSerial==0,
                            "Potential future fire revealed the other post, fired early or forced a draw");
                    }
                }
                d.Step();
                for(int seat=0;seat<RidgeCapacity.PairedSeats;seat++)
                {
                    var v=ShelterPacket(d,seat);
                    Require(v.Tick==dawn && v.Winner<0 && !v.DeadPosition &&
                        v.Units.Any(c=>c.Seat!=seat && c.Kind==Hull.Tower) &&
                        v.Events.Length==2 && v.Events.All(e=>e.Tick==dawn && e.Source>0 && e.Damage>0),
                        "Dawn did not immediately restore valid mutual fire");
                }
                ObserveEnding(dawnLeaf,d.View(0));
                Console.WriteLine($"PASS Ending {dawnLeaf}");
            }
            var (dry,clear)=Scenario.Situation.Load<LastWatchInputs>("ending-last-watch-clear",startGameplay:false,
                openingTerrain:d.CheckpointTerrain.DepositGround());
            Require(AtLastWatchCut(dry,clear,true),"Changed clear watch start");
            using (Scenario.TimedGameplay(dry,clearLeaf))
            {
                Advance(dry,3);
                Require(dry.View(0).EventSerial==2 && dry.Winner<0,"Disabled cycle kept night sight");
                ObserveEnding(clearLeaf,dry.View(0));
                Console.WriteLine($"PASS Ending {clearLeaf}");
            }
            Console.WriteLine("PASS darkness alone cannot force a draw, both guns wait for sight, both fire at dawn, clear preset ignores cycle");
        }
    }
}
