#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // One observer's ground history. Only the displayed report enters here,
    // never the other Watch survey, orders, remembered sites or the simulation.
    internal sealed class RidgeSurfaceWear : IDisposable
    {
        // A public 8 m grid addresses at most 255 active patches. Each has
        // a one-texel gutter for filtering. R is compaction, G is char.
        private const int Metres=8, Samples=6, Span=Metres*Samples, Pitch=Span+2;
        private const int Row=16, Size=Row*Pitch;
        private readonly int[] cell=new int[Row*Row], touched=new int[Row*Row];
        private Dictionary<int,(Contact Unit,float Next)> before=new(), incoming=new();
        private readonly ValleyScene valley;
        private DuelView? previous;
        private Texture2D? grid, patches;
        private byte[] lookup=Array.Empty<byte>(), pixels=Array.Empty<byte>();
        private int width,height,allocated;
        private Vector2 origin;
        private bool changed,remapped,bound;

        internal RidgeSurfaceWear(ValleyScene valley) => this.valley=valley;

        internal void Cut()
        {
            previous=null;
            before.Clear();
            incoming.Clear();
            if (bound) valley.BindSurfaceWear(null,null,Vector4.zero);
            if (grid!=null)
            {
                Object.Destroy(grid);
                Array.Clear(lookup,0,lookup.Length);
                Array.Clear(pixels,0,pixels.Length);
            }
            if (patches!=null) Object.Destroy(patches);
            grid=patches=null;
            changed=remapped=bound=false;
            allocated=0;
        }

        public void Dispose() => Cut();

        private void Prepare(RidgeMap layout)
        {
            width=(2*layout.Margin+Metres*1000-1)/(Metres*1000);
            height=(layout.Bottom-layout.Top+Metres*1000-1)/(Metres*1000);
            origin=Point(layout,RidgeLayout.OriginX-layout.Margin,layout.Bottom);
            grid=new Texture2D(width,height,TextureFormat.R8,false,true)
            {
                name="Observed ground cells", filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp
            };
            patches=new Texture2D(Size,Size,TextureFormat.RG16,false,true)
            {
                name="Observed ground wear", filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp
            };
            if (lookup.Length!=width*height) lookup=new byte[width*height];
            if (pixels.Length==0) pixels=new byte[Size*Size*2];
        }

        private int Patch(int key,int tick)
        {
            int slot=lookup[key];
            if (slot==0)
            {
                if (allocated<cell.Length-1) slot=++allocated;
                else
                {
                    slot=1;
                    for (int i=2;i<cell.Length;i++)
                        if (touched[i]<touched[slot]) slot=i;
                    if (touched[slot]==tick) return -1;
                    lookup[cell[slot]]=0;
                    int start=Offset(slot);
                    for (int j=0;j<Pitch;j++) Array.Clear(pixels,start+j*Size*2,Pitch*2);
                }
                cell[slot]=key;
                lookup[key]=(byte)slot;
                remapped=true;
            }
            touched[slot]=tick;
            return Offset(slot);
        }

        private static int Offset(int slot) => (slot%Row+slot/Row*Size)*Pitch*2;

        private static Vector2 Point(RidgeMap layout,int x,int y)
        {
            var p=RidgeField.World(x,y,layout.Station);
            return new Vector2(p.x,p.z);
        }

        private void Stamp(DuelView view,Vector2 position,float radius,float pressure,int channel=0)
        {
            if (grid==null) Prepare(view.Layout);
            Vector2 centre=(position-origin)*Samples-Vector2.one*.5f;
            float r=radius*Samples, inverse=1/(r*r);
            int left=Mathf.CeilToInt(centre.x-r), right=Mathf.FloorToInt(centre.x+r);
            int bottom=Mathf.CeilToInt(centre.y-r), top=Mathf.FloorToInt(centre.y+r);
            // Write the same physical samples on both sides of a patch edge.
            for (int z=Math.Max(0,(bottom-1)/Span);z<=Math.Min(height-1,(top+1)/Span);z++)
            for (int x=Math.Max(0,(left-1)/Span);x<=Math.Min(width-1,(right+1)/Span);x++)
            {
                int ox=x*Span-1, oz=z*Span-1;
                int offset=Patch(z*width+x,view.Tick);
                if (offset<0) continue;
                for (int j=Math.Max(oz,bottom);j<=Math.Min(oz+Pitch-1,top);j++)
                for (int i=Math.Max(ox,left);i<=Math.Min(ox+Pitch-1,right);i++)
                {
                    float dx=i-centre.x,dz=j-centre.y;
                    int amount=Mathf.RoundToInt(pressure*(1-(dx*dx+dz*dz)*inverse));
                    if (amount<=0) continue;
                    int index=offset+((j-oz)*Size+i-ox)*2+channel;
                    if (pixels[index]==255) continue;
                    pixels[index]=(byte)Math.Min(255,pixels[index]+amount);
                    changed=true;
                }
            }
        }

        // Preserve the two worn paths under the articulated shoes. Accumulate
        // by observed travel, never by frame count or interpolated render pose.
        private float Travel(DuelView view,Contact old,Contact unit,float next)
        {
            if (old.X==unit.X && old.Y==unit.Y) return next;
            Vector2 from=Point(view.Layout,old.X,old.Y);
            Vector2 delta=Point(view.Layout,unit.X,unit.Y)-from;
            float length=delta.magnitude;
            if (length<.001f || length>1.5f) return 0; // never join teleports or disembarkation
            Side side=unit.Seat==view.Seat ? view.Own : view.Rival;
            bool heavy=RidgeCompany.Armoured(unit.Kind,side);
            var fit=RidgeWalkerFit.For(side,unit.Kind,unit.WorldScale,unit.Scale);
            float track=fit.PlantRadius;
            float cycle=(heavy ? WalkerFactory.HeavyCycle : WalkerFactory.LightCycle)*fit.Stride;
            // A diagonal pair plants each half cycle. At low resolution the
            // material should hold a compressed run, not a dotted alias of it.
            float step=Mathf.Max(1.55f/Samples,.5f*cycle);
            float radius=Mathf.Clamp(track*.44f,1.04f/Samples,.305f);
            if (next<=0) next=step*(.2f+.65f*Mathf.Repeat((unit.Id-1)*.618034f,1));
            if (next>length) return next-length;
            Vector2 lateral=new Vector2(-delta.y,delta.x)*(track/length);
            float load=heavy ? 196 : 147;
            for (;next<=length;next+=step)
            {
                var p=from+delta*(next/length);
                Stamp(view,p+lateral,radius,load);
                Stamp(view,p-lateral,radius,load);
            }
            return next-length;
        }

        private void Workyard(DuelView view,Contact old,Contact unit)
        {
            if (unit.X!=old.X || unit.Y!=old.Y || unit.Heading!=old.Heading) return;
            // Only confirmed progress in a committed job disturbs the yard.
            bool build=old.BuildTotal>0 && old.BuildTicks>unit.BuildTicks;
            bool working=unit.State==Work.Train && old.Jobs.Length>0 && unit.Jobs.Length>0 &&
                !old.Jobs[0].Returning && !unit.Jobs[0].Returning && unit.Jobs[0].Id==old.Jobs[0].Id &&
                (unit.QueueTicks<old.QueueTicks || unit.DeployTicks<old.DeployTicks);
            if (!build && !working) return;
            var site=new RidgeSite(unit);
            var p=build ? site.Approach(0) : site.Exit(0);
            Stamp(view,Point(view.Layout,p.X,p.Y),build ? 1.85f : 1.32f,build ? 22 : 10);
        }

        private bool Impacts(DuelView prior,DuelView view)
        {
            int through=Math.Max(prior.EventSerial,view.EffectsThrough);
            if (view.EventSerial<=through) return false;
            bool lethal=false;
            foreach (var hit in view.Events)
            {
                if (hit.Serial<=through || hit.Serial>view.EventSerial) continue;
                through=hit.Serial;
                if (hit.Tick<prior.Tick || hit.Tick>view.Tick || hit.Damage<=0 || hit.Repaired!=0 || hit.Target<=0) continue;
                var victim=RidgeSelection.Find(view,hit.Target);
                if (victim==null && hit.Lethal && before.TryGetValue(hit.Target,out var gone)) victim=gone.Unit;
                if (victim==null || RidgeFleetView.Afloat(victim.Kind)) continue;
                // Even a lethal report must not light up a now-unseen enemy
                // position. A redacted shot supplies no bearing or launch site.
                if (!view.Reports(victim) && !RidgeVision.Current(view,hit.TX,hit.TY)) continue;
                var p=Point(view.Layout,hit.TX,hit.TY);
                if (hit.Lethal && RidgeDesigns.Building(victim.Kind))
                    Stamp(view,Point(view.Layout,victim.X,victim.Y),3,235,1);
                Stamp(view,p,hit.Lethal ? 1.34f : .63f,hit.Lethal ? 255 : 94,1);
                lethal|=hit.Lethal;
            }
            return lethal;
        }

        internal void Present(DuelView? view)
        {
            var prior=previous;
            if (view==prior) return;
            if (view==null || view.Map!=Arena.Ridge) { Cut(); return; }
            if (prior!=null && (prior.Seat!=view.Seat || prior.PublicAudience!=view.PublicAudience ||
                prior.Own!=view.Own || prior.Rival!=view.Rival || prior.ConfigRevision!=view.ConfigRevision ||
                prior.Config.Fog!=view.Config.Fog || prior.EffectsThrough!=view.EffectsThrough ||
                prior.Layout.FreePlacement!=view.Layout.FreePlacement ||
                prior.EventSerial>view.EventSerial || view.Tick<prior.Tick || view.Tick-prior.Tick>BattleEvent.Lifetime ||
                !ValleyScene.SameSurvey(prior.Layout.Survey,view.Layout.Survey)))
            {
                Cut();
                prior=null;
            }
            // A cold report seeds a new history. Never paint old event queues
            // at a seek, resume or cut, even when audience and west share seat 0.
            bool force=prior!=null && Impacts(prior,view);
            int elapsed=prior==null ? 0 : view.Tick-prior.Tick;
            foreach (var u in view.Units)
            {
                if (u.Health<=0) continue;
                float next=0;
                // Keep the phase only across consecutive reported contacts.
                // Never join enemy sightings or infer jobs in fog.
                if (prior!=null && view.Reports(u) && elapsed<=Duel.Rate/3 &&
                    before.TryGetValue(u.Id,out var previousUnit) &&
                    previousUnit.Unit.Seat==u.Seat && previousUnit.Unit.Kind==u.Kind)
                {
                    var old=previousUnit.Unit;
                    if (u.Kind is Hull.Worker or Hull.Scout or Hull.Patrol or Hull.Heavy)
                        next=elapsed==0 ? previousUnit.Next : Travel(view,old,u,previousUnit.Next);
                    if (prior.Tick/8!=view.Tick/8)
                    {
                        if (u.Kind!=Hull.Dock && RidgeDesigns.Building(u.Kind)) Workyard(view,old,u);
                        else if (u.WorkTicks>0 && u.WorkTicks<old.WorkTicks && u.State==old.State &&
                            (u.Kind is Hull.Worker or Hull.Sluice or Hull.Sifter or Hull.Thimble) &&
                            (u.State==Work.Gather && u.NodeId==old.NodeId && prior.Observed(u.NodeId) && view.Observed(u.NodeId) ||
                             u.State==Work.Build && u.FoundationId>0 && old.FoundationId==u.FoundationId))
                            Stamp(view,Point(view.Layout,u.X,u.Y),u.Kind==Hull.Worker ? .8f : 1.4f,18);
                    }
                }
                incoming[u.Id]=(u,next);
            }
            if (prior!=null && (changed || remapped) &&
                (!bound || force || view.Paused || view.Winner>=0 || prior.Tick/5!=view.Tick/5))
                Publish();
            previous=view;
            (before,incoming)=(incoming,before);
            incoming.Clear();
        }

        private void Publish()
        {
            if (remapped)
            {
                grid!.SetPixelData(lookup,0);
                grid.Apply(false,false);
            }
            patches!.SetPixelData(pixels,0);
            patches.Apply(false,false);
            if (!bound) valley.BindSurfaceWear(grid,patches,new Vector4(origin.x,origin.y,1f/Metres,Row));
            bound=true;
            changed=remapped=false;
        }
    }
}
