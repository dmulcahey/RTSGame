#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Native attachments in the trolley's original frame. Quay travel,
    // workyard parking and bridge payout all use the same axle and load seats.
    internal static class RidgeCart
    {
        private enum Load { Drums, Flowers, Floats }
        private const float Hub=.166f;

        internal static void Tender(Transform frame,Material works,bool reel,Transform[,] spools,int passage)
        {
            var load=reel ? Load.Drums : Load.Floats;
            RidgeKit.Place(frame,Chassis(load),Vector3.zero,works);
            Equip(frame,works,load,spools:spools,passage:passage);
        }

        internal static void Service(Transform frame,Material works,Material? plants,
                                     List<Transform> axles,bool reverse)
        {
            var load=plants==null ? Load.Drums : Load.Flowers;
            RidgeKit.Place(frame,Chassis(load),Vector3.zero,works);
            Equip(frame,works,load,plants,reverse,axles);
        }

        internal static void Park(Transform parent,Material works,Material? plants,Vector3 at,float yaw)
        {
            var load=plants==null ? Load.Drums : Load.Flowers;
            var cart=RidgeKit.Place(parent,Chassis(load),at,works);
            cart.localRotation=Quaternion.Euler(0,yaw,0);
            Equip(cart,works,load,plants);
        }

        private static string Chassis(Load load) => load==Load.Drums ? "CollectorTruck" : "NurseryTruck";

        private static void Equip(Transform frame,Material works,Load load,Material? plants=null,
                                  bool reverse=false,List<Transform>? axles=null,
                                  Transform[,]? spools=null,int passage=0)
        {
            frame.localScale=RidgeKit.Factor(load switch
            {
                Load.Drums => "Cart-drums", Load.Flowers => "Cart-flowers", _ => "Cart-floats"
            });
            for(int end=-1;end<=1;end+=2)
            {
                var axle=RidgeKit.Place(frame,"QuayAxle",new Vector3(end*.548f,Hub,0),works);
                axles?.Add(axle);
                if(load==Load.Drums)
                {
                    var reel=RidgeKit.Place(frame,"QuayReel",new Vector3(end*.383f,.971f,0),works);
                    reel.localScale=Vector3.one*.68f;
                    if(spools!=null)spools[passage,end<0 ? 0 : 1]=reel;
                }
                else if(load==Load.Floats)
                {
                    var shell=RidgeKit.Place(frame,"QuayTrough",new Vector3(0,.913f,end*.232f),works);
                    shell.localScale=new Vector3(1,1,.77f);
                    shell.localRotation=Quaternion.Euler(180,0,0);
                }
            }
            if(load!=Load.Flowers)return;
            var tray=RidgeKit.Place(frame,"QuayTrough",Vector3.up*.478f,works);
            var stock=RidgeKit.Place(tray,"NurseryTrough",Vector3.up*.432f,plants!);
            if(reverse)stock.localRotation=Quaternion.Euler(0,180,0);
        }

        internal static float Roll(float distance,Vector3 scale) => -distance*Mathf.Rad2Deg/(Hub*scale.y);

        internal static (Vector3 feet,Vector3 handle) Grip(Vector3 fit)
        {
            var handle=Vector3.Scale(fit,new Vector3(.504f,1.162f,0));
            return (new Vector3(handle.x-.612f,0,0),handle);
        }

        // The operator remains at human scale. Move the handle with the
        // dolly and seat the feet at their original distance from the bar.
        internal static void Handcart(Transform parent,Material works,ValleyMesh? crew,Vector3 point,
                                      float yaw,float stance=0)
        {
            var dolly=RidgeKit.Place(parent,"QuayDolly",point,works);
            dolly.localRotation=Quaternion.Euler(0,yaw,0);
            dolly.localScale=RidgeKit.Factor("Handcart");
            RidgeKit.Place(dolly,"QuayReel",new Vector3(1.291f,.989f,0),works).localScale=Vector3.one*.91f;
            var (feet,handle)=Grip(dolly.localScale);
            feet=point+dolly.localRotation*feet;
            handle=point+dolly.localRotation*handle;
            if(crew!=null)RidgeWaterfront.Resident(crew,feet,false,false,stance,handle,gripScale:dolly.localScale.z);
            else RidgeWaterfront.PlaceResident(parent,works,feet,false,false,stance,handle,gripScale:dolly.localScale.z);
        }
    }
}
