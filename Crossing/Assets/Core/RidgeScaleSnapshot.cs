#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace Crossing
{
    // Axes are always local millimetres in width, depth, height order.
    // An omitted axis retains its current value, including a native fit.
    public readonly struct RidgeScaleEdit
    {
        public readonly string Key;
        public readonly int? Width, Depth, Height;
        public readonly int? SocketY;

        public RidgeScaleEdit(string key, int? width = null, int? depth = null, int? height = null,
            int? socketY = null)
        {
            if (string.IsNullOrWhiteSpace(key) || (width == null && depth == null && height == null && socketY == null) ||
                width <= 0 || depth <= 0 || height <= 0 ||
                width == int.MaxValue || depth == int.MaxValue || height == int.MaxValue)
                throw new ArgumentException("A scale edit needs a key and positive millimetres.");
            Key = key; Width = width; Depth = depth; Height = height;
            SocketY = socketY;
        }
    }

    // Keep anchors, pivots and fitted dimensions distinct. A null equipment
    // dimension follows the original production formula. Native axes and
    // fitted sockets remain the responsibility of the actual presentation.
    public enum RidgeFitPolicy : byte { Battery, Entrance }

    public readonly struct RidgeScaleFit
    {
        public readonly string Key, Anchor, Pivot;
        public readonly RidgeFitPolicy Policy;
        public readonly int? Width, Depth, Height;
        // Signed local millimetres from the normal mounting point, in the
        // original parent frame. This never moves the legal firing origin.
        public readonly int SocketY;

        public RidgeScaleFit(string key, string anchor, string pivot, RidgeFitPolicy policy,
            int? width, int? depth, int? height, int socketY = 0)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(anchor) ||
                string.IsNullOrWhiteSpace(pivot) || width <= 0 || depth <= 0 || height <= 0 ||
                width == int.MaxValue || depth == int.MaxValue || height == int.MaxValue)
                throw new ArgumentException("Invalid fitted attachment.");
            Key = key; Anchor = anchor; Pivot = pivot; Policy = policy;
            Width = width; Depth = depth; Height = height;
            SocketY = socketY;
        }

        internal void Validate(RidgeSize design)
        {
            bool valid = Policy switch
            {
                RidgeFitPolicy.Battery => design.Kind is Hull.Base or Hull.Tower &&
                    Key == design.Key + "/gun" && Anchor == "Elevation" && Pivot == "Muzzle",
                // The posts remain on their original radius and the header
                // stays below the native roof. There is no entrance depth fit.
                RidgeFitPolicy.Entrance => design.Key == "Lift-public" && Key == "Lift-public/entrance" &&
                    Anchor == "PublicLift" && Pivot == "PublicDeck" && Depth == null &&
                    Width.HasValue && Width < 2015 && Height.HasValue && Height < design.SourceHeight - 303,
                _ => false
            };
            if (!valid) throw new ArgumentException("Unsupported attachment or fit " + Key);
            if (SocketY != 0 && (design.Kind != Hull.Tower || Math.Abs((long)SocketY) >= design.SourceHeight))
                throw new ArgumentException("Socket offset must stay inside the native tower envelope.");
        }

        internal RidgeScaleFit With(RidgeScaleEdit edit) => new(Key,Anchor,Pivot,Policy,
            edit.Width ?? Width,edit.Depth ?? Depth,edit.Height ?? Height,edit.SocketY ?? SocketY);
    }

    // No static candidate, no per-frame re-resolution, no externally mutable
    // collections. A branch can retain its parent safely for an exact rollback.
    public sealed class RidgeScaleSnapshot
    {
        private readonly Dictionary<string,RidgeSize> names = new(StringComparer.Ordinal);
        private readonly Dictionary<string,RidgeScaleFit> components = new(StringComparer.Ordinal);
        private readonly RidgeSize[,] roles = new RidgeSize[(int)Side.FarShore+1,(int)Hull.Mover+1];
        private readonly int[] sweeps = new int[(int)Hull.Mover+1];
        private readonly Lazy<(int[][] Table,int All,int Land)> gaps;
        private readonly Lazy<int> laneWidth;
        // Conservative centre-query bound. Sites use their sweep and
        // mobile units use either clearance or the convoy turning radius.
        internal int MaximumBodyExtent { get; } = RidgeLayout.Clearance;
        // A foundation query must also find centres just outside the body
        // sweep whose movement clearance would be lost on installation.
        private const int WallMargin=100; // mm beyond a standard mobile sweep
        internal int MaximumFoundationExtent => MaximumBodyExtent+WallMargin;
        private readonly Lazy<Clearance[]> clearance;
        public IReadOnlyList<RidgeSize> All { get; }
        public IReadOnlyList<RidgeScaleFit> Fits { get; }
        public RidgeCapacityProfile Profile { get; }
        public RidgeMarine Marine { get; }
        internal readonly RidgeMountGeometry PatrolCU, PatrolFS;
        private readonly RidgeFlightPlate guardCU,guardFS,bracedCU,bracedFS,dockCU,dockFS,racksCU,racksFS;

        internal RidgeFlightPlate? FlightPlate(Side side,Hull kind,bool building,bool braced=false) => kind switch
        {
            Hull.Patrol when braced => side==Side.FarShore ? bracedFS : bracedCU,
            Hull.Patrol => side==Side.FarShore ? guardFS : guardCU,
            Hull.Dock => DockPlate(side,building),
            _ => null
        };

        internal RidgeFlightPlate DockPlate(Side side,bool building) => side==Side.FarShore
            ? (building ? racksFS : dockFS) : (building ? racksCU : dockCU);
        public string PhysicalRevision { get; }
        public string PresentationRevision { get; }

        internal RidgeScaleSnapshot(RidgeSize[] designs, RidgeScaleFit[] fits, RidgeCapacityProfile profile)
        {
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            All = Array.AsReadOnly((RidgeSize[])designs.Clone());
            Fits = Array.AsReadOnly((RidgeScaleFit[])fits.Clone());
            var turning = new int[sweeps.Length];
            int radius=0, beam=0, length=0;
            foreach (var size in All)
            {
                if (size.Width <= 0) throw new ArgumentException("Empty design.");
                names.Add(size.Key,size);
                int sweep = RidgeScale.Sweep(size);
                // Reserve arithmetic room for two opposing swept bodies.
                if (sweep > (int.MaxValue - 2 * RidgeSite.Access) / 2)
                    throw new ArgumentOutOfRangeException(nameof(designs), "Swept clearance overflows.");
                if (size.Kind is Hull hull && size.Faction is Side side)
                {
                    if (side > Side.FarShore || hull > Hull.Mover)
                        throw new ArgumentException("Unknown role " + size.Key);
                    ref var entry = ref roles[(int)side,(int)hull];
                    if (entry.Width != 0) throw new ArgumentException("Duplicate role " + size.Key);
                    entry = size;
                    sweeps[(int)hull] = Math.Max(sweeps[(int)hull],sweep);
                    if (RidgeStats.Marine(hull))
                    {
                        radius = Math.Max(radius,Sweep(hull));
                        beam = Math.Max(beam,size.HalfX);
                        length = Math.Max(length,size.HalfY);
                    }
                    if (hull >= Hull.Hall)
                        turning[(int)hull] = RidgeConvoy.TurningRadius(size.Width,size.Depth);
                }
            }
            PatrolCU = new RidgeMountGeometry(roles[(int)Side.Custodians,(int)Hull.Patrol]);
            PatrolFS = new RidgeMountGeometry(roles[(int)Side.FarShore,(int)Hull.Patrol]);
            guardCU = new RidgeFlightPlate(For(Side.Custodians,Hull.Patrol));
            guardFS = new RidgeFlightPlate(For(Side.FarShore,Hull.Patrol));
            bracedCU = new RidgeFlightPlate(For(Side.Custodians,Hull.Patrol),deployed:true);
            bracedFS = new RidgeFlightPlate(For(Side.FarShore,Hull.Patrol),deployed:true);
            dockCU = new RidgeFlightPlate(For(Side.Custodians,Hull.Dock));
            dockFS = new RidgeFlightPlate(For(Side.FarShore,Hull.Dock));
            racksCU = new RidgeFlightPlate(For(Side.Custodians,Hull.Dock),true);
            racksFS = new RidgeFlightPlate(For(Side.FarShore,Hull.Dock),true);
            Marine = new RidgeMarine(radius,beam,length);
            // The installed design catalogue reads the default scale while
            // initializing. Bind roles only on first use, without forcing
            // the pair table for a single hull. Only the factory retains the
            // raw turns, including those needed for the conservative bound.
            clearance = new Lazy<Clearance[]>(() =>
            {
                var terms = new Clearance[sweeps.Length];
                for (int i=0; i<terms.Length; ++i)
                    terms[i] = new Clearance((Hull)i,turning[i],sweeps[i]);
                return terms;
            });
            gaps = new Lazy<(int[][],int,int)>(BuildGaps);
            laneWidth = new Lazy<int>(() =>
            {
                int width=RidgeFelling.MinWidth;
                for(Hull kind=0;kind<=RidgeDesigns.Last;kind++)
                    if(RidgeConvoy.LandMobile(kind))
                        width=Math.Max(width,RidgeFelling.GroupWidth(this,kind));
                return width;
            });
            for (int k=0; k<sweeps.Length; ++k)
            {
                MaximumBodyExtent = Math.Max(MaximumBodyExtent,Math.Max(sweeps[k],turning[k]));
                if (!RidgeScaleData.Shared((Hull)k)) continue;
                var a = roles[0,k]; var b = roles[1,k];
                if (a.Width == 0 || a.Width != b.Width || a.Depth != b.Depth)
                    throw new ArgumentException("Incompatible shared foundation " + (Hull)k);
            }
            foreach (var part in Fits)
            {
                int separator = part.Key?.IndexOf('/') ?? -1;
                if (separator <= 0 || !names.TryGetValue(part.Key!.Substring(0,separator),out var design))
                    throw new ArgumentException("Missing design parent " + part.Key);
                part.Validate(design);
                components.Add(part.Key,part);
            }
            PhysicalRevision = Identity(false);
            PresentationRevision = Fits.Count == 0 ? PhysicalRevision : Identity(true);
        }

        private string Identity(bool presentation)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write(RidgeScaleData.Version);
            writer.Write(Profile.Identity);
            writer.Write(All.Count);
            foreach (var d in All)
            {
                writer.Write(d.Key);
                writer.Write(d.Faction.HasValue ? (int)d.Faction.Value : -1);
                writer.Write(d.Kind.HasValue ? (int)d.Kind.Value : -1);
                writer.Write(d.SourceWidth); writer.Write(d.SourceDepth); writer.Write(d.SourceHeight);
                writer.Write(d.Width); writer.Write(d.Depth); writer.Write(d.Height);
            }
            if (presentation)
            {
                writer.Write(Fits.Count);
                foreach (var part in Fits)
                {
                    writer.Write(part.Key); writer.Write(part.Anchor); writer.Write(part.Pivot);
                    writer.Write((byte)part.Policy);
                    writer.Write(part.Width ?? 0); writer.Write(part.Depth ?? 0); writer.Write(part.Height ?? 0);
                }
                // A sparse extension preserves every existing zero-offset
                // presentation identity, including when an edit is discarded.
                foreach (var part in Fits)
                    if (part.SocketY != 0) { writer.Write(part.Key); writer.Write(part.SocketY); }
            }
            // Previous maps used fixed coastal distances and one faction's
            // ferry at docks. Invalidate only profiles whose geometry changed.
            var ferry = Site(Hull.Ferry);
            if (Marine.Extra != 0 || Marine.LandingHalf != RidgeCoast.SlipHalf ||
                Marine.HalfLength != RidgeCoast.HullLength/2 || Marine.HalfLength != ferry.HalfY ||
                Marine.HalfBeam != ferry.HalfX)
            {
                writer.Write("marine/1");
                writer.Write(Marine.HullRadius);
                writer.Write(Marine.HalfBeam);
                writer.Write(Marine.HalfLength);
            }
            return RecordedMatch.Hex(MatchRecording.Fingerprint(bytes.ToArray()));
        }

        public RidgeScaleSnapshot WithProfile(RidgeCapacityProfile profile) =>
            new(Copy(All),Copy(Fits),profile);

        public RidgeScaleSnapshot WithFits(params RidgeScaleFit[] fits) =>
            new(Copy(All),fits,Profile);

        private static T[] Copy<T>(IReadOnlyList<T> items)
        {
            var result = new T[items.Count];
            for (int i=0; i<items.Count; ++i) result[i] = items[i];
            return result;
        }

        public RidgeScaleSnapshot With(params RidgeScaleEdit[] edits)
        {
            if (edits.Length == 0) return this;
            var requested = new Dictionary<string,RidgeScaleEdit>(StringComparer.Ordinal);
            var pads = new Dictionary<Hull,(int? Width,int? Depth)>();
            bool landShape=false;
            foreach (var edit in edits)
            {
                requested.Add(edit.Key,edit);
                if (components.TryGetValue(edit.Key,out var fit))
                {
                    if (edit.SocketY.HasValue && Get(fit.Key.Split('/')[0]).Kind != Hull.Tower)
                        throw new ArgumentException("Only tower mounts accept socket offsets.");
                    continue;
                }
                if (edit.SocketY.HasValue) throw new ArgumentException("A socket edit requires a tower mount.");
                if (!names.TryGetValue(edit.Key,out var design))
                    throw new ArgumentException("Unknown design or attachment " + edit.Key);
                if (!(design.Kind is Hull kind)) continue;
                if ((edit.Width.HasValue || edit.Depth.HasValue) && RidgeConvoy.LandMobile(kind)) landShape=true;
                if (!RidgeScaleData.Shared(kind)) continue;
                pads.TryGetValue(kind,out var pad);
                if ((pad.Width.HasValue && edit.Width.HasValue && pad.Width != edit.Width) ||
                    (pad.Depth.HasValue && edit.Depth.HasValue && pad.Depth != edit.Depth))
                    throw new ArgumentException("Conflicting shared foundation " + kind);
                pads[kind] = (edit.Width ?? pad.Width,edit.Depth ?? pad.Depth);
            }
            var designs = Copy(All);
            for (int i=0; i<designs.Length; ++i)
            {
                var d = designs[i];
                requested.TryGetValue(d.Key,out var edit);
                int? w = edit.Width, depth = edit.Depth;
                if (d.Kind is Hull kind && pads.TryGetValue(kind,out var pad))
                { w = pad.Width; depth = pad.Depth; }
                designs[i] = d.Resized(w ?? d.Width,depth ?? d.Depth,edit.Height ?? d.Height);
            }
            var fits = Copy(Fits);
            for (int i=0; i<fits.Length; ++i)
                if (requested.TryGetValue(fits[i].Key,out var edit))
                    fits[i] = fits[i].With(edit);
            var result=new RidgeScaleSnapshot(designs,fits,Profile);
            // Reject an unrepresentable land profile at the editor boundary,
            // before the survey, an order or a held HUD can consume it.
            if(landShape) _=result.MaximumLaneWidth;
            return result;
        }

        public RidgeSize Get(string key) => names[key];
        public RidgeScaleFit Component(string key) => components[key];
        public RidgeSize DryOre(int type) => Get(RidgeLayout.IsRare(type) ? "Dry-Rare" : "Dry-Alloy");
        public RidgeSize WetOre => Get("Wet-Ore");

        public RidgeSize For(Side side,Hull kind)
        {
            var size = roles[(int)side,(int)kind];
            if (size.Width == 0) throw new ArgumentException("Role is unavailable to this faction.");
            return size;
        }

        // Do not disclose hidden faction identity to a routing or traffic
        // reader. The aggregate sweep is never used as a legal hit surface.
        public RidgeSize Site(Hull kind)
        {
            var size = roles[0,(int)kind];
            return size.Width > 0 ? size : roles[1,(int)kind];
        }

        private readonly struct Clearance
        {
            internal readonly int Radius, Wall, Service;
            internal readonly bool Large;

            internal Clearance(Hull kind,int turning,int sweep)
            {
                Large = RidgeConvoy.Large(kind);
                Radius = Large ? turning : RidgeLayout.Clearance;
                Wall = Large || kind == Hull.Lead ? Radius : Math.Max(RidgeLayout.Clearance,sweep+WallMargin);
                Service = Wall + (RidgeSite.Access - RidgeLayout.Clearance);
            }
        }

        public int Sweep(Hull kind) => sweeps[(int)kind];
        // Only Radius accepts unknown hulls as ordinary bodies.
        public int Radius(Hull kind) => kind <= RidgeDesigns.Last ? clearance.Value[(int)kind].Radius : RidgeLayout.Clearance;
        public int Wall(Hull kind) => clearance.Value[(int)kind].Wall;
        public int Service(Hull kind) => clearance.Value[(int)kind].Service;
        public int Gap(Hull a,Hull b) => gaps.Value.Table[(int)a][(int)b];
        // Survey millimetres. A destination grid indexes all hulls, whereas
        // guard stations check only moving land profiles. These bounds live
        // with the immutable pair table for this physical revision.
        internal int MaximumHullGap => gaps.Value.All;
        internal int MaximumLandGap => gaps.Value.Land;
        // Full turning width for a player-drawn cut, in survey millimetres.
        // It may exceed the required width of a specific aligned column.
        public int MaximumLaneWidth => laneWidth.Value;

        private (int[][],int,int) BuildGaps()
        {
            var terms=clearance.Value;
            var table=new int[terms.Length][];
            int all=0,land=0;
            for(int i=0;i<table.Length;i++)
            {
                table[i]=new int[table.Length];
                for(int j=0;j<=i;j++)
                {
                    int distance=ResolveGap((Hull)i,(Hull)j,terms);
                    table[i][j]=table[j][i]=distance;
                    all=Math.Max(all,distance);
                    if(RidgeConvoy.LandMobile((Hull)i) && RidgeConvoy.LandMobile((Hull)j))
                        land=Math.Max(land,distance);
                }
            }
            return (table,all,land);
        }

        private int ResolveGap(Hull a,Hull b,Clearance[] terms)
        {
            if (RidgeStats.Marine(a) && RidgeStats.Marine(b)) return Marine.Separation;
            var left = terms[(int)a];
            var right = terms[(int)b];
            bool large = left.Large || right.Large;
            int minimum = large ? left.Radius+right.Radius : Duel.Gap(a,b,this);
            if (RidgeStats.Marine(a) || RidgeStats.Marine(b)) return minimum;
            if (large) return Math.Max(minimum,left.Wall+right.Wall);
            if (a == Hull.Lead && b == Hull.Lead) return minimum;
            return Math.Max(minimum,Sweep(a)+Sweep(b)+100);
        }
    }
}
