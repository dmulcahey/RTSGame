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
        private static void ThimbleService()
        {
            const int seat=1, loss=1;
            var board=RidgeMap.Generate(ScenarioRules.DefaultSeed);
            var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:board);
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
            Require(copy.Events.Single(e=>e.Target==id).Equals(patch) &&
                saved.SequenceEqual(resumed.SaveState()) &&
                bytes.SequenceEqual(SeatPacket(resumed.View(seat))) &&
                !ShelterPacket(resumed,1-seat).Events.Any(e=>e.Target==id && e.Repaired>0),
                "Self-service lost or disclosed across save or delivery");
            var split=patch;
            split.TX^=1;
            RejectRecording(()=>SeatPacket(view.WithEvents(new[]{split})),"self-service across distinct positions");
            Console.WriteLine("PASS staged damaged Thimble, self-service, save and private packet");
        }

        // Link owns the physical seat packet. Start from real gameplay, then
        // mutate detached event rows to check the writer and reader independently.
        // Revisit the expected offsets when the protocol changes.
        internal static void CombatWire()
        {
            NetworkChecks.CheckWireLabel();
            TransitWire();
            var first=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore).View(0);
            var quiet=SeatPacket(first,out var opening);
            Require(opening.Events.Length==0 && opening.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial,
                "Quiet opening lost the configured projectile speed");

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
            Read(quiet,opening);

            DuelView Events(params BattleEvent[] events)
            {
                var view=opening.WithEvents(events);
                view.EventSerial=events[^1].Serial;
                return view;
            }
            var target=opening.Units.First(c=>c.Seat==opening.Seat && c.Kind==Hull.Base);
            var worker=opening.Units.First(c=>c.Seat==opening.Seat && c.Kind==Hull.Worker);
            var hit=new BattleEvent { Serial=1, Tick=opening.Tick, Source=-1, Target=target.Id,
                X=target.X, Y=target.Y, TX=target.X, TY=target.Y, Damage=1 };
            var repair=new BattleEvent { Serial=2, Tick=opening.Tick, Source=worker.Id, Target=target.Id,
                X=worker.X, Y=worker.Y, TX=target.X, TY=target.Y, Repaired=1 };
            // Grounded events encode serial, tick, source, target, endpoints,
            // damage, lethal, repair amount, outcome, phase, launch link and heights.
            const int row=2*sizeof(long)+11*sizeof(int)+3*sizeof(byte);
            const int outcomeOffset=sizeof(long)+9*sizeof(int)+sizeof(byte);
            RejectRecording(()=>Write(Events(hit)),"hull damage without an outcome");
            hit.Outcome=RidgeImpactOutcome.Hull;
            var stopped=hit;
            stopped.Serial=3;
            stopped.Damage=0;
            stopped.Outcome=RidgeImpactOutcome.ZeroHull;
            RejectRecording(()=>Write(opening.WithEvents(new[]{hit})),"writer inferred a missing event cursor");
            var mixed=Events(hit,repair,stopped);
            var full=SeatPacket(mixed,out var copy);
            Require(full.Length==quiet.Length+3*row && copy.Events.SequenceEqual(mixed.Events) &&
                full[quiet.Length+outcomeOffset]==(byte)RidgeImpactOutcome.Hull &&
                full[quiet.Length+row+outcomeOffset]==(byte)RidgeImpactOutcome.None &&
                full[quiet.Length+2*row+outcomeOffset]==(byte)RidgeImpactOutcome.ZeroHull,
                "Altered ordered impact, repair or hidden endpoint");
            var misplaced=repair;
            misplaced.Y=opening.Layout.Top-1;
            RejectRecording(()=>Write(Events(misplaced)),"repair above survey");
            var wrong=repair;
            wrong.Outcome=RidgeImpactOutcome.Hull;
            RejectRecording(()=>Write(Events(wrong)),"repair carrying an impact outcome");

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
                RejectRecording(()=>Write(Events(bad)),"zero damage with "+outcome);
                Corrupt(full.Length-row+outcomeOffset,(byte)outcome,"zero damage read as "+outcome);
            }
            Corrupt(quiet.Length+row+outcomeOffset,(byte)RidgeImpactOutcome.Hull,"repair with impact outcome");
            Corrupt(quiet.Length+outcomeOffset,(byte)RidgeImpactOutcome.ZeroHull,"hull damage as zero");
            var leaked=stopped;
            leaked.X^=1;
            RejectRecording(()=>Write(Events(leaked)),"disclosed hidden muzzle");
            int x=full.Length-row+sizeof(long)+3*sizeof(int);
            Corrupt(x,(byte)(full[x]^1),"disclosed hidden muzzle in report");
            Corrupt(full.Length-row+sizeof(long)+8*sizeof(int),1,"lethal zero hull");
            Corrupt(full.Length-row,0,"broken event order");
            ThimbleService();
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} Grounded impacts, repair and endpoint privacy");
        }
    }
}
