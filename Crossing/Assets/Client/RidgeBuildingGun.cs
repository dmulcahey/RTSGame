#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class RidgeIndustry
    {
        // An independent carriage, never a scaled child of the support or
        // observation room. The moving components are rigid native kit parts.
        private sealed class Battery
        {
            private readonly RidgeBuildingFit fit;
            private readonly Transform site, bearing;
            internal Vector3 BearingPoint => bearing.position;
            private readonly Quaternion rest;
            private readonly Barrel main;
            private readonly Barrel? close;
            private Transform[] fins = Array.Empty<Transform>();
            private Barrel? fired;
            private int serial;
            private float now, shotAt;
            private Vector3? lastAim;

            private sealed class Barrel
            {
                private readonly Transform pitch, gun, bore;
                private readonly Vector3 pivot, rest;
                private readonly Vector3 scale;
                private float stroke;

                internal Barrel(Transform parent, Material works, bool city, Vector3 scale, Vector3 at)
                {
                    this.scale = scale;
                    pitch = Child(parent,"Elevation");
                    pitch.localPosition = rest = at;
                    // The CU pair is stacked. Roll once about the barrel axis
                    // so the signed Muzzle is uppermost. Only it discharges.
                    gun = RidgeKit.Place(pitch,RidgeBuildingFit.GunKit(city),Vector3.zero,works);
                    if (city) gun.localRotation = Quaternion.Euler(0,0,-90);
                    bore = gun.Find("Muzzle") ?? throw new InvalidOperationException("Missing battery muzzle");
                    Vector3 socket = bore.localPosition;
                    pivot = new Vector3(socket.x,socket.y,at.y > 0 ? -.42f : -.20f);
                    Reset();
                }

                internal Vector3 Socket => bore.position;
                internal void Visible(bool value) => Show(pitch,value);
                internal void Reset()
                {
                    pitch.localPosition = rest;
                    pitch.localRotation = Quaternion.identity;
                    gun.localScale = scale;
                    stroke = .14f * scale.z;
                    Recoil(0);
                }

                internal void Aim(Vector3 station, Vector3 hit)
                {
                    pitch.localPosition = station;
                    Vector3 line = hit - pitch.position;
                    float length = line.magnitude;
                    Vector3 flat = Vector3.ProjectOnPlane(line,Vector3.up);
                    if (length <= .001f) return;
                    // Keep the trunnion axis through vertical depression.
                    // A close command collar instead swivels independently.
                    var up = station.y == 0 ? Vector3.Cross(line,pitch.parent.rotation*Vector3.right)
                        : flat.sqrMagnitude > 1e-7f ? Vector3.up : pitch.parent.forward;
                    pitch.rotation = Quaternion.LookRotation(line,up);
                    // A very short exposure draws the tube back through its
                    // cradle before firing. Keep the cross section full size.
                    float extended = Mathf.Min(scale.z,.82f * length / (bore.localPosition.z - pivot.z));
                    gun.localScale = new Vector3(scale.x,scale.y,extended);
                    stroke = .14f * extended;
                    Recoil(0);
                }

                internal void Recoil(float amount)
                {
                    gun.localPosition = -(gun.localRotation * Vector3.Scale(pivot,gun.localScale))
                        - Vector3.forward * (stroke * amount);
                }
            }

            internal Battery(Transform site, Material works, RidgeBuildingFit fit, Quaternion rest)
            {
                this.site = site;
                this.fit = fit;
                this.rest = rest;
                bearing = Child(site,"Traverse");
                bearing.localPosition = fit.BatteryStation;
                if (fit.Watch)
                {
                    if (fit.City) GalleryArm(works);
                    else DrumArm(works);
                }
                else
                {
                    // A low, broad race sits on the actual top floor, with
                    // the bearing of the armored cradle keyed into the rim.
                    float floor = fit.Bearing-fit.BatteryY;
                    Axle(bearing,works,Vector3.up*(floor-.025f),Vector3.up*(floor+fit.MantleHeight*.29f),fit.Journal);
                    // A steep command shot cannot pass through the roof. Each
                    // jamb carries a recessed collar. Only the selected collar
                    // opens and the same paid event drives one recoiling bore.
                    for (int n=0;n<4;n++)
                    {
                        Vector3 socket = Jamb(n);
                        var foot = new Vector3(socket.x,0,socket.z);
                        if (fit.City && n<2) foot.x -= Mathf.Sign(socket.x) * fit.PortRadius * 1.4f;
                        Axle(site,works,foot,socket,fit.PortRadius);
                    }
                    close = new Barrel(site,works,fit.City,fit.PortScale,Jamb(0));
                    close.Visible(false);
                }
                Cradle(works);
                main = new Barrel(bearing,works,fit.City,fit.TubeScale,Vector3.forward * fit.Rail);
                Reset(0);
            }

            // The arch needs extra reach to clear the external lift. A
            // covered box girder carries the two exposed return cylinders.
            // Stop the covers at the fixed fork, clear of the pitching gun.
            private void GalleryArm(Material works)
            {
                float h = fit.MantleHeight, z = fit.Rail;
                Axle(bearing,works,Vector3.down*(fit.BatteryY-fit.Crown+.025f),Vector3.zero,fit.Journal);
                var spine = RidgeKit.Place(bearing,"HallTraverseCU",new Vector3(0,h*.155f,z*.452f),works);
                spine.localRotation = Quaternion.Euler(0,90,0);
                spine.localScale = new Vector3(z*.746f/12.17f,h*.88f,fit.MantleWidth*.46f/1.2f);
                for (int side=-1;side<=1;side+=2)
                {
                    float x = side * fit.Pin * .72f;
                    Axle(bearing,works,new Vector3(x*.69f,-.29f*h,.04f*z),
                        new Vector3(x,0,z),fit.MantleWidth*.071f);
                    var cover = RidgeKit.Place(bearing,"WardWingCU",
                        new Vector3(side*.019f*fit.MantleWidth,.047f*h,z*.448f),works);
                    cover.localScale = new Vector3(fit.MantleWidth*.323f,h*1.19f,z*.248f);
                    if (side < 0) cover.localRotation = Quaternion.Euler(0,180,0);
                }
            }

            // Tie the forward cradle to a broad heat-exchanger counterweight.
            // The radiator bank and vane axle traverse with the drive. The
            // leaves fan outward from that axle as the gun cools.
            private void DrumArm(Material works)
            {
                float w = fit.MantleWidth, h = fit.MantleHeight, z = fit.Rail;
                var rear = new Vector3(0,0,-z*.325f);
                Axle(bearing,works,rear,Vector3.forward * (z - fit.MantleDepth*.19f),w*.106f);
                var bank = RidgeKit.Place(bearing,"HeatBankFS",rear-Vector3.up*(h*.767f),works);
                bank.localScale = new Vector3(w*.176f,h*.193f,z*.081f);
                for (int side=-1;side<=1;side+=2)
                {
                    var origin = new Vector3(w*.221f*side,-h*.151f,-z*.192f);
                    var end = new Vector3(fit.Pin*.855f*side,0,z);
                    var link = RidgeKit.Place(bearing,"SweepLinkFS",origin,works);
                    link.localRotation = Quaternion.LookRotation(end-origin);
                    link.localScale = new Vector3(w*1.18f,h*4.13f,(end-origin).magnitude/.336f);
                }
                var feed = RidgeKit.Place(bearing,"ShuttleTongueFS",new Vector3(0,h*.206f,z*.297f),works);
                feed.localScale = new Vector3(w*.907f,h*2.17f,z*.687f);
                Axle(bearing,works,rear-Vector3.right*(w*.386f),rear+Vector3.right*(w*.386f),h*.155f);
                fins = new Transform[7];
                for (int i=0;i<fins.Length;i++)
                {
                    var vane = RidgeKit.Place(bearing,"ParasolLeafFS",rear+Vector3.right*((i-3)*w*.109f),works);
                    vane.localScale = new Vector3(w*.062f,1,(fit.Top-fit.BatteryY-.02f) / 2.938f);
                    fins[i] = vane;
                }
                Cool(0);
            }

            // Both native armored mantles have a central race and a fork
            // around local +Z. Keep those cheeks fixed to traverse. The
            // transverse pin supports the independently pitching breech.
            private void Cradle(Material works)
            {
                float height = fit.MantleHeight;
                float seat = fit.Watch ? -.5f * height : fit.Bearing-fit.BatteryY+.065f;
                var shield = RidgeKit.Place(bearing,fit.City ? "CombatMantleCU" : "CombatMantleFS",
                    new Vector3(0,seat,fit.Rail-fit.MantleDepth*.27f),works);
                shield.localScale = new Vector3(fit.MantleWidth/(fit.City ? .908f : .918f),
                    height/.247f,fit.MantleDepth/(fit.City ? .727f : .730f));
                var pin = Vector3.right*fit.Pin;
                var root = Vector3.forward*fit.Rail;
                Axle(bearing,works,root-pin,root+pin,fit.MantleWidth*(fit.City ? .064f : .082f));
            }

            private Vector3 Jamb(int face)
            {
                float sign = (face & 1) == 0 ? 1 : -1;
                return face < 2 ? new Vector3(sign*(fit.Width*.5f+(fit.City ? fit.PortRadius*.395f : -.22f)),fit.PortY,fit.Depth*.076f)
                                : new Vector3(fit.Width*.057f,fit.PortY,sign*(fit.Depth*.5f-.22f));
            }

            private void Cool(float opening)
            {
                for (int i=0;i<fins.Length;i++)
                {
                    float offset = i - (fins.Length-1)*.5f;
                    fins[i].localRotation = Quaternion.Euler(-96 - Mathf.Abs(offset)*(8 + 5*opening),
                        -offset*(8+6*opening),offset*5);
                }
            }

            internal void Reset(int expired)
            {
                serial = expired;
                bearing.localRotation = rest;
                main.Reset();
                close?.Reset();
                close?.Visible(false);
                lastAim = null;
                fired = null;
                Cool(0);
            }

            // Re-evaluate the last disclosed target against the new bearing.
            // Copy no Transform, old pivot, recoil distance or scaled pose.
            internal void Resume(Battery previous)
            {
                if (!(previous.lastAim is Vector3 aim)) return;
                now = previous.shotAt;
                Fire(previous.serial,aim);
                Present(previous.now,0);
            }

            internal void Present(float clock,int expired)
            {
                if (expired > serial || clock < now) Reset(expired);
                now = clock;
                if (fired == null) return;
                float seconds = Mathf.Max(0,clock-shotAt);
                float stroke = seconds < .05f ? seconds/.05f : 1-Mathf.SmoothStep(0,1,(seconds-.05f)/.24f);
                fired.Recoil(stroke);
                if (seconds >= .29f && fired == close) close!.Visible(false);
                if (fins.Length > 0) Cool(Mathf.Sin(Mathf.Clamp01(seconds / .88f)*Mathf.PI));
                if (seconds >= .88f) fired = null;
            }

            internal Vector3? Fire(int sequence, Vector3 fromGround)
            {
                if (!site.gameObject.activeInHierarchy || sequence < serial) return null;
                if (sequence == serial) return fired?.Socket;
                // The caller supplies the resolved impact relative to the
                // actual bearing ground, including height, face and grade.
                lastAim = fromGround;
                var hit = site.position + fromGround - Vector3.up * PadHeight;
                var local = site.InverseTransformPoint(hit);
                var flat = Vector3.ProjectOnPlane(hit - bearing.position,Vector3.up);
                if (flat.sqrMagnitude > 1e-7f) bearing.rotation = Quaternion.LookRotation(flat);
                fired?.Recoil(0);
                close?.Visible(false);
                Vector3 start = fit.BatteryStation;
                Vector3 ray = local-start;
                float x = Mathf.Abs(ray.x)/(fit.Width*.5f - Mathf.Sign(ray.x)*start.x);
                float z = Mathf.Abs(ray.z)/(fit.Depth*.5f - Mathf.Sign(ray.z)*start.z);
                float atEdge = start.y + ray.y / Mathf.Max(1,Mathf.Max(x,z));
                if (close != null && (atEdge < fit.Bearing + .76f || fit.City && local.z < 0 && atEdge < fit.BatteryY))
                {
                    var station = Jamb(x > z ? local.x > 0 ? 0 : 1 : local.z > 0 ? 2 : 3);
                    main.Reset();
                    close.Visible(true);
                    close.Aim(station,hit);
                    fired = close;
                }
                else
                {
                    main.Aim(Vector3.forward * fit.Rail,hit);
                    fired = main;
                }
                serial = sequence;
                shotAt = now;
                return fired.Socket;
            }
        }
    }
}
