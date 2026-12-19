#nullable enable
using System;


namespace Crossing
{
    public sealed partial class Duel
    {
        public RidgeConfig Config { get; private set; } = RidgeConfig.Default;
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
            Config = config ?? (layout.WorldScale ? RidgeConfig.Standard : RidgeConfig.Default);
            if (layout.WorldScale && Scale.Profile != RidgeCapacity.Default) Config = Scale.Profile.Settings(Config);
            if (!layout.WorldScale && Config.PresetVersion == RidgeConfig.WorldVersion)
                throw new ArgumentException("Expanded match limits require a current survey.", nameof(config));
            stock[0] = stock[1] = Config.StartAlloy;
            rare[0] = rare[1] = Config.StartRare;
        }

        private void RidgeApplyStats(Unit u)
        {
            if(u.Rounds>Config.Magazine) u.Rounds=Config.Magazine;
            var terms=u.Stats??Config;
            u.Damage = terms.Damage(u.Kind);
            u.Speed = terms.Speed(u.Kind, sides[u.Seat]);
            if (sides[u.Seat] == Side.FarShore)
            {
                int branch=study[u.Seat].Branch;
                if (branch == 1 && u.Kind == Hull.Worker) u.Speed = Boost(u.Speed,terms.DoctrinePercent);
                if (branch == 2 && (u.Kind == Hull.Tower || u.Kind == Hull.Base))
                    u.Damage = Boost(u.Damage,terms.DoctrinePercent);
            }
            u.Range = terms.Range(u.Kind);
            // A weapon already cycling finishes that interval once.
            u.Period = terms.Period(u.Kind);
            int maximum = terms.Hits(u.Kind);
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

        private bool RidgeAdmin(int seat, Directive order)
        {
            if (!Solo || seat != 0 || !BothReady || Tick == 0 || RidgeWillStep) return false;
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
                        !Config.TrySet(index, order.X, layout.WorldScale, out var next) ||
                        layout.WorldScale && order.X > RidgeConfig.WorldSetting(index).AtScale(Scale.Profile).Max)
                        return false;

                    // Paid orders, active timers, agreed harvest loads and cargo stay intact.
                    // Both armies immediately adopt changed combat/march stats.
                    bool tactical = RidgeTactics.Light(Config,Tick)!=RidgeTactics.Light(next,Tick) ||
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
                        lift.Mover.Detail.Health=lift.Lot.Health;
                        lift.Mover.Detail.Maximum=lift.Lot.Maximum;
                    }
                    RefreshSeams();
                    if (reviewFire) { RidgeReviewFire(); ObservePassages(); ObserveBuildings(); }
                    return true;

                default: return false;
            }
        }
    }
}
