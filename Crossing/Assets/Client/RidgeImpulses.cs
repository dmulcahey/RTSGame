#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // The land profiles follow CU-N12/14 and FS-N07/12. A receipt launches
    // from the mount once, including on the CU twin. The target chooses
    // its own response even when the source is completely redacted.
    internal sealed partial class RidgeEffects
    {
        private static readonly int BurstCapacity = TracePool.BatchLimit;
        private int receiptLimit = BurstCapacity;
        private static readonly List<ParticleSystemVertexStream> ImpulseStreams = new()
        {
            ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
            ParticleSystemVertexStream.UV, ParticleSystemVertexStream.RotationSpeed,
            ParticleSystemVertexStream.AgePercent
        };

        private enum FinishKind { Bare, Ceramic, Basalt }
        private enum ActionCue { Working, Paid, Fit }

        private static FinishKind Finish(DuelView view, Contact? body)
        {
            if (body == null) return FinishKind.Bare;
            return (view.FactionOf(body.Seat)) == Side.Custodians
                ? FinishKind.Ceramic : FinishKind.Basalt;
        }

        internal readonly struct Gun
        {
            internal readonly uint Profile;
            internal readonly Color Breech, Tip, LightColour;
            internal readonly float Weight, Duration;
            internal readonly bool Heavy, Bronze;
            internal bool RailShot => Bronze && !Heavy;

            // Both picture and sound use only the already disclosed shooter.
            internal static Gun At(DuelView view, Contact source) =>
                new(Finish(view, source) == FinishKind.Basalt, source.Kind);

            internal static Gun FromProfile(uint profile) => new((profile & 1u) != 0, (Hull)(profile >> 1));

            internal Gun(bool slate, Hull mount)
            {
                Bronze = slate;
                Profile = ((uint)mount << 1) | (slate ? 1u : 0u);
                Heavy = mount == Hull.Heavy;
                Weight = Heavy ? 1.28f : mount == Hull.Base || mount == Hull.Tower ? 1.10f :
                    mount == Hull.Cutter ? (slate ? .97f : 1.22f) : mount == Hull.Patrol ? .88f : .73f;
                // These are visual decay times, independent of weapon rate.
                // The pale puff goes dark early, the amber rail leaves a longer ember.
                Duration = slate ? (Heavy ? .102f : .126f * Weight) : .084f * Weight;
                LightColour = slate ? new Color(1, .49f, .12f) : new Color(.72f, .88f, 1);
                Breech = slate ? new Color(1, .56f, .13f) : new Color(.85f, .95f, 1);
                Tip = slate ? new Color(1, .73f, .32f) : new Color(.54f, .79f, 1);
                if (mount == Hull.Cutter && !slate)
                {
                    LightColour = Breech = new Color(1, .79f, .47f);
                    Tip = Ember;
                }
            }

            // Tapers read in opposite ways even with the colour removed.
            private const float RailStart = .90f, RailEnd = 1.14f, SlitStart = 1.17f, SlitEnd = .89f;
            // The Heavy and Cutwater release a short pressure cone. Leave
            // the narrow Far Shore rail and the pale Patrol slit distinct.
            private const float ConeStart = 1.28f, ConeEnd = .60f;
            internal bool Cutwater => !Bronze && (Hull)(Profile >> 1) == Hull.Cutter;
            internal float GasReach(float metres) => Mathf.Min(Weight, metres * .8f);

            // CU-N03 shows a short hot tongue at the active barrel. Its
            // length never advances. The independently resolved impact is
            // present at onset. Without particles keep the full aim cue.
            internal Vector3 ExposureEnd(Vector3 port, Vector3 hit, bool withImpacts)
            {
                if (!Cutwater || !withImpacts) return hit;
                Vector3 axis = hit - port;
                float length = axis.magnitude;
                return length > 0 ? port + axis * (.60f * GasReach(length) / length) : port;
            }

            // The bright centre covers a fraction of a particle. Resolve
            // the Guard's one-tick glint without extending its time or path.
            internal float RoundGlint => (RailShot ? .184f : .225f) * Weight;
            internal bool Cone => Heavy || Cutwater;
            internal float StartScale => Cone ? ConeStart : Bronze ? RailStart : SlitStart;
            internal float EndScale => Cone ? ConeEnd : Bronze ? RailEnd : SlitEnd;

            // A single exposure at both ends. Only the optical falloff
            // changes, never the event time, recoil, flash or pool lifetime.
            internal float TraceHeat(float remaining)
            {
                float heat = Mathf.Clamp01(remaining);
                if (Heavy) return heat * heat;
                return Cutwater ? .5f * heat * (1 + heat) : heat;
            }
            // Signed metres along the resolved ray distinguish the rail.
            // Negative V gives a broad pressure release to the Heavy bore.
            internal Vector2 TraceSpan(float metres) =>
                new(metres * ((RailShot ? -1 : 1) / Weight), Heavy ? -1 : 1);
            internal float Range => Weight * (Bronze ? 1.56f : 1.94f);
            internal float TipDiameter => (RailShot ? .074f : .115f) * Weight;
            internal AnimationCurve Taper => Cone ? Curves.Cone : Bronze ? Curves.Rail : Curves.Slit;
            private static class Curves
            {
                internal static readonly AnimationCurve Cone = AnimationCurve.Linear(0, ConeStart, 1, ConeEnd);
                internal static readonly AnimationCurve Rail = AnimationCurve.Linear(0, RailStart, 1, RailEnd);
                internal static readonly AnimationCurve Slit = AnimationCurve.Linear(0, SlitStart, 1, SlitEnd);
            }
        }

        private static readonly Color
            Porcelain = new(.91f, .91f, .86f), Backing = new(.15f, .33f, .52f),
            Graphite = new(.19f, .17f, .16f), Brass = new(.91f, .58f, .20f),
            Steel = new(.61f, .60f, .55f), Spark = new(1, .97f, .85f),
            Chalk = new(.87f, .87f, .80f, .47f), Grit = new(.32f, .28f, .25f, .48f),
            Ember = new(1, .61f, .20f), Arc = new(.81f, .94f, 1);

        // Perceived size assistance ends before survey distance. Never scale
        // an emitter's world offset, the gun socket, or the struck footprint.
        private float Apparent(Vector3 point, float diameter) =>
            Apparent(Vector3.Distance(field.Lens.transform.position, point), diameter);

        private static float Apparent(float distance, float diameter) =>
            diameter * (1 + .86f * Mathf.InverseLerp(12, 58, distance));

        private int Quantity(int count) => level == 2 ? count : level == 1 ? (count + 2) / 3 : 0;

        // A positioned element stays in world coordinates while the pooled
        // emitter moves. Only real tumbling fragments have angular velocity.
        // The mixed chip pool reserves positive signed IDs for surviving
        // targets. High-bit seeds belong to work, sites or a terminal hit.
        private const uint UnboundChip = 0x80000000u;
        private void Element(ParticleSystem system, Vector3 at, Vector3 velocity, Color colour,
            float diameter, float seconds, float roll = 0, uint source = 0)
        {
            var part = new ParticleSystem.EmitParams
            {
                position = at, velocity = velocity, startColor = colour, startSize = diameter,
                startLifetime = seconds, rotation = roll * .31f, angularVelocity = roll
            };
            if (source != 0) part.randomSeed = source;
            else if (system == impact) part.randomSeed = UnboundChip;
            system.Emit(part, 1);
        }

        private static void Grain(ParticleSystem system, Vector3 at, Vector3 direction, Color colour,
            int count, float spin = 0, uint owner = 0)
        {
            if (count <= 0) return;
            var rotation = Quaternion.FromToRotation(Vector3.forward, direction);
            system.transform.SetPositionAndRotation(at, rotation);
            var grain = new ParticleSystem.EmitParams { startColor = colour, angularVelocity = spin };
            // Both loose grains must keep the same full contact ID. Turn
            // the native cone for the second sample to separate their paths.
            if (owner != 0)
            {
                grain.randomSeed = owner;
                system.Emit(grain, 1);
                if (--count == 0) return;
                system.transform.rotation = rotation * Quaternion.AngleAxis(137.5f, Vector3.forward);
            }
            system.Emit(grain, count);
        }

        private static Vector3 Across(Vector3 direction)
        {
            var axis = Vector3.Cross(Vector3.up, direction);
            return axis.sqrMagnitude < 1e-6f ? Vector3.right : axis.normalized;
        }

        private void Discharge(DuelView view, Contact actor, Vector3 ground, Vector3 port, Vector3 hit,
            float now, in BattleEvent shot)
        {
            var gun = Gun.At(view, actor);
            Streak(port, hit, now, gun, shot, view.CombatRules);
            Pressure(actor, ground, port, (hit - port).normalized, gun,
                gun.GasReach(Vector3.Distance(port, hit)), 0);
        }

        // Both fire paths share the modelled gas at the bore. A travelling
        // round supplies direction only. No vent sample represents its flight.
        private void Pressure(Contact actor, Vector3 ground, Vector3 port, Vector3 bore,
            in Gun gun, float reach, float age)
        {
            int count = Mathf.Min(receiptLimit, Quantity(4));
            if (count == 0) return;

            // All four launch samples have explicit speed, size and lifetime.
            // Tag only this dedicated world-space pool for selective sight loss.
            void Gas(Vector3 at, Vector3 velocity, Color tint, float size, float life)
            {
                if (age >= life) return;
                if (age > 0)
                {
                    // A coalesced report must not replay a fresh flash.
                    at += velocity * age;
                    tint.a *= 1 - age / life;
                    life -= age;
                }
                Element(muzzle, at, velocity, tint, size, life, source: (uint)actor.Id);
            }
            emitters.Add(actor.Id);
            bool ivory = !gun.Bronze;
            bool rail = gun.RailShot;
            float scale = gun.Weight;
            // CU-N03. The socket and white throat light together. Two
            // asymmetric lobes peel apart over the barrel's recoil. The
            // warm core stays inside the short tongue for its entire life.
            if (gun.Cutwater)
            {
                var throat = port + bore * (.22f * reach);
                Gas(port, bore * .12f, Ember, Apparent(port, .50f * scale), gun.Duration);
                if (count > 1) Gas(throat, bore * reach, Spark, Apparent(port, .38f * scale), gun.Duration * .64f);
                if (count <= 2) return;
                Vector3 curl = Across(bore) * (2.1f * reach);
                Vector3 plume = bore * (1.6f * reach) + Vector3.up * .86f;
                Gas(throat, plume + curl, Chalk, Apparent(port, .76f * scale), .30f);
                if (count > 3)
                    Gas(throat, plume * .78f - curl, new Color(.68f, .65f, .61f, .46f),
                        Apparent(port, .62f * scale), .23f);
                return;
            }
            // CU-N12 vents along the barrel. Keep the compact white
            // flash separate from the round supplied by the flight ledger.
            if (ivory && actor.Kind == Hull.Patrol)
            {
                Gas(port, bore * .12f, Arc, Apparent(port, .348f * scale), gun.Duration);
                if (count > 1) Gas(port, bore * (3.8f * reach), Chalk, Apparent(port, .54f * scale), .234f);
                if (count > 2) Gas(port, bore * (1.9f * reach) + Vector3.up * .62f,
                    Chalk, Apparent(port, .38f * scale), .193f);
                if (count > 3) Gas(port, bore * .8f, Spark, Apparent(port, gun.TipDiameter), .046f);
                return;
            }
            // One pressure node centred on the live socket.
            Color centre = ivory ? Arc : new Color(1, .79f, .40f);
            float crown = rail ? .254f : gun.Bronze ? .418f : .348f;
            Gas(port, bore * .12f, centre, Apparent(port, crown * scale), gun.Duration);
            if (count == 1) return;

            // FS-N07/11 reach a needle just ahead of the crown.
            Vector3 tip = port + bore * ((rail ? .085f : .047f) * reach);
            Gas(tip, bore * ((rail ? 10.2f : 5.3f) * reach),
                rail ? Ember : Spark, Apparent(port, gun.TipDiameter),
                rail ? .084f : .073f);
            if (count == 2) return;

            var side = Across(bore);
            if (rail)
            {
                // No second streak. The bronze vent throws a brief return
                // of hot gas around the open forward sector.
                Gas(tip, bore * 3.6f + Vector3.up * .26f, Spark, .083f, .063f);
                if (count > 3)
                    Gas(port, Vector3.up * .84f - bore * .91f,
                        new Color(.60f, .39f, .24f, .36f), .38f * scale, .206f);
                return;
            }
            Color gas = ivory ? new Color(.88f, .89f, .90f, .42f) : new Color(.67f, .49f, .32f, .48f);
            // Spread the gas across the Heavy lip.
            float driftSpeed = ivory ? 2.40f : 1.75f;
            Vector3 drift = (gun.Cone ? bore * .5f : bore) * driftSpeed + Vector3.up * .85f;
            float spread = gun.Cone ? driftSpeed : .77f;
            Gas(tip, drift + side * spread, gas,
                Apparent(port, (ivory ? .424f : .562f) * scale), ivory ? .234f : .167f);
            if (count == 3) return;
            if (gun.Heavy && ivory)
            {
                // CU-Y46. The shoe sheds a little grit under recoil.
                Vector3 ahead = Vector3.Cross(side, Vector3.up);
                Gas(ground + ahead * .49f + Vector3.up * .054f,
                    ahead * .85f + Vector3.up * .52f, Chalk, .52f, .187f);
            }
            else Gas(tip, drift * .68f - side * (gun.Cone ? spread : 1.31f), gas, .33f * scale, .193f);
        }

        // A shared lip can receive more than one hit on the same tick.
        // Use the receiver's existing loss response for all three pieces
        // so different hits do not eject perfectly superposed foil.
        internal static Vector3 FoilRelease(Vector3 outward, Vector3 along, float response) =>
            (outward * .64f + along * .79f) * response;

        private void Strike(FinishKind shell, Vector3 point, Vector3 normal, float force,
            Vector3? leaf=null, int recipient=0)
        {
            int count = Mathf.Min(receiptLimit, Quantity(7));
            if (count == 0) return;
            if (recipient > 0) struck.Add(recipient);
            uint tag = recipient > 0 ? (uint)recipient : UnboundChip;
            void Chip(Vector3 velocity, Color colour, float diameter, float life, float roll = 0) =>
                Element(impact, point, velocity, colour, diameter, life, roll, tag);
            bool ceramic = shell == FinishKind.Ceramic;
            bool slate = shell == FinishKind.Basalt;
            Color face = ceramic ? Porcelain : slate ? Graphite : Steel;
            Color hot = slate ? Ember : Spark;
            float turn = ceramic ? 353 : -245;
            // A masked source supplies only up. Do not derive a bearing from
            // the armoured face, the camera or a previous actor.
            Vector3 tangent = Across(normal);
            Chip(normal * .12f, hot, Apparent(point, .364f * force), .124f);
            if (count == 1) return;
            if(slate && leaf.HasValue)
            {
                // Reserved slow negative roll on the existing impact stream.
                var chippedSlate=new Color(.105f,.136f,.227f);
                var along=Vector3.Cross(leaf.Value,Vector3.up).normalized;
                var outboard=FoilRelease(leaf.Value, along, force);
                // FS-N07. Let the thin backing catch light above the rim
                // while the two dark scales fall on different sides of it.
                // Only the disclosed, fitted leaf supplies these axes.
                Chip(outboard + Vector3.up * 1.85f, Brass, Apparent(point, .16f), .36f, -72);
                if (count > 2) Chip(outboard - along * (1.72f * force) + Vector3.up * .54f,
                    chippedSlate, Apparent(point, .13f), .348f, -245);
                if (count > 3) Chip(outboard + along * (.52f * force) - Vector3.up * .25f,
                    chippedSlate, Apparent(point, .11f), .325f, -317);
                if (count > 4) Chip(normal * force, Grit, Apparent(point, .44f * force), .162f);
                Grain(impact,point,normal,Graphite,count-5,-341,tag);
                return;
            }
            // A pale chalk fan clears the ceramic lip. A darker, denser
            // puff stays close to the folded face. Keep the same owner,
            // onset and expiry even without a disclosed incoming direction.
            Chip(normal * ((slate ? .94f : 1.83f) * force),
                ceramic ? Chalk : Grit, Apparent(point, (slate ? .32f : .472f) * force), .266f);
            if (count <= 2) return;

            // CU-N10 drops a broken ceramic lip. On FS-N10 a shorter dark
            // scale falls clear of the brass underneath. Keep both at low detail.
            Chip((normal * (ceramic ? 1.78f : .97f) + tangent * (slate ? 1.23f : .50f)) * force,
                face, Apparent(point, (ceramic ? .153f : .121f) * force), .348f, turn);
            if (count <= 3) return;
            Chip((normal * 3.32f - tangent * 2.14f) * force,
                hot, Apparent(point, .078f), .148f);
            if (count <= 4) return;
            Chip((normal * 2.35f + tangent * 2.74f) * force,
                slate ? Brass : Arc, Apparent(point, .054f), .186f);
            Grain(impact, point, normal, face, count - 5, turn * 1.37f, tag);
        }

        // Waterline effects only at points on the public wet survey. Hull
        // attitude and the struck surface are sufficient. No cargo, occupants,
        // private approach or attack direction feed this response.
        private static bool WaterUnder(RidgeMap layout, Vector3 point)
        {
            var coast = layout.Coast;
            if (coast == null) return false;
            int x = RidgeLayout.OriginX + Mathf.RoundToInt(point.x * 1000);
            int y = layout.MainY - Mathf.RoundToInt(point.z * 1000);
            if (!coast.Wet(x, y)) return false;
            foreach (var rock in coast.Rocks)
                if (x >= rock.L && x <= rock.R && y >= rock.T && y <= rock.B) return false;
            return true;
        }

        private void Founder(DuelView view, Contact victim, FinishKind shell, Vector3 rootPoint, Vector3 hit)
        {
            int left = Mathf.Min(receiptLimit, Quantity(26));
            if (left <= 0) return;
            bool ivory = shell == FinishKind.Ceramic;
            bool dock = victim.Kind == Hull.Dock;
            var attitude = Quaternion.Euler(0, RidgeFleetView.Heading(view.Layout, victim, 0), 0);
            Vector3 side = attitude * Vector3.right, bow = attitude * Vector3.forward;
            float halfBeam = RidgeFleetView.Beam(victim.Kind, !ivory,victim.WorldScale,victim.Scale) * .5f;
            float halfLength = RidgeFleetView.HalfLength(victim.Kind, !ivory,victim.WorldScale,victim.Scale);
            float g = Mathf.Max(.1f, -Physics.gravity.y);
            var plate = ivory ? Porcelain : Graphite;
            var wash = new Color(.80f, .92f, .95f, .51f);

            // Fragments stop at the first crossing of the free surface.
            // Dark side scales drop first. A lifted foil falls last.
            void Fall(Vector3 start, Vector3 velocity, Color tint, float diameter, float spin)
            {
                if (left == 0) return;
                float height = Mathf.Max(.01f, start.y - RidgeFleetView.Water);
                float lift = velocity.y;
                float time = (lift + Mathf.Sqrt(lift * lift + 2 * g * height)) / g;
                Element(fracture, start, velocity, tint, diameter, time, spin);
                left--;
            }

            void Sheet(Vector3 at, Vector3 outwards, float rise)
            {
                if (left == 0 || !WaterUnder(view.Layout, at)) return;
                at.y = RidgeFleetView.Water + .042f;
                float lift = Mathf.Sqrt(2 * g * rise);
                Fall(at, outwards * 1.3f + Vector3.up * lift, wash, .83f, 0);
                Fall(at, outwards * 2.8f + Vector3.up * (lift * .55f), wash, .60f, 0);
                Fall(at, outwards * 1.7f + Vector3.up * (lift * .82f), new Color(.88f, .95f, 1, .73f), .11f, 0);
            }

            if (dock)
            {
                // A commissioning rack has neither a full roof nor occupied
                // pier arms. Only completed works can break at the fenders.
                if (victim.BuildTicks == 0)
                {
                    for (int i = -1; i <= 1; i += 2)
                    {
                        var lamp = field.FleetHitPoint(view, victim, rootPoint, side * i);
                        var fender = field.FleetHitPoint(view, victim, rootPoint, bow + side * i);
                        Fall(lamp, Vector3.up * 1.2f + side * i, plate, .89f, ivory ? 241 : -164);
                        Sheet(fender, -side * i, .50f);
                    }
                }
            }
            else
            {
                // CU-N05 splits amidships, FS-N05 floods by the bow. Other
                // vessels displace water at the cradle or boarding threshold.
                float station = victim.Kind switch
                {
                    Hull.Ferry => .78f,
                    Hull.Skimmer => .28f,
                    _ => ivory ? .04f : .71f
                };
                Vector3 split = rootPoint + bow * (halfLength * station);
                float spread = halfBeam * (station > .6f ? .56f : .79f);
                float lift = ivory ? 3.76f : -.39f;
                for (int i = -1; i <= 1; i += 2)
                {
                    Vector3 edge = rootPoint + side * (i * halfBeam * .81f);
                    Fall(edge + Vector3.up * .88f, side * (1.27f * i) + Vector3.up * lift,
                        plate, i < 0 ? .83f : .63f, ivory ? 262 : -151);
                }
                if (!ivory && victim.Kind == Hull.Cutter)
                    Fall(rootPoint - bow * (.64f * halfLength) + Vector3.up * 1.61f,
                        Vector3.up * 2.26f - side * .52f, Brass, .84f, -84);
                for (int i = -1; i <= 1; i += 2)
                    Sheet(split + side * (spread * i), side * i + bow * station, ivory ? 1.04f : .79f);
            }
            // Keep the small fragments inside the same receipt allocation.
            Grain(fracture, hit, Vector3.up, plate, left, ivory ? 315 : -169);
        }

        private readonly struct Breakup
        {
            internal readonly int Sections;
            internal readonly float Breadth, Rise, Size;
            internal Breakup(int sections, float breadth, float rise, float size)
            {
                Sections = sections;
                Breadth = breadth;
                Rise = rise;
                Size = size;
            }
        }

        // Portions of the observed body's radius and height. A tower loses
        // its crown. A long workshop sheds its edges from lower down.
        private static Breakup Failure(Hull? kind) => kind switch
        {
            Hull.Base => new(6, .83f, 1.15f, .57f),
            Hull.Depot => new(5, .93f, .76f, .44f),
            Hull.Tower => new(4, .47f, 1.27f, .32f),
            Hull.Heavy => new(4, .95f, 1.40f, .26f),
            Hull.Patrol => new(3, .78f, 1.27f, .20f),
            Hull.Worker => new(3, .86f, .95f, .16f),
            Hull.Scout => new(2, .52f, 1.33f, .14f),
            _ => new(2, .54f, .76f, .115f)
        };

        private void Collapse(DuelView view, Contact? victim, FinishKind shell,
            Vector3 ground, Vector3 hit, Vector3 normal)
        {
            int left = Mathf.Min(receiptLimit, Quantity(26));
            if (left == 0) return;
            var form = Failure(victim?.Kind);
            float radius = victim == null ? .4f : RidgeField.Radius(view, victim);
            bool workshop = victim?.Kind is Hull.Base or Hull.Depot;
            float depth = workshop ? RidgeLayout.PadHalfZ * .001f : radius;
            float drop = Mathf.Max(.15f, (hit.y - ground.y) * form.Rise);
            bool ivory = shell == FinishKind.Ceramic;
            bool slate = shell == FinishKind.Basalt;
            Color plate = ivory ? Porcelain : slate ? Graphite : Steel;
            Color lip = ivory ? Backing : slate ? Brass : Steel;
            int pieces = Mathf.Clamp(left / 4, 1, form.Sections);
            float g = Mathf.Max(.1f, -Physics.gravity.y);
            Vector3 outward = Vector3.ProjectOnPlane(normal, Vector3.up);
            if (outward.sqrMagnitude < 1e-6f) outward = Vector3.forward;
            else outward.Normalize();
            Vector3 tangent = Across(outward);

            // Release the larger lip from the struck side, then shorter
            // adjacent scales. Start the pieces within the former envelope.
            // RidgeIndustry owns the reported wreck and its identity.
            for (int i = 0; i < pieces; i++)
            {
                float swing = i == 0 ? .19f : (i % 2 == 0 ? -1 : 1) * (.41f + i * .67f);
                var rim = outward * Mathf.Cos(swing) + tangent * Mathf.Sin(swing);
                if (workshop) rim /= Mathf.Max(Mathf.Abs(rim.x), Mathf.Abs(rim.z));
                float height = drop * (i == 0 ? .91f : .64f + .14f * (i % 3));
                Vector3 edge = new Vector3(rim.x * radius, 0, rim.z * depth);
                Vector3 origin = ground + edge * (form.Breadth * (i == 0 ? .83f : .56f)) + Vector3.up * height;
                float lift = ivory ? 1.09f : slate ? -.63f : .10f;
                lift += .33f * (i % 3);
                float fall = (lift + Mathf.Sqrt(lift * lift + 2 * g * height)) / g;
                float roll = (ivory ? 298 : slate ? -152 : 187) * (1 + .31f * i);
                Vector3 velocity = Vector3.up * lift + rim * ((ivory ? 1.41f : 1.06f) - .09f * i);
                float size = form.Size * (i == 0 ? .94f : i == 1 ? .43f : .65f);
                Element(fracture, origin, velocity, i == 1 ? lip : plate, size, Mathf.Min(1.1f, fall), roll);
            }
            left -= pieces;
            if (left == 0) return;
            // A dying joint, a climbing dust core and early hot spall keep
            // the break local even when the actor has left the visible roster.
            var axle = ground + Vector3.up * (drop * .58f);
            Element(fracture, axle, Vector3.up * 1.05f, ivory ? Spark : Ember,
                Apparent(axle, .46f), .15f);
            if (--left == 0) return;
            Element(fracture, axle, Vector3.up * 2.53f,
                ivory ? Chalk : Grit, .53f + 1.78f * form.Size, .632f);
            if (--left == 0) return;
            int sparks = Mathf.Min(left / 2, ivory ? 3 : 5);
            for (int i = 0; i < sparks; i++)
            {
                var spray = Vector3.up * (1.53f + .59f * i) + outward * (.86f + i * .22f)
                    + tangent * (i % 2 == 0 ? 1.26f : -2.48f);
                Element(fracture, axle, spray, ivory ? Spark : Ember, .067f + .007f * i, .154f + i * .031f);
            }
            left -= sparks;

            // Broad low collapse dust clears later than the bright joint.
            // Vertical velocity keeps it above the surveyed ground to expiry.
            int puffs = Mathf.Min(left / 2, pieces);
            for (int i = 0; i < puffs; i++)
            {
                float yaw = (i + .65f) * (2 * Mathf.PI / puffs);
                var rim = new Vector3(Mathf.Cos(yaw), 0, Mathf.Sin(yaw));
                Vector3 foot = ground + new Vector3(.57f * radius * rim.x, .059f, .57f * depth * rim.z);
                Element(fracture, foot,
                    Vector3.up * 1.97f + rim * (1.18f + .17f * i), ivory ? Chalk : Grit,
                    .32f + 1.03f * form.Size, .405f);
            }
            Grain(fracture, hit, normal, plate, left - puffs, ivory ? 410 : -216);
        }

        // Continuous condition only. The owner of the observed structure
        // controls retirement, including same-tick fog and occupant changes.
        private static Response VentResponse(bool ceramic, bool critical) =>
            ceramic ? (critical ? Vapour : Mist) : (critical ? Soot : Exhaust);

        private static int VentInterval(bool critical) => critical ? 3 : 5;

        private void VentSmoke(DuelView view, Contact body, ParticleSystem emitter, Vector3 vent, bool critical)
        {
            bool ceramic = Finish(view, body) == FinishKind.Ceramic;
            Burst(emitter, vent, ceramic ? new Vector3(.13f, 1, .08f) : new Vector3(.58f, 1, .20f),
                VentResponse(ceramic, critical));
        }

        // Transfer is inferred only from two owner snapshots. The active
        // mount already has the correct deck tilt and turret rotation. Never
        // draw a connection between two actors' later positions.
        private void Couple(DuelView view, Contact worker, Contact receiver, bool pickup)
        {
            UnityEngine.Pose socket;
            if (receiver.Kind == Hull.Base || receiver.Kind == Hull.Depot)
            {
                Vector3 center = field.Member(receiver);
                Vector3 from = field.Member(worker) - center;
                var facing = Quaternion.identity;
                Vector3 post = receiver.WorldScale ? RidgeIndustry.ServicePoint(receiver,
                    view.FactionOf(receiver.Seat),center,from,out facing,bank:view.BankOf(receiver.Seat)) :
                    ServicePost(receiver.Kind,center,from);
                socket = new UnityEngine.Pose(post,facing);
            }
            else
            {
                var current = field.SupplySocket(view, receiver);
                if (!current.HasValue) return;
                socket = current.Value;
            }
            var side=view.FactionOf(worker.Seat);
            int count = Quantity(pickup ? 7 : 12);
            if (count == 0) return;
            Element(weld, socket.position, socket.up * .12f, Brass,
                Apparent(socket.position, pickup ? .148f : .198f), .127f);
            // The CU coupling closes across a bar. On FS the amber catches
            // seat around the circular receiver, from the flange inwards.
            float catchSize = Apparent(socket.position, .058f);
            for (int i = 0; i < count - 1; i++)
            {
                float phase = (i + .5f) / (count - 1);
                float angle = phase * (2 * Mathf.PI);
                Vector3 offset = side == Side.Custodians
                    ? socket.right * (.21f * (2 * phase - 1))
                    : (socket.right * Mathf.Cos(angle) + socket.forward * Mathf.Sin(angle)) * .158f;
                offset += socket.up * .105f;
                Element(weld, socket.position + offset, -offset * 5.8f,
                    side == Side.Custodians ? Spark : Brass, catchSize, .146f);
            }
        }

        private void Service(Side side, Vector3 point, Vector3 outwards, ActionCue cue, bool marine = false)
        {
            bool ivory = side == Side.Custodians;
            bool paid = cue == ActionCue.Paid;
            int count = Quantity(cue switch
            {
                ActionCue.Working => 5,
                ActionCue.Paid => 13,
                _ => 12
            });
            if (paid) count = Mathf.Min(receiptLimit, count);
            if (count == 0) return;
            Vector3 axis = outwards.normalized;
            Color pin = paid && !marine ? new Color(.68f, 1, .88f) : ivory ? Spark : new Color(1, .74f, .41f);
            float diameter = paid ? .225f : cue == ActionCue.Fit ? .194f : .150f;
            Element(weld, point, axis * .12f, pin, Apparent(point, diameter), paid ? .167f : .100f);
            if (count == 1) return;

            // CU-N13 closes up at a short, bright seam. The amber filings
            // on FS-N13 fall from the clamp, never from the worker's body.
            Vector3 tangent = Across(axis);
            Vector3 outward = Vector3.ProjectOnPlane(axis, Vector3.up);
            float reach = ivory ? .066f : .026f;
            int joints = Mathf.Min(count - 1, 2);
            float filament = Apparent(point, ivory ? .059f : .046f);
            for (int i = 0; i < joints; i++)
            {
                float sign = i == 0 ? 1 : -1;
                Vector3 kick = ivory ? axis * 1.26f + tangent * (sign * 1.60f)
                    : outward * 1.24f + tangent * (sign * .43f) - Vector3.up * (.82f + .61f * i);
                Element(weld, point + tangent * (reach * sign), kick,
                    ivory ? Arc : Ember, filament, ivory ? .135f : .184f);
            }
            Vector3 scatter = ivory ? axis : (outward - Vector3.up).normalized;
            Grain(weld, point, scatter, ivory ? Spark : Brass, count - 1 - joints);
        }
    }
}
