#nullable enable
using UnityEngine;
using Mode = Crossing.ValleyComposite.Mode;
using Stage = Crossing.RidgeWorkload.Stage;

namespace Crossing
{
    // The live survey owns both generated mip chains until a survey change.
    // Only their derived composite can be deferred.
    internal struct ValleyResidency
    {
        internal bool Deferred { get; private set; }

        internal Mode Select(Mode requested,bool speculate)
        {
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            prior=null; // Report the new bindings after the survey switch.
#endif
            Deferred=!speculate && requested!=Mode.Detail;
            return Deferred ? Mode.Detail : requested;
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
