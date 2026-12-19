#nullable enable
using System;
using UnityEngine;
using static Crossing.RidgeLandmarkKit;

namespace Crossing
{
    // Dimensions shared by the offline masters and their working joints.
    // The origin is at ground level halfway along the unbent machine.
    internal static class RidgeLandmarkKit
    {
        internal const string Lead = "ProcessionLead", LeadGlass = "ProcessionLeadGlass",
            Coach = "ProcessionCoach", CoachGlass = "ProcessionCoachGlass",
            Axle = "ProcessionAxle", Sleeve = "ProcessionSleeve", Door = "ProcessionDoor",
            DoorGlass = "ProcessionDoorGlass", Stairs = "ProcessionStairs", Lights = "ProcessionLights";
        internal const float LeadLength = 14.2f, CoachLength = 9.9f, JointGap = 1f, Tire = .66f,
            Vestibule = 5.02f, DoorWidth = 1.56f, Threshold = 2.21f;
        internal static readonly float[] MotorAxles = { .95f, 2.35f, 3.75f, 6.22f, 7.62f, 9.02f, 10.42f, 11.82f };
        internal static readonly float[] CoachAxles = { 1.25f, 2.68f, 4.11f, 5.54f, 6.97f };

        internal const string Deck = "MoverDeck", Truck = "MoverCrawler", Drive = "MoverDrive",
            Upper = "MoverTrackRun", Return = "MoverTrackBend", Chock = "MoverHoldDown",
            Brake = "MoverShoe";
        // Straight and curved runs each advance one pitch before indexing.
        internal const int Flats = 7, Bends = 4;
        internal const float Pitch = .39f, Run = Flats * Pitch, Radius = Pitch * Bends / Mathf.PI,
            AxleY = Radius + .070f, Spring = .14f, DeckHeight = 1.65f;
    }

    // State is sampled only from the currently visible actor. Travel drives
    // the running gear. The filtered change of heading steers each section.
    internal sealed class RidgeLandmarkModel
    {
        private readonly Transform root;
        private readonly Concourse? concourse;
        private readonly Carrier? carrier;
        private float priorTime = float.NaN, priorTravel, priorHeading, settledAt, turn, trailingTurn;
        private int priorId;

        public Transform LoadSeat => carrier?.Seat ??
            throw new InvalidOperationException("Only the house mover has a load seat.");

        internal void FitLocks(Vector3 relative) => carrier?.FitLocks(relative);

