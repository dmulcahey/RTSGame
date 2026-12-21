#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;
using Mode = Crossing.ValleyComposite.Mode;
using Stage = Crossing.RidgeWorkload.Stage;

namespace Crossing
{
    // Generated survey maps have no disk-backed mip source. Retire only
    // whole, unused pairs. A live map keeps every GPU mip in both views.
    internal struct ValleyResidency
    {
        internal bool Deferred { get; private set; }

        internal Mode Select(Mode requested,bool wild,bool speculate)
        {
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            prior=null; // Report the new bindings after the survey switch.
#endif
            Deferred=wild && !speculate && requested!=Mode.Detail;
            return Deferred ? Mode.Detail : requested;
        }

        internal static bool Retire(Stage stage,bool trim,RidgeMap? current,Material stone,
            ref Texture2D? parcels,ref Texture2D? soil,List<Object> owned)
        {
            if (!trim || stage<Stage.Inactive || current==null || current.Wilds ||
                (parcels==null && soil==null)) return false;

            // The previous Wilds survey may still be cached on a legacy
            // board or in the lobby. Validate both owners before any write.
            if (parcels==null || soil==null || parcels==soil || !owned.Contains(parcels) || !owned.Contains(soil) ||
                stone.GetTexture("_Parcels")!=parcels || stone.GetTexture("_Habitat")!=soil ||
                stone.GetFloat("_Cultivated")!=0 || stone.GetFloat("_ParcelLod")!=0 || stone.GetFloat("_CanopyMix")!=0)
                throw new InvalidOperationException("Live or unowned public survey pair.");
            stone.SetTexture("_Parcels",null);
            stone.SetTexture("_Habitat",null);
            stone.SetTexture("_Canopy",null); // Shared imported texture. Never destroy it.
            Release(parcels);
            Release(soil);
            parcels=soil=null;
            return true;

            void Release(Texture2D texture)
            {
                owned.Remove(texture);
                if (Application.isPlaying) Object.Destroy(texture);
                else Object.DestroyImmediate(texture);
            }
        }

#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        // Unity streaming reports only. A request, a finer retained mip,
        // and a zero counter all fail to establish the requested transition.
        internal readonly struct Mips
        {
            internal readonly bool Enabled, Enrolled, Ready;
            internal readonly int Levels, Requested, Loaded;
            internal Mips(Texture2D texture)
            {
                Enabled=QualitySettings.streamingMipmapsActive;
                Enrolled=texture.streamingMipmaps;
                Levels=texture.mipmapCount;
                bool active=Enabled && Enrolled;
                Requested=active ? texture.requestedMipmapLevel : -1;
                Loaded=active ? texture.loadedMipmapLevel : -1;
                Ready=active && texture.IsRequestedMipmapLevelLoaded();
            }

            internal bool Exact(int expected) => Enabled && Enrolled && Ready && expected>=0 && expected<Levels &&
                Requested==expected && Loaded==expected;

            public override string ToString() => $"enabled={Enabled} enrolled={Enrolled} levels={Levels} " +
                $"requested={Requested} loaded={Loaded} ready={Ready}";
        }

        private Stage? prior;
        internal void Record(Stage stage,Material stone,Texture2D rock,Texture2D? parcels,Texture2D? soil,
            bool changed=false)
        {
            if (prior==stage && !changed) return;
            prior=stage;
            var canopy=stone.GetTexture("_Canopy") as Texture2D;
            // Raw Unity texture accounting is not physical Metal residency.
            Debug.Log($"Ridge texture frame={Time.frameCount} stage={stage} rock=[{new Mips(rock)}] " +
                $"canopy=[{(canopy==null ? "unbound" : new Mips(canopy).ToString())}] " +
                $"parcelMips={parcels?.mipmapCount ?? 0} soilMips={soil?.mipmapCount ?? 0} " +
                $"unityBytes={Texture.currentTextureMemory} unityTargetBytes={Texture.targetTextureMemory} " +
                $"streamCount={Texture.streamingTextureCount} pending={Texture.streamingTexturePendingLoadCount} " +
                $"uploads={Texture.streamingMipmapUploadCount}");
        }
#endif
    }
}
