#nullable enable
using System;
using System.Linq;
using Capacity = Crossing.RidgeCapacity;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RidgeScaleResolutionChecks()
        {
            var basis = RidgeScale.Default;
            var keys = basis.All.Select(d => d.Key);
            Require(keys.Distinct(StringComparer.Ordinal).Count() == basis.All.Count, "Scale identities overlap");
            foreach (var side in Enum.GetValues<Side>())
            foreach (var kind in Enum.GetValues<Hull>())
            {
                var designs = basis.All.Where(d => d.Kind == kind && d.Faction == side).ToArray();
                if (!RidgeDesigns.Supports(side,kind))
                {
                    Require(designs.Length == 0, "Extra faction role " + kind);
                    continue;
                }
                var d = designs.Single();
                Require(d.Equals(basis.For(side,kind)) && d.Equals(RidgeScale.Get(d.Key)) &&
                    d.Equals(RidgeScale.For(side,kind)), "Scale role drift " + d.Key);
            }
            foreach (var d in basis.All)
            {
                var up = basis.With(new RidgeScaleEdit(d.Key,d.Width+17,d.Depth+19,d.Height+23));
                var size = up.Get(d.Key);
                Require(size.Width == d.Width+17 && size.Depth == d.Depth+19 && size.Height == d.Height+23 &&
                    size.HalfX == (size.Width+1)/2 && size.HalfY == (size.Depth+1)/2 &&
                    size.SourceWidth == d.SourceWidth && size.SourceDepth == d.SourceDepth &&
                    size.SourceHeight == d.SourceHeight && size.ScaleY == (float)size.Height/d.SourceHeight &&
                    size.ScaleZ == (float)size.Depth/d.SourceDepth && size.ScaleX == (float)size.Width/d.SourceWidth,
                    "Derived dimensions or native frame drift " + d.Key);
                bool paired = d.Kind is Hull.Tower or Hull.Base or Hull.Depot or Hull.Dock;
                foreach (var other in basis.All)
                {
                    if (other.Key == d.Key) continue;
                    var next = up.Get(other.Key);
                    Require(paired && other.Kind == d.Kind
                        ? next.Width == size.Width && next.Depth == size.Depth && next.Height == other.Height
                        : next.Equals(other), "Unrelated fit changed " + other.Key);
                }
                var back = up.With(new RidgeScaleEdit(d.Key,d.Width,d.Depth,d.Height));
                Require(back.PhysicalRevision == basis.PhysicalRevision && back.All.SequenceEqual(basis.All) &&
                    basis.Get(d.Key).Equals(d), "Reset did not restore source " + d.Key);
            }
            ScaleBoundary(basis);
            ScaleInputs(basis);
            ScaleAdmission(basis);
            FormationDestinations();
            Console.WriteLine($"PASS {basis.All.Count} scale keys, all faction roles, paired pads, Heavy bounds and isolated admission");
        }

        private static void ScaleBoundary(RidgeScaleSnapshot basis)
        {
            const string cu = "CU-Heavy", fs = "FS-Heavy";
            var initial = basis.With(new RidgeScaleEdit(cu,1450,1860,1000),new RidgeScaleEdit(fs,1520,1950,980));
            var tied = initial.With(new RidgeScaleEdit(cu,width:1600));
            var larger = tied.With(new RidgeScaleEdit(cu,width:1700));
            var reset = larger.With(new RidgeScaleEdit(cu,width:1450));
            foreach (var (scale,own,shared) in new[] {(initial,1300,1350),(tied,1350,1350),(larger,1400,1400),(reset,1300,1350)})
            {
                Require(RidgeScale.Sweep(scale.Get(cu)) == own && RidgeScale.Sweep(scale.Get(fs)) == 1350 &&
                    scale.Sweep(Hull.Heavy) == shared && scale.Wall(Hull.Heavy) == shared+100 &&
                    scale.Service(Hull.Heavy) == shared+100+RidgeSite.Access-RidgeLayout.Clearance &&
                    scale.Gap(Hull.Heavy,Hull.Heavy) == 2*shared+100 &&
                    scale.Get(fs).Equals(initial.Get(fs)) && scale.Get(cu).Height == 1000,
                    "Shared Heavy clearance or faction-specific surface drift");
                Require(scale.Gap(Hull.Lead,Hull.Lead) == Duel.Gap(Hull.Lead,Hull.Lead) &&
                    scale.Gap(Hull.Ferry,Hull.Ferry) == Duel.Gap(Hull.Ferry,Hull.Ferry),
                    "Ship or lead changed with a ground chassis");
            }
            var convoy = initial.Get("CU-Procession");
            var longer = initial.With(new RidgeScaleEdit(convoy.Key,depth:convoy.Depth+3000));
            Require(longer.Radius(Hull.Procession) > initial.Radius(Hull.Procession) &&
                longer.Wall(Hull.Procession) == longer.Radius(Hull.Procession) &&
                longer.Gap(Hull.Procession,Hull.Worker) > initial.Gap(Hull.Procession,Hull.Worker) &&
                reset.PhysicalRevision == initial.PhysicalRevision &&
                tied.PhysicalRevision != initial.PhysicalRevision && initial.Get(cu).Width == 1450,
                "Stale convoy radius or branch contamination");
        }

        private static void InvalidScale(Action test)
        {
            try { test(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Invalid scale input accepted.");
        }

        private static void ScaleInputs(RidgeScaleSnapshot basis)
        {
            var start = basis.PhysicalRevision;
            InvalidScale(() => basis.With(new RidgeScaleEdit("missing",width:123)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("CU-Tower",width:0)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("CU-Tower",width:int.MaxValue-1,depth:int.MaxValue-1)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("CU-Tower",depth:9),new RidgeScaleEdit("FS-Tower",depth:10)));
            InvalidScale(() => basis.With(new RidgeScaleEdit("FS-Heavy",depth:9),new RidgeScaleEdit("FS-Heavy",height:10)));
            InvalidScale(() => basis.WithFits(new RidgeScaleFit("CU-Base/gun","Elevation","",RidgeFitPolicy.Battery,null,null,null)));
            InvalidScale(() => basis.WithFits(new RidgeScaleFit("CU-Base/gun/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null)));
            var mounted = basis.WithFits(new RidgeScaleFit("CU-Base/gun","Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var fitted = mounted.With(new RidgeScaleEdit("CU-Base/gun",width:1234));
            Require(fitted.PhysicalRevision == start && fitted.PresentationRevision != mounted.PresentationRevision &&
                mounted.Component("CU-Base/gun").Width == null && fitted.Component("CU-Base/gun").Width == 1234 &&
                basis.PhysicalRevision == start, "Cosmetic edit invalidated physical state");
            const string tower="CU-Tower/gun";
            var towerFit=basis.WithFits(new RidgeScaleFit(tower,"Elevation","Muzzle",RidgeFitPolicy.Battery,null,null,null));
            var lowered=towerFit.With(new RidgeScaleEdit(tower,socketY:-12));
            var restored=lowered.With(new RidgeScaleEdit(tower,socketY:0));
            Require(lowered.PhysicalRevision==start && towerFit.PresentationRevision!=lowered.PresentationRevision &&
                restored.PresentationRevision==towerFit.PresentationRevision && towerFit.Component(tower).SocketY==0 &&
                lowered.With(new RidgeScaleEdit(tower,width:2200)).Component(tower).SocketY==-12,
                "Socket edit lost native offset, changed rules or failed to restore identity");
            InvalidScale(()=>mounted.With(new RidgeScaleEdit("CU-Base/gun",socketY:1)));
            InvalidScale(()=>towerFit.With(new RidgeScaleEdit(tower,socketY:int.MinValue)));
            InvalidScale(()=>towerFit.With(new RidgeScaleEdit("CU-Tower",socketY:0)));
        }

        private static void ScaleAdmission(RidgeScaleSnapshot basis)
        {
            InvalidScale(() => Capacity.Resolve(mobile:0));
            InvalidScale(() => Capacity.Resolve(mobile:Capacity.Mobile+1));
            InvalidScale(() => Capacity.Resolve(sites:Capacity.Sites+1));
            var limit = Capacity.Resolve(mobile:Capacity.Mobile-1);
            var fixture = basis.WithProfile(limit);
            Require(!basis.Profile.Compatible(limit.Identity) && !limit.Compatible("capacity/0") &&
                basis.PhysicalRevision != fixture.PhysicalRevision &&
                fixture.WithProfile(basis.Profile).PhysicalRevision == basis.PhysicalRevision &&
                limit.PlanBudget == limit.Mobile*PlanRow.OrdersPerActor &&
                limit.Contacts == Capacity.Contacts-RidgeMap.Players &&
                limit.Walkers == Capacity.Walkers-RidgeMap.Players &&
                Capacity.Contacts == BattleEvent.HistoryLimit(true) && BattleEvent.Backlog >= Capacity.Contacts,
                "Physical profile or simulation history mismatch");
            Require(Capacity.Render.Apertures >= Capacity.Mobile && Capacity.Render.DrawBatch > 0 &&
                Capacity.Render.Walkers >= Capacity.Walkers && Capacity.Render.Contacts >= Capacity.Contacts &&
                Capacity.Render.Sites >= Capacity.Sites && Capacity.Render.Remembered >= Capacity.Remembered,
                "Render storage cannot hold the active population");
            Require(Capacity.Command.Orders >= Capacity.Default.PlanBudget &&
                Capacity.Save.Orders >= Capacity.Command.Orders && Capacity.Save.Orders <= PlanRow.EncodedOrders &&
                Capacity.Save.Contacts >= Capacity.Contacts && Capacity.Save.Queue >= Capacity.Queue &&
                Capacity.Save.Sites >= Capacity.Sites && Capacity.Save.Remembered >= Capacity.Remembered,
                "Saved plan or roster storage is too small");
            Require(Capacity.Remembered == byte.MaxValue && DirectiveCodec.QueueLimit == byte.MaxValue &&
                Capacity.Wire.Contacts >= Capacity.Contacts && Capacity.Wire.Mobile >= Capacity.Mobile &&
                Capacity.Wire.Sites >= Capacity.Sites &&
                Capacity.Wire.Remembered >= Capacity.Remembered && Capacity.Wire.Remembered <= byte.MaxValue &&
                Capacity.Wire.Orders >= Capacity.Command.Orders+1 && DuelWire.OrderBytes == DirectiveCodec.Size,
                "Report or plan plus Resume does not fit the wire format");

            // Embarked actors are absent from Units and already present in
            // Residents. A paid job remains occupied until cancellation.
            var manifest = new DuelView { Seat = 0, Config = limit.Settings(),
                Units = new[] { new Contact { Id=1, Health=1, Kind=Hull.Ferry },
                    new Contact { Id=2, Health=1, Kind=Hull.Base, Queued=1, Jobs=new[] {new Job { Id=1, Kind=Hull.Worker }} },
                    new Contact { Id=4, Health=1, Seat=1, Kind=Hull.Heavy } },
                Residents = new[] { new Resident { Id=3, Host=1, Health=1, Kind=Hull.Patrol } } };
            var manifestCount = RidgeRecruitment.From(manifest);
            Require(manifestCount.Mobile == 1 && manifestCount.Housed == 1 && manifestCount.Queued == 1 &&
                manifestCount.Occupied == 3 && Capacity.SiteCount(manifest) == 1, "Double-counted passenger or paid ticket");

            var config = limit.Settings(CapacityRules(("startAlloy",2000),("Worker.alloy",5)));
            var game = CapacityGame(config);
            using var record = Scenario.Record(game,2,1,seed:68231);
            CapacityStart(game);
            int hq = Own(game,0,Hull.Base).Id;
            var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            int free = limit.Mobile - RidgeRecruitment.From(game.View(0)).Occupied;
            for (int i=0; i<free; ++i) Scenario.Order(game,0,train);
            var at = game.View(0);
            int paid = at.Stock;
            int ticket = at.Units.Single(c => c.Id == hq).Jobs.Last().Id;
            Require(limit.Fits(at) && RidgeRecruitment.From(at).Full &&
                !Capacity.Resolve(mobile:limit.Mobile-1).Fits(at) &&
                !game.Apply(0,train) && game.View(0).Stock == paid &&
                RidgeRecruitment.From(game.View(0)).Occupied == limit.Mobile &&
                !game.View(1).Units.Any(c => c.Seat == 0 && c.Jobs.Length > 0),
                "Over-capacity admission changed payment, exposed jobs or truncated the roster");
            var cancel = new Directive(Maneuver.CancelJob,hq,ticket);
            Require(game.Apply(0,cancel) && !game.Apply(0,cancel) && game.View(0).Stock == paid+config.Price(Hull.Worker) &&
                game.Apply(0,train) && game.View(0).Stock == paid && RidgeConfig.Standard.Capacity == Capacity.Mobile &&
                Capacity.Default.Compatible(basis.Profile.Identity), "Fixture leaked, dropped payment or refunded twice");
        }
    }
}
