#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Deliberately start from the independent full player projection.
        // Its actor selection performs individual visibility tests, unlike
        // the committed disclosure words used by the controller.
        private static bool SameController(ControllerInput input,DuelView full)
        {
            var v=input.Rules;
            var a=v.Layout;
            var b=full.Layout;
            if(v.PublicAudience || v.Seat!=full.Seat || v.Tick!=full.Tick || v.Config!=full.Config ||
                v.Map!=full.Map || v.Own!=full.Own || v.Fit!=full.Fit || v.NetworkActive!=full.NetworkActive ||
                v.Paired!=full.Paired || v.ActiveMask!=full.ActiveMask || v.FriendlyMask!=full.FriendlyMask ||
                v.HostileMask!=full.HostileMask || v.ControlMask!=full.ControlMask || v.SightMask!=full.SightMask ||
                !v.Participants.SequenceEqual(full.Participants) || v.Contacts.Length!=full.Contacts.Length ||
                input.Foreign!=full.Units.Count(c=>c.Seat!=full.Seat) ||
                input.Patrol!=(full.Config.ReactionTicks!=0 && !full.Config.PlanDue(full.Tick)) ||
                a.Scale!=b.Scale || a.Code!=b.Code || a.WorldScale!=b.WorldScale ||
                a.OpenMask!=b.OpenMask || a.BuiltMask!=b.BuiltMask || a.ClearedMask!=b.ClearedMask ||
                a.CableMask!=b.CableMask || a.SpanCount!=b.SpanCount) return false;
            for(int i=0;i<a.SpanCount;i++)
                if(a.SpanNearY(i)!=b.SpanNearY(i) || a.SpanFarY(i)!=b.SpanFarY(i)) return false;
            for(int i=0;i<v.Contacts.Length;i++)
            {
                var row=v.Contacts[i];
                var expected=full.Contacts[i];
                if(row.Id!=expected.Id || row.Seat!=expected.Seat || row.Kind!=expected.Kind ||
                    row.JammerId!=expected.JammerId || !row.SameSighting(expected)) return false;
                if(row.Seat==v.Seat)
                {
                    if(input.Patrol && row.Kind is not (Hull.Scout or Hull.Patrol))
                    {
                        if(row.HasOwnerFacts) return false;
                        continue;
                    }
                    // Omit only the unused queue and presentation stat table.
                    // Seal compares the remaining owner values, crew, jobs,
                    // action detail, private references and public surface.
                    expected=expected.Fork();
                    expected.Orders=Array.Empty<Directive>();
                    expected.ActorStats=null;
                    if(input.Patrol) expected.GridHeld=0;
                }
                if(!ReferenceEquals(row.Seal(expected),expected)) return false;
            }
            if(v.Events.Length!=0 || v.HonourRoll.Length!=0) return false;
            if(input.Patrol) return v.Remaining.Length==0 && v.Residents.Length==0 && v.Passages.Length==0;
            return v.Plan==full.Plan && v.KeepAlloy==full.KeepAlloy && v.KeepRare==full.KeepRare &&
                v.Stock==full.Stock && v.Rare==full.Rare && v.AlloyFraction==full.AlloyFraction &&
                v.RareFraction==full.RareFraction && v.Delivered==full.Delivered &&
                v.DeliveredRare==full.DeliveredRare && v.Doctrine==full.Doctrine && v.Siege==full.Siege &&
                v.NetworkReady==full.NetworkReady && v.NetworkBuilt==full.NetworkBuilt &&
                v.StudyPaidAlloy==full.StudyPaidAlloy && v.StudyPaidRare==full.StudyPaidRare &&
                v.Research==full.Research && v.ResearchSite==full.ResearchSite &&
                v.ResearchTicks==full.ResearchTicks && v.ResearchTotal==full.ResearchTotal &&
                v.PowerSupply==full.PowerSupply && v.PowerDemand==full.PowerDemand && v.PowerUsed==full.PowerUsed &&
                v.ComputeSupply==full.ComputeSupply && v.ComputeDemand==full.ComputeDemand && v.ComputeUsed==full.ComputeUsed &&
                v.GridPriority==full.GridPriority && v.Salvaged==full.Salvaged &&
                v.HomePad==full.HomePad && v.HomeWorks.Equals(full.HomeWorks) &&
                v.Campuses.SequenceEqual(full.Campuses) && v.HomePads.SequenceEqual(full.HomePads) &&
                v.ObservedSeams==full.ObservedSeams && v.Remaining.SequenceEqual(full.Remaining) &&
                v.Features.SequenceEqual(full.Features) && v.Passages.SequenceEqual(full.Passages) &&
                v.Residents.SequenceEqual(full.Residents) && v.Wrecks.SequenceEqual(full.Wrecks);
        }

        internal void ReferenceControllers(bool reverse)
        {
            var inputs=Enumerable.Range(0,SeatCount).Where(InPlay).Select(seat=>
            {
                var report=View(seat);
                return new ControllerInput(report,Config.ReactionTicks!=0 && !Config.PlanDue(Tick),
                    report.Units.Count(c=>c.Seat!=seat));
            }).ToArray();
            if(reverse) Array.Reverse(inputs);
            foreach(var input in inputs) RidgeThink(input);
        }

        internal void CheckControllerInputs()
        {
            for(int seat=0;seat<SeatCount;seat++)
            {
                int before=ReportConstructions;
                var input=ControllerView(seat);
                if(ReportConstructions!=before) throw new Exception("Controller constructed a viewer report");
                var full=View(seat);
                if(ReportConstructions<=before || !SameController(input,full))
                    throw new Exception($"Controller input differed from seat {seat} at tick {Tick}");
                CheckViewerRows(input.Rules);
                var owner=input.Rules.Units.First(c=>c.Seat==seat && (!input.Patrol || c.Kind==Hull.Patrol));
                owner.AttackId^=1;
                if(SameController(input,full)) throw new Exception("Private attack mismatch was accepted");
                owner.AttackId^=1;
                var foreign=input.Rules.Units.FirstOrDefault(c=>c.Seat!=seat);
                if(foreign!=null)
                {
                    foreign.TargetX^=1;
                    if(SameController(input,full)) throw new Exception("Foreign target leak was accepted");
                    foreign.TargetX^=1;
                }
                controllerScratch.Begin(this,input);
                try
                {
                    try { controllerScratch.Begin(this,input); }
                    catch(InvalidOperationException) { continue; }
                    throw new Exception("Overlapping controller scratch was accepted");
                }
                finally { controllerScratch.End(); }
            }
        }
    }

    public static partial class DuelChecks
    {
        internal static void ControllerInputs()
        {
            static void Compare(Duel source,bool reverse)
            {
                var origin=source.SaveState();
                var actual=Duel.RestoreState(origin,source.Scale);
                var expected=Duel.RestoreState(origin,source.Scale);
                using var log=Scenario.Record(actual,watch:true);
                using var reference=Scenario.Record(expected,watch:true);
                actual.CheckControllerInputs();
                var denied=new Directive(Maneuver.Train,Own(actual,0,Hull.Base).Id,(int)Hull.Base);
                int before=actual.ReportConstructions;
                Require(!actual.Submit(0,denied,InputOrigin.Controller) &&
                    !expected.Submit(0,denied,InputOrigin.Controller) && log.InputCount==1 && !log.Input(0).Accepted,
                    "Missing denied purchase before the planning cut");
                actual.ThinkControllers(watch:true,reversed:reverse);
                Require(actual.ReportConstructions==before,"Decision requested a full player report");
                expected.ReferenceControllers(reverse);
                Require(log.InputCount==reference.InputCount && actual.SaveState().SequenceEqual(expected.SaveState()),
                    "Controller changed the input count or resulting state");
                int decisions=0,attacks=0;
                for(int i=0;i<log.InputCount;i++)
                {
                    var a=log.Input(i);
                    var b=reference.Input(i);
                    Require(a.Tick==b.Tick && a.Seat==b.Seat && a.Origin==b.Origin && a.Accepted==b.Accepted &&
                        a.Order.Equals(b.Order) && (a.Data??Array.Empty<byte>()).SequenceEqual(b.Data??Array.Empty<byte>()),
                        $"Controller command, refusal or memory changed at input {i}");
                    if(a.Origin==InputOrigin.Decision) decisions++;
                    if(a.Accepted && a.Origin==InputOrigin.Controller && a.Order.Action==Maneuver.Attack) attacks++;
                }
                Require(decisions==actual.SeatCount && attacks>0,"Missing live planning or patrol attack");
                log.Capture().Verify();
                reference.Capture().Verify();
            }

            var match=ActiveRoster(100,RidgeCapacity.Participants,2);
            var multi=match.Fork(match.StartTick,0);
            Compare(multi,false);
            Compare(multi,true);
            var rules=Preset((GridField("thinkTicks"),30),(GridField("reactionTicks"),15),(GridField("fog"),1));
            var patrol=new Duel(Arena.Ridge,Side.FarShore,Side.Custodians,rules,true,worldScale:false);
            CapacityStart(patrol);
            Until(patrol,rules.ThinkTicks,()=>rules.PatrolDue(patrol.Tick) && !rules.PlanDue(patrol.Tick),
                "Patrol did not reach its own decision boundary");
            PatrolContact(patrol,0);
            Compare(patrol,false);
            Console.WriteLine("PASS committed controller inputs, private references, ordered attacks, memory and replay");
        }
    }
}
