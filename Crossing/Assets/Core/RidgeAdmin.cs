#nullable enable
using System;


namespace Crossing
{
    public sealed partial class Duel
    {
        public RidgeConfig Config { get; private set; } = RidgeConfig.Standard;
        public int ConfigRevision { get; private set; }
        public bool Solo { get; private set; }
        public bool Paused { get; private set; }

        private bool RidgeWillStep;
        internal bool StepPending => RidgeWillStep;

        // Only server construction selects solo mode and the opening rules.
        // Both seats receive the same immutable snapshot before committing.
        private void RidgeConfigure(RidgeConfig? config, bool solo)
        {
            Solo = solo;
            Config = config ?? RidgeConfig.Standard;
            if (Scale.Profile != RidgeCapacity.Default) Config = Scale.Profile.Settings(Config);
            if (!RidgeCapacity.Admits(SeatCount,Config,Scale.Profile))
                throw new ArgumentException("The configured roster exceeds this match's capacity.",nameof(config));
            // A solo restore can contain intentional live Admin restrictions
            // and paid work. Competitive settings are immutable from launch.
            if (!solo && RidgeAdvance.StudySetupIssue(Config) is { Length: >0 } issue)
                throw new ArgumentException(issue,nameof(config));
            Array.Fill(stock,Config.StartAlloy);
            Array.Fill(rare,Config.StartRare);
        }

        private void RidgeApplyStats(Unit u)
        {
            if(u.Rounds>Config.Magazine) u.Rounds=Config.Magazine;
            var terms=u.Stats??Config;
            var role=terms.Profile(u.Kind);
            u.Damage = role.Damage;
            u.Speed = role.Speed(sides[u.Seat]);
            if (sides[u.Seat] == Side.FarShore)
            {
                int branch=study[u.Seat].Branch;
                if (branch == 1 && u.Kind == Hull.Worker) u.Speed = Boost(u.Speed,terms.DoctrinePercent);
                if (branch == 2 && (u.Kind == Hull.Tower || u.Kind == Hull.Base))
                    u.Damage = Boost(u.Damage,terms.DoctrinePercent);
            }
            u.Range = role.Range;
            // A weapon already cycling finishes that interval once.
            u.Period = role.Period;
            int maximum = role.Hits;
            if (u.Maximum == maximum) return;

            // The original fraction is valid until actual damage, construction or
            // repair changes HP. Dragging a value back and forth cannot repair a unit.
            if (u.LastScaledMax != u.Maximum || u.LastScaledHealth != u.Health || u.BasisMax == 0)
            {
                u.BasisHealth=u.Health;
                u.BasisMax=u.Maximum;
            }
            u.Maximum = maximum;
            if (u.BasisHealth > 0)
                u.Health=Math.Max(1,(int)(((long)u.BasisHealth*maximum + u.BasisMax/2)/u.BasisMax));
            u.LastScaledMax=maximum;
            u.LastScaledHealth=u.Health;
        }

        // The ordinary server loop still drains commands and publishes views
        // while paused. A step admits exactly one AI/authority update.
        private bool RidgeCanStep()
        {
            if (!Paused) return true;
            if (!RidgeWillStep) return false;
            RidgeWillStep = false;
            return true;
        }

        // A live Solo edit may expose a previously inactive seam. Its
        // physical wall must never be inserted through an existing body.
        // Validate before changing costs, revision, orders or observation.
        private bool CanChangeDepositWalls(RidgeConfig next,out bool changed)
        {
            changed=false;
            var field=CurrentPassages;
            for(int id=0;id<field.DrySites;id++)
            {
                bool active=field.Active(next,id);
                if(active==field.Active(Config,id)) continue;
                changed=true;
                if(!active) continue;
                var p=field.Site(id);
                var ore=field.Scale.DryOre(p.Type);
                int l=p.X-ore.HalfX,t=p.Y-ore.HalfY,r=p.X+ore.HalfX,b=p.Y+ore.HalfY;
                foreach(var site in field.Structures)
                    if(site.OverlapsBox(l,t,r,b)) return false;
                foreach(var site in field.Supports)
                    if(site.OverlapsBox(l,t,r,b)) return false;
                foreach(var w in wrecks)
                    if(w.Reusable && field.WreckContact(w,Math.Clamp(w.X,l,r),Math.Clamp(w.Y,t,b),0))
                        return false;
                foreach(var unit in units)
                {
                    if(unit.Health<=0 || !RidgeConvoy.LandMobile(unit.Kind)) continue;
                    int clearance=field.Scale.Wall(unit.Kind);
                    if((long)unit.MapX>=l-clearance && (long)unit.MapX<=r+clearance &&
                        (long)unit.MapY>=t-clearance && (long)unit.MapY<=b+clearance) return false;
                }
            }
            return true;
        }

