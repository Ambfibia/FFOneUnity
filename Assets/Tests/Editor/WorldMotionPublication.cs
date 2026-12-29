using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Tests
{
    public static class WorldMotionPublication
    {
        internal static Vector3 Vector(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return Vector3.zero;
            return token is JArray ? new Vector3((float)token[0], (float)token[1], (float)token[2])
                : new Vector3((float?)token["x"] ?? 0, (float?)token["y"] ?? 0, (float?)token["z"] ?? 0);
        }
        internal static Vector3 NativeVector(JToken token) { var value = Vector(token); value.x = -value.x; return value; }
        internal static Quaternion NativeRotation(JToken token)
        {
            var q = new Quaternion((float)token[0], -(float)token[1], -(float)token[2], (float)token[3]);
            return q.x*q.x + q.y*q.y + q.z*q.z + q.w*q.w > .00000001f ? q.normalized : Quaternion.identity;
        }
        internal static void SetMatrix(Transform target, Matrix4x4 matrix)
        {
            Vector3 x = matrix.GetColumn(0), y = matrix.GetColumn(1), z = matrix.GetColumn(2);
            Vector3 scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            if (matrix.determinant < 0) scale.x = -scale.x;
            target.localPosition = matrix.GetColumn(3); target.localScale = scale;
            target.localRotation = z.sqrMagnitude > .000000001f && y.sqrMagnitude > .000000001f ? Quaternion.LookRotation(z, y) : Quaternion.identity;
        }

        static AnimationClip NewClip() => new AnimationClip { legacy = true, wrapMode = WrapMode.ClampForever, frameRate = 60 };
        public static AnimationClip CompilePlatform(JToken source, Vector3[] path)
        {
            var clip = NewClip(); int mode = (int?)source["moveType"] ?? 0;
            var delta = Vector(source["to"]) - Vector(source["from"]); float spin = (float?)source["spinVelocity"] ?? 0;
            bool followsPath = mode >= 8; float duration = followsPath ? 1 : 2;
            var times = new SortedSet<float> { 0, duration };
            // Dense Hermite samples preserve analytic sinusoidal travel to sub-millimetre
            // precision even for the largest source platform. Path corners stay exact.
            if (followsPath) { for (int i = 0; i < path.Length; i++) times.Add((float)i / Math.Max(1,path.Length-1)); }
            else { for (int i = 0; i <= 512; i++) times.Add(i/256f); times.Add(.99999994f); }
            var values = new List<(float Time, Vector3 Point, float Degrees)>();
            foreach (float phase in times)
            {
                bool returning = !followsPath && phase >= 1; float t = returning ? 2-phase : phase;
                float eased = Mathf.Clamp01(t - Mathf.Sin(t*Mathf.PI*2)*.15f), angle = phase*Mathf.PI + Mathf.PI/2, radius = delta.magnitude*.5f;
                Vector3 point = Vector3.zero;
                switch (mode)
                {
                    case 0: case 6: case 7: point = delta*eased; break;
                    case 1: point = delta*.5f + new Vector3(0,Mathf.Sin(angle),Mathf.Cos(angle))*radius; break;
                    case 2: point = delta*.5f + new Vector3(-Mathf.Sin(angle),Mathf.Cos(angle),0)*radius; break;
                    case 3: point = delta*.5f + new Vector3(-Mathf.Sin(angle),0,Mathf.Cos(angle))*radius; break;
                    case 8: case 9: case 10:
                        if (path.Length >= 2) { float p = t*(path.Length-1); int i = Mathf.Min((int)p,path.Length-2); point = Vector3.Lerp(path[i],path[i+1],p-i); } break;
                }
                values.Add((phase, point, (followsPath ? t*360 : (returning ? -1 : 1)*eased*180)*spin));
            }
            for (int axis = 0; axis < 4; axis++)
            {
                var keys = new Keyframe[values.Count];
                for (int i = 0; i < keys.Length; i++)
                {
                    float Value(int k) => axis < 3 ? values[k].Point[axis] : values[k].Degrees;
                    float incoming = i == 0 ? 0 : (Value(i)-Value(i-1))/(values[i].Time-values[i-1].Time);
                    float outgoing = i == keys.Length-1 ? 0 : (Value(i+1)-Value(i))/(values[i+1].Time-values[i].Time);
                    if (!followsPath)
                    {
                        float Derivative(bool incomingSide)
                        {
                            float phase = values[i].Time;
                            bool returning = phase > 1 || phase == 1 && !incomingSide;
                            float t = returning ? 2-phase : phase;
                            float eased = (1-.3f*Mathf.PI*Mathf.Cos(t*Mathf.PI*2))*(returning?-1:1);
                            if (axis == 3) return (returning?-1:1)*eased*180*spin;
                            if (mode is 0 or 6 or 7) return delta[axis]*eased;
                            float angle = phase*Mathf.PI+Mathf.PI/2, r = delta.magnitude*.5f*Mathf.PI;
                            var tangent = mode == 1 ? new Vector3(0,Mathf.Cos(angle),-Mathf.Sin(angle))*r
                                : mode == 2 ? new Vector3(-Mathf.Cos(angle),-Mathf.Sin(angle),0)*r
                                : mode == 3 ? new Vector3(-Mathf.Cos(angle),0,-Mathf.Sin(angle))*r : Vector3.zero;
                            return tangent[axis];
                        }
                        incoming = Derivative(true); outgoing = Derivative(false);
                        // The last representable phase before the source spin jump
                        // must not interpolate through that jump over a normal frame.
                        if (axis == 3 && values[i].Time == .99999994f) outgoing = float.PositiveInfinity;
                    }
                    keys[i] = new Keyframe(values[i].Time, Value(i), incoming, outgoing);
                }
                if (axis < 3) clip.SetCurve("",typeof(Transform),"localPosition."+"xyz"[axis],new AnimationCurve(keys));
                else if (mode is 4 or 6 or 9 or 5 or 7 or 10) clip.SetCurve("",typeof(Transform),"localEulerAnglesRaw."+(mode is 4 or 6 or 9 ? "x" : "z"),new AnimationCurve(keys));
            }
            return clip;
        }
    }
}
