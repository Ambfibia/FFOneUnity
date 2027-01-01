using System.Collections.Generic;
using FFOne.Content;
using FFOne.UI;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    [DisallowMultipleComponent, RequireComponent(typeof(WorldStreamer))]
    public sealed class WorldCliffWind : MonoBehaviour
    {
        [SerializeField] internal Material ribbon;
        [SerializeField] internal AudioClip wind;
        [SerializeField, Range(0, 1)] float volume = .18f;
        [SerializeField, Range(500, 22000)] float cutoff = 1600;
        internal RetrobutionAudioController Audio { get; set; }

        // The coastal sea is around -100 m. Inland pools reach -70 m and
        // should stay calm even when the player looks down from a rooftop.
        const float HighestSeaLevel = -90, MinimumDrop = 16;
        const float Heading = 47.5f, Spread = 22.5f;
        const float Spacing = 12, Radius = 52, SampleStep = 4;
        const int Segments = 28;
        readonly WorldCastBuffer hits = new();
        readonly List<Gust> gusts = new();
        readonly WorldWind windField = new();
        float overrideUntil;
        int overrideStrength;

        internal void OverrideWind(int strength)
        {
            overrideStrength = strength;
            overrideUntil = Time.realtimeSinceStartup + 60;
        }
        bool usingWeather;
        float ribbonFade;
        readonly List<Vector3> vertices = new();
        readonly List<Color32> colors = new();
        readonly List<int> triangles = new();
        WorldStreamer stream;
        Camera view;
        WorldCameraProjection projection;
        MeshRenderer ribbons;
        Mesh mesh;
        AudioSource source;
        Vector3 sampled;
        int version = -1;
        float exposure;

        void Awake()
        {
            stream = GetComponent<WorldStreamer>();
            var root = new GameObject("Cliff wind");
            root.transform.SetParent(transform, false);
            mesh = new Mesh { name = "Wind ribbons" };
            mesh.MarkDynamic();
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            ribbons = root.AddComponent<MeshRenderer>();
            ribbons.shadowCastingMode = ShadowCastingMode.Off;
            ribbons.receiveShadows = false;
            ribbons.sharedMaterial = ribbon;
            ribbons.enabled = false;

            source = GameAudio.AddCenteredSource(root, AudioBus.Ambience);
            source.clip = wind;
            source.loop = true;
            source.volume = 0;
            root.AddComponent<AudioLowPassFilter>().cutoffFrequency = cutoff;
        }

        void LateUpdate()
        {
            var anchor = stream.Anchor;
            if (view != stream.View)
            {
                view = stream.View;
                projection = view ? view.GetComponent<WorldCameraProjection>() : null;
            }
            bool weather = Time.realtimeSinceStartup < overrideUntil ||
                stream.WindEnabled && !(projection && projection.IsCave(anchor));
            if (usingWeather != weather) Clear();
            if (!stream.isActiveAndEnabled || !stream.View || stream.Tutorial || !string.IsNullOrEmpty(stream.LastError) ||
                !weather && RetrobutionMapLayout.Zone(stream.MapNumber, anchor) != RetrobutionMapLayout.Future)
            {
                if (version != -1 || usingWeather) Clear();
                return;
            }

            if (weather)
            {
                usingWeather = true;
                DrawWeather(anchor, stream.View.transform.position);
                return;
            }

            if (version != stream.PresentedVersion || (sampled - anchor).sqrMagnitude >= SampleStep * SampleStep)
                SampleWater(anchor);

            UpdateGusts(anchor, stream.View.transform.position);
        }

        void DrawWeather(Vector3 anchor, Vector3 eye)
        {
            int? command = Time.realtimeSinceStartup < overrideUntil ? overrideStrength : null;
            float gain = windField.Advance(WorldSimulationClock.Seconds, Time.deltaTime, wind ? wind.length : 0, command);
            SetVolume(gain);
            ribbonFade = Mathf.MoveTowards(ribbonFade, windField.ShowRibbons ? 1 : 0, Time.deltaTime * 2);
            if (ribbonFade <= 0 || !ribbon || stream.ParticleQuality < 2)
            {
                ribbons.enabled = false;
                return;
            }

            vertices.Clear();
            colors.Clear();
            triangles.Clear();
            float yaw = windField.Heading;
            var rotation = Quaternion.Euler(0, yaw, 0);
            // Stagger the strokes across world-space lanes. Their speed, not
            // the player's motion or the frame rate, advances the wave.
            for (int i = 0; i < 7; i++)
            {
                float seed = Mathf.Repeat(i * .618f, 1);
                var center = anchor + rotation * new Vector3((i - 3) * 1.8f, 1 + 3 * seed, 0);
                DrawGust(new Gust(center, seed, yaw, 4), eye, ribbonFade);
            }
            UploadRibbons();
        }

        void UpdateGusts(Vector3 anchor, Vector3 eye)
        {
            bool draw = stream.ParticleQuality >= 2 && ribbon && gusts.Count > 0;
            float nearest = Radius;
            vertices.Clear();
            colors.Clear();
            triangles.Clear();
            foreach (var gust in gusts)
            {
                var offset = anchor - gust.Center;
                float distance = new Vector2(offset.x, offset.z).magnitude;
                nearest = Mathf.Min(nearest, distance);
                if (!draw || distance >= Radius) continue;
                float fade = Mathf.InverseLerp(Radius, Radius - 16, distance) * Mathf.InverseLerp(3, 10, offset.y);
                DrawGust(gust, eye, fade);
            }
            UploadRibbons();
            UpdateSound(Mathf.InverseLerp(43, 21, nearest));
        }

        void UploadRibbons()
        {
            ribbons.enabled = vertices.Count > 0;
            if (ribbons.enabled)
            {
                mesh.Clear();
                mesh.SetVertices(vertices);
                mesh.SetColors(colors);
                mesh.SetTriangles(triangles, 0);
            }
        }

        void UpdateSound(float target)
        {
            exposure = Mathf.MoveTowards(exposure, target, Time.unscaledDeltaTime * .7f);
            SetVolume(volume * Mathf.SmoothStep(0, 1, exposure));
        }

        void SetVolume(float level)
        {
            float gain = Audio ? Audio.WorldAmbienceGain : 0;
            source.volume = gain * level;
            if (source.volume > 0 && wind)
            {
                if (!source.isPlaying) source.Play();
            }
            else if (source.isPlaying) source.Stop();
        }

        void SampleWater(Vector3 anchor)
        {
            gusts.Clear();
            version = stream.PresentedVersion;
            sampled = anchor;
            int centerX = Mathf.RoundToInt(anchor.x / Spacing);
            int centerZ = Mathf.RoundToInt(anchor.z / Spacing);
            const float reach = Radius + SampleStep;
            int range = Mathf.CeilToInt(reach / Spacing);
            // Stable world-space paths survive camera turns and crossing a streaming seam.
            for (int x = centerX - range; x <= centerX + range; x++)
            for (int z = centerZ - range; z <= centerZ + range; z++)
            {
                float seed = Mathf.Repeat(Mathf.Sin(x * 13.13f + z * 73.37f) * 4375.5f, 1);
                var center = new Vector3(x * Spacing + seed * 6 - 3, anchor.y,
                    z * Spacing + Mathf.Repeat(seed * 19, 1) * 6 - 3);
                if ((center - anchor).sqrMagnitude > reach * reach || !OpenWater(center, out float level)) continue;
                center.y = level + 8 + 18 * Mathf.Repeat(seed * 7, 1);
                if (center.y >= anchor.y - 3) continue;
                var gust = new Gust(center, seed);
                if (OpenWater(gust.Point(0), out float start) && OpenWater(gust.Point(1), out float end) &&
                    center.y > Mathf.Max(start, end) + 3) gusts.Add(gust);
            }
        }

        bool OpenWater(Vector3 point, out float level)
        {
            level = 0;
            // The Future sea includes Fusion Matter. A bridge, bank or roof above
            // either liquid must occlude it, so do not narrow the ray to liquid layers.
            point.y = sampled.y;
            var ray = new Ray(point + Vector3.up * 2, Vector3.down);
            foreach (var hit in hits.Ray(ray, 150, QueryTriggerInteraction.Ignore, sorted: true))
            {
                if (!stream.Owns(hit.collider)) continue;
                level = hit.point.y;
                return level <= HighestSeaLevel && point.y - level >= MinimumDrop && hit.collider is MeshCollider &&
                    hit.collider.gameObject.layer is SurfaceInfection.WaterLayer or SurfaceInfection.FusionMatterLayer;
            }
            return false;
        }

        internal readonly struct Gust
        {
            public readonly Vector3 Center, Side;
            public readonly float Seed;
            readonly Vector3 reach;

            public Gust(Vector3 center, float seed, float heading = Heading, float spread = Spread)
            {
                Center = center;
                Seed = seed;
                float yaw = heading + (2 * seed - 1) * spread;
                var rotation = Quaternion.Euler(0, yaw, 0);
                reach = rotation * Vector3.forward * (7 + 4 * Mathf.Repeat(seed * 13, 1));
                Side = rotation * Vector3.right;
            }

            public Vector3 Point(float t)
            {
                // Bend across the flow and upwards without reversing along the wind.
                float wave = 2 * Mathf.PI * (t + Seed);
                float lift = Mathf.Sin(wave) + (Seed > .65f ? .8f * Mathf.Sin(2 * wave) : 0);
                return Center + reach * (2 * t - 1) + Side * (1.25f * Mathf.Cos(wave)) + Vector3.up * lift;
            }
        }

        void DrawGust(Gust gust, Vector3 eye, float fade)
        {
            float time = usingWeather ? windField.Phase * .42f : WorldSimulationClock.Seconds;
            float phase = Mathf.Repeat(time + 13 * gust.Seed, 3.8f + gust.Seed * 2);
            float head = phase / (2 + gust.Seed);
            if (head >= 1.6f || fade <= 0) return;
            Stroke(gust, eye, head, .6f, .12f, .72f * fade, Vector3.zero);
            Stroke(gust, eye, head - .09f, .35f, .06f, .45f * fade, gust.Side * .42f - Vector3.up * .36f);
        }

        void Stroke(Gust gust, Vector3 eye, float head, float length, float width, float opacity, Vector3 offset)
        {
            float tail = head - length;
            if (head <= 0 || tail >= 1) return;
            float start = Mathf.Max(0, tail), end = Mathf.Min(1, head);
            opacity *= Mathf.Clamp01((end - start) / length);
            var point = gust.Point(start) + offset;
            var previous = point;
            for (int i = 0; i <= Segments; i++)
            {
                float u = i / (float)Segments;
                var next = gust.Point(Mathf.Lerp(start, end, (i + 1f) / Segments)) + offset;
                float taper = Mathf.Sin(Mathf.PI * u);
                var edge = Vector3.Cross(next - previous, eye - point).normalized * (taper * width);
                int index = vertices.Count;
                vertices.Add(point - edge);
                vertices.Add(point + edge);
                Color32 color = new Color(1, 1, 1, opacity * taper);
                colors.Add(color);
                colors.Add(color);
                if (i > 0)
                {
                    triangles.Add(index - 2); triangles.Add(index - 1); triangles.Add(index);
                    triangles.Add(index); triangles.Add(index - 1); triangles.Add(index + 1);
                }
                previous = point;
                point = next;
            }
        }

        void Clear()
        {
            usingWeather = false;
            windField.Stop();
            ribbonFade = 0;
            version = -1;
            exposure = 0;
            gusts.Clear();
            if (ribbons) ribbons.enabled = false;
            if (source)
            {
                source.Stop();
                source.volume = 0;
            }
        }

        void OnDisable()
        {
            overrideUntil = 0;
            Clear();
        }

        void OnDestroy()
        {
            if (mesh) CoreUtils.Destroy(mesh);
            if (ribbons && gameObject.scene.isLoaded) CoreUtils.Destroy(ribbons.gameObject);
        }
    }
}