        public RidgeLandmarkModel(Transform root, Hull kind, Material surface)
        {
            this.root = root;
            switch (kind)
            {
                case Hull.Procession: concourse = new Concourse(root,surface); break;
                case Hull.Mover: carrier = new Carrier(root,surface); break;
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        // Pooled displays can be reused after an observation gap. A new
        // contact must never inherit the last actor's turn or access delay.
        public void ResetPose() => priorTime = float.NaN;

        // Installed on its running gear, before it has a crew or a unit ID.
        // Keep the exits latched and the unloaded carrier on its parking shoe.
        internal void BayPose()
        {
            concourse?.Pose(null,0,0,0,false);
            carrier?.Pose(null,0,0,0);
        }

        public void Pose(Contact unit, float clock, float travel)
        {
            Vector3 forward = root.forward;
            float heading = Mathf.Atan2(forward.x,forward.z)*Mathf.Rad2Deg;
            float dt = clock-priorTime;
            float moved = travel-priorTravel;
            if (float.IsNaN(dt) || dt < 0 || dt > 1 || priorId != unit.Id)
            {
                turn = trailingTurn = 0;
                settledAt = clock;
            }
            else if (dt > 0)
            {
                float yaw = Mathf.DeltaAngle(priorHeading,heading);
                // RidgeMotion integrates signed forward travel while a
                // reversing column turns. Negative travel is real motion.
                float target = Mathf.Clamp((moved < 0 ? -yaw : yaw)/(12*dt),-1,1);
                turn = Mathf.MoveTowards(turn,target,5*dt);
                trailingTurn = Mathf.MoveTowards(trailingTurn,turn,2.75f*dt);
                if (Mathf.Abs(moved) > .00001f || Mathf.Abs(yaw) > .001f) settledAt = clock+.36f;
            }
            priorTime = clock;
            priorTravel = travel;
            priorHeading = heading;
            priorId = unit.Id;

            concourse?.Pose(unit,travel,turn,trailingTurn,clock >= settledAt);
            carrier?.Pose(unit,travel,turn,trailingTurn);
        }

        private static Transform Socket(Transform body, string name)
        {
            var joint = body.Find(name) ?? throw new InvalidOperationException($"Missing {body.name}/{name}");
            joint.gameObject.layer = body.gameObject.layer;
            return joint;
        }

        private static void Show(Transform part, bool enabled)
        {
            if (part.gameObject.activeSelf != enabled) part.gameObject.SetActive(enabled);
        }

        private sealed class Concourse
        {
            private readonly Transform front, rear, foreSleeve, aftSleeve, slide, landing;
            private readonly Transform[] lights = new Transform[3];
            private readonly (Transform steer, Transform axle, float factor)[] wheels =
                new (Transform, Transform, float)[MotorAxles.Length + 2*CoachAxles.Length];

            internal Concourse(Transform parent, Material surface)
            {
                // Coach masters start at their aft face. Use the middle car
                // as datum and hinge both neighbours from the gap centres.
                var centre = RidgeKit.Place(parent,Coach,Vector3.back*(LeadLength*.5f),surface);
                front = Socket(centre,"FrontHinge");
                rear = Socket(centre,"RearHinge");
                var lead = RidgeKit.Place(front,Lead,Vector3.forward*(JointGap*.5f),surface);
                var tail = RidgeKit.Place(rear,Coach,Vector3.back*(JointGap*.5f + CoachLength),surface);
                foreSleeve = RidgeKit.Place(front,Sleeve,Vector3.zero,surface);
                aftSleeve = RidgeKit.Place(rear,Sleeve,Vector3.zero,surface);

                int count = 0;
                void Fit(Transform car, int section)
                {
                    bool motor = section == 0;
                    RidgeGlass.Place(car,motor ? LeadGlass : CoachGlass);
                    lights[section] = RidgeKit.Place(Socket(car,"Lightwell"),Lights,Vector3.zero,surface);
                    var axles = motor ? MotorAxles : CoachAxles;
                    for (int i = 0; i < axles.Length; i++)
                    {
                        var pivot = Socket(car,"Axle"+i);
                        var axle = RidgeKit.Place(pivot,Axle,Vector3.zero,surface);
                        float steer = motor ? (axles[i] < Vestibule ? -.8f : 3.2f)
                            : section == 1 ? 0 : -2.9f;
                        wheels[count++] = (pivot,axle,steer);
                    }
                    // A facility attendant, independent of the actual crews
                    // sheltered in the concourse. Use the existing posed rig
                    // and its distance culling without a scene-time driver.
                    int side = section == 1 ? -1 : 1;
                    RidgeWaterfront.PlaceResident(car,surface,new Vector3(side*1.83f,Threshold,motor ? 7.3f : 4.95f),
                        false,true,-side*Mathf.PI*.5f,null,inspector:true,animate:false);
                }
                Fit(lead,0);
                Fit(centre,1);
                Fit(tail,2);
                var exit = Socket(lead,"Exit");
                slide = RidgeKit.Place(exit,Door,Vector3.zero,surface);
                RidgeGlass.Place(slide,DoorGlass);
                landing = RidgeKit.Place(exit,Stairs,Vector3.zero,surface);
            }

            internal void Pose(Contact? unit, float distance, float steer, float follow, bool settled)
            {
                // A sleeve rides the bisector of its adjacent shells. Its
                // tucked edges cover the entire turn even at full deflection.
                front.localRotation = Quaternion.Euler(0,steer*3.5f,0);
                foreSleeve.localRotation = Quaternion.Euler(0,-steer*1.75f,0);
                rear.localRotation = Quaternion.Euler(0,-follow*3.5f,0);
                aftSleeve.localRotation = Quaternion.Euler(0,follow*1.75f,0);
                var spin = Quaternion.Euler(distance*Mathf.Rad2Deg/Tire,0,0);
                foreach (var (pivot,axle,ratio) in wheels)
                {
                    pivot.localRotation = Quaternion.Euler(0,(ratio < -1 ? follow : steer)*ratio,0);
                    axle.localRotation = spin;
                }
                bool service = unit != null && unit.Detail.Mode == FieldOp.Service && !unit.Detail.Offline;
                foreach (var strip in lights) Show(strip,service);
                bool open = settled && unit != null && unit.State != Work.Move && (!service || unit.Evacuating || unit.BlockedExit);
                slide.localPosition = open ? Vector3.back*(DoorWidth+.07f) : Vector3.zero;
                Show(landing,open);
            }
        }

        private sealed class Carrier
        {
            private readonly Transform deck, shoe;
            private readonly Transform[] locks = new Transform[4];
            private readonly Crawler[] trucks = new Crawler[4];
            private Vector3 lockScale = Vector3.one;
            internal readonly Transform Seat;

            internal Carrier(Transform parent, Material surface)
            {
                deck = RidgeKit.Place(parent,Deck,Vector3.zero,surface);
                Seat = Socket(deck,"Skid");
                Seat.localRotation = Quaternion.Euler(0,-90,0); // skid +X hatch faces forward
                shoe = RidgeKit.Place(parent,Brake,Vector3.zero,surface);
                for (int i = 0; i < trucks.Length; i++)
                {
                    locks[i] = RidgeKit.Place(Socket(deck,"Lock"+i),Chock,Vector3.zero,surface);
                    // Kingpins support the sprung deck. The tracks stay
                    // planted on the root ground plane under any load.
                    var position = Socket(deck,"Truck"+i).localPosition;
                    trucks[i] = new Crawler(RidgeKit.Place(parent,Truck,position,surface),surface);
                }
            }

            internal void FitLocks(Vector3 relative)
            {
                // The skid turns a quarter turn on its deck. Keep the brass
                // roller tangent to its pin and the pin centred on its belt
                // when the mover and the carried kit are resized separately.
                var factor = new Vector3(relative.z,relative.y,relative.x);
                if (factor == lockScale) return;
                lockScale = factor;
                foreach (var clasp in locks)
                {
                    var at = clasp.parent.localPosition;
                    clasp.localPosition = new Vector3(at.x*(factor.x-1),0,at.z*(factor.z-1));
                    clasp.localScale = factor;
                }
            }

            internal void Pose(Contact? unit, float distance, float steer, float follow)
            {
                var d = unit?.Detail ?? default;
                bool loaded = d.Payload is Hull.Workshop or Hull.Radiator;
                bool handling = d.Mode is FieldOp.Pack or FieldOp.Unload;
                float work = d.Total > 0 ? Mathf.Clamp01(1-(float)d.Left/d.Total) : 0;
                float weight = loaded ? 1 : 0;
                float captive = weight;
                if (unit != null && unit.WorldScale && handling)
                {
                    if (d.Total > 0 && !unit.RouteHeld && !d.Offline)
                    {
                        var pose = new RidgeLiftPose(d);
                        weight = pose.Weight;
                        captive = pose.Grip;
                    }
                }
                else if (d.Mode == FieldOp.Pack)
                {
                    weight = Mathf.SmoothStep(0,1,(work-.68f)/.29f);
                    captive = Mathf.SmoothStep(0,1,(work-.79f)/.21f);
                }
                else if (d.Mode == FieldOp.Unload)
                {
                    // A cancelled pickup reverses on the home pad, before
                    // the building has ever become a load on this vehicle.
                    weight = loaded ? 1-Mathf.SmoothStep(0,1,(work-.51f)/.41f) : 0;
                    captive = loaded ? 1-Mathf.SmoothStep(0,1,work/.46f) : 0;
                }
                deck.localPosition = Vector3.up*(Spring*(1-weight));
                Show(shoe,unit == null || handling || d.Offline || unit.RouteHeld);

                float phase = Mathf.Repeat(distance/Pitch+.5f,1)-.5f;
                var drive = Quaternion.Euler(distance*Mathf.Rad2Deg/Radius,0,0);
                for (int i = 0; i < trucks.Length; i++)
                {
                    float facing = i % 2 == 0 ? 180 : 0;
                    locks[i].localRotation = Quaternion.Euler(0,facing,-132*(1-captive));
                    trucks[i].Pose(i < 2 ? steer*5.5f : -follow*5.5f,phase,drive);
                }
            }
        }

        private sealed class Crawler
        {
            private readonly Transform body, top, bottom, front, rear, idler, drive;

            internal Crawler(Transform body, Material surface)
            {
                this.body = body;
                var bow = Socket(body,"Bow");
                var stern = Socket(body,"Stern");
                top = RidgeKit.Place(Socket(body,"Crown"),Upper,Vector3.zero,surface);
                bottom = RidgeKit.Place(Socket(body,"Sole"),Upper,Vector3.zero,surface);
                bottom.localRotation = Quaternion.Euler(180,0,0);
                front = RidgeKit.Place(bow,Return,Vector3.zero,surface);
                rear = RidgeKit.Place(stern,Return,Vector3.zero,surface);
                idler = RidgeKit.Place(bow,Drive,Vector3.zero,surface);
                drive = RidgeKit.Place(stern,Drive,Vector3.zero,surface);
            }

            internal void Pose(float steer, float phase, Quaternion spin)
            {
                body.localRotation = Quaternion.Euler(0,steer,0);
                top.localPosition = Vector3.forward*(Pitch*phase);
                bottom.localPosition = -top.localPosition;
                front.localRotation = Quaternion.Euler(phase*180/Bends,0,0);
                rear.localRotation = Quaternion.Euler(180+phase*180/Bends,0,0);
                idler.localRotation = drive.localRotation = spin;
            }
        }
    }
}
