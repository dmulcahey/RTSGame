#nullable enable
using System;
using System.IO;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void RejectSeat(Action read,string why)
        {
            try { read(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Accepted " + why);
        }
        private static DuelView DecodeSeat(byte[] packet,DuelView? previous=null)
        {
            using var bytes=new MemoryStream(packet);
            using var reader=new BinaryReader(bytes);
            Require(reader.ReadByte()==DuelWire.Playing,"Missing seat marker");
            var decoded=DuelWire.ReadView(reader,previous);
            Require(bytes.Position==bytes.Length,"Trailing seat data");
            return decoded;
        }

        // Exercise the two full-width owner roster counts independently of
        // per-actor orders. This is a detached codec fixture.
        internal static void RosterCounts()
        {
            var fixture=CapacityGame(CapacityRules(("bunks",8),("fog",0)),solo:false);
            CapacityStart(fixture);
            fixture.StageScaleDuel();
            int limit=Math.Min(RidgeCapacity.Mobile,RidgeCapacity.Sites*fixture.Config.Bunks);
            int posts=(limit+fixture.Config.Bunks-1)/fixture.Config.Bunks;
            fixture.CapacityFixture(0,Hull.Depot,posts-1);
            var view=fixture.View(0);
            var sites=view.Units.Where(c=>c.Seat==0 && RidgeShelter.Post(c.Kind)).ToArray();
            Require(sites.Length>=posts,"Not enough resident posts");
            var hq=sites.First(c=>c.Kind==Hull.Base);
            hq.Product=Hull.Worker;
            hq.Maintain=RidgeCapacity.Mobile;
            view.Residents=Enumerable.Range(0,limit).Select(i=>new Resident {
                Id=0x14253647+i,Host=sites[i/view.Config.Bunks].Id,Kind=Hull.Worker,Health=100,Maximum=100,
                Crew=new CrewInfo { Lineage=0x14253647+i,Members=CrewInfo.Size,Originals=CrewInfo.Size }
            }).ToArray();
            var frame=SeatPacket(view,out var full);
            bool SameRoster(DuelView decoded) =>
                decoded.Units.Single(c=>c.Id==hq.Id).Maintain==hq.Maintain &&
                decoded.Residents.SequenceEqual(view.Residents);
            Require(SameRoster(full),"Owner count truncated");
            using var encoder=new ReportChanges();
            var receiver=new DuelTransport.Receiver();
            DuelView Deliver(long revision,DuelView? previous)
            {
                using var body=new MemoryStream();
                using var packed=new MemoryStream();
                using var output=new BinaryWriter(body);
                DuelTransport.WriteReport(output,1,revision,view,view.Events.ToArray(),0,Array.Empty<(long,RidgeOrderResult)>());
                var packet=encoder.Select(body,packed,1,view.Seat,revision,previous==null ? 0 : 1,true);
                if (previous!=null) Require(packed.Length==0,"Roster change compressed the complete report");
                using var input=new BinaryReader(new MemoryStream(packet.ToArray(),false));
                Require(input.ReadByte()==(previous==null ? DuelTransport.Gzip : DuelTransport.Changes),
                    "Wrong roster delivery path");
                var next=previous==null ? receiver.Unpack(input,null,out _) : receiver.Update(input,previous);
                Require(next!=null && SameRoster(next) && input.BaseStream.Position==packet.Length,
                    "Full or changed roster drift");
                return next!;
            }
            var first=Deliver(1,null);
            hq.Maintain--;
            { var updatedRow=view.Residents[view.Residents.Length-1]; updatedRow.Leaving=true; view.Residents[view.Residents.Length-1]=updatedRow; }
            var second=Deliver(2,first);
            hq.Maintain++;
            { var updatedRow=view.Residents[view.Residents.Length-1]; updatedRow.Leaving=false; view.Residents[view.Residents.Length-1]=updatedRow; }
            _=Deliver(3,second);
            Require(second.Units.Single(c=>c.Id==hq.Id).Maintain==RidgeCapacity.Mobile-1 &&
                second.Residents[^1].Leaving,"Delayed change mutated the newer publication");
            hq.Maintain--;
            { var updatedRow=view.Residents[view.Residents.Length-1]; updatedRow.Leaving=true; view.Residents[view.Residents.Length-1]=updatedRow; }
            Require(first.Units.Single(c=>c.Id==hq.Id).Maintain==RidgeCapacity.Mobile &&
                !first.Residents[^1].Leaving,"Changed the baseline report");
            int target=frame.Zip(SeatPacket(view)).TakeWhile(pair=>pair.First==pair.Second).Count();
            int residents=frame.AsSpan().IndexOf(BitConverter.GetBytes(view.Residents[0].Id))-sizeof(int);
            Require(BitConverter.ToInt32(frame,target)==RidgeCapacity.Mobile &&
                BitConverter.ToInt32(frame,residents)==limit,"Expected full-width roster counts");
            foreach (int offset in new[]{target,residents})
            foreach (int value in new[]{-1,RidgeCapacity.Mobile+1,int.MaxValue})
            {
                var invalid=(byte[])frame.Clone();
                BitConverter.GetBytes(value).CopyTo(invalid,offset);
                RejectSeat(()=>DecodeSeat(invalid),"out-of-range roster count");
            }
            hq.Maintain=RidgeCapacity.Mobile+1;
            RejectSeat(()=>SeatPacket(view),"oversized production target");
            hq.Maintain=RidgeCapacity.Mobile;
            view.Residents=new Resident[RidgeCapacity.Mobile+1];
            RejectSeat(()=>SeatPacket(view),"oversized resident roster");
            Console.WriteLine($"PASS raw, full, delayed delta and invalid bounds for {limit} residents and {hq.Maintain} maintained units");
        }

        // SCALE owns this detached packet control. Interleaved hosts must
        // retain separate loads and ramps without rescanning the report.
        private static void ResidentManifests()
        {
            const int owner=1;
            var game=CapacityGame(CapacityRules(("bunks",2),("ferryCapacity",3),("fog",0)),solo:false);
            CapacityStart(game);
            var chart=game.View(owner).Layout;
            int Ship(int bank)=>game.StageEstuary(owner,Hull.Ferry,FleetLanding(chart,bank).LandingBerth);
            int ship=Ship(0), other=Ship(1);
            var view=game.View(owner);
            int home=view.Units.Single(c=>c.Kind==Hull.Base && c.Seat==owner).Id;
            int enemy=view.Units.Single(c=>c.Kind==Hull.Base && c.Seat!=owner).Id;
            int id=int.MaxValue;
            Resident Rider(int host,Hull kind,int slot=0,int ramp=0)=>new Resident {
                Id=id,Host=host,Kind=kind,Health=1,Maximum=1,DeckSlot=slot,Ramp=ramp,
                Crew=new CrewInfo{Lineage=id--,Members=CrewInfo.Size,Originals=CrewInfo.Size}
            };
            int last=RidgeGangway.Stations;
            int ramp=RidgeGangway.Length(view.Own,last-1,chart.Scale);
            var rows=new[]{Rider(ship,Hull.Heavy,1),Rider(home,Hull.Heavy),Rider(other,Hull.Worker,last,ramp),
                Rider(home,Hull.Heavy),Rider(ship,Hull.Worker,last,ramp)};
            view.Residents=rows;
            SeatPacket(view,out var valid);
            var work=valid.Selection.MembershipWork;
            Require(valid.Residents.SequenceEqual(rows) && work.Builds==1 && work.Rows<=2*valid.Units.Length,
                "Lost residents or rebuilt the contact index for each host");
            void Bad(Resident row,string reason)
            {
                view.Residents=rows[..^1].Append(row).ToArray();
                RejectSeat(()=>SeatPacket(view,out _,valid),reason);
            }
            var duplicate=rows[^1];
            duplicate.Id=rows[1].Id;
            Bad(duplicate,"duplicate resident across hosts");
            duplicate.Id=home;
            Bad(duplicate,"resident also present as a contact");
            Bad(Rider(rows[0].Id,Hull.Worker),"nested resident host");
            Bad(Rider(enemy,Hull.Worker),"foreign host");
            Bad(Rider(home,Hull.Worker),"overbooked bunks");
            Bad(Rider(ship,Hull.Thimble,last),"ineligible freight");
            Bad(Rider(ship,Hull.Heavy,last),"overweight ferry");
            Bad(Rider(ship,Hull.Worker,1),"occupied deck station");
            Bad(Rider(other,Hull.Worker,1,1),"second simultaneous rider on a ramp");
            Bad(Rider(ship,Hull.Worker,last,ramp+1),"rider past the end of its ramp");
            Bad(Rider(ship,Hull.Worker,last+1),"station beyond the deck");
            Bad(Rider(ship,Hull.Worker),"rider missing a station");
        }

        // Real deployment, paused practice history and two independent seat
        // reports. Mutation cases below edit only disposable report copies.
        internal static void ScaleWire()
        {
            static byte[] Frame(Directive command)
            {
                using var bytes=new MemoryStream();
                using var writer=new BinaryWriter(bytes);
                DirectiveCodec.Write(writer,command);
                return bytes.ToArray();
            }
            static bool Same(RidgeSite a,RidgeSite b) =>
                a.Id==b.Id && a.Kind==b.Kind && a.Seat==b.Seat &&
                a.X==b.X && a.Y==b.Y && a.Heading==b.Heading && a.HalfX==b.HalfX && a.HalfY==b.HalfY &&
                a.LocalHalfX==b.LocalHalfX && a.LocalHalfY==b.LocalHalfY;

            Scenario.Isolated(RosterCounts);
            Scenario.Isolated(ResidentManifests);

            const int seed=905595137;
            // Opposing starts have disjoint territories. Refuse both a
            // rival location and a second crew member's occupied position.
            var openingGame=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            using(var attempts=Scenario.Record(openingGame,1,1))
            {
                var west=openingGame.View(0);
                var east=openingGame.View(1);
                var mover=east.Units.First(c=>c.Kind==Hull.Worker);
                var rival=west.Units.First(c=>c.Kind==Hull.Worker);
                var occupied=east.Units.First(c=>c.Kind==Hull.Worker && c.Id!=mover.Id);
                var packets=new[]{SeatPacket(west),SeatPacket(east)};
                Require(!east.Layout.InHomeland(east.HomePad,rival.X,rival.Y) &&
                    east.Layout.InHomeland(east.HomePad,occupied.X,occupied.Y),"Unrepresentative crew sites");
                foreach(var point in new[]{rival,occupied})
                    Require(!RidgeHomestead.CanPlaceCrew(east,mover.Id,point.X,point.Y) &&
                        !openingGame.Apply(1,new Directive(Maneuver.FoundHome,mover.Id,point.X,point.Y,flags:OrderFlags.Exact)),
                        "Illegal crew placement accepted");
                var retry=RecordedMatch.Decode(attempts.Capture().Encode()).Fork(0);
                var restoredStart=Duel.RestoreState(openingGame.SaveState());
                foreach(var candidate in new[]{openingGame,retry,restoredStart})
                foreach(int seat in new[]{0,1})
                {
                    var startPacket=SeatPacket(candidate.View(seat));
                    var report=DecodeSeat(startPacket);
                    Require(packets[seat].SequenceEqual(startPacket) && report.Plan==0 &&
                        report.Units.All(c=>c.Seat==seat) && report.Layout.Structures.All(s=>s.Seat==seat),
                        "Refused crew move altered or disclosed private deployment");
                }
                Require(openingGame.Apply(0,Ready) && openingGame.Apply(1,Ready) && openingGame.AllActiveSeatsReady,
                    "Refused crew move blocked a legal start");
            }

            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,Preset((RidgeConfig.FogIndex,0)),false,
                RidgeMap.Generate(seed),7);
            using var recording=Scenario.Record(game,1,1,watch:true);
            var start=game.View(0);
            var opening=RidgeHomestead.FoundingHQ(start,0)!;
            var undisclosed=SeatPacket(game.View(1));
            int heading=new[]{137,31,3599,1800}.First(h=>RidgeHomestead.Survey(start,opening.X,opening.Y,h).Allowed);
            var rotate=new Directive(Maneuver.FoundHome,0,opening.X,opening.Y,heading);
            Require(game.Apply(0,rotate) && undisclosed.SequenceEqual(SeatPacket(game.View(1))),"Opening angle leaked");
            var choices=game.View(0);
            var crew=choices.Units.First(c=>c.Kind==Hull.Worker &&
                RidgeHomestead.CanPlaceCrew(choices,c.Id,c.X+1,c.Y));
            var place=new Directive(Maneuver.FoundHome,crew.Id,crew.X+1,crew.Y,flags:OrderFlags.Exact);
            Require(DirectiveCodec.RidgeFrame(place,false) &&
                game.Apply(0,place) && Actor(game,0,crew.Id).X==place.X &&
                undisclosed.SequenceEqual(SeatPacket(game.View(1))),"Private exact crew placement failed");
            var chart=choices.Layout;
            int field=FieldSlot(chart);
            Require(field>=0,"Missing surveyed field project for the deployment refusal");
            var span=RidgeBridgePermit.Place(chart,crew.Id,field,chart.SpanNearY(field),chart.SpanFarY(field));
            Require(!game.Apply(0,span),"Crossing constructed before deployment");
            Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Scaled deployment");
            game.Step();
            var worker=game.View(0).Units.First(c=>c.Seat==0 && c.Kind==Hull.Worker);
            var march=new Directive(Maneuver.March,worker.Id,worker.X+2100,worker.Y,183,OrderFlags.Direct|OrderFlags.Exact);
            var tail=new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,3599,OrderFlags.Cautious|OrderFlags.Append);
            Require(game.Apply(0,march) && game.Apply(0,tail),"Could not queue a second destination");
            var refused=new Directive(Maneuver.March,worker.Id,worker.X,worker.Y,flags:OrderFlags.Direct|OrderFlags.Cautious);
            Require(!game.Apply(0,refused),"Incompatible policies executed");

            var local=game.View(0);
            var packet=SeatPacket(local);
            var owner=DecodeSeat(packet);
            var stale=(byte[])packet.Clone();
            stale[sizeof(byte)+5*sizeof(int)]=(byte)Arena.Ridge;
            RejectSeat(()=>DecodeSeat(stale,owner),"missing physical report tag during a match");
            var current=owner.Units.Single(c=>c.Id==worker.Id);
            Require(owner.Units.All(c=>c.Scale.PhysicalRevision==owner.Layout.Scale.PhysicalRevision &&
                c.Faction==(c.Seat==owner.Seat ? owner.Own : owner.FactionOf(c.Seat))) &&
                current.Flags==march.Flags && current.Orders.Single().Equals(tail),"Lost owner intent");
            foreach(var site in local.Layout.Structures)
                Require(Same(site,owner.Layout.Structures.Single(s=>s.Id==site.Id)),"Incorrect reconstructed footprint");
            Require(owner.Layout.Structures.Single(s=>s.Id==opening.Id).Heading==heading,"Wrong oriented base");
            var remote=game.View(1);
            var guest=SeatPacket(remote);
            var visible=remote.Units.Single(c=>c.Id==worker.Id);
            Require(visible.Orders.Length==0 && visible.Flags==0 && visible.PlannedHeading==0,"Intent escaped projection");
            visible.Maintain=RidgeCapacity.Mobile;
            visible.Flags=march.Flags;
            visible.Orders=new[]{tail};
            visible.PlannedHeading=2719;
            visible.GridMode=1;
            visible.Lab=new RidgeStudy { Id=1,Left=3,Total=5,Paid=12,PaidRare=8 };
            Require(SeatPacket(remote).SequenceEqual(guest),"Writer exposed hidden commands, lab or reservations");
            var spectator=DecodeSeat(guest);
            Require(spectator.Units.Single(c=>c.Id==opening.Id).Heading==heading &&
                spectator.Units.Single(c=>c.Id==worker.Id).Orders.Length==0,"Public orientation or private queue missing filter");
            // Feed the writer a richer observer contact. A reserved bay is
            // private until actual assembly begins, even on a visible host.
            var observer=game.View(1);
            var producer=observer.Units.Single(c=>c.Id==opening.Id);
            producer.Kind=Hull.Substation;
            var empty=SeatPacket(observer);
            producer.Bay=1;
            producer.PlannedX=producer.X+7654;
            producer.PlannedY=producer.Y;
            producer.PlannedHeading=1564;
            producer.QueueTotal=producer.QueueTicks=20;
            Require(SeatPacket(observer).SequenceEqual(empty),"Exposed paid reservation");
            --producer.QueueTicks;
            Require(!SeatPacket(observer).SequenceEqual(empty),"Concealed started assembly");
            using(var stream=new MemoryStream())
            {
                using var writer=new BinaryWriter(stream);
                DuelWire.WriteView(writer,local,local.ConfigRevision);
                var delta=DecodeSeat(stream.ToArray(),owner);
                Require(delta.Layout.Structures.All(a=>owner.Layout.Structures.Any(b=>Same(a,b))),
                    "A skipped report lost scaled sites");
            }

            var bytesTail=Frame(tail);
            int at=packet.AsSpan().IndexOf(bytesTail);
            Require(at>=sizeof(ushort) && bytesTail.Length==DuelWire.OrderBytes &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(at-sizeof(ushort)))==1,
                "Expected one fixed-size queue frame with a 16-bit count");
            var tooMany=packet.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(
                tooMany.AsSpan(at-sizeof(ushort)),checked((ushort)(DirectiveCodec.QueueLimit+1)));
            RejectSeat(()=>DecodeSeat(tooMany),"owner queue count over the archive budget");
            foreach(var invalid in new[] {
                new Directive(tail.Action,worker.Id+1,tail.X,tail.Y,tail.Heading,tail.Flags),
                new Directive(tail.Action,worker.Id,tail.X,tail.Y,3600,tail.Flags),
                new Directive(tail.Action,worker.Id,tail.X,tail.Y,0,(OrderFlags)128),
                new Directive(tail.Action,worker.Id,int.MinValue,tail.Y,0,tail.Flags),
                new Directive(Maneuver.Step,worker.Id,flags:OrderFlags.Append) })
            {
                var changed=packet.ToArray();
                Frame(invalid).CopyTo(changed,at);
                RejectSeat(()=>DecodeSeat(changed),"invalid queued directive");
            }

            var plan=new PlanRow {Revision=local.ConfigRevision};
            plan.Orders.Add(span);
            var draft=PlanRow.Encode(new[]{plan});
            Require(PlanRow.Read(new BinaryReader(new MemoryStream(draft))).Single().Orders.Single().Equals(span),
                "Private plan lost a bank");
            var retired=(byte[])draft.Clone();
            retired[0]=1; // A bare row count has no private-format marker.
            Require(retired[0]!=draft[0], "Missing private plan marker on a valid row");
            RejectSeat(()=>PlanRow.Read(new BinaryReader(new MemoryStream(retired))),"unmarked private plan");
            var invalidDraft=(byte[])draft.Clone();
            Frame(new Directive(Maneuver.March,worker.Id,int.MinValue,0,heading:1)).CopyTo(invalidDraft,
                invalidDraft.Length-DirectiveCodec.Size);
            RejectSeat(()=>PlanRow.Read(new BinaryReader(new MemoryStream(invalidDraft))),"invalid extended plan coordinates");
            Require(DirectiveCodec.RidgeFrame(span,false) &&
                !DirectiveCodec.RidgeFrame(new Directive(Maneuver.SiteBridge,worker.Id,field,span.Y,0,OrderFlags.Exact,
                    span.X2,int.MinValue),false) &&
                !DirectiveCodec.ValidExtension(new Directive(Maneuver.Commit,1,heading:5)) &&
                !DirectiveCodec.ValidExtension(new Directive(Maneuver.Train,worker.Id,(int)Hull.Worker,
                    flags:OrderFlags.Exact,x2:10,y2:20)) &&
                !DirectiveCodec.ValidExtension(new Directive(Maneuver.March,worker.Id,flags:OrderFlags.Direct|OrderFlags.Cautious)),
                "Extension bounds or authority");

            var saved=recording.Capture();
            var historyBytes=saved.Encode();
            var reopened=RecordedMatch.Decode(historyBytes);
            reopened.Verify();
            var restored=reopened.Fork(game.Tick);
            Require(reopened.SourceVersion==RecordedMatch.FileVersion && reopened.StateVersion==Duel.StateFormat && historyBytes.SequenceEqual(reopened.Encode()) &&
                reopened.Input(0).Order.Equals(rotate) && reopened.Inputs.Any(input=>input.Order.Equals(tail)) &&
                reopened.Inputs.Any(input=>input.Order.Equals(refused) && !input.Accepted) &&
                reopened.Inputs.Any(input=>input.Order.Equals(span) && !input.Accepted) &&
                restored.SaveState().SequenceEqual(game.SaveState()) &&
                SeatPacket(restored.View(0)).SequenceEqual(packet) && SeatPacket(restored.View(1)).SequenceEqual(guest),
                "Scaled replay, order boundary, snapshot or observer drift");
            reopened.Window(0,game.Tick).Verify();
            const string script=@"{""version"":3,""tick"":1,
                ""actors"":{""crew"":{""kind"":""Worker"",""seat"":0,""index"":0}},
                ""steps"":[
                    {""expect"":{""crew.orders"":1,""crew.order.Heading"":3599,
                        ""crew.order.Flags"":[""Append"",""Cautious""],""crew.lab.Id"":0}},
                    {""remember"":{""x"":""crew.X"",""y"":""crew.Y"",""bearing"":""crew.order.Heading""}},
                    {""order"":{""action"":""March"",""unit"":""crew"",""x"":""$x"",""y"":""$y"",
                        ""heading"":""$bearing"",""flags"":[""Append"",""Direct""],""x2"":0,""y2"":0}},
                    {""expect"":{""crew.orders"":2}},{""perspective"":1},{""expect"":{""crew.orders"":0}}
                ]}";
            var scriptBranch=ScenarioScript.Run(script,reopened);
            Require(scriptBranch.Input(0).Order.Heading==3599 &&
                scriptBranch.Input(0).Order.Flags==(OrderFlags.Append|OrderFlags.Direct),"Script lost order extension");
            RecordedMatch.Decode(scriptBranch.Encode()).Verify();
            RejectSeat(()=>ScenarioScript.Assertions(script.Replace(@"""$bearing""","3600")),"script bearing overflow");
            RejectSeat(()=>ScenarioScript.Assertions(script.Replace(@"""Append"",""Direct""",@"""Direct"",""Cautious""")),
                "conflicting script policies");
            // The rival of a solo game has no network seat. Start solo practice
            // only after both reports of the actual pair have been verified.
            var practice=reopened.Practice(game.Tick);
            using var paused=Scenario.Record(practice,1,1);
            Require(practice.Apply(0,new Directive(Maneuver.Pause,1)) && practice.Paused,"Pause at order boundary");
            var solo=paused.Capture();
            solo.Verify();
            var folder=Directory.CreateTempSubdirectory("Crossing-ScaleWire-");
            try
            {
                static string Physical(DirectoryInfo d) => d.LinkTarget!=null ? d.ResolveLinkTarget(true)!.FullName :
                    d.Parent==null ? d.FullName : Path.Combine(Physical(d.Parent),d.Name);
                var library=new MatchLibrary(Path.Combine(Physical(folder),"matches"));
                var row=library.Store("Pause before crossing",solo,new[]{plan});
                var listed=library.List().Single();
                Require(listed.CanResume && listed.Draft.Single().Orders.Single().Equals(span),"Lost paused draft");
                var fromDisk=library.Read(row.Id);
                var resumed=fromDisk.Fork(fromDisk.EndTick);
                using var continuation=resumed.Continue(fromDisk);
                Require(resumed.Apply(0,new Directive(Maneuver.Pause)) && practice.Paused,"Resume changed the origin");
                resumed.Step();
                continuation.Capture().Verify();
                Require(library.Read(row.Id).Encode().SequenceEqual(solo.Encode()),"Resume rewrote the original");
            }
            finally { folder.Delete(true); }
            Console.WriteLine($"PASS {NetworkChecks.WireLabel} owner intent and public orientation, current history, private draft and isolated resume");
        }
    }
}
