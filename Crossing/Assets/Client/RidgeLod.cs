#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Crossing
{
    // The same resource drives Blender, the transfer readers and the player.
    // Relative groups use Unity screen height. Instanced bodies use projected pixels.
    public static class RidgeLod
    {
        [Serializable]
        public sealed class Slice
        {
            public int start, end, total, axle, stop;

            internal void Check(string key)
            {
                if (start<=0 || start>=end || end>total || start%3!=0 || end%3!=0 || total%3!=0 ||
                    (axle!=0 || stop!=0) && (axle%3!=0 || stop%3!=0 || axle<start || axle>=stop || stop>end))
                    throw new InvalidDataException("Invalid moving triangle range "+key);
            }
        }

        [Serializable]
        public sealed class Profile
        {
            public string id = "", units = "";
            public float[] thresholds = Array.Empty<float>(), rise = Array.Empty<float>(), fall = Array.Empty<float>();
            public int[] motion = Array.Empty<int>();
            public int shadow = 0, reflection = 0;

            public int Count => thresholds.Length;
            public bool Pixels => units == "pixels";
            public int Floor(bool caster, bool mirror) => Math.Max(caster ? shadow : 0, mirror ? reflection : 0);

            // Count is the culling sentinel. Callers keep history per lens and per subject.
            public int Select(float size, int previous = -1, bool caster = false, bool mirror = false)
            {
                if (!float.IsFinite(size) || size<0 || previous < -1 || previous>Count)
                    throw new ArgumentOutOfRangeException(nameof(size));
                for (int i=Floor(caster,mirror); i<Count; i++)
                    if (size>=Boundary(i,previous)) return i;
                return Count;
            }

            public float Boundary(int i, int previous) =>
                (previous<0 ? thresholds : previous>i ? rise : fall)[i];

            internal void Check(int maximum)
            {
                if (string.IsNullOrWhiteSpace(id) || !Pixels && units!="relative" ||
                    Count<1 || Count>maximum || rise.Length!=Count || fall.Length!=Count ||
                    motion.Length!=Count || shadow<0 || shadow>=Count || reflection<0 || reflection>=Count)
                    throw new InvalidDataException("Invalid LOD profile "+id);
                foreach (var list in new[] { thresholds, rise, fall })
                {
                    float prior = float.PositiveInfinity;
                    foreach (float v in list)
                    {
                        if (!float.IsFinite(v) || v<0 || v>=prior || !Pixels && v>1)
                            throw new InvalidDataException("Unordered LOD profile "+id);
                        prior=v;
                    }
                    if (Pixels && prior!=0) throw new InvalidDataException("Body must stay visible "+id);
                }
                for (int i=0; i<Count; i++)
                    if (fall[i]>thresholds[i] || rise[i]<thresholds[i] || motion[i]<0 || motion[i]>2)
                        throw new InvalidDataException("Invalid motion or hysteresis "+id);
            }
        }

        [Serializable]
        private sealed class Kit
        {
            public string name = "", profile = "";
            public Slice[]? parts = null;
        }

        [Serializable]
        private sealed class Document
        {
            public int version = 0, maximum = 0;
            public Profile[] profiles = Array.Empty<Profile>();
            public Kit[] kits = Array.Empty<Kit>();
        }

        public sealed class Catalogue
        {
            private readonly Dictionary<string,Profile> choices = new(StringComparer.Ordinal);
            private readonly Dictionary<string,Slice[]> moving = new(StringComparer.Ordinal);
            public int Maximum { get; }
            public IEnumerable<string> Names => choices.Keys;
            public Profile For(string name) => choices.TryGetValue(name,out var p)
                ? p : throw new InvalidDataException("Missing LOD policy for "+name);
            public Slice Part(string name,int level) => moving[name][level];

            public Catalogue(string json)
            {
                var data = JsonUtility.FromJson<Document>(json);
                if (data==null || data.version!=1 || data.maximum<1 || data.maximum>8 || data.kits.Length==0)
                    throw new InvalidDataException("Invalid RidgeLod resource");
                Maximum=data.maximum;
                var profiles=new Dictionary<string,Profile>(StringComparer.Ordinal);
                foreach (var p in data.profiles)
                {
                    p.Check(Maximum);
                    profiles.Add(p.id,p);
                }
                foreach (var kit in data.kits)
                {
                    var p=profiles[kit.profile];
                    if (string.IsNullOrWhiteSpace(kit.name)) throw new InvalidDataException("Missing LOD name");
                    choices.Add(kit.name,p);
                    if (kit.parts is { Length: >0 })
                    {
                        if (kit.parts.Length!=p.Count) throw new InvalidDataException("Missing moving range "+kit.name);
                        foreach (var part in kit.parts) part.Check(kit.name);
                        moving.Add(kit.name,kit.parts);
                    }
                }
            }
        }

        private static Catalogue? current;
        public static Catalogue Current => current ??= new Catalogue(Resources.Load<TextAsset>("RidgeLod").text);
        public static int Maximum => Current.Maximum;
        public static Profile For(string name) => Current.For(name);
        public static int Count(string name) => For(name).Count;
        public static Slice Part(string name,int level) => Current.Part(name,level);
    }
}
