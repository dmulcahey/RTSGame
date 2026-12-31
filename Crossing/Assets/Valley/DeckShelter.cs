#nullable enable
using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The reviewed shaders address these textures at a fixed column and
    // a linear row. Reserve storage for contributing rows as they arrive.
    internal sealed class PassageTextureRows : IDisposable
    {
        private readonly int capacity,columns,deviceRows;
        private readonly string name;
        private Texture2D? texture;
        internal Vector4[] Data { get; private set; }=Array.Empty<Vector4>();
        internal Texture2D? Texture=>texture;

        internal PassageTextureRows(int capacity,int columns,string name)
        {
            if(capacity<0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if(columns<=0) throw new ArgumentOutOfRangeException(nameof(columns));
            this.capacity=capacity;
            this.columns=columns;
            this.name=name;
            deviceRows=SystemInfo.maxTextureSize;
        }

        internal bool TryReserve(int rows)
        {
            int ceiling=Math.Min(capacity,deviceRows);
            if((uint)rows>(uint)ceiling || columns>deviceRows) return false;
            int current=Data.Length/columns;
            if(rows<=current) return true;
            int target=Math.Min(ceiling,Math.Max(rows,current*2));
            var data=Data;
            Array.Resize(ref data,checked(target*columns));
            Data=data;
            return true;
        }

        internal Texture2D Upload()
        {
            int height=Data.Length/columns;
            if(height==0) throw new InvalidOperationException("Cannot upload an empty passage texture.");
            try
            {
                if(texture==null || texture.height!=height)
                {
                    ReleaseTexture();
                    texture=new Texture2D(columns,height,TextureFormat.RGBAFloat,false,true)
                    {
                        name=name, filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp,
                        hideFlags=HideFlags.HideAndDontSave
                    };
                }
                texture.SetPixelData(Data,0);
                texture.Apply(false,false);
                return texture;
            }
            catch
            {
                ReleaseTexture();
                throw;
            }
        }

        public void Dispose()
        {
            ReleaseTexture();
            Data=Array.Empty<Vector4>();
        }

        private void ReleaseTexture()
        {
            if(texture==null) return;
            if(Application.isPlaying) Object.Destroy(texture);
            else Object.DestroyImmediate(texture);
            texture=null;
        }
    }

    // A seat's installed bridge panels, never the authoritative map or the
    // unbuilt portions of a job. Feed the same rectangles to both cameras,
    // to falling drops, and to the diffuse sky calculation.
    internal sealed class DeckShelter : IDisposable
    {
        internal static readonly int BoundsId=Shader.PropertyToID("_DeckBounds");
        internal static readonly int RowsId=Shader.PropertyToID("_DeckRoofs");
        internal readonly int Capacity;
        private const int Columns=2;
        private readonly PassageTextureRows rows;
        private bool stopped;
        private int count,used;
        private bool dirty;
        private float top,right;
        internal int Count => count;
        internal bool Pending { get; private set; }

        internal DeckShelter(int passages)
        {
            if((uint)passages>RidgeMap.MaxPassages) throw new ArgumentOutOfRangeException(nameof(passages));
            Capacity=checked(passages*ValleyCollapse.Sections);
            rows=new PassageTextureRows(Capacity,Columns,"Known deck shelter");
        }

        internal void Begin()
        {
            // A failed gather or upload leaves a partial CPU image. Never
            // infer successful publication from the already applied poses.
            if(Pending) Dispose();
            Pending=true;
            Unbind();
            count=0;
            dirty=false;
            stopped=false;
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
            if(stopped || !rows.TryReserve(count+1))
            {
                stopped=true;
                Dispose();
                throw new InvalidOperationException("Visible deck sections exceed the device texture limit.");
            }
            var packed=rows.Data;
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
            if(stopped) throw new InvalidOperationException("Cannot publish an incomplete deck texture.");
            var packed=rows.Data;
            // Partial progress can move spools without laying a panel.
            // Never preserve stale seats in texture memory after a cut.
            if(count<used)
            {
                Array.Clear(packed,count*Columns,(used-count)*Columns);
                dirty=true;
            }
            used=count;
            bool needsTexture=count>0 && rows.Texture==null;
            if(needsTexture || dirty && rows.Texture!=null)
                rows.Upload();
            Shader.SetGlobalTexture(RowsId,count>0 ? rows.Texture : null);
            Shader.SetGlobalVector(BoundsId,count>0 ? new Vector4(count,top,right,0) : Vector4.zero);
            Pending=false;
        }

        private void Unbind()
        {
            if(rows.Texture==null || Shader.GetGlobalTexture(RowsId)!=rows.Texture) return;
            Shader.SetGlobalVector(BoundsId,Vector4.zero);
            Shader.SetGlobalTexture(RowsId,null);
        }

        public void Dispose()
        {
            Unbind();
            rows.Dispose();
            used=0;
        }
    }
}
