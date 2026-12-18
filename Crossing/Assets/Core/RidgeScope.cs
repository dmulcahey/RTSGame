#nullable enable
using System;

namespace Crossing
{
    // One session can have a different quote for the next job and different
    // stat lines for individual actors. Use the same validated keys and
    // immutable snapshots as ordinary rules; neither overlay is a preset.
    public static class RidgeScope
    {
        private static readonly Hull?[] roles=ReadRoles();
        private static Hull?[] ReadRoles()
        {
            var table=new Hull?[RidgeConfig.Count];
            for(int i=0;i<table.Length;i++)
            {
                var field=RidgeConfig.Setting(i);
                int dot=field.Key.IndexOf('.');
                if(dot<0 || !field.Live || field.Min<0 || field.Max>ushort.MaxValue ||
                    !Enum.TryParse<Hull>(field.Key.Substring(0,dot),out var role)) continue;
                if(field.Key.Substring(dot+1) is "hp" or "speedMm" or "cuSpeedMm" or "fsSpeedMm" or
                    "damage" or "rangeMm" or "periodTicks") table[i]=role;
            }
            return table;
        }

        public static bool Supported(int index) => (uint)index<roles.Length && roles[index].HasValue;
        public static bool Renewable(int index) => Supported(index) && roles[index]!=Hull.Lead;
        public static bool Matches(int index,Hull kind,Side side) =>
            Supported(index) && roles[index]==kind && RidgeConfig.Setting(index).Key switch
            {
                "Lead.cuSpeedMm" => side==Side.Custodians,
                "Lead.fsSpeedMm" => side==Side.FarShore,
                _ => true
            };

        // One bounded field/value pair fits the current directive without
        // truncating either the target ID or the expected revision.
        public static int Pack(int fieldIndex,int rawValue) =>
            (uint)fieldIndex<RidgeConfig.Count && (uint)rawValue<=ushort.MaxValue ?
                (fieldIndex<<16)|rawValue : -1;
        public static int Index(int packed) => packed>>16;
        public static int Value(int packed) => packed&ushort.MaxValue;
    }

    public sealed partial class Duel
    {
        private RidgeConfig? futureStats;
        private int LiveReach(Unit u) => Config.Fog ? Math.Min(u.Range,FieldSight(u)) : u.Range;

        private RidgeConfig? QuoteStats(int seat,Hull role)
        {
            if(futureStats==null) return null;
            RidgeConfig? quote=null;
            for(int i=0;i<RidgeConfig.Count;i++)
                if(futureStats[i]!=Config[i] && RidgeScope.Matches(i,role,sides[seat]))
                {
                    (quote??Config).TrySet(i,futureStats[i],out var copy);
                    quote=copy;
                }
            return quote;
        }

        private bool ScopeChange(Directive order)
        {
            if(order.Y!=ConfigRevision || ConfigRevision==int.MaxValue) return false;
            if(order.Action==Maneuver.TuneFuture)
            {
                int key=order.Unit;
                var line=futureStats??Config;
                if(!RidgeScope.Renewable(key) || line[key]==order.X ||
                    !line.TrySet(key,order.X,out var next)) return false;
                futureStats=next;
            }
            else
            {
                int key=RidgeScope.Index(order.X), raw=RidgeScope.Value(order.X);
                var actor=Find(order.Unit);
                if(actor==null || actor.Seat!=0 || actor.Health<=0 || actor.BuildTicks>0 ||
                    !RidgeScope.Matches(key,actor.Kind,sides[actor.Seat])) return false;
                var line=actor.Stats??Config;
                if(line[key]==raw || !line.TrySet(key,raw,out var next)) return false;
                actor.Stats=next;
                RidgeApplyStats(actor);
                RidgeReviewFire();
            }
            ConfigRevision++;
            return true;
        }

        // A type change is also an explicit reset when it repeats the base
        // value. Fold only that key into existing quotes and hidden rosters.
        private bool RefreshProfiles(int key,int value)
        {
            bool changed=false;
            void Set(ref RidgeConfig? profile)
            {
                if(profile==null || profile[key]==value) return;
                if(!profile.TrySet(key,value,out var next)) throw new InvalidOperationException();
                profile=next; changed=true;
            }
            Set(ref futureStats);
            foreach(var u in units)
            {
                Set(ref u.Stats);
                Set(ref u.SiteTerms);
                foreach(var job in u.Training)
                {
                    Set(ref job.Stats);
                    if(job.Donor!=null)
                    {
                        Set(ref job.Donor.Stats);
                    }
                }
            }
            foreach(var q in quarters)
                foreach(var g in q.Guests) Set(ref g.Crew.Stats);
            return changed;
        }
    }
}
