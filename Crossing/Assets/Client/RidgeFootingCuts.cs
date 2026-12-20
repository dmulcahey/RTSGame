#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The site survey sets floor and fill. Clip only the uphill skin inside
    // the top face of the plate and close the revealed edge with retaining
    // panels. The public terrain, pathfinding and bank colliders are unchanged.
    internal sealed class RidgeFootingCuts : IDisposable
    {
        internal const float Corner = .15f, Bevel = .022f;
        private const float Border = Bevel + .008f, Cell = 2;
        private const float HalfX = RidgeLayout.PadHalfX * .001f, HalfZ = RidgeLayout.PadHalfZ * .001f;
        private readonly ValleyScene valley;
        private readonly MeshFilter lining;
        private readonly List<RidgeSite> known = new();
        // Share the observed plate grid with its ground finish. The
        // shoulder follows the smaller half span, up to a few metres.
        private readonly List<(RidgeSite site,Vector3 position,float reach,bool cut)> pads = new();
        private Texture2D? map;
        private Color[] pixels = Array.Empty<Color>();
        private RidgeMap? survey;
        private int station;

        internal RidgeFootingCuts(Transform parent, ValleyScene valley, Material works)
        {
            this.valley = valley;
            var edges = new GameObject("Visible uphill retaining panels") { layer = 8 };
            edges.transform.SetParent(parent,false);
            lining = edges.AddComponent<MeshFilter>();
            edges.AddComponent<MeshRenderer>().sharedMaterial = works;
        }

        internal void Present(DuelView? view)
        {
            if (view == null || view.Map != Arena.Ridge || !view.Layout.WorldScale)
            {
                if (survey != null) Clear();
                return;
            }
            // Never derive a cut from remembered sites, planned foundations,
            // earlier frames or the public shoreline anchor of a dock.
            bool changed = survey != view.Layout.Survey || station != view.Layout.Station;
            int n = 0;
            foreach (var c in view.Units)
            {
                if (c.Health <= 0 || !c.WorldScale || c.Kind == Hull.Dock || !RidgeDesigns.Building(c.Kind)) continue;
                if (n == known.Count) { known.Add(new RidgeSite(c)); changed = true; }
                else
                {
                    var prev = known[n];
                    if (prev.X != c.X || prev.Y != c.Y || prev.Heading != c.Heading || prev.Kind != c.Kind ||
                        prev.Scale.PhysicalRevision != c.Scale.PhysicalRevision)
                    {
                        known[n] = new RidgeSite(c);
                        changed = true;
                    }
                }
                n++;
            }
            if (n < known.Count) { known.RemoveRange(n,known.Count-n); changed = true; }
            if (!changed) return;
            station = view.Layout.Station;
            survey = view.Layout.Survey;
            pads.Clear();
            foreach (var site in known)
            {
                var grade = site.Foundation(view.Layout);
                bool cut = grade.Cut * .001f >= RidgeIndustry.PadHeight - .04f;
                Vector3 p = RidgeField.World(site.X,site.Y,station);
                p.y = grade.Floor * .001f + RidgeIndustry.PadHeight;
                float reach = Mathf.Min(4.25f,.00053f*Mathf.Min(site.LocalHalfX,site.LocalHalfY));
                pads.Add((site,p,reach,cut));
            }
            Refresh(view.Layout);
        }

        private void Refresh(RidgeMap layout)
        {
            ReleaseLining();
            if (pads.Count == 0)
            {
                valley.BindFootingCuts(null,Vector4.zero,Vector4.zero);
                return;
            }
            Vector3 lo = pads[0].position, hi = lo;
            foreach (var (site,p,reach,_) in pads)
            {
                var ext = new Vector3(site.HalfX * .001f+reach,0,site.HalfY * .001f+reach);
                lo = Vector3.Min(lo,p-ext);
                hi = Vector3.Max(hi,p+ext);
            }
            // First two rows hold exact oriented rectangles in world metres.
            // The remaining cells contain local indices only. A sparse border
            // can touch several rectangles, even when lots do not overlap.
            int w = Mathf.Max(pads.Count,Mathf.FloorToInt((hi.x-lo.x)/Cell)+1);
            int h = Mathf.FloorToInt((hi.z-lo.z)/Cell)+3;
            if (map == null || map.width < w || map.height < h)
            {
                if (map != null) Object.Destroy(map);
                map = new Texture2D(Mathf.NextPowerOfTwo(w),Mathf.NextPowerOfTwo(h),TextureFormat.RGBAFloat,false,true)
                {
                    name = "Observed foundation cuts", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                };
                pixels = new Color[map.width * map.height];
            }
            else Array.Clear(pixels,0,pixels.Length);
            int stride = map.width;
            var walls = new ValleyMesh();
            for (int i=0;i<pads.Count;i++)
            {
                var (site,p,reach,cut) = pads[i];
                var turn = Quaternion.Euler(0,site.Heading*.1f,0);
                Vector3 right = turn * Vector3.right;
                pixels[i] = new Color(p.x,p.z,right.x,right.z);
                // Positive reach indicates an uphill cut. A negative
                // reach permits surface wear only, with no change to grade.
                pixels[stride+i] = new Color(site.LocalHalfX*.001f,site.LocalHalfY*.001f,p.y,cut ? reach : -reach);
                float dx = site.HalfX*.001f+reach, dz = site.HalfY*.001f+reach;
                int x0 = Mathf.FloorToInt((p.x-dx-lo.x)/Cell), x1 = Mathf.FloorToInt((p.x+dx-lo.x)/Cell);
                int z0 = Mathf.FloorToInt((p.z-dz-lo.z)/Cell), z1 = Mathf.FloorToInt((p.z+dz-lo.z)/Cell);
                for (int z=z0;z<=z1;z++)
                for (int x=x0;x<=x1;x++)
                {
                    ref Color entry = ref pixels[(z+2)*stride+x];
                    if (entry.r==0) entry.r=i+1;
                    else if (entry.g==0) entry.g=i+1;
                    else if (entry.b==0) entry.b=i+1;
                    else entry.a = entry.a==0 ? i+1 : -1; // crowded corner, fall back to exact list
                }
                if (cut) Retain(layout,walls,site,p,turn);
            }
            map.SetPixels(pixels);
            map.Apply(false,false);
            valley.BindFootingCuts(map,new Vector4(lo.x,lo.z,1/Cell,pads.Count),
                new Vector4(HalfX,HalfZ,Border,Corner));
            if (walls.HasFaces) lining.sharedMesh = walls.Bake("Ridge | local cut and fill");
        }

        // Follow the graded cut in short sections. Both this octagon and the
        // fragment test use the slab's *local* clipped corners before rotation.
        private static void Retain(RidgeMap layout,ValleyMesh walls,RidgeSite site,Vector3 p,Quaternion turn)
        {
            float sx = site.LocalHalfX*.001f / HalfX, sz = site.LocalHalfY*.001f / HalfZ;
            Vector3 Edge(int k)
            {
                bool end = k==0 || k==3 || k==4 || k==7;
                float x = (HalfX - Border - (end ? 0 : Corner)) * sx;
                float z = (HalfZ - Border - (end ? Corner : 0)) * sz;
                return p + turn * new Vector3(k==0 || k==1 || k>=6 ? x : -x,0,k<4 ? z : -z);
            }
            float Rise(Vector3 q)
            {
                int x = site.X + Mathf.RoundToInt((q.x-p.x)*1000);
                int y = site.Y - Mathf.RoundToInt((q.z-p.z)*1000);
                return layout.Grade(x,y)*.001f - p.y + .055f;
            }
            for (int k=0;k<8;k++)
            {
                Vector3 a=Edge(k), b=Edge((k+1)%8);
                int count=Mathf.CeilToInt(Vector3.Distance(a,b));
                Vector3 last=a;
                float low=Rise(a);
                for (int j=1;j<=count;j++)
                {
                    Vector3 next=Vector3.Lerp(a,b,j/(float)count);
                    float high=Rise(next);
                    if (low > 0 || high > 0)
                    {
                        Vector3 u=last + Vector3.up * Mathf.Max(.01f,low);
                        Vector3 v=next + Vector3.up * Mathf.Max(.01f,high);
                        Vector3 innerA=(p-last).normalized*.09f, innerB=(p-next).normalized*.09f;
                        const uint lining=0x01525c62, coping=0x027a8286;
                        walls.Quad(next+innerB, v+innerB, u+innerA, last+innerA,lining);
                        walls.Quad(u+innerA, v+innerB, v, u,coping);
                        walls.Quad(last, u, v, next,lining);
                    }
                    last=next;
                    low=high;
                }
            }
        }

        private void ReleaseLining()
        {
            if (lining.sharedMesh == null) return;
            Object.Destroy(lining.sharedMesh);
            lining.sharedMesh = null;
        }

        private void Clear()
        {
            known.Clear();
            pads.Clear();
            survey = null;
            valley.BindFootingCuts(null,Vector4.zero,Vector4.zero);
            ReleaseLining();
        }

        public void Dispose()
        {
            Clear();
            if (map != null) Object.Destroy(map);
        }
    }
}
