#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeEffects
    {
        private ValleyCollapse.Break?[] failures = Array.Empty<ValleyCollapse.Break?>();
        private readonly Transform?[] signalRemains = new Transform?[RidgeMap.MaxHomelands];
        internal static readonly int WaterCount = Shader.PropertyToID("_RidgeWaterCount");
        internal static readonly int WaterHits = Shader.PropertyToID("_RidgeWaterHits");
        private static readonly int WaterLifetime = Shader.PropertyToID("_RidgeWaterLifetime");
        private const float CrestSeconds = 1.9f;
        private CrestSheet crests = new(0);
        private float siteClock = -1;
        private Action<int, ValleyFall.Entry, int, Quaternion>? throwSpray;

        // Existing shared chips retain their count and material. Tag only
        // site particles so losing this lot cannot erase an adjacent volley.
        private const uint FeatureTag = 0xb6da9100;
        private const int SiteCapacity = 512;
        private ulong featuresInFlight, signalsInFlight;
        private PassageSet spansInFlight;
        private ParticleSystem.Particle[]? siteSamples;
        private ParticleSystem? sitePool;
        private ParticleSystem SitePool
        {
            get
            {
                if (sitePool != null) return sitePool;
                sitePool = Emitter("Site fragments", 0, 1.25f, 1, .09f, 1, 0, .047f);
                var main = sitePool.main;
                main.maxParticles = SiteCapacity;
                return sitePool;
            }
        }

        partial void ClearInfrastructureCues()
        {
            foreach (var item in failures) item?.Clear();
            foreach (var item in signalRemains)
                if (item != null) item.gameObject.SetActive(false);
            featuresInFlight = signalsInFlight = 0;
            spansInFlight = default;
            siteClock = -1;
            crests.Begin();
            crests.Publish();
        }

        // Each visible wet edge contributes one row in report order.
        // Unobserved crossings allocate no rows.
        internal sealed class CrestSheet : IDisposable
        {
            private readonly PassageTextureRows rows;
            private int count,used;
            private bool stopped;
            internal readonly int Capacity;
            internal readonly Action<Vector4> Emit;

            internal CrestSheet(int passages)
            {
                if((uint)passages>RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(passages));
                Capacity=checked(passages*ValleyCollapse.CrestsPerSpan);
                rows=new PassageTextureRows(Capacity,1,"Observed bridge spray");
                Emit=Add;
            }

            internal void Begin()
            {
                count=0;
                stopped=false;
            }

            private void Add(Vector4 hit)
            {
                if(count>=Capacity) throw new InvalidOperationException("Too many reported crossing crests.");
                if(stopped || !rows.TryReserve(count+1))
                {
                    stopped=true;
                    Dispose();
                    throw new InvalidOperationException("Visible crossing crests exceed the device texture limit.");
                }
                rows.Data[count++]=hit;
            }

            internal void Publish()
            {
                if(stopped) throw new InvalidOperationException("Cannot publish an incomplete crest texture.");
                if(used==0 && count==0) return;
                if(count<used) Array.Clear(rows.Data,count,used-count);
                Unbind();
                if(count>0)
                {
                    Shader.SetGlobalTexture(WaterHits,rows.Upload());
                    Shader.SetGlobalFloat(WaterLifetime,CrestSeconds);
                    Shader.SetGlobalFloat(WaterCount,count);
                }
                used=count;
            }

            private void Unbind()
            {
                if(rows.Texture==null || Shader.GetGlobalTexture(WaterHits)!=rows.Texture) return;
                Shader.SetGlobalFloat(WaterCount,0);
                Shader.SetGlobalTexture(WaterHits,null);
            }

            public void Dispose()
            {
                Unbind();
                rows.Dispose();
                used=0;
            }
        }

        private void BindPassages(int passages)
        {
            if(failures.Length==passages) return;
            foreach(var failure in failures) failure?.Retire();
            crests.Dispose();
            crests=new CrestSheet(passages);
            failures=new ValleyCollapse.Break?[passages];
        }

        // EngineeringView can keep sending our repair clock after the span
        // goes dark. It must never keep a witnessed breach or spray visible.
        // Only a new crossing can have paid work before a span exists to see.
        internal static bool SiteVisible(in RidgePassage site, DuelView view) =>
            site.Seen || !site.Built && !site.Open && site.Builder > 0 && site.Side == view.Seat &&
            site.Total > site.Left && site.Left > 0;

        // A cancelled proposal can free its slot for another location. A
        // shared slot or west bank is insufficient to inherit a tool trace.
        private static bool SameSite(DuelView before, DuelView view, int i) =>
            i < before.Passages.Length && before.Passages[i].Y == view.Passages[i].Y &&
            before.Passages[i].FarY == view.Passages[i].FarY;

        private void CullSites(DuelView view, bool reset)
        {
            if (featuresInFlight != 0 || signalsInFlight != 0)
            {
                ulong lost = featuresInFlight, dark = signalsInFlight;
                if (!reset)
                    for (int i = 0; i < view.Features.Length; i++)
                    {
                        if (!view.Features[i].Seen) continue;
                        if (RidgeFeature.Relay(i)) dark &= ~(1UL << (i - RidgeFeature.WoodLimit));
                        else lost &= ~(1UL << i);
                    }
                if (lost != 0 || dark != 0)
                {
                    CullSiteChips(impact,lost,dark);
                    CullSiteChips(fracture,lost,dark);
                    featuresInFlight &= ~lost;
                    signalsInFlight &= ~dark;
                }
            }
            if (!spansInFlight.IsEmpty && sitePool != null)
            {
                var lost=spansInFlight;
                PassageSet kept=default;
                if (!reset)
                    for (int i = 0; i < view.Passages.Length; i++)
                        if (spansInFlight.Contains(i) && SiteVisible(view.Passages[i],view) &&
                            (previous==null || SameSite(previous,view,i)))
                        {
                            lost=lost.Without(i);
                            kept=kept.With(i);
                        }
                if(!lost.IsEmpty) CullSiteChips(sitePool,0,0,lost);
                spansInFlight=kept;
            }
        }

        // A deck and a relay can have the same numeric ID. The dedicated
        // spray pool must never consult woodland or signal ownership.
        internal static bool LostSite(uint index,ulong lost,ulong dark,PassageSet decks)
        {
            if(!decks.IsEmpty)
                return index<RidgeMap.MaxPassages && decks.Contains((int)index);
            return index<RidgeFeature.Limit && (RidgeFeature.Relay((int)index)
                ? (dark & (1UL << ((int)index - RidgeFeature.WoodLimit))) != 0
                : (lost & (1UL << (int)index)) != 0);
        }

        private void CullSiteChips(ParticleSystem system,ulong lost,ulong dark,PassageSet decks=default)
        {
            if (system.particleCount == 0) return;
            siteSamples ??= new ParticleSystem.Particle[BurstCapacity];
            int n = system.GetParticles(siteSamples), keep = 0;
            for (int i = 0; i < n; i++)
            {
                uint index = siteSamples[i].randomSeed ^ FeatureTag;
                if(LostSite(index,lost,dark,decks)) continue;
                siteSamples[keep++] = siteSamples[i];
            }
            if (keep < n) system.SetParticles(siteSamples, keep);
        }

        // Births are gated centrally by a fresh pair of compatible, seat-only
        // reports. A known gap or broken relay may still be drawn on first
        // sight, but a warning, splinter, fault or fall must not be replayed.
        partial void InfrastructureCues(DuelView before, DuelView view)
        {
            if (!before.Layout.SameSurvey(view.Layout)) return;
            if (before.Features.Length == view.Features.Length)
                for (int i = 0; i < view.Features.Length; i++)
                {
                    var old = before.Features[i];
                    var next = view.Features[i];
                    if (old.Seen && next.Seen && old.Health > next.Health)
                        FractureSite(before, view, i, next.Health == 0);
                }
            if (level == 0 || before.Passages.Length != view.Passages.Length) return;
            BindPassages(view.Layout.SpanCount);
            for (int i = 0; i < view.Passages.Length; i++)
            {
                var old = before.Passages[i];
                var next = view.Passages[i];
                if (!SiteVisible(next, view) || !SameSite(before, view, i)) continue;
                if (next.Seen && old.Seen && next.Built)
                {
                    if (old.Open && !next.Open)
                    {
                        var fall = Failure(view,i);
                        fall.Begin(RegisteredDeck(view, i), field.UnitTime, view.Layout);
                    }
                    if (!next.Open && failures[i] is { Running: true } current)
                        current.Spray(field.UnitTime, i, throwSpray ??= ThrowSpray);
                    if (old.Open && next.Open && (next.Health < old.Health ||
                        next.Warning > 0 && old.Warning / 6 > next.Warning / 6))
                        RailBurst(view.Layout.PublicSpan(i),i, ValleyCollapse.Sections / 2, 0, true, next.Warning > 0);
                }
                if (!old.Open && next.Open && old.Seen && next.Seen)
                    RailBurst(view.Layout.PublicSpan(i),i, ValleyCollapse.Sections / 2, 0, false, true);
                if (next.Open || next.Builder <= 0 || next.Builder != old.Builder ||
                    next.Total <= 0 || old.Total != next.Total || next.Left <= 0 ||
                    old.Left <= next.Left || next.Side != old.Side || old.Left != old.Total &&
                    old.Left / 6 == next.Left / 6) continue;
                // A visible opposing worker without a disclosed job clock
                // does not supply a completion percentage or an active tool.
                foreach (var actor in view.Contacts)
                {
                    if (actor.Id != next.Builder || actor.Seat != next.Side || !view.Reports(actor) ||
                        !RidgeBridgePermit.Builder(actor.Kind) || actor.State != Work.Engineer) continue;
                    int bank = RidgeBridgePermit.EndOf(view.Layout,i,actor.X,actor.Y,next.Y,next.FarY)==0 ? -1 : 1;
                    // Follow the actual leaf hinge, or the innermost laid bay
                    // at the working bank. Never throw sparks from open air.
                    int section = ValleyCollapse.Sections / 2;
                    int direction = view.Layout.PublicSpan(i) ? bank : -bank;
                    while (section >= 0 && section < ValleyCollapse.Sections)
                    {
                        if (field.Valley.PassagePart(i, section)?.gameObject.activeSelf==true)
                        {
                            RailBurst(view.Layout.PublicSpan(i),i, section, direction, false, false);
                            break;
                        }
                        section += bank;
                    }
                    break;
                }
            }
        }

        // Slot numbers can name different kits after a survey change. A
        // released public leaf must never supply a field span's five bays.
        private ValleyCollapse.Break Failure(DuelView view,int i)
        {
            bool surveyed=view.Layout.PublicSpan(i);
            if(failures[i] is { } old)
            {
                if(old.Public==surveyed) return old;
                old.Retire();
            }
            return failures[i]=new ValleyCollapse.Break(field.Valley,root,i,surveyed);
        }

        private ValleyFall.Deck RegisteredDeck(DuelView view, int span)
        {
            // A seek can land on an already missing middle bay. Use the
            // same disclosed clearance that PresentPassages applies on show.
            var site = view.Passages[span];
            int lane = ValleyFall.Deck.Lane(view.Layout, span, site, view);
            return ValleyFall.Deck.Survey(view.Layout, span, site, lane);
        }

        partial void InfrastructureView(DuelView view)
        {
            if (previous == view && siteClock == field.UnitTime) return;
            BindPassages(view.Layout.SpanCount);
            bool reset = previous != null && (!previous.Layout.SameSurvey(view.Layout) ||
                previous.ConfigRevision != view.ConfigRevision || previous.EffectsThrough != view.EffectsThrough ||
                view.Tick - previous.Tick > window);
            // Re-enabling detail on a held report restores the authorized
            // static wreck, without reissuing the original fault.
            if (previous != view || siteClock < 0)
            {
                CullSites(view, reset);
                for (int slot = 0; slot < signalRemains.Length; slot++) SignalWreck(view, slot);
            }
            siteClock = field.UnitTime;
            crests.Begin();
            for (int i = 0; i < failures.Length; i++)
            {
                var broken = failures[i];
                if (reset) broken?.Clear();
                if (i >= view.Passages.Length || !view.Passages[i].Seen ||
                    !view.Passages[i].Built || view.Passages[i].Open)
                {
                    broken?.Clear();
                    continue;
                }
                broken = Failure(view,i);
                var site = view.Passages[i];
                bool repairing = site.Builder > 0 && (site.Total == 0 || site.Left < site.Total);
                broken.Present(RegisteredDeck(view, i), siteClock, repairing, crests.Emit, CrestSeconds);
            }
            crests.Publish();
        }

        private void SignalWreck(DuelView view, int slot)
        {
            int id = RidgeFeature.WoodLimit + slot;
            var wreck = signalRemains[slot];
            var post = field.Valley.SignalPost(id);
            if (id >= view.Features.Length || !view.Features[id].Seen || view.Features[id].Health > 0 || post == null)
            {
                if (wreck != null && wreck.gameObject.activeSelf) wreck.gameObject.SetActive(false);
                return;
            }
            if (wreck == null)
            {
                wreck = signalRemains[slot] = Child("Severed signal " + id).transform;
                var reel = RidgeKit.Place(wreck, "QuayReel", new Vector3(.54f, .51f, -.18f), field.Valley.CampusMaterial);
                reel.localRotation = Quaternion.Euler(0, -32, 26);
                var cover = ValleyCollapse.Loose(field.Valley.LooseFitting(ValleyFall.Part.Panel), wreck, "Torn housing");
                cover.SetLocalPositionAndRotation(new Vector3(-.41f, .18f, .21f), Quaternion.Euler(-15, 12, -8));
                var tie = ValleyCollapse.Loose(field.Valley.LooseFitting(ValleyFall.Part.Tie), wreck, "Broken mast");
                tie.SetLocalPositionAndRotation(new Vector3(-.23f, .22f, -.17f), Quaternion.Euler(0, 26, 12));
            }
            wreck.SetPositionAndRotation(post.position, post.rotation);
            if (!wreck.gameObject.activeSelf) wreck.gameObject.SetActive(true);
        }

        private static (int X, int Y) FractureEdge(DuelView before, DuelView view, int id, bool lethal)
        {
            // FinishFelling has already released the task by the time the
            // clearance is reported. Only a witnessed final stroke at the
            // same lip can locate it. Anonymous damage has no attack vector.
            if (lethal && RidgeFeature.IsGrove(id))
                foreach (var hand in before.Contacts)
                {
                    if (hand.Kind != Hull.Worker || !before.Reports(hand) || hand.Health <= 0 ||
                        hand.State != Work.Fell || hand.AimSite != id || hand.WorkTicks <= 0 ||
                        hand.WorkTicks > view.Tick - before.Tick) continue;
                    var now = RidgeSelection.Find(view, hand.Id);
                    if (now == null || !view.Reports(now) || now.Seat != hand.Seat || now.Kind != hand.Kind ||
                        now.Health <= 0 || now.State != Work.Idle || now.Standby != Standby.Ready ||
                        now.X != hand.X || now.Y != hand.Y) continue;
                    var lip = RidgeFeature.Point(view.Layout, id, now.X, now.Y);
                    long dx = now.X - lip.X, dy = now.Y - lip.Y;
                    if (dx * dx + dy * dy <= (long)RidgeSite.Access * RidgeSite.Access) return lip;
                }
            return RidgeFeature.Point(view.Layout, id, RidgeLayout.OriginX, view.Layout.MainY);
        }

        private void FractureSite(DuelView before, DuelView view, int id, bool lethal)
        {
            bool relay = RidgeFeature.Relay(id), grove = RidgeFeature.IsGrove(id);
            var map = view.Layout;
            Vector3 low, high;
            if (relay)
            {
                var post = field.Valley.SignalPost(id);
                var point = map.ServicePoint(id);
                low = post?.Find("QuayReel")?.position ?? field.Ground(point.X, point.Y) + Vector3.up * .51f;
                high = post?.GetChild(0).Find("Turret")?.position ?? low + Vector3.up;
            }
            else
            {
                var edge = FractureEdge(before, view, id, lethal);
                var point = field.Ground(edge.X, edge.Y);
                if (field.Valley.TryGroveTrunk(id, point, out var foot, out float height))
                {
                    float cut = grove ? Mathf.Min(.94f, height * .18f) : ValleyTerrain.StumpHeight(height);
                    low = foot + Vector3.up * cut;
                    high = foot + Vector3.up * (height * .68f);
                }
                else
                {
                    var bounds = grove ? RidgeSelection.NearestGroveBody(map, id, edge.X, edge.Y) :
                        map.Cover(RidgeFeature.Bank(id), id % RidgeFeature.PerBank);
                    var centre = field.Ground(bounds.X, bounds.Y);
                    low = Vector3.Lerp(point, centre, .35f) + Vector3.up * .63f;
                    high = Vector3.Lerp(point, centre, .61f) + Vector3.up * 2.47f;
                }
            }
            Sound(view, ListenerEvent.Site(view, id), low);
            if (level == 0) return;
            var profile = relay ? (lethal ? RelayFailure : ShortCircuit) : (lethal ? Branches : Splinters);
            var system = relay ? impact : fracture;
            int n = Mathf.Min(Quantity(profile.Count), BurstCapacity - system.particleCount);
            if (n <= 0) return;
            if (relay) signalsInFlight |= 1UL << (id - RidgeFeature.WoodLimit);
            else featuresInFlight |= 1UL << id;
            for (int k = 0; k < n; k++)
            {
                float phase = k * 2.39996f + id;
                float f = (k * 7 % 17) / 16f;
                var outward = new Vector3(Mathf.Cos(phase), 0, Mathf.Sin(phase));
                bool upper = k % 3 != 0;
                var point = upper ? high : low;
                bool stone = !relay && !grove && !upper;
                Color colour = relay ? (upper ? profile.Contact : profile.Ejecta) : stone ? Steel :
                    upper ? Color.Lerp(new Color(.29f,.42f,.098f), Branches.Ejecta, f) : Splinters.Contact;
                float size = k == 0 ? profile.Diameter : relay ? .048f + .055f * f :
                    stone ? .21f : upper ? .17f + .21f * f : .11f + .12f * f;
                float life = relay ? .17f + .16f * f : stone ? .32f : upper ? .77f + .47f * f : .45f;
                var velocity = outward * (relay ? 2 + 4 * f : .89f + 2.12f * f) +
                    Vector3.up * (relay ? 3.2f - 5 * f : upper ? .6f + 2 * f : 1.3f + f);
                Element(system, point, velocity, colour, Apparent(point, size), life,
                    relay ? 0 : (upper ? -1 : 1) * (133 + 211 * f), FeatureTag | (uint)id);
            }
        }

        private void RailBurst(bool surveyed,int span, int section, int end, bool danger, bool strong)
        {
            var bay = field.Valley.PassagePart(span, section);
            if (bay == null || !bay.gameObject.activeSelf) return;
            int n = Mathf.Min(Quantity(strong ? 16 : 8), SiteCapacity - SitePool.particleCount);
            spansInFlight=spansInFlight.With(span);
            // The raised leaf pitches around its transverse axis. Keep the
            // upward component vertical as the horizontal spray turns.
            var across = bay.rotation * Vector3.forward;
            var along = Vector3.Cross(Vector3.up, across);
            for (int i = 0; i < n; i++)
            {
                int side = (i & 1) == 0 ? 1 : -1;
                float f = i * .618034f % 1;
                var point = bay.TransformPoint(ValleyWorks.RailContact(surveyed, side, end, (i & 2) == 0 ? 1 : -1));
                bool core = i < (end == 0 ? 4 : 2);
                var velocity = core ? Vector3.up * .58f + across * (side * .11f) :
                    along * ((f - .5f) * 3) + Vector3.up * (.85f + f * 2.6f) + across * (side * (f + .52f));
                float diameter = core ? (danger ? .39f : .32f) : (danger ? .17f : .11f);
                Element(SitePool, point, velocity, danger ? Ember : Arc,
                    Apparent(point, diameter), core ? .13f : .15f + .19f * f, 0, FeatureTag | (uint)span);
            }
        }

        private void ThrowSpray(int span, ValleyFall.Entry contact, int side, Quaternion heading)
        {
            int n = Mathf.Min(Quantity(16), SiteCapacity - SitePool.particleCount);
            spansInFlight=spansInFlight.With(span);
            for (int i = 0; i < n; i++)
            {
                float f = i * .618034f % 1;
                float rise = Mathf.Clamp(contact.Speed * (.33f + f * .39f), 1.6f, 6.12f);
                var jet = heading * new Vector3(Mathf.Sin(2.4f * i) * 2.23f, rise, side * (.28f + 2.26f * f));
                jet.z -= .36f; // downstream is fixed to the river
                var colour = Color.Lerp(new Color(.43f,.68f,.72f,.85f), new Color(.86f,.97f,.96f), f);
                Element(SitePool, contact.Point, jet, colour, Apparent(contact.Point, .12f + .22f * (1 - f)),
                    2 * rise / 9.81f, 0, FeatureTag | (uint)span);
            }
        }
    }
}
