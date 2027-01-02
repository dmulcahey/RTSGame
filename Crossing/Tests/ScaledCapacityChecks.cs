#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Capacity = Crossing.RidgeCapacity;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Stage only the funding for the queue. Keep one extra purchase
        // funded so an empty treasury cannot pass the boundary check.
        internal void FundWorkerQueue(int seat, int purchases)
        {
            int needed = checked((purchases + 1) * Config.Price(Hull.Worker));
            if (stock[seat] >= needed) return;
            using var edit = new Scenario.Edit(this);
            stock[seat] = needed;
        }

        // The strip is deliberate staging for focused reports. Use real
        // clearances when filling the entire roster for both seats.
        private const int StripStart = 36000, StripPitch = 1950, StripRows = 11;

        // Only positions and the size of this test population are staged.
        // Use regular commands for admission, priority, refunds and studies.
        internal int[] CapacityFixture(int seat, Hull role, int count)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = CapacityFixtureSemanticCore(seat, role, count);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.CapacityFixturePreparation(tick, cursor, sha, seat, role, count, (int[])__semanticResult.Clone()));
            return __semanticResult;
        }

        private int[] CapacityFixtureSemanticCore(int seat, Hull role, int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            bool mobile = RidgeStats.Mobile(role);
            int step = mobile ? StripPitch : 13500;
            int startY = mobile ? layout.Bottom - 21000 : layout.Top + 7500;
            int southRows = 1 + (layout.Bottom - startY) / step;
            int rows = southRows + (mobile ? (startY - layout.Top) / step : 0);
            int maxColumns = 1 + (layout.Margin - StripStart) / step;
            if (count > (long)rows * maxColumns)
                throw new ArgumentOutOfRangeException(nameof(count), count, "Staged roster outside the survey");

            // Keep the established strip while it fits. Wider rosters can
            // use more columns, and mobiles can extend north of the original rows.
            int preferred = mobile ? Math.Max(12, 1 + (count - 1) / StripRows) : 12;
            int columns = Math.Clamp(preferred, 1 + (count - 1) / rows, maxColumns);
            int sign = seat == 0 ? -1 : 1;
            var ids = new int[count];
            using var edit = new Scenario.Edit(this);
            for (int i = 0; i < count; ++i)
            {
                int row = i / columns;
                int x = RidgeLayout.OriginX + sign * (StripStart + step * (i % columns));
                int y = startY + step * (row < southRows ? row : southRows - 1 - row);
                if (!layout.Contains(x, y)) throw new InvalidOperationException("Staged roster outside the survey");
                ids[i] = RidgeAdd(seat, role, (x, y)).Id;
            }
            RefreshBuildings();
            return ids;
        }

        // One hull per formation. Use staggered ranks as in StageWatchRoster.
        // The opposed marching control orders seat 0 right and seat 1 left.
        // Search inward from the corresponding edge, including routes over
        // the old axis. Only actual clearance can reject a lane.
        private (int X,int Y)[] StagedBank(int seat,Hull kind,int count,int travel)
        {
            int sign=seat==0 ? -1 : 1;
            int gap=Scale.Gap(kind,kind), half=gap/2;
            int rise=(int)Math.Ceiling(Math.Sqrt((long)gap*gap-(long)half*half));
            int start=layout.Margin-half;
            var crew=units.Where(u=>RidgeStats.Mobile(u.Kind)).ToArray();
            var positions=new (int X,int Y)[count];
            int next=0, rank=0;
            for(int y=layout.Bottom; y>=layout.Top && next<count; y-=rise,++rank)
            for(int dx=start-(rank%2)*half; dx>=travel-start && next<count; dx-=gap)
            {
                int x=RidgeLayout.OriginX+sign*dx;
                if(!RidgeConvoy.Fits(CurrentPassages,kind,x,y) ||
                    !ClearWatchLane(seat,kind,x,y,x-sign*travel,y)) continue;
                bool clear=true;
                foreach(var u in crew)
                {
                    long distance=Scale.Gap(u.Kind,kind);
                    if(Distance2(u,x,y)<distance*distance) { clear=false; break; }
                }
                if(clear) positions[next++]=(x,y);
            }
            if(next!=count)
                throw new InvalidOperationException($"Only {next}/{count} clear {kind} positions on seat {seat}.");
            return positions;
        }

        // Verify actual actors after staging against the production travel
        // query. A bad row offset or a missing obstacle must fail before play.
        private void CheckStagedBanks()
        {
            var grid=new CandidateGrid();
            grid.Build(this,RidgePhase.Travel);
            foreach(var u in units)
                if(RidgeStats.Mobile(u.Kind) && (!RidgeConvoy.Fits(CurrentPassages,u.Kind,u.MapX,u.MapY) ||
                    ConflictRows(u,u.X,u.Y,false,default,grid)!=null))
                    throw new InvalidOperationException($"Obstructed staged {u.Kind} {u.Id} at {u.MapX},{u.MapY}.");
        }

        private void StorageWorkers(int seat,int count)
        {
            using var edit=new Scenario.Edit(this);
            foreach(var point in StagedBank(seat,Hull.Worker,count,0))
                RidgeAdd(seat,Hull.Worker,point);
        }

        // Find legal foundations before changing the roster. Survey
        // samples are candidate centres, not gaps between parked buildings.
        private int StorageLots(RidgeSite[] lots,bool mixed)
        {
            var map=CurrentPassages;
            var tower=Scale.Site(Hull.Tower);
            var depot=Scale.Site(Hull.Depot);
            int cell=mixed ? Math.Max(Math.Max(tower.Width,tower.Depth),Math.Max(depot.Width,depot.Depth)) :
                Math.Max(tower.Width,tower.Depth);
            int left=RidgeLayout.OriginX-map.Margin,right=RidgeLayout.OriginX+map.Margin;
            const int step=RidgeMap.ReliefPitch/2;
            var crews=units.Where(u=>RidgeStats.Mobile(u.Kind)).ToArray();
            var occupied=new Dictionary<(int X,int Y),List<RidgeSite>>();
            int found=0;
            bool Overlaps(RidgeSite site,int column,int row)
            {
                for(int dy=-1;dy<=1;dy++)
                for(int dx=-1;dx<=1;dx++)
                    if(occupied.TryGetValue((column+dx,row+dy),out var prior) && prior.Any(site.Overlaps)) return true;
                return false;
            }

            void Pack(Hull kind,RidgeSize size,int end)
            {
                int inset=Math.Min(size.HalfX,size.HalfY),turns=size.HalfX==size.HalfY ? 1 : 2;
                for(int y=map.Bottom-inset;y>=map.Top+inset && found<end;y-=step)
                for(int x=left+inset;x<=right-inset && found<end;x+=step)
                {
                    int column=(x-left)/cell,row=(y-map.Top)/cell;
                    for(int turn=0;turn<turns;turn++)
                    {
                        var site=RidgeSiting.Site(map,0,0,kind,x,y,turn*900);
                        if(Overlaps(site,column,row) || !map.Fits(site) ||
                            crews.Any(u=>RidgeConvoy.Blocks(site,u.Kind,u.X,u.Y))) continue;
                        if(!occupied.TryGetValue((column,row),out var bucket))
                            occupied.Add((column,row),bucket=new List<RidgeSite>());
                        bucket.Add(site);
                        lots[found++]=site;
                        break;
                    }
                }
            }

            Pack(Hull.Tower,tower,mixed ? SeatCount : lots.Length);
            if(mixed && found==SeatCount) Pack(Hull.Depot,depot,lots.Length);
            return found;
        }

        internal void FillStorage(bool mixed=false)
        {
            if(!Participants.Paired || Config.Capacity!=Capacity.Mobile || Config.SiteLimit!=Capacity.Sites)
                throw new InvalidOperationException("Full storage requires the paired maximum mobile and site rules.");
            FillConfiguredStorage(mixed);
        }

        // Fill the admitted policy on actual ground. The stock transport
        // uses both installed site shapes, while the storage profile only
        // needs one authored shape for its independent codec contrast.
        internal void FillConfiguredStorage(bool mixed=false)
        {
            if(!Participants.Paired || !AllActiveSeatsReady || Config.Fog ||
                Config.BuildingLimit(Hull.Tower)<(mixed ? 1 : Config.SiteLimit) ||
                mixed && (Scale!=RidgeScale.Default || Config.BuildingLimit(Hull.Depot)<Config.SiteLimit-1))
                throw new InvalidOperationException("Storage fixture requires two ready seats, full visibility and admitted site types.");

            var sites=new int[SeatCount];
            var workers=new int[SeatCount];
            for(int seat=0;seat<SeatCount;++seat)
            {
                var view=View(seat);
                var crew=RidgeRecruitment.From(view);
                sites[seat]=Config.SiteLimit-Capacity.SiteCount(view);
                workers[seat]=Config.Capacity-crew.Live;
                if(sites[seat]<(mixed ? 1 : 0) || workers[seat]<0 || crew.Occupied!=crew.Live)
                    throw new InvalidOperationException($"Invalid opening roster claims for storage seat {seat}.");
            }
            var lots=new RidgeSite[checked(sites[0]+sites[1])];
            int found=StorageLots(lots,mixed);
            if(found!=lots.Length)
                throw new InvalidOperationException($"Only {found}/{lots.Length} nonoverlapping clear storage lots on survey {CurrentPassages.Code}.");

            using var edit=new Scenario.Edit(this);
            void Stage(int seat,RidgeSite site) => RidgeAdd(seat,site.Kind,(site.X,site.Y),heading:site.Heading);
            int next=mixed ? SeatCount : 0;
            for(int seat=0;seat<SeatCount;++seat)
            {
                if(mixed) Stage(seat,lots[seat]);
                for(int i=mixed ? 1 : 0;i<sites[seat];++i) Stage(seat,lots[next++]);
            }
            RefreshBuildings();
            for(int seat=0;seat<SeatCount;++seat)
                StorageWorkers(seat,workers[seat]);
            CheckStagedBanks();
        }
    }

    public static partial class DuelChecks
    {
        internal static void ActiveScaleChecks()
        {
            using var timing=Scenario.MeasureTiming("ACTIVE_SCALE");
            var preset = CapacityRules(("fog", 1), ("capacity", Capacity.Mobile), ("queueLimit", Capacity.Queue));
            Require(RidgeConfig.TryParse(preset.Encode(), out var host) && host.Equals(preset),
                "Host could not parse the full-scale preset");
            ActiveScale(CapacityGame(host, solo:false));
            timing.Report(true);
        }

        public static void ScaledCapacityChecks()
        {
            CapacitySettings();
            CapacityCustom();
            CapacityConstruction();
            CapacityPaid();
            CapacityAdmin();
            CapacityRoster();
            CapacityPower();
            CapacityLabs();
            CapacityStorage();
        }

        private static RidgeConfig CapacityRules(params (string Key, int Value)[] changes)
        {
            var values = RidgeConfig.Standard.ToArray();
            foreach (var change in changes) values[GridField(change.Key)] = change.Value;
            Require(RidgeConfig.TryCreate(values, out var config), "Invalid test settings");
            return config;
        }

        private static Duel CapacityGame(RidgeConfig? config = null, bool solo = true, RidgeMap? survey = null) =>
            new Duel(Arena.Ridge, Side.Custodians, Side.FarShore, config, solo,
                survey:survey ?? RidgeMap.Generate(68231));

        private static void CapacityStart(Duel d)
        {
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Capacity match readiness");
            d.Step();
        }

        private static Duel CapacityReplay(MatchRecording recorder, Duel d, RidgeMap? verifiedTerrain = null)
        {
            using var verification = Scenario.TimingVerification();
            var history = RecordedMatch.Read(recorder.Capture().Encode(),d.Scale,out var decodedTerrain,
                openingTerrain:verifiedTerrain);
            // Keep cold controls cold. An equivalent sibling may use the
            // terrain the reader just checked against its own archive.
            var terrain = verifiedTerrain == null ? null : decodedTerrain;
            Scenario.VerifyHistory(history,progress:null,verifiedTerrain:terrain);
            var fork = history.Timeline.Open(history.Timeline.At(d.Tick),terrain).VerifiedGame;
            Require(fork.SaveState().SequenceEqual(d.SaveState()), "Restored capacity state differs");
            return fork;
        }

        private static void CapacitySettings()
        {
            var c = RidgeConfig.Standard;
            Require(c.Capacity == Capacity.InitialMobile && c.QueueLimit == Capacity.InitialMobile &&
                c.SiteLimit == RidgeConfig.InitialSites &&
                c.OuterLimit == RidgeConfig.InitialFieldPermits && Capacity.Outer == RidgeMap.MaxPassages &&
                c.BuildingLimit(Hull.Base) == RidgeConfig.InitialSites && c.BuildingLimit(Hull.Dock) == RidgeConfig.InitialSites &&
                c.BuildingLimit(Hull.Tower) == RidgeConfig.InitialSites && c.BuildingLimit(Hull.Depot) == RidgeConfig.InitialSites &&
                RidgeAdvance.SetupExclusions(c,paired:true) == "", "Starting allowances changed");
            foreach (var design in RidgeDesigns.All)
                if (design.Class==RidgeDesignClass.Building)
                    Require(c.BuildingLimit(design.Kind) == RidgeConfig.InitialSites, $"Starting allowance changed for {design.Kind}");
            Require(CapacityGame().Config.Equals(c),"Current match did not select the standard preset");
            var limited = CapacityRules(("outerLimit", 2), ("capacity", 51), ("queueLimit", 6),
                ("siteLimit", 4), ("depotLimit", 1), ("Substation.limit", 1), ("Crane.limit", 1));
            string disabled = RidgeAdvance.SetupExclusions(limited,paired:true);
            Require(disabled.Contains("Depot links") && disabled.Contains("Procession") && disabled.Contains("House mover") &&
                limited.OuterLimit == 2 && limited.Capacity == 51 && limited.QueueLimit == 6 && limited.SiteLimit == 4,
                "Intentional restrictions must be visible without granting prerequisites");
            var high = CapacityRules(("capacity", Capacity.Mobile), ("queueLimit", Capacity.Queue),
                ("siteLimit", Capacity.Sites), ("outerLimit", Capacity.Outer));
            Require(high.Hash != c.Hash && high.SiteLimit == Capacity.Sites && high.OuterLimit == Capacity.Outer &&
                CapacityGame(high, solo:false).Config.Equals(high), "Full preset did not reach host rules");
            // Check both storage envelopes independently. A narrower reader
            // must reject the first unsupported setting, even before spawning.
            var paired = RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            Require(BattleEvent.SeatWindow(limited,paired) ==
                Capacity.PairedSeats*(Capacity.PairedMobileFloor+Capacity.PairedSiteFloor) &&
                BattleEvent.SeatWindow(high,paired) == Capacity.Contacts, "Paired event window lost its rule bounds");
            int cap = GridField("capacity");
            for (int seats = Capacity.PairedSeats; seats <= Capacity.Participants; ++seats)
            {
                int joint=Capacity.Contacts/seats, mobile=Capacity.Walkers/seats;
                Require(Capacity.Admits(seats,c,Capacity.Default) &&
                    Capacity.CombinedPerSeat(seats,Capacity.Default)==joint &&
                    Capacity.MobilePerSeat(seats,Capacity.Default,0)==mobile,
                    $"Unsupported default or wrong physical bound at {seats} seats");
                // Check both sides of the point where sites consume a mobile
                // slot. Test declared policy only, with no roster expansion.
                foreach(int sites in new[]{1,c.SiteLimit,joint-mobile-1,joint-mobile,
                    joint-mobile+1,high.SiteLimit}.Where(s=>s>0 && s<=high.SiteLimit).Distinct())
                {
                    int last=Capacity.MobilePerSeat(seats,Capacity.Default,sites);
                    int expected=Math.Min(mobile,joint-sites);
                    var policy=CapacityRules(("siteLimit",sites));
                    Require(last==expected &&
                        policy.TrySet(cap,last,out var at) && Capacity.Admits(seats,at,Capacity.Default) &&
                        (!policy.TrySet(cap,last+1,out var over) || !Capacity.Admits(seats,over,Capacity.Default)),
                        $"Wrong terminal roster allowance at {seats} seats with {sites} sites");
                }
            }
            foreach (var config in new[] { c, limited, high })
            {
                string text = config.ExportText();
                Require(RidgeConfig.TryParse(config.Encode(), out var parsed) && parsed.Equals(config) &&
                    RidgeConfig.TryImportText(text, out var imported, out _) && imported.Equals(config) &&
                    imported.Hash == config.Hash, "Scale preset round trip");
            }
            for (int i = 0; i < RidgeConfig.Count; i++)
            {
                var field = RidgeConfig.Setting(i);
                if (field.Stat!=RidgeStat.BuildingLimit && field.Key is not ("capacity" or "queueLimit" or "siteLimit" or "outerLimit")) continue;
                Require(c.TrySet(i,field.Min,out var low) && low[i]==field.Min &&
                    c.TrySet(i,field.Max,out var max) && max[i]==field.Max &&
                    !c.TrySet(i,field.Max+1,out _) && !c.TrySet(i,field.Min-1,out _),
                    "Wrong capacity range on " + field.Key);
            }
            int obsolete=RidgeConfig.Version-1;
            string tagged=c.ExportText().Replace($"version={RidgeConfig.Version}",$"version={obsolete}");
            Require(tagged!=c.ExportText() && !RidgeConfig.TryImportText(tagged,out _,out _) &&
                !RidgeConfig.TryParse(obsolete + "," + string.Join(",",c.ToArray()),out _),
                "Obsolete preset version accepted");

            var local = Directory.CreateTempSubdirectory("CrossingScaleRules-");
            try
            {
                var presets = new RidgePresets(local.FullName);
                Require(presets.TryBoot(out var first, out _) && first.Equals(c) &&
                    presets.TryReadEditable(out var draft, out _) && draft.Equals(c) &&
                    presets.TrySetDefault(limited, out _) && presets.TryBoot(out var kept, out _) && kept.Equals(limited) &&
                    presets.TrySave("Limited", limited, out int slot, out _) &&
                    presets.TryRead(slot, out _, out _, out var reread, out _) && reread.Equals(limited) &&
                    presets.TrySave("Expanded", high, out int expanded, out _) &&
                    presets.TryRead(expanded, out _, out _, out var selected, out _) && selected.Equals(high) &&
                    presets.TrySetDefault(selected, out _) && presets.TryBoot(out var loaded, out _) && loaded.Equals(high) &&
                    presets.TryResetDefault(out _) && presets.TryBoot(out var reset, out _) && reset.Equals(c),
                    "First run, named copy or preservation of an explicit restricted default");
            }
            finally { local.Delete(true); }
            Console.WriteLine($"PASS current settings · {c.Capacity} mobile slots, {c.SiteLimit} sites, host preset up to {high.Capacity}/{high.SiteLimit}, {high.OuterLimit} field bridge permits · configured limits preserved");
        }

        private static void CapacityPaid()
        {
            var d = CapacityGame();
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            int hq = Own(d, 0, Hull.Base).Id;
            int free = d.Config.Capacity - RidgeRecruitment.From(d.View(0)).Occupied;
            d.FundWorkerQueue(0, free);
            var train = new Directive(Maneuver.Train, hq, (int)Hull.Worker);
            int initial = d.View(0).Stock;
            for (int i = 0; i < free; i++) Scenario.Order(d, 0, train);
            int price = d.Config.Price(Hull.Worker);
            int paid = initial - free * price;
            var v = ShelterPacket(d, 0);
            var jobs = v.Units.Single(u => u.Id == hq).Jobs;
            Require(paid >= price && jobs.Length == free && jobs.Select(j => j.Id).Distinct().Count() == free &&
                jobs.All(job => job.Kind == Hull.Worker && job.Alloy == price) &&
                RidgeRecruitment.From(v).Full && !d.Apply(0, train) && d.View(0).Stock == paid &&
                !d.View(1).Units.Any(u => u.Seat == 0 && u.Jobs.Length != 0),
                "Tail, queue capacity, over-limit charge or opposing visibility");
            Order(d, 0, Maneuver.Pause, 1);
            Adjust(d, GridField("queueLimit"), RidgeConfig.Setting(GridField("queueLimit")).Min);
            Adjust(d, GridField("capacity"), Capacity.OpeningMobiles(d.Config));
            int alloy = GridField("Worker.alloy");
            Adjust(d, alloy, RidgeConfig.Setting(alloy).Min);
            var fork = CapacityReplay(history, d);
            Require(fork.Config.Price(Hull.Worker) < price &&
                ShelterPacket(fork, 0).Units.Single(u => u.Id == hq).Jobs.Select(j => j.Id)
                .SequenceEqual(jobs.Select(j => j.Id)) && !fork.Apply(0, train), "Lower limits lost paid IDs on restore");
            var cancel = new Directive(Maneuver.CancelJob, hq, jobs[^1].Id);
            Require(fork.Apply(0,cancel) && !fork.Apply(0,cancel) && fork.View(0).Stock == paid + price &&
                d.View(0).Stock == paid && Actor(d,0,hq).Queued == free, "Refund changed its quote, repeated, or leaked from fork");
            Order(d, 0, Maneuver.Pause, 0);
            d.Step();
            Require(Actor(d,0,hq).QueueTicks == jobs[0].Duration - 1, "Lower limits stopped already-paid work");
            CapacityReplay(history, d);
            Console.WriteLine($"PASS {jobs.Length} paid jobs in one queue, excess rejected, original terms restored, fork refunded once");
        }

        private static void CapacityAdmin()
        {
            var d = CapacityGame();
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            int cap = GridField("capacity"), queue = GridField("queueLimit");
            int hq = Own(d,0,Hull.Base).Id;
            var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            int live = RidgeRecruitment.From(d.View(0)).Live;
            int original = d.Config.Capacity, queueLimit = d.Config.QueueLimit;
            int raisedJobs = checked(queueLimit + 1);
            d.FundWorkerQueue(0,raisedJobs);
            int initial = d.View(0).Stock;
            for (int i = live; i < original; ++i) Scenario.Order(d,0,train);
            int balance = d.View(0).Stock;
            Require(original-live < queueLimit && balance == initial-(original-live)*d.Config.Price(Hull.Worker) &&
                !d.Apply(0,train) && d.View(0).Stock == balance, "Default roster admitted or charged excess work");
            Order(d,0,Maneuver.Pause,1);
            foreach (int field in new[] {cap,queue})
            {
                var setting = RidgeConfig.Setting(field);
                var tune = new Directive(Maneuver.Tune,field,setting.Max,d.ConfigRevision);
                Require(setting.Initial == (field == cap ? original : queueLimit) &&
                    setting.Max == (field == cap ? Capacity.Mobile : Capacity.Queue) &&
                    !d.Apply(1,tune) && !d.Apply(0,new Directive(Maneuver.Tune,field,setting.Max+1,d.ConfigRevision)),
                    "Admin range or permissions changed");
                Adjust(d,field,setting.Max);
                Require(!d.Apply(0,tune), "Stale capacity edit accepted");
                if (field == cap)
                {
                    Order(d,0,Maneuver.Pause,0);
                    for (int i = original-live; i < queueLimit; ++i) Scenario.Order(d,0,train);
                    var atQueue = d.View(0);
                    Require(!RidgeRecruitment.From(atQueue).Full && Actor(d,0,hq).Queued == queueLimit &&
                        !d.Apply(0,train) && d.View(0).Stock == atQueue.Stock,
                        "Raising the roster allowance bypassed the per-producer limit");
                    Order(d,0,Maneuver.Pause,1);
                }
            }
            Order(d,0,Maneuver.Pause,0);
            Scenario.Order(d,0,train);
            int total = live + raisedJobs;
            var fork = CapacityReplay(history,d);
            Require(fork.Config.Capacity == Capacity.Mobile && fork.Config.QueueLimit == Capacity.Queue &&
                Actor(fork,0,hq).Queued == raisedJobs &&
                RidgeRecruitment.From(ShelterPacket(fork,0)).Occupied == total &&
                fork.View(0).Stock == initial - raisedJobs*d.Config.Price(Hull.Worker),
                "Admin raise lost paid work, admission or settings");
            Adjust(d,cap,original);
            Adjust(d,queue,queueLimit);
            Require(!d.Apply(0,train) && Actor(CapacityReplay(history,d),0,hq).Queued == raisedJobs,
                "Lowering the allowance admitted or removed paid work");
            Console.WriteLine($"PASS Admin raised {original} to {Capacity.Mobile}, admitted {total} occupied including {raisedJobs} paid, then lowered and restored");
        }

        private static void CapacityCustom()
        {
            // A current custom preset may raise one limit without losing
            // existing personal overrides or the other explicit restrictions.
            var d = CapacityGame(CapacityRules(("capacity",50),("queueLimit",5),("outerLimit",2)));
            using var history = Scenario.Record(d, 5, 1, seed:68231);
            CapacityStart(d);
            int hq = Own(d,0,Hull.Base).Id, worker = Own(d,0,Hull.Worker).Id;
            int hp = GridField("Worker.hp");
            int personal = d.Config[hp] + 5, future = personal + 5;
            Order(d,0,Maneuver.TuneActor,worker,RidgeScope.Pack(hp,personal),d.ConfigRevision);
            Order(d,0,Maneuver.TuneFuture,hp,future,d.ConfigRevision);
            var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
            for (int i=0; i<5; i++) Scenario.Order(d,0,train);
            int paid=d.View(0).Stock;
            Require(!d.Apply(0,train) && d.View(0).Stock==paid, "Explicit queue cap ignored");
            Adjust(d,GridField("queueLimit"),6);
            Require(d.Apply(0,train) && !d.Apply(0,train), "Raised queue cap failed to govern the next purchase");
            var current=ShelterPacket(d,0);
            Require(current.Units.Single(u => u.Id == worker).ActorStats?[hp] == personal &&
                current.FutureStats[hp] == future && current.Config.QueueLimit == 6 &&
                current.Config.Capacity == 50 && current.Config.OuterLimit == 2,
                "Raising one cap lost a profile or changed unrelated limits");
            CapacityReplay(history,d);
            Console.WriteLine("PASS explicit five-job cap raised to six, actor and future profiles retained");
        }

        private static void CapacityConstruction()
        {
            // Stage six completed sites. Use the actual settlement's local
            // lots so a reservation check never searches from the map edge.
            var d = CapacityGame(CapacityRules(("startAlloy", 2000)));
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            d.CapacityFixture(0, Hull.Tower, 6);
            var workers = d.View(0).Units.Where(c => c.Seat == 0 && c.Kind == Hull.Worker).ToArray();
            int sites = Capacity.SiteCount(d.View(0)), aggregate = GridField("siteLimit");
            Adjust(d,aggregate,sites+3);
            int start = d.View(0).Stock;
            // The local free-placement fixtures require vacant approach
            // and crew space. A dispatch only reserves the foundation.
            Directive Dispatch(Contact worker)
            {
                var view = d.View(0);
                int pitch = RidgeMap.ReliefPitch;
                var hq = Own(d,0,Hull.Base);
                for (int ring = pitch; ring <= view.Layout.Margin*2; ring += pitch)
                for (int i = -ring; i < ring; i += pitch)
                foreach (var (dx,dy) in new[]{(i,ring),(-i,-ring),(ring,-i),(-ring,i)})
                {
                    int x = hq.X+dx, y = hq.Y+dy;
                    if (RidgeSiting.Probe(view,worker.Id,Hull.Tower,x,y) == "")
                        return new Directive(Maneuver.PlaceTower,worker.Id,x,y);
                }
                throw new InvalidOperationException($"Missing tower reservation on {view.Layout.Code}");
            }
            for (int i = 0; i < 3; ++i)
            {
                var w = workers[i];
                var order = Dispatch(w);
                if (i == 2)
                {
                    Adjust(d,aggregate,sites+2);
                    var at = d.View(0);
                    Require(at.Stock >= d.Config.Price(Hull.Tower) &&
                        RidgeSiting.Probe(at,w.Id,Hull.Tower,order.X,order.Y,0,out var reason).Length > 0 &&
                        reason == RidgeReason.Capacity && !d.Apply(0,order) && d.View(0).Stock == at.Stock,
                        "A full site allowance admitted or charged the next dispatch");
                    Adjust(d,aggregate,sites+3);
                }
                Scenario.Order(d,0,order);
                Require(RidgeSiting.Count(d.View(0),Hull.Tower) == 7 + i &&
                    Capacity.SiteCount(d.View(0)) == sites+i+1,
                    $"Could not place paid tower {7+i}");
            }
            int price = d.Config.Price(Hull.Tower);
            var full = d.View(0);
            int idle = workers[3].Id;
            Require(full.Stock == start - 3 * price && full.Stock >= price &&
                RidgeSiting.Ready(full,idle,Hull.Tower).Contains("capacity"),
                "The last paid site did not reserve the aggregate allowance");
            Adjust(d,aggregate,sites+2);
            var over = CapacityReplay(history,d);
            var preserved = ShelterPacket(over,0);
            Require(preserved.Config.SiteLimit == sites+2 && Capacity.SiteCount(preserved) == sites+3 &&
                preserved.Stock == full.Stock && RidgeSiting.Ready(preserved,idle,Hull.Tower).Contains("capacity"),
                "A lower aggregate allowance lost a paid site or admitted new work");
            Adjust(d,aggregate,sites+4);
            Require(RidgeSiting.Ready(d.View(0),idle,Hull.Tower) == "",
                "Raising the aggregate allowance did not reopen construction");
            Adjust(d,GridField("towerLimit"),6);
            var restored = CapacityReplay(history,d);
            var current = ShelterPacket(restored,0);
            Require(RidgeSiting.Count(current,Hull.Tower) == 9 &&
                RidgeSiting.Ready(current,workers[3].Id,Hull.Tower).Contains("limit") &&
                current.Stock == start - 3 * price, "Lower limit lost reservations or let another order through");
            Order(restored,0,Maneuver.Stop,workers[2].Id);
            Require(restored.View(0).Stock == start - 2 * price && RidgeSiting.Count(restored.View(0),Hull.Tower) == 8 &&
                Capacity.SiteCount(restored.View(0)) == sites+2,
                "Stopping a paid dispatch did not restore its one reservation");
            Console.WriteLine("PASS paid seventh through ninth tower, live cap, restore, owner cancellation");
        }

        private static void CapacityRoster()
        {
            foreach (bool emptied in new[] { false, true })
            {
                int limit = emptied ? Capacity.Mobile : Capacity.InitialMobile;
                var c = CapacityRules(("Worker.alloy", RidgeConfig.Setting(GridField("Worker.alloy")).Min), ("fog", 0),
                    ("capacity", limit), ("queueLimit", limit));
                var d = CapacityGame(c,solo:false);
                using var history = Scenario.Record(d, 30, 15, seed:68231);
                CapacityStart(d);
                int hq = Own(d,0,Hull.Base).Id;
                if (emptied)
                {
                    // No remaining field crew. All places can be occupied by
                    // paid orders at one producer, including the last slot.
                    d.LastBanks(0);
                }
                else
                {
                    int worker = Own(d,0,Hull.Worker).Id;
                    Order(d,0,Maneuver.Shelter,worker,hq);
                    Until(d, 900, () => d.View(0).Residents.Any(g => g.Id == worker), "Worker did not enter the HQ");
                }
                var initial = RidgeRecruitment.From(d.View(0));
                d.FundWorkerQueue(0, limit-initial.Occupied);
                Require(emptied ? initial.Live == 0 : initial.Housed == 1, "Wrong garrison fixture");
                var train = new Directive(Maneuver.Train,hq,(int)Hull.Worker);
                for (int i = initial.Occupied; i < limit; i++) Scenario.Order(d,0,train);
                var full = ShelterPacket(d,0);
                var roster = RidgeRecruitment.From(full);
                Require(roster.Full && roster.Live == initial.Live && roster.Housed == initial.Housed &&
                    roster.Queued == limit - initial.Live && !d.Apply(0,train) &&
                    d.View(0).Stock == full.Stock && full.Stock >= c.Price(Hull.Worker) &&
                    ShelterPacket(d,1).Units.Single(u => u.Id == hq).Jobs.Length == 0,
                    "Queued and resident crews did not share one budget, or a ticket leaked");
                var restored = CapacityReplay(history,d);
                Require(RidgeRecruitment.From(ShelterPacket(restored,0)).Occupied == limit &&
                    Actor(restored,0,hq).Queued == roster.Queued, "Lost the last paid or housed place on restore");
                Console.WriteLine($"PASS {roster.Mobile} field + {roster.Housed} garrison + {roster.Queued} paid, both seats and replay");
            }
        }

        private static void CapacityPower()
        {
            var d = CapacityGame(CapacityRules(("basePower", 2), ("towerPower", 2), ("fog", 0)), solo:false);
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            var towers = d.CapacityFixture(0, Hull.Tower, 2);
            int old = towers[0], next = towers[1];
            Require(Actor(d,0,old).GridHeld == 0 && Actor(d,0,next).GridHeld == RidgeGrid.Power,
                "Older tower did not get the initial supply");
            var first = new Directive(Maneuver.Grid, next, RidgeGrid.First);
            Require(!d.Apply(1,first) && !d.Apply(0,new Directive(Maneuver.Grid,next,3)) &&
                !d.Apply(0,new Directive(Maneuver.Grid,Own(d,0,Hull.Worker).Id,RidgeGrid.First)) &&
                d.Apply(0, first), "Invalid power order accepted or owner order refused");
            var west = ShelterPacket(d,0);
            Require(west.Units.Single(u => u.Id == old).GridHeld == RidgeGrid.Power &&
                west.Units.Single(u => u.Id == next).GridHeld == 0 && west.PowerUsed == 2 && west.PowerDemand == 4 &&
                ShelterPacket(d,1).Units.Single(u => u.Id == next).GridMode == 0,
                "Priority created power or disclosed a private order");
            d.Step();
            var fork = CapacityReplay(history, d);
            Order(fork,0,Maneuver.Grid,next,RidgeGrid.Suspended);
            Require(Actor(fork,0,old).GridHeld == 0 && Actor(fork,0,next).GridHeld == RidgeGrid.Power &&
                fork.View(0).PowerDemand == 2 && Actor(d,0,next).GridMode == RidgeGrid.First,
                "Suspended tower did not release its draw independently");
            Console.WriteLine("PASS forward tower wins a shortage, private mode restored, isolation releases the same supply");
        }

        // Use a legal three-project opening. Probe the private codec with a
        // coherent ticket attached to the wrong producer, independent of the
        // world-side summary calculation. No ticket ID is created here.
        private static void VerifyStudyOwner(DuelView v,int first,int second, DuelView cancelled)
        {
            var active=v.ReportedContact(first)!;
            var other=v.ReportedContact(second)!;
            Require(v.ResearchSite==first && v.Research==3 && active.Lab.Id==3 &&
                other.Lab.Id==RidgeAdvance.Tools && RidgeAdvance.StudyAt(v,other).Id==RidgeAdvance.Tools &&
                cancelled.ReportedContact(second)!.Lab.Id==0,"Missing producer-specific lab controls");
            var wire=SeatPacket(v,out var decoded,preparedSurvey:v.Layout.Survey);
            Require(decoded.ResearchSite==first && decoded.ReportedContact(first)!.Lab.Id==3 &&
                decoded.ReportedContact(second)!.Lab.Id==RidgeAdvance.Tools,"Private labs did not round trip");
            using var expected=new MemoryStream();
            using(var fields=new BinaryWriter(expected,System.Text.Encoding.UTF8,true))
            {
                fields.Write(3); fields.Write(first); fields.Write(active.Lab.Left); fields.Write(active.Lab.Total);
                fields.Write((byte)v.Fit); fields.Write(v.NetworkReady); fields.Write(v.NetworkBuilt);
                fields.Write(active.Lab.Paid); fields.Write(active.Lab.PaidRare);
            }
            byte[] row=expected.ToArray();
            int at=wire.AsSpan().IndexOf(row);
            Require(at>0 && wire.AsSpan(at+1).IndexOf(row)<0 && DuelWire.Version==0x36344C44,
                "Incorrect or ambiguous DL46 study summary");
            var invalid=new System.Collections.Generic.List<string>();
            void Refuse(Action test,string name)
            {
                try { test(); }
                catch(InvalidDataException) { return; }
                invalid.Add(name);
            }
            void ReadWrong(int position,int value)
            {
                var wrong=(byte[])wire.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(wrong.AsSpan(position),value);
                using var reader=new BinaryReader(new MemoryStream(wrong,false));
                Require(reader.ReadByte()==2,"Unexpected report type");
                DuelWire.ReadView(reader,scale:v.Layout.Scale,preparedSurvey:v.Layout.Survey);
            }
            Refuse(()=>ReadWrong(at+4,second),"wire producer");
            Refuse(()=>ReadWrong(at+8,active.Lab.Left-1),"wire clock");
            Refuse(()=>ReadWrong(at+19,active.Lab.Paid+1),"wire price");
            // DL46 owner row, independent of the sender and the first-lab
            // summary. Leave the first row untouched and duplicate its subject.
            using var tools=new MemoryStream();
            using(var values=new BinaryWriter(tools,System.Text.Encoding.UTF8,true))
            {
                values.Write(5); values.Write(30); values.Write(30);
                values.Write(100); values.Write(15);
            }
            byte[] terms=tools.ToArray();
            int index=wire.AsSpan().IndexOf(terms);
            Require(index>0 && wire.AsSpan(index+1).IndexOf(terms)<0,"Missing unique DL46 Tools row");
            Refuse(()=>ReadWrong(index,3),"duplicate incoming subject");
            using var sink=new BinaryWriter(Stream.Null);
            var changed=decoded.ReportedContact(second)!;
            var duplicate=changed.Lab;
            duplicate.Id=3;
            changed.Lab=duplicate;
            Refuse(()=>DuelWire.WriteView(sink,decoded),"duplicate outgoing subject");
            changed.Lab=other.Lab;
            decoded.ResearchSite=second;
            Refuse(()=>DuelWire.WriteView(sink,decoded),"sender producer");
            if(RidgeAdvance.StudyAt(cancelled,other).Id!=0) invalid.Add("retired ticket on current report");
            Require(invalid.Count==0,"Unverified research state accepted: "+string.Join(", ",invalid));
        }

        private static void CheckStudyCheckpoint(Duel game,int first,int second)
        {
            var saved=game.SaveState();
            var restored=Duel.RestoreState(saved,game.Scale);
            var view=restored.View(0);
            Require(restored.SaveState().SequenceEqual(saved) &&
                view.ResearchSite==first && view.Research==3 && view.ResearchTicks==20 &&
                view.ReportedContact(second)!.Lab.Id==5 && view.ReportedContact(second)!.Lab.Left==30,
                "Valid research checkpoint lost one of the active labs");

            int At(Action<BinaryWriter> row)
            {
                using var stream=new MemoryStream();
                using var writer=new BinaryWriter(stream);
                row(writer);
                var bytes=stream.ToArray();
                int at=saved.AsSpan().IndexOf(bytes);
                Require(at>0 && saved.AsSpan(at+1).IndexOf(bytes)<0,"Ambiguous v10 research record");
                return at;
            }

            void Refuse(int at,int value,string message)
            {
                var changed=(byte[])saved.Clone();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(at),value);
                try { Duel.RestoreState(changed,game.Scale); }
                catch(InvalidDataException e) when(e.Message==message) { return; }
                throw new InvalidOperationException("Accepted contradictory v10 research record: "+message);
            }

            // Independent checkpoint terms from the staged recipe and the
            // declared v10 field order. Mutate exactly one word at a time.
            Require(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(saved.AsSpan(4))==10,
                "Unknown checkpoint version in fixed v10 control");
            int summary=At(w=>{
                w.Write(1); w.Write(0); w.Write(0); w.Write(3); w.Write(20);
                w.Write(false); w.Write(400); w.Write(120); w.Write(0); w.Write(false);
                w.Write(first); w.Write(30);
            });
            Refuse(summary+34,second,"Saved research summary does not match the first depot.");
            int tools=At(w=>{ w.Write(5); w.Write(30); w.Write(30); w.Write(100); w.Write(15); });
            Refuse(tools,3,"Invalid saved research producers.");
        }

        private const int CapacityLabsSeed=68231,CapacityLabsSnapshot=10,CapacityLabsFingerprint=5;
        internal sealed record CapacityLabsInputs(int[] Labs);

        private static RidgeConfig CapacityLabRules() =>
            CapacityRules(("startAlloy", 2000), ("startRare", 500), ("fog", 0),
                ("baseCompute", 8), ("basePower", 8), ("doctrine.ticks", 30), ("fit.ticks", 30),
                ("fit.alloy", 100), ("fit.rare", 15),
                ("siege.ticks", 30), ("network.ticks", 30), ("doctrine.requiredAlloy", 0),
                ("doctrine.requiredRare", 0), ("fit.requiredAlloy", 0), ("fit.requiredRare", 0),
                ("siege.requiredAlloy", 0), ("siege.requiredRare", 0), ("network.requiredAlloy", 0), ("network.requiredRare", 0));

        internal static (Duel Game,CapacityLabsInputs Inputs) AuthorCapacityLabs()
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(CapacityLabsSeed));
            var game=CapacityGame(CapacityLabRules(),survey:survey);
            Scenario.Record(game,CapacityLabsSnapshot,CapacityLabsFingerprint,seed:CapacityLabsSeed);
            CapacityStart(game);
            return (game,new CapacityLabsInputs(game.CapacityFixture(0,Hull.Depot,4)));
        }

        internal static bool AtCapacityLabsCut(Duel game,CapacityLabsInputs inputs)
        {
            if(game.Tick!=1 || !game.Solo || !game.Participants.Paired || !game.AllActiveSeatsReady ||
                !game.StagedSource || game.SourceSeed!=CapacityLabsSeed || !game.Config.Equals(CapacityLabRules()) ||
                inputs.Labs is not {Length:4} || inputs.Labs.Distinct().Count()!=inputs.Labs.Length)
                return false;
            var live=game.View(0);
            return live.Doctrine==0 && live.Research==0 && live.Stock==2000 && live.Rare==500 &&
                inputs.Labs.All(id=>live.ReportedContact(id) is
                    {Seat:0,Kind:Hull.Depot,BuildTicks:0,GridMode:RidgeGrid.Normal,Lab:{Id:0}});
        }

        internal static void VerifyCapacityLabsHistory(Duel game,RecordedMatch cut)
        {
            if(cut.StartTick!=0 || cut.EndTick!=game.Tick || !cut.Staged || cut.Seed!=CapacityLabsSeed ||
                cut.SnapshotEvery!=CapacityLabsSnapshot || cut.FingerprintEvery!=CapacityLabsFingerprint ||
                cut.InputCount!=Capacity.PairedSeats+1)
                throw new InvalidDataException("Changed depot study recording origin or cadence.");
            for(int seat=0;seat<Capacity.PairedSeats;seat++)
            {
                var ready=cut.Input(seat);
                if(ready.Tick!=0 || ready.Seat!=seat || ready.Origin!=InputOrigin.Player ||
                    !ready.Accepted || !ready.Order.Same(Ready))
                    throw new InvalidDataException("Missing original depot study readiness order.");
            }
            var depots=cut.Input(Capacity.PairedSeats);
            if(depots.Tick!=game.Tick || depots.Seat!=-1 || depots.Origin!=InputOrigin.Fixture || !depots.Accepted)
                throw new InvalidDataException("Missing original depot study staging.");
        }

        internal static void CapacityLabs()
        {
            var (d,inputs)=Scenario.Situation.Load<CapacityLabsInputs>("capacity-labs",startGameplay:false);
            using var history=d.Recording!;
            var c=d.Config;
            int[] labs=inputs.Labs;
            bool Start(int index,int project) => d.Apply(0,new Directive(Maneuver.Research,labs[index],project));
            DuelView current;
            using(Scenario.TimedGameplay(d,"admit-and-pause-studies"))
            {
                Require(Start(0, 1) && !Start(1, 2), "Competing doctrines admitted");
                Advance(d, c.ProjectTicks(1));
                Require(d.View(0).Doctrine == 1 && Start(0,3) && Start(1,RidgeAdvance.Tools) && Start(2,RidgeAdvance.Network) &&
                    !Start(3,RidgeAdvance.Optics) && !Start(3,3) && !Start(1,3), "Local or shared study locks");
                current = ShelterPacket(d,0);
                Require(current.Units.Count(u => u.Lab.Id != 0) == 3 &&
                    d.View(1).Units.All(u => u.Lab.Id == 0) &&
                    !d.Apply(0,new Directive(Maneuver.Train,labs[1],(int)Hull.Worker)) &&
                    !RidgeRecruitment.From(current).Available(current.Units.Single(u => u.Id == labs[2])),
                    "Busy depot accepted recruits or leaked a private study");
                Order(d,0,Maneuver.Grid,labs[1],RidgeGrid.Suspended);
                Advance(d, 10);
                Require(Actor(d,0,labs[0]).Lab.Left == 20 && Actor(d,0,labs[1]).Lab.Left == 30 &&
                    Actor(d,0,labs[2]).Lab.Left == 20, "A stopped lab blocked unrelated work");
            }
            using(Scenario.TimingVerification()) CheckStudyCheckpoint(d,labs[0],labs[1]);
            var fork = CapacityReplay(history, d);
            var verifiedTerrain=fork.CheckpointTerrain;
            MatchTimeline activeStudies;
            using(Scenario.TimingVerification()) activeStudies=history.Capture().Timeline;
            Duel StudySibling()
            {
                using var verification=Scenario.TimingVerification();
                return activeStudies.Open(activeStudies.End,verifiedTerrain).VerifiedGame;
            }
            var casualty = StudySibling();
            int beforeLoss = casualty.View(0).Stock;
            casualty.StrikeSite(labs[0]);
            Duel beforeSettlement;
            using(Scenario.TimingVerification())
                beforeSettlement=Duel.RestoreState(casualty.SaveState(),casualty.Scale);
            using(Scenario.TimedGameplay(casualty,"settle-casualty")) casualty.Step();
            using(Scenario.TimedGameplay(beforeSettlement,"settle-restored-casualty")) beforeSettlement.Step();
            Require(beforeSettlement.SaveState().SequenceEqual(casualty.SaveState()),
                "Restored casualty cut changed study retirement");
            Require(casualty.View(0).Stock == beforeLoss && casualty.View(0).ResearchSite == labs[1] &&
                Actor(casualty,0,labs[2]).Lab.Left == 19 && !casualty.View(0).Siege,
                "Destroying one lab refunded the order, unlocked the project or lost independent work");
            var terminal=StudySibling();
            terminal.StrikeSite(labs[0]);
            foreach(var rival in terminal.View(1).Units.Where(u=>u.Seat==1))
                terminal.StrikeSite(rival.Id);
            using(Scenario.TimedGameplay(terminal,"settle-terminal-casualty")) terminal.Step();
            using(Scenario.TimingVerification())
            {
                var final=ShelterPacket(terminal,0);
                Require(terminal.Winner==0 && final.ResearchSite==labs[1] && final.ResearchTicks==30 &&
                    final.Stock==beforeLoss && !final.Siege &&
                    Duel.RestoreState(terminal.SaveState(),terminal.Scale).View(0).ResearchSite==labs[1],
                    "Terminal casualty left the retired depot in the research summary");
            }

            int stock = fork.View(0).Stock;
            using(Scenario.TimedGameplay(fork,"requote-study"))
            {
                Adjust(fork, GridField("fit.alloy"), 10);
                Adjust(fork, GridField("fit.rare"), 5);
                Adjust(fork, GridField("fit.ticks"), 60);
            }
            using var branch=Scenario.Record(fork);
            int rare=fork.View(0).Rare;
            int cancelled,restarted;
            using(Scenario.TimedGameplay(fork,"refund-and-restart-study"))
            {
                Order(fork,0,Maneuver.CancelResearch,labs[1]);
                cancelled=branch.InputCount;
                VerifyStudyOwner(current,labs[0],labs[1],fork.View(0));
                Require(!fork.Apply(0,new Directive(Maneuver.CancelResearch,labs[1])) &&
                    fork.View(0).Stock == stock + c.ProjectAlloy(RidgeAdvance.Tools) &&
                    Actor(fork,0,labs[0]).Lab.Left == 20, "Refund used the new quote or changed another lab");
                // Same tick, producer and project. Only the recorded commands
                // distinguish cancellation from the new payment.
                Order(fork,0,Maneuver.Research,labs[1],RidgeAdvance.Tools);
                restarted=branch.InputCount;
                Require(!fork.Apply(0,new Directive(Maneuver.Research,labs[1],RidgeAdvance.Tools)),
                    "Duplicate study admitted");
            }
            MatchCursor cursor;
            using(Scenario.TimingVerification())
            {
                var replay=RecordedMatch.Read(branch.Capture().Encode(),fork.Scale,out var terrain,
                    openingTerrain:verifiedTerrain);
                Scenario.VerifyHistory(replay,progress:null,verifiedTerrain:terrain);
                cursor=replay.Timeline.Open(replay.Timeline.At(fork.Tick,cancelled),terrain);
            }
            var refunded=cursor.Observe(0);
            Require(refunded.Stock==stock+100 && refunded.Rare==rare+15 &&
                refunded.ReportedContact(labs[1])!.Lab.Id==0,"Original two-currency refund lost on seek");
            using(Scenario.TimingVerification()) cursor.Advance(fork.Tick,restarted);
            var replacement=cursor.Observe(0);
            var newLab=replacement.ReportedContact(labs[1])!;
            Require(replacement.ResearchSite==labs[0] && replacement.ResearchTicks==20 &&
                newLab.GridMode==RidgeGrid.Suspended && newLab.Lab.Id==5 && newLab.Lab.Left==60 &&
                newLab.Lab.Total==60 && newLab.Lab.Paid==10 && newLab.Lab.PaidRare==5 &&
                replacement.Stock==stock+90 && replacement.Rare==rare+10 &&
                fork.View(0).Stock==replacement.Stock && fork.View(0).Rare==replacement.Rare &&
                RidgeAdvance.StudyAt(replacement,current.ReportedContact(labs[1])!).Id==0,
                "Same-depot restart lost its own quote, charge, cursor or report scope");
            using(Scenario.TimedGameplay(d,"finish-studies"))
            {
                Order(d,0,Maneuver.Grid,labs[1],RidgeGrid.Normal);
                Advance(d, 20);
                Require(d.View(0).Siege && d.View(0).NetworkBuilt && d.View(0).Fit == 0 &&
                    d.View(0).ResearchSite == labs[1] && d.View(0).ResearchTicks == 10, "Independent completion or study summary");
                Advance(d,10);
                Require(d.View(0).Fit == RidgeAdvance.Tools && d.View(0).Research == 0, "Restored lab failed to finish once");
            }
            CapacityReplay(history,d,verifiedTerrain);
            Console.WriteLine("PASS independent siege, equipment and network studies, doctrine lock, per-site pause and original refund");
        }

        internal static void StudyWithdrawal()
        {
            var roster=new RidgeRoster(MatchFixtures.People(3));
            var rules=CapacityRules(("startAlloy",1200),("startRare",200),
                ("doctrine.requiredAlloy",0),("doctrine.requiredRare",0));
            var game=new Duel(new RidgeDeployment(roster,RidgeMap.Reference,rules));
            CommitRoster(game);
            int lab=game.FrontierDepot(0).Id;
            Order(game,0,Maneuver.Research,lab,1);
            var live=game.View(0);
            Require(live.ResearchSite==lab && live.ReportedContact(lab)!.Lab.Id==1,"Missing paid withdrawal control");
            Order(game,0,Maneuver.Concede,0);
            var departed=game.View(0);
            Require(game.Winner==RidgeOutcome.Playing && !game.InPlay(0) &&
                departed.ResearchSite==-1 && departed.Research==0 &&
                departed.Stock==live.Stock && departed.Rare==live.Rare &&
                Duel.RestoreState(game.SaveState(),game.Scale).View(0).ResearchSite==-1,
                "Withdrawn seat retained or received a refund for a retired study");
        }

        private static void CapacityStorage()
        {
            var d = FullStorageGame(CapacityRules(("fog",0),("startAlloy",2000),("queueLimit",Capacity.Queue)));
            using var history = Scenario.Record(d, 2, 1, seed:68231);
            CapacityStart(d);
            d.FillStorage();
            for (int seat = 0; seat < RidgeCapacity.PairedSeats; seat++)
            {
                var v = ShelterPacket(d,seat);
                int worker = Own(d,seat,Hull.Worker).Id;
                Require(v.Units.Length == Capacity.Contacts && v.Units.Length > 176 &&
                    RidgeRecruitment.From(v).Live == Capacity.Mobile && Capacity.SiteCount(v) == Capacity.Sites &&
                    RidgeSiting.Ready(v,worker,Hull.Depot).Length != 0 &&
                    !d.Apply(seat,new Directive(Maneuver.Train,Own(d,seat,Hull.Base).Id,(int)Hull.Worker)),
                    $"Full seat {seat} lost contacts or admitted extra work");
            }
            CapacityReplay(history,d);
            Console.WriteLine($"PASS authored full storage and restored views for {Capacity.Contacts} contacts across both seats");
        }
    }
}
