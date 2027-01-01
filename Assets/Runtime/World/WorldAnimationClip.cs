using System;
using UnityEngine;
#if UNITY_EDITOR
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
#endif

namespace FFOne.World
{
    [CreateAssetMenu(menuName = "FFOne/World/Animation Clip")]
    public sealed class WorldAnimationClip : ScriptableObject
    {
        [Serializable]
        public sealed class TransformChannel
        {
            public int Target;
            public string Property;
            public AnimationClip Clip;
            public float First, Last;
            public int Pre = 1, Post = 1;
        }

        [Serializable]
        public sealed class MaterialCurve
        {
            public int Target;
            public string Attribute;
            public Scalar Curve;
        }

        [Serializable]
        public sealed class Scalar
        {
            public float[] Times, Values, In, Out;
            public int Pre = 1, Post = 1;
            internal float Evaluate(float elapsed, float clipTime, bool material)
            {
                float time = Pre == 2 || Post == 2 ? elapsed : clipTime;
                int last = Times.Length - 1;
                float period = Times[last] - Times[0];
                if (period > .00000001f && (material && (Pre == 2 || Post == 2) || time > Times[last] && Post == 2 || time < Times[0] && Pre == 2))
                    time = Times[0] + Mathf.Repeat(time - Times[0], period);
                if (last == 0 || time <= Times[0]) return Values[0];
                if (time >= Times[last]) return Values[last];
                int lo = 0, hi = last;
                while (hi - lo > 1) { int mid = (lo + hi) / 2; if (Times[mid] <= time) lo = mid; else hi = mid; }
                float span = Times[hi] - Times[lo]; if (span <= .00000001f) return Values[hi];
                float outgoing = Out[lo], incoming = In[hi];
                if (float.IsInfinity(outgoing) || float.IsInfinity(incoming)) return Values[lo];
                float u = (time - Times[lo]) / span, u2 = u*u, u3 = u2*u;
                return (2*u3-3*u2+1)*Values[lo] + (u3-2*u2+u)*span*outgoing
                    + (-2*u3+3*u2)*Values[hi] + (u3-u2)*span*incoming;
            }
        }

#if UNITY_EDITOR
        [HideInInspector] public string SourceId;

        internal static Scalar CompileScalar(JToken definition, int axis)
        {
            var times = definition["times"] as JArray;
            var values = definition["values"] as JArray;
            if (times == null || values == null || times.Count == 0 || times.Count != values.Count)
                throw new InvalidDataException("Empty or inconsistent animation keys");
            float Read(JToken t, int i) => (float)(axis < 0 ? t[i] : t[i][axis]);
            var result = new Scalar
            {
                Times = times.Select(t => (float)t).ToArray(),
                Values = Enumerable.Range(0, times.Count).Select(i => Read(values, i)).ToArray(),
                In = new float[times.Count],
                Out = new float[times.Count],
                Pre = (int?)definition["preInfinity"] ?? 1,
                Post = (int?)definition["postInfinity"] ?? 1
            };
            for (int i = 0; i < times.Count; i++)
            {
                if (definition["inTangents"] is JArray incoming && i < incoming.Count) result.In[i] = Read(incoming, i);
                if (definition["outTangents"] is JArray outgoing && i < outgoing.Count) result.Out[i] = Read(outgoing, i);
            }
            return result;
        }
#endif
        public string ClipName;
        [Min(0)] public float PlaybackSpeed = 1;
        public float Duration;
        public bool Looped, ClosedMotion;
        public string[] TargetPaths = Array.Empty<string>();
        public TransformChannel[] Channels = Array.Empty<TransformChannel>();
        public MaterialCurve[] Materials = Array.Empty<MaterialCurve>();
    }
}
