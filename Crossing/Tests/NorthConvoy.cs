#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage an engineer, loaded carrier and escort on the first shore.
        // Everything after staging goes through ordinary player commands.
        public static void NorthConvoy()
        {
            foreach (bool compact in new[] { false, true })
            foreach (int seat in new[] { 0, 1 })
            {
                var m = RidgeMap.Generate(68231, compact);
                var cfg = RiverSettings();
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, false, m, freePlacement:false);
                Require(d.Apply(0, Ready) && d.Apply(1, Ready), "North readiness");
                const int link = RidgeMap.NorthSite;
                int sign = seat == 0 ? -1 : 1;
                // Preserve the full 40 m run at every tested landing. A
                // supported deck does not imply symmetric dry approaches.
                const int run=40000;
                (int From,int To,int Y) SurveyLane(int slot)
                {
                    var band=m.BridgeBand(slot);
                    // Include the exact edge and sample below terrain pitch.
                    int step=RidgeMap.ReliefPitch/8;
                    for(int at=band.Min;at<=band.Max;at+=step)
                    {
                        if(!m.CanBridge(slot,at)) continue;
                        int stand=RidgeBridgePermit.StandX(m,slot,seat,Hull.Worker);
                        if(!d.OpenProjectStand(Hull.Worker,stand,at)) continue;
                        // The as-built deck trims ramp vegetation. Preview the
                        // footing on an immutable copy, never open a live span.
                        var deck=m.WithGround(m.OpenMask|(1<<slot),slot,at,m.ClearedMask);
                        for(int offset=0;offset<run/2-Bank;offset+=step)
                        foreach(int direction in new[]{1,-1})
                        {
                            int from=OriginX+sign*(run/2+direction*offset);
                            int to=from-sign*run;
                            bool Dry(Hull role)=>RidgeConvoy.Clear(deck,role,from,at,to,at);
                            if(!Dry(Hull.Worker) || !Dry(Hull.Patrol)) continue;
                            if(slot==link && (!d.OpenProjectStand(Hull.Worker,from,at) ||
                                !d.OpenProjectStand(Hull.Patrol,from+sign*2800,at))) continue;
                            return (from,to,at);
                        }
                    }
                    throw new InvalidOperationException($"No 40 m lane on {m.Code}, slot {slot}, seat {seat}");
                }
                var (here,there,y)=SurveyLane(link);
                int dy = y - m.SpanY(link);
                int engineer = d.SpanFixture(seat, Hull.Worker, link, m.Approach(link, seat).X - OriginX, dy);
                int worker = d.SpanFixture(seat, Hull.Worker, link, here - OriginX, dy, true);
                int guard = d.SpanFixture(seat, Hull.Patrol, link, here-OriginX+sign*2800, dy);
                var side = d.View(seat).Own;
                int stock = d.View(seat).Stock, cost = cfg.BridgePrice(side, true);
                Require(!m.Clear(here, y, there, y) && !m.RiverWet(here,y) &&
                    !m.RiverWet(there,y) && m.RiverWet(OriginX,y) && m.CanBridge(link, y) &&
                    m.CanBridge(link, m.MainY - RidgeMap.NorthReach + RidgeMap.BridgeHalfWidth) && m.CanBridge(link, m.BypassY - 2*RidgeMap.BridgeHalfWidth) &&
                    !m.CanBridge(link, m.MainY - RidgeMap.NorthReach + RidgeMap.BridgeHalfWidth-1) && !m.CanBridge(link, m.BypassY - 2*RidgeMap.BridgeHalfWidth+1),
                    "Upper shore boundaries or datum");
                // Keep every other route available. Neither path choice nor
                // handoff may silently snap this order to a southern opening.
                var lower=SurveyLane(RidgeMap.SouthSite);
                var field=SurveyLane(2);
                int south=lower.Y, middle=field.Y;
                int second=d.SpanFixture(seat,Hull.Worker,RidgeMap.SouthSite,sign*RidgeMap.ApproachOffset,south-m.SpanY(RidgeMap.SouthSite));
                int third=d.SpanFixture(seat,Hull.Worker,2,sign*RidgeMap.ApproachOffset,middle-m.SpanY(2));
                Order(d, seat, Maneuver.SiteBridge, second, RidgeMap.SouthSite, south);
                Order(d, seat, Maneuver.SiteBridge, third, 2, middle);
                Order(d, seat, Maneuver.SiteBridge, engineer, link, y);
                Advance(d, cfg.BridgeTicks(side, true));
                var state = ShelterPacket(d, seat);
                Require(state.Stock == stock - 3*cost && state.Layout.OpenMask==31 && state.Layout.Open(link) &&
                    state.Layout.SpanY(link) == y && state.Layout.Clear(here, y, there, y) &&
                    state.Layout.Clear(lower.From, south, lower.To, south) && state.Layout.Clear(field.From, middle, field.To, middle) &&
                    !d.Apply(seat, new Directive(Maneuver.SiteBridge, engineer, link, m.MainY + 15000)),
                    "Five crossings must preserve the selected alignment");
                var rest = new[]{(OriginX + sign * 16000,y+5000),(OriginX + sign * 16000,y-5000)}
                    .First(p=>d.OpenForStage(engineer,p.Item1,p.Item2));
                March(d, seat, engineer, rest);
                Until(d, Duel.Rate * 20, () => At(Actor(d, seat, engineer), rest), "Engineer could not clear landing");
                Order(d, seat, Maneuver.Escort, guard, worker);
                March(d, seat, worker, (there, y));
                int speed = cfg.Speed(Hull.Worker, side);
                int budget = Duel.Rate * (run / speed + 12), maxGap = 0;
                int clearance=m.Scale.Gap(Hull.Worker,Hull.Patrol);
                int courierTick = -1, escortTick = -1;
                while (budget-- > 0)
                {
                    d.Step();
                    var s = d.CrewStepSample(worker, guard);
                    long dx = s.X - s.GX, dy2 = s.Y - s.GY;
                    int gap = (int)Math.Ceiling(Math.Sqrt(dx * dx + dy2 * dy2));
                    maxGap = Math.Max(maxGap, gap);
                    Require(s.Cargo == 7 && s.Stock == stock - 3*cost && s.Escort == worker &&
                        s.Free && s.InSight && dx*dx+dy2*dy2 >= (long)clearance*clearance && gap <= cfg.EscortGap + speed / 5 + 2,
                        $"Upper crossing lost formation or stock at {d.Tick}, {s}, gap {gap}");
                    if (Math.Abs(s.X - OriginX) <= RidgeMap.ThirdHalf)
                    {
                        Require(Math.Abs(s.Y - y) <= LaneHalfWidth, "Carrier outside deck");
                        if (courierTick < 0 && (s.X - OriginX) * sign <= 0) courierTick = d.Tick;
                    }
                    if (Math.Abs(s.GX - OriginX) <= RidgeMap.ThirdHalf)
                    {
                        Require(Math.Abs(s.GY - y) <= LaneHalfWidth, "Escort outside deck");
                        if (escortTick < 0 && (s.GX - OriginX) * sign <= 0) escortTick = d.Tick;
                    }
                    if (s.X != there || s.Y != y || (s.GX - OriginX) * sign >= -Bank) continue;
                    break;
                }
                Require(courierTick > 0 && escortTick > 0 && budget >= 0, "Both crew must traverse the northern deck");
                Console.WriteLine($"PASS northern convoy compact={compact} seat={seat} height={m.DeckHeight(y)} y={y} carrier={courierTick} guard={escortTick} cargo=7 maxGap={maxGap} openMask=31 paid={3*cost}");
            }
        }
    }
}
