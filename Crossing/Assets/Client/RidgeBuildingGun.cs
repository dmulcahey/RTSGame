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
            private readonly Transform[] fins = Array.Empty<Transform>();
            private Barrel? fired;
            private int serial;
            private float now, shotAt;

            private sealed class Barrel
            {
                private readonly Transform pitch, gun, bore;
                private readonly Vector3 pivot;
                private readonly float size;
                private float stroke;

                internal Barrel(Transform parent, Material works, bool city, float size, Vector3 at)
                {
                    this.size = size;
                    pitch = Child(parent,"Elevation");
                    pitch.localPosition = at;
                    // The CU pair is stacked. Roll once about the barrel axis
                    // so the signed Muzzle is uppermost. Only it discharges.
                    gun = RidgeKit.Place(pitch,city ? "CutwaterGun" : "SundogGun",Vector3.zero,works);
                    if (city) gun.localRotation = Quaternion.Euler(0,0,-90);
                    bore = gun.Find("Muzzle") ?? throw new InvalidOperationException("Missing battery muzzle");
                    Vector3 socket = bore.localPosition;
                    pivot = new Vector3(socket.x,socket.y,-.42f);
                    Reset();
                }

                internal Vector3 Socket => bore.position;
                internal void Visible(bool value) => Show(pitch,value);
                internal void Reset()
                {
                    pitch.localRotation = Quaternion.identity;
                    gun.localScale = Vector3.one * size;
                    stroke = .14f * size;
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
                    float extended = Mathf.Min(size,.82f * length / (bore.localPosition.z - pivot.z));
                    gun.localScale = new Vector3(size,size,extended);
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
                bearing.localPosition = Vector3.up * fit.BatteryY;
                if (fit.Watch)
                {
                    if (fit.City)
                    {
                        // Reach over the external landing from a roof journal.
                        // The two cheeks leave space for full depression.
                        Axle(bearing,works,Vector3.down*(fit.BatteryY-fit.Crown+.025f),Vector3.zero,.83f);
                        for (int side=-1;side<=1;side+=2)
                        {
                            float x = side * .49f;
                            Axle(bearing,works,new Vector3(x,-.18f,.28f),
                                new Vector3(x,0,fit.Rail),.14f);
                        }
                    }
                    else
                    {
                        Axle(bearing,works,Vector3.back * 1.7f,Vector3.forward * (fit.Rail - .8f),.38f);
                        for (int side=-1;side<=1;side+=2)
                            Axle(bearing,works,Vector3.forward * (fit.Rail - 1.15f),
                                new Vector3(.72f*side,0,fit.Rail),.16f);
                        Axle(bearing,works,new Vector3(-.94f,0,-1.47f),new Vector3(.94f,0,-1.47f),.18f);
                        fins = new Transform[7];
                        for (int i=0;i<fins.Length;i++)
                        {
                            var vane = RidgeKit.Place(bearing,"ParasolLeafFS",new Vector3((i-3)*.29f,0,-1.47f),works);
                            vane.localScale = new Vector3(.165f,1,(fit.Top-fit.BatteryY-.02f) / 2.938f);
                            fins[i] = vane;
                        }
                        Cool(0);
                    }
                    Axle(bearing,works,new Vector3(-.83f,0,fit.Rail),new Vector3(.83f,0,fit.Rail),fit.City ? .22f : .36f);
                }
                else
                {
                    Axle(bearing,works,Vector3.down * (fit.BatteryY-fit.Bearing+.025f),Vector3.zero,.44f);
                    // A steep command shot cannot pass through the roof. Each
                    // jamb carries a recessed collar. Only the selected collar
                    // opens and the same paid event drives one recoiling bore.
                    for (int n=0;n<4;n++)
                    {
                        Vector3 socket = Jamb(n);
                        var foot = new Vector3(socket.x,0,socket.z);
                        if (fit.City && n<2) foot.x -= Mathf.Sign(socket.x) * .20f;
                        Axle(site,works,foot,socket,.195f);
                    }
                    close = new Barrel(site,works,fit.City,.31f,Jamb(0));
                    close.Visible(false);
                }
                main = new Barrel(bearing,works,fit.City,fit.Watch ? 1.22f : .83f,Vector3.forward * fit.Rail);
                Reset(0);
            }

            private Vector3 Jamb(int face)
            {
                float sign = (face & 1) == 0 ? 1 : -1;
                return face < 2 ? new Vector3(sign*(fit.Width*.5f-(fit.City ? .02f : .22f)),.51f,.91f)
                                : new Vector3(.91f,.51f,sign*(fit.Depth*.5f-.22f));
            }

            private void Cool(float opening)
            {
                for (int i=0;i<fins.Length;i++)
                {
                    float offset = i - (fins.Length-1)*.5f;
                    fins[i].localRotation = Quaternion.Euler(-96 - Mathf.Abs(offset)*(8 + 5*opening),
                        offset*(8+6*opening),offset*5);
                }
            }

            internal void Reset(int expired)
            {
                serial = expired;
                bearing.localRotation = rest;
                main.Reset();
                close?.Visible(false);
                fired = null;
                Cool(0);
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
                var hit = site.position + fromGround - Vector3.up * PadHeight;
                var local = site.InverseTransformPoint(hit);
                var flat = Vector3.ProjectOnPlane(hit - bearing.position,Vector3.up);
                if (flat.sqrMagnitude > 1e-7f) bearing.rotation = Quaternion.LookRotation(flat);
                fired?.Recoil(0);
                close?.Visible(false);
                float x = Mathf.Abs(local.x)/(fit.Width*.5f), z = Mathf.Abs(local.z)/(fit.Depth*.5f);
                float atEdge = fit.BatteryY + (local.y-fit.BatteryY) / Mathf.Max(1,Mathf.Max(x,z));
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
