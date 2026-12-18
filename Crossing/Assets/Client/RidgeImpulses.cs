#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Art direction follows CU-Y46, FS-Y23, CU/FS-D01 and the two reel
    // handoffs. Only the receipt may launch a weapon. The target chooses
    // its own response even when the source is completely redacted.
    internal sealed partial class RidgeEffects
    {
        private const int BurstCapacity = 1024;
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
            return (body.Seat == view.Seat ? view.Own : view.Rival) == Side.Custodians
                ? FinishKind.Ceramic : FinishKind.Basalt;
        }

        private readonly struct Gun
        {
            internal readonly AnimationCurve Taper;
            internal readonly Color Breech, Tip;
            internal readonly float Weight;
            internal readonly bool Heavy;

            internal Gun(FinishKind finish, Hull? mount)
            {
                bool slate = finish == FinishKind.Basalt;
                Heavy = mount == Hull.Heavy;
                Weight = Heavy ? 1.28f : mount == Hull.Base || mount == Hull.Tower ? 1.10f :
                    mount == Hull.Cutter ? (slate ? .97f : 1.22f) : mount == Hull.Patrol ? .88f : .73f;
                Taper = slate ? Rail : Slit;
                Breech = slate ? new Color(1, .49f, .13f, .40f) : new Color(1, .88f, .52f, .90f);
                Tip = slate ? new Color(1, .89f, .59f, .98f) : new Color(.81f, .93f, 1, .62f);
                if (finish == FinishKind.Bare)
                {
                    Taper = Unknown;
                    Breech = new Color(.84f, .84f, .82f, .47f);
                    Tip = new Color(.95f, .95f, .93f, .74f);
                }
            }

            // A single line covers the resolved segment. Tapers read in
            // opposite ways even with the colour removed.
            private static readonly AnimationCurve Rail = AnimationCurve.Linear(0, .40f, 1, 1.15f);
            private static readonly AnimationCurve Slit = AnimationCurve.Linear(0, 1.20f, 1, .38f);
            private static readonly AnimationCurve Unknown = AnimationCurve.Constant(0, 1, .81f);
        }

        private static readonly Color
            Porcelain = new(.91f, .91f, .86f), Backing = new(.15f, .33f, .52f),
            Graphite = new(.19f, .17f, .16f), Brass = new(.91f, .58f, .20f),
            Steel = new(.61f, .60f, .55f), Spark = new(1, .97f, .85f),
            Chalk = new(.83f, .83f, .74f, .43f), Grit = new(.35f, .31f, .28f, .46f);

        // Perceived size assistance ends before survey distance. Never scale
        // an emitter's world offset, the gun socket, or the struck footprint.
        private float Apparent(Vector3 point, float diameter)
        {
            float distance = Vector3.Distance(field.Lens.transform.position, point);
            return diameter * (1 + .48f * Mathf.InverseLerp(16, 52, distance));
        }

        private int Quantity(int count) => level == 2 ? count : level == 1 ? (count + 2) / 3 : 0;

        // A positioned element stays in world coordinates while the pooled
        // emitter moves. Only real tumbling fragments have angular velocity.
        private static void Element(ParticleSystem system, Vector3 at, Vector3 velocity, Color colour,
            float diameter, float seconds, float roll = 0)
        {
            system.Emit(new ParticleSystem.EmitParams
            {
                position = at, velocity = velocity, startColor = colour, startSize = diameter,
                startLifetime = seconds, rotation = roll * .31f, angularVelocity = roll
            }, 1);
        }

        private static void Grain(ParticleSystem system, Vector3 at, Vector3 direction, Color colour,
            int count, float spin = 0)
        {
            if (count <= 0) return;
            system.transform.SetPositionAndRotation(at, Quaternion.FromToRotation(Vector3.forward, direction));
            system.Emit(new ParticleSystem.EmitParams { startColor = colour, angularVelocity = spin }, count);
        }

        private static Vector3 Across(Vector3 direction)
        {
            var axis = Vector3.Cross(Vector3.up, direction);
            return axis.sqrMagnitude < 1e-6f ? Vector3.right : axis.normalized;
        }

        private void Discharge(DuelView view, Contact? actor, Vector3 ground, Vector3 port, Vector3 hit, float now)
        {
            var finish = Finish(view, actor);
            var gun = new Gun(finish, actor?.Kind);
            Streak(port, hit, now, gun);
            int count = Mathf.Min(receiptLimit, Quantity(4));
            if (count == 0) return;

            Vector3 bore = (hit - port).normalized;
            if (actor?.Kind == Hull.Cutter)
            {
                CutterFlash(port, bore, count, finish == FinishKind.Ceramic);
                return;
            }
            Vector3 side = Across(bore);
            float flash = Apparent(port, .18f * gun.Weight);
            bool slit = finish == FinishKind.Ceramic;
            Element(muzzle, port, bore * .12f, slit ? new Color(1, .91f, .69f) : Spark,
                flash, slit ? .093f : .069f);
            if (count == 1) return;
            if (finish == FinishKind.Bare)
            {
                Grain(muzzle, port, bore, Steel, count - 1);
                return;
            }

            if (slit)
            {
                // One lit lip, two lateral vents, including when PortB fired.
                // The Heavy lifts loose grit at its forward feet.
                if (count >= 3)
                {
                    Vector3 exhaust = bore * 1.08f + Vector3.up * .65f;
                    Element(muzzle, port, exhaust + side * 3.3f, Brass, .052f, .081f);
                    Element(muzzle, port, exhaust - side * 3.3f, Brass, .052f, .081f);
                }
                if (count == 3) return;
                if (gun.Heavy)
                {
                    Vector3 ahead = Vector3.Cross(side, Vector3.up);
                    Element(muzzle, ground + ahead * .49f + Vector3.up * .054f,
                        ahead * .85f + Vector3.up * .52f, Chalk, .52f, .18f);
                }
                else Element(muzzle, port, bore * 4.6f, Spark, .058f, .061f);
            }
            else
            {
                // Single axial streak. A wide, cooler sleeve clears the short
                // Heavy bore. There is no pressure effect on the narrow rail.
                Element(muzzle, port, bore * (gun.Heavy ? 5.4f : 8.3f), Brass,
                    gun.Heavy ? .103f : .058f, gun.Heavy ? .094f : .073f);
                if (count < 3) return;
                if (gun.Heavy)
                {
                    for (int i = 2; i < count; i++)
                        Element(muzzle, port, bore * 1.45f + side * (i == 2 ? .8f : -.8f),
                            new Color(.68f, .53f, .37f, .46f), .32f, .174f);
                }
                else Grain(muzzle, port, bore, Brass, count - 2);
            }
        }

        private void Strike(FinishKind shell, Vector3 point, Vector3 normal, float force)
        {
            int count = Mathf.Min(receiptLimit, Quantity(7));
            bool ceramic = shell == FinishKind.Ceramic;
            Color face = ceramic ? Porcelain : shell == FinishKind.Basalt ? Graphite : Steel;
            Element(impact, point, normal * .12f, shell == FinishKind.Basalt ? new Color(1, .76f, .36f) : Spark,
                Apparent(point, .205f * force), Exposure);
            if (count == 1) return;
            // In the absence of a witnessed launch the only axis is up.
            if (ceramic)
                Element(impact, point, normal * (1.30f * force), Chalk, .40f * force, .218f);
            else
                Element(impact, point, normal * (2.24f * force), shell == FinishKind.Basalt ? Brass : Steel, .095f, .15f);
            if (count <= 2) return;
            Element(impact, point, normal * ((ceramic ? 2.18f : .94f) * force),
                face, (ceramic ? .142f : .129f) * force, .327f, ceramic ? 290 : -176);
            Grain(impact, point, normal, face, count - 3, ceramic ? 335 : -202);
        }

        // Actual ship muzzle only. CU-N03 has a single white core and a brief
        // smoke collar. FS-N11 puts the heat along the uncovered bronze rail.
        private void CutterFlash(Vector3 port, Vector3 bore, int count, bool ivory)
        {
            Element(muzzle, port, bore * .12f, ivory ? Spark : new Color(1, .74f, .34f),
                Apparent(port, ivory ? .25f : .17f), ivory ? .086f : .061f);
            if (count < 2) return;
            Element(muzzle, port, bore * (ivory ? 6.6f : 13f), ivory ? Spark : Brass,
                ivory ? .13f : .064f, ivory ? .075f : .088f);
            if (count < 3) return;
            if (ivory)
            {
                Element(muzzle, port, bore * 2.15f + Vector3.up * .7f, Chalk, .55f, .186f);
                if (count > 3) Element(muzzle, port, bore * 3.1f, Brass, .165f, .056f);
            }
            else
            {
                Element(muzzle, port, bore * 7.7f, Spark, .058f, .063f);
                if (count > 3) Element(muzzle, port, bore * 18f, Brass, .038f, .069f);
            }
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
            float halfBeam = RidgeFleetView.Beam(victim.Kind, !ivory) * .5f;
            float halfLength = RidgeFleetView.HalfLength(victim.Kind, !ivory);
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

        private void Collapse(DuelView view, Contact? victim, FinishKind shell, Vector3 ground, Vector3 hit)
        {
            int count = Mathf.Min(receiptLimit, Quantity(26));
            var form = Failure(victim?.Kind);
            float radius = victim == null ? .4f : RidgeField.Radius(view, victim);
            bool workshop = victim?.Kind is Hull.Base or Hull.Depot;
            float depth = workshop ? RidgeLayout.PadHalfZ * .001f : radius;
            float drop = Mathf.Max(.15f, (hit.y - ground.y) * form.Rise);
            bool ivory = shell == FinishKind.Ceramic;
            Color plate = ivory ? Porcelain : shell == FinishKind.Basalt ? Graphite : Steel;
            Color lip = ivory ? Backing : shell == FinishKind.Basalt ? Brass : Steel;
            int pieces = Mathf.Clamp(count / 4, 1, form.Sections);
            // The impulse and plate release are concurrent. Gravity carries
            // each section toward the surveyed feet while the lower material
            // spreads and dissipates. No deferred callbacks survive CutView.
            float gravity = Mathf.Max(.1f, -Physics.gravity.y);
            for (int i = 0; i < pieces; i++)
            {
                float yaw = (i + .19f + .085f * (i % 3)) * (2 * Mathf.PI / pieces);
                var rim = new Vector3(Mathf.Cos(yaw), 0, Mathf.Sin(yaw));
                if (workshop) rim /= Mathf.Max(Mathf.Abs(rim.x), Mathf.Abs(rim.z));
                float height = drop * (1 - .11f * (i % 3));
                Vector3 origin = ground + new Vector3(rim.x * radius * form.Breadth, height,
                    rim.z * depth * form.Breadth);
                float lift = ivory ? .69f : shell == FinishKind.Basalt ? -.47f : .10f;
                float fall = (lift + Mathf.Sqrt(lift * lift + 2 * gravity * height)) / gravity;
                float roll = (ivory ? 281 : shell == FinishKind.Basalt ? -127 : 187) * (1 + .14f * i);
                Element(fracture, origin, Vector3.up * lift + rim * (ivory ? .87f : .52f),
                    i == 1 ? lip : plate, form.Size * (i == 1 ? .64f : 1), Mathf.Min(1.1f, fall), roll);
            }
            count -= pieces;
            int puffs = Mathf.Min(count, pieces);
            for (int i = 0; i < puffs; i++)
            {
                float yaw = (i + .65f) * (2 * Mathf.PI / puffs);
                var rim = new Vector3(Mathf.Cos(yaw), 0, Mathf.Sin(yaw));
                Vector3 foot = ground + new Vector3(.74f * radius * rim.x, .059f, .74f * depth * rim.z);
                Element(fracture, foot,
                    Vector3.up * 1.86f + rim * .93f, ivory ? Chalk : Grit,
                    .31f + .85f * form.Size, .401f);
            }
            Grain(fracture, hit, Vector3.up, plate, count - puffs, ivory ? 410 : -216);
        }

        // Continuous condition only. The owner of the observed structure
        // controls retirement, including same-tick fog and occupant changes.
        private void VentSmoke(DuelView view, Contact body, ParticleSystem emitter, Vector3 vent, bool critical)
        {
            if (Finish(view, body) == FinishKind.Ceramic)
                Burst(emitter, vent, new Vector3(.13f, 1, .08f), critical ? Vapour : Mist);
            else
                Burst(emitter, vent, new Vector3(.58f, 1, .20f), critical ? Soot : Exhaust);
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
                Vector3 post = ServicePost(receiver.Kind, center, field.Member(worker) - center);
                socket = new UnityEngine.Pose(post, Quaternion.identity);
            }
            else
            {
                var current = field.SupplySocket(view, receiver);
                if (!current.HasValue) return;
                socket = current.Value;
            }
            int count = Quantity(pickup ? 7 : 12);
            if (count == 0) return;
            Element(weld, socket.position, socket.up * .12f, Brass,
                Apparent(socket.position, pickup ? .116f : .148f), .100f);
            // The CU coupling closes across a bar. On FS the amber catches
            // seat around the circular receiver, from the flange inwards.
            for (int i = 0; i < count - 1; i++)
            {
                float phase = (i + .5f) / (count - 1);
                float angle = phase * (2 * Mathf.PI);
                Vector3 offset = view.Own == Side.Custodians
                    ? socket.right * (.21f * (2 * phase - 1))
                    : (socket.right * Mathf.Cos(angle) + socket.forward * Mathf.Sin(angle)) * .158f;
                offset += socket.up * .105f;
                Element(weld, socket.position + offset, -offset * 5.8f, Brass, .050f, .132f);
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
            Element(weld, point, axis * .12f, pin, Apparent(point, paid ? .16f : .114f), paid ? .145f : .082f);
            if (count == 1) return;

            // Pin sparks along the glazed seam, or short filings dropping
            // away from the clamp. A paid patch need not be a full repair.
            Vector3 tangent = Across(axis);
            float reach = ivory ? .125f : .065f;
            int joints = Mathf.Min(count - 1, 2);
            for (int i = 0; i < joints; i++)
            {
                float sign = i == 0 ? 1 : -1;
                Element(weld, point + tangent * (reach * sign),
                    axis * (ivory ? 1.63f : .54f) + tangent * (.51f * sign),
                    ivory ? Spark : Brass, .047f, ivory ? .12f : .17f);
            }
            Grain(weld, point, axis, ivory ? new Color(.55f, .82f, 1) : Brass, count - 1 - joints);
        }
    }
}
