#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void ChangeActor(Duel d, int id, string key, int value)
        {
            int field=GridField(key), revision=d.ConfigRevision;
            var before=d.Config;
            var order=new Directive(Maneuver.TuneActor,id,RidgeScope.Pack(field,value),revision);
            Require(d.Apply(0,order) && d.ConfigRevision==revision+1 && before.Equals(d.Config) &&
                !d.Apply(0,order), $"Actor {id} {key} edit, scope or stale replay");
        }

        private static void FutureTerm(Duel d, string key, int value)
        {
            int field=GridField(key), revision=d.ConfigRevision;
            var before=d.Config;
            Order(d,0,Maneuver.TuneFuture,field,value,revision);
            var v=ShelterPacket(d,0);
            Require(v.Config.Equals(before) && v.FutureStats[field]==value && v.ConfigRevision==revision+1,
                $"Future quote {key} changed the base or failed to cross the wire");
        }

        internal static void LiveScopes()
        {
            var d=Match(solo:true);
            int site=d.ExtraWorks(0), id=Own(d,0,Hull.Worker).Id;
            d.StageDoor(site,id);
            d.Step();
            var start=Actor(d,0,id);
            int max=start.Maximum;
            Require(start.Health<max && start.Health>0,"Expected a wounded crew");
            ChangeActor(d,id,"Worker.hp",2*max);
            var edited=ShelterPacket(d,0);
            var one=edited.Units.Single(c=>c.Id==id);
            Require(one.Maximum==2*max && one.Health==start.Health*2 && one.Crew.Equals(start.Crew) &&
                edited.Units.Where(c=>c.Kind==Hull.Worker && c.Id!=id).All(c=>c.Maximum==max) &&
                Own(d,1,Hull.Worker).Maximum==max && edited.Events.Length==0,
                "Personal health edit leaked to peers, altered personnel or emitted a false hit");
            Order(d,0,Maneuver.Shelter,id,site);
            Until(d,120,()=>d.View(0).Residents.Any(r=>r.Id==id),"Scope shelter");
            var inside=ShelterPacket(d,0).Residents.Single(r=>r.Id==id);
            Require(inside.Maximum==2*max && inside.Health==2*start.Health,
                "Personal profile lost while boarding");
            var invalid=new Directive(Maneuver.TuneActor,id,RidgeScope.Pack(GridField("Worker.hp"),3*max),d.ConfigRevision);
            Require(!d.Apply(0,invalid),"Invisible crew accepted a stale individual edit");
            int hp=GridField("Worker.hp");
            FutureTerm(d,"Worker.hp",3*max);
            Require(ShelterPacket(d,0).Residents.Single(r=>r.Id==id).Maximum==2*max,
                "Future HP leaked to a sheltered unit");
            // The ordinary type reset must clear an override even when the
            // base already equals the requested value.
            Adjust(d,hp,max);
            inside=ShelterPacket(d,0).Residents.Single(r=>r.Id==id);
            Require(inside.Maximum==max && inside.Health==start.Health && d.View(0).FutureStats[hp]==max,
                "Type reset missed the shelter or a future override");
            Order(d,0,Maneuver.Evacuate,site,id);
            Until(d,120,()=>d.View(0).Residents.Length==0,"Scope exit");
            Require(Actor(d,0,id).Health==start.Health && Actor(d,0,id).Crew.Equals(start.Crew),
                "Exit restored a stale maximum or rewrote the crew");
            int rival=Own(d,1,Hull.Worker).Id;
            foreach (var bad in new[] {
                new Directive(Maneuver.TuneActor,rival,RidgeScope.Pack(hp,2*max),d.ConfigRevision),
                new Directive(Maneuver.TuneActor,id,RidgeScope.Pack(GridField("Patrol.hp"),300),d.ConfigRevision),
                new Directive(Maneuver.TuneFuture,GridField("startAlloy"),500,d.ConfigRevision) })
                Require(!d.Apply(0,bad),"Guest actor, mismatched class or economy edit escaped scope");
            var match=Match();
            match.Step();
            foreach(int seat in new[] {0,1})
            {
                var own=Own(match,seat,Hull.Worker);
                Require(!match.Apply(seat,new Directive(Maneuver.TuneActor,own.Id,RidgeScope.Pack(hp,2*max),0)) &&
                    !match.Apply(seat,new Directive(Maneuver.TuneFuture,hp,2*max,0)) &&
                    match.ConfigRevision==0 && own.Maximum==max,"Scoped edits escaped solo");
            }
            FutureQueue();
            ScopedDonor();
            Console.WriteLine("PASS personal wounded worker, shelter, type reset, competitive denial, future quote order and retained donor identity");
        }

        private static void FutureQueue()
        {
            var d=Match(Preset((GridField("Worker.ticks"),30)),solo:true);
            d.Step();
            int hp=GridField("Worker.hp"), max=d.Config[hp];
            int[] homes={Own(d,0,Hull.Base).Id,Own(d,1,Hull.Base).Id};
            var ids=new [] {0,1}.Select(s=>d.View(s).Units.Select(c=>c.Id).ToHashSet()).ToArray();
            void Buy()
            {
                for(int s=0;s<2;s++) Order(d,s,Maneuver.Train,homes[s],(int)Hull.Worker);
            }
            Buy();
            FutureTerm(d,"Worker.hp",2*max);
            Buy();
            FutureTerm(d,"Worker.hp",3*max);
            for(int i=1;i<=2;i++)
            {
                Advance(d,30);
                for(int s=0;s<2;s++)
                {
                    var u=d.View(s).Units.Single(c=>c.Seat==s && c.Kind==Hull.Worker && !ids[s].Contains(c.Id));
                    ids[s].Add(u.Id);
                    Require(u.Maximum==max*i && u.Health==u.Maximum,"Future HP retroactively changed a paid worker");
                }
            }
            Buy();
            Adjust(d,hp,4*max);
            Advance(d,30);
            foreach(int s in new[] {0,1})
            {
                var v=d.View(s);
                Require(v.Units.Count(c=>c.Seat==s && c.Kind==Hull.Worker && !ids[s].Contains(c.Id))==1 &&
                    v.Units.Where(c=>c.Seat==s && c.Kind==Hull.Worker).All(c=>c.Maximum==4*max) &&
                    v.Stock==d.Config.StartAlloy-3*d.Config.Price(Hull.Worker),
                    "Whole-type edit missed a living or pending worker, or changed fees");
            }
        }

        private static void ScopedDonor()
        {
            var d=Match(Preset((GridField("startAlloy"),0),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),1),(GridField("Worker.ticks"),30)),solo:true);
            int hq=Own(d,0,Hull.Base).Id, guard=Own(d,0,Hull.Patrol).Id;
            d.StrikeSite(Own(d,0,Hull.Worker).Id);
            d.Step();
            int hp=GridField("Patrol.hp"), old=d.Config[hp];
            ChangeActor(d,guard,"Patrol.hp",old*2);
            void Donate() => Order(d,0,Maneuver.Train,hq,(int)Hull.Worker,guard);
            void Restore()
            {
                var job=Actor(d,0,hq).Jobs.Single();
                Require(job.DonorId==guard && job.Alloy==0,"Refit did not reserve the original donor");
                Order(d,0,Maneuver.CancelJob,hq,job.Id);
                Until(d,120,()=>d.View(0).Units.Any(u=>u.Id==guard),"Canceled donor did not return");
            }
            Donate();
            Restore();
            Require(Actor(d,0,guard).Maximum==2*old,"Same returning guard lost its personal profile");
            Donate();
            Adjust(d,hp,old);
            Restore();
            Require(Actor(d,0,guard).Maximum==old,"Held donor missed type reset");
            ChangeActor(d,guard,"Patrol.hp",2*old);
            Donate();
            Advance(d,d.Config.Duration(Hull.Worker));
            var result=Own(d,0,Hull.Worker);
            Require(result.Id!=guard && result.Crew.Lineage==guard && result.Maximum==d.Config.Hits(Hull.Worker) &&
                d.View(0).Units.All(c=>c.Id!=guard),"New hull inherited the old actor override or lost lineage");
        }
    }
}
