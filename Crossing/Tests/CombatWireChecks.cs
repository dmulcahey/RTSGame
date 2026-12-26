#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Stage only the injured Thimble at a real cold workshop entrance.
        // Its accepted service order must survive both event codecs even
        // when the source and patient share an ID. Keep the rival out.
        private static void ThimbleService(RidgeCombatRules rules)
        {
            const int seat=1, loss=1;
            var board=RidgeMap.Generate(ScenarioRules.DefaultSeed).WithFrontier(true,true);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:board,combatRules:rules);
            CapacityStart(game);
            var opening=game.View(seat);
            var shop=opening.HomeWorks;
            var lot=shop.Footprint(seat,opening.Own);
            var door=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(lot,Hull.Thimble,i))
                .First(p=>RidgeConvoy.Fits(opening.Layout,Hull.Thimble,p.X,p.Y) &&
                    RidgeActions.AtColdWorkshop(opening.Layout,seat,shop,p.X,p.Y));
            int id=game.StageFar(seat,Hull.Thimble,door,loss);
            int health=Actor(game,seat,id).Health;
            Order(game,seat,Maneuver.Operate,id,(int)FieldOp.Repair);
            Advance(game,game.Config.RepairTicks);
            var view=game.View(seat);
            var patch=view.Events.Single(e=>e.Target==id);
            Require(patch.Source==id && patch.Tick==game.Tick && patch.Repaired==loss &&
                patch.Damage==0 && !patch.Lethal && patch.Outcome==RidgeImpactOutcome.None &&
                (patch.X,patch.Y)==(patch.TX,patch.TY) && Actor(game,seat,id).Health==health+loss &&
                view.Stock==opening.Stock,"Cold self-service did not restore exactly its loss");
            var saved=game.SaveState();
            var resumed=Duel.RestoreState(saved);
            var bytes=SeatPacket(view,out var copy);
            Require(copy.CombatRules==rules && copy.Events.Single(e=>e.Target==id).Equals(patch) &&
                resumed.CombatRules==rules && saved.SequenceEqual(resumed.SaveState()) &&
                bytes.SequenceEqual(SeatPacket(resumed.View(seat))) &&
                !ShelterPacket(resumed,1-seat).Events.Any(e=>e.Target==id && e.Repaired>0),
                "Self-service lost or disclosed across save or delivery");
            var split=patch;
            split.TX^=1;
            RejectRecording(()=>SeatPacket(view.WithEvents(new[]{split})),"self-service across distinct positions");
            Console.WriteLine($"PASS {rules} staged damaged Thimble, self-service, save and private packet");
        }

        // Link owns the rule tag and event layout. Exercise three real opening
        // reports in memory. Only detached codec controls below stage events.
        // Revisit these independent field widths when the peer protocol changes.
        internal static void CombatWire()
        {
            NetworkChecks.CheckWireLabel();
            TransitWire();
            var first=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore).View(0);
            var next=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                combatRules:RidgeCombatRules.District).View(0);
            var small=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,worldScale:false).View(0);
            var prior=SeatPacket(first,out var original);
            var quiet=SeatPacket(next,out var district);
            var compact=SeatPacket(small,out var unscaled);
            const int map=sizeof(byte)+5*sizeof(int);
            const byte districtTag=0x40;
            Require(first.CombatRules==RidgeCombatRules.Original && original.CombatRules==first.CombatRules &&
                next.CombatRules==RidgeCombatRules.District && district.CombatRules==next.CombatRules &&
                prior[map]==(0x80|(byte)Arena.Ridge) && quiet[map]==(prior[map]|districtTag) &&
                compact[map]==(byte)Arena.Ridge && quiet.Length==prior.Length &&
                original.Events.Length==0 && district.Events.Length==0,"quiet report lost combat identity");

            static void Write(DuelView view)
            {
                using var output=new BinaryWriter(Stream.Null);
                DuelWire.WriteView(output,view);
            }
            static void Read(byte[] data,DuelView? previous=null)
            {
                using var input=new BinaryReader(new MemoryStream(data,false));
                Require(input.ReadByte()==DuelWire.Playing,"combat packet marker");
                _=DuelWire.ReadView(input,previous);
            }
            Read(quiet,district);
            RejectRecording(()=>Read(quiet,original),"Original to District update");
            RejectRecording(()=>Read(prior,district),"District to Original update");
            using(var sender=new DuelTransport.ReportBody())
            {
                var none=Array.Empty<(long,RidgeOrderResult)>();
                var empty=Array.Empty<BattleEvent>();
                sender.Build(1,1,next,empty,0,none,0);
                RejectRecording(()=>sender.Build(1,2,first,empty,0,none,0),"sender changed combat rules");
                sender.Build(1,2,next,empty,0,none,0);
            }
            unscaled.CombatRules=RidgeCombatRules.District;
            RejectRecording(()=>Write(unscaled),"unscaled District report");
            compact[map]|=districtTag;
            RejectRecording(()=>Read(compact),"unscaled District tag");
            var unknown=original.WithEvents(original.Events);
            unknown.CombatRules=(RidgeCombatRules)byte.MaxValue;
            RejectRecording(()=>Write(unknown),"unknown combat rules");
            quiet[map]|=0x10;
            RejectRecording(()=>Read(quiet),"unknown report flag");

            var target=district.Units.First(c=>c.Seat==district.Seat && c.Kind==Hull.Base);
            var worker=district.Units.First(c=>c.Seat==district.Seat && c.Kind==Hull.Worker);
            var hit=new BattleEvent { Serial=1, Tick=district.Tick, Source=-1, Target=target.Id,
                X=target.X, Y=target.Y, TX=target.X, TY=target.Y, Damage=1 };
            var repair=new BattleEvent { Serial=2, Tick=district.Tick, Source=worker.Id, Target=target.Id,
                X=worker.X, Y=worker.Y, TX=target.X, TY=target.Y, Repaired=1 };
            const int oldRow=10*sizeof(int)+sizeof(byte), districtRow=oldRow+sizeof(byte);
            var plain=original.WithEvents(new[]{hit,repair});
            var old=SeatPacket(plain,out var oldCopy);
            Require(old.Length==prior.Length+2*oldRow && oldCopy.Events.SequenceEqual(plain.Events),
                "Original impact or repair encoding changed");
            hit.Outcome=RidgeImpactOutcome.Hull;
            RejectRecording(()=>Write(original.WithEvents(new[]{hit})),"District outcome on Original");
            var stopped=hit;
            stopped.Serial=3;
            stopped.Damage=0;
            stopped.Outcome=RidgeImpactOutcome.ZeroHull;
            var mixed=district.WithEvents(new[]{hit,repair,stopped});
            var full=SeatPacket(mixed,out var copy);
            Require(full.Length==quiet.Length+3*districtRow && copy.Events.SequenceEqual(mixed.Events) &&
                full.AsSpan(quiet.Length,oldRow).SequenceEqual(old.AsSpan(prior.Length,oldRow)) &&
                full.AsSpan(quiet.Length+districtRow,oldRow).SequenceEqual(old.AsSpan(prior.Length+oldRow,oldRow)),
                "District altered ordered impact, repair or hidden endpoint");
            var misplaced=repair;
            misplaced.Y=district.Layout.Top-1;
            RejectRecording(()=>Write(district.WithEvents(new[]{misplaced})),"repair above survey");
            var wrong=repair;
            wrong.Outcome=RidgeImpactOutcome.Hull;
            RejectRecording(()=>Write(district.WithEvents(new[]{wrong})),"repair carrying an impact outcome");

            // Mutate an accepted wire row independently of the writer.
            void Corrupt(int index,byte value,string label)
            {
                var bytes=(byte[])full.Clone();
                bytes[index]=value;
                RejectRecording(()=>Read(bytes),label);
            }
            foreach(var outcome in new[]{RidgeImpactOutcome.None,RidgeImpactOutcome.Hull,(RidgeImpactOutcome)byte.MaxValue})
            {
                var bad=stopped;
                bad.Outcome=outcome;
                RejectRecording(()=>Write(district.WithEvents(new[]{bad})),"zero damage with "+outcome);
                Corrupt(full.Length-1,(byte)outcome,"zero damage read as "+outcome);
            }
            var legacyZero=stopped;
            legacyZero.Outcome=RidgeImpactOutcome.None;
            RejectRecording(()=>Write(original.WithEvents(new[]{legacyZero})),"zero damage on Original");
            Corrupt(full.Length-districtRow-1,(byte)RidgeImpactOutcome.Hull,"repair with impact outcome");
            Corrupt(quiet.Length+oldRow,(byte)RidgeImpactOutcome.ZeroHull,"hull damage as zero");
            var leaked=stopped;
            leaked.X^=1;
            RejectRecording(()=>Write(district.WithEvents(new[]{leaked})),"disclosed hidden muzzle");
            int x=full.Length-districtRow+4*sizeof(int);
            Corrupt(x,(byte)(full[x]^1),"disclosed hidden muzzle in report");
            Corrupt(full.Length-districtRow+9*sizeof(int),1,"lethal zero hull");
            Corrupt(full.Length-districtRow,0,"broken event order");
            ThimbleService(RidgeCombatRules.Original);
            ThimbleService(RidgeCombatRules.District);
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} rule identity, Original bytes, District impacts, repair and endpoint privacy");
        }
    }
}
