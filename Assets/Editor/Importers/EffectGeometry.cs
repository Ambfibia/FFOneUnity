using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Editor
{
    // Unity's packed legacy mesh and rotation channels. The source and
    // destination are both Unity, so no glTF handedness or UV conversion.
    static class EffectGeometry
    {
        static byte[] Bytes(JToken stream) =>
            Convert.FromBase64String((string)stream["m_Data"]["base64"]);

        static int[] Unpack(JToken stream)
        {
            var bytes = Bytes(stream);
            int bits = (int)stream["m_BitSize"];
            int[] values = new int[(int)stream["m_NumItems"]];
            if (bits < 0 || bits > 31 || (long)bits * values.Length > (long)bytes.Length * 8)
                throw new InvalidDataException("Invalid packed effect channel.");
            int offset = 0;
            for (int i = 0; i < values.Length; i++)
                for (int b = 0; b < bits; b++, offset++)
                    values[i] |= ((bytes[offset >> 3] >> (offset & 7)) & 1) << b;
            return values;
        }

        static float[] Floats(JToken stream)
        {
            var values = Unpack(stream);
            float step = (float)stream["m_Range"] / Math.Max(1, (1L << (int)stream["m_BitSize"]) - 1);
            float start = (float)stream["m_Start"];
            return values.Select(n => n * step + start).ToArray();
        }

        public static Mesh Mesh(JToken source)
        {
            // The later client also serializes uncompressed 16-bit strips.
            if (source["m_Vertices"].HasValues)
            {
                var buffer = Convert.FromBase64String((string)source["m_IndexBuffer"]["base64"]);
                if ((int)source["m_Use16BitIndices"] == 0 || buffer.Length % 2 != 0)
                    throw new InvalidDataException("Unexpected effect index width.");
                var raw = new int[buffer.Length / 2];
                for (int i = 0; i < raw.Length; i++)
                    raw[i] = BitConverter.ToUInt16(buffer, 2 * i);
                Vector3 Point(JToken v) => new((float)v["x"], (float)v["y"], (float)v["z"]);
                return CreateMesh(source, source["m_Vertices"].Select(Point).ToArray(),
                    source["m_Normals"].Select(Point).ToArray(),
                    source["m_UV"].Select(v => new Vector2((float)v["x"], (float)v["y"])).ToArray(), raw);
            }
            var packed = source["m_CompressedMesh"];
            var vertices = Floats(packed["m_Vertices"]);
            var normals = Floats(packed["m_Normals"]);
            var signs = Unpack(packed["m_NormalSigns"]);
            var uv = Floats(packed["m_UV"]);
            int count = vertices.Length / 3;
            if (count == 0 || vertices.Length != count * 3 || normals.Length != count * 2 ||
                signs.Length != count || uv.Length != 0 && uv.Length != count * 2)
                throw new InvalidDataException("Unexpected effect vertex layout.");
            var positions = new Vector3[count];
            var directions = new Vector3[count];
            var coords = new Vector2[uv.Length / 2];
            for (int i = 0; i < count; i++)
            {
                positions[i] = new Vector3(vertices[3 * i], vertices[3 * i + 1], vertices[3 * i + 2]);
                float x = normals[2 * i], y = normals[2 * i + 1];
                float z = Mathf.Sqrt(Mathf.Max(0, 1 - x * x - y * y));
                directions[i] = new Vector3(x, y, signs[i] == 0 ? -z : z).normalized;
                if (coords.Length != 0) coords[i] = new Vector2(uv[2 * i], uv[2 * i + 1]);
            }

            return CreateMesh(source, positions, directions, coords, Unpack(packed["m_Triangles"]));
        }

        static Mesh CreateMesh(JToken source, Vector3[] positions, Vector3[] directions, Vector2[] coords, int[] indices)
        {
            int count = positions.Length;
            if (directions.Length != count || coords.Length != 0 && coords.Length != count)
                throw new InvalidDataException("Unexpected effect vertex channels.");
            var submesh = source["m_SubMeshes"].Single();
            if ((int)submesh["firstByte"] != 0 || (int)submesh["indexCount"] != indices.Length ||
                indices.Any(v => v >= count))
                throw new InvalidDataException("Unexpected effect index layout.");
            if ((int)submesh["isTriStrip"] != 0)
            {
                var faces = new List<int>();
                for (int i = 2; i < indices.Length; i++)
                {
                    int a = indices[i - 2], b = indices[i - 1], c = indices[i];
                    if (a == b || b == c || c == a) continue;
                    faces.Add(i % 2 == 0 ? a : c);
                    faces.Add(b);
                    faces.Add(i % 2 == 0 ? c : a);
                }
                indices = faces.ToArray();
            }
            if (indices.Length == 0 || indices.Length % 3 != 0)
                throw new InvalidDataException("Empty or incomplete effect triangles.");
            var colors = source["m_Colors"];
            if (colors.HasValues && colors.Count() != count)
                throw new InvalidDataException("Unexpected effect vertex colors.");
            var mesh = new Mesh();
            try
            {
                mesh.name = (string)source["m_Name"];
                mesh.vertices = positions;
                mesh.normals = directions;
                mesh.uv = coords;
                mesh.triangles = indices;
                // ColorMaterial AmbientAndDiffuse reads this packed Color32 channel.
                if (colors.HasValues)
                    mesh.colors32 = colors.Select(c =>
                    {
                        uint rgba = (uint)c["rgba"];
                        return new Color32((byte)rgba, (byte)(rgba >> 8), (byte)(rgba >> 16), (byte)(rgba >> 24));
                    }).ToArray();
                return mesh;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(mesh);
                throw;
            }
        }

        // PackedQuatVector omits the largest component. The following
        // component uses nine bits, the other two use ten bits each.
        static Quaternion Rotation(uint word)
        {
            int omitted = (int)(word & 3);
            var value = new Quaternion();
            float squared = 0;
            int shift = 3;
            for (int axis = 0; axis < 4; axis++)
            {
                if (axis == omitted) continue;
                int bits = axis == (omitted + 1) % 4 ? 9 : 10;
                uint mask = (1u << bits) - 1;
                float component = ((word >> shift) & mask) * (2f / mask) - 1;
                shift += bits;
                value[axis] = component;
                squared += component * component;
            }
            value[omitted] = ((word & 4) == 0 ? 1 : -1) * Mathf.Sqrt(Mathf.Max(0, 1 - squared));
            return value.normalized;
        }

        public static AnimationClip Animation(JToken data)
        {
            if (!data["m_CompressedRotationCurves"].Any() && !data["m_RotationCurves"].Any() && !data["m_PositionCurves"].Any() &&
                !data["m_ScaleCurves"].Any()) return null; // Material-only keys live on the effect prefab.
            var clip = new AnimationClip();
            try
            {
                clip.legacy = true;
                clip.name = (string)data["m_Name"];
                clip.frameRate = (float)data["m_SampleRate"];
                clip.wrapMode = WrapMode.Loop;
                BindCurves(clip, data);
                return clip;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(clip);
                throw;
            }
        }

        static void BindCurves(AnimationClip clip, JToken data)
        {
            BindVector(clip, data["m_PositionCurves"], "localPosition.");
            BindVector(clip, data["m_ScaleCurves"], "localScale.");
            BindVector(clip, data["m_RotationCurves"], "localRotation.", "xyzw");
            foreach (var channel in data["m_CompressedRotationCurves"])
            {
                var times = Unpack(channel["m_Times"]);
                var slopes = Floats(channel["m_Slopes"]);
                byte[] values = Bytes(channel["m_Values"]);
                if (values.Length != 4 * times.Length || slopes.Length != values.Length)
                    throw new InvalidDataException("Malformed effect rotation curve.");
                var curves = Enumerable.Range(0, 4).Select(_ => new AnimationCurve()).ToArray();
                int centiseconds = 0;
                for (int i = 0; i < times.Length; i++)
                {
                    centiseconds += times[i];
                    Quaternion q = Rotation(BitConverter.ToUInt32(values, 4 * i));
                    for (int axis = 0; axis < 4; axis++)
                    {
                        float tangent = slopes[4 * i + axis];
                        curves[axis].AddKey(new Keyframe(centiseconds * .01f, q[axis], tangent, tangent));
                    }
                }
                for (int axis = 0; axis < 4; axis++)
                    clip.SetCurve((string)channel["m_Path"], typeof(Transform), "localRotation." + "xyzw"[axis], curves[axis]);
            }
            clip.EnsureQuaternionContinuity();
        }

        static void BindVector(AnimationClip clip, JToken channels, string property, string axes = "xyz")
        {
            foreach (var channel in channels)
                foreach (string axis in axes.Select(c => c.ToString()))
                {
                    var keys = channel["curve"]["m_Curve"].Select(k => new Keyframe(
                        (float)k["time"], (float)k["value"][axis], (float)k["inSlope"][axis], (float)k["outSlope"][axis]));
                    clip.SetCurve((string)channel["path"], typeof(Transform), property + axis, new AnimationCurve(keys.ToArray()));
                }
        }
    }
}
