#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Check the actual linear segment between consecutive visible poses.
        // A legal gap at either endpoint can conceal a crossing between ticks.
        private static void CheckSweep(Contact previousA, Contact previousB, Contact a, Contact b, int tick)
        {
            double x = previousA.X - previousB.X, y = previousA.Y - previousB.Y;
            double dx = (a.X - b.X) - x, dy = (a.Y - b.Y) - y;
            double length2 = dx * dx + dy * dy;
            double t = length2 == 0 ? 0 : Math.Clamp(-(x * dx + y * dy) / length2, 0, 1);
            x += t * dx;
            y += t * dy;
            int gap = Separation(a, b);
            if (x * x + y * y < gap * gap)
                throw new InvalidOperationException($"Ridge tick {tick} {a.Kind}/{b.Kind} swept gap " +
                    $"{Math.Sqrt(x * x + y * y):F2} mm below {gap} from " +
                    $"({previousA.X},{previousA.Y})/({previousB.X},{previousB.Y}) to ({a.X},{a.Y})/({b.X},{b.Y})");
        }

        private static void RidgeExtremes()
        {
            // Maximum global multipliers and matching raw role maxima.
            var config = Preset((1, RidgeEconomy.RareCost(Hull.Heavy)), (GridField("heavyYard"), 0),
                (GridField("progression"), 0), (8, 200), (9, 200), (18, 9), (69, 1), (70, 0),
                (29, 1800), (33, 1200), (34, 1200), (35, 1800), (36, 1500),
                (39, 1800), (43, 1500), (44, 1800), (48, 1500), (54, 1800));
            foreach (var pair in new[]
            {
                (Hull.Lead, Hull.Lead, false),
                (Hull.Worker, Hull.Worker, true),
                (Hull.Lead, Hull.Worker, false),
                (Hull.Patrol, Hull.Heavy, true)
            })
            {
                var d = DeployedMatch(config);
                var map = d.View(0).Layout;
                foreach (int seat in new[] { 0, 1 })
                {
                    var v = d.View(seat);
                    Require(v.Units.Length == 3 && v.Units.Count(c => c.Kind == Hull.Worker) == 1 &&
                        v.Units.All(c => c.Seat == seat && c.Kind != Hull.Patrol &&
                            c.Maximum == 3600 && c.Health == c.Maximum), "Reduced Ridge opening or maximum HP");
                }
                var (first, second, alternate) = pair;
                if (first == Hull.Patrol)
                {
                    Order(d, 0, Maneuver.Train, Own(d, 0, Hull.Base).Id, (int)first);
                    Order(d, 1, Maneuver.Train, Own(d, 1, Hull.Base).Id, (int)second);
                    Advance(d, Math.Max(config.Duration(first), config.Duration(second)));
                    Require(Own(d, 0, first).Id > 20 && Own(d, 1, second).Id > 20,
                        "Omitted starting roles caused recycled IDs");
                }
                int left = Own(d, 0, first).Id, right = Own(d, 1, second).Id;
                // Stage the approach only, after real deployment and recruitment.
                // Both the approach to the pass and the exchange use live orders.
                var lanes=Enumerable.Range(0,map.PublicCount).Where(i=>
                {
                    var a=map.BridgeAnchor(i,0);
                    var b=map.BridgeAnchor(i,1);
                    return RidgeConvoy.Clear(map,first,a.X,a.Y,b.X,b.Y) &&
                        RidgeConvoy.Clear(map,second,b.X,b.Y,a.X,a.Y);
                }).ToArray();
                Require(lanes.Length>=2,"The exchange control needs two usable approaches");
                int span=alternate ? lanes[^1] : lanes[0];
                var deck=map.Deck(span);
                int x=map.SpanX(span),y=map.SpanY(span);
                int dx=(int)Math.Round(deck.Cos*7000),dy=(int)Math.Round(deck.Sin*7000);
                var p=(x-dx,y-dy);
                var q=(x+dx,y+dy);
                d.StageReach(left, map.BridgeAnchor(span, 0));
                d.StageReach(right, map.BridgeAnchor(span, 1));
                March(d, 0, left, p);
                March(d, 1, right, q);
                Until(d, Math.Max(TravelTicks(d, 0, left, p), TravelTicks(d, 1, right, q)) + 1200, () => At(Actor(d, 0, left), p) && At(Actor(d, 1, right), q),
                    $"Extreme {first}/{second} did not reach span");
                March(d, 0, left, q);
                March(d, 1, right, p);
                var a = Actor(d, 0, left);
                var b = Actor(d, 1, right);
                int speedA = first == Hull.Lead ? 80 : 100, speedB = second == Hull.Lead ? 80 : 100;
                for (int i = 0; i < 600 && !(At(a, q) && At(b, p)); i++)
                {
                    d.Step();
                    var nextA = Actor(d, 0, left);
                    var nextB = Actor(d, 1, right);
                    if (i == 0)
                        Require(Math.Abs((nextA.X-a.X)*deck.Cos+(nextA.Y-a.Y)*deck.Sin-speedA)<1 &&
                            Math.Abs((b.X-nextB.X)*deck.Cos+(b.Y-nextB.Y)*deck.Sin-speedB)<1,
                            $"Extreme {first}/{second} did not apply maximum speed");
                    CheckStep(map, a, nextA, speedA);
                    CheckStep(map, b, nextB, speedB);
                    CheckSweep(a, b, nextA, nextB, d.Tick);
                    a = nextA;
                    b = nextB;
                }
                Require(At(a, q) && At(b, p),
                    $"Extreme {first}/{second} stopped at ({a.X},{a.Y}) and ({b.X},{b.Y})");
            }

            // A seam can lie on either side of the HQ. Both kinds of
            // opening need a real worker outside the footprint and actual
            // credit before a zero-stock AI can pay for reinforcements.
            var crossing=RidgeMap.Generate(0,true);
            foreach(bool free in new[]{true,false})
            {
                var spare = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians,
                    Preset((0, 0), (18, 9), (69, 1), (70, 0)), solo: true, survey:crossing, freePlacement:free);
                var start=spare.View(1);
                int seam=RidgeLayout.HomeNode(start.HomePad);
                var first=Own(spare,1,Hull.Worker);
                Require(RidgeConvoy.Fits(start.Layout,Hull.Worker,first.X,first.Y),
                    $"Worker #{first.Id} starts obstructed on {start.Layout.Code} at {first.X},{first.Y} free={free}");
                Require(spare.Apply(0, Ready), "Small solo opening");
                for (int i = 0; i < 9000; i++)
                {
                    spare.Think(1);
                    spare.Step();
                    if (i % Rate != 0) continue;
                    if (spare.View(1).Units.Count(c => c.Seat == 1 && c.Kind == Hull.Worker) >= 3) break;
                }
                var end=spare.View(1);
                Require(end.Units.Count(c=>c.Seat==1 && c.Kind==Hull.Worker)>=3 && end.Delivered>0 &&
                    end.Remaining[seam]<start.Remaining[seam],
                    $"AI did not bootstrap from one worker on {start.Layout.Code} free={free}");
            }
            Console.WriteLine("PASS Ridge reduced openings, zero-stock AI bootstrap, maximum speed and HP swept passes");
        }

        private static void CheckStep(RidgeMap map, Contact old, Contact current, int speed)
        {
            // Rounding both coordinates contributes under 1.42 mm to a delta.
            long dx = current.X - old.X, dy = current.Y - old.Y;
            Require(dx * dx + dy * dy <= (speed + 2) * (speed + 2) &&
                !map.Blocked(current.X, current.Y), "Extreme motion crossed terrain or teleported");
        }
    }
}
