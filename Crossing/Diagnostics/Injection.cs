#nullable enable
using System;
using System.Linq;
using System.Threading;

namespace Crossing
{
    // One-way fixture driver. Neither the detectors nor the game read its receipts.
    internal sealed class Injection
    {
        private readonly string fault;
        private readonly int trigger;
        private readonly Action<string,object> write;
        private readonly Action flush;
        private bool fired;
        internal bool Hold {get; private set;}

        internal Injection(string fault,int trigger,Action<string,object> write,Action flush)
        {
            if(fault=="map" && trigger!=1) throw new ArgumentException("Map fixture requires opening tick 1");
            this.fault=fault;
            this.trigger=trigger;
            this.write=write;
            this.flush=flush;
        }

        private void Record(int tick)
        {
            if(fired) return;
            write("injection.json",new {fault,tick});
            fired=true;
        }

        internal void Before(Duel game)
        {
            int tick=game.Tick;
            if(tick<trigger) return;
            switch(fault)
            {
                case "freeze":
                case "crash":
                    flush();
                    Record(tick);
                    if(fault=="freeze") Thread.Sleep(Timeout.Infinite);
                    Environment.Exit(17);
                    break;
                case "loop":
                    if((tick-1)%game.Config.ThinkTicks==0)
                    {
                        game.Apply(0,new Directive(Maneuver.March,int.MaxValue));
                        Record(tick);
                    }
                    break;
                case "blocked":
                case "hold":
                    if(game.StageWait(fault=="hold",!fired))
                    {
                        Hold=fault=="hold";
                        Record(tick);
                    }
                    break;
            }
        }

        internal void After(Duel game)
        {
            if(fired || game.Tick<trigger) return;
            if(fault=="diverge") game.InjectHealth();
            else if(fault!="credit" || !game.InjectCredit()) return;
            Record(game.Tick);
        }

        internal RidgeMap[] Opening(Duel game)
        {
            var fields=game.OpeningFields();
            if(fault=="map")
            {
                fields[0]=game.ObstructPickup(fields[0]);
                Record(game.Tick);
            }
            return fields;
        }
    }

    public sealed partial class Duel
    {
        internal RidgeMap[] OpeningFields()=>new[]{TravelFor(0),TravelFor(1)};

        internal RidgeMap ObstructPickup(RidgeMap field)
        {
            int node=RidgeLayout.HomeNode(homePads[0]);
            var obstacles=Enumerable.Range(0,RidgeLayout.SlotCount)
                .Select(i=>layout.PickupAt(node,i))
                .Select((p,i)=>new RidgeSite(-1-i,0,Hull.Tower,p.X,p.Y));
            return field.WithSites(field.Structures.Concat(obstacles).ToArray(),field.Supports);
        }

        internal void InjectHealth()=>units[0].Health=units[0].Maximum+1;

        internal bool InjectCredit()
        {
            if(study[0].Delivered==0 && study[0].Rare==0 && alloyFraction[0]==0 && rareFraction[0]==0)
                return false;
            study[0].Delivered++;
            return true;
        }

        internal bool StageWait(bool hold,bool first)
        {
            var u=units.FirstOrDefault(x=>x.Seat==0 && x.Kind==Hull.Base);
            if(u==null) return false;
            if(first && u.Training.Count==0 && !Apply(0,new Directive(Maneuver.Train,u.Id,(int)Hull.Worker)))
                return false;
            if(u.QueueTicks<=0 || !GridRuns(u)) return false;
            if(!hold) u.QueueTicks++;
            return true;
        }
    }
}
