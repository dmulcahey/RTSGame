#nullable enable
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A paused edit can replace the rules and both actors can disappear
        // during flight. Check the frozen terms against the catalogue, never
        // against today's attacker, target, crew or visibility.
        private static class GuardArchive
        {
            private static RidgeSetting Field(string key) => RidgeConfig.Setting(RidgeConfig.IndexOf(key));
            internal static readonly int MaxDamage=Boost(
                RidgeConfig.Scale(Field("Patrol.damage").Max,Field("damagePercent").Max),
                CrewInfo.TopRank*Field("veteranPercent").Max);
            internal static readonly RidgeSetting Heavy=Field("guardVsHeavy"), Building=Field("guardVsBuilding");

            internal static bool Captured(int damage,int value,in RidgeSetting rule)
            {
                // Counter settings are discrete. A min/max interval could
                // admit a value no legal launch can produce.
                for(int p=rule.Min;p<=rule.Max;p+=rule.Step)
                {
                    int result=RidgeImpactResult.Adjust(damage,p);
                    if(result>=value) return result==value;
                }
                return false;
            }
        }

        // EventState already verified a contiguous suffix ending at through.
        // A valid link may predate that suffix. If retained, it must point
        // to this exact gun and muzzle in this audience, never another cue.
        private static bool RetainedLaunch(BattleHistory history,long through,long link,in GuardRound round)
        {
            long back=through-link;
            if(back>=history.Count) return history.Count==0 || round.Tick<=history.Peek().Tick;
            var cue=history[history.Count-1-(int)back];
            var ray=round.Path.Ray;
            var pose=default(BattleEvent);
            pose.PointBore(round.AimX-ray.X,round.AimY-ray.Y,round.AimZ-ray.Z);
            return cue.BoreX==pose.BoreX && cue.BoreY==pose.BoreY && cue.BoreZ==pose.BoreZ &&
                cue.Serial==link && cue.Phase==RidgeEventPhase.Launch &&
                cue.Tick==round.Tick && cue.Source==round.Source &&
                cue.X==ray.X && cue.Y==ray.Y && cue.Z==ray.Z;
        }

        // Only the live prefix is authoritative. Preserve launch order within
        // a tick. Neither actor ID order nor the current roster can reconstruct
        // a departed gun's launch slot.
        private void FlightState(MatchStream io)
        {
            int count=io.Count(flights?.count??0,FlightLimit);
            // The clock alone cannot tell whether a truce is waiting on a
            // final impact. Check this before allocating the flight table.
            if(count==0)
            {
                MatchStream.Check(Winner!=RidgeOutcome.Playing || Participants.HasHostilePair(ActiveMask),
                    "Ongoing match has no hostile pair or outstanding shot.");
                if(io.Reading) flights=null;
                return;
            }
            MatchStream.Check(!deadPosition,"Match declared an impasse with outstanding shots.");
            var rows=io.Reading ? new GuardRound[count] : flights!.rounds;
            MatchStream.Check(count<=rows.Length,"Missing live rounds.");
            FlightLinks prior=default;
            HashSet<int>? guns=null;
            int previousTick=-1,first=0;
            for(int i=0;i<count;i++)
            {
                var round=io.Reading ? default : rows[i];
                io.Field(ref round.Tick); io.Field(ref round.Source); io.Field(ref round.Seat);
                io.Field(ref round.Fringe); io.Field(ref round.StationX); io.Field(ref round.StationY); io.Field(ref round.Reach);
                MatchStream.Check(round.Tick>=0 && round.Tick>=previousTick && round.Tick<=Tick &&
                    round.Source>0 && (uint)round.Seat<SeatCount &&
                    (round.Fringe==-1 || HasFeature(round.Fringe) && !RidgeFeature.Relay(round.Fringe)) &&
                    round.Reach>0 && round.Reach<=RidgeConfig.MaximumGuardReach,"Invalid launch station.");
                // Paired creator streams interleave. A transfer never
                // changes the stream and a departed gun is still valid.
                MatchStream.Check(round.Source<nextId[(round.Source-1)%nextId.Length] &&
                    (Find(round.Source) is not { } gun || gun.Kind==Hull.Patrol),
                    "Unissued or incompatible launch source.");
                if(round.Tick!=previousTick) { first=i; guns?.Clear(); }
                else
                {
                    guns??=new HashSet<int>();
                    if(guns.Count==0) guns.Add(rows[i-1].Source);
                    MatchStream.Check(guns.Add(round.Source),"Duplicate source in a launch tick.");
                }
                MatchStream.Check(i-first<RidgeCapacity.Walkers,"Too many launches in one tick.");
                previousTick=round.Tick;

                int speed=io.Number(round.Path.Speed);
                MatchStream.Check(speed==GuardSpeedMmPerSecond,"Changed projectile speed.");
                io.Field(ref round.FaceX); io.Field(ref round.FaceY);
                io.Field(ref round.AimX); io.Field(ref round.AimY); io.Field(ref round.AimZ);
                if(io.Reading)
                {
                    MatchStream.Check(FitGuard(layout,round,out var fitted),"Invalid Guard launch.");
                    round.Path=fitted;
                }
                MatchStream.Check(Tick-round.Tick<round.Path.Steps,"Expired round.");

                var launch=round.Launch;
                MatchStream.Check(io.Byte((byte)launch.Attacker)==(byte)Hull.Patrol,"Invalid launch attacker.");
                int damage=io.Number(launch.Damage),special=io.Number(launch.special),structure=io.Number(launch.structure);
                MatchStream.Check(damage>0 && damage<=GuardArchive.MaxDamage &&
                    GuardArchive.Captured(damage,special,GuardArchive.Heavy) &&
                    GuardArchive.Captured(damage,structure,GuardArchive.Building),"Invalid launch damage.");
                round.Launch=new RidgeLaunchContext(Hull.Patrol,damage,special,structure);

                // The source may be lost or an old launch cue may have expired.
                // A zero link stays absent. Never infer it from current sight.
                long full=EventCursor(io,round.Links.All);
                if(full!=0)
                {
                    MatchStream.Check(audience!=null && full>prior.All && full<=audienceSerial &&
                        RetainedLaunch(audience[0],audienceSerial,full,round),"Invalid Full launch link.");
                    prior.All=full;
                }
                round.Links.All=full;
                for(int seat=0;seat<SeatCount;seat++)
                {
                    long link=EventCursor(io,round.Links.Get(seat));
                    if(link!=0)
                    {
                        long through=shotSerial[seat];
                        MatchStream.Check(link>prior.Get(seat) && link>retiredEffects[seat] && link<=through &&
                            RetainedLaunch(recentShots[seat],through,link,round) &&
                            (audience==null || RetainedLaunch(audience[seat+1],through,link,round)),
                            "Invalid private launch link.");
                        prior.Set(seat,link);
                    }
                    round.Links.Set(seat,link);
                }
                for(int seat=SeatCount;seat<RidgeCapacity.Participants;seat++)
                    MatchStream.Check(round.Links.Get(seat)==0,"Launch link outside the roster.");
                if(io.Reading) rows[i]=round;
            }
            if(io.Reading) flights=new FlightLedger { rounds=rows,count=count };
        }
    }
}
