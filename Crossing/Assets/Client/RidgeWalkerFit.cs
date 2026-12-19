#nullable enable
using UnityEngine;

namespace Crossing
{
    // A pose in the shared walker master's metres. The body stretches along
    // its own axes. A rotating race and its reel use a circular section, and
    // a Scout reaches the specified top with the instrument, not longer legs.
    internal readonly struct RidgeWalkerFit
    {
        internal readonly bool Scaled;
        internal readonly Vector3 Body, Head;
        internal readonly float PlantRadius, Stride, GuardReach;
        internal readonly float StowedTop, WorkingTop;
        internal readonly Vector3 Support;
        private const float Stock = RidgeCompany.Scale;
        internal static readonly Vector3 Clips = new(0,1.081f,-.152f);

        internal static RidgeWalkerFit For(Side side, Hull kind, bool worldScale, RidgeScaleSnapshot? scale=null)
        {
            if (!worldScale && kind==Hull.Lead)
                return side==Side.FarShore ? LegacyLintel : LegacyCarrier;
            if (!worldScale) return RidgeCompany.Armoured(kind,side) ? LegacyHeavy : LegacyLight;
            if (scale == null || ReferenceEquals(scale,RidgeScale.Default)) return Designs[(int)side,(int)kind];
            return Resolve(side,kind,scale);
        }

        // A loaded Worker's framing must not disclose whether a hidden
        // magazine is present. Reserve the reel envelope on every seat.
        internal static float Top(Side side,Contact unit)
        {
            var fit = For(side,unit.Kind,true,unit.Scale);
            return unit.Kind==Hull.Worker || unit.Detail.Deployed ? fit.WorkingTop : fit.StowedTop;
        }

        private static readonly RidgeWalkerFit LegacyLight = new(false,default);
        private static readonly RidgeWalkerFit LegacyHeavy = new(true,default);
        private static readonly RidgeWalkerFit LegacyCarrier = new(Side.Custodians,default);
        private static readonly RidgeWalkerFit LegacyLintel = new(Side.FarShore,default);
        private static readonly RidgeWalkerFit[,] Designs = Build();

        private static RidgeWalkerFit[,] Build()
        {
            var table = new RidgeWalkerFit[2,(int)Hull.Scout + 1];
            foreach (var side in new[] { Side.Custodians,Side.FarShore })
            foreach (var kind in new[] { Hull.Worker,Hull.Scout,Hull.Patrol,Hull.Heavy,Hull.Lead })
                table[(int)side,(int)kind] = Resolve(side,kind,RidgeScale.Default);
            return table;
        }

        private static RidgeWalkerFit Resolve(Side side,Hull kind,RidgeScaleSnapshot scale)
        {
            var size = scale.For(side,kind);
            return kind==Hull.Lead ? new RidgeWalkerFit(side,size)
                : new RidgeWalkerFit(RidgeCompany.Armoured(kind,side),size);
        }

        // The original terminal sits on a full-size rescue carrier. Lintel's
        // approved gameplay enlargement is already in the design reference.
        // Apply future edits as deltas from that reference, exactly once.
        private RidgeWalkerFit(Side side,RidgeSize size)
        {
            Scaled = size.Width>0;
            bool lintel = side==Side.FarShore;
            float basis = lintel ? RidgeFilm.LintelGameScale : 1;
            Body = basis * (Scaled ? new Vector3(size.ScaleX,size.ScaleY,size.ScaleZ) : Vector3.one);
            Stride = Mathf.Min(Body.x,Body.z);
            PlantRadius = lintel ? .09f*Mathf.Max(Body.x,Body.z)
                : Mathf.Max(.55f*Stride,WalkerFactory.PlantRadius(false,false,Body));
            Head = lintel ? Body : new Vector3(Stride,Body.y,Stride);
            StowedTop = WorkingTop = size.HeightM;
            Support = Body;
            GuardReach = 0;
        }

        private RidgeWalkerFit(bool armoured,RidgeSize size)
        {
            Scaled = size.Width > 0;
            bool cu = size.Faction == Side.Custodians;
            bool scout = size.Kind == Hull.Scout;
            bool guard = size.Kind == Hull.Patrol;
            Body = !Scaled ? Vector3.one * Stock : Stock *
                new Vector3(size.ScaleX,scout ? 1 : size.ScaleY,size.ScaleZ);
            StowedTop = size.HeightM;
            // Measured loaded reel crest is 1.100325 m at the original
            // deck height. Only its receiver changes height with the frame.
            WorkingTop = scout ? StowedTop + (cu ? .51f : .40f) : size.Kind==Hull.Worker ?
                Mathf.Max(StowedTop,1.100325f + (Clips.y + .0495f)*(Body.y-Stock)) : StowedTop;
            // The short dimension limits both a cylindrical race and the
            // leg stroke at full turn. FS Guard carries an independent long
            // deck rail, with a travel stop measured from the turn axis.
            Stride = Mathf.Min(Body.x,Body.z);
            // CU-N12 has a compact circular guard on a wide shoulder.
            // Keep the race on both clips and size the exposed tube from
            // chassis length, independently of the rim and the deck height.
            float radial = guard && cu ? .69f*Body.x : Stride;
            GuardReach = guard && cu ? .44f*size.DepthM : 0;
            Head = new Vector3(radial,Body.y,radial);
            if (guard && !cu)
                Head = new Vector3(Body.x,Body.y,Mathf.Min(Body.z,.90f/1.172f));
            // CU Guard's two returns add 160 mm per side beyond the walking
            // frame. The original deployed screens span 1.17619 m at stock.
            Support = guard && cu
                ? new Vector3(Stock * (size.WidthM + .32f) / 1.17619f,Body.y,Body.z)
                : Body;
            PlantRadius = !Scaled ? (armoured ? .66f : .55f*Stock)
                : WalkerFactory.PlantRadius(armoured,!cu,Body);
        }

        // The socket is tilted in unscaled author space by WalkerPose.
        // Transform the contact and the normal separately so the mounted
        // rotating assembly has no inherited shear.
        internal Quaternion DeckTilt(float pitch)
        {
            if (Body.y != Body.z) pitch = Mathf.Atan2(Body.y*Mathf.Sin(pitch),Body.z*Mathf.Cos(pitch));
            return Quaternion.AngleAxis(pitch*Mathf.Rad2Deg,Vector3.right);
        }
    }
}
