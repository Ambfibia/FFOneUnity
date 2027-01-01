using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class SpeedEffects
    {
        Vector3[] curve = Array.Empty<Vector3>();

        internal void Configure(JToken options)
        {
            if (options?["movement"]?["speed_curve"] is not JArray rows)
            {
                curve = Array.Empty<Vector3>();
                return;
            }

            bool blur = (bool?)options["graphics"]?["speed_effect"] ?? true;
            curve = new Vector3[rows.Count];
            for (int i = 0; i < curve.Length; i++)
            {
                var row = rows[i];
                curve[i] = new Vector3((float)row["speed"], (float)row["fov"], blur ? (float)row["blur"] * .01f : 0);
            }
        }

        // The speedometer and the curve editor use the same horizontal server units.
        internal static float SpeedClass(Vector3 velocity) => new Vector2(velocity.x, velocity.z).magnitude * 100f;

        // Speed classes are cm/s. At rest the camera always has the original field of view.
        internal (float fov, float blur) Evaluate(float speed, float original)
        {
            Vector3 point = Vector3.zero;
            foreach (var next in curve)
            {
                if (speed < next.x)
                {
                    point = Vector3.Lerp(point, next, Mathf.InverseLerp(point.x, next.x, speed));
                    break;
                }
                point = next;
            }
            return (Mathf.Clamp(original + point.y, 1, 179), point.z);
        }
    }
}
