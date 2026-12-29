#nullable enable
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // A seat's installed bridge panels, never the authoritative map or the
    // unbuilt portions of a job. Feed the same rectangles to both cameras,
    // to falling drops, and to the diffuse sky calculation.
    internal sealed class DeckShelter : IDisposable
    {
        internal static readonly int BoundsId=Shader.PropertyToID("_DeckBounds");
        internal static readonly int RowsId=Shader.PropertyToID("_DeckRoofs");
        internal readonly int Capacity;
        private const int Columns=2;
        private readonly Vector4[] packed;
        private Texture2D? field;
        private int count,used;
        private bool dirty;
        private float top,right;
        internal int Count => count;

        internal DeckShelter(int passages)
        {
            if((uint)passages>RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(passages));
            Capacity=passages*ValleyCollapse.Sections;
            packed=new Vector4[Columns*Capacity];
        }

        internal void Begin()
        {
            count=0;
            dirty=false;
            top=float.MinValue;
            right=0;
        }

        // At worst all sections are independently posed. Most installations
        // have one continuous bed. A breach splits it into two disjoint runs.
        internal void Add(Vector3 centre,Vector3 axis,float halfWidth)
        {
            if(count>=Capacity) throw new InvalidOperationException("Too many reported deck sections.");
            if(!(halfWidth>0) || !(axis.x*axis.x+axis.z*axis.z>0))
                throw new ArgumentException("Expected a nonvertical deck with positive width.");
            int i=count++*Columns;
            var row=new Vector4(centre.x,centre.y,centre.z,halfWidth);
            var extent=new Vector4(axis.x,axis.y,axis.z,axis.magnitude);
            if(!packed[i].Equals(row) || !packed[i+1].Equals(extent))
            {
                dirty=true;
                packed[i]=row;
                packed[i+1]=extent;
            }
            top=Mathf.Max(top,centre.y+Mathf.Abs(axis.y));
            // Keep a width of open sky on either side of the deck beyond
            // the extreme projection. The shader fades over the outer half.
            right=Mathf.Max(right,Mathf.Abs(centre.x)+Mathf.Abs(axis.x)+3*halfWidth);
        }

        internal void Gather(Transform[] sections,float extension=0,bool surveyed=false)
        {
            for(int i=0;i<sections.Length;)
            {
                Transform first=sections[i++];
                if(!first.gameObject.activeSelf) continue;
                var scale=first.lossyScale;
                var rotation=first.rotation;
                int start=i-1;
                // PassageParts is in section order. A missing or hinged
                // section starts a new run even at the same crossing.
                while(i<sections.Length && sections[i].gameObject.activeSelf &&
                      rotation.Equals(sections[i].rotation) && scale.Equals(sections[i].lossyScale)) i++;
                var centre=(first.position+sections[i-1].position)*.5f;
                float halfLength=(i-start)*ValleyCollapse.HalfSteel/ValleyCollapse.Sections;
                // The surveyed approaches are permanently seated, even
                // after a centre break. Join each one to its own outer bay.
                float west=start==0 ? extension : 0, east=i==sections.Length ? extension : 0;
                var along=first.right*scale.x;
                centre+=along*((east-west)*.5f);
                float halfWidth=surveyed ? ValleyWorks.TidalLane : ValleyWorks.PanelWidth*.5f;
                Add(centre,along*(halfLength+(east+west)*.5f),halfWidth*scale.z);
            }
        }

        internal void Publish()
        {
            // Partial progress can move spools without laying a panel.
            // Never preserve stale seats in texture memory after a cut.
            if(count<used)
            {
                Array.Clear(packed,count*Columns,(used-count)*Columns);
                dirty=true;
            }
            used=count;
            if(dirty && (count>0 || field!=null))
            {
                field??=new Texture2D(Columns,Capacity,TextureFormat.RGBAFloat,false,true)
                {
                    name="Known deck shelter", filterMode=FilterMode.Point,
                    wrapMode=TextureWrapMode.Clamp, hideFlags=HideFlags.HideAndDontSave
                };
                field.SetPixelData(packed,0);
                field.Apply(false,false);
            }
            Shader.SetGlobalTexture(RowsId,count>0 ? field : null);
            Shader.SetGlobalVector(BoundsId,count>0 ? new Vector4(count,top,right,0) : Vector4.zero);
        }

        public void Dispose()
        {
            if(!field) return;
            if(Shader.GetGlobalTexture(RowsId)==field)
            {
                Shader.SetGlobalVector(BoundsId,Vector4.zero);
                Shader.SetGlobalTexture(RowsId,null);
            }
            if(Application.isPlaying) Object.Destroy(field);
            else Object.DestroyImmediate(field);
            field=null;
        }
    }
}
