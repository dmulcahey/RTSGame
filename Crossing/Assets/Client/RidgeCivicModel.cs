#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    // The kit masters and pivots live in RidgeCivicGeometry. Only the mounting
    // graph is assembled here. All drives read the presented, seat-filtered
    // state, including the first frame after a load or return to sight.
    internal sealed class RidgeCivicModel
    {
        internal const string Hall = "TransitHallCU", HallGlass = "TransitHallGlassCU", Traverse = "HallTraverseCU",
            Clinic = "ClinicCU", ClinicGlass = "ClinicGlassCU", Arm = "ClinicArmCU", Gurney = "TreatmentCotCU",
            Station = "SubstationCU", StationGlass = "SubstationGlassCU", Bus = "SubstationBusCU",
            Cradle = "CradleCU", CradleGlass = "CradleGlassCU", Tyre = "CivicTyreCU", Jack = "CradleJackCU",
            Sling = "CradleSlingCU", Ramps = "CradleRampsCU", Floats = "CradleFloatsCU",
            Ward = "WardCU", WardGlass = "WardGlassCU", Wing = "WardWingCU", WardScreen = "WardScreenCU",
            Brace = "WardBraceCU", Bailiff = "BailiffCU", BailiffGlass = "BailiffGlassCU",
            Boot = "BailiffLegCU", Pincer = "BailiffJawCU";
        internal const float WheelRadius = .654f, CradleAxle = .59f, WardRadius = .438f, WardHinge = .83f,
            WardTop = 2.78f, DoorFloor = .22f;
        // Authored cot sockets start 530 mm from the spine. Stop the casters
        // inboard of the lane instead of parking at the outer wing edge.
        internal const float CotTravel = .20f, AttendantOffset = 1.87f;
        internal const string CotPassenger = "Cot passenger";
        internal const float PatientHeight = .936f, PatientToe = .76f, PatientPitch = -88, BackAngle = 22.4f;
        // The brass shoe stays on the existing rail at both stops. At zero
        // roll the padded face extends 324 mm inward from its carriage.
        internal const float JawOpen = .27f, JawInset = .324f, JawClearance = .025f;
        internal static readonly Vector3 ServiceLift = new Vector3(4.64f, 1.02f, -3.54f);
        private readonly Action<Contact,float,float> pose;

        public RidgeCivicModel(Transform root, Hull kind, Material surface)
        {
            pose = kind switch
            {
                Hull.Hall => Transit(root, surface),
                Hull.Clinic => Hospital(root, surface),
                Hull.Substation => Supply(root, surface),
                Hull.Cradle => Carrier(root, surface),
                Hull.Ward => Ambulance(root, surface),
                Hull.Bailiff => Restraint(root, surface),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
        }

        public void Pose(Contact unit, float clock, float travel) => pose(unit, clock, travel);

        private static Transform Shell(Transform parent, string key, string glass, Material surface)
        {
            var body = RidgeKit.Place(parent, key, Vector3.zero, surface);
            RidgeGlass.Place(body, glass);
            return body;
        }

        private static Transform Fit(Transform body, string socket, string key, Material surface)
        {
            var at = body.Find(socket);
            if (!at) throw new InvalidOperationException(body.name + " missing " + socket);
            return RidgeKit.Place(at, key, Vector3.zero, surface);
        }

        // Reuse the posed HarborEast operator and docket. The collector holds
        // placements only, no new faces. Keep the existing ambient animation
        // disabled so a paused battle also holds its readers still.
        private static Transform Reader(Transform body, Vector3 feet, float yaw, Material surface)
        {
            var group = new GameObject("Shift").transform;
            group.SetParent(body, false);
            var staff = new ValleyMesh();
            RidgeWaterfront.Attendant(staff, feet, true, true, yaw);
            staff.PlaceChildren(group, surface);
            var ambient = group.GetComponent<RidgeWaterfront>();
            if (ambient) ambient.enabled = false;
            return group;
        }

        private static void Show(Transform part, bool visible)
        {
            if (part.gameObject.activeSelf != visible) part.gameObject.SetActive(visible);
        }

        private static float Progress(FieldDetail d) =>
            d.Total > 0 ? Mathf.Clamp01(1f - (float)d.Left / d.Total) : d.Deployed ? 1 : 0;

        private static float Phase(float p, float start, float end) =>
            Mathf.SmoothStep(0, 1, Mathf.InverseLerp(start, end, p));

        private static bool Powered(Contact unit) =>
            unit.BuildTicks <= 0 && !unit.Detail.Offline && (unit.GridHeld & RidgeGrid.Power) == 0;

        private static Action<Contact,float,float> Transit(Transform root, Material surface)
        {
            var hall = Shell(root, Hall, HallGlass, surface);
            var crane = Fit(hall, "Rail", Traverse, surface);
            var clerk = Reader(hall, new Vector3(-8.38f, DoorFloor, 2.06f), -1.42f, surface);
            return (unit, clock, travel) =>
            {
                bool open = Powered(unit);
                Show(clerk, open);
                float q = unit.QueueTotal > 0 ? Mathf.Clamp01((float)unit.QueueTicks / unit.QueueTotal) : 0;
                crane.localPosition = Vector3.forward * (-4.3f * Mathf.Cos(2 * Mathf.PI * q));
            };
        }

        private static Action<Contact,float,float> Hospital(Transform root, Material surface)
        {
            var site = Shell(root, Clinic, ClinicGlass, surface);
            RidgeForklift.Place(site, surface, ServiceLift);
            var service = Fit(site, "Bench", Arm, surface);
            // The pedestal rests on the bench between shifts and on the
            // service apron during repairs. Both seats are in site space.
            var apron = new Vector3(4.95f, DoorFloor, -6.4f) - service.parent!.localPosition;
            var operatorGroup = Reader(site, Vector3.zero, -.97f, surface);
            var front = Fit(site, "FrontCot", Gurney, surface);
            var rear = Fit(site, "RearCot", Gurney, surface);
            var parked = Quaternion.Euler(0, 180, 0);
            var receiving = Quaternion.Euler(0, 90, 0);
            const float aisle = .82f, reach = 1.91f;
            rear.localRotation = parked;
            return (unit, clock, travel) =>
            {
                var d = unit.Detail;
                bool repairing = d.Mode == FieldOp.Repair;
                bool staffed = Powered(unit) && d.Deployed && (repairing || d.Mode == FieldOp.Treat);
                // A staffed treatment shift presents the two rolling beds
                // broadside at the thresholds. Never signal individual patients
                // or the private, repeating repair countdown.
                bool treating = staffed && !repairing;
                front.localPosition = treating ? new Vector3(aisle, 0, reach) : Vector3.zero;
                rear.localPosition = treating ? new Vector3(aisle, 0, -reach) : Vector3.zero;
                front.localRotation = treating ? receiving : Quaternion.identity;
                rear.localRotation = treating ? receiving : parked;
                Show(operatorGroup, staffed);
                bool servicing = staffed && repairing;
                operatorGroup.localPosition = servicing ? new Vector3(2.42f, DoorFloor, -6.85f)
                    : new Vector3(-5.28f, DoorFloor, -6.85f);
                service.localPosition = servicing ? apron : Vector3.zero;
                service.localRotation = Quaternion.Euler(0, servicing ? 13 * Mathf.Sin(clock * 1.6f) : 46, 0);
            };
        }

        private static Action<Contact,float,float> Supply(Transform root, Material surface)
        {
            var site = Shell(root, Station, StationGlass, surface);
            var bus = Fit(site, "Switch", Bus, surface);
            return (unit, clock, travel) => Show(bus, Powered(unit));
        }

        private static Transform[] Wheels(Transform body, Material surface, int count, float radius)
        {
            var wheels = new Transform[count * 2];
            for (int i = 0; i < wheels.Length; i++)
            {
                var wheel = Fit(body, "Wheel" + i, Tyre, surface);
                wheel.localScale = Vector3.one * (radius / WheelRadius);
                wheels[i] = wheel;
            }
            return wheels;
        }

        private static void Roll(Transform[] wheels, float travel, float radius)
        {
            var rotation = Quaternion.AngleAxis(travel * Mathf.Rad2Deg / radius, Vector3.right);
            foreach (var wheel in wheels) wheel.localRotation = rotation;
        }

        private static Transform[] Feet(Transform body, Material surface, string key)
        {
            var feet = new Transform[4];
            for (int i = 0; i < feet.Length; i++)
                feet[i] = Fit(body, "Foot" + i, key, surface);
            return feet;
        }

        private static Action<Contact,float,float> Carrier(Transform root, Material surface)
        {
            var vehicle = Shell(root, Cradle, CradleGlass, surface);
            var wheels = Wheels(vehicle, surface, 5, WheelRadius);
            // Offset only the carrier's hubs along their stub axles. The
            // smaller Ward shares the tyre but mounts it flush to the socket.
            for (int i = 0; i < wheels.Length; i++)
                wheels[i].localPosition = Vector3.right * (i < wheels.Length/2 ? -CradleAxle : CradleAxle);
            var jacks = Feet(vehicle, surface, Jack);
            var sling = Fit(vehicle, "Winch", Sling, surface);
            var ramps = Fit(vehicle, "Rack", Ramps, surface);
            var floats = Fit(vehicle, "Rack", Floats, surface);
            return (unit, clock, travel) =>
            {
                var d = unit.Detail;
                Roll(wheels, travel, WheelRadius);
                // An engineering order includes the drive to the bank. Keep
                // the legs raised until actual deck work has consumed a tick.
                bool bridge = d.Fitted && unit.State == Work.Engineer &&
                    unit.WorkTicks > 0 && unit.WorkTicks < unit.BuildTotal;
                float p = d.Deployed ? Progress(d) : 0;
                float feed = bridge ? 1 - (float)unit.WorkTicks / unit.BuildTotal : 0;
                var lift = Vector3.up * (.36f * (1 - Phase(bridge ? feed : p, 0, .2f)));
                foreach (var jack in jacks) jack.localPosition = lift;
                Show(floats, d.Fitted);
                Show(ramps, !d.Fitted);
                Show(sling, !d.Fitted);
                floats.localPosition = Vector3.down * (.94f * Phase(feed, .2f, .64f));
                ramps.localPosition = Vector3.down * (d.Mode == FieldOp.Evacuate ? 1.06f * Phase(p, .2f, .54f) : 0);
                // Pay out the paired textile loops from the overhead reels.
                // Keep the rigid rails and the metal winches at their own size.
                float pay = d.Mode == FieldOp.Recover || d.Mode == FieldOp.Evacuate
                    ? Phase(p, .16f, .61f) - .4f * Phase(p, .74f, 1) : 0;
                sling.localScale = new Vector3(1, Mathf.Lerp(.62f, 1, pay), 1);
            };
        }

        private static Action<Contact,float,float> Ambulance(Transform root, Material surface)
        {
            var vehicle = Shell(root, Ward, WardGlass, surface);
            var wheels = Wheels(vehicle, surface, 3, WardRadius);
            var feet = Feet(vehicle, surface, Brace);
            var port = Fit(vehicle, "Port", Wing, surface);
            var starboard = Fit(vehicle, "Starboard", Wing, surface);
            var partition = Fit(vehicle, "Shutter", WardScreen, surface);
            var beds = new[] { Fit(vehicle, "PortCot", Gurney, surface),
                               Fit(vehicle, "StarboardCot", Gurney, surface) };
            var attendants = new Transform[2];
            var patients = new Transform[2];
            for (int i = 0; i < beds.Length; i++)
            {
                int side = i == 0 ? -1 : 1;
                attendants[i] = Reader(vehicle,Vector3.zero,side * Mathf.PI * .5f,surface);
                attendants[i].localPosition = new Vector3(side * AttendantOffset,0,beds[i].parent.localPosition.z);
                patients[i] = Patient(beds[i]);
                Show(patients[i],false);
                Show(attendants[i],false);
            }
            return (unit, clock, travel) =>
            {
                Roll(wheels, travel, WardRadius);
                var d = unit.Detail;
                float p = d.Deployed ? 1 : d.Mode == FieldOp.Deploy ? Progress(d) : 0;
                var lift = Vector3.up * (.32f * (1 - Phase(p, 0, .28f)));
                foreach (var foot in feet) foot.localPosition = lift;
                float angle = -88 * (1 - Phase(p, .11f, .67f));
                port.localRotation = Quaternion.Euler(0, 180, angle);
                starboard.localRotation = Quaternion.Euler(0, 0, angle);
                float reach = Phase(p, .68f, 1);
                partition.localScale = new Vector3(.47f + .53f * reach, 1, 1);
                float roll = (unit.WorldScale ? CotTravel : .94f) * reach;
                beds[0].localPosition = Vector3.left * roll;
                beds[1].localPosition = Vector3.right * roll;
                for (int i = 0; i < beds.Length; i++)
                {
                    // A deployed ward has a public shift. Patient activity
                    // follows the filtered report, never a nearby unit count.
                    bool open = unit.WorldScale && d.Deployed && !d.Offline;
                    bool occupied = open && (i == 0 ? d.Target : d.Partner) > 0;
                    Show(attendants[i],open && (i == 0 || d.Fitted));
                    Show(patients[i],occupied);
                }
            };
        }

        private static Transform Patient(Transform bed)
        {
            // The unladen rig already leans at the waist. Fit its pelvis,
            // heels and head against the seat and inclined pillow together.
            var frame = new GameObject(CotPassenger).transform;
            frame.SetParent(bed,false);
            RidgeWaterfront.PlaceResident(frame,null,Vector3.zero,true,false,0,null,inspector:true,animate:false);
            foreach (var bone in frame.GetComponentsInChildren<Transform>(true))
                if (bone.name == "spine_01")
                {
                    bone.rotation = Quaternion.AngleAxis(BackAngle,frame.right) * bone.rotation;
                    break;
                }
            frame.SetLocalPositionAndRotation(new Vector3(0,PatientHeight,PatientToe),Quaternion.Euler(PatientPitch,0,0));
            return frame;
        }

        private static Action<Contact,float,float> Restraint(Transform root, Material surface)
        {
            var machine = Shell(root, Bailiff, BailiffGlass, surface);
            var legs = Feet(machine, surface, Boot);
            var port = Fit(machine, "Port", Pincer, surface);
            var starboard = Fit(machine, "Starboard", Pincer, surface);
            return (unit, clock, travel) =>
            {
                var d = unit.Detail;
                bool holding = d.Mode == FieldOp.Dislodge && d.Deployed;
                bool walking = !holding && unit.State == Work.Move;
                // Half of each cycle is stance. Move the grounded sole back
                // by exactly the chassis travel, then lift the diagonal pair
                // with a velocity-matched toe arc.
                const float reach = .31f;
                float step = unit.WorldScale ? Mathf.Repeat(travel / (2*reach),1) : Mathf.Max(travel, 0) / (2*reach) % 1;
                for (int i = 0; i < legs.Length; i++)
                {
                    float phase = (step + ((i == 0 || i == 3) ? 0 : .5f)) % 1;
                    bool swing = phase < .5f;
                    float t = swing ? 2*phase : 2*phase-1;
                    float lift = swing ? 4*t*(1-t) : 0;
                    float z = swing ? 2*Mathf.SmoothStep(0,1,t)-t-.5f : .5f-t;
                    legs[i].localPosition = walking ? new Vector3(0,.13f*lift*lift,reach*z) : Vector3.zero;
                }
                // Opposed carriages first run along the crown rails. Their
                // padded tips roll in during the last part of the stroke.
                float p = holding ? Progress(d) : 0;
                var (shift,angle) = JawPose(unit.WorldScale,p,root.localScale.x,starboard.parent.localPosition.x);
                port.localPosition = Vector3.left * shift;
                starboard.localPosition = Vector3.right * shift;
                port.localRotation = Quaternion.Euler(0, 180, angle);
                starboard.localRotation = Quaternion.Euler(0, 0, angle);
            };
        }

        internal static (float Shift,float Angle) JawPose(bool scaled,float progress,float scale,float carriage)
        {
            // An unobserved target must not change the aperture. Keep even
            // the widest eligible light chassis clear throughout the stroke.
            // The crown rails and boots never move out.
            float stop = scaled ? (LightHalfWidth + JawClearance) / scale + JawInset - carriage : -.18f;
            float start = scaled ? Mathf.Max(JawOpen,stop) : .21f;
            return (Mathf.Lerp(start,stop,Phase(progress,0,.48f)),
                Mathf.Lerp(4,scaled ? 0 : -4,Phase(progress,.32f,.76f)));
        }

        private static readonly float LightHalfWidth = LightEnvelope();
        private static float LightEnvelope()
        {
            int width = 0;
            foreach (var design in RidgeScale.All)
                if (design.Kind is Hull.Worker or Hull.Scout or Hull.Patrol)
                    width = Math.Max(width,design.Width);
            return width * .0005f;
        }
    }
}
