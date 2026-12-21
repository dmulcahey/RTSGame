#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing.Editor
{
    public sealed class RidgeFootingCutsTests
    {
        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }

        private static Contact Plate(int id,int x,int z,Hull kind=Hull.Tower,int heading=0) =>
            new Contact { Id=id,Seat=1,WorldScale=true,Kind=kind,Health=10,Heading=heading,
                X=RidgeLayout.OriginX+x,Y=RidgeLayout.SouthY-z };

        // Independent linear unpacking of every cell, including empty cells
        // and every key in colliding buckets. Compare to the full site list.
        private static int Verify(RidgeFootingCuts.Index index,DuelView view,DuelView.ContactList expected,bool collisions=false)
        {
            Check(index.Observe(view),"Observation change lost.");
            var grid=index.Grid;
            Check(grid.w==expected.Length,"Unexpected foundation count.");
            if (expected.Length==0)
            {
                Check(grid.Equals(Vector4.zero) && index.Texels==0,"Old grid still bound.");
                return 0;
            }
            var pixels=new Color[index.Texels+2];
            Array.Fill(pixels,Color.white);
            index.Write(pixels);
            Check(pixels[pixels.Length-1].Equals(default(Color)),"Retained stale texel.");
            var again=new Color[pixels.Length];
            index.Write(again);
            Check(pixels.AsSpan().SequenceEqual(again),"Upload changed on reread.");
            int side=(int)grid.y, stride=1+side*side/4;
            var cells=new Dictionary<(int x,int z),List<int>>();
            for (int i=0;i<expected.Length;i++)
            {
                var site=new RidgeSite(expected[i]);
                var p=RidgeField.World(site.X,site.Y,view.Layout.Station);
                var grade=site.Foundation(view.Layout);
                var right=Quaternion.Euler(0,site.Heading*.1f,0)*Vector3.right;
                float reach=Mathf.Min(4.25f,.00053f*Mathf.Min(site.LocalHalfX,site.LocalHalfY));
                bool cut=grade.Cut*.001f>=RidgeIndustry.PadHeight-.04f;
                Check(pixels[2*i].Equals(new Color(p.x,p.z,right.x,right.z)) &&
                    pixels[2*i+1].Equals(new Color(site.LocalHalfX*.001f,site.LocalHalfY*.001f,
                        grade.Floor*.001f+RidgeIndustry.PadHeight,cut?reach:-reach)),"Wrong oriented plate or grade.");
                float dx=site.HalfX*.001f+reach, dz=site.HalfY*.001f+reach;
                for (int z=Mathf.FloorToInt((p.z-dz)*grid.z);z<=Mathf.FloorToInt((p.z+dz)*grid.z);z++)
                for (int x=Mathf.FloorToInt((p.x-dx)*grid.z);x<=Mathf.FloorToInt((p.x+dx)*grid.z);x++)
                {
                    if (!cells.TryGetValue((x,z),out var list)) cells[(x,z)]=list=new List<int>();
                    list.Add(i+1);
                }
            }
            int peak=0,empty=0,shared=0;
            int table=2*expected.Length;
            int next=table+(int)grid.x+1;
            for (int b=0;b<=grid.x;b++)
            {
                var range=pixels[table+b];
                if (range.b==0) { empty++; continue; }
                Check(range.b==next && range.a>range.b && range.a<=index.Texels,"Invalid bucket extent.");
                var previous=(int.MinValue,int.MinValue);
                for (;next<range.a;next+=stride)
                {
                    int px=(int)pixels[next].r,pz=(int)pixels[next].g;
                    uint h=unchecked((uint)px*0x9e3779b1u ^ (uint)pz*0x85ebca77u);
                    Check(((h^(h>>16)) & (uint)grid.x)==b && (px,pz).CompareTo(previous)>0,"Wrong hash or sort.");
                    previous=(px,pz);
                    if (next==range.b) Check(px==range.r && pz==range.g,"Wrong bucket head.");
                    else shared++;
                    for (int j=0;j<side*side;j++)
                    {
                        var key=(px*side+j%side,pz*side+j/side);
                        int tag=(int)pixels[next+1+j/4][j%4];
                        if (!cells.TryGetValue(key,out var list)) { Check(tag==0,"Spurious occupied cell."); continue; }
                        cells.Remove(key);
                        peak=Math.Max(peak,list.Count);
                        if (list.Count==1) Check(tag==list[0],"Wrong single pad.");
                        else
                        {
                            Check(tag<0 && pixels[-tag].r==list.Count,"Wrong overlap count.");
                            for (int k=1;k<=list.Count;k++)
                                Check(pixels[-tag+k/4][k%4]==list[k-1],"Wrong local candidate.");
                        }
                    }
                }
            }
            Check(cells.Count==0,"Missing occupied cells.");
            if (collisions) Check(shared>0 && empty>0,"Fixture needs empty and colliding buckets.");
            return peak;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void StorageAndWorkFollowLocalOccupancy()
        {
            var index=new RidgeFootingCuts.Index();
            var view=new DuelView { Map=Arena.Ridge,Layout=RidgeMap.Reference.AtScale() }.PairedView();
            Contact[] Corners(int d) => new[] { Plate(1,-d,-d),Plate(2,d,d) };
            view.Units=Corners(32000);
            Check(Verify(index,view,view.Units)==1,"Separated sites overlapped.");
            int near=index.Texels;
            view.Units=Corners(8192000);
            Check(Verify(index,view,view.Units)==1 && near==index.Texels && near<256,"Allocation followed empty land.");
            var district=new Contact[64];
            for (int i=0;i<5;i++) district[i]=Plate(i+1,-8000+i*150,8000-i*140,Hull.Tower,i*215);
            for (int i=5;i<district.Length;i++) district[i]=Plate(i+1,32000+24000*(i%8),-48000+24000*(i/8));
            view.Units=district;
            Check(Verify(index,view,district,true)==5,"A crowded border scanned unrelated sites.");
            Array.Resize(ref district,4);
            view.Units=district;
            Check(Verify(index,view,district)==4,"Lost overlap while shrinking.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CutsFollowReportedSitesAndSurvey()
        {
            var index=new RidgeFootingCuts.Index();
            var rival=Plate(1,85000,130000,Hull.Base,137);
            var hidden=Plate(2,-64000,4000);
            var plan=Plate(3,0,0,Hull.Worker);
            plan.Placement=true;
            plan.PlannedKind=Hull.Depot;
            var dead=Plate(4,9000,0);
            dead.Health=0;
            var old=Plate(5,12000,0);
            old.WorldScale=false;
            var view=new DuelView { Map=Arena.Ridge,Tick=18,
                Layout=RidgeMap.Reference.AtScale().WithSites(new[]{new RidgeSite(hidden)}),
                Units=new[]{rival,plan,dead,old,Plate(6,4000,0,Hull.Dock)} }.PairedView();
            Verify(index,view,new[]{rival});
            view.Tick++;
            Check(!index.Observe(view),"Unchanged camera-independent cuts rebuilt.");
            rival.Sighting++;
            Verify(index,view,new[]{rival});
            view.SwitchPairedViewer(1);
            Verify(index,view,new[]{rival});
            view.Units=new[]{hidden};
            Verify(index,view,view.Units);
            view.Units=Array.Empty<Contact>();
            Verify(index,view,view.Units);
            view.Units=new[]{rival};
            Verify(index,view,view.Units);
            var parameters=new int[RidgeMap.Fields];
            parameters[parameters.Length-1]=1;
            parameters[63]=1;
            view.Layout=new RidgeMap(parameters,true);
            view.Tick=0;
            Verify(index,view,view.Units);
            rival.Heading=917;
            Verify(index,view,view.Units);
            Check(index.Observe(null) && index.Texels==0 && !index.Observe(null),"Reset retained observed sites.");
            Verify(index,view,view.Units);
            view.Layout=RidgeMap.Reference;
            Verify(index,view,Array.Empty<Contact>());
        }
    }
}