        private bool RidgeAdmin(int seat, Directive order)
        {
            if (!Solo || seat != 0 || !AllActiveSeatsReady || Tick == 0 || RidgeWillStep ||
                DirectiveCodec.Extended(order)) return false;
            switch (order.Action)
            {
                case Maneuver.Pause:
                    if ((uint)order.Unit > 1 || order.X != 0 || order.Y != 0) return false;
                    Paused = order.Unit == 1;
                    return true;

                case Maneuver.Step:
                    if (!Paused || order.Unit != 0 || order.X != 0 || order.Y != 0) return false;
                    RidgeWillStep = true;
                    return true;

                case Maneuver.TuneActor:
                case Maneuver.TuneFuture:
                    return ScopeChange(order);

                case Maneuver.Tune:
                    int index = order.Unit;
                    if (order.Y != ConfigRevision || ConfigRevision == int.MaxValue ||
                        (uint)index >= RidgeConfig.Count || !RidgeConfig.Setting(index).Live ||
                        order.X > RidgeConfig.Setting(index).AtScale(Scale.Profile).Max ||
                        !Config.TrySet(index, order.X, out var next) ||
                        !RidgeCapacity.Admits(SeatCount,next,Scale.Profile) ||
                        !CanChangeDepositWalls(next,out bool changedWalls))
                        return false;

                    // Paid orders, active timers, agreed harvest loads and cargo stay intact.
                    // Both armies immediately adopt changed combat/march stats.
                    bool tactical = changedWalls || RidgeTactics.Light(Config,Tick)!=RidgeTactics.Light(next,Tick) ||
                        Config.HighSight!=next.HighSight || Config.CloseDetect!=next.CloseDetect ||
                        Config.ScanRadius!=next.ScanRadius || Config.JamRadius!=next.JamRadius ||
                        Config.EdgeDepth!=next.EdgeDepth || Config.RelaySight!=next.RelaySight;
                    var field = RidgeConfig.Setting(index);
                    int sightChange = field.Stat == RidgeStat.Sight && field.Role is Hull observer
                        ? next.Sight(observer) - Config.Sight(observer) : 0;
                    bool tighter = next.Fog && (!Config.Fog || tactical || Config.SightPercent > next.SightPercent ||
                        sightChange < 0 ||
                        Config.OpticsPercent > next.OpticsPercent || Config.NetworkPercent > next.NetworkPercent);
                    bool reviewFire = tactical || Config.Fog != next.Fog || Config.SightPercent != next.SightPercent ||
                        sightChange != 0 ||
                        Config.OpticsPercent != next.OpticsPercent || Config.NetworkPercent != next.NetworkPercent ||
                        units.Exists(u => u.Range != next.Range(u.Kind));
                    bool reset=RefreshProfiles(index,order.X);
                    if(Config[index]==order.X && !reset) return false;
                    // Replacing snapshots can hide both the reveal and its reversal.
                    // The event serial, unlike the paused tick, preserves this boundary.
                    if(tighter) RetireEvents();
                    RetuneFeatures(next);
                    RetuneWorks(next);
                    Config = next;
                    ConfigRevision++;
                    foreach (var u in units)
                    {
                        // Access acquired before a live reduction survives
                        // for the duration of that paid job, even in transit.
                        if (u.State==Work.Engineer) u.SpanLimit=Math.Max(u.SpanLimit,Config.OuterLimit);
                        RidgeApplyStats(u);
                        foreach(var job in u.Training)
                            if(job.Donor!=null) RidgeApplyStats(job.Donor);
                        if (u.NodeId>=0 && u.Cargo==0 && !layout.Active(Config,u.NodeId))
                        {
                            RidgeStop(u);
                            ReleaseTask(u);
                        }
                    }
                    ShelterRetune();
                    foreach(var lift in houseLifts)
                    {
                        if(lift.Mover.Detail.Load==0) continue;
                        RidgeApplyStats(lift.Lot);
                        lift.Mover.FieldHealth=lift.Lot.Health;
                        lift.Mover.FieldMaximum=lift.Lot.Maximum;
                    }
                    RefreshSeams();
                    if (reviewFire) { RidgeReviewFire(); ObservePassages(); ObserveBuildings(); }
                    ObserveSeams();
                    return true;

                default: return false;
            }
        }
    }
}
